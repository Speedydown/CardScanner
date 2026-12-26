using CardScanner.Core;

namespace CardScanner.Server.Pricing;

/// <summary>Instellingen onder "Pricing" voor de voorgestelde verkoopprijs.</summary>
public sealed class PricingOptions
{
    public const string SectionName = "Pricing";

    /// <summary>Factor per conditie. Config vult aan of overschrijft per sleutel.</summary>
    public Dictionary<Condition, decimal> ConditionFactors { get; set; } = new()
    {
        [Condition.MT] = 1.0m,
        [Condition.NM] = 1.0m,
        [Condition.EX] = 0.85m,
        [Condition.GD] = 0.7m,
        [Condition.LP] = 0.6m,
        [Condition.PL] = 0.45m,
        [Condition.PO] = 0.3m,
    };

    /// <summary>Factor per taal; een taal die ontbreekt telt als 1,0.</summary>
    public Dictionary<Language, decimal> LanguageFactors { get; set; } = new()
    {
        [Language.English] = 1.0m,
        [Language.Dutch] = 1.0m,
    };

    /// <summary>Factor voor een Pokemon 1st Edition (Cardmarket en de price guide maken er geen apart product van).</summary>
    public decimal FirstEditionFactor { get; set; } = 1.0m;

    /// <summary>Ondergrens van de voorgestelde prijs (Cardmarket-minimum).</summary>
    public decimal MinimumPrice { get; set; } = 0.02m;
}
