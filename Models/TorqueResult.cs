namespace ACL_SIM_2.Models
{
    /// <summary>Torque decided for one moment, in the 0..100 display scale.</summary>
    public readonly struct TorqueResult
    {
        public TorqueResult(TorqueMode mode, double displayPercent, double airspeedAdditionalPercent)
        {
            Mode = mode;
            DisplayPercent = displayPercent;
            AirspeedAdditionalPercent = airspeedAdditionalPercent;
        }

        public TorqueMode Mode { get; }

        /// <summary>Total torque, display scale 0..100.</summary>
        public double DisplayPercent { get; }

        /// <summary>Airspeed share included in <see cref="DisplayPercent"/> (Pitch, positional mode only).</summary>
        public double AirspeedAdditionalPercent { get; }
    }
}
