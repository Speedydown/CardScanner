namespace CardScanner.App.Services;

/// <summary>Instellingen van de app (op het toestel bewaard).</summary>
public interface IAppSettings
{
    /// <summary>Basis-URL van de CardScanner-server, bv. <c>http://server:5090</c>.</summary>
    string ServerUrl { get; set; }
}

public static class ServerUrls
{
    public const string Default = "http://server:5090";

    /// <summary>
    /// Maakt een ingevoerde URL netjes: spaties weg, <c>http://</c> ervoor als het schema ontbreekt en geen slash aan het eind.
    /// Geeft false met een Nederlandse melding als het geen geldige http(s)-URL is.
    /// </summary>
    public static bool TryNormalize(string? input, out string url, out string? error)
    {
        url = "";
        error = null;
        var text = input?.Trim() ?? "";
        if (text.Length == 0)
        {
            error = "Vul de server-URL in, bijvoorbeeld http://server:5090.";
            return false;
        }

        if (!text.Contains("://", StringComparison.Ordinal))
        {
            text = "http://" + text;
        }

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https")
            || string.IsNullOrEmpty(uri.Host))
        {
            error = $"'{input?.Trim()}' is geen geldige server-URL. Gebruik bijvoorbeeld http://server:5090 of http://192.168.1.10:5090.";
            return false;
        }

        url = uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
        return true;
    }
}
