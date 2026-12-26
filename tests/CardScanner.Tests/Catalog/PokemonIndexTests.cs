using CardScanner.Core;
using CardScanner.Server.Catalog;

namespace CardScanner.Tests.Catalog;

public sealed class PokemonIndexTests
{
    private const int NeoGenesis = 1531;
    private const int BaseSet = 1523;

    private static readonly CardmarketProduct[] Products =
    [
        new(274469, "Onix [Screech | Rage]", NeoGenesis),
        new(273900, "Onix [Rock Throw | Harden]", BaseSet),
        new(274480, "Totodile [Bite | Rage]", NeoGenesis),
        new(274481, "Totodile [Leer | Fury Swipes]", NeoGenesis),
        new(547261, "Totodile [Leer | Fury Swipes]", NeoGenesis), // later toegevoegde variant
        new(363494, "Totodile [Leer | Fury Swipes]", 2351),
        new(280000, "Totodile δ Delta Species [Scratch | Rage]", 1553),
    ];

    private static readonly PokemonSet[] Sets =
    [
        new("base1", "Base Set", 102),
        new("neo1", "Neo Genesis", 111),
    ];

    private static PokemonIndex NewIndex() => new(Products, Sets);

    private static readonly FakeLookup Lookup = new()
    {
        ["neo1-69"] = new PokemonCardInfo("neo1", "69", "Onix", 274469, "https://assets/neo1/69/high.png", ["Screech", "Rage"]),
        ["neo1-80"] = new PokemonCardInfo("neo1", "80", "Totodile", 274480, "https://assets/neo1/80/high.png", ["Bite", "Rage"]),
        // TCGdex wijst 81 (ten onrechte) ook naar 274480: de aanvallen corrigeren dat.
        ["neo1-81"] = new PokemonCardInfo("neo1", "81", "Totodile", 274480, "https://assets/neo1/81/high.png", ["Leer", "Fury Swipes"]),
        ["base1-56"] = new PokemonCardInfo("base1", "56", "Onix", 273900, null),
        ["neo1-1"] = new PokemonCardInfo("neo1", "1", "Ampharos", null, null, ["Gigavolt"]),
    };

    [Fact]
    public async Task Onix_69_111_neo_genesis_matches_via_tcgdex()
    {
        var candidates = await NewIndex().MatchAsync(new CardQuery(Game.Pokemon, "Onix", null, "Neo Genesis", "69/111"), Lookup);

        var c = Assert.Single(candidates);
        Assert.Equal(274469, c.IdProduct);
        Assert.Equal("neo1", c.SetCode);
        Assert.Equal("Neo Genesis", c.SetName);
        Assert.Equal("69", c.CollectorNumber);
        Assert.Equal("https://assets/neo1/69/high.png", c.ImageUrl);
        Assert.Equal(1.0, c.Confidence);
    }

    [Fact]
    public async Task Wrong_tcgdex_id_is_corrected_by_attack_names()
    {
        var candidates = await NewIndex().MatchAsync(new CardQuery(Game.Pokemon, "Totodile", "N1", null, "81/111"), Lookup);

        Assert.Equal(274481, candidates[0].IdProduct);
        Assert.Equal(0.9, candidates[0].Confidence);
        Assert.Equal("81", candidates[0].CollectorNumber);
        // De variant in dezelfde expansion komt als alternatief mee, die in een andere expansion niet.
        Assert.Equal([274481, 547261], candidates.Select(c => c.IdProduct));
    }

    [Fact]
    public async Task Correct_tcgdex_id_is_kept()
    {
        var c = Assert.Single(await NewIndex().MatchAsync(new CardQuery(Game.Pokemon, "Totodile", null, "neo genesis", "80"), Lookup));
        Assert.Equal(274480, c.IdProduct);
    }

    [Fact]
    public async Task Without_attacks_tcgdex_is_trusted_with_lower_confidence()
    {
        var c = Assert.Single(await NewIndex().MatchAsync(new CardQuery(Game.Pokemon, "Onix", "BS", null, "56/102"), Lookup));
        Assert.Equal(273900, c.IdProduct);
        Assert.Equal(0.9, c.Confidence);
    }

    [Fact]
    public async Task Name_mismatch_with_tcgdex_falls_back_to_name_candidates()
    {
        // Claude las het nummer verkeerd: 69 is Onix, geen Totodile.
        var candidates = await NewIndex().MatchAsync(new CardQuery(Game.Pokemon, "Totodile", null, "Neo Genesis", "69"), Lookup);

        Assert.Equal([274480, 274481, 547261, 363494], candidates.Select(c => c.IdProduct));
        Assert.All(candidates, c => Assert.Equal(0.3, c.Confidence));
    }

    [Fact]
    public async Task Name_only_after_learning_expansion_filters_on_set()
    {
        var index = NewIndex();
        await index.MatchAsync(new CardQuery(Game.Pokemon, "Onix", null, "Neo Genesis", "69"), Lookup); // leert neo1 = 1531

        var candidates = await index.MatchAsync(new CardQuery(Game.Pokemon, "Totodile", null, "Neo Genesis"), Lookup);

        Assert.Equal([274480, 274481, 547261], candidates.Select(c => c.IdProduct));
        Assert.All(candidates, c => Assert.Equal("Neo Genesis", c.SetName));
    }

    [Fact]
    public async Task Unknown_set_gives_name_only_candidates()
    {
        var candidates = await NewIndex().MatchAsync(new CardQuery(Game.Pokemon, "Onix", "??", "Nonexistent", "1"), Lookup);

        Assert.Equal([274469, 273900], candidates.Select(c => c.IdProduct));
    }

    [Fact]
    public async Task Missing_cardmarket_id_and_no_product_gives_nothing_for_unknown_card()
    {
        Assert.Empty(await NewIndex().MatchAsync(new CardQuery(Game.Pokemon, "Ampharos", "neo1", null, "1"), Lookup));
    }

    [Fact]
    public void Bracket_moves_are_parsed()
    {
        Assert.Equal(["screech", "rage"], PokemonIndex.BracketMoves("Onix [Screech | Rage]"));
        Assert.Empty(PokemonIndex.BracketMoves("Dark Charizard"));
    }

    [Fact]
    public void Search_finds_base_names_and_attacks()
    {
        var index = NewIndex();

        Assert.Equal(5, index.Search("totodile").Count);
        Assert.Equal(274469, Assert.Single(index.Search("screech")).IdProduct);
        Assert.Equal(2, index.Search("Onix").Count);
    }

    [Fact]
    public void Aliases_resolve_sets()
    {
        var index = NewIndex();

        Assert.Equal("neo1", index.ResolveSet("N1", null)?.Id);
        Assert.Equal("neo1", index.ResolveSet(null, "NEO GENESIS")?.Id);
        Assert.Equal("base1", index.ResolveSet("base1", null)?.Id);
        Assert.Null(index.ResolveSet("XX", "Unknown"));
    }

    internal sealed class FakeLookup : Dictionary<string, PokemonCardInfo>, IPokemonCardLookup
    {
        public Task<PokemonCardInfo?> GetCardAsync(string setId, string number, CancellationToken ct = default)
        {
            var key = $"{setId}-{CardText.NormalizeNumber(number)}";
            return Task.FromResult(TryGetValue(key, out var card) ? card : null);
        }
    }
}
