using ACL_SIM_2.Services.AxisControl;
using ACL_SIM_2.Services.Hardware;

namespace ACL_SIM_2.Models;

// Dynamic axis state and basic calculations.
public class Axis
{
    public string Name { get; }
    public AxisSettings Settings { get; }

    // Dynamic values
    public double EncoderPosition { get; set; } // raw encoder units
    public double AxisPosition { get; set; } // simulator axis position (degrees)
    public bool AutopilotOn { get; set; }
    public double AutopilotTarget { get; set; }
    public bool CalibrationMode { get; set; }

    /// <summary>
    /// A centering has found this axis's center since its drive connected (set by the AxisManager; a new one, at each
    /// connection, starts without). Until then trim, the position sent to the simulator and the return to trim do not run.
    /// </summary>
    public bool Centered { get; set; }

    // Hydraulic power reaching this control, 0 (none) .. 1 (full) (HydraulicsMath). It ramps
    // (HydraulicsMath.Ramp) at the speed of the lower display's pressure gauge, so the torque follows the
    // indicated pressure and never steps between the normal feel and Hydraulic Off Torque.
    private readonly object _hydraulicLock = new object();
    private double _hydraulicFrom = 1.0;
    private double _hydraulicTo = 1.0;
    private long _hydraulicStartTick;
    private bool _hydraulicsOn = true;

    /// <summary>
    /// Whether the control counts as hydraulically powered (with hysteresis, <see cref="HydraulicsMath.Powered"/>),
    /// from the ramping level, like the pressure on the lower display, not ProSim's raw value. Unpowered: no trim,
    /// and Pitch / Rudder stop self-centering. Updated by <see cref="UpdateHydraulicsOn"/>.
    /// </summary>
    public bool HydraulicsOn => Volatile.Read(ref _hydraulicsOn);

    /// <summary>The power level the ramp is heading to (0..1).</summary>
    public double HydraulicPowerTarget
    {
        get { lock (_hydraulicLock) return _hydraulicTo; }
    }

    /// <summary>
    /// Starts ramping the hydraulic power from its current level to <paramref name="level"/> (0..1). Setting the
    /// level it is already heading to changes nothing. <paramref name="immediate"/> jumps there at once and updates
    /// <see cref="HydraulicsOn"/> (only for an axis without a drive: it steps the torque).
    /// </summary>
    public void SetHydraulicPower(double level, long nowTick, bool immediate = false)
    {
        level = HydraulicsMath.Clamp01(level);
        lock (_hydraulicLock)
        {
            if (level == _hydraulicTo && !immediate) return;
            _hydraulicFrom = immediate ? level : HydraulicLevelAt(nowTick);
            _hydraulicTo = level;
            _hydraulicStartTick = nowTick;
            if (immediate) Volatile.Write(ref _hydraulicsOn, HydraulicsMath.Powered(_hydraulicsOn, level));
        }
    }

    /// <summary>
    /// Updates <see cref="HydraulicsOn"/> from the level the ramp has reached at <paramref name="nowTick"/>.
    /// Returns true when it changed.
    /// </summary>
    public bool UpdateHydraulicsOn(long nowTick)
    {
        lock (_hydraulicLock)
        {
            var was = _hydraulicsOn;
            var now = HydraulicsMath.Powered(was, HydraulicLevelAt(nowTick));
            Volatile.Write(ref _hydraulicsOn, now);
            return now != was;
        }
    }

    /// <summary>True once the ramp has reached its target at <paramref name="nowTick"/>.</summary>
    public bool HydraulicRampDone(long nowTick)
    {
        lock (_hydraulicLock)
            return HydraulicLevelAt(nowTick) == _hydraulicTo;
    }

    /// <summary>Hydraulic power level 0..1 applied to the torque at <paramref name="nowTick"/>.</summary>
    public double HydraulicPowerLevel(long nowTick)
    {
        lock (_hydraulicLock)
            return HydraulicLevelAt(nowTick);
    }

    // Caller holds _hydraulicLock.
    private double HydraulicLevelAt(long nowTick) => HydraulicsMath.Ramp(_hydraulicFrom, _hydraulicTo, _hydraulicStartTick, nowTick);

    public double TorqueTarget { get; set; }
    public double AirspeedIas { get; set; }
    public double AirspeedAdditionalTorqueAppliedPercent { get; set; }

