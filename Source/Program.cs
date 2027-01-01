using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Renci.SshNet;

namespace ProjetInfo
{
    internal static class Program
    {
        private const bool RemoteOnly = false;

        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try
            {
                AppDataPaths.EnsureDirectories();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
            {
                MessageBox.Show("Could not prepare the application data folder next to the executable:\r\n" + AppDataPaths.Root + "\r\n\r\n" + ex.Message + "\r\n\r\nCheck that this folder is writable. Existing data has not been deleted.", "Application data", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            try { LocalPaths.MigrateLegacyServers(); }
            catch (Exception) { }

            try
            {
                AppLanguage.Load();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
            {
                MessageBox.Show("Could not load the language setting; English will be used.\r\nImpossible de charger la langue ; l'anglais sera utilisé.\r\n\r\n" + ex.Message, "Language / Langue", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }

            Application.Run(new FormeAccueil(RemoteOnly));
        }
    }

    internal static class AppDataPaths
    {
        internal static readonly string Root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ServerHomeData");
        internal static readonly string Temporary = Path.Combine(Root, "Temp");
        internal static readonly string WindowsServers = Path.Combine(Root, "Servers", "Windows");
        internal static readonly string UbuntuDownloads = Path.Combine(Root, "Servers", "Ubuntu");
        internal static readonly string Logs = Path.Combine(Root, "Logs");
        internal static readonly string Settings = Path.Combine(Root, "Settings");
        internal static readonly string SshKeys = Path.Combine(Root, "SSH");
        internal static readonly string UbuntuLogExports = Path.Combine(Logs, "Ubuntu");
        internal static readonly string WindowsLogExports = Path.Combine(Logs, "Windows");
        internal static readonly string ApplicationLogs = Path.Combine(Logs, "Application");
        internal static readonly string CurseForgeApiKey = Path.Combine(Settings, "curseforge-api-key.dat");

        internal static void EnsureDirectories()
        {
            Directory.CreateDirectory(WindowsServers);
            Directory.CreateDirectory(UbuntuDownloads);
            Directory.CreateDirectory(ApplicationLogs);
            Directory.CreateDirectory(UbuntuLogExports);
            Directory.CreateDirectory(WindowsLogExports);
            Directory.CreateDirectory(Settings);
            Directory.CreateDirectory(SshKeys);
            Directory.CreateDirectory(Temporary);
        }

        internal static void SaveCurseForgeApiKey(string apiKey)
        {
            Directory.CreateDirectory(Settings);
            if (string.IsNullOrWhiteSpace(apiKey))
            {
                if (File.Exists(CurseForgeApiKey))
                    File.Delete(CurseForgeApiKey);
                return;
            }

            byte[] clearData = System.Text.Encoding.UTF8.GetBytes(apiKey.Trim());
            try
            {
                // Lier la clé enregistrée au compte Windows courant plutôt que la stocker en clair.
                byte[] protectedData = Form_connection.ProtectForCurrentUser(clearData);
                File.WriteAllBytes(CurseForgeApiKey, protectedData);
            }
            finally
            {
                Array.Clear(clearData, 0, clearData.Length);
            }
        }

        internal static string LoadCurseForgeApiKey()
        {
            if (!File.Exists(CurseForgeApiKey))
                return string.Empty;

            byte[] protectedData = File.ReadAllBytes(CurseForgeApiKey);
            byte[] clearData = Form_connection.UnprotectForCurrentUser(protectedData);
            try
            {
                return System.Text.Encoding.UTF8.GetString(clearData);
            }
            finally
            {
                Array.Clear(clearData, 0, clearData.Length);
            }
        }

        internal static string SafeDirectoryName(string name)
        {
            char[] invalidCharacters = Path.GetInvalidFileNameChars();
            string safeName = new string((name ?? string.Empty).Select(character =>
                invalidCharacters.Contains(character) || character == '/' || character == '\\' || char.IsControl(character) ? '_' : character).ToArray()).Trim().TrimEnd('.');
            return string.IsNullOrWhiteSpace(safeName) || safeName == "." || safeName == ".." ? "server" : safeName;
        }
    }

    // Applies a consistent style to windows and their controls.
    internal static class UiTheme
    {
        private static readonly Color BackgroundColor = Color.FromArgb(23, 29, 40);
        private static readonly Color SurfaceColor = Color.FromArgb(34, 43, 58);
        private static readonly Color AccentColor = Color.FromArgb(56, 132, 232);
        private static readonly Color InstallColor = Color.FromArgb(32, 140, 88);
        private static readonly Color DangerColor = Color.FromArgb(205, 66, 78);
        private static readonly Color TextColor = Color.FromArgb(236, 241, 249);
        private static readonly Color MutedColor = Color.FromArgb(150, 162, 182);
        private static readonly Color BorderColor = Color.FromArgb(54, 68, 90);
        private static readonly ConditionalWeakTable<Control, object> styledControls = new ConditionalWeakTable<Control, object>();

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        private static extern int SetWindowTheme(IntPtr hwnd, string subAppName, string subIdList);
        internal static readonly object InstallationAction = new object();
        private static readonly Font BodyFont = new Font("Segoe UI", 9F, FontStyle.Regular);
        private static readonly Font ButtonFont = new Font("Segoe UI", 9F, FontStyle.Bold);
        private static readonly Font ConsoleFont = new Font("Consolas", 9F, FontStyle.Regular);

        // Styles a window while preserving terminal colors when requested.
        internal static void Apply(Form form, bool preserveTextColors = false)
        {
            form.BackColor = BackgroundColor;
            form.ForeColor = TextColor;
            form.Font = BodyFont;
            form.FormBorderStyle = FormBorderStyle.FixedSingle;
            form.MaximizeBox = false;
            form.StartPosition = FormStartPosition.CenterScreen;
            Icon icon = AppIcon;
            if (icon != null)
            {
                form.Icon = icon;
                form.ShowIcon = true;
            }
            DarkTitleBar(form);
            StyleControls(form.Controls, preserveTextColors);
        }

        // Barre de titre sombre (Windows 10 20H1+ / Windows 11) ; ignorée sur les systèmes plus anciens.
        private static void DarkTitleBar(Form form)
        {
            Action apply = () =>
            {
                if (!form.TopLevel || form.IsDisposed) return;
                try
                {
                    int on = 1;
                    DwmSetWindowAttribute(form.Handle, 20, ref on, sizeof(int));
                    int caption = BackgroundColor.R | (BackgroundColor.G << 8) | (BackgroundColor.B << 16);
                    DwmSetWindowAttribute(form.Handle, 35, ref caption, sizeof(int));
                    int text = TextColor.R | (TextColor.G << 8) | (TextColor.B << 16);
                    DwmSetWindowAttribute(form.Handle, 36, ref text, sizeof(int));
                }
                catch (Exception) { }
            };
            if (form.IsHandleCreated)
                apply();
            else
                form.HandleCreated += (sender, e) => apply();
        }

        private static void DarkScrollbars(Control control)
        {
            Action apply = () =>
            {
                try { SetWindowTheme(control.Handle, "DarkMode_Explorer", null); }
                catch (Exception) { }
            };
            if (control.IsHandleCreated)
                apply();
            else
                control.HandleCreated += (sender, e) => apply();
        }

        private static Color Mix(Color from, Color to, double amount)
        {
            return Color.FromArgb(
                (int)(from.R + (to.R - from.R) * amount),
                (int)(from.G + (to.G - from.G) * amount),
                (int)(from.B + (to.B - from.B) * amount));
        }

        private static GraphicsPath RoundedRectangle(Rectangle bounds, int radius)
        {
            int diameter = Math.Max(1, Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height)));
            var path = new GraphicsPath();
            path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
            path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
            path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
            path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
            path.CloseFigure();
            return path;
        }

        // Bouton plat aux coins arrondis, avec états survol / appui / désactivé ; la couleur de base est lue à chaque dessin.
        private static void StyleButton(Button button)
        {
            object marker;
            if (button.Image != null || button.BackgroundImage != null || styledControls.TryGetValue(button, out marker))
                return;
            styledControls.Add(button, new object());
            if (button.AutoSize)
            {
                button.Padding = new Padding(10, 4, 10, 4);
                button.MinimumSize = new Size(0, 34);
            }
            bool hover = false, pressed = false;
            button.MouseEnter += (sender, e) => { hover = true; button.Invalidate(); };
            button.MouseLeave += (sender, e) => { hover = false; pressed = false; button.Invalidate(); };
            button.MouseDown += (sender, e) => { pressed = true; button.Invalidate(); };
            button.MouseUp += (sender, e) => { pressed = false; button.Invalidate(); };
            button.Paint += (sender, e) =>
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Color parent = button.Parent != null ? button.Parent.BackColor : BackgroundColor;
                g.Clear(parent);
                Color fill = button.BackColor;
                Color text = button.ForeColor;
                if (!button.Enabled)
                {
                    fill = Mix(fill, parent, 0.6);
                    text = MutedColor;
                }
                else if (pressed)
                    fill = Mix(fill, Color.Black, 0.2);
                else if (hover)
                    fill = Mix(fill, Color.White, 0.14);
                var bounds = new Rectangle(0, 0, button.Width - 1, button.Height - 1);
                using (GraphicsPath path = RoundedRectangle(bounds, 7))
                using (var brush = new SolidBrush(fill))
                    g.FillPath(brush, path);
                if (button.Focused)
                {
                    var inner = new Rectangle(2, 2, button.Width - 5, button.Height - 5);
                    using (GraphicsPath path = RoundedRectangle(inner, 5))
                    using (var pen = new Pen(Color.FromArgb(150, Color.White)))
                        g.DrawPath(pen, path);
                }
                Rectangle textArea = new Rectangle(4, 2, Math.Max(1, button.Width - 8), Math.Max(1, button.Height - 4));
                TextFormatFlags flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.WordBreak;
                Font font = button.Font;
                bool ownsFont = false;
                // Le texte ne doit jamais être coupé : on réduit la police par pas de 0,5 pt (jusqu'à 8 pt) si nécessaire.
                while (font.Size > 8F && TextRenderer.MeasureText(g, button.Text, font, new Size(textArea.Width, 0), flags).Height > textArea.Height)
                {
                    Font smaller = new Font(font.FontFamily, font.Size - 0.5F, font.Style);
                    if (ownsFont)
                        font.Dispose();
                    font = smaller;
                    ownsFont = true;
                }
                TextRenderer.DrawText(g, button.Text, font, textArea, text, flags);
                if (ownsFont)
                    font.Dispose();
            };
        }

        // Onglets plats : fond sombre, onglet actif surligné par un filet d'accent.
        private static void StyleTabs(TabControl tabs)
        {
            object marker;
            if (styledControls.TryGetValue(tabs, out marker))
                return;
            styledControls.Add(tabs, new object());
            typeof(Control).GetMethod("SetStyle", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .Invoke(tabs, new object[] { ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true });
            tabs.Paint += (sender, e) =>
            {
                Graphics g = e.Graphics;
                g.Clear(BackgroundColor);
                int bottom = 0;
                for (int index = 0; index < tabs.TabCount; index++)
                {
                    Rectangle rect = tabs.GetTabRect(index);
                    bottom = Math.Max(bottom, rect.Bottom);
                    bool selected = index == tabs.SelectedIndex;
                    using (var brush = new SolidBrush(selected ? SurfaceColor : BackgroundColor))
                        g.FillRectangle(brush, rect);
                    if (selected)
                        using (var brush = new SolidBrush(AccentColor))
                            g.FillRectangle(brush, rect.Left, rect.Bottom - 3, rect.Width, 3);
                    TextRenderer.DrawText(g, tabs.TabPages[index].Text, selected ? ButtonFont : BodyFont, rect, selected ? TextColor : MutedColor,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                }
                using (var pen = new Pen(BorderColor))
                    g.DrawLine(pen, 0, bottom, tabs.Width, bottom);
            };
            tabs.SelectedIndexChanged += (sender, e) => tabs.Invalidate();
        }

        // Tableaux : en-têtes sombres, lignes fines, sélection d'accent. Les cellules restent claires (couleurs de ligne existantes).
        private static void StyleGrid(DataGridView grid)
        {
            grid.EnableHeadersVisualStyles = false;
            grid.BorderStyle = BorderStyle.None;
            grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
            grid.GridColor = Color.FromArgb(225, 230, 240);
            grid.BackgroundColor = SurfaceColor;
            grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(40, 54, 76);
            grid.ColumnHeadersDefaultCellStyle.ForeColor = TextColor;
            grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = Color.FromArgb(40, 54, 76);
            grid.ColumnHeadersDefaultCellStyle.SelectionForeColor = TextColor;
            grid.ColumnHeadersDefaultCellStyle.Font = ButtonFont;
            grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            grid.ColumnHeadersHeight = 32;
            grid.DefaultCellStyle.SelectionBackColor = AccentColor;
            grid.DefaultCellStyle.SelectionForeColor = Color.White;
            grid.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(244, 247, 252);
            grid.RowTemplate.Height = 26;
        }

        private static Icon appIcon;

        // Icône de l'application (ApplicationIcon du projet), partagée par toutes les fenêtres.
        internal static Icon AppIcon
        {
            get
            {
                if (appIcon == null)
                {
                    try { appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); }
                    catch (Exception) { }
                }
                return appIcon;
            }
        }

        private static void StyleControls(Control.ControlCollection controls, bool preserveTextColors)
        {
            foreach (Control control in controls)
            {
                if (control is Button button)
                {
                    button.FlatStyle = FlatStyle.Flat;
                    button.FlatAppearance.BorderSize = 0;
                    button.BackColor = button.Name == "btn_stop" || button.Name == "btn_kill" || button.Name == "btn_delete"
                        ? DangerColor
                        : button.Name == "btn_retour" || button.Name == "btn_selection_retour"
                            ? SurfaceColor
                            : ReferenceEquals(button.Tag, InstallationAction)
                                ? InstallColor
                                : AccentColor;
                    button.UseVisualStyleBackColor = false;
                    button.ForeColor = TextColor;
                    button.Font = ButtonFont;
                    button.TextAlign = ContentAlignment.MiddleCenter;
                    button.Cursor = Cursors.Hand;
                    StyleButton(button);
                }
                else if (control is LinkLabel link)
                {
                    link.Font = BodyFont;
                    link.LinkColor = Color.FromArgb(110, 168, 255);
                    link.ActiveLinkColor = Color.FromArgb(170, 205, 255);
                    link.VisitedLinkColor = Color.FromArgb(150, 140, 230);
                }
                else if (control is Label label)
                {
                    label.ForeColor = TextColor;
                    label.Font = BodyFont;
                }
                else if (control is TabControl tabControl)
                {
                    StyleTabs(tabControl);
                }
                else if (control is TabPage tabPage)
                {
                    tabPage.UseVisualStyleBackColor = false;
                    tabPage.BackColor = BackgroundColor;
                }
                else if (control is DataGridView grid)
                {
                    StyleGrid(grid);
                }
                else if (control is CheckBox checkBox)
                {
                    checkBox.ForeColor = TextColor;
                    checkBox.Font = BodyFont;
                }
                else if (control is TextBox textBox)
                {
                    textBox.Font = BodyFont;
                    textBox.BackColor = Color.FromArgb(245, 247, 250);
                    textBox.ForeColor = BackgroundColor;
                    textBox.TextAlign = HorizontalAlignment.Left;
                    textBox.BorderStyle = BorderStyle.FixedSingle;
                }
                else if (control is ListBox listBox)
                {
                    listBox.BackColor = SurfaceColor;
                    listBox.ForeColor = TextColor;
                    listBox.BorderStyle = BorderStyle.FixedSingle;
                    listBox.IntegralHeight = false;
                    DarkScrollbars(listBox);
                }
                else if (control is NumericUpDown numeric)
                {
                    numeric.BorderStyle = BorderStyle.FixedSingle;
                    numeric.Font = BodyFont;
                    numeric.BackColor = Color.FromArgb(245, 247, 250);
                    numeric.ForeColor = BackgroundColor;
                }
                else if (control is RichTextBox richTextBox && !preserveTextColors)
                {
                    richTextBox.BackColor = SurfaceColor;
                    richTextBox.ForeColor = TextColor;
                    richTextBox.Font = ConsoleFont;
                    richTextBox.BorderStyle = BorderStyle.FixedSingle;
                    DarkScrollbars(richTextBox);
                }
                else if (control is ComboBox comboBox)
                {
                    comboBox.FlatStyle = FlatStyle.Flat;
                    comboBox.Font = BodyFont;
                    comboBox.BackColor = Color.White;
                    comboBox.ForeColor = BackgroundColor;
                }

                if (control.HasChildren)
                    StyleControls(control.Controls, preserveTextColors);
            }
        }
    }

    internal sealed class InstallationProgressOverlay : Panel
    {
        private readonly Label title;
        private readonly Label status;
        private readonly ProgressBar progress;

        internal InstallationProgressOverlay()
        {
            Dock = DockStyle.Fill;
            BackColor = Color.FromArgb(24, 32, 45);
            Visible = false;
            TabStop = true;
            title = new Label
            {
                Text = AppLanguage.Text("Installation in progress — please wait", "Installation en cours — veuillez patienter"),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 14F, FontStyle.Bold),
                TextAlign = ContentAlignment.MiddleCenter
            };
            status = new Label { Text = AppLanguage.Text("Preparing...", "Préparation..."), ForeColor = Color.White, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleCenter };
            progress = new ProgressBar { Minimum = 0, Maximum = 100, Style = ProgressBarStyle.Marquee };
            Controls.Add(title);
            Controls.Add(status);
            Controls.Add(progress);
            Resize += (sender, e) => LayoutContent();
            LayoutContent();
        }

        internal void SetProgress(string message, int? percent = null)
        {
            status.Text = message;
            if (percent.HasValue)
                progress.Value = Math.Max(progress.Minimum, Math.Min(progress.Maximum, percent.Value));
            progress.Style = percent.HasValue && percent.Value > 0 ? ProgressBarStyle.Blocks : ProgressBarStyle.Marquee;
        }

        private void LayoutContent()
        {
            int width = Math.Max(0, ClientSize.Width - 80);
            int left = (ClientSize.Width - width) / 2;
            int top = Math.Max(0, (ClientSize.Height - 132) / 2);
            title.Location = new Point(left, top);
            title.Size = new Size(width, 34);
            status.Location = new Point(left, top + 44);
            status.Size = new Size(width, 52);
            progress.Location = new Point(left, top + 108);
            progress.Size = new Size(width, 22);
        }
    }

