using ACL_SIM_2.Services.Simulator;

namespace ACL_SIM_2.Tests;

public class SimConnectAddressTests
{
    [Theory]
    [InlineData("192.168.1.142:500", "192.168.1.142", 500)]
    [InlineData("192.168.1.142:4500", "192.168.1.142", 4500)]
    [InlineData("192.168.1.142", "192.168.1.142", 500)]
    [InlineData(" simpc ", "simpc", 500)]
    [InlineData("", "127.0.0.1", 500)]
    [InlineData(":500", "127.0.0.1", 500)] // no ProSim IP entered
    [InlineData(" :501", "127.0.0.1", 501)]
    [InlineData("simpc:0", "simpc:0", 500)] // not a port
    public void Parse(string address, string host, int port)
        => Assert.Equal(new SimConnectAddress(host, port), SimConnectAddress.Parse(address));

    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("localhost", true)]
    [InlineData("192.168.1.142", false)]
    public void IsLocal(string host, bool local) => Assert.Equal(local, new SimConnectAddress(host, 500).IsLocal);
}
