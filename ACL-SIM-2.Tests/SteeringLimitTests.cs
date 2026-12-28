using System.IO;
using System.Text.Json;
using ACL_SIM_2.Models;
using ACL_SIM_2.Services.Infrastructure;
using ACL_SIM_2.Services.Simulator;
using ACL_SIM_2.ViewModels;

namespace ACL_SIM_2.Tests;

/// <summary>Limit max angle (Manual §3): the angles, the settings and what the main window shows.</summary>
public class SteeringLimitTests
{
    private const double Full = 78; // the ProSim 737, measured

    /// <summary>What MSFS does with the limit: it only cuts the angle off.</summary>
    private static double Wheel(double rudder, double tiller, double? rudderLimit, double? tillerLimit)
    {
        var limit = SteeringMath.WheelLimit(rudder, tiller, rudderLimit, tillerLimit, Full);
        return Math.Clamp(Math.Clamp(rudder + tiller, -1, 1) * Full, -limit, limit);
    }

    /// <summary>The pedals move MSFS's tiller input too: 5 of 78 degrees at full pedal (ProSim).</summary>
    private const double TillerByPedals = 5 / 78.0;

    [Theory]
    [InlineData(1.0, 7.5, 7.5)]
    [InlineData(0.5, 7.5, 3.75)] // scaled: a fixed limit of 7.5 would give 7.5 here
    [InlineData(0.05, 7.5, 0.375)]
    [InlineData(-1.0, 7.5, -7.5)]
    [InlineData(0.0, 7.5, 0.0)]
    [InlineData(1.0, 5, 5)] // these four came out as 5, 7.6, 10 and 12.5 with (limit + 5) / 2
    [InlineData(1.0, 10, 10)]
    [InlineData(1.0, 15, 15)]
    [InlineData(1.0, 20, 20)]
    [InlineData(-0.5, 20, -10)]
    public void Pedals_AreScaledToTheirLimit(double pedals, double limit, double expected)
    {
        Assert.Equal(expected, Wheel(pedals, pedals * TillerByPedals, limit, 78), 6);
        Assert.Equal(expected, Wheel(pedals, 0, limit, 78), 6); // whether or not they move the tiller input
    }

    [Theory]
    [InlineData(1.0, 0.065, 0)] // ProSim
    [InlineData(-0.543, -0.088, 0)] // PMDG 737
    [InlineData(0, 0.5, 0.5)]
    [InlineData(1.0, 0.5, 0.4)]
    [InlineData(1.0, -0.5, -0.5)]
    public void OwnTillerInput_LeavesOutWhatThePedalsCause(double pedals, double tiller, double expected)
        => Assert.Equal(expected, SteeringMath.OwnTillerInput(pedals, tiller), 6);

    [Fact]
    public void TurningTheTillerWithPedalsHeld_NeverJumps()
    {
        var last = SteeringMath.WheelLimit(0.5, 0, 7.5, 78, Full);
        for (var tiller = 0.001; tiller <= 1; tiller += 0.001)
        {
            var now = SteeringMath.WheelLimit(0.5, tiller, 7.5, 78, Full);
            Assert.InRange(now - last, 0, 0.0781); // the tiller's own 0.078 degrees per step
            last = now;
        }
    }

    [Theory]
    [InlineData(1.0, 60)]
    [InlineData(-0.5, -30)]
    public void Tiller_IsScaledToItsOwnLimit(double tiller, double expected)
        => Assert.Equal(expected, Wheel(0, tiller, 7.5, 60), 6);

    [Fact]
    public void AControlWithoutLimit_KeepsTheAircraftsAngle()
    {
        Assert.Equal(39, Wheel(0, 0.5, 7.5, null), 6);
        Assert.Equal(39, Wheel(0.5, 0, null, 60), 6);
    }

    [Fact]
    public void ALimitAboveTheAircraftsAngle_ChangesNothing()
        => Assert.Equal(39, Wheel(0, 0.5, 7.5, 90), 6);

    [Fact]
    public void BothControls_AddUp_ButNeverPassTheHigherLimit()
    {
        Assert.Equal(0.5 * 7.5 + (0.25 - 0.1) * 60, Wheel(0.5, 0.25, 7.5, 60), 6);
        Assert.Equal(60, Wheel(1, 1, 7.5, 60), 6);
    }

    [Fact]
    public void PedalsAgainstTiller_NeverTurnTheWheelTheWrongWay()
    {
        // Asked for: 3.75 right + 18 left = left. MSFS adds the inputs to 0.2 right: held straight.
        Assert.Equal(0, Wheel(0.5, -0.3, 7.5, 60), 6);
        // Asked for 7.5 right + 48 left, MSFS turns left too: scaled.
        Assert.Equal(-7.8, Wheel(0.7, -0.8, 7.5, 60), 6); // the most the inputs give (0.1 of 78)
    }

    [Theory]
    [InlineData(180, 16383)]
    [InlineData(400, 16383)]
    [InlineData(78, 7099)]
    [InlineData(7.5, 683)]
    [InlineData(0, 0)]
    public void LimitEvent_180DegreesIs16383(double degrees, uint value) => Assert.Equal(value, SteeringMath.ToLimitEvent(degrees));

