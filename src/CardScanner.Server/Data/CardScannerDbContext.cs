using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace CardScanner.Server.Data;

public class CardScannerDbContext(DbContextOptions<CardScannerDbContext> options) : DbContext(options)
{
    /// <summary>Naam van de index waarmee dubbele queue-items worden samengevoegd.</summary>
    public const string DuplicateMergeIndexName = "IX_QueueItems_DuplicateMerge";

    public DbSet<Scan> Scans => Set<Scan>();
    public DbSet<QueueItem> QueueItems => Set<QueueItem>();
    public DbSet<Sale> Sales => Set<Sale>();
    public DbSet<CardmarketOrder> CardmarketOrders => Set<CardmarketOrder>();
    public DbSet<Listing> Listings => Set<Listing>();
    public DbSet<CardmarketTask> CardmarketTasks => Set<CardmarketTask>();
    public DbSet<Conversation> Conversations => Set<Conversation>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // Enums als leesbare tekst in de database, net als in de JSON.
        configurationBuilder.Properties<Core.Game>().HaveConversion<string>().HaveMaxLength(16);
        configurationBuilder.Properties<Core.Condition>().HaveConversion<string>().HaveMaxLength(2);
        configurationBuilder.Properties<Core.Language>().HaveConversion<string>().HaveMaxLength(24);
        configurationBuilder.Properties<Core.QueueStatus>().HaveConversion<string>().HaveMaxLength(16);

        // We slaan altijd UTC op; datetime(6) onthoudt geen Kind, dus markeer gelezen waarden weer als UTC.
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
        configurationBuilder.Properties<DateTime?>().HaveConversion<UtcDateTimeConverter>();
    }

    private sealed class UtcDateTimeConverter() : ValueConverter<DateTime, DateTime>(
        v => v.Kind == DateTimeKind.Local ? v.ToUniversalTime() : v,
        v => DateTime.SpecifyKind(v, DateTimeKind.Utc));

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Scan>(e =>
        {
            e.ToTable("Scans");
            e.HasKey(x => x.Id);
            e.Property(x => x.FrontPhotoPath).HasMaxLength(500);
            e.Property(x => x.BackPhotoPath).HasMaxLength(500);
            e.Property(x => x.RawClaudeJson).HasColumnType("longtext");
            e.HasIndex(x => x.CreatedAt);
        });

        modelBuilder.Entity<QueueItem>(e =>
        {
            e.ToTable("QueueItems");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.Property(x => x.SetCode).HasMaxLength(16);
            e.Property(x => x.SetName).HasMaxLength(200);
            e.Property(x => x.CollectorNumber).HasMaxLength(32);
            e.Property(x => x.Comment).HasMaxLength(1000);
            e.Property(x => x.Error).HasMaxLength(2000);
            e.Property(x => x.ImageUrl).HasMaxLength(500);
            e.Property(x => x.Price).HasPrecision(10, 2);
            e.Property(x => x.TrendSnapshot).HasPrecision(10, 2);
            e.Property(x => x.LowSnapshot).HasPrecision(10, 2);
            e.Property(x => x.Avg30Snapshot).HasPrecision(10, 2);
            e.Property(x => x.SoldVia).HasMaxLength(32);

            e.HasOne(x => x.Scan).WithMany().HasForeignKey(x => x.ScanId).OnDelete(DeleteBehavior.SetNull);

            e.HasIndex(x => new
            {
                x.Status,
                x.Game,
                x.IdProduct,
                x.Condition,
                x.Language,
                x.IsFoil,
                x.IsFirstEdition,
                x.IsReverseHolo,
            }).HasDatabaseName(DuplicateMergeIndexName);
        });

        modelBuilder.Entity<Sale>(e =>
        {
            e.ToTable("Sales");
            e.HasKey(x => x.Id);
            e.Property(x => x.Price).HasPrecision(10, 2);
            e.Property(x => x.Channel).HasMaxLength(32).IsRequired();
            e.Property(x => x.ExternalRef).HasMaxLength(64);
            e.HasOne(x => x.QueueItem).WithMany(q => q.Sales).HasForeignKey(x => x.QueueItemId).OnDelete(DeleteBehavior.Cascade);
            // Dezelfde verkoop (bv. een Cardmarket-order) twee keer melden telt één keer.
            e.HasIndex(x => new { x.QueueItemId, x.Channel, x.ExternalRef }).IsUnique();
            e.HasIndex(x => x.SoldAt);
        });

        modelBuilder.Entity<CardmarketOrder>(e =>
        {
            e.ToTable("CardmarketOrders");
            e.HasKey(x => x.Shipment);
            e.Property(x => x.Shipment).HasMaxLength(32);
            e.Property(x => x.Buyer).HasMaxLength(100).IsRequired();
            e.Property(x => x.Address).HasMaxLength(1000).IsRequired();
            e.Property(x => x.Articles).HasMaxLength(8000).IsRequired();
            e.Property(x => x.Total).HasPrecision(10, 2);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            e.HasIndex(x => x.Status);
        });

        modelBuilder.Entity<CardmarketTask>(e =>
        {
            e.ToTable("CardmarketTasks");
            e.HasKey(x => x.Id);
            e.Property(x => x.IdArticle).HasMaxLength(64).IsRequired();
            e.Property(x => x.Description).HasMaxLength(300).IsRequired();
            e.Property(x => x.Game).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Error).HasMaxLength(1000);
            e.HasIndex(x => new { x.Status, x.IdArticle });
        });

        modelBuilder.Entity<Listing>(e =>
        {
            e.ToTable("Listings");
            e.HasKey(x => x.Id);
            e.Property(x => x.Channel).HasMaxLength(32).IsRequired();
            e.Property(x => x.ExternalId).HasMaxLength(64).IsRequired();
            e.Property(x => x.Price).HasPrecision(10, 2);
            e.Property(x => x.Error).HasMaxLength(1000);
            e.HasOne(x => x.QueueItem).WithMany().HasForeignKey(x => x.QueueItemId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.QueueItemId, x.Channel }).IsUnique();
            e.HasIndex(x => new { x.Channel, x.ExternalId });
        });

        modelBuilder.Entity<Conversation>(e =>
        {
            e.ToTable("Conversations");
            e.HasKey(x => x.Id);
            e.Property(x => x.Channel).HasMaxLength(32).IsRequired();
            e.Property(x => x.ExternalId).HasMaxLength(128).IsRequired();
            e.Property(x => x.Counterpart).HasMaxLength(100);
            e.Property(x => x.ListingExternalId).HasMaxLength(64);
            e.Property(x => x.LastSender).HasMaxLength(16).IsRequired();
            e.Property(x => x.LastMessageFingerprint).HasMaxLength(64).IsRequired();
            e.Property(x => x.LastMessageExcerpt).HasMaxLength(300);
            e.Property(x => x.Status).HasMaxLength(16).IsRequired();
            e.Property(x => x.Note).HasMaxLength(1000);
            e.HasIndex(x => new { x.Channel, x.ExternalId }).IsUnique();
        });
    }
}
