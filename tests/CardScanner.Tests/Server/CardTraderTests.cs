using System.Text.Json.Nodes;
using CardScanner.Core;
using CardScanner.Server.CardTrader;
using CardScanner.Server.Data;
using CardScanner.Server.Queue;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace CardScanner.Tests.Server;

public sealed class CardTraderTests : IAsyncLifetime
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly FakeCardTrader _api = new();
    private ServiceProvider _services = null!;

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<CardScannerDbContext>(o => o.UseSqlite(_connection));
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<ICardTraderApi>(_api);
        services.AddSingleton<IOptionsMonitor<CardTraderOptions>>(new StaticOptions(new CardTraderOptions { Token = "test" }));
        services.AddSingleton<CardTraderCatalogCache>();
        services.AddScoped<CardTraderSync>();
        services.AddScoped<IInventoryListener>(sp => sp.GetRequiredService<CardTraderSync>());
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

    [Theory]
    [InlineData(Condition.MT, "Mint")]
    [InlineData(Condition.NM, "Near Mint")]
    [InlineData(Condition.EX, "Slightly Played")]
    [InlineData(Condition.GD, "Moderately Played")]
    [InlineData(Condition.LP, "Played")]
    [InlineData(Condition.PL, "Heavily Played")]
    [InlineData(Condition.PO, "Poor")]
    public void Maps_the_condition(Condition condition, string expected) =>
        Assert.Equal(expected, CardTraderMapper.MapCondition(condition, CardTraderMapper.Conditions));

    [Fact]
    public void A_missing_condition_falls_back_to_the_next_worse_one()
    {
        // Zoals in het voorbeeld van CardTrader: geen Mint en geen Heavily Played.
        string[] possible = ["Near Mint", "Slightly Played", "Moderately Played", "Played", "Poor"];
        Assert.Equal("Near Mint", CardTraderMapper.MapCondition(Condition.MT, possible));
        // Cardmarket-PL zonder "Heavily Played" (Pokemon): "Played", niet "Poor".
        Assert.Equal("Played", CardTraderMapper.MapCondition(Condition.PL, possible));
        Assert.Equal("Poor", CardTraderMapper.MapCondition(Condition.PO, possible));
    }

    [Fact]
    public void Properties_use_the_names_of_the_blueprint_and_refuse_what_it_cannot_express()
    {
        var item = Item(Game.Pokemon, 274981, Condition.EX, firstEdition: true);
        var (props, error) = CardTraderMapper.BuildProperties(item, PokemonBlueprint());
        Assert.Null(error);
        Assert.Equal("Slightly Played", props!["condition"]!.GetValue<string>());
        Assert.Equal("en", props["pokemon_language"]!.GetValue<string>());
        Assert.True(props["first_edition"]!.GetValue<bool>());
        Assert.False(props["pokemon_reverse"]!.GetValue<bool>());

        var dutch = Item(Game.Pokemon, 274981, Condition.NM);
        dutch.Language = Language.Dutch;
        Assert.Contains("taal", CardTraderMapper.BuildProperties(dutch, PokemonBlueprint()).Error);

        var foilMagic = Item(Game.Magic, 21192, Condition.NM);
        foilMagic.IsReverseHolo = true;
        Assert.Contains("reverse holo", CardTraderMapper.BuildProperties(foilMagic, MagicBlueprint()).Error);
    }

    [Fact]
    public void A_pokemon_holo_needs_no_foil_property_but_a_magic_foil_does()
    {
        var holo = Item(Game.Pokemon, 274981, Condition.NM);
        holo.IsFoil = true;
        Assert.Null(CardTraderMapper.BuildProperties(holo, PokemonBlueprint()).Error);

        var magicFoil = Item(Game.Magic, 21192, Condition.NM);
        magicFoil.IsFoil = true;
        var (props, _) = CardTraderMapper.BuildProperties(magicFoil, MagicBlueprint());
        Assert.True(props!["mtg_foil"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Posts_matching_items_skips_excluded_ones_and_reports_unknown_cards()
    {
        int bolt, onix, newMagic, unknown;
        using (var scope = _services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CardScannerDbContext>();
            bolt = Add(db, Item(Game.Magic, 21192, Condition.NM, quantity: 2));
            onix = Add(db, Item(Game.Pokemon, 274981, Condition.EX, firstEdition: true));
            newMagic = Add(db, Item(Game.Magic, 21192, Condition.EX));
            unknown = Add(db, Item(Game.Pokemon, 999999, Condition.NM));
        }

        using (var scope = _services.CreateScope())
        {
            var sync = scope.ServiceProvider.GetRequiredService<CardTraderSync>();
            var dry = await sync.PostAsync(new CardTraderPostRequest { DryRun = true, MaxIdPerGame = new() { [Game.Magic] = bolt } }, CancellationToken.None);
            Assert.Equal([bolt, onix, unknown], dry.Results.Select(r => r.ItemId));
            Assert.Empty(_api.Created);

            var summary = await sync.PostAsync(new CardTraderPostRequest { MaxIdPerGame = new() { [Game.Magic] = bolt } }, CancellationToken.None);
            Assert.Equal((2, 1), (summary.Listed, summary.Failed));
            Assert.Contains("geen CardTrader-kaart", summary.Results.Single(r => r.ItemId == unknown).Error);
        }

        Assert.Equal(2, _api.Created.Count);
        var boltProduct = _api.Created[0];
        Assert.Equal((101, 2, "cardscanner:" + bolt), (boltProduct["blueprint_id"]!.GetValue<int>(), boltProduct["quantity"]!.GetValue<int>(), boltProduct["user_data_field"]!.GetValue<string>()));
        Assert.Equal("strict", boltProduct["error_mode"]!.GetValue<string>());

        using (var scope = _services.CreateScope())
        {
            // Nog een keer: wat al op CardTrader staat, wordt niet opnieuw aangeboden.
            var again = await scope.ServiceProvider.GetRequiredService<CardTraderSync>()
                .PostAsync(new CardTraderPostRequest { ItemIds = [bolt, onix] }, CancellationToken.None);
            Assert.Empty(again.Results);
            Assert.DoesNotContain(newMagic, (await scope.ServiceProvider.GetRequiredService<CardScannerDbContext>().Listings.ToListAsync()).Select(l => l.QueueItemId));
        }
    }

    [Fact]
    public async Task A_sale_elsewhere_lowers_the_cardtrader_quantity_and_a_full_sale_removes_the_product()
    {
        var bolt = await ListedBoltAsync(quantity: 3);

        using (var scope = _services.CreateScope())
        {
            var queue = scope.ServiceProvider.GetRequiredService<QueueService>();
            await queue.RecordSaleAsync(bolt, new QueueSaleRequest { Quantity = 1, Channel = QueueSaleRequest.Cardmarket, ExternalRef = "1/1" }, CancellationToken.None);
        }

        Assert.Equal(2, _api.Updated.Single().Changes["quantity"]!.GetValue<int>());

        using (var scope = _services.CreateScope())
        {
            var queue = scope.ServiceProvider.GetRequiredService<QueueService>();
            await queue.RecordSaleAsync(bolt, new QueueSaleRequest { Quantity = 2 }, CancellationToken.None);
            Assert.Empty(await scope.ServiceProvider.GetRequiredService<CardScannerDbContext>().Listings.ToListAsync());
        }

        Assert.Single(_api.Deleted);
    }

    [Fact]
    public async Task Unlisting_by_game_removes_the_product_but_keeps_the_item()
    {
        var bolt = await ListedBoltAsync(quantity: 1);

        using var scope = _services.CreateScope();
        var sync = scope.ServiceProvider.GetRequiredService<CardTraderSync>();
        Assert.Equal(0, (await sync.UnlistAsync(new CardTraderUnlistRequest(), CancellationToken.None)).Removed);
        Assert.Equal(0, (await sync.UnlistAsync(new CardTraderUnlistRequest { Game = Game.Pokemon }, CancellationToken.None)).Removed);

        var result = await sync.UnlistAsync(new CardTraderUnlistRequest { Game = Game.Magic }, CancellationToken.None);

        Assert.Equal((1, 0), (result.Removed, result.Failed));
        Assert.Single(_api.Deleted);
        var db = scope.ServiceProvider.GetRequiredService<CardScannerDbContext>();
        Assert.Empty(await db.Listings.ToListAsync());
        Assert.NotNull(await db.QueueItems.FindAsync(bolt));
    }
    [Fact]
    public async Task A_failed_update_is_retried_later()
    {
        var bolt = await ListedBoltAsync(quantity: 2);
        _api.FailNext = true;

        using (var scope = _services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<QueueService>()
                .RecordSaleAsync(bolt, new QueueSaleRequest { Quantity = 1 }, CancellationToken.None);
            Assert.True((await scope.ServiceProvider.GetRequiredService<CardScannerDbContext>().Listings.SingleAsync()).NeedsSync);
        }

        using (var scope = _services.CreateScope())
        {
            var result = await scope.ServiceProvider.GetRequiredService<CardTraderSync>().SyncOrdersAsync(CancellationToken.None);
            Assert.Equal(1, result.Retried);
            var listing = await scope.ServiceProvider.GetRequiredService<CardScannerDbContext>().Listings.SingleAsync();
            Assert.Equal((false, 1), (listing.NeedsSync, listing.Quantity));
        }
    }

    [Fact]
    public async Task A_cardtrader_order_books_the_sale_once_without_touching_cardtrader_and_a_cancel_restores_the_stock()
    {
        var bolt = await ListedBoltAsync(quantity: 2);
        var productId = _api.NextId - 1;
        _api.Orders.Add(new CardTraderOrder(1, "2026ABC", "paid", [new CardTraderOrderItem(55, productId, 1, 1.20m)]));

        using (var scope = _services.CreateScope())
        {
            var sync = scope.ServiceProvider.GetRequiredService<CardTraderSync>();
            var first = await sync.SyncOrdersAsync(CancellationToken.None);
            var second = await sync.SyncOrdersAsync(CancellationToken.None);
            Assert.Equal((1, 1), (first.Booked, second.AlreadyBooked));
        }

        Assert.Empty(_api.Updated); // CardTrader heeft het aantal zelf al verlaagd
        using (var scope = _services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CardScannerDbContext>();
            Assert.Equal(1, (await db.QueueItems.FindAsync(bolt))!.Quantity);
            Assert.Equal(1, (await db.Listings.SingleAsync()).Quantity);
            var sale = await db.Sales.SingleAsync();
            Assert.Equal(("CardTrader", "2026ABC/55", 1.20m), (sale.Channel, sale.ExternalRef, sale.Price));
        }

        _api.Orders[0] = _api.Orders[0] with { State = "canceled" };
        using (var scope = _services.CreateScope())
        {
            var result = await scope.ServiceProvider.GetRequiredService<CardTraderSync>().SyncOrdersAsync(CancellationToken.None);
            Assert.Equal(1, result.Reverted);
            Assert.Equal(2, (await scope.ServiceProvider.GetRequiredService<CardScannerDbContext>().QueueItems.FindAsync(bolt))!.Quantity);
        }
    }

    [Fact]
    public async Task Deleting_a_listed_item_deletes_the_product()
    {
        var bolt = await ListedBoltAsync(quantity: 1);
        using var scope = _services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<QueueService>().DeleteAsync(bolt, CancellationToken.None);
        Assert.Single(_api.Deleted);
    }

    private async Task<int> ListedBoltAsync(int quantity)
    {
        using var scope = _services.CreateScope();
        var id = Add(scope.ServiceProvider.GetRequiredService<CardScannerDbContext>(), Item(Game.Magic, 21192, Condition.NM, quantity));
        var summary = await scope.ServiceProvider.GetRequiredService<CardTraderSync>().PostAsync(new CardTraderPostRequest { ItemIds = [id] }, CancellationToken.None);
        Assert.Equal(1, summary.Listed);
        return id;
    }

    private static QueueItem Item(Game game, int idProduct, Condition condition, int quantity = 1, bool firstEdition = false) => new()
    {
        Game = game,
        IdProduct = idProduct,
        Name = game == Game.Magic ? "Lightning Bolt" : "Onix",
        SetCode = game == Game.Magic ? "m10" : null,
        SetName = game == Game.Magic ? "Magic 2010" : "Neo Genesis",
        Condition = condition,
        Quantity = quantity,
        Price = 1.25m,
        IsFirstEdition = firstEdition,
        CreatedAt = DateTime.UtcNow,
    };

    private static int Add(CardScannerDbContext db, QueueItem item)
    {
        db.QueueItems.Add(item);
        db.SaveChanges();
        return item.Id;
    }

    private static List<CardTraderProperty> CommonProperties(string prefix) =>
    [
        new("condition", "string", [.. CardTraderMapper.Conditions]),
        new($"{prefix}_language", "string", ["en", "fr", "de", "it", "jp"]),
        new("signed", "boolean", ["true", "false"]),
        new("altered", "boolean", ["true", "false"]),
    ];

    private static CardTraderBlueprint MagicBlueprint() =>
        new(101, "Lightning Bolt", 10, "146", [21192], [.. CommonProperties("mtg"), new("mtg_foil", "boolean", ["true", "false"])]);

    private static CardTraderBlueprint PokemonBlueprint() =>
        new(202, "Onix", 20, "69", [274981], [.. CommonProperties("pokemon"), new("pokemon_reverse", "boolean", ["true", "false"]), new("first_edition", "boolean", ["true", "false"])]);

    private sealed class FakeCardTrader : ICardTraderApi
    {
        public List<JsonObject> Created { get; } = [];
        public List<(long Id, JsonObject Changes)> Updated { get; } = [];
        public List<long> Deleted { get; } = [];
        public List<CardTraderOrder> Orders { get; } = [];
        public long NextId { get; private set; } = 9000;
        public bool FailNext { get; set; }

        public Task<List<(int Id, string Name)>> GetGamesAsync(CancellationToken ct) =>
            Task.FromResult(new List<(int, string)> { (1, "Magic"), (5, "Pokemon") });

        public Task<List<CardTraderExpansion>> GetExpansionsAsync(CancellationToken ct) => Task.FromResult(new List<CardTraderExpansion>
        {
            new(10, 1, "m10", "Magic 2010"),
            new(20, 5, "n1", "Neo Genesis"),
            new(30, 5, "base1", "Base Set"),
        });

        public Task<List<CardTraderBlueprint>> GetBlueprintsAsync(int expansionId, CancellationToken ct) =>
            Task.FromResult(expansionId switch
            {
                10 => new List<CardTraderBlueprint> { MagicBlueprint() },
                20 => [PokemonBlueprint()],
                _ => [],
            });

        public Task<CardTraderProductResult> CreateProductAsync(JsonObject product, CancellationToken ct)
        {
            Created.Add(product);
            return Task.FromResult(new CardTraderProductResult(true, NextId++, "EUR", null));
        }

        public Task<CardTraderProductResult> UpdateProductAsync(long productId, JsonObject changes, CancellationToken ct)
        {
            if (FailNext)
            {
                FailNext = false;
                return Task.FromResult(new CardTraderProductResult(false, null, null, "500 kapot"));
            }

            Updated.Add((productId, changes));
            return Task.FromResult(new CardTraderProductResult(true, productId, "EUR", null));
        }

        public Task<CardTraderProductResult> DeleteProductAsync(long productId, CancellationToken ct)
        {
            Deleted.Add(productId);
            return Task.FromResult(new CardTraderProductResult(true, productId, null, null));
        }

        public Task<List<CardTraderOrder>> GetSellerOrdersAsync(DateOnly from, CancellationToken ct) => Task.FromResult(Orders.ToList());
    }

    private sealed class StaticOptions(CardTraderOptions value) : IOptionsMonitor<CardTraderOptions>
    {
        public CardTraderOptions CurrentValue => value;
        public CardTraderOptions Get(string? name) => value;
        public IDisposable? OnChange(Action<CardTraderOptions, string?> listener) => null;
    }
}
