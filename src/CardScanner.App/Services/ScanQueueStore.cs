using System.Text.Json;
using CardScanner.Core;

namespace CardScanner.App.Services;

/// <summary>Eén foto uit de scanwachtrij zoals hij op het toestel bewaard wordt.</summary>
/// <remarks>Status is de naam van een <c>ScanJobStatus</c>; de foto-paden wijzen naar bestanden van de store.</remarks>
public sealed record StoredScanJob(
    int Number,
    int Quantity,
    Game? GameHint,
    string PhotoPath,
    string? BackPath,
    string Status,
    ScanResult? Result,
    string? Error);

/// <summary>Bewaart de scanwachtrij op het toestel, zodat hij een herstart van de app overleeft.</summary>
public interface IScanQueueStore
{
    /// <summary>De bewaarde lijst (leeg als er niets is of het bestand onleesbaar is).</summary>
    IReadOnlyList<StoredScanJob> Load();

    /// <summary>Vervangt de bewaarde lijst; een lege lijst verwijdert het bestand.</summary>
    void Save(IReadOnlyList<StoredScanJob> jobs);

    /// <summary>Zet een foto in de vaste opslag van de app en geeft het pad.</summary>
    string SavePhoto(byte[] jpeg);

    /// <summary>De bytes van een bewaarde foto, of null als hij er niet (meer) is.</summary>
    byte[]? ReadPhoto(string path);

    void DeletePhoto(string path);
}

/// <summary>
/// De scanwachtrij als JSON in <c>scanqueue.json</c> en de foto's in de submap <c>scanqueue</c> van een vaste map
/// (in de app <c>FileSystem.AppDataDirectory</c>, niet de cache: die mag Android zelf opruimen).
/// </summary>
public sealed class FileScanQueueStore(string directory) : IScanQueueStore
{
    private readonly string _file = Path.Combine(directory, "scanqueue.json");
    private readonly string _photos = Path.Combine(directory, "scanqueue");

    public IReadOnlyList<StoredScanJob> Load()
    {
        List<StoredScanJob> jobs;
        try
        {
            jobs = File.Exists(_file)
                ? JsonSerializer.Deserialize<List<StoredScanJob>>(File.ReadAllText(_file), CardScannerJson.Options) ?? []
                : [];
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            // Onleesbaar: opzij zetten (niet stil overschrijven) en met een lege lijst verder; de app mag niet crashen.
            TryIo(() => File.Move(_file, _file + ".bad", overwrite: true));
            return [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }

        // Foto's die bij geen enkele bewaarde foto horen (bv. na een crash tijdens het bewaren) opruimen.
        var used = jobs.SelectMany(j => new[] { j.PhotoPath, j.BackPath }).OfType<string>()
            .Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        TryIo(() =>
        {
            if (Directory.Exists(_photos))
            {
                foreach (var photo in Directory.EnumerateFiles(_photos).Where(p => !used.Contains(Path.GetFullPath(p))).ToList())
                {
                    TryIo(() => File.Delete(photo));
                }
            }
        });

        return jobs;
    }

    public void Save(IReadOnlyList<StoredScanJob> jobs)
    {
        if (jobs.Count == 0)
        {
            File.Delete(_file);
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        var temp = _file + ".tmp"; // eerst volledig schrijven, dan vervangen: nooit een half bestand
        File.WriteAllText(temp, JsonSerializer.Serialize(jobs, CardScannerJson.Options));
        File.Move(temp, _file, overwrite: true);
    }

    public string SavePhoto(byte[] jpeg)
    {
        Directory.CreateDirectory(_photos);
        var path = Path.Combine(_photos, $"{Guid.NewGuid():N}.jpg");
        File.WriteAllBytes(path, jpeg);
        return path;
    }

    public byte[]? ReadPhoto(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllBytes(path) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void TryIo(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine($"Scanwachtrij-opslag: {ex.Message}");
        }
    }

    public void DeletePhoto(string path)
    {
        // Alleen eigen foto's: een pad van buiten de store (bv. de cache) blijft staan.
        if (Path.GetFullPath(path).StartsWith(Path.GetFullPath(_photos) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(path);
        }
    }
}
