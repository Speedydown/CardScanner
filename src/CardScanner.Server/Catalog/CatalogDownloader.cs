using System.Text.Json;
using System.Text.Json.Serialization;
using CardScanner.Server.Configuration;
using Microsoft.Extensions.Options;

namespace CardScanner.Server.Catalog;

/// <summary>De bestandsnamen in de cache-map (Storage:CachePath).</summary>
public static class CatalogFiles
{
    /// <summary>Scryfall default_cards als gzip-JSONL (huidig formaat).</summary>
    public const string ScryfallJsonLines = "scryfall-default-cards.jsonl.gz";

    /// <summary>Scryfall default_cards als JSON-array (oud formaat, alleen als er geen jsonl_download_uri is).</summary>
    public const string ScryfallJsonArray = "scryfall-default-cards.json";

    public const string TcgdexSets = "tcgdex-sets-en.json";

    public static string PriceGuide(int cardmarketGame) => $"cardmarket-price-guide-{cardmarketGame}.json";
    public static string ProductsSingles(int cardmarketGame) => $"cardmarket-products-singles-{cardmarketGame}.json";

    /// <summary>Cardmarket idGame: 1 = Magic, 6 = Pokemon.</summary>
    public const int CardmarketMagic = 1;
    public const int CardmarketPokemon = 6;

    /// <summary>De Cardmarket-games waarvan de downloader de price guide en de productlijst ophaalt.</summary>
    public static readonly IReadOnlyList<int> CardmarketGames = [CardmarketMagic, CardmarketPokemon];

    /// <summary>
    /// Alle bestanden die de downloader beheert, met beide Scryfall-varianten. Andere bestanden in de cache-map,
    /// zoals ebay-token.json, horen niet bij de catalogus.
    /// </summary>
    public static IEnumerable<string> Managed =>
        CardmarketGames.SelectMany(g => new[] { PriceGuide(g), ProductsSingles(g) })
            .Append(TcgdexSets)
            .Append(ScryfallJsonLines)
            .Append(ScryfallJsonArray);
}

/// <summary>Downloadt de publieke catalogus- en prijsbestanden naar de cache-map, als ze ontbreken of te oud zijn.</summary>
public sealed class CatalogDownloader(
    IHttpClientFactory httpClientFactory,
    IOptions<CatalogOptions> catalogOptions,
    IOptions<StorageOptions> storageOptions,
    TimeProvider timeProvider,
    ILogger<CatalogDownloader> logger)
{
    public const string HttpClientName = "catalog";

    private CatalogOptions Options => catalogOptions.Value;
    private string CacheDir => storageOptions.Value.CachePath;

    public bool IsStale(string fileName) => IsStale(Path.Combine(CacheDir, fileName), Options.MaxAge, timeProvider.GetUtcNow());

    public static bool IsStale(string path, TimeSpan maxAge, DateTimeOffset now) =>
        !File.Exists(path) || now - File.GetLastWriteTimeUtc(path) > maxAge;

    /// <summary>Ververst alle verouderde bestanden. Geeft het aantal gedownloade bestanden; een fout bij één bron stopt de rest niet.</summary>
    public async Task<int> DownloadStaleAsync(CancellationToken ct)
    {
        Directory.CreateDirectory(CacheDir);
        var baseUrl = Options.CardmarketBaseUrl.TrimEnd('/');
        var simple = new List<(string File, string Url)>();
        foreach (var game in CatalogFiles.CardmarketGames)
        {
            simple.Add((CatalogFiles.PriceGuide(game), $"{baseUrl}/priceGuide/price_guide_{game}.json"));
            simple.Add((CatalogFiles.ProductsSingles(game), $"{baseUrl}/productList/products_singles_{game}.json"));
        }

        simple.Add((CatalogFiles.TcgdexSets, $"{Options.TcgdexBaseUrl.TrimEnd('/')}/sets"));

        var downloaded = 0;
        foreach (var (file, url) in simple)
        {
            if (IsStale(file) && await TryDownloadAsync(url, file, ct))
            {
                downloaded++;
            }
        }

        if (IsStale(CatalogFiles.ScryfallJsonLines) && IsStale(CatalogFiles.ScryfallJsonArray) && await TryDownloadScryfallAsync(ct))
        {
            downloaded++;
        }

        return downloaded;
    }

    private async Task<bool> TryDownloadScryfallAsync(CancellationToken ct)
    {
        try
        {
            var http = httpClientFactory.CreateClient(HttpClientName);
            await using var stream = await http.GetStreamAsync(Options.ScryfallBulkDataUrl, ct);
            var list = await JsonSerializer.DeserializeAsync<ScryfallBulkListDto>(stream, cancellationToken: ct);
            var entry = list?.Data.FirstOrDefault(d => d.Type == Options.ScryfallBulkType)
                ?? throw new InvalidDataException($"Scryfall bulk-data heeft geen '{Options.ScryfallBulkType}'.");
            if (!string.IsNullOrEmpty(entry.JsonLinesDownloadUri))
            {
                return await TryDownloadAsync(entry.JsonLinesDownloadUri, CatalogFiles.ScryfallJsonLines, ct, otherVariant: CatalogFiles.ScryfallJsonArray);
            }

            if (!string.IsNullOrEmpty(entry.DownloadUri))
            {
                return await TryDownloadAsync(entry.DownloadUri, CatalogFiles.ScryfallJsonArray, ct, otherVariant: CatalogFiles.ScryfallJsonLines);
            }

            throw new InvalidDataException("Scryfall bulk-data geeft geen download-URL.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Scryfall bulk data ophalen mislukt");
            return false;
        }
    }

    private async Task<bool> TryDownloadAsync(string url, string fileName, CancellationToken ct, string? otherVariant = null)
    {
        var path = Path.Combine(CacheDir, fileName);
        var temp = path + ".download";
        try
        {
            logger.LogInformation("Download {Url} → {File}", url, path);
            var http = httpClientFactory.CreateClient(HttpClientName);
            using (var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                response.EnsureSuccessStatusCode();
                await using var body = await response.Content.ReadAsStreamAsync(ct);
                await using var file = File.Create(temp);
                await body.CopyToAsync(file, ct);
            }

            File.Move(temp, path, overwrite: true);
            if (otherVariant is not null)
            {
                File.Delete(Path.Combine(CacheDir, otherVariant));
            }

            logger.LogInformation("Klaar: {File} ({Bytes:N0} bytes)", path, new FileInfo(path).Length);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Download {Url} mislukt; de vorige cache blijft in gebruik", url);
            File.Delete(temp);
            return false;
        }
    }

    private sealed class ScryfallBulkListDto
    {
        [JsonPropertyName("data")] public List<ScryfallBulkEntryDto> Data { get; set; } = [];
    }

    private sealed class ScryfallBulkEntryDto
    {
        [JsonPropertyName("type")] public string? Type { get; set; }
        [JsonPropertyName("download_uri")] public string? DownloadUri { get; set; }
        [JsonPropertyName("jsonl_download_uri")] public string? JsonLinesDownloadUri { get; set; }
    }
}
