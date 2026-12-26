using CardScanner.Core;
using CardScanner.Server.Data;
using CardScanner.Server.Queue;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace CardScanner.Tests.Queue;

/// <summary>Duplicate-merge van <see cref="QueueService.AddAsync"/> rechtstreeks tegen SQLite in-memory.</summary>
public sealed class QueueServiceDuplicateMergeTests : IAsyncLifetime
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private CardScannerDbContext _db = null!;
    private QueueService _queue = null!;

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        _db = new CardScannerDbContext(new DbContextOptionsBuilder<CardScannerDbContext>().UseSqlite(_connection).Options);
        await _db.Database.EnsureCreatedAsync();
        _queue = new QueueService(_db, TimeProvider.System);
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private static QueueItemRequest Bolt(Condition condition = Condition.NM, int quantity = 1, decimal price = 1.34m) => new()
    {
        Game = Game.Magic,
        IdProduct = 21192,
        Name = "Lightning Bolt",
        SetCode = "m10",
        CollectorNumber = "146",
        Language = Language.English,
        Condition = condition,
        Quantity = quantity,
        Price = price,
    };

    [Fact]
    public async Task Second_identical_queued_item_increases_quantity()
    {
        var first = await _queue.AddAsync(Bolt(), CancellationToken.None);
        var second = await _queue.AddAsync(Bolt(quantity: 2, price: 9.99m), CancellationToken.None);

        Assert.False(first.Merged);
        Assert.True(second.Merged);
        Assert.Equal(first.Item.Id, second.Item.Id);
        var item = await _db.QueueItems.AsNoTracking().SingleAsync();
        Assert.Equal(3, item.Quantity);
        Assert.Equal(1.34m, item.Price); // de prijs van het bestaande item blijft
        Assert.Equal(QueueStatus.Queued, item.Status);
    }

    [Fact]
    public async Task Different_condition_creates_a_new_item()
    {
        await _queue.AddAsync(Bolt(Condition.NM), CancellationToken.None);
        var ex = await _queue.AddAsync(Bolt(Condition.EX), CancellationToken.None);

        Assert.False(ex.Merged);
        var items = await _db.QueueItems.AsNoTracking().OrderBy(q => q.Id).ToListAsync();
        Assert.Equal([Condition.NM, Condition.EX], items.Select(q => q.Condition));
        Assert.All(items, q => Assert.Equal(1, q.Quantity));
    }

    [Fact]
    public async Task Posted_item_is_not_merged_into()
    {
        var first = await _queue.AddAsync(Bolt(), CancellationToken.None);
        await _queue.MarkPostedAsync(first.Item.Id, CancellationToken.None);

        var second = await _queue.AddAsync(Bolt(), CancellationToken.None);

        Assert.False(second.Merged);
        Assert.NotEqual(first.Item.Id, second.Item.Id);
        var items = await _db.QueueItems.AsNoTracking().OrderBy(q => q.Id).ToListAsync();
        Assert.Equal([QueueStatus.Posted, QueueStatus.Queued], items.Select(q => q.Status));
        Assert.All(items, q => Assert.Equal(1, q.Quantity));
    }
}
