using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using CardScanner.Core;
using CardScanner.Server.Data;

namespace CardScanner.Server.Ebay;

/// <summary>Van een voorraaditem naar een eBay-advertentie (titel, beschrijving, conditie, kenmerken, prijs).</summary>
public static class EbayMapper
{
    public const int MaxTitleLength = 80;

    public static string Sku(int itemId) => $"cardscanner-{itemId}";

    public static int? ItemIdFromSku(string? sku) =>
        sku is not null && sku.StartsWith("cardscanner-", StringComparison.Ordinal) && int.TryParse(sku["cardscanner-".Length..], out var id) ? id : null;

    public static decimal Price(decimal itemPrice, decimal factor) => Math.Round(itemPrice * factor, 2, MidpointRounding.AwayFromZero);

    public static string GameName(Game game) => game == Game.Pokemon ? "Pokémon" : "Magic: The Gathering";

    public static string LanguageName(Language language) => language switch
    {
        Language.English => "Engels",
        Language.Dutch => "Nederlands",
        Language.German => "Duits",
        Language.French => "Frans",
        Language.Spanish => "Spaans",
        Language.Italian => "Italiaans",
        Language.Japanese => "Japans",
        Language.Portuguese => "Portugees",
        Language.Russian => "Russisch",
        Language.Korean => "Koreaans",
        Language.SimplifiedChinese => "Chinees (vereenvoudigd)",
        Language.TraditionalChinese => "Chinees (traditioneel)",
        _ => language.ToString(),
    };

    public static string ConditionName(Condition condition) => condition switch
    {
        Condition.MT => "Mint",
        Condition.NM => "Near Mint",
        Condition.EX => "Excellent",
        Condition.GD => "Good",
        Condition.LP => "Light Played",
        Condition.PL => "Played",
        _ => "Poor",
    };

    /// <summary>De waarde voor de eBay-conditiedescriptor "Card Condition" (40001) bij ongegradeerde kaarten.</summary>
    public static string CardConditionValue(Condition condition) => condition switch
    {
        Condition.MT or Condition.NM => "400010", // Near mint or better (Zo goed als nieuw)
        Condition.EX or Condition.GD => "400015", // Lightly played (Weinig gebruikt)
        Condition.LP => "400016",                  // Moderately played (Gemiddeld gebruikt)
        _ => "400017",                             // Heavily played (Veel gebruikt); de oude waarden 400011-400013 weigert eBay
    };

    public static string Finish(QueueItem item) => item.IsReverseHolo ? "Reverse Holo" : item.IsFoil ? (item.Game == Game.Pokemon ? "Holo" : "Foil") : "";

    public static string Title(QueueItem item)
    {
        var parts = new List<string> { item.Name };
        if (!string.IsNullOrWhiteSpace(item.CollectorNumber))
        {
            parts.Add($"#{item.CollectorNumber}");
        }

        if (!string.IsNullOrWhiteSpace(item.SetName))
        {
            parts.Add(item.SetName);
        }

        if (item.IsFirstEdition)
        {
            parts.Add("1st Edition");
        }

        if (Finish(item) is { Length: > 0 } finish)
        {
            parts.Add(finish);
        }

        parts.Add(item.Game == Game.Pokemon ? "Pokémon kaart" : "MTG");
        parts.Add(LanguageName(item.Language));
        parts.Add(item.Condition.ToString());

        var title = new StringBuilder();
        foreach (var part in parts)
        {
            var next = title.Length == 0 ? part : " " + part;
            if (title.Length + next.Length > MaxTitleLength)
            {
                continue; // dit deel past niet meer; probeer de kortere delen erna
            }

            title.Append(next);
        }

        return title.ToString();
    }

