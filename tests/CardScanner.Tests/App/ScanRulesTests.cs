using CardScanner.App.ViewModels;
using CardScanner.Core;

namespace CardScanner.Tests.App;

public sealed class ScanRulesTests
{
    private static ScanResult Result(decimal price, double confidence, double conditionConfidence, decimal? trend = null) => new()
    {
        Recognition = new RecognitionResult { Confidence = confidence, ConditionConfidence = conditionConfidence, Condition = Condition.EX },
        Candidates = [new CardCandidate { Game = Game.Magic, IdProduct = 1234, Name = "Shock" }],
        Prices = new PriceInfo { Trend = trend ?? price },
        SuggestedPrice = price,
    };

    [Theory]
    [InlineData(0.49, 0.61, 0.3)] // onder € 0,50, redelijk zeker van de kaart, conditie onzeker
    [InlineData(0.02, 0.7, 0.0)]
    public void Card_under_fifty_cents_with_more_than_sixty_percent_goes_straight_into_the_queue(double price, double confidence, double condition) =>
        Assert.Equal(ScanDecision.AutoQueue, ScanRules.Decide(Result((decimal)price, confidence, condition), hasBack: false));

    [Theory]
    [InlineData(0.49, 0.6)]  // precies 60% is niet "meer dan 60"
    [InlineData(0.50, 0.95)] // € 0,50 is niet "onder 50 cent" (en de conditie is hier onzeker)
    [InlineData(0.30, 0.4)]
    public void Otherwise_a_card_with_an_unsure_condition_waits_to_be_reviewed(double price, double confidence) =>
        Assert.Equal(ScanDecision.Review, ScanRules.Decide(Result((decimal)price, confidence, 0.5), hasBack: false));

    [Fact]
    public void The_existing_rule_up_to_one_euro_still_applies_when_claude_is_sure() =>
        Assert.Equal(ScanDecision.AutoQueue, ScanRules.Decide(Result(0.95m, 0.92, 0.85), hasBack: false));

    [Fact]
    public void A_cheap_card_without_a_product_is_never_queued_automatically()
    {
        var result = Result(0.10m, 0.99, 0.99);
        result.Candidates[0].IdProduct = null;
        Assert.Equal(ScanDecision.Review, ScanRules.Decide(result, hasBack: false));
    }

    [Fact]
    public void A_foil_magic_card_is_always_reviewed_even_when_cheap_and_sure()
    {
        var result = Result(0.20m, 0.99, 0.99);
        result.Recognition!.IsFoil = true;
        result.Prices!.TrendFoil = 0.20m;
        Assert.Equal(ScanDecision.Review, ScanRules.Decide(result, hasBack: false));
    }

    [Fact]
    public void A_pokemon_reverse_holo_is_always_reviewed()
    {
        var result = Result(0.20m, 0.99, 0.99);
        result.Candidates[0].Game = Game.Pokemon;
        result.Recognition!.Game = Game.Pokemon;
        result.Recognition.IsReverseHolo = true;
        Assert.Equal(ScanDecision.Review, ScanRules.Decide(result, hasBack: false));
    }

    [Theory]
    [InlineData(Game.Magic, true, false, "FOIL")]
    [InlineData(Game.Pokemon, true, false, "HOLO")]
    [InlineData(Game.Pokemon, false, true, "REVERSE HOLO")]
    [InlineData(Game.Magic, false, false, null)]
    public void The_finish_label_shows_what_claude_saw(Game game, bool foil, bool reverseHolo, string? expected) =>
        Assert.Equal(expected, ScanRules.FinishLabel(new RecognitionResult { Game = game, IsFoil = foil, IsReverseHolo = reverseHolo }));
}
