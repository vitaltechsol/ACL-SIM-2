namespace ACL_SIM_2.Models
{
    /// <summary>
    /// The ProSim hydraulic values the axes need (one snapshot). Pressures are null until ProSim has sent them; the
    /// switches and lights default to their normal state (FLT CONTROL ON, standby not running, NWS normal).
    /// </summary>
    public readonly record struct HydraulicReadings(
        double? PressureA,
        double? PressureB,
        int FltControlA = HydraulicsMath.FltControlOn,
        int FltControlB = HydraulicsMath.FltControlOn,
        bool StandbyRudderOn = false,
        bool StandbyLowPressure = false,
        bool NoseWheelSteeringAlternate = false)
    {
        /// <summary>True once ProSim has sent both system pressures.</summary>
        public bool HasPressures => PressureA.HasValue && PressureB.HasValue;
    }
}
