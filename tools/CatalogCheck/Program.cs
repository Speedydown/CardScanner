// Controle met de echte data: downloadt (of hergebruikt) de catalogus in een cache-map en zoekt een paar bekende kaarten op.
// Gebruik: dotnet run --project tools/CatalogCheck -- [cache-map]   (standaard %TEMP%\cardscanner-cache)
// Exitcode 0 = alle checks geslaagd.
using CardScanner.Core;
using CardScanner.Server.Catalog;
using CardScanner.Server.Pricing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

var cacheDir = args.Length > 0 ? args[0] : Path.Combine(Path.GetTempPath(), "cardscanner-cache");
var configuration = new ConfigurationBuilder()
    .AddInMemoryCollection(new Dictionary<string, string?> { ["Storage:CachePath"] = cacheDir })
    .Build();

var services = new ServiceCollection()
    .AddLogging(b => b.AddSimpleConsole(o => o.SingleLine = true).SetMinimumLevel(LogLevel.Information))
    .AddCardCatalog(configuration, addRefreshService: false)
    .BuildServiceProvider();

var catalog = services.GetRequiredService<CatalogService>();
var prices = services.GetRequiredService<PriceService>();
await catalog.RefreshAsync();

var failures = 0;

async Task Check(string label, CardQuery query, Condition condition = Condition.NM, bool foil = false, bool firstEdition = false)
{
    var candidates = await catalog.MatchAsync(query);
    var best = candidates.FirstOrDefault();
    var info = best?.IdProduct is int id ? prices.GetPrices(query.Game, id) : null;
    var suggested = info is null ? null : prices.Suggest(info, condition, Language.English, foil, firstEdition);
    var ok = best?.IdProduct is not null && info?.Trend is > 0 && suggested is not null;
    if (!ok)
    {
        failures++;
    }

    Console.WriteLine($"{(ok ? "OK  " : "FAIL")} {label}: {candidates.Count} kandidaat/kandidaten");
    if (best is not null)
    {
        Console.WriteLine($"     {best.Name} | {best.SetCode} {best.SetName} #{best.CollectorNumber} | idProduct {best.IdProduct} | conf {best.Confidence}");
        Console.WriteLine($"     image {best.ImageUrl}");
    }

    if (info is not null)
    {
        Console.WriteLine($"     trend {info.Trend} low {info.Low} avg30 {info.Avg30} | foil/holo-trend {info.TrendFoil} | voorgesteld ({condition}{(foil ? ", foil" : "")}{(firstEdition ? ", 1st" : "")}) {suggested}");
    }
}

await Check("Magic: Lightning Bolt M10 #146", new CardQuery(Game.Magic, "Lightning Bolt", "M10", null, "146"));
await Check("Magic: Lightning Bolt, alleen setnaam Magic 2010", new CardQuery(Game.Magic, "Lightning Bolt", null, "Magic 2010"), Condition.EX);
await Check("Pokemon: Onix 69/111 Neo Genesis", new CardQuery(Game.Pokemon, "Onix", null, "Neo Genesis", "69/111"));
await Check("Pokemon: Totodile 81/111 Neo Genesis (1st Edition)", new CardQuery(Game.Pokemon, "Totodile", "N1", null, "81/111"), firstEdition: true);

var search = catalog.Search(Game.Pokemon, "Totodile");
Console.WriteLine($"Search Pokemon 'Totodile': {search.Count} resultaten, eerste: {search.FirstOrDefault()?.Card.Name} (trend {search.FirstOrDefault()?.Prices?.Trend})");
var boltSearch = catalog.Search(Game.Magic, "lightning bolt");
Console.WriteLine($"Search Magic 'lightning bolt': {boltSearch.Count} resultaten, met prijs: {boltSearch.Count(r => r.Prices?.Trend is not null)}");
if (search.Count == 0 || boltSearch.Count == 0)
{
    failures++;
}

Console.WriteLine(failures == 0 ? "ALLE CHECKS GESLAAGD" : $"{failures} CHECK(S) MISLUKT");
return failures == 0 ? 0 : 1;
