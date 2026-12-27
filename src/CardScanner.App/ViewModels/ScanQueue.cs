using System.Collections.ObjectModel;
using CardScanner.App.Services;
using CardScanner.Core;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Messaging;

namespace CardScanner.App.ViewModels;

public enum ScanJobStatus
{
    /// <summary>Wacht op zijn beurt.</summary>
    Waiting,

    /// <summary>Claude is ermee bezig.</summary>
    Recognizing,

    /// <summary>Herkend; klaar om te bekijken en in de wachtrij te zetten.</summary>
    Done,

    /// <summary>Herkennen mislukt; opnieuw te proberen.</summary>
    Failed,
}

/// <summary>Eén foto in de scanwachtrij op het toestel, met het aantal dat de gebruiker erbij opgaf.</summary>
/// <remarks>De achterkant is optioneel (vanuit "In scanlijst" op het Scan-scherm) en helpt Claude bij de conditie.</remarks>
public sealed partial class ScanJob(int number, PhotoFile photo, int quantity, Game? gameHint, PhotoFile? back = null) : ObservableObject
{
    public int Number { get; } = number;
    public PhotoFile Photo { get; } = photo;
    public PhotoFile? Back { get; } = back;
    public int Quantity { get; } = quantity;
    public Game? GameHint { get; } = gameHint;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(IsRecognizing), nameof(IsDone))]
    public partial ScanJobStatus Status { get; internal set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(Subtitle))]
    public partial ScanResult? Result { get; internal set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    public partial string? Error { get; internal set; }

    /// <summary>
    /// Hoe vaak de herkenning is uitgesteld omdat de verbinding wegviel terwijl de app op de achtergrond stond (camera
    /// open, scherm uit). Zulke foto's wachten tot de app weer actief is.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    public partial int ConnectionRetries { get; internal set; }

    public bool IsRecognizing => Status == ScanJobStatus.Recognizing;
    public bool IsDone => Status == ScanJobStatus.Done;
    public string? Thumbnail => Photo.LocalPath;
    public string QuantityText => $"{Quantity}×";

    private CardCandidate? Card => Result?.SelectedCandidate ?? Result?.Candidates.FirstOrDefault();

    public string Title => Card?.Name ?? Result?.Recognition?.Name ?? $"Foto {Number}";

    public string Subtitle
    {
        get
        {
            if (Card is not { } card)
            {
                return Result is null ? "" : "Geen Cardmarket-product gevonden";
            }

            var parts = new List<string> { Formatting.SetLine(card.SetName, card.SetCode, card.CollectorNumber) };
            if (Result?.SuggestedPrice is { } price)
            {
                parts.Add(Formatting.Money(price));
            }

            return string.Join(" · ", parts.Where(p => p.Length > 0));
        }
    }

    public string StatusText => Status switch
    {
        ScanJobStatus.Waiting when ConnectionRetries > 0 => "Verbinding viel weg op de achtergrond: wordt opnieuw geprobeerd als de app weer open is",
        ScanJobStatus.Waiting => "Wacht op herkenning",
        ScanJobStatus.Recognizing => "Claude herkent de kaart…",
        ScanJobStatus.Done => "Klaar: tik om te bekijken",
        ScanJobStatus.Failed => $"Mislukt: {Error} Tik om opnieuw te proberen.",
        _ => Status.ToString(),
    };
}

