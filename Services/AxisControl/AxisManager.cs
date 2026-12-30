using System.Diagnostics;
using ACL_SIM_2.Models;
using ACL_SIM_2.Services.Diagnostics;
using ACL_SIM_2.Services.Hardware;
using ACL_SIM_2.Services.Infrastructure;
using ACL_SIM_2.Services.Simulator;
using EasyModbus;

namespace ACL_SIM_2.Services.AxisControl;

/// <summary>
/// Manages axis torque and position control.
/// Calculates torque based on encoder position relative to center.
/// Torque increases as encoder moves away from center (min at center, max at limits).
/// Works on the <see cref="Axis"/> model only; what the UI shows is reported through <see cref="IAxisObserver"/>.
/// </summary>
public partial class AxisManager : IDisposable
{
    private readonly Axis _axis;
    private readonly IAxisObserver? _observer;
    private readonly AxisTorqueControl? _torqueControl;
    private readonly AxisMovement _axisMovement;
    private readonly IAircraftManager? _simulator;
    private readonly IAppLogger? _logger;
    private readonly ISettingsService? _settingsService;
    private readonly string _name;
    private bool _isDisposed;
    private volatile bool _centeringPerformed; // also in the model (Axis.Centered) for the UI: SetCentered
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

    /// <param name="observer">Receives what the UI shows (the axis view model); null without a UI (tests).</param>
    /// <param name="settingsService">Where the learned centering gain is saved; null keeps it in memory only (tests).</param>
    public AxisManager(string name, Axis axis, IAxisObserver? observer, ModbusClient? modbusClient, object? modbusLock,
        IAircraftManager? simulator, IAppLogger? logger, AxisEncoder? axisEncoder = null, ISettingsService? settingsService = null,
        bool recordTraces = false)
    {
        _name = name ?? throw new ArgumentNullException(nameof(name));
        _axis = axis ?? throw new ArgumentNullException(nameof(axis));
        _observer = observer;
        _simulator = simulator;
        _logger = logger;
        _settingsService = settingsService;
        _controlInput = ControlInputFor(name);
        _trimBaseCenterOffset = _axis.EncoderCenterOffset;
        SetCentered(false); // each connection gets a new manager: center again
        _torqueLock = modbusLock ?? new object();

        // Create torque control if ModbusClient is provided
        if (modbusClient != null && !string.IsNullOrWhiteSpace(axis.Settings.RS485Ip))
        {
            try
            {
                if (modbusLock != null)
                {
                    _torqueControl = new AxisTorqueControl(
                        enabled: axis.Settings.Enabled,
                        driverId: axis.Settings.DriverId,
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
        _axisMovement = new AxisMovement(axis, modbusClient, () => ApplyTorque(LatestEncoderPosition), modbusLock, _logger, axisEncoder);
        _returnController = new ReturnToCenterController(_axisMovement, new ReturnToCenterOptions { Rpm = RETURN_TO_CENTER_RPM });

        // Torque is computed and written on the encoder thread right after each read (ReadHandler);
        // the UI is updated separately (ValueUpdated), so a busy UI never delays the torque.
        if (axisEncoder != null)
        {
            _axisEncoder = axisEncoder;
            _axisEncoder.ReadHandler = OnEncoderRead;
            _axisEncoder.ValueUpdated += OnEncoderValueUpdated;
            _axisEncoder.ErrorOccurred += OnEncoderError;

            // Every axis with a drive, only if asked (Settings, Record diagnostic traces): trims (Roll, Rudder) and
            // hydraulic power changes (all) are traced. Recording works on every encoder reading, and a running trace
            // reads the drive once more per reading (half the torque update rate).
            var settings = axis.Settings;
            if (recordTraces)
                _trimTrace = new TrimTraceRecorder(_name,
                    wrongWayUnits: TrimMath.TravelUnits(settings, TRIM_JUMP_WRONG_WAY_TRAVEL),
                    fastUnitsPerMs: TrimMath.TravelUnits(settings, TRIM_JUMP_SPEED_TRAVEL_PER_S) / 1000.0,
                    log: m => _logger?.Log(m));

            // Every axis with a drive: the same feel (P-only speed loop while flying), trim or not.
            _speedLoop = new SpeedLoopController(new SpeedLoopDrive(this), axis, WantsProportionalSpeedLoop,
                () => LatestEncoderPosition, () => AppliedTorqueDisplay, TraceLog, _trimTrace);
            var speedLoopCts = new CancellationTokenSource();
            _speedLoopCts = speedLoopCts;
            _ = Task.Run(() => RunSpeedLoopModeLoopAsync(speedLoopCts.Token));
        }

        // Trim (Roll, Rudder): after the trace recorder exists, before ProSim can send a trim.
        _trim = new TrimMoveController(_axisMovement, _axis, new TrimHost(this), TraceLog, _trimTrace);

        // Subscribe to ProSim hydraulics changes
        if (_simulator != null)
        {
            _simulator.OnHydraulicsChanged += Simulator_OnHydraulicsChanged;
            _simulator.OnPauseChanged += Simulator_OnPauseChanged;
            _simulator.OnConnectionStateChanged += Simulator_OnConnectionLost;

            // Subscribe to ProSim autopilot command changes (Pitch and Roll only)
            if (string.Equals(_name, "Pitch", StringComparison.OrdinalIgnoreCase))
            {
                _simulator.OnPitchCmdChanged += Simulator_OnAutopilotChanged;
                _simulator.OnElevatorChanged += Simulator_OnFlightControlChanged;
                _simulator.OnSpeedIasChanged += Simulator_OnSpeedIasChanged;
                _simulator.OnIsStallingChanged += Simulator_OnIsStallingChanged;
                _axis.AirspeedIas = _simulator.SpeedIas;
                _simulator.OnConnectionStateChanged += Simulator_OnConnectionStateChanged;
                RefreshStallFeel(connected: true); // a stick shaker may already be running
            }
            else if (string.Equals(_name, "Roll", StringComparison.OrdinalIgnoreCase))
            {
                _simulator.OnRollCmdChanged += Simulator_OnAutopilotChanged;
                _simulator.OnAileronRightChanged += Simulator_OnFlightControlChanged;
                _simulator.OnTrimAileronChanged += Simulator_OnTrimChanged;
            }
            else if (string.Equals(_name, "Rudder", StringComparison.OrdinalIgnoreCase))
            {
                _simulator.OnTrimRudderChanged += Simulator_OnTrimChanged;
            }

            RefreshHydraulics(); // ProSim may already be connected

            if (axis.Settings.SendPositionToSimulator)
                _logger?.Log($"[{_name}] Sends its position to {_simulator.SimulatorName} once centered (Center Controls, on the left hard stop), or once a centering has failed");
        }
    }

    /// <summary>
    /// Encoder thread, Modbus lock held, right after each read: compute the torque for this position and write it
    /// (the write is skipped when the drive already has that value). This is the fast path that sets the feel.
    /// </summary>
    private void OnEncoderRead(int value)
    {
        Volatile.Write(ref _latestEncoderPosition, value);
        _axis.NoteEncoderReading(value, Axis.StopwatchMs); // control speed, for turn damping
        ApplyTorque(value);
        if (_trimTrace != null) RecordTrimTrace(_trimTrace, value);
        SendPositionToSimulator(value);
    }

    /// <summary>
    /// Receives encoder value updates from <see cref="AxisEncoder.ValueUpdated"/> (outside the Modbus lock) and passes
    /// the position and the torque already applied to the UI (<see cref="IAxisObserver.EncoderReading"/>, which also
    /// updates <see cref="Axis.EncoderPosition"/> on the UI thread).
    /// </summary>
    private void OnEncoderValueUpdated(int value)
    {
        // The drive answers: send the drive parameters if it has not got them yet (not on the encoder thread's time).
        if (_driveParametersPending)
        {
            _driveParametersPending = false;
            _ = Task.Run(SendDriveParameters);
        }

        try { _observer?.EncoderReading(value, AppliedTorqueDisplay); }
        catch { /* the UI must never stop the encoder */ }
    }

    // Pn051 and Pn192 are written when the drive first answers, and again after any connection failure, lost link or
    // read error (the drive or the gateway may have restarted with its stored values). Writing them when the axis is
    // created did nothing: the Modbus client connects only later, in the encoder's read loop.
    private volatile bool _driveParametersPending = true;

    private void OnEncoderError(string message) => _driveParametersPending = true;

    /// <summary>
    /// Writes the drive parameters this app sets: the centering speed (Pn051, <see cref="ApplyCenteringSpeed"/>: the
    /// speed needed now, retried on its own) and Motor Response (Pn192). Pending again when Pn192 did not reach the drive.
    /// </summary>
    private void SendDriveParameters()
    {
        if (_isDisposed) return;
        try
        {
            ApplyCenteringSpeed();
            var gain = AxisSettings.ConvertMotorResponseToActual(_axis.Settings.MotorResponse);
            if (SendMotorResponse(gain))
                _logger?.Log($"[{_name}] Drive parameters sent: centering speed (Pn051), Motor Response (Pn192 = {gain})");
            else
                _driveParametersPending = true; // tried again at the next reading
        }
        catch (Exception ex)
        {
            _driveParametersPending = true;
            _logger?.Log($"[{_name}] Sending drive parameters failed: {ex.Message}");
        }
    }

    /// <summary>
    /// A control position that does not come from an encoder (no drive attached: tests). Updates the axis model and,
    /// without an encoder (whose thread applies the torque on every reading), re-applies the torque.
    /// </summary>
    public void UpdateEncoderPosition(double value)
    {
        if (_axis.EncoderPosition != value) _axis.UpdateFromEncoder(value);
        if (_axisEncoder == null) _ = UpdateTorqueAsync();
    }

    private void Simulator_OnPauseChanged(object? sender, DataRefValueChangedEventArgs e)
    {
        SetSimPaused(e.Value != 0);
    }

    private void ApplyRuntimeCenterOffset(double encoderCenterOffset)
    {
        _axis.EncoderCenterOffset = encoderCenterOffset;
        _observer?.StateChanged(AxisStateChange.CenterOffset);
    }

    public void ApplyMotionTuningPreview()
    {
        if (_isDisposed) return;

        try
        {
            if (_axis.MotorIsMoving)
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
    /// <returns>False when the value did not reach the drive (write failed or drive disconnected).</returns>
    public bool SendMotorResponse(int gain)
    {
        if (_isDisposed || _torqueControl == null) return true; // no drive: nothing to write
        try
        {
            return _torqueControl.SetMotorResponse(gain);
        }
        catch (Exception ex)
        {
            _logger?.Log($"[{_name}] Could not write Motor Response (Pn192 = {gain}) to the drive: {ex.Message}");
            return false;
        }
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;

        try
        {
            if (_axisEncoder != null)
            {
                _axisEncoder.ReadHandler = null;
                _axisEncoder.ValueUpdated -= OnEncoderValueUpdated;
                _axisEncoder.ErrorOccurred -= OnEncoderError;
            }
        }
        catch { }

        try { CancelReturnToCenter(); } catch { }
        try { StopAutopilotTrackingLoop(); } catch { }
        try { CancelPositionTestLoop(); } catch { }
        try { _speedLoopCts?.Cancel(); } catch { }
        try { _speedLoop?.Close(); } catch { } // never leave the motor switched off (an override just now)


        try
        {
            if (_simulator != null)
            {
                _simulator.OnHydraulicsChanged -= Simulator_OnHydraulicsChanged;
                _simulator.OnPauseChanged -= Simulator_OnPauseChanged;
                _simulator.OnConnectionStateChanged -= Simulator_OnConnectionLost;

                if (string.Equals(_name, "Pitch", StringComparison.OrdinalIgnoreCase))
                {
                    _simulator.OnPitchCmdChanged -= Simulator_OnAutopilotChanged;
                    _simulator.OnElevatorChanged -= Simulator_OnFlightControlChanged;
                    _simulator.OnSpeedIasChanged -= Simulator_OnSpeedIasChanged;
                    _simulator.OnIsStallingChanged -= Simulator_OnIsStallingChanged;
                    _simulator.OnConnectionStateChanged -= Simulator_OnConnectionStateChanged;
                }
                else if (string.Equals(_name, "Roll", StringComparison.OrdinalIgnoreCase))
                {
                    _simulator.OnRollCmdChanged -= Simulator_OnAutopilotChanged;
                    _simulator.OnAileronRightChanged -= Simulator_OnFlightControlChanged;
                    _simulator.OnTrimAileronChanged -= Simulator_OnTrimChanged;
                }
                else if (string.Equals(_name, "Rudder", StringComparison.OrdinalIgnoreCase))
                {
                    _simulator.OnTrimRudderChanged -= Simulator_OnTrimChanged;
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
