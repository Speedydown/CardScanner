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

    /// <summary>Een korte melding onderaan het scherm.</summary>
    Task ToastAsync(string message);
}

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