using CardScanner.Server.Configuration;

namespace CardScanner.Server.Recognition;

public static class RecognitionServiceCollectionExtensions
{
    /// <summary>Registreert <see cref="ICardRecognizer"/>: de CLI- of de API-implementatie, volgens Claude:Mode (standaard Cli).</summary>
    public static IServiceCollection AddCardRecognition(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<ClaudeOptions>(configuration.GetSection(ClaudeOptions.SectionName));
        services.PostConfigure<ClaudeOptions>(o =>
        {
            // Anthropic:ApiKey (appsettings.Production.json of de env var ANTHROPIC_API_KEY, zie CardScannerConfiguration).
            if (string.IsNullOrWhiteSpace(o.ApiKey))
            {
                o.ApiKey = configuration["Anthropic:ApiKey"];
            }
        });

        services.AddHttpClient<ClaudeApiRecognizer>(ClaudeApiRecognizer.HttpClientName, http =>
            // De eigen time-out (Claude:TimeoutSeconds) zit in de recognizer; deze is alleen een vangnet.
            http.Timeout = TimeSpan.FromMinutes(10));
        services.AddSingleton<ClaudeCliRecognizer>();

        services.AddTransient<ICardRecognizer>(sp =>
        {
            var mode = configuration.GetSection(ClaudeOptions.SectionName).GetValue(nameof(ClaudeOptions.Mode), ClaudeMode.Cli);
            return mode == ClaudeMode.Api
                ? sp.GetRequiredService<ClaudeApiRecognizer>()
                : sp.GetRequiredService<ClaudeCliRecognizer>();
        });

        return services;
    }
}
