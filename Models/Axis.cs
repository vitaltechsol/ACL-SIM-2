using System;
using System.Threading;

namespace ACL_SIM_2.Models
{
    // Settings that can be persisted and adjusted by the user.
    public class AxisSettings
    {
        // Encoder position calibration
        // CenterPosition is always 0 — the raw encoder value at center is not persisted.
        // EncoderCenterOffset is initialized to 0 on startup and updated at runtime after centering.
        public double CenterPosition { get; set; } = 0.0;
        // FullLeftPosition / FullRightPosition: relative distances from center.
        // FullLeftPosition is always negative, FullRightPosition is always positive.
        // Range sliders are presented 0..100 in UI. Actual motor uses different ranges (example torque 0..300).
        public double FullLeftPosition { get; set; } = -2000; // relative distance from center (negative)
        public double FullRightPosition { get; set; } = 2000;  // relative distance from center (positive)
        public double MinTorquePercent { get; set; } = 5; // 0..100
        public double MaxTorquePercent { get; set; } = 30; // 0..100
        public bool ReversedMotor { get; set; } = false;
        public double MovingTorquePercentage { get; set; } = 20; // 0..100 (display value for UI slider)

        /// <summary>
        /// Torque (0..100) used near the trim center while a trim move runs (Roll, Rudder): enough force to move the control
        /// against its springs and friction to the new trim position. Null = not set: 4x Min Torque (capped at Max Torque),
        /// see <see cref="EffectiveTrimTorquePercent"/>.
        /// </summary>
        public double? TrimTorquePercent { get; set; }

        /// <summary>Trim Torque in use: the setting, or 4x Min Torque (capped at Max Torque) when it is not set.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        public double EffectiveTrimTorquePercent
            => TrimTorquePercent ?? Math.Min(MaxTorquePercent, MinTorquePercent * TorqueMath.TrimAssistMinTorqueMultiplier);
        public double SelfCenteringSpeed { get; set; } = 50; // 1..100
        /// <summary>
        /// Motor Response (0..100): how quickly the motor reacts; tuned to remove oscillation on release. Written to the
        /// drive's current loop proportional gain Pn192 (<see cref="ConvertMotorResponseToActual"/>). Was "Dampening".
        /// </summary>
        public double MotorResponse { get; set; } = 10; // 0..100
        public double HydraulicOffTorquePercent { get; set; } = 80; // 0..100
        public double AutopilotOverridePercent { get; set; } = 5;  // 1..100 (only meaningful for pitch/roll)

        /// <summary>
        /// Turn Damping (Tiller): this × <see cref="TurnDampingScale"/> is the torque (display %) added while the control
        /// moves at one side's travel (center to full) per second, in proportion to the speed — moving away from center,
        /// and moving toward center faster than the self-centering speed. 0 = off. See <see cref="TorqueMath.TurnDampingDisplayPercent"/>.
        /// </summary>
        public double TurnDampingPercent { get; set; } = 0; // 0..100

        /// <summary>Torque per side's travel per second for each 1 of <see cref="TurnDampingPercent"/>: on hardware the
        /// right feel was at 90–100 of the unscaled setting; scaled, it sits near 60 with room above.</summary>
        public const double TurnDampingScale = 1.6;

        // Migration of renamed settings (2026-12-08): settings files saved earlier use the old names. Read only: the getters
        // return null, so the old names are never written back.

        /// <summary>Old name of <see cref="MotorResponse"/>.</summary>
        [System.Text.Json.Serialization.JsonInclude]
        [System.Text.Json.Serialization.JsonPropertyName("Dampening")]
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        private double? LegacyDampening
        {
            get => null;
            set { if (value is double v) MotorResponse = v; }
        }

        /// <summary>Old name of <see cref="TurnDampingPercent"/>.</summary>
        [System.Text.Json.Serialization.JsonInclude]
        [System.Text.Json.Serialization.JsonPropertyName("FrictionPercent")]
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        private double? LegacyFrictionPercent
        {
            get => null;
            set { if (value is double v) TurnDampingPercent = v; }
        }

        // Advanced motion tweak settings - used by Axis
        //
        //
        // service

        /// <summary>
        /// Output update rate (milliseconds). Controls how often the output value is sent to the motor.
        /// 10 ms = 100 updates per second (100 Hz).
        /// </summary>
        public int OutputIntervalMs { get; set; } = 10;

