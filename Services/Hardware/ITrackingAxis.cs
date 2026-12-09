namespace ACL_SIM_2.Services.Hardware;

/// <summary>
/// The software-ramped moves toward a target that <see cref="AxisControl.TargetTracker"/> drives. Implemented by
/// <see cref="AxisMovement"/>; tests use a fake.
/// </summary>
public interface ITrackingAxis
{
    /// <summary>Starts a new move: the RPM ramp restarts from its minimum.</summary>
    void BeginMove();

    /// <summary>The target changed during a move: restarts the move timeout and stall count, keeps the ramp.</summary>
    void RefreshMoveTimeout();

    /// <summary>One step toward the target (-100..+100 %). True when the target is reached (or cannot be).</summary>
    bool MoveToward(double targetPercent);

    /// <summary>Stops any in-flight move.</summary>
    void Stop();
}
