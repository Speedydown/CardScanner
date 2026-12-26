using CardScanner.Core;
using CardScanner.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace CardScanner.Server.Queue;

/// <summary>De verkoopwachtrij: toevoegen (met samenvoegen van dubbele scans), wijzigen, verwijderen en de post-status.</summary>
public sealed class QueueService(CardScannerDbContext db, TimeProvider timeProvider)
{
    public const int MaxCommentLength = 1000;
    public const int MaxErrorLength = 2000;

    // Eén serverproces: dit voorkomt dat twee gelijktijdige POSTs van dezelfde kaart twee items maken i.p.v. één met aantal 2.
    private static readonly SemaphoreSlim AddLock = new(1, 1);

    public async Task<QueueListResult> ListAsync(QueueStatus? status, Game? game, CancellationToken ct)
    {
        var query = db.QueueItems.AsNoTracking();
        if (status is { } s)
        {
            query = query.Where(q => q.Status == s);
        }

        if (game is { } g)
        {
            query = query.Where(q => q.Game == g);
        }

        var items = await query.OrderBy(q => q.Id).ToListAsync(ct);
        return new QueueListResult
        {
            Items = items.Select(ToDto).ToList(),
            TotalQuantity = items.Sum(q => q.Quantity),
            TotalValue = items.Sum(q => q.Quantity * q.Price),
        };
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

        if (item.Status == QueueStatus.Posted)
        {
            return QueueOutcome.Conflict(item, $"Item {id} staat al op Cardmarket (Posted).");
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

        if (item.Status is QueueStatus.Queued or QueueStatus.Posted)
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
