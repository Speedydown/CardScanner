using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;

namespace CardScanner.Server.Sales;

/// <summary>
/// Instellingen voor het lezen van de Cardmarket-verkoopmails (sectie <c>CardmarketMail</c>). Het wachtwoord is een
/// secret: alleen in appsettings.Production.json op de server, nooit in git. Zonder gebruiker of wachtwoord staat het uit.
/// </summary>
public sealed class CardmarketMailOptions
{
    public const string SectionName = "CardmarketMail";

    public string Host { get; set; } = "imap.transip.email";
    public int Port { get; set; } = 993;
    public bool UseSsl { get; set; } = true;
    public string? User { get; set; }
    public string? Password { get; set; }
    public string Folder { get; set; } = "INBOX";
    public string From { get; set; } = "noreply@cardmarket.com";

    /// <summary>Hoe vaak de mailbox gelezen wordt.</summary>
    public int PollMinutes { get; set; } = 10;

    /// <summary>Hoe ver terug (in dagen) de mails gelezen worden. Oudere verkopen blijven buiten beschouwing.</summary>
    public int SinceDays { get; set; } = 14;

    public bool Enabled => !string.IsNullOrWhiteSpace(User) && !string.IsNullOrWhiteSpace(Password);
}

/// <summary>Eén Cardmarket-mail, los van IMAP (zo is de verwerking te testen).</summary>
public sealed record CardmarketMail(DateTimeOffset Date, string Subject, string? Body);

public sealed record CardmarketMailSyncResult(
    bool Enabled, int Mails, int Booked, int AlreadyBooked, int Reverted, List<string> Unmatched, string? Error)
{
    /// <summary>Aantal "Please ship"-mails verwerkt tot een bestelling.</summary>
    public int Orders { get; init; }

    public static CardmarketMailSyncResult Disabled() => new(false, 0, 0, 0, 0, [], null);
}

/// <summary>Bron van Cardmarket-mails; in productie IMAP, in de tests een lijst.</summary>
public interface ICardmarketMailSource
{
    Task<List<CardmarketMail>> FetchAsync(CardmarketMailOptions options, CancellationToken ct);
}

/// <summary>Leest via IMAP (alleen-lezen) de mails van Cardmarket over verkopen en annuleringen.</summary>
public sealed class ImapCardmarketMailSource : ICardmarketMailSource
{
    public async Task<List<CardmarketMail>> FetchAsync(CardmarketMailOptions options, CancellationToken ct)
    {
        using var client = new ImapClient { Timeout = 60_000 };
        await client.ConnectAsync(options.Host, options.Port,
            options.UseSsl ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTlsWhenAvailable, ct);
        await client.AuthenticateAsync(options.User!, options.Password!, ct);

        var folder = await client.GetFolderAsync(options.Folder, ct);
        await folder.OpenAsync(FolderAccess.ReadOnly, ct);

        var since = DateTime.UtcNow.Date.AddDays(-Math.Max(1, options.SinceDays));
        var uids = await folder.SearchAsync(SearchQuery.FromContains(options.From).And(SearchQuery.DeliveredAfter(since)), ct);
        var mails = new List<CardmarketMail>();
        if (uids.Count > 0)
        {
            var summaries = await folder.FetchAsync(uids, MessageSummaryItems.Envelope | MessageSummaryItems.UniqueId, ct);
            foreach (var summary in summaries)
            {
                var subject = summary.Envelope?.Subject ?? "";
                var parsed = CardmarketMailParser.ParseSubject(subject);
                if (parsed is null || parsed.Kind == CardmarketMailKind.Other)
                {
                    continue;
                }

                string? body = null;
                if (parsed.Kind is CardmarketMailKind.Sold or CardmarketMailKind.PleaseShip)
                {
                    var message = await folder.GetMessageAsync(summary.UniqueId, ct);
                    body = message.TextBody ?? HtmlToText(message.HtmlBody);
                }

                mails.Add(new CardmarketMail(summary.Envelope?.Date ?? DateTimeOffset.MinValue, subject, body));
            }
        }

        await client.DisconnectAsync(true, ct);
        return mails;
    }

    private static string? HtmlToText(string? html) => html is null
        ? null
        : System.Net.WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Replace(
            System.Text.RegularExpressions.Regex.Replace(html, @"<br\s*/?>|</p>|</div>|</tr>", "\n", System.Text.RegularExpressions.RegexOptions.IgnoreCase),
            "<[^>]+>", ""));
}

