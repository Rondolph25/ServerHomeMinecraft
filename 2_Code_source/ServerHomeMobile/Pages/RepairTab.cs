using System.Collections.Concurrent;
using System.Text;
using ServerHomeMobile.Services;

namespace ServerHomeMobile.Pages;

// Répare un serveur Forge/NeoForge dont les fichiers de démarrage ou les bibliothèques manquent (monde et réglages conservés).
public sealed class RepairTab : TabView
{
    public override string Header => "Réparer";

    private const int MaxLogCharacters = 8000;

    private readonly Label result = Theme.Body();
    private readonly Label status = Theme.Hint();
    private readonly Label log = new Label { TextColor = Color.FromRgb(200, 230, 200), FontFamily = "monospace", FontSize = 11, LineBreakMode = LineBreakMode.CharacterWrap };
    private readonly Button analyze, repair;
    private readonly ConcurrentQueue<string> pending = new ConcurrentQueue<string>();
    private readonly StringBuilder buffer = new StringBuilder();
    private IDispatcherTimer? timer;
    private ServerRepairPlan? plan;
    private bool running;

    public RepairTab()
    {
        analyze = Theme.Action("Analyser le serveur", Theme.Accent, AnalyzeAsync);
        repair = Theme.Action("Réparer", Theme.Success, RepairAsync);
        repair.IsEnabled = false;
        Content = Stack(
            Theme.Card(new VerticalStackLayout
            {
                Spacing = 8,
                Children =
                {
                    Theme.Heading("Réparer le serveur"),
                    Theme.Hint("Si le serveur ne démarre pas parce que des fichiers Forge/NeoForge manquent (libraries, win/unix_args.txt, start.sh), l'installateur officiel est exécuté. Le monde, les mods, les configurations et les réglages de mémoire sont conservés."),
                    analyze,
                    result,
                    repair
                }
            }),
            Theme.Card(new VerticalStackLayout { Spacing = 8, Children = { status, new ScrollView { HeightRequest = 260, Content = log, BackgroundColor = Color.FromRgb(12, 16, 22), Padding = 8 } } }));
    }

    public override Task ActivateAsync()
    {
        timer ??= Dispatcher.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(300);
        timer.Tick -= OnTick;
        timer.Tick += OnTick;
        timer.Start();
        return Task.CompletedTask;
    }

    public override void Deactivate()
    {
        // Le suivi continue tant que la réparation tourne, même si l'utilisateur change d'onglet.
        if (!running) timer?.Stop();
    }

    // Appelé par la console : lance directement l'analyse en arrivant sur l'onglet.
    public async Task AnalyzeNowAsync() => await AnalyzeAsync();

    private void OnTick(object? sender, EventArgs e)
    {
        if (pending.IsEmpty) return;
        bool changed = false;
        while (pending.TryDequeue(out string? line))
        {
            buffer.AppendLine(line);
            changed = true;
            if (line.Length > 0 && !line.StartsWith(' ') && line.Length < 140) status.Text = line;
        }
        if (!changed) return;
        if (buffer.Length > MaxLogCharacters) buffer.Remove(0, buffer.Length - MaxLogCharacters);
        log.Text = buffer.ToString();
    }

    private async Task AnalyzeAsync()
    {
        if (running) return;
        string directory = Tools.Directory;
        status.Text = "Analyse…";
        plan = await Task.Run(() => ServerRepair.Inspect(Remote, directory));
        if (plan.CanRepair)
        {
            result.Text = ServerRepair.Explain(plan);
            status.Text = "";
        }
        else if (plan.HasProblem)
        {
            result.Text = "Des fichiers manquent (" + string.Join(", ", plan.Missing.Take(3)) + ") mais le chargeur de mods n'a pas pu être identifié : réparation automatique impossible.";
            status.Text = "";
        }
        else
        {
            result.Text = "Aucun problème de fichiers de démarrage détecté.";
            status.Text = "";
        }
        repair.IsEnabled = plan.CanRepair;
    }

    private async Task RepairAsync()
    {
        if (running || plan == null || !plan.CanRepair) return;
        await Owner.RequireStoppedAsync("réparer le serveur");
        if (!await Ui.Confirm(Owner, "Réparer", ServerRepair.Explain(plan) + "\n\nLancer la réparation ?")) return;

        ServerRepairPlan current = plan;
        string directory = Tools.Directory;
        running = true;
        repair.IsEnabled = analyze.IsEnabled = false;
        buffer.Clear();
        log.Text = "";
        status.Text = "Réparation de " + current.LoaderLabel + "…";
        try
        {
            await Task.Run(() => ServerRepair.Repair(Remote, directory, current, pending.Enqueue));
            await Task.Delay(400);
            OnTick(null, EventArgs.Empty);
            status.Text = "Réparation terminée. Vous pouvez démarrer le serveur.";
            plan = null;
            result.Text = "Serveur réparé.";
        }
        catch
        {
            await Task.Delay(400);
            OnTick(null, EventArgs.Empty);
            repair.IsEnabled = true;
            throw;
        }
        finally
        {
            running = false;
            analyze.IsEnabled = true;
        }
    }
}
