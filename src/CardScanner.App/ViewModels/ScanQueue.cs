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
/// De lijst staat alleen in het geheugen.
/// </summary>
public sealed partial class ScanQueue : ObservableObject, IRecipient<ScannedCardQueuedMessage>
{
    private readonly ICardScannerApi _api;
    private readonly SemaphoreSlim _server = new(1, 1);
    private bool _processing;
    private int _lastNumber;

    public ScanQueue(ICardScannerApi api, IMessenger messenger)
    {
        _api = api;
        messenger.Register(this);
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
        var job = new ScanJob(++_lastNumber, front, quantity, gameHint, back);
        Jobs.Add(job);
        Changed();
        EnsureProcessing();
        return job;
    }

    public void Retry(ScanJob job)
    {
        if (job.Status != ScanJobStatus.Failed || !Jobs.Contains(job))
        {
            return;
        }

        job.Error = null;
        job.Status = ScanJobStatus.Waiting;
        Changed();
        EnsureProcessing();
    }

    public void RetryFailed()
    {
        foreach (var job in Jobs.Where(j => j.Status == ScanJobStatus.Failed).ToList())
        {
            job.Error = null;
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
            while (Jobs.FirstOrDefault(j => j.Status == ScanJobStatus.Waiting) is { } job)
            {
                job.Status = ScanJobStatus.Recognizing;
                Changed();
                try
                {
                    job.Result = await ScanNowAsync(job.Photo.Jpeg, job.Back?.Jpeg, job.GameHint);
                    job.Status = ScanJobStatus.Done;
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

    private void Changed()
    {
        var waiting = Jobs.Count(j => j.Status == ScanJobStatus.Waiting);
        var busy = Jobs.Count(j => j.Status == ScanJobStatus.Recognizing);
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
    }
}
