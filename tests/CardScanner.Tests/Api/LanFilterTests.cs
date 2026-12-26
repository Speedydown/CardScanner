using System.Net;
using CardScanner.Server.Network;

namespace CardScanner.Tests.Api;

public class LanFilterTests
{
    private static readonly IReadOnlyList<IPNetwork> Defaults = LanFilterMiddleware.ParseRanges(NetworkOptions.DefaultAllowedRanges);

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("::1")]
    [InlineData("10.1.2.3")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.254")]
    [InlineData("192.168.10.147")]
    [InlineData("fe80::1234:5678")]
    [InlineData("fe80::1%12")]
    [InlineData("fd12:3456:789a::1")]
    [InlineData("::ffff:192.168.1.5")]
    public void Allows_loopback_and_private_ranges(string ip) =>
        Assert.True(LanFilterMiddleware.IsAllowed(IPAddress.Parse(ip), Defaults));

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("172.32.0.1")]
    [InlineData("172.15.255.255")]
    [InlineData("192.169.0.1")]
    [InlineData("100.64.0.1")]
    [InlineData("2001:4860:4860::8888")]
    [InlineData("::ffff:8.8.8.8")]
    public void Rejects_public_addresses(string ip) =>
        Assert.False(LanFilterMiddleware.IsAllowed(IPAddress.Parse(ip), Defaults));

    [Fact]
    public void Rejects_an_unknown_address() => Assert.False(LanFilterMiddleware.IsAllowed(null, Defaults));

    [Fact]
    public void Configured_ranges_replace_the_defaults()
    {
        var custom = LanFilterMiddleware.ParseRanges(["192.168.10.0/24"]);

        Assert.True(LanFilterMiddleware.IsAllowed(IPAddress.Parse("192.168.10.5"), custom));
        Assert.False(LanFilterMiddleware.IsAllowed(IPAddress.Parse("192.168.11.5"), custom));
        Assert.False(LanFilterMiddleware.IsAllowed(IPAddress.Loopback, custom));
    }

    [Fact]
    public void Invalid_range_fails_fast() =>
        Assert.Throws<InvalidOperationException>(() => LanFilterMiddleware.ParseRanges(["192.168.1.0/99"]));
}
