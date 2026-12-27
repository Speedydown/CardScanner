using CardScanner.Core;

namespace CardScanner.Server.Data;

/// <summary>Een scan: de foto's en het ruwe antwoord van Claude.</summary>
public class Scan
{
    public Guid Id { get; set; }
    public DateTime CreatedAt { get; set; }
    public Game Game { get; set; }
    public string? FrontPhotoPath { get; set; }
    public string? BackPhotoPath { get; set; }
    public string? RawClaudeJson { get; set; }
    public int? SelectedIdProduct { get; set; }
}

/// <summary>Een kaart in de verkoopwachtrij.</summary>
public class QueueItem
{
    public int Id { get; set; }
    public Guid? ScanId { get; set; }
    public Scan? Scan { get; set; }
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
    public QueueStatus Status { get; set; } = QueueStatus.Queued;
    public DateTime? PostedAt { get; set; }
    public string? Error { get; set; }
    public decimal? TrendSnapshot { get; set; }
    public decimal? LowSnapshot { get; set; }
    public decimal? Avg30Snapshot { get; set; }
    public string? ImageUrl { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? SoldAt { get; set; }
    public string? SoldVia { get; set; }
    public List<Sale> Sales { get; set; } = [];
}

/// <summary>Een verkoop van een of meer exemplaren van een item (op Cardmarket of elders).</summary>
public class Sale
{
    public int Id { get; set; }
    public int QueueItemId { get; set; }
    public QueueItem? QueueItem { get; set; }
    public int Quantity { get; set; }
    public decimal? Price { get; set; }
    public string Channel { get; set; } = "";
    public string? ExternalRef { get; set; }
    public DateTime SoldAt { get; set; }
}
