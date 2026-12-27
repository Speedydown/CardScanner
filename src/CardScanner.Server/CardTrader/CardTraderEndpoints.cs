using CardScanner.Server.Data;
using CardScanner.Server.Queue;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CardScanner.Server.CardTrader;

public static class CardTraderEndpoints
{
    public static IServiceCollection AddCardTrader(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<CardTraderOptions>(configuration.GetSection(CardTraderOptions.SectionName));
        services.AddHttpClient<ICardTraderApi, CardTraderClient>(http =>
        {
            http.Timeout = TimeSpan.FromSeconds(180); // /products/export en grote uitbreidingen kunnen traag zijn
            http.DefaultRequestHeaders.UserAgent.ParseAdd("CardScanner/1.0");
        });
        services.AddSingleton<CardTraderCatalogCache>();
        services.AddScoped<CardTraderSync>();
        services.AddScoped<IInventoryListener>(sp => sp.GetRequiredService<CardTraderSync>());
        services.AddSingleton<CardTraderWatcher>();
        services.AddHostedService(sp => sp.GetRequiredService<CardTraderWatcher>());
        return services;
    }

    /// <summary>
    /// <c>GET /api/cardtrader</c>: status. <c>POST /api/cardtrader/post</c>: voorraad aanbieden (met <c>dryRun</c> eerst
    /// kijken). <c>POST /api/cardtrader/sync</c>: nu de orders lezen. <c>GET /api/cardtrader/listings</c>: wat er staat.
    /// </summary>
    public static IEndpointRouteBuilder MapCardTraderEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/cardtrader", async (CardScannerDbContext db, CardTraderWatcher watcher, IOptionsMonitor<CardTraderOptions> options, CancellationToken ct) =>
            Results.Ok(new
            {
                enabled = options.CurrentValue.Enabled,
                listings = await db.Listings.CountAsync(l => l.Channel == CardTraderSync.Channel, ct),
                cards = await db.Listings.Where(l => l.Channel == CardTraderSync.Channel).SumAsync(l => (int?)l.Quantity, ct) ?? 0,
                needsSync = await db.Listings.CountAsync(l => l.Channel == CardTraderSync.Channel && l.NeedsSync, ct),
                lastRun = watcher.LastRun,
                lastResult = watcher.LastResult,
                lastError = watcher.LastError,
            }));

        app.MapGet("/api/cardtrader/listings", async (CardScannerDbContext db, CancellationToken ct) =>
            Results.Ok(await db.Listings.AsNoTracking().Where(l => l.Channel == CardTraderSync.Channel).OrderBy(l => l.QueueItemId)
                .Select(l => new { l.QueueItemId, l.QueueItem!.Name, l.ExternalId, l.Quantity, l.Price, l.NeedsSync, l.Error, l.ListedAt })
                .ToListAsync(ct)));

        app.MapPost("/api/cardtrader/post", async (CardTraderPostRequest request, CardTraderSync sync, IOptionsMonitor<CardTraderOptions> options, CancellationToken ct) =>
            options.CurrentValue.Enabled
                ? Results.Ok(await sync.PostAsync(request, ct))
                : Results.Problem("CardTrader:Token is niet ingesteld.", statusCode: StatusCodes.Status409Conflict));

        app.MapPost("/api/cardtrader/unlist", async (CardTraderUnlistRequest request, CardTraderSync sync, IOptionsMonitor<CardTraderOptions> options, CancellationToken ct) =>
            options.CurrentValue.Enabled
                ? Results.Ok(await sync.UnlistAsync(request, ct))
                : Results.Problem("CardTrader:Token is niet ingesteld.", statusCode: StatusCodes.Status409Conflict));
        app.MapPost("/api/cardtrader/sync", async (CardTraderWatcher watcher, IOptionsMonitor<CardTraderOptions> options, CancellationToken ct) =>
        {
            if (!options.CurrentValue.Enabled)
            {
                return Results.Problem("CardTrader:Token is niet ingesteld.", statusCode: StatusCodes.Status409Conflict);
            }

            var result = await watcher.RunOnceAsync(ct);
            return watcher.LastError is { } error ? Results.Problem(error, statusCode: StatusCodes.Status502BadGateway) : Results.Ok(result);
        });

        return app;
    }
}
