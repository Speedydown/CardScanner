using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CardScanner.Core;

namespace CardScanner.Server.Recognition;

/// <summary>
/// Zet het antwoord van Claude om naar een <see cref="RecognitionResult"/>. Pure klasse, zonder IO.
/// Accepteert een kaal JSON-object, JSON in een ```json-blok, en tekst vóór of na het object.
/// Waarden worden genormaliseerd: "Near Mint" → NM, "Pokémon" → Pokemon, "Nederlands" → Dutch, "85%" → 0.85.
/// </summary>
public static partial class ClaudeResponseParser
{
    /// <exception cref="ClaudeResponseException">Geen (geldig) JSON-object, of een verplicht veld ontbreekt of is onbekend.</exception>
    /// <summary>
    /// Leest het antwoord op <see cref="RecognitionPrompt.BuildPickCliPrompt"/>: <c>{"choice": 2, "reason": "..."}</c>,
    /// met choice vanaf 1. Null bij geen keuze, een ongeldig nummer of onleesbare tekst.
    /// </summary>
    public static PrintingChoice? ParsePick(string? text, int candidateCount)
    {
        if (string.IsNullOrWhiteSpace(text) || ExtractJsonObject(text) is not { } json)
        {
            return null;
        }

        using var doc = JsonDocument.Parse(json);
        var fields = Normalize(doc.RootElement);
        if (!fields.TryGetValue("choice", out var choice))
        {
            return null;
        }

        int? number = choice.ValueKind switch
        {
            JsonValueKind.Number when choice.TryGetInt32(out var n) => n,
            JsonValueKind.String when int.TryParse(choice.GetString(), out var n) => n,
            _ => null,
        };
        return number is int c && c >= 1 && c <= candidateCount ? new PrintingChoice(c - 1, GetString(fields, "reason")) : null;
    }

