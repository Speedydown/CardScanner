using CardScanner.Core;
using CardScanner.Server.Catalog;

namespace CardScanner.Tests.Catalog;

public sealed class MagicIndexTests
{
    private static readonly MagicIndex Index = new(
    [
        new MagicCard("Lightning Bolt", "lea", "Limited Edition Alpha", "161", 1234, "https://img/lea-161.jpg", new DateOnly(1993, 8, 5)),
        new MagicCard("Lightning Bolt", "m10", "Magic 2010", "146", 21192, "https://img/m10-146.jpg", new DateOnly(2009, 7, 17)),
        new MagicCard("Lightning Bolt", "2x2", "Double Masters 2022", "117", 650000, "https://img/2x2-117.jpg", new DateOnly(2022, 7, 8)),
        new MagicCard("Lightning Bolt", "2x2", "Double Masters 2022", "117★", null, null, new DateOnly(2022, 7, 8)),
        new MagicCard("Delver of Secrets // Insectile Aberration", "isd", "Innistrad", "51", 242000, "https://img/isd-51-front.jpg", new DateOnly(2011, 9, 30)),
        new MagicCard("Counterspell", "lea", "Limited Edition Alpha", "54", 1111, null, new DateOnly(1993, 8, 5)),
    ]);

    [Fact]
    public void Set_code_and_number_give_exact_printing()
    {
        var candidates = Index.Match(new CardQuery(Game.Magic, "Lightning Bolt", "M10", null, "146"));

        var c = Assert.Single(candidates);
        Assert.Equal(21192, c.IdProduct);
        Assert.Equal("M10", c.SetCode);
        Assert.Equal("Magic 2010", c.SetName);
        Assert.Equal("https://img/m10-146.jpg", c.ImageUrl);
        Assert.Equal(1.0, c.Confidence);
    }

    [Fact]
    public void Collector_number_with_total_and_leading_zeros_matches()
    {
        var c = Assert.Single(Index.Match(new CardQuery(Game.Magic, "Lightning Bolt", "m10", null, "0146/249")));
        Assert.Equal(21192, c.IdProduct);
    }

    [Fact]
    public void Set_name_resolves_to_set_code()
    {
        var c = Assert.Single(Index.Match(new CardQuery(Game.Magic, "lightning bolt", null, "Magic 2010", "146")));
        Assert.Equal(21192, c.IdProduct);
    }

    [Fact]
    public void Wrong_number_falls_back_to_name_and_set()
    {
        var candidates = Index.Match(new CardQuery(Game.Magic, "Lightning Bolt", "M10", null, "999"));

        var c = Assert.Single(candidates);
        Assert.Equal(21192, c.IdProduct);
        Assert.Equal(0.9, c.Confidence);
    }

    [Fact]
    public void Number_of_other_card_in_set_does_not_win_over_name()
    {
        // LEA #54 is Counterspell, niet Lightning Bolt: dan naam + set.
        var candidates = Index.Match(new CardQuery(Game.Magic, "Lightning Bolt", "LEA", null, "54"));

        Assert.Equal(1234, Assert.Single(candidates).IdProduct);
    }

    [Fact]
    public void Name_only_returns_all_printings_with_cardmarket_and_newest_first()
    {
        var candidates = Index.Match(new CardQuery(Game.Magic, "Lightning Bolt"));

        Assert.Equal([650000, 21192, 1234, null], candidates.Select(c => c.IdProduct));
        Assert.All(candidates, c => Assert.Equal(0.3, c.Confidence));
    }

    [Fact]
    public void Unknown_set_falls_back_to_name_only()
    {
        var candidates = Index.Match(new CardQuery(Game.Magic, "Lightning Bolt", "XYZ", "Nonexistent Set", "1"));

        Assert.Equal(4, candidates.Count);
    }

    [Fact]
    public void Double_faced_card_matches_on_front_face_name()
    {
        var c = Assert.Single(Index.Match(new CardQuery(Game.Magic, "Delver of Secrets", "ISD", null, "51")));
        Assert.Equal(242000, c.IdProduct);
        Assert.Equal("https://img/isd-51-front.jpg", c.ImageUrl);

        Assert.Single(Index.Match(new CardQuery(Game.Magic, "Insectile Aberration")));
    }

    [Fact]
    public void Unknown_name_gives_no_candidates()
    {
        Assert.Empty(Index.Match(new CardQuery(Game.Magic, "Black Lotus")));
        Assert.Empty(Index.Match(new CardQuery(Game.Magic, null)));
    }

