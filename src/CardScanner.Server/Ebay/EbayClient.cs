using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CardScanner.Server.Configuration;
using Microsoft.Extensions.Options;

namespace CardScanner.Server.Ebay;

/// <summary>
/// Instellingen (sectie <c>Ebay</c>). ClientSecret en RefreshToken zijn secrets: alleen in appsettings.Production.json
/// (of het tokenbestand dat <c>POST /api/ebay/connect</c> schrijft).
/// </summary>
public sealed class EbayOptions
{
    public const string SectionName = "Ebay";

    /// <summary>Production of Sandbox.</summary>
    public string Environment { get; set; } = "Production";

    public string? ClientId { get; set; }
    public string? ClientSecret { get; set; }

    /// <summary>De RuName (eBay Redirect URL name) van de app, voor het koppelen van het account.</summary>
    public string? RuName { get; set; }

    public string? RefreshToken { get; set; }

    /// <summary>Waar <c>POST /api/ebay/connect</c> het refresh token bewaart; standaard {Storage:CachePath}\ebay-token.json.</summary>
    public string? TokenFile { get; set; }

    public string Marketplace { get; set; } = "EBAY_NL";
    public string Currency { get; set; } = "EUR";
    public string ContentLanguage { get; set; } = "nl-NL";

    /// <summary>Alleen kaarten met een (voorgestelde) prijs vanaf dit bedrag gaan naar eBay.</summary>
    public decimal MinPrice { get; set; } = 10m;

    /// <summary>eBay-prijs = voorraadprijs × deze factor (voor de eBay-kosten).</summary>
    public decimal PriceFactor { get; set; } = 1.15m;

    public string MerchantLocationKey { get; set; } = "cardscanner";

    /// <summary>Postcode en land voor de verzendlocatie (alleen nodig als die op eBay nog niet bestaat).</summary>
    public string? LocationPostalCode { get; set; }
    public string LocationCountry { get; set; } = "NL";

    /// <summary>Leeg: de eerste policy van het account voor deze marketplace.</summary>
    public string? FulfillmentPolicyId { get; set; }
    public string? PaymentPolicyId { get; set; }
    public string? ReturnPolicyId { get; set; }

    /// <summary>Leeg: via de categoriesuggesties van eBay.</summary>
    public string? PokemonCategoryId { get; set; }
    public string? MagicCategoryId { get; set; }

    public int PollMinutes { get; set; } = 15;
    public int OrderDays { get; set; } = 14;

    public bool Configured => !string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrWhiteSpace(ClientSecret);

    public bool IsSandbox => string.Equals(Environment, "Sandbox", StringComparison.OrdinalIgnoreCase);
    public string ApiBase => IsSandbox ? "https://api.sandbox.ebay.com/" : "https://api.ebay.com/";
    public string MediaBase => IsSandbox ? "https://apim.sandbox.ebay.com/" : "https://apim.ebay.com/";
    public string AuthBase => IsSandbox ? "https://auth.sandbox.ebay.com/" : "https://auth.ebay.com/";

    public static readonly string[] Scopes =
    [
        "https://api.ebay.com/oauth/api_scope",
        "https://api.ebay.com/oauth/api_scope/sell.inventory",
        "https://api.ebay.com/oauth/api_scope/sell.account",
        "https://api.ebay.com/oauth/api_scope/sell.fulfillment",
    ];
}

public sealed class EbayApiException(string message, HttpStatusCode? status = null) : Exception(message)
{
    public HttpStatusCode? Status { get; } = status;
}

public sealed record EbayAspect(string Name, bool Required, bool SelectionOnly, bool Multiple, List<string> Values);

public sealed record EbayCategory(string Id, string Name);

public sealed record EbayPolicies(string? FulfillmentPolicyId, string? PaymentPolicyId, string? ReturnPolicyId);

public sealed record EbayOrderLine(string LineItemId, string? Sku, int Quantity, decimal? Price);

public sealed record EbayOrder(string OrderId, string PaymentStatus, bool Cancelled, List<EbayOrderLine> Lines);

