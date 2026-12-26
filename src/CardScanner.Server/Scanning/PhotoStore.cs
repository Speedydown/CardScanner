using CardScanner.Server.Configuration;
using CardScanner.Server.Recognition;
using Microsoft.Extensions.Options;

namespace CardScanner.Server.Scanning;

/// <summary>Scanfoto's op disk: {Storage:PhotoPath}\yyyy\MM\{scanId}_{front|back}.jpg (of .png/.webp als de app dat stuurt).</summary>
public sealed class PhotoStore(IOptions<StorageOptions> options)
{
    public const string Front = "front";
    public const string Back = "back";

    /// <summary>Slaat de foto op en geeft het volledige pad.</summary>
    public async Task<string> SaveAsync(Guid scanId, string side, byte[] image, DateTime createdAtUtc, CancellationToken ct)
    {
        var (_, extension) = ImageFormat.Detect(image);
        var dir = Path.Combine(options.Value.PhotoPath, createdAtUtc.ToString("yyyy"), createdAtUtc.ToString("MM"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"{scanId:D}_{side}{extension}");
        await File.WriteAllBytesAsync(path, image, ct);
        return path;
    }

    /// <summary>Het mediatype van een opgeslagen foto, op basis van de extensie.</summary>
    public static string ContentType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".webp" => "image/webp",
        ".gif" => "image/gif",
        _ => "image/jpeg",
    };

    /// <summary>Is het een beeldformaat dat de recognizer accepteert?</summary>
    public static bool IsSupportedImage(byte[] image)
    {
        try
        {
            ImageFormat.Detect(image);
            return true;
        }
        catch (ClaudeRecognitionException)
        {
            return false;
        }
    }
}
