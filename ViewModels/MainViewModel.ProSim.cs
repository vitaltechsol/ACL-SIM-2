using System.ComponentModel;
using ACL_SIM_2.Models;
using ACL_SIM_2.Services.Simulator;

namespace ACL_SIM_2.ViewModels;

// ProSim: the connection, its state and the values shown in the main window (trims, positions, flight controls).
public partial class MainViewModel
{
    private double _pitchTrim;
    public double PitchTrim
    {
        get => _pitchTrim;
        set
        {
            if (Math.Abs(_pitchTrim - value) > 0.001)
            {
                _pitchTrim = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PitchTrim)));
            }
        }
    }

    private double _rollTrim;
    public double RollTrim
    {
        get => _rollTrim;
        set
        {
            if (Math.Abs(_rollTrim - value) > 0.001)
            {
                _rollTrim = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RollTrim)));
            }
        }
    }

    private double _rudderTrim;
    public double RudderTrim
    {
        get => _rudderTrim;
        set
        {
            if (Math.Abs(_rudderTrim - value) > 0.001)
            {
                _rudderTrim = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RudderTrim)));
            }
        }
    }

    /// <summary>The simulator this run connects to (chosen in Settings; a change applies at the next start).</summary>
    private SimulatorKind RunningSimulator => _proSimManager is MsfsPmdgManager ? SimulatorKind.MsfsPmdg : SimulatorKind.ProSim;

    public string SimulatorName => _proSimManager.SimulatorName;

    /// <summary>Label of <see cref="SimulatorAddress"/> in the main window.</summary>
    public string SimulatorAddressLabel => RunningSimulator == SimulatorKind.MsfsPmdg ? "MSFS PC" : "ProSim IP";

    /// <summary>ProSim IP, or MSFS host:port (<see cref="GlobalSettings.AddressFor"/>).</summary>
    private string _simulatorAddress = "127.0.0.1";
    public string SimulatorAddress
    {
        get => _simulatorAddress;
        set
        {
            if (_simulatorAddress != value)
            {
                _simulatorAddress = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SimulatorAddress)));
            }
        }
    }

    private ConnectionState _proSimConnectionState = ConnectionState.Disconnected;
    public ConnectionState ProSimConnectionState
    {
        get => _proSimConnectionState;
        set
        {
            if (_proSimConnectionState != value)
            {
                _proSimConnectionState = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ProSimConnectionState)));
                RefreshCommandStates();
            }
        }
    }

    private string _proSimStatusMessage = "Not connected";
    public string ProSimStatusMessage
    {
        get => _proSimStatusMessage;
        set
        {
            if (_proSimStatusMessage != value)
            {
                _proSimStatusMessage = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ProSimStatusMessage)));
            }
        }
    }

    // ProSim Axis Values
    private double _pitchProSimAxis;
    public double PitchProSimAxis
    {
        get => _pitchProSimAxis;
        set
        {
            if (Math.Abs(_pitchProSimAxis - value) > 0.001)
            {
                _pitchProSimAxis = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PitchProSimAxis)));
            }
        }
    }

    private double _rollProSimAxis;
    public double RollProSimAxis
    {
        get => _rollProSimAxis;
        set
        {
            if (Math.Abs(_rollProSimAxis - value) > 0.001)
            {
                _rollProSimAxis = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RollProSimAxis)));
            }
        }
    }

    private double _rudderProSimAxis;
    public double RudderProSimAxis
    {
        get => _rudderProSimAxis;
        set
        {
            if (Math.Abs(_rudderProSimAxis - value) > 0.001)
            {
                _rudderProSimAxis = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RudderProSimAxis)));
            }
        }
    }

    private double _tillerProSimAxis;
    public double TillerProSimAxis
    {
        get => _tillerProSimAxis;
        set
        {
            if (Math.Abs(_tillerProSimAxis - value) > 0.001)
            {
                _tillerProSimAxis = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TillerProSimAxis)));
            }
        }
    }

    // ProSim Flight Control Values (Pitch and Roll only)
    private double _pitchFlightControl;
    public double PitchFlightControl
    {
        get => _pitchFlightControl;
        set
        {
            if (Math.Abs(_pitchFlightControl - value) > 0.001)
            {
                _pitchFlightControl = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PitchFlightControl)));
            }
        }
    }

    private double _rollFlightControl;
    public double RollFlightControl
    {
        get => _rollFlightControl;
        set
        {
            if (Math.Abs(_rollFlightControl - value) > 0.001)
            {
                _rollFlightControl = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RollFlightControl)));
            }
        }
    }

    private void ProSimManager_OnConnectionStateChanged(object? sender, ConnectionStateEventArgs e)
    {
        // Update UI on main thread (without blocking the ProSim SDK thread)
        RunOnUi(() =>
        {
            ProSimConnectionState = e.State;
            ProSimStatusMessage = e.Message;
            LogError($"[{SimulatorName}] {e.Message}");

            if (ProSimConnectionState == ConnectionState.Connected)
                StartAutoCenterIfNeeded();
            else
                _proSimAxisValueReceived.Clear(); // positions are stale until ProSim sends them again
        });
    }

    // async void (command handler): an exception would crash the app, so it is logged here.
    private async void ToggleProSimConnection()
    {
        try
        {
            if (_proSimManager == null) return;

            if (ProSimConnectionState == ConnectionState.Connected)
            {
                _proSimManager.Disconnect();
            }
            else
            {
                await ConnectProSimAsync();
            }
        }
        catch (Exception ex)
        {
            LogError($"[{SimulatorName}] Connect / disconnect failed: {ex.Message}");
        }
    }

    private async System.Threading.Tasks.Task ConnectProSimAsync()
    {
        if (_proSimManager == null) return;

        try
        {
            await _proSimManager.ConnectAsync(SimulatorAddress);
        }
        catch (System.Exception ex)
        {
            LogError($"[{SimulatorName}] Connection error: {ex.Message}");
        }
    }

    private double GetProSimAxisValue(string axisName)
    {
        return axisName switch
        {
            "Pitch" => PitchProSimAxis,
            "Roll" => RollProSimAxis,
            "Rudder" => RudderProSimAxis,
            "Tiller" => TillerProSimAxis,
            _ => 512.0 // Default to center if unknown
        };
    }
}
