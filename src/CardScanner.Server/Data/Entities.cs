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

/// <summary>Een Cardmarket-bestelling die verstuurd moet worden (uit de mail "Please ship"), met het verzendadres.</summary>
public class CardmarketOrder
{
    /// <summary>Het zendingnummer van Cardmarket.</summary>
    public string Shipment { get; set; } = "";
    public string Buyer { get; set; } = "";
    /// <summary>Het verzendadres, regels gescheiden door \n.</summary>
    public string Address { get; set; } = "";
    /// <summary>De artikelregels uit de mail, gescheiden door \n.</summary>
    public string Articles { get; set; } = "";
    public int CardCount { get; set; }
    public decimal? Total { get; set; }
    public CardmarketOrderStatus Status { get; set; } = CardmarketOrderStatus.ToShip;
    public DateTime PaidAt { get; set; }
    public DateTime? LabelPrintedAt { get; set; }
    public DateTime? ShippedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public enum CardmarketOrderStatus
{
    ToShip,
    Shipped,
    Arrived,
    Cancelled,
}
/// <summary>
/// Een item dat te koop staat op een ander platform (nu: CardTrader). ExternalId is het product-id daar; Quantity is
/// het aantal dat we daar volgens ons te koop hebben. NeedsSync: de laatste aanpassing op het platform is mislukt en
/// wordt later opnieuw geprobeerd.
/// </summary>
public class Listing
{
    public int Id { get; set; }
    public int QueueItemId { get; set; }
    public QueueItem? QueueItem { get; set; }
    public string Channel { get; set; } = "";
    public string ExternalId { get; set; } = "";
    public int Quantity { get; set; }
    public decimal Price { get; set; }
    public bool NeedsSync { get; set; }
    public string? Error { get; set; }
    public DateTime ListedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

/// <summary>
/// Een aanpassing die nog op Cardmarket moet gebeuren: het aantal van advertentie <see cref="IdArticle"/> van
/// <see cref="FromQuantity"/> naar <see cref="TargetQuantity"/> (0 = weghalen), omdat de kaart elders verkocht of
/// gewijzigd is. Wordt verwerkt als Teake op Cardmarket is ingelogd (tools/cardmarket-poster/sync-stock.mjs).
/// </summary>
public class CardmarketTask
{
    public int Id { get; set; }
    public string IdArticle { get; set; } = "";
    public int? QueueItemId { get; set; }
    public Game Game { get; set; }
    public string Description { get; set; } = "";
    public int FromQuantity { get; set; }
    public int TargetQuantity { get; set; }
    public CardmarketTaskStatus Status { get; set; } = CardmarketTaskStatus.Open;
    public string? Error { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public DateTime? DoneAt { get; set; }
}

public enum CardmarketTaskStatus
{
    Open,
    Done,
    Failed,

    /// <summary>Niet meer nodig (de voorraad is weer gelijk aan Cardmarket).</summary>
    Cancelled,
}
