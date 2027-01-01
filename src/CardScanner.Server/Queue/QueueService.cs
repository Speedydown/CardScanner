using CardScanner.Core;
using CardScanner.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace CardScanner.Server.Queue;

/// <summary>De verkoopwachtrij: toevoegen (met samenvoegen van dubbele scans), wijzigen, verwijderen en de post-status.</summary>
public sealed class QueueService(CardScannerDbContext db, TimeProvider timeProvider, IEnumerable<IInventoryListener>? listeners = null)
{
    private readonly IInventoryListener[] _listeners = listeners?.ToArray() ?? [];

    public const int MaxCommentLength = 1000;
    public const int MaxErrorLength = 2000;

    // Eén serverproces: dit voorkomt dat twee gelijktijdige POSTs van dezelfde kaart twee items maken i.p.v. één met aantal 2.
    private static readonly SemaphoreSlim AddLock = new(1, 1);

    public const int MaxChannelLength = 32;
    public const int MaxExternalRefLength = 64;

    /// <summary>
    /// De items, eventueel op status en spel. Zonder status: alles; het totaal telt dan alleen de voorraad (niet Sold).
    /// Met <paramref name="inventoryOnly"/> alleen de voorraad: alles wat nog niet verkocht is.
    /// </summary>
    public async Task<QueueListResult> ListAsync(QueueStatus? status, Game? game, CancellationToken ct, bool inventoryOnly = false)
    {
        var query = db.QueueItems.AsNoTracking();
        if (status is { } s)
        {
            query = query.Where(q => q.Status == s);
        }
        else if (inventoryOnly)
        {
            query = query.Where(q => q.Status != QueueStatus.Sold);
        }

        if (game is { } g)
        {
            query = query.Where(q => q.Game == g);
        }

        var items = await query.OrderBy(q => q.Id).ToListAsync(ct);
        var counted = status is null ? items.Where(q => q.Status != QueueStatus.Sold).ToList() : items;
        return new QueueListResult
        {
            Items = items.Select(ToDto).ToList(),
            TotalQuantity = counted.Sum(q => q.Quantity),
            TotalValue = counted.Sum(q => q.Quantity * q.Price),
        };
    }

