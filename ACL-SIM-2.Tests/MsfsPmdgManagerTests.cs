using ACL_SIM_2.Models;
using ACL_SIM_2.Services.Simulator;

namespace ACL_SIM_2.Tests;

/// <summary>The parts of MsfsPmdgManager that need no simulator: addresses and the PMDG layout.</summary>
public class MsfsPmdgManagerTests
{
    [Theory]
    [InlineData("192.168.1.142:500", "192.168.1.142", 500)]
    [InlineData("192.168.1.142:4500", "192.168.1.142", 4500)]
    [InlineData("192.168.1.142", "192.168.1.142", 500)]
    [InlineData(" simpc ", "simpc", 500)]
    [InlineData("", "127.0.0.1", 500)]
    [InlineData("simpc:0", "simpc:0", 500)] // not a port
    public void ParseAddress(string address, string host, int port)
        => Assert.Equal((host, port), MsfsPmdgManager.ParseAddress(address));

    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("localhost", true)]
    [InlineData("192.168.1.142", false)]
    public void IsLocal(string host, bool local) => Assert.Equal(local, MsfsPmdgManager.IsLocal(host));

    [Fact]
    public void GlobalSettings_AddressForEachSimulator()
    {
        var g = new GlobalSettings { ProsimIp = "10.0.0.5", MsfsHost = "192.168.1.142", MsfsPort = 501 };
        Assert.Equal("10.0.0.5", g.AddressFor(SimulatorKind.ProSim));
        Assert.Equal("192.168.1.142:501", g.AddressFor(SimulatorKind.MsfsPmdg));
        Assert.Equal(("192.168.1.142", 501), MsfsPmdgManager.ParseAddress(g.AddressFor(SimulatorKind.MsfsPmdg)));
    }

    [Fact]
    public void PmdgLayout_EveryFieldInsideTheDataArea()
    {
        // PMDG_NG3_Data is 916 bytes (PMDG_NG3_SDK.h, Tools/MsfsProbe --print-layout).
        foreach (var field in Enum.GetValues<Pmdg737Field>())
        {
            var (offset, size) = PmdgNg3.Layout[field];
            Assert.InRange(offset + size, 1, 916);
            Assert.True(size is 1 or 2, $"{field}: size {size}");
        }
    }

    [Fact]
    public void PmdgEvents_MatchTheHeader()
    {
        Assert.Equal(70636, PmdgNg3.EventYokeApDisconnect); // EVT_YOKE_L_AP_DISC_SWITCH
        Assert.Equal(70038, PmdgNg3.EventMcpDisengageBar);  // EVT_MCP_DISENGAGE_BAR
    }

    [Fact]
    public async Task Manager_NamesItself_AndRefusesCallsWhileDisconnected()
    {
        using var manager = new MsfsPmdgManager();
        Assert.Equal(MsfsPmdgManager.Name, manager.SimulatorName); // until an aircraft's data arrives
        Assert.Equal(SimulatorKind.MsfsPmdg, manager.Kind);
        Assert.Equal(ConnectionState.Disconnected, manager.State);
        Assert.Throws<InvalidOperationException>(manager.DisengageAP);
        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.HoldForCenteringAsync(readsControls: true));
        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.HoldForCenteringAsync(readsControls: false));
        // The failed hold is not counted: nothing to release.
        manager.ReleaseAfterCentering();
    }
}
