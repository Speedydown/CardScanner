using CardScanner.Core;
using CardScanner.Server.Data;
using CardScanner.Server.Queue;
using CardScanner.Server.Sales;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CardScanner.Tests.Server;

public sealed class CardmarketMailTests : IAsyncLifetime
{
    // Opbouw van een echte SOLD-mail van Cardmarket (koper en bedragen aangepast).
    private const string SoldBody = """
        Hello Teake,

        Buyer123 has made an order with you. The content of the order is shown below. The current status of the order is UNPAID.

        Shipment 1241427197
        Seller: Speedydown
        Buyer: Buyer123
        Status: Unpaid

        Total sale price: 3,72 EUR

        Contents:

        ++++++++++++++++++++++++++++++++++++++++++++++++++++++++++++++++++++++++++++++++++
        1x Vengeful Dead (Scourge) - C - English - NM 0,12 EUR
        2x Elemental Token (Black and Red 5/5) (Shadowmoor) - T - English - EX 0,50 EUR
        1x Weedle (Neo Discovery) - 70 - Common - English - NM - Reverse Holo 0,30 EUR
        Shipping 2,30 EUR
        ++++++++++++++++++++++++++++++++++++++++++++++++++++++++++++++++++++++++++++++++++
        Total 3,72 EUR
        """;

    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private ServiceProvider _services = null!;

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<CardScannerDbContext>(o => o.UseSqlite(_connection));
        services.AddSingleton(TimeProvider.System);
        services.AddScoped<QueueService>();
        services.AddScoped<CardmarketSaleBooker>();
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
    [InlineData("Shipment 1241427197 for PeteTheGatherer: SOLD", CardmarketMailKind.Sold, "1241427197")]
    [InlineData("Shipment #1263579418 for CityOfCards has been cancelled: Shipping deadline expired", CardmarketMailKind.Cancelled, "1263579418")]
    [InlineData("Shipment 1263579418 with CityOfCards: Cancelled", CardmarketMailKind.Cancelled, "1263579418")]
    [InlineData("Shipment 1263579418 with CityOfCards: Cancellation requested", CardmarketMailKind.Other, "1263579418")]
    [InlineData("Shipment 1263579418 for CityOfCards: Please ship", CardmarketMailKind.Other, "1263579418")]
    public void Parses_the_subject(string subject, CardmarketMailKind kind, string shipment)
    {
        var parsed = CardmarketMailParser.ParseSubject(subject);
        Assert.NotNull(parsed);
        Assert.Equal(kind, parsed.Kind);
        Assert.Equal(shipment, parsed.Shipment);
    }

    [Fact]
    public void Other_mails_are_ignored() => Assert.Null(CardmarketMailParser.ParseSubject("Cardmarket message from X"));

    [Fact]
    public void Parses_the_articles_and_skips_shipping_and_total()
    {
        var articles = CardmarketMailParser.ParseArticles(SoldBody);

        Assert.Equal(3, articles.Count);
        var dead = articles[0];
        Assert.Equal((1, "Vengeful Dead", "Scourge", Language.English, Condition.NM, 0.12m),
            (dead.Quantity, dead.Name, dead.Expansion, dead.Language, dead.Condition, dead.Price));
        Assert.Equal(("Elemental Token (Black and Red 5/5)", "Shadowmoor", 2, Condition.EX),
            (articles[1].Name, articles[1].Expansion, articles[1].Quantity, articles[1].Condition));
        var weedle = articles[2];
        Assert.Equal(("Weedle", "Neo Discovery", "70", true, false), (weedle.Name, weedle.Expansion, weedle.Number, weedle.IsReverseHolo, weedle.IsFoil));
    }

