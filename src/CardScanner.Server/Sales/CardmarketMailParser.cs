using System.Globalization;
using System.Text.RegularExpressions;
using CardScanner.Core;

namespace CardScanner.Server.Sales;

public enum CardmarketMailKind
{
    Other,
    /// <summary>"Shipment 123 for Koper: SOLD": er is een bestelling geplaatst.</summary>
    Sold,
    /// <summary>"Shipment 123 ... Cancelled" of "... has been cancelled": de bestelling is geannuleerd.</summary>
    Cancelled,
    /// <summary>"Shipment 123 for Koper: Please ship" (ook de herinnering met "!"): betaald, met het verzendadres.</summary>
    PleaseShip,
    /// <summary>"Shipment 123 for Koper: Arrival": de koper heeft de zending ontvangen.</summary>
    Arrived,
}

public sealed record CardmarketMailSubject(CardmarketMailKind Kind, string Shipment);

public sealed record CardmarketOrderInfo(string Buyer, List<string> Address, List<string> ArticleLines, decimal? Total);

/// <summary>Een regel uit "Contents:" van een Cardmarket-verkoopmail.</summary>
public sealed record CardmarketSoldArticle(
    int Line,
    int Quantity,
    string Name,
    string? Expansion,
    string? Number,
    Language? Language,
    Condition? Condition,
    bool IsFoil,
    bool IsReverseHolo,
    bool IsFirstEdition,
    decimal? Price);

