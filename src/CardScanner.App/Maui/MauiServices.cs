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

    public async Task<string?> ChooseForCardAsync(CardPrompt card, IReadOnlyList<string> options, string cancel = "Annuleren")
    {
        var done = new TaskCompletionSource<string?>();
        var page = await MainThread.InvokeOnMainThreadAsync(async () =>
        {
            var modal = CardPromptPage(card, options, cancel, done);
            await Page.Navigation.PushModalAsync(modal);
            return modal;
        });
        var choice = await done.Task;
        await MainThread.InvokeOnMainThreadAsync(() => page.Navigation.PopModalAsync());
        return choice;
    }

    /// <summary>Modale pagina: eigen foto en catalogusafbeelding naast elkaar, naam, set/prijs, uitleg en de knoppen.</summary>
    private static ContentPage CardPromptPage(CardPrompt card, IReadOnlyList<string> options, string cancel, TaskCompletionSource<string?> done)
    {
        static View Picture(ImageSource? source, string caption) => new VerticalStackLayout
        {
            Spacing = 4,
            Children =
            {
                new Image { Source = source, HeightRequest = 300, Aspect = Aspect.AspectFit },
                new Label { Text = caption, FontSize = 12, HorizontalTextAlignment = TextAlignment.Center, Opacity = 0.7 },
            },
        };

        var pictures = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Star) }, ColumnSpacing = 8 };
        pictures.Add(Picture(card.PhotoPath is { Length: > 0 } path ? ImageSource.FromFile(path) : null, "Jouw foto"), 0);
        pictures.Add(Picture(card.ImageUrl is { Length: > 0 } url ? ImageSource.FromUri(new Uri(url)) : null, "Herkend als"), 1);

        var layout = new VerticalStackLayout
        {
            Padding = 16,
            Spacing = 10,
            Children =
            {
                pictures,
                new Label { Text = card.Title, FontSize = 22, FontAttributes = FontAttributes.Bold },
                new Label { Text = card.Details, IsVisible = card.Details.Length > 0 },
                new Label { Text = card.Message },
            },
        };

        foreach (var option in options.Append(cancel))
        {
            var button = new Button { Text = option };
            if (option == cancel)
            {
                button.BackgroundColor = Colors.Transparent;
                button.TextColor = Colors.Gray;
            }

            button.Clicked += (_, _) => done.TrySetResult(option == cancel ? null : option);
            layout.Add(button);
        }

        var page = new CardPromptModal(() => done.TrySetResult(null)) { Content = new ScrollView { Content = layout } };
        return page;
    }

    /// <summary>De terugknop telt als annuleren.</summary>
    private sealed class CardPromptModal(Action onBack) : ContentPage
    {
        protected override bool OnBackButtonPressed()
        {
            onBack();
            return true;
        }
    }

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
