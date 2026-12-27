using CardScanner.App.Maui;
using CardScanner.App.Pages;
using CardScanner.App.Services;
using CardScanner.App.ViewModels;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;

namespace CardScanner.App;

public static class MauiProgram
{
	public static MauiApp CreateMauiApp()
	{
		var builder = MauiApp.CreateBuilder();
		builder
			.UseMauiApp<App>()
			.ConfigureFonts(fonts =>
			{
				fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
				fonts.AddFont("OpenSans-Semibold.ttf", "OpenSansSemibold");
			});

#if ANDROID
		// Prijsvelden: komma en punt allebei toestaan, ongeacht de locale.
		DecimalEntryMapping.Register();
#endif

		var services = builder.Services;
		services.AddSingleton<IAppSettings, PreferencesAppSettings>();
		services.AddSingleton<IDialogService, ShellDialogService>();
		services.AddSingleton<INavigationService, ShellNavigationService>();
		services.AddSingleton<IPhotoService, AndroidPhotoService>();
		services.AddSingleton<IBackgroundWork, AndroidBackgroundWork>(); // foreground service voor de scanwachtrij
		services.AddSingleton<IMessenger>(WeakReferenceMessenger.Default);
		// Time-out 180 s: Claude kan tientallen seconden nodig hebben.
		services.AddSingleton(_ => CardScannerApiClient.CreateHttpClient());
		services.AddSingleton<ICardScannerApi, CardScannerApiClient>();

		// Eén exemplaar per tab; het Resultaat-scherm wordt gedeeld door Scan en Wachtrij.
		// Scanwachtrij op het toestel, herkent op de achtergrond en wordt bewaard in de vaste app-map (niet de cache).
		services.AddSingleton<IScanQueueStore>(_ => new FileScanQueueStore(FileSystem.AppDataDirectory));
		services.AddSingleton<ScanQueue>();
		services.AddSingleton<ScanViewModel>();
		services.AddSingleton<CardEditViewModel>();
		services.AddSingleton<QueueViewModel>();
		services.AddSingleton<SettingsViewModel>();

		services.AddSingleton<AppShell>();
		services.AddSingleton<ScanPage>();
		services.AddSingleton<ResultPage>();
		services.AddSingleton<QueuePage>();
		services.AddSingleton<SettingsPage>();

#if DEBUG
		builder.Logging.AddDebug();
#endif

		return builder.Build();
	}
}
