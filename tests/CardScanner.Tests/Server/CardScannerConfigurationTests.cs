using CardScanner.Server.Configuration;
using Microsoft.Extensions.Configuration;

namespace CardScanner.Tests.Server;

public sealed class CardScannerConfigurationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cardscanner-tests-" + Guid.NewGuid().ToString("N"));
    private readonly string _appDir;
    private readonly string _profileDir;

    public CardScannerConfigurationTests()
    {
        _appDir = Path.Combine(_root, "CardScanner", "app");
        _profileDir = Path.Combine(_root, "profile");
        Directory.CreateDirectory(_appDir);
        Directory.CreateDirectory(Path.Combine(_profileDir, ".cardscanner"));
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private void WriteServerFile(string json) =>
        File.WriteAllText(Path.Combine(_root, "CardScanner", "appsettings.Production.json"), json);

    private void WriteProfileFile(string json) =>
        File.WriteAllText(Path.Combine(_profileDir, ".cardscanner", "appsettings.Production.json"), json);

    private IConfiguration Build(Dictionary<string, string?>? env = null) =>
        new ConfigurationBuilder()
            .AddCardScannerSecrets(_appDir, _profileDir, name => env?.GetValueOrDefault(name))
            .Build();

    [Fact]
    public void Production_file_paths_are_profile_then_parent_of_app_dir()
    {
        var paths = CardScannerConfiguration.GetProductionFilePaths(@"C:\CardScanner\app\", @"C:\Users\x");

        Assert.Equal(
            [@"C:\Users\x\.cardscanner\appsettings.Production.json", @"C:\CardScanner\appsettings.Production.json"],
            paths);
    }

    [Fact]
    public void Reads_connection_string_from_file_above_app_dir()
    {
        WriteServerFile("""{"ConnectionStrings":{"CardScanner":"Server=localhost"}}""");

        Assert.Equal("Server=localhost", Build().GetConnectionString("CardScanner"));
    }

    [Fact]
    public void Reads_connection_string_from_user_profile_file()
    {
        WriteProfileFile("""{"ConnectionStrings":{"CardScanner":"Server=server"}}""");

        Assert.Equal("Server=server", Build().GetConnectionString("CardScanner"));
    }

    [Fact]
    public void Environment_variables_win_over_files()
    {
        WriteServerFile("""{"ConnectionStrings":{"CardScanner":"Server=localhost"},"Anthropic":{"ApiKey":"from-file"}}""");

        var config = Build(new() { ["CARDSCANNER_DB"] = "Server=env", ["ANTHROPIC_API_KEY"] = "from-env" });

        Assert.Equal("Server=env", config.GetConnectionString("CardScanner"));
        Assert.Equal("from-env", config["Anthropic:ApiKey"]);
    }

    [Fact]
    public void Default_environment_and_command_line_sources_still_win_over_files()
    {
        WriteServerFile("""{"Storage":{"PhotoPath":"from-file"},"Other":"from-file"}""");

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Storage:PhotoPath"] = "from-appsettings" })
            .AddEnvironmentVariables("CARDSCANNER_TEST_UNUSED_")
            .AddCommandLine(["--Storage:PhotoPath=from-args"])
            .AddCardScannerSecrets(_appDir, _profileDir, _ => null)
            .Build();

        Assert.Equal("from-args", config["Storage:PhotoPath"]);
        Assert.Equal("from-file", config["Other"]);
    }

    [Fact]
    public void Production_file_wins_over_appsettings_json_with_web_builder_source_order()
    {
        // WebApplicationBuilder: DOTNET_-env-vars, appsettings.json, env vars, command line. Regressie: het productiebestand
        // kwam vóór de eerste env-var-bron, zodat "CliPath": "" uit appsettings.json het pad van de server overschreef.
        WriteServerFile("""{"Claude":{"CliPath":"C:\\CardScanner\\claude\\cli.js"}}""");
        var appsettings = Path.Combine(_appDir, "appsettings.json");
        File.WriteAllText(appsettings, """{"Claude":{"CliPath":"","Mode":"Cli"}}""");

        var config = new ConfigurationBuilder()
            .AddEnvironmentVariables("DOTNET_")
            .AddJsonFile(appsettings, optional: false)
            .AddEnvironmentVariables("CARDSCANNER_TEST_UNUSED_")
            .AddCommandLine(["--Other=from-args"])
            .AddCardScannerSecrets(_appDir, _profileDir, _ => null)
            .Build();

        Assert.Equal(@"C:\CardScanner\claude\cli.js", config["Claude:CliPath"]);
        Assert.Equal("Cli", config["Claude:Mode"]);
        Assert.Equal("from-args", config["Other"]);
    }

    [Fact]
    public void Production_file_wins_in_the_real_web_application_builder()
    {
        WriteServerFile("""{"Claude":{"CliPath":"from-production-file"}}""");
        File.WriteAllText(Path.Combine(_appDir, "appsettings.json"), """{"Claude":{"CliPath":""}}""");

        var builder = Microsoft.AspNetCore.Builder.WebApplication.CreateBuilder(new Microsoft.AspNetCore.Builder.WebApplicationOptions
        {
            ContentRootPath = _appDir,
            EnvironmentName = "Production",
        });
        builder.Configuration.AddCardScannerSecrets(_appDir, _profileDir, _ => null);

        Assert.Equal("from-production-file", builder.Configuration["Claude:CliPath"]);
    }

    [Fact]
    public void Missing_files_and_env_give_no_connection_string()
    {
        Assert.Null(Build().GetConnectionString("CardScanner"));
    }
}
