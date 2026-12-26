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
}
