namespace ACL_SIM_2.Services.Hardware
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
}
