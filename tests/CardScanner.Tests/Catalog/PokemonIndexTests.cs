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
    public async Task Japanese_card_gets_the_product_in_the_japanese_expansion()
    {
        var c = Assert.Single(await NewIndex().MatchAsync(
            new CardQuery(Game.Pokemon, "Totodile", null, "Neo Genesis", "81", Language: Language.Japanese), Lookup));

        Assert.Equal(363494, c.IdProduct);
        Assert.Equal("Neo Genesis (Japans)", c.SetName);
        Assert.Equal(0.8, c.Confidence);
    }

    [Fact]
    public async Task Japanese_card_without_japanese_product_keeps_the_english_one()
    {
        var c = Assert.Single(await NewIndex().MatchAsync(
            new CardQuery(Game.Pokemon, "Onix", null, "Neo Genesis", "69", Language: Language.Japanese), Lookup));

        Assert.Equal(274469, c.IdProduct);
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

    // ---- Als set + nummer van Claude niet kloppen ----

    private const int Jungle = 1525;
    private const int NeoDiscovery = 1532;

    private static PokemonIndex WideIndex() => new(
        [
            .. Products,
            new(273834, "Gloom [Poisonpowder | Foul Odor]", Jungle),
            new(273999, "Gloom [Petal Dance]", 1600),
            new(273532, "Weedle [Multiply]", 1600),
            new(275100, "Weedle [Poison Sting]", NeoDiscovery),
        ],
        [
            .. Sets,
            new("base2", "Jungle", 64),
            new("base3", "Fossil", 62),
            new("neo2", "Neo Discovery", 75),
        ]);

    private static readonly FakeLookup WideLookup = new()
    {
        ["base3-37"] = new PokemonCardInfo("base3", "37", "Kabuto", null, null),
        ["base2-37"] = new PokemonCardInfo("base2", "37", "Gloom", 273834, "https://assets/base2/37/high.png", ["Poisonpowder", "Foul Odor"]),
        ["neo1-70"] = new PokemonCardInfo("neo1", "70", "Pineco", null, null),
        ["neo2-70"] = new PokemonCardInfo("neo2", "70", "Weedle", 275100, null, ["Poison Sting"]),
        ["neo1-69"] = new PokemonCardInfo("neo1", "69", "Onix", 274469, null, ["Screech", "Rage"]),
    };

    [Fact]
    public async Task Claudes_alternative_set_is_tried_when_the_main_set_does_not_match()
    {
        // Claude: Fossil 37/62 (fout), alternatief Jungle 37/64.
        var query = new CardQuery(Game.Pokemon, "Gloom", "base3", "Fossil", "37/62",
            [new RecognitionAlternative { Name = "Gloom", SetCode = "Jungle", CollectorNumber = "37/64", Confidence = 0.85 }]);

        var candidates = await WideIndex().MatchAsync(query, WideLookup);

        Assert.Equal(273834, candidates[0].IdProduct);
        Assert.Equal("Jungle", candidates[0].SetName);
        Assert.Equal("37", candidates[0].CollectorNumber);
        Assert.Equal(0.9, candidates[0].Confidence); // niet de eerste keus van Claude
    }

    [Fact]
    public async Task The_total_after_the_slash_finds_the_set_when_claude_named_the_wrong_one()
    {
        // Claude: Neo Genesis 70/75, maar Neo Genesis heeft 111 kaarten; Neo Discovery heeft er 75.
        var candidates = await WideIndex().MatchAsync(new CardQuery(Game.Pokemon, "Weedle", "neo1", "Neo Genesis", "70/75"), WideLookup);

        Assert.Equal(275100, candidates[0].IdProduct);
        Assert.Equal("neo2", candidates[0].SetCode);
        Assert.Equal("Neo Discovery", candidates[0].SetName);
    }

    [Fact]
    public void Lookup_attempts_are_ordered_deduplicated_and_limited()
    {
        var query = new CardQuery(Game.Pokemon, "Weedle", "neo1", null, "70/75",
        [
            new RecognitionAlternative { Name = "Weedle", SetCode = "Neo Genesis (Unlimited)", CollectorNumber = "70/75", Confidence = 0.04 },
            new RecognitionAlternative { Name = "Weedle", SetCode = "Jungle", CollectorNumber = "70", Confidence = 0.2 },
        ]);

        var attempts = WideIndex().LookupAttempts(query);

        Assert.Equal(["neo1-70", "base2-70", "neo2-70"], attempts.Select(a => $"{a.Set.Id}-{a.Number}"));
        Assert.True(attempts.Count <= PokemonIndex.MaxLookups);
    }

    [Fact]
    public void Loose_set_names_from_alternatives_resolve()
    {
        var index = WideIndex();

        Assert.Equal("neo1", index.ResolveSetLoose("Neo Genesis (Unlimited)", null)?.Id);
        Assert.Equal("base2", index.ResolveSetLoose("base9 (Jungle, reverse holo)", null)?.Id);
        Assert.Null(index.ResolveSetLoose("Nothing (at all)", null));
    }

    [Fact]
    public async Task Learned_expansions_give_name_candidates_a_set_and_put_the_named_set_first()
    {
        var index = WideIndex();
        Assert.True(index.TryLearn(WideLookup["base2-37"]));
        Assert.False(index.TryLearn(WideLookup["neo1-70"])); // geen idProduct: niets te leren
        Assert.True(index.KnowsExpansion("base2"));

        // Geen TCGdex-treffer (lege lookup): terugval op naam, Jungle (genoemd door Claude) eerst en met setnaam.
        var candidates = await index.MatchAsync(new CardQuery(Game.Pokemon, "Gloom", "base3", null, "37/64"), new FakeLookup());

        Assert.Equal([273834, 273999], candidates.Select(c => c.IdProduct));
        Assert.Equal("Jungle", candidates[0].SetName);
        Assert.Equal(0.4, candidates[0].Confidence);
        Assert.Null(candidates[1].SetName);
    }

    // ---- Holo en niet-holo van dezelfde rare ----

    private static PokemonIndex PairIndex() => new(
        [
            new(274528, "Yanma [Shockwave | Swift]", NeoDiscovery), // holo (17/75)
            new(274547, "Yanma [Shockwave | Swift]", NeoDiscovery), // niet-holo (36/75)
            new(274894, "Mew [Super Psywave]", 1600),               // Expedition holo
            new(274930, "Mew [Super Psywave]", 1600),               // Expedition niet-holo
        ],
        [new("neo2", "Neo Discovery", 75), new("ecard1", "Expedition Base Set", 165)]);

    private static readonly FakeLookup PairLookup = new()
    {
        // TCGdex wijst beide Yanma's naar het holo-product, maar kent de varianten wel.
        ["neo2-17"] = new PokemonCardInfo("neo2", "17", "Yanma", 274528, null, ["Shockwave", "Swift"], ["holo"]),
        ["neo2-36"] = new PokemonCardInfo("neo2", "36", "Yanma", 274528, null, ["Shockwave", "Swift"], ["normal"]),
        // Expedition: holo en reverse onder één nummer; dan beslist wat Claude zag.
        ["ecard1-19"] = new PokemonCardInfo("ecard1", "19", "Mew", 274894, null, ["Super Psywave"], ["holo", "reverse"]),
    };

    [Fact]
    public async Task Tcgdex_variants_choose_between_the_holo_and_the_regular_product()
    {
        var regular = await PairIndex().MatchAsync(new CardQuery(Game.Pokemon, "Yanma", "neo2", null, "36/75"), PairLookup);
        Assert.Equal(274547, regular[0].IdProduct);
        Assert.Equal(0.95, regular[0].Confidence);
        Assert.Equal(274528, regular[1].IdProduct); // de holo als alternatief

        var holo = await PairIndex().MatchAsync(new CardQuery(Game.Pokemon, "Yanma", "neo2", null, "17/75"), PairLookup);
        Assert.Equal(274528, holo[0].IdProduct);
    }

    [Fact]
    public async Task Without_clear_variants_what_claude_saw_decides()
    {
        var reverse = await PairIndex().MatchAsync(new CardQuery(Game.Pokemon, "Mew", "ecard1", null, "19/165", HoloArtwork: false), PairLookup);
        Assert.Equal(274930, reverse[0].IdProduct);

        var holo = await PairIndex().MatchAsync(new CardQuery(Game.Pokemon, "Mew", "ecard1", null, "19/165", HoloArtwork: true), PairLookup);
        Assert.Equal(274894, holo[0].IdProduct);

        // Niets bekend: TCGdex' product.
        var unknown = await PairIndex().MatchAsync(new CardQuery(Game.Pokemon, "Mew", "ecard1", null, "19/165"), PairLookup);
        Assert.Equal(274894, unknown[0].IdProduct);
    }

    [Fact]
    public void Holo_question_uses_variants_first()
    {
        PokemonCardInfo Card(params string[] variants) => new("x", "1", "X", 1, null, null, variants.Length == 0 ? null : variants);

        Assert.True(PokemonIndex.IsHolo(Card("holo"), false));
        Assert.False(PokemonIndex.IsHolo(Card("normal", "reverse"), true));
        Assert.True(PokemonIndex.IsHolo(Card("holo", "normal"), true));
        Assert.False(PokemonIndex.IsHolo(Card("holo", "reverse"), false)); // Expedition: twijfel, dus Claude
        Assert.Null(PokemonIndex.IsHolo(Card(), null));
        Assert.Equal(CardQuery.From(new RecognitionResult { Game = Game.Pokemon, IsFoil = true, IsReverseHolo = true }).HoloArtwork, false);
        Assert.Null(CardQuery.From(new RecognitionResult { Game = Game.Magic, IsFoil = true }).HoloArtwork);
    }

    [Theory]
    [InlineData("37/64", 64)]
    [InlineData("69/111 (1st Edition)", 111)]
    [InlineData("70 / 75", 75)]
    [InlineData("146", null)]
    [InlineData("12/", null)]
    [InlineData(null, null)]
    public void Number_total_is_parsed(string? number, int? total) => Assert.Equal(total, CardText.NumberTotal(number));

    internal sealed class FakeLookup : Dictionary<string, PokemonCardInfo>, IPokemonCardLookup
    {
        public Task<PokemonCardInfo?> GetCardAsync(string setId, string number, CancellationToken ct = default)
        {
            var key = $"{setId}-{CardText.NormalizeNumber(number)}";
            return Task.FromResult(TryGetValue(key, out var card) ? card : null);
        }
    }
}
