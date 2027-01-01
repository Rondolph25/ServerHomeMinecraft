using Microsoft.Extensions.DependencyInjection;

namespace ServerHomeMobile;

public partial class App : Application
{
	public App()
	{
		InitializeComponent();
	}

	protected override Window CreateWindow(IActivationState? activationState)
	{
		return new Window(new NavigationPage(new Pages.LoginPage())
		{
			BarBackgroundColor = Theme.Surface,
			BarTextColor = Theme.Text
		});
	}
}