using System.Globalization;
using ACL_SIM_2.Models;
using ACL_SIM_2.Services.Simulator;

namespace ACL_SIM_2.ViewModels;

/// <summary>"Limit max angle" on the Rudder and Tiller cards: the switch, the angle, and the nose wheel's angle.</summary>
public class SteeringLimitViewModel : ViewModelBase
{
    private readonly SteeringLimitSettings _settings;
    private readonly Action _changed;
    private string _angleText = "";
    private string _angleTip = "";
    private bool _isApplied;

    /// <param name="changed">Called when the user changes a setting: saves and applies it.</param>
    public SteeringLimitViewModel(SteeringLimitSettings settings, Action changed)
    {
        _settings = settings;
        _changed = changed;
    }

    public bool Enabled
    {
        get => _settings.Enabled;
        set { if (SetProperty(_settings.Enabled, value, v => _settings.Enabled = v)) _changed(); }
    }

    /// <summary>
    /// The angle as typed: "." or "," for decimals, one outside the range is moved into it, and anything that is not
    /// a number puts the old one back.
    /// </summary>
    public string MaxDegreesText
    {
        get => _settings.MaxDegrees.ToString("0.##", CultureInfo.InvariantCulture);
        set
        {
            var old = _settings.MaxDegrees;
            if (double.TryParse((value ?? "").Trim().TrimEnd('°').Replace(',', '.'), NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture, out var degrees) && double.IsFinite(degrees)) // "nan" is a number to TryParse
                _settings.MaxDegrees = degrees;
            OnPropertyChanged(); // also when it did not change: the box shows what is used
            if (_settings.MaxDegrees != old) _changed();
        }
    }

    /// <summary>The nose wheel's angle in MSFS, or why the limit does not work now.</summary>
    public string AngleText { get => _angleText; private set => SetProperty(ref _angleText, value); }

    public string AngleTip { get => _angleTip; private set => SetProperty(ref _angleTip, value); }

    /// <summary>MSFS is connected: the limit is in use (otherwise <see cref="AngleText"/> is a warning).</summary>
    public bool IsApplied { get => _isApplied; private set => SetProperty(ref _isApplied, value); }

    public void Show(NoseWheelState state)
    {
        IsApplied = state.Connection == ConnectionState.Connected;
        AngleText = state.Connection switch
        {
            ConnectionState.Connected => $"Wheel {Degrees(state.WheelDegrees)}",
            ConnectionState.Connecting => "Connecting to MSFS...",
            ConnectionState.Failed => "MSFS not connected",
            _ => "",
        };
        AngleTip = IsApplied
            ? "The nose wheel's angle in MSFS (rudder pedals and tiller together)."
            : state.Message;
    }

    private static string Degrees(double value)
    {
        var rounded = Math.Round(value, 1);
        return (rounded == 0 ? 0 : rounded).ToString("0.0", CultureInfo.InvariantCulture) + "°"; // no "-0.0"
    }
}
