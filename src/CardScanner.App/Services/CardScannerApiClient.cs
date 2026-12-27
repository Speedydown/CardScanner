using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using CardScanner.Core;

namespace CardScanner.App.Services;

/// <summary>
/// HttpClient-implementatie van <see cref="ICardScannerApi"/>. De server-URL komt bij elke aanroep uit
/// <see cref="IAppSettings"/>, zodat een gewijzigde URL meteen geldt. Alle fouten worden een <see cref="ApiException"/>
/// met een Nederlandse melding.
/// </summary>
public sealed class CardScannerApiClient(HttpClient http, IAppSettings settings) : ICardScannerApi
{
    /// <summary>Claude kan tientallen seconden nodig hebben; ruim boven de server-time-out van 120 s.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(180);

    private static readonly JsonSerializerOptions Json = CardScannerJson.Options;

    /// <summary>Een HttpClient met de juiste time-out voor de app.</summary>
    public static HttpClient CreateHttpClient(HttpMessageHandler? handler = null) =>
        new(handler ?? new HttpClientHandler()) { Timeout = Timeout };

    public async Task<ScanResult> ScanAsync(byte[] front, byte[]? back, Game? gameHint, CancellationToken ct = default)
    {
        using var content = new MultipartFormDataContent();
        content.Add(Jpeg(front), "front", "front.jpg");
        if (back is { Length: > 0 })
        {
            content.Add(Jpeg(back), "back", "back.jpg");
        }

        if (gameHint is { } hint)
        {
            content.Add(new StringContent(hint.ToString()), "game-hint");
        }

        return await SendAsync<ScanResult>(HttpMethod.Post, "api/scan", content, ct, action: "Herkenning mislukt");

        static ByteArrayContent Jpeg(byte[] bytes)
        {
            var part = new ByteArrayContent(bytes);
            part.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
            return part;
        }
    }

    public async Task<IReadOnlyList<CardSearchResult>> SearchAsync(string query, Game game, CancellationToken ct = default) =>
        await SendAsync<List<CardSearchResult>>(
            HttpMethod.Get, $"api/cards/search?q={Uri.EscapeDataString(query.Trim())}&game={game}", null, ct, action: "Zoeken mislukt");

    public Task<PriceSuggestion> SuggestPriceAsync(PriceQuery q, CancellationToken ct = default) =>
        SendAsync<PriceSuggestion>(
            HttpMethod.Get,
            $"api/prices/suggest?idProduct={q.IdProduct}&game={q.Game}&condition={q.Condition}&language={q.Language}"
            + $"&foil={Bool(q.IsFoil)}&firstEdition={Bool(q.IsFirstEdition)}&reverseHolo={Bool(q.IsReverseHolo)}",
            null, ct, action: "Prijs berekenen mislukt");

    public Task<QueueListResult> GetQueueAsync(QueueStatus? status, CancellationToken ct = default) =>
        SendAsync<QueueListResult>(
            HttpMethod.Get, status is { } s ? $"api/queue?status={s}" : "api/queue", null, ct, action: "Wachtrij ophalen mislukt");

    public Task<QueueAddResult> AddToQueueAsync(QueueItemRequest request, CancellationToken ct = default) =>
        SendAsync<QueueAddResult>(HttpMethod.Post, "api/queue", JsonContent.Create(request, options: Json), ct, action: "In wachtrij zetten mislukt");

    public Task<QueueItemDto> UpdateQueueItemAsync(int id, QueueItemRequest request, CancellationToken ct = default) =>
        SendAsync<QueueItemDto>(HttpMethod.Put, $"api/queue/{id}", JsonContent.Create(request, options: Json), ct, action: "Opslaan mislukt");

    public Task<QueueItemDto> RecordSaleAsync(int id, QueueSaleRequest sale, CancellationToken ct = default) =>
        SendAsync<QueueItemDto>(HttpMethod.Post, $"api/queue/{id}/sold", JsonContent.Create(sale, options: Json), ct, action: "Verkoop melden mislukt");

    public async Task DeleteQueueItemAsync(int id, CancellationToken ct = default)
    {
        using var response = await SendRawAsync(HttpMethod.Delete, $"api/queue/{id}", null, ct);
        await EnsureSuccessAsync(response, "Verwijderen mislukt", ct);
    }

