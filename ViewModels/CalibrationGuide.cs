namespace ACL_SIM_2.ViewModels;

/// <summary>
/// The setup window's calibration guidance (MANUAL.md §7): the step, which lamp lights for it (left / center / right,
/// Pitch: forward / center / aft, and hands off) and the line of text. Pure, so it is unit tested without WPF.
/// </summary>
public static class CalibrationGuide
{
    /// <summary>The step the window is in. The motor moving the control wins over everything else (hands off).</summary>
    public static CalibrationStep StepFor(bool motorMoving, bool checkingRange, bool calibrating,
        bool centerSet, bool leftSet, bool rightSet)
    {
        if (motorMoving) return CalibrationStep.MotorMoving;
        if (checkingRange) return CalibrationStep.CheckRange;
        if (!calibrating) return CalibrationStep.Idle;
        if (!centerSet) return CalibrationStep.SetCenter;
        if (!leftSet) return CalibrationStep.SetLeft;
        return rightSet ? CalibrationStep.ReturnToCenter : CalibrationStep.SetRight;
    }

    /// <summary>The left (Pitch: forward) lamp; <paramref name="reached"/>: the range check got far enough that way.</summary>
    public static CalibrationLamp Left(CalibrationStep step, bool reached) => step switch
    {
        CalibrationStep.SetLeft => CalibrationLamp.Active,
        CalibrationStep.SetRight or CalibrationStep.ReturnToCenter => CalibrationLamp.Set,
        CalibrationStep.CheckRange => reached ? CalibrationLamp.Lit : CalibrationLamp.Active,
        _ => CalibrationLamp.Off,
    };

    /// <summary>The right (Pitch: aft) lamp; <paramref name="reached"/>: the range check got far enough that way.</summary>
    public static CalibrationLamp Right(CalibrationStep step, bool reached) => step switch
    {
        CalibrationStep.SetRight => CalibrationLamp.Active,
        CalibrationStep.ReturnToCenter => CalibrationLamp.Set,
        CalibrationStep.CheckRange => reached ? CalibrationLamp.Lit : CalibrationLamp.Active,
        _ => CalibrationLamp.Off,
    };

    /// <summary>The center lamp; <paramref name="centerReached"/>: the control is back near center before Done.</summary>
    public static CalibrationLamp Center(CalibrationStep step, bool centerReached) => step switch
    {
        CalibrationStep.SetCenter => CalibrationLamp.Active,
        CalibrationStep.SetLeft or CalibrationStep.SetRight or CalibrationStep.CheckRange => CalibrationLamp.Set,
        CalibrationStep.ReturnToCenter => centerReached ? CalibrationLamp.Lit : CalibrationLamp.Active,
        _ => CalibrationLamp.Off,
    };

    /// <summary>
    /// The hands off lamp: lit while the motor moves the control; a warning once the control is back at center before
    /// Done (Done makes it move).
    /// </summary>
    public static CalibrationLamp HandsOff(CalibrationStep step, bool centerReached) => step switch
    {
        CalibrationStep.MotorMoving => CalibrationLamp.Lit,
        CalibrationStep.ReturnToCenter when centerReached => CalibrationLamp.Active,
        _ => CalibrationLamp.Off,
    };

    /// <summary>What the window says for <paramref name="step"/>.</summary>
    /// <param name="pitch">Pitch: forward / back instead of left / right.</param>
    /// <param name="sendsPosition">Send position to simulator: Done makes the motor find the stops, and the range
    /// check by hand is the last step.</param>
    /// <param name="centerReached">The control is back near center before Done.</param>
    /// <param name="motorActivity">While the motor moves the control: what it is doing ("Finding ideal moving torque").</param>
    public static string Text(CalibrationStep step, bool pitch, bool sendsPosition, bool centerReached,
        string? motorActivity = null)
    {
        var steps = sendsPosition ? 5 : 4;
        return step switch
        {
            CalibrationStep.SetCenter => $"Step 1 of {steps} · Hold the control at center and click Set Center.",
            CalibrationStep.SetLeft => $"Step 2 of {steps} · Move the control to its full {(pitch ? "forward" : "left")} limit.",
            CalibrationStep.SetRight => $"Step 3 of {steps} · Move the control to its full {(pitch ? "back" : "right")} limit.",
            CalibrationStep.ReturnToCenter when !centerReached =>
                $"Step 4 of {steps} · Bring the control back to center: the center light comes on.",
            CalibrationStep.ReturnToCenter =>
                $"Step 4 of {steps} · Click Done, then let go of the control. The controls will move" +
                (sendsPosition ? ": the motor drives into both stops, then to center." : "."),
            CalibrationStep.MotorMoving => $"Hands off · {motorActivity ?? "The motor is moving the control"}.",
            CalibrationStep.CheckRange =>
                "Step 5 of 5 · Move the control by hand to both ends, as in flight: each end lights up once reached. " +
                "Then click Accept Range (an end you do not reach is moved in to where you got).",
            _ => "Records the center and full-travel limits.",
        };
    }
}
