using CardScanner.Core;
using CardScanner.Server.Recognition;

namespace CardScanner.Server.Scanning;

/// <summary>
/// Als de catalogus meerdere printings vindt en geen ervan zeker is (geen nummer, verkeerde set), laat Claude de foto
/// vergelijken met de afbeeldingen van die printings. Zo kiest hij bij een basic land zonder nummer de Mountain met
/// dezelfde afbeelding en hetzelfde tekstvak, in plaats van de eerste uit de lijst.
/// </summary>
public sealed class CandidatePicker(
    ICardRecognizer recognizer,
    IHttpClientFactory httpClientFactory,
    ILogger<CandidatePicker> logger)
{
    public const string HttpClientName = "candidate-images";

    /// <summary>Hoeveel kandidaten Claude hooguit vergelijkt (meer afbeeldingen = trager en duurder).</summary>
    public const int MaxCompared = 6;

    /// <summary>Vanaf deze zekerheid van de beste kandidaat is vergelijken niet nodig (set + nummer klopten).</summary>
    public const double SureConfidence = 0.9;

    /// <summary>De zekerheid van een kandidaat die Claude op het oog koos.</summary>
    public const double PickedConfidence = 0.85;

    /// <summary>Moeten de kandidaten met de foto vergeleken worden? Alleen bij twijfel tussen verschillende afbeeldingen.</summary>
    public static bool ShouldCompare(IReadOnlyList<CardCandidate> candidates) =>
        candidates.Count >= 2
        && candidates[0].Confidence < SureConfidence
        && Comparable(candidates).Select(c => c.ImageUrl).Distinct(StringComparer.Ordinal).Count() >= 2;

    private static IEnumerable<CardCandidate> Comparable(IEnumerable<CardCandidate> candidates) =>
        candidates.Where(c => !string.IsNullOrWhiteSpace(c.ImageUrl) && c.IdProduct is not null)
            .DistinctBy(c => c.ImageUrl, StringComparer.Ordinal)
            .Take(MaxCompared);

    /// <summary>
    /// De kandidaten opnieuw geordend: de printing die Claude op de foto herkende voorop. Ongewijzigd als vergelijken
    /// niet nodig is, mislukt of geen duidelijke keuze geeft.
    /// </summary>
    public async Task<List<CardCandidate>> PickAsync(byte[] front, List<CardCandidate> candidates, CancellationToken ct)
    {
        if (!ShouldCompare(candidates))
        {
            return candidates;
        }

        var compared = new List<CardCandidate>();
        var images = new List<byte[]>();
        var http = httpClientFactory.CreateClient(HttpClientName);
        foreach (var candidate in Comparable(candidates))
        {
            try
            {
                images.Add(await http.GetByteArrayAsync(candidate.ImageUrl, ct));
                compared.Add(candidate);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                logger.LogInformation("Afbeelding {Url} niet op te halen: {Message}", candidate.ImageUrl, ex.Message);
            }
        }

        if (compared.Count < 2)
        {
            return candidates;
        }

        PrintingChoice? choice;
        try
        {
            choice = await recognizer.PickPrintingAsync(front, images, ct);
        }
        catch (ClaudeRecognitionException ex)
        {
            logger.LogWarning(ex, "Vergelijken van {Count} printings mislukt; de volgorde van de catalogus blijft", compared.Count);
            return candidates;
        }

        if (choice is null)
        {
            logger.LogInformation("Geen van de {Count} printings past duidelijk bij de foto", compared.Count);
            return candidates;
        }

        var picked = compared[choice.Index];
        logger.LogInformation(
            "Op de foto herkend: {Name} {Set} #{Number} (idProduct {IdProduct}) uit {Count} printings: {Reason}",
            picked.Name, picked.SetCode, picked.CollectorNumber, picked.IdProduct, compared.Count, choice.Reason);
        return Reorder(candidates, picked);
    }

    /// <summary>De gekozen kandidaat voorop met <see cref="PickedConfidence"/>; de rest in de oude volgorde.</summary>
    internal static List<CardCandidate> Reorder(List<CardCandidate> candidates, CardCandidate picked)
    {
        picked.Confidence = Math.Max(picked.Confidence, PickedConfidence);
        return candidates.Where(c => !ReferenceEquals(c, picked)).Prepend(picked).ToList();
    }
}