    public static RecognitionResult Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new ClaudeResponseException("Claude gaf een leeg antwoord.", text);
        }

        var json = ExtractJsonObject(text)
            ?? throw new ClaudeResponseException("Het antwoord van Claude bevat geen geldig JSON-object.", text);

        using var doc = JsonDocument.Parse(json);
        return Parse(doc.RootElement, json, text);
    }

    private static RecognitionResult Parse(JsonElement root, string json, string text)
    {
        var fields = Normalize(root);

        var name = GetString(fields, "name");
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ClaudeResponseException("Het antwoord van Claude mist de kaartnaam (name).", text);
        }

        return new RecognitionResult
        {
            Game = ParseGame(GetString(fields, "game"), text),
            Name = name.Trim(),
            SetCode = GetString(fields, "setcode", "set"),
            SetName = GetString(fields, "setname"),
            CollectorNumber = GetString(fields, "collectornumber", "number"),
            Artist = GetString(fields, "artist", "illustrator"),
            BorderColor = GetString(fields, "bordercolor", "border")?.Trim().ToLowerInvariant(),
            CopyrightYear = ParseYear(GetString(fields, "copyrightyear", "copyright")),
            Language = ParseLanguage(GetString(fields, "language"), text),
            IsFoil = GetBool(fields, "isfoil", "foil"),
            IsFirstEdition = GetBool(fields, "isfirstedition", "firstedition"),
            IsReverseHolo = GetBool(fields, "isreverseholo", "reverseholo"),
            Condition = ParseCondition(GetString(fields, "condition"), text),
            ConditionReasoning = GetString(fields, "conditionreasoning", "conditionreason"),
            Confidence = GetConfidence(fields, "confidence"),
            ConditionConfidence = GetConfidence(fields, "conditionconfidence"),
            Alternatives = ParseAlternatives(fields),
            RawJson = json,
        };
    }

    /// <summary>
    /// Haalt het JSON-object uit de tekst: eerst uit een ```json-blok, anders het eerste gebalanceerde {...} dat geldige JSON is.
    /// Null als er geen geldig object in staat.
    /// </summary>
    internal static string? ExtractJsonObject(string text)
    {
        foreach (Match block in FencedBlock().Matches(text))
        {
            if (FirstValidObject(block.Groups["body"].Value) is { } fromBlock)
            {
                return fromBlock;
            }
        }

        return FirstValidObject(text);
    }

    private static string? FirstValidObject(string text)
    {
        for (var start = text.IndexOf('{'); start >= 0; start = text.IndexOf('{', start + 1))
        {
            var end = FindObjectEnd(text, start);
            if (end < 0)
            {
                continue;
            }

            var candidate = text[start..(end + 1)];
            if (IsJsonObject(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    /// <summary>De index van de '}' die bij de '{' op <paramref name="start"/> hoort (strings en escapes meegeteld), of -1.</summary>
    private static int FindObjectEnd(string text, int start)
    {
        var depth = 0;
        var inString = false;
        for (var i = start; i < text.Length; i++)
        {
            var c = text[i];
            if (inString)
            {
                if (c == '\\')
                {
                    i++;
                }
                else if (c == '"')
                {
                    inString = false;
                }

                continue;
            }

            switch (c)
            {
                case '"':
                    inString = true;
                    break;
                case '{':
                    depth++;
                    break;
                case '}':
                    if (--depth == 0)
                    {
                        return i;
                    }

                    break;
            }
        }

        return -1;
    }

    private static bool IsJsonObject(string candidate)
    {
        try
        {
            using var doc = JsonDocument.Parse(candidate);
            return doc.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Veldnamen zonder '_', '-' en hoofdletters: set_code, setCode en SetCode worden allemaal "setcode".</summary>
    private static Dictionary<string, JsonElement> Normalize(JsonElement obj)
    {
        var fields = new Dictionary<string, JsonElement>();
        foreach (var property in obj.EnumerateObject())
        {
            fields.TryAdd(NormalizeKey(property.Name), property.Value);
        }

        return fields;
    }

    private static string NormalizeKey(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var c in value.Normalize(NormalizationForm.FormD))
        {
            if (char.IsLetterOrDigit(c))
            {
                sb.Append(char.ToLowerInvariant(c));
            }
        }

        return sb.ToString();
    }

    /// <summary>Het laatste jaartal (1993..2099) uit "2003" of "1993-2003"; null als er geen in staat.</summary>
    internal static int? ParseYear(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        int? year = null;
        foreach (Match m in Regex.Matches(text, @"\b(19|20)\d{2}\b"))
        {
            if (int.TryParse(m.Value, out var y) && y is >= 1993 and <= 2099)
            {
                year = y;
            }
        }

        return year;
    }

    private static string? GetString(Dictionary<string, JsonElement> fields, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (!fields.TryGetValue(key, out var value))
            {
                continue;
            }

            var s = value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                JsonValueKind.Number => value.GetRawText(),
                _ => null,
            };
            if (!string.IsNullOrWhiteSpace(s) && !s.Trim().Equals("null", StringComparison.OrdinalIgnoreCase))
            {
                return s.Trim();
            }
        }

        return null;
    }

    private static bool GetBool(Dictionary<string, JsonElement> fields, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (!fields.TryGetValue(key, out var value))
            {
                continue;
            }

            return value.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.String => NormalizeKey(value.GetString() ?? "") is "true" or "yes" or "ja" or "1",
                JsonValueKind.Number => value.TryGetDouble(out var d) && d != 0,
                _ => false,
            };
        }

        return false;
    }

    private static double GetConfidence(Dictionary<string, JsonElement> fields, string key)
    {
        if (!fields.TryGetValue(key, out var value))
        {
            return 0;
        }

        double confidence;
        if (value.ValueKind == JsonValueKind.Number)
        {
            confidence = value.GetDouble();
        }
        else if (value.ValueKind == JsonValueKind.String
                 && double.TryParse(value.GetString()?.Trim().TrimEnd('%').Trim().Replace(',', '.'),
                     NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
        {
            confidence = parsed;
            if (value.GetString()!.Contains('%'))
            {
                confidence /= 100;
            }
        }
        else
        {
            return 0;
        }

        // 85 (procent) → 0.85
        if (confidence > 1 && confidence <= 100)
        {
            confidence /= 100;
        }

        return double.IsFinite(confidence) ? Math.Clamp(confidence, 0, 1) : 0;
    }

    private static List<RecognitionAlternative> ParseAlternatives(Dictionary<string, JsonElement> fields)
    {
        if (!fields.TryGetValue("alternatives", out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var result = new List<RecognitionAlternative>();
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var alt = Normalize(item);
            var name = GetString(alt, "name");
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            result.Add(new RecognitionAlternative
            {
                Name = name,
                SetCode = GetString(alt, "setcode", "set"),
                SetName = GetString(alt, "setname"),
                CollectorNumber = GetString(alt, "collectornumber", "number"),
                Confidence = GetConfidence(alt, "confidence"),
            });
        }

        return result;
    }

    internal static Game ParseGame(string? value, string text) =>
        NormalizeKey(value ?? "") switch
        {
            "magic" or "magicthegathering" or "mtg" => Game.Magic,
            "pokemon" or "pokemontcg" or "pkmn" => Game.Pokemon,
            _ => throw new ClaudeResponseException($"Onbekend spel in het antwoord van Claude: '{value}'.", text),
        };

    internal static Condition ParseCondition(string? value, string text) =>
        NormalizeKey(value ?? "") switch
        {
            "mt" or "m" or "mint" => Condition.MT,
            "nm" or "nearmint" => Condition.NM,
            "ex" or "excellent" => Condition.EX,
            "gd" or "good" => Condition.GD,
            "lp" or "lightplayed" or "lightlyplayed" => Condition.LP,
            "pl" or "played" => Condition.PL,
            "po" or "poor" => Condition.PO,
            _ => throw new ClaudeResponseException($"Onbekende conditie in het antwoord van Claude: '{value}'.", text),
        };

    /// <summary>Taal: de enum-naam, een ISO-code of de Nederlandse naam. Ontbreekt hij, dan Engels.</summary>
    internal static Language ParseLanguage(string? value, string text)
    {
        var key = NormalizeKey(value ?? "");
        switch (key)
        {
            case "":
                return Language.English;
            case "en" or "eng" or "engels":
                return Language.English;
            case "nl" or "nld" or "dut" or "nederlands":
                return Language.Dutch;
            case "fr" or "frans":
                return Language.French;
            case "de" or "duits":
                return Language.German;
            case "es" or "spaans":
                return Language.Spanish;
            case "it" or "italiaans":
                return Language.Italian;
            case "ja" or "jp" or "japans":
                return Language.Japanese;
            case "pt" or "portugees":
                return Language.Portuguese;
            case "ru" or "russisch":
                return Language.Russian;
            case "ko" or "koreaans":
                return Language.Korean;
        }

        foreach (var language in Enum.GetValues<Language>())
        {
            if (NormalizeKey(language.ToString()) == key)
            {
                return language;
            }
        }

        throw new ClaudeResponseException($"Onbekende taal in het antwoord van Claude: '{value}'.", text);
    }

    [GeneratedRegex(@"```[a-zA-Z]*[ \t]*\r?\n(?<body>.*?)```", RegexOptions.Singleline)]
    private static partial Regex FencedBlock();
}
