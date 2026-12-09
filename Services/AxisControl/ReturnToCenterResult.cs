namespace ACL_SIM_2.Services.AxisControl
{
    public sealed record ReturnToCenterResult(
        ReturnToCenterOutcome Outcome,
        double Target,
        double FinalFeedback,
        double FinalCommand,
        int MovesIssued)
    {
        public double FeedbackError => FinalFeedback - Target;
        public double CommandError => FinalCommand - Target;
    }
}
