using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using CardScanner.Core;
using CardScanner.Server.Recognition;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CardScanner.Tests.Recognition;

public sealed class ClaudeApiRecognizerTests
{
    internal static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3];
    internal static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 9, 9];

    private readonly StubHandler _handler = new();

    private ClaudeApiRecognizer NewRecognizer(string? apiKey = "test-key", string model = "claude-sonnet-5-5") => new(
        new HttpClient(_handler),
        Options.Create(new ClaudeOptions { ApiKey = apiKey, Model = model, ApiBaseUrl = "https://anthropic.test" }),
        NullLogger<ClaudeApiRecognizer>.Instance);

    private static string ToolUseResponse(string inputJson) =>
        $$"""
        {"id":"msg_1","type":"message","role":"assistant","model":"claude-sonnet-5-5","stop_reason":"tool_use",
         "content":[{"type":"thinking","thinking":""},{"type":"tool_use","id":"toolu_1","name":"record_card","input":{{inputJson}}}]}
        """;

    [Fact]
    public async Task Sends_both_images_and_record_card_tool_and_parses_tool_input()
    {
        _handler.Response = (HttpStatusCode.OK, ToolUseResponse(ClaudeResponseParserTests.OnixJson));

        var result = await NewRecognizer().RecognizeAsync(Jpeg, Png, CancellationToken.None);

        Assert.Equal(Game.Pokemon, result.Game);
        Assert.Equal("Onix", result.Name);
        Assert.True(result.IsFirstEdition);
        Assert.NotNull(result.RawJson);
        Assert.Equal("Onix", JsonNode.Parse(result.RawJson!)!["name"]!.GetValue<string>());

        var request = _handler.LastRequest!;
        Assert.Equal("https://anthropic.test/v1/messages", request.Uri);
        Assert.Equal("test-key", request.Headers["x-api-key"]);
        Assert.Equal(ClaudeApiRecognizer.ApiVersion, request.Headers["anthropic-version"]);
        Assert.Equal(ClaudeApiRecognizer.FallbackBeta, request.Headers["anthropic-beta"]);

        var body = JsonNode.Parse(request.Body)!;
        Assert.Equal("claude-sonnet-5-5", body["model"]!.GetValue<string>());
        Assert.Equal("default", body["fallbacks"]!.GetValue<string>());
        Assert.Equal("auto", body["tool_choice"]!["type"]!.GetValue<string>());
        var tool = Assert.Single(body["tools"]!.AsArray())!;
        Assert.Equal("record_card", tool["name"]!.GetValue<string>());
        Assert.True(tool["strict"]!.GetValue<bool>());
        Assert.Equal("object", tool["input_schema"]!["type"]!.GetValue<string>());

        var images = body["messages"]![0]!["content"]!.AsArray().Where(c => c!["type"]!.GetValue<string>() == "image").ToList();
        Assert.Equal(2, images.Count);
        Assert.Equal("image/jpeg", images[0]!["source"]!["media_type"]!.GetValue<string>());
        Assert.Equal(Convert.ToBase64String(Jpeg), images[0]!["source"]!["data"]!.GetValue<string>());
        Assert.Equal("image/png", images[1]!["source"]!["media_type"]!.GetValue<string>());
    }

    [Fact]
    public async Task Front_only_sends_one_image_and_no_fallbacks_for_other_models()
    {
        _handler.Response = (HttpStatusCode.OK, ToolUseResponse(ClaudeResponseParserTests.OnixJson));

        await NewRecognizer(model: "claude-haiku-5-5").RecognizeAsync(Jpeg, null, CancellationToken.None);

        var body = JsonNode.Parse(_handler.LastRequest!.Body)!;
        Assert.Single(body["messages"]![0]!["content"]!.AsArray(), c => c!["type"]!.GetValue<string>() == "image");
        Assert.Null(body["fallbacks"]);
        Assert.False(_handler.LastRequest.Headers.ContainsKey("anthropic-beta"));
    }

    [Fact]
    public async Task Falls_back_to_json_in_text_when_no_tool_is_called()
    {
        _handler.Response = (HttpStatusCode.OK,
            """{"stop_reason":"end_turn","content":[{"type":"text","text":"```json\n{\"game\":\"Magic\",\"name\":\"Lightning Bolt\",\"condition\":\"Near Mint\"}\n```"}]}""");

        var result = await NewRecognizer().RecognizeAsync(Jpeg, null, CancellationToken.None);

        Assert.Equal("Lightning Bolt", result.Name);
        Assert.Equal(Condition.NM, result.Condition);
    }

    [Fact]
    public async Task Refusal_throws()
    {
        _handler.Response = (HttpStatusCode.OK, """{"stop_reason":"refusal","stop_details":{"type":"refusal","category":"cyber"},"content":[]}""");

        var ex = await Assert.ThrowsAsync<ClaudeRecognitionException>(() => NewRecognizer().RecognizeAsync(Jpeg, null, CancellationToken.None));

        Assert.Contains("refusal", ex.Message);
    }

    [Fact]
    public async Task Api_error_message_is_reported()
    {
        _handler.Response = (HttpStatusCode.Unauthorized, """{"type":"error","error":{"type":"authentication_error","message":"invalid x-api-key"}}""");

        var ex = await Assert.ThrowsAsync<ClaudeRecognitionException>(() => NewRecognizer().RecognizeAsync(Jpeg, null, CancellationToken.None));

        Assert.Contains("401", ex.Message);
        Assert.Contains("invalid x-api-key", ex.Message);
    }

    [Fact]
    public async Task Missing_api_key_throws_without_calling_the_api()
    {
        var ex = await Assert.ThrowsAsync<ClaudeRecognitionException>(() => NewRecognizer(apiKey: null).RecognizeAsync(Jpeg, null, CancellationToken.None));

        Assert.Contains("API key", ex.Message);
        Assert.Null(_handler.LastRequest);
    }

    [Fact]
    public async Task Unknown_image_format_throws()
    {
        await Assert.ThrowsAsync<ClaudeRecognitionException>(() => NewRecognizer().RecognizeAsync([1, 2, 3, 4], null, CancellationToken.None));
    }

    [Fact]
    public async Task Too_large_photo_throws_before_calling_the_api()
    {
        var big = new byte[ClaudeApiRecognizer.MaxImageBytes + 1];
        Jpeg.CopyTo(big, 0);

        var ex = await Assert.ThrowsAsync<ClaudeRecognitionException>(() => NewRecognizer().RecognizeAsync(big, null, CancellationToken.None));

        Assert.Contains("5 MB", ex.Message);
        Assert.Null(_handler.LastRequest);
    }

    internal sealed record CapturedRequest(string Uri, Dictionary<string, string> Headers, string Body);

    private sealed class StubHandler : HttpMessageHandler
    {
        public (HttpStatusCode Status, string Body) Response { get; set; } = (HttpStatusCode.OK, "{}");
        public CapturedRequest? LastRequest { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequest = new CapturedRequest(
                request.RequestUri!.ToString(),
                request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value)),
                await request.Content!.ReadAsStringAsync(cancellationToken));
            return new HttpResponseMessage(Response.Status) { Content = new StringContent(Response.Body, Encoding.UTF8, "application/json") };
        }
    }
}
