using CardScanner.Core;
using CardScanner.Server.Recognition;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CardScanner.Tests.Recognition;

/// <summary>
/// Draait de recognizer tegen een nep-claude (een .cmd-script) dat de werkmap, de argumenten, stdin en de omgeving vastlegt
/// en een vaste JSON-uitvoer teruggeeft.
/// </summary>
public sealed class ClaudeCliRecognizerTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("cardscanner-fakeclaude-").FullName;
    private readonly string _workRoot;

    public ClaudeCliRecognizerTests() => _workRoot = Path.Combine(_dir, "work");

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private const string Script =
        """
        @echo off
        cd > "%~dp0cwd.txt"
        dir /b > "%~dp0files.txt"
        echo %* > "%~dp0args.txt"
        set > "%~dp0env.txt"
        findstr "^" > "%~dp0stdin.txt"
        if exist "%~dp0sleep.txt" ping -n 30 127.0.0.1 > nul
        type "%~dp0out.json"
        if exist "%~dp0exit.txt" exit /b 3
        """;

    private string CreateFakeClaude(string? stdout)
    {
        var path = Path.Combine(_dir, "claude.cmd");
        File.WriteAllText(path, Script.ReplaceLineEndings("\r\n"));
        if (stdout is not null)
        {
            File.WriteAllText(Path.Combine(_dir, "out.json"), stdout);
        }

        return path;
    }

    private ClaudeCliRecognizer NewRecognizer(string cliPath, int timeoutSeconds = 60, string? token = "test-oauth-token") => new(
        Options.Create(new ClaudeOptions
        {
            CliPath = cliPath,
            WorkPath = _workRoot,
            TimeoutSeconds = timeoutSeconds,
            OAuthToken = token,
            Model = "claude-sonnet-5-5",
        }),
        NullLogger<ClaudeCliRecognizer>.Instance);

    private static string CliOutput(string result, bool isError = false, string subtype = "success") =>
        System.Text.Json.JsonSerializer.Serialize(new { type = "result", subtype, is_error = isError, result });

    private string Read(string name) => File.ReadAllText(Path.Combine(_dir, name));

    [Fact]
    public async Task Writes_photos_to_work_dir_runs_claude_and_parses_result()
    {
        var cli = CreateFakeClaude(CliOutput("Here it is:\n```json\n" + ClaudeResponseParserTests.OnixJson + "\n```"));

        var result = await NewRecognizer(cli).RecognizeAsync(ClaudeApiRecognizerTests.Jpeg, ClaudeApiRecognizerTests.Png, CancellationToken.None);

        Assert.Equal(Game.Pokemon, result.Game);
        Assert.Equal("Onix", result.Name);
        Assert.Equal("69/111", result.CollectorNumber);
        Assert.NotNull(result.RawJson);

        // Werkmap: onder WorkPath, met beide foto's, en na afloop opgeruimd.
        var cwd = Read("cwd.txt").Trim();
        Assert.StartsWith(_workRoot, cwd, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(["back.png", "front.jpg"], Read("files.txt").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Order());
        Assert.False(Directory.Exists(cwd));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_workRoot));

        var args = Read("args.txt");
        Assert.Contains("-p", args);
        Assert.Contains("--output-format json", args);
        Assert.Contains("--model claude-sonnet-5-5", args);
        Assert.Contains("--tools Read", args);
        Assert.Contains("--permission-mode dontAsk", args);

        // De prompt gaat via stdin en noemt de bestanden; het token gaat via de omgeving, niet via de argumenten.
        var stdin = Read("stdin.txt");
        Assert.Contains("\"front.jpg\"", stdin);
        Assert.Contains("\"back.png\"", stdin);
        Assert.Contains("CLAUDE_CODE_OAUTH_TOKEN=test-oauth-token", Read("env.txt"));
        Assert.DoesNotContain("test-oauth-token", args);
    }

    [Fact]
    public async Task Claude_error_result_throws_and_cleans_up()
    {
        var cli = CreateFakeClaude(CliOutput("Invalid API key · Please run /login", isError: true));

        var ex = await Assert.ThrowsAsync<ClaudeRecognitionException>(() =>
            NewRecognizer(cli).RecognizeAsync(ClaudeApiRecognizerTests.Jpeg, null, CancellationToken.None));

        Assert.Contains("/login", ex.Message);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_workRoot));
    }

    [Fact]
    public async Task Unparseable_answer_throws_response_exception()
    {
        var cli = CreateFakeClaude(CliOutput("Sorry, I cannot see a card in this photo."));

        await Assert.ThrowsAsync<ClaudeResponseException>(() =>
            NewRecognizer(cli).RecognizeAsync(ClaudeApiRecognizerTests.Jpeg, null, CancellationToken.None));
    }

    [Fact]
    public async Task Non_zero_exit_without_output_throws()
    {
        var cli = CreateFakeClaude(stdout: null);
        File.WriteAllText(Path.Combine(_dir, "out.json"), "");
        File.WriteAllText(Path.Combine(_dir, "exit.txt"), "");

        var ex = await Assert.ThrowsAsync<ClaudeRecognitionException>(() =>
            NewRecognizer(cli).RecognizeAsync(ClaudeApiRecognizerTests.Jpeg, null, CancellationToken.None));

        Assert.Contains("exitcode 3", ex.Message);
    }

    [Fact]
    public async Task Timeout_kills_claude_and_cleans_up()
    {
        var cli = CreateFakeClaude(CliOutput(ClaudeResponseParserTests.OnixJson));
        File.WriteAllText(Path.Combine(_dir, "sleep.txt"), "");

        var started = DateTime.UtcNow;
        var ex = await Assert.ThrowsAsync<ClaudeRecognitionException>(() =>
            NewRecognizer(cli, timeoutSeconds: 2).RecognizeAsync(ClaudeApiRecognizerTests.Jpeg, null, CancellationToken.None));

        Assert.Contains("TimeoutSeconds", ex.Message);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(20));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_workRoot));
    }

    [Fact]
    public async Task Missing_cli_throws_clear_exception()
    {
        var ex = await Assert.ThrowsAsync<ClaudeRecognitionException>(() =>
            NewRecognizer(Path.Combine(_dir, "nope.exe")).RecognizeAsync(ClaudeApiRecognizerTests.Jpeg, null, CancellationToken.None));

        Assert.Contains("Claude:CliPath", ex.Message);
    }

    [Fact]
    public void Arguments_limit_tools_to_read_without_prompts()
    {
        var args = ClaudeCliRecognizer.BuildArguments("claude-sonnet-5-5");

        Assert.Equal("-p", args[0]);
        Assert.Equal("Read", args[args.ToList().IndexOf("--tools") + 1]);
        Assert.Equal("dontAsk", args[args.ToList().IndexOf("--permission-mode") + 1]);
        Assert.Contains("--no-session-persistence", args);
        Assert.DoesNotContain("--dangerously-skip-permissions", args);
    }

    [Fact]
    public void Old_cli_without_safe_mode_gets_no_safe_mode_flag()
    {
        var safe = ClaudeCliRecognizer.BuildArguments("m");
        Assert.Contains("--safe-mode", safe);
        Assert.DoesNotContain("--setting-sources", safe);
        var args = ClaudeCliRecognizer.BuildArguments("m", safeMode: false);
        Assert.DoesNotContain("--safe-mode", args);
        Assert.Equal("user", args[args.ToList().IndexOf("--setting-sources") + 1]);
        Assert.Contains("--strict-mcp-config", args);
        Assert.Contains("--no-session-persistence", args);
    }

    [Fact]
    public void Environment_sets_home_config_dir_git_bash_and_removes_api_key_when_token()
    {
        var env = ClaudeCliRecognizer.BuildEnvironment(
            new ClaudeOptions { HomePath = @"C:\CardScanner\claude-home", GitBashPath = @"C:\Program Files\Git\bin\bash.exe" },
            "tok");

        Assert.Equal(@"C:\CardScanner\claude-home", env["HOME"]);
        Assert.Equal(@"C:\CardScanner\claude-home", env["USERPROFILE"]);
        Assert.Equal(@"C:\CardScanner\claude-home\.claude", env["CLAUDE_CONFIG_DIR"]);
        Assert.Equal(@"C:\Program Files\Git\bin\bash.exe", env["CLAUDE_CODE_GIT_BASH_PATH"]);
        Assert.Equal("tok", env["CLAUDE_CODE_OAUTH_TOKEN"]);
        Assert.Null(env["ANTHROPIC_API_KEY"]);
        Assert.Equal("1", env["DISABLE_AUTOUPDATER"]);
    }

    [Fact]
    public void Environment_without_home_or_token_leaves_profile_alone()
    {
        var env = ClaudeCliRecognizer.BuildEnvironment(new ClaudeOptions(), token: null);

        Assert.False(env.ContainsKey("HOME"));
        Assert.False(env.ContainsKey("USERPROFILE"));
        Assert.False(env.ContainsKey("ANTHROPIC_API_KEY"));
        Assert.False(env.ContainsKey("CLAUDE_CODE_OAUTH_TOKEN"));
    }

    [Fact]
    public async Task Cli_js_runs_via_node_with_home_and_without_safe_mode()
    {
        var node = ClaudeCliRecognizer.ResolveNodePath(null);
        if (node is null)
        {
            return; // geen node op deze machine
        }

        var cliJs = Path.Combine(_dir, "cli.js");
        File.WriteAllText(cliJs, """
            const fs = require('fs'), path = require('path'), dir = __dirname;
            fs.writeFileSync(path.join(dir, 'js-args.json'), JSON.stringify(process.argv.slice(2)));
            fs.writeFileSync(path.join(dir, 'js-env.json'), JSON.stringify({
              home: process.env.HOME, profile: process.env.USERPROFILE, config: process.env.CLAUDE_CONFIG_DIR,
              bash: process.env.CLAUDE_CODE_GIT_BASH_PATH, token: process.env.CLAUDE_CODE_OAUTH_TOKEN }));
            fs.readFileSync(0);
            process.stdout.write(fs.readFileSync(path.join(dir, 'out.json')));
            """);
        File.WriteAllText(Path.Combine(_dir, "out.json"), CliOutput(ClaudeResponseParserTests.OnixJson));
        var home = Path.Combine(_dir, "home");
        var recognizer = new ClaudeCliRecognizer(
            Options.Create(new ClaudeOptions
            {
                CliPath = cliJs,
                NodePath = node,
                SafeMode = false,
                HomePath = home,
                GitBashPath = @"C:\Program Files\Git\bin\bash.exe",
                WorkPath = _workRoot,
                OAuthToken = "js-token",
            }),
            NullLogger<ClaudeCliRecognizer>.Instance);

        var result = await recognizer.RecognizeAsync(ClaudeApiRecognizerTests.Jpeg, null, CancellationToken.None);

        Assert.Equal("Onix", result.Name);
        var args = System.Text.Json.JsonSerializer.Deserialize<string[]>(Read("js-args.json"))!;
        Assert.Equal("-p", args[0]);
        Assert.DoesNotContain("--safe-mode", args);
        using var env = System.Text.Json.JsonDocument.Parse(Read("js-env.json"));
        Assert.Equal(home, env.RootElement.GetProperty("home").GetString());
        Assert.Equal(home, env.RootElement.GetProperty("profile").GetString());
        Assert.Equal(Path.Combine(home, ".claude"), env.RootElement.GetProperty("config").GetString());
        Assert.Equal("js-token", env.RootElement.GetProperty("token").GetString());
    }

    [Fact]
    public async Task Cli_js_with_missing_node_throws_clear_exception()
    {
        var cliJs = Path.Combine(_dir, "cli.js");
        File.WriteAllText(cliJs, "");
        var recognizer = new ClaudeCliRecognizer(
            Options.Create(new ClaudeOptions { CliPath = cliJs, NodePath = Path.Combine(_dir, "nonode.exe"), WorkPath = _workRoot }),
            NullLogger<ClaudeCliRecognizer>.Instance);

        var ex = await Assert.ThrowsAsync<ClaudeRecognitionException>(() =>
            recognizer.RecognizeAsync(ClaudeApiRecognizerTests.Jpeg, null, CancellationToken.None));

        Assert.Contains("Claude:NodePath", ex.Message);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_workRoot));
    }

    [Fact]
    public void Parses_real_cli_json_output()
    {
        // Ingekorte echte uitvoer van claude 2.1.352 (-p --output-format json).
        var stdout = """
            {"type":"result","subtype":"success","is_error":false,"duration_ms":3237,"num_turns":2,
             "result":"{\"game\": \"Pokemon\", \"name\": \"Onix\", \"collector_number\": \"69/111\", \"condition\": \"NM\"}",
             "session_id":"544307c6-8e96-4e54-a443-b4ab73c0737c","total_cost_usd":0.0266789}
            """;

        var result = ClaudeCliRecognizer.ParseCliOutput(stdout);

        Assert.Equal("Onix", result.Name);
        Assert.Equal("69/111", result.CollectorNumber);
    }

    [Fact]
    public void Non_json_cli_output_throws()
    {
        Assert.Throws<ClaudeRecognitionException>(() => ClaudeCliRecognizer.ParseCliOutput("Error: unknown option '--foo'"));
    }
}
