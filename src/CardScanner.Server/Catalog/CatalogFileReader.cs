using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CardScanner.Server.Catalog;

/// <summary>
/// Leest de gecachte catalogusbestanden streaming in en zet ze om naar compacte records.
/// Velden die niet in de DTO's staan, slaat System.Text.Json over; het volledige bestand komt nooit als string in het geheugen.
/// </summary>
public static class CatalogFileReader
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = false };

    /// <summary>
    /// Scryfall bulk data: gzip-JSONL (één kaart per regel, het huidige formaat van <c>jsonl_download_uri</c>), JSONL of een
    /// JSON-array (het oude <c>download_uri</c>-formaat). Het formaat wordt aan de inhoud herkend, niet aan de extensie.
    /// Digitale (Arena/MTGO-only) printings vallen weg.
    /// </summary>
    public static async IAsyncEnumerable<MagicCard> ReadScryfallAsync(string path, [EnumeratorCancellation] CancellationToken ct = default)
    {
        await using var file = File.OpenRead(path);
        var magic = new byte[2];
        var isGzip = await file.ReadAtLeastAsync(magic, 2, throwOnEndOfStream: false, ct) == 2 && magic[0] == 0x1F && magic[1] == 0x8B;
        file.Position = 0;
        Stream stream = isGzip ? new GZipStream(file, CompressionMode.Decompress) : file;
        await using var _ = stream;

        // Buffered, zodat we het eerste teken kunnen bekijken: '[' = JSON-array, anders JSON Lines.
        var buffered = new BufferedStream(stream, 1 << 16);
        int first;
        do
        {
            first = buffered.ReadByte();
        }
        while (first is ' ' or '\r' or '\n' or '\t' or 0xEF or 0xBB or 0xBF);

        if (first < 0)
        {
            yield break;
        }

        var rest = new PrefixedStream((byte)first, buffered);
        if (first == '[')
        {
            await foreach (var dto in JsonSerializer.DeserializeAsyncEnumerable<ScryfallCardDto>(rest, JsonOptions, ct))
            {
                if (ToMagicCard(dto) is { } card)
                {
                    yield return card;
                }
            }

            yield break;
        }

        using var reader = new StreamReader(rest);
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            ScryfallCardDto? dto;
            try
            {
                dto = JsonSerializer.Deserialize<ScryfallCardDto>(line, JsonOptions);
            }
            catch (JsonException)
            {
                continue; // één kapotte regel mag de hele catalogus niet tegenhouden
            }

            if (ToMagicCard(dto) is { } card)
            {
                yield return card;
            }
        }
    }


    internal static MagicCard? ToMagicCard(ScryfallCardDto? dto)
    {
        if (dto is null || dto.Digital || string.IsNullOrEmpty(dto.Name) || string.IsNullOrEmpty(dto.Set))
        {
            return null;
        }

        var image = dto.ImageUris?.Normal ?? dto.CardFaces?.FirstOrDefault()?.ImageUris?.Normal;
        DateOnly? released = DateOnly.TryParse(dto.ReleasedAt, out var d) ? d : null;
        var artist = dto.Artist ?? dto.CardFaces?.FirstOrDefault()?.Artist;
        return new MagicCard(
            dto.Name,
            string.Intern(dto.Set.ToLowerInvariant()),
            string.Intern(dto.SetName ?? dto.Set),
            dto.CollectorNumber ?? "",
            dto.CardmarketId,
            image,
            released,
            string.Intern(dto.Lang ?? "en"),
            artist is null ? null : string.Intern(artist),
            dto.BorderColor is null ? null : string.Intern(dto.BorderColor));
    }

    /// <summary>Cardmarket price guide: <c>{ "version", "createdAt", "priceGuides": [ ... ] }</c>.</summary>
    public static async Task<Dictionary<int, PriceGuideRow>> ReadPriceGuideAsync(string path, CancellationToken ct = default)
    {
        await using var stream = File.OpenRead(path);
        var file = await JsonSerializer.DeserializeAsync<PriceGuideFileDto>(stream, JsonOptions, ct)
            ?? throw new InvalidDataException($"Lege price guide: {path}");
        var result = new Dictionary<int, PriceGuideRow>(file.PriceGuides.Count);
        foreach (var p in file.PriceGuides)
        {
            result[p.IdProduct] = new PriceGuideRow(
                p.Trend, p.Low, p.Avg1, p.Avg7, p.Avg30,
                p.TrendFoil ?? p.TrendHolo,
                p.LowFoil ?? p.LowHolo,
                p.Avg30Foil ?? p.Avg30Holo);
        }

        return result;
    }

    /// <summary>Cardmarket productlijst: <c>{ "version", "createdAt", "products": [ ... ] }</c>.</summary>
    public static async Task<List<CardmarketProduct>> ReadProductsAsync(string path, CancellationToken ct = default)
    {
        await using var stream = File.OpenRead(path);
        var file = await JsonSerializer.DeserializeAsync<ProductFileDto>(stream, JsonOptions, ct)
            ?? throw new InvalidDataException($"Lege productlijst: {path}");
        return file.Products.Select(p => new CardmarketProduct(p.IdProduct, p.Name ?? "", p.IdExpansion)).ToList();
    }

    /// <summary>TCGdex <c>/sets</c>: <c>[ { "id", "name", "cardCount": { "official", "total" } } ]</c>.</summary>
    public static async Task<List<PokemonSet>> ReadTcgdexSetsAsync(string path, CancellationToken ct = default)
    {
        await using var stream = File.OpenRead(path);
        var sets = await JsonSerializer.DeserializeAsync<List<TcgdexSetDto>>(stream, JsonOptions, ct) ?? [];
        return sets.Where(s => !string.IsNullOrEmpty(s.Id))
            .Select(s => new PokemonSet(s.Id!, s.Name ?? s.Id!, s.CardCount?.Official))
            .ToList();
    }

    internal sealed class ScryfallCardDto
    {
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("lang")] public string? Lang { get; set; }
        [JsonPropertyName("set")] public string? Set { get; set; }
        [JsonPropertyName("set_name")] public string? SetName { get; set; }
        [JsonPropertyName("collector_number")] public string? CollectorNumber { get; set; }
        [JsonPropertyName("cardmarket_id")] public int? CardmarketId { get; set; }
        [JsonPropertyName("released_at")] public string? ReleasedAt { get; set; }
        [JsonPropertyName("digital")] public bool Digital { get; set; }
        [JsonPropertyName("border_color")] public string? BorderColor { get; set; }
        [JsonPropertyName("artist")] public string? Artist { get; set; }
        [JsonPropertyName("image_uris")] public ScryfallImageUrisDto? ImageUris { get; set; }
        [JsonPropertyName("card_faces")] public List<ScryfallFaceDto>? CardFaces { get; set; }
    }

    internal sealed class ScryfallFaceDto
    {
        [JsonPropertyName("image_uris")] public ScryfallImageUrisDto? ImageUris { get; set; }
        [JsonPropertyName("artist")] public string? Artist { get; set; }
    }

    internal sealed class ScryfallImageUrisDto
    {
        [JsonPropertyName("normal")] public string? Normal { get; set; }
    }

    private sealed class PriceGuideFileDto
    {
        [JsonPropertyName("priceGuides")] public List<PriceGuideDto> PriceGuides { get; set; } = [];
    }

    private sealed class PriceGuideDto
    {
        [JsonPropertyName("idProduct")] public int IdProduct { get; set; }
        [JsonPropertyName("trend")] public decimal? Trend { get; set; }
        [JsonPropertyName("low")] public decimal? Low { get; set; }
        [JsonPropertyName("avg1")] public decimal? Avg1 { get; set; }
        [JsonPropertyName("avg7")] public decimal? Avg7 { get; set; }
        [JsonPropertyName("avg30")] public decimal? Avg30 { get; set; }
        [JsonPropertyName("trend-foil")] public decimal? TrendFoil { get; set; }
        [JsonPropertyName("low-foil")] public decimal? LowFoil { get; set; }
        [JsonPropertyName("avg30-foil")] public decimal? Avg30Foil { get; set; }
        [JsonPropertyName("trend-holo")] public decimal? TrendHolo { get; set; }
        [JsonPropertyName("low-holo")] public decimal? LowHolo { get; set; }
        [JsonPropertyName("avg30-holo")] public decimal? Avg30Holo { get; set; }
    }

    private sealed class ProductFileDto
    {
        [JsonPropertyName("products")] public List<ProductDto> Products { get; set; } = [];
    }

    private sealed class ProductDto
    {
        [JsonPropertyName("idProduct")] public int IdProduct { get; set; }
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("idExpansion")] public int IdExpansion { get; set; }
    }

    private sealed class TcgdexSetDto
    {
        [JsonPropertyName("id")] public string? Id { get; set; }
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("cardCount")] public TcgdexCardCountDto? CardCount { get; set; }
    }

    private sealed class TcgdexCardCountDto
    {
        [JsonPropertyName("official")] public int? Official { get; set; }
    }
}

/// <summary>Een stream die één al gelezen byte terugzet vóór de rest (alleen lezen).</summary>
internal sealed class PrefixedStream(byte prefix, Stream inner) : Stream
{
    private bool _prefixPending = true;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        if (buffer.IsEmpty)
        {
            return 0;
        }

        if (_prefixPending)
        {
            _prefixPending = false;
            buffer[0] = prefix;
            return 1;
        }

        return inner.Read(buffer);
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
    {
        if (buffer.IsEmpty)
        {
            return 0;
        }

        if (_prefixPending)
        {
            _prefixPending = false;
            buffer.Span[0] = prefix;
            return 1;
        }

        return await inner.ReadAsync(buffer, ct);
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) =>
        ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();

    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
