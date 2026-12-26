using Android.Text;
using Android.Text.Method;
using Microsoft.Maui.Handlers;

namespace CardScanner.App.Maui;

/// <summary>
/// Geeft een <see cref="DecimalEntry"/> een cijfertoetsenbord dat '0-9', ',' en '.' toelaat. MAUI's Numeric-toetsenbord
/// gebruikt een locale-afhankelijke DigitsKeyListener, waardoor op een Nederlandse telefoon de punt (of op een Engelse de
/// komma) niet te typen is. De mapping hangt achter de MAUI-mappings die InputType/KeyListener opnieuw zetten.
/// </summary>
public static class DecimalEntryMapping
{
    public const string AcceptedCharacters = "0123456789.,";

    public static void Register()
    {
        EntryHandler.Mapper.AppendToMapping(nameof(IEntry.Keyboard), Apply);
        EntryHandler.Mapper.AppendToMapping(nameof(IEntry.IsTextPredictionEnabled), Apply);
        EntryHandler.Mapper.AppendToMapping(nameof(IEntry.IsSpellCheckEnabled), Apply);
        EntryHandler.Mapper.AppendToMapping(nameof(IEntry.IsReadOnly), Apply);
    }

    private static void Apply(IEntryHandler handler, IEntry entry)
    {
        if (entry is not DecimalEntry || handler.PlatformView is not { } editText)
        {
            return;
        }

        // Eerst de KeyListener (die zou zelf een teksttoetsenbord kiezen), dan alleen het toetsenbordtype: SetRawInputType
        // laat de KeyListener staan, SetInputType zou hem vervangen door de locale-versie.
        editText.KeyListener = DigitsKeyListener.GetInstance(AcceptedCharacters);
        editText.SetRawInputType(InputTypes.ClassNumber | InputTypes.NumberFlagDecimal);
    }
}