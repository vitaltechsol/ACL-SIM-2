namespace ACL_SIM_2.Services.AxisControl
{
    /// <summary>
    /// What <see cref="TrimMoveController"/> needs from the axis that owns it (<see cref="AxisManager"/>; tests use a fake).
    /// </summary>
    public interface ITrimHost
    {
        /// <summary>Something else owns the motor, or there is no hydraulic power, calibration, disposed: no trim moves.</summary>
        bool IsTrimBlocked { get; }

        /// <summary>The simulator is paused (the drive was stopped part-way).</summary>
        bool IsSimPaused { get; }

        /// <summary>The center the trim offset is added to: the last Center Controls result, never the current encoder.</summary>
        double TrimBaseCenter { get; }

        /// <summary>Latest control position (raw encoder units).</summary>
        double LatestEncoderPosition { get; }

        /// <summary>Torque limit last written to the drive (display %), for the log.</summary>
        double AppliedTorqueDisplay { get; }

        /// <summary>Sets <c>Axis.EncoderCenterOffset</c> to the trim center (and has the UI show it).</summary>
        void ApplyCenterOffset(double encoderCenterOffset);

        /// <summary>Re-applies the torque now instead of at the next encoder reading (does not wait).</summary>
        void UpdateTorque();

        /// <summary>The torque the drive puts out (Dn02, raw signed %), for the log. False when not readable.</summary>
        bool TryReadDriveTorque(out int driveTorque);
    }
}
