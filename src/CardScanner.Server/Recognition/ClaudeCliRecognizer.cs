using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using CardScanner.Core;
using CardScanner.Server.Configuration;
using Microsoft.Extensions.Options;

namespace CardScanner.Server.Recognition;

/// <summary>
/// Herkenning via Claude Code CLI (<c>claude -p</c>, headless) met het long-lived OAuth-token van het abonnement.
/// De foto's gaan naar een tijdelijke werkmap; Claude mag alleen de Read-tool gebruiken, en alleen in die map.
/// </summary>
public sealed class ClaudeCliRecognizer(IOptions<ClaudeOptions> options, ILogger<ClaudeCliRecognizer> logger) : ICardRecognizer
{
    private readonly ClaudeOptions _options = options.Value;

    public async Task<RecognitionResult> RecognizeAsync(byte[] front, byte[]? back, CancellationToken cancellationToken)
    {
        var cliPath = ResolveCliPath(_options.CliPath)
            ?? throw new ClaudeRecognitionException("Claude Code CLI niet gevonden. Zet Claude:CliPath of installeer claude.");

        var workDir = CreateWorkDir();
        try
        {
            var frontName = "front" + ImageFormat.Detect(front).Extension;
            await File.WriteAllBytesAsync(Path.Combine(workDir, frontName), front, cancellationToken);
            string? backName = null;
            if (back is { Length: > 0 })
            {
                backName = "back" + ImageFormat.Detect(back).Extension;
                await File.WriteAllBytesAsync(Path.Combine(workDir, backName), back, cancellationToken);
            }

            var prompt = RecognitionPrompt.BuildCliPrompt(frontName, backName);
            var stdout = await RunAsync(cliPath, workDir, prompt, cancellationToken);
            return ParseCliOutput(stdout);
        }
        finally
        {
            TryDelete(workDir);
        }
    }

    public async Task<PrintingChoice?> PickPrintingAsync(byte[] front, IReadOnlyList<byte[]> candidates, CancellationToken cancellationToken)
    {
        var cliPath = ResolveCliPath(_options.CliPath)
            ?? throw new ClaudeRecognitionException("Claude Code CLI niet gevonden. Zet Claude:CliPath of installeer claude.");

        var workDir = CreateWorkDir();
        try
        {
            var frontName = "photo" + ImageFormat.Detect(front).Extension;
            await File.WriteAllBytesAsync(Path.Combine(workDir, frontName), front, cancellationToken);
            var names = new List<string>(candidates.Count);
            for (var i = 0; i < candidates.Count; i++)
            {
                var name = $"candidate-{i + 1}" + ImageFormat.Detect(candidates[i]).Extension;
                await File.WriteAllBytesAsync(Path.Combine(workDir, name), candidates[i], cancellationToken);
                names.Add(name);
            }

            var stdout = await RunAsync(cliPath, workDir, RecognitionPrompt.BuildPickCliPrompt(frontName, names), cancellationToken);
            return ClaudeResponseParser.ParsePick(GetCliResult(stdout), candidates.Count);
        }
        finally
        {
            TryDelete(workDir);
        }
    }

    private string CreateWorkDir()
    {
        var workRoot = string.IsNullOrWhiteSpace(_options.WorkPath)
            ? Path.Combine(Path.GetTempPath(), "cardscanner-claude")
            : _options.WorkPath;
        return Directory.CreateDirectory(Path.Combine(workRoot, Guid.NewGuid().ToString("N"))).FullName;
    }

    /// <summary>De argumenten voor <c>claude</c>; de prompt gaat via stdin.</summary>
    internal static IReadOnlyList<string> BuildArguments(string model, bool safeMode = true)
    {
        List<string> args =
        [
            "-p",
            "--output-format", "json",
            "--model", model,
            // Alleen de Read-tool, en alleen binnen de werkmap; al het andere wordt zonder prompt geweigerd.
            "--tools", "Read",
            "--allowedTools", "Read(./**)",
            "--permission-mode", "dontAsk",
        ];

        // Geen CLAUDE.md, hooks, plugins of MCP-servers van de gebruiker op de server; geen sessiebestanden.
        // Een oude CLI (cli.js t/m 2.1.112) kent --safe-mode niet: dan Claude:SafeMode=false en een eigen Claude:HomePath.
        if (safeMode)
        {
            args.Add("--safe-mode");
        }
        else
        {
            // Wel bij de oude CLI: alleen de user-instellingen (uit de eigen HomePath), geen project-/local-settings (hooks)
            // uit de werkmap of de mappen erboven.
            args.Add("--setting-sources");
            args.Add("user");
        }

        args.Add("--strict-mcp-config");
        args.Add("--no-session-persistence");
        return args;
    }

