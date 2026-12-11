using System.IO;
using ACL_SIM_2.Services.Hardware;
using EasyModbus;

namespace ACL_SIM_2.Tests;

public class AxisTorqueControlTests
{
    private static AxisTorqueControl Make(bool enabled) =>
        new AxisTorqueControl(enabled, 1, new ModbusClient(), new object());

    [Fact]
    public void Constructor_NullClient_Throws() =>
        Assert.Throws<ArgumentNullException>(() => new AxisTorqueControl(true, 1, (ModbusClient)null!, new object()));

    [Fact]
    public void Constructor_NullRegisters_Throws() =>
        Assert.Throws<ArgumentNullException>(() => new AxisTorqueControl(true, 1, (IModbusRegisters)null!, new object()));

    // ---- Torque pair writes (fake register bus) ----

    private sealed class FakeRegisters : IModbusRegisters
    {
        public bool Connected { get; set; } = true;
        public bool RejectMultiple { get; set; }
        public bool IgnoreMultiple { get; set; }      // accepts the command but does not store it
        public bool RejectRead { get; set; }
        public Exception? FailNextWrite { get; set; }
        public readonly Dictionary<int, int> Regs = new();
        public readonly List<string> Calls = new();

        public void WriteSingleRegister(byte unitId, int address, int value)
        {
            ThrowIfFailing();
            Calls.Add($"single {address}={value}");
            Regs[address] = value;
        }

        public void WriteMultipleRegisters(byte unitId, int address, int[] values)
        {
            ThrowIfFailing();
            Calls.Add($"multi {address}={string.Join(",", values)}");
            if (RejectMultiple) throw new EasyModbus.Exceptions.FunctionCodeNotSupportedException("illegal function");
            if (IgnoreMultiple) return;
            for (var i = 0; i < values.Length; i++) Regs[address + i] = values[i];
        }

        public int[] ReadHoldingRegisters(byte unitId, int address, int quantity)
        {
            Calls.Add($"read {address}x{quantity}");
            if (RejectRead) throw new EasyModbus.Exceptions.StartingAddressInvalidException("illegal address");
            var result = new int[quantity];
            for (var i = 0; i < quantity; i++)
                result[i] = Regs.TryGetValue(address + i, out var v) ? (ushort)v : 0; // the bus returns raw 16-bit words
            return result;
        }

        private void ThrowIfFailing()
        {
            var ex = FailNextWrite;
            FailNextWrite = null;
            if (ex != null) throw ex;
        }

        public int Writes => Calls.Count(c => !c.StartsWith("read"));
    }

    private static (AxisTorqueControl control, FakeRegisters bus, Action<long> advance) MakeFake(Action<FakeRegisters>? cfg = null)
    {
        var bus = new FakeRegisters();
        cfg?.Invoke(bus);
        long now = 1000;
        var control = new AxisTorqueControl(true, 1, bus, new object(), clock: () => now);
        return (control, bus, ms => now += ms);
    }

    [Fact]
    public void SetTorqueBoth_FirstWrite_UsesOneCommand_AndVerifiesByReadBack()
    {
        var (t, bus, _) = MakeFake();
        Assert.True(t.SetTorqueBoth(90, 90));
        Assert.Equal(new[] { "multi 8=90,-90", "read 8x2" }, bus.Calls);
        Assert.Equal(TorquePairWriteMode.Multiple, t.PairWriteMode);
        Assert.Equal(90, bus.Regs[8]);
        Assert.Equal(-90, bus.Regs[9]);
    }

    [Fact]
    public void SetTorqueBoth_AfterVerification_OneCommandPerWrite_NoMoreReads()
    {
        var (t, bus, _) = MakeFake();
        t.SetTorqueBoth(90, 90);
        bus.Calls.Clear();
        t.SetTorqueBoth(91, 91);
        Assert.Equal(new[] { "multi 8=91,-91" }, bus.Calls);
    }

    [Fact]
    public void SetTorqueBoth_UnchangedValue_IsSkipped()
    {
        var (t, bus, advance) = MakeFake();
        t.SetTorqueBoth(90, 90);
        var writes = bus.Writes;
        advance(10);
        Assert.False(t.SetTorqueBoth(90, 90));
        Assert.Equal(writes, bus.Writes);
    }

    [Fact]
    public void SetTorqueBoth_UnchangedValue_IsResentAfterRefreshInterval()
    {
        var (t, bus, advance) = MakeFake();
        t.SetTorqueBoth(90, 90);
        advance(AxisTorqueControl.TorqueRefreshIntervalMs);
        Assert.True(t.SetTorqueBoth(90, 90));
    }

    [Fact]
    public void SetTorqueBoth_ChangedValue_IsWrittenImmediately()
    {
        var (t, _, _) = MakeFake();
        t.SetTorqueBoth(90, 90);
        Assert.True(t.SetTorqueBoth(90, 91));
    }

    [Fact]
    public void SetTorqueBoth_DriveRejectsMultiple_FallsBackToSingleWrites()
    {
        var (t, bus, _) = MakeFake(b => b.RejectMultiple = true);
        Assert.True(t.SetTorqueBoth(90, 90));
        Assert.Equal(TorquePairWriteMode.Single, t.PairWriteMode);
        Assert.Equal(90, bus.Regs[8]);
        Assert.Equal(-90, bus.Regs[9]);

        bus.Calls.Clear();
        t.SetTorqueBoth(60, 60);
        Assert.Equal(new[] { "single 8=60", "single 9=-60" }, bus.Calls); // never retries the one-command write
    }

