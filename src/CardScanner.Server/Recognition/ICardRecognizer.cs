using CardScanner.Core;
using CardScanner.Server.Data;

namespace CardScanner.Server.Recognition;

/// <summary>Herkent een kaart (spel, printing, taal, conditie) op een foto van de voorkant en optioneel de achterkant.</summary>
public interface ICardRecognizer
{
    /// <param name="front">Foto van de voorkant (JPEG, PNG of WebP).</param>
    /// <param name="back">Optionele foto van de achterkant.</param>
    /// <exception cref="ClaudeRecognitionException">Claude gaf geen bruikbaar antwoord, of de aanroep mislukte.</exception>
    Task<RecognitionResult> RecognizeAsync(byte[] front, byte[]? back, CancellationToken cancellationToken);

    /// <summary>
    /// Vergelijkt de foto met de afbeeldingen van kandidaat-printings en kiest welke dezelfde printing is (afbeelding,
    /// tekstvak, setsymbool, rand). Null als de implementatie dat niet kan of geen enkele duidelijk past.
    /// </summary>
    /// <param name="candidates">De afbeeldingen van de kandidaten, in volgorde; de keuze is een index in deze lijst.</param>
    Task<PrintingChoice?> PickPrintingAsync(byte[] front, IReadOnlyList<byte[]> candidates, CancellationToken cancellationToken) =>
        Task.FromResult<PrintingChoice?>(null);
}

/// <summary>De kandidaat (index, vanaf 0) die volgens Claude dezelfde printing is als de foto, met de reden.</summary>
public sealed record PrintingChoice(int Index, string? Reason);

/// <summary>De herkenning is mislukt (proces/API-fout, time-out of onbruikbaar antwoord).</summary>
public class ClaudeRecognitionException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Claude antwoordde, maar het antwoord is geen geldige herkenning.</summary>
public sealed class ClaudeResponseException(string message, string? rawText, Exception? inner = null)
    : ClaudeRecognitionException(message, inner)
{
    /// <summary>De ruwe tekst die niet te parsen was (voor diagnose; bevat nooit secrets).</summary>
    public string? RawText { get; } = rawText;
}

public static class ScanRecognitionExtensions
{
    /// <summary>Legt de herkenning vast op de scan: het spel en de ruwe Claude-JSON (Scans.RawClaudeJson).</summary>
    public static void ApplyRecognition(this Scan scan, RecognitionResult recognition)
    {
        scan.Game = recognition.Game;
        scan.RawClaudeJson = recognition.RawJson;
    }
}
