using ServerHomeMobile.Services;

namespace ServerHomeMobile.Pages;

public sealed class ModsTab : TabView
{
    public override string Header => "Mods";

    private readonly Label kindLabel = Theme.Hint();
    private readonly VerticalStackLayout files = new VerticalStackLayout { Spacing = 8 };
    private readonly VerticalStackLayout recommended = new VerticalStackLayout { Spacing = 8 };
    private readonly Label hint = Theme.Hint();

    public ModsTab()
    {
        Content = Stack(
            Theme.Card(new VerticalStackLayout { Spacing = 8, Children = { Theme.Heading("Extensions recommandées"), kindLabel, recommended, hint } }),
            Theme.Card(new VerticalStackLayout { Spacing = 8, Children = { Theme.Heading("Installés"), files } }));
    }

    public override async Task ActivateAsync()
    {
        ServerInfo info = await Owner.GetInfoAsync(true);
        kindLabel.Text = "Type détecté : " + info.Loader + (info.MinecraftVersion != null ? " · Minecraft " + info.MinecraftVersion : " · version inconnue (lancez le serveur une fois)");

        recommended.Children.Clear();
        foreach (RecommendedExtension ext in ServerTools.Recommended)
        {
            if (ext.ModsOnly && info.Loader == "paper") continue;
            if (ext.PluginsOnly && info.Loader != "paper") continue;
            if (ext.Slug == "spark" && info.Loader == "paper") continue; // déjà intégré à Paper
            RecommendedExtension captured = ext;
            var button = Theme.Action("Installer " + ext.Name, Theme.Success, () => InstallAsync(captured));
            button.AutomationId = "install:" + ext.Slug;
            recommended.Children.Add(new VerticalStackLayout { Spacing = 2, Children = { Theme.Hint(ext.Description), button } });
        }
        await ReloadFilesAsync(info);
    }

    private async Task ReloadFilesAsync(ServerInfo info)
    {
        string kind = info.Loader == "paper" ? "plugins" : info.Kind;
        List<ModFile> list = await Task.Run(() => Tools.ListMods(kind));
        files.Children.Clear();
        if (list.Count == 0) files.Children.Add(Theme.Hint("Aucun fichier dans « " + kind + " »."));
        foreach (ModFile file in list)
        {
            ModFile captured = file;
            var row = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) }, ColumnSpacing = 8 };
            row.Add(new VerticalStackLayout { Children = { Theme.Body(file.Name), Theme.Hint((file.Size / 1024.0).ToString("0") + " Ko") } });
            var del = Theme.Action("Supprimer", Theme.Danger, () => DeleteAsync(kind, captured, info));
            del.MinimumHeightRequest = 40; del.FontSize = 13;
            row.Add(del, 1);
            files.Children.Add(row);
        }
    }

    private async Task InstallAsync(RecommendedExtension ext)
    {
        await Owner.RequireStoppedAsync("installer " + ext.Name);
        ServerInfo info = await Owner.GetInfoAsync();
        hint.Text = "Installation de " + ext.Name + "…";
        string file = await Tools.InstallExtensionAsync(ext, info);
        hint.Text = file + " installé.";
        await ReloadFilesAsync(info);
    }

    private async Task DeleteAsync(string kind, ModFile file, ServerInfo info)
    {
        if (!await Ui.Confirm(Owner, "Supprimer", "Supprimer " + file.Name + " ?")) return;
        await Owner.RequireStoppedAsync("supprimer " + file.Name);
        await Task.Run(() => Tools.DeleteMod(kind, file.Name));
        await ReloadFilesAsync(info);
    }
}

public sealed class AntiCheatTab : TabView
{
    public override string Header => "Anti-triche";

    private readonly Label events = new Label { TextColor = Theme.Text, FontFamily = "monospace", FontSize = 11, LineBreakMode = LineBreakMode.CharacterWrap };
    private readonly Label hint = Theme.Hint();

    public AntiCheatTab()
    {
        var grim = Theme.Action("Installer GrimAC", Theme.Success, InstallGrimAsync);
        Button refresh = Theme.Action("Actualiser", Theme.Accent, ActivateAsync);
        Content = Stack(
            Theme.Card(new VerticalStackLayout
            {
                Spacing = 8,
                Children =
                {
                    Theme.Heading("Protection"),
                    Theme.Hint("GrimAC est l'anti-triche recommandé pour les serveurs Paper. Les alertes apparaissent dans le journal ci-dessous."),
                    grim, hint
                }
            }),
            Theme.Card(new VerticalStackLayout { Spacing = 8, Children = { Theme.Heading("Alertes récentes"), events, refresh } }));
    }

    public override async Task ActivateAsync()
    {
        List<string> lines = await Task.Run(() => Tools.ReadAntiCheatEvents(60));
        events.Text = lines.Count == 0 ? "Aucune alerte dans le journal." : string.Join("\n", lines);
    }

    private async Task InstallGrimAsync()
    {
        await Owner.RequireStoppedAsync("installer GrimAC");
        ServerInfo info = await Owner.GetInfoAsync(true);
        RecommendedExtension grim = ServerTools.Recommended.First(e => e.Slug == "grimac");
        hint.Text = "Installation de GrimAC…";
        string file = await Tools.InstallExtensionAsync(grim, info);
        hint.Text = file + " installé.";
    }
}