    [Fact]
    public void Defaults_AndRange_MatchManual()
    {
        var g = new GlobalSettings();
        Assert.False(g.RudderSteeringLimit.Enabled);
        Assert.False(g.TillerSteeringLimit.Enabled);
        Assert.Equal(7.5, g.RudderSteeringLimit.MaxDegrees);
        Assert.Equal(78, g.TillerSteeringLimit.MaxDegrees);
        Assert.Null(g.RudderSteeringLimit.ActiveDegrees);
        Assert.Equal(5, new SteeringLimitSettings { MaxDegrees = 1 }.MaxDegrees);
        Assert.Equal(90, new SteeringLimitSettings { MaxDegrees = 120 }.MaxDegrees);
        Assert.Equal(90, new SteeringLimitSettings { MaxDegrees = double.NaN }.MaxDegrees);
    }

    [Fact]
    public void Settings_AreSaved_AndOlderFilesGetTheDefaults()
    {
        var g = new GlobalSettings();
        g.RudderSteeringLimit.Enabled = true;
        g.RudderSteeringLimit.MaxDegrees = 9;
        var read = JsonSerializer.Deserialize<GlobalSettings>(JsonSerializer.Serialize(g))!;
        Assert.Equal(9.0, read.RudderSteeringLimit.ActiveDegrees);
        Assert.Null(read.TillerSteeringLimit.ActiveDegrees);

        var old = JsonSerializer.Deserialize<GlobalSettings>("{\"ProsimIp\":\"10.0.0.5\"}")!;
        Assert.Equal(7.5, old.RudderSteeringLimit.MaxDegrees);
        Assert.Equal(78, old.TillerSteeringLimit.MaxDegrees);
    }

    [Fact]
    public void SettingsWindow_KeepsTheLimits()
    {
        var folder = Path.Combine(Path.GetTempPath(), "acl-sim-2-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var service = new JsonSettingsService(folder);
            var saved = new GlobalSettings();
            saved.TillerSteeringLimit.Enabled = true;
            saved.TillerSteeringLimit.MaxDegrees = 65;
            service.SaveGlobalSettings(saved);

            var vm = new GlobalSettingsViewModel(service, SimulatorKind.ProSim) { ShowMessage = (_, _) => { } };
            vm.ProsimIp = "10.0.0.5";
            vm.SaveCommand.Execute(null);

            Assert.Equal(65.0, service.LoadGlobalSettings()!.TillerSteeringLimit.ActiveDegrees);
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public void MsfsIsReached_AtTheProSimIp_WithProSim()
    {
        var g = new GlobalSettings { ProsimIp = "10.0.0.5", MsfsHost = "10.0.0.9", MsfsPort = 501 };
        Assert.Equal("10.0.0.5:501", g.SimConnectAddressFor(SimulatorKind.ProSim));
        Assert.Equal("10.0.0.9:501", g.SimConnectAddressFor(SimulatorKind.MsfsPmdg));
    }

    [Theory]
    [InlineData("12.5", "12.5", 1)]
    [InlineData("12,5", "12.5", 1)]
    [InlineData(" 30° ", "30", 1)]
    [InlineData("3", "5", 1)]
    [InlineData("100", "90", 1)]
    [InlineData("abc", "7.5", 0)]
    [InlineData("", "7.5", 0)]
    [InlineData("nan", "7.5", 0)]
    [InlineData("Infinity", "7.5", 0)]
    [InlineData("7.5", "7.5", 0)]
    public void InputBox(string typed, string shown, int changes)
    {
        var changed = 0;
        var vm = new SteeringLimitViewModel(new SteeringLimitSettings { MaxDegrees = 7.5 }, () => changed++);
        var notified = false;
        vm.PropertyChanged += (_, e) => notified |= e.PropertyName == nameof(vm.MaxDegreesText);

        vm.MaxDegreesText = typed;

        Assert.Equal(shown, vm.MaxDegreesText);
        Assert.Equal(changes, changed);
        Assert.True(notified); // the box goes back to the value in use
    }

    [Fact]
    public void ShowsTheWheelAngle_OrThatMsfsIsMissing()
    {
        var vm = new SteeringLimitViewModel(new SteeringLimitSettings(), () => { });
        vm.Show(new NoseWheelState(ConnectionState.Connected, "Connected to MSFS", -7.5));
        Assert.Equal("Wheel -7.5°", vm.AngleText);
        vm.Show(new NoseWheelState(ConnectionState.Connected, "Connected to MSFS", -0.01));
        Assert.Equal("Wheel 0.0°", vm.AngleText);
        Assert.True(vm.IsApplied);

        vm.Show(new NoseWheelState(ConnectionState.Failed, "MSFS not reachable at 10.0.0.5:500 (SimConnect)"));
        Assert.Equal("MSFS not connected", vm.AngleText);
        Assert.Contains("10.0.0.5", vm.AngleTip);
        Assert.False(vm.IsApplied);
    }

    [Fact]
    public void Limiter_WithBothLimitsOff_DoesNotConnect()
    {
        using var limiter = new NoseWheelLimiter();
        limiter.Configure("10.0.0.5:500", null, null);
        Assert.Equal(ConnectionState.Disconnected, limiter.State.Connection);
    }
}
