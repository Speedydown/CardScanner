using CardScanner.App.Services;
using CardScanner.Core;
using CommunityToolkit.Mvvm.ComponentModel;

namespace CardScanner.App.ViewModels;

/// <summary>Een keuze in een Picker: waarde plus Nederlandse tekst.</summary>
public sealed record Option<T>(T Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>Een kaart in de kandidaten- of zoeklijst.</summary>
public sealed partial class CandidateItem(CardCandidate card, PriceInfo? prices) : ObservableObject
{
    /// <summary>De printing die nu gekozen is (voor het vinkje in de lijst).</summary>
    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    public CardCandidate Card { get; } = card;
    public PriceInfo? Prices { get; } = prices;

    public string Title => Card.Name;

    public string Subtitle
    {
        get
        {
            var parts = new List<string> { Formatting.SetLine(Card.SetName, Card.SetCode, Card.CollectorNumber) };
            if (Prices?.Trend is { } trend)
            {
                parts.Add("trend " + Formatting.Money(trend));
            }

            if (Card.IdProduct is null)
            {
                parts.Add("geen Cardmarket-koppeling");
            }
            else if (Card.Confidence > 0)
            {
                parts.Add($"{Math.Round(Card.Confidence * 100):0}% zeker");
            }

            return string.Join(" · ", parts.Where(p => p.Length > 0));
        }
    }

    public string? ImageUrl => Card.ImageUrl;

    /// <summary>Dezelfde printing (zelfde product, of bij ontbrekend product dezelfde naam/set/nummer).</summary>
    public bool IsSameAs(CardCandidate? other) =>
        other is not null && (Card.IdProduct is { } id
            ? id == other.IdProduct
            : other.IdProduct is null && Card.Name == other.Name && Card.SetCode == other.SetCode && Card.CollectorNumber == other.CollectorNumber);
}

/// <summary>Een item in de wachtrijlijst.</summary>
public sealed class QueueRow(QueueItemDto item, string? photoUrl)
{
    public QueueItemDto Item { get; } = item;
    public string Name => Item.Name;
    public string SetLine => Formatting.SetLine(Item.SetName, Item.SetCode, Item.CollectorNumber);

    public string Details
    {
        get
        {
            var flags = new List<string> { Item.Condition.ToString(), Formatting.LanguageLabel(Item.Language) };
            if (Item.IsFoil) flags.Add("Foil");
            if (Item.IsFirstEdition) flags.Add("1st Edition");
            if (Item.IsReverseHolo) flags.Add("Reverse Holo");
            return string.Join(" · ", flags);
        }
    }

    public string QuantityAndPrice => $"{Item.Quantity}× {Formatting.Money(Item.Price)}";
    public string StatusText => Item.Status switch
    {
        QueueStatus.Failed when Item.Error is { Length: > 0 } error => $"{Formatting.StatusLabel(Item.Status)}: {error}",
        QueueStatus.Sold => $"{Formatting.StatusLabel(Item.Status)}"
            + (Item.SoldVia is { Length: > 0 } via ? $" via {via}" : "")
            + (Item.SoldAt is { } at ? $" op {at.ToLocalTime():d-M-yyyy}" : ""),
        _ => Formatting.StatusLabel(Item.Status),
    };

    public bool IsEditable => Item.Status == QueueStatus.Queued;

    /// <summary>Nog in de voorraad: kan als verkocht gemeld worden.</summary>
    public bool CanSell => Item.Status is QueueStatus.Queued or QueueStatus.Posted or QueueStatus.Failed;

    /// <summary>Catalogusafbeelding, anders de eigen foto.</summary>
    public string? Thumbnail => string.IsNullOrWhiteSpace(Item.ImageUrl) ? photoUrl : Item.ImageUrl;
}

/// <summary>
/// Messenger-bericht: de gescande kaart met deze <paramref name="ScanId"/> staat in de wachtrij. Het Scan-scherm mag leeg
/// (als het die scan was) en de scanwachtrij op het toestel haalt de bijbehorende foto weg.
/// </summary>
public sealed record ScannedCardQueuedMessage(Guid? ScanId);

/// <summary>
/// Messenger-bericht vanaf het Resultaat-scherm: voor de scan <paramref name="ScanId"/> een achterkant toevoegen
/// (<paramref name="Back"/> true) of de voorkant opnieuw fotograferen, en de kaart daarna opnieuw laten herkennen.
/// </summary>
public sealed record ScanPhotoRequestMessage(Guid ScanId, bool Back);
