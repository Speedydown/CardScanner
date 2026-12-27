using CardScanner.Server.Api;
using CardScanner.Server.Data;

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

        // De bestellingen die verstuurd moeten worden, met het adres; de pagina /orders maakt er labels van.
        app.MapGet("/api/orders", async (string? status, CardmarketOrderService orders, IConfiguration config, CancellationToken ct) =>
        {
            if (!QueryParsing.TryParseOptionalEnum<CardmarketOrderStatus>(status, out var s))
            {
                return QueryParsing.InvalidValue("status", $"status moet een van {QueryParsing.Names<CardmarketOrderStatus>()} zijn.");
            }

            return Results.Ok(new
            {
                returnAddress = config["Shipping:ReturnAddress"],
                orders = await orders.ListAsync(s, ct),
            });
        });

        app.MapPost("/api/orders/printed", async (ShipmentsRequest request, CardmarketOrderService orders, CancellationToken ct) =>
            Results.Ok(new { updated = await orders.MarkAsync(request.Shipments ?? [], shipped: false, ct) }));

        app.MapPost("/api/orders/shipped", async (ShipmentsRequest request, CardmarketOrderService orders, CancellationToken ct) =>
            Results.Ok(new { updated = await orders.MarkAsync(request.Shipments ?? [], shipped: true, ct) }));

        // De bestaande Cardmarket-voorraad (uitgelezen uit Stock → My Offers) in de eigen database zetten.
        app.MapPost("/api/inventory/import/cardmarket", async (CardmarketStockImportRequest request, CardmarketStockImport import, CancellationToken ct) =>
            Results.Ok(await import.ImportAsync(request, ct)));
        app.MapGet("/orders", () => Results.Content(OrdersPage.Value, "text/html; charset=utf-8"));

        return app;
    }

    public sealed record ShipmentsRequest(List<string>? Shipments);

    private static readonly Lazy<string> OrdersPage = new(() =>
    {
        using var stream = typeof(CardmarketMailEndpoints).Assembly.GetManifestResourceStream("CardScanner.Server.Sales.orders.html")
            ?? throw new InvalidOperationException("orders.html ontbreekt als embedded resource.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });
}
