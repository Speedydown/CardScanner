using CardScanner.Core;

namespace CardScanner.Server.Pricing;

/// <summary>
/// Pure rekenlogica voor de voorgestelde verkoopprijs, zonder IO:
/// basis × conditiefactor × taalfactor × 1st Edition-factor, afgerond op 0,01 (AwayFromZero) en minimaal <see cref="PricingOptions.MinimumPrice"/>.
/// </summary>
public sealed class PriceCalculator(PricingOptions options)
{
    /// <summary>
    /// De basisprijs: trend, anders avg30, anders low. Bij foil/reverse holo eerst de foil-kolommen (foil-trend, -avg30, -low);
    /// zijn die er niet, dan de gewone.
    /// </summary>
    public static decimal? SelectBase(PriceInfo prices, bool foil)
    {
        static decimal? Positive(decimal? v) => v is > 0 ? v : null;

        var regular = Positive(prices.Trend) ?? Positive(prices.Avg30) ?? Positive(prices.Low);
        return foil
            ? Positive(prices.TrendFoil) ?? Positive(prices.Avg30Foil) ?? Positive(prices.LowFoil) ?? regular
            : regular;
    }

    public decimal ConditionFactor(Condition condition) => options.ConditionFactors.GetValueOrDefault(condition, 1.0m);

    public decimal LanguageFactor(Language language) => options.LanguageFactors.GetValueOrDefault(language, 1.0m);

    /// <summary>Voorgestelde prijs, of null als de price guide geen bruikbare prijs heeft.</summary>
    /// <param name="foil">Magic foil of Pokemon reverse holo.</param>
    /// <param name="firstEdition">Pokemon 1st Edition (zelfde Cardmarket-product, eigen factor).</param>
    public decimal? Suggest(PriceInfo prices, Condition condition, Language language, bool foil, bool firstEdition)
    {
        if (SelectBase(prices, foil) is not decimal basis)
        {
            return null;
        }

        var price = basis * ConditionFactor(condition) * LanguageFactor(language) * (firstEdition ? options.FirstEditionFactor : 1.0m);
        price = Math.Round(price, 2, MidpointRounding.AwayFromZero);
        return Math.Max(price, options.MinimumPrice);
    }
}
