using CardScanner.Core;
using CardScanner.Server.Catalog;
using CardScanner.Server.Pricing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CardScanner.Tests.Catalog;

public sealed class CatalogServiceTests : IDisposable
{
    private readonly string _cache = Directory.CreateTempSubdirectory("cardscanner-cache-").FullName;

    public void Dispose() => Directory.Delete(_cache, recursive: true);

    private ServiceProvider BuildServices(Dictionary<string, string?>? extra = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Storage:CachePath"] = _cache,
            ["Catalog:DownloadEnabled"] = "false",
        };
        foreach (var (k, v) in extra ?? [])
        {
            settings[k] = v;
        }

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection().AddLogging().AddCardCatalog(configuration, addRefreshService: false);
        services.Replace(ServiceDescriptor.Singleton<IPokemonCardLookup>(new PokemonIndexTests.FakeLookup
        {
            ["neo1-69"] = new PokemonCardInfo("neo1", "69", "Onix", 274469, "https://assets/neo1/69/high.png", ["Screech", "Rage"]),
        }));
        return services.BuildServiceProvider();
    }

    private void WriteFixtures()
    {
        CatalogFileReaderTests.WriteGzip(
            Path.Combine(_cache, CatalogFiles.ScryfallJsonLines),
            string.Join('\n', CatalogFileReaderTests.BoltLine, CatalogFileReaderTests.DelverLine));
        File.WriteAllText(Path.Combine(_cache, CatalogFiles.PriceGuide(1)), CatalogFileReaderTests.MagicPriceGuide);
        File.WriteAllText(Path.Combine(_cache, CatalogFiles.PriceGuide(6)), CatalogFileReaderTests.PokemonPriceGuide);
        File.WriteAllText(Path.Combine(_cache, CatalogFiles.ProductsSingles(6)), CatalogFileReaderTests.PokemonProducts);
        File.WriteAllText(Path.Combine(_cache, CatalogFiles.TcgdexSets), CatalogFileReaderTests.TcgdexSets);
    }

    [Fact]
    public async Task Not_ready_until_loaded()
    {
        using var sp = BuildServices();
        var catalog = sp.GetRequiredService<CatalogService>();

        Assert.False(catalog.IsReady);
        Assert.Throws<CatalogNotReadyException>(() => catalog.Search(Game.Magic, "bolt"));
        await Assert.ThrowsAsync<CatalogNotReadyException>(() => catalog.MatchAsync(new CardQuery(Game.Magic, "bolt")));
        Assert.Null(sp.GetRequiredService<PriceService>().GetPrices(Game.Magic, 21192));
    }

    [Fact]
    public async Task Missing_cache_files_give_an_empty_but_ready_catalog()
    {
        using var sp = BuildServices();
        var catalog = sp.GetRequiredService<CatalogService>();

        await catalog.RefreshAsync();

        Assert.True(catalog.IsReady);
        Assert.Empty(catalog.Search(Game.Magic, "bolt"));
        Assert.Empty(await catalog.MatchAsync(new CardQuery(Game.Pokemon, "Onix", null, "Neo Genesis", "69")));
    }

    [Fact]
    public async Task Loads_fixtures_and_matches_magic_with_prices()
    {
        WriteFixtures();
        using var sp = BuildServices();
        var catalog = sp.GetRequiredService<CatalogService>();
        var prices = sp.GetRequiredService<PriceService>();
        await catalog.RefreshAsync();

        var bolt = Assert.Single(await catalog.MatchAsync(new CardQuery(Game.Magic, "Lightning Bolt", "M10", null, "146")));
        Assert.Equal(21192, bolt.IdProduct);

        var info = prices.GetPrices(Game.Magic, 21192)!;
        Assert.Equal(1.34m, info.Trend);
        Assert.Equal(1.34m, prices.Suggest(Game.Magic, 21192, Condition.NM, Language.English, foil: false, firstEdition: false));
        Assert.Equal(4.87m, prices.Suggest(Game.Magic, 21192, Condition.EX, Language.English, foil: true, firstEdition: false)); // 5,73 × 0,85 = 4,8705
        Assert.Null(prices.Suggest(Game.Magic, 999, Condition.NM, Language.English, false, false));
        Assert.Null(prices.GetPrices(Game.Pokemon, 21192)); // andere game, andere price guide
    }

    [Fact]
    public async Task Loads_fixtures_and_matches_pokemon_with_prices()
    {
        WriteFixtures();
        using var sp = BuildServices(new() { ["Pricing:FirstEditionFactor"] = "2" });
        var catalog = sp.GetRequiredService<CatalogService>();
        var prices = sp.GetRequiredService<PriceService>();
        await catalog.RefreshAsync();

        var recognition = new RecognitionResult
        {
            Game = Game.Pokemon, Name = "Onix", SetName = "Neo Genesis", CollectorNumber = "69/111",
            Condition = Condition.NM, IsFirstEdition = true,
        };
        var onix = Assert.Single(await catalog.MatchAsync(CardQuery.From(recognition)));
        Assert.Equal(274469, onix.IdProduct);

        var info = prices.GetPrices(Game.Pokemon, 274469)!;
        Assert.Equal(1.09m, info.Trend);
        Assert.Equal(2.18m, prices.Suggest(info, recognition)); // 1,09 × 2 (1st Edition)

        recognition.IsFirstEdition = false;
        recognition.IsReverseHolo = true;
        Assert.Equal(1.23m, prices.Suggest(info, recognition)); // reverse holo → "-holo"-trend
    }

    [Fact]
    public async Task Learns_pokemon_expansions_from_the_tcgdex_cache_so_search_results_show_the_set()
    {
        WriteFixtures();
        var cards = Directory.CreateDirectory(Path.Combine(_cache, "tcgdex", "cards")).FullName;
        File.WriteAllText(Path.Combine(cards, "neo1-81.json"),
            """{"setId":"neo1","localId":"81","name":"Totodile","idProduct":274481,"imageUrl":null,"moves":["Leer","Fury Swipes"]}""");
        File.WriteAllText(Path.Combine(cards, "kapot.json"), "{kapot");
        using var sp = BuildServices();
        var catalog = sp.GetRequiredService<CatalogService>();
        await catalog.RefreshAsync();
        Assert.Null(Assert.Single(catalog.Search(Game.Pokemon, "Totodile")).Card.SetName); // nog niet geleerd

        var known = await catalog.LearnPokemonExpansionsAsync();

        Assert.Equal(1, known); // neo1 uit de cache; base1 onbekend (geen download in de test)
        var totodile = Assert.Single(catalog.Search(Game.Pokemon, "Totodile")).Card;
        Assert.Equal("Neo Genesis", totodile.SetName);
        Assert.Equal("neo1", totodile.SetCode);
    }

    [Fact]
    public async Task Search_returns_printings_with_prices()
    {
        WriteFixtures();
        using var sp = BuildServices();
        var catalog = sp.GetRequiredService<CatalogService>();
        await catalog.RefreshAsync();

        var magic = Assert.Single(catalog.Search(Game.Magic, "bolt"));
        Assert.Equal("Lightning Bolt", magic.Card.Name);
        Assert.Equal(1.34m, magic.Prices?.Trend);

        var pokemon = catalog.Search(Game.Pokemon, "onix");
        Assert.Equal(274469, Assert.Single(pokemon).Card.IdProduct);
        Assert.Equal(1.09m, pokemon[0].Prices?.Trend);

        var noPrice = Assert.Single(catalog.Search(Game.Pokemon, "totodile"));
        Assert.Null(noPrice.Prices);
    }

    [Fact]
    public async Task Refresh_without_new_downloads_keeps_snapshot()
    {
        WriteFixtures();
        using var sp = BuildServices();
        var catalog = sp.GetRequiredService<CatalogService>();
        await catalog.RefreshAsync();
        var first = catalog.Snapshot;

        await catalog.RefreshAsync();

        Assert.Same(first, catalog.Snapshot);
    }

    [Fact]
    public void Staleness_uses_file_age()
    {
        var path = Path.Combine(_cache, "x.json");
        var now = DateTimeOffset.UtcNow;
        Assert.True(CatalogDownloader.IsStale(path, TimeSpan.FromHours(24), now));

        File.WriteAllText(path, "{}");
        File.SetLastWriteTimeUtc(path, now.UtcDateTime.AddHours(-23));
        Assert.False(CatalogDownloader.IsStale(path, TimeSpan.FromHours(24), now));

        File.SetLastWriteTimeUtc(path, now.UtcDateTime.AddHours(-25));
        Assert.True(CatalogDownloader.IsStale(path, TimeSpan.FromHours(24), now));
    }

    [Fact]
    public async Task Failed_load_is_retried_on_next_refresh()
    {
        WriteFixtures();
        var priceGuide = Path.Combine(_cache, CatalogFiles.PriceGuide(1));
        File.WriteAllText(priceGuide, "{ kapot");
        using var sp = BuildServices();
        var catalog = sp.GetRequiredService<CatalogService>();

        await Assert.ThrowsAnyAsync<System.Text.Json.JsonException>(() => catalog.RefreshAsync());
        Assert.False(catalog.IsReady);

        File.WriteAllText(priceGuide, CatalogFileReaderTests.MagicPriceGuide);
        await catalog.RefreshAsync();

        Assert.True(catalog.IsReady);
        Assert.Equal(1.34m, sp.GetRequiredService<PriceService>().GetPrices(Game.Magic, 21192)?.Trend);
    }

    [Fact]
    public async Task Pokemon_regular_holo_uses_regular_prices_magic_foil_uses_foil()
    {
        WriteFixtures();
        using var sp = BuildServices();
        await sp.GetRequiredService<CatalogService>().RefreshAsync();
        var prices = sp.GetRequiredService<PriceService>();
        var onix = prices.GetPrices(Game.Pokemon, 274469)!;
        var bolt = prices.GetPrices(Game.Magic, 21192)!;

        Assert.Equal(1.09m, prices.Suggest(onix, new RecognitionResult { Game = Game.Pokemon, IsFoil = true }));
        Assert.Equal(1.23m, prices.Suggest(onix, new RecognitionResult { Game = Game.Pokemon, IsReverseHolo = true }));
        Assert.Equal(5.73m, prices.Suggest(bolt, new RecognitionResult { Game = Game.Magic, IsFoil = true }));
        Assert.Equal(1.34m, prices.Suggest(bolt, new RecognitionResult { Game = Game.Magic, IsReverseHolo = true }));
    }
}
