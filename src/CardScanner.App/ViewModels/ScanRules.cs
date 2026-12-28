using CardScanner.Core;

namespace CardScanner.App.ViewModels;

/// <summary>Wat de scanwachtrij met een herkende kaart doet.</summary>
public enum ScanDecision
{
    /// <summary>Gewoon klaarzetten om te bekijken.</summary>
    Review,

    /// <summary>Goedkoop en Claude is zeker: meteen in de wachtrij op de server.</summary>
    AutoQueue,

    /// <summary>Waardevol en de conditie is onzeker: eerst een foto van de achterkant.</summary>
    AskForBack,
}

/// <summary>
/// De vuistregels voor snel scannen: goedkope kaarten waarvan Claude zeker is gaan zonder bekijken in de wachtrij
/// (onder € 0,50 is redelijk zeker van de kaart al genoeg), en bij een waardevolle kaart met een onzekere conditie
/// vraagt de app eerst om de achterkant (daar zie je witte randen en hoeken het best).
/// </summary>
public static class ScanRules
{
    /// <summary>Tot en met deze voorgestelde prijs gaat een zekere kaart automatisch in de wachtrij.</summary>
    public const decimal AutoQueueMaxPrice = 1.00m;

    /// <summary>Onder deze voorgestelde prijs is "redelijk zeker" van de kaart genoeg: de conditie maakt dan weinig uit.</summary>
    public const decimal CheapAutoQueueBelowPrice = 0.50m;

    /// <summary>Meer dan deze zekerheid over naam, set en nummer is genoeg voor een kaart onder <see cref="CheapAutoQueueBelowPrice"/>.</summary>
    public const double CheapIdentification = 0.6;

    /// <summary>Vanaf deze waarde (voorgestelde prijs of trend) vraagt de app de achterkant als de conditie onzeker is.</summary>
    public const decimal AskForBackMinValue = 5.00m;

    /// <summary>Zo zeker moet Claude zijn van naam, set en nummer om automatisch in de wachtrij te zetten.</summary>
    public const double SureIdentification = 0.9;

    /// <summary>Vanaf deze zekerheid over de conditie geldt die als "vrij zeker".</summary>
    public const double SureCondition = 0.8;

    public static ScanDecision Decide(ScanResult result, bool hasBack)
    {
        if (result.Recognition is not { } recognition || Card(result) is not { IdProduct: > 0 })
        {
            return ScanDecision.Review;
        }

        var conditionSure = recognition.ConditionConfidence >= SureCondition;
        if (!conditionSure && !hasBack && Value(result) >= AskForBackMinValue)
        {
            return ScanDecision.AskForBack;
        }

        // Foil of reverse holo (de duurdere prijs) laat Teake altijd zelf controleren: Claude ziet glans soms ten onrechte als foil.
        if (HasSpecialFinish(Card(result)!.Game, recognition))
        {
            return ScanDecision.Review;
        }

        // Spotgoedkoop en redelijk zeker van de kaart: niet meer laten goedkeuren, ook als de conditie onzeker is.
        if (result.SuggestedPrice is > 0m and < CheapAutoQueueBelowPrice && recognition.Confidence > CheapIdentification)
        {
            return ScanDecision.AutoQueue;
        }

        return conditionSure
               && recognition.Confidence >= SureIdentification
               && result.SuggestedPrice is > 0m and <= AutoQueueMaxPrice
            ? ScanDecision.AutoQueue
            : ScanDecision.Review;
    }

    /// <summary>
    /// Het wachtrij-item zoals Claude het herkende, met de voorgestelde prijs (zoals "In wachtrij zetten" op het
    /// Resultaat-scherm zonder aanpassingen). Null als er geen product of prijs is.
    /// </summary>
    public static QueueItemRequest? BuildQueueRequest(ScanResult result, int quantity)
    {
        if (result.Recognition is not { } recognition
            || Card(result) is not { IdProduct: > 0 } card
            || result.SuggestedPrice is not > 0m)
        {
            return null;
        }

        var prices = result.Prices;
        var foil = UsesFoilPrices(card.Game, recognition) && (prices?.TrendFoil ?? prices?.LowFoil ?? prices?.Avg30Foil) is not null;
        return new QueueItemRequest
        {
            ScanId = result.ScanId,
            Game = card.Game,
            IdProduct = card.IdProduct!.Value,
            Name = card.Name,
            SetCode = card.SetCode,
            SetName = card.SetName,
            CollectorNumber = card.CollectorNumber,
            ImageUrl = card.ImageUrl,
            Condition = recognition.Condition,
            Language = recognition.Language,
            IsFoil = recognition.IsFoil,
            IsFirstEdition = recognition.IsFirstEdition,
            IsReverseHolo = recognition.IsReverseHolo,
            Quantity = quantity,
            Price = result.SuggestedPrice!.Value,
            TrendSnapshot = foil ? prices?.TrendFoil : prices?.Trend,
            LowSnapshot = foil ? prices?.LowFoil : prices?.Low,
            Avg30Snapshot = foil ? prices?.Avg30Foil : prices?.Avg30,
        };
    }

    /// <summary>De waarde voor "is dit een waardevolle kaart": de hoogste van voorgestelde prijs en trend.</summary>
    public static decimal Value(ScanResult result)
    {
        var trend = result.Recognition is { } r && Card(result) is { } card && UsesFoilPrices(card.Game, r)
            ? result.Prices?.TrendFoil ?? result.Prices?.Trend
            : result.Prices?.Trend;
        return Math.Max(result.SuggestedPrice ?? 0, trend ?? 0);
    }

    /// <summary>"FOIL" (Magic), "REVERSE HOLO" of "HOLO" (Pokemon) als Claude die afwerking zag; anders null.</summary>
    public static string? FinishLabel(RecognitionResult? recognition) => recognition switch
    {
        null => null,
        { Game: Game.Pokemon, IsReverseHolo: true } => "REVERSE HOLO",
        { Game: Game.Pokemon, IsFoil: true } => "HOLO",
        { Game: Game.Magic, IsFoil: true } => "FOIL",
        _ => null,
    };

    /// <summary>Een afwerking die de prijs bepaalt: foil bij Magic, reverse holo bij Pokemon.</summary>
    public static bool HasSpecialFinish(Game game, RecognitionResult recognition) => UsesFoilPrices(game, recognition);

    private static CardCandidate? Card(ScanResult result) => result.SelectedCandidate ?? result.Candidates.FirstOrDefault();

    private static bool UsesFoilPrices(Game game, RecognitionResult recognition) =>
        game == Game.Pokemon ? recognition.IsReverseHolo : recognition.IsFoil;
}
