using System.IO.Compression;
using System.Text;
using CardScanner.Server.Catalog;

namespace CardScanner.Tests.Catalog;

public sealed class CatalogFileReaderTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("cardscanner-reader-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    internal const string BoltLine =
        """{"object":"card","name":"Lightning Bolt","lang":"en","released_at":"2009-07-17","set":"m10","set_name":"Magic 2010","collector_number":"146","cardmarket_id":21192,"digital":false,"image_uris":{"small":"s","normal":"https://img/m10-146.jpg"},"prices":{"eur":"1.30"}}""";

    internal const string DelverLine =
        """{"name":"Delver of Secrets // Insectile Aberration","set":"isd","set_name":"Innistrad","collector_number":"51","cardmarket_id":242000,"card_faces":[{"name":"Delver of Secrets","image_uris":{"normal":"https://img/isd-51-front.jpg"}},{"name":"Insectile Aberration","image_uris":{"normal":"https://img/isd-51-back.jpg"}}]}""";

    internal const string DigitalLine =
        """{"name":"Arena Only","set":"ana","set_name":"Arena","collector_number":"1","digital":true}""";

    private string Write(string name, string content)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, content);
        return path;
    }

    internal static void WriteGzip(string path, string content)
    {
        using var file = File.Create(path);
        using var gz = new GZipStream(file, CompressionLevel.Fastest);
        gz.Write(Encoding.UTF8.GetBytes(content));
    }

    private static async Task<List<MagicCard>> ReadAll(string path)
    {
        var list = new List<MagicCard>();
        await foreach (var c in CatalogFileReader.ReadScryfallAsync(path))
        {
            list.Add(c);
        }

        return list;
    }

    [Fact]
    public async Task Reads_gzipped_json_lines()
    {
        var path = Path.Combine(_dir, "cards.jsonl.gz");
        WriteGzip(path, string.Join('\n', BoltLine, "{kapot", DelverLine, DigitalLine, ""));

        var cards = await ReadAll(path);

        Assert.Equal(2, cards.Count);
        var bolt = cards[0];
        Assert.Equal("Lightning Bolt", bolt.Name);
        Assert.Equal("m10", bolt.SetCode);
        Assert.Equal("Magic 2010", bolt.SetName);
        Assert.Equal("146", bolt.CollectorNumber);
        Assert.Equal(21192, bolt.CardmarketId);
        Assert.Equal("https://img/m10-146.jpg", bolt.ImageUrl);
        Assert.Equal(new DateOnly(2009, 7, 17), bolt.ReleasedAt);
        Assert.Equal("https://img/isd-51-front.jpg", cards[1].ImageUrl); // dubbelzijdig: card_faces[0]
    }

    [Fact]
    public async Task Reads_json_array_and_plain_json_lines_by_content()
    {
        var array = Write("cards.json", $"[\n{BoltLine},\n{DelverLine}\n]");
        Assert.Equal(2, (await ReadAll(array)).Count);

        var lines = Write("cards.data", $"\uFEFF{BoltLine}\r\n{DelverLine}\r\n");
        Assert.Equal(2, (await ReadAll(lines)).Count);

        var gzArray = Path.Combine(_dir, "cards-array.gz");
        WriteGzip(gzArray, $"[{BoltLine}]");
        Assert.Single(await ReadAll(gzArray));

        Assert.Empty(await ReadAll(Write("empty.json", "  ")));
    }

    internal const string MagicPriceGuide =
        """{"version":1,"createdAt":"2026-12-26T02:44:31+0100","priceGuides":[{"idProduct":21192,"idCategory":1,"avg":1.3,"low":0.27,"trend":1.34,"avg1":1.5,"avg7":1.2,"avg30":1.28,"avg-foil":6,"low-foil":2.5,"trend-foil":5.73,"avg1-foil":null,"avg7-foil":5,"avg30-foil":5.5}]}""";

    internal const string PokemonPriceGuide =
        """{"version":1,"createdAt":"2026-12-26T02:44:40+0100","priceGuides":[{"idProduct":274469,"idCategory":51,"avg":1.0,"low":0.02,"trend":1.09,"avg1":null,"avg7":1.1,"avg30":0.97,"avg-holo":null,"low-holo":0.5,"trend-holo":1.23,"avg1-holo":null,"avg7-holo":null,"avg30-holo":1.2}]}""";

    [Fact]
    public async Task Reads_price_guides_with_foil_and_holo_columns()
    {
        var magic = await CatalogFileReader.ReadPriceGuideAsync(Write("pg1.json", MagicPriceGuide));
        var bolt = magic[21192];
        Assert.Equal(1.34m, bolt.Trend);
        Assert.Equal(0.27m, bolt.Low);
        Assert.Equal(1.5m, bolt.Avg1);
        Assert.Equal(1.2m, bolt.Avg7);
        Assert.Equal(1.28m, bolt.Avg30);
        Assert.Equal(5.73m, bolt.TrendFoil);
        Assert.Equal(2.5m, bolt.LowFoil);
        Assert.Equal(5.5m, bolt.Avg30Foil);

        var pokemon = await CatalogFileReader.ReadPriceGuideAsync(Write("pg6.json", PokemonPriceGuide));
        var onix = pokemon[274469];
        Assert.Equal(1.09m, onix.Trend);
        Assert.Null(onix.Avg1);
        Assert.Equal(1.23m, onix.TrendFoil);
        Assert.Equal(0.5m, onix.LowFoil);
        Assert.Equal(1.2m, onix.Avg30Foil);

        var info = onix.ToPriceInfo();
        Assert.Equal("cardmarket-priceguide", info.Source);
        Assert.Equal(1.23m, info.TrendFoil);
    }

    internal const string PokemonProducts =
        """{"version":1,"createdAt":"2026-12-26T09:13:43+0100","products":[{"idProduct":274469,"name":"Onix [Screech | Rage]","idCategory":51,"categoryName":"Pokémon Single","idExpansion":1531,"idMetacard":264118,"dateAdded":"0000-00-00 00:00:00"},{"idProduct":274481,"name":"Totodile [Leer | Fury Swipes]","idCategory":51,"categoryName":"Pokémon Single","idExpansion":1531,"idMetacard":265039,"dateAdded":"0000-00-00 00:00:00"}]}""";

    internal const string TcgdexSets =
        """[{"id":"base1","name":"Base Set","logo":"x","cardCount":{"total":102,"official":102}},{"id":"neo1","name":"Neo Genesis","cardCount":{"total":111,"official":111}},{"name":"no id"}]""";

    [Fact]
    public async Task Reads_products_and_tcgdex_sets()
    {
        var products = await CatalogFileReader.ReadProductsAsync(Write("p6.json", PokemonProducts));
        Assert.Equal([new CardmarketProduct(274469, "Onix [Screech | Rage]", 1531), new CardmarketProduct(274481, "Totodile [Leer | Fury Swipes]", 1531)], products);

        var sets = await CatalogFileReader.ReadTcgdexSetsAsync(Write("sets.json", TcgdexSets));
        Assert.Equal([new PokemonSet("base1", "Base Set", 102), new PokemonSet("neo1", "Neo Genesis", 111)], sets);
    }

    [Fact]
    public void Tcgdex_card_json_maps_to_card_info()
    {
        const string json =
            """{"name":"Totodile","localId":"81","image":"https://assets.tcgdex.net/en/neo/neo1/81","attacks":[{"name":"Leer"},{"name":"Fury Swipes"}],"variants_detailed":[{"type":"normal","size":"jumbo"},{"type":"normal","thirdParty":{"cardmarket":274480,"tcgplayer":89992}}]}""";
        var dto = System.Text.Json.JsonSerializer.Deserialize<TcgdexClient.TcgdexCardDto>(json, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));

        var card = TcgdexClient.ToCardInfo("neo1", dto)!;

        Assert.Equal(new PokemonCardInfo("neo1", "81", "Totodile", 274480, "https://assets.tcgdex.net/en/neo/neo1/81/high.png", card.Moves, card.Variants), card);
        Assert.Equal(["Leer", "Fury Swipes"], card.Moves!);
        Assert.Equal(["normal"], card.Variants!);
    }
}
