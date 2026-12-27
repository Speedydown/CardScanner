namespace CardScanner.Server.Sales;

public static class CardmarketMailEndpoints
{
    /// <summary>
    /// <c>GET /api/sales/mail</c>: de laatste keer dat de Cardmarket-mails gelezen zijn.
    /// <c>POST /api/sales/mail/sync</c>: nu lezen (anders elke PollMinutes minuten).
    /// </summary>
    public static IEndpointRouteBuilder MapCardmarketMailEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/sales/mail", (CardmarketMailSync sync, Microsoft.Extensions.Options.IOptionsMonitor<CardmarketMailOptions> options) =>
            Results.Ok(new
            {
                enabled = options.CurrentValue.Enabled,
                host = options.CurrentValue.Host,
                folder = options.CurrentValue.Folder,
                lastRun = sync.LastRun,
                lastResult = sync.LastResult,
            }));

        app.MapPost("/api/sales/mail/sync", async (CardmarketMailSync sync, CancellationToken ct) =>
            Results.Ok(await sync.SyncAsync(ct)));

        return app;
    }
}
