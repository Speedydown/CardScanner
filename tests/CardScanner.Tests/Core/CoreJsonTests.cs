using System.Text.Json;
using CardScanner.Core;

namespace CardScanner.Tests.Core;

public class CoreJsonTests
{
    [Fact]
    public void Enums_are_serialized_as_strings_even_with_default_options()
    {
        var json = JsonSerializer.Serialize(new QueueItemRequest
        {
            Game = Game.Pokemon,
            Language = Language.Dutch,
            Condition = Condition.EX,
        });

        Assert.Contains("\"Game\":\"Pokemon\"", json);
        Assert.Contains("\"Language\":\"Dutch\"", json);
        Assert.Contains("\"Condition\":\"EX\"", json);
    }

    [Fact]
    public void QueueItemDto_round_trips_with_shared_options()
    {
        var dto = new QueueItemDto
        {
            Id = 7,
            ScanId = Guid.NewGuid(),
            Game = Game.Pokemon,
            IdProduct = 273145,
            Name = "Charizard",
            SetCode = "BS",
            SetName = "Base Set",
            CollectorNumber = "4/102",
            Language = Language.Dutch,
            IsFoil = true,
            IsFirstEdition = true,
            IsReverseHolo = false,
            Condition = Condition.LP,
            Quantity = 2,
            Price = 123.45m,
            Comment = "hoekje",
            Status = QueueStatus.Failed,
            PostedAt = new DateTime(2026, 12, 26, 10, 0, 0, DateTimeKind.Utc),
            Error = "Cloudflare",
            TrendSnapshot = 150m,
            LowSnapshot = 99.99m,
            Avg30Snapshot = 140.5m,
            ImageUrl = "https://example.org/c.jpg",
            CreatedAt = new DateTime(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc),
        };

        var json = JsonSerializer.Serialize(dto, CardScannerJson.Options);
        Assert.Contains("\"status\":\"Failed\"", json);
        Assert.Contains("\"isFirstEdition\":true", json);

        var back = JsonSerializer.Deserialize<QueueItemDto>(json, CardScannerJson.Options)!;
        Assert.Equivalent(dto, back, strict: true);
    }

    [Fact]
    public void ScanResult_round_trips_with_nested_objects()
    {
        var scan = new ScanResult
        {
            ScanId = Guid.NewGuid(),
            Recognition = new RecognitionResult
            {
                Game = Game.Magic,
                Name = "Lightning Bolt",
                SetCode = "2X2",
                Language = Language.English,
                Condition = Condition.NM,
                ConditionReasoning = "Scherpe hoeken",
                Confidence = 0.93,
                Alternatives = [new RecognitionAlternative { Name = "Lightning Bolt", SetCode = "M10", Confidence = 0.4 }],
            },
            Candidates = [new CardCandidate { Game = Game.Magic, IdProduct = 1, Name = "Lightning Bolt", Confidence = 0.9 }],
            Prices = new PriceInfo { Trend = 1.5m, TrendFoil = 4m, Source = "cardmarket-priceguide" },
            SuggestedPrice = 1.5m,
            PhotoUrls = ["/api/photos/x/front"],
        };
        scan.SelectedCandidate = scan.Candidates[0];

        var json = JsonSerializer.Serialize(scan, CardScannerJson.Options);
        var back = JsonSerializer.Deserialize<ScanResult>(json, CardScannerJson.Options)!;

        Assert.Equivalent(scan, back, strict: true);
    }

    [Fact]
    public void Enum_strings_are_parsed_case_insensitively()
    {
        var dto = JsonSerializer.Deserialize<QueueItemRequest>(
            """{"game":"pokemon","language":"simplifiedChinese","condition":"po"}""", CardScannerJson.Options)!;

        Assert.Equal(Game.Pokemon, dto.Game);
        Assert.Equal(Language.SimplifiedChinese, dto.Language);
        Assert.Equal(Condition.PO, dto.Condition);
    }

    [Theory]
    [InlineData("""{"condition":100}""")]
    [InlineData("""{"game":1}""")]
    [InlineData("""{"language":"Klingon"}""")]
    public void Numeric_or_unknown_enum_values_are_rejected(string json)
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<QueueItemRequest>(json, CardScannerJson.Options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<QueueItemRequest>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }

    [Fact]
    public void Enums_contain_the_agreed_values()
    {
        Assert.Equal(["Magic", "Pokemon"], Enum.GetNames<Game>());
        Assert.Equal(["MT", "NM", "EX", "GD", "LP", "PL", "PO"], Enum.GetNames<Condition>());
        Assert.Equal(["Queued", "Posting", "Posted", "Failed", "Sold"], Enum.GetNames<QueueStatus>());
        Assert.Equal(12, Enum.GetValues<Language>().Length);
        Assert.Equal(1, (int)Language.English);
        Assert.Equal(12, (int)Language.Dutch);
    }
}
