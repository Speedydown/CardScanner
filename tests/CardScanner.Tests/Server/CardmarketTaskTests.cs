using CardScanner.Core;
using CardScanner.Server.Data;
using CardScanner.Server.Queue;
using CardScanner.Server.Sales;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CardScanner.Tests.Server;

public sealed class CardmarketTaskTests : IAsyncLifetime
{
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
        services.AddScoped<CardmarketTaskService>();
        services.AddScoped<IInventoryListener>(sp => sp.GetRequiredService<CardmarketTaskService>());
        _services = services.BuildServiceProvider();
        using var scope = _services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<CardScannerDbContext>().Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync()
    {
        await _services.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task A_sale_elsewhere_creates_one_task_that_follows_later_changes_and_done_updates_the_listing()
    {
        var id = await ImportedItemAsync("1001", quantity: 3);

        await SellElsewhereAsync(id, 1);
        await SellElsewhereAsync(id, 1);
        var task = Assert.Single(await TasksAsync(CardmarketTaskStatus.Open));
        Assert.Equal(("1001", 3, 1, "Shock"), (task.IdArticle, task.FromQuantity, task.TargetQuantity, task.Name));

        // Een Cardmarket-verkoop van de laatste: Cardmarket gaat zelf van 3 naar 2, de voorraad naar 0.
        await BookCardmarketAsync("900", 1);
        task = Assert.Single(await TasksAsync(CardmarketTaskStatus.Open));
        Assert.Equal((2, 0), (task.FromQuantity, task.TargetQuantity));

        using var scope = _services.CreateScope();
        Assert.True(await scope.ServiceProvider.GetRequiredService<CardmarketTaskService>().MarkDoneAsync(task.Id, CancellationToken.None));
        Assert.Empty(await TasksAsync(CardmarketTaskStatus.Open));
        var listing = await scope.ServiceProvider.GetRequiredService<CardScannerDbContext>().Listings.SingleAsync();
        Assert.Equal(0, listing.Quantity);
    }

    [Fact]
    public async Task A_cardmarket_sale_and_its_cancellation_need_no_task()
    {
        await ImportedItemAsync("2002", quantity: 2);

        await BookCardmarketAsync("901", 1);
        using (var scope = _services.CreateScope())
        {
            Assert.Equal(1, (await scope.ServiceProvider.GetRequiredService<CardScannerDbContext>().Listings.SingleAsync()).Quantity);
            await scope.ServiceProvider.GetRequiredService<CardmarketSaleBooker>().CancelAsync("901", CancellationToken.None);
        }

        using (var scope = _services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CardScannerDbContext>();
            Assert.Equal(2, (await db.Listings.SingleAsync()).Quantity);
            Assert.Equal(2, (await db.QueueItems.SingleAsync()).Quantity);
        }

        Assert.Empty(await TasksAsync(null));
    }

    [Fact]
    public async Task Undoing_the_change_cancels_the_task_and_items_without_a_cardmarket_listing_are_ignored()
    {
        var id = await ImportedItemAsync("3003", quantity: 1);
        int scanned;
        using (var scope = _services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CardScannerDbContext>();
            var item = new QueueItem { Name = "Forest", IdProduct = 5, Quantity = 1, Price = 0.1m, CreatedAt = DateTime.UtcNow };
            db.QueueItems.Add(item);
            await db.SaveChangesAsync();
            scanned = item.Id;
        }

        await SellElsewhereAsync(scanned, 1);
        Assert.Empty(await TasksAsync(null));

        using (var scope = _services.CreateScope())
        {
            var queue = scope.ServiceProvider.GetRequiredService<QueueService>();
            await queue.RecordSaleAsync(id, new QueueSaleRequest { Quantity = 1, ExternalRef = "x/1" }, CancellationToken.None);
            Assert.Single(await TasksAsync(CardmarketTaskStatus.Open));
            await queue.RevertSalesAsync(QueueSaleRequest.Elsewhere, "x/", CancellationToken.None);
        }

        Assert.Equal(CardmarketTaskStatus.Cancelled, Assert.Single(await TasksAsync(null)).Status);
    }

    private async Task<int> ImportedItemAsync(string idArticle, int quantity)
    {
        using var scope = _services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CardScannerDbContext>();
        var item = new QueueItem
        {
            Name = "Shock", IdProduct = 100, SetName = "Eighth Edition", Condition = Condition.NM, Language = Language.English,
            Quantity = quantity, Price = 0.2m, Status = QueueStatus.Posted, PostedAt = DateTime.UtcNow, CreatedAt = DateTime.UtcNow,
        };
        db.QueueItems.Add(item);
        db.Listings.Add(new Listing { QueueItem = item, Channel = CardmarketStockImport.Channel, ExternalId = idArticle, Quantity = quantity, Price = 0.2m });
        await db.SaveChangesAsync();
        return item.Id;
    }

    private async Task SellElsewhereAsync(int id, int quantity)
    {
        using var scope = _services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<QueueService>()
            .RecordSaleAsync(id, new QueueSaleRequest { Quantity = quantity }, CancellationToken.None);
    }

    private async Task BookCardmarketAsync(string shipment, int quantity)
    {
        using var scope = _services.CreateScope();
        var result = await scope.ServiceProvider.GetRequiredService<CardmarketSaleBooker>().BookAsync(shipment,
            [new CardmarketSoldArticle(1, quantity, "Shock", "Eighth Edition", null, Language.English, Condition.NM, false, false, false, 0.2m)],
            CancellationToken.None);
        Assert.Equal(1, result.Booked);
    }

    private async Task<List<CardmarketTaskDto>> TasksAsync(CardmarketTaskStatus? status)
    {
        using var scope = _services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<CardmarketTaskService>().ListAsync(status, CancellationToken.None);
    }
}
