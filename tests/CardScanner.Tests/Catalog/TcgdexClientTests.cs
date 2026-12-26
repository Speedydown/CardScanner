using System.Net;
using CardScanner.Server.Catalog;
using CardScanner.Server.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CardScanner.Tests.Catalog;

public sealed class TcgdexClientTests : IDisposable
{
    private readonly string _cache = Directory.CreateTempSubdirectory("cardscanner-tcgdex-").FullName;
    private readonly StubHandler _handler = new();

    public void Dispose() => Directory.Delete(_cache, recursive: true);

    private TcgdexClient NewClient() => new(
        new StubFactory(_handler),
        Options.Create(new CatalogOptions { TcgdexBaseUrl = "https://tcgdex.test/v2/en" }),
        Options.Create(new StorageOptions { CachePath = _cache }),
        NullLogger<TcgdexClient>.Instance);

    private const string OnixJson =
        """{"name":"Onix","localId":"69","image":"https://assets.tcgdex.net/en/neo/neo1/69","attacks":[{"name":"Screech"},{"name":"Rage"}],"variants_detailed":[{"thirdParty":{"cardmarket":274469}}]}""";

    [Fact]
    public async Task Fetches_card_and_caches_it_on_disk()
    {
        _handler.Responses["/v2/en/sets/neo1/69"] = (HttpStatusCode.OK, OnixJson);

        var card = await NewClient().GetCardAsync("neo1", "69/111");

        Assert.Equal(274469, card?.IdProduct);
        Assert.Equal(["Screech", "Rage"], card!.Moves!);

        // Nieuwe client (lege geheugencache), server weg: de schijfcache levert de kaart.
        _handler.Responses.Clear();
        var fromDisk = await NewClient().GetCardAsync("neo1", "69");
        Assert.Equal(274469, fromDisk?.IdProduct);
        Assert.Equal(["Screech", "Rage"], fromDisk!.Moves!);
    }

    [Fact]
    public async Task Server_error_returns_null_and_is_not_cached()
    {
        _handler.Responses["/v2/en/sets/neo1/69"] = (HttpStatusCode.ServiceUnavailable, "");
        var client = NewClient();

        Assert.Null(await client.GetCardAsync("neo1", "69"));

        _handler.Responses["/v2/en/sets/neo1/69"] = (HttpStatusCode.OK, OnixJson);
        Assert.Equal(274469, (await client.GetCardAsync("neo1", "69"))?.IdProduct);
    }

    [Fact]
    public async Task Network_failure_returns_null()
    {
        _handler.Throw = true;

        Assert.Null(await NewClient().GetCardAsync("neo1", "69"));
    }

    [Fact]
    public async Task Tries_upper_case_and_zero_padded_local_ids()
    {
        _handler.Responses["/v2/en/sets/swsh9tg/TG05"] = (HttpStatusCode.OK, """{"name":"Pikachu","localId":"TG05"}""");
        _handler.Responses["/v2/en/sets/sv01/001"] = (HttpStatusCode.OK, """{"name":"Pineco","localId":"001"}""");
        var client = NewClient();

        Assert.Equal("TG05", (await client.GetCardAsync("swsh9tg", "TG05/TG30"))?.LocalId);
        Assert.Equal("001", (await client.GetCardAsync("sv01", "1"))?.LocalId);
        Assert.Contains("/v2/en/sets/swsh9tg/tg05", _handler.Requested); // eerst genormaliseerd, dan hoofdletters
    }

    [Fact]
    public async Task Unknown_card_is_cached_as_null_in_memory()
    {
        var client = NewClient();

        Assert.Null(await client.GetCardAsync("neo1", "999"));
        var requests = _handler.Requested.Count;
        Assert.Null(await client.GetCardAsync("neo1", "999"));
        Assert.Equal(requests, _handler.Requested.Count);
    }

    private sealed class StubFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        public Dictionary<string, (HttpStatusCode Status, string Body)> Responses { get; } = new(StringComparer.Ordinal);
        public List<string> Requested { get; } = [];
        public bool Throw { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Throw)
            {
                throw new HttpRequestException("network down");
            }

            var path = request.RequestUri!.AbsolutePath;
            Requested.Add(path);
            var (status, body) = Responses.TryGetValue(path, out var r) ? r : (HttpStatusCode.NotFound, "");
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }
    }
}
