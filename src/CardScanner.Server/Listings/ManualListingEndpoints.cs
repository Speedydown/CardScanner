using CardScanner.Core;
using CardScanner.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace CardScanner.Server.Listings;

/// <summary>Een advertentie die met de hand (of door een Claude-skill via de browser) op een platform zonder API staat.</summary>
public sealed class ManualListingRequest
{
    public string Channel { get; set; } = "";
    public int ItemId { get; set; }

    /// <summary>Het advertentienummer op het platform (bv. "m2345678901" op Marktplaats).</summary>
    public string ExternalId { get; set; } = "";

    public decimal Price { get; set; }
    public int Quantity { get; set; } = 1;
}

public sealed record ManualListingItem(
    int Id, Game Game, string Name, string? SetCode, string? SetName, string? CollectorNumber, Language Language,
    bool IsFoil, bool IsFirstEdition, bool IsReverseHolo, Condition Condition, int Quantity, decimal Price,
    decimal? Trend, string? Comment, QueueStatus Status, string? SoldVia, string? ImageUrl, List<string> Photos);

/// <summary>Available = false: de kaart is verkocht (of weg) en de advertentie moet van het platform af.</summary>
public sealed record ManualListingDto(
    int ListingId, string Channel, string ExternalId, decimal Price, int Quantity, DateTime ListedAt, bool Available,
    ManualListingItem Item);

/// <summary>
/// Advertenties op platforms zonder (bruikbare) API, zoals Marktplaats: de server houdt alleen bij welke kaart waar
/// staat, zodat de skill <c>.claude/skills/marktplaats</c> kan zien wat er verkocht is en wat hij kan aanvullen. Een
/// verkoop daar meld je met <c>POST /api/queue/{id}/sold</c> (channel = het platform); dan gaan CardTrader, eBay en
/// Cardmarket vanzelf mee.
/// </summary>
public static class ManualListingEndpoints
{
    /// <summary>Kanalen die de server zelf via een API beheert; die mogen hier niet aangepast worden.</summary>
    private static readonly HashSet<string> ManagedChannels = new(StringComparer.OrdinalIgnoreCase) { "CardTrader", "eBay", "Cardmarket" };

