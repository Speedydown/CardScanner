using CardScanner.App.ViewModels;

namespace CardScanner.App;

public partial class App : Application
{
	private readonly AppShell _shell;
	private readonly ScanQueue _scanQueue;
	private bool _askedNotificationPermission;

	public App(AppShell shell, ScanQueue scanQueue)
	{
		InitializeComponent();
		_shell = shell;
		_scanQueue = scanQueue;
	}

	protected override Window CreateWindow(IActivationState? activationState)
	{
		// De bewaarde scanwachtrij terugzetten en verder herkennen (op de UI-thread; doet niets als hij al geladen is).
		_scanQueue.Restore();

		var window = new Window(_shell) { Title = "CardScanner" };

		// De camera van Snel scannen zet de app op de achtergrond (onStop). Een verbindingsfout in die tijd wordt bij
		// terugkeer (onResume) opnieuw geprobeerd in plaats van als Mislukt te blijven staan.
		window.Stopped += (_, _) => _scanQueue.EnterBackground();
		window.Activated += (_, _) =>
		{
			_scanQueue.ReturnToForeground();
			_ = AskNotificationPermissionAsync();
		};

		return window;
	}

	/// <summary>Android 13+: toestemming voor de melding "CardScanner herkent n kaarten" (één keer, bij het openen).</summary>
	private async Task AskNotificationPermissionAsync()
	{
		if (_askedNotificationPermission)
		{
			return;
		}

		_askedNotificationPermission = true;
		try
		{
			if (await Permissions.CheckStatusAsync<Permissions.PostNotifications>() != PermissionStatus.Granted)
			{
				await Permissions.RequestAsync<Permissions.PostNotifications>();
			}
		}
		catch (Exception)
		{
			// Zonder toestemming draait de foreground service gewoon, alleen zonder zichtbare melding.
		}
	}
}
