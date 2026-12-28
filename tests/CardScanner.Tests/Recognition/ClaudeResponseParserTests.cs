using System.Text.Json;
using CardScanner.Core;
using CardScanner.Server.Recognition;

namespace CardScanner.Tests.Recognition;

public sealed class ClaudeResponseParserTests
{
    internal const string OnixJson =
        """
        {
          "game": "Pokemon",
          "name": "Onix",
          "printed_name": "Onix",
          "set_code": "neo1",
          "set_name": "Neo Genesis",
          "collector_number": "69/111",
          "language": "English",
          "is_foil": false,
          "is_first_edition": true,
          "is_reverse_holo": false,
          "condition": "EX",
          "condition_reasoning": "Lichte witte slijtage op de randen, hoeken scherp.",
          "confidence": 0.93,
          "alternatives": [
            { "name": "Onix", "set": "Neo Genesis", "number": "69/111", "confidence": 0.05 }
          ]
        }
        """;

    [Fact]
    public void Parses_plain_json_object()
    {
        var result = ClaudeResponseParser.Parse(OnixJson);

        Assert.Equal(Game.Pokemon, result.Game);
        Assert.Equal("Onix", result.Name);
        Assert.Equal("neo1", result.SetCode);
        Assert.Equal("Neo Genesis", result.SetName);
        Assert.Equal("69/111", result.CollectorNumber);
        Assert.Equal(Language.English, result.Language);
        Assert.False(result.IsFoil);
        Assert.True(result.IsFirstEdition);
        Assert.False(result.IsReverseHolo);
        Assert.Equal(Condition.EX, result.Condition);
        Assert.Equal("Lichte witte slijtage op de randen, hoeken scherp.", result.ConditionReasoning);
        Assert.Equal(0.93, result.Confidence, 3);
        var alt = Assert.Single(result.Alternatives);
        Assert.Equal("Onix", alt.Name);
        Assert.Equal("Neo Genesis", alt.SetCode);
        Assert.Equal("69/111", alt.CollectorNumber);
        Assert.Equal(0.05, alt.Confidence, 3);
    }

    [Fact]
    public void Parses_the_condition_confidence_and_defaults_to_zero_when_missing()
    {
        var withConditionConfidence = OnixJson.Replace("\"confidence\": 0.93,", "\"confidence\": 0.93,\n  \"condition_confidence\": \"70%\",");

        Assert.Equal(0.7, ClaudeResponseParser.Parse(withConditionConfidence).ConditionConfidence, 3);
        Assert.Equal(0, ClaudeResponseParser.Parse(OnixJson).ConditionConfidence);
    }

    [Fact]
    public void Parses_the_artist()
    {
        var withArtist = OnixJson.Replace("\"confidence\": 0.93,", "\"confidence\": 0.93,\n  \"artist\": \"Rob Alexander\",");

        Assert.Equal("Rob Alexander", ClaudeResponseParser.Parse(withArtist).Artist);
        Assert.Null(ClaudeResponseParser.Parse(OnixJson).Artist);
    }
    [Fact]
    public void Keeps_the_raw_json_object_for_the_scan()
    {
        var text = "Here you go:\n" + OnixJson + "\nGood luck!";

        var result = ClaudeResponseParser.Parse(text);

        Assert.Equal(OnixJson.Trim(), result.RawJson);
        using var _ = JsonDocument.Parse(result.RawJson!);
    }

    [Fact]
    public void Parses_json_in_fenced_block_with_text_around_it()
    {
        var text = $"I looked at both photos. The {{1st Edition}} stamp is visible.\n\n```json\n{OnixJson}\n```\n\nLet me know if you need more.";

        var result = ClaudeResponseParser.Parse(text);

        Assert.Equal("Onix", result.Name);
        Assert.True(result.IsFirstEdition);
    }

    [Fact]
    public void Parses_fenced_block_without_language_tag()
    {
        var result = ClaudeResponseParser.Parse("```\n{\"game\":\"Magic\",\"name\":\"Lightning Bolt\",\"condition\":\"NM\"}\n```");

        Assert.Equal(Game.Magic, result.Game);
        Assert.Equal("Lightning Bolt", result.Name);
    }

