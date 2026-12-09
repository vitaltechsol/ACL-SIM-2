namespace ACL_SIM_2.Services.Hardware
{
    /// <summary>How <see cref="AxisTorqueControl.SetTorqueBoth"/> writes the forward/backward torque registers.</summary>
    public enum TorquePairWriteMode
    {
        /// <summary>Not yet known: the next write tries one Write Multiple Registers command and checks it by reading back.</summary>
        Unverified,
        /// <summary>The drive accepts Write Multiple Registers: both registers in one command (one round trip).</summary>
        Multiple,
        /// <summary>Fallback: two Write Single Register commands (two round trips).</summary>
        Single
    }
}
