using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace CardScanner.Tests.Api;

public sealed class AgentRunApiTests : IDisposable
{
    private readonly CardScannerApiFactory _factory = new();
    private readonly string _runs;

    public AgentRunApiTests() => _runs = Path.Combine(_factory.Root, "agent-runs");

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Runs_GivesOnlyRunsSince_OrderedByStart()
    {
        Directory.CreateDirectory(_runs);
        var now = DateTimeOffset.UtcNow;
        Write("old.json", now.AddHours(-3), "oud");
        Write("b.json", now.AddMinutes(-10), "tweede");
        Write("a.json", now.AddMinutes(-40), "eerste");
        File.WriteAllText(Path.Combine(_runs, "broken.json"), "{ niet af");

        var client = _factory.WithWebHostBuilder(b => b.UseSetting("Agent:RunsPath", _runs)).CreateClient();
        var since = Uri.EscapeDataString(now.AddHours(-1).ToString("O"));
        var runs = await client.GetFromJsonAsync<JsonElement[]>($"/api/agent/runs?since={since}");

        Assert.NotNull(runs);
        Assert.Equal(["eerste", "tweede"], runs.Select(r => r.GetProperty("summary").GetString()));
    }

    [Fact]
    public async Task Runs_MissingFolder_GivesEmptyList()
    {
        var client = _factory.WithWebHostBuilder(b => b.UseSetting("Agent:RunsPath", _runs)).CreateClient();
        var runs = await client.GetFromJsonAsync<JsonElement[]>("/api/agent/runs");
        Assert.NotNull(runs);
        Assert.Empty(runs);
    }

    private void Write(string name, DateTimeOffset started, string summary) =>
        File.WriteAllText(Path.Combine(_runs, name),
            JsonSerializer.Serialize(new { startedUtc = started.ToString("O"), summary, items = Array.Empty<object>() }));
}
