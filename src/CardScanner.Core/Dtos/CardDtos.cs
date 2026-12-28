namespace CardScanner.Core;

/// <summary>Een mogelijke printing van een herkende kaart, gekoppeld aan een Cardmarket-product.</summary>
public sealed class CardCandidate
{
    public Game Game { get; set; }

    /// <summary>Cardmarket idProduct; null als er (nog) geen koppeling is.</summary>
    public int? IdProduct { get; set; }

    public string Name { get; set; } = "";
    public string? SetCode { get; set; }
    public string? SetName { get; set; }
    public string? CollectorNumber { get; set; }
    public string? ImageUrl { get; set; }

    /// <summary>Zekerheid tussen 0 en 1.</summary>
    public double Confidence { get; set; }
}

/// <summary>Prijzen uit de publieke Cardmarket price guide (in euro).</summary>
public sealed class PriceInfo
{
    public decimal? Trend { get; set; }
    public decimal? Low { get; set; }
    public decimal? Avg1 { get; set; }
    public decimal? Avg7 { get; set; }
    public decimal? Avg30 { get; set; }
    public decimal? TrendFoil { get; set; }
    public decimal? LowFoil { get; set; }
    public decimal? Avg30Foil { get; set; }

    /// <summary>Waar de prijs vandaan komt, bv. "cardmarket-priceguide".</summary>
    public string? Source { get; set; }
}

/// <summary>Een alternatieve kaart die Claude ook mogelijk acht.</summary>
public sealed class RecognitionAlternative
{
    public string Name { get; set; } = "";
    public string? SetCode { get; set; }
    public string? SetName { get; set; }
    public string? CollectorNumber { get; set; }
    public double Confidence { get; set; }
}

/// <summary>Wat Claude op de foto('s) herkent.</summary>
public sealed class RecognitionResult
{
    public Game Game { get; set; }
    public string Name { get; set; } = "";
    public string? SetCode { get; set; }
    public string? SetName { get; set; }
    public string? CollectorNumber { get; set; }
    public Language Language { get; set; } = Language.English;
    public bool IsFoil { get; set; }
    public bool IsFirstEdition { get; set; }
    public bool IsReverseHolo { get; set; }
    public Condition Condition { get; set; } = Condition.NM;
    public string? ConditionReasoning { get; set; }

    /// <summary>De tekenaar zoals op de kaart gedrukt ("Illus. Rob Alexander"); helpt bij kaarten zonder nummer, zoals oude basic lands.</summary>
    public string? Artist { get; set; }

    /// <summary>Magic: de kleur van de rand ("black", "white", "borderless", ...); scheidt herdrukken met dezelfde afbeelding.</summary>
    public string? BorderColor { get; set; }

    /// <summary>Magic: het laatste jaar uit de copyrightregel ("1993-2003" → 2003); dateert de printing (oude basic lands).</summary>
    public int? CopyrightYear { get; set; }

    /// <summary>Zekerheid over de identificatie (naam, set, nummer), tussen 0 en 1.</summary>
    public double Confidence { get; set; }

    /// <summary>Zekerheid over de conditie, tussen 0 en 1 (0 als Claude het niet opgaf).</summary>
    public double ConditionConfidence { get; set; }

    public List<RecognitionAlternative> Alternatives { get; set; } = [];

    /// <summary>Het ruwe JSON-object van Claude, voor Scans.RawClaudeJson. Gaat niet mee naar de app.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? RawJson { get; set; }
}

/// <summary>Antwoord van <c>POST /api/scan</c>.</summary>
public sealed class ScanResult
{
    public Guid ScanId { get; set; }
    public RecognitionResult? Recognition { get; set; }
    public List<CardCandidate> Candidates { get; set; } = [];
    public CardCandidate? SelectedCandidate { get; set; }
    public PriceInfo? Prices { get; set; }
    public decimal? SuggestedPrice { get; set; }
    public List<string> PhotoUrls { get; set; } = [];
}

/// <summary>Een printing met prijzen, zoals <c>GET /api/cards/search</c> die teruggeeft.</summary>
public sealed class CardSearchResult
{
    public CardCandidate Card { get; set; } = new();
    public PriceInfo? Prices { get; set; }
}

/// <summary>Antwoord van <c>GET /api/prices/suggest</c>: de prijzen van een product en de herberekende voorgestelde prijs.</summary>
public sealed class PriceSuggestion
{
    public Game Game { get; set; }
    public int IdProduct { get; set; }
    public PriceInfo? Prices { get; set; }
    public decimal? SuggestedPrice { get; set; }
}
