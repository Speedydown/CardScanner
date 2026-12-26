namespace CardScanner.Server.Catalog;

/// <summary>Instellingen onder "Catalog": bronnen en verversing van de catalogus (zie docs/SPEC.md, "Catalogus en prijzen").</summary>
public sealed class CatalogOptions
{
    public const string SectionName = "Catalog";

    /// <summary>Generieke clientnaam, zonder persoonsgegevens (Scryfall vraagt om een User-Agent).</summary>
    public string UserAgent { get; set; } = "CardScanner/1.0";

    public string ScryfallBulkDataUrl { get; set; } = "https://api.scryfall.com/bulk-data";
    public string ScryfallBulkType { get; set; } = "default_cards";

    /// <summary>Basis van de publieke Cardmarket-bestanden (priceGuide/ en productList/).</summary>
    public string CardmarketBaseUrl { get; set; } = "https://downloads.s3.cardmarket.com/productCatalog";

    /// <summary>TCGdex API (gratis, zonder key): Pokemon-sets, collector numbers → Cardmarket idProduct en afbeeldingen.</summary>
    public string TcgdexBaseUrl { get; set; } = "https://api.tcgdex.net/v2/en";

    /// <summary>Een bestand ouder dan dit wordt opnieuw gedownload.</summary>
    public TimeSpan MaxAge { get; set; } = TimeSpan.FromHours(24);

    /// <summary>Hoe vaak de achtergrondtaak kijkt of er iets te verversen is.</summary>
    public TimeSpan CheckInterval { get; set; } = TimeSpan.FromHours(1);

    /// <summary>Downloaden uitzetten (bv. in tests): dan wordt alleen de bestaande cache geladen.</summary>
    public bool DownloadEnabled { get; set; } = true;

    /// <summary>
    /// Extra Pokemon-setaliassen (code of naam → TCGdex set-id), bovenop de ingebouwde tabel in <see cref="PokemonSetAliases"/>.
    /// Bv. "N1": "neo1".
    /// </summary>
    public Dictionary<string, string> PokemonSetAliases { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}
