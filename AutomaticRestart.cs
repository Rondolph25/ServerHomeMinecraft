using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Renci.SshNet;

namespace ProjetInfo
{
    internal sealed class ScheduledRestartDialog : Form
    {
        private readonly ScheduledRestart schedule;
        private readonly CheckBox enabled = new CheckBox { Text = AppLanguage.Text("Enable automatic restart", "Activer le redémarrage automatique"), AutoSize = true };
        private readonly NumericUpDown interval = new NumericUpDown { Minimum = 1, Maximum = 525600, Value = 6, Width = 90 };
        private readonly ComboBox unit = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110 };
        private readonly Label info = new Label { AutoSize = true, MaximumSize = new Size(540, 0) };
        private readonly Button save = new Button { Text = AppLanguage.Text("Save schedule", "Enregistrer la planification"), AutoSize = true };
        private bool busy;
        private bool loaded;

        internal ScheduledRestartDialog(string directory)
        {
            schedule = new ScheduledRestart(directory);
            Text = AppLanguage.Text("Automatic restart", "Redémarrage automatique");
            ClientSize = new Size(590, 350);
            var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(16), AutoScroll = true };
            panel.Controls.Add(new Label { Text = AppLanguage.Text("Automatic restart for this Ubuntu server", "Redémarrage automatique de ce serveur Ubuntu"), AutoSize = true });
            panel.Controls.Add(enabled);
            var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            row.Controls.Add(new Label { Text = AppLanguage.Text("Restart every", "Redémarrer toutes les"), AutoSize = true, Margin = new Padding(3, 8, 8, 3) });
            row.Controls.Add(interval);
            unit.Items.AddRange(new object[] { AppLanguage.Text("Minutes", "Minutes"), AppLanguage.Text("Hours", "Heures"), AppLanguage.Text("Days", "Jours") });
            unit.SelectedIndex = 1;
            row.Controls.Add(unit);
            panel.Controls.Add(row);
            panel.Controls.Add(new Label { Text = AppLanguage.Text("The interval starts when you save. Runs on Ubuntu even when ServerHome is closed. Only a running ServerHome-managed session is restarted; stopped or external servers are skipped. The server is never force-stopped.", "L’intervalle commence à l’enregistrement. Fonctionne sur Ubuntu même lorsque ServerHome est fermé. Seule une session active gérée par ServerHome est redémarrée ; les serveurs arrêtés ou externes sont ignorés. Le serveur n’est jamais arrêté de force."), AutoSize = true, MaximumSize = new Size(540, 0) });
            info.Text = AppLanguage.Text("Loading schedule...", "Chargement de la planification...");
            panel.Controls.Add(info);
            panel.Controls.Add(save);
            Controls.Add(panel);
            save.Click += async (sender, e) => await SaveAsync();
            Shown += async (sender, e) => await LoadAsync();
            FormClosing += (sender, e) => { if (busy) e.Cancel = true; };
            UiTheme.Apply(this);
        }

        private void SetBusy(bool value)
        {
            busy = value;
            enabled.Enabled = !value && loaded;
            interval.Enabled = !value && loaded;
            unit.Enabled = !value && loaded;
            save.Enabled = !value && loaded;
        }

        private async Task LoadAsync()
        {
            SetBusy(true);
            try
            {
                var result = await Task.Run(() => schedule.Read());
                enabled.Checked = result.Item1;
                int minutes = result.Item2;
                if (minutes > 0)
                {
                    if (minutes % 1440 == 0) { unit.SelectedIndex = 2; interval.Value = minutes / 1440; }
                    else if (minutes % 60 == 0) { unit.SelectedIndex = 1; interval.Value = minutes / 60; }
                    else { unit.SelectedIndex = 0; interval.Value = minutes; }
                }
                info.Text = result.Item3;
                loaded = true;
            }
            catch (Exception ex)
            {
                info.Text = AppLanguage.Text("Schedule unavailable. Close and reopen this window after fixing the error.", "Planification indisponible. Corrigez l’erreur puis rouvrez cette fenêtre.");
                MessageBox.Show(this, AppLanguage.Text("Could not read the schedule: ", "Impossible de lire la planification : ") + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally { SetBusy(false); }
        }

        private async Task SaveAsync()
        {
            int multiplier = unit.SelectedIndex == 2 ? 1440 : unit.SelectedIndex == 1 ? 60 : 1;
            long minutes = (long)interval.Value * multiplier;
            if (minutes < 1 || minutes > 525600)
            {
                MessageBox.Show(this, AppLanguage.Text("Choose an interval between 1 minute and 365 days.", "Choisissez un intervalle entre 1 minute et 365 jours."), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            SetBusy(true);
            try
            {
                bool active = enabled.Checked;
                await Task.Run(() => schedule.Save(active, (int)minutes));
                var result = await Task.Run(() => schedule.Read());
                if (result.Item1 != active || result.Item2 != (int)minutes)
                    throw new IOException(AppLanguage.Text("Saved schedule could not be verified.", "Impossible de vérifier la planification enregistrée."));
                info.Text = result.Item3;
                MessageBox.Show(this, active ? AppLanguage.Text("Automatic restart enabled.", "Redémarrage automatique activé.") : AppLanguage.Text("Automatic restart disabled.", "Redémarrage automatique désactivé."), Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                loaded = false;
                info.Text = AppLanguage.Text("Schedule could not be confirmed; reopen this window to check its current state.", "Planification non confirmée ; rouvrez cette fenêtre pour vérifier son état.");
                MessageBox.Show(this, AppLanguage.Text("Could not save the schedule: ", "Impossible d’enregistrer la planification : ") + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally { SetBusy(false); }
        }
    }

    internal sealed class ScheduledRestart
    {
        private readonly string script;
        private static string Quote(string value) => "'" + value.Replace("'", "'\\''") + "'";

        internal ScheduledRestart(string directory)
        {
            string id;
            using (var sha = SHA256.Create())
                id = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(directory))).Replace("-", "").ToLowerInvariant();
            // Le script embarqué est personnalisé par serveur avant son exécution sur Ubuntu.
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("ServerHome.ScheduledRestart.sh"))
            {
                if (stream == null) throw new InvalidOperationException(AppLanguage.Text("The scheduler script is missing from the application.", "Le script de planification est absent de l’application."));
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    string template = reader.ReadToEnd().Replace("\r\n", "\n");
                    script = System.Text.RegularExpressions.Regex.Replace(template, @"__ID__|__DIRECTORY__|__SESSION_NAME__|__SESSION__|__TARGET__", match =>
                    {
                        switch (match.Value)
                        {
                            case "__ID__": return id;
                            case "__DIRECTORY__": return Quote(directory);
                            case "__SESSION_NAME__": return Quote("serverhome_" + id);
                            case "__SESSION__": return Quote("=serverhome_" + id);
                            case "__TARGET__": return Quote("=serverhome_" + id + ":0.0");
                            default: throw new InvalidOperationException(AppLanguage.Text("Unexpected scheduler template parameter.", "Paramètre inattendu dans le modèle de planification."));
                        }
                    });
                }
            }
        }

        private string Execute(string action, int minutes = 0)
        {
            string encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(script));
            string arguments = action == "read" ? "read" : action + " " + minutes.ToString(CultureInfo.InvariantCulture) + " " + Quote(encoded);
            var info = new ConnectionInfo(Form_connection.IP, Form_connection.Nom_serveur,
                new PasswordAuthenticationMethod(Form_connection.Nom_serveur, Form_connection.MotDePasseGlobal)) { Timeout = TimeSpan.FromSeconds(10) };
            using (var ssh = new SshClient(info))
            {
                ssh.Connect();
                using (var command = ssh.CreateCommand("printf %s " + Quote(encoded) + " | base64 -d | /bin/bash -s -- " + arguments))
                {
                    command.CommandTimeout = TimeSpan.FromSeconds(30);
                    string result = command.Execute();
                    if (command.ExitStatus != 0)
                        throw new IOException(string.IsNullOrWhiteSpace(command.Error) ? AppLanguage.Text("Remote scheduler failed (exit ", "Échec du planificateur distant (code de sortie ") + command.ExitStatus + ")." : command.Error.Trim());
                    return result;
                }
            }
        }

        internal Tuple<bool, int, string> Read()
        {
            string[] lines = Execute("read").Replace("\r", "").Split('\n');
            if (lines.Length < 3 || (lines[0] != "ENABLED" && lines[0] != "DISABLED")) throw new InvalidDataException(AppLanguage.Text("Invalid schedule response.", "Réponse de planification invalide."));
            string[] fields = lines[1].Split(' ');
            if (fields.Length != 3 || !int.TryParse(fields[0], out int minutes) || !long.TryParse(fields[1], out long next) || minutes < 0 || minutes > 525600 || next < 0 || (fields[2] != "0" && fields[2] != "1"))
                throw new InvalidDataException(AppLanguage.Text("The saved schedule is invalid.", "La planification enregistrée est invalide."));
            bool active = lines[0] == "ENABLED";
            // Refuser un état incohérent entre cron et la configuration enregistrée, sans le corriger silencieusement.
            if (active != (fields[2] == "1") || (active && (minutes == 0 || next == 0))) throw new InvalidDataException(AppLanguage.Text("The cron entry and saved schedule do not agree; no automatic change was made.", "L’entrée cron et la planification enregistrée ne correspondent pas ; aucune modification automatique n’a été effectuée."));
            if (lines[2] != "CRON_ACTIVE" && lines[2] != "CRON_INACTIVE") throw new InvalidDataException(AppLanguage.Text("Invalid cron service status.", "État du service cron invalide."));
            string message = active ? AppLanguage.Text("Enabled: every ", "Activé : toutes les ") + minutes.ToString(CultureInfo.InvariantCulture) + AppLanguage.Text(" min. Next check after ", " min. Prochaine vérification après ") + DateTimeOffset.FromUnixTimeSeconds(next).ToLocalTime().ToString("g") + AppLanguage.Text(" (this PC's time zone).", " (fuseau horaire de ce PC).") : AppLanguage.Text("Automatic restart disabled.", "Redémarrage automatique désactivé.");
            if (lines[2] == "CRON_INACTIVE") message += AppLanguage.Text("\nWarning: Ubuntu cron service is not active.", "\nAttention : le service cron Ubuntu n’est pas actif.");
            string recent = string.Join("\n", lines, 3, lines.Length - 3).Trim();
            if (recent.Length > 0) message += AppLanguage.Text("\nRecent activity:\n", "\nActivité récente :\n") + recent;
            return Tuple.Create(active, minutes, message);
        }

        internal void Save(bool active, int minutes)
        {
            if (minutes < 1 || minutes > 525600) throw new ArgumentOutOfRangeException(nameof(minutes));
            Execute(active ? "enable" : "disable", minutes);
        }
    }
}