        /// <summary>
        /// Maximum needle movement (percentage of maximum speed). Limits how fast the axis can move.
        /// Range: 0-100. Higher values = faster movement.
        /// </summary>
        public int SpeedRateLimitPercent { get; set; } = 50;

        /// <summary>
        /// How often the system samples new target values (milliseconds).
        /// 10 ms = 100 Hz target updates.
        /// </summary>
        public int InputIntervalMs { get; set; } = 10;

        /// <summary>
        /// Target smoothing factor (0–1). Low-pass filter applied to incoming data before the axis moves toward it.
        /// 0.0 = maximum smoothing (very slow response), 1.0 = no smoothing (instant response).
        /// Default 0.2 provides 80% smoothing for smooth autopilot tracking.
        /// For manual slider control: Use higher values (0.7-1.0) for immediate response
        /// For autopilot/simulator tracking: Use lower values (0.1-0.3) for smooth motion
        /// </summary>
        public double TargetFilterAlpha { get; set; } = 0.2;

        /// <summary>
        /// Minimum time between motor commands (milliseconds). Prevents overwhelming the servo with commands.
        /// When tracking targets rapidly, commands are throttled to this interval.
        /// Lower = more responsive, Higher = smoother motion with less command churn
        /// Default: 100ms for smooth autopilot tracking (matches well with 250ms autopilot loop)
        /// </summary>
        public int MinMotorCommandIntervalMs { get; set; } = 100;

        // Servo motor position control settings

        /// <summary>
        /// Motor speed in RPM for position movements.
        /// Valid range is 1-50 RPM. A good range is usually 15-25 RPM; slower is smoother but can fall behind the target.
        /// </summary>
        public int MotorSpeedRpm { get; set; } = 8;

        /// <summary>
        /// Motor acceleration mode (not used by servo — always AccelMode.None; software RPM ramp controls acceleration).
        /// </summary>
        public int MotorAccelMode { get; set; } = 0;

        /// <summary>
        /// Software acceleration ramp time (ms): time to ramp from 0 to max RPM.
        /// Default 1000ms for visible aircraft-like smooth acceleration.
        /// </summary>
        public int MotorAccelParam1Ms { get; set; } = 1000;

        /// <summary>
        /// Curve smoothness: cosine transition width within the software ramp (ms).
        /// 0 = pure linear ramp. Must be ≤ Param1/2. Default 300ms for a balanced S-curve.
        /// </summary>
        public int MotorAccelParam2Ms { get; set; } = 300;

        // Conversion constants (example). These map display [0..100] to actual values used by motors.
        public const double TorqueActualMax = 300.0;
        public const double CenteringSpeedActualMax = 1000;
        public const double MotorResponseActualMin = 5.0;
        public const double MotorResponseActualMax = 1000.0;

        public static int ConvertCenteringSpeedToActual(double display)
        {
            var clamped = Math.Max(0, Math.Min(100.0, display));
            return (int)Math.Round(clamped / 100.0 * CenteringSpeedActualMax);
        }

        public static int ConvertMotorResponseToActual(double display)
        {
            var clamped = Math.Max(0, Math.Min(100.0, display));
            return (int)Math.Round(MotorResponseActualMin + (clamped / 100.0 * (MotorResponseActualMax - MotorResponseActualMin)));
        }
        // Persisted flag whether this axis is enabled for user interaction
        public bool Enabled { get; set; } = false;

        // Communication / driver settings for this axis
        public string RS485Ip { get; set; } = "";
        public int DriverId { get; set; } = 1;

        // Pitch-specific tuning
        public double AirspeedAdditionalTorquePercent { get; set; } = 10.0; // 1..50
        public double StallAdditionalTorquePercent { get; set; } = 30.0; // 30..120

        /// <summary>
        /// Learned by Center Controls: encoder units per ProSim axis unit (signed). 0 = not learned yet.
        /// Lets the next centering skip the direction probe.
        /// </summary>
        public double CenteringGain { get; set; } = 0.0;

        /// <summary>The <see cref="ReversedMotor"/> value when <see cref="CenteringGain"/> was learned; a change invalidates the gain.</summary>
        public bool CenteringGainReversedMotor { get; set; } = false;

        public double ConvertTorqueDisplayToActual(double display)
        {
            const double TorqueDisplayMax = 100.0;
            var clamped = Math.Max(0, Math.Min(TorqueDisplayMax, display));
            return (clamped / TorqueDisplayMax) * TorqueActualMax;
        }

