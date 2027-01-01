using System.Text.RegularExpressions;
using ServerHomeMobile.Services;

namespace ServerHomeMobile.Pages;

public sealed class PlayersTab : TabView
{
    public override string Header => "Joueurs";

    private readonly Entry name = Theme.Input("Pseudo du joueur");
    private readonly Label online = Theme.Body("—");
    private readonly Label lists = Theme.Body("");
    private readonly Label hint = Theme.Hint();

    public PlayersTab()
    {
        name.AutomationId = "player";
        Button refresh = Theme.Action("Actualiser", Theme.Accent, RefreshAsync); refresh.AutomationId = "refreshPlayers";
        Button info = Theme.Action("Fiche et inventaire", Theme.Accent, ShowInfoAsync); info.AutomationId = "playerInfo";

        Content = Stack(
            Theme.Card(new VerticalStackLayout { Spacing = 6, Children = { Theme.Heading("En ligne"), online, refresh } }),
            Theme.Card(new VerticalStackLayout
            {
                Spacing = 8,
                Children =
                {
                    Theme.Heading("Actions sur un joueur"), name, info,
                    Row(Cmd("Op", Theme.Success, "op"), Cmd("Deop", Theme.Warning, "deop")),
                    Row(Cmd("Expulser", Theme.Warning, "kick"), Cmd("Bannir", Theme.Danger, "ban"), Cmd("Gracier", Theme.Success, "pardon")),
                    Row(Cmd("Liste blanche +", Theme.Success, "whitelist add"), Cmd("Liste blanche −", Theme.Warning, "whitelist remove")),
                    hint
                }
            }),
            Theme.Card(new VerticalStackLayout { Spacing = 6, Children = { Theme.Heading("Listes"), lists } }));
    }

    private Button Cmd(string text, Color color, string command)
    {
        var b = Theme.Action(text, color, () => RunAsync(command));
        b.AutomationId = "cmd:" + command;
        return b;
    }

    public override async Task ActivateAsync() => await RefreshAsync();

    private string ValidName()
    {
        string n = name.Text?.Trim() ?? "";
        if (!ServerTools.PlayerName.IsMatch(n)) throw new ArgumentException("Pseudo invalide.");
        return n;
    }

    private async Task RunAsync(string command)
    {
        string player = ValidName();
        if (command == "ban" && !await Ui.Confirm(Owner, "Bannir", "Bannir " + player + " ?")) return;
        await Task.Run(() => Control.Send(command + " " + player));
        hint.Text = "Commande « " + command + " " + player + " » envoyée.";
        await Task.Delay(1500);
        await RefreshAsync();
    }

    private async Task ShowInfoAsync()
    {
        string player = ValidName();
        await Navigation.PushAsync(new PlayerPage(Owner, player));
    }

    private async Task RefreshAsync()
    {
        ServerState state = await Task.Run(Control.Status);
        Owner.SetState(state);
        if (state == ServerState.Running)
        {
            await Task.Run(() => Control.Send("list"));
            await Task.Delay(1300);
            string? output = await Task.Run(Control.Capture);
            online.Text = ParseOnline(output);
        }
        else online.Text = "Serveur arrêté.";

        var (ops, white, banned) = await Task.Run(() => (Tools.ReadList("ops.json"), Tools.ReadList("whitelist.json"), Tools.ReadList("banned-players.json")));
        lists.Text = "Opérateurs : " + Join(ops) + "\nListe blanche : " + Join(white) + "\nBannis : " + Join(banned);
    }

    private static string Join(List<string> names) => names.Count == 0 ? "aucun" : string.Join(", ", names);

    public static string ParseOnline(string? output)
    {
        if (output == null) return "Console indisponible.";
        Match last = Regex.Matches(output, @"There are (\d+) of a max of (\d+) players online:(.*)").Cast<Match>().LastOrDefault()!;
        if (last == null || !last.Success) return "Aucune réponse de la commande list.";
        string players = last.Groups[3].Value.Trim();
        return last.Groups[1].Value + " / " + last.Groups[2].Value + " joueur(s)" + (players.Length > 0 ? " : " + players : "");
    }
}
