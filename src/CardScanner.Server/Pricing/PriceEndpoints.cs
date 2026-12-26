using CardScanner.Core;
using CardScanner.Server.Api;
using CardScanner.Server.Catalog;

namespace CardScanner.Server.Pricing;

public static class PriceEndpoints
{
    /// <summary>
    /// <c>GET /api/prices/suggest?idProduct=&amp;game=&amp;condition=&amp;language=&amp;foil=&amp;firstEdition=&amp;reverseHolo=</c>:
    /// de voorgestelde prijs opnieuw berekenen als de app iets wijzigt.
    /// </summary>
    public static IEndpointRouteBuilder MapPriceEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/prices/suggest", (
            int? idProduct, string? game, string? condition, string? language,
            bool? foil, bool? firstEdition, bool? reverseHolo,
            CatalogService catalog, PriceService prices) =>
        {
            var errors = new Dictionary<string, string[]>();
            if (idProduct is not > 0)
            {
                errors["idProduct"] = ["idProduct is verplicht (> 0)."];
            }

            if (!QueryParsing.TryParseOptionalEnum<Game>(game, out var g))
            {
                errors["game"] = [$"game moet een van {QueryParsing.Names<Game>()} zijn."];
            }

            if (!QueryParsing.TryParseOptionalEnum<Condition>(condition, out var c))
            {
                errors["condition"] = [$"condition moet een van {QueryParsing.Names<Condition>()} zijn."];
            }

            if (!QueryParsing.TryParseOptionalEnum<Language>(language, out var l))
            {
                errors["language"] = [$"language moet een van {QueryParsing.Names<Language>()} zijn."];
            }

            if (errors.Count > 0)
            {
                return Results.ValidationProblem(errors);
            }

            if (!catalog.IsReady)
            {
                return Results.Problem("De kaartcatalogus wordt nog geladen; probeer het zo opnieuw.", statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            var recognition = new RecognitionResult
            {
                Game = g ?? Game.Magic,
                Condition = c ?? Condition.NM,
                Language = l ?? Language.English,
                IsFoil = foil ?? false,
                IsFirstEdition = firstEdition ?? false,
                IsReverseHolo = reverseHolo ?? false,
            };
            var info = prices.GetPrices(recognition.Game, idProduct!.Value);
            if (info is null)
            {
                return Results.Problem(
                    $"Product {idProduct} staat niet in de {recognition.Game}-price guide.",
                    statusCode: StatusCodes.Status404NotFound);
            }

            return Results.Ok(new PriceSuggestion
            {
                Game = recognition.Game,
                IdProduct = idProduct.Value,
                Prices = info,
                SuggestedPrice = prices.Suggest(info, recognition),
            });
        });

        return app;
    }
}