        public AxisSettings Clone()
        {
            return new AxisSettings().CopyFrom(this);
        }

        public AxisSettings CopyFrom(AxisSettings other)
        {
            if (other == null) throw new ArgumentNullException(nameof(other));

            CenterPosition = other.CenterPosition;
            FullLeftPosition = other.FullLeftPosition;
            FullRightPosition = other.FullRightPosition;
            MinTorquePercent = other.MinTorquePercent;
            MaxTorquePercent = other.MaxTorquePercent;
            ReversedMotor = other.ReversedMotor;
            MovingTorquePercentage = other.MovingTorquePercentage;
            TrimTorquePercent = other.TrimTorquePercent;
            SelfCenteringSpeed = other.SelfCenteringSpeed;
            MotorResponse = other.MotorResponse;
            HydraulicOffTorquePercent = other.HydraulicOffTorquePercent;
            AutopilotOverridePercent = other.AutopilotOverridePercent;
            TurnDampingPercent = other.TurnDampingPercent;
            OutputIntervalMs = other.OutputIntervalMs;
            SpeedRateLimitPercent = other.SpeedRateLimitPercent;
            InputIntervalMs = other.InputIntervalMs;
            TargetFilterAlpha = other.TargetFilterAlpha;
            MinMotorCommandIntervalMs = other.MinMotorCommandIntervalMs;
            MotorSpeedRpm = other.MotorSpeedRpm;
            MotorAccelMode = other.MotorAccelMode;
            MotorAccelParam1Ms = other.MotorAccelParam1Ms;
            MotorAccelParam2Ms = other.MotorAccelParam2Ms;
            Enabled = other.Enabled;
            RS485Ip = other.RS485Ip;
            DriverId = other.DriverId;
            AirspeedAdditionalTorquePercent = other.AirspeedAdditionalTorquePercent;
            StallAdditionalTorquePercent = other.StallAdditionalTorquePercent;
            CenteringGain = other.CenteringGain;
            CenteringGainReversedMotor = other.CenteringGainReversedMotor;

            return this;
        }
    }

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
        /// Trim move: notes where the control actually is. A control more than <see cref="Services.TrimMath.TrimHeldAheadUnits"/>
        /// ahead of the moving trim center is being held there, see <see cref="TrimControlHeld"/> — unless detection is not
        /// armed yet (<see cref="TrimHeldDetectionArmed"/>): then it arms once the control is no longer ahead.
        /// Measured (2026-12-07): a trim right left the wheel 173 units short; the trim left then counted it as held (156
        /// units "ahead") and ran the whole trim at Min Torque, too weak to move it.
        /// </summary>
        public void NoteTrimControlPosition(double encoderPosition)
        {
            var direction = TrimDirection;
            if (!IsTrimming || direction == 0) return;
            var lag = Services.TrimMath.TrimLag(encoderPosition - EncoderCenterOffset, direction);
            if (!TrimHeldDetectionArmed)
            {
                if (lag >= 0) TrimHeldDetectionArmed = true;
                return;
            }
            if (lag < -Services.TrimMath.TrimHeldAheadUnits(Settings))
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
        /// completes (via <see cref="Services.AxisManager.CenterToProSimPositionAsync"/>).
        /// </summary>
        public double EncoderCenterOffset { get; set; } = 0.0;

        /// <summary>
        /// Motor command position (base-10000 units) recorded when the axis was last successfully centered.
        /// Set by CenterToProSimPositionAsync. Used as the home reference for GoToPosition.
        /// </summary>
        public double EncoderCommandHomeValue { get; set; } = 0.0;

        /// <summary>
        /// EncoderCenterOffset value at the time the axis was last successfully centered.
        /// Used alongside EncoderCommandHomeValue to convert encoder-unit position targets
        /// into command-unit targets in GoToPosition.
        /// </summary>
        public double EncoderCenterOffsetAtHome { get; set; } = 0.0;

        private readonly bool _isPitch;
        private long _stallTorqueActiveUntilTick;

        public Axis(string name, AxisSettings? settings = null)
        {
            Name = name;
            _isPitch = string.Equals(name, "Pitch", StringComparison.OrdinalIgnoreCase);
            Settings = settings ?? new AxisSettings();

            // Offset starts at 0; physical centering at startup will update it
            // to the actual raw encoder value at center.
            EncoderCenterOffset = Settings.CenterPosition;
        }

        public double CalculateEncoderBaseTorqueDisplayPercent()
        {
            // Min Torque at center rising linearly to Max Torque at full travel (no trim assist, airspeed or stall).
            var normalizedDistance = TorqueMath.NormalizedDistance(EncoderPosition - EncoderCenterOffset, Settings);
            return Settings.MinTorquePercent + (Settings.MaxTorquePercent - Settings.MinTorquePercent) * normalizedDistance;
        }

        public double CalculateAirspeedAdditionalTorqueDisplayPercent()
        {
            if (!_isPitch)
            {
                return 0.0;
            }

            var clampedSpeed = Math.Max(0.0, Math.Min(500.0, AirspeedIas));
            var configuredAdditionalPercent = Math.Max(1.0, Math.Min(50.0, Settings.AirspeedAdditionalTorquePercent));
            return (clampedSpeed / 500.0) * configuredAdditionalPercent;
        }

        /// <summary>Positional torque (display scale 0..100) at the current encoder position, including trim assist, airspeed and stall.</summary>
        public double CalculateTotalEncoderTorqueDisplayPercent()
            => TorqueMath.PositionalDisplayPercent(
                EncoderPosition - EncoderCenterOffset, Settings, EffectiveTrimAssist(Environment.TickCount64),
                CalculateAirspeedAdditionalTorqueDisplayPercent(), IsStallTorqueActive(Environment.TickCount64));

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
            => AxisSettings.ConvertCenteringSpeedToActual(Settings.SelfCenteringSpeed) * Services.AxisMovement.UnitsPerMsAtOneRpm;

        /// <summary>Turn damping torque (display %) from the last encoder reading; 0 at once when the setting is 0.</summary>
        public double TurnDampingDisplayPercent
        {
            get
            {
                if (!(Settings.TurnDampingPercent > 0.0)) return 0.0;
                lock (_velocityLock) return _turnDamping;
            }
        }

        /// <summary>Applies the stall torque boost (positional mode only) until <paramref name="untilTick"/> (Environment.TickCount64).</summary>
        public void ActivateStallTorque(long untilTick) => Interlocked.Exchange(ref _stallTorqueActiveUntilTick, untilTick);

        public bool IsStallTorqueActive(long nowTick) => Interlocked.Read(ref _stallTorqueActiveUntilTick) > nowTick;

        /// <summary>
        /// Decides the torque for <paramref name="encoderPosition"/> using the current axis state. This is the one place
        /// the torque rules live: the display (<see cref="RecalculateTorqueTarget"/>) and the value AxisManager writes to
        /// the drive both come from here. Allocation-free and safe to call from the encoder thread.
        /// </summary>
        public TorqueResult ComputeTorque(double encoderPosition, long nowTick)
        {
            var hydraulicLevel = HydraulicPowerLevel(nowTick);
            var mode = TorqueMath.SelectMode(CalibrationMode, MotorIsMoving, IsTrimming, hydraulicLevel > 0.0);
            switch (mode)
            {
                case TorqueMode.Calibration:
                    return new TorqueResult(mode, 0.0, 0.0);
                case TorqueMode.Moving:
                    return new TorqueResult(mode, Settings.MovingTorquePercentage, 0.0);
                case TorqueMode.HydraulicsOff:
                    return new TorqueResult(mode, Settings.HydraulicOffTorquePercent, 0.0);
                default:
                    var airspeed = CalculateAirspeedAdditionalTorqueDisplayPercent();
                    var display = TorqueMath.PositionalDisplayPercent(
                        encoderPosition - EncoderCenterOffset, Settings, EffectiveTrimAssist(nowTick),
                        airspeed, IsStallTorqueActive(nowTick));
                    var turnDamping = TurnDampingDisplayPercent;
                    if (hydraulicLevel >= 1.0)
                        return new TorqueResult(mode, TorqueMath.ClampDisplay(display + turnDamping), airspeed);
                    // Part-way between powered and unpowered (pressure falling or rising, or the ramp still running):
                    // turn damping fades with the power, like the airspeed share.
                    return new TorqueResult(mode,
                        TorqueMath.ClampDisplay(
                            HydraulicsMath.Blend(display, Settings.HydraulicOffTorquePercent, hydraulicLevel) + turnDamping * hydraulicLevel),
                        airspeed * hydraulicLevel);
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
}

