using ACL_SIM_2.Models;
using ACL_SIM_2.Services.Simulator;

namespace ACL_SIM_2.Tests;

/// <summary>When the nose wheel limiter connects, sets the limit, warns and gives the full angle back, on simulated time.</summary>
public class NoseWheelLimitLogicTests
{
    private static readonly SimConnectAddress Pc = new("10.0.0.5", 500), OtherPc = new("10.0.0.9", 500);
    private static readonly NoseWheelConfig On = new(Pc, 7.5, 78), Off = new(Pc, null, null);

    private readonly NoseWheelLimitLogic _logic = new();
    private long _now = 1_000_000;

    private static SteeringReading Reading(double rudder = 0, double tiller = 0, double limit = 0)
        => new() { Rudder = rudder, Tiller = tiller, LimitDegrees = limit };

    private NoseWheelStep Next(NoseWheelConfig config, bool exiting = false) => _logic.Next(config, exiting, _now);

    /// <summary>Connected, with the controls at rest and the limit set to 0.</summary>
    private void Connected()
    {
        _logic.Opened(Pc, _now);
        _logic.Read(Reading(), _now);
        Assert.Equal(0.0, Next(On).SendDegrees);
    }

    /// <summary>MSFS answers the question of <paramref name="step"/> 5 ms later.</summary>
    private void Answer(NoseWheelStep step)
    {
        _now += 5;
        _logic.Answered(step.Ask!.Value, _now);
    }

    [Fact]
    public void NothingToDo_DoesNotConnect()
    {
        Assert.Null(_logic.ConnectTo(Off, exiting: false));
        Assert.Null(_logic.ConnectTo(On, exiting: true)); // nothing was limited
        Assert.Equal(Pc, _logic.ConnectTo(On, exiting: false));
    }

    [Fact]
    public void TheLimitFollowsTheControls_AndIsSentOnlyWhenItChanges()
    {
        Connected();
        _logic.Read(Reading(rudder: 1), _now);
        Assert.Equal(7.5, Next(On).SendDegrees);
        Assert.Null(Next(On).SendDegrees);
        _logic.Read(Reading(rudder: 0.5, limit: 7.5), _now);
        Assert.Equal(3.75, Next(On).SendDegrees);
        _logic.Read(Reading(tiller: 1, limit: 3.75), _now);
        Assert.Equal(78, Next(On).SendDegrees);
    }

    // ---- Giving the full angle back ----

    [Fact]
    public void TurnedOff_GivesTheFullAngleBack_AndEndsOnceMsfsHasAnswered()
    {
        Connected();
        var step = Next(Off);
        Assert.Equal(SteeringMath.NoLimitDegrees, step.SendDegrees);
        Assert.Equal(NoseWheelEnd.None, Next(Off).End);

        Answer(step);

        Assert.Equal(NoseWheelEnd.Done, Next(Off).End);
        Assert.Null(_logic.ConnectTo(Off, exiting: false));
        Assert.Null(_logic.ConnectTo(Off, exiting: true));
    }

    [Fact]
    public void TurnedOff_BeforeAnyReading_GivesTheFullAngleBack()
    {
        // A run ended by force left the wheel limited; the next one is turned off at once.
        _logic.Opened(Pc, _now);
        Assert.Equal(SteeringMath.NoLimitDegrees, Next(Off).SendDegrees);
    }

    [Fact]
    public void TurnedOff_WhileTheConnectionIsLost_ConnectsAgainToGiveTheFullAngleBack()
    {
        Connected();
        // The link drops (an exception ends the connection), and the limit is turned off before the next attempt.
        Assert.Equal(Pc, _logic.ConnectTo(Off, exiting: false));
        Assert.Equal(Pc, _logic.ConnectTo(Off, exiting: false)); // every attempt until it is done

        _logic.Opened(Pc, _now);
        var step = Next(Off);
        Assert.Equal(SteeringMath.NoLimitDegrees, step.SendDegrees);
        Answer(step);
        Assert.Equal(NoseWheelEnd.Done, Next(Off).End);
        Assert.Null(_logic.ConnectTo(Off, exiting: false));
    }

    [Fact]
    public void TurnedOff_WithoutAnAnswer_StaysOwed()
    {
        Connected();
        Next(Off);
        _now += NoseWheelLimitLogic.GiveBackMs;
        Assert.Equal(NoseWheelEnd.NoAnswer, Next(Off).End);
        Assert.Equal(Pc, _logic.ConnectTo(Off, exiting: false));
    }

