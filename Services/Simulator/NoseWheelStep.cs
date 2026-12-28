namespace ACL_SIM_2.Services.Simulator;

internal enum NoseWheelEnd
{
    /// <summary>The connection goes on.</summary>
    None,
    /// <summary>Not needed any more, and MSFS has the full angle back.</summary>
    Done,
    /// <summary>MSFS does not answer: the link is dead.</summary>
    NoAnswer,
}

/// <summary>What <see cref="NoseWheelLimitLogic"/> wants done now.</summary>
/// <param name="SendDegrees">The limit to set in MSFS.</param>
/// <param name="Ask">Ask MSFS for an answer, with this id (after setting the limit: it answers in order).</param>
/// <param name="OtherProgram">Another program sets the limit too: say so (once per connection).</param>
internal readonly record struct NoseWheelStep(double? SendDegrees = null, uint? Ask = null, bool OtherProgram = false,
    NoseWheelEnd End = NoseWheelEnd.None);
