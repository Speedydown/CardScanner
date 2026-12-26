using System.Net;
using System.Net.Http.Json;
using CardScanner.Core;

namespace CardScanner.Tests.Api;

public sealed class QueueApiTests : IDisposable
{
    private readonly CardScannerApiFactory _factory = new();
    private readonly HttpClient _client;

    public QueueApiTests() => _client = _factory.CreateClient();

    public void Dispose() => _factory.Dispose();

    private static QueueItemRequest Bolt(int quantity = 1, decimal price = 1.14m, string? comment = null) => new()
    {
        Game = Game.Magic,
        IdProduct = 21192,
        Name = "Lightning Bolt",
        SetCode = "M10",
        SetName = "Magic 2010",
        CollectorNumber = "146",
        Condition = Condition.EX,
        Language = Language.English,
        Quantity = quantity,
        Price = price,
        Comment = comment,
        TrendSnapshot = 1.34m,
    };

    private async Task<T> Read<T>(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<T>(CardScannerJson.Options))!;

    [Fact]
    public async Task Roundtrip_post_merge_put_posted_failed()
    {
        // POST: nieuw item
        var created = await _client.PostAsJsonAsync("/api/queue", Bolt(comment: "eerste"), CardScannerJson.Options);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var first = await Read<QueueAddResult>(created);
        Assert.False(first.Merged);
        Assert.Equal(QueueStatus.Queued, first.Item.Status);
        Assert.Equal(1, first.Item.Quantity);
        Assert.Equal($"/api/queue/{first.Item.Id}", created.Headers.Location!.OriginalString);

        // Dubbele POST: samengevoegd, aantal 2, prijs van het bestaande item, opmerking aangevuld
        var duplicate = await _client.PostAsJsonAsync("/api/queue", Bolt(price: 9.99m, comment: "tweede"), CardScannerJson.Options);
        Assert.Equal(HttpStatusCode.OK, duplicate.StatusCode);
        var merged = await Read<QueueAddResult>(duplicate);
        Assert.True(merged.Merged);
        Assert.Equal(first.Item.Id, merged.Item.Id);
        Assert.Equal(2, merged.Item.Quantity);
        Assert.Equal(1.14m, merged.Item.Price);
        Assert.Equal("eerste | tweede", merged.Item.Comment);

        var list = await _client.GetFromJsonAsync<QueueListResult>("/api/queue", CardScannerJson.Options);
        Assert.Single(list!.Items);
        Assert.Equal(2, list.TotalQuantity);
        Assert.Equal(2.28m, list.TotalValue);

        // PUT
        var update = Bolt(quantity: 3, price: 1.50m, comment: "aangepast");
        update.Language = Language.Dutch;
        var put = await _client.PutAsJsonAsync($"/api/queue/{first.Item.Id}", update, CardScannerJson.Options);
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        var updated = await Read<QueueItemDto>(put);
        Assert.Equal(3, updated.Quantity);
        Assert.Equal(1.50m, updated.Price);
        Assert.Equal(Language.Dutch, updated.Language);
        Assert.Equal("aangepast", updated.Comment);

        // posted
        var posted = await Read<QueueItemDto>(await _client.PostAsync($"/api/queue/{first.Item.Id}/posted", null));
        Assert.Equal(QueueStatus.Posted, posted.Status);
        Assert.NotNull(posted.PostedAt);

        // Niet meer Queued: wijzigen en verwijderen geven 409; een nieuwe scan van dezelfde kaart wordt een nieuw item
        Assert.Equal(HttpStatusCode.Conflict, (await _client.PutAsJsonAsync($"/api/queue/{first.Item.Id}", update, CardScannerJson.Options)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await _client.DeleteAsync($"/api/queue/{first.Item.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await _client.PostAsJsonAsync($"/api/queue/{first.Item.Id}/failed", new QueueFailedRequest { Reason = "x" }, CardScannerJson.Options)).StatusCode);

        var again = await Read<QueueAddResult>(await _client.PostAsJsonAsync("/api/queue", Bolt(), CardScannerJson.Options));
        Assert.False(again.Merged);
        Assert.NotEqual(first.Item.Id, again.Item.Id);

        // failed
        var failedResponse = await _client.PostAsJsonAsync($"/api/queue/{again.Item.Id}/failed", new QueueFailedRequest { Reason = "Cloudflare-check" }, CardScannerJson.Options);
        Assert.Equal(HttpStatusCode.OK, failedResponse.StatusCode);
        var failed = await Read<QueueItemDto>(failedResponse);
        Assert.Equal(QueueStatus.Failed, failed.Status);
        Assert.Equal("Cloudflare-check", failed.Error);

        // Filters
        var queued = await _client.GetFromJsonAsync<QueueListResult>("/api/queue?status=Queued", CardScannerJson.Options);
        Assert.Empty(queued!.Items);
        var postedList = await _client.GetFromJsonAsync<QueueListResult>("/api/queue?status=posted&game=Magic", CardScannerJson.Options);
        Assert.Equal(first.Item.Id, Assert.Single(postedList!.Items).Id);
        Assert.Equal(4.50m, postedList.TotalValue);
        var pokemon = await _client.GetFromJsonAsync<QueueListResult>("/api/queue?game=Pokemon", CardScannerJson.Options);
        Assert.Empty(pokemon!.Items);
        Assert.Equal(2, (await _client.GetFromJsonAsync<QueueListResult>("/api/queue", CardScannerJson.Options))!.Items.Count);
    }

    [Fact]
    public async Task Different_condition_language_or_flags_are_not_merged()
    {
        var variants = new List<QueueItemRequest> { Bolt() };
        variants.Add(Bolt()); variants[^1].Condition = Condition.NM;
        variants.Add(Bolt()); variants[^1].Language = Language.Dutch;
        variants.Add(Bolt()); variants[^1].IsFoil = true;
        variants.Add(Bolt()); variants[^1].IsFirstEdition = true;
        variants.Add(Bolt()); variants[^1].IsReverseHolo = true;
        variants.Add(Bolt()); variants[^1].IdProduct = 99;
        variants.Add(Bolt()); variants[^1].Game = Game.Pokemon;

        foreach (var variant in variants)
        {
            var result = await Read<QueueAddResult>(await _client.PostAsJsonAsync("/api/queue", variant, CardScannerJson.Options));
            Assert.False(result.Merged);
        }

        var list = await _client.GetFromJsonAsync<QueueListResult>("/api/queue", CardScannerJson.Options);
        Assert.Equal(variants.Count, list!.Items.Count);
    }

    [Fact]
    public async Task Merge_adds_the_requested_quantity_and_keeps_a_repeated_comment_once()
    {
        await _client.PostAsJsonAsync("/api/queue", Bolt(quantity: 2, comment: "hoekje"), CardScannerJson.Options);
        var merged = await Read<QueueAddResult>(await _client.PostAsJsonAsync("/api/queue", Bolt(quantity: 3, comment: "hoekje"), CardScannerJson.Options));

        Assert.True(merged.Merged);
        Assert.Equal(5, merged.Item.Quantity);
        Assert.Equal("hoekje", merged.Item.Comment);
    }

    [Fact]
    public async Task Delete_removes_a_queued_item()
    {
        var item = await Read<QueueAddResult>(await _client.PostAsJsonAsync("/api/queue", Bolt(), CardScannerJson.Options));

        Assert.Equal(HttpStatusCode.NoContent, (await _client.DeleteAsync($"/api/queue/{item.Item.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.DeleteAsync($"/api/queue/{item.Item.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync($"/api/queue/{item.Item.Id}")).StatusCode);
    }

    [Fact]
    public async Task Unknown_ids_give_404_problem_details()
    {
        var response = await _client.PostAsync("/api/queue/12345/posted", null);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType!.MediaType);
    }

    [Fact]
    public async Task Failed_without_body_uses_a_default_reason()
    {
        var item = await Read<QueueAddResult>(await _client.PostAsJsonAsync("/api/queue", Bolt(), CardScannerJson.Options));

        var failed = await Read<QueueItemDto>(await _client.PostAsync($"/api/queue/{item.Item.Id}/failed", null));

        Assert.Equal(QueueStatus.Failed, failed.Status);
        Assert.Equal("Onbekende fout", failed.Error);
    }

    [Fact]
    public async Task Failed_item_can_be_requeued_but_queued_and_posted_cannot()
    {
        var item = await Read<QueueAddResult>(await _client.PostAsJsonAsync("/api/queue", Bolt(), CardScannerJson.Options));
        var id = item.Item.Id;

        Assert.Equal(HttpStatusCode.Conflict, (await _client.PostAsync($"/api/queue/{id}/requeue", null)).StatusCode);

        await _client.PostAsJsonAsync($"/api/queue/{id}/failed", new QueueFailedRequest { Reason = "time-out" }, CardScannerJson.Options);
        var requeued = await Read<QueueItemDto>(await _client.PostAsync($"/api/queue/{id}/requeue", null));
        Assert.Equal(QueueStatus.Queued, requeued.Status);
        Assert.Null(requeued.Error);
        Assert.Equal(HttpStatusCode.OK, (await _client.PutAsJsonAsync($"/api/queue/{id}", Bolt(quantity: 2), CardScannerJson.Options)).StatusCode);

        await _client.PostAsync($"/api/queue/{id}/posted", null);
        Assert.Equal(HttpStatusCode.Conflict, (await _client.PostAsync($"/api/queue/{id}/requeue", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.PostAsync("/api/queue/999/requeue", null)).StatusCode);
    }

    [Theory]
    [InlineData("""{"game":"Magic","idProduct":0,"name":"x","quantity":1,"price":1}""", "idProduct")]
    [InlineData("""{"game":"Magic","idProduct":1,"name":"","quantity":1,"price":1}""", "name")]
    [InlineData("""{"game":"Magic","idProduct":1,"name":"x","quantity":0,"price":1}""", "quantity")]
    [InlineData("""{"game":"Magic","idProduct":1,"name":"x","quantity":1,"price":-1}""", "price")]
    [InlineData("""{"game":"Magic","idProduct":1,"name":"x","quantity":1,"price":1,"scanId":"5b3b1f5e-6a43-4d36-9c0e-5a2a0d0c0f01"}""", "scanId")]
    public async Task Invalid_requests_give_validation_problems(string json, string field)
    {
        var response = await _client.PostAsync("/api/queue", new StringContent(json, System.Text.Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains($"\"{field}\"", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("""{"game":"Chess","idProduct":1,"name":"x","quantity":1,"price":1}""")]
    [InlineData("""{"game":"Magic","idProduct":1,"name":"x","quantity":1,"price":1,"condition":100}""")]
    public async Task Unknown_enum_values_are_rejected(string json)
    {
        var response = await _client.PostAsync("/api/queue", new StringContent(json, System.Text.Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Invalid_status_filter_gives_400()
    {
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.GetAsync("/api/queue?status=Sold")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.GetAsync("/api/queue?status=1")).StatusCode);
    }
}
