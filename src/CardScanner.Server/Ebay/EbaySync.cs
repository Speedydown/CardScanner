using CardScanner.Core;
using CardScanner.Server.Data;
using CardScanner.Server.Queue;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CardScanner.Server.Ebay;

public sealed class EbayPostRequest
{
    public List<int>? ItemIds { get; set; }

    /// <summary>Overschrijft Ebay:MinPrice voor deze keer.</summary>
    public decimal? MinPrice { get; set; }

    public bool DryRun { get; set; }
}

public sealed record EbayPostResult(int ItemId, string Name, bool Ok, decimal Price, string Title, string? ListingId, string? Url, string? Error);

public sealed record EbayPostSummary(bool DryRun, int Listed, int Failed, List<EbayPostResult> Results);

public sealed record EbayOrderSyncResult(int Orders, int Booked, int AlreadyBooked, int Reverted, int Retried, List<string> Unmatched);

/// <summary>
/// Dure kaarten op eBay: aanbieden (Inventory API: inventory item + offer + publish), aantal en prijs gelijk houden met
/// de voorraad (<see cref="IInventoryListener"/>) en verkopen afboeken. De Listing heeft kanaal "eBay" en als
/// ExternalId "offerId/listingId"; de SKU is "cardscanner-{itemId}".
/// </summary>
public sealed class EbaySync(
    CardScannerDbContext db,
    IEbayApi api,
    IOptionsMonitor<EbayOptions> options,
    EbayTokenStore tokens,
    IServiceProvider services,
    TimeProvider timeProvider,
    ILogger<EbaySync> logger) : IInventoryListener
{
    public const string Channel = "eBay";

    private bool _suppressListener;

    private EbayOptions O => options.CurrentValue;

    public bool Connected => O.Configured && tokens.RefreshToken is not null;

    public static (string OfferId, string? ListingId) ParseExternalId(string externalId)
    {
        var parts = externalId.Split('/', 2);
        return (parts[0], parts.Length > 1 && parts[1].Length > 0 ? parts[1] : null);
    }

    public string? ListingUrl(string? listingId) =>
        listingId is null ? null : $"https://www.{(O.IsSandbox ? "sandbox.ebay.com" : MarketplaceHost(O.Marketplace))}/itm/{listingId}";

    private static string MarketplaceHost(string marketplace) => marketplace switch
    {
        "EBAY_NL" => "ebay.nl",
        "EBAY_DE" => "ebay.de",
        "EBAY_BE" => "befr.ebay.be",
        "EBAY_FR" => "ebay.fr",
        "EBAY_GB" => "ebay.co.uk",
        _ => "ebay.com",
    };

    public async Task<EbayPostSummary> PostAsync(EbayPostRequest request, CancellationToken ct)
    {
        var minPrice = request.MinPrice ?? O.MinPrice;
        var listed = await db.Listings.Where(l => l.Channel == Channel).Select(l => l.QueueItemId).ToListAsync(ct);
        var query = db.QueueItems.Include(q => q.Scan)
            .Where(q => q.Status != QueueStatus.Sold && q.Quantity > 0 && q.Price >= minPrice && !listed.Contains(q.Id));
        if (request.ItemIds is { Count: > 0 } ids)
        {
            query = query.Where(q => ids.Contains(q.Id));
        }

        var items = (await query.ToListAsync(ct)).OrderByDescending(q => q.Price).ThenBy(q => q.Id).ToList();
        var results = new List<EbayPostResult>();
        if (items.Count == 0)
        {
            return new EbayPostSummary(request.DryRun, 0, 0, results);
        }

        if (!Connected)
        {
            // Zonder koppeling alleen een voorproefje van titel en prijs.
            results.AddRange(items.Select(i => new EbayPostResult(i.Id, i.Name, request.DryRun, EbayMapper.Price(i.Price, O.PriceFactor), EbayMapper.Title(i), null, null,
                request.DryRun ? null : "eBay is nog niet gekoppeld")));
            return new EbayPostSummary(request.DryRun, 0, request.DryRun ? 0 : results.Count, results);
        }

        Setup setup;
        try
        {
            setup = await PrepareAsync(items.Select(i => i.Game).Distinct().ToList(), request.DryRun, ct);
        }
        catch (Exception ex) when (ex is EbayApiException or HttpRequestException or InvalidOperationException)
        {
            results.AddRange(items.Select(i => new EbayPostResult(i.Id, i.Name, false, EbayMapper.Price(i.Price, O.PriceFactor), EbayMapper.Title(i), null, null, ex.Message)));
            return new EbayPostSummary(request.DryRun, 0, results.Count, results);
        }

        foreach (var item in items)
        {
            ct.ThrowIfCancellationRequested();
            results.Add(await PostItemAsync(item, setup, request.DryRun, ct));
        }

        return new EbayPostSummary(request.DryRun, results.Count(r => r.Ok && r.ListingId is not null), results.Count(r => !r.Ok), results);
    }

    private sealed record Setup(EbayPolicies Policies, Dictionary<Game, (string CategoryId, List<EbayAspect> Aspects)> Categories);

    private async Task<Setup> PrepareAsync(List<Game> games, bool dryRun, CancellationToken ct)
    {
        var o = O;
        var policies = new EbayPolicies(o.FulfillmentPolicyId, o.PaymentPolicyId, o.ReturnPolicyId);
        if (policies.FulfillmentPolicyId is null || policies.PaymentPolicyId is null || policies.ReturnPolicyId is null)
        {
            var found = await api.GetPoliciesAsync(o.Marketplace, ct);
            policies = new EbayPolicies(
                policies.FulfillmentPolicyId ?? found.FulfillmentPolicyId,
                policies.PaymentPolicyId ?? found.PaymentPolicyId,
                policies.ReturnPolicyId ?? found.ReturnPolicyId);
        }

        if (policies.FulfillmentPolicyId is null || policies.PaymentPolicyId is null || policies.ReturnPolicyId is null)
        {
            throw new InvalidOperationException(
                $"het eBay-account heeft nog geen verzend-, betaal- en retourbeleid voor {o.Marketplace} (Business policies in Mijn eBay). " +
                $"Gevonden: verzending {policies.FulfillmentPolicyId ?? "-"}, betaling {policies.PaymentPolicyId ?? "-"}, retour {policies.ReturnPolicyId ?? "-"}.");
        }

        if (!dryRun && !await api.LocationExistsAsync(o.MerchantLocationKey, ct))
        {
            if (string.IsNullOrWhiteSpace(o.LocationPostalCode))
            {
                throw new InvalidOperationException($"de verzendlocatie '{o.MerchantLocationKey}' bestaat nog niet op eBay; zet Ebay:LocationPostalCode in de config.");
            }

            await api.CreateLocationAsync(o.MerchantLocationKey, new()
            {
                ["location"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["address"] = new System.Text.Json.Nodes.JsonObject { ["postalCode"] = o.LocationPostalCode, ["country"] = o.LocationCountry },
                },
                ["name"] = "CardScanner",
                ["merchantLocationStatus"] = "ENABLED",
                ["locationTypes"] = new System.Text.Json.Nodes.JsonArray("WAREHOUSE"),
            }, ct);
        }

        var treeId = await api.GetCategoryTreeIdAsync(o.Marketplace, ct);
        var categories = new Dictionary<Game, (string, List<EbayAspect>)>();
        foreach (var game in games)
        {
            var categoryId = game == Game.Pokemon ? o.PokemonCategoryId : o.MagicCategoryId;
            if (string.IsNullOrWhiteSpace(categoryId))
            {
                var suggestions = await api.SuggestCategoriesAsync(treeId, game == Game.Pokemon ? "Pokemon trading card single" : "Magic the Gathering single card", ct);
                categoryId = (suggestions.FirstOrDefault(c => EbayMapper.Normalize(c.Name).Contains("kaart", StringComparison.Ordinal)
                                                             || EbayMapper.Normalize(c.Name).Contains("card", StringComparison.Ordinal)
                                                             || EbayMapper.Normalize(c.Name).Contains("karte", StringComparison.Ordinal))
                              ?? suggestions.FirstOrDefault())?.Id
                             ?? throw new InvalidOperationException($"geen eBay-categorie gevonden voor {game}; zet Ebay:{game}CategoryId in de config.");
            }

            categories[game] = (categoryId, await api.GetAspectsAsync(treeId, categoryId, ct));
        }

        return new Setup(policies, categories);
    }

    private async Task<EbayPostResult> PostItemAsync(QueueItem item, Setup setup, bool dryRun, CancellationToken ct)
    {
        var price = EbayMapper.Price(item.Price, O.PriceFactor);
        var title = EbayMapper.Title(item);
        EbayPostResult Fail(string error) => new(item.Id, item.Name, false, price, title, null, null, error);

        var (categoryId, aspectList) = setup.Categories[item.Game];
        var (aspects, missing) = EbayMapper.BuildAspects(item, aspectList);
        if (missing.Count > 0)
        {
            return Fail($"verplichte eBay-kenmerken onbekend: {string.Join(", ", missing)} (categorie {categoryId})");
        }

        var photos = PhotoPaths(item);
        if (photos.Count == 0 && string.IsNullOrWhiteSpace(item.ImageUrl))
        {
            return Fail("geen foto (geen scan en geen catalogusafbeelding)");
        }

        if (dryRun)
        {
            return new EbayPostResult(item.Id, item.Name, true, price, title, null, null, null);
        }

        var sku = EbayMapper.Sku(item.Id);
        try
        {
            var imageUrls = new List<string>();
            foreach (var path in photos)
            {
                imageUrls.Add(await api.UploadImageAsync(await File.ReadAllBytesAsync(path, ct), Path.GetFileName(path), ct));
            }

            if (imageUrls.Count == 0)
            {
                imageUrls.Add(item.ImageUrl!);
            }

            await api.PutInventoryItemAsync(sku, EbayMapper.InventoryItem(item, aspects, imageUrls, item.Quantity), ct);
            var offerId = await api.CreateOfferAsync(EbayMapper.Offer(item, O, categoryId, setup.Policies, price, item.Quantity), ct);
            string listingId;
            try
            {
                listingId = await api.PublishOfferAsync(offerId, ct);
            }
            catch (EbayApiException)
            {
                await api.DeleteInventoryItemAsync(sku, ct); // ruimt ook de offer op
                throw;
            }

            var now = timeProvider.GetUtcNow().UtcDateTime;
            db.Listings.Add(new Listing
            {
                QueueItemId = item.Id,
                Channel = Channel,
                ExternalId = $"{offerId}/{listingId}",
                Quantity = item.Quantity,
                Price = price,
                ListedAt = now,
                UpdatedAt = now,
            });
            await db.SaveChangesAsync(ct);
            logger.LogInformation("eBay: item {Id} ({Name}) staat online als {Listing} voor {Price}", item.Id, item.Name, listingId, price);
            return new EbayPostResult(item.Id, item.Name, true, price, title, listingId, ListingUrl(listingId), null);
        }
        catch (Exception ex) when (ex is EbayApiException or HttpRequestException or IOException)
        {
            logger.LogWarning("eBay: item {Id} ({Name}) aanbieden mislukt: {Error}", item.Id, item.Name, ex.Message);
            return Fail(ex.Message);
        }
    }

    private static List<string> PhotoPaths(QueueItem item) =>
        new[] { item.Scan?.FrontPhotoPath, item.Scan?.BackPhotoPath }.Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p)).Select(p => p!).ToList();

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

    /// <summary>Haalt advertenties van eBay af; het item blijft in de voorraad.</summary>
    public async Task<int> UnlistAsync(List<int> itemIds, CancellationToken ct)
    {
        var listings = await db.Listings.Where(l => l.Channel == Channel && itemIds.Contains(l.QueueItemId)).ToListAsync(ct);
        foreach (var listing in listings)
        {
            await ReconcileAsync(listing, removing: true, ct);
        }

        return listings.Count(l => db.Entry(l).State == EntityState.Detached);
    }

    /// <summary>Zet aantal en prijs op eBay gelijk aan de voorraad, of haalt de advertentie weg. Mislukt het: later opnieuw.</summary>
    private async Task ReconcileAsync(Listing listing, bool removing, CancellationToken ct)
    {
        var item = await db.QueueItems.FirstOrDefaultAsync(q => q.Id == listing.QueueItemId, ct);
        var desired = removing || item is null || item.Status == QueueStatus.Sold ? 0 : item.Quantity;
        var price = item is null ? listing.Price : EbayMapper.Price(item.Price, O.PriceFactor);
        if (desired == listing.Quantity && price == listing.Price && !listing.NeedsSync)
        {
            return;
        }

        var (offerId, _) = ParseExternalId(listing.ExternalId);
        var sku = EbayMapper.Sku(listing.QueueItemId);
        try
        {
            if (desired == 0)
            {
                if (listing.Quantity > 0)
                {
                    await api.WithdrawOfferAsync(offerId, ct);
                }

                await api.DeleteInventoryItemAsync(sku, ct);
                db.Listings.Remove(listing);
            }
            else
            {
                await api.UpdatePriceQuantityAsync(sku, offerId, desired, price, ct);
                listing.Quantity = desired;
                listing.Price = price;
                listing.NeedsSync = false;
                listing.Error = null;
                listing.UpdatedAt = timeProvider.GetUtcNow().UtcDateTime;
            }

            logger.LogInformation("eBay: offer {Offer} (item {Id}) bijgewerkt naar aantal {Quantity}", offerId, listing.QueueItemId, desired);
        }
        catch (Exception ex) when (ex is EbayApiException or HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning("eBay: offer {Offer} (item {Id}) bijwerken mislukt: {Error}", offerId, listing.QueueItemId, ex.Message);
            listing.NeedsSync = true;
            listing.Error = ex.Message.Length > 1000 ? ex.Message[..1000] : ex.Message;
            listing.UpdatedAt = timeProvider.GetUtcNow().UtcDateTime;
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>Betaalde eBay-orders afboeken, geannuleerde terugdraaien en mislukte aanpassingen opnieuw proberen.</summary>
    public async Task<EbayOrderSyncResult> SyncOrdersAsync(CancellationToken ct)
    {
        var queue = services.GetRequiredService<QueueService>();
        var orders = await api.GetOrdersAsync(timeProvider.GetUtcNow().UtcDateTime.AddDays(-Math.Max(1, O.OrderDays)), ct);
        int booked = 0, already = 0, reverted = 0;
        var unmatched = new List<string>();
        foreach (var order in orders)
        {
            if (order.Cancelled)
            {
                _suppressListener = true;
                try
                {
                    reverted += await queue.RevertSalesAsync(Channel, order.OrderId + "/", ct);
                }
                finally
                {
                    _suppressListener = false;
                }

                continue;
            }

            if (order.PaymentStatus is not ("PAID" or "PARTIALLY_REFUNDED"))
            {
                continue;
            }

            foreach (var line in order.Lines)
            {
                if (EbayMapper.ItemIdFromSku(line.Sku) is not { } itemId)
                {
                    continue; // niet van CardScanner
                }

                var externalRef = $"{order.OrderId}/{line.LineItemId}";
                if (await db.Sales.AnyAsync(s => s.Channel == Channel && s.ExternalRef == externalRef, ct))
                {
                    already++;
                    continue;
                }

                var item = await db.QueueItems.FirstOrDefaultAsync(q => q.Id == itemId && q.Status != QueueStatus.Sold, ct);
                if (item is null || item.Quantity <= 0)
                {
                    unmatched.Add($"order {order.OrderId}: item {itemId} ({line.Quantity}x) staat niet (meer) in de voorraad");
                    continue;
                }

                var quantity = Math.Min(line.Quantity, item.Quantity);
                // eBay heeft het eigen aantal al verlaagd: alleen onze administratie bijwerken.
                if (await db.Listings.FirstOrDefaultAsync(l => l.QueueItemId == itemId && l.Channel == Channel, ct) is { } listing)
                {
                    listing.Quantity = Math.Max(0, listing.Quantity - quantity);
                    await db.SaveChangesAsync(ct);
                }

                var outcome = await queue.RecordSaleAsync(itemId, new QueueSaleRequest
                {
                    Quantity = quantity,
                    Price = line.Price,
                    Channel = Channel,
                    ExternalRef = externalRef,
                }, ct);
                if (outcome.Kind == QueueOutcomeKind.Ok)
                {
                    booked++;
                    logger.LogInformation("eBay-order {Order}: {Quantity}x {Name} afgeboekt van item {Id}", order.OrderId, quantity, item.Name, itemId);
                }
            }
        }

        var retried = 0;
        foreach (var listing in await db.Listings.Where(l => l.Channel == Channel && l.NeedsSync).ToListAsync(ct))
        {
            await ReconcileAsync(listing, removing: false, ct);
            retried++;
        }

        return new EbayOrderSyncResult(orders.Count, booked, already, reverted, retried, unmatched);
    }
}

/// <summary>Leest periodiek de eBay-orders (alleen als eBay gekoppeld is).</summary>
public sealed class EbayWatcher(IServiceScopeFactory scopes, IOptionsMonitor<EbayOptions> options, ILogger<EbayWatcher> logger) : BackgroundService
{
    public EbayOrderSyncResult? LastResult { get; private set; }
    public DateTimeOffset? LastRun { get; private set; }
    public string? LastError { get; private set; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        while (!stoppingToken.IsCancellationRequested)
        {
            await RunOnceAsync(stoppingToken);
            await Task.Delay(TimeSpan.FromMinutes(Math.Max(1, options.CurrentValue.PollMinutes)), stoppingToken)
                .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    public async Task<EbayOrderSyncResult?> RunOnceAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var sync = scope.ServiceProvider.GetRequiredService<EbaySync>();
        if (!sync.Connected)
        {
            return null;
        }

        try
        {
            LastResult = await sync.SyncOrdersAsync(ct);
            LastError = null;
        }
        catch (Exception ex) when (ex is EbayApiException or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            LastError = ex.Message;
            logger.LogWarning("eBay-orders lezen mislukt: {Error}", ex.Message);
        }

        LastRun = DateTimeOffset.UtcNow;
        return LastResult;
    }
}
