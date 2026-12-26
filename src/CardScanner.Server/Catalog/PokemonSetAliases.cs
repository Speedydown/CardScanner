namespace CardScanner.Server.Catalog;

/// <summary>
/// Ingebouwde mappingtabel van gangbare Pokemon-setcodes/-namen naar TCGdex set-id's, voor als Claude een code of een
/// afwijkende naam geeft. Setnamen en TCGdex-id's zelf matchen ook zonder deze tabel. Uit te breiden via
/// <c>Catalog:PokemonSetAliases</c>.
/// </summary>
public static class PokemonSetAliases
{
    public static IReadOnlyDictionary<string, string> BuiltIn { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        // Wizards of the Coast-tijdperk: officiële afkortingen (TCG Online-codes).
        ["BS"] = "base1", ["Base"] = "base1", ["Base Set Unlimited"] = "base1",
        ["JU"] = "base2",
        ["FO"] = "base3",
        ["B2"] = "base4",
        ["TR"] = "base5",
        ["G1"] = "gym1",
        ["G2"] = "gym2",
        ["N1"] = "neo1", ["Neo 1"] = "neo1",
        ["N2"] = "neo2", ["Neo 2"] = "neo2",
        ["N3"] = "neo3", ["Neo 3"] = "neo3",
        ["N4"] = "neo4", ["Neo 4"] = "neo4",
        ["LC"] = "lc",
        ["Expedition"] = "ecard1",
    };
}
