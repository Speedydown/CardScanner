using System.Net;
using CardScanner.Core;
using CardScanner.Server.Recognition;
using CardScanner.Server.Scanning;
using Microsoft.Extensions.Logging.Abstractions;

namespace CardScanner.Tests.Scanning;

public sealed class CandidatePickerTests
{
    private static CardCandidate Mountain(int id, string set, string number, double confidence = 0.3) => new()
    {
        Game = Game.Magic,
        IdProduct = id,
        Name = "Mountain",
        SetCode = set,
        CollectorNumber = number,
        ImageUrl = $"https://img.test/{set}-{number}.jpg",
        Confidence = confidence,
    };

    private static List<CardCandidate> PortalMountains() =>
    [
        Mountain(9978, "P02", "161"),
        Mountain(9977, "P02", "160"),
        Mountain(9979, "P02", "162"),
    ];

    [Fact]
    public async Task Claude_s_visual_choice_goes_first()
    {
        var recognizer = new PickingRecognizer { Choice = new PrintingChoice(1, "zelfde roze lucht") };
        var picker = new CandidatePicker(recognizer, new ImageClients(), NullLogger<CandidatePicker>.Instance);

        var result = await picker.PickAsync([1, 2, 3], PortalMountains(), CancellationToken.None);

        Assert.Equal([9977, 9978, 9979], result.Select(c => c.IdProduct!.Value));
        Assert.Equal(CandidatePicker.PickedConfidence, result[0].Confidence);
        Assert.Equal(3, recognizer.ImageCount);
    }

    [Fact]
    public async Task No_choice_keeps_the_catalog_order()
    {
        var picker = new CandidatePicker(new PickingRecognizer(), new ImageClients(), NullLogger<CandidatePicker>.Instance);

        var result = await picker.PickAsync([1], PortalMountains(), CancellationToken.None);

        Assert.Equal([9978, 9977, 9979], result.Select(c => c.IdProduct!.Value));
    }

    [Fact]
    public async Task A_failing_comparison_keeps_the_catalog_order()
    {
        var picker = new CandidatePicker(new PickingRecognizer { Fail = true }, new ImageClients(), NullLogger<CandidatePicker>.Instance);

        var result = await picker.PickAsync([1], PortalMountains(), CancellationToken.None);

        Assert.Equal(9978, result[0].IdProduct);
    }

    [Fact]
    public async Task Images_that_cannot_be_downloaded_are_left_out()
    {
        var recognizer = new PickingRecognizer { Choice = new PrintingChoice(1, null) };
        var images = new ImageClients { Missing = "P02-161" };
        var picker = new CandidatePicker(recognizer, images, NullLogger<CandidatePicker>.Instance);

        var result = await picker.PickAsync([1], PortalMountains(), CancellationToken.None);

        // Zonder #161 zijn de vergeleken afbeeldingen #160 en #162: keuze 1 (index) is #162.
        Assert.Equal(2, recognizer.ImageCount);
        Assert.Equal(9979, result[0].IdProduct);
    }

    [Fact]
    public void Not_compared_when_the_best_candidate_is_sure_or_there_is_nothing_to_choose()
    {
        Assert.False(CandidatePicker.ShouldCompare([Mountain(1, "MIR", "346", 1.0), Mountain(2, "MIR", "347")]));
        Assert.False(CandidatePicker.ShouldCompare([Mountain(1, "MIR", "346")]));
        Assert.False(CandidatePicker.ShouldCompare([Mountain(1, "MIR", "346"), new CardCandidate { IdProduct = 2, Name = "Mountain" }]));
        Assert.True(CandidatePicker.ShouldCompare(PortalMountains()));
    }

    [Theory]
    [InlineData("""{"choice": 2, "reason": "zelfde afbeelding"}""", 1)]
    [InlineData("""```json\n{"choice": "3", "reason": "x"}\n```""", 2)]
    [InlineData("""{"choice": null, "reason": "geen past"}""", null)]
    [InlineData("""{"choice": 7, "reason": "te hoog"}""", null)]
    [InlineData("geen json", null)]
    public void Parses_the_choice(string text, int? index) =>
        Assert.Equal(index, ClaudeResponseParser.ParsePick(text.Replace("\\n", "\n"), 3)?.Index);

    private sealed class PickingRecognizer : ICardRecognizer
    {
        public PrintingChoice? Choice { get; init; }
        public bool Fail { get; init; }
        public int ImageCount { get; private set; }

        public Task<RecognitionResult> RecognizeAsync(byte[] front, byte[]? back, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<PrintingChoice?> PickPrintingAsync(byte[] front, IReadOnlyList<byte[]> candidates, CancellationToken cancellationToken)
        {
            ImageCount = candidates.Count;
            return Fail ? throw new ClaudeRecognitionException("nep-fout") : Task.FromResult(Choice);
        }
    }

    private sealed class ImageClients : IHttpClientFactory
    {
        public string? Missing { get; init; }

        public HttpClient CreateClient(string name) => new(new Handler(Missing));

        private sealed class Handler(string? missing) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                Task.FromResult(missing is not null && request.RequestUri!.AbsolutePath.Contains(missing, StringComparison.Ordinal)
                    ? new HttpResponseMessage(HttpStatusCode.NotFound)
                    : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([0xFF, 0xD8, 0xFF]) });
        }
    }
}
