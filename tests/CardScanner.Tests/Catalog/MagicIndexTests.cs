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
}
