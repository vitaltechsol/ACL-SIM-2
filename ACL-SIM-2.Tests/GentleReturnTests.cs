using System.Collections.Concurrent;
using ACL_SIM_2.Models;
using ACL_SIM_2.Services.AxisControl;
using ACL_SIM_2.Services.Hardware;
using ACL_SIM_2.Services.Infrastructure;
using ACL_SIM_2.Services.Simulator;
using EasyModbus;

namespace ACL_SIM_2.Tests;

/// <summary>
/// Autopilot off without an override (disconnect button): the drive command goes to center gradually, so the pull at Moving
/// Torque never jumps, and Moving Torque ends as soon as the pilot takes the control (the return itself ends when the
/// control stops moving: a hand on the wheel kept Moving Torque on for 9.9 and 11.5 s).
/// </summary>
public class GentleReturnTests
{
    private sealed record Run(ReturnToCenterResult Result, long? HandMs, double FastestCommand, double LargestLag, double CommandMovedIn50Ms);

    private static async Task<Run> RunAsync(SimulatedServo servo, bool gentle = true, CancellationToken ct = default)
    {
        servo.UseRpmSpeed = true;
        var start = servo.Command;
        double last = start, fastest = 0, lag = 0, early = 0;
        long? hand = null;
        servo.OnTick += () =>
        {
            fastest = Math.Max(fastest, Math.Abs(servo.Command - last));
            lag = Math.Max(lag, Math.Abs(servo.Command - servo.Feedback));
            if (servo.NowMs <= 50) early = Math.Abs(servo.Command - start);
            last = servo.Command;
        };
        var controller = new ReturnToCenterController(servo, new ReturnToCenterOptions { Rpm = 1500 }, servo.Delay);
        var result = await controller.RunAsync(0, ct: ct, gentle: gentle, onHand: _ => { hand ??= servo.NowMs; return true; });
        return new Run(result, hand, fastest, lag, early);
    }

    [Theory]
    [InlineData(2500)]
    [InlineData(-9000)]
    [InlineData(150)]
    public async Task HandsOff_TheCommandLeadsTheControlGradually_AndNoHandIsSeen(double start)
    {
        var run = await RunAsync(new SimulatedServo { Command = start, Feedback = start, MaxFeedbackUnitsPerMs = 12 });

        Assert.Equal(ReturnToCenterOutcome.Centered, run.Result.Outcome);
        Assert.Equal(1, run.Result.MovesIssued);
        Assert.Null(run.HandMs);
        Assert.True(run.CommandMovedIn50Ms < 0.01 * Math.Abs(start), $"moved {run.CommandMovedIn50Ms:F0} at once");
        Assert.True(run.LargestLag < 0.05 * Math.Abs(start) + 5, $"the control was pulled from {run.LargestLag:F0} units");
    }

    [Fact]
    public async Task BeforeIt_TheCommandWasAtCenterAtOnce()
    {
        var run = await RunAsync(new SimulatedServo { Command = 2500, Feedback = 2500, MaxFeedbackUnitsPerMs = 12 }, gentle: false);
        Assert.Equal(2500, run.CommandMovedIn50Ms);
        Assert.True(run.LargestLag > 2000);
    }

    [Theory]
    [InlineData(0)]    // held still
    [InlineData(-1)]   // turned further away
    [InlineData(3)]    // turned to center faster than the motor
    public async Task HeldOrTurnedByHand_IsSeenQuickly(double towardCenterUnitsPerMs)
    {
        var run = await RunAsync(new SimulatedServo { Command = 2500, Feedback = 2500, HandHoldsAt = 2500, HandVelocityUnitsPerMs = -towardCenterUnitsPerMs });
        Assert.NotNull(run.HandMs);
        Assert.InRange(run.HandMs.Value, 0, 450);
    }

    [Fact]
    public async Task HeldForAWhile_TheCommandStillEndsAtCenter()
    {
        var run = await RunAsync(new SimulatedServo { Command = 2500, Feedback = 2500, HandHoldsAt = 2500, HandReleaseAtMs = 2500 });
        Assert.Equal(ReturnToCenterOutcome.Centered, run.Result.Outcome);
        Assert.Equal(1, run.Result.MovesIssued);
    }

