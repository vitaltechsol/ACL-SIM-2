using System.Diagnostics;
using ACL_SIM_2.Models;
using ACL_SIM_2.Services.Diagnostics;
using ACL_SIM_2.Services.Hardware;
using ACL_SIM_2.Services.Infrastructure;
using ACL_SIM_2.Services.Simulator;
using ACL_SIM_2.ViewModels;
using EasyModbus;

namespace ACL_SIM_2.Services.AxisControl
{
    /// <summary>
    /// Manages axis torque and position control.
    /// Calculates torque based on encoder position relative to center.
    /// Torque increases as encoder moves away from center (min at center, max at limits).
    /// </summary>
    public partial class AxisManager : IDisposable
    {
        private readonly AxisViewModel _axisVm;
        private readonly AxisTorqueControl? _torqueControl;
        private readonly AxisMovement _axisMovement;
        private readonly IAircraftManager? _proSimManager;
        private readonly IAppLogger? _logger;
        private readonly ISettingsService? _settingsService;
        private readonly string _name;
        private bool _isDisposed;
        private volatile bool _centeringPerformed;
        private volatile bool _isCenteringActive;
        private volatile bool _isSimPaused;
        private volatile bool _isReturningToCenter;
        private volatile bool _isPositionTestActive;
        private readonly AxisEncoder? _axisEncoder;

        /// <summary>
        /// Notifies this axis manager that the simulator has been paused or unpaused.
        /// While paused, autopilot and trim motor commands are suppressed and the motor is stopped.
        /// </summary>
        public void SetSimPaused(bool paused)
        {
            _isSimPaused = paused;
            if (paused)
                _axisMovement.Stop();
        }

        /// <param name="settingsService">Where the learned centering gain is saved; null keeps it in memory only (tests).</param>
        public AxisManager(string name, AxisViewModel axisVm, ModbusClient? modbusClient, object? modbusLock, IAircraftManager? proSimManager,
            IAppLogger? logger, AxisEncoder? axisEncoder = null, ISettingsService? settingsService = null)
        {
            _name = name ?? throw new ArgumentNullException(nameof(name));
            _axisVm = axisVm ?? throw new ArgumentNullException(nameof(axisVm));
            _proSimManager = proSimManager;
            _logger = logger;
            _settingsService = settingsService;
            _trimBaseCenterOffset = _axisVm.Underlying.EncoderCenterOffset;
            _torqueLock = modbusLock ?? new object();

            // Create torque control if ModbusClient is provided
            if (modbusClient != null && !string.IsNullOrWhiteSpace(axisVm.Underlying.Settings.RS485Ip))
            {
                try
                {
                    if (modbusLock != null)
                    {
                        _torqueControl = new AxisTorqueControl(
                            enabled: axisVm.Enabled,
                            driverId: axisVm.Underlying.Settings.DriverId,
                            sharedClient: modbusClient,
                            modbusLock: modbusLock,
                            logger: _logger
                        );
                    }
                }
                catch (Exception ex)
                {
                    // The axis still runs, but without any torque or drive parameter writes.
                    _logger?.Log($"[{_name}] Torque control could not be created, the axis runs without it: {ex.Message}");
                }
            }

            // Create axis movement controller with ModbusClient, TorqueControl and shared lock for servo control
            _axisMovement = new AxisMovement(axisVm.Underlying, modbusClient, _torqueControl, modbusLock, _logger, axisEncoder);
            _returnController = new ReturnToCenterController(_axisMovement, new ReturnToCenterOptions { Rpm = RETURN_TO_CENTER_RPM });

            // Torque is computed and written on the encoder thread right after each read (ReadHandler);
            // the UI is updated separately (ValueUpdated), so a busy UI never delays the torque.
            if (axisEncoder != null)
            {
                _axisEncoder = axisEncoder;
                _axisEncoder.ReadHandler = OnEncoderRead;
                _axisEncoder.ValueUpdated += OnEncoderValueUpdated;

                // Every axis with a drive: trims (Roll, Rudder) and hydraulic power changes (all) are traced.
                var settings = axisVm.Underlying.Settings;
                _trimTrace = new TrimTraceRecorder(_name,
                    wrongWayUnits: TrimMath.TravelUnits(settings, TRIM_JUMP_WRONG_WAY_TRAVEL),
                    fastUnitsPerMs: TrimMath.TravelUnits(settings, TRIM_JUMP_SPEED_TRAVEL_PER_S) / 1000.0,
                    log: m => _logger?.Log(m));

                // Every axis with a drive: the same feel (P-only speed loop while flying), trim or not.
                var speedLoopCts = new CancellationTokenSource();
                _speedLoopCts = speedLoopCts;
                _ = Task.Run(() => RunSpeedLoopModeLoopAsync(speedLoopCts.Token));
            }

            // Subscribe to encoder position changes
            _axisVm.PropertyChanged += OnAxisPropertyChanged;

            // Subscribe to ProSim hydraulics changes
            if (_proSimManager != null)
            {
                _proSimManager.OnHydraulicsChanged += ProSimManager_OnHydraulicsChanged;
                _proSimManager.OnPauseChanged += ProSimManager_OnPauseChanged;

                // Subscribe to ProSim autopilot command changes (Pitch and Roll only)
                if (string.Equals(_name, "Pitch", StringComparison.OrdinalIgnoreCase))
                {
                    _proSimManager.OnPitchCmdChanged += ProSimManager_OnAutopilotChanged;
                    _proSimManager.OnElevatorChanged += ProSimManager_OnFlightControlChanged;
                    _proSimManager.OnSpeedIasChanged += ProSimManager_OnSpeedIasChanged;
                    _proSimManager.OnIsStallingChanged += ProSimManager_OnIsStallingChanged;
                    _axisVm.Underlying.AirspeedIas = _proSimManager.SpeedIas;
                }
                else if (string.Equals(_name, "Roll", StringComparison.OrdinalIgnoreCase))
                {
                    _proSimManager.OnRollCmdChanged += ProSimManager_OnAutopilotChanged;
                    _proSimManager.OnAileronRightChanged += ProSimManager_OnFlightControlChanged;
                    _proSimManager.OnTrimAileronChanged += ProSimManager_OnTrimChanged;
                }
                else if (string.Equals(_name, "Rudder", StringComparison.OrdinalIgnoreCase))
                {
                    _proSimManager.OnTrimRudderChanged += ProSimManager_OnTrimChanged;
                }

                RefreshHydraulics(); // ProSim may already be connected
            }
        }

