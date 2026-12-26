using System.Collections.ObjectModel;
using CardScanner.App.Services;
using CardScanner.Core;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;

namespace CardScanner.App.ViewModels;

/// <summary>
/// Tab Scan: foto voorkant (verplicht) en achterkant (optioneel) maken of kiezen, en laten herkennen. Direct
/// (Herkennen) of via de scanlijst: foto + aantal erin, Claude herkent ze één voor één op de achtergrond en de
/// gebruiker kan intussen de volgende kaart fotograferen en de resultaten later bekijken.
/// </summary>
public sealed partial class ScanViewModel : ObservableObject, IRecipient<ScannedCardQueuedMessage>
{
    public const string Camera = "Camera";
    public const string Gallery = "Galerij";

    private readonly ICardScannerApi _api;
    private readonly IPhotoService _photos;
    private readonly IDialogService _dialogs;
    private readonly INavigationService _navigation;
    private readonly CardEditViewModel _editor;

    /// <summary>De scans die uit de scanlijst komen (blijven bewaard als de kaart uit de lijst is gehaald).</summary>
    private readonly HashSet<Guid> _batchScanIds = [];

    public ScanViewModel(
        ICardScannerApi api, IPhotoService photos, IDialogService dialogs, INavigationService navigation,
        CardEditViewModel editor, IMessenger messenger)
    {
        _api = api;
        _photos = photos;
        _dialogs = dialogs;
        _navigation = navigation;
        _editor = editor;
        SelectedGame = GameOptions[0];
        Batch.CollectionChanged += (_, _) => UpdateBatchSummary();
        messenger.Register(this);
    }

    public IReadOnlyList<Option<Game?>> GameOptions { get; } =
    [
        new(null, "Automatisch"),
        new(Game.Magic, "Magic"),
        new(Game.Pokemon, "Pokémon"),
    ];

