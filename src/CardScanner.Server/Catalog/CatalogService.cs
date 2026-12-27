using System.Diagnostics;
using System.Text.Json;
using CardScanner.Core;
using CardScanner.Server.Configuration;
using Microsoft.Extensions.Options;

namespace CardScanner.Server.Catalog;

/// <summary>Een geladen, onveranderlijke stand van de catalogus. Bij verversen wordt hij in één keer vervangen.</summary>
public sealed record CatalogSnapshot(
    MagicIndex Magic,
    PokemonIndex Pokemon,
    IReadOnlyDictionary<int, PriceGuideRow> MagicPrices,
    IReadOnlyDictionary<int, PriceGuideRow> PokemonPrices,
    DateTimeOffset LoadedAt)
{
    public IReadOnlyDictionary<int, PriceGuideRow> PricesFor(Game game) => game == Game.Pokemon ? PokemonPrices : MagicPrices;
}

/// <summary>
/// De kaartcatalogus (Magic via Scryfall, Pokemon via Cardmarket + TCGdex) met de Cardmarket price guides.
/// Houdt alleen compacte indexen in het geheugen; de bronbestanden staan in Storage:CachePath.
/// </summary>
public sealed class CatalogService(
    IOptions<StorageOptions> storageOptions,
    IOptions<CatalogOptions> catalogOptions,
    CatalogDownloader downloader,
    IPokemonCardLookup pokemonLookup,
    TimeProvider timeProvider,
    ILogger<CatalogService> logger)
{
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private volatile CatalogSnapshot? _snapshot;

    // Er staan nieuwe bestanden klaar die nog niet (succesvol) geladen zijn; blijft staan tot een geslaagde LoadAsync.
    private bool _reloadPending = true;

    public CatalogSnapshot? Snapshot => _snapshot;
    public bool IsReady => _snapshot is not null;

    private string CacheDir => storageOptions.Value.CachePath;

    /// <summary>Downloadt verouderde bestanden (als dat aanstaat) en laadt de catalogus opnieuw als er iets nieuws is of nog niets geladen is.</summary>
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        await _refreshLock.WaitAsync(ct);
        try
        {
            var downloaded = catalogOptions.Value.DownloadEnabled ? await downloader.DownloadStaleAsync(ct) : 0;
            _reloadPending |= downloaded > 0;
            if (_reloadPending)
            {
                await LoadAsync(ct);
                _reloadPending = false;
            }
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    /// <summary>Leest de cachebestanden in. Een ontbrekend bestand levert een lege index op (en een waarschuwing).</summary>
    public async Task LoadAsync(CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();

        var scryfall = new[] { CatalogFiles.ScryfallJsonLines, CatalogFiles.ScryfallJsonArray }
            .Select(f => Path.Combine(CacheDir, f))
            .Where(File.Exists)
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();
        var magicCards = new List<MagicCard>();
        if (scryfall is not null)
        {
            await foreach (var card in CatalogFileReader.ReadScryfallAsync(scryfall, ct))
            {
                magicCards.Add(card);
            }
        }
        else
        {
            logger.LogWarning("Geen Scryfall-bestand in {Dir}", CacheDir);
        }

        var magic = new MagicIndex(magicCards);
        magicCards = null;

        var products = await ReadOrEmpty(CatalogFiles.ProductsSingles(CatalogFiles.CardmarketPokemon), CatalogFileReader.ReadProductsAsync, ct);
        var sets = await ReadOrEmpty(CatalogFiles.TcgdexSets, CatalogFileReader.ReadTcgdexSetsAsync, ct);
        var aliases = new Dictionary<string, string>(PokemonSetAliases.BuiltIn, StringComparer.OrdinalIgnoreCase);
        foreach (var (alias, setId) in catalogOptions.Value.PokemonSetAliases)
        {
            aliases[alias] = setId;
        }

        var pokemon = new PokemonIndex(products, sets, aliases);

        var magicPrices = await ReadOrEmpty(CatalogFiles.PriceGuide(CatalogFiles.CardmarketMagic), CatalogFileReader.ReadPriceGuideAsync, ct);
        var pokemonPrices = await ReadOrEmpty(CatalogFiles.PriceGuide(CatalogFiles.CardmarketPokemon), CatalogFileReader.ReadPriceGuideAsync, ct);

        _snapshot = new CatalogSnapshot(magic, pokemon, magicPrices, pokemonPrices, timeProvider.GetUtcNow());
        logger.LogInformation(
            "Catalogus geladen in {Ms} ms: {Magic:N0} Magic-printings, {Products:N0} Pokemon-producten, {Sets} Pokemon-sets, prijzen {MagicPrices:N0} Magic / {PokemonPrices:N0} Pokemon",
            sw.ElapsedMilliseconds, magic.Count, pokemon.ProductCount, pokemon.SetCount, magicPrices.Count, pokemonPrices.Count);
    }

    private async Task<T> ReadOrEmpty<T>(string fileName, Func<string, CancellationToken, Task<T>> read, CancellationToken ct)
        where T : new()
    {
        var path = Path.Combine(CacheDir, fileName);
        if (!File.Exists(path))
        {
            logger.LogWarning("Cachebestand ontbreekt: {Path}", path);
            return new T();
        }

        return await read(path, ct);
    }

    private CatalogSnapshot RequireSnapshot() =>
        _snapshot ?? throw new CatalogNotReadyException();

    /// <summary>Kandidaten (printings) voor een herkende kaart, beste eerst.</summary>
    public async Task<List<CardCandidate>> MatchAsync(CardQuery query, CancellationToken ct = default)
    {
        var snapshot = RequireSnapshot();
        return query.Game switch
        {
            Game.Pokemon => await snapshot.Pokemon.MatchAsync(query, pokemonLookup, ct),
            _ => snapshot.Magic.Match(query),
        };
    }

    /// <summary>Zoeken op naam: printings met prijzen, voor <c>GET /api/cards/search</c>.</summary>
    public List<CardSearchResult> Search(Game game, string query, int limit = 50)
    {
        var snapshot = RequireSnapshot();
        var candidates = game switch
        {
            Game.Pokemon => snapshot.Pokemon.Search(query, limit).Select(p => snapshot.Pokemon.ToCandidate(p, 0)),
            _ => snapshot.Magic.Search(query, limit).Select(c => MagicIndex.ToCandidate(c, 0)),
        };
        var prices = snapshot.PricesFor(game);
        return candidates
            .Select(c => new CardSearchResult
            {
                Card = c,
                Prices = c.IdProduct is int id && prices.TryGetValue(id, out var row) ? row.ToPriceInfo() : null,
            })
            .ToList();
    }

    /// <summary>
    /// Leert voor zoveel mogelijk Pokemon-sets welke Cardmarket-expansion erbij hoort, zodat kandidaten op naam (en
    /// zoekresultaten) een setnaam krijgen. Eerst uit de TCGdex-schijfcache, dan per onbekende set de eerste paar kaarten
    /// bij TCGdex (één keer; daarna staan ze in de cache). Geeft het aantal sets waarvan de expansion bekend is.
    /// </summary>
    public async Task<int> LearnPokemonExpansionsAsync(CancellationToken ct = default)
    {
        if (_snapshot?.Pokemon is not { } index)
        {
            return 0;
        }

        var dir = Path.Combine(CacheDir, "tcgdex", "cards");
        if (Directory.Exists(dir))
        {
            foreach (var file in Directory.EnumerateFiles(dir, "*.json"))
            {
                try
                {
                    await using var stream = File.OpenRead(file);
                    if (await JsonSerializer.DeserializeAsync<PokemonCardInfo>(stream, CacheJson, ct) is { } card)
                    {
                        index.TryLearn(card);
                    }
                }
                catch (Exception ex) when (ex is JsonException or IOException)
                {
                    logger.LogDebug(ex, "TCGdex-cache {File} overgeslagen", file);
                }
            }
        }

        foreach (var set in index.Sets.Where(s => !index.KnowsExpansion(s.Id)).ToList())
        {
            foreach (var number in LearnNumbers)
            {
                ct.ThrowIfCancellationRequested();
                if (await pokemonLookup.GetCardAsync(set.Id, number, ct) is { } card && index.TryLearn(card))
                {
                    break;
                }
            }
        }

        var known = index.Sets.Count(s => index.KnowsExpansion(s.Id));
        logger.LogInformation("Pokemon: van {Known} van de {Total} sets is de Cardmarket-expansion bekend", known, index.Sets.Count);
        return known;
    }

    private static readonly JsonSerializerOptions CacheJson = new(JsonSerializerDefaults.Web);
    private static readonly string[] LearnNumbers = ["1", "2", "3"];

    /// <summary>De price-guide-regel voor een product, of null.</summary>
    public PriceGuideRow? GetPriceRow(Game game, int idProduct) =>
        _snapshot?.PricesFor(game).TryGetValue(idProduct, out var row) == true ? row : null;
}

/// <summary>De catalogus is nog niet geladen (de eerste download loopt nog).</summary>
public sealed class CatalogNotReadyException() : InvalidOperationException("De kaartcatalogus wordt nog geladen; probeer het zo opnieuw.");
