using CardScanner.App.Services;
using CardScanner.Core;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;

namespace CardScanner.App.ViewModels;

/// <summary>Tab Scan: foto voorkant (verplicht) en achterkant (optioneel) maken of kiezen, en laten herkennen.</summary>
public sealed partial class ScanViewModel : ObservableObject, IRecipient<ScannedCardQueuedMessage>
{
    public const string Camera = "Camera";
    public const string Gallery = "Galerij";

    private readonly ICardScannerApi _api;
    private readonly IPhotoService _photos;
    private readonly IDialogService _dialogs;
    private readonly INavigationService _navigation;
    private readonly CardEditViewModel _editor;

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
    [NotifyCanExecuteChangedFor(nameof(RecognizeCommand))]
    public partial PhotoFile? Front { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBack))]
    public partial PhotoFile? Back { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RecognizeCommand), nameof(PickFrontCommand), nameof(PickBackCommand))]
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
        SelectedGame = GameOptions[0];
    }

    public void Receive(ScannedCardQueuedMessage message) => Reset();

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
        if (Front is not { } front)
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
            _editor.LoadScan(result, front.LocalPath);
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

