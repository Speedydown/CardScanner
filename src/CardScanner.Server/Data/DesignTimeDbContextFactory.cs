using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace CardScanner.Server.Data;

/// <summary>
/// Voor <c>dotnet ef migrations add</c>: bouwt de context zonder databaseverbinding.
/// <c>dotnet ef database update</c> gebruikt de env var CARDSCANNER_DB als die gezet is.
/// </summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<CardScannerDbContext>
{
    public CardScannerDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable(CardScannerDatabase.ConnectionStringEnvVar)
            ?? "Server=localhost;Database=cardscanner;User=cardscanner;Password=design-time-only";
        var options = new DbContextOptionsBuilder<CardScannerDbContext>();
        CardScannerDatabase.Configure(options, connectionString);
        return new CardScannerDbContext(options.Options);
    }
}
