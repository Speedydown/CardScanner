using System.Text.Json.Nodes;
using CardScanner.Core;
using CardScanner.Server.Configuration;
using CardScanner.Server.Data;
using CardScanner.Server.Ebay;
using CardScanner.Server.Queue;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace CardScanner.Tests.Server;

public sealed class EbayTests : IAsyncLifetime
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly FakeEbay _api = new();
    private readonly EbayOptions _options = new() { ClientId = "id", ClientSecret = "secret", RefreshToken = "refresh", LocationPostalCode = "1234AB" };
    private ServiceProvider _services = null!;

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<CardScannerDbContext>(o => o.UseSqlite(_connection));
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IEbayApi>(_api);
        services.AddSingleton<IOptionsMonitor<EbayOptions>>(new StaticOptions(_options));
        services.AddSingleton(Options.Create(new StorageOptions { CachePath = Path.Combine(Path.GetTempPath(), "cs-ebay-test", "cache") }));
        services.AddSingleton<EbayTokenStore>();
        services.AddScoped<EbaySync>();
        services.AddScoped<IInventoryListener>(sp => sp.GetRequiredService<EbaySync>());
        services.AddScoped<QueueService>();
        _services = services.BuildServiceProvider();
        using var scope = _services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<CardScannerDbContext>().Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync()
    {
        await _services.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private static QueueItem Mew() => new()
    {
        Game = Game.Pokemon, IdProduct = 1, Name = "Mew", SetName = "Expedition Base Set", CollectorNumber = "19", Language = Language.English,
        IsFoil = true, Condition = Condition.LP, Quantity = 1, Price = 58.75m, ImageUrl = "https://img/mew.png", CreatedAt = DateTime.UtcNow,
    };

    [Fact]
    public void Title_fits_in_80_characters_and_keeps_the_important_parts()
    {
        var title = EbayMapper.Title(Mew());
        Assert.Equal("Mew #19 Expedition Base Set Holo Pokémon kaart Engels LP", title);

        var item = Mew();
        item.Name = "Dark Blastoise of a very long name that goes on and on";
        item.SetName = "Team Rocket Super Long Set Name Edition";
        var longTitle = EbayMapper.Title(item);
        Assert.True(longTitle.Length <= EbayMapper.MaxTitleLength, longTitle);
        Assert.StartsWith("Dark Blastoise", longTitle);
        Assert.EndsWith("LP", longTitle);
    }

    [Theory]
    [InlineData(Condition.NM, "400010")]
    [InlineData(Condition.EX, "400015")]
    [InlineData(Condition.LP, "400016")]
    [InlineData(Condition.PO, "400017")]
    public void Maps_the_condition_to_the_card_condition_descriptor(Condition condition, string expected) =>
        Assert.Equal(expected, EbayMapper.CardConditionValue(condition));

    [Fact]
    public void Aspects_use_the_values_of_a_selection_list_and_report_unknown_required_ones()
    {
        List<EbayAspect> aspects =
        [
            new("Spel", true, true, false, ["Magic: The Gathering", "Pokémon TCG", "Yu-Gi-Oh!"]),
            new("Taal", false, true, false, ["Duits", "Engels", "Frans"]),
            new("Personage", false, false, false, []),
            new("Afwerking", false, true, false, ["Holo", "Reverse Holo", "Regular"]),
            new("Gegradeerd", false, true, false, ["Ja", "Nee"]),
            new("Productlijn", true, false, false, []),
        ];

        var (result, missing) = EbayMapper.BuildAspects(Mew(), aspects);

        Assert.Equal("Pokémon TCG", result["Spel"]![0]!.GetValue<string>());
        Assert.Equal("Engels", result["Taal"]![0]!.GetValue<string>());
        Assert.Equal("Mew", result["Personage"]![0]!.GetValue<string>());
        Assert.Equal("Holo", result["Afwerking"]![0]!.GetValue<string>());
        Assert.Equal("Nee", result["Gegradeerd"]![0]!.GetValue<string>());
        Assert.Equal(["Productlijn"], missing);
    }

    [Theory]
    [InlineData("https://signin.ebay.com/ws/eBayISAPI.dll?ThirdPartyAuthSucessFailure&isAuthSuccessful=true&code=v%5E1.1%23i%5E1&expires_in=299", "v^1.1#i^1")]
    [InlineData("v%5E1.1%23i", "v^1.1#i")]
    [InlineData("  plain ", "plain")]
    public void Extracts_the_authorization_code(string text, string expected) =>
        Assert.Equal(expected, EbayEndpoints.ExtractCode(text));

    [Fact]
    public async Task Posts_only_expensive_items_and_keeps_quantity_in_sync_until_sold()
    {
        var mew = await AddAsync(Mew());
        var cheap = Mew();
        cheap.Price = 2m;
        await AddAsync(cheap);

        using (var scope = _services.CreateScope())
        {
            var sync = scope.ServiceProvider.GetRequiredService<EbaySync>();
            var dry = await sync.PostAsync(new EbayPostRequest { DryRun = true }, CancellationToken.None);
            Assert.Equal([mew], dry.Results.Select(r => r.ItemId));
            Assert.Empty(_api.Published);

            var result = await sync.PostAsync(new EbayPostRequest(), CancellationToken.None);
            var posted = Assert.Single(result.Results);
            Assert.True(posted.Ok, posted.Error);
            Assert.Equal(67.56m, posted.Price); // 58,75 × 1,15
            Assert.Equal("https://www.ebay.nl/itm/L1", posted.Url);
        }

        Assert.True(_api.LocationCreated);
        var item = _api.Items[$"cardscanner-{mew}"];
        Assert.Equal("400016", item["conditionDescriptors"]![0]!["values"]![0]!.GetValue<string>());
        Assert.Equal("https://img/mew.png", item["product"]!["imageUrls"]![0]!.GetValue<string>());
        Assert.Equal("67.56", _api.Offers.Single()["pricingSummary"]!["price"]!["value"]!.GetValue<string>());

        // Elders verkocht: de advertentie gaat eraf.
        using (var scope = _services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<QueueService>()
                .RecordSaleAsync(mew, new QueueSaleRequest { Quantity = 1 }, CancellationToken.None);
            Assert.Empty(await scope.ServiceProvider.GetRequiredService<CardScannerDbContext>().Listings.ToListAsync());
        }

        Assert.Equal(["O1"], _api.Withdrawn);
        Assert.Contains($"cardscanner-{mew}", _api.Deleted);
    }

    [Fact]
    public async Task Without_a_connection_a_dry_run_only_previews_title_and_price()
    {
        _options.RefreshToken = null;
        await AddAsync(Mew());
        using var scope = _services.CreateScope();
        var result = await scope.ServiceProvider.GetRequiredService<EbaySync>().PostAsync(new EbayPostRequest { DryRun = true }, CancellationToken.None);
        var preview = Assert.Single(result.Results);
        Assert.Equal((true, 67.56m), (preview.Ok, preview.Price));
        Assert.Equal(0, _api.Calls);
    }

    [Fact]
    public async Task A_paid_ebay_order_is_booked_once_without_calling_ebay_and_a_cancel_restores_the_stock()
    {
        var item = Mew();
        item.Quantity = 2;
        var id = await AddAsync(item);
        using (var scope = _services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<EbaySync>().PostAsync(new EbayPostRequest(), CancellationToken.None);
        }

        _api.Orders.Add(new EbayOrder("ORD-1", "PAID", false, [new EbayOrderLine("LI-1", $"cardscanner-{id}", 1, 60m), new EbayOrderLine("LI-2", "other-sku", 1, 5m)]));
        using (var scope = _services.CreateScope())
        {
            var sync = scope.ServiceProvider.GetRequiredService<EbaySync>();
            Assert.Equal(1, (await sync.SyncOrdersAsync(CancellationToken.None)).Booked);
            Assert.Equal((0, 1), ((await sync.SyncOrdersAsync(CancellationToken.None)).Booked, (await sync.SyncOrdersAsync(CancellationToken.None)).AlreadyBooked));
            var db = scope.ServiceProvider.GetRequiredService<CardScannerDbContext>();
            Assert.Equal(1, (await db.QueueItems.SingleAsync()).Quantity);
            Assert.Equal(1, (await db.Listings.SingleAsync()).Quantity);
        }

        Assert.Empty(_api.Updated); // eBay had het eigen aantal al verlaagd

        _api.Orders[0] = _api.Orders[0] with { Cancelled = true };
        using (var scope = _services.CreateScope())
        {
            Assert.Equal(1, (await scope.ServiceProvider.GetRequiredService<EbaySync>().SyncOrdersAsync(CancellationToken.None)).Reverted);
            Assert.Equal(2, (await scope.ServiceProvider.GetRequiredService<CardScannerDbContext>().QueueItems.SingleAsync()).Quantity);
        }
    }

    private async Task<int> AddAsync(QueueItem item)
    {
        using var scope = _services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CardScannerDbContext>();
        db.QueueItems.Add(item);
        await db.SaveChangesAsync();
        return item.Id;
    }

    private sealed class StaticOptions(EbayOptions value) : IOptionsMonitor<EbayOptions>
    {
        public EbayOptions CurrentValue => value;
        public EbayOptions Get(string? name) => value;
        public IDisposable? OnChange(Action<EbayOptions, string?> listener) => null;
    }

    private sealed class FakeEbay : IEbayApi
    {
        public int Calls;
        public bool LocationCreated;
        public Dictionary<string, JsonObject> Items { get; } = [];
        public List<JsonObject> Offers { get; } = [];
        public List<string> Published { get; } = [];
        public List<string> Withdrawn { get; } = [];
        public List<string> Deleted { get; } = [];
        public List<(string Sku, int Quantity, decimal Price)> Updated { get; } = [];
        public List<EbayOrder> Orders { get; } = [];

        public Task<string> GetCategoryTreeIdAsync(string marketplace, CancellationToken ct) { Calls++; return Task.FromResult("146"); }

        public Task<List<EbayCategory>> SuggestCategoriesAsync(string treeId, string query, CancellationToken ct) =>
            Task.FromResult(new List<EbayCategory> { new("1", "Verzamelkaartspellen > Boosters"), new("183454", "Losse kaarten") });

        public Task<List<EbayAspect>> GetAspectsAsync(string treeId, string categoryId, CancellationToken ct) =>
            Task.FromResult(new List<EbayAspect> { new("Spel", true, true, false, ["Pokémon TCG", "Magic: The Gathering"]) });

        public Task<EbayPolicies> GetPoliciesAsync(string marketplace, CancellationToken ct) => Task.FromResult(new EbayPolicies("F", "P", "R"));

        public Task<bool> LocationExistsAsync(string key, CancellationToken ct) => Task.FromResult(LocationCreated);

        public Task CreateLocationAsync(string key, JsonObject location, CancellationToken ct) { LocationCreated = true; return Task.CompletedTask; }

        public Task<string> UploadImageAsync(byte[] image, string fileName, CancellationToken ct) => Task.FromResult("https://i.ebayimg.com/" + fileName);

        public Task PutInventoryItemAsync(string sku, JsonObject item, CancellationToken ct) { Items[sku] = item; return Task.CompletedTask; }

        public Task DeleteInventoryItemAsync(string sku, CancellationToken ct) { Deleted.Add(sku); return Task.CompletedTask; }

        public Task<string> CreateOfferAsync(JsonObject offer, CancellationToken ct) { Offers.Add(offer); return Task.FromResult($"O{Offers.Count}"); }

        public Task<string> PublishOfferAsync(string offerId, CancellationToken ct) { Published.Add(offerId); return Task.FromResult($"L{Published.Count}"); }

        public Task WithdrawOfferAsync(string offerId, CancellationToken ct) { Withdrawn.Add(offerId); return Task.CompletedTask; }

        public Task UpdatePriceQuantityAsync(string sku, string offerId, int quantity, decimal price, CancellationToken ct)
        {
            Updated.Add((sku, quantity, price));
            return Task.CompletedTask;
        }

        public Task<List<EbayOrder>> GetOrdersAsync(DateTime fromUtc, CancellationToken ct) => Task.FromResult(Orders.ToList());
    }
}
