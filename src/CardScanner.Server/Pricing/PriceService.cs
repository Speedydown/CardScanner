using CardScanner.Core;
using CardScanner.Server.Catalog;
using Microsoft.Extensions.Options;

namespace CardScanner.Server.Pricing;

/// <summary>Prijzen uit de Cardmarket price guide en de voorgestelde verkoopprijs (via <see cref="PriceCalculator"/>).</summary>
public sealed class PriceService(CatalogService catalog, IOptionsMonitor<PricingOptions> options)
{
    private PriceCalculator Calculator => new(options.CurrentValue);

    /// <summary>De prijzen voor een Cardmarket idProduct, of null als het product niet in de price guide staat.</summary>
    public PriceInfo? GetPrices(Game game, int idProduct) => catalog.GetPriceRow(game, idProduct)?.ToPriceInfo();

    /// <summary>Voorgestelde verkoopprijs voor een product; null als er geen prijs bekend is.</summary>
    /// <param name="foil">Magic foil of Pokemon reverse holo.</param>
    public decimal? Suggest(Game game, int idProduct, Condition condition, Language language, bool foil, bool firstEdition) =>
        GetPrices(game, idProduct) is { } prices ? Calculator.Suggest(prices, condition, language, foil, firstEdition) : null;

    public decimal? Suggest(PriceInfo prices, Condition condition, Language language, bool foil, bool firstEdition) =>
        Calculator.Suggest(prices, condition, language, foil, firstEdition);

    /// <summary>
    /// Voor een herkenning. Magic: foil → foil-kolommen. Pokemon: alleen reverse holo → "-holo"-kolommen; een gewone holo
    /// is op Cardmarket een eigen product met de gewone trend.
    /// </summary>
    public decimal? Suggest(PriceInfo prices, RecognitionResult recognition) =>
        Suggest(prices, recognition.Condition, recognition.Language, UsesFoilPrices(recognition), recognition.Game == Game.Pokemon && recognition.IsFirstEdition);

    public static bool UsesFoilPrices(RecognitionResult recognition) =>
        recognition.Game == Game.Pokemon ? recognition.IsReverseHolo : recognition.IsFoil;
}
