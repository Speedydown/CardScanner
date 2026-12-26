using CardScanner.Server.Catalog;

namespace CardScanner.Tests.Catalog;

public sealed class CardTextTests
{
    [Theory]
    [InlineData("69/111", "69")]
    [InlineData(" #069 ", "69")]
    [InlineData("0146", "146")]
    [InlineData("146★", "146★")]
    [InlineData("TG01", "tg01")]
    [InlineData("0", "0")]
    [InlineData("000", "0")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void Normalizes_collector_numbers(string? input, string expected) =>
        Assert.Equal(expected, CardText.NormalizeNumber(input));

    [Theory]
    [InlineData("Lightning  Bolt", "lightning bolt")]
    [InlineData("Jötun Grunt", "jotun grunt")]
    [InlineData("Pokémon Center", "pokemon center")]
    [InlineData("Ach! Hans, Run!", "ach! hans, run!")]
    [InlineData("Gaea\u2019s Cradle", "gaea's cradle")]
    public void Normalizes_names(string input, string expected) =>
        Assert.Equal(expected, CardText.NormalizeName(input));

    [Theory]
    [InlineData("Onix [Rock Throw | Harden]", "onix")]
    [InlineData("Onix (69/111)", "onix")]
    [InlineData("Onix - 69/111", "onix")]
    [InlineData("Totodile Lv.15 [Bite | Shining Fang]", "totodile lv.15")]
    [InlineData("Dark Charizard", "dark charizard")]
    public void Strips_pokemon_names_to_base_name(string input, string expected) =>
        Assert.Equal(expected, CardText.PokemonBaseName(input));
}
