namespace CardScanner.App.Services;

/// <summary>Meldingen, bevestigingen en keuzelijsten (in de app via Shell, in tests nagebootst).</summary>
public interface IDialogService
{
    Task AlertAsync(string title, string message);

    Task<bool> ConfirmAsync(string title, string message, string accept, string cancel = "Annuleren");

    /// <summary>Geeft de gekozen knop, of null bij annuleren.</summary>
    Task<string?> ChooseAsync(string title, IReadOnlyList<string> options, string cancel = "Annuleren");

    /// <summary>Vraagt om een getal (numeriek toetsenbord); null bij annuleren.</summary>
    Task<string?> PromptNumberAsync(string title, string message, string initialValue, string accept = "OK", string cancel = "Annuleren");

    /// <summary>
    /// Vraagt een aantal (numeriek toetsenbord) met twee knoppen die allebei het ingevulde getal teruggeven, bv.
    /// "Volgende foto" en "Stoppen", plus of de stopknop gekozen is. Null bij terug/annuleren.
    /// </summary>
    Task<QuantityAnswer?> PromptQuantityAsync(string title, string message, string initialValue, string accept, string stop);

    /// <summary>Een korte melding onderaan het scherm.</summary>
    Task ToastAsync(string message);

    /// <summary>
    /// Een keuze met de kaart erbij: je eigen foto en de afbeelding uit de catalogus naast elkaar, zodat je ziet om welke
    /// kaart het gaat. Zonder platform valt dit terug op <see cref="ChooseAsync"/>.
    /// </summary>
    Task<string?> ChooseForCardAsync(CardPrompt card, IReadOnlyList<string> options, string cancel = "Annuleren") =>
        ChooseAsync($"{card.Title}: {card.Message}", options, cancel);
}

/// <summary>Het ingevulde aantal (nog niet gecontroleerd) en of de stopknop gekozen is.</summary>
public sealed record QuantityAnswer(string Text, bool Stop);

/// <summary>Een kaart om te tonen bij een keuze:titel (naam), regels eronder, eigen foto en catalogusafbeelding.</summary>
public sealed record CardPrompt(string Title, string Details, string Message, string? PhotoPath, string? ImageUrl);

/// <summary>De tabs van de app.</summary>
public enum AppTab
{
    Scan,
    Result,
    Queue,
    Settings,
}

public interface INavigationService
{
    Task GoToAsync(AppTab tab);
}

/// <summary>Een foto die klaar is voor upload: verkleind JPEG plus een lokaal bestand voor de thumbnail.</summary>
public sealed record PhotoFile(string LocalPath, byte[] Jpeg);

/// <summary>Foto maken of kiezen, en verkleinen tot ±1600 px JPEG met gecorrigeerde EXIF-oriëntatie.</summary>
public interface IPhotoService
{
    bool IsCameraAvailable { get; }

    /// <summary>
    /// Mag je kiezen tussen camera en galerij? Alleen in een Debug-build (om op de emulator te testen). In Release gaat
    /// het meteen naar de camera, en alleen zonder camera naar de galerij.
    /// </summary>
    bool IsGalleryChoiceAllowed { get; }

    /// <summary>Null als de gebruiker annuleert.</summary>
    Task<PhotoFile?> CaptureAsync();

    /// <summary>Null als de gebruiker annuleert.</summary>
    Task<PhotoFile?> PickAsync();

    /// <summary>
    /// Foto's die Android bewaard heeft toen het de app sloot terwijl de camera openstond (MediaPicker-herstel). Elke
    /// foto komt maar één keer terug. Zonder platform: een lege lijst.
    /// </summary>
    Task<IReadOnlyList<PhotoFile>> RecoverAsync() => Task.FromResult<IReadOnlyList<PhotoFile>>([]);
}

/// <summary>Geen toestemming voor camera of foto's (de platformcode vertaalt de MAUI-fout hiernaar).</summary>
public sealed class PhotoPermissionException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Houdt het werk van de scanwachtrij in leven als de app op de achtergrond staat (bijvoorbeeld terwijl de camera open
/// is). Op Android een foreground service met een melding; in tests en zonder platform doet het niets.
/// </summary>
public interface IBackgroundWork
{
    /// <summary>Het aantal foto's dat nog wacht of herkend wordt; bij 0 stopt het achtergrondwerk.</summary>
    void Update(int pending);
}