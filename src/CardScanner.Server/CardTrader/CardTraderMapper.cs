using System.Text.Json.Nodes;
using CardScanner.Core;
using CardScanner.Server.Data;
using CardScanner.Server.Sales;

namespace CardScanner.Server.CardTrader;

/// <summary>Vertaalt een voorraaditem naar een CardTrader-product: welke blueprint en welke properties.</summary>
public static class CardTraderMapper
{
    /// <summary>De condities van CardTrader, van best naar slechtst.</summary>
    public static readonly string[] Conditions =
        ["Mint", "Near Mint", "Slightly Played", "Moderately Played", "Played", "Heavily Played", "Poor"];

    /// <summary>
    /// Cardmarket-conditie naar CardTrader: MT=Mint, NM=Near Mint, EX=Slightly Played, GD=Moderately Played,
    /// LP=Played, PL=Heavily Played, PO=Poor. Kent de blueprint die waarde niet, dan de eerstvolgende slechtere
    /// (nooit een betere staat beloven).
    /// </summary>
    public static string? MapCondition(Condition condition, IReadOnlyCollection<string> possible)
    {
        var start = condition switch
        {
            Condition.MT => 0,
            Condition.NM => 1,
            Condition.EX => 2,
            Condition.GD => 3,
            Condition.LP => 4,
            Condition.PL => 5,
            _ => 6,
        };

        // Pokemon kent op CardTrader geen "Heavily Played": daar is "Played" de laagste staat vóór "Poor" en dekt die
        // ook zwaar bespeelde kaarten. Een Cardmarket-PL zou anders als Poor (beschadigd) te koop staan.
        if (condition == Condition.PL
            && !possible.Contains("Heavily Played", StringComparer.OrdinalIgnoreCase)
            && possible.FirstOrDefault(p => string.Equals(p, "Played", StringComparison.OrdinalIgnoreCase)) is { } played)
        {
            return played;
        }

        for (var i = start; i < Conditions.Length; i++)
        {
            var match = possible.FirstOrDefault(p => string.Equals(p, Conditions[i], StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                return match;
            }
        }

        return null;
    }

    private static readonly Dictionary<Language, string[]> LanguageValues = new()
    {
        [Language.English] = ["en", "english"],
        [Language.French] = ["fr", "french"],
        [Language.German] = ["de", "german"],
        [Language.Spanish] = ["es", "spanish"],
        [Language.Italian] = ["it", "italian"],
        [Language.Japanese] = ["jp", "ja", "japanese"],
        [Language.Portuguese] = ["pt", "portuguese"],
        [Language.Russian] = ["ru", "russian"],
        [Language.Korean] = ["kr", "ko", "korean"],
        [Language.SimplifiedChinese] = ["zh-cn", "zh", "cn", "s-chinese", "simplified chinese"],
        [Language.TraditionalChinese] = ["zh-tw", "tw", "t-chinese", "traditional chinese"],
        [Language.Dutch] = ["nl", "dutch"],
    };

    public static string? MapLanguage(Language language, IReadOnlyCollection<string> possible) =>
        LanguageValues.TryGetValue(language, out var values)
            ? possible.FirstOrDefault(p => values.Contains(p.Trim().ToLowerInvariant()))
            : null;

    /// <summary>De blueprint met dit Cardmarket-product-id (idProduct).</summary>
    public static CardTraderBlueprint? PickBlueprint(QueueItem item, IEnumerable<CardTraderBlueprint> blueprints) =>
        blueprints.FirstOrDefault(b => b.CardMarketIds.Contains(item.IdProduct));

    /// <summary>De uitbreidingen waarin de blueprint van dit item waarschijnlijk zit, beste eerst.</summary>
    public static List<CardTraderExpansion> CandidateExpansions(QueueItem item, IEnumerable<CardTraderExpansion> expansions)
    {
        var name = item.SetName is null ? null : CardmarketSaleBooker.Normalize(item.SetName);
        return expansions
            .Select(e => (Expansion: e, Score: Score(item, name, e)))
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score)
            .Select(x => x.Expansion)
            .Take(6)
            .ToList();
    }

    private static int Score(QueueItem item, string? name, CardTraderExpansion e)
    {
        if (item.SetCode is { Length: > 0 } code && string.Equals(e.Code, code, StringComparison.OrdinalIgnoreCase))
        {
            return 3;
        }

        if (name is not { Length: > 0 })
        {
            return 0;
        }

        var other = CardmarketSaleBooker.Normalize(e.Name);
        if (other == name)
        {
            return 2;
        }

        return other.Length >= 4 && name.Length >= 4 && (other.Contains(name) || name.Contains(other)) ? 1 : 0;
    }

    /// <summary>
    /// De properties voor het product, alleen met namen die de blueprint kent. Een eigenschap die het item heeft maar
    /// de blueprint niet kan uitdrukken (bv. reverse holo, een taal die er niet is) geeft een fout: liever niet
    /// aanbieden dan verkeerd.
    /// </summary>
    public static (JsonObject? Properties, string? Error) BuildProperties(QueueItem item, CardTraderBlueprint blueprint)
    {
        var props = new JsonObject();
        var editable = blueprint.EditableProperties;
        CardTraderProperty? Find(Func<string, bool> match) => editable.FirstOrDefault(p => match(p.Name.ToLowerInvariant()));

        if (Find(n => n == "condition") is { } condition)
        {
            var value = MapCondition(item.Condition, condition.PossibleValues);
            if (value is null)
            {
                return (null, $"conditie {item.Condition} kan niet op CardTrader");
            }

            props["condition"] = value;
        }

        var language = Find(n => n.EndsWith("language"));
        if (language is not null)
        {
            var value = MapLanguage(item.Language, language.PossibleValues);
            if (value is null)
            {
                return (null, $"taal {item.Language} kan niet bij deze kaart op CardTrader");
            }

            props[language.Name] = value;
        }
        else if (item.Language != Language.English)
        {
            return (null, $"taal {item.Language} kan niet bij deze kaart op CardTrader");
        }

        // Bij Pokémon betekent IsFoil "holo": dat is bij CardTrader een eigen blueprint (gevonden via het Cardmarket-
        // product), geen property. Alleen als de blueprint wel een foil-property heeft, zetten we die.
        var foil = Find(n => n.EndsWith("_foil") || n == "foil");
        if (item.Game == Game.Pokemon && foil is null)
        {
        }
        else if (!SetFlag(props, foil, item.IsFoil))
        {
            return (null, "foil kan niet bij deze kaart op CardTrader");
        }

        if (!SetFlag(props, Find(n => n.Contains("reverse")), item.IsReverseHolo))
        {
            return (null, "reverse holo kan niet bij deze kaart op CardTrader");
        }

        if (!SetFlag(props, Find(n => n.Contains("first_edition") || n == "1st_edition"), item.IsFirstEdition))
        {
            return (null, "1st Edition kan niet bij deze kaart op CardTrader");
        }

        SetFlag(props, Find(n => n == "signed"), false);
        SetFlag(props, Find(n => n == "altered"), false);
        return (props, null);
    }

    /// <summary>Zet een ja/nee-property. Onwaar mag altijd; waar alleen als de blueprint de property heeft.</summary>
    private static bool SetFlag(JsonObject props, CardTraderProperty? property, bool value)
    {
        if (property is null)
        {
            return !value;
        }

        props[property.Name] = value;
        return true;
    }
}
