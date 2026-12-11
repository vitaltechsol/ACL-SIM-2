using ACL_SIM_2.Models;
using ACL_SIM_2.Services.Simulator;

namespace ACL_SIM_2.Services.AxisControl;

// Trim (Roll, Rudder): the ProSim trim value, when trim moves are allowed, and the TrimMoveController that follows it.
public partial class AxisManager
{
    private TrimMoveController _trim; // replaced only by UseTrimClockForTests
    private double _trimBaseCenterOffset; // the last Center Controls result: trim centers are offsets from it
    private double _lastRawTrimValue;     // latest ProSim trim, re-applied after centering, return to trim, power back

    private void ProSimManager_OnTrimChanged(object? sender, DataRefValueChangedEventArgs e)
    {
        _lastRawTrimValue = e.Value;

        // No trim without hydraulic power: no aileron trim in manual reversion, and pedals that do not self-center do
        // not follow the rudder trim. UpdateHydraulicState applies the latest trim once the power is back.
        if (IsTrimMoveBlocked || !_centeringPerformed) return;

        ScheduleTrimMove(ScaleTrimToPercent(e.Value));
    }

    private double ScaleTrimToPercent(double trimValue) => TrimMath.ScaleTrimToPercent(_name, trimValue);

    private void ScheduleTrimMove(double trimPercent) => _trim.Schedule(trimPercent);

    /// <summary>True while something else owns the motor and trim moves must not be issued.</summary>
    private bool IsTrimMoveBlocked =>
        _isDisposed || _axis.CalibrationMode || _axis.AutopilotOn || _isReturningToCenter
        || !_axis.HydraulicsOn;

    /// <summary>Test hook: as if Center Controls had found the center at <paramref name="center"/> (trim moves are then allowed).</summary>
    internal void SetCenteredForTests(double center)
    {
        _trimBaseCenterOffset = center;
        _centeringPerformed = true;
        ApplyRuntimeCenterOffset(center);
    }


    /// <summary>
    /// Test hook: the trim loop on simulated time (<paramref name="clock"/> in ms, <paramref name="delay"/> advancing
    /// it), so trim tests do not depend on how busy the machine is. Call before the first trim.
    /// </summary>
    internal void UseTrimClockForTests(Func<long> clock, Func<int, Task> delay)
        => _trim = new TrimMoveController(_axisMovement, _axis, new TrimHost(this), TraceLog, _trimTrace, clock, delay);

    /// <summary>Test hook: the trim loop started last (also a restart), null before the first trim.</summary>
    internal Task? TrimLoopTaskForTests => _trim.LoopTask;
    /// <summary>Test hook: a ProSim trim value, as if received from the simulator.</summary>
    internal void ReceiveTrimForTests(double rawTrim)
        => ProSimManager_OnTrimChanged(this, new DataRefValueChangedEventArgs("trim", rawTrim));

    /// <summary>This axis as <see cref="TrimMoveController"/> sees it.</summary>
    private sealed class TrimHost(AxisManager manager) : ITrimHost
    {
        public bool IsTrimBlocked => manager.IsTrimMoveBlocked;
        public bool IsSimPaused => manager._isSimPaused;
        public double TrimBaseCenter => manager._trimBaseCenterOffset;
        public double LatestEncoderPosition => manager.LatestEncoderPosition;
        public double AppliedTorqueDisplay => manager.AppliedTorqueDisplay;
        public void ApplyCenterOffset(double encoderCenterOffset) => manager.ApplyRuntimeCenterOffset(encoderCenterOffset);
        public void UpdateTorque() => _ = manager.UpdateTorqueAsync();

        public bool TryReadDriveTorque(out int driveTorque)
        {
            driveTorque = 0;
            return manager._torqueControl != null && manager._torqueControl.TryReadDriveTorqueAndDeviation(out driveTorque, out _);
        }
    }
}
