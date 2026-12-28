using ACL_SIM_2.Models;
using ACL_SIM_2.Services.Simulator;

namespace ACL_SIM_2.ViewModels;

// Limit max angle (Rudder, Tiller cards): works with the axis disabled and with either simulator, over SimConnect.
public partial class MainViewModel
{
    private readonly NoseWheelLimiter _noseWheelLimiter;
    /// <summary>Where MSFS is reached: the ProSim IP with ProSim (<see cref="GlobalSettings.SimConnectAddressFor"/>).</summary>
    private string _simConnectAddress;
    private readonly SteeringLimitSettings _rudderLimitSettings;
    private readonly SteeringLimitSettings _tillerLimitSettings;

    public SteeringLimitViewModel RudderLimit { get; }
    public SteeringLimitViewModel TillerLimit { get; }

    private void OnSteeringLimitChanged()
    {
        try
        {
            _settingsService.UpdateGlobalSettings(settings =>
            {
                settings.RudderSteeringLimit = _rudderLimitSettings;
                settings.TillerSteeringLimit = _tillerLimitSettings;
            });
        }
        catch (Exception ex)
        {
            LogError($"[Limit max angle] Could not save the setting: {ex.Message}");
        }
        ApplySteeringLimits();
    }

    private void ApplySteeringLimits()
        => _noseWheelLimiter.Configure(_simConnectAddress, _rudderLimitSettings.ActiveDegrees, _tillerLimitSettings.ActiveDegrees);

    private void ShowNoseWheelState(NoseWheelState state) => RunOnUi(() =>
    {
        RudderLimit.Show(state);
        TillerLimit.Show(state);
    });
}
