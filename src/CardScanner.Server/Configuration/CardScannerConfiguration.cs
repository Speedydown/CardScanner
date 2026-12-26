using CardScanner.Server.Data;
using Microsoft.Extensions.Configuration.CommandLine;
using Microsoft.Extensions.Configuration.EnvironmentVariables;
using Microsoft.Extensions.Configuration.Json;

namespace CardScanner.Server.Configuration;

/// <summary>
/// Laadt de geheime instellingen, die nooit in git staan. Volgorde (latere wint):
/// <list type="number">
/// <item>appsettings.json (in de repo, zonder secrets)</item>
/// <item>%USERPROFILE%\.cardscanner\appsettings.Production.json (dev-pc)</item>
/// <item>appsettings.Production.json in de map boven de app (server: C:\CardScanner\appsettings.Production.json)</item>
/// <item>overige env vars en command-line-argumenten (de standaardbronnen van ASP.NET Core)</item>
/// <item>env vars CARDSCANNER_DB en ANTHROPIC_API_KEY</item>
/// </list>
/// </summary>
public static class CardScannerConfiguration
{
    public const string ProductionFileName = "appsettings.Production.json";
    public const string AnthropicApiKeyEnvVar = "ANTHROPIC_API_KEY";

    public static IConfigurationBuilder AddCardScannerSecrets(this IConfigurationBuilder builder) =>
        builder.AddCardScannerSecrets(
            AppContext.BaseDirectory,
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetEnvironmentVariable);

    public static IConfigurationBuilder AddCardScannerSecrets(
        this IConfigurationBuilder builder,
        string appDirectory,
        string? userProfileDirectory,
        Func<string, string?> getEnvironmentVariable)
    {
        // Na appsettings*.json (en user secrets), maar vóór de standaard env-var/command-line-bronnen die daarna komen, zodat
        // die (bv. Storage__PhotoPath) blijven winnen. Let op: WebApplicationBuilder begint met DOTNET_-/ASPNETCORE_-env-vars,
        // dus niet vóór de eerste env-var-bron invoegen (dan zou appsettings.json het productiebestand overschrijven).
        var afterFiles = builder.Sources
            .Select((source, index) => (source, index))
            .LastOrDefault(x => x.source is FileConfigurationSource, (null!, -1))
            .index + 1;
        var insertAt = builder.Sources
            .Select((source, index) => (source, index))
            .FirstOrDefault(x => x.index >= afterFiles && x.source is EnvironmentVariablesConfigurationSource or CommandLineConfigurationSource,
                (null!, builder.Sources.Count))
            .index;
        foreach (var path in GetProductionFilePaths(appDirectory, userProfileDirectory))
        {
            var source = new JsonConfigurationSource { Path = path, Optional = true, ReloadOnChange = false };
            source.ResolveFileProvider(); // absoluut pad, los van de content root
            builder.Sources.Insert(insertAt++, source);
        }

        var overrides = new Dictionary<string, string?>();
        if (getEnvironmentVariable(CardScannerDatabase.ConnectionStringEnvVar) is { Length: > 0 } db)
        {
            overrides[$"ConnectionStrings:{CardScannerDatabase.ConnectionStringName}"] = db;
        }

        if (getEnvironmentVariable(AnthropicApiKeyEnvVar) is { Length: > 0 } apiKey)
        {
            overrides["Anthropic:ApiKey"] = apiKey;
        }

        if (overrides.Count > 0)
        {
            builder.AddInMemoryCollection(overrides);
        }

        return builder;
    }

    /// <summary>De mogelijke plekken van appsettings.Production.json, van laagste naar hoogste prioriteit.</summary>
    public static IReadOnlyList<string> GetProductionFilePaths(string appDirectory, string? userProfileDirectory)
    {
        var paths = new List<string>();
        if (!string.IsNullOrEmpty(userProfileDirectory))
        {
            paths.Add(Path.GetFullPath(Path.Combine(userProfileDirectory, ".cardscanner", ProductionFileName)));
        }

        var parent = Directory.GetParent(Path.TrimEndingDirectorySeparator(Path.GetFullPath(appDirectory)));
        if (parent is not null)
        {
            paths.Add(Path.Combine(parent.FullName, ProductionFileName));
        }

        return paths;
    }
}
