using System;
using System.Windows;
using EasyModbus;
using EasyModbus.Exceptions;

namespace ACL_SIM_2.Services
{
    /// <summary>How <see cref="AxisTorqueControl.SetTorqueBoth"/> writes the forward/backward torque registers.</summary>
    public enum TorquePairWriteMode
    {
        /// <summary>Not yet known: the next write tries one Write Multiple Registers command and checks it by reading back.</summary>
        Unverified,
        /// <summary>The drive accepts Write Multiple Registers: both registers in one command (one round trip).</summary>
        Multiple,
        /// <summary>Fallback: two Write Single Register commands (two round trips).</summary>
        Single
    }

    /// <summary>
    /// Controls motor torque via Modbus TCP (RS485 gateway) using EasyModbus.
    /// When constructed with enabled==false the class is inert and will not attempt connections.
    /// Accepts an external shared ModbusClient to avoid multiple connections per axis.
    /// </summary>
    public class AxisTorqueControl : IDisposable
    {
        /// <summary>Forward torque limit register (Pn008).</summary>
        public const int ForwardTorqueRegister = 8;

        /// <summary>Backward torque limit register (Pn009), written negated. Must stay adjacent to <see cref="ForwardTorqueRegister"/>.</summary>
        public const int BackwardTorqueRegister = 9;

        /// <summary>
        /// An unchanged torque pair is skipped, but re-sent at least this often so the drive recovers from a lost
        /// write or a drive reset without waiting for the torque to change.
        /// </summary>
        public const int TorqueRefreshIntervalMs = 250;

        private readonly bool _enabled;
        private readonly byte _driverId;
        private readonly IModbusRegisters _registers;
        private readonly object _modbusLock; // Shared lock for thread-safe Modbus access
        private readonly IAppLogger? _logger;
        private readonly Func<long> _clock;

        // Last torque pair the drive is known to hold (guarded by _modbusLock).
        private bool _hasLastTorque;
        private int _lastForward;
        private int _lastBackward;
        private long _lastTorqueWriteTick;
        private readonly int[] _pairBuffer = new int[2];
        private TorquePairWriteMode _pairWriteMode = TorquePairWriteMode.Unverified;

        /// <summary>
        /// Constructor that accepts a shared external ModbusClient managed by EncoderManager.
        /// </summary>
        public AxisTorqueControl(bool enabled, int driverId, ModbusClient sharedClient, object modbusLock, IAppLogger? logger = null)
            : this(enabled, driverId, new EasyModbusRegisters(sharedClient ?? throw new ArgumentNullException(nameof(sharedClient))), modbusLock, logger)
        {
        }

        /// <summary>
        /// Constructor over any register transport (used by tests). <paramref name="clock"/> returns milliseconds
        /// (defaults to <see cref="Environment.TickCount64"/>).
        /// </summary>
        public AxisTorqueControl(bool enabled, int driverId, IModbusRegisters registers, object modbusLock, IAppLogger? logger = null, Func<long>? clock = null)
        {
            _enabled = enabled;
            _driverId = (byte)driverId;
            _registers = registers ?? throw new ArgumentNullException(nameof(registers));
            _modbusLock = modbusLock ?? throw new ArgumentNullException(nameof(modbusLock));
            _logger = logger;
            _clock = clock ?? (() => Environment.TickCount64);

            if (_enabled)
            {
                try
                {
                    if (Application.Current != null)
                        Application.Current.Exit += OnAppExit;
                }
                catch { }
            }
        }

        /// <summary>How the torque pair is currently written (diagnostics and tests).</summary>
        public TorquePairWriteMode PairWriteMode
        {
            get { lock (_modbusLock) return _pairWriteMode; }
        }

        // Connection is managed by EncoderManager, no need for EnsureConnected()

        /// <summary>
        /// Set forward torque register for the configured driver.
        /// </summary>
        public void SetTorqueRight(int fwrdVal)
        {
            if (!_enabled) return;

            lock (_modbusLock)
            {
                _hasLastTorque = false;
                if (!_registers.Connected) return;
                _registers.WriteSingleRegister(_driverId, ForwardTorqueRegister, fwrdVal);
            }
        }

        /// <summary>
        /// Set backward torque register for the configured driver (written negated).
        /// </summary>
        public void SetTorqueLeft(int backWrd)
        {
            if (!_enabled) return;

            lock (_modbusLock)
            {
                _hasLastTorque = false;
                if (!_registers.Connected) return;
                _registers.WriteSingleRegister(_driverId, BackwardTorqueRegister, backWrd * -1);
            }
        }

        /// <summary>
        /// Set both forward and backward torque registers for the configured driver.
        /// Skips the write when the drive already holds this pair (re-sent every <see cref="TorqueRefreshIntervalMs"/>).
        /// Writes both registers in one command when the drive supports it, otherwise as two single writes.
        /// Returns true when a write was sent.
        /// </summary>
        public bool SetTorqueBoth(int fwrdVal, int backWrd)
        {
            if (!_enabled) return false;

            lock (_modbusLock)
            {
                if (!_registers.Connected)
                {
                    // After a reconnect the drive may have been reset: always write again.
                    _hasLastTorque = false;
                    return false;
                }

                var now = _clock();
                if (_hasLastTorque && fwrdVal == _lastForward && backWrd == _lastBackward &&
                    now - _lastTorqueWriteTick < TorqueRefreshIntervalMs)
                {
                    return false;
                }

                try
                {
                    WriteTorquePair(fwrdVal, backWrd);
                }
                catch
                {
                    _hasLastTorque = false; // unknown what the drive holds now
                    throw;
                }

                _hasLastTorque = true;
                _lastForward = fwrdVal;
                _lastBackward = backWrd;
                _lastTorqueWriteTick = now;
                return true;
            }
        }

