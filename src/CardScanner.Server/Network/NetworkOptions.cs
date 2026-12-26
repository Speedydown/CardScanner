namespace CardScanner.Server.Network;

/// <summary>Instellingen onder "Network".</summary>
public sealed class NetworkOptions
{
    public const string SectionName = "Network";

    /// <summary>Loopback en de private ranges: alleen het lokale netwerk mag de server gebruiken.</summary>
    public static readonly IReadOnlyList<string> DefaultAllowedRanges =
    [
        "127.0.0.0/8",
        "::1/128",
        "10.0.0.0/8",
        "172.16.0.0/12",
        "192.168.0.0/16",
        "fe80::/10", // IPv6 link-local
        "fc00::/7", // IPv6 unique local (ULA)
    ];

    /// <summary>
    /// De toegestane ranges in CIDR-notatie. Leeg (niet gezet): <see cref="DefaultAllowedRanges"/>.
    /// Een gezette lijst vervangt de standaard helemaal.
    /// </summary>
    public List<string> AllowedRanges { get; set; } = [];
}
