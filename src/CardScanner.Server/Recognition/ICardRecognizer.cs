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
}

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