        // Caller holds _modbusLock.
        private void WriteTorquePair(int forward, int backward)
        {
            if (_pairWriteMode == TorquePairWriteMode.Single)
            {
                WriteTorquePairSingle(forward, backward);
                return;
            }

            _pairBuffer[0] = forward;
            _pairBuffer[1] = -backward;

            if (_pairWriteMode == TorquePairWriteMode.Multiple)
            {
                _registers.WriteMultipleRegisters(_driverId, ForwardTorqueRegister, _pairBuffer);
                return;
            }

            // Unverified: try one command; fall back to single writes if the drive rejects or ignores it.
            try
            {
                _registers.WriteMultipleRegisters(_driverId, ForwardTorqueRegister, _pairBuffer);
            }
            catch (Exception ex) when (IsDriveRejection(ex))
            {
                UseSingleWrites($"drive rejected Write Multiple Registers ({ex.GetType().Name})");
                WriteTorquePairSingle(forward, backward);
                return;
            }

            int[] readBack;
            try
            {
                readBack = _registers.ReadHoldingRegisters(_driverId, ForwardTorqueRegister, 2);
            }
            catch (Exception ex) when (IsDriveRejection(ex))
            {
                // The write was accepted but the registers cannot be read back: trust the accepted write.
                _pairWriteMode = TorquePairWriteMode.Multiple;
                _logger?.Log($"[Driver {_driverId}] Torque pair: one-command write accepted (read-back unavailable)");
                return;
            }
            catch
            {
                return; // transient read error: the write itself went through; verify on the next write
            }

            if (readBack.Length >= 2 &&
                unchecked((short)readBack[0]) == forward &&
                unchecked((short)readBack[1]) == -backward)
            {
                _pairWriteMode = TorquePairWriteMode.Multiple;
                _logger?.Log($"[Driver {_driverId}] Torque pair: one-command write verified");
                return;
            }

            UseSingleWrites($"read-back mismatch after one-command write (wrote {forward}/{-backward}, " +
                            $"read {(readBack.Length > 0 ? unchecked((short)readBack[0]) : 0)}/{(readBack.Length > 1 ? unchecked((short)readBack[1]) : 0)})");
            WriteTorquePairSingle(forward, backward);
        }

        private void WriteTorquePairSingle(int forward, int backward)
        {
            _registers.WriteSingleRegister(_driverId, ForwardTorqueRegister, forward);
            _registers.WriteSingleRegister(_driverId, BackwardTorqueRegister, backward * -1);
        }

        private void UseSingleWrites(string reason)
        {
            _pairWriteMode = TorquePairWriteMode.Single;
            _logger?.Log($"[Driver {_driverId}] Torque pair: using two single-register writes ({reason})");
        }

        /// <summary>Modbus exception responses meaning the drive does not support this request (codes 01-03).</summary>
        private static bool IsDriveRejection(Exception ex) =>
            ex is FunctionCodeNotSupportedException ||
            ex is StartingAddressInvalidException ||
            ex is QuantityInvalidException;

        /// <summary>
        /// Set self-centering speed register for the configured driver.
        /// </summary>
        public void SetCenteringSpeed(int speed)
        {
            if (!_enabled) return;

            lock (_modbusLock)
            {
                if (!_registers.Connected) return;
                _registers.WriteSingleRegister(_driverId, 51, speed);
            }
        }

        /// <summary>
        /// Set Motor Response (register 192 = Pn192, current loop proportional gain) for the configured driver.
        /// </summary>
        public void SetMotorResponse(int gain)
        {
            if (!_enabled) return;

            lock (_modbusLock)
            {
                if (!_registers.Connected) return;
                _registers.WriteSingleRegister(_driverId, 192, gain);
            }
        }

        /// <summary>
        /// Reads, in one request, the average torque the drive puts out (Dn02, register 370, signed % of rated torque — the
        /// same scale as the torque limit registers) and its position deviation (Dn03, register 371: command minus feedback,
        /// drive sign). Used by the autopilot override and the trim trace. False when disabled, disconnected or the read failed.
        /// </summary>
        public bool TryReadDriveTorqueAndDeviation(out int torque, out int deviation)
        {
            torque = deviation = 0;
            if (!_enabled) return false;

            lock (_modbusLock)
            {
                if (!_registers.Connected) return false;
                try
                {
                    var values = _registers.ReadHoldingRegisters(_driverId, 370, 2);
                    if (values.Length < 2) return false;
                    torque = unchecked((short)values[0]);
                    deviation = unchecked((short)values[1]);
                    return true;
                }
                catch
                {
                    return false;
                }
            }
        }

        /// <summary>
        /// Disconnect is not called - shared ModbusClient is managed by EncoderManager.
        /// </summary>
        public void Disconnect()
        {
            // External client managed by EncoderManager - do nothing
        }

        private void OnAppExit(object? sender, ExitEventArgs e)
        {
            Disconnect();
        }

        public void Dispose()
        {
            try
            {
                if (Application.Current != null)
                    Application.Current.Exit -= OnAppExit;
            }
            catch { }

            Disconnect();
            GC.SuppressFinalize(this);
        }
    }
}
