namespace ServerHomeMobile;

// Même palette que UiTheme du logiciel Windows.
public static class Theme
{
    public static readonly Color Background = Color.FromRgb(23, 29, 40);
    public static readonly Color Surface = Color.FromRgb(34, 43, 58);
    public static readonly Color Accent = Color.FromRgb(56, 132, 232);
    public static readonly Color Success = Color.FromRgb(32, 140, 88);
    public static readonly Color Danger = Color.FromRgb(205, 66, 78);
    public static readonly Color Warning = Color.FromRgb(214, 150, 40);
    public static readonly Color Text = Color.FromRgb(236, 241, 249);
    public static readonly Color Muted = Color.FromRgb(150, 162, 182);
    public static readonly Color Border = Color.FromRgb(54, 68, 90);

    public static Label Title(string text) => new Label { Text = text, TextColor = Text, FontSize = 24, FontAttributes = FontAttributes.Bold };

    public static Label Heading(string text) => new Label { Text = text, TextColor = Text, FontSize = 18, FontAttributes = FontAttributes.Bold };

    public static Label Body(string text = "") => new Label { Text = text, TextColor = Text, FontSize = 15 };

    public static Label Hint(string text = "") => new Label { Text = text, TextColor = Muted, FontSize = 13 };

    public static Button Action(string text, Color? color = null, Func<Task>? onClick = null)
    {
        var button = new Button
        {
            Text = text,
            BackgroundColor = color ?? Accent,
            TextColor = Colors.White,
            FontAttributes = FontAttributes.Bold,
            FontSize = 15,
            CornerRadius = 10,
            MinimumHeightRequest = 48,
            Padding = new Thickness(14, 8)
        };
        if (onClick != null) button.Clicked += async (s, e) => await Ui.Guard(onClick);
        return button;
    }

    public static Entry Input(string placeholder, bool password = false, string text = "") => new Entry
    {
        Placeholder = placeholder,
        PlaceholderColor = Muted,
        TextColor = Text,
        Text = text,
        IsPassword = password,
        FontSize = 16,
        BackgroundColor = Background,
        MinimumHeightRequest = 48
    };

    public static Border Card(View content, double padding = 14) => new Border
    {
        BackgroundColor = Surface,
        Stroke = Border,
        StrokeThickness = 1,
        StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 12 },
        Padding = padding,
        Content = content
    };
}

public static class Ui
{
    // Exécute une action utilisateur et affiche l'erreur au lieu de planter l'application.
    public static async Task Guard(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex)
        {
            var page = Application.Current?.Windows.FirstOrDefault()?.Page;
            if (page != null) await page.DisplayAlertAsync("Erreur", ex.Message, "OK");
        }
    }

    public static async Task<bool> Confirm(Page page, string title, string message)
        => await page.DisplayAlertAsync(title, message, "Oui", "Non");
}
