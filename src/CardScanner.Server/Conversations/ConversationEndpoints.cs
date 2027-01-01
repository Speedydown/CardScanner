using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using CardScanner.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace CardScanner.Server.Conversations;

/// <summary>Het laatste bericht van een gesprek zoals de agent het op het platform ziet.</summary>
public sealed class ConversationSeen
{
    public string ExternalId { get; set; } = "";

    /// <summary>"Buyer" of "Me".</summary>
    public string LastSender { get; set; } = "";

    /// <summary>De tekst van het laatste bericht (of de bod-tekst, bv. "Bod € 23,00").</summary>
    public string LastMessage { get; set; } = "";
}

public sealed class ConversationCheckRequest
{
    public string Channel { get; set; } = "";
    public List<ConversationSeen> Conversations { get; set; } = [];
}

/// <summary>New = nog nooit gezien, Changed = er is sinds de vorige keer iets nieuws, Unchanged = niets te doen.</summary>
public sealed record ConversationCheckResult(string ExternalId, string State, string? PreviousStatus, string? PreviousNote);

public sealed class ConversationUpdate
{
    public string? Counterpart { get; set; }
    public string? ListingExternalId { get; set; }
    public string LastSender { get; set; } = "";
    public string LastMessage { get; set; } = "";

    /// <summary>Answered, Reported, Accepted, Ignored of Closed.</summary>
    public string Status { get; set; } = "";

    public string? Note { get; set; }
}

public sealed record ConversationDto(
    string Channel, string ExternalId, string? Counterpart, string? ListingExternalId, string LastSender,
    string? LastMessageExcerpt, string Status, string? Note, DateTime FirstSeenAt, DateTime HandledAt);

/// <summary>
/// Geheugen van de AWM-agent per platform: welke kopersgesprekken hij al gezien en afgehandeld heeft. Zo beantwoordt of
/// meldt hij hetzelfde bericht (of bod) nooit twee keer, ook niet als er twee agents om beurten draaien.
/// <list type="bullet">
/// <item><c>POST /api/conversations/check</c> met de gesprekken uit de inbox → per gesprek New / Changed / Unchanged.</item>
/// <item><c>PUT /api/conversations/{channel}/{externalId}</c> na het afhandelen.</item>
/// <item><c>GET /api/conversations?channel=</c>: alles wat bekend is.</item>
/// </list>
/// </summary>
public static partial class ConversationEndpoints
{
    private static readonly HashSet<string> Senders = new(StringComparer.OrdinalIgnoreCase) { "Buyer", "Me" };
    private static readonly HashSet<string> Statuses = new(StringComparer.OrdinalIgnoreCase) { "Answered", "Reported", "Accepted", "Ignored", "Closed" };

    public static IEndpointRouteBuilder MapConversationEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/conversations", async (string? channel, CardScannerDbContext db, CancellationToken ct) =>
        {
            if (ChannelError(channel) is { } error)
            {
                return error;
            }

            var list = await db.Conversations.AsNoTracking().Where(c => c.Channel == channel!.Trim())
                .OrderByDescending(c => c.HandledAt).ToListAsync(ct);
            return Results.Ok(list.Select(ToDto));
        });

        app.MapPost("/api/conversations/check", async (ConversationCheckRequest request, CardScannerDbContext db, CancellationToken ct) =>
        {
            if (ChannelError(request.Channel) is { } error)
            {
                return error;
            }

            var channel = request.Channel.Trim();
            var ids = request.Conversations.Select(c => c.ExternalId.Trim()).ToList();
            var known = await db.Conversations.AsNoTracking()
                .Where(c => c.Channel == channel && ids.Contains(c.ExternalId)).ToDictionaryAsync(c => c.ExternalId, ct);
            return Results.Ok(request.Conversations.Select(c =>
            {
                var id = c.ExternalId.Trim();
                if (!known.TryGetValue(id, out var k))
                {
                    return new ConversationCheckResult(id, "New", null, null);
                }

                var same = k.LastMessageFingerprint == Fingerprint(c.LastSender, c.LastMessage);
                return new ConversationCheckResult(id, same ? "Unchanged" : "Changed", k.Status, k.Note);
            }));
        });

        app.MapPut("/api/conversations/{channel}/{externalId}", async (string channel, string externalId,
            ConversationUpdate update, CardScannerDbContext db, TimeProvider time, CancellationToken ct) =>
        {
            var errors = new Dictionary<string, string[]>();
            if (ChannelError(channel) is { } error)
            {
                return error;
            }

            if (string.IsNullOrWhiteSpace(externalId) || externalId.Trim().Length > 128)
            {
                errors["externalId"] = ["externalId is verplicht (max. 128 tekens)."];
            }

            if (!Senders.Contains(update.LastSender))
            {
                errors["lastSender"] = ["lastSender moet Buyer of Me zijn."];
            }

            if (!Statuses.Contains(update.Status))
            {
                errors["status"] = ["status moet Answered, Reported, Accepted, Ignored of Closed zijn."];
            }

            if (errors.Count > 0)
            {
                return Results.ValidationProblem(errors);
            }

            var ch = channel.Trim();
            var id = externalId.Trim();
            var now = time.GetUtcNow().UtcDateTime;
            var c = await db.Conversations.FirstOrDefaultAsync(x => x.Channel == ch && x.ExternalId == id, ct);
            if (c is null)
            {
                c = new Conversation { Channel = ch, ExternalId = id, FirstSeenAt = now };
                db.Conversations.Add(c);
            }

            c.Counterpart = Cut(update.Counterpart, 100) ?? c.Counterpart;
            c.ListingExternalId = Cut(update.ListingExternalId, 64) ?? c.ListingExternalId;
            c.LastSender = Senders.First(s => s.Equals(update.LastSender, StringComparison.OrdinalIgnoreCase));
            c.LastMessageFingerprint = Fingerprint(update.LastSender, update.LastMessage);
            c.LastMessageExcerpt = Cut(Normalize(update.LastMessage), 300);
            c.Status = Statuses.First(s => s.Equals(update.Status, StringComparison.OrdinalIgnoreCase));
            c.Note = Cut(update.Note, 1000);
            c.HandledAt = now;
            await db.SaveChangesAsync(ct);
            return Results.Ok(ToDto(c));
        });

        return app;
    }

    /// <summary>Hash van afzender + tekst, ongevoelig voor hoofdletters en witruimte.</summary>
    internal static string Fingerprint(string sender, string message)
    {
        var text = $"{sender.Trim().ToLowerInvariant()}|{Normalize(message).ToLowerInvariant()}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..32];
    }

    private static string Normalize(string? text) => Whitespace().Replace(text ?? "", " ").Trim();

    private static string? Cut(string? text, int max) =>
        string.IsNullOrWhiteSpace(text) ? null : text.Trim().Length <= max ? text.Trim() : text.Trim()[..max];

    private static IResult? ChannelError(string? channel) =>
        string.IsNullOrWhiteSpace(channel) || channel.Trim().Length > 32
            ? Results.ValidationProblem(new Dictionary<string, string[]> { ["channel"] = ["channel is verplicht (max. 32 tekens), bv. Marktplaats."] })
            : null;

    private static ConversationDto ToDto(Conversation c) => new(
        c.Channel, c.ExternalId, c.Counterpart, c.ListingExternalId, c.LastSender, c.LastMessageExcerpt, c.Status, c.Note,
        c.FirstSeenAt, c.HandledAt);

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