    [Fact]
    public void Ignores_braces_in_text_before_the_object_and_inside_strings()
    {
        var text = "Note {not json}: " + """{"game":"Magic","name":"Who } Knows {","condition":"NM","condition_reasoning":"Rand \"wit\" {licht}"}""";

        var result = ClaudeResponseParser.Parse(text);

        Assert.Equal("Who } Knows {", result.Name);
        Assert.Equal("Rand \"wit\" {licht}", result.ConditionReasoning);
    }

    [Theory]
    [InlineData("MT", Condition.MT)]
    [InlineData("Mint", Condition.MT)]
    [InlineData("Near Mint", Condition.NM)]
    [InlineData("near_mint", Condition.NM)]
    [InlineData("nm", Condition.NM)]
    [InlineData("Excellent", Condition.EX)]
    [InlineData("Good", Condition.GD)]
    [InlineData("Light Played", Condition.LP)]
    [InlineData("Lightly Played", Condition.LP)]
    [InlineData("Played", Condition.PL)]
    [InlineData("Poor", Condition.PO)]
    public void Normalizes_condition_variants(string value, Condition expected)
    {
        var result = ClaudeResponseParser.Parse($$"""{"game":"Magic","name":"X","condition":"{{value}}"}""");

        Assert.Equal(expected, result.Condition);
    }

    [Theory]
    [InlineData("Pokémon", Game.Pokemon)]
    [InlineData("pokemon", Game.Pokemon)]
    [InlineData("Magic: The Gathering", Game.Magic)]
    [InlineData("MTG", Game.Magic)]
    public void Normalizes_game_variants(string value, Game expected)
    {
        var result = ClaudeResponseParser.Parse($$"""{"game":"{{value}}","name":"X","condition":"NM"}""");

        Assert.Equal(expected, result.Game);
    }

    [Theory]
    [InlineData("Dutch", Language.Dutch)]
    [InlineData("Nederlands", Language.Dutch)]
    [InlineData("nl", Language.Dutch)]
    [InlineData("English", Language.English)]
    [InlineData("en", Language.English)]
    [InlineData("German", Language.German)]
    public void Normalizes_language_variants(string value, Language expected)
    {
        var result = ClaudeResponseParser.Parse($$"""{"game":"Magic","name":"X","condition":"NM","language":"{{value}}"}""");

        Assert.Equal(expected, result.Language);
    }

    [Fact]
    public void Missing_language_defaults_to_english_and_missing_flags_to_false()
    {
        var result = ClaudeResponseParser.Parse("""{"game":"Magic","name":"X","condition":"NM","language":null}""");

        Assert.Equal(Language.English, result.Language);
        Assert.False(result.IsFoil);
        Assert.Empty(result.Alternatives);
        Assert.Null(result.SetCode);
    }

    [Fact]
    public void Parses_pokemon_response_with_first_edition_true()
    {
        var result = ClaudeResponseParser.Parse(
            """{"game":"Pokémon","name":"Onix","set_name":"Neo Genesis","collector_number":"69/111","first_edition":true,"condition":"Near Mint"}""");

        Assert.Equal(Game.Pokemon, result.Game);
        Assert.True(result.IsFirstEdition);
        Assert.False(result.IsReverseHolo);
        Assert.Equal(Condition.NM, result.Condition);
        Assert.Equal("69/111", result.CollectorNumber);
    }

    [Fact]
    public void Missing_optional_set_fields_and_confidence_are_null_or_zero()
    {
        var result = ClaudeResponseParser.Parse("""{"game":"Magic","name":"Lightning Bolt","condition":"NM"}""");

        Assert.Null(result.SetCode);
        Assert.Null(result.SetName);
        Assert.Null(result.CollectorNumber);
        Assert.Null(result.ConditionReasoning);
        Assert.Equal(0, result.Confidence);
    }

