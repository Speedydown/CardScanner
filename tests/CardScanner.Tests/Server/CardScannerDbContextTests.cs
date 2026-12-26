using CardScanner.Core;
using CardScanner.Server.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace CardScanner.Tests.Server;

public class CardScannerDbContextTests
{
    [Fact]
    public void Migrations_are_up_to_date_with_the_model()
    {
        using var db = new DesignTimeDbContextFactory().CreateDbContext([]);

        Assert.Contains(db.Database.GetMigrations(), m => m.EndsWith("_InitialCreate"));
        Assert.False(db.Database.HasPendingModelChanges(), "Model gewijzigd zonder nieuwe migration: dotnet ef migrations add <Naam>.");
    }

    [Fact]
    public void Model_has_duplicate_merge_index_and_money_precision()
    {
        using var db = new DesignTimeDbContextFactory().CreateDbContext([]);
        var queueItem = db.Model.FindEntityType(typeof(QueueItem))!;

        var index = Assert.Single(queueItem.GetIndexes(), i => i.GetDatabaseName() == CardScannerDbContext.DuplicateMergeIndexName);
        Assert.Equal(
            ["Status", "Game", "IdProduct", "Condition", "Language", "IsFoil", "IsFirstEdition", "IsReverseHolo"],
            index.Properties.Select(p => p.Name));

        foreach (var name in new[] { "Price", "TrendSnapshot", "LowSnapshot", "Avg30Snapshot" })
        {
            var property = queueItem.FindProperty(name)!;
            Assert.Equal(10, property.GetPrecision());
            Assert.Equal(2, property.GetScale());
        }
    }

    [Fact]
    public async Task Stores_scan_and_queue_item_with_enums_as_text()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<CardScannerDbContext>().UseSqlite(connection).Options;

        var scanId = Guid.NewGuid();
        await using (var db = new CardScannerDbContext(options))
        {
            await db.Database.EnsureCreatedAsync();
            db.Scans.Add(new Scan { Id = scanId, CreatedAt = DateTime.UtcNow, Game = Game.Pokemon, FrontPhotoPath = @"E:\CardScanner\photos\a.jpg" });
            db.QueueItems.Add(new QueueItem
            {
                ScanId = scanId,
                Game = Game.Pokemon,
                IdProduct = 42,
                Name = "Pikachu",
                Language = Language.Dutch,
                Condition = Condition.GD,
                IsReverseHolo = true,
                Price = 1.25m,
                CreatedAt = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        await using (var db = new CardScannerDbContext(options))
        {
            var item = await db.QueueItems.Include(q => q.Scan).SingleAsync();
            Assert.Equal(DateTimeKind.Utc, item.CreatedAt.Kind);
            Assert.Equal(DateTimeKind.Utc, item.Scan!.CreatedAt.Kind);
            Assert.Equal(QueueStatus.Queued, item.Status);
            Assert.Equal(Language.Dutch, item.Language);
            Assert.True(item.IsReverseHolo);
            Assert.Equal(scanId, item.Scan!.Id);

            var queued = await db.QueueItems.CountAsync(q =>
                q.Status == QueueStatus.Queued && q.Game == Game.Pokemon && q.IdProduct == 42 && q.Condition == Condition.GD);
            Assert.Equal(1, queued);
        }

        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT Status || '|' || Language || '|' || Condition FROM QueueItems";
        Assert.Equal("Queued|Dutch|GD", (string?)await cmd.ExecuteScalarAsync());
    }
}
