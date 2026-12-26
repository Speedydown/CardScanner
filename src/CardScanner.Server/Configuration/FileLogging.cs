using Serilog;
using Serilog.Events;
using Serilog.Extensions.Logging;

namespace CardScanner.Server.Configuration;

public static class FileLogging
{
    public const string DefaultPath = @"C:\CardScanner\logs";

    /// <summary>
    /// Logt naast console/eventlog ook naar een dagelijks bestand in Logs:Path (standaard C:\CardScanner\logs, 31 dagen bewaard).
    /// Het filter blijft dat van Logging:LogLevel. Leeg pad: geen logbestand. Log nooit secrets (connectionstring, token, key).
    /// </summary>
    public static ILoggingBuilder AddCardScannerFileLog(this ILoggingBuilder logging, IConfiguration configuration)
    {
        var path = configuration.GetValue("Logs:Path", DefaultPath);
        if (string.IsNullOrWhiteSpace(path))
        {
            return logging;
        }

        var logger = new LoggerConfiguration()
            .MinimumLevel.Verbose()
            .WriteTo.File(
                Path.Combine(path, "cardscanner-.log"),
                restrictedToMinimumLevel: LogEventLevel.Verbose,
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 31,
                shared: true,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}")
            .CreateLogger();
        // Als gewone provider (niet AddSerilog), zodat het filter uit Logging:LogLevel ook voor het bestand geldt.
        logging.Services.AddSingleton<ILoggerProvider>(new SerilogLoggerProvider(logger, dispose: true));
        return logging;
    }
}