/// <summary>
/// De scanwachtrij op het toestel: foto's met een aantal gaan erin en worden één voor één op de achtergrond door de
/// server (Claude) herkend, zodat je meteen de volgende foto kunt maken. De resultaten bekijk je later en zet je dan
/// in de wachtrij op de server; een opgeslagen scan verdwijnt hier vanzelf (via <see cref="ScannedCardQueuedMessage"/>).
/// De lijst en de foto's worden op het toestel bewaard (<see cref="IScanQueueStore"/>), zodat ze een herstart van de
/// app overleven; <see cref="Restore"/> laadt ze bij het starten.
/// <para>
/// Terwijl de camera openstaat staat de app op de achtergrond. Dan houdt <see cref="IBackgroundWork"/> (op Android een
/// foreground service) het werk in leven, en een netwerkfout in die periode telt niet als mislukt: de foto gaat
/// terug naar Wachten en wordt opnieuw geprobeerd zodra de app weer actief is (<see cref="ReturnToForeground"/>), hooguit
/// <see cref="MaxConnectionRetries"/> keer.
/// </para>
/// </summary>
public sealed partial class ScanQueue : ObservableObject, IRecipient<ScannedCardQueuedMessage>
{
    /// <summary>Zo vaak wordt een foto na een verbindingsfout op de achtergrond automatisch opnieuw geprobeerd.</summary>
    public const int MaxConnectionRetries = 3;

    private readonly ICardScannerApi _api;
    private readonly IScanQueueStore _store;
    private readonly IBackgroundWork? _backgroundWork;
    private readonly SemaphoreSlim _server = new(1, 1);
    private bool _processing;
    private bool _restored;
    private int _lastNumber;
    private int _lastPending;

    // True als de app tijdens de lopende herkenning (even) op de achtergrond stond.
    private bool _backgroundDuringCurrent;

    public ScanQueue(ICardScannerApi api, IMessenger messenger, IScanQueueStore store, IBackgroundWork? backgroundWork = null)
    {
        _api = api;
        _store = store;
        _backgroundWork = backgroundWork;
        messenger.Register(this);
    }

    /// <summary>True terwijl de app niet zichtbaar is (camera open, andere app, scherm uit).</summary>
    public bool IsInBackground { get; private set; }

    /// <summary>De app gaat naar de achtergrond (Android: onStop, bv. omdat de camera opengaat).</summary>
    public void EnterBackground()
    {
        IsInBackground = true;
        if (Jobs.Any(j => j.Status == ScanJobStatus.Recognizing))
        {
            _backgroundDuringCurrent = true;
        }

        Changed(); // uitgestelde foto's houden de foreground service niet in leven
    }

    /// <summary>De app is weer actief: foto's die door een verbindingsfout op de achtergrond wachten gaan nu opnieuw.</summary>
    public void ReturnToForeground()
    {
        if (!IsInBackground)
        {
            return;
        }

        IsInBackground = false;
        Changed();
        EnsureProcessing();
    }

    public ObservableCollection<ScanJob> Jobs { get; } = [];

    /// <summary>De lopende verwerking (voor tests en om op te wachten); klaar als er niets meer wacht.</summary>
    public Task Idle { get; private set; } = Task.CompletedTask;

    [ObservableProperty]
    public partial string SummaryText { get; private set; } = "";

    [ObservableProperty]
    public partial int DoneCount { get; private set; }

    [ObservableProperty]
    public partial int FailedCount { get; private set; }

    [ObservableProperty]
    public partial bool HasJobs { get; private set; }

    /// <summary>Het eerste herkende resultaat dat nog bekeken moet worden.</summary>
    public ScanJob? NextDone => Jobs.FirstOrDefault(j => j.Status == ScanJobStatus.Done);

    /// <summary>Het nummer dat de volgende foto krijgt.</summary>
    public int NextNumber => _lastNumber + 1;

    public ScanJob Add(PhotoFile photo, int quantity, Game? gameHint) => Add(photo, null, quantity, gameHint);

    /// <summary>Voorkant met optionele achterkant in de scanwachtrij; de herkenning start op de achtergrond.</summary>
    public ScanJob Add(PhotoFile front, PhotoFile? back, int quantity, Game? gameHint)
    {
        Restore(); // eerst de bewaarde lijst, anders overschrijft het bewaren hem
        // De foto's naar de vaste opslag van de app: de cache mag Android zelf opruimen.
        var job = new ScanJob(++_lastNumber, Persist(front), quantity, gameHint, back is null ? null : Persist(back));
        Jobs.Add(job);
        Changed();
        EnsureProcessing();
        return job;
    }

