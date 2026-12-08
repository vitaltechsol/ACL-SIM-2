using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using ACL_SIM_2.Models;
using ACL_SIM_2.Services.Testing;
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
        private long _trimRequestSeq;
        private bool _trimMoveLoopRunning;
        private double _trimBaseCenterOffset;
        private double _lastRawTrimValue;
        private volatile bool _centeringPerformed;
        private volatile bool _isCenteringActive;
        private volatile bool _isSimPaused;
        private volatile bool _isReturningToCenter;

        /// <summary>How often the trim loop checks for a new trim value.</summary>
        private const int TRIM_POLL_MS = 100;
        /// <summary>Expected time between trim moves before it has been measured (100 ms poll + sending the move).</summary>
        private const int TRIM_EXPECTED_INTERVAL_MS = 220;
        /// <summary>Drive position smoothing filter (Pn110) while trimming: blends the whole-RPM trim moves.</summary>
        private const int TRIM_DRIVE_FILTER_MS = 500;
        /// <summary>Drive command error at the end of a trim move that gets corrected (fraction of the calibrated travel per side).</summary>
        private const double TRIM_TOLERANCE_TRAVEL = 0.0005;
        /// <summary>Trim assist gate (TrimMath.TrimAssistMayStart): a drive command this far behind the control (~3 units) counts as behind.</summary>
        private const double TRIM_ASSIST_GATE_TRAVEL = 0.0003;
        /// <summary>A control within this fraction of travel (~20 units) of where the last trim left it has not been moved since.</summary>
        private const double TRIM_LEFT_BY_LAST_TRIM_TRAVEL = 0.002;
        private double _trimRestPosition = double.NaN; // control position when the last trim finished (trim loop only)
        private const int STALL_TORQUE_DURATION_MS = 2000;

        // Torque pipeline. _torqueLock is the axis Modbus lock when there is one, so computing and writing torque is one
        // step relative to every other torque update (an older value can never be written after a newer one), and the
        // encoder thread, which already holds that lock, enters it again without waiting.
        private readonly object _torqueLock;
        private double _latestEncoderPosition = double.NaN; // latest raw reading from the encoder thread
        private double _appliedTorqueDisplay = double.NaN;  // last torque decided (display scale), for the UI

        // Trim trace (Roll, Rudder with a drive): every reading around each trim, with the drive torque and command, written
        // to %APPDATA%\ACL-SIM-2\trim-traces; jumps of the control go to the app log (TrimTraceRecorder).
        private readonly TrimTraceRecorder? _trimTrace;
        /// <summary>Movement against the trim direction logged as a jump (fraction of the calibrated travel per side, ~10 units).</summary>
        private const double TRIM_JUMP_WRONG_WAY_TRAVEL = 0.001;
        /// <summary>Speed logged as a jump: this fraction of the travel per second (~0.5 units/ms; a held trim moves ~0.17).</summary>
        private const double TRIM_JUMP_SPEED_TRAVEL_PER_S = 0.05;

        // Speed loop mode (every axis with a drive): P only while the torque limits set the feel (flying, trimming), PI while
        // the motor positions the control or hydraulics are off (WantsProportionalSpeedLoop). Applied right away at those
        // transitions (RequestSpeedLoopUpdate) and checked every SPEED_LOOP_POLL_MS for any other change (e.g. a reconnect).
        private CancellationTokenSource? _speedLoopCts;
        private const int SPEED_LOOP_POLL_MS = 100;
        private readonly object _speedLoopLock = new object();
        private bool? _speedLoopProportional; // last mode written to the drive (null = unknown, write again)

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
            RequestSpeedLoopUpdate(); // PI for positioning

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
                catch
                {
                    // Torque control creation failed, will operate without it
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

                var hasTrim = string.Equals(_name, "Roll", StringComparison.OrdinalIgnoreCase)
                           || string.Equals(_name, "Rudder", StringComparison.OrdinalIgnoreCase);
                if (hasTrim)
                {
                    var settings = axisVm.Underlying.Settings;
                    _trimTrace = new TrimTraceRecorder(_name,
                        wrongWayUnits: TrimMath.TravelUnits(settings, TRIM_JUMP_WRONG_WAY_TRAVEL),
                        fastUnitsPerMs: TrimMath.TravelUnits(settings, TRIM_JUMP_SPEED_TRAVEL_PER_S) / 1000.0,
                        log: m => _logger?.Log(m));
                }

                // Every axis with a drive: the same feel (P-only speed loop while flying), trim or not.
                var speedLoopCts = new CancellationTokenSource();
                _speedLoopCts = speedLoopCts;
                _ = Task.Run(() => RunSpeedLoopModeLoopAsync(speedLoopCts.Token));
            }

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
            ApplyTorque(value);
            if (_trimTrace != null) RecordTrimTrace(_trimTrace, value);
        }

        /// <summary>
        /// Encoder thread, Modbus lock held: adds this reading to the trim trace. The drive torque and deviation are read
        /// (one extra request) only while a trim is traced; between trims the history keeps positions only.
        /// </summary>
        private void RecordTrimTrace(TrimTraceRecorder trace, int value)
        {
            try
            {
                var ms = TrimTraceRecorder.Now;
                int? deviation = null, driveTorque = null;
                if (_torqueControl != null && trace.WantsDriveReadings()
                    && _torqueControl.TryReadDriveTorqueAndDeviation(out var torque, out var rawDeviation))
                {
                    driveTorque = torque;
                    deviation = _axisVm.Underlying.Settings.ReversedMotor ? -rawDeviation : rawDeviation; // app sign, like ReadPosition
                }

                var axis = _axisVm.Underlying;
                trace.AddSample(new TrimTraceSample(ms, value, deviation, driveTorque, axis.EncoderCenterOffset,
                    axis.IsTrimming, axis.EffectiveTrimAssist(Environment.TickCount64), axis.TrimControlHeld,
                    Volatile.Read(ref _appliedTorqueDisplay)));
            }
            catch
            {
                // Tracing must never disturb the torque path.
            }
        }

        /// <summary>
        /// Keeps the speed loop mode up to date (<see cref="UpdateSpeedLoopMode"/>) for changes that do not request it
        /// themselves (e.g. a drive reconnect, the setup window's hydraulics test). Writes to the drive only on a change.
        /// </summary>
        private async Task RunSpeedLoopModeLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested && !_isDisposed)
            {
                try { await Task.Delay(SPEED_LOOP_POLL_MS, ct); }
                catch (OperationCanceledException) { break; }

                try { UpdateSpeedLoopMode(); }
                catch (Exception ex) { Debug.WriteLine($"[{_name}] Speed loop update failed: {ex.Message}"); }
            }
        }

        /// <summary>
        /// Whether the drive's speed loop should be P only (no integral). Measured (trim trace 2026-12-07): with PI, a
        /// control resting 25 units off the drive command at Min Torque made the integral wind up; when the next trim
        /// raised the torque the drive kept pushing the old way ~500 ms at its full limit (598-unit jerk) although the
        /// command was already far the other way. P only cannot store that push. It does not close the last units against
        /// friction, which only matters while the motor positions the control: before the first centering, centering,
        /// autopilot (and its moving torque), return to trim and the position test keep PI. So does hydraulics off: Pitch
        /// then sets the motor speed limit (Pn051) to 0 to jam the column, and only the integral holds it rigid (P only
        /// would let it creep under a steady push like a damper). All axes, trim or not, so they feel the same.
        /// </summary>
        public static bool WantsProportionalSpeedLoop(bool centeringPerformed, bool centering, bool positionTest,
            bool returningToCenter, bool autopilotOn, bool motorIsMoving, bool isTrimming, bool hydraulicsOn)
            => centeringPerformed && hydraulicsOn && !centering && !positionTest && !returningToCenter && !autopilotOn
               && !(motorIsMoving && !isTrimming);

        /// <summary>Writes the speed loop mode (<see cref="WantsProportionalSpeedLoop"/>) to the drive when it changed.</summary>
        private void UpdateSpeedLoopMode()
        {
            if (_speedLoopCts == null || _isDisposed) return; // axes with a drive only
            lock (_speedLoopLock)
            {
                if (!_axisMovement.IsAvailable)
                {
                    _speedLoopProportional = null; // after a reconnect the drive may be back to its default
                    return;
                }

                var axis = _axisVm.Underlying;
                var proportional = WantsProportionalSpeedLoop(_centeringPerformed, _isCenteringActive, _isPositionTestActive,
                    _isReturningToCenter, axis.AutopilotOn, axis.MotorIsMoving, axis.IsTrimming, axis.HydraulicsOn);
                if (_speedLoopProportional == proportional) return;
                if (!_axisMovement.SetProportionalControl(proportional)) return; // retried on the next pass

                _speedLoopProportional = proportional;
                var message = proportional
                    ? "Speed loop: P only (torque limits set the feel; no stored push)"
                    : axis.HydraulicsOn ? "Speed loop: PI (the motor positions the control)" : "Speed loop: PI (hydraulics off: held rigid)";
                _logger?.Log($"[{_name}] {message}");
                _trimTrace?.AddEvent(TrimTraceRecorder.Now, message);
            }
        }

        /// <summary>A transition that changes who owns the motor: switch the speed loop now instead of at the next poll.</summary>
        private void RequestSpeedLoopUpdate()
        {
            if (_speedLoopCts == null) return;
            _ = Task.Run(() =>
            {
                try { UpdateSpeedLoopMode(); }
                catch (Exception ex) { Debug.WriteLine($"[{_name}] Speed loop update failed: {ex.Message}"); }
            });
        }

        /// <summary>Trim loop: an app log line that also goes into the trim trace.</summary>
        private void TrimLog(string message)
        {
            _logger?.Log($"[{_name}] {message}");
            _trimTrace?.AddEvent(TrimTraceRecorder.Now, message);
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
                RequestSpeedLoopUpdate(); // PI while hydraulics are off (held rigid), P only again when they are back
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
                    RequestSpeedLoopUpdate(); // PI while the autopilot positions the control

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

            _axisVm.Underlying.ActivateStallTorque(Environment.TickCount64 + STALL_TORQUE_DURATION_MS);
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
                _trimRequestSeq++;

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

        /// <summary>True while something else owns the motor and trim moves must not be issued.</summary>
        private bool IsTrimMoveBlocked =>
            _isDisposed || _axisVm.Underlying.CalibrationMode || _axisVm.Underlying.AutopilotOn || _isReturningToCenter;

        /// <summary>
        /// Follows the ProSim trim (latest value wins). Measured on hardware:
        /// <list type="bullet">
        /// <item>One relative move per new trim value (about every 210 ms), at the speed that makes it last until the next one
        ///       (a held trim needs about 1 RPM). A fixed 8 RPM finished each step in ~30 ms and then stood still.</item>
        /// <item>The drive's position smoothing filter blends those whole-RPM moves while trimming.</item>
        /// <item>Moves are sized from where the issued moves end, not from the drive's current command, which lags while
        ///       moves and the filter are still running (that would add the distance twice).</item>
        /// <item>The trim assist (Trim Torque near the trim center) ramps in and out over 500 ms instead of switching, so the
        ///       torque limit never jumps. Once the trim has stopped changing and the issued moves have run, it fades back to
        ///       Min Torque. That is decided from the trim and the moves only, never from where the control is, so a hand
        ///       moving the control right after a trim cannot keep the torque up.</item>
        /// <item>When a trim starts or reverses, the assist waits while the drive command is still behind the control
        ///       (<see cref="TrimMath.TrimAssistMayStart"/>): more torque then would pull the control the wrong way, toward
        ///       the command. Once it started, the trim settles no earlier than when it has fully ramped up, so a short trim
        ///       still gets it.</item>
        /// </list>
        /// </summary>
        private async Task RunTrimMoveLoopAsync()
        {
            var axis = _axisVm.Underlying;
            var servo = _axisMovement.IsAvailable;
            // Scales with the calibrated travel, so it means the same on any gearing.
            var toleranceUnits = TrimMath.TravelUnits(axis.Settings, TRIM_TOLERANCE_TRAVEL);
            var gateUnits = TrimMath.TravelUnits(axis.Settings, TRIM_ASSIST_GATE_TRAVEL);
            var gateDirection = 0;                // trim direction the assist gate is set up for (0 = no move yet)
            var assistGateOpen = false;           // the assist may ramp up
            var gateStartTick = 0L;               // when the trim started / reversed
            var assistFullTick = 0L;              // when the assist is fully up after the gate opened
            var applied = double.NaN;   // trim percent last sent to the motor
            var target = double.NaN;    // its trim center (encoder units)
            var issuedEnd = double.NaN; // where the drive command ends once the issued moves have run
            var movesDoneTick = 0L;     // when the issued pulses should be finished
            var lastSendTick = 0L;
            double intervalMs = TRIM_EXPECTED_INTERVAL_MS;
            long consumedSeq;
            var released = false;
            IDisposable? filter = null;

            lock (_trimCommandLock) consumedSeq = _trimRequestSeq;

            bool TrimChanged()
            {
                lock (_trimCommandLock)
                    return double.IsNaN(applied) || Math.Abs(_pendingTrimPercent - applied) > 0.01;
            }

            // Waits up to maxMs while keepWaiting() holds; false when the trim changed or trimming must stop.
            async Task<bool> WaitAsync(long maxMs, Func<bool> keepWaiting, Action? eachStep = null)
            {
                var end = Environment.TickCount64 + maxMs;
                while (Environment.TickCount64 < end && keepWaiting())
                {
                    await Task.Delay(20);
                    if (IsTrimMoveBlocked || TrimChanged()) return false;
                    eachStep?.Invoke();
                }
                return true;
            }

            void MoveToLatestTrim()
            {
                lock (_trimCommandLock)
                {
                    applied = _pendingTrimPercent;
                    consumedSeq = _trimRequestSeq;
                }
                // Always from the ORIGINAL base center, never from the current encoder.
                var previousCenter = axis.EncoderCenterOffset;
                target = _trimBaseCenterOffset + ConvertTrimPercentToEncoderOffset(applied);
                // Which way the trim center moves: a control ahead of it is held by hand (Axis.NoteTrimControlPosition).
                var moveDirection = Math.Abs(target - previousCenter) > 0.5 ? Math.Sign(target - previousCenter) : 0;
                if (moveDirection != 0)
                    axis.TrimDirection = moveDirection;
                // A trim that starts or reverses waits until the drive command is no longer behind the control before
                // the assist rises (TrimMath.TrimAssistMayStart).
                if (moveDirection != 0 && moveDirection != gateDirection)
                {
                    // A reversal within this trim: the control lagging behind the old direction is now "ahead" of the new
                    // one. That is the motor's lag, not a hand: held detection arms once the trim center has reached it.
                    if (gateDirection != 0 && !axis.TrimControlHeld)
                        axis.TrimHeldDetectionArmed = false;
                    CloseAssistGate(moveDirection);
                }
                if (moveDirection != 0)
                    _trimTrace?.SetDirection(moveDirection, TrimTraceRecorder.Now); // jumps measured from here
                ApplyRuntimeCenterOffset(target);
                _ = UpdateTorqueAsync();

                var units = double.IsNaN(issuedEnd) ? 0 : (int)Math.Round(target - issuedEnd);
                if (units == 0) return;

                var now = Environment.TickCount64;
                if (lastSendTick > 0)
                    intervalMs = 0.7 * intervalMs + 0.3 * Math.Clamp(now - lastSendTick, 50, 1000);
                var rpm = TrimRpmFor(units, intervalMs, axis.Settings.MotorSpeedRpm);
                _axisMovement.MoveRelative(units, rpm);
                issuedEnd += units;
                lastSendTick = now;
                movesDoneTick = Math.Max(now, movesDoneTick) + (long)Math.Ceiling(Math.Abs(units) / (rpm * AxisMovement.UnitsPerMsAtOneRpm));
                TrimLog($"Trim move {units} @ {rpm} RPM (interval {intervalMs:F0} ms)");
            }

            void CloseAssistGate(int direction)
            {
                var now = Environment.TickCount64;
                gateDirection = direction;
                // Already fully up (a reversal while the motor moves the control): no rise left that could release anything.
                if (assistGateOpen && axis.TrimAssistLevel(now) >= 0.99) return;
                assistGateOpen = false;
                gateStartTick = now;
                axis.SetTrimAssist(axis.TrimAssistLevel(now), now); // hold it where it is (normally Min Torque)
            }

            // Opens the assist gate once the drive command is no longer behind the control (TrimMath.TrimAssistMayStart).
            void UpdateAssistGate()
            {
                if (assistGateOpen || gateDirection == 0) return;
                if (servo)
                {
                    try
                    {
                        var snap = _axisMovement.ReadPosition();
                        if (!TrimMath.TrimAssistMayStart(gateDirection, snap.Command, snap.Feedback, gateUnits)) return;
                    }
                    catch
                    {
                        // Drive not readable: nothing to wait for that we could see, start as without a drive.
                    }
                }

                var now = Environment.TickCount64;
                assistGateOpen = true;
                assistFullTick = now + TorqueMath.TrimAssistFadeMs;
                axis.SetTrimAssist(1.0, now);
                _ = UpdateTorqueAsync();
                if (servo && now - gateStartTick > TRIM_POLL_MS)
                    TrimLog($"Trim assist ramps up {now - gateStartTick} ms after the trim started (the drive command has passed the control)");
            }

            // The trim is settled when the issued moves (and the drive filter) have run and, if the assist started, it has
            // fully ramped up, so even a short trim gets Trim Torque. Time-based only, never from where the control is.
            long SettledTick()
            {
                var settled = TrimMovesSettledTick(movesDoneTick);
                return assistGateOpen ? Math.Max(settled, assistFullTick) : settled;
            }

            axis.TrimControlHeld = false;
            // A control still where the last trim left it (it stopped short) is not held by hand, even if the new trim
            // finds it "ahead": held detection arms once the trim center has reached it. One moved since may be a hand.
            var startPosition = LatestEncoderPosition;
            var leftByLastTrim = !double.IsNaN(_trimRestPosition)
                && Math.Abs(startPosition - _trimRestPosition) <= TrimMath.TravelUnits(axis.Settings, TRIM_LEFT_BY_LAST_TRIM_TRAVEL);
            axis.TrimHeldDetectionArmed = !leftByLastTrim;
            axis.IsTrimming = true;
            _trimTrace?.BeginTrim(TrimTraceRecorder.Now);
            if (leftByLastTrim && Math.Abs(startPosition - axis.EncoderCenterOffset) > TrimMath.TravelUnits(axis.Settings, TRIM_TOLERANCE_TRAVEL))
                TrimLog($"Trim: control at {startPosition:F0} is where the last trim left it ({startPosition - axis.EncoderCenterOffset:+0;-0} from the trim center): " +
                        "not counted as held by hand");

            try
            {
                if (servo)
                {
                    filter = _axisMovement.UseAccelRamp(TRIM_DRIVE_FILTER_MS);
                    var start = _axisMovement.ReadPosition();
                    issuedEnd = start.Command;
                    var driveTorque = _torqueControl != null && _torqueControl.TryReadDriveTorqueAndDeviation(out var t, out _) ? $"{t:+0;-0;0} %" : "?";
                    // The state the trim starts from: a gap between the drive command and the control is what jerked.
                    TrimLog($"Trim start: encoder {start.Feedback:F0}, drive command {start.Command:F0} (gap {start.Deviation:+0;-0;0}), " +
                            $"trim center {axis.EncoderCenterOffset:F0}, torque limit {Volatile.Read(ref _appliedTorqueDisplay):F1} %, drive torque {driveTorque}");
                }

                while (!IsTrimMoveBlocked)
                {
                    if (_isSimPaused)
                    {
                        // SetSimPaused stopped the drive part-way: once unpaused, start again from where its command is.
                        while (_isSimPaused && !IsTrimMoveBlocked) await Task.Delay(TRIM_POLL_MS);
                        await Task.Delay(TRIM_DRIVE_FILTER_MS);
                        if (servo) issuedEnd = _axisMovement.ReadPosition().Command;
                        applied = double.NaN;
                        continue;
                    }

                    // ---- Follow the trim: one move per new value ----
                    if (TrimChanged()) MoveToLatestTrim();
                    UpdateAssistGate();
                    if (assistGateOpen) axis.SetTrimAssist(1.0, Environment.TickCount64); // (again) after a fade-out
                    await Task.Delay(TRIM_POLL_MS);
                    UpdateAssistGate();
                    // A control ahead of the moving trim center is held by hand: no assist for it (Axis.TrimControlHeld).
                    var wasHeld = axis.TrimControlHeld;
                    axis.NoteTrimControlPosition(LatestEncoderPosition);
                    if (!wasHeld && axis.TrimControlHeld)
                        TrimLog($"Trim: control at {LatestEncoderPosition:F0} is ahead of the trim center {axis.EncoderCenterOffset:F0}: " +
                                "counted as held by hand, no Trim Torque for the rest of this trim");
                    if (TrimChanged() || _isSimPaused) continue;

                    // ---- The trim stopped: let the last move, the drive filter and the assist ramp finish ----
                    if (!await WaitAsync(10_000, () => Environment.TickCount64 < SettledTick(), UpdateAssistGate)) continue;

                    // ---- Make sure the drive holds exactly the trim center (a safety net; normally already there) ----
                    if (servo)
                    {
                        var command = _axisMovement.ReadPosition().Command;
                        var error = (int)Math.Round(target - command);
                        if (Math.Abs(error) > toleranceUnits)
                        {
                            TrimLog($"Trim: drive command {command:F0} is {error} from the trim center {target:F0}, correcting");
                            _axisMovement.MoveRelative(error, 1);
                            issuedEnd = target;
                            movesDoneTick = Environment.TickCount64 + (long)Math.Ceiling(Math.Abs(error) / AxisMovement.UnitsPerMsAtOneRpm);
                            continue;
                        }
                    }

                    // ---- Trim done: fade the assist out, back to Min Torque ----
                    // Decided from the trim and the issued moves only, never from where the control is: a hand moving
                    // the control right after a trim must not keep the torque up.
                    axis.SetTrimAssist(0.0, Environment.TickCount64);
                    _trimTrace?.AddEvent(TrimTraceRecorder.Now, "trim settled: assist fading out");
                    if (!await WaitAsync(TorqueMath.TrimAssistFadeMs, () => true)) continue;

                    lock (_trimCommandLock)
                    {
                        if (Math.Abs(_pendingTrimPercent - applied) <= 0.01)
                        {
                            _trimMoveLoopRunning = false;
                            axis.IsTrimming = false;
                            released = true;
                        }
                    }
                    if (released) break;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[{_name}] Trim move failed: {ex.Message}");
            }
            finally
            {
                filter?.Dispose();
                // Before a possible restart below, whose BeginTrim then carries the same trace on.
                _trimTrace?.EndTrim(TrimTraceRecorder.Now);
                _trimRestPosition = LatestEncoderPosition; // where this trim left the control

                if (!released)
                {
                    var shouldRestart = false;
                    lock (_trimCommandLock)
                    {
                        // A trim value that arrived while this loop was exiting must not be lost.
                        if (!IsTrimMoveBlocked && _trimRequestSeq != consumedSeq)
                        {
                            shouldRestart = true;
                        }
                        else
                        {
                            _trimMoveLoopRunning = false;
                            axis.IsTrimming = false;
                        }
                    }

                    if (shouldRestart)
                        _ = Task.Run(RunTrimMoveLoopAsync);
                    else
                        axis.SetTrimAssist(0.0, Environment.TickCount64); // interrupted: never leave the assist up
                }

                _ = UpdateTorqueAsync();
            }
        }

        /// <summary>When the issued trim moves, including the drive's smoothing filter, have run (the trim is then settled).</summary>
        public static long TrimMovesSettledTick(long movesDoneTick) => movesDoneTick + TRIM_DRIVE_FILTER_MS + 50;

        /// <summary>Test hook: as if Center Controls had found the center at <paramref name="center"/> (trim moves are then allowed).</summary>
        internal void SetCenteredForTests(double center)
        {
            _trimBaseCenterOffset = center;
            _centeringPerformed = true;
            ApplyRuntimeCenterOffset(center);
        }

        /// <summary>Test hook: a ProSim trim value, as if received from the simulator.</summary>
        internal void ReceiveTrimForTests(double rawTrim)
            => ProSimManager_OnTrimChanged(this, new DataRefValueChangedEventArgs("trim", rawTrim));

        /// <summary>
        /// Whole RPM (1..max) at which <paramref name="units"/> take about <paramref name="intervalMs"/>, so a move lasts
        /// until the next one is expected instead of sprinting and stopping.
        /// </summary>
        public static int TrimRpmFor(int units, double intervalMs, int maxRpm)
        {
            var rpm = Math.Abs(units) / (Math.Max(1, intervalMs) * AxisMovement.UnitsPerMsAtOneRpm);
            return (int)Math.Clamp(Math.Round(rpm), 1, Math.Max(1, maxRpm));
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

            // Register 370 (Dn02) reports the average torque the drive puts out, in percent. Not readable: check next time.
            if (!_torqueControl.TryReadDriveTorqueAndDeviation(out var rawTorque, out _)) return;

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
                RequestSpeedLoopUpdate(); // PI for the return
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
                    RequestSpeedLoopUpdate(); // back to P only

                    if (_centeringPerformed && _lastRawTrimValue != usedRawTrim)
                        ScheduleTrimMove(ScaleTrimToPercent(_lastRawTrimValue));
                }
            }
        }

        /// <summary>
        /// Decides the torque for <paramref name="encoderPosition"/> (one rule set, <see cref="Axis.ComputeTorque"/>)
        /// and writes it to the drive. <see cref="AxisTorqueControl.SetTorqueBoth"/> skips the write when the drive
        /// already holds the value. Runs under the Modbus lock: called directly by the encoder thread after every
        /// read, and by <see cref="UpdateTorqueAsync"/> when the axis state changes between reads.
        /// </summary>
        private void ApplyTorque(double encoderPosition)
        {
            if (_isDisposed) return;

            lock (_torqueLock)
            {
                var result = _axisVm.Underlying.ComputeTorque(encoderPosition, Environment.TickCount64);
                var display = result.Mode == TorqueMode.Moving
                    ? ApplyAutopilotTorqueRamp(result.DisplayPercent)
                    : result.DisplayPercent;
                Volatile.Write(ref _appliedTorqueDisplay, display);

                if (_torqueControl == null) return;

                // Same value in both registers: the drive applies the forward limit when pushed one way and the
                // backward limit the other way, so the position-based resistance acts in both directions.
                var registerValue = TorqueMath.ToRegisterValue(display);
                try
                {
                    _torqueControl.SetTorqueBoth(registerValue, registerValue);
                }
                catch
                {
                    // Write failed; the next encoder reading writes again.
                }
            }
        }

        /// <summary>
        /// When the autopilot has just engaged, ramps the moving torque from the torque felt before engagement
        /// to <paramref name="movingTorque"/> over AUTOPILOT_TORQUE_RAMP_MS.
        /// </summary>
        private double ApplyAutopilotTorqueRamp(double movingTorque)
        {
            var rampStart = _autopilotTorqueRampStartTick;
            if (!_axisVm.Underlying.AutopilotOn || rampStart == 0) return movingTorque;

            var elapsed = Environment.TickCount64 - rampStart;
            if (elapsed >= AUTOPILOT_TORQUE_RAMP_MS) return movingTorque;

            var t = Math.Max(0.0, (double)elapsed / AUTOPILOT_TORQUE_RAMP_MS);
            return _autopilotTorqueRampFromTorque + t * (movingTorque - _autopilotTorqueRampFromTorque);
        }

        /// <summary>Latest raw encoder reading, or the view-model position before the first reading (or without an encoder).</summary>
        private double LatestEncoderPosition
        {
            get
            {
                var position = Volatile.Read(ref _latestEncoderPosition);
                return double.IsNaN(position) ? _axisVm.EncoderPosition : position;
            }
        }

        /// <summary>UI thread: shows the torque last applied to the drive.</summary>
        private void PublishTorqueDisplay()
        {
            var display = Volatile.Read(ref _appliedTorqueDisplay);
            if (!double.IsNaN(display))
                _axisVm.CurrentTorque = display; // raises PropertyChanged only when the value changed
        }

        /// <summary>
        /// Re-applies torque right away after a state change (hydraulics, calibration, moving, trim, airspeed, stall)
        /// instead of waiting for the next encoder reading, then refreshes the torque display on the UI thread.
        /// </summary>
        private Task UpdateTorqueAsync()
        {
            if (_isDisposed) return Task.CompletedTask;

            return Task.Run(() =>
            {
                try { ApplyTorque(LatestEncoderPosition); } catch { }

                System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
                {
                    _axisVm.Underlying.RecalculateTorqueTarget();
                    PublishTorqueDisplay();
                    _axisVm.NotifyPropertyChanged(nameof(AxisViewModel.AirspeedAdditionalTorqueAppliedPercent));
                    _axisVm.NotifyPropertyChanged(nameof(AxisViewModel.Torque));
                    _axisVm.NotifyPropertyChanged(nameof(AxisViewModel.TorqueNormalized));
                    _axisVm.NotifyPropertyChanged(nameof(AxisViewModel.IsActive));
                });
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
            RequestSpeedLoopUpdate(); // PI for the test moves
        }

        /// <summary>
        /// Lifts the position-test suspension so the autopilot loop can restart
        /// normally on the next ProSim autopilot-on event.
        /// </summary>
        public void ResumeAfterPositionTest()
        {
            _isPositionTestActive = false;
            RequestSpeedLoopUpdate();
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
            // PI before the first centering move (centering needs the integral to land exactly).
            await Task.Run(UpdateSpeedLoopMode);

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
                _axisVm.Underlying.ResetTrimAssist();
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
                RequestSpeedLoopUpdate(); // P only again once centered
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
