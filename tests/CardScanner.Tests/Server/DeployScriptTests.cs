using System.Diagnostics;
using System.Text;
using System.Text.Json;
using CardScanner.Server.Configuration;
using CardScanner.Server.Recognition;
using Microsoft.Extensions.Configuration;

namespace CardScanner.Tests.Server;

/// <summary>
/// De instellingen-merge van <c>deploy/Deploy-Server.ps1</c>, uitgevoerd in Windows PowerShell 5.1 (wat server heeft),
/// en teruggelezen zoals de server zijn productiebestand leest.
/// </summary>
public sealed class DeployScriptTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("cardscanner-deploy-tests-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void Deploy_settings_are_merged_and_secrets_are_kept()
    {
        const string existing = """
            {
              "ConnectionStrings": { "CardScanner": "Server=localhost;Database=cardscanner;User=cardscanner;Password=x" },
              "Claude": { "Mode": "Cli", "OAuthToken": "sk-ant-oat-test", "CliPath": "C:\\old\\claude.exe" },
              "Anthropic": { "ApiKey": "sk-ant-api-test" }
            }
            """;

        var json = MergeDeploySettings(existing);
        if (json is null)
        {
            return; // geen Windows PowerShell
        }

        var config = Load(json);
        Assert.Equal("Server=localhost;Database=cardscanner;User=cardscanner;Password=x", config.GetConnectionString("CardScanner"));
        Assert.Equal("sk-ant-api-test", config["Anthropic:ApiKey"]);

        var claude = config.GetSection(ClaudeOptions.SectionName).Get<ClaudeOptions>()!;
        Assert.Equal(ClaudeMode.Cli, claude.Mode);
        Assert.Equal("sk-ant-oat-test", claude.OAuthToken);
        Assert.Equal(@"C:\CardScanner\claude\cli.js", claude.CliPath);
        Assert.Equal(@"C:\CardScanner\node\node.exe", claude.NodePath);
        Assert.False(claude.SafeMode);
        Assert.Equal(@"C:\CardScanner\claude-home", claude.HomePath);
        Assert.Equal(@"C:\CardScanner\work", claude.WorkPath);
        Assert.Equal(@"C:\Program Files\Git\bin\bash.exe", claude.GitBashPath);
        Assert.Equal(300, claude.TimeoutSeconds);

        var storage = config.GetSection(StorageOptions.SectionName).Get<StorageOptions>()!;
        Assert.Equal(@"E:\CardScanner\photos", storage.PhotoPath);
        Assert.Equal(@"C:\CardScanner\cache", storage.CachePath);
        Assert.Equal(@"C:\CardScanner\logs", config["Logs:Path"]);
    }

    [Fact]
    public void Empty_file_gets_the_deploy_settings()
    {
        var json = MergeDeploySettings("");
        if (json is null)
        {
            return;
        }

        Assert.Equal(@"E:\CardScanner\photos", Load(json)["Storage:PhotoPath"]);
    }

    [Fact]
    public void Set_setting_adds_token_without_touching_the_rest()
    {
        var json = RunPowerShell(
            """{ "ConnectionStrings": { "CardScanner": "Server=localhost" }, "Claude": { "Mode": "Api" } }""",
            "$values = [ordered]@{ 'Claude:OAuthToken' = 'tok'; 'Claude:Mode' = 'Cli'; 'Claude:Empty' = '' }");
        if (json is null)
        {
            return;
        }

        var config = Load(json);
        Assert.Equal("tok", config["Claude:OAuthToken"]);
        Assert.Equal("Cli", config["Claude:Mode"]);
        Assert.Null(config["Claude:Empty"]);
        Assert.Equal("Server=localhost", config.GetConnectionString("CardScanner"));
    }

    [Fact]
    public void Deploy_scripts_contain_no_secrets_and_open_the_port_only_for_the_local_subnet()
    {
        foreach (var name in new[] { "Deploy-Server.ps1", "Install-ClaudeCli.ps1" })
        {
            var script = File.ReadAllText(Path.Combine(DeployDir, name));
            Assert.DoesNotContain("Password=", script, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("sk-ant-", script, StringComparison.Ordinal);
        }

        var deploy = File.ReadAllText(Path.Combine(DeployDir, "Deploy-Server.ps1"));
        Assert.Contains("-RemoteAddress LocalSubnet", deploy);
        Assert.DoesNotContain("-RemoteAddress Any", deploy, StringComparison.OrdinalIgnoreCase);
    }

    private static string DeployDir
    {
        get
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            {
                var candidate = Path.Combine(dir.FullName, "deploy");
                if (File.Exists(Path.Combine(candidate, "Deploy-Server.ps1")))
                {
                    return candidate;
                }
            }

            throw new FileNotFoundException("deploy/Deploy-Server.ps1 niet gevonden boven " + AppContext.BaseDirectory);
        }
    }

    private string? MergeDeploySettings(string json) =>
        RunPowerShell(json, "$values = Get-CardScannerServerSettings");

    /// <summary>Dot-sourcet het script (alleen functies) en draait Merge-CardScannerSettings; null als er geen Windows PowerShell is.</summary>
    private string? RunPowerShell(string json, string valuesScript)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        var input = Path.Combine(_dir, "in.json");
        var output = Path.Combine(_dir, "out.json");
        File.WriteAllText(input, json);
        var script = Path.Combine(DeployDir, "Deploy-Server.ps1");
        var command = $$"""
            $ErrorActionPreference = 'Stop'
            . '{{script}}'
            {{valuesScript}}
            $r = Merge-CardScannerSettings -Json ([IO.File]::ReadAllText('{{input}}')) -Values $values
            [IO.File]::WriteAllText('{{output}}', $r)
            """;
        var start = new ProcessStartInfo("powershell.exe")
        {
            ArgumentList = { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(command)) },
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEnd();
        Assert.True(process.WaitForExit(60_000), "powershell.exe stopte niet");
        Assert.True(process.ExitCode == 0, $"exit {process.ExitCode}: {stderr} {stdout.Result}");
        return File.ReadAllText(output);
    }

    private static IConfiguration Load(string json)
    {
        using var _ = JsonDocument.Parse(json); // geldige JSON
        return new ConfigurationBuilder().AddJsonStream(new MemoryStream(Encoding.UTF8.GetBytes(json))).Build();
    }
}