    public static string Description(QueueItem item)
    {
        var e = (string? s) => WebUtility.HtmlEncode(s ?? "");
        var lines = new List<string>
        {
            $"<p><b>{e(item.Name)}</b> uit <b>{e(item.SetName)}</b>{(string.IsNullOrWhiteSpace(item.CollectorNumber) ? "" : $", nummer {e(item.CollectorNumber)}")} ({e(GameName(item.Game))}).</p>",
            "<ul>",
            $"<li>Conditie: {e(ConditionName(item.Condition))} ({item.Condition}, Cardmarket-schaal)</li>",
            $"<li>Taal: {e(LanguageName(item.Language))}</li>",
        };
        if (Finish(item) is { Length: > 0 } finish)
        {
            lines.Add($"<li>Uitvoering: {e(finish)}</li>");
        }

        if (item.IsFirstEdition)
        {
            lines.Add("<li>1st Edition</li>");
        }

        lines.Add("</ul>");
        if (!string.IsNullOrWhiteSpace(item.Comment))
        {
            lines.Add($"<p>{e(item.Comment)}</p>");
        }

        lines.Add("<p>De foto's zijn van de kaart die je krijgt. Verzending in een sleeve, goed verpakt.</p>");
        return string.Concat(lines);
    }

    // Mogelijke namen van een kenmerk in het Engels, Nederlands en Duits (eBay gebruikt de taal van de site).
    private static readonly Dictionary<string, string[]> AspectNames = new()
    {
        ["game"] = ["game", "spel", "spiel"],
        ["cardName"] = ["cardname", "kaartnaam", "naamkaart", "kartenname", "character", "personage"],
        ["set"] = ["set", "serie", "kartenset", "setnaam"],
        ["number"] = ["cardnumber", "kaartnummer", "kartennummer", "nummer"],
        ["language"] = ["language", "taal", "sprache"],
        ["manufacturer"] = ["manufacturer", "fabrikant", "hersteller", "merk", "brand"],
        ["finish"] = ["finish", "afwerking", "oberflache", "oberflächenbeschaffenheit", "kaartafwerking"],
        ["features"] = ["features", "kenmerken", "besonderheiten", "eigenschappen"],
        ["graded"] = ["graded", "gegradeerd", "gegrade", "bewertet"],
        ["condition"] = ["cardcondition", "kaartconditie", "kaartstaat", "kartenzustand"],
        ["rarity"] = ["rarity", "zeldzaamheid", "seltenheit"],
    };

    private static readonly Dictionary<Language, string[]> LanguageValues = new()
    {
        [Language.English] = ["english", "engels", "englisch"],
        [Language.Dutch] = ["dutch", "nederlands", "niederlandisch"],
        [Language.German] = ["german", "duits", "deutsch"],
        [Language.French] = ["french", "frans", "franzosisch"],
        [Language.Spanish] = ["spanish", "spaans", "spanisch"],
        [Language.Italian] = ["italian", "italiaans", "italienisch"],
        [Language.Japanese] = ["japanese", "japans", "japanisch"],
        [Language.Portuguese] = ["portuguese", "portugees", "portugiesisch"],
        [Language.Russian] = ["russian", "russisch"],
        [Language.Korean] = ["korean", "koreaans", "koreanisch"],
        [Language.SimplifiedChinese] = ["chinese", "chinees", "chinesisch", "simplifiedchinese"],
        [Language.TraditionalChinese] = ["chinese", "chinees", "chinesisch", "traditionalchinese"],
    };

