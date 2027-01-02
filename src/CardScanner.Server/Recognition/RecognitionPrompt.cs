using System.Text.Json.Nodes;
using CardScanner.Core;

namespace CardScanner.Server.Recognition;

/// <summary>De prompt en het JSON-schema voor de herkenning, gedeeld door de CLI- en de API-implementatie.</summary>
public static class RecognitionPrompt
{
    public const string ToolName = "record_card";

    public const string ToolDescription =
        "Record the identification and condition assessment of the trading card shown in the photos.";

    /// <summary>De instructies voor Claude (Engels).</summary>
    public const string Instructions =
        """
        You identify a single trading card from photos for a collector who sells on Cardmarket.
        The card is either Magic: The Gathering ("Magic") or Pokemon ("Pokemon"), printed in English or Dutch.
        You get a photo of the front and, optionally, a photo of the back.

        Determine:
        - game: "Magic" or "Pokemon".
        - name: the official ENGLISH card name, also when the card is printed in Dutch (e.g. a Dutch card shows its Dutch name, but you give the English one).
        - printed_name: the name exactly as printed on the card.
        - set_code: the set code (Magic: the Scryfall/expansion code such as "dmu"; Pokemon: the set id such as "neo1", or the set symbol's abbreviation if you are unsure). null if unknown.
        - set_name: the English set name, e.g. "Neo Genesis". null if unknown.
        - collector_number: exactly as printed, e.g. "69/111" or "123". null if not visible.
        - artist: the illustrator exactly as printed on the card (Magic: after "Illus."; Pokemon: after "Illus."), e.g. "Rob Alexander". null if not readable. Old cards (such as basic lands) often have no collector number: the artist then tells the printings apart, so read it carefully.
        - copyright_year: Magic only: the LAST year in the copyright line at the bottom ("™ & © 1993-2003 Wizards of the Coast" → "2003"). It dates the printing: basic lands with the same name and similar artwork are told apart by it, so read it carefully. Also check that your set_code fits that year (a © 2003 card cannot be from a 2011 set). null if not readable or for Pokemon.
        - border_color: Magic only: the colour of the outer card border: "black", "white", "silver", "gold" or "borderless". Reprints with the same artwork often differ only in border colour. null for Pokemon or if unsure.
        - language: the language the card is printed in ("English" or "Dutch"; another Cardmarket language name only if the card clearly is in that language). Pokemon: Japanese text, or a back with "POCKET MONSTERS CARD GAME" (the genuine back of vintage Japanese cards, not a fake), means "Japanese". Vintage Japanese cards have no collector number: "No. 146" is the Pokedex number, so give the set and number of the matching English printing instead.
        - is_foil: true if the card is foil/holographic (for Pokemon: a holo card with holographic artwork).
          Magic: be strict, most cards are NOT foil. Only true with clear evidence: a rainbow/iridescent foil sheen over the WHOLE card (art, frame and text box), often with a slight curl. A white glare spot, a lamp reflection, a glossy surface or a sleeve is NOT foil. Magic sets before Urza's Legacy (1999) have no regular foils. When in doubt: false.
          Magic: be strict, most cards are NOT foil. Only true with clear evidence: a rainbow/iridescent foil sheen over the WHOLE card (art, frame and text box), often with a slight curl. A white glare spot, a lamp reflection, a glossy surface or a sleeve is NOT foil. Magic sets before Urza's Legacy (1999) have no regular foils. When in doubt: false.
        - is_first_edition: true only if a "1st Edition" / "Edition 1" stamp is visible on the card.
        - is_reverse_holo: true for a Pokemon reverse holo (the card body is foil, the artwork is not). false for Magic.
          Look at the artwork window itself: if the picture is NOT holographic but the frame or text box shines, it is a reverse holo (is_reverse_holo true, is_foil false). Only a holographic picture makes is_foil true. This decides between two different Cardmarket products with very different prices.
        - condition: the Cardmarket grade, one of MT, NM, EX, GD, LP, PL, PO (Mint, Near Mint, Excellent, Good, Light Played, Played, Poor), judged on corners, edges, surface (scratches, print lines, dents, creases, stains) and, if the back photo is given, the back as well (whitening on the edges and corners shows best there).
        - condition_reasoning: a short explanation of the condition, IN DUTCH (one or two sentences).
        - confidence: your confidence in the identification (name + set + number), from 0 to 1.
        - condition_confidence: your confidence in the condition grade, from 0 to 1. Lower it when corners, edges or surface are not clearly visible (glare, blur, a sleeve, a cropped photo) or when there is no photo of the back and the edges could hide whitening.
        - alternatives: other printings or cards it might be, each with name, set, number and confidence. Empty if you are sure.

        Be honest about photo quality: blurry, glared, cropped or poorly lit photos must lower your confidence.
        Grade the condition conservatively when you cannot see corners, edges or surface clearly: NM is the upper limit, give MT only when the card is truly flawless and you can see that clearly.
        Do not downgrade without a reason: grade EX or lower only for a defect you can actually see and name in condition_reasoning (whitening on a corner or edge, a scratch, a dent, a print line). A card with sharp corners, clean edges and a clean surface is NM, also when it is old (white borders and 1990s printings are not a defect). If you are unsure because the photo is unclear, keep NM and lower condition_confidence instead of lowering the grade.
        Magic backs: the thin scribble in the "DECKMASTER" box is Richard Garfield's printed signature and is on every back; it is not a pen mark or a defect.
        """;

