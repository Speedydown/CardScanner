using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CardScanner.Core;

namespace CardScanner.Tests.Api;

public sealed class ManualListingApiTests : IDisposable
{
    private readonly CardScannerApiFactory _factory = new();
    private readonly HttpClient _client;

    public ManualListingApiTests() => _client = _factory.CreateClient();

    public void Dispose() => _factory.Dispose();

    private async Task<int> AddItem(string name, decimal price, int idProduct)
    {
        var response = await _client.PostAsJsonAsync("/api/queue", new QueueItemRequest
        {
            Game = Game.Pokemon,
            IdProduct = idProduct,
            Name = name,
            SetName = "Neo Genesis",
            Condition = Condition.EX,
            Price = price,
        }, CardScannerJson.Options);
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("item").GetProperty("id").GetInt32();
    }

    [Fact]
    public async Task Candidates_are_the_priciest_unlisted_cards_and_a_sale_marks_the_listing_unavailable()
    {
        var cheap = await AddItem("Onix", 2m, 1);
        var mew = await AddItem("Mew", 58m, 2);
        var steelix = await AddItem("Steelix", 21m, 3);

        var candidates = await Ids("/api/listings/candidates?channel=Marktplaats&minPrice=15");
        Assert.Equal([mew, steelix], candidates);
        Assert.DoesNotContain(cheap, candidates);

        var post = await _client.PostAsJsonAsync("/api/listings", new { channel = "Marktplaats", itemId = mew, externalId = "m2000000001", price = 60m });
        post.EnsureSuccessStatusCode();
        Assert.Equal([steelix], await Ids("/api/listings/candidates?channel=Marktplaats&minPrice=15"));

        // Elders verkocht: de advertentie staat er nog, maar is niet meer beschikbaar.
        (await _client.PostAsJsonAsync("/api/queue/" + mew + "/sold", new { quantity = 1, channel = "CardTrader" })).EnsureSuccessStatusCode();
        using (var doc = JsonDocument.Parse(await _client.GetStringAsync("/api/listings?channel=Marktplaats")))
        {
            var listing = doc.RootElement.EnumerateArray().Single();
            Assert.Equal("m2000000001", listing.GetProperty("externalId").GetString());
            Assert.False(listing.GetProperty("available").GetBoolean());
            Assert.Equal("Sold", listing.GetProperty("item").GetProperty("status").GetString());
        }

        Assert.Equal(HttpStatusCode.NoContent, (await _client.DeleteAsync($"/api/listings/Marktplaats/{mew}")).StatusCode);
        Assert.Equal("[]", await _client.GetStringAsync("/api/listings?channel=Marktplaats"));
    }

    [Theory]
    [InlineData("CardTrader")]
    [InlineData("ebay")]
    [InlineData("")]
    public async Task Managed_or_missing_channels_are_refused(string channel)
    {
        var item = await AddItem("Mew", 58m, 2);
        var response = await _client.PostAsJsonAsync("/api/listings", new { channel, itemId = item, externalId = "x", price = 1m });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private async Task<List<int>> Ids(string url)
    {
        using var doc = JsonDocument.Parse(await _client.GetStringAsync(url));
        return doc.RootElement.EnumerateArray().Select(e => e.GetProperty("id").GetInt32()).ToList();
    }
}
