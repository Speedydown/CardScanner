using CardScanner.Core;
using CardScanner.Server.Data;
using CardScanner.Server.Queue;
using Microsoft.EntityFrameworkCore;

namespace CardScanner.Server.Sales;

public sealed record CardmarketTaskDto(
    int Id,
    string IdArticle,
    int? QueueItemId,
    Game Game,
    string Description,
    string? Name,
    string? SetName,
    int FromQuantity,
    int TargetQuantity,
    CardmarketTaskStatus Status,
    string? Error,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    DateTime? DoneAt);

public sealed class CardmarketTaskFailRequest
{
    public string? Reason { get; set; }
}

/// <summary>
/// Houdt bij wat er op Cardmarket nog aangepast moet worden. De Cardmarket-<see cref="Listing"/> van een item
/// (uit de voorraadimport) heeft als aantal wat er op Cardmarket staat. Verandert de voorraad door iets anders dan
/// een Cardmarket-verkoop (CardTrader, "verkocht elders", aantal aangepast), dan komt er een open taak
/// "advertentie X van n naar m". Een Cardmarket-verkoop of -annulering past het aantal van de listing zelf mee aan
/// (<see cref="CardmarketSaleBooker"/>), zodat daar geen taak voor ontstaat.
/// </summary>
public sealed class CardmarketTaskService(CardScannerDbContext db, TimeProvider timeProvider, ILogger<CardmarketTaskService> logger) : IInventoryListener
{
    public Task ItemChangedAsync(int queueItemId, CancellationToken ct) => ReconcileAsync(queueItemId, removing: false, ct);

    public Task ItemRemovingAsync(int queueItemId, CancellationToken ct) => ReconcileAsync(queueItemId, removing: true, ct);

    /// <summary>Cardmarket heeft zelf het aantal veranderd (verkoop: negatief, annulering: positief).</summary>
    public async Task AdjustCardmarketQuantityAsync(int queueItemId, int delta, CancellationToken ct)
    {
        var listing = await FindListingAsync(queueItemId, ct);
        if (listing is not null)
        {
            listing.Quantity = Math.Max(0, listing.Quantity + delta);
            listing.UpdatedAt = timeProvider.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
        }
    }