    /// <summary>Het JSON-schema van het antwoord (ook het input_schema van de tool <c>record_card</c>).</summary>
    public static JsonObject CreateSchema()
    {
        static JsonObject Str(string description, bool nullable = false) => new()
        {
            ["type"] = nullable ? new JsonArray("string", "null") : "string",
            ["description"] = description,
        };

        static JsonObject Enum(IEnumerable<string> values, string description) => new()
        {
            ["type"] = "string",
            ["enum"] = new JsonArray(values.Select(v => (JsonNode)v).ToArray()),
            ["description"] = description,
        };

        static JsonObject Bool(string description) => new() { ["type"] = "boolean", ["description"] = description };

        static JsonObject Num(string description) => new() { ["type"] = "number", ["description"] = description };

        static JsonObject Obj(JsonObject properties) => new()
        {
            ["type"] = "object",
            ["properties"] = properties,
            ["required"] = new JsonArray(properties.Select(p => (JsonNode)p.Key).ToArray()),
            ["additionalProperties"] = false,
        };

        var alternative = Obj(new JsonObject
        {
            ["name"] = Str("English card name"),
            ["set"] = Str("Set code or set name", nullable: true),
            ["number"] = Str("Collector number as printed", nullable: true),
            ["confidence"] = Num("0 to 1"),
        });

        return Obj(new JsonObject
        {
            ["game"] = Enum(System.Enum.GetNames<Game>(), "The trading card game"),
            ["name"] = Str("Official English card name, also for a Dutch card"),
            ["printed_name"] = Str("Name exactly as printed on the card", nullable: true),
            ["set_code"] = Str("Set code, e.g. dmu or neo1", nullable: true),
            ["set_name"] = Str("English set name", nullable: true),
            ["collector_number"] = Str("Collector number as printed, e.g. 69/111", nullable: true),
            ["artist"] = Str("Illustrator as printed on the card", nullable: true),
            ["copyright_year"] = Str("Magic: the last year in the copyright line, e.g. 2003", nullable: true),
            ["border_color"] = Str("Magic: outer border colour (black, white, silver, gold, borderless)", nullable: true),
            ["language"] = Enum(System.Enum.GetNames<Language>(), "Language the card is printed in"),
            ["is_foil"] = Bool("Foil or holographic"),
            ["is_first_edition"] = Bool("A 1st Edition stamp is visible"),
            ["is_reverse_holo"] = Bool("Pokemon reverse holo"),
            ["condition"] = Enum(System.Enum.GetNames<Condition>(), "Cardmarket grade"),
            ["condition_reasoning"] = Str("Short explanation of the condition, in Dutch"),
            ["confidence"] = Num("Confidence in the identification, 0 to 1"),
            ["condition_confidence"] = Num("Confidence in the condition grade, 0 to 1"),
            ["alternatives"] = new JsonObject { ["type"] = "array", ["items"] = alternative },
        });
    }

    /// <summary>De prompt om de foto met de afbeeldingen van kandidaat-printings te vergelijken (CLI).</summary>
    public static string BuildPickCliPrompt(string frontFileName, IReadOnlyList<string> candidateFileNames)
    {
        var list = string.Join("\n", candidateFileNames.Select((name, i) => $"- candidate {i + 1}: \"{name}\""));
        return $$"""
            You compare a photo of a trading card with official images of possible printings of that card.
            The photo is the file "{{frontFileName}}" in the current directory. The candidate images are:
            {{list}}
            Read all files with the Read tool; do not use any other files or tools.

            Decide which candidate is the SAME printing as the card in the photo. Compare carefully:
            - the artwork itself (composition, colours, what is depicted);
            - the text box: rules text versus only a large mana or energy symbol, flavor text, an empty box;
            - the set symbol, the frame style and the border colour;
            - the artist name and the copyright line at the bottom.
            The photo may be rotated, blurry or badly lit; the candidate images are clean scans. Ignore differences in
            lighting and colour cast, but not differences in the artwork or the text box.

            Answer with ONLY one JSON object (no other text, no Markdown):
            {"choice": <the candidate number, or null if none clearly matches>, "reason": "<one short sentence in Dutch>"}
            """;
    }

    /// <summary>De volledige prompt voor de CLI: de instructies, welke bestanden te lezen en het schema.</summary>
    public static string BuildCliPrompt(string frontFileName, string? backFileName)
    {
        var files = backFileName is null
            ? $"The photo of the front is the file \"{frontFileName}\" in the current directory. There is no photo of the back."
            : $"The photo of the front is the file \"{frontFileName}\" and the photo of the back is \"{backFileName}\", both in the current directory.";

        return $"""
            {Instructions}
            {files} Read the photo file(s) with the Read tool; do not use any other files or tools.

            Answer with ONLY one JSON object (no other text, no Markdown) that matches this JSON schema:
            {CreateSchema().ToJsonString()}
            """;
    }
}
