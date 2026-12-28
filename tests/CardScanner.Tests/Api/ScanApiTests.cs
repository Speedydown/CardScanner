using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using CardScanner.Core;
using CardScanner.Server.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CardScanner.Tests.Api;

public sealed class ScanApiTests : IDisposable
{
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0xFF, 0xD9];
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00];

    private readonly CardScannerApiFactory _factory = new();
    private readonly HttpClient _client;

    public ScanApiTests() => _client = _factory.CreateClient();

    public void Dispose() => _factory.Dispose();

    private static MultipartFormDataContent Form(byte[]? front, byte[]? back = null, string? gameHint = null)
    {
        var form = new MultipartFormDataContent();
        if (front is not null)
        {
            var content = new ByteArrayContent(front);
            content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
            form.Add(content, "front", "front.jpg");
        }

        if (back is not null)
        {
            form.Add(new ByteArrayContent(back), "back", "back.png");
        }

        if (gameHint is not null)
        {
            form.Add(new StringContent(gameHint), "game-hint");
        }

        return form;
    }

    [Fact]
    public async Task Scan_stores_photos_recognizes_matches_and_prices()
    {
        await _factory.LoadCatalogAsync();

        var response = await _client.PostAsync("/api/scan", Form(Jpeg, Png));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = (await response.Content.ReadFromJsonAsync<ScanResult>(CardScannerJson.Options))!;
        Assert.NotEqual(Guid.Empty, result.ScanId);
        Assert.Equal("Lightning Bolt", result.Recognition!.Name);
        Assert.Equal(21192, result.SelectedCandidate!.IdProduct);
        Assert.Equal(1.34m, result.Prices!.Trend);
        Assert.Equal(1.14m, result.SuggestedPrice); // 1,34 × 0,85 (EX) = 1,139
        Assert.Equal([$"/api/photos/{result.ScanId}/front", $"/api/photos/{result.ScanId}/back"], result.PhotoUrls);

        using (var scope = _factory.Services.CreateScope())
        {
            var scan = await scope.ServiceProvider.GetRequiredService<CardScannerDbContext>().Scans.SingleAsync();
            Assert.Equal(result.ScanId, scan.Id);
            Assert.Equal(21192, scan.SelectedIdProduct);
            Assert.Equal("""{"name":"Lightning Bolt"}""", scan.RawClaudeJson);
            var now = DateTime.UtcNow;
            Assert.Equal(Path.Combine(_factory.PhotoPath, now.ToString("yyyy"), now.ToString("MM"), $"{scan.Id:D}_front.jpg"), scan.FrontPhotoPath);
            Assert.EndsWith($"{scan.Id:D}_back.png", scan.BackPhotoPath);
        }

        var front = await _client.GetAsync(result.PhotoUrls[0]);
        Assert.Equal(HttpStatusCode.OK, front.StatusCode);
        Assert.Equal("image/jpeg", front.Content.Headers.ContentType!.MediaType);
        Assert.Equal(Jpeg, await front.Content.ReadAsByteArrayAsync());

        var back = await _client.GetAsync(result.PhotoUrls[1]);
        Assert.Equal("image/png", back.Content.Headers.ContentType!.MediaType);

        // De rawJson gaat niet mee naar de app
        Assert.DoesNotContain("rawJson", await response.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Game_hint_overrides_the_recognized_game()
    {
        await _factory.LoadCatalogAsync();

        var result = (await (await _client.PostAsync("/api/scan", Form(Jpeg, gameHint: "Pokemon"))).Content
            .ReadFromJsonAsync<ScanResult>(CardScannerJson.Options))!;

        Assert.Equal(Game.Pokemon, result.Recognition!.Game);
        Assert.Single(result.PhotoUrls);
    }

    [Fact]
    public async Task Scan_while_the_catalog_is_still_loading_gives_503_without_calling_claude()
    {
        var response = await _client.PostAsync("/api/scan", Form(Jpeg));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(0, _factory.Recognizer.Calls);
    }

    [Fact]
    public async Task Failed_recognition_gives_502_with_scan_id_and_keeps_the_scan()
    {
        await _factory.LoadCatalogAsync();
        _factory.Recognizer.Fail = true;

        var response = await _client.PostAsync("/api/scan", Form(Jpeg));

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var scanId = problem.RootElement.GetProperty("scanId").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync($"/api/photos/{scanId}/front")).StatusCode);
    }

    [Fact]
    public async Task Scan_row_exists_even_when_recognition_is_cancelled()
    {
        await _factory.LoadCatalogAsync();
        _factory.Recognizer.Cancel = true;

        Assert.False((await _client.PostAsync("/api/scan", Form(Jpeg))).IsSuccessStatusCode);

        using var scope = _factory.Services.CreateScope();
        var scan = await scope.ServiceProvider.GetRequiredService<CardScannerDbContext>().Scans.SingleAsync();
        Assert.True(File.Exists(scan.FrontPhotoPath));
    }

    [Fact]
    public async Task Missing_or_invalid_photos_are_rejected_before_calling_claude()
    {
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PostAsync("/api/scan", Form(null))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PostAsync("/api/scan", Form("geen foto"u8.ToArray()))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PostAsync("/api/scan", Form(Jpeg, gameHint: "Chess"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PostAsJsonAsync("/api/scan", new { front = "x" })).StatusCode);
        Assert.Equal(0, _factory.Recognizer.Calls);
    }

    [Fact]
    public async Task Unknown_photo_gives_404()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync($"/api/photos/{Guid.NewGuid()}/front")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.GetAsync($"/api/photos/{Guid.NewGuid()}/side")).StatusCode);
    }
}
