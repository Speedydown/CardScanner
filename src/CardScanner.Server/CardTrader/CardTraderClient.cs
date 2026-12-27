using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;

namespace CardScanner.Server.CardTrader;

/// <summary>Instellingen (sectie <c>CardTrader</c>). Het token is een secret: alleen in appsettings.Production.json.</summary>
public sealed class CardTraderOptions
{
    public const string SectionName = "CardTrader";

    public string BaseUrl { get; set; } = "https://api.cardtrader.com/api/v2/";
    public string? Token { get; set; }

    /// <summary>Hoe vaak de verkopen (orders) en mislukte aanpassingen opnieuw bekeken worden.</summary>
    public int PollMinutes { get; set; } = 10;

    /// <summary>Hoe ver terug (dagen) de orders gelezen worden.</summary>
    public int OrderDays { get; set; } = 14;

    public bool Enabled => !string.IsNullOrWhiteSpace(Token);
}

public sealed record CardTraderExpansion(int Id, int GameId, string Code, string Name);

public sealed record CardTraderProperty(string Name, string Type, List<string> PossibleValues);

public sealed record CardTraderBlueprint(
    int Id,
    string Name,
    int ExpansionId,
    string? CollectorNumber,
    List<int> CardMarketIds,
    List<CardTraderProperty> EditableProperties);

public sealed record CardTraderProductResult(bool Ok, long? ProductId, string? Currency, string? Error);

public sealed record CardTraderOrderItem(long Id, long ProductId, int Quantity, decimal? Price);

public sealed record CardTraderOrder(long Id, string Code, string State, List<CardTraderOrderItem> Items);

/// <summary>De CardTrader-API (v2) die CardScanner gebruikt. Zie https://www.cardtrader.com/en/docs/api/full/reference.</summary>
public interface ICardTraderApi
{
    Task<List<(int Id, string Name)>> GetGamesAsync(CancellationToken ct);
    Task<List<CardTraderExpansion>> GetExpansionsAsync(CancellationToken ct);
    Task<List<CardTraderBlueprint>> GetBlueprintsAsync(int expansionId, CancellationToken ct);
    Task<CardTraderProductResult> CreateProductAsync(JsonObject product, CancellationToken ct);
    Task<CardTraderProductResult> UpdateProductAsync(long productId, JsonObject changes, CancellationToken ct);
    /// <summary>Verwijdert het product (ook als het al weg is: dan ok).</summary>
    Task<CardTraderProductResult> DeleteProductAsync(long productId, CancellationToken ct);
    Task<List<CardTraderOrder>> GetSellerOrdersAsync(DateOnly from, CancellationToken ct);
}

public sealed class CardTraderClient(HttpClient http, IOptionsMonitor<CardTraderOptions> options) : ICardTraderApi
{
    public const string HttpClientName = "cardtrader";

    public async Task<List<(int Id, string Name)>> GetGamesAsync(CancellationToken ct)
    {
        var json = await GetAsync("games", ct);
        var array = json as JsonArray ?? json?["array"] as JsonArray ?? [];
        return array.Select(g => (g!["id"]!.GetValue<int>(), g["name"]?.GetValue<string>() ?? "")).ToList();
    }

    public async Task<List<CardTraderExpansion>> GetExpansionsAsync(CancellationToken ct)
    {
        var json = await GetAsync("expansions", ct) as JsonArray ?? [];
        return json.Select(e => new CardTraderExpansion(
            e!["id"]!.GetValue<int>(),
            e["game_id"]?.GetValue<int>() ?? 0,
            e["code"]?.GetValue<string>() ?? "",
            e["name"]?.GetValue<string>() ?? "")).ToList();
    }

    public async Task<List<CardTraderBlueprint>> GetBlueprintsAsync(int expansionId, CancellationToken ct)
    {
        var json = await GetAsync($"blueprints/export?expansion_id={expansionId}", ct) as JsonArray ?? [];
        return json.Select(ParseBlueprint).ToList();
    }

    internal static CardTraderBlueprint ParseBlueprint(JsonNode? b)
    {
        var properties = (b?["editable_properties"] as JsonArray ?? []).Select(p => new CardTraderProperty(
            p?["name"]?.GetValue<string>() ?? "",
            p?["type"]?.GetValue<string>() ?? "string",
            (p?["possible_values"] as JsonArray ?? []).Select(v => v?.ToString() ?? "").ToList())).ToList();
        var cardMarketIds = (b?["card_market_ids"] as JsonArray ?? [])
            .Select(v => v is JsonValue jv && jv.TryGetValue<int>(out var i) ? i : int.TryParse(v?.ToString(), out var j) ? j : 0)
            .Where(i => i > 0).ToList();
        return new CardTraderBlueprint(
            b?["id"]?.GetValue<int>() ?? 0,
            b?["name"]?.GetValue<string>() ?? "",
            b?["expansion_id"] is JsonValue e && e.TryGetValue<int>(out var exp) ? exp : 0,
            b?["fixed_properties"]?["collector_number"]?.ToString(),
            cardMarketIds,
            properties);
    }

