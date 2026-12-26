namespace CardScanner.Server.Api;

/// <summary>Querystring-waarden strikt inlezen: enums alleen op naam (geen getallen), zoals in de JSON.</summary>
public static class QueryParsing
{
    /// <summary>Leeg → <paramref name="value"/> = null en true. Een getal of onbekende naam → false.</summary>
    public static bool TryParseOptionalEnum<TEnum>(string? text, out TEnum? value)
        where TEnum : struct, Enum
    {
        value = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        text = text.Trim();
        if (char.IsAsciiDigit(text[0]) || text[0] is '-' or '+' || text.Contains(',')
            || !Enum.TryParse<TEnum>(text, ignoreCase: true, out var parsed) || !Enum.IsDefined(parsed))
        {
            return false;
        }

        value = parsed;
        return true;
    }

    public static IResult InvalidValue(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });

    public static string Names<TEnum>() where TEnum : struct, Enum => string.Join(", ", Enum.GetNames<TEnum>());
}
