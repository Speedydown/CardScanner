namespace CardScanner.Core;

/// <summary>
/// Body van <c>POST /api/queue</c> en <c>PUT /api/queue/{id}</c>: de velden die de app mag zetten.
/// Status, PostedAt, Error en CreatedAt beheert de server.
/// </summary>
public class QueueItemRequest
{
    public Guid? ScanId { get; set; }
    public Game Game { get; set; }
    public int IdProduct { get; set; }
    public string Name { get; set; } = "";
    public string? SetCode { get; set; }
    public string? SetName { get; set; }
    public string? CollectorNumber { get; set; }
    public Language Language { get; set; } = Language.English;
    public bool IsFoil { get; set; }
    public bool IsFirstEdition { get; set; }
    public bool IsReverseHolo { get; set; }
    public Condition Condition { get; set; } = Condition.NM;
    public int Quantity { get; set; } = 1;
    public decimal Price { get; set; }
    public string? Comment { get; set; }
    public decimal? TrendSnapshot { get; set; }
    public decimal? LowSnapshot { get; set; }
    public decimal? Avg30Snapshot { get; set; }
    public string? ImageUrl { get; set; }
}

/// <summary>Een item in de verkoopwachtrij, zoals de server het teruggeeft.</summary>
public sealed class QueueItemDto : QueueItemRequest
{
    public int Id { get; set; }
    public QueueStatus Status { get; set; } = QueueStatus.Queued;
    public DateTime? PostedAt { get; set; }
    public string? Error { get; set; }
    public DateTime CreatedAt { get; set; }

    /// <summary>Wanneer het laatste exemplaar verkocht is (status Sold).</summary>
    public DateTime? SoldAt { get; set; }

    /// <summary>Waar het laatste exemplaar verkocht is, bv. "Cardmarket" of "Elders".</summary>
    public string? SoldVia { get; set; }
}

/// <summary>Antwoord van <c>GET /api/queue</c>: de items met het totaal (som van de aantallen) en de totale waarde (som van aantal × prijs).</summary>
public sealed class QueueListResult
{
    public List<QueueItemDto> Items { get; set; } = [];

    /// <summary>Het totaal aantal kaarten: de som van <see cref="QueueItemRequest.Quantity"/>.</summary>
    public int TotalQuantity { get; set; }

    /// <summary>De totale waarde in euro: de som van aantal × prijs.</summary>
    public decimal TotalValue { get; set; }
}

/// <summary>
/// Antwoord van <c>POST /api/queue</c>. <see cref="Merged"/> is true als het item is samengevoegd met een bestaand
/// Queued-item met dezelfde printing, conditie, taal en vlaggen (dan is alleen het aantal verhoogd).
/// </summary>
public sealed class QueueAddResult
{
    public QueueItemDto Item { get; set; } = new();
    public bool Merged { get; set; }
}

/// <summary>
/// Body van <c>POST /api/queue/{id}/sold</c>: er zijn exemplaren verkocht. Zijn alle exemplaren verkocht, dan krijgt het
/// item status Sold en telt het niet meer mee in de voorraad; anders gaat het aantal omlaag.
/// </summary>
public sealed class QueueSaleRequest
{
    public const string Cardmarket = "Cardmarket";
    public const string Elsewhere = "Elders";

    public int Quantity { get; set; } = 1;

    /// <summary>Verkoopprijs per stuk; null = onbekend.</summary>
    public decimal? Price { get; set; }

    /// <summary>Waar verkocht: "Cardmarket", "Elders", of een eigen naam (max. 32 tekens).</summary>
    public string Channel { get; set; } = Elsewhere;

    /// <summary>Kenmerk van de verkoop (bv. het Cardmarket-ordernummer); dezelfde verkoop twee keer melden telt één keer.</summary>
    public string? ExternalRef { get; set; }
}

/// <summary>Een verkoop uit de geschiedenis (<c>GET /api/sales</c>).</summary>
public sealed class SaleDto
{
    public int Id { get; set; }
    public int QueueItemId { get; set; }
    public string Name { get; set; } = "";
    public Game Game { get; set; }
    public int Quantity { get; set; }
    public decimal? Price { get; set; }
    public string Channel { get; set; } = "";
    public string? ExternalRef { get; set; }
    public DateTime SoldAt { get; set; }
}

/// <summary>Body van <c>POST /api/queue/{id}/failed</c>.</summary>
public sealed class QueueFailedRequest
{
    public string? Reason { get; set; }
}
