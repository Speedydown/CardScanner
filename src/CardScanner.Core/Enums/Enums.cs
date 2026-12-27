using System.Text.Json.Serialization;

namespace CardScanner.Core;

/// <summary>Het kaartspel waar een kaart bij hoort.</summary>
[JsonConverter(typeof(StrictStringEnumConverter<Game>))]
public enum Game
{
    Magic,
    Pokemon,
}

/// <summary>Cardmarket-conditieschaal, van best naar slechtst.</summary>
[JsonConverter(typeof(StrictStringEnumConverter<Condition>))]
public enum Condition
{
    /// <summary>Mint</summary>
    MT,
    /// <summary>Near Mint</summary>
    NM,
    /// <summary>Excellent</summary>
    EX,
    /// <summary>Good</summary>
    GD,
    /// <summary>Light Played</summary>
    LP,
    /// <summary>Played</summary>
    PL,
    /// <summary>Poor</summary>
    PO,
}

/// <summary>De talen die Cardmarket ondersteunt (de waarde is het Cardmarket idLanguage).</summary>
[JsonConverter(typeof(StrictStringEnumConverter<Language>))]
public enum Language
{
    English = 1,
    French = 2,
    German = 3,
    Spanish = 4,
    Italian = 5,
    SimplifiedChinese = 6,
    Japanese = 7,
    Portuguese = 8,
    Russian = 9,
    Korean = 10,
    TraditionalChinese = 11,
    Dutch = 12,
}

/// <summary>Status van een item in de verkoopwachtrij.</summary>
[JsonConverter(typeof(StrictStringEnumConverter<QueueStatus>))]
public enum QueueStatus
{
    Queued,
    Posting,
    Posted,
    Failed,

    /// <summary>Verkocht (op Cardmarket of elders): niet meer in de voorraad.</summary>
    Sold,
}

/// <summary>
/// Enums als string in JSON; getallen worden geweigerd, zodat <c>"condition": 100</c> geen ongeldige waarde oplevert.
/// </summary>
public sealed class StrictStringEnumConverter<TEnum>() : JsonStringEnumConverter<TEnum>(namingPolicy: null, allowIntegerValues: false)
    where TEnum : struct, Enum;
