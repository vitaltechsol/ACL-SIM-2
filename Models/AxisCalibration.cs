namespace ACL_SIM_2.Models;

/// <summary>
/// The setup window's calibration steps (MANUAL.md, "Axis Setup – Position Calibration"): Set Center, Set Full Left, Set Full Right, Done.
/// Center sets <see cref="Axis.EncoderCenterOffset"/> to the raw encoder; Full Left / Full Right are stored as
/// distances from that center. While calibrating, the window shows the position relative to the center being set
/// (<see cref="DisplayPosition"/>). Works on the <see cref="Axis"/> only (no drive, no UI).
/// </summary>
public sealed class AxisCalibration
{
    /// <summary>ProSim (-100..+100 %) within this of 0 counts as at center for Set Center.</summary>
    public const double CenterTolerancePercent = 0.8;
    /// <summary>ProSim within this of -100 / +100 % counts as at full travel for Set Full Left / Right.</summary>
    public const double EndTolerancePercent = 2.0;
    /// <summary>
    /// Before Done the control is brought back to center by hand: within this fraction of the shorter side's travel of
    /// the center set (<see cref="IsNearCenter"/>), or Done is not offered.
    /// </summary>
    public const double DoneCenterToleranceFraction = 0.05;

    private readonly Axis _axis;
    private double _displayOffset; // -raw encoder at the center set this session, so the window shows center as 0

    public AxisCalibration(Axis axis) => _axis = axis ?? throw new ArgumentNullException(nameof(axis));

    public bool IsCenterSet { get; private set; }
    public bool IsFullLeftSet { get; private set; }
    public bool IsFullRightSet { get; private set; }

    /// <summary>Starts a calibration: no step done yet.</summary>
    public void Begin()
    {
        _displayOffset = 0;
        IsCenterSet = IsFullLeftSet = IsFullRightSet = false;
    }

    /// <summary>
    /// Whether the control (<paramref name="rawEncoder"/>) is back near the axis center: within
    /// <see cref="DoneCenterToleranceFraction"/> of the shorter side's travel (either sign: before Done the ends of a
    /// reversed motor are still on the wrong sides). True when there is no travel to measure against.
    /// </summary>
    public bool IsNearCenter(double rawEncoder)
    {
        var s = _axis.Settings;
        var travel = Math.Min(Math.Abs(s.FullLeftPosition), Math.Abs(s.FullRightPosition));
        if (travel <= 0) return true;
        return Math.Abs(rawEncoder - _axis.EncoderCenterOffset) <= travel * DoneCenterToleranceFraction;
    }

    /// <summary>The control position the window shows while calibrating: relative to the center set this session.</summary>
    public double DisplayPosition(double rawEncoder) => rawEncoder + _displayOffset;

    /// <summary>
    /// The control is at center: it becomes the axis center (<see cref="Axis.EncoderCenterOffset"/>; the raw
    /// encoder at center is never saved, <see cref="AxisSettings.CenterPosition"/> stays 0). Full Left and Full Right
    /// must be set again.
    /// </summary>
    public void SetCenter(double rawEncoder)
    {
        _displayOffset = -rawEncoder;
        _axis.Settings.CenterPosition = 0;
        _axis.EncoderCenterOffset = rawEncoder; // positions, torque and moves are relative to it from now on
        _axis.Settings.MotorStopsMeasured = false; // measured from the old center: measured again at Done
        IsCenterSet = true;
        IsFullLeftSet = false;
        IsFullRightSet = false;
    }

    /// <summary>The control is at full left: saves its distance from center. Full Right must be set again.</summary>
    /// <returns>The distance saved.</returns>
    public double SetFullLeft(double rawEncoder)
    {
        var relative = DisplayPosition(rawEncoder);
        _axis.Settings.FullLeftPosition = relative;
        _axis.Settings.MotorStopsMeasured = false;
        IsFullLeftSet = true;
        IsFullRightSet = false;
        return relative;
    }

    /// <summary>The control is at full right: saves its distance from center.</summary>
    /// <returns>The distance saved.</returns>
    public double SetFullRight(double rawEncoder)
    {
        var relative = DisplayPosition(rawEncoder);
        _axis.Settings.FullRightPosition = relative;
        _axis.Settings.MotorStopsMeasured = false;
        IsFullRightSet = true;
        return relative;
    }

    /// <summary>
    /// Done. When both ends were set this session and full left came out right of full right, the encoder counts
    /// the other way: both distances change sign and <see cref="AxisSettings.ReversedMotor"/> is set. The axis
    /// center stays the one set this session (unchanged when Set Center was not used); when Motor Reversed was just
    /// turned on, it changes sign with the encoder.
    /// </summary>
    /// <returns>True when the motor was found reversed.</returns>
    public bool Finish()
    {
        var settings = _axis.Settings;
        var reversed = IsFullRightSet && settings.FullLeftPosition > settings.FullRightPosition;
        var encoderFlipped = reversed && !settings.ReversedMotor;
        if (reversed)
        {
            settings.FullLeftPosition *= -1;
            settings.FullRightPosition *= -1;
            settings.ReversedMotor = true;
        }

        if (IsFullLeftSet && IsFullRightSet) settings.Calibrated = true; // both ends known: centering may run
        if (IsCenterSet) _axis.EncoderCenterOffset = -_displayOffset;
        if (encoderFlipped)
        {
            _axis.EncoderCenterOffset = -_axis.EncoderCenterOffset; // the encoder counts the other way now
            settings.MotorStopsMeasured = false;
        }
        _displayOffset = 0;
        return reversed;
    }

    /// <summary>
    /// Whether ProSim (-100..+100 %) shows the control where the next step expects it. Always true for an axis that
    /// sends its own position (<see cref="AxisSettings.SendPositionToSimulator"/>): the simulator only reads back what
    /// the app sends, which says nothing of the control.
    /// </summary>
    public bool ProSimMatchesNextStep(double proSimPercent)
    {
        if (_axis.Settings.SendPositionToSimulator) return true;
        if (!IsCenterSet) return Math.Abs(proSimPercent) <= CenterTolerancePercent;
        if (!IsFullLeftSet) return Math.Abs(proSimPercent + 100.0) <= EndTolerancePercent;
        return Math.Abs(proSimPercent - 100.0) <= EndTolerancePercent;
    }
}
