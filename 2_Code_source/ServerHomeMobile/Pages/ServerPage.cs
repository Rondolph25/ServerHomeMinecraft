using ServerHomeMobile.Services;

namespace ServerHomeMobile.Pages;

public abstract class TabView : ContentView
{
    public ServerPage Owner { get; set; } = null!;
    public virtual string Header => "";
    public virtual Task ActivateAsync() => Task.CompletedTask;
    public virtual void Deactivate() { }

    protected Remote Remote => Owner.Remote;
    protected ServerControl Control => Owner.Control;
    protected ServerTools Tools => Owner.Tools;

    protected static VerticalStackLayout Stack(params View[] children)
    {
        var stack = new VerticalStackLayout { Spacing = 12, Padding = new Thickness(0, 4) };
        foreach (View child in children) stack.Children.Add(child);
        return stack;
    }

    protected static Grid Row(params View[] buttons)
    {
        var grid = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        for (int i = 0; i < buttons.Length; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            grid.Add(buttons[i], i);
        }
        return grid;
    }

    protected Task<T> Background<T>(Func<T> work) => Task.Run(work);
}

public sealed class ServerPage : ContentPage
{
    public Remote Remote { get; }
    public ServerControl Control { get; }
    public ServerTools Tools { get; }
    public string ServerName { get; }
    public ServerInfo? Info { get; private set; }

    private readonly Label stateLabel = new Label { FontSize = 14, FontAttributes = FontAttributes.Bold, TextColor = Theme.Muted };
    private readonly ContentView host = new ContentView();
    private readonly HorizontalStackLayout tabBar = new HorizontalStackLayout { Spacing = 8 };
    private readonly List<(TabView Tab, Button Button)> tabs = new List<(TabView, Button)>();
    private readonly RepairTab repairTab = new RepairTab();
    private TabView? active;

    public ServerPage(string name)
    {
        Remote = Remote.Current ?? throw new InvalidOperationException("Non connecté.");
        ServerName = name;
        string directory = Remote.ServersRoot + "/" + name;
        Control = new ServerControl(Remote, directory);
        Tools = new ServerTools(Remote, directory);
        Title = name;
        BackgroundColor = Theme.Background;

        AddTab(new ConsoleTab());
        AddTab(new PlayersTab());
        AddTab(new ModsTab());
        AddTab(new AntiCheatTab());
        AddTab(new CoresTab());
        AddTab(new AdminTab());
        AddTab(new ModpackTab());
        AddTab(new DiagnosticTab());
        AddTab(repairTab);
        AddTab(new BedrockTab());
        AddTab(new PublicAccessTab());

        var header = new VerticalStackLayout
        {
            Padding = new Thickness(16, 12, 16, 4),
            Spacing = 6,
            Children = { Theme.Title(name), stateLabel, new ScrollView { Orientation = ScrollOrientation.Horizontal, HorizontalScrollBarVisibility = ScrollBarVisibility.Never, Content = tabBar } }
        };
        var body = new ScrollView { Content = host, Padding = new Thickness(16, 4, 16, 16) };
        var grid = new Grid { RowDefinitions = { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star) } };
        grid.Add(header, 0, 0);
        grid.Add(body, 0, 1);
        Content = grid;
    }

    private void AddTab(TabView tab)
    {
        tab.Owner = this;
        var button = new Button
        {
            Text = tab.Header,
            BackgroundColor = Theme.Surface,
            TextColor = Theme.Muted,
            CornerRadius = 18,
            FontAttributes = FontAttributes.Bold,
            MinimumHeightRequest = 40,
            Padding = new Thickness(16, 4),
            AutomationId = "tab:" + tab.Header
        };
        button.Clicked += async (s, e) => await Ui.Guard(() => ShowAsync(tab));
        tabs.Add((tab, button));
        tabBar.Children.Add(button);
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (active == null) await Ui.Guard(() => ShowAsync(tabs[0].Tab));
        else await Ui.Guard(() => active.ActivateAsync());
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        active?.Deactivate();
    }

    public async Task ShowAsync(TabView tab)
    {
        active?.Deactivate();
        active = tab;
        foreach (var item in tabs)
        {
            bool on = item.Tab == tab;
            item.Button.BackgroundColor = on ? Theme.Accent : Theme.Surface;
            item.Button.TextColor = on ? Colors.White : Theme.Muted;
        }
        host.Content = tab;
        await tab.ActivateAsync();
    }

    // Ouvre l'onglet de réparation et lance l'analyse (proposé par la console quand le serveur est incomplet).
    public async Task OpenRepairAsync()
    {
        await ShowAsync(repairTab);
        await repairTab.AnalyzeNowAsync();
    }

    public async Task<ServerInfo> GetInfoAsync(bool refresh = false)
    {
        if (Info == null || refresh) Info = await Task.Run(Tools.Detect);
        return Info;
    }

    public void SetState(ServerState state)
    {
        (stateLabel.Text, stateLabel.TextColor) = state switch
        {
            ServerState.Running => ("● En ligne", Theme.Success),
            ServerState.External => ("● En ligne (hors ServerHome)", Theme.Warning),
            ServerState.MissingTmux => ("● tmux manquant", Theme.Danger),
            _ => ("● Arrêté", Theme.Danger)
        };
    }

    // Les actions qui modifient des fichiers exigent un serveur arrêté, comme sur le logiciel Windows.
    public async Task RequireStoppedAsync(string action)
    {
        ServerState state = await Task.Run(Control.Status);
        SetState(state);
        if (state == ServerState.Running || state == ServerState.External)
            throw new InvalidOperationException("Arrêtez le serveur avant : " + action + ".");
    }
}
