using ACL_SIM_2.Models;
using ACL_SIM_2.Services.Simulator;

namespace ACL_SIM_2.Services.AxisControl;

// The control position sent to the simulator from the encoder (AxisSettings.SendPositionToSimulator).
public partial class AxisManager
{
    /// <summary>The simulator input this axis's control is (null for an axis name that is none of them).</summary>
    private readonly ControlInput? _controlInput;

    /// <summary>The simulator input of the axis called <paramref name="axisName"/>: Pitch = column, Roll = wheel, ...</summary>
    public static ControlInput? ControlInputFor(string axisName) => axisName.ToLowerInvariant() switch
    {
        "pitch" => ControlInput.Elevator,
        "roll" => ControlInput.Aileron,
        "rudder" => ControlInput.Rudder,
        "tiller" => ControlInput.Tiller,
        _ => null,
    };

    /// <summary>
    /// Whether the control position goes to the simulator now: the setting is on, the axis has been centered (the
    /// center is unknown before), and the motor is not finding the center or being calibrated (the control then
    /// goes to its stops or is moved by hand to set them, which the aircraft must not follow).
    /// </summary>
    private bool SendsPositionNow
        => _axis.Settings.SendPositionToSimulator && _centeringPerformed && !_isCenteringActive && !_axis.CalibrationMode;

    /// <summary>
    /// Encoder thread, after each reading: the control position, relative to the center found by Center Controls
    /// (not to the trim center: trim moves the control, and the simulator reads that as a potentiometer would), on
    /// the simulator's scale (<see cref="SimInputMath"/>). The simulator sends it on its own thread.
    /// </summary>
    private void SendPositionToSimulator(int encoder)
    {
        if (_simulator == null || _controlInput is not { } input || !SendsPositionNow) return;
        var fromCenter = encoder - _trimBaseCenterOffset;
        var value = SimInputMath.ToSimAxis(fromCenter, _axis.Settings);
        _simulator.SendControlInput(input, value);
        if (_sentRange.Note(fromCenter, value, Environment.TickCount64) is { } grown)
            _logger?.Log($"[{_name}] {grown}; Full Left / Right {_axis.Settings.FullLeftPosition:F0} / +{_axis.Settings.FullRightPosition:F0}");
    }

    /// <summary>The range sent since the last centering (logged as it grows: which side falls short, and by how much).</summary>
    private readonly SentRangeLog _sentRange = new();
}
