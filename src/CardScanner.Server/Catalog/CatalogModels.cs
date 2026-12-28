using CardScanner.Core;

namespace CardScanner.Server.Catalog;

/// <summary>Wat er gezocht wordt: meestal de herkenning van Claude, of een handmatige correctie.</summary>
/// <param name="Alternatives">Wat Claude ook mogelijk acht (andere set of ander nummer); Pokemon probeert die als set + nummer niet klopt.</param>
public sealed record CardQuery(
    Game Game,
    string? Name,
    string? SetCode = null,
    string? SetName = null,
    string? CollectorNumber = null,
    IReadOnlyList<RecognitionAlternative>? Alternatives = null,
    bool? HoloArtwork = null,
    string? Artist = null,
    string? BorderColor = null,
    int? CopyrightYear = null,
    Language? Language = null)
{
    /// <summary>Pokemon: heeft de kaart een holo-afbeelding (holo, geen reverse holo)? Onderscheidt holo- en niet-holoproducten.</summary>
    public static CardQuery From(RecognitionResult r) => new(
        r.Game, r.Name, r.SetCode, r.SetName, r.CollectorNumber, r.Alternatives,
        r.Game == Game.Pokemon ? r.IsFoil && !r.IsReverseHolo : null,
        r.Artist,
        r.BorderColor,
        r.CopyrightYear,
        r.Language);
}

/// <summary>Compacte Scryfall-printing (alleen wat matching en de app nodig hebben).</summary>
public sealed record MagicCard(
    string Name,
    string SetCode,
    string SetName,
    string CollectorNumber,
    int? CardmarketId,
    string? ImageUrl,
    DateOnly? ReleasedAt,
    string Lang = "en",
    string? Artist = null,
    string? BorderColor = null);

/// <summary>Een product uit de Cardmarket-productlijst (products_singles_{game}.json).</summary>
public sealed record CardmarketProduct(int IdProduct, string Name, int IdExpansion);

/// <summary>Een Pokemon-set volgens TCGdex.</summary>
public sealed record PokemonSet(string Id, string Name, int? OfficialCount);

/// <summary>Een Pokemon-kaart volgens TCGdex, met het Cardmarket idProduct.</summary>
/// <param name="Moves">Namen van aanvallen en abilities; Cardmarket zet die tussen haken in de productnaam, dus ze dienen als controle.</param>
/// <param name="Variants">De varianten volgens TCGdex ("normal", "holo", "reverse", ...); null als onbekend (oude cache).</param>
public sealed record PokemonCardInfo(
    string SetId,
    string LocalId,
    string Name,
    int? IdProduct,
    string? ImageUrl,
    IReadOnlyList<string>? Moves = null,
    IReadOnlyList<string>? Variants = null);

/// <summary>Eén regel uit de Cardmarket price guide (euro). Bij Pokemon zijn de "Foil"-velden de "-holo"-kolommen (reverse holo).</summary>
public readonly record struct PriceGuideRow(
    decimal? Trend,
    decimal? Low,
    decimal? Avg1,
    decimal? Avg7,
    decimal? Avg30,
    decimal? TrendFoil,
    decimal? LowFoil,
    decimal? Avg30Foil)
{
    public const string Source = "cardmarket-priceguide";

    public PriceInfo ToPriceInfo() => new()
    {
        Trend = Trend,
        Low = Low,
        Avg1 = Avg1,
        Avg7 = Avg7,
        Avg30 = Avg30,
        TrendFoil = TrendFoil,
        LowFoil = LowFoil,
        Avg30Foil = Avg30Foil,
        Source = Source,
    };
}
