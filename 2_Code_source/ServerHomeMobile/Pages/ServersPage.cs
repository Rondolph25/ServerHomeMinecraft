using ServerHomeMobile.Services;

namespace ServerHomeMobile.Pages;

public sealed class ServersPage : ContentPage
{
    private readonly VerticalStackLayout list = new VerticalStackLayout { Spacing = 10 };
    private readonly Label status = Theme.Hint();

    public ServersPage()
    {
        Title = "Mes serveurs";
        BackgroundColor = Theme.Background;
        Button create = Theme.Action("Créer un serveur Paper", Theme.Success, CreateAsync);
        create.AutomationId = "create";
        Button refresh = Theme.Action("Actualiser", Theme.Accent, LoadAsync);
        Button logout = Theme.Action("Déconnexion", Theme.Danger, async () => { Remote.Disconnect(); await Navigation.PopAsync(); });
        logout.AutomationId = "logout";

        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = 16,
                Spacing = 12,
                Children =
                {
                    Theme.Title("Mes serveurs"),
                    Theme.Hint(Remote.Current == null ? "" : Remote.Current.User + "@" + Remote.Current.Host),
                    status, list, create, refresh, logout
                }
            }
        };
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await Ui.Guard(LoadAsync);
    }

    // Le retour arrière ferme la session : le mot de passe n'est pas conservé au-delà de l'écran de serveurs.
    protected override bool OnBackButtonPressed()
    {
        Remote.Disconnect();
        return base.OnBackButtonPressed();
    }

    private async Task LoadAsync()
    {
        Remote remote = Remote.Current ?? throw new InvalidOperationException("Non connecté.");
        status.Text = "Chargement…";
        List<string> servers = await Task.Run(() => ServerTools.ListServers(remote));
        list.Children.Clear();
        foreach (string name in servers)
        {
            string captured = name;
            var row = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) }, ColumnSpacing = 8 };
            row.Add(new VerticalStackLayout { Children = { Theme.Heading(name), Theme.Hint(remote.ServersRoot + "/" + name) } });
            row.Add(new Label { Text = "›", TextColor = Theme.Muted, FontSize = 28, VerticalOptions = LayoutOptions.Center }, 1);
            var card = Theme.Card(row);
            card.AutomationId = "server:" + name;
            card.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(async () => await Ui.Guard(() => Navigation.PushAsync(new ServerPage(captured)))) });
            list.Children.Add(card);
        }
        status.Text = servers.Count == 0 ? "Aucun serveur. Créez-en un ci-dessous." : servers.Count + " serveur(s)";
    }

    private async Task CreateAsync()
    {
        Remote remote = Remote.Current ?? throw new InvalidOperationException("Non connecté.");
        string? name = await DisplayPromptAsync("Nouveau serveur", "Nom du serveur :", "Suivant", "Annuler", maxLength: 64);
        if (string.IsNullOrWhiteSpace(name)) return;
        name = name.Trim();
        if (!ServerTools.IsValidServerName(name)) { await DisplayAlertAsync("Nom invalide", "Utilisez des lettres, chiffres, espace, point, tiret ou underscore.", "OK"); return; }
        status.Text = "Recherche des versions de Paper…";
        List<string> versions = await ServerTools.PaperVersionsAsync();
        if (versions.Count == 0) throw new InvalidOperationException("Aucune version disponible.");
        string? version = await DisplayActionSheetAsync("Version de Minecraft", "Annuler", null, versions.ToArray());
        if (version == null || version == "Annuler") { status.Text = ""; return; }
        string? ram = await DisplayPromptAsync("Mémoire", "Mémoire maximale (Go) :", "Créer", "Annuler", initialValue: "4", keyboard: Keyboard.Numeric, maxLength: 2);
        if (!int.TryParse(ram, out int ramGb) || ramGb < 1) { status.Text = ""; return; }
        long total = await Task.Run(() => new ServerTools(remote, remote.ServersRoot).TotalRamMb());
        if (ramGb * 1024L > total - 1024) throw new InvalidOperationException("Mémoire demandée trop élevée : le serveur Ubuntu dispose de " + (total / 1024.0).ToString("0.0") + " Go.");
        if (!await Ui.Confirm(this, "Licence Minecraft", "En créant ce serveur, vous acceptez le CLUF de Minecraft (aka.ms/MinecraftEULA). Continuer ?")) { status.Text = ""; return; }

        if (!await Task.Run(() => new ServerTools(remote, remote.ServersRoot).JavaInstalled()))
        {
            if (!await Ui.Confirm(this, "Java manquant", "Java n'est pas installé sur le serveur. L'installer maintenant (sudo apt) ?")) { status.Text = ""; return; }
            status.Text = "Installation de Java…";
            await Task.Run(() => ServerTools.InstallJava(remote));
        }
        status.Text = "Téléchargement de Paper " + version + "…";
        await ServerTools.CreatePaperServerAsync(remote, name, version, ramGb);
        await LoadAsync();
        status.Text = "Serveur « " + name + " » créé.";
    }
}
