using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using ACL_SIM_2.Models;
using ACL_SIM_2.ViewModels;
using EasyModbus;

namespace ACL_SIM_2.Services
{
    /// <summary>
    /// Manages axis torque and position control.
    /// Calculates torque based on encoder position relative to center.
    /// Torque increases as encoder moves away from center (min at center, max at limits).
    /// </summary>
    public class AxisManager : IDisposable
    {
        private readonly AxisViewModel _axisVm;
        private readonly AxisTorqueControl? _torqueControl;
        private readonly AxisMovement _axisMovement;
        private readonly IAircraftManager? _proSimManager;
        private readonly IAppLogger? _logger;
        private readonly string _name;
        private bool _isDisposed;

        /// <summary>
        /// Interval between autopilot tracking loop iterations (ms).
        /// </summary>
        /// <summary>
        /// Delay between autopilot tracking loop iterations.
        /// Lower values increase responsiveness; higher values reduce command churn and can smooth motion.
        /// </summary>
        private const int AUTOPILOT_LOOP_INTERVAL_MS = 100; //100
        private const int AIRSPEED_TORQUE_THROTTLE_MS = 50;
        private CancellationTokenSource? _autopilotLoopCts;
        private Task? _autopilotLoopTask;
        private long _latestAutopilotTargetBits = BitConverter.DoubleToInt64Bits(double.NaN);
        private readonly object _airspeedUpdateLock = new object();
        private readonly object _trimCommandLock = new object();
        private long _lastAirspeedTorqueUpdateTick;
        private bool _airspeedUpdateScheduled;
        private double _pendingTrimPercent;
        private long _lastTrimUpdateTick;
        private bool _trimMoveLoopRunning;
        private double _trimBaseCenterOffset;
        private double _lastRawTrimValue;
        private volatile bool _centeringPerformed;
        private volatile bool _isCenteringActive;
        private volatile bool _isSimPaused;
        private volatile bool _isReturningToCenter;

        private const int TRIM_FILTER_MS = 100;
        private const int TRIM_MOVE_RPM = 8;
        private const int STALL_TORQUE_DURATION_MS = 2000;

        private long _stallTorqueActiveUntil = 0;

        private const int AUTOPILOT_TORQUE_RAMP_MS = 2000; // Duration of the torque ramp when autopilot engages, in milliseconds
        private long _autopilotTorqueRampStartTick = 0;
        private double _autopilotTorqueRampFromTorque = 0.0;

        private volatile bool _isPositionTestActive;
        private readonly AxisEncoder? _axisEncoder;

        // Autopilot override / return-to-trim
        private const int RETURN_TO_CENTER_RPM = 1500;
        private readonly AutopilotOverrideDetector _overrideDetector = new AutopilotOverrideDetector();
        private readonly object _overrideLock = new object();
        private readonly ReturnToCenterController _returnController;
        private CancellationTokenSource? _returnCts;
        private Task? _returnTask;
        private readonly object _returnLock = new object();
        private long _overrideTriggeredAtTick;

        /// <summary>Result of the most recent autopilot return-to-trim (for diagnostics and tests).</summary>
        public ReturnToCenterResult? LastReturnResult { get; private set; }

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

        /// <summary>
        /// Pre-activates the centering state before the async centering task begins executing.
        /// Sets <c>_isCenteringActive</c> to <c>true</c> and, for the Pitch axis, immediately
        /// sends the configured centering speed so that a hydraulics-off event arriving in the
        /// small window between <see cref="CenterAllControls"/> setup and the task start cannot
        /// override the centering speed to 0.
        /// </summary>
        public void PrepareCentering()
        {
            _isCenteringActive = true;

            if (string.Equals(_name, "Pitch", StringComparison.OrdinalIgnoreCase))
            {
                var configuredCenteringSpeed = AxisSettings.ConvertCenteringSpeedToActual(_axisVm.Underlying.Settings.SelfCenteringSpeed);
                SendCenteringSpeed(configuredCenteringSpeed);
            }
        }

        private double LatestAutopilotTarget
        {
            get => BitConverter.Int64BitsToDouble(Interlocked.Read(ref _latestAutopilotTargetBits));
            set => Interlocked.Exchange(ref _latestAutopilotTargetBits, BitConverter.DoubleToInt64Bits(value));
        }

