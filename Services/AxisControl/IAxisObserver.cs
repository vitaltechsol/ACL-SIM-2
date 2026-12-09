namespace ACL_SIM_2.Services.AxisControl
{
    /// <summary>
    /// What <see cref="AxisManager"/> tells the UI about its axis. Called from any thread (encoder thread, trim loop,
    /// ProSim SDK thread); the implementation (<c>AxisViewModel</c>) moves the work to the UI thread and must never block
    /// the caller.
    /// </summary>
    public interface IAxisObserver
    {
        /// <summary>A new encoder reading (raw units) and the torque applied for it (display %, NaN before the first write).</summary>
        void EncoderReading(int position, double appliedTorque);

        /// <summary>The torque was re-applied after a state change (display %, NaN before the first write).</summary>
        void TorqueChanged(double appliedTorque);

        /// <summary>Axis state shown in the UI changed.</summary>
        void StateChanged(AxisStateChange change);
    }
}