    [Fact]
    public void AnEarlierAnswer_DoesNotCountForTheFullAngle()
    {
        _logic.Opened(Pc, _now);
        var heartbeat = Next(On);
        Assert.NotNull(heartbeat.Ask);
        Next(Off);
        Answer(heartbeat);
        Assert.Equal(NoseWheelEnd.None, Next(Off).End);
    }

    [Fact]
    public void Exiting_WithTheConnectionLost_TriesOnce()
    {
        Connected();
        Assert.Equal(Pc, _logic.ConnectTo(On, exiting: true));
        Assert.Null(_logic.ConnectTo(On, exiting: true));
    }

    [Fact]
    public void AnotherPc_FirstGivesTheFullAngleBackOnTheOldOne()
    {
        Connected();
        Assert.Equal(SteeringMath.NoLimitDegrees, Next(On with { Address = OtherPc }).SendDegrees);
    }

    [Fact]
    public void TurnedOnAgain_BeforeTheEnd_SetsTheLimitAgain()
    {
        Connected();
        Next(Off);
        Assert.Equal(0.0, Next(On).SendDegrees);
        Assert.Equal(SteeringMath.NoLimitDegrees, Next(Off).SendDegrees);
    }

    [Fact]
    public void MsfsClosed_OwesNothing()
    {
        Connected();
        _logic.SimulatorClosed();
        Assert.Null(_logic.ConnectTo(Off, exiting: false));
    }

    // ---- A dead link ----

    [Fact]
    public void ADeadLink_IsNoticedWithTheControlsAtRest()
    {
        Connected();
        _now += NoseWheelLimitLogic.SilentMs - 1;
        Assert.Equal(NoseWheelEnd.None, Next(On).End);
        _now += 1;
        Assert.Equal(NoseWheelEnd.NoAnswer, Next(On).End);
    }

    [Fact]
    public void AnswersKeepTheLinkAlive_WhileNothingMoves()
    {
        Connected();
        for (var asked = 0; asked < 60;)
        {
            _now += 100;
            var step = Next(On);
            Assert.Equal(NoseWheelEnd.None, step.End);
            Assert.Null(step.SendDegrees);
            if (step.Ask == null) continue;
            Answer(step);
            asked++;
        }
    }

    // ---- Another program ----

    /// <summary>Runs for a while with the pedals held; MSFS reads back <paramref name="readBack"/> every second (null: nothing).</summary>
    private (int Sends, int Warnings) Hold(double? readBack, int seconds)
    {
        var (sends, warnings) = (0, 0);
        for (var i = 1; i <= seconds * 10; i++)
        {
            _now += 100;
            if (i % 10 == 0 && readBack is { } limit) _logic.Read(Reading(rudder: 1, limit: limit), _now);
            var step = Next(On);
            if (step.Ask != null) Answer(step);
            if (step.SendDegrees != null) sends++;
            if (step.OtherProgram) warnings++;
        }
        return (sends, warnings);
    }

    private void PedalsHeld()
    {
        Connected();
        _logic.Read(Reading(rudder: 1), _now);
        Assert.Equal(7.5, Next(On).SendDegrees);
    }

    [Fact]
    public void AnotherProgramSettingTheLimit_IsReportedOnce_AndTheLimitSetAgain()
    {
        PedalsHeld();
        var (sends, warnings) = Hold(readBack: 30, seconds: 30);
        Assert.Equal(1, warnings);
        Assert.InRange(sends, 10, 30);
    }

    [Fact]
    public void ALimitReadBackAsSet_IsNotSentAgain()
    {
        PedalsHeld();
        Assert.Equal((0, 0), Hold(readBack: 7.504, seconds: 30));
    }

    [Fact]
    public void Paused_NeverBlamesAnotherProgram()
    {
        PedalsHeld();
        _logic.SetPaused(true, _now);
        Assert.Equal((0, 0), Hold(readBack: 0, seconds: 30)); // the old limit is still read back
        _logic.SetPaused(false, _now);
        Assert.Equal((0, 0), Hold(readBack: 7.504, seconds: 10));
    }

    [Fact]
    public void NoNewReading_NeverBlamesAnotherProgram()
    {
        PedalsHeld();
        Assert.Equal((0, 0), Hold(readBack: null, seconds: 30));
    }

    [Fact]
    public void ANewFlight_NowAndThen_IsNotAnotherProgram()
    {
        PedalsHeld();
        for (var flight = 0; flight < 10; flight++)
        {
            Assert.Equal((1, 0), Hold(readBack: 180, seconds: 1));
            Assert.Equal((0, 0), Hold(readBack: 7.504, seconds: 60));
        }
    }
}
