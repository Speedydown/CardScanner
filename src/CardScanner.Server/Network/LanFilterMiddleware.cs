using System.Net;
using Microsoft.Extensions.Options;

namespace CardScanner.Server.Network;

/// <summary>Laat alleen verzoeken toe van loopback en het lokale netwerk (<see cref="NetworkOptions.AllowedRanges"/>); de rest krijgt 403.</summary>
public sealed class LanFilterMiddleware(RequestDelegate next, IOptions<NetworkOptions> options, ILogger<LanFilterMiddleware> logger)
{
    private readonly IReadOnlyList<IPNetwork> _allowed = ParseRanges(options.Value.AllowedRanges is { Count: > 0 } ranges
        ? ranges
        : NetworkOptions.DefaultAllowedRanges);

    public async Task InvokeAsync(HttpContext context)
    {
        var remote = context.Connection.RemoteIpAddress;
        if (!IsAllowed(remote, _allowed))
        {
            logger.LogWarning("Verzoek van {Remote} geweigerd: niet van het lokale netwerk", remote?.ToString() ?? "(onbekend)");
            await Results.Problem(
                    detail: "De CardScanner-server is alleen bereikbaar vanaf het lokale netwerk.",
                    statusCode: StatusCodes.Status403Forbidden)
                .ExecuteAsync(context);
            return;
        }

        await next(context);
    }

    /// <summary>Een onbekend adres wordt geweigerd; een IPv4-mapped IPv6-adres (::ffff:a.b.c.d) telt als het IPv4-adres.</summary>
    public static bool IsAllowed(IPAddress? address, IEnumerable<IPNetwork> allowed)
    {
        if (address is null)
        {
            return false;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        // Scope-id (fe80::1%12) hoort niet bij de vergelijking.
        if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 && address.ScopeId != 0)
        {
            address = new IPAddress(address.GetAddressBytes());
        }

        return allowed.Any(n => n.Contains(address));
    }

    public static IReadOnlyList<IPNetwork> ParseRanges(IEnumerable<string> ranges) =>
        ranges.Select(r => IPNetwork.TryParse(r.Trim(), out var network)
                ? network
                : throw new InvalidOperationException($"Network:AllowedRanges bevat een ongeldige range: '{r}' (verwacht CIDR, bv. 192.168.0.0/16)."))
            .ToList();
}
