using System.Globalization;
using System.Text;
using CardScanner.Core;
using CardScanner.Server.Data;
using CardScanner.Server.Queue;
using Microsoft.EntityFrameworkCore;

namespace CardScanner.Server.Sales;

public sealed record CardmarketBookingResult(int Booked, int AlreadyBooked, int Reverted, List<string> Unmatched);

/// <summary>
/// Boekt een Cardmarket-bestelling (uit de verkoopmail) af van de voorraad. Per artikelregel zoekt hij het item met
/// dezelfde naam, conditie, taal en vlaggen; bij twijfel wint de juiste uitbreiding, dan een item dat op Cardmarket
/// staat (Posted), dan de prijs die het dichtst bij de verkoopprijs ligt. De ExternalRef is "zending/regel", zodat
/// dezelfde mail twee keer lezen niets dubbel afboekt.
/// </summary>
public sealed class CardmarketSaleBooker(CardScannerDbContext db, QueueService queue, ILogger<CardmarketSaleBooker> logger, CardmarketTaskService? tasks = null)
{
    public static string Ref(string shipment, int line) => $"{shipment}/{line}";

    public async Task<CardmarketBookingResult> BookAsync(string shipment, IReadOnlyList<CardmarketSoldArticle> articles, CancellationToken ct)
    {
        int booked = 0, already = 0;
        var unmatched = new List<string>();
        foreach (var article in articles)
        {
            var externalRef = Ref(shipment, article.Line);
            if (await db.Sales.AnyAsync(s => s.Channel == QueueSaleRequest.Cardmarket && s.ExternalRef == externalRef, ct))
            {
                already++;
                continue;
            }

            var remaining = article.Quantity;
            foreach (var item in await FindCandidatesAsync(article, ct))
            {
                if (remaining == 0)
                {
                    break;
                }

                var quantity = Math.Min(remaining, item.Quantity);

                // Cardmarket heeft dit zelf al van de advertentie afgehaald: geen Cardmarket-taak voor deze verkoop.
                if (tasks is not null)
                {
                    await tasks.AdjustCardmarketQuantityAsync(item.Id, -quantity, ct);
                }

                var outcome = await queue.RecordSaleAsync(item.Id, new QueueSaleRequest
                {
                    Quantity = quantity,
                    Price = article.Price,
                    Channel = QueueSaleRequest.Cardmarket,
                    ExternalRef = externalRef,
                }, ct);
                if (outcome.Kind == QueueOutcomeKind.Ok)
                {
                    remaining -= quantity;
                    logger.LogInformation("Cardmarket-zending {Shipment}: {Quantity}x {Name} afgeboekt van item {Id}",
                        shipment, quantity, article.Name, item.Id);
                }
                else if (tasks is not null)
                {
                    await tasks.AdjustCardmarketQuantityAsync(item.Id, quantity, ct);
                }
            }

            if (remaining == article.Quantity)
            {
                unmatched.Add(Describe(article));
            }
            else
            {
                booked++;
                if (remaining > 0)
                {
                    unmatched.Add($"{remaining}x van {Describe(article)} (te weinig voorraad)");
                }
            }
        }

        foreach (var line in unmatched)
        {
            logger.LogWarning("Cardmarket-zending {Shipment}: geen voorraaditem voor {Article}", shipment, line);
        }

        return new CardmarketBookingResult(booked, already, 0, unmatched);
    }

    /// <summary>Een geannuleerde zending: de afgeboekte exemplaren komen terug in de voorraad.</summary>
    public async Task<int> CancelAsync(string shipment, CancellationToken ct)
    {
        if (tasks is not null)
        {
            // Cardmarket zet de geannuleerde exemplaren zelf terug in de advertentie.
            var prefix = shipment + "/";
            var perItem = await db.Sales
                .Where(s => s.Channel == QueueSaleRequest.Cardmarket && s.ExternalRef != null && s.ExternalRef.StartsWith(prefix))
                .GroupBy(s => s.QueueItemId)
                .Select(g => new { ItemId = g.Key, Quantity = g.Sum(s => s.Quantity) })
                .ToListAsync(ct);
            foreach (var sale in perItem)
            {
                await tasks.AdjustCardmarketQuantityAsync(sale.ItemId, sale.Quantity, ct);
            }
        }

        var reverted = await queue.RevertSalesAsync(QueueSaleRequest.Cardmarket, shipment + "/", ct);
        if (reverted > 0)
        {
            logger.LogInformation("Cardmarket-zending {Shipment} geannuleerd: {Count} verkoop/verkopen teruggedraaid", shipment, reverted);
        }

        return reverted;
    }

    private async Task<List<QueueItem>> FindCandidatesAsync(CardmarketSoldArticle article, CancellationToken ct)
    {
        var name = Normalize(article.Name);
        var firstWord = article.Name.Split(' ', 2)[0];
        var items = await db.QueueItems
            .Where(q => q.Status != QueueStatus.Sold && q.Quantity > 0 && q.Name.Contains(firstWord))
            .ToListAsync(ct);

        return items
            .Where(q => Normalize(q.Name) == name)
            .Where(q => article.Condition is not { } c || q.Condition == c)
            .Where(q => article.Language is not { } l || q.Language == l)
            .Where(q => q.IsFoil == article.IsFoil && q.IsReverseHolo == article.IsReverseHolo
                        && q.IsFirstEdition == article.IsFirstEdition)
            .OrderByDescending(q => SameExpansion(q, article))
            .ThenByDescending(q => q.Status == QueueStatus.Posted)
            .ThenBy(q => article.Price is { } p ? Math.Abs(q.Price - p) : 0m)
            .ThenBy(q => q.Id)
            .ToList();
    }

    private static bool SameExpansion(QueueItem item, CardmarketSoldArticle article)
    {
        if (article.Expansion is null || item.SetName is null)
        {
            return false;
        }

        var a = Normalize(article.Expansion);
        var b = Normalize(item.SetName);
        return a == b || a.Contains(b) || b.Contains(a);
    }

    /// <summary>Kleine letters, zonder accenten en leestekens: "Death's-Head" = "deathshead".</summary>
    internal static string Normalize(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text.Normalize(NormalizationForm.FormD))
        {
            if (char.IsLetterOrDigit(ch) && CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
            {
                sb.Append(char.ToLowerInvariant(ch));
            }
        }

        return sb.ToString();
    }

    private static string Describe(CardmarketSoldArticle a) =>
        $"{a.Quantity}x {a.Name}{(a.Expansion is null ? "" : $" ({a.Expansion})")} {a.Condition} {a.Language}";
}