    [Fact]
    public void Search_puts_exact_name_first_then_partial_matches()
    {
        var results = Index.Search("bolt");
        Assert.Equal(4, results.Count);
        Assert.All(results, r => Assert.Equal("Lightning Bolt", r.Name));

        var spell = Index.Search("counterspell");
        Assert.Equal("Counterspell", Assert.Single(spell).Name);

        Assert.Single(Index.Search("delver"));
        Assert.Empty(Index.Search("  "));
        Assert.Equal(2, Index.Search("lightning", limit: 2).Count);
    }

    // ---- Als de set van Claude niet klopt ----

    private static readonly MagicIndex Old = new(
    [
        // Legions (145) en Scourge (143), Darksteel en Fifth Dawn (165): buursets die Claude verwisselt.
        new MagicCard("Skinthinner", "lgn", "Legions", "80", 2061, null, new DateOnly(2003, 2, 3)),
        new MagicCard("Filler", "lgn", "Legions", "145", 2100, null, new DateOnly(2003, 2, 3)),
        new MagicCard("Skinthinner", "plst", "The List", "LGN-80", 792919, null, new DateOnly(2021, 1, 1)),
        new MagicCard("Skinthinner", "c19", "Commander 2019", "129", 391747, null, new DateOnly(2019, 8, 23)),
        new MagicCard("Death's-Head Buzzard", "scg", "Scourge", "63", 1056, null, new DateOnly(2003, 5, 26)),
        new MagicCard("Death's-Head Buzzard", "a25", "Masters 25", "84", 319491, null, new DateOnly(2018, 3, 16)),
        new MagicCard("Filler", "scg", "Scourge", "143", 1100, null, new DateOnly(2003, 5, 26)),
        new MagicCard("Cackling Imp", "5dn", "Fifth Dawn", "44", 540, null, new DateOnly(2004, 6, 4)),
        new MagicCard("Cackling Imp", "ddc", "Duel Decks: Divine vs. Demonic", "41", 20845, null, new DateOnly(2009, 4, 10)),
        new MagicCard("Something", "dst", "Darksteel", "44", 470, null, new DateOnly(2004, 2, 6)),
        new MagicCard("Shock", "7ed", "Seventh Edition", "227", 2989, null, new DateOnly(2001, 4, 11)),
        new MagicCard("Shock", "msc", "Marvel Super Heroes Commander", "809", 892164, null, new DateOnly(2026, 6, 1)),
        new MagicCard("Other", "ody", "Odyssey", "227", 4000, null, new DateOnly(2001, 10, 1)),
        new MagicCard("Firewake Sliver", "cmm", "Commander Masters", "923", 722840, null, new DateOnly(2023, 8, 4)),
        new MagicCard("Firewake Sliver", "tsp", "Time Spiral", "238", 13833, null, new DateOnly(2006, 10, 6)),
        new MagicCard("Firewake Sliver", "tsr", "Time Spiral Remastered", "252", 547801, null, new DateOnly(2021, 3, 19)),
        new MagicCard("Filler", "plc", "Planar Chaos", "1", 14000, null, new DateOnly(2007, 2, 2)),
    ]);

    [Fact]
    public void Neighbour_set_with_the_right_number_finds_the_original_not_a_reprint()
    {
        // Claude: Scourge 80/143, maar Skinthinner is Legions 80.
        var skin = Old.Match(new CardQuery(Game.Magic, "Skinthinner", "scg", "Scourge", "80/143"));
        Assert.Equal("LGN", skin[0].SetCode);
        Assert.Equal(0.9, skin[0].Confidence);

        Assert.Equal("SCG", Old.Match(new CardQuery(Game.Magic, "Death's-Head Buzzard", "lgn", "Legions", "63/143"))[0].SetCode);
        Assert.Equal("5DN", Old.Match(new CardQuery(Game.Magic, "Cackling Imp", "dst", "Darksteel", "44/165"))[0].SetCode);
    }

    [Fact]
    public void Claudes_alternative_set_and_number_are_tried()
    {
        var query = new CardQuery(Game.Magic, "Shock", "ody", "Odyssey", "227/350",
            [new RecognitionAlternative { Name = "Shock", SetCode = "7ed", CollectorNumber = "227/350", Confidence = 0.15 }]);

        var shock = Assert.Single(Old.Match(query));

        Assert.Equal("7ED", shock.SetCode);
        Assert.Equal(0.9, shock.Confidence);
    }

    [Fact]
    public void Without_a_number_an_alternative_set_name_is_used()
    {
        // Claude: Planar Chaos (fout, geen nummer), alternatief "Time Spiral".
        var query = new CardQuery(Game.Magic, "Firewake Sliver", "plc", "Planar Chaos", null,
            [new RecognitionAlternative { Name = "Firewake Sliver", SetCode = "Time Spiral", Confidence = 0.1 }]);

        Assert.Equal("TSP", Old.Match(query)[0].SetCode);
    }