    [Fact]
    public void SetTorqueBoth_DriveIgnoresMultiple_ReadBackMismatch_FallsBackToSingleWrites()
    {
        var (t, bus, _) = MakeFake(b => b.IgnoreMultiple = true);
        t.SetTorqueBoth(90, 90);
        Assert.Equal(TorquePairWriteMode.Single, t.PairWriteMode);
        Assert.Equal(90, bus.Regs[8]);
        Assert.Equal(-90, bus.Regs[9]);
    }

    [Fact]
    public void SetTorqueBoth_ReadBackUnsupported_TrustsAcceptedOneCommandWrite()
    {
        var (t, _, _) = MakeFake(b => b.RejectRead = true);
        t.SetTorqueBoth(90, 90);
        Assert.Equal(TorquePairWriteMode.Multiple, t.PairWriteMode);
    }

    [Fact]
    public void SetTorqueBoth_WriteFailure_Throws_AndNextCallWritesAgain()
    {
        var (t, bus, _) = MakeFake();
        t.SetTorqueBoth(90, 90);
        bus.FailNextWrite = new System.IO.IOException("timeout");
        Assert.Throws<System.IO.IOException>(() => t.SetTorqueBoth(95, 95));
        Assert.True(t.SetTorqueBoth(90, 90)); // drive state unknown after a failed write: not skipped
        Assert.Equal(TorquePairWriteMode.Multiple, t.PairWriteMode); // a transport error is not a reason to fall back
    }

    [Fact]
    public void SetTorqueBoth_Disconnected_WritesNothing_AndRewritesAfterReconnect()
    {
        var (t, bus, _) = MakeFake();
        t.SetTorqueBoth(90, 90);
        bus.Connected = false;
        Assert.False(t.SetTorqueBoth(90, 90));
        bus.Connected = true;
        Assert.True(t.SetTorqueBoth(90, 90));
    }

    [Fact]
    public void SetTorqueRight_InvalidatesCache_SoTheNextPairIsWritten()
    {
        var (t, _, _) = MakeFake();
        t.SetTorqueBoth(90, 90);
        t.SetTorqueRight(10);
        Assert.True(t.SetTorqueBoth(90, 90));
    }

    [Fact]
    public void SetTorqueBoth_Disabled_WritesNothing()
    {
        var bus = new FakeRegisters();
        var t = new AxisTorqueControl(false, 1, bus, new object());
        Assert.False(t.SetTorqueBoth(90, 90));
        Assert.Empty(bus.Calls);
    }

    [Fact]
    public void Constructor_NullLock_Throws() =>
        Assert.Throws<ArgumentNullException>(() => new AxisTorqueControl(true, 1, new ModbusClient(), null!));

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // enabled but disconnected: must silently skip
    public void Setters_DoNotThrow_WhenDisabledOrDisconnected(bool enabled)
    {
        using var t = Make(enabled);
        t.SetTorqueRight(10); t.SetTorqueLeft(10); t.SetTorqueBoth(10, 10);
        t.SetCenteringSpeed(100); t.SetMotorResponse(50);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TryReadDriveTorqueAndDeviation_ReadsNothing_WhenDisabledOrDisconnected(bool enabled)
    {
        using var t = Make(enabled);
        Assert.False(t.TryReadDriveTorqueAndDeviation(out var torque, out var deviation));
        Assert.Equal(0, torque);
        Assert.Equal(0, deviation);
    }

    // ---- Centering speed (Pn051): the caller retries when the value did not reach the drive ----

    [Fact]
    public void SetCenteringSpeed_Connected_WritesRegister51_AndReportsSuccess()
    {
        var (t, bus, _) = MakeFake();
        Assert.True(t.SetCenteringSpeed(0));
        Assert.Equal(0, bus.Regs[51]);
    }

    [Fact]
    public void SetCenteringSpeed_Disconnected_ReportsNotWritten()
    {
        var (t, bus, _) = MakeFake(b => b.Connected = false);
        Assert.False(t.SetCenteringSpeed(0));
        Assert.Equal(0, bus.Writes);
    }

    [Fact]
    public void SetCenteringSpeed_FailedWrite_Throws()
    {
        var (t, _, _) = MakeFake(b => b.FailNextWrite = new IOException("timeout"));
        Assert.Throws<IOException>(() => t.SetCenteringSpeed(0));
    }

    [Fact]
    public void SetCenteringSpeed_Disabled_HasNothingToWrite()
    {
        var bus = new FakeRegisters();
        var t = new AxisTorqueControl(false, 1, bus, new object());
        Assert.True(t.SetCenteringSpeed(0));
        Assert.Equal(0, bus.Writes);
    }

    // ---- Motor Response (Pn192): the caller sends it again when it did not reach the drive ----

    [Fact]
    public void SetMotorResponse_Connected_WritesRegister192_AndReportsSuccess()
    {
        var (t, bus, _) = MakeFake();
        Assert.True(t.SetMotorResponse(120));
        Assert.Equal(120, bus.Regs[192]);
    }

    [Fact]
    public void SetMotorResponse_Disconnected_ReportsNotWritten()
    {
        var (t, bus, _) = MakeFake(b => b.Connected = false);
        Assert.False(t.SetMotorResponse(120));
        Assert.Equal(0, bus.Writes);
    }

    [Fact]
    public void Dispose_Twice_DoesNotThrow()
    {
        var t = Make(true); t.Dispose(); t.Dispose();
    }
}
