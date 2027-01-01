using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ProjetInfo
{
    // Console réduite pour un compte Linux restreint : liste des serveurs, démarrer/arrêter, console et commandes.
    internal sealed class RestrictedConsoleForm : Form
    {
        private readonly ListBox servers = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false };
        private readonly Button start = new Button { Text = AppLanguage.Text("Start", "Démarrer"), AutoSize = true };
        private readonly Button stop = new Button { Text = AppLanguage.Text("Stop", "Arrêter"), AutoSize = true };
        private readonly Button refresh = new Button { Text = AppLanguage.Text("Refresh", "Actualiser"), AutoSize = true };
        private readonly Button disconnect = new Button { Text = AppLanguage.Text("Disconnect", "Se déconnecter"), AutoSize = true };
        private readonly Label status = new Label { Dock = DockStyle.Top, AutoSize = false, Height = 28, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(4, 0, 0, 0) };
        private readonly RichTextBox output = new RichTextBox { Dock = DockStyle.Fill, ReadOnly = true, BackColor = Color.FromArgb(24, 24, 24), ForeColor = Color.Gainsboro, Font = new Font("Consolas", 9.5f), DetectUrls = false, WordWrap = false };
        private readonly TextBox input = new TextBox { Dock = DockStyle.Fill };
        private readonly Button send = new Button { Text = AppLanguage.Text("Send", "Envoyer"), AutoSize = true, Dock = DockStyle.Right };
        private readonly Timer timer = new Timer { Interval = 3000 };
        private bool busy;
        private bool closing;
        private string lastOutput = string.Empty;
        private string shownServer;

        internal RestrictedConsoleForm()
        {
            Text = AppLanguage.Text("ServerHome — restricted account", "ServerHome — compte restreint");
            ClientSize = new Size(860, 560);
            MinimumSize = new Size(640, 420);
            StartPosition = FormStartPosition.CenterScreen;

            var left = new Panel { Dock = DockStyle.Left, Width = 230, Padding = new Padding(8) };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, WrapContents = true };
            foreach (var button in new[] { start, stop, refresh, disconnect }) buttons.Controls.Add(button);
            left.Controls.Add(servers);
            left.Controls.Add(new Label { Text = AppLanguage.Text("Servers", "Serveurs"), Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(0, 0, 0, 4) });
            left.Controls.Add(buttons);

            var inputRow = new Panel { Dock = DockStyle.Bottom, Height = 32, Padding = new Padding(0, 4, 0, 0) };
            inputRow.Controls.Add(input);
            inputRow.Controls.Add(send);

            Controls.Add(output);
            Controls.Add(inputRow);
            Controls.Add(status);
            Controls.Add(left);

            start.Click += async (sender, e) => await ActAsync(() => RestrictedAccess.Start(shownServer), AppLanguage.Text("Start requested.", "Démarrage demandé."));
            stop.Click += async (sender, e) => await ActAsync(() => RestrictedAccess.Stop(shownServer), AppLanguage.Text("Stop command sent.", "Commande d’arrêt envoyée."));
            refresh.Click += async (sender, e) => await LoadServersAsync();
            send.Click += async (sender, e) => await SendAsync();
            input.KeyDown += async (sender, e) =>
            {
                if (e.KeyCode != Keys.Enter) return;
                e.SuppressKeyPress = true;
                await SendAsync();
            };
            disconnect.Click += (sender, e) => Close();
            servers.SelectedIndexChanged += async (sender, e) =>
            {
                shownServer = servers.SelectedItem as string;
                lastOutput = string.Empty;
                output.Clear();
                UpdateButtons();
                await RefreshOutputAsync();
            };
            timer.Tick += async (sender, e) => await RefreshOutputAsync();
            FormClosing += (sender, e) => { closing = true; timer.Stop(); };
            Shown += async (sender, e) => { await LoadServersAsync(); timer.Start(); };
            UiTheme.Apply(this);
            output.BackColor = Color.FromArgb(24, 24, 24);
            output.ForeColor = Color.Gainsboro;
            UpdateButtons();
        }

        private void UpdateButtons()
        {
            bool selected = shownServer != null && !busy;
            start.Enabled = selected;
            stop.Enabled = selected;
            send.Enabled = selected;
            input.Enabled = shownServer != null;
            refresh.Enabled = !busy;
        }

        private async Task LoadServersAsync()
        {
            if (busy) return;
            busy = true;
            UpdateButtons();
            try
            {
                List<string> names = await Task.Run(() => RestrictedAccess.ListServers());
                if (closing || IsDisposed) return;
                string previous = shownServer;
                servers.Items.Clear();
                foreach (string name in names) servers.Items.Add(name);
                int index = previous == null ? -1 : names.IndexOf(previous);
                if (index < 0 && names.Count > 0) index = 0;
                status.Text = names.Count == 0 ? AppLanguage.Text("No server found on this account.", "Aucun serveur trouvé sur ce compte.") : string.Empty;
                if (index >= 0) servers.SelectedIndex = index;
            }
            catch (Exception ex)
            {
                if (!closing && !IsDisposed) status.Text = ex.Message;
            }
            finally
            {
                busy = false;
                if (!closing && !IsDisposed) UpdateButtons();
            }
        }

        private async Task ActAsync(Func<string> action, string success)
        {
            if (busy || shownServer == null) return;
            busy = true;
            UpdateButtons();
            try
            {
                string result = await Task.Run(action);
                if (closing || IsDisposed) return;
                status.Text = result == "EXTERNAL"
                    ? AppLanguage.Text("This server is running outside ServerHome: it cannot be controlled here.", "Ce serveur tourne en dehors de ServerHome : il ne peut pas être contrôlé ici.")
                    : result == "NO_SESSION" ? AppLanguage.Text("The server is not running.", "Le serveur n’est pas démarré.")
                    : result == "MANAGED" ? AppLanguage.Text("The server is already running.", "Le serveur est déjà démarré.") : success;
            }
            catch (Exception ex)
            {
                if (!closing && !IsDisposed) status.Text = ex.Message;
            }
            finally
            {
                busy = false;
                if (!closing && !IsDisposed) UpdateButtons();
            }
            await RefreshOutputAsync();
        }

        private async Task SendAsync()
        {
            string text = input.Text.Trim();
            if (text.Length == 0 || shownServer == null) return;
            input.Clear();
            await ActAsync(() => RestrictedAccess.Send(shownServer, text), AppLanguage.Text("Command sent.", "Commande envoyée."));
        }

        private bool refreshing;

        private async Task RefreshOutputAsync()
        {
            string server = shownServer;
            if (server == null || refreshing || closing) return;
            refreshing = true;
            try
            {
                string text = await Task.Run(() => RestrictedAccess.Capture(server));
                if (closing || IsDisposed || server != shownServer) return;
                string content = text ?? AppLanguage.Text("(the server is not running)", "(le serveur n’est pas démarré)");
                if (content == lastOutput) return;
                lastOutput = content;
                output.Text = content;
                output.SelectionStart = output.TextLength;
                output.ScrollToCaret();
            }
            catch (Exception ex)
            {
                if (!closing && !IsDisposed) status.Text = ex.Message;
            }
            finally { refreshing = false; }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) timer.Dispose();
            base.Dispose(disposing);
        }
    }
}
