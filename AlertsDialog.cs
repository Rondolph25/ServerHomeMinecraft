using System;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ProjetInfo
{
    internal sealed class AlertsDialog : Form
    {
        private readonly CheckBox enabled = new CheckBox { Text = AppLanguage.Text("Enable alerts", "Activer les alertes"), AutoSize = true };
        private readonly TextBox url = new TextBox { Width = 520, UseSystemPasswordChar = true };
        private readonly CheckBox reveal = new CheckBox { Text = AppLanguage.Text("Show address", "Afficher l’adresse"), AutoSize = true };
        private readonly CheckBox onStart = new CheckBox { Text = AppLanguage.Text("Server started", "Serveur démarré"), AutoSize = true };
        private readonly CheckBox onStop = new CheckBox { Text = AppLanguage.Text("Server stopped normally", "Serveur arrêté normalement"), AutoSize = true };
        private readonly CheckBox onCrash = new CheckBox { Text = AppLanguage.Text("Server crashed (with diagnosis)", "Serveur planté (avec diagnostic)"), AutoSize = true };
        private readonly CheckBox onMemory = new CheckBox { Text = AppLanguage.Text("High machine memory", "Mémoire de la machine élevée"), AutoSize = true };
        private readonly CheckBox onCheat = new CheckBox { Text = AppLanguage.Text("Anti-cheat suspect", "Suspect de l’anti-triche"), AutoSize = true };
        private readonly CheckBox onBackup = new CheckBox { Text = AppLanguage.Text("Backup or restore done from ServerHome", "Sauvegarde ou restauration faite depuis ServerHome"), AutoSize = true };
        private readonly NumericUpDown memory = new NumericUpDown { Minimum = 50, Maximum = 99, Value = 90, Width = 70 };
        private readonly NumericUpDown cooldown = new NumericUpDown { Minimum = 1, Maximum = 1440, Value = 10, Width = 70 };
        private readonly Button save = new Button { Text = AppLanguage.Text("Save", "Enregistrer"), AutoSize = true };
        private readonly Button test = new Button { Text = AppLanguage.Text("Send a test message", "Envoyer un message de test"), AutoSize = true };
        private readonly Label result = new Label { AutoSize = true, MaximumSize = new Size(540, 0) };
        private bool busy;

        internal AlertsDialog()
        {
            Text = AppLanguage.Text("Alerts", "Alertes");
            ClientSize = new Size(600, 650);
            var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(16), AutoScroll = true };
            panel.Controls.Add(enabled);
            panel.Controls.Add(new Label { Text = AppLanguage.Text("Webhook address (Discord, Slack, Telegram \"https://api.telegram.org/bot<token>/sendMessage?chat_id=<id>\", or any address that accepts a JSON POST such as your future bot):", "Adresse du webhook (Discord, Slack, Telegram « https://api.telegram.org/bot<jeton>/sendMessage?chat_id=<id> », ou toute adresse acceptant un POST JSON comme votre futur bot) :"), AutoSize = true, MaximumSize = new Size(540, 0) });
            panel.Controls.Add(url);
            panel.Controls.Add(reveal);
            panel.Controls.Add(new Label { Text = AppLanguage.Text("Send an alert when:", "Envoyer une alerte quand :"), AutoSize = true, Margin = new Padding(3, 12, 3, 3) });
            foreach (var box in new[] { onStart, onStop, onCrash, onMemory, onCheat, onBackup }) panel.Controls.Add(box);
            var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            row.Controls.Add(new Label { Text = AppLanguage.Text("Memory threshold (%)", "Seuil de mémoire (%)"), AutoSize = true, Margin = new Padding(3, 6, 8, 3) });
            row.Controls.Add(memory);
            row.Controls.Add(new Label { Text = AppLanguage.Text("Pause between repeats (min)", "Pause entre deux répétitions (min)"), AutoSize = true, Margin = new Padding(18, 6, 8, 3) });
            row.Controls.Add(cooldown);
            panel.Controls.Add(row);
            panel.Controls.Add(new Label { Text = AppLanguage.Text("The address is stored encrypted for your Windows account. Alerts are sent only while ServerHome is open and connected; they do not work when the application is closed. The Discord, Slack and Telegram formats are used automatically; any other address receives {server, level, type, message, time} as JSON.", "L’adresse est enregistrée chiffrée pour votre compte Windows. Les alertes ne sont envoyées que lorsque ServerHome est ouvert et connecté ; elles ne fonctionnent pas application fermée. Le format Discord, Slack ou Telegram est utilisé automatiquement ; toute autre adresse reçoit {server, level, type, message, time} en JSON."), AutoSize = true, MaximumSize = new Size(540, 0), Margin = new Padding(3, 12, 3, 3) });
            var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            buttons.Controls.Add(save);
            buttons.Controls.Add(test);
            panel.Controls.Add(buttons);
            panel.Controls.Add(result);
            Controls.Add(panel);
            reveal.CheckedChanged += (sender, e) => url.UseSystemPasswordChar = !reveal.Checked;
            save.Click += (sender, e) => Save();
            test.Click += async (sender, e) => await TestAsync();
            FormClosing += (sender, e) => { if (busy) e.Cancel = true; };
            Load_();
            UiTheme.Apply(this);
        }

        private void Load_()
        {
            AlertSettings s = AlertCenter.Current;
            enabled.Checked = s.Enabled;
            url.Text = s.Url;
            onStart.Checked = s.OnStart; onStop.Checked = s.OnStop; onCrash.Checked = s.OnCrash;
            onMemory.Checked = s.OnMemory; onCheat.Checked = s.OnCheat; onBackup.Checked = s.OnBackup;

            memory.Value = Math.Max(memory.Minimum, Math.Min(memory.Maximum, s.MemoryPercent));
            cooldown.Value = Math.Max(cooldown.Minimum, Math.Min(cooldown.Maximum, s.CooldownMinutes));
        }

        private bool Save()
        {
            string address = url.Text.Trim();
            if (address.Length > 0 && !AlertPayload.IsValidUrl(address))
            {
                MessageBox.Show(this, AppLanguage.Text("Enter a valid address starting with https:// (or http://).", "Saisissez une adresse valide commençant par https:// (ou http://)."), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            if (enabled.Checked && address.Length == 0)
            {
                MessageBox.Show(this, AppLanguage.Text("Enter the webhook address before enabling alerts.", "Saisissez l’adresse du webhook avant d’activer les alertes."), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            try
            {
                var s = new AlertSettings
                {
                    Enabled = enabled.Checked, OnStart = onStart.Checked, OnStop = onStop.Checked, OnCrash = onCrash.Checked,
                    OnMemory = onMemory.Checked, OnCheat = onCheat.Checked, OnBackup = onBackup.Checked,

                    MemoryPercent = (int)memory.Value, CooldownMinutes = (int)cooldown.Value
                };
                s.Url = address;
                AlertCenter.Save(s);
                result.Text = AppLanguage.Text("Saved.", "Enregistré.");
                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, AppLanguage.Text("Could not save the alert settings: ", "Impossible d’enregistrer les alertes : ") + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
        }

        private async Task TestAsync()
        {
            string address = url.Text.Trim();
            if (!AlertPayload.IsValidUrl(address))
            {
                MessageBox.Show(this, AppLanguage.Text("Enter a valid address first.", "Saisissez d’abord une adresse valide."), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            busy = true; test.Enabled = false; save.Enabled = false;
            result.Text = AppLanguage.Text("Sending...", "Envoi...");
            try
            {
                var e = new AlertEvent { Server = "ServerHome", Type = "test", Level = "info", Message = AppLanguage.Text("Test message: alerts are working.", "Message de test : les alertes fonctionnent.") };
                var sent = await Task.Run(() => AlertCenter.Send(address, e));
                if (!IsDisposed) result.Text = (sent.Item1 ? AppLanguage.Text("Test delivered (", "Test livré (") : AppLanguage.Text("Test failed (", "Test échoué (")) + sent.Item2 + ")";
            }
            finally
            {
                busy = false;
                if (!IsDisposed) { test.Enabled = true; save.Enabled = true; }
            }
        }
    }
}
