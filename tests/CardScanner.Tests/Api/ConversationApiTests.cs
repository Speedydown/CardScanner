using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace CardScanner.Tests.Api;

public sealed class ConversationApiTests : IDisposable
{
    private readonly CardScannerApiFactory _factory = new();
    private readonly HttpClient _client;

    public ConversationApiTests() => _client = _factory.CreateClient();

    public void Dispose() => _factory.Dispose();

    private async Task<Dictionary<string, string>> Check(params (string Id, string Sender, string Message)[] seen)
    {
        var response = await _client.PostAsJsonAsync("/api/conversations/check", new
        {
            channel = "Vinted",
            conversations = seen.Select(s => new { externalId = s.Id, lastSender = s.Sender, lastMessage = s.Message }),
        });
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.EnumerateArray().ToDictionary(
            e => e.GetProperty("externalId").GetString()!, e => e.GetProperty("state").GetString()!);
    }

    [Fact]
    public async Task A_handled_message_is_unchanged_until_the_buyer_writes_again()
    {
        Assert.Equal("New", (await Check(("c1", "Buyer", "Zou je dit willen verkopen voor 23,00 €?")))["c1"]);

        var put = await _client.PutAsJsonAsync("/api/conversations/Vinted/c1", new
        {
            counterpart = "bryano22", listingExternalId = "v11385933851", lastSender = "Buyer",
            lastMessage = "Zou je dit willen verkopen voor 23,00 €?", status = "Reported", note = "bod onder de grens",
        });
        put.EnsureSuccessStatusCode();

        // Zelfde bericht, andere witruimte/hoofdletters: niets nieuws.
        Assert.Equal("Unchanged", (await Check(("c1", "buyer", "zou je dit  willen verkopen voor 23,00 €? ")))["c1"]);
        Assert.Equal("Changed", (await Check(("c1", "Buyer", "En voor 30?")))["c1"]);

        var list = await _client.GetStringAsync("/api/conversations?channel=Vinted");
        Assert.Contains("bryano22", list);
        Assert.Contains("Reported", list);
    }

    [Fact]
    public async Task Invalid_status_or_sender_is_refused()
    {
        var response = await _client.PutAsJsonAsync("/api/conversations/Vinted/c2", new { lastSender = "Bot", lastMessage = "x", status = "Maybe" });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
