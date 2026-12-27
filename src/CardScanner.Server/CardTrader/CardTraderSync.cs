using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using CardScanner.Core;
using CardScanner.Server.Data;
using CardScanner.Server.Queue;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CardScanner.Server.CardTrader;

public sealed class CardTraderPostRequest
{
    /// <summary>Alleen dit spel (Magic of Pokemon); leeg = beide.</summary>
    public Game? Game { get; set; }

    /// <summary>Alleen deze items; leeg = alle voorraad die nog niet op CardTrader staat.</summary>
    public List<int>? ItemIds { get; set; }

    /// <summary>Deze items overslaan.</summary>
    public List<int>? ExcludeIds { get; set; }

    /// <summary>Alleen items met een Id tot en met deze waarde (bv. om nieuwe scans over te slaan).</summary>
    public int? MaxId { get; set; }

    /// <summary>Per spel: alleen items met een Id tot en met deze waarde, bv. {"Magic": 227}.</summary>
    public Dictionary<Game, int>? MaxIdPerGame { get; set; }

    /// <summary>Alleen kijken wat er zou gebeuren: blueprint en properties bepalen, niets aanmaken.</summary>
    public bool DryRun { get; set; }
}

public sealed record CardTraderPostResult(
    int ItemId,
    string Name,
    string? Set,
    bool Ok,
    int? BlueprintId,
    long? ProductId,
    string? Properties,
    string? Error);

public sealed class CardTraderUnlistRequest
{
    public Game? Game { get; set; }
    public List<int>? ItemIds { get; set; }
}

public sealed record CardTraderUnlistSummary(int Removed, int Failed, List<int> FailedItemIds);

public sealed record CardTraderPostSummary(bool DryRun, int Listed, int Failed, List<CardTraderPostResult> Results);

public sealed record CardTraderOrderSyncResult(int Orders, int Booked, int AlreadyBooked, int Reverted, int Retried, List<string> Unmatched);

