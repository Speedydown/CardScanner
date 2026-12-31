using CardScanner.App.Services;
using CardScanner.Core;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;

namespace CardScanner.App.ViewModels;

/// <summary>
/// Tab Scan. Snel scannen: foto, aantal, foto, aantal, ... de foto's gaan in de <see cref="ScanQueue"/> en worden op de
/// achtergrond herkend; de resultaten bekijk je later. Daarnaast één kaart met voorkant, optionele achterkant en aantal:
/// in de scanwachtrij zetten ("In scanlijst, volgende kaart") of direct laten herkennen.
/// </summary>
public sealed partial class ScanViewModel : ObservableObject, IRecipient<ScannedCardQueuedMessage>, IRecipient<ScanPhotoRequestMessage>
{
    public const string Camera = "Camera";
    public const string Gallery = "Galerij";

    private readonly ICardScannerApi _api;
    private readonly IPhotoService _photos;
    private readonly IDialogService _dialogs;
    private readonly INavigationService _navigation;
    private readonly CardEditViewModel _editor;
    private Guid? _lastScanId;

    public ScanViewModel(
        ICardScannerApi api, IPhotoService photos, IDialogService dialogs, INavigationService navigation,
        CardEditViewModel editor, ScanQueue queue, IMessenger messenger)
    {
        _api = api;
        _photos = photos;
        _dialogs = dialogs;
        _navigation = navigation;
        _editor = editor;
        Queue = queue;
        SelectedGame = GameOptions[0];
        messenger.RegisterAll(this);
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

    /// <summary>Het aantal exemplaren van deze kaart (voor de scanlijst en voor direct herkennen).</summary>
    [ObservableProperty]
    public partial string QuantityText { get; set; } = "1";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBack))]
    public partial PhotoFile? Back { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RecognizeCommand), nameof(PickFrontCommand), nameof(PickBackCommand), nameof(AddToBatchCommand))]
    [NotifyPropertyChangedFor(nameof(IsNotBusy))]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial string? ErrorMessage { get; set; }

    /// <summary>De scanwachtrij op het toestel.</summary>
    public ScanQueue Queue { get; }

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
    /// Alleen leegmaken als de opgeslagen kaart direct van dit scherm herkend was. Een kaart uit de scanwachtrij gaat
    /// daar uit (<see cref="ScanQueue"/>) en een half gemaakte volgende scan blijft staan.
    /// </summary>
    public void Receive(ScannedCardQueuedMessage message)
    {
        if (_lastScanId is not null && message.ScanId == _lastScanId)
        {
            _lastScanId = null;
            Reset();
        }
    }

    public void Receive(ScanPhotoRequestMessage message) => PendingPhotoChange = ChangePhotoAsync(message.ScanId, message.Back);

    /// <summary>De laatst gestarte fotowijziging vanaf het Resultaat-scherm (voor tests).</summary>
    internal Task PendingPhotoChange { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Vanaf het Resultaat-scherm: achterkant toevoegen of de voorkant opnieuw fotograferen, en opnieuw laten herkennen.
    /// Een kaart uit de scanwachtrij gaat terug de wachtrij in; een losse scan van dit scherm wordt meteen opnieuw herkend.
    /// </summary>
    internal async Task ChangePhotoAsync(Guid scanId, bool back)
    {
        var job = Queue.Jobs.FirstOrDefault(j => j.Result?.ScanId == scanId);
        var single = job is null && _lastScanId == scanId && Front is not null;
        if (job is null && !single)
        {
            await _dialogs.AlertAsync("Foto wijzigen", "Deze kaart staat niet meer in de scanlijst. Scan hem opnieuw op het tabblad Scan.");
            return;
        }

        if (await GetPhotoAsync(back ? "Foto achterkant" : "Foto voorkant") is not { } photo)
        {
            return;
        }

        if (job is not null)
        {
            if (back)
            {
                Queue.AddBack(job, photo);
            }
            else
            {
                Queue.ReplaceFront(job, photo);
            }

            _editor.Clear();
            await _navigation.GoToAsync(AppTab.Scan);
            return;
        }

        if (back)
        {
            Back = photo;
        }
        else
        {
            Front = photo;
        }

        await RecognizeAsync();
    }

    // ---- Scanlijst:één kaart (met achterkant en aantal) in de scanwachtrij ----

    private bool CanAddToBatch() => Front is not null && !IsBusy;

    /// <summary>
    /// De gemaakte foto('s) met het ingevulde aantal in de scanwachtrij zetten en het scherm vrijmaken voor de volgende
    /// kaart; Claude herkent ze op de achtergrond.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanAddToBatch))]
    private async Task AddToBatchAsync()
    {
        if (Front is not { } front || await ReadQuantityAsync() is not { } quantity)
        {
            return;
        }

        Queue.Add(front, Back, quantity, SelectedGame?.Value);
        Front = null;
        Back = null;
        QuantityText = "1";
        ErrorMessage = null; // het spel blijft staan: vaak scan je een stapel van één spel
    }

    /// <summary>Het ingevulde aantal (1–999), of null na een melding.</summary>
    private async Task<int?> ReadQuantityAsync()
    {
        if (Formatting.TryParseQuantity(QuantityText, out var quantity))
        {
            return quantity;
        }

        await _dialogs.AlertAsync("Controleer de invoer", "Vul een aantal in van 1 tot en met 999.");
        return null;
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

        // Een geopend resultaat uit de scanwachtrij (met misschien aangepaste prijs of aantal) ook niet ongemerkt vervangen.
        if (!_editor.IsExistingItem && _editor.HasUnsavedScan && _editor.CurrentScanId != _lastScanId
            && !await _dialogs.ConfirmAsync("Resultaat open",
                "Op het tabblad Resultaat staat een kaart uit de scanwachtrij open. Niet-opgeslagen wijzigingen gaan verloren (de foto blijft in de scanwachtrij). Doorgaan met herkennen?",
                "Doorgaan"))
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        try
        {
            // Via de scanwachtrij, zodat de server nooit twee Claude-herkenningen tegelijk draait.
            var result = await Queue.ScanNowAsync(front.Jpeg, Back?.Jpeg, SelectedGame?.Value);
            _lastScanId = result.ScanId;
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

    // ---- Snel scannen (scanwachtrij op het toestel) ----

    public const string RemoveJobAction = "Weghalen";
    public const string TakeBackAction = "Achterkant fotograferen";
    public const string SkipBackAction = "Zonder achterkant bekijken";
    public const string RecognizeAgainAction = "Opnieuw herkennen";
    public const string StopAction = "Stoppen";
    public const string BackPromptMessage = "Waardevol en de conditie is onzeker. Pak deze kaart en fotografeer de achterkant.";

    public const string ChangeQuantityAction = "Aantal wijzigen";
    public const string NextPhotoAccept = "Volgende foto";

    /// <summary>
    /// Foto, aantal, foto, aantal, ... Na elke foto vraagt de app het aantal (standaard 1, dus meteen op "Volgende foto"
    /// voor één exemplaar) en gaat de camera weer open. Claude herkent de foto's op de achtergrond, dus je hoeft niet te
    /// wachten; de resultaten bekijk je daarna. Stoppen: annuleer de camera of kies "Stoppen" bij het aantal; dat bewaart
    /// het ingevulde aantal en opent de camera niet meer.
    /// <para>
    /// De foto staat al in de (bewaarde) scanwachtrij voordat het aantal gevraagd wordt, zodat hij niet kwijt kan raken:
    /// de terugknop bij het aantal houdt hem met aantal 1 en stopt ook. Weghalen kan daarna met ✕ in de lijst. De
    /// automatische wachtrij op de server plaatst de kaart pas als het aantal vaststaat.
    /// </para>
    /// </summary>
    [RelayCommand]
    private async Task QuickScanAsync()
    {
        if (await ChooseSourceAsync("Snel scannen") is not { } source)
        {
            return;
        }

        await AddRecoveredPhotosAsync();
        while (await FetchPhotoAsync(source) is { } photo)
        {
            var job = Queue.Add(photo, 1, SelectedGame?.Value);
            Queue.BeginQuantityChange(job);
            var answer = await AskQuickQuantityAsync($"Foto {job.Number}: aantal");
            await Queue.EndQuantityChangeAsync(job, answer?.Quantity);
            if (answer is not { Stop: false })
            {
                break;
            }
        }

        await AddRecoveredPhotosAsync();
    }

    private const string QuantityQuestion = "Hoeveel exemplaren van deze kaart?";
    private const string QuantityInvalid = "Vul een aantal in van 1 tot en met 999.";

    /// <summary>Vraagt het aantal (1–999) tot het geldig is; null als de gebruiker annuleert.</summary>
    private async Task<int?> AskQuantityAsync(string title, string initial)
    {
        var message = QuantityQuestion;
        while (await _dialogs.PromptNumberAsync(title, message, initial) is { } text)
        {
            if (Formatting.TryParseQuantity(text, out var quantity))
            {
                return quantity;
            }

            initial = "1";
            message = QuantityInvalid;
        }

        return null;
    }

    /// <summary>
    /// Het aantal in de snelle scanlus, tot het geldig is: beide knoppen ("Volgende foto" en "Stoppen") geven het aantal
    /// terug, plus of de reeks stopt. Null bij terug/annuleren.
    /// </summary>
    private async Task<(int Quantity, bool Stop)?> AskQuickQuantityAsync(string title)
    {
        var initial = "1";
        var message = QuantityQuestion;
        while (await _dialogs.PromptQuantityAsync(title, message, initial, NextPhotoAccept, StopAction) is { } answer)
        {
            if (Formatting.TryParseQuantity(answer.Text, out var quantity))
            {
                return (quantity, answer.Stop);
            }

            message = QuantityInvalid;
        }

        return null;
    }

    /// <summary>
    /// Het aantal van een foto in de scanwachtrij aanpassen, ook terwijl hij nog herkend wordt. Staat de kaart open op
    /// het tabblad Resultaat, dan begint de vraag bij het aantal daar en krijgt dat scherm het nieuwe aantal.
    /// </summary>
    private async Task ChangeQuantityAsync(ScanJob job)
    {
        var isOpen = _editor.CurrentScanId is { } open && open == job.Result?.ScanId;
        var current = isOpen && Formatting.TryParseQuantity(_editor.QuantityText, out var edited) ? edited : job.Quantity;

        Queue.BeginQuantityChange(job);
        var quantity = await AskQuantityAsync($"{job.Title}: aantal", current.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (!await Queue.EndQuantityChangeAsync(job, quantity))
        {
            if (quantity is not null)
            {
                await _dialogs.AlertAsync("Aantal niet gewijzigd",
                    "Deze kaart staat niet meer in de scanlijst (opgeslagen, automatisch in de wachtrij gezet of weggehaald). Pas het aantal zo nodig aan op het tabblad Wachtrij.");
            }

            return;
        }

        if (quantity is { } q && isOpen)
        {
            _editor.QuantityText = q.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    /// <summary>
    /// Foto's die Android bewaarde toen het de app sloot terwijl de camera openstond, alsnog in de scanwachtrij.
    /// </summary>
    private async Task AddRecoveredPhotosAsync()
    {
        var recovered = await _photos.RecoverAsync();
        foreach (var photo in recovered)
        {
            Queue.Add(photo, 1, SelectedGame?.Value);
        }

        if (recovered.Count > 0)
        {
            await _dialogs.ToastAsync(recovered.Count == 1
                ? "1 eerder gemaakte foto teruggehaald"
                : $"{recovered.Count} eerder gemaakte foto's teruggehaald");
        }
    }

    /// <summary>
    /// Achterkanten fotograferen van de waardevolle kaarten waarvan Claude de conditie niet zeker weet, één voor één,
    /// tot je annuleert. Elke kaart wordt daarna opnieuw herkend, nu met de achterkant erbij.
    /// </summary>
    [RelayCommand]
    private async Task TakeBackPhotosAsync()
    {
        if (Queue.NextNeedsBack is null || await ChooseSourceAsync("Achterkanten fotograferen") is not { } source)
        {
            return;
        }

        while (Queue.NextNeedsBack is { } job)
        {
            // Eerst de kaart laten zien (eigen foto + catalogus), anders weet je niet welke kaart je moet pakken.
            switch (await _dialogs.ChooseForCardAsync(job.Prompt(BackPromptMessage), [TakeBackAction, SkipBackAction], StopAction))
            {
                case TakeBackAction:
                    if (await FetchPhotoAsync(source) is not { } back)
                    {
                        return;
                    }

                    Queue.AddBack(job, back);
                    break;
                case SkipBackAction:
                    Queue.SkipBack(job);
                    break;
                default:
                    return;
            }
        }
    }

    /// <summary>
    /// Tik op een foto in de scanwachtrij: een herkende kaart openen op het tabblad Resultaat, een mislukte opnieuw
    /// proberen, bij een waardevolle kaart de achterkant fotograferen, en een foto die nog wacht weghalen.
    /// </summary>
    [RelayCommand]
    private async Task OpenJobAsync(ScanJob? job)
    {
        switch (job?.Status)
        {
            case ScanJobStatus.Done:
                await ReviewAsync(job);
                break;
            case ScanJobStatus.Failed:
                Queue.Retry(job);
                break;
            case ScanJobStatus.NeedsBack:
                switch (await _dialogs.ChooseForCardAsync(job.Prompt(BackPromptMessage), [TakeBackAction, SkipBackAction, RemoveJobAction]))
                {
                    case TakeBackAction:
                        if (await GetPhotoAsync("Achterkant") is { } back)
                        {
                            Queue.AddBack(job, back);
                        }

                        break;
                    case SkipBackAction:
                        Queue.SkipBack(job);
                        await ReviewAsync(job);
                        break;
                    case RemoveJobAction:
                        Queue.Remove(job);
                        break;
                }

                break;
            case ScanJobStatus.Waiting or ScanJobStatus.Recognizing:
                var choice = await ChooseHoldingAsync(job, $"Foto {job.Number}: {job.StatusText}", [ChangeQuantityAction, RemoveJobAction]);
                switch (choice)
                {
                    case ChangeQuantityAction:
                        await ChangeQuantityAsync(job); // sluit het vasthouden zelf af, met het nieuwe aantal
                        break;
                    case RemoveJobAction:
                        Queue.Remove(job);
                        await Queue.EndQuantityChangeAsync(job, null); // weggehaald: gaat niet meer naar de server
                        break;
                    default:
                        await Queue.EndQuantityChangeAsync(job, null); // alsnog automatisch in de wachtrij
                        break;
                }

                break;
        }
    }

    /// <summary>Het eerstvolgende herkende resultaat bekijken.</summary>
    [RelayCommand]
    private async Task ReviewNextAsync()
    {
        if (Queue.NextDone is { } job)
        {
            await ReviewAsync(job);
        }
    }

    [RelayCommand]
    private void RetryFailed() => Queue.RetryFailed();

    [RelayCommand]
    private async Task RemoveJobAsync(ScanJob? job)
    {
        if (job is null)
        {
            return;
        }

        // Een herkende kaart: weghalen, het aantal aanpassen of opnieuw laten herkennen (bv. als de set niet klopt).
        if (job.Status is ScanJobStatus.Done or ScanJobStatus.NeedsBack)
        {
            var choice = await ChooseHoldingAsync(job, $"{job.Title}", [RecognizeAgainAction, ChangeQuantityAction, RemoveJobAction]);
            switch (choice)
            {
                case RecognizeAgainAction:
                    CloseIfOpen(job);
                    Queue.RecognizeAgain(job); // wist een vastgehouden automatische wachtrij-plaatsing
                    await Queue.EndQuantityChangeAsync(job, null);
                    return;
                case ChangeQuantityAction:
                    await ChangeQuantityAsync(job);
                    return;
                case RemoveJobAction:
                    break;
                default:
                    await Queue.EndQuantityChangeAsync(job, null);
                    return;
            }
        }

        Queue.Remove(job);
        await Queue.EndQuantityChangeAsync(job, null); // na het weghalen: een vastgehouden kaart gaat niet meer naar de server
        CloseIfOpen(job);
    }

    /// <summary>
    /// Een keuzemenu voor een foto in de scanlijst. Zolang het openstaat zet de herkenning de kaart niet automatisch in
    /// de wachtrij op de server (je kiest misschien "Aantal wijzigen"). De aanroeper sluit dat af met
    /// <see cref="ScanQueue.EndQuantityChangeAsync"/>, ook bij annuleren; <see cref="ChangeQuantityAsync"/> doet dat zelf.
    /// </summary>
    private async Task<string?> ChooseHoldingAsync(ScanJob job, string title, IReadOnlyList<string> options)
    {
        Queue.BeginQuantityChange(job);
        try
        {
            return await _dialogs.ChooseAsync(title, options);
        }
        catch
        {
            await Queue.EndQuantityChangeAsync(job, null);
            throw;
        }
    }

    private void CloseIfOpen(ScanJob job)
    {
        if (_editor.CurrentScanId is { } open && open == job.Result?.ScanId)
        {
            _editor.Clear();
        }
    }

    private async Task ReviewAsync(ScanJob job)
    {
        if (job.Result is not { } result)
        {
            return;
        }

        if (_editor.CurrentScanId != result.ScanId && (_editor.IsExistingItem || _editor.HasUnsavedScan)
            && !await _dialogs.ConfirmAsync("Resultaat open",
                "Op het tabblad Resultaat staat nog een kaart open. Niet-opgeslagen wijzigingen gaan verloren. Doorgaan?",
                "Doorgaan"))
        {
            return;
        }

        if (_editor.CurrentScanId != result.ScanId)
        {
            // Vervangt dit een losse scan van dit scherm, dan horen die foto's er ook niet meer te staan.
            var replacesSingleScan = _lastScanId is not null && _editor.CurrentScanId == _lastScanId;
            _editor.LoadScan(result, job.Photo.LocalPath, job.Quantity);
            if (replacesSingleScan)
            {
                _lastScanId = null;
                Reset();
            }
        }

        await _navigation.GoToAsync(AppTab.Result);
    }

    // ---- Foto's ----

    /// <summary>Vraagt camera of galerij en geeft de verkleinde foto (null bij annuleren of een fout).</summary>
    private async Task<PhotoFile?> GetPhotoAsync(string title) =>
        await ChooseSourceAsync(title) is { } source ? await FetchPhotoAsync(source) : null;

    /// <summary>
    /// Zonder camera meteen de galerij. Anders in Debug de keuze camera/galerij en in Release meteen de camera.
    /// Null bij annuleren.
    /// </summary>
    private async Task<string?> ChooseSourceAsync(string title) =>
        !_photos.IsCameraAvailable ? Gallery
        : _photos.IsGalleryChoiceAllowed ? await _dialogs.ChooseAsync(title, [Camera, Gallery])
        : Camera;

    private async Task<PhotoFile?> FetchPhotoAsync(string source)
    {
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