        private void OnAxisPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            // With an encoder, torque follows every reading on the encoder thread. Without one (position set from
            // elsewhere), fall back to updating torque when the position property changes.
            if (_axisEncoder == null && e.PropertyName == nameof(AxisViewModel.EncoderPosition))
            {
                _ = UpdateTorqueAsync();
            }
        }

        /// <summary>
        /// Encoder thread, Modbus lock held, right after each read: compute the torque for this position and write it
        /// (the write is skipped when the drive already has that value). This is the fast path that sets the feel.
        /// </summary>
        private void OnEncoderRead(int value)
        {
            Volatile.Write(ref _latestEncoderPosition, value);
            _axisVm.Underlying.NoteEncoderReading(value, Axis.StopwatchMs); // control speed, for turn damping
            ApplyTorque(value);
            if (_trimTrace != null) RecordTrimTrace(_trimTrace, value);
        }

        /// <summary>
        /// Receives encoder value updates from <see cref="AxisEncoder.ValueUpdated"/> (outside the Modbus lock)
        /// and forwards the position and the torque already applied to the UI thread.
        /// </summary>
        private void OnEncoderValueUpdated(int value)
        {
            try
            {
                System.Windows.Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        UpdateEncoderPosition(value);
                        PublishTorqueDisplay();
                    }
                    catch { }
                }));
            }
            catch { }
        }

        /// <summary>
        /// Receives a new encoder value from <see cref="EncoderManager"/> and updates the axis model.
        /// This is the single entry point for encoder data; the AxisViewModel exposes the value
        /// as a read-only binding source.
        /// Must be called on the UI thread (EncoderManager dispatches via BeginInvoke).
        /// </summary>
        public void UpdateEncoderPosition(double value)
        {
            _axisVm.EncoderPosition = value;
        }

        private void ProSimManager_OnPauseChanged(object? sender, DataRefValueChangedEventArgs e)
        {
            SetSimPaused(e.Value != 0);
        }

        private void ApplyRuntimeCenterOffset(double encoderCenterOffset)
        {
            _axisVm.Underlying.EncoderCenterOffset = encoderCenterOffset;

            System.Windows.Application.Current?.Dispatcher.Invoke(() =>
            {
                _axisVm.NotifyPropertyChanged(nameof(AxisViewModel.EncoderPosition));
                _axisVm.NotifyPropertyChanged(nameof(AxisViewModel.EncoderNormalized));
                _axisVm.NotifyPropertyChanged(nameof(AxisViewModel.EncoderPercentage));
                _axisVm.NotifyPropertyChanged(nameof(AxisViewModel.Torque));
                _axisVm.NotifyPropertyChanged(nameof(AxisViewModel.TorqueNormalized));
            });
        }

        public void ApplyMotionTuningPreview()
        {
            if (_isDisposed) return;

            try
            {
                if (_axisVm.Underlying.MotorIsMoving)
                {
                    _axisMovement.ReapplyCurrentTarget();
                }
            }
            catch (Exception ex)
            {
                _logger?.Log($"[{_name}] Motion tuning preview failed: {ex.Message}");
            }

            _ = UpdateTorqueAsync();
        }

        /// <summary>
        /// Suspends the ProSim autopilot tracking loop for the duration of a position test.
        /// Call ResumeAfterPositionTest when the test ends.
        /// </summary>
        public void SuspendForPositionTest()
        {
            _isPositionTestActive = true;
            StopAutopilotTrackingLoop();
            RequestSpeedLoopUpdate(); // PI for the test moves
            ApplyCenteringSpeed();    // the motor must be able to move even without hydraulic power
        }

        /// <summary>
        /// Lifts the position-test suspension so the autopilot loop can restart
        /// normally on the next ProSim autopilot-on event.
        /// </summary>
        public void ResumeAfterPositionTest()
        {
            _isPositionTestActive = false;
            RequestSpeedLoopUpdate();
            ApplyCenteringSpeed();    // back to 0 if Pitch / Rudder have no hydraulic power
        }

        /// <summary>
        /// Gets the axis movement controller for direct access to advanced features.
        /// </summary>
        public AxisMovement Movement => _axisMovement;

        /// <summary>True when the motor driver is connected and has answered at least one register read.</summary>
        public bool IsServoReady => _axisEncoder != null && _axisEncoder.HasResponded && _axisMovement.IsAvailable;

        /// <summary>Torque last written to the drive (display scale 0..100), NaN before the first write.</summary>
        public double AppliedTorqueDisplay => Volatile.Read(ref _appliedTorqueDisplay);

        /// <summary>
        /// Sends Motor Response to the drive: register 192 = Pn192, the current loop proportional gain.
        /// </summary>
        /// <param name="gain">Pn192 value (see <see cref="AxisSettings.ConvertMotorResponseToActual"/>).</param>
        public void SendMotorResponse(int gain)
        {
            if (_isDisposed || _torqueControl == null) return;
            try { _torqueControl.SetMotorResponse(gain); }
            catch (Exception ex) { _logger?.Log($"[{_name}] Could not write Motor Response (Pn192 = {gain}) to the drive: {ex.Message}"); }
        }

        public void Dispose()
        {
            if (_isDisposed) return;
            _isDisposed = true;

            try
            {
                _axisVm.PropertyChanged -= OnAxisPropertyChanged;
            }
            catch { }

            try
            {
                if (_axisEncoder != null)
                {
                    _axisEncoder.ReadHandler = null;
                    _axisEncoder.ValueUpdated -= OnEncoderValueUpdated;
                }
            }
            catch { }

            try { CancelReturnToCenter(); } catch { }
            try { StopAutopilotTrackingLoop(); } catch { }
            try { _speedLoopCts?.Cancel(); } catch { }


            try
            {
                if (_proSimManager != null)
                {
                    _proSimManager.OnHydraulicsChanged -= ProSimManager_OnHydraulicsChanged;
                    _proSimManager.OnPauseChanged -= ProSimManager_OnPauseChanged;

                    if (string.Equals(_name, "Pitch", StringComparison.OrdinalIgnoreCase))
                    {
                        _proSimManager.OnPitchCmdChanged -= ProSimManager_OnAutopilotChanged;
                        _proSimManager.OnElevatorChanged -= ProSimManager_OnFlightControlChanged;
                        _proSimManager.OnSpeedIasChanged -= ProSimManager_OnSpeedIasChanged;
                        _proSimManager.OnIsStallingChanged -= ProSimManager_OnIsStallingChanged;
                    }
                    else if (string.Equals(_name, "Roll", StringComparison.OrdinalIgnoreCase))
                    {
                        _proSimManager.OnRollCmdChanged -= ProSimManager_OnAutopilotChanged;
                        _proSimManager.OnAileronRightChanged -= ProSimManager_OnFlightControlChanged;
                        _proSimManager.OnTrimAileronChanged -= ProSimManager_OnTrimChanged;
                    }
                    else if (string.Equals(_name, "Rudder", StringComparison.OrdinalIgnoreCase))
                    {
                        _proSimManager.OnTrimRudderChanged -= ProSimManager_OnTrimChanged;
                    }
                }
            }
            catch { }

            try
            {
                _torqueControl?.Dispose();
            }
            catch { }

            GC.SuppressFinalize(this);
        }
    }
}
