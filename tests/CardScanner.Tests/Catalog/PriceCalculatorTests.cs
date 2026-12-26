using CardScanner.Core;
using CardScanner.Server.Pricing;
using Microsoft.Extensions.Configuration;

namespace CardScanner.Tests.Catalog;

public sealed class PriceCalculatorTests
{
    private static readonly PriceCalculator Calculator = new(new PricingOptions());

    [Fact]
    public void Uses_trend_for_near_mint_english()
    {
        var prices = new PriceInfo { Trend = 1.34m, Avg30 = 1.28m, Low = 0.27m };

        Assert.Equal(1.34m, Calculator.Suggest(prices, Condition.NM, Language.English, foil: false, firstEdition: false));
    }

    [Theory]
    [InlineData(Condition.MT, 10.00)]
    [InlineData(Condition.NM, 10.00)]
    [InlineData(Condition.EX, 8.50)]
    [InlineData(Condition.GD, 7.00)]
    [InlineData(Condition.LP, 6.00)]
    [InlineData(Condition.PL, 4.50)]
    [InlineData(Condition.PO, 3.00)]
    public void Applies_default_condition_factors(Condition condition, double expected)
    {
        var prices = new PriceInfo { Trend = 10m };

        Assert.Equal((decimal)expected, Calculator.Suggest(prices, condition, Language.English, false, false));
    }

    [Fact]
    public void Falls_back_to_avg30_then_low()
    {
        Assert.Equal(2m, Calculator.Suggest(new PriceInfo { Avg30 = 2m, Low = 1m }, Condition.NM, Language.English, false, false));
        Assert.Equal(1m, Calculator.Suggest(new PriceInfo { Low = 1m }, Condition.NM, Language.English, false, false));
        Assert.Equal(1m, Calculator.Suggest(new PriceInfo { Trend = 0m, Low = 1m }, Condition.NM, Language.English, false, false));
        Assert.Null(Calculator.Suggest(new PriceInfo(), Condition.NM, Language.English, false, false));
    }

    [Fact]
    public void Foil_uses_foil_trend_and_falls_back_to_regular()
    {
        var prices = new PriceInfo { Trend = 1m, TrendFoil = 5.73m };
        Assert.Equal(5.73m, Calculator.Suggest(prices, Condition.NM, Language.English, foil: true, firstEdition: false));

        var noFoil = new PriceInfo { Trend = 1m };
        Assert.Equal(1m, Calculator.Suggest(noFoil, Condition.NM, Language.English, foil: true, firstEdition: false));

        var foilAvg = new PriceInfo { Trend = 1m, Avg30Foil = 3m, LowFoil = 2m };
        Assert.Equal(3m, PriceCalculator.SelectBase(foilAvg, foil: true));
    }

    [Fact]
    public void Never_below_minimum()
    {
        var prices = new PriceInfo { Trend = 0.02m };

        Assert.Equal(0.02m, Calculator.Suggest(prices, Condition.PO, Language.English, false, false));
    }

    [Fact]
    public void Rounds_midpoint_away_from_zero()
    {
        // 0,85 × 0,10 = 0,085 → 0,09 (banker's rounding zou 0,08 geven)
        var prices = new PriceInfo { Trend = 0.10m };

        Assert.Equal(0.09m, Calculator.Suggest(prices, Condition.EX, Language.English, false, false));
    }

    [Fact]
    public void Applies_language_and_first_edition_factors()
    {
        var options = new PricingOptions { FirstEditionFactor = 2.5m };
        options.LanguageFactors[Language.Dutch] = 0.8m;
        var calc = new PriceCalculator(options);
        var prices = new PriceInfo { Trend = 10m };

        Assert.Equal(8m, calc.Suggest(prices, Condition.NM, Language.Dutch, false, false));
        Assert.Equal(25m, calc.Suggest(prices, Condition.NM, Language.English, false, firstEdition: true));
        Assert.Equal(17m, calc.Suggest(prices, Condition.EX, Language.Dutch, false, firstEdition: true)); // 10 × 0,85 × 0,8 × 2,5
        Assert.Equal(10m, calc.Suggest(prices, Condition.NM, Language.German, false, false)); // ontbrekende taal = 1,0
    }

    [Fact]
    public void Options_bind_from_configuration_and_keep_defaults()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Pricing:ConditionFactors:EX"] = "0.9",
                ["Pricing:LanguageFactors:Dutch"] = "0.75",
                ["Pricing:FirstEditionFactor"] = "1.5",
            })
            .Build();

        var options = config.GetSection(PricingOptions.SectionName).Get<PricingOptions>()!;

        Assert.Equal(0.9m, options.ConditionFactors[Condition.EX]);
        Assert.Equal(0.7m, options.ConditionFactors[Condition.GD]);
        Assert.Equal(0.75m, options.LanguageFactors[Language.Dutch]);
        Assert.Equal(1.0m, options.LanguageFactors[Language.English]);
        Assert.Equal(1.5m, options.FirstEditionFactor);
    }
}
