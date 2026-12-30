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

    /// <summary>The simulator this run connects to (chosen in Settings; saving another one restarts the app).</summary>
    private SimulatorKind RunningSimulator => _simulator.Kind;

    public string SimulatorName => _simulator.SimulatorName;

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

    private ConnectionState _simConnectionState = ConnectionState.Disconnected;
    public ConnectionState SimConnectionState
    {
        get => _simConnectionState;
        set
        {
            if (_simConnectionState != value)
            {
                _simConnectionState = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SimConnectionState)));
                RefreshCommandStates();
            }
        }
    }

    private string _simStatusMessage = "Not connected";
    public string SimStatusMessage
    {
        get => _simStatusMessage;
        set
        {
            if (_simStatusMessage != value)
            {
                _simStatusMessage = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SimStatusMessage)));
            }
        }
    }

    // ProSim Axis Values
    private double _pitchSimAxis;
    public double PitchSimAxis
    {
        get => _pitchSimAxis;
        set
        {
            if (Math.Abs(_pitchSimAxis - value) > 0.001)
            {
                _pitchSimAxis = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PitchSimAxis)));
            }
        }
    }

    private double _rollSimAxis;
    public double RollSimAxis
    {
        get => _rollSimAxis;
        set
        {
            if (Math.Abs(_rollSimAxis - value) > 0.001)
            {
                _rollSimAxis = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RollSimAxis)));
            }
        }
    }

    private double _rudderSimAxis;
    public double RudderSimAxis
    {
        get => _rudderSimAxis;
        set
        {
            if (Math.Abs(_rudderSimAxis - value) > 0.001)
            {
                _rudderSimAxis = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RudderSimAxis)));
            }
        }
    }

    private double _tillerSimAxis;
    public double TillerSimAxis
    {
        get => _tillerSimAxis;
        set
        {
            if (Math.Abs(_tillerSimAxis - value) > 0.001)
            {
                _tillerSimAxis = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TillerSimAxis)));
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

    private void Simulator_OnConnectionStateChanged(object? sender, ConnectionStateEventArgs e)
    {
        // Update UI on main thread (without blocking the ProSim SDK thread)
        RunOnUi(() =>
        {
            SimConnectionState = e.State;
            SimStatusMessage = e.Message;
            LogError($"[{SimulatorName}] {e.Message}");

            if (SimConnectionState == ConnectionState.Connected)
                StartAutoCenterIfNeeded();
            else
                _simAxisValueReceived.Clear(); // positions are stale until ProSim sends them again
        });
    }

    // async void (command handler): an exception would crash the app, so it is logged here.
    private async void ToggleSimulatorConnection()
    {
        try
        {
            if (_simulator == null) return;

            if (SimConnectionState == ConnectionState.Connected)
            {
                _simulator.Disconnect();
            }
            else
            {
                await ConnectSimulatorAsync();
            }
        }
        catch (Exception ex)
        {
            LogError($"[{SimulatorName}] Connect / disconnect failed: {ex.Message}");
        }
    }

    private async System.Threading.Tasks.Task ConnectSimulatorAsync()
    {
        if (_simulator == null) return;

        try
        {
            await _simulator.ConnectAsync(SimulatorAddress);
        }
        catch (System.Exception ex)
        {
            LogError($"[{SimulatorName}] Connection error: {ex.Message}");
        }
    }

    private double GetSimAxisValue(string axisName)
    {
        return axisName switch
        {
            "Pitch" => PitchSimAxis,
            "Roll" => RollSimAxis,
            "Rudder" => RudderSimAxis,
            "Tiller" => TillerSimAxis,
            _ => 512.0 // Default to center if unknown
        };
    }
}
