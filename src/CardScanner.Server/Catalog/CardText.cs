using System.Globalization;
using System.Text;

namespace CardScanner.Server.Catalog;

/// <summary>Normalisatie van kaartnamen, setnamen en collector numbers, zodat matching ongevoelig is voor hoofdletters, accenten en opmaak.</summary>
public static class CardText
{
    /// <summary>Kleine letters, zonder accenten, typografische quotes recht, witruimte samengevoegd.</summary>
    public static string NormalizeName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "";
        }

        var decomposed = value.Trim().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        var lastWasSpace = false;
        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            var c = ch switch
            {
                '\u2018' or '\u2019' or '`' or '\u00B4' => '\'',
                '\u201C' or '\u201D' => '"',
                '\u2013' or '\u2014' => '-',
                _ => char.ToLowerInvariant(ch),
            };
            if (char.IsWhiteSpace(c))
            {
                if (!lastWasSpace)
                {
                    sb.Append(' ');
                }

                lastWasSpace = true;
                continue;
            }

            lastWasSpace = false;
            sb.Append(c);
        }

        return sb.ToString().Trim();
    }

    /// <summary>
    /// Collector number zonder opmaak: "69/111" → "69", "#069" → "69", "0146" → "146", "146★" blijft "146★".
    /// Alleen voorloopnullen van een numeriek begin worden weggehaald.
    /// </summary>
    public static string NormalizeNumber(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "";
        }

        var s = value.Trim();
        var slash = s.IndexOf('/');
        if (slash > 0)
        {
            s = s[..slash];
        }

        s = s.Trim().TrimStart('#').Trim().ToLowerInvariant();
        var digits = 0;
        while (digits < s.Length && char.IsAsciiDigit(s[digits]))
        {
            digits++;
        }

        if (digits > 1)
        {
            var trimmed = s[..digits].TrimStart('0');
            s = (trimmed.Length == 0 ? "0" : trimmed) + s[digits..];
        }

        return s;
    }

    /// <summary>Het totaal achter de schuine streep: "37/64" → 64, "69/111 (1st Edition)" → 111, "146" → null.</summary>
    public static int? NumberTotal(string? value)
    {
        var slash = value?.IndexOf('/') ?? -1;
        if (slash < 0)
        {
            return null;
        }

        var rest = value![(slash + 1)..].TrimStart();
        var digits = 0;
        while (digits < rest.Length && char.IsAsciiDigit(rest[digits]))
        {
            digits++;
        }

        return digits > 0 && int.TryParse(rest[..digits], out var total) && total > 0 ? total : null;
    }

    /// <summary>
    /// De kale Pokemon-naam uit een Cardmarket-productnaam: "Onix [Rock Throw | Harden]" → "onix".
    /// Ook een nummer of set erachter ("Onix (69/111)", "Onix - 69/111") valt weg.
    /// </summary>
    public static string PokemonBaseName(string? cardmarketName)
    {
        if (string.IsNullOrWhiteSpace(cardmarketName))
        {
            return "";
        }

        var s = cardmarketName;
        foreach (var marker in new[] { " [", " (", " - " })
        {
            var i = s.IndexOf(marker, StringComparison.Ordinal);
            if (i > 0)
            {
                s = s[..i];
            }
        }

        return NormalizeName(s);
    }
}