    public static IEndpointRouteBuilder MapManualListingEndpoints(this IEndpointRouteBuilder app)
    {
        // GET /api/listings?channel=Marktplaats: wat er staat, met per advertentie of de kaart nog te koop is.
        app.MapGet("/api/listings", async (string? channel, CardScannerDbContext db, CancellationToken ct) =>
        {
            if (ChannelError(channel) is { } error)
            {
                return error;
            }

            var listings = await db.Listings.AsNoTracking().Include(l => l.QueueItem!).ThenInclude(q => q.Scan)
                .Where(l => l.Channel == channel).ToListAsync(ct);
            return Results.Ok(listings.OrderBy(l => l.ListedAt).Select(l => new ManualListingDto(
                l.Id, l.Channel, l.ExternalId, l.Price, l.Quantity, l.ListedAt, IsAvailable(l.QueueItem!), ToItem(l.QueueItem!))));
        });

        // GET /api/listings/candidates?channel=Marktplaats&minPrice=15&limit=10&game=: de duurste kaarten die nog te koop
        // zijn en nog niet op dit platform staan.
        app.MapGet("/api/listings/candidates", async (string? channel, decimal? minPrice, int? limit, string? game,
            CardScannerDbContext db, CancellationToken ct) =>
        {
            if (ChannelError(channel) is { } error)
            {
                return error;
            }

            Game? g = null;
            if (!string.IsNullOrWhiteSpace(game))
            {
                if (!Enum.TryParse<Game>(game, true, out var parsed))
                {
                    return Results.ValidationProblem(new Dictionary<string, string[]> { ["game"] = ["game moet Magic of Pokemon zijn."] });
                }

                g = parsed;
            }

            var min = minPrice ?? 15m;
            var listed = await db.Listings.Where(l => l.Channel == channel).Select(l => l.QueueItemId).ToListAsync(ct);
            var query = db.QueueItems.AsNoTracking().Include(q => q.Scan)
                .Where(q => q.Status != QueueStatus.Sold && q.Quantity > 0 && q.Price >= min && !listed.Contains(q.Id));
            if (g is not null)
            {
                query = query.Where(q => q.Game == g);
            }

            // Sorteren in het geheugen: SQLite (tests) kan niet op decimal sorteren.
            var items = (await query.ToListAsync(ct)).OrderByDescending(q => q.Price).ThenBy(q => q.Id)
                .Take(Math.Clamp(limit ?? 10, 1, 100)).Select(ToItem).ToList();
            return Results.Ok(items);
        });

        // POST /api/listings: advertentie geplaatst (of bijgewerkt).
        app.MapPost("/api/listings", async (ManualListingRequest request, CardScannerDbContext db, TimeProvider time, CancellationToken ct) =>
        {
            var errors = new Dictionary<string, string[]>();
            if (ChannelError(request.Channel) is { } error)
            {
                return error;
            }

            if (string.IsNullOrWhiteSpace(request.ExternalId) || request.ExternalId.Trim().Length > 64)
            {
                errors["externalId"] = ["externalId is verplicht (max. 64 tekens)."];
            }

            if (request.Price < 0 || request.Quantity < 1)
            {
                errors["price"] = ["price moet ≥ 0 en quantity ≥ 1 zijn."];
            }

            var item = await db.QueueItems.FirstOrDefaultAsync(q => q.Id == request.ItemId, ct);
            if (item is null)
            {
                errors["itemId"] = [$"Item {request.ItemId} bestaat niet."];
            }

            if (errors.Count > 0)
            {
                return Results.ValidationProblem(errors);
            }

            var channel = request.Channel.Trim();
            var now = time.GetUtcNow().UtcDateTime;
            var listing = await db.Listings.FirstOrDefaultAsync(l => l.QueueItemId == item!.Id && l.Channel == channel, ct);
            if (listing is null)
            {
                listing = new Listing { QueueItemId = item!.Id, Channel = channel, ListedAt = now };
                db.Listings.Add(listing);
            }

            listing.ExternalId = request.ExternalId.Trim();
            listing.Price = request.Price;
            listing.Quantity = request.Quantity;
            listing.UpdatedAt = now;
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { listing.Id, listing.Channel, listing.ExternalId, ItemId = listing.QueueItemId, listing.Price, listing.Quantity });
        });

        // DELETE /api/listings/{channel}/{itemId}: advertentie is van het platform gehaald.
        app.MapDelete("/api/listings/{channel}/{itemId:int}", async (string channel, int itemId, CardScannerDbContext db, CancellationToken ct) =>
        {
            if (ChannelError(channel) is { } error)
            {
                return error;
            }

            var listing = await db.Listings.FirstOrDefaultAsync(l => l.QueueItemId == itemId && l.Channel == channel, ct);
            if (listing is null)
            {
                return Results.NotFound();
            }

            db.Listings.Remove(listing);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        return app;
    }

    private static IResult? ChannelError(string? channel)
    {
        if (string.IsNullOrWhiteSpace(channel) || channel.Trim().Length > 32)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["channel"] = ["channel is verplicht (max. 32 tekens), bv. Marktplaats."] });
        }

        return ManagedChannels.Contains(channel.Trim())
            ? Results.ValidationProblem(new Dictionary<string, string[]> { ["channel"] = [$"{channel} wordt door de server zelf bijgehouden."] })
            : null;
    }

    private static bool IsAvailable(QueueItem item) => item.Status != QueueStatus.Sold && item.Quantity > 0;

    private static ManualListingItem ToItem(QueueItem q)
    {
        var photos = new List<string>();
        if (q.Scan is { } scan)
        {
            if (!string.IsNullOrWhiteSpace(scan.FrontPhotoPath))
            {
                photos.Add($"/api/photos/{scan.Id}/front");
            }

            if (!string.IsNullOrWhiteSpace(scan.BackPhotoPath))
            {
                photos.Add($"/api/photos/{scan.Id}/back");
            }
        }

        return new ManualListingItem(q.Id, q.Game, q.Name, q.SetCode, q.SetName, q.CollectorNumber, q.Language, q.IsFoil,
            q.IsFirstEdition, q.IsReverseHolo, q.Condition, q.Quantity, q.Price, q.TrendSnapshot, q.Comment, q.Status,
            q.SoldVia, q.ImageUrl, photos);
    }
}