    /// <summary>
    /// Indicates the motor is actively being moved (centering, position test, or autopilot movement).
    /// When true (and not trimming), <see cref="AxisSettings.MovingTorquePercentage"/> is used for torque.
    /// </summary>
    public bool MotorIsMoving { get; set; }

    public bool IsTrimming { get; set; }

    // Trim assist: strength 0..1 of the raise from Min Torque to Trim Torque. It ramps (TorqueMath.TrimAssistRamp) so the
    // torque limit never steps. The trim move sets it to 1 while moving the control and back to 0 when the trim is done.
    private readonly object _trimAssistLock = new object();
    private double _trimAssistFrom;
    private double _trimAssistTo;
    private long _trimAssistStartTick;

    /// <summary>
    /// Starts ramping the trim assist from its current strength to <paramref name="level"/> (0..1) over
    /// <see cref="TorqueMath.TrimAssistFadeMs"/>. Setting the level it is already heading to changes nothing.
    /// </summary>
    public void SetTrimAssist(double level, long nowTick)
    {
        level = Math.Clamp(level, 0.0, 1.0);
        lock (_trimAssistLock)
        {
            if (level == _trimAssistTo) return;
            _trimAssistFrom = TorqueMath.TrimAssistRamp(_trimAssistFrom, _trimAssistTo, _trimAssistStartTick, nowTick);
            _trimAssistTo = level;
            _trimAssistStartTick = nowTick;
        }
    }

    /// <summary>Drops the trim assist at once (e.g. after Center Controls).</summary>
    public void ResetTrimAssist()
    {
        lock (_trimAssistLock)
            _trimAssistFrom = _trimAssistTo = 0.0;
    }

    /// <summary>
    /// Direction the trim center last moved (+1 / -1; 0 = not known). Set by the trim move. A change of direction
    /// clears <see cref="TrimControlHeld"/>.
    /// </summary>
    public int TrimDirection
    {
        get => Volatile.Read(ref _trimDirection);
        set
        {
            var direction = Math.Sign(value);
            if (Interlocked.Exchange(ref _trimDirection, direction) != direction)
                TrimControlHeld = false;
        }
    }
    private int _trimDirection;

    /// <summary>
    /// True once the control has been ahead of the moving trim center during this trim: it is being held (by hand), the
    /// motor is not moving it, so it keeps plain position torque (no trim assist) — a held control the trim center
    /// reaches gets Min Torque there, and rising position torque as the trim moves on past it, instead of Trim Torque.
    /// Set by <see cref="NoteTrimControlPosition"/>; cleared at the next trim and when the direction changes.
    /// </summary>
    public bool TrimControlHeld
    {
        get => Volatile.Read(ref _trimControlHeld);
        set => Volatile.Write(ref _trimControlHeld, value);
    }
    private bool _trimControlHeld;

    /// <summary>
    /// False while a control that is ahead of the trim center must not count as held: it was left there by the previous
    /// trim (it stopped short) or by the trim reversing, not put there by a hand. It arms once the moving trim center
    /// has reached the control. Set by the trim move at the start of a trim and on a reversal.
    /// </summary>
    public bool TrimHeldDetectionArmed
    {
        get => Volatile.Read(ref _trimHeldDetectionArmed);
        set => Volatile.Write(ref _trimHeldDetectionArmed, value);
    }
    private bool _trimHeldDetectionArmed = true;

    /// <summary>
    /// Trim move: notes where the control actually is. A control more than <see cref="TrimMath.TrimHeldAheadUnits"/>
    /// ahead of the moving trim center is being held there, see <see cref="TrimControlHeld"/> — unless detection is not
    /// armed yet (<see cref="TrimHeldDetectionArmed"/>): then it arms once the control is no longer ahead.
    /// Measured: a trim right left the wheel 173 units short; the trim left then counted it as held (156
    /// units "ahead") and ran the whole trim at Min Torque, too weak to move it.
    /// </summary>
    public void NoteTrimControlPosition(double encoderPosition)
    {
        var direction = TrimDirection;
        if (!IsTrimming || direction == 0) return;
        var lag = TrimMath.TrimLag(encoderPosition - EncoderCenterOffset, direction);
        if (!TrimHeldDetectionArmed)
        {
            if (lag >= 0) TrimHeldDetectionArmed = true;
            return;
        }
        if (lag < -TrimMath.TrimHeldAheadUnits(Settings))
            TrimControlHeld = true;
    }

