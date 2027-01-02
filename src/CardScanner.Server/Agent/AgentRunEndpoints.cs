using System.Text.Json;

namespace CardScanner.Server.Agent;

/// <summary>
/// De server-agent (Claude op \\server, elk kwartier via de telefoon) schrijft per run een JSON-bestand
/// naar <c>Agent:RunsPath</c> (standaard <c>C:\CardScanner\logs\agent\runs</c>). Dit endpoint geeft die runs terug,
/// zodat de pc er elk uur een samenvatting van kan maken.
/// </summary>
public static class AgentRunEndpoints
{
    public const string DefaultRunsPath = @"C:\CardScanner\logs\agent\runs";

    public static IEndpointRouteBuilder MapAgentRunEndpoints(this IEndpointRouteBuilder app)
    {
        // GET /api/agent/runs?since=2027-01-02T10:00:00Z  (standaard: het laatste uur)
        app.MapGet("/api/agent/runs", (DateTimeOffset? since, IConfiguration config, TimeProvider time) =>
        {
            var from = since ?? time.GetUtcNow().AddHours(-1);
            var path = config["Agent:RunsPath"] is { Length: > 0 } p ? p : DefaultRunsPath;
            return Results.Ok(ReadRuns(path, from));
        });
        return app;
    }

    public static IReadOnlyList<JsonElement> ReadRuns(string path, DateTimeOffset since)
    {
        var runs = new List<(DateTimeOffset At, JsonElement Run)>();
        if (!Directory.Exists(path))
            return [];

        foreach (var file in Directory.EnumerateFiles(path, "*.json"))
        {
            var info = new FileInfo(file);
            if (info.LastWriteTimeUtc < since.UtcDateTime.AddMinutes(-30))
                continue; // snel overslaan; een run duurt hooguit een kwartier

            JsonElement run;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                run = doc.RootElement.Clone();
            }
            catch (Exception ex) when (ex is JsonException or IOException)
            {
                continue; // run schrijft nog of het bestand is kapot
            }

            var at = run.ValueKind == JsonValueKind.Object
                     && run.TryGetProperty("startedUtc", out var s)
                     && s.ValueKind == JsonValueKind.String
                     && DateTimeOffset.TryParse(s.GetString(), out var parsed)
                ? parsed
                : new DateTimeOffset(info.LastWriteTimeUtc);
            if (at >= since)
                runs.Add((at, run));
        }

        return runs.OrderBy(r => r.At).Select(r => r.Run).ToList();
    }
}
