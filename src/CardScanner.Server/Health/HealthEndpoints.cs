using CardScanner.Server.Catalog;
using CardScanner.Server.Configuration;
using CardScanner.Server.Data;
using CardScanner.Server.Recognition;
using Microsoft.Extensions.Options;

namespace CardScanner.Server.Health;

public static class HealthEndpoints
{
    /// <summary>
    /// <c>GET /health</c>: status, of de database bereikbaar is, de leeftijd van de catalogus en de Claude-mode.
    /// 200 als de database bereikbaar is, anders 503. Bevat nooit secrets (geen connectionstring, token of key).
    /// </summary>
    public static IEndpointRouteBuilder MapHealthEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/health", async (
            CardScannerDbContext db,
            CatalogService catalog,
            IOptions<StorageOptions> storage,
            IOptions<ClaudeOptions> claude,
            TimeProvider timeProvider,
            ILoggerFactory loggerFactory,
            CancellationToken ct) =>
        {
            var now = timeProvider.GetUtcNow();
            var databaseReachable = await CanConnectAsync(db, loggerFactory.CreateLogger("CardScanner.Health"), ct);
            var filesUpdatedAt = OldestCacheFile(storage.Value.CachePath);
            var snapshot = catalog.Snapshot;

            var body = new
            {
                status = !databaseReachable ? "unhealthy" : snapshot is null || filesUpdatedAt is null ? "degraded" : "ok",
                time = now,
                database = new { reachable = databaseReachable },
                catalog = new
                {
                    ready = snapshot is not null,
                    loadedAt = snapshot?.LoadedAt,
                    filesUpdatedAt,
                    ageHours = filesUpdatedAt is { } updated ? Math.Round((now - updated).TotalHours, 1) : (double?)null,
                },
                claude = new { mode = claude.Value.Mode.ToString() },
            };

            return Results.Json(body, statusCode: databaseReachable ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable);
        });

        return app;
    }

    private static async Task<bool> CanConnectAsync(CardScannerDbContext db, ILogger logger, CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            return await db.Database.CanConnectAsync(timeout.Token);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // Alleen het type: de melding van de driver kan de servernaam/gebruiker bevatten.
            logger.LogWarning("Database niet bereikbaar ({Error})", ex.GetType().Name);
            return false;
        }
    }

    /// <summary>Het oudste catalogusbestand bepaalt hoe actueel de catalogus is; null als er nog niets gedownload is.</summary>
    private static DateTimeOffset? OldestCacheFile(string cacheDir)
    {
        // Alleen de bestanden van de downloader: ebay-token.json e.d. in dezelfde map tellen niet mee.
        var times = CatalogFiles.Managed
            .Select(name => Path.Combine(cacheDir, name))
            .Where(File.Exists)
            .Select(f => new DateTimeOffset(File.GetLastWriteTimeUtc(f), TimeSpan.Zero))
            .ToList();
        return times.Count == 0 ? null : times.Min();
    }
}