    /// <summary>
    /// Trim assist applied: the faded level while the motor moves the control (full Trim Torque however closely the
    /// control follows), none for a control held by hand (<see cref="TrimControlHeld"/>).
    /// </summary>
    public double EffectiveTrimAssist(long nowTick) => TrimControlHeld ? 0.0 : TrimAssistLevel(nowTick);

    /// <summary>Trim assist strength 0..1 applied to the positional torque at <paramref name="nowTick"/>.</summary>
    public double TrimAssistLevel(long nowTick)
    {
        lock (_trimAssistLock)
            return TorqueMath.TrimAssistRamp(_trimAssistFrom, _trimAssistTo, _trimAssistStartTick, nowTick);
    }

    /// <summary>
    /// Encoder offset applied so that (RawEncoder - EncoderCenterOffset) == 0 when the axis is at center.
    /// Initialized to 0 on startup. Updated to the actual raw encoder value after motor centering
    /// completes (via <see cref="AxisManager.CenterToSimPositionAsync"/>).
    /// </summary>
    public double EncoderCenterOffset { get; set; } = 0.0;

    /// <summary>
    /// Motor command position (base-10000 units) recorded when the axis was last successfully centered.
    /// Set by CenterToSimPositionAsync. Used as the home reference for GoToPosition.
    /// </summary>
    public double EncoderCommandHomeValue { get; set; } = 0.0;

    /// <summary>
    /// EncoderCenterOffset value at the time the axis was last successfully centered.
    /// Used alongside EncoderCommandHomeValue to convert encoder-unit position targets
    /// into command-unit targets in GoToPosition.
    /// </summary>
    public double EncoderCenterOffsetAtHome { get; set; } = 0.0;

    private readonly bool _isPitch;
    private readonly FeelCurve? _feelCurve; // shape of the position torque; null = a straight line
    private readonly FeelCurve? _hydraulicOffCurve; // shape of Hydraulic Off Torque; null = the same everywhere

    // Stall feel: strength 0..1, heading to 1 while the stick shaker runs and to 0 once it stops. It ramps
    // (TorqueMath.StallFeelRamp) so the torque never steps.
    private readonly object _stallLock = new object();
    private double _stallFrom;
    private double _stallTo;
    private long _stallStartTick;

    /// <param name="name">Pitch, Roll, Rudder or Tiller.</param>
    /// <param name="settings">The axis settings (null = defaults).</param>
    /// <param name="feel">The aircraft's feel curves (null = <see cref="FeelConfig.Boeing737"/>).</param>
    /// <exception cref="ArgumentException">A feel curve is not usable (<see cref="FeelCurve"/>).</exception>
    public Axis(string name, AxisSettings? settings = null, FeelConfig? feel = null)
    {
        Name = name;
        _isPitch = string.Equals(name, "Pitch", StringComparison.OrdinalIgnoreCase);
        var curves = (feel ?? FeelConfig.Boeing737).ForAxis(name);
        _feelCurve = curves?.Normal is { } normal ? new FeelCurve(normal) : null;
        _hydraulicOffCurve = curves?.HydraulicsOff is { } hydraulicsOff ? new FeelCurve(hydraulicsOff) : null;
        Settings = settings ?? new AxisSettings();

        // Offset starts at 0; physical centering at startup will update it
        // to the actual raw encoder value at center.
        EncoderCenterOffset = Settings.CenterPosition;
    }

    /// <summary>Airspeed share of the torque at full travel (Pitch only); at the control's position it is scaled by <see cref="TorqueMath.NormalizedDistance"/>.</summary>
    public double CalculateAirspeedAdditionalTorqueDisplayPercent()
    {
        if (!_isPitch)
        {
            return 0.0;
        }

        var configuredAdditionalPercent = Math.Clamp(Settings.AirspeedAdditionalTorquePercent, 1.0, AxisSettings.AirspeedAdditionalTorqueMax);
        return TorqueMath.AirspeedShare(AirspeedIas) * configuredAdditionalPercent;
    }

    /// <summary>Positional torque (display scale 0..100) at the current encoder position, including trim assist, airspeed and stall.</summary>
    public double CalculateTotalEncoderTorqueDisplayPercent()
        => TorqueMath.PositionalDisplayPercent(
            EncoderPosition - EncoderCenterOffset, Settings, EffectiveTrimAssist(Environment.TickCount64),
            CalculateAirspeedAdditionalTorqueDisplayPercent(), StallFeelLevel(Environment.TickCount64), _feelCurve);

