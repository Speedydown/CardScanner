using CardScanner.Core;
using CardScanner.Server.Catalog;
using CardScanner.Server.Configuration;
using CardScanner.Server.Data;
using CardScanner.Server.Pricing;
using CardScanner.Server.Recognition;
using CardScanner.Server.Scanning;
using CardScanner.Tests.Catalog;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace CardScanner.Tests.Scanning;

/// <summary>
/// De scanflow op serviceniveau: een gemockte <see cref="ICardRecognizer"/> (NSubstitute), de catalogus uit de
/// in-memory fixtures en SQLite in-memory. Geen netwerk, geen Claude.
/// </summary>
public sealed class ScanServiceTests : IAsyncLifetime
{
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01];

    private readonly string _root = Directory.CreateTempSubdirectory("cardscanner-scan-").FullName;
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly ICardRecognizer _recognizer = Substitute.For<ICardRecognizer>();
    private ServiceProvider _services = null!;
    private CardScannerDbContext _db = null!;

    private string Cache => Path.Combine(_root, "cache");
    private string Photos => Path.Combine(_root, "photos");

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(Cache);
        CatalogFileReaderTests.WriteGzip(
            Path.Combine(Cache, CatalogFiles.ScryfallJsonLines),
            string.Join('\n', CatalogFileReaderTests.BoltLine, CatalogFileReaderTests.DelverLine));
        File.WriteAllText(Path.Combine(Cache, CatalogFiles.PriceGuide(1)), CatalogFileReaderTests.MagicPriceGuide);
        File.WriteAllText(Path.Combine(Cache, CatalogFiles.PriceGuide(6)), CatalogFileReaderTests.PokemonPriceGuide);
        File.WriteAllText(Path.Combine(Cache, CatalogFiles.ProductsSingles(6)), CatalogFileReaderTests.PokemonProducts);
        File.WriteAllText(Path.Combine(Cache, CatalogFiles.TcgdexSets), CatalogFileReaderTests.TcgdexSets);

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Storage:CachePath"] = Cache,
                ["Storage:PhotoPath"] = Photos,
                ["Catalog:DownloadEnabled"] = "false",
            })
            .Build();
        var services = new ServiceCollection().AddLogging().AddCardCatalog(configuration, addRefreshService: false);
        services.Replace(ServiceDescriptor.Singleton<IPokemonCardLookup>(new PokemonIndexTests.FakeLookup
        {
            ["neo1-69"] = new PokemonCardInfo("neo1", "69", "Onix", 274469, "https://assets/neo1/69/high.png", ["Screech", "Rage"]),
        }));
        _services = services.BuildServiceProvider();

        await _connection.OpenAsync();
        _db = new CardScannerDbContext(new DbContextOptionsBuilder<CardScannerDbContext>().UseSqlite(_connection).Options);
        await _db.Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
        await _services.DisposeAsync();
        Directory.Delete(_root, recursive: true);
    }

    private async Task<ScanService> CreateServiceAsync(bool loadCatalog = true)
    {
        var catalog = _services.GetRequiredService<CatalogService>();
        if (loadCatalog)
        {
            await catalog.RefreshAsync();
        }

        return new ScanService(
            _db,
            new PhotoStore(_services.GetRequiredService<IOptions<StorageOptions>>()),
            _recognizer,
            catalog,
            _services.GetRequiredService<PriceService>(),
            TimeProvider.System,
            NullLogger<ScanService>.Instance);
    }

    [Fact]
    public async Task Magic_recognition_becomes_scan_result_with_candidate_and_suggested_price()
    {
        _recognizer.RecognizeAsync(Arg.Any<byte[]>(), Arg.Any<byte[]?>(), Arg.Any<CancellationToken>())
            .Returns(new RecognitionResult
            {
                Game = Game.Magic, Name = "Lightning Bolt", SetCode = "m10", CollectorNumber = "146",
                Language = Language.English, Condition = Condition.EX, Confidence = 0.9, RawJson = """{"name":"Lightning Bolt"}""",
            });
        var service = await CreateServiceAsync();

        var result = await service.ScanAsync(Jpeg, back: null, gameHint: null, CancellationToken.None);

        Assert.Equal("Lightning Bolt", result.Recognition!.Name);
        Assert.Equal(21192, result.SelectedCandidate?.IdProduct);
        Assert.Contains(result.Candidates, c => c.IdProduct == 21192);
        Assert.Equal(1.34m, result.Prices?.Trend);
        Assert.Equal(1.14m, result.SuggestedPrice); // 1,34 × 0,85 = 1,139
        Assert.Single(result.PhotoUrls);

        await _recognizer.Received(1).RecognizeAsync(Jpeg, null, Arg.Any<CancellationToken>());
        var scan = await _db.Scans.AsNoTracking().SingleAsync();
        Assert.Equal(result.ScanId, scan.Id);
        Assert.Equal(21192, scan.SelectedIdProduct);
        Assert.Equal("""{"name":"Lightning Bolt"}""", scan.RawClaudeJson);
        Assert.True(File.Exists(scan.FrontPhotoPath));
    }

    [Fact]
    public async Task Pokemon_first_edition_uses_the_matched_product_and_passes_the_back_photo()
    {
        _recognizer.RecognizeAsync(Arg.Any<byte[]>(), Arg.Any<byte[]?>(), Arg.Any<CancellationToken>())
            .Returns(new RecognitionResult
            {
                Game = Game.Pokemon, Name = "Onix", SetName = "Neo Genesis", CollectorNumber = "69/111",
                Condition = Condition.NM, IsFirstEdition = true,
            });
        var service = await CreateServiceAsync();

        var result = await service.ScanAsync(Jpeg, Jpeg, Game.Pokemon, CancellationToken.None);

        Assert.Equal(274469, result.SelectedCandidate?.IdProduct);
        Assert.Equal(1.09m, result.SuggestedPrice); // standaard 1st Edition-factor 1,0
        Assert.Equal(2, result.PhotoUrls.Count);
        await _recognizer.Received(1).RecognizeAsync(Jpeg, Jpeg, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Game_hint_overrides_the_recognizer()
    {
        _recognizer.RecognizeAsync(Arg.Any<byte[]>(), Arg.Any<byte[]?>(), Arg.Any<CancellationToken>())
            .Returns(new RecognitionResult { Game = Game.Magic, Name = "Onix", SetName = "Neo Genesis", CollectorNumber = "69/111", Condition = Condition.NM });
        var service = await CreateServiceAsync();

        var result = await service.ScanAsync(Jpeg, null, Game.Pokemon, CancellationToken.None);

        Assert.Equal(Game.Pokemon, result.Recognition!.Game);
        Assert.Equal(274469, result.SelectedCandidate?.IdProduct);
    }

    [Fact]
    public async Task Without_catalog_the_recognition_is_returned_without_price()
    {
        _recognizer.RecognizeAsync(Arg.Any<byte[]>(), Arg.Any<byte[]?>(), Arg.Any<CancellationToken>())
            .Returns(new RecognitionResult { Game = Game.Magic, Name = "Lightning Bolt", Condition = Condition.NM });
        var service = await CreateServiceAsync(loadCatalog: false);

        var result = await service.ScanAsync(Jpeg, null, null, CancellationToken.None);

        Assert.Empty(result.Candidates);
        Assert.Null(result.SelectedCandidate);
        Assert.Null(result.SuggestedPrice);
    }

    [Fact]
    public async Task Recognizer_failure_throws_with_scan_id_and_keeps_the_scan()
    {
        _recognizer.RecognizeAsync(Arg.Any<byte[]>(), Arg.Any<byte[]?>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new ClaudeResponseException("Het antwoord van Claude bevat geen geldig JSON-object.", "sorry"));
        var service = await CreateServiceAsync();

        var ex = await Assert.ThrowsAsync<ScanRecognitionFailedException>(() => service.ScanAsync(Jpeg, null, null, CancellationToken.None));

        Assert.IsType<ClaudeResponseException>(ex.InnerException);
        var scan = await _db.Scans.AsNoTracking().SingleAsync();
        Assert.Equal(ex.ScanId, scan.Id);
        Assert.Null(scan.SelectedIdProduct);
    }
}
