using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using ACL_SIM_2.Services.AxisControl;
using ACL_SIM_2.Services.Simulator;

namespace ACL_SIM_2.ViewModels;

// Center Controls: auto-center on startup, Center All, and cancelling an axis.
public partial class MainViewModel
{
    private bool _hasCenteredControls = false;
    private bool _autoCenterPending;
    /// <summary>Axes whose ProSim position has arrived since the last connect (UI thread only).</summary>
    private readonly HashSet<string> _proSimAxisValueReceived = new HashSet<string>();
    private bool _autoCenterOnStartup = false;

    private readonly Dictionary<string, CancellationTokenSource> _centeringCtsByAxis = new Dictionary<string, CancellationTokenSource>();

    private bool _simIsPaused = false;

    private bool _isCentering;
    public bool IsCentering
    {
        get => _isCentering;
        set
        {
            if (_isCentering != value)
            {
                _isCentering = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsCentering)));
                RefreshCommandStates();
            }
        }
    }

    /// <summary>
    /// "Auto center axis on startup": starts a single wait-then-center task. ProSim can report Connected before
    /// the motors are set up, before the motor drivers answer, and before it has sent the axis positions, so
    /// centering waits for all of that (see <see cref="AutoCenterGate"/>).
    /// </summary>
    private void StartAutoCenterIfNeeded()
    {
        if (!_autoCenterOnStartup || _hasCenteredControls || _autoCenterPending) return;
        _autoCenterPending = true;
        _ = AutoCenterWhenReadyAsync();
    }

    private async System.Threading.Tasks.Task AutoCenterWhenReadyAsync()
    {
        try
        {
            var stopwatch = Stopwatch.StartNew();
            var ready = await AutoCenterGate.WaitUntilReadyAsync(GetAutoCenterPending, LogError);

            if (ProSimConnectionState != ConnectionState.Connected)
            {
                LogError("[Center] Auto-center skipped: ProSim is not connected");
                return;
            }
            if (IsCentering || _hasCenteredControls) return;

            LogError(ready
                ? $"[Center] Auto-center: ready after {stopwatch.ElapsedMilliseconds} ms, starting"
                : "[Center] Auto-center: starting with the axes that are ready");
            await CenterAllControlsAsync();
        }
        catch (System.Exception ex)
        {
            LogError($"[Center] Auto-center failed: {ex.Message}");
        }
        finally
        {
            _autoCenterPending = false;
        }
    }

    private IReadOnlyList<string> GetAutoCenterPending()
    {
        var axes = new List<AxisReadiness>();
        foreach (var axisName in AxisNames)
        {
            // Only axes that can actually be driven (enabled and with an RS485 adapter configured)
            if (!_axes[axisName].Enabled || string.IsNullOrWhiteSpace(_axisSettings[axisName].RS485Ip)) continue;

            _axisManagers.TryGetValue(axisName, out var manager);
            axes.Add(new AxisReadiness(axisName,
                HasManager: manager != null,
                ServoReady: manager?.IsServoReady == true,
                ProSimValueReceived: _proSimAxisValueReceived.Contains(axisName)));
        }
        return AutoCenterGate.WaitingFor(ProSimConnectionState == ConnectionState.Connected, axes);
    }

    private bool CanCenterControls()
    {
        return _proSimManager != null &&
               ProSimConnectionState == ConnectionState.Connected &&
               !IsCentering;
    }

    private void UpdateCenteringState()
    {
        IsCentering = _centeringCtsByAxis.Count > 0;
    }

    private async System.Threading.Tasks.Task<bool> CenterAxisAsync(string axisName, AxisViewModel axisVm, AxisManager axisManager, CancellationToken cancellationToken)
    {
        try
        {
            LogError($"[Center] Starting {axisName}...");

            return await axisManager.CenterToProSimPositionAsync(
                getProSimValue: () => GetProSimAxisValue(axisName),
                log: message => LogError($"[Center] {message}"),
                cancellationToken: cancellationToken
            );
        }
        finally
        {
            if (_centeringCtsByAxis.TryGetValue(axisName, out var cts))
            {
                cts.Dispose();
                _centeringCtsByAxis.Remove(axisName);
            }

            Application.Current?.Dispatcher.Invoke(() =>
            {
                axisVm.Underlying.MotorIsMoving = false;
                axisVm.IsCentering = false;
                axisVm.NotifyPropertyChanged(nameof(AxisViewModel.MotorIsMoving));
            });

            LogError($"[Center] {axisName} - MotorIsMoving disabled (back to normal torque)");
            UpdateCenteringState();
        }
    }

    // async void (command handler): an exception would crash the app, so it is logged here.
    private async void CenterAllControls()
    {
        try
        {
            await CenterAllControlsAsync();
        }
        catch (Exception ex)
        {
            LogError($"[Center] Centering failed: {ex.Message}");
        }
    }

    /// <returns>True when at least one axis was centered.</returns>
    private async System.Threading.Tasks.Task<bool> CenterAllControlsAsync()
    {
        if (IsCentering || _proSimManager == null) return false;

        LogError("[Center] Starting concurrent centering for all axes...");
        var simPaused = false;
        var wasAlreadyPaused = _simIsPaused;
        var anyCentered = false;

        try
        {
            var centeringTasks = new List<System.Threading.Tasks.Task<bool>>();
            var toCenter = new List<(string Name, AxisViewModel Vm, AxisManager Manager, CancellationToken Token)>();

            foreach (var axisName in AxisNames)
            {
                if (!_axes.TryGetValue(axisName, out var axisVm) || !axisVm.Enabled)
                {
                    // LogError($"[Center] Skipping {axisName} (not enabled)");
                    continue;
                }

                if (!_axisManagers.TryGetValue(axisName, out var axisManager) || axisManager == null)
                {
                    // LogError($"[Center] Skipping {axisName} (no axis manager)");
                    continue;
                }

                if (_centeringCtsByAxis.ContainsKey(axisName))
                {
                    continue;
                }

                var axisCts = new CancellationTokenSource();
                _centeringCtsByAxis[axisName] = axisCts;

                // Pre-activate centering state so the hydraulics-off handler cannot set
                // centering speed to 0 between now and when the async task begins executing.
                // Before MotorIsMoving: it starts the torque ramp, so Moving Torque is never applied in one step.
                axisManager.PrepareCentering();

                axisVm.Underlying.MotorIsMoving = true;
                axisVm.IsCentering = true;
                axisVm.NotifyPropertyChanged(nameof(AxisViewModel.MotorIsMoving));
                //LogError($"[Center] {axisName} - MotorIsMoving enabled (using Movement Torque)");

                toCenter.Add((axisName, axisVm, axisManager, axisCts.Token));
            }

            UpdateCenteringState();

            if (toCenter.Count > 0)
            {
                // ProSim writes go through the SDK connection; keep them off the UI thread so they can never
                // wait on a ProSim callback that is itself waiting for the UI thread.
                var proSim = _proSimManager;
                var pauseNow = !wasAlreadyPaused && proSim.PauseWhileCentering;
                var (apError, pauseError) = await System.Threading.Tasks.Task.Run(() =>
                {
                    string? apErr = null, pauseErr = null;
                    try { proSim.DisengageAP(); } catch (System.Exception ex) { apErr = ex.Message; }
                    if (pauseNow)
                    {
                        try { proSim.PauseSim(); } catch (System.Exception ex) { pauseErr = ex.Message; }
                    }
                    return (apErr, pauseErr);
                });

                LogError(apError == null ? "[Center] MCP AP disengage sent" : $"[Center] Failed to disengage MCP AP: {apError}");
                if (!proSim.PauseWhileCentering)
                    LogError($"[Center] {proSim.SimulatorName} is not paused during centering (its control positions do not update while paused)");
                if (pauseNow)
                {
                    if (pauseError == null)
                    {
                        simPaused = true;
                        LogError("[Center] Simulator paused during centering");
                    }
                    else
                    {
                        LogError($"[Center] Failed to pause simulator: {pauseError}");
                    }
                }
            }

            foreach (var axis in toCenter)
                centeringTasks.Add(CenterAxisAsync(axis.Name, axis.Vm, axis.Manager, axis.Token));

            var results = await System.Threading.Tasks.Task.WhenAll(centeringTasks);
            anyCentered = results.Any(r => r);

            // Only count as done when something was actually centered, so auto-center can still run
            // (e.g. after a reconnect) if this attempt centered nothing.
            if (anyCentered) _hasCenteredControls = true;

            LogError(centeringTasks.Count == 0
                ? "[Center] No axes were ready to center"
                : $"[Center] All axis centering tasks complete ({results.Count(r => r)}/{results.Length} centered)");
        }
        catch (System.Exception ex)
        {
            LogError($"[Center] Error: {ex.Message}");
        }
        finally
        {
            foreach (var kvp in _centeringCtsByAxis)
            {
                kvp.Value.Dispose();
            }

            _centeringCtsByAxis.Clear();
            UpdateCenteringState();

            if (simPaused && !wasAlreadyPaused)
            {
                var proSim = _proSimManager;
                _ = System.Threading.Tasks.Task.Run(() =>
                {
                    try
                    {
                        proSim.UnpauseSim();
                        LogError("[Center] Simulator unpaused");
                    }
                    catch (System.Exception ex)
                    {
                        LogError($"[Center] Failed to unpause simulator: {ex.Message}");
                    }
                });
            }
        }

        return anyCentered;
    }

    private void CancelCentering(object? parameter)
    {
        var axisName = parameter?.ToString();
        if (string.IsNullOrWhiteSpace(axisName))
        {
            return;
        }

        if (_axes.TryGetValue(axisName, out var axisVm))
        {
            axisVm.IsCentering = false;
        }

        if (_centeringCtsByAxis.TryGetValue(axisName, out var cts) && !cts.IsCancellationRequested)
        {
            LogError($"[Center] Cancelling centering for {axisName}...");
            cts.Cancel();
        }
    }
}
