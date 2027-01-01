using System.Globalization;
using ServerHomeMobile.Services;

namespace ServerHomeMobile.Pages;

public sealed class CoresTab : TabView
{
    public override string Header => "Cœurs";

    private readonly VerticalStackLayout grid = new VerticalStackLayout { Spacing = 6 };
    private readonly Label summary = Theme.Hint();
    private readonly List<CheckBox> boxes = new List<CheckBox>();

    public CoresTab()
    {
        Content = Stack(
            Theme.Card(new VerticalStackLayout
            {
                Spacing = 8,
                Children =
                {
                    Theme.Heading("Répartition des cœurs"),
                    Theme.Hint("Choisissez les cœurs réservés à ce serveur. Vous ne pouvez pas dépasser le nombre de cœurs de la machine. Appliqué au prochain démarrage."),
                    grid, summary,
                    Row(Theme.Action("Enregistrer", Theme.Success, SaveAsync), Theme.Action("Tous", Theme.Accent, ResetAsync))
                }
            }));
    }

    public override async Task ActivateAsync()
    {
        (int count, string? cpus) = await Task.Run(() => (Tools.CoreCount(), Tools.ReadCpus()));
        var selected = Parse(cpus, count);
        grid.Children.Clear();
        boxes.Clear();
        for (int i = 0; i < count; i++)
        {
            var box = new CheckBox { IsChecked = selected.Count == 0 || selected.Contains(i), Color = Theme.Accent };
            box.AutomationId = "core:" + i;
            boxes.Add(box);
            var line = new HorizontalStackLayout { Spacing = 10, Children = { box, new Label { Text = "Cœur " + i, TextColor = Theme.Text, VerticalOptions = LayoutOptions.Center } } };
            grid.Children.Add(line);
        }
        summary.Text = count + " cœur(s) disponible(s). " + (cpus == null ? "Aucune restriction." : "Actuel : " + cpus);
    }

    private static HashSet<int> Parse(string? cpus, int count)
    {
        var set = new HashSet<int>();
        if (cpus == null) return set;
        foreach (string part in cpus.Split(','))
        {
            string[] range = part.Split('-');
            if (range.Length == 1 && int.TryParse(range[0], out int one) && one < count) set.Add(one);
            else if (range.Length == 2 && int.TryParse(range[0], out int a) && int.TryParse(range[1], out int b))
                for (int i = a; i <= b && i < count; i++) set.Add(i);
        }
        return set;
    }

    private async Task SaveAsync()
    {
        List<int> chosen = boxes.Select((b, i) => (b, i)).Where(x => x.b.IsChecked).Select(x => x.i).ToList();
        if (chosen.Count == 0) throw new InvalidOperationException("Sélectionnez au moins un cœur.");
        string? value = chosen.Count == boxes.Count ? null : string.Join(",", chosen.Select(i => i.ToString(CultureInfo.InvariantCulture)));
        await Task.Run(() => Tools.WriteCpus(value));
        await ActivateAsync();
    }

    private async Task ResetAsync()
    {
        await Task.Run(() => Tools.WriteCpus(null));
        await ActivateAsync();
    }
}

public sealed class AdminTab : TabView
{
    public override string Header => "Admin";

    private readonly Slider ram = new Slider { Minimum = 1, Maximum = 16, MinimumTrackColor = Theme.Accent };
    private readonly Label ramLabel = Theme.Body();
    private readonly VerticalStackLayout props = new VerticalStackLayout { Spacing = 6 };
    private readonly Dictionary<string, (Entry Entry, string Original)> fields = new Dictionary<string, (Entry, string)>();
    private readonly Label hint = Theme.Hint();
    private long totalMb;

    public AdminTab()
    {
        ram.ValueChanged += (s, e) => ramLabel.Text = "Mémoire maximale : " + ((int)Math.Round(e.NewValue)) + " Go";
        Content = Stack(
            Theme.Card(new VerticalStackLayout
            {
                Spacing = 8,
                Children =
                {
                    Theme.Heading("Mémoire"),
                    Theme.Hint("1 Go reste toujours libre pour Ubuntu. Le serveur doit être arrêté."),
                    ramLabel, ram, Theme.Action("Appliquer la mémoire", Theme.Success, SaveMemoryAsync)
                }
            }),
            Theme.Card(new VerticalStackLayout
            {
                Spacing = 8,
                Children = { Theme.Heading("server.properties"), props, Theme.Action("Enregistrer les réglages", Theme.Success, SavePropertiesAsync), hint }
            }));
    }

