namespace ACL_SIM_2.Services.Diagnostics
{
    /// <param name="Amount">WrongWay: units against the trim. Fast: speed in units/ms (signed).</param>
    public readonly record struct TrimJump(TrimJumpKind Kind, double Ms, double Amount);
}
