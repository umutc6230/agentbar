using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace AgentBar.Tests;

/// Only loopback sockets: binding 0.0.0.0 would pop up a Windows Firewall prompt.
public class PortsTests
{
    static int Me => Environment.ProcessId;

    [Fact]
    public void FindsOurIPv4Listener()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        try
        {
            var port = ((IPEndPoint)l.LocalEndpoint).Port;
            var e = Ports.Snapshot().Single(x => x.Proto == Proto.Tcp && x.LocalPort == port && x.IsListener);
            Assert.Equal(Me, e.Pid);
            Assert.Equal(IPAddress.Loopback, e.Local);
            Assert.Equal(AddressClass.Loopback, e.Class);
        }
        finally
        {
            l.Stop();
        }
    }

    [Fact]
    public void FindsOurIPv6Listener()
    {
        var l = new TcpListener(IPAddress.IPv6Loopback, 0);
        l.Start();
        try
        {
            var port = ((IPEndPoint)l.LocalEndpoint).Port;
            var e = Ports.Snapshot().Single(x => x.LocalPort == port && x.IsListener);
            Assert.Equal(Me, e.Pid);
            Assert.Equal(IPAddress.IPv6Loopback, e.Local);
            Assert.Equal(AddressClass.Loopback, e.Class);
        }
        finally
        {
            l.Stop();
        }
    }

    [Fact]
    public void SeesBothEndsOfAConnection()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        try
        {
            var port = ((IPEndPoint)l.LocalEndpoint).Port;
            using var client = new TcpClient();
            client.Connect(IPAddress.Loopback, port);
            using var server = l.AcceptTcpClient();
            var clientPort = ((IPEndPoint)client.Client.LocalEndPoint!).Port;

            var all = Ports.Snapshot();
            var toServer = all.Single(x => x.LocalPort == clientPort && x.RemotePort == port);
            var toClient = all.Single(x => x.LocalPort == port && x.RemotePort == clientPort);
            Assert.Equal(TcpState.Established, toServer.State);
            Assert.Equal(TcpState.Established, toClient.State);
            Assert.Equal(Me, toServer.Pid);
            Assert.False(toServer.IsListener);
        }
        finally
        {
            l.Stop();
        }
    }

    [Fact]
    public void FindsOurUdpSockets()
    {
        using var v4 = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        using var v6 = new UdpClient(new IPEndPoint(IPAddress.IPv6Loopback, 0));
        var p4 = ((IPEndPoint)v4.Client.LocalEndPoint!).Port;
        var p6 = ((IPEndPoint)v6.Client.LocalEndPoint!).Port;

        var all = Ports.Snapshot().Where(x => x.Proto == Proto.Udp).ToList();
        var e4 = all.Single(x => x.LocalPort == p4 && x.Local.Equals(IPAddress.Loopback));
        var e6 = all.Single(x => x.LocalPort == p6 && x.Local.Equals(IPAddress.IPv6Loopback));
        Assert.Equal(Me, e4.Pid);
        Assert.Equal(Me, e6.Pid);
        Assert.Null(e4.State);
        Assert.Null(e6.Remote);
    }

    [Theory]
    [InlineData("127.0.0.1", AddressClass.Loopback)]
    [InlineData("127.5.5.5", AddressClass.Loopback)]
    [InlineData("::1", AddressClass.Loopback)]
    [InlineData("0.0.0.0", AddressClass.Any)]
    [InlineData("::", AddressClass.Any)]
    [InlineData("192.168.1.20", AddressClass.Lan)]
    [InlineData("fe80::1", AddressClass.Lan)]
    public void ClassifiesAddresses(string address, AddressClass expected) =>
        Assert.Equal(expected, Ports.Classify(IPAddress.Parse(address)));

    [Theory]
    [InlineData(0x5000u, 80)]       // bytes 00 50 in network order
    [InlineData(0x3D15u, 5437)]     // 15 3D
    [InlineData(0xFFFF_1F90u, 36895)] // high bits ignored: 90 1F
    public void PortIsNetworkByteOrder(uint raw, int expected) => Assert.Equal(expected, Ports.Port(raw));

    [Fact]
    public void SnapshotIsFast()
    {
        Ports.Snapshot();
        var sw = Stopwatch.StartNew();
        const int runs = 10;
        for (var i = 0; i < runs; i++) Ports.Snapshot();
        var avg = sw.Elapsed.TotalMilliseconds / runs;
        Assert.True(avg < 50, $"average port snapshot {avg:F1} ms");
    }
}
