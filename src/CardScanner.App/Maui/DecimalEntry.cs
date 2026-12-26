namespace CardScanner.App.Maui;

/// <summary>
/// Invoerveld voor een bedrag. Op Android accepteert het altijd zowel ',' als '.' als decimaalteken, ongeacht de locale
/// van de telefoon (de standaard <c>Keyboard="Numeric"</c> laat alleen het teken van de locale toe). Het inlezen gebeurt
/// in de ViewModel met <see cref="Services.Formatting.TryParsePrice"/>.
/// </summary>
public sealed class DecimalEntry : Entry
{
}