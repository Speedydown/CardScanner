using System.Globalization;

namespace CardScanner.App.Maui;

/// <summary>True als de waarde niet null, (bij tekst) niet leeg en (bij een getal) niet 0 is; met parameter "invert" andersom.</summary>
public sealed class HasValueConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var hasValue = value switch
        {
            null => false,
            string s => !string.IsNullOrWhiteSpace(s),
            bool b => b,
            int i => i != 0,
            _ => true,
        };
        return parameter as string == "invert" ? !hasValue : hasValue;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Kleur voor de verbindingsstatus: groen (true), rood (false), grijs (null).</summary>
public sealed class ConnectionColorConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        true => Color.FromArgb("#2E7D32"),
        false => Color.FromArgb("#C62828"),
        _ => Color.FromArgb("#757575"),
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