    [ObservableProperty]
    public partial Option<Game?> SelectedGame { get; set; } = null!;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFront))]
    [NotifyCanExecuteChangedFor(nameof(RecognizeCommand), nameof(AddToBatchCommand))]
    public partial PhotoFile? Front { get; set; }

    /// <summary>Het aantal exemplaren van deze kaart (voor de scanlijst).</summary>
    [ObservableProperty]
    public partial string QuantityText { get; set; } = "1";

    /// <summary>De scanlijst op het toestel, in volgorde van fotograferen.</summary>
    public ObservableCollection<BatchScanItem> Batch { get; } = [];

    /// <summary>Het lopende herkennen van de scanlijst (voor tests en om op te wachten).</summary>
    public Task BatchWork { get; private set; } = Task.CompletedTask;

    [ObservableProperty]
    public partial string BatchSummary { get; private set; } = "";

    public bool HasBatch => Batch.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBack))]
    public partial PhotoFile? Back { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RecognizeCommand), nameof(PickFrontCommand), nameof(PickBackCommand), nameof(AddToBatchCommand))]
    [NotifyPropertyChangedFor(nameof(IsNotBusy))]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial string? ErrorMessage { get; set; }

    public bool HasFront => Front is not null;
    public bool HasBack => Back is not null;
    public bool IsNotBusy => !IsBusy;

    partial void OnSelectedGameChanged(Option<Game?> value)
    {
        // Een Picker zet bij het opbouwen soms null; val dan terug op "Automatisch".
        if (value is null)
        {
            SelectedGame = GameOptions[0];
        }
    }

    /// <summary>Zet alles terug op een leeg Scan-scherm.</summary>
    public void Reset()
    {
        Front = null;
        Back = null;
        ErrorMessage = null;
        QuantityText = "1";
        SelectedGame = GameOptions[0];
    }

    /// <summary>
    /// Een kaart staat in de wachtrij. Kwam hij uit de scanlijst, dan gaat hij daar uit en blijft een half gemaakte
    /// volgende scan staan; anders (direct herkend) wordt het Scan-scherm leeggemaakt.
    /// </summary>
    public void Receive(ScannedCardQueuedMessage message)
    {
        // Ook als de kaart intussen uit de lijst is gehaald: dan niet de volgende scan wissen.
        if (message.ScanId is { } scanId && scanId != Guid.Empty && _batchScanIds.Contains(scanId))
        {
            if (Batch.FirstOrDefault(i => i.Result?.ScanId == scanId) is { } item)
            {
                Batch.Remove(item);
            }
        }
        else
        {
            Reset();
        }
    }

    // ---- Scanlijst ----

    private bool CanAddToBatch() => Front is not null && !IsBusy;

    /// <summary>De gemaakte foto('s) met het aantal in de scanlijst zetten en het scherm vrijmaken voor de volgende kaart.</summary>
    [RelayCommand(CanExecute = nameof(CanAddToBatch))]
    private async Task AddToBatchAsync()
    {
        if (Front is not { } front || await ReadQuantityAsync() is not { } quantity)
        {
            return;
        }

        Batch.Add(new BatchScanItem(front, Back, SelectedGame?.Value, quantity));
        Front = null;
        Back = null;
        QuantityText = "1";
        ErrorMessage = null; // het spel blijft staan: vaak scan je een stapel van één spel
        StartBatch();
    }

    /// <summary>Het ingevulde aantal (1–999), of null na een melding.</summary>
    private async Task<int?> ReadQuantityAsync()
    {
        if (int.TryParse(QuantityText?.Trim(), out var quantity) && quantity is >= 1 and <= 999)
        {
            return quantity;
        }

        await _dialogs.AlertAsync("Controleer de invoer", "Vul een aantal in van 1 tot en met 999.");
        return null;
    }

    /// <summary>Begint met herkennen als dat nog niet loopt; de lopende ronde pakt nieuwe foto's vanzelf op.</summary>
    private void StartBatch()
    {
        if (BatchWork.IsCompleted)
        {
            BatchWork = ProcessBatchAsync();
        }
    }

    private async Task ProcessBatchAsync()
    {
        // Eén tegelijk: de server laat Claude toch één foto per keer herkennen, zo komt de volgorde ook overeen.
        while (Batch.FirstOrDefault(i => i.Status == BatchScanStatus.Waiting) is { } item)
        {
            item.Status = BatchScanStatus.Recognizing;
            item.Error = null;
            UpdateBatchSummary();
            try
            {
                var result = await _api.ScanAsync(item.Front.Jpeg, item.Back?.Jpeg, item.GameHint);
                _batchScanIds.Add(result.ScanId);
                item.Result = result;
                item.Status = BatchScanStatus.Done;
            }
            catch (Exception ex) // ApiException met een Nederlandse melding; al het andere mag de lijst niet stoppen
            {
                item.Error = ex.Message;
                item.Status = BatchScanStatus.Failed;
            }

            UpdateBatchSummary();
        }
    }

    /// <summary>Klaar: het resultaat openen op het tabblad Resultaat (met het aantal). Mislukt: opnieuw proberen.</summary>
    [RelayCommand]
    private async Task OpenBatchItemAsync(BatchScanItem? item)
    {
        switch (item?.Status)
        {
            case BatchScanStatus.Failed:
                item.Status = BatchScanStatus.Waiting;
                UpdateBatchSummary();
                StartBatch();
                break;
            case BatchScanStatus.Done when item.Result is { } result:
                if (!await ConfirmReplaceResultAsync())
                {
                    return;
                }

                _editor.LoadScan(result, item.Front.LocalPath, item.Quantity);
                await _navigation.GoToAsync(AppTab.Result);
                break;
        }
    }

    [RelayCommand]
    private void RemoveBatchItem(BatchScanItem? item)
    {
        if (item is { CanRemove: true })
        {
            Batch.Remove(item);
        }
    }

    private void UpdateBatchSummary()
    {
        OnPropertyChanged(nameof(HasBatch));
        if (Batch.Count == 0)
        {
            BatchSummary = "";
            return;
        }

        int Count(BatchScanStatus s) => Batch.Count(i => i.Status == s);
        var parts = new List<string> { Batch.Count == 1 ? "1 foto" : $"{Batch.Count} foto's" };
        var busy = Count(BatchScanStatus.Waiting) + Count(BatchScanStatus.Recognizing);
        if (busy > 0) parts.Add($"{busy} nog te herkennen");
        if (Count(BatchScanStatus.Done) is > 0 and var done) parts.Add($"{done} klaar om te bekijken");
        if (Count(BatchScanStatus.Failed) is > 0 and var failed) parts.Add($"{failed} mislukt");
        BatchSummary = string.Join(" · ", parts);
    }

    /// <summary>Het Resultaat-scherm is gedeeld: vraag het voordat er iets open staands verloren gaat.</summary>
    private async Task<bool> ConfirmReplaceResultAsync()
    {
        if (_editor.IsExistingItem)
        {
            return await _dialogs.ConfirmAsync("Wachtrij-item open",
                "Op het tabblad Resultaat staat een wachtrij-item open. Niet-opgeslagen wijzigingen gaan verloren. Doorgaan?",
                "Doorgaan");
        }

        // Een direct herkende kaart die nog niet in de wachtrij staat (een kaart uit de scanlijst blijft in de lijst staan).
        if (_editor.HasUnsavedScan && !(_editor.ScanId is { } open && open != Guid.Empty && _batchScanIds.Contains(open)))
        {
            return await _dialogs.ConfirmAsync("Herkende kaart",
                "Op het tabblad Resultaat staat een herkende kaart die nog niet in de wachtrij staat. Die gaat verloren. Doorgaan?",
                "Doorgaan");
        }

        return true;
    }

    [RelayCommand(CanExecute = nameof(IsNotBusy))]
    private async Task PickFrontAsync()
    {
        if (await GetPhotoAsync("Foto voorkant") is { } photo)
        {
            Front = photo;
            ErrorMessage = null;
        }
    }

    [RelayCommand(CanExecute = nameof(IsNotBusy))]
    private async Task PickBackAsync()
    {
        if (await GetPhotoAsync("Foto achterkant") is { } photo)
        {
            Back = photo;
        }
    }

    [RelayCommand]
    private void RemoveBack() => Back = null;

    private bool CanRecognize() => Front is not null && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanRecognize))]
    private async Task RecognizeAsync()
    {
        if (Front is not { } front || await ReadQuantityAsync() is not { } quantity)
        {
            return;
        }

        // Het Resultaat-scherm is gedeeld: een geopend wachtrij-item zou ongemerkt verdwijnen.
        if (_editor.IsExistingItem
            && !await _dialogs.ConfirmAsync("Wachtrij-item open",
                "Op het tabblad Resultaat staat een wachtrij-item open. Niet-opgeslagen wijzigingen gaan verloren. Doorgaan met herkennen?",
                "Doorgaan"))
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        try
        {
            var result = await _api.ScanAsync(front.Jpeg, Back?.Jpeg, SelectedGame?.Value);
            _editor.LoadScan(result, front.LocalPath, quantity);
            await _navigation.GoToAsync(AppTab.Result);
        }
        catch (ApiException ex)
        {
            ErrorMessage = ex.Message;
            await _dialogs.AlertAsync(ex.IsConnectionProblem ? "Server niet bereikbaar" : "Herkenning mislukt", ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Vraagt camera of galerij en geeft de verkleinde foto (null bij annuleren of een fout).</summary>
    private async Task<PhotoFile?> GetPhotoAsync(string title)
    {
        var source = Gallery;
        if (_photos.IsCameraAvailable)
        {
            source = await _dialogs.ChooseAsync(title, [Camera, Gallery]);
            if (source is null)
            {
                return null;
            }
        }

        try
        {
            return source == Camera ? await _photos.CaptureAsync() : await _photos.PickAsync();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await _dialogs.AlertAsync("Foto mislukt", PhotoErrorMessage(ex));
            return null;
        }
    }

    private static string PhotoErrorMessage(Exception ex) => ex switch
    {
        PhotoPermissionException => "Geen toestemming voor de camera of de foto's. Geef CardScanner toegang in de Android-instellingen.",
        NotSupportedException => "Dit toestel heeft geen camera die de app kan gebruiken. Kies een foto uit de galerij.",
        _ => "De foto kon niet worden gemaakt of gelezen: " + ex.Message,
    };
}

