using System.Globalization;
using CardScanner.Core;
using Condition = CardScanner.Core.Condition;

namespace CardScanner.App.Services;

/// <summary>Nederlandse weergave van prijzen, condities, talen en statussen.</summary>
public static class Formatting
{
    public static CultureInfo Dutch { get; } = CultureInfo.GetCultureInfo("nl-NL");

    /// <summary>"€ 1,23", of "–" als er geen prijs is.</summary>
    public static string Money(decimal? value) =>
        value is { } v ? "€ " + v.ToString("0.00", Dutch) : "–";

    /// <summary>De tekst van de melding zolang de scanwachtrij op de achtergrond werkt.</summary>
    public static string RecognizingNotice(int pending) =>
        pending == 1 ? "CardScanner herkent 1 kaart" : $"CardScanner herkent {pending} kaarten";

    /// <summary>Een prijs zonder valutateken voor een invoerveld, bv. "1,23".</summary>
    public static string PriceInput(decimal value) => value.ToString("0.00", Dutch);

    /// <summary>
    /// Leest "1,50", "1.50", "€ 1,50" of "1" in, ongeacht de locale van de telefoon: komma en punt zijn allebei het
    /// decimaalteken. Negatief, meer dan 2 decimalen of een duizendtalscheiding is ongeldig.
    /// </summary>
    public static bool TryParsePrice(string? text, out decimal price)
    {
        price = 0;
        var t = (text ?? "").Replace("€", "", StringComparison.Ordinal).Trim();
        if (t.Length == 0)
        {
            return false;
        }

        // Eén scheidingsteken: komma of punt als decimaalteken (geen duizendtallen bij kaartprijzen).
        if (t.Count(c => c is ',' or '.') > 1)
        {
            return false;
        }

        t = t.Replace(',', '.');
        if (!decimal.TryParse(t, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)
            || decimal.Round(value, 2) != value)
        {
            return false;
        }

        price = value;
        return true;
    }

    /// <summary>Boven deze factor maal de trendprijs vraagt de app of de prijs echt klopt (bv. 150 i.p.v. 1,50).</summary>
    public const decimal ImplausiblePriceFactor = 20m;

    /// <summary>True als de prijs meer dan <see cref="ImplausiblePriceFactor"/>× de trend is (alleen als er een trend bekend is).</summary>
    public static bool IsImplausiblePrice(decimal price, decimal? trend) =>
        trend is > 0 && price > trend.Value * ImplausiblePriceFactor;

    /// <summary>Leest een aantal van 1 tot en met 999 in (spaties mogen).</summary>
    public static bool TryParseQuantity(string? text, out int quantity) =>
        int.TryParse(text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out quantity) && quantity is >= 1 and <= 999;

    public static string ConditionLabel(Condition condition) => condition switch
    {
        Condition.MT => "MT – Mint",
        Condition.NM => "NM – Near Mint",
        Condition.EX => "EX – Excellent",
        Condition.GD => "GD – Good",
        Condition.LP => "LP – Light Played",
        Condition.PL => "PL – Played",
        Condition.PO => "PO – Poor",
        _ => condition.ToString(),
    };

    public static string LanguageLabel(Language language) => language switch
    {
        Language.English => "Engels",
        Language.Dutch => "Nederlands",
        Language.German => "Duits",
        Language.French => "Frans",
        Language.Spanish => "Spaans",
        Language.Italian => "Italiaans",
        Language.Portuguese => "Portugees",
        Language.Japanese => "Japans",
        Language.Korean => "Koreaans",
        Language.Russian => "Russisch",
        Language.SimplifiedChinese => "Chinees (vereenvoudigd)",
        Language.TraditionalChinese => "Chinees (traditioneel)",
        _ => language.ToString(),
    };

    public static string StatusLabel(QueueStatus status) => status switch
    {
        QueueStatus.Queued => "In wachtrij",
        QueueStatus.Posting => "Wordt geplaatst",
        QueueStatus.Posted => "Geplaatst",
        QueueStatus.Failed => "Mislukt",
        QueueStatus.Sold => "Verkocht",
        _ => status.ToString(),
    };

    /// <summary>"Magic 2010 (M10) #146", met alleen de delen die er zijn.</summary>
    public static string SetLine(string? setName, string? setCode, string? collectorNumber)
    {
        var set = (setName, setCode) switch
        {
            ({ Length: > 0 } n, { Length: > 0 } c) => $"{n} ({c})",
            ({ Length: > 0 } n, _) => n,
            (_, { Length: > 0 } c) => c,
            _ => "",
        };
        var number = string.IsNullOrWhiteSpace(collectorNumber) ? "" : "#" + collectorNumber;
        return string.Join(" ", new[] { set, number }.Where(s => s.Length > 0));
    }
}
