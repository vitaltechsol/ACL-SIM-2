namespace ACL_SIM_2.Models;

/// <summary>
/// Nose wheel angles with "Limit max angle". MSFS turns the wheel by (pedals + tiller, at most 1) × the aircraft's
/// own full angle and has one limit for both, which only cuts the angle off: with it fixed at 7.5°, a tenth of the
/// pedal travel already gave all 7.5°. The scaling comes from moving that limit with the controls, always to the
/// angle the wheel should have now (<see cref="WheelLimit"/>).
/// </summary>
public static class SteeringMath
{
    /// <summary>The aircraft's full angle until MSFS has shown it (the ProSim 737: 78°). Too high does not matter: no limit is above it.</summary>
    public const double DefaultFullDegrees = 90.0;

    /// <summary>The limit that limits nothing: the most the MSFS event takes.</summary>
    public const double NoLimitDegrees = 180.0;
    private const double EventMax = 16383.0;

    /// <summary>
    /// The most the pedals move the tiller input by themselves (<see cref="OwnTillerInput"/>): as a part of the pedal
    /// input, and in all. ProSim: 0.065 at full pedal (5° of 78°); PMDG: 0.088 at 0.54.
    /// </summary>
    private const double PedalTillerRatio = 0.2, PedalTillerMax = 0.1;

    /// <summary>
    /// The nose wheel angle one control asks for: its input (-1..1) × its limit (null = none), or × the aircraft's
    /// full angle when that is less.
    /// </summary>
    public static double ScaledDegrees(double input, double? limitDegrees, double fullDegrees)
        => Math.Clamp(input, -1.0, 1.0) * Math.Min(limitDegrees ?? fullDegrees, fullDegrees);

    /// <summary>
    /// The limit to set in MSFS now: the size of the angle both controls ask for together, at most the higher of
    /// their limits. 0 when MSFS would turn the wheel the other way (pedals against tiller): a limit cannot turn it
    /// back, only hold it straight.
    /// </summary>
    public static double WheelLimit(double rudderInput, double tillerInput, double? rudderLimit, double? tillerLimit, double fullDegrees)
    {
        // Pedals without a limit keep the aircraft's own angle, with all they add to the tiller input.
        var ownTiller = rudderLimit == null ? tillerInput : OwnTillerInput(rudderInput, tillerInput);
        var target = ScaledDegrees(rudderInput, rudderLimit, fullDegrees) + ScaledDegrees(ownTiller, tillerLimit, fullDegrees);
        if (target * (rudderInput + tillerInput) <= 0) return 0;
        var highest = Math.Max(Math.Min(rudderLimit ?? fullDegrees, fullDegrees), Math.Min(tillerLimit ?? fullDegrees, fullDegrees));
        return Math.Min(Math.Abs(target), highest);
    }

    /// <summary>
    /// The tiller input without what the pedals cause: pressing them also moves MSFS's tiller input a little the same
    /// way, and added as tiller it gave 5° too much whatever the pedals' limit. Up to that much counts as pedals;
    /// only what is beyond it is the tiller being turned (so it never jumps).
    /// </summary>
    public static double OwnTillerInput(double rudderInput, double tillerInput)
    {
        if (rudderInput * tillerInput <= 0) return tillerInput;
        var byPedals = Math.Min(Math.Abs(rudderInput) * PedalTillerRatio, PedalTillerMax);
        return Math.Sign(tillerInput) * Math.Max(0, Math.Abs(tillerInput) - byPedals);
    }

    /// <summary>The value for MSFS's NOSE_WHEEL_STEERING_LIMIT_SET: 16383 = 180°.</summary>
    public static uint ToLimitEvent(double degrees)
        => (uint)Math.Round(Math.Clamp(degrees, 0, NoLimitDegrees) / NoLimitDegrees * EventMax);
}
