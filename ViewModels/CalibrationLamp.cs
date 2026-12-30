namespace ACL_SIM_2.ViewModels;

/// <summary>One of the calibration lamps (left / center / right, hands off) in the setup window.</summary>
public enum CalibrationLamp
{
    /// <summary>Not part of the current step.</summary>
    Off,
    /// <summary>The current step: move the control there (hands off lamp: let go soon).</summary>
    Active,
    /// <summary>Recorded in an earlier step.</summary>
    Set,
    /// <summary>The control is there now (hands off lamp: the motor is moving the control).</summary>
    Lit,
}