    public override async Task ActivateAsync()
    {
        var (mem, total, list) = await Task.Run(() => (Tools.ReadMemoryMb(), Tools.TotalRamMb(), Tools.ReadProperties()));
        totalMb = total;
        int maxGb = Math.Max(1, (int)((total - 1024) / 1024));
        ram.Maximum = Math.Max(2, maxGb);
        int current = mem.Xmx.HasValue ? (int)Math.Round(mem.Xmx.Value / 1024.0) : 2;
        ram.Value = Math.Clamp(current, 1, (int)ram.Maximum);
        ramLabel.Text = "Mémoire maximale : " + (int)ram.Value + " Go (machine : " + (total / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + " Go)";

        props.Children.Clear();
        fields.Clear();
        foreach (var pair in list)
        {
            var entry = Theme.Input(pair.Key, false, pair.Value);
            fields[pair.Key] = (entry, pair.Value);
            props.Children.Add(new VerticalStackLayout { Spacing = 0, Children = { Theme.Hint(pair.Key), entry } });
        }
        if (list.Count == 0) props.Children.Add(Theme.Hint("server.properties n'existe pas encore : lancez le serveur une fois."));
    }

    private async Task SaveMemoryAsync()
    {
        await Owner.RequireStoppedAsync("modifier la mémoire");
        int xmx = (int)Math.Round(ram.Value) * 1024;
        if (xmx > totalMb - 1024) throw new InvalidOperationException("Mémoire supérieure à la mémoire disponible (1 Go réservé à Ubuntu).");
        int xms = Math.Min(1024, xmx);
        await Task.Run(() => Tools.WriteMemoryMb(xms, xmx));
        hint.Text = "Mémoire enregistrée.";
    }

    private async Task SavePropertiesAsync()
    {
        await Owner.RequireStoppedAsync("modifier les réglages");
        var changes = fields.Where(f => (f.Value.Entry.Text ?? "") != f.Value.Original).ToDictionary(f => f.Key, f => f.Value.Entry.Text ?? "");
        if (changes.Count == 0) { hint.Text = "Aucun changement."; return; }
        await Task.Run(() => Tools.WriteProperties(changes));
        hint.Text = changes.Count + " réglage(s) enregistré(s).";
        await ActivateAsync();
    }
}

public sealed class ModpackTab : TabView
{
    public override string Header => "Modpack";

    private readonly Label info = Theme.Body();
    private readonly Label hint = Theme.Hint();

    public ModpackTab()
    {
        Content = Stack(Theme.Card(new VerticalStackLayout
        {
            Spacing = 8,
            Children =
            {
                Theme.Heading("Modpack"),
                info,
                Theme.Hint("L'installation et la mise à jour d'un modpack (CurseForge, Modrinth) se font depuis le logiciel Windows : la fiche ci-dessus est lue depuis le même enregistrement."),
                hint
            }
        }));
    }

    public override async Task ActivateAsync()
    {
        ServerInfo si = await Owner.GetInfoAsync(true);
        var record = await Task.Run(() => ServerTools.ReadRecord(Remote, Owner.ServerName));
        var lines = new List<string>
        {
            "Type de serveur : " + si.Loader,
            "Version de Minecraft : " + (si.MinecraftVersion ?? "inconnue")
        };
        if (record.HasValue)
        {
            if (record.Value.TryGetProperty("type", out var t)) lines.Add("Enregistrement : " + t.GetString());
            if (record.Value.TryGetProperty("modpack", out var mp) && mp.ValueKind == System.Text.Json.JsonValueKind.Object)
                foreach (var p in mp.EnumerateObject())
                    if (p.Value.ValueKind is System.Text.Json.JsonValueKind.String or System.Text.Json.JsonValueKind.Number)
                        lines.Add(p.Name + " : " + p.Value);
        }
        else lines.Add("Aucun enregistrement (serveur installé à la main).");
        int mods = (await Task.Run(() => Tools.ListMods("mods"))).Count;
        if (mods > 0) lines.Add("Mods installés : " + mods);
        info.Text = string.Join("\n", lines);
    }
}
