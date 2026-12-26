using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CardScanner.Core;
using Microsoft.Extensions.Options;

namespace CardScanner.Server.Recognition;

/// <summary>
/// Herkenning via de Anthropic Messages API (vision) met gestructureerde output via één tool <c>record_card</c>.
/// Het model kiest de tool zelf (<c>tool_choice: auto</c>; geforceerd tool-gebruik geeft op de huidige modellen een 400),
/// <c>strict: true</c> houdt de invoer schema-geldig.
/// </summary>
public sealed class ClaudeApiRecognizer(HttpClient http, IOptions<ClaudeOptions> options, ILogger<ClaudeApiRecognizer> logger) : ICardRecognizer
{
    public const string HttpClientName = "Anthropic";
    internal const string ApiVersion = "2026-10-21";
    internal const string FallbackBeta = "server-side-fallback-2026-07-01";

    /// <summary>Limiet van de API per afbeelding (5 MB, gemeten aan de base64-tekst).</summary>
    internal const int MaxImageBytes = 5 * 1024 * 1024 / 4 * 3;

    /// <summary>Modellen die server-side fallbacks (<c>fallbacks: "default"</c>) ondersteunen.</summary>
    private static readonly string[] FallbackModels = ["claude-sonnet-5-5", "claude-opus-5-5", "claude-opus-5", "claude-fable-5-1", "claude-fable-5-2"];

    private readonly ClaudeOptions _options = options.Value;

    public async Task<RecognitionResult> RecognizeAsync(byte[] front, byte[]? back, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(_options.ApiKey))
        {
            throw new ClaudeRecognitionException("Geen Anthropic API key: zet Anthropic:ApiKey of de env var ANTHROPIC_API_KEY.");
        }

        var useFallbacks = _options.UseFallbacks && FallbackModels.Contains(_options.Model);
        var body = BuildRequest(_options.Model, _options.MaxTokens, front, back, useFallbacks);

        using var request = new HttpRequestMessage(HttpMethod.Post, _options.ApiBaseUrl.TrimEnd('/') + "/v1/messages")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("x-api-key", _options.ApiKey);
        request.Headers.Add("anthropic-version", ApiVersion);
        if (useFallbacks)
        {
            request.Headers.Add("anthropic-beta", FallbackBeta);
        }

        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(1, _options.TimeoutSeconds)));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        string responseText;
        try
        {
            using var response = await http.SendAsync(request, linked.Token);
            responseText = await response.Content.ReadAsStringAsync(linked.Token);
            if (!response.IsSuccessStatusCode)
            {
                throw new ClaudeRecognitionException(
                    $"Anthropic API gaf {(int)response.StatusCode}: {ReadApiError(responseText)}");
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ClaudeRecognitionException($"Anthropic API gaf na {_options.TimeoutSeconds} s geen antwoord (Claude:TimeoutSeconds).");
        }
        catch (HttpRequestException ex)
        {
            throw new ClaudeRecognitionException($"Anthropic API niet bereikbaar: {ex.Message}", ex);
        }

        var result = ParseResponse(responseText);
        logger.LogInformation("Claude API herkende {Game} '{Name}' ({Confidence:P0})", result.Game, result.Name, result.Confidence);
        return result;
    }

    /// <summary>De request-body voor <c>POST /v1/messages</c>.</summary>
    internal static JsonObject BuildRequest(string model, int maxTokens, byte[] front, byte[]? back, bool useFallbacks)
    {
        var content = new JsonArray { Text("Photo of the FRONT of the card:"), Image(front) };
        if (back is { Length: > 0 })
        {
            content.Add(Text("Photo of the BACK of the card:"));
            content.Add(Image(back));
        }
        else
        {
            content.Add(Text("There is no photo of the back."));
        }

        content.Add(Text($"Identify this card and grade its condition. Record the result by calling the {RecognitionPrompt.ToolName} tool exactly once."));

        var body = new JsonObject
        {
            ["model"] = model,
            ["max_tokens"] = maxTokens,
            ["system"] = RecognitionPrompt.Instructions,
            ["tools"] = new JsonArray
            {
                new JsonObject
                {
                    ["name"] = RecognitionPrompt.ToolName,
                    ["description"] = RecognitionPrompt.ToolDescription,
                    ["input_schema"] = RecognitionPrompt.CreateSchema(),
                    ["strict"] = true,
                },
            },
            ["tool_choice"] = new JsonObject { ["type"] = "auto", ["disable_parallel_tool_use"] = true },
            ["messages"] = new JsonArray
            {
                new JsonObject { ["role"] = "user", ["content"] = content },
            },
        };
        if (useFallbacks)
        {
            body["fallbacks"] = "default";
        }

        return body;

        static JsonObject Text(string text) => new() { ["type"] = "text", ["text"] = text };

        static JsonObject Image(byte[] bytes) => bytes.Length > MaxImageBytes
            ? throw new ClaudeRecognitionException(
                $"De foto is {bytes.Length / 1024 / 1024.0:0.0} MB; de Anthropic API accepteert maximaal 5 MB per afbeelding. Verklein de foto (bv. JPEG, langste zijde ±1600 px).")
            : new()
        {
            ["type"] = "image",
            ["source"] = new JsonObject
            {
                ["type"] = "base64",
                ["media_type"] = ImageFormat.Detect(bytes).MediaType,
                ["data"] = Convert.ToBase64String(bytes),
            },
        };
    }

    /// <summary>Haalt de herkenning uit het antwoord: de invoer van de tool <c>record_card</c>, anders de tekst.</summary>
    internal static RecognitionResult ParseResponse(string responseText)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(responseText);
        }
        catch (JsonException ex)
        {
            throw new ClaudeRecognitionException("Het antwoord van de Anthropic API is geen JSON.", ex);
        }

        var stopReason = root?["stop_reason"]?.GetValue<string>();
        if (stopReason == "refusal")
        {
            var category = root?["stop_details"]?["category"]?.ToString();
            throw new ClaudeRecognitionException($"Claude weigerde de herkenning (refusal{(category is null ? "" : ", " + category)}).");
        }

        var blocks = root?["content"]?.AsArray() ?? [];
        var toolUse = blocks.FirstOrDefault(b =>
            b?["type"]?.GetValue<string>() == "tool_use" && b["name"]?.GetValue<string>() == RecognitionPrompt.ToolName);
        if (toolUse?["input"] is JsonObject input)
        {
            return ClaudeResponseParser.Parse(input.ToJsonString());
        }

        // Geen tool-aanroep: misschien staat de JSON in de tekst.
        var text = string.Join("\n", blocks
            .Where(b => b?["type"]?.GetValue<string>() == "text")
            .Select(b => b?["text"]?.GetValue<string>()));
        if (stopReason == "max_tokens" && string.IsNullOrWhiteSpace(text))
        {
            throw new ClaudeRecognitionException("Het antwoord van Claude is afgekapt (max_tokens); verhoog Claude:MaxTokens.");
        }

        return ClaudeResponseParser.Parse(text);
    }

    private static string ReadApiError(string responseText)
    {
        try
        {
            var message = JsonNode.Parse(responseText)?["error"]?["message"]?.GetValue<string>();
            if (!string.IsNullOrWhiteSpace(message))
            {
                return message;
            }
        }
        catch (JsonException)
        {
        }

        return responseText.Length <= 300 ? responseText : responseText[..300] + "…";
    }
}
