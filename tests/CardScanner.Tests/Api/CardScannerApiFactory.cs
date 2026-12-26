using System.Net;
using CardScanner.Core;
using CardScanner.Server.Catalog;
using CardScanner.Server.Data;
using CardScanner.Server.Recognition;
using CardScanner.Tests.Catalog;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace CardScanner.Tests.Api;

/// <summary>
/// De echte server (Program) in-process, met SQLite in-memory i.p.v. MySQL, een nep-recognizer, een tijdelijke
/// foto- en cachemap met de catalogus-fixtures, en een instelbaar client-IP (voor het netwerkfilter).
/// </summary>
public sealed class CardScannerApiFactory : WebApplicationFactory<Program>
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    public string Root { get; } = Directory.CreateTempSubdirectory("cardscanner-api-").FullName;
    public string PhotoPath => Path.Combine(Root, "photos");
    public string CachePath => Path.Combine(Root, "cache");

    /// <summary>Het IP waarmee verzoeken binnenkomen; standaard een LAN-adres.</summary>
    public IPAddress RemoteIp { get; set; } = IPAddress.Parse("192.168.1.20");

    public FakeRecognizer Recognizer { get; } = new();

    public CardScannerApiFactory()
    {
        _connection.Open();
        Directory.CreateDirectory(CachePath);
        File.WriteAllText(Path.Combine(CachePath, CatalogFiles.PriceGuide(1)), CatalogFileReaderTests.MagicPriceGuide);
        File.WriteAllText(Path.Combine(CachePath, CatalogFiles.PriceGuide(6)), CatalogFileReaderTests.PokemonPriceGuide);
        CatalogFileReaderTests.WriteGzip(
            Path.Combine(CachePath, CatalogFiles.ScryfallJsonLines),
            string.Join('\n', CatalogFileReaderTests.BoltLine, CatalogFileReaderTests.DelverLine));
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        // Waarden die Program al tijdens het opbouwen leest.
        builder.UseSetting("ConnectionStrings:CardScanner", "Server=test;Database=test;User=test;Password=test");
        builder.UseSetting("Database:MigrateOnStartup", "false");
        builder.UseSetting("Logs:Path", Path.Combine(Root, "logs"));
        builder.UseSetting("Storage:PhotoPath", PhotoPath);
        builder.UseSetting("Storage:CachePath", CachePath);
        builder.UseSetting("Catalog:DownloadEnabled", "false");

        builder.ConfigureServices(services =>
        {
            services.RemoveAll<DbContextOptions<CardScannerDbContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<CardScannerDbContext>>();
            services.AddDbContext<CardScannerDbContext>(o => o.UseSqlite(_connection));

            // Geen downloads of achtergrondtaak in de tests; de catalogus laden we zelf.
            var refresh = services.Single(d => d.ImplementationType == typeof(CatalogRefreshService));
            services.Remove(refresh);

            services.RemoveAll<ICardRecognizer>();
            services.AddSingleton<ICardRecognizer>(Recognizer);
            services.AddSingleton<IStartupFilter>(new RemoteIpStartupFilter(() => RemoteIp));
        });
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        var host = base.CreateHost(builder);
        using var scope = host.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<CardScannerDbContext>().Database.EnsureCreated();
        return host;
    }

    public Task LoadCatalogAsync() => Services.GetRequiredService<CatalogService>().LoadAsync();

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            _connection.Dispose();
            try
            {
                Directory.Delete(Root, recursive: true);
            }
            catch (IOException)
            {
                // Logbestand kan nog even open zijn; het is een tijdelijke map.
            }
        }
    }

    private sealed class RemoteIpStartupFilter(Func<IPAddress> remoteIp) : IStartupFilter
    {
        public Action<Microsoft.AspNetCore.Builder.IApplicationBuilder> Configure(Action<Microsoft.AspNetCore.Builder.IApplicationBuilder> next) => app =>
        {
            app.Use((HttpContext context, Func<Task> nextMiddleware) =>
            {
                context.Connection.RemoteIpAddress = remoteIp();
                return nextMiddleware();
            });
            next(app);
        };
    }
}

/// <summary>Geeft een vaste herkenning terug, of gooit een fout.</summary>
public sealed class FakeRecognizer : ICardRecognizer
{
    public RecognitionResult Result { get; set; } = new()
    {
        Game = Game.Magic,
        Name = "Lightning Bolt",
        SetCode = "M10",
        SetName = "Magic 2010",
        CollectorNumber = "146",
        Condition = Condition.EX,
        Confidence = 0.95,
        RawJson = """{"name":"Lightning Bolt"}""",
    };

    public bool Fail { get; set; }

    /// <summary>Simuleert een afgebroken request (de app haakt af tijdens de herkenning).</summary>
    public bool Cancel { get; set; }
    public int Calls { get; private set; }

    public Task<RecognitionResult> RecognizeAsync(byte[] front, byte[]? back, CancellationToken cancellationToken)
    {
        Calls++;
        return Cancel ? throw new OperationCanceledException()
            : Fail ? throw new ClaudeRecognitionException("nep-fout")
            : Task.FromResult(Result);
    }
}
