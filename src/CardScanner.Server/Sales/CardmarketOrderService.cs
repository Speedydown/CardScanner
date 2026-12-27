using CardScanner.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace CardScanner.Server.Sales;

public sealed record CardmarketOrderDto(
    string Shipment,
    string Buyer,
    List<string> Address,
    List<string> Articles,
    int CardCount,
    decimal? Total,
    string Status,
    DateTime PaidAt,
    DateTime? LabelPrintedAt,
    DateTime? ShippedAt);

/// <summary>De Cardmarket-bestellingen die verstuurd moeten worden, met hun adres (voor de verzendlabels).</summary>
public sealed class CardmarketOrderService(CardScannerDbContext db, TimeProvider timeProvider)
{
    /// <summary>Een "Please ship"-mail: nieuwe bestelling, of adres en inhoud bijwerken. De status blijft staan.</summary>
    public async Task UpsertAsync(string shipment, CardmarketOrderInfo info, DateTimeOffset mailDate, CancellationToken ct)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var order = await db.CardmarketOrders.FindAsync([shipment], ct);
        if (order is null)
        {
            order = new CardmarketOrder
            {
                Shipment = shipment,
                PaidAt = mailDate == DateTimeOffset.MinValue ? now : mailDate.UtcDateTime,
                Status = CardmarketOrderStatus.ToShip,
            };
            db.CardmarketOrders.Add(order);
        }

        order.Buyer = Truncate(info.Buyer, 100);
        order.Address = Truncate(string.Join('\n', info.Address), 1000);
        order.Articles = Truncate(string.Join('\n', info.ArticleLines), 8000);
        order.CardCount = CardmarketMailParser.ParseArticles(string.Join('\n', info.ArticleLines)).Sum(a => a.Quantity);
        order.Total = info.Total;
        order.UpdatedAt = now;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Aangekomen of geannuleerd (uit de mail). Een onbekende zending wordt overgeslagen.</summary>
    public async Task SetStatusAsync(string shipment, CardmarketOrderStatus status, CancellationToken ct)
    {
        var order = await db.CardmarketOrders.FindAsync([shipment], ct);
        if (order is null || order.Status == status)
        {
            return;
        }

        order.Status = status;
        order.UpdatedAt = timeProvider.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>De bestellingen; zonder status alleen die nog verstuurd moeten worden.</summary>
    public async Task<List<CardmarketOrderDto>> ListAsync(CardmarketOrderStatus? status, CancellationToken ct)
    {
        var s = status ?? CardmarketOrderStatus.ToShip;
        var orders = await db.CardmarketOrders.AsNoTracking().Where(o => o.Status == s).OrderBy(o => o.PaidAt).ToListAsync(ct);
        return orders.Select(ToDto).ToList();
    }

    /// <summary>Labels geprint (of verstuurd): zet de datum voor de opgegeven zendingen; geeft het aantal gevonden.</summary>
    public async Task<int> MarkAsync(IReadOnlyCollection<string> shipments, bool shipped, CancellationToken ct)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var orders = await db.CardmarketOrders.Where(o => shipments.Contains(o.Shipment)).ToListAsync(ct);
        foreach (var order in orders)
        {
            if (shipped)
            {
                order.ShippedAt = now;
                if (order.Status == CardmarketOrderStatus.ToShip)
                {
                    order.Status = CardmarketOrderStatus.Shipped;
                }
            }
            else
            {
                order.LabelPrintedAt = now;
            }

            order.UpdatedAt = now;
        }

        await db.SaveChangesAsync(ct);
        return orders.Count;
    }

    private static CardmarketOrderDto ToDto(CardmarketOrder o) => new(
        o.Shipment,
        o.Buyer,
        o.Address.Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList(),
        o.Articles.Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList(),
        o.CardCount,
        o.Total,
        o.Status.ToString(),
        o.PaidAt,
        o.LabelPrintedAt,
        o.ShippedAt);

    private static string Truncate(string text, int max) => text.Length <= max ? text : text[..max];
}
