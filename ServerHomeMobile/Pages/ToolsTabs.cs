using ServerHomeMobile.Services;

namespace ServerHomeMobile.Pages;

// Analyse en lecture seule du dernier rapport de plantage et de la fin du journal.
public sealed class DiagnosticTab : TabView
{
    public override string Header => "Diagnostic";

    private readonly Label result = Theme.Body();
    private readonly Label detail = new Label { TextColor = Theme.Muted, FontFamily = "monospace", FontSize = 11, LineBreakMode = LineBreakMode.CharacterWrap };

    public DiagnosticTab()
    {
        Content = Stack(
            Theme.Card(new VerticalStackLayout
            {
                Spacing = 8,
                Children =
                {
                    Theme.Heading("Pourquoi le serveur a planté ?"),
                    Theme.Hint("Analyse le dernier rapport de crash-reports et la fin de logs/latest.log. Rien n'est modifié."),
                    Theme.Action("Analyser", Theme.Accent, AnalyzeAsync)
                }
            }),
            Theme.Card(new VerticalStackLayout { Spacing = 8, Children = { result, detail } }));
    }

    public override Task ActivateAsync() => Task.CompletedTask;

    private async Task AnalyzeAsync()
    {
        string dir = Tools.Directory;
        (string report, string name, string log) = await Task.Run(() =>
        {
            string file = Remote.Run("cd -- " + Sh.Q(dir) + " 2>/dev/null && ls -t crash-reports/crash-*.txt 2>/dev/null | head -n 1; true").Trim();
            string text = file.Length == 0 ? "" : Remote.Run("head -c 300000 -- " + Sh.Q(dir + "/" + file) + "; true");
            return (text, file, Tools.ReadLog(400));
        });

        CrashDiagnosis d = CrashAnalyzer.Analyze(report, log);
        if (!d.Found)
        {
            result.Text = name.Length == 0 ? "Aucun rapport de plantage et rien de suspect dans le journal." : "Aucune cause claire trouvée dans " + name + ".";
            detail.Text = "";
            return;
        }
        var lines = new List<string> { d.Summary, "", "Conseil : " + d.Advice };
        if (d.MissingMods.Count > 0) lines.Add("Manquants : " + string.Join(", ", d.MissingMods));
        if (d.SuspectMods.Count > 0) lines.Add("Suspects : " + string.Join(", ", d.SuspectMods));
        if (name.Length > 0) lines.Add("Source : " + name);
        result.Text = string.Join("\n", lines);
        detail.Text = d.Detail;
    }
}

// Aide à l'accès public : état du port, IP publique, pare-feu ; lecture seule.
public sealed class PublicAccessTab : TabView
{
    public override string Header => "Accès public";

    private readonly Label report = Theme.Body();
    private readonly Label commands = new Label { TextColor = Theme.Text, FontFamily = "monospace", FontSize = 12 };

    public PublicAccessTab()
    {
        Content = Stack(
            Theme.Card(new VerticalStackLayout
            {
                Spacing = 8,
                Children =
                {
                    Theme.Heading("Accès public"),
                    Theme.Hint("Vérifie ce que les joueurs peuvent atteindre depuis Internet. Rien n'est modifié sur le serveur, ni dans votre box ou votre DNS."),
                    Theme.Action("Vérifier", Theme.Accent, InspectAsync)
                }
            }),
            Theme.Card(new VerticalStackLayout { Spacing = 8, Children = { report, Theme.Hint("Commandes de pare-feu à lancer vous-même si besoin :"), commands } }));
    }

    public override Task ActivateAsync() => Task.CompletedTask;

    private async Task InspectAsync()
    {
        report.Text = "Analyse en cours…";
        PublicAccessReport r = await Task.Run(() => PublicAccess.Inspect(Remote, Tools.Directory));
        r.Reachable = await PublicAccess.CheckReachableAsync(r.PublicIp, r.Port, 5000);
        report.Text = PublicAccess.BuildReport(r);
        commands.Text = PublicAccess.FirewallCommands(r.Port, r.BedrockPort);
    }
}

// Jeu Bedrock (mobile, console, Windows) via Geyser + Floodgate, depuis le site officiel GeyserMC.
public sealed class BedrockTab : TabView
{
    public override string Header => "Bedrock";

    private readonly Label state = Theme.Body();
    private readonly Label hint = Theme.Hint();

    public BedrockTab()
    {
        Content = Stack(
            Theme.Card(new VerticalStackLayout
            {
                Spacing = 8,
                Children =
                {
                    Theme.Heading("Jeu Bedrock (crossplay)"),
                    Theme.Hint("Geyser + Floodgate, serveurs Paper/Spigot uniquement. Les fichiers sont téléchargés depuis GeyserMC et vérifiés (SHA-256). Le port UDP 19132 doit être ouvert."),
                    state,
                    Theme.Action("Installer Geyser", Theme.Success, () => InstallAsync("geyser")),
                    Theme.Action("Installer Floodgate", Theme.Success, () => InstallAsync("floodgate")),
                    Theme.Action("Activer l'authentification Floodgate", Theme.Accent, UseFloodgateAsync),
                    hint
                }
            }));
    }

    public override async Task ActivateAsync()
    {
        ServerInfo info = await Owner.GetInfoAsync(true);
        if (info.Loader != "paper") { state.Text = "Ce serveur n'est pas un serveur Paper/Spigot : Bedrock n'est pas disponible."; return; }
        BedrockState s = await Task.Run(() => Bedrock.Inspect(Remote, info.Directory));
        state.Text = "Geyser : " + (s.Geyser ? "installé" : "absent") + "\nFloodgate : " + (s.Floodgate ? "installé" : "absent")
            + (s.GeyserConfigFound ? "\nauth-type : " + (s.AuthType ?? "?") + " · port UDP " + s.Port : "");
    }

    private async Task InstallAsync(string project)
    {
        await Owner.RequireStoppedAsync("installer " + project);
        ServerInfo info = await Owner.GetInfoAsync(true);
        string plugin = Bedrock.Components.First(c => c.Project == project).PluginName;
        hint.Text = "Installation de " + plugin + "…";
        hint.Text = await Bedrock.InstallAsync(Remote, info, project, plugin) + " installé. Démarrez le serveur une fois pour créer la configuration de Geyser.";
        await ActivateAsync();
    }

    private async Task UseFloodgateAsync()
    {
        await Owner.RequireStoppedAsync("modifier la configuration de Geyser");
        ServerInfo info = await Owner.GetInfoAsync();
        bool changed = await Task.Run(() => Bedrock.UseFloodgateAuth(Remote, info.Directory));
        hint.Text = changed ? "auth-type = floodgate (sauvegarde : config.yml.serverhome-bak)." : "Déjà configuré sur Floodgate.";
        await ActivateAsync();
    }
}
