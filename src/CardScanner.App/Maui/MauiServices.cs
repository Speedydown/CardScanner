using CardScanner.App.Services;

namespace CardScanner.App.Maui;

/// <summary>Instellingen in MAUI Preferences.</summary>
public sealed class PreferencesAppSettings : IAppSettings
{
    private const string ServerUrlKey = "server_url";

    public string ServerUrl
    {
        get => Preferences.Default.Get(ServerUrlKey, ServerUrls.Default);
        set => Preferences.Default.Set(ServerUrlKey, value);
    }
}

/// <summary>Dialogen via de huidige pagina van de Shell.</summary>
public sealed class ShellDialogService : IDialogService
{
    private static Page Page => Shell.Current?.CurrentPage ?? Application.Current!.Windows[0].Page!;

    public Task AlertAsync(string title, string message) =>
        MainThread.InvokeOnMainThreadAsync(() => Page.DisplayAlertAsync(title, message, "OK"));

    public Task<bool> ConfirmAsync(string title, string message, string accept, string cancel = "Annuleren") =>
        MainThread.InvokeOnMainThreadAsync(() => Page.DisplayAlertAsync(title, message, accept, cancel));

    public async Task<string?> ChooseAsync(string title, IReadOnlyList<string> options, string cancel = "Annuleren")
    {
        var choice = await MainThread.InvokeOnMainThreadAsync(() => Page.DisplayActionSheetAsync(title, cancel, null, [.. options]));
        return choice is null || choice == cancel || !options.Contains(choice) ? null : choice;
    }

    public Task<string?> PromptNumberAsync(string title, string message, string initialValue, string accept = "OK", string cancel = "Annuleren") =>
        MainThread.InvokeOnMainThreadAsync(() =>
            Page.DisplayPromptAsync(title, message, accept, cancel, maxLength: 3, keyboard: Keyboard.Numeric, initialValue: initialValue));

    public Task ToastAsync(string message) => MainThread.InvokeOnMainThreadAsync(() =>
    {
#if ANDROID
        Android.Widget.Toast.MakeText(Platform.AppContext, message, Android.Widget.ToastLength.Long)?.Show();
#endif
    });
}

/// <summary>Wisselen van tab via Shell-routes.</summary>
public sealed class ShellNavigationService : INavigationService
{
    public static string Route(AppTab tab) => tab switch
    {
        AppTab.Scan => "scan",
        AppTab.Result => "resultaat",
        AppTab.Queue => "wachtrij",
        AppTab.Settings => "instellingen",
        _ => throw new ArgumentOutOfRangeException(nameof(tab)),
    };

    public Task GoToAsync(AppTab tab) =>
        MainThread.InvokeOnMainThreadAsync(() => Shell.Current.GoToAsync("//" + Route(tab)));
}