    [Fact]
    public void Name_only_puts_the_printing_closest_to_the_named_set_first_and_reprints_last()
    {
        // Genoemde set (Planar Chaos, 2007) bestaat voor deze kaart niet: Time Spiral (2006) ligt het dichtst bij.
        var sliver = Old.Match(new CardQuery(Game.Magic, "Firewake Sliver", "plc", "Planar Chaos"));
        Assert.Equal(["TSP", "TSR", "CMM"], sliver.Select(c => c.SetCode));

        // Zonder set: The List achteraan.
        var skin = Old.Match(new CardQuery(Game.Magic, "Skinthinner"));
        Assert.Equal("PLST", skin[^1].SetCode);
    }

    [Theory]
    [InlineData("plst", true)]
    [InlineData("pmei", true)]
    [InlineData("sld", true)]
    [InlineData("7ed", false)]
    [InlineData("lgn", false)]
    public void Reprint_and_promo_sets_are_recognized(string set, bool reprint) => Assert.Equal(reprint, MagicIndex.IsReprintSet(set));

    [Fact]
    public void Printed_total_is_the_highest_plain_number() => Assert.Equal(145, Old.PrintedTotal("lgn"));

    private static readonly MagicIndex Lands = new(
    [
        new MagicCard("Mountain", "mir", "Mirage", "346", 8355, null, new DateOnly(1996, 10, 8), Artist: "John Avon"),
        new MagicCard("Mountain", "mir", "Mirage", "347", 8356, null, new DateOnly(1996, 10, 8), Artist: "Bob Eggleton"),
        new MagicCard("Mountain", "tmp", "Tempest", "345", 6000, null, new DateOnly(1997, 10, 14), Artist: "Mark Poole"),
        new MagicCard("Mountain", "p02", "Portal Second Age", "160", 9977, null, new DateOnly(1998, 6, 24), Artist: "Rob Alexander"),
        new MagicCard("Mountain", "mmq", "Mercadian Masques", "346", 11719, null, new DateOnly(1999, 10, 4), Artist: "Rob Alexander"),
        new MagicCard("Mountain", "mrd", "Mirrodin", "301", 301, null, new DateOnly(2003, 10, 2), Artist: "Martina Pilcerova"),
    ]);

    [Fact]
    public void Without_a_number_the_artist_picks_the_printing_even_if_the_named_set_is_wrong()
    {
        // Claude zag geen nummer en gokte Mirage, maar las wel "Illus. Rob Alexander": dat is Portal Second Age.
        var query = new CardQuery(Game.Magic, "Mountain", "mir", "Mirage", null,
            [new RecognitionAlternative { Name = "Mountain", SetCode = "tmp", Confidence = 0.1 }], Artist: "Illus. Rob Alexander");

        var candidates = Lands.Match(query);

        Assert.Equal([9977, 11719], candidates.Select(c => c.IdProduct));
    }

