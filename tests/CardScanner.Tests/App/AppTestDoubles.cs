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

    public Task<string?> ChooseAsync(string title, IReadOnlyList<string> options, string cancel = "Annuleren")
    {
        Choices.Add((title, options));
        return Task.FromResult(ChooseAnswers.Count > 0 ? ChooseAnswers.Dequeue() : null);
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
    public List<string> Calls { get; } = [];
    public Exception? Throw { get; set; }

    public Task<PhotoFile?> CaptureAsync() => Result("camera");

    public Task<PhotoFile?> PickAsync() => Result("galerij");

    private Task<PhotoFile?> Result(string source)
    {
        Calls.Add(source);
        return Throw is { } ex ? Task.FromException<PhotoFile?>(ex) : Task.FromResult<PhotoFile?>(new PhotoFile($"/cache/{source}.jpg", Jpeg));
    }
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

    public AppHarness()
    {
        Api = new CardScannerApiClient(Factory.CreateClient(), Settings);
        Editor = new CardEditViewModel(Api, Dialogs, Navigation, Messenger);
    }

    public ScanViewModel CreateScan() => new(Api, Photos, Dialogs, Navigation, Editor, Messenger);

    public QueueViewModel CreateQueue() => new(Api, Dialogs, Navigation, Editor);

    public void Dispose() => Factory.Dispose();
}
