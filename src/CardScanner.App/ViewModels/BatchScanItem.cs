using CardScanner.App.Services;
using CardScanner.Core;
using CommunityToolkit.Mvvm.ComponentModel;

namespace CardScanner.App.ViewModels;

/// <summary>De stand van een foto in de scanlijst op het toestel.</summary>
public enum BatchScanStatus
{
    Waiting,
    Recognizing,
    Done,
    Failed,
}

/// <summary>
/// Een foto (met aantal) in de scanlijst: Claude herkent hem op de achtergrond, de gebruiker bekijkt het resultaat later.
/// </summary>
public sealed partial class BatchScanItem(PhotoFile front, PhotoFile? back, Game? gameHint, int quantity) : ObservableObject
{
    public PhotoFile Front { get; } = front;
    public PhotoFile? Back { get; } = back;
    public Game? GameHint { get; } = gameHint;
    public int Quantity { get; } = quantity;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(IsDone), nameof(CanRemove))]
    public partial BatchScanStatus Status { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(SetLine))]
    public partial ScanResult? Result { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    public partial string? Error { get; set; }

    public string QuantityText => $"{Quantity}×";
    public bool IsDone => Status == BatchScanStatus.Done;

    /// <summary>Tijdens het herkennen niet weg te halen (het antwoord komt toch).</summary>
    public bool CanRemove => Status != BatchScanStatus.Recognizing;

    /// <summary>De herkende kaart, of wat Claude zag als er geen Cardmarket-product is.</summary>
    private CardCandidate? Card => Result?.SelectedCandidate ?? Result?.Candidates.FirstOrDefault();

    public string Title => Card?.Name ?? Result?.Recognition?.Name ?? "Foto";

    public string SetLine => Card is { } c
        ? Formatting.SetLine(c.SetName, c.SetCode, c.CollectorNumber)
        : Result?.Recognition is { } r ? Formatting.SetLine(r.SetName, r.SetCode, r.CollectorNumber) : "";

    public string StatusText => Status switch
    {
        BatchScanStatus.Waiting => "Wacht op herkenning",
        BatchScanStatus.Recognizing => "Claude herkent de kaart…",
        BatchScanStatus.Done => "Klaar: tik om te bekijken",
        BatchScanStatus.Failed => Error is { Length: > 0 } e ? $"Mislukt: {e} Tik om opnieuw te proberen." : "Mislukt. Tik om opnieuw te proberen.",
        _ => Status.ToString(),
    };
}
