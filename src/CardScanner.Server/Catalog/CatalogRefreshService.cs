using Microsoft.Extensions.Options;

namespace CardScanner.Server.Catalog;

/// <summary>
/// Ververst de catalogus bij het opstarten (bestanden ouder dan Catalog:MaxAge, standaard 24 uur) en daarna periodiek
/// (elke Catalog:CheckInterval wordt gekeken of er iets verouderd is, dus in de praktijk dagelijks).
/// </summary>
public sealed class CatalogRefreshService(CatalogService catalog, IOptions<CatalogOptions> options, ILogger<CatalogRefreshService> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield(); // het opstarten van de server niet ophouden

        using var timer = new PeriodicTimer(options.Value.CheckInterval);
        do
        {
            try
            {
                await catalog.RefreshAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "Catalogus verversen mislukt; volgende poging over {Interval}", options.Value.CheckInterval);
            }

            try
            {
                // Na het laden: setnamen voor kandidaten op naam (snel uit de cache, de eerste keer via TCGdex).
                await catalog.LearnPokemonExpansionsAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Pokemon-sets leren mislukt; volgende poging over {Interval}", options.Value.CheckInterval);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
