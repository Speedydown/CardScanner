using CardScanner.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CardScanner.App.ViewModels;

/// <summary>Tab Instellingen: de server-URL en een verbindingstest (<c>GET /health</c>).</summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly IAppSettings _settings;
    private readonly ICardScannerApi _api;

    public SettingsViewModel(IAppSettings settings, ICardScannerApi api)
    {
        _settings = settings;
        _api = api;
        ServerUrl = settings.ServerUrl;
    }

    public string DefaultUrl => ServerUrls.Default;

    [ObservableProperty]
    public partial string? ServerUrl { get; set; }

    [ObservableProperty]
    public partial string? StatusText { get; private set; }

    [ObservableProperty]
    public partial bool? IsConnected { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(TestConnectionCommand))]
    public partial bool IsTesting { get; private set; }

    /// <summary>Slaat de URL op als hij geldig is; geeft false (met de melding in <see cref="StatusText"/>) als niet.</summary>
    public bool TrySave()
    {
        if (!ServerUrls.TryNormalize(ServerUrl, out var url, out var error))
        {
            StatusText = error;
            IsConnected = false;
            return false;
        }

        _settings.ServerUrl = url;
        ServerUrl = url;
        return true;
    }

    [RelayCommand]
    private void Save()
    {
        if (TrySave())
        {
            StatusText = "Opgeslagen.";
            IsConnected = null;
        }
    }

    [RelayCommand]
    private void ResetToDefault()
    {
        ServerUrl = ServerUrls.Default;
        TrySave();
        StatusText = null;
        IsConnected = null;
    }

    private bool CanTest() => !IsTesting;

    [RelayCommand(CanExecute = nameof(CanTest))]
    private async Task TestConnectionAsync()
    {
        if (!TrySave())
        {
            return;
        }

        IsTesting = true;
        StatusText = $"Verbinding maken met {_settings.ServerUrl}…";
        IsConnected = null;
        try
        {
            var health = await _api.CheckHealthAsync();
            StatusText = health.Describe();
            IsConnected = health.IsHealthy;
        }
        catch (ApiException ex)
        {
            StatusText = ex.Message;
            IsConnected = false;
        }
        finally
        {
            IsTesting = false;
        }
    }
}
