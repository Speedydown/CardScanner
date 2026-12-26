using CardScanner.App.ViewModels;

namespace CardScanner.App.Pages;

public partial class ResultPage : ContentPage
{
	public ResultPage(CardEditViewModel viewModel)
	{
		InitializeComponent();
		BindingContext = viewModel;
	}
}