    /// <summary>
    /// Laadt de bewaarde scanwachtrij (één keer, bij het starten van de app). Een foto waar Claude mee bezig was toen de
    /// app stopte, wacht weer op zijn beurt en de verwerking gaat verder.
    /// </summary>
    public void Restore()
    {
        if (_restored)
        {
            return;
        }

        _restored = true;
        foreach (var stored in _store.Load())
        {
            if (_store.ReadPhoto(stored.PhotoPath) is not { } front)
            {
                DeletePhotos(stored.PhotoPath, stored.BackPath); // foto kwijt: niets meer te herkennen
                continue;
            }

            var back = stored.BackPath is { } backPath && _store.ReadPhoto(backPath) is { } backJpeg
                ? new PhotoFile(backPath, backJpeg)
                : null;
            var status = Enum.TryParse<ScanJobStatus>(stored.Status, out var s) ? s : ScanJobStatus.Waiting;
            if (status == ScanJobStatus.Recognizing || (status == ScanJobStatus.Done && stored.Result is null))
            {
                status = ScanJobStatus.Waiting;
            }

            Jobs.Add(new ScanJob(stored.Number, new PhotoFile(stored.PhotoPath, front), stored.Quantity, stored.GameHint, back)
            {
                Status = status,
                Result = status == ScanJobStatus.Done ? stored.Result : null,
                Error = status == ScanJobStatus.Failed ? stored.Error : null,
            });
            _lastNumber = Math.Max(_lastNumber, stored.Number);
        }

        Changed();
        EnsureProcessing();
    }

    public void Retry(ScanJob job)
    {
        if (job.Status != ScanJobStatus.Failed || !Jobs.Contains(job))
        {
            return;
        }

        job.Error = null;
        job.ConnectionRetries = 0;
        job.Status = ScanJobStatus.Waiting;
        Changed();
        EnsureProcessing();
    }

    public void RetryFailed()
    {
        foreach (var job in Jobs.Where(j => j.Status == ScanJobStatus.Failed).ToList())
        {
            job.Error = null;
            job.ConnectionRetries = 0;
            job.Status = ScanJobStatus.Waiting;
        }

        Changed();
        EnsureProcessing();
    }

    /// <summary>Haalt een foto weg; is Claude er nog mee bezig, dan wordt het resultaat genegeerd.</summary>
    public void Remove(ScanJob job)
    {
        if (Jobs.Remove(job))
        {
            DeletePhotos(job);
            Changed();
        }
    }

    public void Receive(ScannedCardQueuedMessage message)
    {
        if (message.ScanId is not { } scanId || scanId == Guid.Empty)
        {
            return;
        }

        foreach (var job in Jobs.Where(j => j.Result?.ScanId == scanId).ToList())
        {
            Jobs.Remove(job);
            DeletePhotos(job);
        }

        Changed();
    }

    /// <summary>
    /// Eén herkenning op de server, maar nooit twee tegelijk (de server draait <c>claude</c> op een trage Atom): ook een losse
    /// scan van het Scan-scherm gaat hierdoor en wacht hooguit op de foto die nu herkend wordt.
    /// </summary>
    public async Task<ScanResult> ScanNowAsync(byte[] front, byte[]? back, Game? gameHint)
    {
        await _server.WaitAsync();
        try
        {
            return await _api.ScanAsync(front, back, gameHint);
        }
        finally
        {
            _server.Release();
        }
    }

    private void EnsureProcessing()
    {
        if (!_processing)
        {
            Idle = ProcessAsync();
        }
    }