    private async Task ReconcileAsync(int queueItemId, bool removing, CancellationToken ct)
    {
        var listing = await FindListingAsync(queueItemId, ct);
        if (listing is null)
        {
            return;
        }

        var item = await db.QueueItems.FirstOrDefaultAsync(q => q.Id == queueItemId, ct);
        var desired = removing || item is null || item.Status == QueueStatus.Sold ? 0 : item.Quantity;
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var task = await db.CardmarketTasks.FirstOrDefaultAsync(t => t.Status == CardmarketTaskStatus.Open && t.IdArticle == listing.ExternalId, ct);
        if (desired == listing.Quantity)
        {
            if (task is not null)
            {
                task.Status = CardmarketTaskStatus.Cancelled;
                task.UpdatedAt = now;
                await db.SaveChangesAsync(ct);
            }

            return;
        }

        if (task is null)
        {
            task = new CardmarketTask
            {
                IdArticle = listing.ExternalId,
                QueueItemId = queueItemId,
                Game = item?.Game ?? Game.Magic,
                Description = Describe(item),
                CreatedAt = now,
            };
            db.CardmarketTasks.Add(task);
        }

        task.FromQuantity = listing.Quantity;
        task.TargetQuantity = desired;
        task.UpdatedAt = now;
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Cardmarket-taak: advertentie {Article} ({Description}) van {From} naar {To}",
            task.IdArticle, task.Description, task.FromQuantity, task.TargetQuantity);
    }

    public async Task<List<CardmarketTaskDto>> ListAsync(CardmarketTaskStatus? status, CancellationToken ct)
    {
        var query = db.CardmarketTasks.AsNoTracking();
        if (status is { } s)
        {
            query = query.Where(t => t.Status == s);
        }

        var tasks = await query.OrderBy(t => t.Id).ToListAsync(ct);
        var itemIds = tasks.Where(t => t.QueueItemId is not null).Select(t => t.QueueItemId!.Value).Distinct().ToList();
        var items = await db.QueueItems.AsNoTracking().Where(q => itemIds.Contains(q.Id))
            .Select(q => new { q.Id, q.Name, q.SetName }).ToDictionaryAsync(q => q.Id, ct);
        return tasks.Select(t =>
        {
            var item = t.QueueItemId is { } id ? items.GetValueOrDefault(id) : null;
            return new CardmarketTaskDto(t.Id, t.IdArticle, t.QueueItemId, t.Game, t.Description, item?.Name, item?.SetName,
                t.FromQuantity, t.TargetQuantity, t.Status, t.Error, t.CreatedAt, t.UpdatedAt, t.DoneAt);
        }).ToList();
    }

    /// <summary>De aanpassing is op Cardmarket gedaan: het aantal van de listing wordt het doel.</summary>
    public async Task<bool> MarkDoneAsync(int id, CancellationToken ct)
    {
        var task = await db.CardmarketTasks.FirstOrDefaultAsync(t => t.Id == id, ct);
        if (task is null)
        {
            return false;
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        if (task.Status is CardmarketTaskStatus.Open or CardmarketTaskStatus.Failed)
        {
            var listing = await db.Listings.FirstOrDefaultAsync(l => l.Channel == CardmarketStockImport.Channel && l.ExternalId == task.IdArticle, ct);
            if (listing is not null)
            {
                listing.Quantity = task.TargetQuantity;
                listing.UpdatedAt = now;
            }

            task.Status = CardmarketTaskStatus.Done;
            task.Error = null;
            task.DoneAt = now;
            task.UpdatedAt = now;
            await db.SaveChangesAsync(ct);
        }

        return true;
    }

    public async Task<bool> MarkFailedAsync(int id, string? reason, CancellationToken ct)
    {
        var task = await db.CardmarketTasks.FirstOrDefaultAsync(t => t.Id == id, ct);
        if (task is null)
        {
            return false;
        }

        if (task.Status == CardmarketTaskStatus.Open)
        {
            task.Status = CardmarketTaskStatus.Failed;
            task.Error = string.IsNullOrWhiteSpace(reason) ? "onbekende fout" : reason.Length > 1000 ? reason[..1000] : reason;
            task.UpdatedAt = timeProvider.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
        }

        return true;
    }

    /// <summary>Een mislukte taak opnieuw proberen.</summary>
    public async Task<bool> ReopenAsync(int id, CancellationToken ct)
    {
        var task = await db.CardmarketTasks.FirstOrDefaultAsync(t => t.Id == id, ct);
        if (task is null)
        {
            return false;
        }

        if (task.Status == CardmarketTaskStatus.Failed
            && !await db.CardmarketTasks.AnyAsync(t => t.Status == CardmarketTaskStatus.Open && t.IdArticle == task.IdArticle, ct))
        {
            task.Status = CardmarketTaskStatus.Open;
            task.UpdatedAt = timeProvider.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
        }

        return true;
    }

    private Task<Listing?> FindListingAsync(int queueItemId, CancellationToken ct) =>
        db.Listings.FirstOrDefaultAsync(l => l.QueueItemId == queueItemId && l.Channel == CardmarketStockImport.Channel, ct);

    private static string Describe(QueueItem? item) => item is null
        ? "(verwijderd item)"
        : $"{item.Name} ({item.SetName}) {item.Condition} {item.Language}{(item.IsFoil ? " foil" : "")}";
}

public static class CardmarketTaskEndpoints
{
    /// <summary>
    /// <c>GET /api/cardmarket/tasks?status=Open</c> (standaard Open; <c>all</c> voor alles),
    /// <c>POST /api/cardmarket/tasks/{id}/done</c>, <c>/failed {reason}</c> en <c>/reopen</c>.
    /// </summary>
    public static IEndpointRouteBuilder MapCardmarketTaskEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/cardmarket/tasks", async (string? status, CardmarketTaskService tasks, CancellationToken ct) =>
        {
            CardmarketTaskStatus? filter = CardmarketTaskStatus.Open;
            if (string.Equals(status, "all", StringComparison.OrdinalIgnoreCase))
            {
                filter = null;
            }
            else if (!string.IsNullOrEmpty(status))
            {
                if (!Enum.TryParse<CardmarketTaskStatus>(status, ignoreCase: true, out var parsed) || int.TryParse(status, out _))
                {
                    return Results.BadRequest(new { error = $"Onbekende status '{status}'." });
                }

                filter = parsed;
            }

            return Results.Ok(await tasks.ListAsync(filter, ct));
        });

        app.MapPost("/api/cardmarket/tasks/{id:int}/done", async (int id, CardmarketTaskService tasks, CancellationToken ct) =>
            await tasks.MarkDoneAsync(id, ct) ? Results.NoContent() : Results.NotFound());

        app.MapPost("/api/cardmarket/tasks/{id:int}/failed", async (int id, CardmarketTaskFailRequest? request, CardmarketTaskService tasks, CancellationToken ct) =>
            await tasks.MarkFailedAsync(id, request?.Reason, ct) ? Results.NoContent() : Results.NotFound());

        app.MapPost("/api/cardmarket/tasks/{id:int}/reopen", async (int id, CardmarketTaskService tasks, CancellationToken ct) =>
            await tasks.ReopenAsync(id, ct) ? Results.NoContent() : Results.NotFound());

        return app;
    }
}