/// <summary>Verwerkt de Cardmarket-mails: SOLD boekt af, een annulering draait het terug (in volgorde van binnenkomst).</summary>
public sealed class CardmarketMailSync(
    IOptionsMonitor<CardmarketMailOptions> options,
    ICardmarketMailSource source,
    IServiceScopeFactory scopes,
    ILogger<CardmarketMailSync> logger)
{
    private readonly SemaphoreSlim _lock = new(1, 1);

    public CardmarketMailSyncResult? LastResult { get; private set; }
    public DateTimeOffset? LastRun { get; private set; }

    public async Task<CardmarketMailSyncResult> SyncAsync(CancellationToken ct)
    {
        var current = options.CurrentValue;
        if (!current.Enabled)
        {
            return CardmarketMailSyncResult.Disabled();
        }

        await _lock.WaitAsync(ct);
        try
        {
            CardmarketMailSyncResult result;
            try
            {
                var mails = await source.FetchAsync(current, ct);
                result = await ProcessAsync(mails, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Cardmarket-mails lezen via IMAP mislukt");
                result = new CardmarketMailSyncResult(true, 0, 0, 0, 0, [], ex.Message);
            }

            LastResult = result;
            LastRun = DateTimeOffset.UtcNow;
            return result;
        }
        finally
        {
            _lock.Release();
        }
    }

    internal async Task<CardmarketMailSyncResult> ProcessAsync(IEnumerable<CardmarketMail> mails, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var booker = scope.ServiceProvider.GetRequiredService<CardmarketSaleBooker>();
        var orders = scope.ServiceProvider.GetRequiredService<CardmarketOrderService>();
        int count = 0, booked = 0, already = 0, reverted = 0, orderCount = 0;
        var unmatched = new List<string>();
        foreach (var mail in mails.OrderBy(m => m.Date))
        {
            var subject = CardmarketMailParser.ParseSubject(mail.Subject);
            if (subject is null)
            {
                continue;
            }

            count++;
            if (subject.Kind == CardmarketMailKind.Sold)
            {
                var result = await booker.BookAsync(subject.Shipment, CardmarketMailParser.ParseArticles(mail.Body), ct);
                booked += result.Booked;
                already += result.AlreadyBooked;
                unmatched.AddRange(result.Unmatched.Select(u => $"zending {subject.Shipment}: {u}"));
            }
            else if (subject.Kind == CardmarketMailKind.PleaseShip)
            {
                // Betaald: de bestelling met het adres voor het verzendlabel. De inhoud boekt ook af, voor het geval
                // de SOLD-mail gemist is (zelfde regels, dus geen dubbele afboeking).
                if (CardmarketMailParser.ParseOrder(mail.Body) is { } order)
                {
                    await orders.UpsertAsync(subject.Shipment, order, mail.Date, ct);
                    orderCount++;
                }

                var result = await booker.BookAsync(subject.Shipment, CardmarketMailParser.ParseArticles(mail.Body), ct);
                booked += result.Booked;
                already += result.AlreadyBooked;
                unmatched.AddRange(result.Unmatched.Select(u => $"zending {subject.Shipment}: {u}"));
            }
            else if (subject.Kind == CardmarketMailKind.Arrived)
            {
                await orders.SetStatusAsync(subject.Shipment, Data.CardmarketOrderStatus.Arrived, ct);
            }
            else if (subject.Kind == CardmarketMailKind.Cancelled)
            {
                reverted += await booker.CancelAsync(subject.Shipment, ct);
                await orders.SetStatusAsync(subject.Shipment, Data.CardmarketOrderStatus.Cancelled, ct);
            }
        }

        return new CardmarketMailSyncResult(true, count, booked, already, reverted, unmatched, null) { Orders = orderCount };
    }
}

/// <summary>Leest elke <see cref="CardmarketMailOptions.PollMinutes"/> minuten de mailbox.</summary>
public sealed class CardmarketMailWatcher(CardmarketMailSync sync, IOptionsMonitor<CardmarketMailOptions> options, ILogger<CardmarketMailWatcher> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.CurrentValue.Enabled)
        {
            logger.LogInformation("Cardmarket-mails: uit (geen CardmarketMail:User/Password ingesteld)");
        }

        try
        {
            await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                var result = await sync.SyncAsync(stoppingToken);
                if (result.Enabled && result.Error is null && (result.Booked > 0 || result.Reverted > 0))
                {
                    logger.LogInformation("Cardmarket-mails: {Booked} artikel(en) afgeboekt, {Reverted} teruggedraaid", result.Booked, result.Reverted);
                }

                await Task.Delay(TimeSpan.FromMinutes(Math.Max(1, options.CurrentValue.PollMinutes)), stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}
