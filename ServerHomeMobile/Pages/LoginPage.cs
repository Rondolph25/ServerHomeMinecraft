using ServerHomeMobile.Services;

namespace ServerHomeMobile.Pages;

public sealed class LoginPage : ContentPage
{
    private readonly Entry host = Theme.Input("Adresse IP ou nom d'hôte", false, Preferences.Default.Get("host", ""));
    private readonly Entry port = Theme.Input("Port SSH", false, Preferences.Default.Get("port", "22"));
    private readonly Entry user = Theme.Input("Utilisateur Ubuntu", false, Preferences.Default.Get("user", ""));
    private readonly Entry password = Theme.Input("Mot de passe", true);
    private readonly Button connect;
    private readonly ActivityIndicator busy = new ActivityIndicator { Color = Theme.Accent };
    private readonly Label status = Theme.Hint();

    public LoginPage()
    {
        Title = "ServerHome";
        BackgroundColor = Theme.Background;
        NavigationPage.SetHasNavigationBar(this, false);
        port.Keyboard = Keyboard.Numeric;
        host.Keyboard = Keyboard.Url;
        host.AutomationId = "host"; port.AutomationId = "port"; user.AutomationId = "user"; password.AutomationId = "password";
        connect = Theme.Action("Se connecter", Theme.Accent, ConnectAsync);
        connect.AutomationId = "connect";
        password.Completed += async (s, e) => await Ui.Guard(ConnectAsync);

        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = new Thickness(24, 48),
                Spacing = 14,
                Children =
                {
                    Theme.Title("ServerHome"),
                    Theme.Hint("Connexion à distance à votre serveur Ubuntu (SSH). Le mot de passe reste uniquement en mémoire."),
                    Theme.Card(new VerticalStackLayout { Spacing = 10, Children = { host, port, user, password, connect, busy, status } }, 16)
                }
            }
        };
    }

    private async Task ConnectAsync()
    {
        if (host.Text?.Trim().Length is null or 0 || user.Text?.Trim().Length is null or 0 || string.IsNullOrEmpty(password.Text))
        {
            status.TextColor = Theme.Danger; status.Text = "Renseignez l'adresse, l'utilisateur et le mot de passe.";
            return;
        }
        if (!int.TryParse(port.Text, out int portNumber) || portNumber is < 1 or > 65535)
        {
            status.TextColor = Theme.Danger; status.Text = "Port invalide.";
            return;
        }
        connect.IsEnabled = false; busy.IsRunning = true;
        status.TextColor = Theme.Muted; status.Text = "Connexion en cours…";
        try
        {
            await Remote.ConnectAsync(host.Text.Trim(), portNumber, user.Text.Trim(), password.Text);
            Preferences.Default.Set("host", host.Text.Trim());
            Preferences.Default.Set("port", portNumber.ToString());
            Preferences.Default.Set("user", user.Text.Trim());
            password.Text = "";
            status.Text = "";
            await Navigation.PushAsync(new ServersPage());
        }
        catch (Exception ex)
        {
            status.TextColor = Theme.Danger; status.Text = "Connexion impossible : " + ex.Message;
        }
        finally { connect.IsEnabled = true; busy.IsRunning = false; }
    }
}
