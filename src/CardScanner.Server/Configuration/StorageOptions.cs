namespace CardScanner.Server.Configuration;

/// <summary>Instellingen onder "Storage".</summary>
public sealed class StorageOptions
{
    public const string SectionName = "Storage";

    /// <summary>Map waar de scanfoto's komen. Standaard E:\CardScanner\photos op server.</summary>
    public string PhotoPath { get; set; } = @"E:\CardScanner\photos";

    /// <summary>Map voor de gedownloade catalogus- en prijsbestanden (Scryfall, Cardmarket, TCGdex).</summary>
    public string CachePath { get; set; } = @"C:\CardScanner\cache";
}
