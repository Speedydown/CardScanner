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

        var workRoot = string.IsNullOrWhiteSpace(_options.WorkPath)
            ? Path.Combine(Path.GetTempPath(), "cardscanner-claude")
            : _options.WorkPath;
        var workDir = Directory.CreateDirectory(Path.Combine(workRoot, Guid.NewGuid().ToString("N"))).FullName;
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

    /// <summary>De argumenten voor <c>claude</c>; de prompt gaat via stdin.</summary>
    internal static IReadOnlyList<string> BuildArguments(string model) =>
    [
        "-p",
        "--output-format", "json",
        "--model", model,
        // Alleen de Read-tool, en alleen binnen de werkmap; al het andere wordt zonder prompt geweigerd.
        "--tools", "Read",
        "--allowedTools", "Read(./**)",
        "--permission-mode", "dontAsk",
        // Geen CLAUDE.md, hooks, plugins of MCP-servers van de gebruiker op de server; geen sessiebestanden.
        "--safe-mode",
        "--strict-mcp-config",
        "--no-session-persistence",
    ];

    /// <summary>Leest de JSON-uitvoer van <c>claude -p --output-format json</c> en parset het veld <c>result</c>.</summary>
    internal static RecognitionResult ParseCliOutput(string stdout)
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

        return ClaudeResponseParser.Parse(result);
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

        // Een npm-installatie is claude.cmd; die moet via cmd.exe.
        if (Path.GetExtension(cliPath).Equals(".cmd", StringComparison.OrdinalIgnoreCase)
            || Path.GetExtension(cliPath).Equals(".bat", StringComparison.OrdinalIgnoreCase))
        {
            psi.FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";
            psi.ArgumentList.Add("/d");
            psi.ArgumentList.Add("/c");
            psi.ArgumentList.Add(cliPath);
        }
        else
        {
            psi.FileName = cliPath;
        }

        foreach (var arg in BuildArguments(_options.Model))
        {
            psi.ArgumentList.Add(arg);
        }

        var token = string.IsNullOrWhiteSpace(_options.OAuthToken)
            ? Environment.GetEnvironmentVariable(ClaudeOptions.OAuthTokenEnvVar)
            : _options.OAuthToken;
        if (!string.IsNullOrWhiteSpace(token))
        {
            psi.Environment[ClaudeOptions.OAuthTokenEnvVar] = token;
            // Een API key gaat bij de CLI vóór het OAuth-token: weghalen, zodat het abonnement gebruikt wordt.
            psi.Environment.Remove(CardScannerConfiguration.AnthropicApiKeyEnvVar);
            psi.Environment.Remove("ANTHROPIC_AUTH_TOKEN");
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
