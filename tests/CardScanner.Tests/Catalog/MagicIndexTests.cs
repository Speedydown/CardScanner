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
}
