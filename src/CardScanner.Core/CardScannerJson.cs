using System.Text.Json;
using System.Text.Json.Serialization;

namespace CardScanner.Core;

/// <summary>Gedeelde System.Text.Json-instellingen voor app en server: camelCase en enums als string (getallen geweigerd).</summary>
public static class CardScannerJson
{
    public static JsonSerializerOptions Options { get; } = Configure(new JsonSerializerOptions(JsonSerializerDefaults.Web));

    /// <summary>Zet de CardScanner-instellingen op bestaande opties (bv. die van ASP.NET Core).</summary>
    public static JsonSerializerOptions Configure(JsonSerializerOptions options)
    {
        // Vooraan, zodat hij voorgaat op een eventuele andere (soepelere) enum-converter.
        options.Converters.Insert(0, new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false));

        return options;
    }
}
