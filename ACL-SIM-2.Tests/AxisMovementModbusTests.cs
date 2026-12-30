using ACL_SIM_2.Models;
using ACL_SIM_2.Services.Hardware;
using EasyModbus;

namespace ACL_SIM_2.Tests;

/// <summary>
/// <see cref="AxisMovement"/> against a real in-process Modbus TCP server.
/// Verifies moves are computed from a fresh command position (feedback + deviation),
/// not from the cached encoder value alone.
/// Registers: feedback 379/380 (low/high), deviation 371, slot-0 pulses 120 (high) / 121 (low).
/// </summary>
public class AxisMovementModbusTests : IDisposable
{
    private static int _nextPort = 15120;

    private readonly ModbusServer _server = new();
    private readonly ModbusClient _client;
    private readonly AxisEncoder _encoder;
    private readonly object _lock = new();

    public AxisMovementModbusTests()
    {
        var port = Interlocked.Increment(ref _nextPort);
        _server.Port = port;
        _server.Listen();
        _client = new ModbusClient("127.0.0.1", port);
        _client.Connect();
        _encoder = new AxisEncoder(_client, "Test", () => false, _lock, 10000);
    }

    public void Dispose()
    {
        _encoder.Dispose();
        try { _client.Disconnect(); } catch { }
        _server.StopListening();
    }

    private short Reg(int address) => _server.holdingRegisters[address + 1];
    private void SetReg(int address, int value) => _server.holdingRegisters[address + 1] = (short)value;

    private void SetDrive(int feedback, int deviation)
    {
        var high = feedback / 10000;
        var low = feedback % 10000;
        if (feedback < 0 && low != 0) { high -= 1; low += 10000; }
        SetReg(379, low);
        SetReg(380, high);
        SetReg(371, deviation);
    }

    private int WrittenPulses() => Reg(120) * 10000 + Reg(121);

    private AxisMovement MakeMovement(bool reversed = false, double cachedEncoder = -999)
    {
        var axis = new Axis("Roll", new AxisSettings
        {
            FullLeftPosition = -2000, FullRightPosition = 2000, ReversedMotor = reversed, MotorSpeedRpm = 20
        });
        axis.EncoderPosition = cachedEncoder; // deliberately stale/wrong: must not be used
        return new AxisMovement(axis, _client, null, _lock, null, _encoder);
    }

    [Fact]
    public void ReadPosition_ReturnsFeedbackAndDeviationTogether()
    {
        SetDrive(feedback: 200, deviation: 300);
        var snap = MakeMovement().ReadPosition();
        Assert.Equal(200, snap.Feedback);
        Assert.Equal(300, snap.Deviation);
        Assert.Equal(500, snap.Command);
    }

    [Fact]
    public void SetServoEnabled_OnlyChangesTheServoOnBit_ActiveLow()
    {
        var m = MakeMovement();
        SetReg(70, 0b0110);
        Assert.True(m.SetServoEnabled(false));
        Assert.Equal(0b0111, Reg(70));
        Assert.True(m.SetServoEnabled(true));
        Assert.Equal(0b0110, Reg(70));
    }

    [Fact]
    public void ReadPosition_Reversed_FlipsBoth()
    {
        SetDrive(feedback: -200, deviation: -300);
        var snap = MakeMovement(reversed: true).ReadPosition();
        Assert.Equal(200, snap.Feedback);
        Assert.Equal(500, snap.Command);
    }

    /// <summary>Fix #1: the hand holds feedback at 200 while the command is at 500; target 1000 needs +500, not +800.</summary>
    [Fact]
    public void MoveToward_PulsesAreTargetMinusCommand()
    {
        SetDrive(feedback: 200, deviation: 300);
        var m = MakeMovement();
        m.BeginMove();

        Assert.False(m.MoveToward(50)); // 50% of +2000 = 1000
        Assert.Equal(500, WrittenPulses());
    }

    [Fact]
    public void MoveToward_Reversed_WritesNegatedPulses()
    {
        SetDrive(feedback: -200, deviation: -300);
        var m = MakeMovement(reversed: true);
        m.BeginMove();

        m.MoveToward(50);
        Assert.Equal(-500, WrittenPulses());
    }

    /// <summary>Command already on target while the hand holds the control: re-issuing would wind the command past the target.</summary>
    [Fact]
    public void MoveToward_CommandAlreadyAtTarget_DoesNotIssueMove()
    {
        SetDrive(feedback: 200, deviation: 800); // command = 1000 = target
        SetReg(120, 7); SetReg(121, 7);          // sentinel
        var m = MakeMovement();
        m.BeginMove();

        Assert.False(m.MoveToward(50));
        Assert.Equal(7, Reg(120));
        Assert.Equal(7, Reg(121));
    }

    [Fact]
    public void MoveToward_FeedbackAtTarget_ReportsArrived()
    {
        SetDrive(feedback: 1000, deviation: 0);
        var m = MakeMovement();
        m.BeginMove();
        Assert.True(m.MoveToward(50));
    }

    /// <summary>Fix #2: GoToPosition uses fresh feedback + deviation, ignoring the stale cached encoder.</summary>
    [Fact]
    public void GoToPosition_UsesFreshCommandPosition()
    {
        SetDrive(feedback: -400, deviation: 100); // command = -300
        var m = MakeMovement(cachedEncoder: 5000);

        m.GoToPosition(0, 100);
        Assert.Equal(300, WrittenPulses());
    }

    [Fact]
    public void ComputeCommandPulses_IsTargetMinusCommand()
        => Assert.Equal(-250, AxisMovement.ComputeCommandPulses(0, new ServoPositionSnapshot(100, 150)));

    // Speed loop P / PI (manual: input function 21 "PC"; Pn069 bit 5 = controlled by communication, Pn071 bit 5 = state,
    // active-low). Other bits of both registers (Pos1/Pos2/Ptriger/Pstop, Pclear...) must stay as they are.
    [Fact]
    public void SetProportionalControl_On_TakesPcOverModbus_AndTurnsItOn_KeepingOtherBits()
    {
        SetReg(69, 0x0F00);
        SetReg(71, 0x7FFF); // drive default: every input OFF
        Assert.True(MakeMovement().SetProportionalControl(true));
        Assert.Equal(0x0F20, (ushort)Reg(69));
        Assert.Equal(0x7FFF & ~0x20, (ushort)Reg(71));
    }

    [Fact]
    public void SetProportionalControl_FirstUse_SetsUpTheDrive_WithPn182At100()
    {
        // The PC input only works with the speed loop's PI structure (Pn182 = 100, the drive default): the app sets it.
        SetReg(182, 0);
        Assert.True(MakeMovement().SetProportionalControl(true));
        Assert.Equal(100, Reg(182));
        Assert.Equal(2, Reg(2));     // position mode, like any first move
        Assert.Equal(1, Reg(117));   // internal position source
    }

    [Fact]
    public void SetProportionalControl_Off_BackToPi_KeepingOtherBits()
    {
        SetReg(69, 0x0F20);
        SetReg(71, 0x7FFF & ~0x20 & ~0x0400); // P only, and Ptriger (bit 10) ON
        Assert.True(MakeMovement().SetProportionalControl(false));
        Assert.Equal(0x0F20, (ushort)Reg(69));
        Assert.Equal(0x7FFF & ~0x0400, (ushort)Reg(71));
    }
}
