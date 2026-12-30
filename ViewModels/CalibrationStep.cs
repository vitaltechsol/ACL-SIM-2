namespace ACL_SIM_2.ViewModels;

/// <summary>Where the setup window's calibration is (<see cref="CalibrationGuide.StepFor"/>).</summary>
public enum CalibrationStep
{
    /// <summary>Not calibrating.</summary>
    Idle,
    /// <summary>Step 1: hold the control at center, Set Center.</summary>
    SetCenter,
    /// <summary>Step 2: full left (Pitch: forward), Set Full Left.</summary>
    SetLeft,
    /// <summary>Step 3: full right (Pitch: back), Set Full Right.</summary>
    SetRight,
    /// <summary>Step 4: back to center by hand, then Done (offered only near center).</summary>
    ReturnToCenter,
    /// <summary>The motor moves the control (centering, or finding the stops): hands off.</summary>
    MotorMoving,
    /// <summary>Send position to simulator, last step: both ends by hand at flight torque, Accept Range.</summary>
    CheckRange,
}