        public AxisManager(string name, AxisViewModel axisVm, ModbusClient? modbusClient, object? modbusLock, IAircraftManager? proSimManager, IAppLogger? logger, AxisEncoder? axisEncoder = null)
        {
            _name = name ?? throw new ArgumentNullException(nameof(name));
            _axisVm = axisVm ?? throw new ArgumentNullException(nameof(axisVm));
            _proSimManager = proSimManager;
            _logger = logger;
            _trimBaseCenterOffset = _axisVm.Underlying.EncoderCenterOffset;

            // Subscribe directly to encoder value updates
            if (axisEncoder != null)
            {
                _axisEncoder = axisEncoder;
                _axisEncoder.ValueUpdated += OnEncoderValueUpdated;
            }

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
                            modbusLock: modbusLock
                        );
                    }
                }
                catch
                {
                    // Torque control creation failed, will operate without it
                }
            }

            // Create axis movement controller with ModbusClient, TorqueControl and shared lock for servo control
            _axisMovement = new AxisMovement(axisVm.Underlying, modbusClient, _torqueControl, modbusLock, _logger, axisEncoder);
            _returnController = new ReturnToCenterController(_axisMovement, new ReturnToCenterOptions { Rpm = RETURN_TO_CENTER_RPM });

            // Subscribe to encoder position changes
            _axisVm.PropertyChanged += OnAxisPropertyChanged;

            // Subscribe to ProSim hydraulics availability changes
            if (_proSimManager != null)
            {
                _proSimManager.OnHydraulicsAvailableChanged += ProSimManager_OnHydraulicsAvailableChanged;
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
            }
        }

        private void OnAxisPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(AxisViewModel.EncoderPosition))
            {
                // Calculate and update torque asynchronously
                _ = UpdateTorqueAsync();
            }
        }

        /// <summary>
        /// Receives encoder value updates directly from <see cref="AxisEncoder.ValueUpdated"/>
        /// and forwards to <see cref="UpdateEncoderPosition"/> on the UI thread.
        /// </summary>
        private void OnEncoderValueUpdated(int value)
        {
            try
            {
                System.Windows.Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                {
                    try { UpdateEncoderPosition(value); } catch { }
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

        /// <summary>
        /// Handles changes to ProSim hydraulics availability.
        /// Updates HydraulicsOn state for this axis and recalculates torque immediately.
        /// </summary>
        private void ProSimManager_OnHydraulicsAvailableChanged(object? sender, DataRefValueChangedEventArgs e)
        {
            var hydraulicsAvailable = e.Value != 0;

            // Don't change HydraulicsOn if we're in calibration mode
            if (!_axisVm.Underlying.CalibrationMode)
            {
                // Update the underlying axis model
                _axisVm.Underlying.HydraulicsOn = hydraulicsAvailable;

                // Notify the ViewModel to update UI bindings (BeginInvoke: never block the ProSim SDK thread on the UI)
                System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
                {
                    _axisVm.NotifyPropertyChanged(nameof(AxisViewModel.HydraulicsOn));
                });

                // For Pitch axis: set centering speed to 0 when hydraulics are off, restore when on
                if (string.Equals(_name, "Pitch", StringComparison.OrdinalIgnoreCase) && !_isCenteringActive)
                {
                    var centeringSpeed = hydraulicsAvailable
                        ? AxisSettings.ConvertCenteringSpeedToActual(_axisVm.Underlying.Settings.SelfCenteringSpeed)
                        : 0;
                    SendCenteringSpeed(centeringSpeed);
                }

                // Trigger immediate torque recalculation with new hydraulics state
                _ = UpdateTorqueAsync();
            }
        }

        private void ProSimManager_OnPauseChanged(object? sender, DataRefValueChangedEventArgs e)
        {
            SetSimPaused(e.Value != 0);
        }

        /// <summary>
        /// Handles changes to ProSim autopilot command state (B_PITCH_CMD / B_ROLL_CMD).
        /// Updates AutopilotOn for this axis.
        /// </summary>
        private void ProSimManager_OnAutopilotChanged(object? sender, DataRefValueChangedEventArgs e)
        {
            var autopilotOn = e.Value != 0;

            if (!_axisVm.Underlying.CalibrationMode)
            {
                _axisVm.Underlying.AutopilotOn = autopilotOn;

                if (autopilotOn)
                {
                    // A return-to-trim from a previous disengage must not fight the new engagement.
                    CancelReturnToCenter();
                    lock (_overrideLock) _overrideDetector.Arm(Environment.TickCount64);
                    Interlocked.Exchange(ref _overrideTriggeredAtTick, 0);

                    // Actual movement is driven by ProSimManager_OnFlightControlChanged (elevator / aileron events).
                    _axisVm.Underlying.MotorIsMoving = true;

                    _autopilotTorqueRampStartTick = Environment.TickCount64;
                    _autopilotTorqueRampFromTorque = _axisVm.CurrentTorque;
                    _ = Task.Run(RunAutopilotTorqueRampAsync);

                    if (!_isPositionTestActive)
                        StartAutopilotTrackingLoop();
                }
                else
                {
                    lock (_overrideLock) _overrideDetector.Disarm();

                    var overrideTick = Interlocked.Exchange(ref _overrideTriggeredAtTick, 0);
                    if (overrideTick != 0)
                        _logger?.Log($"[{_name}] ProSim reported AP off {Environment.TickCount64 - overrideTick} ms after manual override");

                    // AP disengaged: stop the loop and return to the trimmed center (or keep the return already
                    // started by a manual override). MotorIsMoving stays true (moving torque) until the return finishes.
                    StartReturnToCenter(fromOverride: false);
                }

                // Notify the ViewModel to update UI bindings (BeginInvoke: never block the ProSim SDK thread on the UI)
                System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
                {
                    _axisVm.NotifyPropertyChanged(nameof(AxisViewModel.AutopilotOn));
                    _axisVm.NotifyPropertyChanged(nameof(AxisViewModel.MotorIsMoving));
                });

               //  _ = UpdateTorqueAsync();
            }
        }

        /// <summary>
        /// Handles ProSim flight control value changes (elevator for Pitch, aileron for Roll).
        /// Stores the latest target for the background tracking loop to pick up.
        /// Raw ProSim flight-control values are approximately -1..+1; multiply by 100 to
        /// obtain the -100..+100 percentage expected by <see cref="AxisMovement.GoToPosition"/>.
        /// </summary>
        private void ProSimManager_OnFlightControlChanged(object? sender, DataRefValueChangedEventArgs e)
        {
            if (_isDisposed || !_axisVm.Underlying.AutopilotOn) return;
            var newTarget = Math.Max(-100.0, Math.Min(100.0, e.Value * 100.0));
            var prev = LatestAutopilotTarget;
            LatestAutopilotTarget = newTarget;
            if (!double.IsNaN(prev) && Math.Abs(newTarget - prev) >= 1.0)
            {
                Debug.WriteLine($"[{_name}] AP target changed: {prev:F1}% -> {newTarget:F1}% (raw={e.Value:F4})");
            }
        }

        private void ProSimManager_OnSpeedIasChanged(object? sender, DataRefValueChangedEventArgs e)
        {
            if (_isDisposed) return;

            _axisVm.Underlying.AirspeedIas = e.Value;
            RequestAirspeedTorqueUpdate();
        }

        private void ProSimManager_OnIsStallingChanged(object? sender, DataRefValueChangedEventArgs e)
        {
            if (_isDisposed) return;

            var isStalling = e.Value != 0;
            if (!isStalling) return;

            Interlocked.Exchange(ref _stallTorqueActiveUntil, Environment.TickCount64 + STALL_TORQUE_DURATION_MS);
            _ = UpdateTorqueAsync();
            _ = Task.Delay(STALL_TORQUE_DURATION_MS).ContinueWith(_ => UpdateTorqueAsync());
        }

        private void ProSimManager_OnTrimChanged(object? sender, DataRefValueChangedEventArgs e)
        {
            _lastRawTrimValue = e.Value;

            if (_isDisposed || _axisVm.Underlying.CalibrationMode || _axisVm.Underlying.AutopilotOn || _isReturningToCenter || !_centeringPerformed)
            {
                return;
            }

            ScheduleTrimMove(ScaleTrimToPercent(e.Value));
        }


        private double ScaleTrimToPercent(double trimValue) => TrimMath.ScaleTrimToPercent(_name, trimValue);

        private void ScheduleTrimMove(double trimPercent)
        {
            var shouldStartLoop = false;

            lock (_trimCommandLock)
            {
                _pendingTrimPercent = trimPercent;
                _lastTrimUpdateTick = Environment.TickCount64;

                if (!_trimMoveLoopRunning)
                {
                    _trimMoveLoopRunning = true;
                    shouldStartLoop = true;
                }
            }

            if (shouldStartLoop)
            {
                _ = Task.Run(RunTrimMoveLoopAsync);
            }
        }

        private async Task RunTrimMoveLoopAsync()
        {
            double lastIssuedTrimPercent = double.NaN;
            _axisVm.Underlying.IsTrimming = true;

            try
            {
                while (!_isDisposed)
                {
                    if (_axisVm.Underlying.CalibrationMode || _axisVm.Underlying.AutopilotOn || _isReturningToCenter)
                        return;

                    double latestTrimPercent;
                    lock (_trimCommandLock)
                    {
                        latestTrimPercent = _pendingTrimPercent;
                    }

                    // Issue a motor command on the first iteration or whenever trim has changed.
                    // This ensures the motor moves immediately on every trim value update,
                    // even while ProSim is still sending new values.
                    if (!_isSimPaused && (double.IsNaN(lastIssuedTrimPercent) || Math.Abs(latestTrimPercent - lastIssuedTrimPercent) > 0.01))
                    {
                        // Calculate new home from the ORIGINAL base center — never from current encoder,
                        // so manual displacement of the axis does not corrupt the trim target.
                        var encoderOffset = ConvertTrimPercentToEncoderOffset(latestTrimPercent);
                        var targetEncoderCenter = _trimBaseCenterOffset + encoderOffset;

                        // Update EncoderCenterOffset immediately so dynamic torque uses new home position
                        ApplyRuntimeCenterOffset(targetEncoderCenter);
                        _ = UpdateTorqueAsync();

                        // Move to new center at fixed trim RPM
                        _axisMovement.GoToPosition(0, TRIM_MOVE_RPM);
                        lastIssuedTrimPercent = latestTrimPercent;
                    }

                    // Poll interval: wait, then check whether a newer trim value has arrived
                    await Task.Delay(TRIM_FILTER_MS);

                    if (_isDisposed || _axisVm.Underlying.CalibrationMode || _axisVm.Underlying.AutopilotOn || _isReturningToCenter)
                        return;

                    double currentPending;
                    lock (_trimCommandLock)
                    {
                        currentPending = _pendingTrimPercent;
                    }

                    // Trim unchanged for a full poll interval — motor will reach target on its own
                    if (Math.Abs(currentPending - lastIssuedTrimPercent) <= 0.01)
                        return;

                    // Trim has changed — loop to apply the latest value
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[{_name}] Trim move failed: {ex.Message}");
            }
            finally
            {
                var shouldRestart = false;
                lock (_trimCommandLock)
                {
                    // If a new trim command arrived while this loop was exiting, restart so it is not lost
                    if (!_isDisposed &&
                        !_axisVm.Underlying.CalibrationMode &&
                        !_axisVm.Underlying.AutopilotOn &&
                        !_isReturningToCenter &&
                        Environment.TickCount64 - _lastTrimUpdateTick < TRIM_FILTER_MS)
                    {
                        shouldRestart = true;
                    }
                            else
                                {
                                    _trimMoveLoopRunning = false;
                                    _axisVm.Underlying.IsTrimming = false;
                                }
                            }

                            if (shouldRestart)
                                _ = Task.Run(RunTrimMoveLoopAsync);
                        }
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

        private double ConvertTrimPercentToEncoderOffset(double trimPercent)
            => TrimMath.TrimPercentToEncoderOffset(trimPercent, _axisVm.Underlying.Settings);

        private void RequestAirspeedTorqueUpdate()
        {
            int delayMs = 0;

            lock (_airspeedUpdateLock)
            {
                var now = Environment.TickCount64;
                var elapsedMs = _lastAirspeedTorqueUpdateTick == 0
                    ? AIRSPEED_TORQUE_THROTTLE_MS
                    : now - _lastAirspeedTorqueUpdateTick;

                if (elapsedMs >= AIRSPEED_TORQUE_THROTTLE_MS)
                {
                    _lastAirspeedTorqueUpdateTick = now;
                }
                else
                {
                    if (_airspeedUpdateScheduled)
                    {
                        return;
                    }

                    _airspeedUpdateScheduled = true;
                    delayMs = (int)Math.Max(1, AIRSPEED_TORQUE_THROTTLE_MS - elapsedMs);
                }
            }

            if (delayMs == 0)
            {
                _ = UpdateTorqueAsync();
                return;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(delayMs);

                    lock (_airspeedUpdateLock)
                    {
                        _airspeedUpdateScheduled = false;
                        _lastAirspeedTorqueUpdateTick = Environment.TickCount64;
                    }

                    await UpdateTorqueAsync();
                }
                catch
                {
                    lock (_airspeedUpdateLock)
                    {
                        _airspeedUpdateScheduled = false;
                    }
                }
            });
        }

        /// <summary>
        /// Drives the 500 ms autopilot torque ramp by calling UpdateTorqueAsync every 50 ms
        /// until the ramp window has elapsed or autopilot is no longer active.
        /// </summary>
        private async Task RunAutopilotTorqueRampAsync()
        {
            const int RAMP_STEP_MS = 50; // Update torque every 50 ms during ramp for smooth transition
            var startTick = _autopilotTorqueRampStartTick;

            while (!_isDisposed && _axisVm.Underlying.AutopilotOn)
            {
                var elapsed = Environment.TickCount64 - startTick;
                if (elapsed >= AUTOPILOT_TORQUE_RAMP_MS)
                    break;

                await UpdateTorqueAsync();
                await Task.Delay(RAMP_STEP_MS);
            }

            // Final update to land exactly on MovingTorquePercentage
            if (!_isDisposed && _axisVm.Underlying.AutopilotOn)
                await UpdateTorqueAsync();
        }

        /// <summary>
        /// Starts a background loop that continuously commands the servo to follow
        /// the latest ProSim target while autopilot is engaged.
        /// </summary>
        private void StartAutopilotTrackingLoop()
        {
            StopAutopilotTrackingLoop();
            _axisMovement.Reset();
            _autopilotLoopCts = new CancellationTokenSource();
            var token = _autopilotLoopCts.Token;

            _autopilotLoopTask = Task.Run(async () =>
            {
                Debug.WriteLine($"[{_name}] Autopilot tracking loop started");
                var lastTarget = double.NaN;
                var smoothedTarget = double.NaN;
                var arrived = true;
                var lastMotorCommandTick = 0L;
                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        if (_isSimPaused)
                        {
                            await Task.Delay(AUTOPILOT_LOOP_INTERVAL_MS, token);
                            continue;
                        }

                        // After a manual override the motor is stopped and must not be commanded again:
                        // every further move would wind the command up against the pilot's hand.
                        // Only re-send the disengage request (slowly) until ProSim reports AP off.
                        bool overrideTriggered;
                        lock (_overrideLock) overrideTriggered = _overrideDetector.IsTriggered;
                        if (overrideTriggered)
                        {
                            RetryDisengageIfDue();
                            await Task.Delay(AUTOPILOT_LOOP_INTERVAL_MS, token);
                            continue;
                        }

                        var raw = LatestAutopilotTarget;
                        if (double.IsNaN(raw))
                        {
                            await Task.Delay(AUTOPILOT_LOOP_INTERVAL_MS, token);
                            continue;
                        }

                        // Apply low-pass smoothing (TargetFilterAlpha: 1.0=no smoothing, 0.0=max smoothing)
                        var alpha = _axisVm.Underlying.Settings.TargetFilterAlpha;
                        smoothedTarget = double.IsNaN(smoothedTarget)
                            ? raw
                            : alpha * raw + (1.0 - alpha) * smoothedTarget;
                        var target = smoothedTarget;

                        if (double.IsNaN(lastTarget) || Math.Abs(target - lastTarget) > 0.01)
                        {
                            if (arrived)
                                _axisMovement.BeginMove();
                            else
                                _axisMovement.RefreshMoveTimeout();
                            lastTarget = target;
                            arrived = false;
                        }

                        if (!arrived)
                        {
                            var now = Environment.TickCount64;
                            var minIntervalMs = _axisVm.Underlying.Settings.MinMotorCommandIntervalMs;
                            if (now - lastMotorCommandTick >= minIntervalMs)
                            {
                                arrived = _axisMovement.MoveToward(target);
                                if (arrived)
                                    _axisMovement.Stop();
                                lastMotorCommandTick = now;
                            }
                        }

                        CheckAutopilotManualOverride();
                        await Task.Delay(AUTOPILOT_LOOP_INTERVAL_MS, token);
                    }
                    catch (OperationCanceledException) { break; }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[{_name}] Autopilot tracking error: {ex.Message}");
                        try { await Task.Delay(AUTOPILOT_LOOP_INTERVAL_MS, token); }
                        catch (OperationCanceledException) { break; }
                    }
                }
                Debug.WriteLine($"[{_name}] Autopilot tracking loop stopped");
            }, token);
        }

        /// <summary>
        /// Checks whether the pilot has manually overridden the autopilot by measuring the
        /// external (physical) torque reported by the motor driver (register 370, Dn002).
        /// When the absolute external torque exceeds MovingTorquePercentage + AutopilotOverridePercent
        /// (after the grace period), the motor is stopped once and ProSim is asked to disengage.
        /// The AP-off event then triggers the return to the trimmed center.
        /// </summary>
        private void CheckAutopilotManualOverride()
        {
            if (_torqueControl == null) return;

            lock (_overrideLock)
            {
                if (_overrideDetector.IsTriggered) return;
            }

            int rawTorque;
            try
            {
                // Register 370 (Dn002) reports average torque already in percentage units (0-100),
                rawTorque = _torqueControl.GetExternalTorque();
                //  Debug.WriteLine($"[{_name}] rawTorque: {rawTorque}");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[{_name}] GetExternalTorque failed: {ex.Message}");
                return;
            }

            var settings = _axisVm.Underlying.Settings;
            bool fired;
            lock (_overrideLock)
            {
                fired = _overrideDetector.Evaluate(Environment.TickCount64, rawTorque, settings.MovingTorquePercentage, settings.AutopilotOverridePercent);
            }
            if (!fired) return;

            var threshold = AutopilotOverrideDetector.Threshold(settings.MovingTorquePercentage, settings.AutopilotOverridePercent);
            _logger?.Log(
                $"[{_name}] MANUAL OVERRIDE TRIGGERED " +
                $"externalTorque={rawTorque:F1}% threshold={threshold:F1}% " +
                $"(movingTorque={settings.MovingTorquePercentage:F1}% + override={settings.AutopilotOverridePercent:F1}%)");

            // Ask ProSim to disengage and start returning right away, without waiting for ProSim's AP-off
            // event. The return stops the drive first, so nothing further is commanded against the hand.
            Interlocked.Exchange(ref _overrideTriggeredAtTick, Environment.TickCount64);
            RequestDisengage();
            StartReturnToCenter(fromOverride: true);
        }

        private void RetryDisengageIfDue()
        {
            bool retry;
            lock (_overrideLock) retry = _overrideDetector.ShouldRetryDisengage(Environment.TickCount64);
            if (!retry) return;

            _logger?.Log($"[{_name}] Autopilot still engaged after override, re-sending disengage");
            RequestDisengage();
        }

        private void RequestDisengage()
        {
            if (_proSimManager == null) return;
            try { _proSimManager.DisengageAP(); }
            catch (Exception ex) { Debug.WriteLine($"[{_name}] DisengageAP failed: {ex.Message}"); }
        }

        /// <summary>
        /// Cancels the autopilot tracking loop and clears the stored target without touching the servo.
        /// Returns the loop task so the caller can wait for it to exit (it may be mid Modbus write).
        /// </summary>
        private Task? CancelAutopilotTrackingLoop()
        {
            var loopTask = _autopilotLoopTask;
            if (_autopilotLoopCts != null)
            {
                _autopilotLoopCts.Cancel();
                _autopilotLoopCts.Dispose();
                _autopilotLoopCts = null;
            }
            _autopilotLoopTask = null;
            LatestAutopilotTarget = double.NaN;
            return loopTask;
        }

        /// <summary>
        /// Cancels the autopilot tracking loop and stops the servo immediately.
        /// </summary>
        private void StopAutopilotTrackingLoop()
        {
            CancelAutopilotTrackingLoop();
            _axisMovement.Stop();
        }

        private void CancelReturnToCenter()
        {
            lock (_returnLock) _returnCts?.Cancel();
        }

        /// <summary>
        /// Starts the return to the trimmed center (calibrated center + current ProSim trim).
        /// <para>
        /// <paramref name="fromOverride"/> = true: started the moment a manual override is detected, without
        /// waiting for ProSim to report AP off. The tracking loop is left running (it is idle in the override
        /// state and only re-sends the disengage request).
        /// </para>
        /// <para>
        /// <paramref name="fromOverride"/> = false: ProSim reported AP off. The tracking loop is cancelled and,
        /// if an override-initiated return is already under way, that return is kept rather than restarted.
        /// </para>
        /// </summary>
        private void StartReturnToCenter(bool fromOverride)
        {
            var loopTask = fromOverride ? null : CancelAutopilotTrackingLoop();

            lock (_returnLock)
            {
                // _returnCts is non-null exactly while a return is active (cleared in its finally under this lock).
                if (_returnCts != null && !_returnCts.IsCancellationRequested)
                {
                    _logger?.Log($"[{_name}] Return to trim already in progress ({(fromOverride ? "override" : "AP off")}), not restarting");
                    return;
                }

                var previous = _returnTask;
                var cts = new CancellationTokenSource();
                _returnCts = cts;
                _isReturningToCenter = true;
                _returnTask = Task.Run(() => RunReturnToCenterAsync(previous, loopTask, cts, fromOverride));
            }
        }

        /// <summary>
        /// Runs the closed-loop <see cref="ReturnToCenterController"/>. Moving torque stays active for the
        /// duration of the return. A trim change that arrives during the return is applied afterwards.
        /// </summary>
        private async Task RunReturnToCenterAsync(Task? previousReturn, Task? loopTask, CancellationTokenSource cts, bool fromOverride)
        {
            var stopwatch = Stopwatch.StartNew();
            var usedRawTrim = _lastRawTrimValue;

            try
            {
                // A previous (cancelled) return may still be finishing a Modbus call.
                if (previousReturn != null)
                {
                    try { await previousReturn.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
                }

                if (_isDisposed || !_centeringPerformed)
                {
                    _logger?.Log($"[{_name}] Return to trim skipped (disposed={_isDisposed}, centeringPerformed={_centeringPerformed})");
                    if (loopTask != null)
                    {
                        try { await loopTask.WaitAsync(TimeSpan.FromSeconds(1)); } catch { }
                    }
                    _axisMovement.Stop();
                    return;
                }

                // Keep moving torque while returning (position torque is near its minimum at center).
                _axisVm.Underlying.MotorIsMoving = true;
                await UpdateTorqueAsync();

                var target = TrimMath.TrimmedCenter(_trimBaseCenterOffset, _name, usedRawTrim, _axisVm.Underlying.Settings);
                ApplyRuntimeCenterOffset(target);
                _logger?.Log($"[{_name}] Returning to trimmed center ({(fromOverride ? "override" : "AP off")}): target={target:F0} " +
                             $"(calibrated center={_trimBaseCenterOffset:F0}, trim={usedRawTrim:F2}), setup {stopwatch.ElapsedMilliseconds} ms");

                var result = await _returnController.RunAsync(target, loopTask, cts.Token);
                LastReturnResult = result;

                _logger?.Log($"[{_name}] Return to trim: {result.Outcome} in {stopwatch.ElapsedMilliseconds} ms " +
                             $"(feedbackErr={result.FeedbackError:F0}, commandErr={result.CommandError:F0}, moves={result.MovesIssued})");
            }
            catch (Exception ex)
            {
                _logger?.Log($"[{_name}] Return to trim failed: {ex.Message}");
            }
            finally
            {
                // Read AutopilotOn under the same lock StartReturnToCenter uses: either an AP-off that arrives now
                // sees no active return and starts its own, or it saw this one active and we see AutopilotOn=false here.
                bool autopilotOn;
                lock (_returnLock)
                {
                    if (ReferenceEquals(_returnCts, cts))
                    {
                        _returnCts = null;
                        _isReturningToCenter = false;
                    }
                    autopilotOn = _axisVm.Underlying.AutopilotOn;
                }
                cts.Dispose();

                if (!_isDisposed && !autopilotOn)
                {
                    _axisVm.Underlying.MotorIsMoving = false;
                    System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
                        _axisVm.NotifyPropertyChanged(nameof(AxisViewModel.MotorIsMoving)));
                    _ = UpdateTorqueAsync();

                    if (_centeringPerformed && _lastRawTrimValue != usedRawTrim)
                        ScheduleTrimMove(ScaleTrimToPercent(_lastRawTrimValue));
                }
            }
        }

        /// <summary>
        /// Calculates dynamic torque based on encoder position relative to center.
        /// Torque increases as distance from center increases.
        /// Min torque at center (0), max torque at either limit.
        /// When MotorIsMoving (centering, position test, or autopilot), uses MovingTorqueDisplay for both directions.
        /// When HydraulicsOn is false, uses HydraulicOffTorquePercent for both directions.
        /// </summary>
        private async Task UpdateTorqueAsync()
        {
            if (_isDisposed || _torqueControl == null) return;

            // If CalibrationMode is active, set torque to 0 for both directions
            if (_axisVm.Underlying.CalibrationMode)
            {
                await Task.Run(() =>
                {
                    try
                    {
                        _torqueControl.SetTorqueBoth(0, 0);
                        _axisVm.Underlying.AirspeedAdditionalTorqueAppliedPercent = 0.0;
                        _axisVm.CurrentTorque = 0.0;
                        System.Windows.Application.Current?.Dispatcher.Invoke(() =>
                        {
                            _axisVm.NotifyPropertyChanged(nameof(AxisViewModel.AirspeedAdditionalTorqueAppliedPercent));
                        });
                    }
                    catch
                    {
                        // Motor write failed, continue
                    }
                });

                return;
            }

            // If MotorIsMoving (but NOT trimming), use fixed MovingTorque for both directions.
            // While trimming, fall through to the dynamic position-based calculation below so
            // that resistance is always relative to the trim-shifted center.
            if (_axisVm.Underlying.MotorIsMoving && !_axisVm.Underlying.IsTrimming)
            {
                await Task.Run(() =>
                {
                    var settings = _axisVm.Underlying.Settings;

                    // Convert MovingTorquePercentage (0-100) to actual motor torque (0-300)
                    var targetTorqueDisplay = settings.MovingTorquePercentage;

                    // If autopilot just engaged, ramp torque gradually from the pre-engagement
                    // value to MovingTorquePercentage over AUTOPILOT_TORQUE_RAMP_MS.
                    if (_axisVm.Underlying.AutopilotOn && _autopilotTorqueRampStartTick != 0)
                    {
                        var elapsed = Environment.TickCount64 - _autopilotTorqueRampStartTick;
                        if (elapsed < AUTOPILOT_TORQUE_RAMP_MS)
                        {
                            var t = Math.Max(0.0, Math.Min(1.0, (double)elapsed / AUTOPILOT_TORQUE_RAMP_MS));
                            targetTorqueDisplay = _autopilotTorqueRampFromTorque + t * (settings.MovingTorquePercentage - _autopilotTorqueRampFromTorque);
                        }
                    }

                    var torqueActual = settings.ConvertTorqueDisplayToActual(targetTorqueDisplay);
                    var torqueInt = (int)Math.Round(torqueActual);

                    // Clamp to valid range (0-300)
                    torqueInt = Math.Max(0, Math.Min(300, torqueInt));

                    // Set same torque for both directions during motor movement
                    try
                    {
                        _torqueControl.SetTorqueBoth(torqueInt, torqueInt);

                        // Update ViewModel display value
                        _axisVm.Underlying.AirspeedAdditionalTorqueAppliedPercent = 0.0;
                        _axisVm.CurrentTorque = targetTorqueDisplay;
                        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
                        {
                            _axisVm.NotifyPropertyChanged(nameof(AxisViewModel.AirspeedAdditionalTorqueAppliedPercent));
                        });
                    }
                    catch
                    {
                        // Motor write failed, continue
                    }
                });

                return;
            }

            // If HydraulicsOn is false, use fixed HydraulicOffTorquePercent for both directions
            if (!_axisVm.Underlying.HydraulicsOn)
            {
                await Task.Run(() =>
                {
                    var settings = _axisVm.Underlying.Settings;

                    // Convert HydraulicOffTorquePercent (0-100) to actual motor torque (0-300)
                    var torqueActual = settings.ConvertTorqueDisplayToActual(settings.HydraulicOffTorquePercent);
                    var torqueInt = (int)Math.Round(torqueActual);

                    // Clamp to valid range (0-300)
                    torqueInt = Math.Max(0, Math.Min(300, torqueInt));

                    // Set same torque for both directions when hydraulics are off
                    try
                    {
                        _torqueControl.SetTorqueBoth(torqueInt, torqueInt);

                        // Update ViewModel display value
                        _axisVm.Underlying.AirspeedAdditionalTorqueAppliedPercent = 0.0;
                        _axisVm.CurrentTorque = settings.HydraulicOffTorquePercent;
                        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
                        {
                            _axisVm.NotifyPropertyChanged(nameof(AxisViewModel.AirspeedAdditionalTorqueAppliedPercent));
                        });
                    }
                    catch
                    {
                        // Motor write failed, continue
                    }
                });

                return;
            }

            // Normal operation: calculate torque based on encoder position and settings
            try
            {
                await Task.Run(() =>
                {
                    var settings = _axisVm.Underlying.Settings;
                    var encoderPosition = _axisVm.EncoderPosition;

                    // Relative position: 0 at center, negative=left, positive=right
                    var relativePos = encoderPosition - _axisVm.Underlying.EncoderCenterOffset;

                    // Calculate normalized distance based on direction
                    double normalizedDistance;

                    if (relativePos >= 0)
                    {
                        normalizedDistance = Math.Min(1.0, relativePos / Math.Max(1e-6, settings.FullRightPosition));
                    }
                    else
                    {
                        normalizedDistance = Math.Min(1.0, Math.Abs(relativePos) / Math.Max(1e-6, Math.Abs(settings.FullLeftPosition)));
                    }

                    // Get torque range from settings (display scale 0-100)
                    var minTorqueDisplay = settings.MinTorquePercent;
                    var maxTorqueDisplay = settings.MaxTorquePercent;

                    // While trimming and deviation < 5% (axis is near the trim target, not being held),
                    // double the minimum torque so the motor has enough force to complete the trim move.
                    // If deviation >= 5% the pilot is holding the axis and normal torque should resist.
                    if (_axisVm.Underlying.IsTrimming && normalizedDistance < 0.05)
                        minTorqueDisplay = Math.Min(maxTorqueDisplay, minTorqueDisplay * 4.0);

                    // Calculate display torque: min at center, max at limits (0-100 scale)
                    var baseTorqueDisplay = minTorqueDisplay + (normalizedDistance * (maxTorqueDisplay - minTorqueDisplay));
                    var airspeedAdditionalTorqueDisplay = _axisVm.Underlying.CalculateAirspeedAdditionalTorqueDisplayPercent();
                    var stallAdditionalTorqueDisplay = Interlocked.Read(ref _stallTorqueActiveUntil) > Environment.TickCount64
                        ? baseTorqueDisplay * (settings.StallAdditionalTorquePercent / 100.0)
                        : 0.0;
                    var targetTorqueDisplay = Math.Max(0.0, Math.Min(100.0, baseTorqueDisplay + airspeedAdditionalTorqueDisplay + stallAdditionalTorqueDisplay));

                    // Update ViewModel with display value for UI
                    _axisVm.Underlying.AirspeedAdditionalTorqueAppliedPercent = airspeedAdditionalTorqueDisplay;
                    _axisVm.Underlying.TorqueTarget = settings.ConvertTorqueDisplayToActual(targetTorqueDisplay);
                    _axisVm.CurrentTorque = targetTorqueDisplay;
                    System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
                    {
                        _axisVm.NotifyPropertyChanged(nameof(AxisViewModel.AirspeedAdditionalTorqueAppliedPercent));
                        _axisVm.NotifyPropertyChanged(nameof(AxisViewModel.Torque));
                        _axisVm.NotifyPropertyChanged(nameof(AxisViewModel.TorqueNormalized));
                    });

                    // Convert to actual motor scale (0-300) and send to motor
                    try
                    {
                        var targetTorqueActual = _axisVm.Underlying.TorqueTarget;
                        var torqueInt = (int)Math.Round(targetTorqueActual);

                        // Both registers must reflect the positional torque at all times.
                        // The motor's self-centering force is applied in the direction OPPOSITE
                        // to displacement: when at right, the motor pushes left (register 9);
                        // when at left, the motor pushes right (register 8).  Using SetTorqueBoth ensures the full position-based
                        // resistance is always active in both directions
                        _torqueControl.SetTorqueBoth(torqueInt, torqueInt);
                    }
                    catch
                    {
                        // Motor write failed, continue
                    }
                });
            }
            catch
            {
                // Calculation failed, ignore
            }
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
                Debug.WriteLine($"[{_name}] Motion tuning preview failed: {ex.Message}");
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
        }

        /// <summary>
        /// Lifts the position-test suspension so the autopilot loop can restart
        /// normally on the next ProSim autopilot-on event.
        /// </summary>
        public void ResumeAfterPositionTest()
        {
            _isPositionTestActive = false;
        }

        /// <summary>
        /// Gets the axis movement controller for direct access to advanced features.
        /// </summary>
        public AxisMovement Movement => _axisMovement;

        /// <summary>True when the motor driver is connected and has answered at least one register read.</summary>
        public bool IsServoReady => _axisEncoder != null && _axisEncoder.HasResponded && _axisMovement.IsAvailable;

        /// <summary>
        /// Sends a centering speed value to the motor via Modbus register 51.
        /// </summary>
        /// <param name="speed">Speed value (0-3000)</param>
        public void SendCenteringSpeed(int speed)
        {
            if (_isDisposed || _torqueControl == null) return;
            try { _torqueControl.SetCenteringSpeed(speed); }
            catch { /* Motor write failed, continue */ }
        }

        /// <summary>
        /// Sends a dampening value to the motor via Modbus register 192.
        /// </summary>
        /// <param name="dampening">Dampening value (5-2000)</param>
        public void SendDampening(int dampening)
        {
            if (_isDisposed || _torqueControl == null) return;
            try { _torqueControl.SetDampening(dampening); }
            catch { /* Motor write failed, continue */ }
        }

        /// <summary>
        /// Centers the axis so ProSim reads it at 512 (Center Controls), using <see cref="CenteringController"/>:
        /// smooth approach, a slow two-direction sweep through center with a line fit (cancels ProSim lag and
        /// backlash), then park at the computed center. The learned encoder-per-ProSim gain is saved so the next
        /// centering skips the direction probe.
        /// </summary>
        /// <param name="getProSimValue">Function to get the current ProSim axis value (0-1024 range, 512 = center)</param>
        /// <param name="log">Action to log status messages</param>
        /// <param name="cancellationToken">Token to cancel centering early</param>
        /// <returns>True when a center was found and applied; false when centering failed or was cancelled.</returns>
        public async Task<bool> CenterToProSimPositionAsync(Func<double> getProSimValue, Action<string> log, CancellationToken cancellationToken = default)
        {
            if (_isDisposed)
            {
                log($"[{_name}] ERROR: AxisManager is disposed");
                return false;
            }

            var settings = _axisVm.Underlying.Settings;
            var magnitude = CenteringController.EstimateGainMagnitude(settings);
            var savedGain = CenteringController.UsableSavedGain(settings, magnitude);
            log($"[{_name}] Centering started - EncoderCenterOffset = {_axisVm.Underlying.EncoderCenterOffset:F2}" +
                (savedGain != 0 ? $", saved gain {savedGain:F3}" : settings.CenteringGain != 0 ? ", saved gain ignored (Motor Reversed changed or out of range)" : ""));

            var isPitch = string.Equals(_name, "Pitch", StringComparison.OrdinalIgnoreCase);
            var configuredCenteringSpeed = AxisSettings.ConvertCenteringSpeedToActual(settings.SelfCenteringSpeed);
            _isCenteringActive = true;
            if (isPitch)
            {
                SendCenteringSpeed(configuredCenteringSpeed);
            }

            var stopwatch = Stopwatch.StartNew();
            try
            {
                var options = CenteringOptions.ForAxis(settings);
                log($"[{_name}] Approach cruise speed {options.ApproachMaxRpm} RPM (Motor Max Speed)");
                var controller = new CenteringController(_axisMovement, getProSimValue, options, log: m => log($"[{_name}] {m}"));
                // Run entirely on the thread pool: every step does blocking Modbus I/O (and sleeps), which must not
                // run on the UI thread.
                var result = await Task.Run(() => controller.RunAsync(magnitude, savedGain, cancellationToken));

                log($"[{_name}] Centering {result.Outcome} in {stopwatch.ElapsedMilliseconds} ms: center={result.CenterEncoder:F1}, " +
                    $"ProSim={result.FinalProSim:F1}, gain={result.Gain:F3}, moves={result.Moves} ({result.Detail})");

                if (!result.Succeeded)
                    return false;

                var center = result.CenterEncoder;
                _trimBaseCenterOffset = center;
                _centeringPerformed = true;
                _axisVm.Underlying.EncoderCenterOffsetAtHome = center;
                ApplyRuntimeCenterOffset(center);

                SaveCenteringGain(result.Gain, log);

                if (_lastRawTrimValue != 0.0)
                    ScheduleTrimMove(ScaleTrimToPercent(_lastRawTrimValue));

                return true;
            }
            catch (Exception ex)
            {
                log($"[{_name}] Error: {ex.Message}");
                return false;
            }
            finally
            {
                _isCenteringActive = false;
                if (isPitch)
                {
                    var restoredSpeed = _axisVm.Underlying.HydraulicsOn ? configuredCenteringSpeed : 0;
                    SendCenteringSpeed(restoredSpeed);
                }
            }
        }

        /// <summary>
        /// Stores the learned centering gain in memory and in the axis settings file. Only the gain fields are
        /// written to the file, so unsaved edits in an open Axis Setup window are not persisted by this.
        /// </summary>
        private void SaveCenteringGain(double gain, Action<string> log)
        {
            if (gain == 0 || double.IsNaN(gain) || double.IsInfinity(gain)) return;

            var settings = _axisVm.Underlying.Settings;
            settings.CenteringGain = gain;
            settings.CenteringGainReversedMotor = settings.ReversedMotor;

            try
            {
                var onDisk = SettingsService.LoadAxisSettings(_name);
                if (onDisk == null) return;
                onDisk.CenteringGain = gain;
                onDisk.CenteringGainReversedMotor = settings.ReversedMotor;
                SettingsService.SaveAxisSettings(_name, onDisk);
            }
            catch (Exception ex)
            {
                log($"[{_name}] Could not save centering gain: {ex.Message}");
            }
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
                    _axisEncoder.ValueUpdated -= OnEncoderValueUpdated;
            }
            catch { }

            try { CancelReturnToCenter(); } catch { }
            try { StopAutopilotTrackingLoop(); } catch { }


            try
            {
                if (_proSimManager != null)
                {
                    _proSimManager.OnHydraulicsAvailableChanged -= ProSimManager_OnHydraulicsAvailableChanged;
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
