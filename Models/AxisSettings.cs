namespace ACL_SIM_2.Models;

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

    /// <summary>
    /// Full Left / Full Right have been set by calibration (both ends at one calibration Done). Without it no centering
    /// runs (the axis's travel, and so the centering speed and the hard stop distance, would be guesses). True here,
    /// which is what a settings file saved before this setting existed loads as (those axes were calibrated);
    /// a new installation starts without it (<see cref="ForNewSystem"/>).
    /// </summary>
    public bool Calibrated { get; set; } = true;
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

    // Migration of renamed settings: settings files saved earlier use the old names. Read only: the getters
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
    /// <summary>Range of Airspeed Additional Torque (the slider's too). With a maximum of 50, a small pull at approach speed gained too little to feel.</summary>
    public const double AirspeedAdditionalTorqueMin = 1.0, AirspeedAdditionalTorqueMax = 100.0;

    /// <summary>At full travel and <see cref="TorqueMath.FullAirspeedKnots"/>. Kept within its range, whatever a settings file says.</summary>
    public double AirspeedAdditionalTorquePercent
    {
        get;
        set => field = Math.Clamp(value, AirspeedAdditionalTorqueMin, AirspeedAdditionalTorqueMax);
    } = 10.0;

    /// <summary>Range of the Stall Additional Torque slider.</summary>
    public const double StallAdditionalTorqueMin = 30.0, StallAdditionalTorqueMax = 300.0;

    public double StallAdditionalTorquePercent { get; set; } = 200.0; // the 737: about 150..250, see the developer notes

    /// <summary>
    /// Learned by Center Controls: encoder units per ProSim axis unit (signed). 0 = not learned yet.
    /// Lets the next centering skip the direction probe.
    /// </summary>
    public double CenteringGain { get; set; } = 0.0;

    /// <summary>The <see cref="ReversedMotor"/> value when <see cref="CenteringGain"/> was learned; a change invalidates the gain.</summary>
    public bool CenteringGainReversedMotor { get; set; } = false;

    /// <summary>
    /// The simulator <see cref="CenteringGain"/> was learned with; another invalidates the gain (each reads the
    /// pilot's controls from its own input). Files from before MSFS support have no value here: their gain was learned
    /// with ProSim. (Saved by name; early MSFS builds saved the display name, still read: <see cref="SimulatorKindJsonConverter"/>.)
    /// </summary>
    public SimulatorKind CenteringGainSimulator { get; set; } = SimulatorKind.ProSim;

    /// <summary>
    /// The app sends this control's position, read by the motor encoder, to the simulator (ProSim
    /// A_DOUBLE_FC_*_CAPT, MSFS axis events) instead of the simulator reading the control's own hardware. The
    /// simulator then reads nothing to center against: Center Controls finds the left hard stop instead, and takes
    /// the center from <see cref="FullLeftPosition"/> (set against that stop). See <see cref="SimInputMath"/>.
    /// False here, which is what a settings file saved before this setting existed loads as; a new installation
    /// turns it on (<see cref="ForNewSystem"/>).
    /// </summary>
    public bool SendPositionToSimulator { get; set; } = false;

    /// <summary>
    /// Send position to simulator: where the motor finds each stop (at Moving Torque, at calibration Done) less Full
    /// Left / Full Right set by hand, in encoder units (left usually negative, right positive: beyond the hand). The
    /// axis has slack, and the motor pushes the stops further than the hand: Center Controls finds the left stop with
    /// the motor and takes the center from <see cref="MotorFullLeftPosition"/>, while the simulator's scale stays the
    /// range set by hand. Valid only when <see cref="MotorStopsMeasured"/>.
    /// </summary>
    public double MotorStopLeftOffset { get; set; } = 0.0;
    public double MotorStopRightOffset { get; set; } = 0.0;
    /// <summary>The stops were measured by the motor since Full Left / Right and the center were last set by hand.</summary>
    public bool MotorStopsMeasured { get; set; } = false;

    /// <summary>The left stop as the motor finds it, from center: Full Left plus <see cref="MotorStopLeftOffset"/>.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public double MotorFullLeftPosition => FullLeftPosition + MotorStopLeftOffset;
    /// <summary>The right stop as the motor finds it, from center: Full Right plus <see cref="MotorStopRightOffset"/>.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public double MotorFullRightPosition => FullRightPosition + MotorStopRightOffset;

    /// <summary>Full Left / Full Right set by calibration (<see cref="Calibrated"/>) and on their sides of center.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasCalibratedTravel => Calibrated && FullLeftPosition < 0 && FullRightPosition > 0;

    /// <summary>
    /// Why Center Controls may not center this axis (its travel, or for an axis that sends its own position its stops
    /// as the motor finds them, would be a guess), or null when it may. One rule for every place that centers.
    /// </summary>
    public string? CenteringBlockedReason()
    {
        if (!HasCalibratedTravel)
            return "the axis is not calibrated. Calibrate it first (Axis Setup, Calibrate: Set Center, Full Left, Full Right, Done).";
        if (SendPositionToSimulator && !MotorStopsMeasured)
            return "the stops have not been measured by the motor since the last calibration. Calibrate it again " +
                   "(Axis Setup, Calibrate: Set Center, Full Left, Full Right, Done: the motor then finds the stops).";
        return null;
    }

    /// <summary>
    /// The settings of an axis set up for the first time (no settings file yet): the defaults, with
    /// <see cref="SendPositionToSimulator"/> on and not <see cref="Calibrated"/> (no centering until calibrated).
    /// </summary>
    public static AxisSettings ForNewSystem(int driverId) => new() { DriverId = driverId, SendPositionToSimulator = true, Calibrated = false };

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
        CenteringGainSimulator = other.CenteringGainSimulator;
        SendPositionToSimulator = other.SendPositionToSimulator;
        MotorStopLeftOffset = other.MotorStopLeftOffset;
        MotorStopRightOffset = other.MotorStopRightOffset;
        MotorStopsMeasured = other.MotorStopsMeasured;
        Calibrated = other.Calibrated;

        return this;
    }
}