    internal static string Normalize(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text.Normalize(NormalizationForm.FormD))
        {
            if (char.IsLetterOrDigit(ch) && CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
            {
                sb.Append(char.ToLowerInvariant(ch));
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// Vult de kenmerken van de categorie die we kennen. Bij een keuzelijst (SELECTION_ONLY) alleen een waarde uit
    /// die lijst. Geeft ook de verplichte kenmerken terug die we niet konden vullen.
    /// </summary>
    public static (JsonObject Aspects, List<string> MissingRequired) BuildAspects(QueueItem item, IReadOnlyList<EbayAspect> aspects)
    {
        var result = new JsonObject();
        var missing = new List<string>();
        foreach (var aspect in aspects)
        {
            var key = AspectNames.FirstOrDefault(kv => kv.Value.Contains(Normalize(aspect.Name))).Key;
            var value = key switch
            {
                "game" => Pick(aspect, item.Game == Game.Pokemon ? ["pokemontcg", "pokemon"] : ["magicthegathering", "magic"], GameName(item.Game) + (item.Game == Game.Pokemon ? " TCG" : "")),
                "cardName" => Pick(aspect, [Normalize(item.Name)], item.Name),
                "set" => item.SetName is null ? null : Pick(aspect, [Normalize(item.SetName)], item.SetName),
                "number" => item.CollectorNumber is null ? null : Pick(aspect, [Normalize(item.CollectorNumber)], item.CollectorNumber),
                "language" => Pick(aspect, LanguageValues.GetValueOrDefault(item.Language, []), LanguageName(item.Language)),
                "manufacturer" => Pick(aspect, item.Game == Game.Pokemon ? ["thepokemoncompany", "nintendo", "wizardsofthecoast"] : ["wizardsofthecoast"],
                    item.Game == Game.Pokemon ? "The Pokémon Company" : "Wizards of the Coast"),
                "finish" => Finish(item) is { Length: > 0 } f ? Pick(aspect, [Normalize(f), f == "Reverse Holo" ? "reverseholo" : "holo"], f) : Pick(aspect, ["regular", "normal", "nonholo", "standaard"], null),
                "features" => item.IsFirstEdition ? Pick(aspect, ["1stedition", "firstedition", "eersteeditie"], "1st Edition") : null,
                "graded" => Pick(aspect, ["no", "nee", "nein"], "Nee"),
                _ => null,
            };

            if (value is not null)
            {
                result[aspect.Name] = new JsonArray(value);
            }
            else if (aspect.Required)
            {
                missing.Add(aspect.Name);
            }
        }

        return (result, missing);
    }

    /// <summary>Een waarde uit de lijst die (genormaliseerd) gelijk is aan of begint met een van de wensen; bij vrije tekst de standaard.</summary>
    private static string? Pick(EbayAspect aspect, IReadOnlyList<string> wanted, string? freeText)
    {
        var values = aspect.Values.Select(v => (Value: v, Key: Normalize(v))).ToList();
        foreach (var want in wanted.Where(w => w.Length > 0))
        {
            if (values.FirstOrDefault(v => v.Key == want).Value is { } exact)
            {
                return exact;
            }
        }

        foreach (var want in wanted.Where(w => w.Length > 2))
        {
            if (values.FirstOrDefault(v => v.Key.StartsWith(want, StringComparison.Ordinal)).Value is { } prefix)
            {
                return prefix;
            }
        }

        return aspect.SelectionOnly ? null : freeText;
    }

    public static JsonObject InventoryItem(QueueItem item, JsonObject aspects, IReadOnlyList<string> imageUrls, int quantity) => new()
    {
        ["availability"] = new JsonObject { ["shipToLocationAvailability"] = new JsonObject { ["quantity"] = quantity } },
        ["condition"] = "USED_VERY_GOOD", // eBay-conditie 4000 "Ungraded" bij losse ruilkaarten
        ["conditionDescriptors"] = new JsonArray(new JsonObject
        {
            ["name"] = "40001",
            ["values"] = new JsonArray(CardConditionValue(item.Condition)),
        }),
        ["product"] = new JsonObject
        {
            ["title"] = Title(item),
            ["description"] = Description(item),
            ["aspects"] = aspects,
            ["imageUrls"] = new JsonArray(imageUrls.Select(u => (JsonNode)JsonValue.Create(u)!).ToArray()),
        },
    };

    public static JsonObject Offer(QueueItem item, EbayOptions o, string categoryId, EbayPolicies policies, decimal price, int quantity) => new()
    {
        ["sku"] = Sku(item.Id),
        ["marketplaceId"] = o.Marketplace,
        ["format"] = "FIXED_PRICE",
        ["availableQuantity"] = quantity,
        ["categoryId"] = categoryId,
        ["listingDescription"] = Description(item),
        ["merchantLocationKey"] = o.MerchantLocationKey,
        ["listingPolicies"] = new JsonObject
        {
            ["fulfillmentPolicyId"] = policies.FulfillmentPolicyId,
            ["paymentPolicyId"] = policies.PaymentPolicyId,
            ["returnPolicyId"] = policies.ReturnPolicyId,
        },
        ["pricingSummary"] = new JsonObject { ["price"] = EbayClient.Money(price, o.Currency) },
    };
}
