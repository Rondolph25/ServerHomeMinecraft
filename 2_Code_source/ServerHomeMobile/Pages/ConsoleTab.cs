using ServerHomeMobile.Services;

namespace ServerHomeMobile.Pages;

public sealed class ConsoleTab : TabView
{
    public override string Header => "Console";

    private readonly Label log = new Label { TextColor = Color.FromRgb(200, 230, 200), FontFamily = "monospace", FontSize = 11, LineBreakMode = LineBreakMode.CharacterWrap, AutomationId = "log" };
    private readonly ScrollView logScroll;
    private readonly Entry command = Theme.Input("Commande (sans /)");
    private readonly Label hint = Theme.Hint();
    private readonly Button start, stop, restart, kill, installTmux;
    private IDispatcherTimer? timer;
    private bool refreshing;

    public ConsoleTab()
    {
        start = Theme.Action("Démarrer", Theme.Success, StartAsync); start.AutomationId = "start";
        stop = Theme.Action("Arrêter", Theme.Warning, StopAsync); stop.AutomationId = "stop";
        restart = Theme.Action("Redémarrer", Theme.Accent, RestartAsync); restart.AutomationId = "restart";
        kill = Theme.Action("Forcer l'arrêt", Theme.Danger, KillAsync); kill.AutomationId = "kill";
        installTmux = Theme.Action("Installer tmux (sudo)", Theme.Accent, InstallTmuxAsync);
        installTmux.IsVisible = false;
        command.AutomationId = "command";
        command.Completed += async (s, e) => await Ui.Guard(SendAsync);
        Button send = Theme.Action("Envoyer", Theme.Accent, SendAsync); send.AutomationId = "send";

        logScroll = new ScrollView { HeightRequest = 340, Content = log, BackgroundColor = Color.FromRgb(12, 16, 22), Padding = 8 };
        var inputRow = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) }, ColumnSpacing = 8 };
        inputRow.Add(command);
        inputRow.Add(send, 1);

        Content = Stack(Row(start, stop), Row(restart, kill), installTmux, hint, logScroll, inputRow);
    }

    public override async Task ActivateAsync()
    {
        await RefreshAsync();
        timer ??= Dispatcher.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(2);
        timer.Tick -= OnTick;
        timer.Tick += OnTick;
        timer.Start();
    }

    public override void Deactivate() => timer?.Stop();

    private async void OnTick(object? sender, EventArgs e)
    {
        try { await RefreshAsync(); }
        catch (Exception ex) { hint.Text = "Connexion : " + ex.Message; }
    }

    private async Task RefreshAsync()
    {
        if (refreshing) return;
        refreshing = true;
        try
        {
            (ServerState state, string? output) = await Task.Run(() =>
            {
                ServerState s = Control.Status();
                return (s, s == ServerState.Running ? Control.Capture() : null);
            });
            Owner.SetState(state);
            installTmux.IsVisible = state == ServerState.MissingTmux;
            bool running = state == ServerState.Running;
            stop.IsEnabled = restart.IsEnabled = kill.IsEnabled = running;
            start.IsEnabled = state == ServerState.Stopped;
            if (running && output != null)
            {
                string text = System.Text.RegularExpressions.Regex.Replace(output, "\u001b\\[[0-9;]*[A-Za-z]", "").TrimEnd();
                if (text != log.Text) { log.Text = text; await logScroll.ScrollToAsync(log, ScrollToPosition.End, false); }
                hint.Text = "";
            }
            else if (state == ServerState.External) hint.Text = "Ce serveur tourne hors de ServerHome : la console n'est pas accessible.";
            else if (state == ServerState.Stopped) hint.Text = log.Text?.Length > 0 ? "Serveur arrêté." : "Serveur arrêté. Appuyez sur Démarrer.";
        }
        finally { refreshing = false; }
    }

    private async Task StartAsync()
    {
        // Serveur Forge/NeoForge incomplet (lanceur ou bibliothèques absents) : on propose la réparation au lieu d'un démarrage voué à l'échec.
        ServerRepairPlan? plan = await Task.Run(() =>
        {
            try { return ServerRepair.Inspect(Remote, Control.Directory); }
            catch { return null; }
        });
        if (plan != null && plan.CanRepair)
        {
            if (await Ui.Confirm(Owner, "Serveur incomplet", ServerRepair.Explain(plan) + "\n\nOuvrir l'onglet Réparer ?")) await Owner.OpenRepairAsync();
            return;
        }
        if (!await Task.Run(Control.HasLauncher)) throw new InvalidOperationException("Aucun script start.sh ou run.sh dans ce serveur.");
        await Task.Run(Control.Start);
        log.Text = "";
        await RefreshAsync();
    }

    private async Task StopAsync()
    {
        if (!await Ui.Confirm(Owner, "Arrêter", "Envoyer la commande stop au serveur ?")) return;
        await Task.Run(() => Control.Send("stop"));
        hint.Text = "Arrêt en cours…";
    }

    private async Task RestartAsync()
    {
        if (!await Ui.Confirm(Owner, "Redémarrer", "Arrêter puis relancer le serveur ?")) return;
        await Task.Run(() => Control.Send("stop"));
        hint.Text = "Arrêt en cours…";
        if (!await Control.WaitForStopAsync(TimeSpan.FromSeconds(120))) throw new InvalidOperationException("Le serveur ne s'est pas arrêté dans les 2 minutes. Utilisez « Forcer l'arrêt ».");
        await Task.Run(Control.Start);
        await RefreshAsync();
    }

    private async Task KillAsync()
    {
        if (!await Ui.Confirm(Owner, "Forcer l'arrêt", "Le monde peut perdre les dernières modifications non sauvegardées. Tuer le processus Java ?")) return;
        await Task.Run(Control.ForceStop);
        await RefreshAsync();
    }

    private async Task InstallTmuxAsync()
    {
        if (!await Ui.Confirm(Owner, "tmux", "Installer tmux avec sudo (apt) ?")) return;
        hint.Text = "Installation de tmux…";
        await Task.Run(Control.InstallTmux);
        await RefreshAsync();
    }

    private async Task SendAsync()
    {
        string text = command.Text?.Trim() ?? "";
        if (text.Length == 0) return;
        if (text.StartsWith('/')) text = text.Substring(1);
        await Task.Run(() => Control.Send(text));
        command.Text = "";
        await RefreshAsync();
    }
}
