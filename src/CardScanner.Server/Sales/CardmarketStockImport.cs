using CardScanner.Core;
using CardScanner.Server.Catalog;
using CardScanner.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace CardScanner.Server.Sales;

/// <summary>Een advertentie uit de eigen Cardmarket-voorraad (Stock → My Offers → Singles).</summary>
public sealed class CardmarketStockArticle
{
    public string IdArticle { get; set; } = "";
    public int IdProduct { get; set; }
    public string Name { get; set; } = "";
    public string? Expansion { get; set; }
    /// <summary>Taalnaam zoals Cardmarket hem toont: English, German, S-Chinese, ...</summary>
    public string? Language { get; set; }
    /// <summary>MT, NM, EX, GD, LP, PL of PO.</summary>
    public string? Condition { get; set; }
    public bool IsFoil { get; set; }
    public bool IsSigned { get; set; }
    public bool IsAltered { get; set; }
    public int Quantity { get; set; }
    public decimal Price { get; set; }
    public string? Comment { get; set; }
}

public sealed class CardmarketStockImportRequest
{
    public Game Game { get; set; } = Game.Magic;
    public List<CardmarketStockArticle> Articles { get; set; } = [];
    public bool DryRun { get; set; }
}

public sealed record CardmarketStockImportResult(int Imported, int Cards, decimal Value, int AlreadyKnown, List<string> Skipped, List<int> ItemIds);

/// <summary>
/// Zet de bestaande Cardmarket-voorraad in de eigen database: per advertentie een item met status Posted en een
/// Listing (kanaal Cardmarket, ExternalId = idArticle), zodat een nieuwe import dezelfde advertentie overslaat.
/// Verkopen uit de mail boeken daarna af op deze items (en CardTrader volgt via de listener).
/// </summary>
public sealed class CardmarketStockImport(CardScannerDbContext db, CatalogService catalog, TimeProvider timeProvider)
{
    public const string Channel = "Cardmarket";

    public async Task<CardmarketStockImportResult> ImportAsync(CardmarketStockImportRequest request, CancellationToken ct)
    {
        var known = (await db.Listings.Where(l => l.Channel == Channel).Select(l => l.ExternalId).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var snapshot = catalog.Snapshot;
        var skipped = new List<string>();
        var added = new List<(QueueItem Item, Listing Listing)>();
        var alreadyKnown = 0;

        foreach (var article in request.Articles.Where(a => !string.IsNullOrWhiteSpace(a.IdArticle)).DistinctBy(a => a.IdArticle))
        {
            if (!known.Add(article.IdArticle))
            {
                alreadyKnown++;
                continue;
            }

            var label = $"{article.Name} ({article.Expansion}) #{article.IdArticle}";
            if (article.IdProduct <= 0 || article.Quantity <= 0 || article.Price <= 0 || string.IsNullOrWhiteSpace(article.Name))
            {
                skipped.Add($"{label}: onvolledig");
                continue;
            }

            if (ParseCondition(article.Condition) is not { } condition)
            {
                skipped.Add($"{label}: onbekende conditie '{article.Condition}'");
                continue;
            }

            if (ParseLanguage(article.Language) is not { } language)
            {
                skipped.Add($"{label}: onbekende taal '{article.Language}'");
                continue;
            }

            if (article.IsSigned || article.IsAltered)
            {
                skipped.Add($"{label}: signed/altered");
                continue;
            }

            var card = request.Game == Game.Magic ? snapshot?.Magic.FindByCardmarketId(article.IdProduct) : null;
            PriceGuideRow? prices = snapshot is not null && snapshot.PricesFor(request.Game).TryGetValue(article.IdProduct, out var row) ? row : null;
            var item = new QueueItem
            {
                Game = request.Game,
                IdProduct = article.IdProduct,
                Name = article.Name.Trim(),
                SetCode = card?.SetCode,
                SetName = card?.SetName ?? article.Expansion,
                CollectorNumber = card?.CollectorNumber,
                Language = language,
                IsFoil = article.IsFoil,
                Condition = condition,
                Quantity = article.Quantity,
                Price = article.Price,
                Comment = string.IsNullOrWhiteSpace(article.Comment) ? null : article.Comment.Trim(),
                Status = QueueStatus.Posted,
                PostedAt = now,
                TrendSnapshot = article.IsFoil ? prices?.TrendFoil : prices?.Trend,
                LowSnapshot = article.IsFoil ? prices?.LowFoil : prices?.Low,
                Avg30Snapshot = article.IsFoil ? prices?.Avg30Foil : prices?.Avg30,
                ImageUrl = card?.ImageUrl,
                CreatedAt = now,
            };
            var listing = new Listing
            {
                QueueItem = item,
                Channel = Channel,
                ExternalId = article.IdArticle,
                Quantity = article.Quantity,
                Price = article.Price,
                ListedAt = now,
                UpdatedAt = now,
            };
            added.Add((item, listing));
        }

        if (!request.DryRun && added.Count > 0)
        {
            db.QueueItems.AddRange(added.Select(a => a.Item));
            db.Listings.AddRange(added.Select(a => a.Listing));
            await db.SaveChangesAsync(ct);
        }

        return new CardmarketStockImportResult(
            added.Count,
            added.Sum(a => a.Item.Quantity),
            added.Sum(a => a.Item.Quantity * a.Item.Price),
            alreadyKnown,
            skipped,
            added.Select(a => a.Item.Id).Where(id => id > 0).ToList());
    }

    internal static Condition? ParseCondition(string? value) =>
        Enum.TryParse<Condition>(value?.Trim(), ignoreCase: true, out var condition) && Enum.IsDefined(condition) && !int.TryParse(value, out _)
            ? condition
            : null;

    internal static Language? ParseLanguage(string? value)
    {
        var text = value?.Trim().Replace("-", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal);
        return text?.ToLowerInvariant() switch
        {
            null or "" => null,
            "schinese" => Language.SimplifiedChinese,
            "tchinese" => Language.TraditionalChinese,
            _ => Enum.TryParse<Language>(text, ignoreCase: true, out var language) && Enum.IsDefined(language) && !int.TryParse(text, out _) ? language : null,
        };
    }
}
