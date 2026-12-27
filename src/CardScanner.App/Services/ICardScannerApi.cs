using CardScanner.Core;
using Condition = CardScanner.Core.Condition;

namespace CardScanner.App.Services;

/// <summary>De REST-API van CardScanner.Server. Fouten komen als <see cref="ApiException"/> met een Nederlandse melding.</summary>
public interface ICardScannerApi
{
    /// <summary><c>POST /api/scan</c>: foto('s) laten herkennen. Kan tientallen seconden duren.</summary>
    Task<ScanResult> ScanAsync(byte[] front, byte[]? back, Game? gameHint, CancellationToken ct = default);

    /// <summary><c>GET /api/cards/search</c>.</summary>
    Task<IReadOnlyList<CardSearchResult>> SearchAsync(string query, Game game, CancellationToken ct = default);

    /// <summary><c>GET /api/prices/suggest</c>.</summary>
    Task<PriceSuggestion> SuggestPriceAsync(PriceQuery query, CancellationToken ct = default);

    /// <summary><c>GET /api/queue</c> (zonder status: alles).</summary>
    Task<QueueListResult> GetQueueAsync(QueueStatus? status, CancellationToken ct = default);

    /// <summary><c>POST /api/queue</c>; <see cref="QueueAddResult.Merged"/> is true als een bestaand item is opgehoogd.</summary>
    Task<QueueAddResult> AddToQueueAsync(QueueItemRequest request, CancellationToken ct = default);

    /// <summary><c>PUT /api/queue/{id}</c> (alleen bij Queued).</summary>
    Task<QueueItemDto> UpdateQueueItemAsync(int id, QueueItemRequest request, CancellationToken ct = default);

    /// <summary><c>DELETE /api/queue/{id}</c> (alleen bij Queued).</summary>
    Task DeleteQueueItemAsync(int id, CancellationToken ct = default);

    /// <summary>Meldt dat er exemplaren van een item verkocht zijn (<c>POST /api/queue/{id}/sold</c>).</summary>
    Task<QueueItemDto> RecordSaleAsync(int id, QueueSaleRequest sale, CancellationToken ct = default);

    /// <summary><c>GET /health</c>; gooit bij een onbereikbare server.</summary>
    Task<HealthStatus> CheckHealthAsync(CancellationToken ct = default);

    /// <summary>De URL van een opgeslagen foto (<c>/api/photos/{scanId}/{side}</c>).</summary>
    string PhotoUrl(Guid scanId, string side = "front");
}

/// <summary>De parameters van <c>GET /api/prices/suggest</c>.</summary>
public sealed record PriceQuery(
    int IdProduct,
    Game Game,
    Condition Condition,
    Language Language,
    bool IsFoil,
    bool IsFirstEdition,
    bool IsReverseHolo);

/// <summary>Het antwoord van <c>GET /health</c>, voor zover de app het nodig heeft.</summary>
public sealed class HealthStatus
{
    public string? Status { get; set; }
    public HealthDatabase? Database { get; set; }
    public HealthCatalog? Catalog { get; set; }
    public HealthClaude? Claude { get; set; }

    /// <summary>True als de server antwoordde met 200 (database bereikbaar).</summary>
    public bool IsHealthy { get; set; }

    public sealed class HealthDatabase
    {
        public bool Reachable { get; set; }
    }

    public sealed class HealthCatalog
    {
        public bool Ready { get; set; }
        public double? AgeHours { get; set; }
    }

    public sealed class HealthClaude
    {
        public string? Mode { get; set; }
    }

    /// <summary>Een korte Nederlandse samenvatting voor het Instellingen-scherm.</summary>
    public string Describe()
    {
        var database = Database?.Reachable == true ? "bereikbaar" : "NIET bereikbaar";
        var catalog = Catalog?.Ready == true
            ? Catalog.AgeHours is { } age ? $"geladen ({age.ToString("0.#", Formatting.Dutch)} uur oud)" : "geladen"
            : "nog niet geladen";
        var head = IsHealthy ? "Verbonden met de server." : "De server antwoordt, maar heeft een probleem.";
        return $"{head}\nDatabase: {database}\nCatalogus: {catalog}\nClaude: {Claude?.Mode ?? "onbekend"}";
    }
}