    [Fact]
    public async Task AutopilotOnAgain_StopsTheDriveBeforeTheFilterIsPutBack()
    {
        using var cts = new CancellationTokenSource();
        var servo = new SimulatedServo { Command = 2500, Feedback = 2500 };
        servo.OnTick += () => { if (servo.NowMs == 700) cts.Cancel(); };
        var run = await RunAsync(servo, ct: cts.Token);

        Assert.Equal(ReturnToCenterOutcome.Cancelled, run.Result.Outcome);
        Assert.Equal(0, servo.RampMs);
        Assert.Equal(new[] { "Stop", "Ramp off" }, servo.Calls.TakeLast(2));
    }
}

/// <summary>Taking the control in <see cref="AxisManager"/>, with a drive (in-process Modbus server) whose control does not move.</summary>
[Collection(RealTimeCollection.RealTime)]
public sealed class ReturnHandReleaseTests : IDisposable
{
    private readonly ModbusServer _server = new() { Port = 15790 };
    private readonly ModbusClient _client = new("127.0.0.1", 15790);
    private readonly Log _log = new();
    private readonly Axis _axis;
    private readonly AxisEncoder _encoder;
    private readonly AxisManager _manager;
    private readonly FakeSimulator _control;

    public ReturnHandReleaseTests()
    {
        _server.Listen();
        _server.holdingRegisters[379 + 1] = 3000; // held 3000 units from center,
        _server.holdingRegisters[371 + 1] = -400; // the drive command already closer to it
        var modbusLock = new object();
        _encoder = new AxisEncoder(_client, "Roll", () => false, modbusLock, pollIntervalMs: 20);
        _axis = new Axis("Roll", new AxisSettings
        {
            RS485Ip = "127.0.0.1", DriverId = 1, Enabled = true,
            MinTorquePercent = 2, MaxTorquePercent = 12, MovingTorquePercentage = 50,
            FullLeftPosition = -10000, FullRightPosition = 10000,
        });
        (var simulator, _control) = FakeSimulator.Create();
        _manager = new AxisManager("Roll", _axis, observer: null, _client, modbusLock, simulator, _log, _encoder);
    }

    public void Dispose()
    {
        _manager.Dispose();
        _encoder.Dispose();
        try { _client.Disconnect(); } catch { }
        try { _server.StopListening(); } catch { }
    }

    [Fact]
    public async Task AutopilotOff_WheelHeld_NormalTorqueBeforeTheReturnEnds()
    {
        await WaitForAsync(() => _encoder.CurrentValue == 3000 && _client.Connected);
        _manager.SetCenteredForTests(0);
        _axis.AutopilotOn = true;
        _axis.MotorIsMoving = true;
        await _manager.UpdateTorqueAsync();
        Assert.Equal(50, _manager.AppliedTorqueDisplay, 3);

        _control.Raise(nameof(IAircraftManager.OnRollCmdChanged), new DataRefValueChangedEventArgs("", 0));
        await WaitForAsync(() => _log.IndexOf("control taken by hand") >= 0);

        Assert.True(_log.IndexOf("moves=") < 0, _log.ToString()); // the return still runs
        Assert.False(_axis.MotorIsMoving);
        var normal = _axis.ComputeTorque(3000, Environment.TickCount64).DisplayPercent;
        Assert.True(normal < 12);
        await WaitForAsync(() => Math.Abs(_manager.AppliedTorqueDisplay - normal) < 1e-6);
    }

    private async Task WaitForAsync(Func<bool> condition)
    {
        var end = Environment.TickCount64 + 15_000;
        while (!condition())
        {
            Assert.True(Environment.TickCount64 < end, "timed out; log:\n" + _log);
            await Task.Delay(20);
        }
    }

    private sealed class Log : IAppLogger
    {
        private readonly ConcurrentQueue<string> _lines = new();
        void IAppLogger.Log(string message) => _lines.Enqueue(message);
        public int IndexOf(string text) => Array.FindIndex(_lines.ToArray(), l => l.Contains(text));
        public override string ToString() => string.Join("\n", _lines);
    }
}
