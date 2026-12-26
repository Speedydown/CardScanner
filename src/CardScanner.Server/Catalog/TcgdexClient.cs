using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using CardScanner.Server.Configuration;
using Microsoft.Extensions.Options;

namespace CardScanner.Server.Catalog;

/// <summary>
/// Haalt Pokemon-kaarten op bij TCGdex (<c>GET {base}/sets/{setId}/{localId}</c>, gratis en zonder key) en cachet ze in het
/// geheugen en op schijf (<c>{CachePath}\tcgdex\cards</c>). Een kaart verandert niet van idProduct, dus de schijfcache verloopt niet.
/// </summary>
public sealed class TcgdexClient(
    IHttpClientFactory httpClientFactory,
    IOptions<CatalogOptions> catalogOptions,
    IOptions<StorageOptions> storageOptions,
    ILogger<TcgdexClient> logger) : IPokemonCardLookup
{
    public const string HttpClientName = "tcgdex";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly ConcurrentDictionary<string, PokemonCardInfo?> _memory = new(StringComparer.OrdinalIgnoreCase);

    private string CardCacheDir => Path.Combine(storageOptions.Value.CachePath, "tcgdex", "cards");

    /// <summary>
    /// De kaart, of null als TCGdex hem niet kent of onbereikbaar is. Bij een netwerkfout of time-out wordt niets gecachet,
    /// zodat de matching terugvalt op de naam en het later opnieuw probeert.
    /// </summary>
    public async Task<PokemonCardInfo?> GetCardAsync(string setId, string number, CancellationToken ct = default)
    {
        number = CardText.NormalizeNumber(number);
        if (number.Length == 0)
        {
            return null;
        }

        var key = $"{setId}-{number}";
        if (_memory.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var file = Path.Combine(CardCacheDir, SafeFileName(key) + ".json");
        if (File.Exists(file))
        {
            try
            {
                await using var stream = File.OpenRead(file);
                var fromDisk = await JsonSerializer.DeserializeAsync<PokemonCardInfo>(stream, JsonOptions, ct);
                return _memory[key] = fromDisk;
            }
            catch (Exception ex) when (ex is JsonException or IOException)
            {
                logger.LogWarning(ex, "TCGdex-cache {File} onleesbaar, opnieuw ophalen", file);
            }
        }

        if (!catalogOptions.Value.DownloadEnabled)
        {
            return null;
        }

        try
        {
            var card = await FetchAsync(setId, number, ct);
            if (card is null)
            {
                logger.LogInformation("TCGdex kent {Set} {Number} niet", setId, number);
            }
            else
            {
                await TryWriteCacheAsync(file, card, ct);
            }

            return _memory[key] = card;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            logger.LogWarning(ex, "TCGdex {Set} {Number} ophalen mislukt; matching valt terug op de naam", setId, number);
            return null;
        }
    }

    private async Task<PokemonCardInfo?> FetchAsync(string setId, string number, CancellationToken ct)
    {
        // TCGdex gebruikt bij nieuwere sets voorloopnullen ("001"), bij oude niet ("69"), en hoofdletters in "TG05".
        var http = httpClientFactory.CreateClient(HttpClientName);
        var localIds = new[] { number, number.ToUpperInvariant(), number.PadLeft(3, '0'), number.PadLeft(2, '0') }.Distinct(StringComparer.Ordinal);
        foreach (var localId in localIds)
        {
            var url = $"{catalogOptions.Value.TcgdexBaseUrl.TrimEnd('/')}/sets/{Uri.EscapeDataString(setId)}/{Uri.EscapeDataString(localId)}";
            using var response = await http.GetAsync(url, ct);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                continue;
            }

            response.EnsureSuccessStatusCode();
            await using var body = await response.Content.ReadAsStreamAsync(ct);
            return ToCardInfo(setId, await JsonSerializer.DeserializeAsync<TcgdexCardDto>(body, JsonOptions, ct));
        }

        return null;
    }

    /// <summary>Via een uniek tijdelijk bestand en hernoemen, zodat gelijktijdige scans van dezelfde kaart elkaar niet storen.</summary>
    private async Task TryWriteCacheAsync(string file, PokemonCardInfo card, CancellationToken ct)
    {
        var temp = $"{file}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(CardCacheDir);
            await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(card, JsonOptions), ct);
            File.Move(temp, file, overwrite: true);
        }
        catch (IOException ex)
        {
            logger.LogWarning(ex, "TCGdex-cache {File} schrijven mislukt", file);
            File.Delete(temp);
        }
    }

    internal static PokemonCardInfo? ToCardInfo(string setId, TcgdexCardDto? dto)
    {
        if (dto is null || string.IsNullOrEmpty(dto.Name))
        {
            return null;
        }

        var idProduct = dto.VariantsDetailed?.Select(v => v.ThirdParty?.Cardmarket).FirstOrDefault(id => id is > 0)
            ?? dto.VariantsDetailed?.Select(v => v.Pricing?.Cardmarket?.IdProduct).FirstOrDefault(id => id is > 0)
            ?? dto.Pricing?.Cardmarket?.IdProduct;
        var image = string.IsNullOrEmpty(dto.Image) ? null : dto.Image + "/high.png";
        var moves = (dto.Abilities ?? []).Concat(dto.Attacks ?? [])
            .Select(m => m.Name)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Select(n => n!)
            .ToList();
        return new PokemonCardInfo(setId, dto.LocalId ?? "", dto.Name, idProduct, image, moves);
    }

    private static string SafeFileName(string name) =>
        string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));

    internal sealed class TcgdexCardDto
    {
        public string? Name { get; set; }
        public string? LocalId { get; set; }
        public string? Image { get; set; }
        [JsonPropertyName("variants_detailed")] public List<TcgdexVariantDto>? VariantsDetailed { get; set; }
        public List<TcgdexMoveDto>? Attacks { get; set; }
        public List<TcgdexMoveDto>? Abilities { get; set; }
        public TcgdexPricingDto? Pricing { get; set; }
    }

    internal sealed class TcgdexMoveDto
    {
        public string? Name { get; set; }
    }

    internal sealed class TcgdexVariantDto
    {
        public TcgdexThirdPartyDto? ThirdParty { get; set; }
        public TcgdexPricingDto? Pricing { get; set; }
    }

    internal sealed class TcgdexThirdPartyDto
    {
        public int? Cardmarket { get; set; }
    }

    internal sealed class TcgdexPricingDto
    {
        public TcgdexCardmarketPricingDto? Cardmarket { get; set; }
    }

    internal sealed class TcgdexCardmarketPricingDto
    {
        public int? IdProduct { get; set; }
    }
}
