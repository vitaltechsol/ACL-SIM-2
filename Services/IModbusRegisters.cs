using EasyModbus;

namespace ACL_SIM_2.Services
{
    /// <summary>
    /// The register operations <see cref="AxisTorqueControl"/> needs, so its write logic can be tested without hardware.
    /// Implementations are not thread-safe; callers hold the axis Modbus lock.
    /// </summary>
    public interface IModbusRegisters
    {
        bool Connected { get; }
        void WriteSingleRegister(byte unitId, int address, int value);
        void WriteMultipleRegisters(byte unitId, int address, int[] values);
        int[] ReadHoldingRegisters(byte unitId, int address, int quantity);
    }

    /// <summary><see cref="IModbusRegisters"/> over a shared EasyModbus <see cref="ModbusClient"/>.</summary>
    public sealed class EasyModbusRegisters : IModbusRegisters
    {
        private readonly ModbusClient _client;

        public EasyModbusRegisters(ModbusClient client) => _client = client;

        public bool Connected => _client.Connected;

        public void WriteSingleRegister(byte unitId, int address, int value)
        {
            _client.UnitIdentifier = unitId;
            _client.WriteSingleRegister(address, value);
        }

        public void WriteMultipleRegisters(byte unitId, int address, int[] values)
        {
            _client.UnitIdentifier = unitId;
            _client.WriteMultipleRegisters(address, values);
        }

        public int[] ReadHoldingRegisters(byte unitId, int address, int quantity)
        {
            _client.UnitIdentifier = unitId;
            return _client.ReadHoldingRegisters(address, quantity);
        }
    }
}