    /// <summary>
    /// De omgevingsvariabelen die de recognizer voor het claude-proces zet (null = weghalen). Het token gaat alleen via de
    /// omgeving, nooit via de argumenten.
    /// </summary>
    internal static IReadOnlyDictionary<string, string?> BuildEnvironment(ClaudeOptions options, string? token)
    {
        var env = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            // Een kopie op een vaste plek (C:\CardScanner\claude) mag zichzelf niet bijwerken.
            ["DISABLE_AUTOUPDATER"] = "1",
        };

        if (!string.IsNullOrWhiteSpace(token))
        {
            env[ClaudeOptions.OAuthTokenEnvVar] = token;
            // Een API key gaat bij de CLI vóór het OAuth-token: weghalen, zodat het abonnement gebruikt wordt.
            env[CardScannerConfiguration.AnthropicApiKeyEnvVar] = null;
            env["ANTHROPIC_AUTH_TOKEN"] = null;
        }

        if (!string.IsNullOrWhiteSpace(options.HomePath))
        {
            var home = Path.GetFullPath(options.HomePath);
            env["HOME"] = home;
            env["USERPROFILE"] = home;
            env["CLAUDE_CONFIG_DIR"] = Path.Combine(home, ".claude");
        }

        if (!string.IsNullOrWhiteSpace(options.GitBashPath))
        {
            env["CLAUDE_CODE_GIT_BASH_PATH"] = options.GitBashPath;
        }

