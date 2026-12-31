using CardScanner.App.Services;
using CardScanner.App.ViewModels;
using CardScanner.Tests.Api;
using CommunityToolkit.Mvvm.Messaging;

namespace CardScanner.Tests.App;

public sealed class TestSettings(string url = "http://localhost") : IAppSettings
{
    public string ServerUrl { get; set; } = url;
}

/// <summary>Legt meldingen vast en geeft vooraf ingestelde antwoorden op vragen.</summary>
public sealed class FakeDialogs : IDialogService
{
    public List<(string Title, string Message)> Alerts { get; } = [];
    public List<string> Toasts { get; } = [];
    public List<string> Confirms { get; } = [];
    public List<(string Title, IReadOnlyList<string> Options)> Choices { get; } = [];

    public bool ConfirmAnswer { get; set; } = true;
    public Queue<string?> ChooseAnswers { get; } = new();
    public Queue<string?> PromptAnswers { get; } = new();
    public List<(string Title, string Message, string Initial)> Prompts { get; } = [];

    public Task AlertAsync(string title, string message)
    {
        Alerts.Add((title, message));
        return Task.CompletedTask;
    }

    public Task<bool> ConfirmAsync(string title, string message, string accept, string cancel = "Annuleren")
    {
        Confirms.Add(message);
        return Task.FromResult(ConfirmAnswer);
    }

    /// <summary>Draait terwijl het keuzemenu openstaat (eenmalig), bv. om de herkenning intussen klaar te laten worden.</summary>
    public Func<Task>? WhileChoosing { get; set; }

    public async Task<string?> ChooseAsync(string title, IReadOnlyList<string> options, string cancel = "Annuleren")
    {
        Choices.Add((title, options));
        if (WhileChoosing is { } whileChoosing)
        {
            WhileChoosing = null;
            await whileChoosing();
        }

        return ChooseAnswers.Count > 0 ? ChooseAnswers.Dequeue() : null;
    }

    public List<CardPrompt> CardPrompts { get; } = [];

    public Task<string?> ChooseForCardAsync(CardPrompt card, IReadOnlyList<string> options, string cancel = "Annuleren")
    {
        CardPrompts.Add(card);
        return ChooseAsync(card.Title, options, cancel);
    }

    public Task<string?> PromptNumberAsync(string title, string message, string initialValue, string accept = "OK", string cancel = "Annuleren")
    {
        Prompts.Add((title, message, initialValue));
        return Task.FromResult(PromptAnswers.Count > 0 ? PromptAnswers.Dequeue() : null);
    }

    /// <summary>
    /// Antwoorden op de aantal-vraag met twee knoppen (tekst + Stoppen). Leeg: val terug op <see cref="PromptAnswers"/>,
    /// waarbij een tekst "Volgende foto" betekent en null terug/annuleren.
    /// </summary>
    public Queue<QuantityAnswer?> QuantityAnswers { get; } = new();

    public Task<QuantityAnswer?> PromptQuantityAsync(string title, string message, string initialValue, string accept, string stop)
    {
        Prompts.Add((title, message, initialValue));
        if (QuantityAnswers.Count > 0)
        {
            return Task.FromResult(QuantityAnswers.Dequeue());
        }

        var text = PromptAnswers.Count > 0 ? PromptAnswers.Dequeue() : null;
        return Task.FromResult(text is null ? null : new QuantityAnswer(text, Stop: false));
    }

    public Task ToastAsync(string message)
    {
        Toasts.Add(message);
        return Task.CompletedTask;
    }
}

public sealed class FakeNavigation : INavigationService
{
    public List<AppTab> Visited { get; } = [];

    public Task GoToAsync(AppTab tab)
    {
        Visited.Add(tab);
        return Task.CompletedTask;
    }
}

public sealed class FakePhotos : IPhotoService
{
    public static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0xFF, 0xD9];

    public bool IsCameraAvailable { get; set; } = true;
    public bool IsGalleryChoiceAllowed { get; set; } = true;
    public List<string> Calls { get; } = [];
    public Exception? Throw { get; set; }

    /// <summary>Hoeveel foto's er nog komen; daarna "annuleert" de gebruiker (null). Null: altijd een foto.</summary>
    public int? PhotosLeft { get; set; }

    public Task<PhotoFile?> CaptureAsync() => Result("camera");

    public Task<PhotoFile?> PickAsync() => Result("galerij");

    private Task<PhotoFile?> Result(string source)
    {
        Calls.Add(source);
        if (PhotosLeft is { } left)
        {
            if (left <= 0)
            {
                return Task.FromResult<PhotoFile?>(null);
            }

            PhotosLeft = left - 1;
        }

        return Throw is { } ex ? Task.FromException<PhotoFile?>(ex) : Task.FromResult<PhotoFile?>(new PhotoFile($"/cache/{source}.jpg", Jpeg));
    }
}

