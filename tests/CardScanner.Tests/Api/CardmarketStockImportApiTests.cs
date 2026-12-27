using System.Net.Http.Json;
using System.Text.Json;
using CardScanner.Core;
using CardScanner.Server.Sales;

namespace CardScanner.Tests.Api;

public sealed class CardmarketStockImportApiTests : IDisposable
{
    private readonly CardScannerApiFactory _factory = new();
    private readonly HttpClient _client;

    public CardmarketStockImportApiTests() => _client = _factory.CreateClient();

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Imports_cardmarket_offers_as_posted_items_once_and_skips_what_it_cannot_map()
    {
        await _factory.LoadCatalogAsync();
        var request = new
        {
            game = "Magic",
            articles = new object[]
            {
                new { idArticle = "1001", idProduct = 21192, name = "Lightning Bolt", expansion = "Magic 2010", language = "German", condition = "EX", isFoil = true, quantity = 2, price = 0.5m },
                new { idArticle = "1002", idProduct = 999999, name = "Onbekend", expansion = "Iets", language = "S-Chinese", condition = "NM", quantity = 1, price = 0.1m },
                new { idArticle = "1003", idProduct = 21192, name = "Lightning Bolt", expansion = "Magic 2010", language = "English", condition = "NM", isSigned = true, quantity = 1, price = 3m },
                new { idArticle = "1004", idProduct = 21192, name = "Lightning Bolt", expansion = "Magic 2010", language = "Klingon", condition = "NM", quantity = 1, price = 1m },
            },
        };

        var first = await Post(request);
        Assert.Equal((2, 3, 1.1m, 0, 2), (first.Imported, first.Cards, first.Value, first.AlreadyKnown, first.Skipped.Count));

        var again = await Post(request);
        Assert.Equal((0, 2), (again.Imported, again.AlreadyKnown));

        using var doc = JsonDocument.Parse(await _client.GetStringAsync("/api/queue?status=Posted"));
        var items = doc.RootElement.GetProperty("items").EnumerateArray().ToList();
        var bolt = items.Single(i => i.GetProperty("idProduct").GetInt32() == 21192);
        Assert.Equal("m10", bolt.GetProperty("setCode").GetString());
        Assert.Equal("146", bolt.GetProperty("collectorNumber").GetString());
        Assert.Equal("German", bolt.GetProperty("language").GetString());
        Assert.True(bolt.GetProperty("isFoil").GetBoolean());
        Assert.Equal(2, bolt.GetProperty("quantity").GetInt32());
        var unknown = items.Single(i => i.GetProperty("idProduct").GetInt32() == 999999);
        Assert.Equal(("Iets", "SimplifiedChinese"), (unknown.GetProperty("setName").GetString(), unknown.GetProperty("language").GetString()));
    }

    [Theory]
    [InlineData("T-Chinese", Language.TraditionalChinese)]
    [InlineData("english", Language.English)]
    [InlineData("3", null)]
    public void Parses_cardmarket_language_names(string text, Language? expected) =>
        Assert.Equal(expected, CardmarketStockImport.ParseLanguage(text));

    private async Task<CardmarketStockImportResult> Post(object request)
    {
        var response = await _client.PostAsJsonAsync("/api/inventory/import/cardmarket", request);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<CardmarketStockImportResult>(CardScannerJson.Options))!;
    }
}