/// <summary>De eBay-API's die CardScanner gebruikt (Sell Inventory/Account/Fulfillment, Taxonomy, Media).</summary>
public interface IEbayApi
{
    Task<string> GetCategoryTreeIdAsync(string marketplace, CancellationToken ct);
    Task<List<EbayCategory>> SuggestCategoriesAsync(string treeId, string query, CancellationToken ct);
    Task<List<EbayAspect>> GetAspectsAsync(string treeId, string categoryId, CancellationToken ct);
    Task<EbayPolicies> GetPoliciesAsync(string marketplace, CancellationToken ct);
    Task<bool> LocationExistsAsync(string key, CancellationToken ct);
    Task CreateLocationAsync(string key, JsonObject location, CancellationToken ct);
    Task<string> UploadImageAsync(byte[] image, string fileName, CancellationToken ct);
    Task PutInventoryItemAsync(string sku, JsonObject item, CancellationToken ct);
    Task DeleteInventoryItemAsync(string sku, CancellationToken ct);
    Task<string> CreateOfferAsync(JsonObject offer, CancellationToken ct);
    Task<string> PublishOfferAsync(string offerId, CancellationToken ct);
    Task WithdrawOfferAsync(string offerId, CancellationToken ct);
    Task UpdatePriceQuantityAsync(string sku, string offerId, int quantity, decimal price, CancellationToken ct);
    Task<List<EbayOrder>> GetOrdersAsync(DateTime fromUtc, CancellationToken ct);
}

/// <summary>Het refresh token: uit de config, anders uit het tokenbestand.</summary>
public sealed class EbayTokenStore(IOptionsMonitor<EbayOptions> options, IOptions<StorageOptions> storage)
{
    public string FilePath => options.CurrentValue.TokenFile is { Length: > 0 } file
        ? file
        : Path.Combine(storage.Value.CachePath, "ebay-token.json"); // de service mag alleen in de cachemap schrijven

    public string? RefreshToken
    {
        get
        {
            if (options.CurrentValue.RefreshToken is { Length: > 0 } token)
            {
                return token;
            }

            try
            {
                return File.Exists(FilePath) ? JsonNode.Parse(File.ReadAllText(FilePath))?["refreshToken"]?.GetValue<string>() : null;
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    public DateTime? ExpiresAt
    {
        get
        {
            try
            {
                return File.Exists(FilePath) && JsonNode.Parse(File.ReadAllText(FilePath))?["expiresAt"] is { } e ? e.GetValue<DateTime>() : null;
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or FormatException)
            {
                return null;
            }
        }
    }

    public void Save(string refreshToken, DateTime expiresAt)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, new JsonObject { ["refreshToken"] = refreshToken, ["expiresAt"] = expiresAt }.ToJsonString());
    }
}

public sealed class EbayClient(HttpClient http, IOptionsMonitor<EbayOptions> options, EbayTokenStore tokens) : IEbayApi
{
    private static readonly SemaphoreSlim TokenLock = new(1, 1);
    private static (string Token, DateTime Expires, string Refresh)? _accessToken;

    private EbayOptions O => options.CurrentValue;

    /// <summary>De URL waar Teake eBay toestemming geeft; eBay stuurt daarna door met <c>?code=...</c>.</summary>
    public static string ConsentUrl(EbayOptions o) =>
        $"{o.AuthBase}oauth2/authorize?client_id={Uri.EscapeDataString(o.ClientId ?? "")}&redirect_uri={Uri.EscapeDataString(o.RuName ?? "")}" +
        $"&response_type=code&scope={Uri.EscapeDataString(string.Join(' ', EbayOptions.Scopes))}";

    /// <summary>Wisselt de autorisatiecode om voor een refresh token (18 maanden geldig) en bewaart dat.</summary>
    public async Task<DateTime> ExchangeCodeAsync(string code, CancellationToken ct)
    {
        var json = await TokenRequestAsync(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = O.RuName ?? "",
        }, ct);
        var refresh = json["refresh_token"]?.GetValue<string>() ?? throw new EbayApiException("eBay gaf geen refresh token terug.");
        var expires = DateTime.UtcNow.AddSeconds(json["refresh_token_expires_in"]?.GetValue<double>() ?? 47_304_000);
        tokens.Save(refresh, expires);
        _accessToken = null;
        return expires;
    }

