using CardScanner.Core;
using CardScanner.Server.Recognition;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace CardScanner.Tests.Recognition;

/// <summary>
/// Echte herkenning van Teakes testfoto's in testdata/local (git-ignored). Draait alleen met
/// <c>CARDSCANNER_LIVE_CLAUDE=Cli</c> (lokaal ingelogde claude of CLAUDE_CODE_OAUTH_TOKEN) of
/// <c>CARDSCANNER_LIVE_CLAUDE=Api</c> (met ANTHROPIC_API_KEY); anders worden ze overgeslagen.
/// </summary>
public sealed class LiveClaudeRecognitionTests(ITestOutputHelper output)
{
    [LiveClaudeFact]
    public async Task Recognizes_onix_neo_genesis_first_edition()
    {
        var result = await RecognizeAsync("onix-69-111.png");

        Assert.Equal(Game.Pokemon, result.Game);
        Assert.Equal("Onix", result.Name);
        Assert.Contains("69", result.CollectorNumber);
        Assert.True(result.IsFirstEdition);
        Assert.InRange(result.Confidence, 0, 1);
        Assert.False(string.IsNullOrWhiteSpace(result.ConditionReasoning));
        Assert.NotNull(result.RawJson);
    }

    [LiveClaudeFact]
    public async Task Recognizes_totodile_neo_genesis()
    {
        var result = await RecognizeAsync("totodile-81-111.png");

        Assert.Equal(Game.Pokemon, result.Game);
        Assert.Equal("Totodile", result.Name);
        Assert.Contains("81", result.CollectorNumber);
    }

    private async Task<RecognitionResult> RecognizeAsync(string file)
    {
        var mode = Environment.GetEnvironmentVariable(LiveClaudeFactAttribute.EnvVar)!;
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Claude:Mode"] = mode, ["Claude:TimeoutSeconds"] = "300" })
            .AddEnvironmentVariables()
            .Build();
        configuration["Anthropic:ApiKey"] ??= Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");

        using var services = new ServiceCollection().AddLogging().AddCardRecognition(configuration).BuildServiceProvider();
        var recognizer = services.GetRequiredService<ICardRecognizer>();
        Assert.IsType(mode.Equals("Api", StringComparison.OrdinalIgnoreCase) ? typeof(ClaudeApiRecognizer) : typeof(ClaudeCliRecognizer), recognizer);

        var photo = await File.ReadAllBytesAsync(Path.Combine(LiveClaudeFactAttribute.TestDataDirectory()!, file));
        var result = await recognizer.RecognizeAsync(photo, null, CancellationToken.None);
        output.WriteLine(result.RawJson);
        return result;
    }
}

public sealed class LiveClaudeFactAttribute : FactAttribute
{
    public const string EnvVar = "CARDSCANNER_LIVE_CLAUDE";

    public LiveClaudeFactAttribute()
    {
        Timeout = 600_000;
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(EnvVar)))
        {
            Skip = $"Live Claude-test: zet {EnvVar}=Cli of Api om hem te draaien.";
        }
        else if (TestDataDirectory() is null)
        {
            Skip = "Live Claude-test: testdata/local met de testfoto's ontbreekt.";
        }
    }

    /// <summary>testdata/local in de repo, gezocht vanaf de testmap omhoog.</summary>
    public static string? TestDataDirectory()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "testdata", "local");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }
}