/// <summary>
/// Houdt CardTrader in de pas met de eigen voorraad: kaarten aanbieden, het aantal bijwerken als er elders verkocht
/// wordt (of iets gewijzigd of verwijderd), en verkopen op CardTrader afboeken.
/// </summary>
public sealed class CardTraderSync(
    CardScannerDbContext db,
    ICardTraderApi api,
    CardTraderCatalogCache cache,
    IOptionsMonitor<CardTraderOptions> options,
    IServiceProvider services,
    TimeProvider timeProvider,
    ILogger<CardTraderSync> logger) : IInventoryListener
{
    public const string Channel = "CardTrader";

    private static readonly HashSet<string> SoldStates = ["hub_pending", "paid", "sent", "arrived", "done"];
    private static readonly HashSet<string> CancelledStates = ["canceled", "cancelled"];

    /// <summary>Tijdens het terugdraaien van een geannuleerde CardTrader-order niet terugschrijven naar CardTrader.</summary>
    private bool _suppressListener;

    public async Task<CardTraderPostSummary> PostAsync(CardTraderPostRequest request, CancellationToken ct)
    {
        var listed = await db.Listings.Where(l => l.Channel == Channel).Select(l => l.QueueItemId).ToListAsync(ct);
        var query = db.QueueItems.Where(q => q.Status != QueueStatus.Sold && q.Quantity > 0 && !listed.Contains(q.Id));
        if (request.Game is { } game)
        {
            query = query.Where(q => q.Game == game);
        }

        if (request.ItemIds is { Count: > 0 } ids)
        {
            query = query.Where(q => ids.Contains(q.Id));
        }

        if (request.MaxId is { } maxId)
        {
            query = query.Where(q => q.Id <= maxId);
        }

        var items = (await query.OrderBy(q => q.Id).ToListAsync(ct))
            .Where(q => request.ExcludeIds is null || !request.ExcludeIds.Contains(q.Id))
            .Where(q => request.MaxIdPerGame is null || !request.MaxIdPerGame.TryGetValue(q.Game, out var max) || q.Id <= max)
            .ToList();

        var results = new List<CardTraderPostResult>();
        foreach (var item in items)
        {
            ct.ThrowIfCancellationRequested();
            var result = await PostItemAsync(item, request.DryRun, ct);
            results.Add(result);
            if (result.Error is { } error && error.StartsWith("Valuta", StringComparison.Ordinal))
            {
                break; // verkeerde valuta: alle prijzen kloppen niet, stoppen
            }
        }

        return new CardTraderPostSummary(request.DryRun, results.Count(r => r.Ok && r.ProductId is not null), results.Count(r => !r.Ok), results);
    }

    private async Task<CardTraderPostResult> PostItemAsync(QueueItem item, bool dryRun, CancellationToken ct)
    {
        CardTraderPostResult Fail(string error, int? blueprintId = null) =>
            new(item.Id, item.Name, item.SetName, false, blueprintId, null, null, error);

        CardTraderBlueprint? blueprint;
        try
        {
            blueprint = await cache.FindBlueprintAsync(item, api, ct);
        }
        catch (HttpRequestException ex)
        {
            return Fail($"CardTrader niet bereikbaar: {ex.Message}");
        }

        if (blueprint is null)
        {
            return Fail($"geen CardTrader-kaart gevonden voor Cardmarket-product {item.IdProduct} ({item.SetName})");
        }

        var (properties, error) = CardTraderMapper.BuildProperties(item, blueprint);
        if (properties is null)
        {
            return Fail(error!, blueprint.Id);
        }

        var propertyText = properties.ToJsonString();
        if (dryRun)
        {
            return new CardTraderPostResult(item.Id, item.Name, item.SetName, true, blueprint.Id, null, propertyText, null);
        }

        var product = new JsonObject
        {
            ["blueprint_id"] = blueprint.Id,
            ["price"] = item.Price,
            ["quantity"] = item.Quantity,
            ["error_mode"] = "strict",
            ["user_data_field"] = $"cardscanner:{item.Id}",
            ["properties"] = properties,
        };
        if (!string.IsNullOrWhiteSpace(item.Comment))
        {
            product["description"] = item.Comment;
        }

        var created = await api.CreateProductAsync(product, ct);
        if (!created.Ok || created.ProductId is null)
        {
            return Fail($"CardTrader weigerde het product: {created.Error ?? "geen product-id"}", blueprint.Id);
        }

        if (created.Currency is { } currency && !string.Equals(currency, "EUR", StringComparison.OrdinalIgnoreCase))
        {
            await api.DeleteProductAsync(created.ProductId.Value, ct);
            return Fail($"Valuta van het CardTrader-account is {currency}, niet EUR; product weer verwijderd", blueprint.Id);
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        db.Listings.Add(new Listing
        {
            QueueItemId = item.Id,
            Channel = Channel,
            ExternalId = created.ProductId.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Quantity = item.Quantity,
            Price = item.Price,
            ListedAt = now,
            UpdatedAt = now,
        });
        await db.SaveChangesAsync(ct);
        logger.LogInformation("CardTrader: item {Id} ({Name}) aangeboden als product {Product}", item.Id, item.Name, created.ProductId);
        return new CardTraderPostResult(item.Id, item.Name, item.SetName, true, blueprint.Id, created.ProductId, propertyText, null);
    }

    public async Task ItemChangedAsync(int queueItemId, CancellationToken ct)
    {
        if (_suppressListener)
        {
            return;
        }

        var listing = await db.Listings.FirstOrDefaultAsync(l => l.QueueItemId == queueItemId && l.Channel == Channel, ct);
        if (listing is not null)
        {
            await ReconcileAsync(listing, removing: false, ct);
        }
    }

    public async Task ItemRemovingAsync(int queueItemId, CancellationToken ct)
    {
        var listing = await db.Listings.FirstOrDefaultAsync(l => l.QueueItemId == queueItemId && l.Channel == Channel, ct);
        if (listing is not null)
        {
            await ReconcileAsync(listing, removing: true, ct);
        }
    }

    /// <summary>Zet aantal en prijs op CardTrader gelijk aan de voorraad. Mislukt het, dan later opnieuw (NeedsSync).</summary>
    private async Task ReconcileAsync(Listing listing, bool removing, CancellationToken ct)
    {
        var item = await db.QueueItems.FirstOrDefaultAsync(q => q.Id == listing.QueueItemId, ct);
        var desired = removing || item is null || item.Status == QueueStatus.Sold ? 0 : item.Quantity;
        var price = item?.Price ?? listing.Price;
        if (desired == listing.Quantity && price == listing.Price && !listing.NeedsSync)
        {
            return;
        }

        var productId = long.Parse(listing.ExternalId, System.Globalization.CultureInfo.InvariantCulture);
        try
        {
            CardTraderProductResult result;
            if (desired == 0)
            {
                result = listing.Quantity <= 0 ? new CardTraderProductResult(true, productId, null, null) : await api.DeleteProductAsync(productId, ct);
            }
            else
            {
                result = await api.UpdateProductAsync(productId, new JsonObject { ["quantity"] = desired, ["price"] = price }, ct);
            }

            if (!result.Ok)
            {
                throw new InvalidOperationException(result.Error);
            }

            if (desired == 0)
            {
                db.Listings.Remove(listing);
            }
            else
            {
                listing.Quantity = desired;
                listing.Price = price;
                listing.NeedsSync = false;
                listing.Error = null;
                listing.UpdatedAt = timeProvider.GetUtcNow().UtcDateTime;
            }

            logger.LogInformation("CardTrader: product {Product} (item {Id}) bijgewerkt naar aantal {Quantity}", productId, listing.QueueItemId, desired);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or TaskCanceledException)
        {
            logger.LogWarning("CardTrader: product {Product} (item {Id}) bijwerken mislukt: {Error}", productId, listing.QueueItemId, ex.Message);
            listing.NeedsSync = true;
            listing.Error = ex.Message.Length > 1000 ? ex.Message[..1000] : ex.Message;
            listing.UpdatedAt = timeProvider.GetUtcNow().UtcDateTime;
            if (removing)
            {
                // Het item verdwijnt (en de listing met hem): niet stil laten mislukken.
                logger.LogError("CardTrader: verwijder product {Product} met de hand, het item {Id} is weg", productId, listing.QueueItemId);
            }
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Haalt aanbiedingen van CardTrader af (product verwijderen) zonder de kaart uit de voorraad te halen.
    /// Selectie op spel en/of item-id's; zonder selectie gebeurt er niets.
    /// </summary>
    public async Task<CardTraderUnlistSummary> UnlistAsync(CardTraderUnlistRequest request, CancellationToken ct)
    {
        if (request.Game is null && (request.ItemIds is null || request.ItemIds.Count == 0))
        {
            return new CardTraderUnlistSummary(0, 0, []);
        }

        var query = db.Listings.Where(l => l.Channel == Channel);
        if (request.Game is { } game)
        {
            query = query.Where(l => l.QueueItem!.Game == game);
        }

        if (request.ItemIds is { Count: > 0 } ids)
        {
            query = query.Where(l => ids.Contains(l.QueueItemId));
        }

        var listings = await query.OrderBy(l => l.QueueItemId).ToListAsync(ct);
        var failed = new List<int>();
        foreach (var listing in listings)
        {
            await ReconcileAsync(listing, removing: true, ct);
            if (db.Entry(listing).State != EntityState.Detached)
            {
                failed.Add(listing.QueueItemId);
            }
        }

        return new CardTraderUnlistSummary(listings.Count - failed.Count, failed.Count, failed);
    }
    /// <summary>Verkopen op CardTrader afboeken, annuleringen terugdraaien en mislukte aanpassingen opnieuw proberen.</summary>
    public async Task<CardTraderOrderSyncResult> SyncOrdersAsync(CancellationToken ct)
    {
        var queue = services.GetRequiredService<QueueService>();
        var from = DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime.AddDays(-Math.Max(1, options.CurrentValue.OrderDays)));
        var orders = await api.GetSellerOrdersAsync(from, ct);
        int booked = 0, already = 0, reverted = 0;
        var unmatched = new List<string>();
        foreach (var order in orders)
        {
            if (CancelledStates.Contains(order.State))
            {
                _suppressListener = true;
                try
                {
                    reverted += await queue.RevertSalesAsync(Channel, order.Code + "/", ct);
                }
                finally
                {
                    _suppressListener = false;
                }

                continue;
            }

            if (!SoldStates.Contains(order.State))
            {
                continue;
            }

            foreach (var line in order.Items)
            {
                var externalRef = $"{order.Code}/{line.Id}";
                if (await db.Sales.AnyAsync(s => s.Channel == Channel && s.ExternalRef == externalRef, ct))
                {
                    already++;
                    continue;
                }

                var productId = line.ProductId.ToString(System.Globalization.CultureInfo.InvariantCulture);
                var listing = await db.Listings.Include(l => l.QueueItem)
                    .Where(l => l.Channel == Channel && l.ExternalId == productId && l.QueueItem!.Status != QueueStatus.Sold)
                    .OrderBy(l => l.QueueItemId)
                    .FirstOrDefaultAsync(ct);
                if (listing?.QueueItem is not { } item)
                {
                    unmatched.Add($"order {order.Code}: product {line.ProductId} ({line.Quantity}x) staat niet in de voorraad");
                    continue;
                }

                var quantity = Math.Min(line.Quantity, item.Quantity);
                // CardTrader heeft het eigen aantal al verlaagd: alleen onze administratie bijwerken.
                listing.Quantity = Math.Max(0, listing.Quantity - quantity);
                await db.SaveChangesAsync(ct);
                var outcome = await queue.RecordSaleAsync(item.Id, new QueueSaleRequest
                {
                    Quantity = quantity,
                    Price = line.Price,
                    Channel = Channel,
                    ExternalRef = externalRef,
                }, ct);
                if (outcome.Kind == QueueOutcomeKind.Ok)
                {
                    booked++;
                    logger.LogInformation("CardTrader-order {Order}: {Quantity}x {Name} afgeboekt van item {Id}", order.Code, quantity, item.Name, item.Id);
                }
            }
        }

        var retried = 0;
        foreach (var listing in await db.Listings.Where(l => l.Channel == Channel && l.NeedsSync).ToListAsync(ct))
        {
            await ReconcileAsync(listing, removing: false, ct);
            retried++;
        }

        foreach (var line in unmatched)
        {
            logger.LogWarning("CardTrader: {Line}", line);
        }

        return new CardTraderOrderSyncResult(orders.Count, booked, already, reverted, retried, unmatched);
    }
}

/// <summary>Uitbreidingen en blueprints van CardTrader, een dag in het geheugen.</summary>
public sealed class CardTraderCatalogCache(TimeProvider timeProvider)
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(24);
    private readonly ConcurrentDictionary<int, (DateTimeOffset At, List<CardTraderBlueprint> Blueprints)> _blueprints = new();
    private (DateTimeOffset At, List<CardTraderExpansion> Expansions, Dictionary<Game, int> Games)? _catalog;
    private readonly SemaphoreSlim _lock = new(1, 1);

    public async Task<CardTraderBlueprint?> FindBlueprintAsync(QueueItem item, ICardTraderApi api, CancellationToken ct)
    {
        var (expansions, games) = await GetCatalogAsync(api, ct);
        if (!games.TryGetValue(item.Game, out var gameId))
        {
            return null;
        }

        var candidates = CardTraderMapper.CandidateExpansions(item, expansions.Where(e => e.GameId == gameId));
        foreach (var expansion in candidates)
        {
            if (CardTraderMapper.PickBlueprint(item, await GetBlueprintsAsync(api, expansion.Id, ct)) is { } blueprint)
            {
                return blueprint;
            }
        }

        return null;
    }

    private async Task<(List<CardTraderExpansion>, Dictionary<Game, int>)> GetCatalogAsync(ICardTraderApi api, CancellationToken ct)
    {
        var now = timeProvider.GetUtcNow();
        if (_catalog is { } c && now - c.At < Lifetime)
        {
            return (c.Expansions, c.Games);
        }

        await _lock.WaitAsync(ct);
        try
        {
            if (_catalog is { } again && now - again.At < Lifetime)
            {
                return (again.Expansions, again.Games);
            }

            var games = new Dictionary<Game, int>();
            foreach (var (id, name) in await api.GetGamesAsync(ct))
            {
                var key = name.ToLowerInvariant();
                if (key.StartsWith("magic"))
                {
                    games.TryAdd(Game.Magic, id);
                }
                else if (key.StartsWith("pok"))
                {
                    games.TryAdd(Game.Pokemon, id);
                }
            }

            var expansions = await api.GetExpansionsAsync(ct);
            _catalog = (now, expansions, games);
            return (expansions, games);
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task<List<CardTraderBlueprint>> GetBlueprintsAsync(ICardTraderApi api, int expansionId, CancellationToken ct)
    {
        var now = timeProvider.GetUtcNow();
        if (_blueprints.TryGetValue(expansionId, out var cached) && now - cached.At < Lifetime)
        {
            return cached.Blueprints;
        }

        var blueprints = await api.GetBlueprintsAsync(expansionId, ct);
        _blueprints[expansionId] = (now, blueprints);
        return blueprints;
    }
}

/// <summary>Leest elke PollMinutes de CardTrader-orders (verkopen) en probeert mislukte aanpassingen opnieuw.</summary>
public sealed class CardTraderWatcher(IServiceScopeFactory scopes, IOptionsMonitor<CardTraderOptions> options, ILogger<CardTraderWatcher> logger)
    : BackgroundService
{
    public CardTraderOrderSyncResult? LastResult { get; private set; }
    public DateTimeOffset? LastRun { get; private set; }
    public string? LastError { get; private set; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(45), stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                if (options.CurrentValue.Enabled)
                {
                    await RunOnceAsync(stoppingToken);
                }

                await Task.Delay(TimeSpan.FromMinutes(Math.Max(1, options.CurrentValue.PollMinutes)), stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    public async Task<CardTraderOrderSyncResult?> RunOnceAsync(CancellationToken ct)
    {
        try
        {
            using var scope = scopes.CreateScope();
            LastResult = await scope.ServiceProvider.GetRequiredService<CardTraderSync>().SyncOrdersAsync(ct);
            LastError = null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "CardTrader-orders lezen mislukt");
            LastError = ex.Message;
        }

        LastRun = DateTimeOffset.UtcNow;
        return LastResult;
    }
}
