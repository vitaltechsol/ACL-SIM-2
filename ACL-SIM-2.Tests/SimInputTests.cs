using ACL_SIM_2.Models;
using ACL_SIM_2.Services.AxisControl;
using ACL_SIM_2.Services.Simulator;

namespace ACL_SIM_2.Tests;

/// <summary>
/// The control position an axis sends to the simulator (Manual §7, "Send position to simulator"): its scale
/// (<see cref="SimInputMath"/>), the latest-value queue (<see cref="PendingControlInputs"/>) and the MSFS event values.
/// </summary>
public class SimInputTests
{
    private static readonly AxisSettings Settings = new() { FullLeftPosition = -2000, FullRightPosition = 4000 };

    [Theory]
    [InlineData(0, 512.0)]
    [InlineData(-2000, 0.0)]       // Full Left
    [InlineData(4000, 1024.0)]     // Full Right
    [InlineData(-1000, 256.0)]     // each side scaled on its own distance
    [InlineData(1000, 640.0)]
    [InlineData(-2500, 0.0)]       // beyond full travel: clamped
    [InlineData(9000, 1024.0)]
    [InlineData(1, 512.13)]        // two decimals: 512.128
    public void ToSimAxis_ProSimScaleWithTwoDecimals(double fromCenter, double expected)
        => Assert.Equal(expected, SimInputMath.ToSimAxis(fromCenter, Settings));

    [Fact]
    public void ToSimAxis_NotCalibrated_DoesNotFail()
        => Assert.Equal(1024.0, SimInputMath.ToSimAxis(10, new AxisSettings { FullLeftPosition = 0, FullRightPosition = 0 }));

    [Theory]
    [InlineData("Pitch", ControlInput.Elevator)]
    [InlineData("Roll", ControlInput.Aileron)]
    [InlineData("Rudder", ControlInput.Rudder)]
    [InlineData("Tiller", ControlInput.Tiller)]
    public void EachAxis_SendsItsOwnInput(string axis, ControlInput input)
        => Assert.Equal(input, AxisManager.ControlInputFor(axis));

    // ---- PendingControlInputs ----

    [Fact]
    public void Pending_LatestValueWins()
    {
        var p = new PendingControlInputs();
        Assert.True(p.Set(ControlInput.Elevator, 500));
        Assert.True(p.Set(ControlInput.Elevator, 510));
        Assert.True(p.Set(ControlInput.Rudder, 100));

        Assert.Equal([(ControlInput.Elevator, 510.0), (ControlInput.Rudder, 100.0)], p.Take());
        Assert.Empty(p.Take());
    }

    [Fact]
    public void Pending_SameValueAsSent_IsNotSentAgain()
    {
        var p = new PendingControlInputs();
        p.Set(ControlInput.Aileron, 512);
        p.Take();

        Assert.False(p.Set(ControlInput.Aileron, 512));
        Assert.Empty(p.Take());
        Assert.True(p.Set(ControlInput.Aileron, 512.01));
    }

    [Fact]
    public void Pending_AfterClear_SendsEverythingAgain()
    {
        var p = new PendingControlInputs();
        p.Set(ControlInput.Tiller, 300);
        p.Take();
        p.Clear(); // disconnected

        Assert.True(p.Set(ControlInput.Tiller, 300));
    }

    // ---- MSFS ----

    [Theory]
    [InlineData(512.0, 0)]
    [InlineData(0.0, -16383)]
    [InlineData(1024.0, 16383)]
    [InlineData(768.0, 8192)]      // 8191.5, rounded away from zero
    [InlineData(2000.0, 16383)]    // clamped
    public void MsfsAxisEvent_IsTheInverseOfTheReading(double simAxis, int expected)
    {
        Assert.Equal(expected, MsfsPmdgState.ToAxisEvent(simAxis));
        Assert.Equal(Math.Clamp(simAxis, 0, 1024), MsfsPmdgState.ToProSimAxis(expected / 16383.0), 1);
    }

    [Fact]
    public void MsfsEveryInput_HasAnEvent()
        => Assert.All(Enum.GetValues<ControlInput>(), i => Assert.True(MsfsPmdgManager.ControlInputEvents.ContainsKey(i)));

    // MSFS's axis events count the other way from the positions it reads back: Full Right / back is sent negative
    // (sent positive, every axis moved the other way in MSFS).
    [Theory]
    [InlineData(ControlInput.Elevator)]
    [InlineData(ControlInput.Aileron)]
    [InlineData(ControlInput.Rudder)]
    [InlineData(ControlInput.Tiller)]
    public void MsfsEvent_FullRight_IsSentNegative(ControlInput input)
    {
        Assert.Equal(-16383, MsfsPmdgManager.ControlInputEventValue(input, 1024.0));
        Assert.Equal(16383, MsfsPmdgManager.ControlInputEventValue(input, 0.0));
        Assert.Equal(0, MsfsPmdgManager.ControlInputEventValue(input, 512.0));
    }

    [Fact]
    public void MsfsInput_ReadBackTheOtherWay_IsLoggedOnce()
    {
        var log = new List<string>();
        var state = new MsfsPmdgState([new Pmdg737(log.Add)], log.Add);
        state.NoteInputSent(ControlInput.Elevator, 900); // +0.76 (back)

        for (var i = 0; i < 10; i++) state.SetVar(MsfsVar.YokeYPosition, -0.7 - i * 0.01);

        Assert.Single(log, m => m.Contains("Elevator") && m.Contains("other way"));
    }

    [Fact]
    public void MsfsInput_ReadBackTheSameWay_IsNotLogged()
    {
        var log = new List<string>();
        var state = new MsfsPmdgState([new Pmdg737(log.Add)], log.Add);
        state.NoteInputSent(ControlInput.Rudder, 100); // -0.80 (left)

        for (var i = 0; i < 10; i++) state.SetVar(MsfsVar.RudderPedalPosition, -0.8 + i * 0.001);
        state.NoteInputSent(ControlInput.Rudder, 530); // near center: not checked
        for (var i = 0; i < 10; i++) state.SetVar(MsfsVar.RudderPedalPosition, -0.5 - i * 0.01);

        Assert.DoesNotContain(log, m => m.Contains("other way"));
    }
}
