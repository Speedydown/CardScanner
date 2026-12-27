using CardScanner.Server.Data;
using CardScanner.Server.Queue;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CardScanner.Server.Ebay;

public sealed class EbayConnectRequest
{
    /// <summary>De code uit de URL waar eBay na het toestemming geven naartoe stuurt (of die hele URL).</summary>
    public string? Code { get; set; }
}

public sealed class EbayUnlistRequest
{
    public List<int> ItemIds { get; set; } = [];
}

public static class EbayEndpoints
{
    public static IServiceCollection AddEbay(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<EbayOptions>(configuration.GetSection(EbayOptions.SectionName));
        services.AddSingleton<EbayTokenStore>();
        services.AddHttpClient<EbayClient>(http =>
        {
            http.Timeout = TimeSpan.FromSeconds(120);
            http.DefaultRequestHeaders.UserAgent.ParseAdd("CardScanner/1.0");
        });
        services.AddTransient<IEbayApi>(sp => sp.GetRequiredService<EbayClient>());
        services.AddScoped<EbaySync>();
        services.AddScoped<IInventoryListener>(sp => sp.GetRequiredService<EbaySync>());
        services.AddSingleton<EbayWatcher>();
        services.AddHostedService(sp => sp.GetRequiredService<EbayWatcher>());
        return services;
    }

    /// <summary>
    /// <c>GET /api/ebay</c>: status. <c>GET /api/ebay/connect</c>: naar de toestemmingspagina van eBay;
    /// <c>POST /api/ebay/connect {code}</c>: de code omwisselen voor een refresh token. <c>POST /api/ebay/post</c>
    /// (met <c>dryRun</c>), <c>/sync</c>, <c>/unlist</c> en <c>GET /api/ebay/listings</c>.
    /// </summary>
    public static IEndpointRouteBuilder MapEbayEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/ebay", async (CardScannerDbContext db, EbaySync sync, EbayTokenStore tokens, EbayWatcher watcher,
            IOptionsMonitor<EbayOptions> options, CancellationToken ct) =>
        {
            var o = options.CurrentValue;
            return Results.Ok(new
            {
                configured = o.Configured,
                connected = sync.Connected,
                tokenExpiresAt = tokens.ExpiresAt,
                marketplace = o.Marketplace,
                environment = o.Environment,
                minPrice = o.MinPrice,
                priceFactor = o.PriceFactor,
                listings = await db.Listings.CountAsync(l => l.Channel == EbaySync.Channel, ct),
                needsSync = await db.Listings.CountAsync(l => l.Channel == EbaySync.Channel && l.NeedsSync, ct),
                lastRun = watcher.LastRun,
                lastResult = watcher.LastResult,
                lastError = watcher.LastError,
            });
        });

        app.MapGet("/api/ebay/connect", (IOptionsMonitor<EbayOptions> options) =>
        {
            var o = options.CurrentValue;
            return o.Configured && !string.IsNullOrWhiteSpace(o.RuName)
                ? Results.Redirect(EbayClient.ConsentUrl(o))
                : Results.Problem("Zet eerst Ebay:ClientId, Ebay:ClientSecret en Ebay:RuName.", statusCode: StatusCodes.Status409Conflict);
        });

        app.MapPost("/api/ebay/connect", async (EbayConnectRequest request, EbayClient client, IOptionsMonitor<EbayOptions> options, CancellationToken ct) =>
        {
            if (!options.CurrentValue.Configured || ExtractCode(request.Code) is not { } code)
            {
                return Results.BadRequest(new { error = "Geef de code (of de hele URL na het inloggen bij eBay), en zet eerst Ebay:ClientId/ClientSecret/RuName." });
            }

            try
            {
                return Results.Ok(new { connected = true, expiresAt = await client.ExchangeCodeAsync(code, ct) });
            }
            catch (EbayApiException ex)
            {
                return Results.Problem(ex.Message, statusCode: StatusCodes.Status502BadGateway);
            }
        });

        app.MapGet("/api/ebay/listings", async (CardScannerDbContext db, EbaySync sync, CancellationToken ct) =>
        {
            var listings = await db.Listings.AsNoTracking().Where(l => l.Channel == EbaySync.Channel).OrderBy(l => l.QueueItemId)
                .Select(l => new { l.QueueItemId, l.QueueItem!.Name, l.ExternalId, l.Quantity, l.Price, l.NeedsSync, l.Error, l.ListedAt })
                .ToListAsync(ct);
            return Results.Ok(listings.Select(l => new
            {
                l.QueueItemId, l.Name, l.Quantity, l.Price, l.NeedsSync, l.Error, l.ListedAt,
                offerId = EbaySync.ParseExternalId(l.ExternalId).OfferId,
                url = sync.ListingUrl(EbaySync.ParseExternalId(l.ExternalId).ListingId),
            }));
        });

        app.MapPost("/api/ebay/post", async (EbayPostRequest request, EbaySync sync, CancellationToken ct) =>
            Results.Ok(await sync.PostAsync(request, ct)));

        app.MapPost("/api/ebay/unlist", async (EbayUnlistRequest request, EbaySync sync, CancellationToken ct) =>
            sync.Connected ? Results.Ok(new { removed = await sync.UnlistAsync(request.ItemIds, ct) })
                : Results.Problem("eBay is nog niet gekoppeld.", statusCode: StatusCodes.Status409Conflict));

        app.MapPost("/api/ebay/sync", async (EbayWatcher watcher, EbaySync sync, CancellationToken ct) =>
        {
            if (!sync.Connected)
            {
                return Results.Problem("eBay is nog niet gekoppeld.", statusCode: StatusCodes.Status409Conflict);
            }

            var result = await watcher.RunOnceAsync(ct);
            return watcher.LastError is { } error ? Results.Problem(error, statusCode: StatusCodes.Status502BadGateway) : Results.Ok(result);
        });

        return app;
    }

    /// <summary>De code uit "code=..." in een URL, of de tekst zelf.</summary>
    internal static string? ExtractCode(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var trimmed = text.Trim();
        var index = trimmed.IndexOf("code=", StringComparison.Ordinal);
        if (index < 0)
        {
            return trimmed.Contains('%', StringComparison.Ordinal) ? Uri.UnescapeDataString(trimmed) : trimmed;
        }

        var value = trimmed[(index + 5)..];
        var end = value.IndexOf('&', StringComparison.Ordinal);
        return Uri.UnescapeDataString(end < 0 ? value : value[..end]);
    }
}