        return env;
    }

    /// <summary>Leest de JSON-uitvoer van <c>claude -p --output-format json</c> en parset het veld <c>result</c>.</summary>
    internal static RecognitionResult ParseCliOutput(string stdout) => ClaudeResponseParser.Parse(GetCliResult(stdout));

    /// <summary>Het veld <c>result</c> uit de JSON-uitvoer van <c>claude -p --output-format json</c>; gooit bij een fout.</summary>
    internal static string? GetCliResult(string stdout)
    {
        JsonElement root;
        try
        {
            using var doc = JsonDocument.Parse(stdout);
            root = doc.RootElement.Clone();
        }
        catch (JsonException ex)
        {
            throw new ClaudeRecognitionException($"De uitvoer van claude is geen JSON: {Truncate(stdout)}", ex);
        }

        var result = root.TryGetProperty("result", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null;
        var isError = root.TryGetProperty("is_error", out var e) && e.ValueKind == JsonValueKind.True;
        var subtype = root.TryGetProperty("subtype", out var s) ? s.GetString() : null;
        if (isError || (subtype is not null && subtype != "success"))
        {
            throw new ClaudeRecognitionException($"claude meldde een fout ({subtype}): {Truncate(result ?? stdout)}");
        }

        return result;
    }

    private async Task<string> RunAsync(string cliPath, string workDir, string prompt, CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo
        {
            WorkingDirectory = workDir,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        var extension = Path.GetExtension(cliPath);
        if (extension.Equals(".cmd", StringComparison.OrdinalIgnoreCase) || extension.Equals(".bat", StringComparison.OrdinalIgnoreCase))
        {
            // Een oude npm-installatie is claude.cmd; die moet via cmd.exe.
            psi.FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";
            psi.ArgumentList.Add("/d");
            psi.ArgumentList.Add("/c");
            psi.ArgumentList.Add(cliPath);
        }
        else if (extension.Equals(".js", StringComparison.OrdinalIgnoreCase))
        {
            // cli.js uit het npm-pakket (t/m 2.1.112) draait op Node, ook op een CPU zonder SSE4.2.
            psi.FileName = ResolveNodePath(_options.NodePath)
                ?? throw new ClaudeRecognitionException("node niet gevonden voor cli.js. Zet Claude:NodePath of installeer Node.");
            psi.ArgumentList.Add(cliPath);
        }
        else
        {
            psi.FileName = cliPath;
        }

        foreach (var arg in BuildArguments(_options.Model, _options.SafeMode))
        {
            psi.ArgumentList.Add(arg);
        }

        var token = string.IsNullOrWhiteSpace(_options.OAuthToken)
            ? Environment.GetEnvironmentVariable(ClaudeOptions.OAuthTokenEnvVar)
            : _options.OAuthToken;
        foreach (var (name, value) in BuildEnvironment(_options, token))
        {
            if (value is null)
            {
                psi.Environment.Remove(name);
            }
            else
            {
                psi.Environment[name] = value;
            }
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(1, _options.TimeoutSeconds)));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);

        using var process = new Process { StartInfo = psi };
        try
        {
            process.Start();
        }
        catch (Win32Exception ex)
        {
            throw new ClaudeRecognitionException($"Kan claude niet starten ({cliPath}): {ex.Message}", ex);
        }

        logger.LogInformation("Claude CLI gestart (model {Model}, pid {Pid})", _options.Model, process.Id);
        var stopwatch = Stopwatch.StartNew();
        var stdoutTask = process.StandardOutput.ReadToEndAsync(linked.Token);
        var stderrTask = process.StandardError.ReadToEndAsync(linked.Token);
        try
        {
            try
            {
                await process.StandardInput.WriteAsync(prompt.AsMemory(), linked.Token);
                process.StandardInput.Close();
            }
            catch (IOException)
            {
                // Het proces is al gestopt (bv. meteen een fout); de uitvoer en exitcode vertellen waarom.
            }

            await process.WaitForExitAsync(linked.Token);
            var stdout = await stdoutTask;
            var stderr = await stderrTask;
            logger.LogInformation("Claude CLI klaar in {Elapsed} ms (exitcode {ExitCode})", stopwatch.ElapsedMilliseconds, process.ExitCode);

            if (process.ExitCode != 0 && string.IsNullOrWhiteSpace(stdout))
            {
                throw new ClaudeRecognitionException($"claude stopte met exitcode {process.ExitCode}: {Truncate(stderr)}");
            }

            return stdout;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Kill(process);
            throw new ClaudeRecognitionException($"claude gaf na {_options.TimeoutSeconds} s geen antwoord (Claude:TimeoutSeconds).");
        }
        catch (OperationCanceledException)
        {
            Kill(process);
            throw;
        }
    }

    /// <summary>Het pad naar claude: de instelling, dan PATH, dan de bekende installatiepaden. Null als hij nergens staat.</summary>
    internal static string? ResolveCliPath(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return File.Exists(configured) ? Path.GetFullPath(configured) : null;
        }

        var names = OperatingSystem.IsWindows() ? new[] { "claude.exe", "claude.cmd" } : new[] { "claude" };
        var directories = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Concat(KnownInstallDirectories());

        foreach (var directory in directories)
        {
            foreach (var name in names)
            {
                string candidate;
                try
                {
                    candidate = Path.Combine(directory, name);
                }
                catch (ArgumentException)
                {
                    continue; // ongeldig PATH-element
                }

                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    /// <summary>Het pad naar node: de instelling (moet bestaan), anders node(.exe) uit PATH. Null als hij nergens staat.</summary>
    internal static string? ResolveNodePath(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return File.Exists(configured) ? Path.GetFullPath(configured) : null;
        }

        var name = OperatingSystem.IsWindows() ? "node.exe" : "node";
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "")
                     .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                var candidate = Path.Combine(directory, name);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
            catch (ArgumentException)
            {
                // ongeldig PATH-element
            }
        }

        return null;
    }

    private static IEnumerable<string> KnownInstallDirectories()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string[] candidates =
        [
            Path.Combine(home, ".local", "bin"),            // native installer
            Path.Combine(home, ".claude", "local"),         // oude lokale installatie
            Path.Combine(appData, "npm"),                   // npm install -g
            Path.Combine(localAppData, "Programs", "claude"),
            @"C:\CardScanner\claude",                       // vaste plek op server (als de service als LocalSystem draait)
            "/usr/local/bin",
            "/opt/homebrew/bin",
        ];
        return candidates.Where(c => !string.IsNullOrEmpty(c) && Path.IsPathRooted(c));
    }

    private void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            logger.LogWarning(ex, "Kon het claude-proces niet stoppen");
        }
    }

    private void TryDelete(string workDir)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                if (Directory.Exists(workDir))
                {
                    Directory.Delete(workDir, recursive: true);
                }

                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Een net gestopt proces kan de bestanden nog even vasthouden.
                Thread.Sleep(100 * (attempt + 1));
                if (attempt == 4)
                {
                    logger.LogWarning(ex, "Kon de werkmap {WorkDir} niet opruimen", workDir);
                }
            }
        }
    }

    private static string Truncate(string? value) =>
        value is null ? "" : value.Length <= 500 ? value.Trim() : value[..500].Trim() + "…";
}
