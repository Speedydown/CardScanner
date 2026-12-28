using CardScanner.Core;
using CardScanner.Server.Api;
using CardScanner.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace CardScanner.Server.Scanning;

public static class ScanEndpoints
{
    /// <summary>Maximale grootte van één foto (de app verkleint naar ±1600 px JPEG, dat is ruim onder de 2 MB).</summary>
    public const long MaxPhotoBytes = 20 * 1024 * 1024;

    public static IEndpointRouteBuilder MapScanEndpoints(this IEndpointRouteBuilder app)
    {
        // POST /api/scan (multipart: front, optioneel back, optioneel game-hint)
        app.MapPost("/api/scan", async (HttpRequest request, ScanService scans, CardScanner.Server.Catalog.CatalogService catalog, CancellationToken ct) =>
        {
            if (!request.HasFormContentType)
            {
                return QueryParsing.InvalidValue("front", "Stuur de foto's als multipart/form-data (front, optioneel back).");
            }

            IFormCollection form;
            try
            {
                form = await request.ReadFormAsync(ct);
            }
            catch (InvalidDataException)
            {
                // Lege of kapotte multipart-body.
                return QueryParsing.InvalidValue("front", "De multipart-body is ongeldig of leeg; stuur front (en optioneel back).");
            }

            var errors = new Dictionary<string, string[]>();
            var front = await ReadPhotoAsync(form.Files.GetFile("front"), "front", required: true, errors, ct);
            var back = await ReadPhotoAsync(form.Files.GetFile("back"), "back", required: false, errors, ct);

            var hintText = form["game-hint"].FirstOrDefault() ?? form["gameHint"].FirstOrDefault() ?? form["game"].FirstOrDefault();
            if (!QueryParsing.TryParseOptionalEnum<Game>(hintText, out var gameHint))
            {
                errors["game-hint"] = [$"game-hint moet een van {QueryParsing.Names<Game>()} zijn."];
            }

            if (errors.Count > 0)
            {
                return Results.ValidationProblem(errors);
            }

            // Net na een (her)start laadt de catalogus nog (minuten op deze server). Dan nog niet herkennen: Claude zou
            // werken voor een scan zonder kandidaten. De app wacht bij 503 en probeert het later opnieuw.
            if (!catalog.IsReady)
            {
                return Results.Problem(
                    detail: "De server start nog op (catalogus laden). Probeer het zo opnieuw.",
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            try
            {
                return Results.Ok(await scans.ScanAsync(front!, back, gameHint, ct));
            }
            catch (ScanRecognitionFailedException ex)
            {
                return Results.Problem(
                    detail: "De kaart kon niet worden herkend. Probeer een nieuwe foto of zoek de kaart handmatig.",
                    statusCode: StatusCodes.Status502BadGateway,
                    extensions: new Dictionary<string, object?> { ["scanId"] = ex.ScanId });
            }
        }).DisableAntiforgery();

        // GET /api/photos/{scanId}/{front|back}
        app.MapGet("/api/photos/{scanId:guid}/{side}", async (Guid scanId, string side, CardScannerDbContext db, CancellationToken ct) =>
        {
            side = side.ToLowerInvariant();
            if (side is not (PhotoStore.Front or PhotoStore.Back))
            {
                return QueryParsing.InvalidValue("side", "side moet front of back zijn.");
            }

            var scan = await db.Scans.AsNoTracking().FirstOrDefaultAsync(s => s.Id == scanId, ct);
            var path = side == PhotoStore.Front ? scan?.FrontPhotoPath : scan?.BackPhotoPath;
            if (path is null || !File.Exists(path))
            {
                return Results.Problem($"Geen {side}-foto voor scan {scanId}.", statusCode: StatusCodes.Status404NotFound);
            }

            return Results.File(path, PhotoStore.ContentType(path), enableRangeProcessing: false);
        });

        return app;
    }

    private static async Task<byte[]?> ReadPhotoAsync(
        IFormFile? file, string field, bool required, Dictionary<string, string[]> errors, CancellationToken ct)
    {
        if (file is null || file.Length == 0)
        {
            if (required)
            {
                errors[field] = [$"{field} (de foto) is verplicht."];
            }

            return null;
        }

        if (file.Length > MaxPhotoBytes)
        {
            errors[field] = [$"{field} is groter dan {MaxPhotoBytes / 1024 / 1024} MB."];
            return null;
        }

        using var ms = new MemoryStream((int)file.Length);
        await file.CopyToAsync(ms, ct);
        var bytes = ms.ToArray();
        if (!PhotoStore.IsSupportedImage(bytes))
        {
            errors[field] = [$"{field} is geen JPEG, PNG, WebP of GIF."];
            return null;
        }

        return bytes;
    }
}