    internal sealed class FormeAccueil : Form
    {
        private readonly Panel pageHost = new Panel { Dock = DockStyle.Fill };
        private readonly Panel accueilPanel = new Panel { Dock = DockStyle.Fill };
        private readonly Stack<Form> pagesLocales = new Stack<Form>();
        private bool fermetureDemandee;

        public FormeAccueil(bool remoteOnly)
        {
            Text = AppLanguage.Text("ServerHome - Home", "ServerHome - Accueil");
            ClientSize = new Size(900, 640);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;

            var title = new Label
            {
                Text = AppLanguage.Text("Minecraft Server Manager", "Gestionnaire de serveurs Minecraft"),
                AutoSize = false,
                Dock = DockStyle.Fill,
                Font = new Font("Segoe UI", 22F, FontStyle.Bold),
                TextAlign = ContentAlignment.MiddleCenter
            };
            var remoteButton = new Button
            {
                Text = AppLanguage.Text("Remote Ubuntu Server\nManage via SSH", "Serveur Ubuntu distant\nGérer par SSH"),
                Dock = DockStyle.Fill,
                Margin = new Padding(24),
                Name = "btn_remote_mode"
            };
            var localButton = new Button
            {
                Text = AppLanguage.Text("Local Windows Server\nManage on this PC", "Serveur Windows local\nGérer sur ce PC"),
                Dock = DockStyle.Fill,
                Margin = new Padding(24),
                Name = "btn_local_mode"
            };
            var buttonLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Padding = new Padding(120, 90, 120, 90) };
            buttonLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            buttonLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            buttonLayout.Controls.Add(remoteButton, 0, 0);
            buttonLayout.Controls.Add(localButton, 1, 0);
            var homeLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new Padding(24) };
            homeLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 120));
            homeLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            homeLayout.Controls.Add(title, 0, 0);
            homeLayout.Controls.Add(buttonLayout, 0, 1);
            accueilPanel.Controls.Add(homeLayout);
            pageHost.Controls.Add(accueilPanel);
            Controls.Add(pageHost);

            Form_connection.ReturnedToModeSelection += () =>
            {
                if (!IsDisposed)
                {
                    if (remoteOnly)
                        Close();
                    else
                        Show();
                }
            };
            remoteButton.Click += (sender, e) =>
            {
                var connectionForm = new Form_connection();
                connectionForm.Show();
                Hide();
            };
            localButton.Click += (sender, e) =>
            {
                HostMode.EnterLocal();
                Form_connection.SetLocalConnected(true);
                var selection = new Form_selection();
                selection.Show();
                Hide();
            };
            FormClosing += FormeAccueil_FormClosing;
            UiTheme.Apply(this);
            if (remoteOnly)
                Shown += (sender, e) => remoteButton.PerformClick();
        }

        private void NaviguerVersPageLocale(Form page)
        {
            if (pagesLocales.Count > 0)
                pagesLocales.Peek().Hide();
            else
                accueilPanel.Hide();

            page.TopLevel = false;
            page.FormBorderStyle = FormBorderStyle.None;
            page.Dock = DockStyle.Fill;
            page.FormClosed += PageLocale_FormClosed;
            pagesLocales.Push(page);
            pageHost.Controls.Add(page);
            page.Show();
            page.BringToFront();
        }

        private void PageLocale_FormClosed(object sender, FormClosedEventArgs e)
        {
            var page = (Form)sender;
            pageHost.Controls.Remove(page);
            if (pagesLocales.Count > 0 && ReferenceEquals(pagesLocales.Peek(), page))
                pagesLocales.Pop();

            if (pagesLocales.Count > 0)
            {
                if (fermetureDemandee)
                    pagesLocales.Peek().Close();
                else
                {
                    pagesLocales.Peek().Show();
                    pagesLocales.Peek().BringToFront();
                }
            }
            else if (!IsDisposed)
            {
                accueilPanel.Show();
                accueilPanel.BringToFront();
                if (fermetureDemandee)
                    Close();
            }
        }

        private void FormeAccueil_FormClosing(object sender, FormClosingEventArgs e)
        {
            if (pagesLocales.Count == 0)
                return;

            e.Cancel = true;
            fermetureDemandee = true;
            pagesLocales.Peek().Close();
        }
    }

}
