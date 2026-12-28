using CardScanner.Core;
using CardScanner.Server.Catalog;
using CardScanner.Server.Data;
using CardScanner.Server.Pricing;
using CardScanner.Server.Recognition;

namespace CardScanner.Server.Scanning;

/// <summary>
/// Een scan: foto's opslaan, Claude laten herkennen, kandidaten uit de catalogus zoeken en de beste koppelen aan
/// prijzen en een voorgestelde prijs. De Scan komt altijd in de database, ook als de herkenning mislukt.
/// </summary>
public sealed class ScanService(
    CardScannerDbContext db,
    PhotoStore photos,
    ICardRecognizer recognizer,
    CatalogService catalog,
    PriceService prices,
    TimeProvider timeProvider,
    ILogger<ScanService> logger,
    CandidatePicker? picker = null)
{
    public async Task<ScanResult> ScanAsync(byte[] front, byte[]? back, Game? gameHint, CancellationToken ct)
    {
        var scan = new Scan
        {
            Id = Guid.NewGuid(),
            CreatedAt = timeProvider.GetUtcNow().UtcDateTime,
            Game = gameHint ?? Game.Magic,
        };
        scan.FrontPhotoPath = await photos.SaveAsync(scan.Id, PhotoStore.Front, front, scan.CreatedAt, ct);
        if (back is not null)
        {
            scan.BackPhotoPath = await photos.SaveAsync(scan.Id, PhotoStore.Back, back, scan.CreatedAt, ct);
        }

        // De Scan staat in de database zodra de foto's er zijn: een afgebroken request of mislukte herkenning laat geen
        // losse foto's achter. Daarom ook geen request-token bij het opslaan.
        db.Scans.Add(scan);
        await db.SaveChangesAsync(CancellationToken.None);

        RecognitionResult recognition;
        try
        {
            recognition = await recognizer.RecognizeAsync(front, back, ct);
        }
        catch (ClaudeRecognitionException ex)
        {
            logger.LogWarning(ex, "Herkenning van scan {ScanId} mislukt", scan.Id);
            throw new ScanRecognitionFailedException(scan.Id, ex);
        }

        // De gebruiker weet beter welk spel hij scant dan een twijfelende herkenning.
        if (gameHint is { } hint && recognition.Game != hint)
        {
            logger.LogInformation("Scan {ScanId}: Claude zag {Recognized}, de app zegt {Hint}; de hint wint", scan.Id, recognition.Game, hint);
            recognition.Game = hint;
        }

        scan.ApplyRecognition(recognition);

        var result = new ScanResult
        {
            ScanId = scan.Id,
            Recognition = recognition,
            PhotoUrls = back is null
                ? [PhotoUrl(scan.Id, PhotoStore.Front)]
                : [PhotoUrl(scan.Id, PhotoStore.Front), PhotoUrl(scan.Id, PhotoStore.Back)],
        };

        try
        {
            result.Candidates = await catalog.MatchAsync(CardQuery.From(recognition), ct);
        }
        catch (CatalogNotReadyException)
        {
            logger.LogWarning("Scan {ScanId}: de catalogus is nog niet geladen; geen kandidaten", scan.Id);
        }

        // Twijfel tussen printings (geen nummer, verkeerde set): Claude vergelijkt de foto met hun afbeeldingen.
        if (picker is not null)
        {
            result.Candidates = await picker.PickAsync(front, result.Candidates, ct);
        }

        var best = result.Candidates.FirstOrDefault(c => c.IdProduct is not null) ?? result.Candidates.FirstOrDefault();
        result.SelectedCandidate = best;
        if (best?.IdProduct is int idProduct)
        {
            scan.SelectedIdProduct = idProduct;
            result.Prices = prices.GetPrices(recognition.Game, idProduct);

            // Een Magic-printing zonder foil-prijzen bestaat (vrijwel) niet als foil: dan zag Claude glans voor foil aan.
            if (recognition.Game == Game.Magic && recognition.IsFoil && result.Prices is { } p
                && p.TrendFoil is not > 0m && p.LowFoil is not > 0m && p.Avg30Foil is not > 0m)
            {
                logger.LogInformation("Scan {ScanId}: foil herkend, maar idProduct {IdProduct} heeft geen foil-prijzen; foil uitgezet", scan.Id, idProduct);
                recognition.IsFoil = false;
            }

            result.SuggestedPrice = result.Prices is null ? null : prices.Suggest(result.Prices, recognition);
        }

        // De herkenning is klaar: ook als de app intussen afhaakt, die bewaren.
        await db.SaveChangesAsync(CancellationToken.None);
        logger.LogInformation(
            "Scan {ScanId}: {Game} '{Name}' ({Set} {Number}), {Candidates} kandidaten, idProduct {IdProduct}, voorgesteld {Price}",
            scan.Id, recognition.Game, recognition.Name, recognition.SetCode, recognition.CollectorNumber,
            result.Candidates.Count, scan.SelectedIdProduct, result.SuggestedPrice);
        return result;
    }

    public static string PhotoUrl(Guid scanId, string side) => $"/api/photos/{scanId:D}/{side}";
}

/// <summary>De foto's zijn opgeslagen, maar Claude kon de kaart niet herkennen.</summary>
public sealed class ScanRecognitionFailedException(Guid scanId, Exception inner)
    : Exception("De kaart kon niet worden herkend.", inner)
{
    public Guid ScanId { get; } = scanId;
}
