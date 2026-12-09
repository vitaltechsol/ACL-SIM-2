using System.ComponentModel;
using System.Windows;
using ACL_SIM_2.Models;
using ACL_SIM_2.Services.AxisControl;
using ACL_SIM_2.Services.Hardware;

namespace ACL_SIM_2.ViewModels;

// Axes: each axis's Modbus connection, encoder and AxisManager (StartAxis / StopAxis), and the Enabled checkbox.
public partial class MainViewModel
{
    private AxisModbusRegistry? _modbusRegistry;
    private readonly Dictionary<string, AxisEncoder> _axisEncoders = new Dictionary<string, AxisEncoder>();

    private AxisEncoder CreateEncoder(string axisName, AxisViewModel axisVm, EasyModbus.ModbusClient modbusClient, object modbusLock)
    {
        var encoder = new AxisEncoder(modbusClient, axisName, () => axisVm.IsReversed, modbusLock, pollIntervalMs: 10);
        WireEncoderEvents(axisName, axisVm, encoder);
        _axisEncoders[axisName] = encoder;
        return encoder;
    }

    private void DisposeEncoder(string axisName)
    {
        if (_axisEncoders.TryGetValue(axisName, out var encoder))
        {
            try { encoder.Dispose(); } catch { }
            _axisEncoders.Remove(axisName);
        }
    }

    private void WireEncoderEvents(string axisName, AxisViewModel axisVm, AxisEncoder encoder)
    {
        encoder.ConnectionChanged += (connected) =>
        {
            try
            {
                Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                {
                    axisVm.ConnectionState = connected
                        ? AxisViewModel.EncoderConnectionState.Connected
                        : AxisViewModel.EncoderConnectionState.Failed;
                    if (connected)
                        LogError($"[{axisName}] RS485 TCP link established (waiting for Servo Driver response...)");
                }));
            }
            catch { }
        };

        encoder.FirstReadSucceeded += () =>
        {
            try
            {
                Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                    LogError($"[{axisName}] RS485 Modbus ready - motor driver responding")));
            }
            catch { }
        };

        encoder.ErrorOccurred += (errorMsg) =>
        {
            try
            {
                Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                    LogError(errorMsg)));
            }
            catch { }
        };
    }

    private void InitializeModbus()
    {
        _modbusRegistry = new AxisModbusRegistry();

        // One axis failing does not stop the others.
        foreach (var axisName in AxisNames)
        {
            if (!_axes[axisName].Enabled) continue;
            try
            {
                StartAxis(axisName);
            }
            catch (Exception ex)
            {
                LogError($"[{axisName}] Axis setup failed at startup: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Connects one axis (startup, Enabled turned on, new connection settings): its shared Modbus connection, the
    /// encoder, the <see cref="AxisManager"/> wired to both, and the drive parameters (Pn051 centering speed, Pn192
    /// Motor Response). False without an RS485 IP or Modbus registry.
    /// </summary>
    private bool StartAxis(string axisName)
    {
        var axisVm = _axes[axisName];
        var settings = _axisSettings[axisName];
        if (_modbusRegistry == null || string.IsNullOrWhiteSpace(settings.RS485Ip)) return false;

        _modbusRegistry.Register(axisName, settings.RS485Ip, (byte)settings.DriverId);
        var modbusClient = _modbusRegistry.GetModbusClient(axisName);
        var modbusLock = _modbusRegistry.GetModbusLock(axisName);
        if (modbusClient == null || modbusLock == null) return false;

        var encoder = CreateEncoder(axisName, axisVm, modbusClient, modbusLock);
        var manager = new AxisManager(axisName, axisVm.Underlying, axisVm, modbusClient, modbusLock, _proSimManager, _appLogger, encoder, _settingsService);
        _axisManagers[axisName] = manager;

        manager.ApplyCenteringSpeed(); // the configured speed, or 0 for Pitch / Rudder without hydraulic power
        manager.SendMotorResponse(AxisSettings.ConvertMotorResponseToActual(settings.MotorResponse));
        return true;
    }

    /// <summary>
    /// Disconnects one axis (Enabled turned off, new connection settings) in the same order as at exit: the
    /// <see cref="AxisManager"/> first (its tasks stop; one Pstop while the connection is still up), then the encoder,
    /// then the Modbus connection.
    /// </summary>
    private void StopAxis(string axisName)
    {
        if (_axisManagers.TryGetValue(axisName, out var manager))
        {
            try { manager?.Dispose(); } catch (Exception ex) { LogError($"[{axisName}] Axis manager stop failed: {ex.Message}"); }
            _axisManagers[axisName] = null;
        }
        DisposeEncoder(axisName);
        _modbusRegistry?.Unregister(axisName);
    }

    private void HandleAxisEnabledChanged(string axisName, AxisViewModel vm, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(AxisViewModel.Enabled)) return;

        try
        {
            _settingsService.SaveAxisSettings(axisName, vm.Underlying.Settings);
        }
        catch (Exception ex)
        {
            LogError($"[{axisName}] Could not save the Enabled setting: {ex.Message}");
        }

        if (_modbusRegistry == null) return;

        if (vm.Enabled)
        {
            if (string.IsNullOrWhiteSpace(_axisSettings[axisName].RS485Ip))
            {
                LogError($"[{axisName}] enabled");
                LogError($"[{axisName}] RS485 IP is missing");
                return;
            }
            try
            {
                StartAxis(axisName);
                LogError($"[{axisName}] Encoder and torque control enabled");
            }
            catch (Exception ex)
            {
                LogError($"[{axisName}] Failed to enable encoder: {ex.Message}");
            }
        }
        else
        {
            try
            {
                StopAxis(axisName);
                LogError($"[{axisName}] Encoder and torque control disabled");
            }
            catch (Exception ex)
            {
                LogError($"[{axisName}] Failed to disable encoder: {ex.Message}");
            }
        }
    }
}
