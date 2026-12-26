namespace CardScanner.Server.Recognition;

/// <summary>Hoe de server Claude aanroept.</summary>
public enum ClaudeMode
{
    /// <summary>Claude Code CLI (<c>claude -p</c>) met het long-lived OAuth-token van het abonnement.</summary>
    Cli,

    /// <summary>Anthropic Messages API met een API key.</summary>
    Api,
}

/// <summary>Instellingen onder "Claude".</summary>
public sealed class ClaudeOptions
{
    public const string SectionName = "Claude";
    public const string OAuthTokenEnvVar = "CLAUDE_CODE_OAUTH_TOKEN";

    public ClaudeMode Mode { get; set; } = ClaudeMode.Cli;

    public string Model { get; set; } = "claude-sonnet-5-5";

    /// <summary>Maximale duur van één herkenning (CLI-proces of API-call).</summary>
    public int TimeoutSeconds { get; set; } = 120;

    /// <summary>Pad naar claude(.exe/.cmd). Leeg: zoek in PATH en de bekende installatiepaden.</summary>
    public string? CliPath { get; set; }

    /// <summary>
    /// Pad naar node.exe, alleen gebruikt als <see cref="CliPath"/> een <c>cli.js</c> is (npm-pakket t/m 2.1.112, voor CPU's
    /// zonder SSE4.2 waarop de native claude.exe niet start). Leeg: node uit PATH.
    /// </summary>
    public string? NodePath { get; set; }

    /// <summary>
    /// Geeft <c>--safe-mode</c> mee (geen CLAUDE.md, hooks, plugins of MCP van de gebruiker). Zet op false voor een oude CLI
    /// die de vlag niet kent; gebruik dan een eigen <see cref="HomePath"/> zonder gebruikersconfig.
    /// </summary>
    public bool SafeMode { get; set; } = true;

    /// <summary>
    /// Home-map voor het claude-proces (HOME, USERPROFILE en CLAUDE_CONFIG_DIR = {HomePath}\.claude). Nodig als de service
    /// als LocalSystem of een virtueel account draait. Leeg: de omgeving van de server.
    /// </summary>
    public string? HomePath { get; set; }

    /// <summary>Pad naar Git Bash (bash.exe) voor Claude Code op Windows (CLAUDE_CODE_GIT_BASH_PATH). Leeg: claude zoekt zelf.</summary>
    public string? GitBashPath { get; set; }

    /// <summary>Long-lived token uit <c>claude setup-token</c>. Leeg: de env var CLAUDE_CODE_OAUTH_TOKEN (als die er is).</summary>
    public string? OAuthToken { get; set; }

    /// <summary>Map waarin per herkenning een tijdelijke werkmap komt. Leeg: %TEMP%\cardscanner-claude.</summary>
    public string? WorkPath { get; set; }

    /// <summary>Anthropic API key (Api-mode). Leeg: Anthropic:ApiKey of de env var ANTHROPIC_API_KEY.</summary>
    public string? ApiKey { get; set; }

    public string ApiBaseUrl { get; set; } = "https://api.anthropic.com";

    public int MaxTokens { get; set; } = 16000;

    /// <summary>Api-mode: laat de API bij een weigering zelf terugvallen op een ander model (server-side fallbacks).</summary>
    public bool UseFallbacks { get; set; } = true;
}
