using System.Net;

namespace CardScanner.App.Services;

/// <summary>Een fout bij het praten met de server, met een Nederlandse melding die je zo aan de gebruiker kunt tonen.</summary>
public sealed class ApiException(string message, HttpStatusCode? statusCode = null, Exception? inner = null)
    : Exception(message, inner)
{
    /// <summary>De HTTP-status; null als de server niet bereikt werd.</summary>
    public HttpStatusCode? StatusCode { get; } = statusCode;

    /// <summary>True als de server niet bereikbaar was (geen verbinding, time-out of ongeldige URL).</summary>
    public bool IsConnectionProblem => StatusCode is null;

    /// <summary>
    /// True als de verbinding zelf mislukte (netwerk weg, server niet bereikbaar). Niet bij een time-out, want dan is de
    /// server waarschijnlijk nog met Claude bezig, en niet bij een ongeldige server-URL.
    /// </summary>
    public bool IsNetworkFailure => IsConnectionProblem && InnerException is HttpRequestException;
}