    private async Task<string> AccessTokenAsync(CancellationToken ct)
    {
        var refresh = tokens.RefreshToken ?? throw new EbayApiException("eBay is nog niet gekoppeld (geen refresh token).");
        if (_accessToken is { } cached && cached.Refresh == refresh && cached.Expires > DateTime.UtcNow.AddMinutes(2))
        {
            return cached.Token;
        }

        await TokenLock.WaitAsync(ct);
        try
        {
            var json = await TokenRequestAsync(new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = refresh,
                ["scope"] = string.Join(' ', EbayOptions.Scopes),
            }, ct);
            var token = json["access_token"]!.GetValue<string>();
            _accessToken = (token, DateTime.UtcNow.AddSeconds(json["expires_in"]?.GetValue<double>() ?? 7200), refresh);
            return token;
        }
        finally
        {
            TokenLock.Release();
        }
    }

    private async Task<JsonNode> TokenRequestAsync(Dictionary<string, string> form, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{O.ApiBase}identity/v1/oauth2/token") { Content = new FormUrlEncodedContent(form) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{O.ClientId}:{O.ClientSecret}")));
        using var response = await http.SendAsync(request, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            var node = TryParse(text);
            throw new EbayApiException($"eBay-token: {(int)response.StatusCode} {node?["error_description"] ?? node?["error"] ?? text}", response.StatusCode);
        }

        return JsonNode.Parse(text)!;
    }

    private async Task<(JsonNode? Body, HttpResponseMessage Response)> SendAsync(HttpMethod method, string url, JsonNode? body, CancellationToken ct, bool allowNotFound = false)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(method, url.StartsWith("http", StringComparison.Ordinal) ? url : O.ApiBase + url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await AccessTokenAsync(ct));
            request.Headers.Accept.ParseAdd("application/json");
            request.Headers.TryAddWithoutValidation("Accept-Language", O.ContentLanguage);
            request.Headers.TryAddWithoutValidation("X-EBAY-C-MARKETPLACE-ID", O.Marketplace);
            if (body is not null)
            {
                request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
                request.Content.Headers.ContentLanguage.Add(O.ContentLanguage);
            }

            var response = await http.SendAsync(request, ct);
            if (response.StatusCode == HttpStatusCode.TooManyRequests && attempt < 3)
            {
                response.Dispose();
                await Task.Delay(TimeSpan.FromSeconds(5 * (attempt + 1)), ct);
                continue;
            }

            var text = await response.Content.ReadAsStringAsync(ct);
            if (response.IsSuccessStatusCode || (allowNotFound && response.StatusCode == HttpStatusCode.NotFound))
            {
                return (string.IsNullOrWhiteSpace(text) ? null : TryParse(text), response);
            }

            response.Dispose();
            throw new EbayApiException($"{method} {url.Split('?')[0]}: {(int)response.StatusCode} {ErrorText(text)}", response.StatusCode);
        }
    }

    internal static string ErrorText(string text)
    {
        var node = TryParse(text);
        if (node?["errors"] is JsonArray errors && errors.Count > 0)
        {
            return string.Join("; ", errors.Select(e =>
            {
                var message = e?["longMessage"]?.GetValue<string>() ?? e?["message"]?.GetValue<string>() ?? "";
                var parameters = e?["parameters"] is JsonArray p && p.Count > 0
                    ? " (" + string.Join(", ", p.Select(x => $"{x?["name"]}={x?["value"]}")) + ")"
                    : "";
                return $"[{e?["errorId"]}] {message}{parameters}";
            }));
        }

        return text.Length > 500 ? text[..500] : text;
    }

    private static JsonNode? TryParse(string text)
    {
        try
        {
            return JsonNode.Parse(text);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public async Task<string> GetCategoryTreeIdAsync(string marketplace, CancellationToken ct)
    {
        var (body, response) = await SendAsync(HttpMethod.Get, $"commerce/taxonomy/v1/get_default_category_tree_id?marketplace_id={marketplace}", null, ct);
        response.Dispose();
        return body?["categoryTreeId"]?.GetValue<string>() ?? throw new EbayApiException("geen categorieboom voor " + marketplace);
    }

    public async Task<List<EbayCategory>> SuggestCategoriesAsync(string treeId, string query, CancellationToken ct)
    {
        var (body, response) = await SendAsync(HttpMethod.Get,
            $"commerce/taxonomy/v1/category_tree/{treeId}/get_category_suggestions?q={Uri.EscapeDataString(query)}", null, ct);
        response.Dispose();
        return (body?["categorySuggestions"] as JsonArray ?? [])
            .Select(s => new EbayCategory(s?["category"]?["categoryId"]?.GetValue<string>() ?? "", s?["category"]?["categoryName"]?.GetValue<string>() ?? ""))
            .Where(c => c.Id.Length > 0).ToList();
    }

    public async Task<List<EbayAspect>> GetAspectsAsync(string treeId, string categoryId, CancellationToken ct)
    {
        var (body, response) = await SendAsync(HttpMethod.Get,
            $"commerce/taxonomy/v1/category_tree/{treeId}/get_item_aspects_for_category?category_id={categoryId}", null, ct);
        response.Dispose();
        return ParseAspects(body);
    }

    internal static List<EbayAspect> ParseAspects(JsonNode? body) =>
        (body?["aspects"] as JsonArray ?? []).Select(a => new EbayAspect(
            a?["localizedAspectName"]?.GetValue<string>() ?? "",
            a?["aspectConstraint"]?["aspectRequired"]?.GetValue<bool>() ?? false,
            a?["aspectConstraint"]?["aspectMode"]?.GetValue<string>() == "SELECTION_ONLY",
            a?["aspectConstraint"]?["itemToAspectCardinality"]?.GetValue<string>() == "MULTI",
            (a?["aspectValues"] as JsonArray ?? []).Select(v => v?["localizedValue"]?.GetValue<string>() ?? "").Where(v => v.Length > 0).ToList()))
        .Where(a => a.Name.Length > 0).ToList();

    public async Task<EbayPolicies> GetPoliciesAsync(string marketplace, CancellationToken ct)
    {
        async Task<string?> First(string kind, string idField)
        {
            var (body, response) = await SendAsync(HttpMethod.Get, $"sell/account/v1/{kind}?marketplace_id={marketplace}", null, ct);
            response.Dispose();
            return (body?[kind.Replace("_policy", "Policies", StringComparison.Ordinal)] as JsonArray)?.FirstOrDefault()?[idField]?.GetValue<string>();
        }

        return new EbayPolicies(
            await First("fulfillment_policy", "fulfillmentPolicyId"),
            await First("payment_policy", "paymentPolicyId"),
            await First("return_policy", "returnPolicyId"));
    }

    public async Task<bool> LocationExistsAsync(string key, CancellationToken ct)
    {
        var (_, response) = await SendAsync(HttpMethod.Get, $"sell/inventory/v1/location/{Uri.EscapeDataString(key)}", null, ct, allowNotFound: true);
        using (response)
        {
            return response.IsSuccessStatusCode;
        }
    }

    public async Task CreateLocationAsync(string key, JsonObject location, CancellationToken ct) =>
        (await SendAsync(HttpMethod.Post, $"sell/inventory/v1/location/{Uri.EscapeDataString(key)}", location, ct)).Response.Dispose();

    public async Task<string> UploadImageAsync(byte[] image, string fileName, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{O.MediaBase}commerce/media/v1_beta/image/create_image_from_file");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await AccessTokenAsync(ct));
        var content = new MultipartFormDataContent();
        var file = new ByteArrayContent(image);
        file.Headers.ContentType = new MediaTypeHeaderValue(Scanning.PhotoStore.ContentType(fileName));
        content.Add(file, "image", fileName);
        request.Content = content;
        using var response = await http.SendAsync(request, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new EbayApiException($"foto uploaden: {(int)response.StatusCode} {ErrorText(text)}", response.StatusCode);
        }

        if (TryParse(text)?["imageUrl"]?.GetValue<string>() is { Length: > 0 } direct)
        {
            return direct;
        }

        var location = response.Headers.Location ?? throw new EbayApiException("foto uploaden: geen Location in het antwoord");
        var (body, info) = await SendAsync(HttpMethod.Get, location.IsAbsoluteUri ? location.ToString() : O.MediaBase + location.ToString().TrimStart('/'), null, ct);
        info.Dispose();
        return body?["imageUrl"]?.GetValue<string>() ?? throw new EbayApiException("foto uploaden: geen imageUrl");
    }

    public async Task PutInventoryItemAsync(string sku, JsonObject item, CancellationToken ct) =>
        (await SendAsync(HttpMethod.Put, $"sell/inventory/v1/inventory_item/{Uri.EscapeDataString(sku)}", item, ct)).Response.Dispose();

    public async Task DeleteInventoryItemAsync(string sku, CancellationToken ct) =>
        (await SendAsync(HttpMethod.Delete, $"sell/inventory/v1/inventory_item/{Uri.EscapeDataString(sku)}", null, ct, allowNotFound: true)).Response.Dispose();

    public async Task<string> CreateOfferAsync(JsonObject offer, CancellationToken ct)
    {
        var (body, response) = await SendAsync(HttpMethod.Post, "sell/inventory/v1/offer", offer, ct);
        response.Dispose();
        return body?["offerId"]?.GetValue<string>() ?? throw new EbayApiException("eBay gaf geen offerId terug");
    }

    public async Task<string> PublishOfferAsync(string offerId, CancellationToken ct)
    {
        var (body, response) = await SendAsync(HttpMethod.Post, $"sell/inventory/v1/offer/{offerId}/publish", new JsonObject(), ct);
        response.Dispose();
        return body?["listingId"]?.GetValue<string>() ?? throw new EbayApiException("eBay gaf geen listingId terug");
    }

    public async Task WithdrawOfferAsync(string offerId, CancellationToken ct) =>
        (await SendAsync(HttpMethod.Post, $"sell/inventory/v1/offer/{offerId}/withdraw", new JsonObject(), ct, allowNotFound: true)).Response.Dispose();

    public async Task UpdatePriceQuantityAsync(string sku, string offerId, int quantity, decimal price, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["requests"] = new JsonArray(new JsonObject
            {
                ["sku"] = sku,
                ["shipToLocationAvailability"] = new JsonObject { ["quantity"] = quantity },
                ["offers"] = new JsonArray(new JsonObject
                {
                    ["offerId"] = offerId,
                    ["availableQuantity"] = quantity,
                    ["price"] = Money(price, O.Currency),
                }),
            }),
        };
        var (result, response) = await SendAsync(HttpMethod.Post, "sell/inventory/v1/bulk_update_price_quantity", body, ct);
        response.Dispose();
        var failed = (result?["responses"] as JsonArray ?? []).Where(r => r?["statusCode"]?.GetValue<int>() is int code && code >= 300).ToList();
        if (failed.Count > 0)
        {
            throw new EbayApiException("aantal/prijs bijwerken: " + ErrorText(new JsonObject { ["errors"] = failed[0]?["errors"]?.DeepClone() }.ToJsonString()));
        }
    }

    public async Task<List<EbayOrder>> GetOrdersAsync(DateTime fromUtc, CancellationToken ct)
    {
        var orders = new List<EbayOrder>();
        var filter = Uri.EscapeDataString($"creationdate:[{fromUtc:yyyy-MM-ddTHH:mm:ss.fff}Z..]");
        for (var offset = 0; offset < 5000; offset += 200)
        {
            var (body, response) = await SendAsync(HttpMethod.Get, $"sell/fulfillment/v1/order?filter={filter}&limit=200&offset={offset}", null, ct);
            response.Dispose();
            var page = (body?["orders"] as JsonArray ?? []).Select(ParseOrder).ToList();
            orders.AddRange(page);
            if (page.Count < 200)
            {
                break;
            }
        }

        return orders;
    }

    internal static EbayOrder ParseOrder(JsonNode? o) => new(
        o?["orderId"]?.GetValue<string>() ?? "",
        o?["orderPaymentStatus"]?.GetValue<string>() ?? "",
        o?["cancelStatus"]?["cancelState"]?.GetValue<string>() == "CANCELED",
        (o?["lineItems"] as JsonArray ?? []).Select(l => new EbayOrderLine(
            l?["lineItemId"]?.GetValue<string>() ?? "",
            l?["sku"]?.GetValue<string>(),
            l?["quantity"]?.GetValue<int>() ?? 1,
            decimal.TryParse(l?["lineItemCost"]?["value"]?.GetValue<string>(), NumberStyles.Number, CultureInfo.InvariantCulture, out var cost)
                ? cost / Math.Max(1, l?["quantity"]?.GetValue<int>() ?? 1)
                : null)).ToList());

    internal static JsonObject Money(decimal value, string currency) =>
        new() { ["value"] = value.ToString("0.00", CultureInfo.InvariantCulture), ["currency"] = currency };
}