    [Fact]
    public async Task A_sold_mail_books_the_matching_items_once_and_a_cancellation_restores_them()
    {
        int dead, deadOtherSet, tokens, weedle, weedleNormal;
        using (var scope = _services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CardScannerDbContext>();
            dead = Add(db, "Vengeful Dead", "Scourge", Condition.NM, 1, QueueStatus.Posted, postedAt: DateTime.UtcNow);
            deadOtherSet = Add(db, "Vengeful Dead", "The List", Condition.NM, 1, QueueStatus.Posted, postedAt: DateTime.UtcNow);
            tokens = Add(db, "Elemental Token (Black and Red 5/5)", "Shadowmoor", Condition.EX, 3, QueueStatus.Posted, postedAt: DateTime.UtcNow);
            weedleNormal = Add(db, "Weedle", "Neo Discovery", Condition.NM, 1, QueueStatus.Posted, game: Game.Pokemon);
            weedle = Add(db, "Weedle", "Neo Discovery", Condition.NM, 1, QueueStatus.Posted, game: Game.Pokemon, reverse: true);
        }

        var sync = new CardmarketMailSync(
            new StaticOptions(new CardmarketMailOptions()), new NoMail(), _services.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<CardmarketMailSync>.Instance);
        var sold = new CardmarketMail(DateTimeOffset.UtcNow.AddHours(-1), "Shipment 1241427197 for Buyer123: SOLD", SoldBody);

        var first = await sync.ProcessAsync([sold], CancellationToken.None);
        var second = await sync.ProcessAsync([sold], CancellationToken.None);

        Assert.Equal((3, 0), (first.Booked, first.Unmatched.Count));
        Assert.Equal((0, 3), (second.Booked, second.AlreadyBooked));
        using (var scope = _services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CardScannerDbContext>();
            Assert.Equal(QueueStatus.Sold, (await db.QueueItems.FindAsync(dead))!.Status);
            Assert.Equal(QueueStatus.Posted, (await db.QueueItems.FindAsync(deadOtherSet))!.Status);
            Assert.Equal(1, (await db.QueueItems.FindAsync(tokens))!.Quantity);
            Assert.Equal(QueueStatus.Sold, (await db.QueueItems.FindAsync(weedle))!.Status);
            Assert.Equal(QueueStatus.Posted, (await db.QueueItems.FindAsync(weedleNormal))!.Status);
            Assert.Equal(3, await db.Sales.CountAsync(s => s.Channel == QueueSaleRequest.Cardmarket && s.ExternalRef!.StartsWith("1241427197/")));
        }

        var cancelled = await sync.ProcessAsync(
            [sold, new CardmarketMail(DateTimeOffset.UtcNow, "Shipment 1241427197 with Buyer123: Cancelled", null)],
            CancellationToken.None);

        Assert.Equal(3, cancelled.Reverted);
        using (var scope = _services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CardScannerDbContext>();
            var deadItem = (await db.QueueItems.FindAsync(dead))!;
            Assert.Equal((QueueStatus.Posted, 1), (deadItem.Status, deadItem.Quantity));
            Assert.Equal(3, (await db.QueueItems.FindAsync(tokens))!.Quantity);
            Assert.Equal(0, await db.Sales.CountAsync());
        }
    }

    [Fact]
    public async Task An_article_without_a_matching_item_is_reported_and_nothing_is_booked()
    {
        using (var scope = _services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CardScannerDbContext>();
            Add(db, "Vengeful Dead", "Scourge", Condition.GD, 1, QueueStatus.Posted); // andere conditie
        }

        using var bookScope = _services.CreateScope();
        var booker = bookScope.ServiceProvider.GetRequiredService<CardmarketSaleBooker>();
        var result = await booker.BookAsync("1", CardmarketMailParser.ParseArticles(SoldBody).Take(1).ToList(), CancellationToken.None);

        Assert.Equal(0, result.Booked);
        Assert.Single(result.Unmatched);
        Assert.Equal(0, await bookScope.ServiceProvider.GetRequiredService<CardScannerDbContext>().Sales.CountAsync());
    }

    [Fact]
    public async Task Sync_is_off_without_credentials()
    {
        var sync = new CardmarketMailSync(new StaticOptions(new CardmarketMailOptions()), new NoMail(),
            _services.GetRequiredService<IServiceScopeFactory>(), NullLogger<CardmarketMailSync>.Instance);
        Assert.False((await sync.SyncAsync(CancellationToken.None)).Enabled);
    }

    private static int Add(CardScannerDbContext db, string name, string set, Condition condition, int quantity, QueueStatus status,
        DateTime? postedAt = null, Game game = Game.Magic, bool reverse = false)
    {
        var item = new QueueItem
        {
            Game = game, IdProduct = 1, Name = name, SetName = set, Condition = condition, Quantity = quantity,
            Price = 0.2m, Status = status, PostedAt = postedAt, IsReverseHolo = reverse, CreatedAt = DateTime.UtcNow,
        };
        db.QueueItems.Add(item);
        db.SaveChanges();
        return item.Id;
    }

    private sealed class NoMail : ICardmarketMailSource
    {
        public Task<List<CardmarketMail>> FetchAsync(CardmarketMailOptions options, CancellationToken ct) => Task.FromResult(new List<CardmarketMail>());
    }

    private sealed class StaticOptions(CardmarketMailOptions value) : IOptionsMonitor<CardmarketMailOptions>
    {
        public CardmarketMailOptions CurrentValue => value;
        public CardmarketMailOptions Get(string? name) => value;
        public IDisposable? OnChange(Action<CardmarketMailOptions, string?> listener) => null;
    }
}