    public Task<CardTraderProductResult> CreateProductAsync(JsonObject product, CancellationToken ct) =>
        SendProductAsync(HttpMethod.Post, "products", product, ct);

    public Task<CardTraderProductResult> UpdateProductAsync(long productId, JsonObject changes, CancellationToken ct) =>
        SendProductAsync(HttpMethod.Put, $"products/{productId}", changes, ct);

    public async Task<CardTraderProductResult> DeleteProductAsync(long productId, CancellationToken ct)
    {
        var result = await SendProductAsync(HttpMethod.Delete, $"products/{productId}", null, ct);
        return result.Error is { } e && e.StartsWith("404", StringComparison.Ordinal) ? result with { Ok = true, Error = null } : result;
    }

    public async Task<List<CardTraderOrder>> GetSellerOrdersAsync(DateOnly from, CancellationToken ct)
    {
        var orders = new List<CardTraderOrder>();
        for (var page = 1; page <= 50; page++)
        {
            var json = await GetAsync($"orders?order_as=seller&from={from:yyyy-MM-dd}&limit=100&page={page}&sort=id.asc", ct) as JsonArray ?? [];
            foreach (var o in json)
            {
                var items = (o?["order_items"] as JsonArray ?? []).Select(i => new CardTraderOrderItem(
                    i?["id"]?.GetValue<long>() ?? 0,
                    i?["product_id"]?.GetValue<long>() ?? 0,
                    i?["quantity"]?.GetValue<int>() ?? 0,
                    i?["seller_price"]?["cents"] is JsonValue c && c.TryGetValue<long>(out var cents) ? cents / 100m : null)).ToList();
                orders.Add(new CardTraderOrder(
                    o?["id"]?.GetValue<long>() ?? 0,
                    o?["code"]?.GetValue<string>() ?? "",
                    o?["state"]?.GetValue<string>() ?? "",
                    items));
            }

            if (json.Count < 100)
            {
                break;
            }
        }

        return orders;
    }

    private async Task<JsonNode?> GetAsync(string path, CancellationToken ct)
    {
        using var request = NewRequest(HttpMethod.Get, path);
        using var response = await SendWithRetryAsync(request, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"CardTrader {path}: {(int)response.StatusCode} {Shorten(body)}", null, response.StatusCode);
        }

        return JsonNode.Parse(body);
    }

    private async Task<CardTraderProductResult> SendProductAsync(HttpMethod method, string path, JsonObject? body, CancellationToken ct)
    {
        using var request = NewRequest(method, path);
        if (body is not null)
        {
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        }

        using var response = await SendWithRetryAsync(request, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            return new CardTraderProductResult(false, null, null, $"{(int)response.StatusCode} {Shorten(text)}");
        }

        JsonNode? json = null;
        try
        {
            json = JsonNode.Parse(text);
        }
        catch (JsonException)
        {
        }

        var resource = json?["resource"];
        long? id = resource?["id"] is JsonValue v && v.TryGetValue<long>(out var l) ? l : null;
        var currency = resource?["price"]?["currency"]?.GetValue<string>() ?? resource?["price_currency"]?.GetValue<string>();
        var ok = json?["result"]?.GetValue<string>() is null or "ok";
        return new CardTraderProductResult(ok, id, currency, ok ? null : Shorten(text));
    }

    private HttpRequestMessage NewRequest(HttpMethod method, string path)
    {
        var current = options.CurrentValue;
        var baseUrl = current.BaseUrl.EndsWith('/') ? current.BaseUrl : current.BaseUrl + "/";
        var request = new HttpRequestMessage(method, new Uri(new Uri(baseUrl), path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", current.Token);
        return request;
    }

    /// <summary>Bij 429 (max. 200 verzoeken per 10 s) even wachten en opnieuw.</summary>
    private async Task<HttpResponseMessage> SendWithRetryAsync(HttpRequestMessage request, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            var clone = attempt == 0 ? request : await CloneAsync(request);
            var response = await http.SendAsync(clone, ct);
            if (response.StatusCode != HttpStatusCode.TooManyRequests || attempt >= 4)
            {
                return response;
            }

            response.Dispose();
            await Task.Delay(TimeSpan.FromSeconds(3 * (attempt + 1)), ct);
        }
    }

    private static async Task<HttpRequestMessage> CloneAsync(HttpRequestMessage request)
    {
        var clone = new HttpRequestMessage(request.Method, request.RequestUri);
        clone.Headers.Authorization = request.Headers.Authorization;
        if (request.Content is not null)
        {
            clone.Content = new StringContent(await request.Content.ReadAsStringAsync(), Encoding.UTF8, "application/json");
        }

        return clone;
    }

    private static string Shorten(string text) => text.Length <= 400 ? text : text[..400];
}