/// <summary>
/// Leest de mails van Cardmarket (noreply@cardmarket.com). Voorbeeld van een artikelregel:
/// <c>1x Vengeful Dead (Scourge) - C - English - NM 0,12 EUR</c>.
/// </summary>
public static partial class CardmarketMailParser
{
    [GeneratedRegex(@"Shipment\s+#?(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex ShipmentRegex();

    [GeneratedRegex(@"^\s*(\d+)x\s+(.+?)\s+(\d+(?:[.,]\d{3})*[.,]\d{2})\s*EUR\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex ArticleRegex();

    [GeneratedRegex(@"^(.*\S)\s+\(([^()]+)\)$")]
    private static partial Regex NameExpansionRegex();

    public static CardmarketMailSubject? ParseSubject(string? subject)
    {
        if (string.IsNullOrWhiteSpace(subject))
        {
            return null;
        }

        var shipment = ShipmentRegex().Match(subject);
        if (!shipment.Success)
        {
            return null;
        }

        var kind = CardmarketMailKind.Other;
        if (subject.TrimEnd().EndsWith(": SOLD", StringComparison.OrdinalIgnoreCase))
        {
            kind = CardmarketMailKind.Sold;
        }
        else if (subject.Contains(": Please ship", StringComparison.OrdinalIgnoreCase))
        {
            kind = CardmarketMailKind.PleaseShip;
        }
        else if (subject.Contains(": Arrival", StringComparison.OrdinalIgnoreCase))
        {
            kind = CardmarketMailKind.Arrived;
        }
        else if (subject.Contains("cancelled", StringComparison.OrdinalIgnoreCase)
                 && !subject.Contains("requested", StringComparison.OrdinalIgnoreCase))
        {
            kind = CardmarketMailKind.Cancelled;
        }

        return new CardmarketMailSubject(kind, shipment.Groups[1].Value);
    }

    /// <summary>De artikelen uit de mailtekst; regels als "Shipping 2,30 EUR" en "Total ..." vallen af.</summary>
    public static List<CardmarketSoldArticle> ParseArticles(string? body)
    {
        var result = new List<CardmarketSoldArticle>();
        if (string.IsNullOrWhiteSpace(body))
        {
            return result;
        }

        var lineNo = 0;
        foreach (var raw in body.Split('\n'))
        {
            var match = ArticleRegex().Match(raw.TrimEnd('\r'));
            if (!match.Success)
            {
                continue;
            }

            lineNo++;
            var article = ParseArticle(lineNo, int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture),
                match.Groups[2].Value, ParsePrice(match.Groups[3].Value));
            if (article is not null)
            {
                result.Add(article);
            }
        }

        return result;
    }

    private static CardmarketSoldArticle? ParseArticle(int line, int quantity, string middle, decimal? price)
    {
        var parts = middle.Split(" - ", StringSplitOptions.TrimEntries);
        var conditionIndex = Array.FindLastIndex(parts, p => ParseCondition(p) is not null);
        if (conditionIndex < 1)
        {
            return null;
        }

        var languageIndex = Array.FindLastIndex(parts, conditionIndex - 1, conditionIndex, p => ParseLanguage(p) is not null);
        var nameEnd = languageIndex >= 0 ? languageIndex : conditionIndex;

        // Het eerste deel is "Naam (Uitbreiding)"; daartussen staan zeldzaamheid en soms een kaartnummer.
        var nameExpansion = NameExpansionRegex().Match(parts[0]);
        var name = nameExpansion.Success ? nameExpansion.Groups[1].Value : parts[0];
        var expansion = nameExpansion.Success ? nameExpansion.Groups[2].Value.Trim() : null;
        string? number = null;
        for (var i = 1; i < nameEnd; i++)
        {
            if (parts[i].Any(char.IsDigit))
            {
                number = parts[i];
            }
        }

        var extras = string.Join(' ', parts.Skip(conditionIndex + 1)).ToLowerInvariant();
        return new CardmarketSoldArticle(
            line,
            quantity,
            name.Trim(),
            expansion,
            number,
            languageIndex >= 0 ? ParseLanguage(parts[languageIndex]) : null,
            ParseCondition(parts[conditionIndex]),
            IsFoil: extras.Contains("foil") && !extras.Contains("reverse"),
            IsReverseHolo: extras.Contains("reverse"),
            IsFirstEdition: extras.Contains("first ed") || extras.Contains("1st ed"),
            price);
    }

    /// <summary>
    /// Koper, verzendadres en totaal uit een "Please ship"-mail. Het adres staat tussen de regel "Status: ..." en
    /// "Tracking:".
    /// </summary>
    public static CardmarketOrderInfo? ParseOrder(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        var lines = body.Replace("\r", "").Split('\n').Select(l => l.Trim()).ToList();
        var buyer = lines.FirstOrDefault(l => l.StartsWith("Buyer:", StringComparison.OrdinalIgnoreCase))?[6..].Trim();
        var status = lines.FindIndex(l => l.StartsWith("Status:", StringComparison.OrdinalIgnoreCase));
        var tracking = lines.FindIndex(l => l.StartsWith("Tracking:", StringComparison.OrdinalIgnoreCase));
        if (buyer is null || status < 0 || tracking <= status)
        {
            return null;
        }

        var address = lines.Skip(status + 1).Take(tracking - status - 1).Where(l => l.Length > 0).ToList();
        if (address.Count == 0)
        {
            return null;
        }

        decimal? total = null;
        var totalLine = lines.FirstOrDefault(l => l.StartsWith("Total sale price:", StringComparison.OrdinalIgnoreCase));
        if (totalLine is not null)
        {
            total = ParsePrice(totalLine["Total sale price:".Length..].Replace("EUR", "").Trim());
        }

        var articles = lines.Where(l => ArticleRegex().IsMatch(l)).ToList();
        return new CardmarketOrderInfo(buyer, address, articles, total);
    }

    public static Condition? ParseCondition(string text) => text.Trim().ToUpperInvariant() switch
    {
        "MT" => Condition.MT,
        "NM" => Condition.NM,
        "EX" => Condition.EX,
        "GD" => Condition.GD,
        "LP" => Condition.LP,
        "PL" => Condition.PL,
        "PO" => Condition.PO,
        _ => null,
    };

    public static Language? ParseLanguage(string text)
    {
        var key = new string(text.Where(char.IsLetter).ToArray()).ToLowerInvariant();
        return key switch
        {
            "schinese" or "simplifiedchinese" => Core.Language.SimplifiedChinese,
            "tchinese" or "traditionalchinese" => Core.Language.TraditionalChinese,
            _ => Enum.TryParse<Language>(key, ignoreCase: true, out var language) && Enum.IsDefined(language) ? language : null,
        };
    }

    private static decimal? ParsePrice(string text)
    {
        // Cardmarket schrijft "1.234,56" of "0,12".
        var normalized = text.Replace(".", "").Replace(',', '.');
        if (text.Length > 3 && text[^3] == '.')
        {
            normalized = text.Replace(",", "");
        }

        return decimal.TryParse(normalized, NumberStyles.Number, CultureInfo.InvariantCulture, out var price) ? price : null;
    }
}
