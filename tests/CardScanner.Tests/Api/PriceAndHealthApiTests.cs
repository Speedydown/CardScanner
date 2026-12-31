using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CardScanner.Core;

namespace CardScanner.Tests.Api;

public sealed class PriceAndHealthApiTests : IDisposable
{
    private readonly CardScannerApiFactory _factory = new();
    private readonly HttpClient _client;

    public PriceAndHealthApiTests() => _client = _factory.CreateClient();

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Suggest_recalculates_for_condition_and_foil()
    {
        await _factory.LoadCatalogAsync();

        var nm = await _client.GetFromJsonAsync<PriceSuggestion>("/api/prices/suggest?idProduct=21192&game=Magic", CardScannerJson.Options);
        Assert.Equal(1.34m, nm!.SuggestedPrice);
        Assert.Equal(1.34m, nm.Prices!.Trend);

        var foilEx = await _client.GetFromJsonAsync<PriceSuggestion>(
            "/api/prices/suggest?idProduct=21192&game=Magic&condition=EX&language=English&foil=true", CardScannerJson.Options);
        Assert.Equal(4.87m, foilEx!.SuggestedPrice); // 5,73 × 0,85
    }

    [Fact]
    public async Task Suggest_validates_input_and_reports_unknown_products()
    {
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await _client.GetAsync("/api/prices/suggest?idProduct=21192")).StatusCode);

        await _factory.LoadCatalogAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.GetAsync("/api/prices/suggest")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.GetAsync("/api/prices/suggest?idProduct=21192&condition=XX")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.GetAsync("/api/prices/suggest?idProduct=21192&language=3")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync("/api/prices/suggest?idProduct=21192&game=Pokemon")).StatusCode);
    }

    [Fact]
    public async Task Search_returns_printings_with_prices()
    {
        await _factory.LoadCatalogAsync();

        var results = await _client.GetFromJsonAsync<List<CardSearchResult>>("/api/cards/search?q=bolt&game=Magic", CardScannerJson.Options);

        var bolt = Assert.Single(results!);
        Assert.Equal(21192, bolt.Card.IdProduct);
        Assert.Equal(1.34m, bolt.Prices!.Trend);
    }

    [Fact]
    public async Task Health_reports_database_catalog_and_claude_mode_without_secrets()
    {
        await _factory.LoadCatalogAsync();

        var response = await _client.GetAsync("/health");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(body);
        Assert.Equal("ok", json.RootElement.GetProperty("status").GetString());
        Assert.True(json.RootElement.GetProperty("database").GetProperty("reachable").GetBoolean());
        Assert.True(json.RootElement.GetProperty("catalog").GetProperty("ready").GetBoolean());
        Assert.True(json.RootElement.GetProperty("catalog").GetProperty("ageHours").GetDouble() < 1);
        Assert.Equal("Cli", json.RootElement.GetProperty("claude").GetProperty("mode").GetString());
        Assert.DoesNotContain("Password", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("token", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Health_catalog_age_ignores_other_files_in_the_cache_dir()
    {
        await _factory.LoadCatalogAsync();
        // EbayClient bewaart zijn refresh token in dezelfde map; een oud token mag de catalogus niet oud laten lijken.
        var token = Path.Combine(_factory.CachePath, "ebay-token.json");
        File.WriteAllText(token, "{}");
        File.SetLastWriteTimeUtc(token, DateTime.UtcNow.AddDays(-30));

        using var json = JsonDocument.Parse(await _client.GetStringAsync("/health"));

        var catalog = json.RootElement.GetProperty("catalog");
        Assert.True(catalog.GetProperty("ageHours").GetDouble() < 1);
        Assert.Equal("ok", json.RootElement.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Requests_from_outside_the_lan_get_403()
    {
        _factory.RemoteIp = IPAddress.Parse("8.8.8.8");

        var response = await _client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync("/api/queue")).StatusCode);

        _factory.RemoteIp = IPAddress.IPv6Loopback;
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/api/queue")).StatusCode);
    }

    [Fact]
    public async Task Orders_page_and_api_are_served()
    {
        var page = await _client.GetAsync("/orders");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal("text/html", page.Content.Headers.ContentType!.MediaType);
        Assert.Contains("Labels printen", await page.Content.ReadAsStringAsync());

        using var orders = JsonDocument.Parse(await _client.GetStringAsync("/api/orders"));
        Assert.Equal(0, orders.RootElement.GetProperty("orders").GetArrayLength());
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.GetAsync("/api/orders?status=Nope")).StatusCode);
    }
}