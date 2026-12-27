using CardScanner.App.ViewModels;

namespace CardScanner.App;

public partial class App : Application
{
	private readonly AppShell _shell;
	private readonly ScanQueue _scanQueue;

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
		return new(_shell) { Title = "CardScanner" };
	}
}
