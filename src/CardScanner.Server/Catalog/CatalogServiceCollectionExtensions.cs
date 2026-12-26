using System.Net;
using CardScanner.Core;
using CardScanner.Server.Configuration;
using CardScanner.Server.Pricing;

namespace CardScanner.Server.Catalog;

public static class CatalogServiceCollectionExtensions
{
    /// <summary>Registreert catalogus, prijzen, de TCGdex-client en (optioneel) de achtergrondtaak die de bestanden ververst.</summary>
    public static IServiceCollection AddCardCatalog(this IServiceCollection services, IConfiguration configuration, bool addRefreshService = true)
    {
        services.Configure<StorageOptions>(configuration.GetSection(StorageOptions.SectionName));
        services.Configure<CatalogOptions>(configuration.GetSection(CatalogOptions.SectionName));
        services.Configure<PricingOptions>(configuration.GetSection(PricingOptions.SectionName));
        services.AddSingleton(TimeProvider.System);

        // Downloads: ruime time-out (Scryfall bulk data is tientallen MB). TCGdex: kort, want dat zit in de scan-request.
        AddCatalogHttpClient(services, configuration, CatalogDownloader.HttpClientName, TimeSpan.FromMinutes(30));
        AddCatalogHttpClient(services, configuration, TcgdexClient.HttpClientName, TimeSpan.FromSeconds(15));

        services.AddSingleton<CatalogDownloader>();
        services.AddSingleton<TcgdexClient>();
        services.AddSingleton<IPokemonCardLookup>(sp => sp.GetRequiredService<TcgdexClient>());
        services.AddSingleton<CatalogService>();
        services.AddSingleton<PriceService>();
        if (addRefreshService)
        {
            services.AddHostedService<CatalogRefreshService>();
        }

        return services;
    }

    private static void AddCatalogHttpClient(IServiceCollection services, IConfiguration configuration, string name, TimeSpan timeout) =>
        services.AddHttpClient(name, http =>
            {
                var options = configuration.GetSection(CatalogOptions.SectionName).Get<CatalogOptions>() ?? new CatalogOptions();
                http.DefaultRequestHeaders.UserAgent.ParseAdd(options.UserAgent);
                http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
                http.DefaultRequestHeaders.Accept.ParseAdd("*/*;q=0.8");
                http.Timeout = timeout;
            })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All });

    /// <summary><c>GET /api/cards/search?q=&amp;game=</c>: printings met prijzen (game = Magic of Pokemon, standaard Magic).</summary>
    public static IEndpointRouteBuilder MapCardCatalogEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/cards/search", (string? q, string? game, CatalogService catalog) =>
        {
            if (string.IsNullOrWhiteSpace(q))
            {
                return Results.BadRequest(new { error = "q is verplicht" });
            }

            var g = Game.Magic;
            if (!string.IsNullOrWhiteSpace(game) && (char.IsAsciiDigit(game[0]) || !Enum.TryParse(game, ignoreCase: true, out g)))
            {
                return Results.BadRequest(new { error = "game moet Magic of Pokemon zijn" });
            }

            if (!catalog.IsReady)
            {
                return Results.Problem("De kaartcatalogus wordt nog geladen; probeer het zo opnieuw.", statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            return Results.Ok(catalog.Search(g, q));
        });

        return app;
    }
}
