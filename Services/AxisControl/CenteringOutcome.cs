namespace ACL_SIM_2.Services.AxisControl
{
    public enum CenteringOutcome
    {
        /// <summary>Center found by the two-direction sweep fit.</summary>
        Centered,
        /// <summary>The sweep fit was not usable; center found with slow correction steps instead.</summary>
        CenteredFallback,
        /// <summary>Could not get ProSim near center.</summary>
        NotCentered,
        ServoUnavailable,
        Cancelled,
    }
}