    // Control speed for turn damping: low-pass filtered from encoder readings (Stopwatch time: TickCount64's ~16 ms steps are
    // too coarse for a speed). Written by the encoder thread, read by any thread.
    private readonly object _velocityLock = new object();
    private double _velocity;                       // encoder units per ms, filtered
    private double _velocityEncoder = double.NaN;   // last reading
    private double _velocityMs;                     // its time (StopwatchMs)

    /// <summary>Time constant of the control speed filter (ms): smooths a 10 ms reading's 1-unit steps without lagging the hand.</summary>
    public const double VelocityFilterMs = 30.0;

    /// <summary>No reading for this long (ms): the speed counts as 0 (and the next reading starts over).</summary>
    public const double VelocityStaleMs = 100.0;

    /// <summary>Monotonic time in ms (Stopwatch) used for the control speed.</summary>
    public static double StopwatchMs => System.Diagnostics.Stopwatch.GetTimestamp() * 1000.0 / System.Diagnostics.Stopwatch.Frequency;

    private double _turnDamping; // turn damping applied (display %) at _velocityMs: rises with the speed at once, falls slowly

    /// <summary>
    /// Time constant (ms) the turn damping falls with when the control slows or stops. It rises at once. A slow push never
    /// has a steady speed: a turn damping that followed every dip pumped the low center torque limit up and down, felt as
    /// vibration. Held near its peak, it acts as a steady resistance.
    /// </summary>
    public const double TurnDampingReleaseMs = 300.0;

    /// <summary>Time constant (ms) the turn damping falls with while the control returns toward center: there a held turn damping
    /// would pull it toward center harder (see <see cref="TorqueMath.TurnDampingDisplayPercent"/>).</summary>
    public const double TurnDampingReleaseTowardCenterMs = 40.0;

    /// <summary>Speed toward center (share of a side's travel per second) above which the turn damping falls quickly; below,
    /// the speed of a resting or held control is only reading noise.</summary>
    public const double TurnDampingTowardCenterMinSpeed = 0.02;

    /// <summary>Encoder thread: adds a reading at <paramref name="nowMs"/> (<see cref="StopwatchMs"/>) to the control speed
    /// and updates the turn damping.</summary>
    public void NoteEncoderReading(double encoderPosition, double nowMs)
    {
        lock (_velocityLock)
        {
            var dt = nowMs - _velocityMs;
            if (double.IsNaN(_velocityEncoder) || dt > VelocityStaleMs)
                _velocity = 0.0;
            else if (dt > 0.0)
            {
                var raw = (encoderPosition - _velocityEncoder) / dt;
                _velocity += (1.0 - Math.Exp(-dt / VelocityFilterMs)) * (raw - _velocity);
            }
            else return; // same instant: keep the first reading as the reference
            _turnDamping = NextTurnDamping(encoderPosition, dt);
            _velocityEncoder = encoderPosition;
            _velocityMs = nowMs;
        }
    }

    // Caller holds _velocityLock; _velocity is already updated.
    private double NextTurnDamping(double encoderPosition, double dt)
    {
        if (MotorIsMoving || !(Settings.TurnDampingPercent > 0.0)) return 0.0;

        var relative = encoderPosition - EncoderCenterOffset;
        var target = TorqueMath.TurnDampingDisplayPercent(relative, _velocity, Settings, CenteringSpeedUnitsPerMs);
        if (target >= _turnDamping) return target;

        var towardCenter = relative * _velocity < 0.0 &&
                           Math.Abs(_velocity) * 1000.0 / TorqueMath.AverageSideTravel(Settings) > TurnDampingTowardCenterMinSpeed;
        var release = towardCenter ? TurnDampingReleaseTowardCenterMs : TurnDampingReleaseMs;
        return target + (_turnDamping - target) * Math.Exp(-dt / release);
    }

    private double CenteringSpeedUnitsPerMs
        => AxisSettings.ConvertCenteringSpeedToActual(Settings.SelfCenteringSpeed) * AxisMovement.UnitsPerMsAtOneRpm;

    /// <summary>Turn damping torque (display %) from the last encoder reading; 0 at once when the setting is 0.</summary>
    public double TurnDampingDisplayPercent
    {
        get
        {
            if (!(Settings.TurnDampingPercent > 0.0)) return 0.0;
            lock (_velocityLock) return _turnDamping;
        }
    }

