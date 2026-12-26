using CardScanner.App.ViewModels;

namespace CardScanner.App.Pages;

public partial class QueuePage : ContentPage
{
	private readonly QueueViewModel _viewModel;

	public QueuePage(QueueViewModel viewModel)
	{
		InitializeComponent();
		BindingContext = _viewModel = viewModel;
	}

	protected override void OnAppearing()
	{
		base.OnAppearing();
		// Na scannen of bewerken staat er misschien iets nieuws in de wachtrij.
		_viewModel.RefreshCommand.Execute(null);
	}
}
