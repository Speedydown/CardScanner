using System.Net;
using CardScanner.App.Services;
using CardScanner.Core;

namespace CardScanner.Tests.App;

/// <summary>De HttpClient-code van de app tegen de echte server (in-process).</summary>
public sealed class AppApiClientTests : IDisposable
{
    private readonly AppHarness _app = new();

    public void Dispose() => _app.Dispose();

    private static QueueItemRequest Bolt(int quantity = 1, decimal price = 1.14m) => new()
    {
        Game = Game.Magic,
        IdProduct = 21192,
        Name = "Lightning Bolt",
        SetCode = "M10",
        SetName = "Magic 2010",
        CollectorNumber = "146",
        Condition = Condition.EX,
        Quantity = quantity,
        Price = price,
    };

    [Fact]
    public async Task Scan_uploads_photos_as_multipart_and_returns_the_recognized_card()
    {
        await _app.Factory.LoadCatalogAsync();

        var result = await _app.Api.ScanAsync(FakePhotos.Jpeg, FakePhotos.Jpeg, Game.Magic);

        Assert.Equal("Lightning Bolt", result.Recognition!.Name);
        Assert.Equal(21192, result.SelectedCandidate!.IdProduct);
        Assert.Equal(1.14m, result.SuggestedPrice);
        Assert.Equal(2, result.PhotoUrls.Count); // voor- en achterkant kwamen aan
    }

    [Fact]
    public async Task Failed_recognition_becomes_a_dutch_error()
    {
        await _app.Factory.LoadCatalogAsync();
        _app.Factory.Recognizer.Fail = true;

        var ex = await Assert.ThrowsAsync<ApiException>(() => _app.Api.ScanAsync(FakePhotos.Jpeg, null, null));

        Assert.Equal(HttpStatusCode.BadGateway, ex.StatusCode);
        Assert.False(ex.IsConnectionProblem);
        Assert.StartsWith("Herkenning mislukt: De kaart kon niet worden herkend", ex.Message);
    }

    [Fact]
    public async Task Queue_roundtrip_add_merge_list_update_delete()
    {
        var first = await _app.Api.AddToQueueAsync(Bolt());
        Assert.False(first.Merged);

        var second = await _app.Api.AddToQueueAsync(Bolt(price: 9.99m));
        Assert.True(second.Merged);
        Assert.Equal(2, second.Item.Quantity);

        var list = await _app.Api.GetQueueAsync(QueueStatus.Queued);
        Assert.Equal(2, list.TotalQuantity);
        Assert.Equal(2.28m, list.TotalValue);
        Assert.Empty((await _app.Api.GetQueueAsync(QueueStatus.Posted)).Items);

        var updated = await _app.Api.UpdateQueueItemAsync(first.Item.Id, Bolt(quantity: 3, price: 1.50m));
        Assert.Equal(3, updated.Quantity);
        Assert.Equal(1.50m, updated.Price);

        await _app.Api.DeleteQueueItemAsync(first.Item.Id);
        Assert.Empty((await _app.Api.GetQueueAsync(null)).Items);

        var missing = await Assert.ThrowsAsync<ApiException>(() => _app.Api.DeleteQueueItemAsync(first.Item.Id));
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Contains("bestaat niet", missing.Message);
    }

    [Fact]
    public async Task Validation_errors_are_shown_from_problem_details()
    {
        var ex = await Assert.ThrowsAsync<ApiException>(() =>
            _app.Api.AddToQueueAsync(new QueueItemRequest { Name = "x", Quantity = 1, Price = 1 }));

        Assert.Equal(HttpStatusCode.BadRequest, ex.StatusCode);
        Assert.StartsWith("In wachtrij zetten mislukt: ", ex.Message);
        Assert.Contains("idProduct moet een Cardmarket-product zijn", ex.Message);
    }

    [Fact]
    public async Task Suggest_and_search_use_the_query_parameters()
    {
        await _app.Factory.LoadCatalogAsync();

        var gd = await _app.Api.SuggestPriceAsync(new PriceQuery(21192, Game.Magic, Condition.GD, Language.English, false, false, false));
        Assert.Equal(0.94m, gd.SuggestedPrice); // 1,34 × 0,7
        var foilEx = await _app.Api.SuggestPriceAsync(new PriceQuery(21192, Game.Magic, Condition.EX, Language.Dutch, true, false, false));
        Assert.Equal(4.87m, foilEx.SuggestedPrice);

        var results = await _app.Api.SearchAsync(" bolt ", Game.Magic);
        Assert.Equal("Lightning Bolt", Assert.Single(results).Card.Name);
    }

    [Fact]
    public async Task Catalog_not_ready_gives_the_server_message()
    {
        var ex = await Assert.ThrowsAsync<ApiException>(() =>
            _app.Api.SuggestPriceAsync(new PriceQuery(21192, Game.Magic, Condition.NM, Language.English, false, false, false)));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, ex.StatusCode);
        Assert.Contains("catalogus wordt nog geladen", ex.Message);
    }

    [Fact]
    public async Task Health_is_read_and_described_in_dutch()
    {
        var health = await _app.Api.CheckHealthAsync();

        Assert.True(health.IsHealthy);
        Assert.True(health.Database!.Reachable);
        Assert.Contains("Verbonden met de server.", health.Describe());
        Assert.Contains("Database: bereikbaar", health.Describe());
    }

    [Fact]
    public async Task Requests_from_outside_the_lan_get_a_clear_message()
    {
        _app.Factory.RemoteIp = IPAddress.Parse("8.8.8.8");

        var ex = await Assert.ThrowsAsync<ApiException>(() => _app.Api.GetQueueAsync(null));

        Assert.Equal(HttpStatusCode.Forbidden, ex.StatusCode);
        Assert.Contains("lokale netwerk", ex.Message);
    }

    [Fact]
    public async Task Unreachable_server_gives_a_dutch_connection_error()
    {
        // Poort 1 op loopback: verbinding wordt meteen geweigerd.
        using var http = CardScannerApiClient.CreateHttpClient();
        var api = new CardScannerApiClient(http, new TestSettings("http://127.0.0.1:1"));

        var ex = await Assert.ThrowsAsync<ApiException>(() => api.CheckHealthAsync());

        Assert.True(ex.IsConnectionProblem);
        Assert.Contains("niet bereikbaar op http://127.0.0.1:1", ex.Message);
        Assert.Contains("LAN-IP", ex.Message);
    }

    [Fact]
    public async Task Invalid_server_url_is_reported_before_sending()
    {
        var api = new CardScannerApiClient(new HttpClient(), new TestSettings("ftp://server"));

        var ex = await Assert.ThrowsAsync<ApiException>(() => api.GetQueueAsync(null));

        Assert.Contains("geen geldige server-URL", ex.Message);
    }

    [Fact]
    public void Http_client_has_a_timeout_of_180_seconds_and_photo_urls_use_the_settings()
    {
        using var http = CardScannerApiClient.CreateHttpClient();
        Assert.Equal(TimeSpan.FromSeconds(180), http.Timeout);

        var id = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var api = new CardScannerApiClient(http, new TestSettings("http://192.168.1.10:5090/"));
        Assert.Equal($"http://192.168.1.10:5090/api/photos/{id}/front", api.PhotoUrl(id));
    }
}