    /// <summary>
    /// The simulator's stick shaker started (<paramref name="on"/>) or stopped: the stall feel (Pitch, positional mode
    /// only, <see cref="TorqueMath.StallDisplayPercent"/>) ramps in over <see cref="TorqueMath.StallFeelRiseMs"/> and
    /// stays while the shaker runs, then fades out over <see cref="TorqueMath.StallFeelFallMs"/>. Returns the time (ms)
    /// the ramp takes (0 when it was already heading there).
    /// </summary>
    public int SetStallWarning(bool on, long nowTick)
    {
        var level = on ? 1.0 : 0.0;
        lock (_stallLock)
        {
            if (level == _stallTo) return 0;
            _stallFrom = TorqueMath.StallFeelRamp(_stallFrom, _stallTo, _stallStartTick, nowTick);
            _stallTo = level;
            _stallStartTick = nowTick;
            return (int)Math.Ceiling(Math.Abs(_stallTo - _stallFrom) * (on ? TorqueMath.StallFeelRiseMs : TorqueMath.StallFeelFallMs));
        }
    }

    /// <summary>Stall feel strength 0..1 applied to the positional torque at <paramref name="nowTick"/>.</summary>
    public double StallFeelLevel(long nowTick)
    {
        lock (_stallLock)
            return TorqueMath.StallFeelRamp(_stallFrom, _stallTo, _stallStartTick, nowTick);
    }

    /// <summary>
    /// Decides the torque for <paramref name="encoderPosition"/> using the current axis state. This is the one place
    /// the torque rules live: the display (<see cref="RecalculateTorqueTarget"/>) and the value AxisManager writes to
    /// the drive both come from here. Allocation-free and safe to call from the encoder thread.
    /// </summary>
    public TorqueResult ComputeTorque(double encoderPosition, long nowTick)
    {
        var relative = encoderPosition - EncoderCenterOffset;
        var hydraulicLevel = HydraulicPowerLevel(nowTick);
        var mode = TorqueMath.SelectMode(CalibrationMode, MotorIsMoving, IsTrimming, hydraulicLevel > 0.0);
        switch (mode)
        {
            case TorqueMode.Calibration:
                return new TorqueResult(mode, 0.0, 0.0);
            case TorqueMode.Moving:
                return new TorqueResult(mode, Settings.MovingTorquePercentage, 0.0);
            case TorqueMode.HydraulicsOff:
                return new TorqueResult(mode, TorqueMath.HydraulicOffDisplayPercent(relative, Settings, _hydraulicOffCurve), 0.0);
            default:
                var airspeed = CalculateAirspeedAdditionalTorqueDisplayPercent();
                var display = TorqueMath.PositionalDisplayPercent(
                    relative, Settings, EffectiveTrimAssist(nowTick),
                    airspeed, StallFeelLevel(nowTick), _feelCurve);
                var airspeedHere = airspeed * TorqueMath.NormalizedDistance(relative, Settings);
                var turnDamping = TurnDampingDisplayPercent;
                if (hydraulicLevel >= 1.0)
                    return new TorqueResult(mode, TorqueMath.ClampDisplay(display + turnDamping), airspeedHere);
                // Part-way between powered and unpowered (pressure falling or rising, or the ramp still running):
                // turn damping fades with the power, like the airspeed share.
                return new TorqueResult(mode,
                    TorqueMath.ClampDisplay(
                        HydraulicsMath.Blend(display, TorqueMath.HydraulicOffDisplayPercent(relative, Settings, _hydraulicOffCurve), hydraulicLevel) + turnDamping * hydraulicLevel),
                    airspeedHere * hydraulicLevel);
        }
    }

    // Update calculation of torque target based on encoder position and settings.
    public void RecalculateTorqueTarget()
    {
        var result = ComputeTorque(EncoderPosition, Environment.TickCount64);
        AirspeedAdditionalTorqueAppliedPercent = result.AirspeedAdditionalPercent;
        TorqueTarget = Settings.ConvertTorqueDisplayToActual(result.DisplayPercent);
    }

    // Update from encoder reading
    public void UpdateFromEncoder(double encoder)
    {
        EncoderPosition = encoder;
        RecalculateTorqueTarget();
    }
}

