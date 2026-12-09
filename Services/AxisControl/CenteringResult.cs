namespace ACL_SIM_2.Services.AxisControl
{
    public sealed record CenteringResult(
        CenteringOutcome Outcome,
        double CenterEncoder,
        double Gain,
        double FinalProSim,
        int Moves,
        string Detail)
    {
        public bool Succeeded => Outcome is CenteringOutcome.Centered or CenteringOutcome.CenteredFallback;
    }
}
