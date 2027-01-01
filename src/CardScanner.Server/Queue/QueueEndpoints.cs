using CardScanner.Core;
using CardScanner.Server.Api;

namespace CardScanner.Server.Queue;

public static class QueueEndpoints
{
    /// <summary>De verkoopwachtrij: <c>/api/queue</c>.</summary>
    public static IEndpointRouteBuilder MapQueueEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/queue");

        // GET /api/queue?status=&game= (zonder status: alles)
        group.MapGet("/", async (string? status, string? game, QueueService queue, CancellationToken ct) =>
        {
            if (!QueryParsing.TryParseOptionalEnum<QueueStatus>(status, out var s))
            {
                return QueryParsing.InvalidValue("status", $"status moet een van {QueryParsing.Names<QueueStatus>()} zijn.");
            }

            if (!QueryParsing.TryParseOptionalEnum<Game>(game, out var g))
            {
                return QueryParsing.InvalidValue("game", $"game moet een van {QueryParsing.Names<Game>()} zijn.");
            }

            return Results.Ok(await queue.ListAsync(s, g, ct));
        });

        group.MapGet("/{id:int}", async (int id, QueueService queue, CancellationToken ct) =>
            await queue.GetAsync(id, ct) is { } item ? Results.Ok(item) : NotFound(id));

        group.MapPost("/", async (QueueItemRequest request, QueueService queue, CancellationToken ct) =>
        {
            var errors = await queue.ValidateAsync(request, ct);
            if (errors.Count > 0)
            {
                return Results.ValidationProblem(errors);
            }

            var result = await queue.AddAsync(request, ct);
            return result.Merged
                ? Results.Ok(result)
                : Results.Created($"/api/queue/{result.Item.Id}", result);
        });

        group.MapPut("/{id:int}", async (int id, QueueItemRequest request, QueueService queue, CancellationToken ct) =>
        {
            var errors = await queue.ValidateAsync(request, ct);
            if (errors.Count > 0)
            {
                return Results.ValidationProblem(errors);
            }

            return ToResult(id, await queue.UpdateAsync(id, request, ct));
        });

        group.MapDelete("/{id:int}", async (int id, QueueService queue, CancellationToken ct) =>
            ToResult(id, await queue.DeleteAsync(id, ct), noContent: true));

        group.MapPost("/{id:int}/posted", async (int id, QueueService queue, CancellationToken ct) =>
            ToResult(id, await queue.MarkPostedAsync(id, ct)));

        group.MapPost("/{id:int}/failed", async (int id, QueueFailedRequest? body, QueueService queue, CancellationToken ct) =>
            ToResult(id, await queue.MarkFailedAsync(id, body?.Reason, ct)));

        // Exemplaren verkocht (Cardmarket of elders): aantal omlaag, of status Sold als alles weg is.
        group.MapPost("/{id:int}/sold", async (int id, QueueSaleRequest? body, QueueService queue, CancellationToken ct) =>
        {
            var request = body ?? new QueueSaleRequest();
            var errors = QueueService.ValidateSale(request);
            return errors.Count > 0 ? Results.ValidationProblem(errors) : ToResult(id, await queue.RecordSaleAsync(id, request, ct));
        });

        // Een mislukt item opnieuw laten posten (PUT en DELETE kunnen alleen bij Queued).
        group.MapPost("/{id:int}/requeue", async (int id, QueueService queue, CancellationToken ct) =>
            ToResult(id, await queue.RequeueAsync(id, ct)));

        // De voorraad: alles wat nog niet verkocht is (Queued, Posted, Failed), met het totaal.
        app.MapGet("/api/inventory", async (string? game, QueueService queue, CancellationToken ct) =>
        {
            if (!QueryParsing.TryParseOptionalEnum<Game>(game, out var g))
            {
                return QueryParsing.InvalidValue("game", $"game moet een van {QueryParsing.Names<Game>()} zijn.");
            }

            return Results.Ok(await queue.ListAsync(null, g, ct, inventoryOnly: true));
        });

        // De verkoopgeschiedenis, nieuwste eerst; ?from=2026-12-01 voor een periode.
        app.MapGet("/api/sales", async (DateTime? from, QueueService queue, CancellationToken ct) =>
            Results.Ok(await queue.ListSalesAsync(from?.ToUniversalTime(), ct)));

        // EÃ©n verkoop terugdraaien: het exemplaar komt terug in de voorraad.
        app.MapDelete("/api/sales/{saleId:int}", async (int saleId, QueueService queue, CancellationToken ct) =>
            await queue.RevertSaleAsync(saleId, ct) is { } item
                ? Results.Ok(QueueService.ToDto(item))
                : Results.Problem($"Verkoop {saleId} bestaat niet.", statusCode: StatusCodes.Status404NotFound));

        return app;
    }

    private static IResult ToResult(int id, QueueOutcome outcome, bool noContent = false) => outcome.Kind switch
    {
        QueueOutcomeKind.NotFound => NotFound(id),
        QueueOutcomeKind.Conflict => Results.Problem(outcome.Message, statusCode: StatusCodes.Status409Conflict),
        _ when noContent => Results.NoContent(),
        _ => Results.Ok(outcome.Item),
    };

    private static IResult NotFound(int id) =>
        Results.Problem($"Queue-item {id} bestaat niet.", statusCode: StatusCodes.Status404NotFound);
}
