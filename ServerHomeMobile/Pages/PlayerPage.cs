using System.Text;
using ServerHomeMobile.Services;

namespace ServerHomeMobile.Pages;

public sealed class PlayerPage : ContentPage
{
    private readonly ServerPage owner;
    private readonly string player;
    private readonly VerticalStackLayout body = new VerticalStackLayout { Spacing = 12, Padding = 16 };

    public PlayerPage(ServerPage owner, string player)
    {
        this.owner = owner; this.player = player;
        Title = player;
        BackgroundColor = Theme.Background;
        Content = new ScrollView { Content = body };
        body.Children.Add(Theme.Hint("Chargement…"));
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await Ui.Guard(LoadAsync);
    }

    private async Task LoadAsync()
    {
        PlayerSheet sheet;
        try { sheet = await Task.Run(() => owner.Tools.LoadPlayer(player)); }
        catch (Exception ex)
        {
            body.Children.Clear();
            body.Children.Add(Theme.Title(player));
            body.Children.Add(new Label { Text = ex.Message, TextColor = Theme.Danger });
            return;
        }
        body.Children.Clear();
        body.Children.Add(Theme.Title(sheet.Name));
        string[] modes = { "Survie", "Créatif", "Aventure", "Spectateur" };
        var stats = new StringBuilder();
        if (sheet.Health.HasValue) stats.AppendLine("Vie : " + sheet.Health.Value.ToString("0.#") + " / 20");
        if (sheet.Food.HasValue) stats.AppendLine("Faim : " + sheet.Food + " / 20");
        if (sheet.XpLevel.HasValue) stats.AppendLine("Niveau d'expérience : " + sheet.XpLevel);
        if (sheet.GameMode.HasValue) stats.AppendLine("Mode : " + (sheet.GameMode >= 0 && sheet.GameMode < modes.Length ? modes[sheet.GameMode.Value] : sheet.GameMode.ToString()));
        if (sheet.Dimension != null) stats.AppendLine("Dimension : " + sheet.Dimension);
        if (sheet.Position != null) stats.AppendLine("Position : " + sheet.Position);
        stats.Append("UUID : " + sheet.Uuid);
        body.Children.Add(Theme.Card(new VerticalStackLayout { Children = { Theme.Heading("Fiche"), Theme.Body(stats.ToString()) } }));
        body.Children.Add(ItemsCard("Inventaire", sheet.Inventory, false));
        body.Children.Add(ItemsCard("Coffre de l'Ender", sheet.EnderChest, true));
    }

    private static View ItemsCard(string title, List<InventoryItem> items, bool ender)
    {
        var stack = new VerticalStackLayout { Spacing = 4 };
        stack.Children.Add(Theme.Heading(title + " (" + items.Count + ")"));
        if (items.Count == 0) stack.Children.Add(Theme.Hint("Vide"));
        foreach (InventoryItem item in items.OrderBy(i => i.Slot < 0 ? 1000 : i.Slot))
        {
            var row = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) } };
            row.Add(new VerticalStackLayout { Children = { Theme.Body(PlayerSheet.PrettyId(item.Id)), Theme.Hint(ender ? "Emplacement " + (item.Slot + 1) : PlayerSheet.SlotName(item.Slot)) } });
            row.Add(new Label { Text = "×" + item.Count, TextColor = Theme.Accent, FontAttributes = FontAttributes.Bold, VerticalOptions = LayoutOptions.Center }, 1);
            stack.Children.Add(row);
        }
        return Theme.Card(stack);
    }
}
