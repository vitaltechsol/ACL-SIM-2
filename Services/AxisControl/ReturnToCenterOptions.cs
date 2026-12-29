namespace ACL_SIM_2.Services.AxisControl;

public sealed class ReturnToCenterOptions
{
    /// <summary>RPM used for the return move.</summary>
    public int Rpm { get; init; } = 1500;
    /// <summary>
    /// Not gentle: a command this far from the target after its move (encoder units, two readings in a row) was lost, and
    /// is sent again at once. After an override the drive sometimes reset its command to where the control was, just after
    /// the motor was switched on again: it was 2000 to 5200 units off then, at most 92 when the move had worked.
    /// </summary>
    public double LostMoveUnits { get; init; } = 250;
    /// <summary>How often a lost move is sent again (the drive may still be switching on), per return.</summary>
    public int MaxResends { get; init; } = 5;
    /// <summary>
    /// A gentle return (autopilot off without an override) takes about this long whatever the distance, plus
    /// <see cref="GentleRampMs"/>. At <see cref="Rpm"/> the command is at center within ~10 ms, and the whole Moving Torque
    /// pulls at once: a jerk, the larger the further the control is from center.
    /// </summary>
    public int GentleMoveMs { get; init; } = 1500;
    /// <summary>Drive acceleration filter during a gentle return (it starts and stops gradually).</summary>
    public int GentleRampMs { get; init; } = 500;
    /// <summary>Acceptable error (encoder units) for both command and feedback.</summary>
    public double ToleranceUnits { get; init; } = 10;
    /// <summary>Maximum correction cycles (each: read, move if needed, wait to settle).</summary>
    public int MaxAttempts { get; init; } = 6;
    /// <summary>Poll period while waiting for the motor to settle.</summary>
    public int SettlePollMs { get; init; } = 50;
    /// <summary>Feedback change below which a sample counts as "not moving".</summary>
    public double SettleStableUnits { get; init; } = 3;
    /// <summary>Consecutive "not moving" samples required to consider the motor settled.</summary>
    public int SettleStableSamples { get; init; } = 3;
    /// <summary>Give up waiting for the motor to settle after this long (per wait).</summary>
    public int MaxSettleMs { get; init; } = 1500;
    /// <summary>How long to wait for the autopilot tracking loop to exit before stopping the motor.</summary>
    public int LoopExitTimeoutMs { get; init; } = 1000;
}
