namespace CardScanner.Server.Recognition;

/// <summary>Bepaalt het beeldformaat aan de eerste bytes (de app stuurt JPEG, maar PNG en WebP werken ook).</summary>
internal static class ImageFormat
{
    public static (string MediaType, string Extension) Detect(byte[] image)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (image.Length >= 3 && image[0] == 0xFF && image[1] == 0xD8 && image[2] == 0xFF)
        {
            return ("image/jpeg", ".jpg");
        }

        if (image.Length >= 8 && image.AsSpan(0, 8).SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }))
        {
            return ("image/png", ".png");
        }

        if (image.Length >= 12 && image.AsSpan(0, 4).SequenceEqual("RIFF"u8) && image.AsSpan(8, 4).SequenceEqual("WEBP"u8))
        {
            return ("image/webp", ".webp");
        }

        if (image.Length >= 6 && (image.AsSpan(0, 6).SequenceEqual("GIF87a"u8) || image.AsSpan(0, 6).SequenceEqual("GIF89a"u8)))
        {
            return ("image/gif", ".gif");
        }

        throw new ClaudeRecognitionException("De foto is geen JPEG, PNG, WebP of GIF.");
    }
}