    public async Task<HealthStatus> CheckHealthAsync(CancellationToken ct = default)
    {
        using var response = await SendRawAsync(HttpMethod.Get, "health", null, ct);

        // 503 betekent: de server draait, maar de database is onbereikbaar. Dat willen we laten zien, niet als fout gooien.
        if (response.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.ServiceUnavailable))
        {
            await EnsureSuccessAsync(response, "Verbinding testen mislukt", ct);
        }

        var health = await ReadAsync<HealthStatus>(response, ct);
        health.IsHealthy = response.StatusCode == HttpStatusCode.OK;
        return health;
    }

    public string PhotoUrl(Guid scanId, string side = "front") => $"{BaseUrl()}/api/photos/{scanId}/{side}";

    private static string Bool(bool value) => value ? "true" : "false";

    private string BaseUrl()
    {
        if (!ServerUrls.TryNormalize(settings.ServerUrl, out var url, out var error))
        {
            throw new ApiException(error + " Pas de server-URL aan in Instellingen.");
        }

        return url;
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string path, HttpContent? content, CancellationToken ct, string action)
    {
        using var response = await SendRawAsync(method, path, content, ct);
        await EnsureSuccessAsync(response, action, ct);
        return await ReadAsync<T>(response, ct);
    }

    private async Task<HttpResponseMessage> SendRawAsync(HttpMethod method, string path, HttpContent? content, CancellationToken ct)
    {
        var baseUrl = BaseUrl();
        using var request = new HttpRequestMessage(method, $"{baseUrl}/{path}") { Content = content };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        try
        {
            return await http.SendAsync(request, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException ex)
        {
            // HttpClient.Timeout verlopen.
            throw new ApiException(
                $"De server ({baseUrl}) gaf binnen {(int)http.Timeout.TotalSeconds} seconden geen antwoord. Probeer het opnieuw.",
                inner: ex);
        }
        catch (HttpRequestException ex)
        {
            throw new ApiException(
                $"De server is niet bereikbaar op {baseUrl}. Controleer of je met het thuisnetwerk verbonden bent en of de server-URL "
                + "in Instellingen klopt (lukt de naam 'server' niet, gebruik dan het LAN-IP).",
                inner: ex);
        }
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<T>(Json, ct)
                ?? throw new ApiException("De server gaf een leeg antwoord.", response.StatusCode);
        }
        catch (JsonException ex)
        {
            throw new ApiException("De server gaf een onverwacht antwoord. Is de server-URL wel die van CardScanner?", response.StatusCode, ex);
        }
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, string action, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var detail = await ReadProblemAsync(response, ct);
        var reason = response.StatusCode switch
        {
            HttpStatusCode.Forbidden => "De server staat alleen verbindingen vanuit het lokale netwerk toe.",
            HttpStatusCode.NotFound when detail is null => "Niet gevonden. Klopt de server-URL?",
            HttpStatusCode.Conflict when detail is null => "Dit item is niet meer te wijzigen (het staat niet meer op Queued).",
            HttpStatusCode.BadGateway when detail is null => "De kaart kon niet worden herkend.",
            HttpStatusCode.ServiceUnavailable when detail is null => "De server is nog niet klaar (de catalogus wordt geladen). Probeer het zo opnieuw.",
            _ => detail ?? $"De server gaf foutcode {(int)response.StatusCode}.",
        };
        throw new ApiException($"{action}: {reason}", response.StatusCode);
    }

    /// <summary>Haalt de melding uit problem details (<c>detail</c>, de validatiefouten of <c>title</c>).</summary>
    private static async Task<string?> ReadProblemAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            var text = await response.Content.ReadAsStringAsync(ct);
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (root.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Object)
            {
                var messages = errors.EnumerateObject()
                    .SelectMany(p => p.Value.ValueKind == JsonValueKind.Array ? p.Value.EnumerateArray() : Enumerable.Empty<JsonElement>())
                    .Where(e => e.ValueKind == JsonValueKind.String)
                    .Select(e => e.GetString())
                    .ToList();
                if (messages.Count > 0)
                {
                    return string.Join(" ", messages);
                }
            }

            foreach (var name in new[] { "detail", "title" })
            {
                if (root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                    && !string.IsNullOrWhiteSpace(value.GetString()))
                {
                    return value.GetString();
                }
            }
        }
        catch (JsonException)
        {
            // Geen JSON (bv. een HTML-foutpagina van iets anders op die poort).
        }

        return null;
    }
}
