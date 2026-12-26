using Microsoft.EntityFrameworkCore;

namespace CardScanner.Server.Data;

public static class CardScannerDatabase
{
    public const string ConnectionStringName = "CardScanner";
    public const string ConnectionStringEnvVar = "CARDSCANNER_DB";

    /// <summary>MySQL 8.0.18 op server. Vast i.p.v. AutoDetect, zodat opstarten en migrations maken geen verbinding nodig hebben.</summary>
    public static readonly ServerVersion ServerVersion = new MySqlServerVersion(new Version(8, 0, 18));

    public static DbContextOptionsBuilder Configure(DbContextOptionsBuilder options, string connectionString) =>
        options.UseMySql(connectionString, ServerVersion, mysql => mysql.EnableRetryOnFailure(3));

    public static IServiceCollection AddCardScannerDatabase(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString(ConnectionStringName);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                $"ConnectionStrings:{ConnectionStringName} ontbreekt. Zet de env var {ConnectionStringEnvVar} " +
                "of maak appsettings.Production.json (zie appsettings.Production.example.json).");
        }

        services.AddDbContext<CardScannerDbContext>(o => Configure(o, connectionString));
        return services;
    }

    /// <summary>Past openstaande EF-migrations toe (bij het opstarten van de server).</summary>
    public static void MigrateCardScannerDatabase(this IServiceProvider services)
    {
        using var scope = services.CreateScope();
        scope.ServiceProvider.GetRequiredService<CardScannerDbContext>().Database.Migrate();
    }
}