    // Draait op de UI-thread (gestart vanuit een command); de awaits keren daar terug, dus de collectie blijft veilig.
    private async Task ProcessAsync()
    {
        _processing = true;
        try
        {
            while (NextToRecognize() is { } job)
            {
                job.Status = ScanJobStatus.Recognizing;
                _backgroundDuringCurrent = IsInBackground;
                Changed();
                try
                {
                    job.Result = await ScanNowAsync(job.Photo.Jpeg, job.Back?.Jpeg, job.GameHint);
                    job.Status = ScanJobStatus.Done;
                }
                catch (ApiException ex) when (ex.IsNetworkFailure
                                              && (_backgroundDuringCurrent || IsInBackground)
                                              && job.ConnectionRetries < MaxConnectionRetries)
                {
                    // Waarschijnlijk netwerk weg omdat de app op de achtergrond stond: niet mislukt, later opnieuw.
                    job.ConnectionRetries++;
                    job.Status = ScanJobStatus.Waiting;
                }
                catch (Exception ex) // de achtergrondlus mag nooit stoppen door één foto
                {
                    job.Error = ex is ApiException ? ex.Message : "Onverwachte fout: " + ex.Message;
                    job.Status = ScanJobStatus.Failed;
                }

                Changed();
            }
        }
        finally
        {
            _processing = false;
        }
    }

    /// <summary>
    /// De volgende foto die wacht. Op de achtergrond worden alleen nieuwe foto's geprobeerd; een foto die al door een
    /// verbindingsfout is uitgesteld wacht tot de app weer actief is.
    /// </summary>
    private ScanJob? NextToRecognize() => Jobs.FirstOrDefault(IsRunnable);

    private bool IsRunnable(ScanJob job) =>
        job.Status == ScanJobStatus.Waiting && (!IsInBackground || job.ConnectionRetries == 0);

    private void Changed()
    {
        var waiting = Jobs.Count(j => j.Status == ScanJobStatus.Waiting);
        var busy = Jobs.Count(j => j.Status == ScanJobStatus.Recognizing);

        // Werk dat nu kan lopen; een uitgestelde foto op de achtergrond wacht op de gebruiker en telt niet mee.
        var pending = busy + Jobs.Count(IsRunnable);
        if (pending != _lastPending)
        {
            _lastPending = pending;
            _backgroundWork?.Update(pending);
        }

        DoneCount = Jobs.Count(j => j.Status == ScanJobStatus.Done);
        FailedCount = Jobs.Count(j => j.Status == ScanJobStatus.Failed);
        HasJobs = Jobs.Count > 0;
        var parts = new List<string>();
        if (waiting > 0) parts.Add($"{waiting} wachten");
        if (busy > 0) parts.Add($"{busy} bezig");
        if (DoneCount > 0) parts.Add($"{DoneCount} klaar om te bekijken");
        if (FailedCount > 0) parts.Add($"{FailedCount} mislukt");
        SummaryText = string.Join(" · ", parts);
        OnPropertyChanged(nameof(NextDone));
        Save();
    }

    private PhotoFile Persist(PhotoFile photo)
    {
        try
        {
            return new PhotoFile(_store.SavePhoto(photo.Jpeg), photo.Jpeg);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Opslag vol: scannen gaat door met de cache-foto (die overleeft een herstart misschien niet).
            System.Diagnostics.Debug.WriteLine($"Foto niet bewaard: {ex.Message}");
            return photo;
        }
    }

    private void Save()
    {
        if (!_restored)
        {
            return; // nog niet geladen: een lege lijst zou de bewaarde overschrijven
        }

        try
        {
            _store.Save([.. Jobs.Select(j => new StoredScanJob(
                j.Number, j.Quantity, j.GameHint, j.Photo.LocalPath, j.Back?.LocalPath, j.Status.ToString(), j.Result, j.Error))]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Bewaren is een vangnet: een volle opslag mag het scannen niet stoppen.
            System.Diagnostics.Debug.WriteLine($"Scanwachtrij niet bewaard: {ex.Message}");
        }
    }

    private void DeletePhotos(ScanJob job) => DeletePhotos(job.Photo.LocalPath, job.Back?.LocalPath);

    private void DeletePhotos(params string?[] paths)
    {
        foreach (var path in paths.OfType<string>())
        {
            try
            {
                _store.DeletePhoto(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Debug.WriteLine($"Foto niet verwijderd: {ex.Message}");
            }
        }
    }
}
