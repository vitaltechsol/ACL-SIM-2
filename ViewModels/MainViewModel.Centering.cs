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
    private readonly HashSet<string> _simAxisValueReceived = new HashSet<string>();
    private bool _autoCenterOnStartup = false;

    private readonly Dictionary<string, CancellationTokenSource> _centeringCtsByAxis = new Dictionary<string, CancellationTokenSource>();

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

            if (SimConnectionState != ConnectionState.Connected)
            {
                LogError("[Center] Auto-center skipped: the simulator is not connected");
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
                // An axis that sends its own position is centered on its left hard stop: it needs no simulator reading.
                SimValueReceived: _simAxisValueReceived.Contains(axisName) || _axisSettings[axisName].SendPositionToSimulator));
        }
        return AutoCenterGate.WaitingFor(SimConnectionState == ConnectionState.Connected, axes);
    }

    private bool CanCenterControls()
    {
        return _simulator != null &&
               SimConnectionState == ConnectionState.Connected &&
               !IsCentering;
    }

    /// <summary>The motor already moves the axis (also after calibration Done), or it is being calibrated.</summary>
    private static bool IsBusy(AxisViewModel axis) => axis.IsCentering || axis.Underlying.CalibrationMode;

    private void UpdateCenteringState()
    {
        IsCentering = _centeringCtsByAxis.Count > 0;
    }

    private async System.Threading.Tasks.Task<bool> CenterAxisAsync(string axisName, AxisViewModel axisVm, AxisManager axisManager, CancellationToken cancellationToken)
    {
        try
        {
            LogError($"[Center] Starting {axisName}...");

            // Against the simulator's reading of the control, or on the left hard stop for an axis that sends its own position.
            return await axisManager.CenterAsync(
                getSimValue: () => GetSimAxisValue(axisName),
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
        if (IsCentering || _simulator == null) return false;

        LogError("[Center] Starting concurrent centering for all axes...");
        var simHeld = false;
        var anyCentered = false;

        try
        {
            var centeringTasks = new List<System.Threading.Tasks.Task<bool>>();
            var toCenter = new List<(string Name, AxisViewModel Vm, AxisManager Manager, CancellationToken Token)>();
            var ready = new List<(string Name, AxisViewModel Vm, AxisManager Manager)>();

            foreach (var axisName in AxisNames)
            {
                if (!_axes.TryGetValue(axisName, out var axisVm) || !axisVm.Enabled) continue;
                if (!_axisManagers.TryGetValue(axisName, out var axisManager) || axisManager == null) continue;
                if (_centeringCtsByAxis.ContainsKey(axisName)) continue;
                // Checked before the simulator is held: an axis refused here must not pause it for nothing.
                var settings = _axisSettings[axisName];
                var busy = IsBusy(axisVm);
                if (CenterAllRule.SkipReason(busy, settings.CenteringBlockedReason(), readsSimulator: !settings.SendPositionToSimulator,
                        _simAxisValueReceived.Contains(axisName)) is { } skipped)
                {
                    LogError($"[{axisName}] Not centered: {skipped}");
                    if (!busy) axisManager.NoteCenteringFailed(LogError);
                    continue;
                }
                ready.Add((axisName, axisVm, axisManager));
            }

            if (ready.Count > 0)
            {
                // Centering from now on (no second start), though no axis is prepared until the simulator is held.
                IsCentering = true;

                // ProSim writes go through the SDK connection; keep them off the UI thread so they can never
                // wait on a ProSim callback that is itself waiting for the UI thread.
                var simulator = _simulator;
                // An axis that sends its own position is centered on its hard stop: with only those, nothing is read
                // from the simulator, which may then stay paused.
                var readsControls = ready.Any(a => !_axisSettings[a.Name].SendPositionToSimulator);
                var (apError, held, holdError) = await System.Threading.Tasks.Task.Run(async () =>
                {
                    string? apErr = null, holdErr = null;
                    var isHeld = false;
                    try { simulator.DisengageAP(); } catch (System.Exception ex) { apErr = ex.Message; }
                    try { isHeld = await simulator.HoldForCenteringAsync(readsControls); }
                    catch (System.Exception ex) { holdErr = ex.Message; }
                    return (apErr, isHeld, holdErr);
                });

                LogError(apError == null ? "[Center] MCP AP disengage sent" : $"[Center] Failed to disengage MCP AP: {apError}");
                // The simulator logs what it did (paused, or the aircraft frozen), and why it refused.
                if (holdError != null)
                {
                    LogError($"[Center] Failed to pause / freeze the simulator: {holdError}");
                }
                else if (!held)
                {
                    LogError("[Center] Not centering: the simulator's control positions would not update");
                    foreach (var axis in ready) axis.Manager.NoteCenteringFailed(LogError);
                    return false;
                }
                simHeld = held;
            }

            foreach (var (axisName, axisVm, axisManager) in ready)
            {
                if (IsBusy(axisVm)) // calibrated meanwhile (holding the simulator takes up to 2 s)
                {
                    LogError($"[{axisName}] Not centered: {CenterAllRule.Busy}");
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

                toCenter.Add((axisName, axisVm, axisManager, axisCts.Token));
            }

            UpdateCenteringState();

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

            if (simHeld)
            {
                var simulator = _simulator;
                _ = System.Threading.Tasks.Task.Run(() =>
                {
                    try { simulator.ReleaseAfterCentering(); }
                    catch (System.Exception ex) { LogError($"[Center] Failed to unpause / unfreeze the simulator: {ex.Message}"); }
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

        // The banner goes when the run has ended, not before: while it shows, the motor may still move.
        if (_centeringCtsByAxis.TryGetValue(axisName, out var cts))
        {
            if (cts.IsCancellationRequested) return;
            LogError($"[Center] Cancelling centering for {axisName}...");
            cts.Cancel();
        }
        else if (_axes.TryGetValue(axisName, out var axisVm))
        {
            if (axisVm.CancelCenteringRun())
                LogError($"[Center] Cancelling the motor steps of {axisName}'s calibration...");
            else
                axisVm.IsCentering = false;
        }
    }
}