    [Fact]
    public void Artist_in_the_named_set_narrows_that_set()
    {
        var candidates = Lands.Match(new CardQuery(Game.Magic, "Mountain", "mir", null, null, Artist: "Bob Eggleton"));

        Assert.Equal(8356, Assert.Single(candidates).IdProduct);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Unknown Painter")]
    public void An_unknown_or_missing_artist_keeps_all_printings(string? artist)
    {
        var candidates = Lands.Match(new CardQuery(Game.Magic, "Mountain", "mir", null, null, Artist: artist));

        // Zonder nummer is de set een gok: de Mirage-printings voorop, de rest erachter om op het oog te vergelijken.
        Assert.Equal([8355, 8356], candidates.Take(2).Select(c => c.IdProduct!.Value).Order());
        Assert.Equal(6, candidates.Count);
        Assert.True(candidates[0].Confidence < 0.9);
    }

    [Fact]
    public void Without_a_number_a_guessed_alternative_set_is_not_treated_as_sure()
    {
        // Claude gokte Urza's Saga met Mercadian Masques als alternatief; MMQ heeft ook een Rob Alexander-Mountain.
        var query = new CardQuery(Game.Magic, "Mountain", "usg", "Urza's Saga", null,
            [new RecognitionAlternative { Name = "Mountain", SetCode = "mmq", Confidence = 0.15 }], Artist: "Rob Alexander");

        var candidates = Lands.Match(query);

        Assert.Equal([11719, 9977], candidates.Select(c => c.IdProduct!.Value));
        Assert.True(candidates[0].Confidence < 0.9);
    }
    [Fact]
    public void The_border_colour_separates_reprints_with_the_same_artwork()
    {
        // Battle Royale #118 is dezelfde afbeelding als Portal Second Age #160, maar met een witte rand.
        var index = new MagicIndex(
        [
            new MagicCard("Mountain", "brb", "Battle Royale Box Set", "118", 14725, "https://img/brb-118.jpg", new DateOnly(1999, 11, 12), Artist: "Rob Alexander", BorderColor: "white"),
            new MagicCard("Mountain", "mmq", "Mercadian Masques", "346", 11719, "https://img/mmq-346.jpg", new DateOnly(1999, 10, 4), Artist: "Rob Alexander", BorderColor: "black"),
            new MagicCard("Mountain", "p02", "Portal Second Age", "160", 9977, "https://img/p02-160.jpg", new DateOnly(1998, 6, 24), Artist: "Rob Alexander", BorderColor: "black"),
        ]);

        var black = index.Match(new CardQuery(Game.Magic, "Mountain", "mmq", null, null, Artist: "Rob Alexander", BorderColor: "black"));
        var unknown = index.Match(new CardQuery(Game.Magic, "Mountain", "mmq", null, null, Artist: "Rob Alexander", BorderColor: "gold"));

        Assert.Equal([11719, 9977], black.Select(c => c.IdProduct!.Value));
        Assert.Equal(3, unknown.Count);
    }
    [Theory]
    [InlineData("Rob Alexander", "Rob Alexander", true)]
    [InlineData("Illus. Rob Alexander", "Rob Alexander", true)]
    [InlineData("R. Alexander", "Rob Alexander", true)]
    [InlineData("Rob Alexander", "Rob Alexander & Iain McCaig", true)]
    [InlineData("John Avon", "Rob Alexander", false)]
    public void Artist_matching_is_lenient(string read, string printed, bool match)
    {
        var card = new MagicCard("Mountain", "x", "X", "1", 1, null, null, Artist: printed);

        Assert.Equal(match, MagicIndex.ByArtist([card, card with { Artist = "Nobody Else" }], read).Count == 1);
    }

    private static readonly MagicIndex BasicLands = new(
    [
        new MagicCard("Forest", "ody", "Odyssey", "350", 2762, null, new DateOnly(2001, 10, 1), Artist: "Tony Szczudlo"),
        new MagicCard("Forest", "ons", "Onslaught", "350", 5350, null, new DateOnly(2002, 10, 7), Artist: "David Martin"),
        new MagicCard("Swamp", "mrd", "Mirrodin", "295", 295, null, new DateOnly(2003, 10, 2), Artist: "Martina Pilcerova"),
        new MagicCard("Swamp", "mrd", "Mirrodin", "296", 296, null, new DateOnly(2003, 10, 2), Artist: "Mark Tedlin"),
        new MagicCard("Swamp", "isd", "Innistrad", "257", 250372, null, new DateOnly(2011, 9, 30), Artist: "Adam Paquette"),
        new MagicCard("Swamp", "dka", "Dark Ascension", "160", 250545, null, new DateOnly(2012, 2, 3), Artist: "Mark Tedlin"),
    ]);

    [Fact]
    public void The_copyright_year_separates_sets_with_the_same_number()
    {
        // Forest 350/350 met © 1993-2002: Onslaught, niet Odyssey (beide 350 kaarten), ook als Claude "ody" zei.
        var candidates = BasicLands.Match(new CardQuery(Game.Magic, "Forest", "ody", null, "350/350", CopyrightYear: 2002));

        Assert.Equal(5350, candidates[0].IdProduct);
    }

    [Fact]
    public void An_exact_set_and_number_that_contradicts_artist_and_year_is_not_taken()
    {
        // Claude las "isd 257/264", maar de kaart zegt Mark Tedlin en © 2003: de Mirrodin-Swamp van Tedlin.
        var candidates = BasicLands.Match(new CardQuery(Game.Magic, "Swamp", "isd", null, "257/264", Artist: "Mark Tedlin", CopyrightYear: 2003));

        Assert.Equal(296, candidates[0].IdProduct);
        Assert.DoesNotContain(candidates, c => c.IdProduct == 250372);
    }

    [Fact]
    public void An_exact_match_that_fits_the_photo_is_still_taken() =>
        Assert.Equal([296], BasicLands.Match(new CardQuery(Game.Magic, "Swamp", "mrd", null, "296/306", Artist: "Mark Tedlin", CopyrightYear: 2003))
            .Select(c => c.IdProduct));
}