/// <summary>Legt vast welk aantal de scanwachtrij aan de foreground service doorgeeft.</summary>
public sealed class FakeBackgroundWork : IBackgroundWork
{
    public List<int> Updates { get; } = [];

    public void Update(int pending) => Updates.Add(pending);
}

/// <summary>De bewaarde scanwachtrij in het geheugen; foto's krijgen een pad onder /appdata/scanqueue.</summary>
public sealed class FakeScanQueueStore : IScanQueueStore
{
    private int _lastPhoto;

    public List<StoredScanJob> Jobs { get; private set; } = [];
    public Dictionary<string, byte[]> Photos { get; } = [];
    public int Saves { get; private set; }

    public IReadOnlyList<StoredScanJob> Load() => [.. Jobs];

    public void Save(IReadOnlyList<StoredScanJob> jobs)
    {
        Jobs = [.. jobs];
        Saves++;
    }

    public string SavePhoto(byte[] jpeg)
    {
        var path = $"/appdata/scanqueue/{++_lastPhoto}.jpg";
        Photos[path] = jpeg;
        return path;
    }

    public byte[]? ReadPhoto(string path) => Photos.GetValueOrDefault(path);

    public void DeletePhoto(string path) => Photos.Remove(path);
}

/// <summary>De app-viewmodels met de echte API-client tegen de echte server (in-process, SQLite, nep-recognizer).</summary>
public sealed class AppHarness : IDisposable
{
    public CardScannerApiFactory Factory { get; } = new();
    public TestSettings Settings { get; } = new();
    public FakeDialogs Dialogs { get; } = new();
    public FakeNavigation Navigation { get; } = new();
    public FakePhotos Photos { get; } = new();
    public IMessenger Messenger { get; } = new StrongReferenceMessenger();
    public CardScannerApiClient Api { get; }
    public CardEditViewModel Editor { get; }
    public FakeScanQueueStore ScanStore { get; } = new();
    public ScanQueue ScanQueue { get; }

    public AppHarness()
    {
        Api = new CardScannerApiClient(Factory.CreateClient(), Settings);
        Editor = new CardEditViewModel(Api, Dialogs, Navigation, Messenger);
        ScanQueue = new ScanQueue(Api, Messenger, ScanStore);
    }

    public ScanViewModel CreateScan() => new(Api, Photos, Dialogs, Navigation, Editor, ScanQueue, Messenger);

    public QueueViewModel CreateQueue() => new(Api, Dialogs, Navigation, Editor);

    public void Dispose() => Factory.Dispose();
}

/// <summary>
/// Eén thread met een eigen SynchronizationContext, zoals de UI-thread van de app: awaits keren terug op die thread,
/// zodat de achtergrondverwerking van de scanwachtrij en de test niet tegelijk aan dezelfde collectie zitten.
/// </summary>
public static class UiThread
{
    public static void Run(Func<Task> test)
    {
        var context = new SingleThreadContext();
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            var task = test();
            task.ContinueWith(_ => context.Complete(), TaskScheduler.Default);
            context.RunUntilComplete();
            task.GetAwaiter().GetResult();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    private sealed class SingleThreadContext : SynchronizationContext
    {
        private readonly System.Collections.Concurrent.BlockingCollection<(SendOrPostCallback, object?)> _queue = new();

        public override void Post(SendOrPostCallback d, object? state)
        {
            if (!_queue.IsAddingCompleted)
            {
                try
                {
                    _queue.Add((d, state));
                    return;
                }
                catch (InvalidOperationException)
                {
                    // net klaar: val terug op de threadpool
                }
            }

            ThreadPool.QueueUserWorkItem(_ => d(state));
        }

        public override void Send(SendOrPostCallback d, object? state) => throw new NotSupportedException();

        public void Complete() => _queue.CompleteAdding();

        public void RunUntilComplete()
        {
            foreach (var (callback, state) in _queue.GetConsumingEnumerable())
            {
                callback(state);
            }
        }
    }
}