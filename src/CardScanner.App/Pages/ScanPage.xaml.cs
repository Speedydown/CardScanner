using CardScanner.App.ViewModels;

namespace CardScanner.App.Pages;

public partial class ScanPage : ContentPage
{
	public ScanPage(ScanViewModel viewModel)
	{
		InitializeComponent();
		BindingContext = viewModel;
	}
}
