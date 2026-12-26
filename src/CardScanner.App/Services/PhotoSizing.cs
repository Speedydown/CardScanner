namespace CardScanner.App.Services;

/// <summary>Rekenwerk voor het verkleinen van foto's (zonder platform-code, zodat het te testen is).</summary>
public static class PhotoSizing
{
    /// <summary>De lange zijde na verkleinen.</summary>
    public const int MaxLongSide = 1600;

    /// <summary>JPEG-kwaliteit (0-100) voor de upload.</summary>
    public const int JpegQuality = 85;

    /// <summary>De nieuwe afmetingen met de lange zijde op hoogstens <paramref name="maxLongSide"/>; kleinere foto's blijven gelijk.</summary>
    public static (int Width, int Height) Fit(int width, int height, int maxLongSide = MaxLongSide)
    {
        if (width <= 0 || height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "De foto heeft geen geldige afmetingen.");
        }

        var longSide = Math.Max(width, height);
        if (longSide <= maxLongSide)
        {
            return (width, height);
        }

        var scale = (double)maxLongSide / longSide;
        return (Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
    }

    /// <summary>
    /// De grootste macht van 2 waarmee de foto bij het decoderen nog minstens <paramref name="maxLongSide"/> lang blijft
    /// (Android BitmapFactory.Options.InSampleSize); scheelt geheugen bij foto's van 12+ megapixel.
    /// </summary>
    public static int SampleSize(int width, int height, int maxLongSide = MaxLongSide)
    {
        var longSide = Math.Max(width, height);
        var sample = 1;
        while (longSide / (sample * 2) >= maxLongSide)
        {
            sample *= 2;
        }

        return sample;
    }

    /// <summary>
    /// Wat er met de pixels moet gebeuren voor een EXIF-oriëntatie (1-8): eerst met de klok mee draaien, dan
    /// (als <c>FlipHorizontal</c>) horizontaal spiegelen. Onbekende waarden = niets doen.
    /// </summary>
    public static (int RotateDegrees, bool FlipHorizontal) ExifTransform(int orientation) => orientation switch
    {
        2 => (0, true),
        3 => (180, false),
        4 => (180, true),
        5 => (90, true),
        6 => (90, false),
        7 => (270, true),
        8 => (270, false),
        _ => (0, false),
    };
}
