using System.Net;
using System.Net.Sockets;
using OpusExplorer.Core;

namespace Core.Tests;

public class WakeOnLanTests
{
    [Fact]
    public void Addresses_are_read_in_all_usual_forms()
    {
        Assert.Equal("02:00:00:AA:BB:0C, 02:00:00:AA:BB:0D, 02:00:00:AA:BB:0E", WakeOnLan.Text(WakeOnLan.Parse("02:00:00:aa:bb:0c, 02-00-00-AA-BB-0D;0200.00aa.bb0e")!));
        foreach (string wrong in new[] { "", " , ", "02:00:00:aa:bb", "02:00:00:aa:bb:0g", "00:00:00:00:00:00", "ff:ff:ff:ff:ff:ff", "02:00:00:aa:bb:0c, x" }) Assert.Null(WakeOnLan.Parse(wrong));
    }

    [Fact]
    public void The_packet_is_six_times_FF_and_16_times_the_address()
    {
        byte[] packet = WakeOnLan.Packet([2, 0, 0, 4, 5, 6]);
        Assert.Equal(102, packet.Length);
        Assert.Equal("FFFFFFFFFFFF" + string.Concat(Enumerable.Repeat("020000040506", 16)), Convert.ToHexString(packet));
    }

    [Theory]
    [InlineData("192.0.2.11", 24, "192.0.2.255")]
    [InlineData("198.51.100.1", 20, "198.51.111.255")]
    [InlineData("10.1.2.3", 8, "10.255.255.255")]
    public void The_whole_network_is_addressed(string own, int prefix, string expected) => Assert.Equal(expected, WakeOnLan.Broadcast(IPAddress.Parse(own), prefix).ToString());

    [Fact]
    public void A_name_that_does_not_exist_does_not_answer_and_does_not_block()
    {
        long start = Environment.TickCount64;
        Assert.False(WakeOnLan.Answers("no-such-computer.invalid", "", 1500));
        Assert.True(Environment.TickCount64 - start < 3000);
    }

    [Fact]
    public void Short_names_are_also_tried_as_local_ones()
    {
        Assert.Equal(["nas", "nas.local"], WakeOnLan.Names("nas"));
        Assert.Equal(["10.0.0.5"], WakeOnLan.Names("10.0.0.5"));
    }

    [Fact]
    public void A_target_is_found_by_name_and_address()
    {
        var target = new WakeTarget("nas", "10.0.0.5", "02:00:00:aa:bb:0c");
        Assert.True(target.Is("NAS") && target.Is("10.0.0.5") && !target.Is("other") && !new WakeTarget("nas", "", "").Is(""));
    }
}