    /// <summary>
    /// Er zijn exemplaren verkocht (op Cardmarket of elders). Alles verkocht: status Sold (het aantal blijft staan als
    /// het laatst verkochte aantal) en het item telt niet meer mee in de voorraad. Een deel verkocht: het aantal gaat
    /// omlaag. Elke verkoop komt in de tabel Sales. Dezelfde verkoop (zelfde kanaal en ExternalRef) twee keer melden
    /// verandert niets.
    /// </summary>
    public async Task<QueueOutcome> RecordSaleAsync(int id, QueueSaleRequest request, CancellationToken ct)
    {
        var item = await db.QueueItems.FirstOrDefaultAsync(q => q.Id == id, ct);
        if (item is null)
        {
            return QueueOutcome.NotFound();
        }

        var channel = string.IsNullOrWhiteSpace(request.Channel) ? QueueSaleRequest.Elsewhere : request.Channel.Trim();
        var externalRef = string.IsNullOrWhiteSpace(request.ExternalRef) ? null : request.ExternalRef.Trim();
        if (externalRef is not null
            && await db.Sales.AnyAsync(s => s.QueueItemId == id && s.Channel == channel && s.ExternalRef == externalRef, ct))
        {
            return QueueOutcome.Ok(item); // al gemeld
        }

        // Dezelfde verkoop (kanaal + ExternalRef) hoort bij één item. Een tweede exemplaar van dezelfde kaart (een nieuwe
        // scan) mag er niet alsnog mee afgeboekt worden.
        if (externalRef is not null)
        {
            var otherItemId = await db.Sales
                .Where(s => s.QueueItemId != id && s.Channel == channel && s.ExternalRef == externalRef)
                .Select(s => (int?)s.QueueItemId)
                .FirstOrDefaultAsync(ct);
            if (otherItemId is { } other)
            {
                return QueueOutcome.Conflict(item, $"Deze verkoop ({channel} {externalRef}) is al geboekt op item {other}.");
            }
        }

        if (item.Status == QueueStatus.Sold)
        {
            return QueueOutcome.Conflict(item, $"Item {id} is al verkocht.");
        }

        if (request.Quantity > item.Quantity)
        {
            return QueueOutcome.Conflict(item, $"Item {id} heeft nog {item.Quantity} exemplaar/exemplaren; er kunnen er geen {request.Quantity} verkocht zijn.");
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        db.Sales.Add(new Sale
        {
            QueueItemId = id,
            Quantity = request.Quantity,
            Price = request.Price,
            Channel = channel,
            ExternalRef = externalRef,
            SoldAt = now,
        });

        if (request.Quantity == item.Quantity)
        {
            item.Status = QueueStatus.Sold;
            item.SoldAt = now;
            item.SoldVia = channel;
            item.Error = null;
        }
        else
        {
            item.Quantity -= request.Quantity;
        }

        await db.SaveChangesAsync(ct);
        await NotifyChangedAsync(id, ct);
        return QueueOutcome.Ok(item);
    }

    /// <summary>
    /// Draait verkopen terug (bv. een geannuleerde Cardmarket-bestelling): de Sales met dit kanaal en een ExternalRef
    /// die met <paramref name="externalRefPrefix"/> begint verdwijnen en de exemplaren komen terug in de voorraad.
    /// Een item dat helemaal verkocht was, staat daarna weer op Posted (Cardmarket zet het artikel terug in de stock).
    /// Geeft het aantal teruggedraaide verkopen.
    /// </summary>
    public async Task<int> RevertSalesAsync(string channel, string externalRefPrefix, CancellationToken ct)
    {
        var sales = await db.Sales.Include(s => s.QueueItem)
            .Where(s => s.Channel == channel && s.ExternalRef != null && s.ExternalRef.StartsWith(externalRefPrefix))
            .ToListAsync(ct);
        foreach (var sale in sales)
        {
            if (sale.QueueItem is { } item)
            {
                if (item.Status == QueueStatus.Sold)
                {
                    item.Status = item.PostedAt is null ? QueueStatus.Queued : QueueStatus.Posted;
                    item.Quantity = sale.Quantity;
                    item.SoldAt = null;
                    item.SoldVia = null;
                }
                else
                {
                    item.Quantity += sale.Quantity;
                }
            }

            db.Sales.Remove(sale);
        }

        await db.SaveChangesAsync(ct);
        foreach (var itemId in sales.Select(s => s.QueueItemId).Distinct())
        {
            await NotifyChangedAsync(itemId, ct);
        }

        return sales.Count;
    }

    /// <summary>
    /// Draait één verkoop terug (bv. een verkoop die per ongeluk op het verkeerde item geboekt is): het exemplaar komt
    /// terug in de voorraad. Geeft het item, of null als de verkoop niet bestaat.
    /// </summary>
    public async Task<QueueItem?> RevertSaleAsync(int saleId, CancellationToken ct)
    {
        var sale = await db.Sales.Include(s => s.QueueItem).FirstOrDefaultAsync(s => s.Id == saleId, ct);
        if (sale?.QueueItem is not { } item)
        {
            return null;
        }

        if (item.Status == QueueStatus.Sold)
        {
            item.Status = item.PostedAt is null ? QueueStatus.Queued : QueueStatus.Posted;
            item.Quantity = sale.Quantity;
            item.SoldAt = null;
            item.SoldVia = null;
        }
        else
        {
            item.Quantity += sale.Quantity;
        }

        db.Sales.Remove(sale);
        await db.SaveChangesAsync(ct);
        await NotifyChangedAsync(item.Id, ct);
        return item;
    }

    private async Task NotifyChangedAsync(int id, CancellationToken ct)
    {
        foreach (var listener in _listeners)
        {
            await listener.ItemChangedAsync(id, ct);
        }
    }

    /// <summary>De verkopen, nieuwste eerst; optioneel vanaf een datum.</summary>
    public async Task<List<SaleDto>> ListSalesAsync(DateTime? from, CancellationToken ct)
    {
        var query = db.Sales.AsNoTracking().Include(s => s.QueueItem).AsQueryable();
        if (from is { } f)
        {
            query = query.Where(s => s.SoldAt >= f);
        }

        var sales = await query.OrderByDescending(s => s.SoldAt).ThenByDescending(s => s.Id).ToListAsync(ct);
        return sales.Select(s => new SaleDto
        {
            Id = s.Id,
            QueueItemId = s.QueueItemId,
            Name = s.QueueItem?.Name ?? "",
            Game = s.QueueItem?.Game ?? Game.Magic,
            Quantity = s.Quantity,
            Price = s.Price,
            Channel = s.Channel,
            ExternalRef = s.ExternalRef,
            SoldAt = s.SoldAt,
        }).ToList();
    }

    /// <summary>Controleert een verkoopmelding; geeft per veld de fouten (leeg = geldig).</summary>
    public static Dictionary<string, string[]> ValidateSale(QueueSaleRequest request)
    {
        var errors = new Dictionary<string, string[]>();
        if (request.Quantity is < 1 or > 1000)
        {
            errors["quantity"] = ["quantity moet tussen 1 en 1000 liggen."];
        }

        if (request.Price is < 0 or > 99_999_999.99m)
        {
            errors["price"] = ["price moet 0 of hoger zijn."];
        }

        if (request.Channel is { Length: > MaxChannelLength })
        {
            errors["channel"] = [$"channel mag maximaal {MaxChannelLength} tekens zijn."];
        }

        if (request.ExternalRef is { Length: > MaxExternalRefLength })
        {
            errors["externalRef"] = [$"externalRef mag maximaal {MaxExternalRefLength} tekens zijn."];
        }

        return errors;
    }

    public async Task<QueueItemDto?> GetAsync(int id, CancellationToken ct) =>
        await db.QueueItems.AsNoTracking().FirstOrDefaultAsync(q => q.Id == id, ct) is { } item ? ToDto(item) : null;

    /// <summary>
    /// Zet een kaart in de wachtrij. Staat dezelfde kaart (spel, product, conditie, taal en vlaggen) al Queued, dan wordt
    /// alleen het aantal van dat item verhoogd; de prijs blijft die van het bestaande item en de opmerking wordt aangevuld.
    /// </summary>
    public async Task<QueueAddResult> AddAsync(QueueItemRequest request, CancellationToken ct)
    {
        await AddLock.WaitAsync(ct);
        try
        {
            var existing = await db.QueueItems
                .Where(q => q.Status == QueueStatus.Queued
                    && q.Game == request.Game
                    && q.IdProduct == request.IdProduct
                    && q.Condition == request.Condition
                    && q.Language == request.Language
                    && q.IsFoil == request.IsFoil
                    && q.IsFirstEdition == request.IsFirstEdition
                    && q.IsReverseHolo == request.IsReverseHolo)
                .OrderBy(q => q.Id)
                .FirstOrDefaultAsync(ct);

            if (existing is not null)
            {
                existing.Quantity += request.Quantity;
                existing.Comment = AppendComment(existing.Comment, request.Comment);
                existing.ScanId ??= request.ScanId;
                existing.ImageUrl ??= request.ImageUrl;
                await db.SaveChangesAsync(ct);
                await NotifyChangedAsync(existing.Id, ct);
                return new QueueAddResult { Item = ToDto(existing), Merged = true };
            }

            var item = new QueueItem { CreatedAt = timeProvider.GetUtcNow().UtcDateTime, Status = QueueStatus.Queued };
            Apply(request, item);
            db.QueueItems.Add(item);
            await db.SaveChangesAsync(ct);
            return new QueueAddResult { Item = ToDto(item), Merged = false };
        }
        finally
        {
            AddLock.Release();
        }
    }

    /// <summary>Wijzigt een item; alleen zolang het Queued is.</summary>
    public async Task<QueueOutcome> UpdateAsync(int id, QueueItemRequest request, CancellationToken ct)
    {
        var item = await db.QueueItems.FirstOrDefaultAsync(q => q.Id == id, ct);
        if (item is null)
        {
            return QueueOutcome.NotFound();
        }

        if (item.Status != QueueStatus.Queued)
        {
            return QueueOutcome.Conflict(item, $"Item {id} heeft status {item.Status}; alleen Queued-items kun je wijzigen.");
        }

        Apply(request, item);
        await db.SaveChangesAsync(ct);
        await NotifyChangedAsync(id, ct);
        return QueueOutcome.Ok(item);
    }

    /// <summary>Verwijdert een item; alleen zolang het Queued is.</summary>
    public async Task<QueueOutcome> DeleteAsync(int id, CancellationToken ct)
    {
        var item = await db.QueueItems.FirstOrDefaultAsync(q => q.Id == id, ct);
        if (item is null)
        {
            return QueueOutcome.NotFound();
        }

        if (item.Status != QueueStatus.Queued)
        {
            return QueueOutcome.Conflict(item, $"Item {id} heeft status {item.Status}; alleen Queued-items kun je verwijderen.");
        }

        foreach (var listener in _listeners)
        {
            await listener.ItemRemovingAsync(id, ct);
        }

        db.QueueItems.Remove(item);
        await db.SaveChangesAsync(ct);
        return QueueOutcome.Ok(item);
    }

    /// <summary>Het item staat op Cardmarket. Al Posted: er verandert niets (idempotent).</summary>
    public async Task<QueueOutcome> MarkPostedAsync(int id, CancellationToken ct)
    {
        var item = await db.QueueItems.FirstOrDefaultAsync(q => q.Id == id, ct);
        if (item is null)
        {
            return QueueOutcome.NotFound();
        }

        if (item.Status == QueueStatus.Sold)
        {
            return QueueOutcome.Conflict(item, $"Item {id} is al verkocht.");
        }

        if (item.Status != QueueStatus.Posted)
        {
            item.Status = QueueStatus.Posted;
            item.PostedAt = timeProvider.GetUtcNow().UtcDateTime;
            item.Error = null;
            await db.SaveChangesAsync(ct);
        }

        return QueueOutcome.Ok(item);
    }

    /// <summary>Posten is mislukt. Een item dat al Posted is, kan niet meer mislukken (409).</summary>
    public async Task<QueueOutcome> MarkFailedAsync(int id, string? reason, CancellationToken ct)
    {
        var item = await db.QueueItems.FirstOrDefaultAsync(q => q.Id == id, ct);
        if (item is null)
        {
            return QueueOutcome.NotFound();
        }

        if (item.Status is QueueStatus.Posted or QueueStatus.Sold)
        {
            return QueueOutcome.Conflict(item, $"Item {id} heeft status {item.Status}; dat kan niet meer mislukken.");
        }

        item.Status = QueueStatus.Failed;
        item.Error = Truncate(string.IsNullOrWhiteSpace(reason) ? "Onbekende fout" : reason.Trim(), MaxErrorLength);
        await db.SaveChangesAsync(ct);
        return QueueOutcome.Ok(item);
    }

    /// <summary>Zet een Failed- (of blijven hangend Posting-)item terug op Queued, zodat het opnieuw gepost wordt; de fout wordt gewist.</summary>
    public async Task<QueueOutcome> RequeueAsync(int id, CancellationToken ct)
    {
        var item = await db.QueueItems.FirstOrDefaultAsync(q => q.Id == id, ct);
        if (item is null)
        {
            return QueueOutcome.NotFound();
        }

        if (item.Status is QueueStatus.Queued or QueueStatus.Posted or QueueStatus.Sold)
        {
            return QueueOutcome.Conflict(item, $"Item {id} heeft status {item.Status}; alleen Failed- of Posting-items kun je opnieuw in de wachtrij zetten.");
        }

        item.Status = QueueStatus.Queued;
        item.Error = null;
        await db.SaveChangesAsync(ct);
        return QueueOutcome.Ok(item);
    }

    /// <summary>Controleert een request; geeft per veld de fouten (leeg = geldig).</summary>
    public async Task<Dictionary<string, string[]>> ValidateAsync(QueueItemRequest request, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        void Add(string field, string message) => errors[field] = [message];

        if (request.IdProduct <= 0)
        {
            Add("idProduct", "idProduct moet een Cardmarket-product zijn (> 0).");
        }

        if (string.IsNullOrWhiteSpace(request.Name))
        {
            Add("name", "name is verplicht.");
        }
        else if (request.Name.Length > 200)
        {
            Add("name", "name mag maximaal 200 tekens zijn.");
        }

        if (request.Quantity is < 1 or > 1000)
        {
            Add("quantity", "quantity moet tussen 1 en 1000 liggen.");
        }

        if (request.Price < 0 || request.Price > 99_999_999.99m)
        {
            Add("price", "price moet 0 of hoger zijn (maximaal 99.999.999,99).");
        }

        CheckLength(request.SetCode, 16, "setCode");
        CheckLength(request.SetName, 200, "setName");
        CheckLength(request.CollectorNumber, 32, "collectorNumber");
        CheckLength(request.Comment, MaxCommentLength, "comment");
        CheckLength(request.ImageUrl, 500, "imageUrl");

        if (!Enum.IsDefined(request.Game))
        {
            Add("game", "game moet Magic of Pokemon zijn.");
        }

        if (!Enum.IsDefined(request.Condition))
        {
            Add("condition", "Onbekende conditie.");
        }

        if (!Enum.IsDefined(request.Language))
        {
            Add("language", "Onbekende taal.");
        }

        if (request.ScanId is { } scanId && !await db.Scans.AnyAsync(s => s.Id == scanId, ct))
        {
            Add("scanId", $"Scan {scanId} bestaat niet.");
        }

        return errors;

        void CheckLength(string? value, int max, string field)
        {
            if (value is { Length: var length } && length > max)
            {
                Add(field, $"{field} mag maximaal {max} tekens zijn.");
            }
        }
    }

    internal static string? AppendComment(string? existing, string? addition)
    {
        if (string.IsNullOrWhiteSpace(addition))
        {
            return existing;
        }

        addition = addition.Trim();
        if (string.IsNullOrWhiteSpace(existing))
        {
            return Truncate(addition, MaxCommentLength);
        }

        // Dezelfde opmerking nog eens scannen hoeft hem niet te herhalen.
        if (existing.Split(" | ").Contains(addition, StringComparer.OrdinalIgnoreCase))
        {
            return existing;
        }

        return Truncate($"{existing} | {addition}", MaxCommentLength);
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];

    private static void Apply(QueueItemRequest r, QueueItem item)
    {
        item.ScanId = r.ScanId;
        item.Game = r.Game;
        item.IdProduct = r.IdProduct;
        item.Name = r.Name.Trim();
        item.SetCode = r.SetCode;
        item.SetName = r.SetName;
        item.CollectorNumber = r.CollectorNumber;
        item.Language = r.Language;
        item.IsFoil = r.IsFoil;
        item.IsFirstEdition = r.IsFirstEdition;
        item.IsReverseHolo = r.IsReverseHolo;
        item.Condition = r.Condition;
        item.Quantity = r.Quantity;
        item.Price = r.Price;
        item.Comment = string.IsNullOrWhiteSpace(r.Comment) ? null : r.Comment.Trim();
        item.TrendSnapshot = r.TrendSnapshot;
        item.LowSnapshot = r.LowSnapshot;
        item.Avg30Snapshot = r.Avg30Snapshot;
        item.ImageUrl = r.ImageUrl;
    }

    public static QueueItemDto ToDto(QueueItem q) => new()
    {
        Id = q.Id,
        ScanId = q.ScanId,
        Game = q.Game,
        IdProduct = q.IdProduct,
        Name = q.Name,
        SetCode = q.SetCode,
        SetName = q.SetName,
        CollectorNumber = q.CollectorNumber,
        Language = q.Language,
        IsFoil = q.IsFoil,
        IsFirstEdition = q.IsFirstEdition,
        IsReverseHolo = q.IsReverseHolo,
        Condition = q.Condition,
        Quantity = q.Quantity,
        Price = q.Price,
        Comment = q.Comment,
        TrendSnapshot = q.TrendSnapshot,
        LowSnapshot = q.LowSnapshot,
        Avg30Snapshot = q.Avg30Snapshot,
        ImageUrl = q.ImageUrl,
        Status = q.Status,
        PostedAt = q.PostedAt,
        Error = q.Error,
        CreatedAt = q.CreatedAt,
        SoldAt = q.SoldAt,
        SoldVia = q.SoldVia,
    };
}

/// <summary>Uitkomst van een wijziging op een bestaand item.</summary>
public sealed record QueueOutcome(QueueOutcomeKind Kind, QueueItemDto? Item, string? Message)
{
    public static QueueOutcome Ok(QueueItem item) => new(QueueOutcomeKind.Ok, QueueService.ToDto(item), null);
    public static QueueOutcome NotFound() => new(QueueOutcomeKind.NotFound, null, null);
    public static QueueOutcome Conflict(QueueItem item, string message) => new(QueueOutcomeKind.Conflict, QueueService.ToDto(item), message);
}

public enum QueueOutcomeKind
{
    Ok,
    NotFound,
    Conflict,
}

/// <summary>
/// Wordt aangeroepen als de voorraad van een item verandert (verkocht, teruggedraaid, gewijzigd, samengevoegd) of als
/// het verwijderd wordt, zodat andere platforms (CardTrader, Cardmarket-taken) bijgewerkt worden. Mag niet gooien.
/// </summary>
public interface IInventoryListener
{
    Task ItemChangedAsync(int queueItemId, CancellationToken ct);
    Task ItemRemovingAsync(int queueItemId, CancellationToken ct);
}