    [Fact]
    public void Accepts_camelCase_keys_and_string_values()
    {
        var result = ClaudeResponseParser.Parse(
            """{"game":"Pokemon","name":"Totodile","setCode":"neo1","collectorNumber":81,"isFirstEdition":"yes","confidence":"85%"}""".Replace("}", ",\"condition\":\"NM\"}"));

        Assert.Equal("neo1", result.SetCode);
        Assert.Equal("81", result.CollectorNumber);
        Assert.True(result.IsFirstEdition);
        Assert.Equal(0.85, result.Confidence, 3);
    }

    [Theory]
    [InlineData("0.7", 0.7)]
    [InlineData("70", 0.7)]
    [InlineData("-3", 0)]
    [InlineData("500", 1)]
    public void Confidence_is_normalized_to_zero_one(string raw, double expected)
    {
        var result = ClaudeResponseParser.Parse($$"""{"game":"Magic","name":"X","condition":"NM","confidence":{{raw}}}""");

        Assert.Equal(expected, result.Confidence, 3);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    [InlineData("I could not identify the card, sorry.")]
    [InlineData("{\"game\": \"Magic\", \"name\": ")]
    [InlineData("```json\n{ not valid }\n```")]
    public void Throws_clear_exception_for_invalid_json(string? text)
    {
        var ex = Assert.Throws<ClaudeResponseException>(() => ClaudeResponseParser.Parse(text));

        Assert.Contains("Claude", ex.Message);
        Assert.Equal(text, ex.RawText);
    }

    [Theory]
    [InlineData("""{"game":"Magic","condition":"NM"}""", "name")]
    [InlineData("""{"game":"Yu-Gi-Oh","name":"X","condition":"NM"}""", "spel")]
    [InlineData("""{"game":"Magic","name":"X","condition":"Brand new"}""", "conditie")]
    [InlineData("""{"game":"Magic","name":"X"}""", "conditie")]
    [InlineData("""{"game":"Magic","name":"X","condition":"NM","language":"Klingon"}""", "taal")]
    public void Throws_for_missing_or_unknown_required_values(string json, string expectedInMessage)
    {
        var ex = Assert.Throws<ClaudeResponseException>(() => ClaudeResponseParser.Parse(json));

        Assert.Contains(expectedInMessage, ex.Message);
    }

    [Fact]
    public void Schema_is_strict_and_lists_every_property_as_required()
    {
        var schema = RecognitionPrompt.CreateSchema();

        Assert.False(schema["additionalProperties"]!.GetValue<bool>());
        var properties = schema["properties"]!.AsObject().Select(p => p.Key).ToHashSet();
        var required = schema["required"]!.AsArray().Select(n => n!.GetValue<string>()).ToHashSet();
        Assert.Equal(properties, required);
        Assert.Contains("is_first_edition", properties);
        Assert.Equal(["MT", "NM", "EX", "GD", "LP", "PL", "PO"], schema["properties"]!["condition"]!["enum"]!.AsArray().Select(n => n!.GetValue<string>()));
    }

    [Fact]
    public void Cli_prompt_names_the_files_and_contains_the_schema()
    {
        var prompt = RecognitionPrompt.BuildCliPrompt("front.jpg", "back.png");

        Assert.Contains("\"front.jpg\"", prompt);
        Assert.Contains("\"back.png\"", prompt);
        Assert.Contains("\"is_reverse_holo\"", prompt);
        Assert.Contains("NM is the upper limit", prompt);
        Assert.Contains("no photo of the back", RecognitionPrompt.BuildCliPrompt("front.jpg", null));
    }

    [Theory]
    [InlineData("2003", 2003)]
    [InlineData("1993-2003", 2003)]
    [InlineData("™ & © 1993-2002 Wizards", 2002)]
    [InlineData("onleesbaar", null)]
    [InlineData(null, null)]
    public void Copyright_year_is_the_last_year(string? text, int? expected) =>
        Assert.Equal(expected, ClaudeResponseParser.ParseYear(text));
}
