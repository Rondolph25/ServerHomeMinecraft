using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using Renci.SshNet;

namespace ProjetInfo
{
    // Sauvegardes d'un serveur, stockées sur Ubuntu dans /home/<utilisateur>/ServerHomeData/backups/<nom du serveur>/.
    // Manuelles ou automatiques (cron Ubuntu : elles tournent même quand ServerHome est fermé).
    internal sealed class ServerBackupDialog : Form
    {
        private readonly ServerBackup backup;
        private readonly string directory;
        private readonly string serverName;
        private readonly Button restore = new Button { Text = AppLanguage.Text("Restore...", "Restaurer..."), AutoSize = true };
        private readonly CheckBox enabled = new CheckBox { Text = AppLanguage.Text("Enable automatic backups", "Activer les sauvegardes automatiques"), AutoSize = true };
        private readonly NumericUpDown interval = new NumericUpDown { Minimum = 1, Maximum = 525600, Value = 12, Width = 90 };
        private readonly ComboBox unit = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110 };
        private readonly NumericUpDown keep = new NumericUpDown { Minimum = 1, Maximum = 100, Value = 7, Width = 70 };
        private readonly ComboBox content = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 420 };
        private readonly TextBox info = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Width = 560, Height = 190 };
        private readonly Button save = new Button { Text = AppLanguage.Text("Save schedule", "Enregistrer la planification"), AutoSize = true };
        private readonly Button now = new Button { Text = AppLanguage.Text("Back up now", "Sauvegarder maintenant"), AutoSize = true };
        private bool busy;
        private bool loaded;

        internal ServerBackupDialog(string directory, string serverName)
        {
            this.directory = directory;
            this.serverName = serverName;
            backup = new ServerBackup(directory, serverName);
            Text = AppLanguage.Text("Server backups", "Sauvegardes du serveur");
            ClientSize = new Size(610, 590);
            var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(16), AutoScroll = true };
            panel.Controls.Add(new Label { Text = AppLanguage.Text("Backups of this server on Ubuntu", "Sauvegardes de ce serveur sur Ubuntu"), AutoSize = true });
            panel.Controls.Add(new Label { Text = AppLanguage.Text("Saved in: ", "Enregistrées dans : ") + backup.Folder, AutoSize = true, MaximumSize = new Size(560, 0) });
            panel.Controls.Add(enabled);
            var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            row.Controls.Add(new Label { Text = AppLanguage.Text("Back up every", "Sauvegarder toutes les"), AutoSize = true, Margin = new Padding(3, 8, 8, 3) });
            row.Controls.Add(interval);
            unit.Items.AddRange(new object[] { AppLanguage.Text("Minutes", "Minutes"), AppLanguage.Text("Hours", "Heures"), AppLanguage.Text("Days", "Jours") });
            unit.SelectedIndex = 1;
            row.Controls.Add(unit);
            panel.Controls.Add(row);
            var keepRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            keepRow.Controls.Add(new Label { Text = AppLanguage.Text("Keep the last", "Conserver les"), AutoSize = true, Margin = new Padding(3, 8, 8, 3) });
            keepRow.Controls.Add(keep);
            keepRow.Controls.Add(new Label { Text = AppLanguage.Text("automatic backups", "dernières sauvegardes automatiques"), AutoSize = true, Margin = new Padding(8, 8, 3, 3) });
            panel.Controls.Add(keepRow);
            content.Items.AddRange(new object[]
            {
                AppLanguage.Text("Whole server folder", "Dossier complet du serveur"),
                AppLanguage.Text("World and settings only (no mods, libraries or jars)", "Monde et configuration seulement (sans mods, bibliothèques ni jars)")
            });
            content.SelectedIndex = 0;
            panel.Controls.Add(new Label { Text = AppLanguage.Text("Content of the backups", "Contenu des sauvegardes"), AutoSize = true });
            panel.Controls.Add(content);
            panel.Controls.Add(new Label
            {
                Text = AppLanguage.Text(
                    "The interval starts when you save and runs on Ubuntu even when ServerHome is closed. Logs, crash reports and caches are never included. If the server is run by ServerHome, world saving is paused for a few seconds so the copy is consistent. Manual backups are never deleted automatically.",
                    "L’intervalle commence à l’enregistrement et fonctionne sur Ubuntu même lorsque ServerHome est fermé. Les journaux, rapports de crash et caches ne sont jamais inclus. Si le serveur est lancé par ServerHome, la sauvegarde du monde est suspendue quelques secondes pour obtenir une copie cohérente. Les sauvegardes manuelles ne sont jamais supprimées automatiquement."),
                AutoSize = true, MaximumSize = new Size(560, 0)
            });
            var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            buttons.Controls.Add(save);
            buttons.Controls.Add(now);
            buttons.Controls.Add(restore);
            panel.Controls.Add(buttons);
            info.Text = AppLanguage.Text("Loading...", "Chargement...");
            panel.Controls.Add(info);
            Controls.Add(panel);
            save.Click += async (sender, e) => await SaveAsync();
            now.Click += async (sender, e) => await BackupNowAsync();
            restore.Click += async (sender, e) =>
            {
                try { using (var dialog = new BackupRestoreDialog(directory, serverName)) dialog.ShowDialog(this); }
                catch (Exception ex) { MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error); }
                await RefreshAsync();
            };
            Shown += async (sender, e) => await LoadAsync();
            FormClosing += (sender, e) =>
            {
                if (!busy) return;
                e.Cancel = true;
                MessageBox.Show(this, AppLanguage.Text("Wait until the current operation finishes.", "Attendez la fin de l’opération en cours."), Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            };
            UiTheme.Apply(this);
        }

        private void SetBusy(bool value)
        {
            busy = value;
            enabled.Enabled = !value && loaded;
            interval.Enabled = !value && loaded;
            unit.Enabled = !value && loaded;
            keep.Enabled = !value && loaded;
            content.Enabled = !value && loaded;
            save.Enabled = !value && loaded;
            now.Enabled = !value && loaded;
            restore.Enabled = !value && loaded;
        }

        private async Task RefreshAsync()
        {
            if (busy) return;
            SetBusy(true);
            try { Display(await Task.Run(() => backup.Read())); }
            catch (Exception ex) { info.Text = AppLanguage.Text("Could not refresh the status: ", "Impossible d’actualiser l’état : ") + ex.Message; }
            finally { SetBusy(false); }
        }

        private void Display(ServerBackup.State state)
        {
            enabled.Checked = state.Enabled;
            if (state.Minutes > 0)
            {
                if (state.Minutes % 1440 == 0) { unit.SelectedIndex = 2; interval.Value = state.Minutes / 1440; }
                else if (state.Minutes % 60 == 0) { unit.SelectedIndex = 1; interval.Value = state.Minutes / 60; }
                else { unit.SelectedIndex = 0; interval.Value = state.Minutes; }
                keep.Value = Math.Max(keep.Minimum, Math.Min(keep.Maximum, state.Keep));
                content.SelectedIndex = state.Scope == 1 ? 1 : 0;
            }
            info.Text = state.Message;
        }

        private async Task LoadAsync()
        {
            SetBusy(true);
            try
            {
                Display(await Task.Run(() => backup.Read()));
                loaded = true;
            }
            catch (Exception ex)
            {
                info.Text = AppLanguage.Text("Backups unavailable. Close and reopen this window after fixing the error.", "Sauvegardes indisponibles. Corrigez l’erreur puis rouvrez cette fenêtre.");
                MessageBox.Show(this, AppLanguage.Text("Could not read the backup settings: ", "Impossible de lire les réglages de sauvegarde : ") + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally { SetBusy(false); }
        }

        private async Task SaveAsync()
        {
            int multiplier = unit.SelectedIndex == 2 ? 1440 : unit.SelectedIndex == 1 ? 60 : 1;
            long minutes = (long)interval.Value * multiplier;
            if (minutes < 10 || minutes > 525600)
            {
                MessageBox.Show(this, AppLanguage.Text("Choose an interval between 10 minutes and 365 days.", "Choisissez un intervalle entre 10 minutes et 365 jours."), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            SetBusy(true);
            try
            {
                bool active = enabled.Checked;
                int days = (int)keep.Value, scope = content.SelectedIndex == 1 ? 1 : 0;
                await Task.Run(() => backup.Save(active, (int)minutes, days, scope));
                var state = await Task.Run(() => backup.Read());
                if (state.Enabled != active || state.Minutes != (int)minutes || state.Keep != days || state.Scope != scope)
                    throw new IOException(AppLanguage.Text("Saved schedule could not be verified.", "Impossible de vérifier la planification enregistrée."));
                Display(state);
                MessageBox.Show(this, active ? AppLanguage.Text("Automatic backups enabled.", "Sauvegardes automatiques activées.") : AppLanguage.Text("Automatic backups disabled.", "Sauvegardes automatiques désactivées."), Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                loaded = false;
                info.Text = AppLanguage.Text("Schedule could not be confirmed; reopen this window to check its current state.", "Planification non confirmée ; rouvrez cette fenêtre pour vérifier son état.");
                MessageBox.Show(this, AppLanguage.Text("Could not save the schedule: ", "Impossible d’enregistrer la planification : ") + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally { SetBusy(false); }
        }

        private async Task BackupNowAsync()
        {
            int scope = content.SelectedIndex == 1 ? 1 : 0;
            SetBusy(true);
            info.Text = AppLanguage.Text("Backup in progress on Ubuntu. This can take several minutes for a large server; keep this window open.", "Sauvegarde en cours sur Ubuntu. Cela peut prendre plusieurs minutes pour un gros serveur ; gardez cette fenêtre ouverte.");
            try
            {
                var made = await Task.Run(() => backup.BackupNow(scope));
                string message = AppLanguage.Text("Backup saved: ", "Sauvegarde enregistrée : ") + made.Item1 + " (" + ServerBackup.FormatBytes(made.Item2) + ").";
                if (made.Item3 == "external")
                    message += "\n\n" + AppLanguage.Text("The server is running outside ServerHome, so world saving could not be paused: the copy may be slightly inconsistent. Stop the server for a perfect copy.", "Le serveur tourne hors de ServerHome : la sauvegarde du monde n’a pas pu être suspendue, la copie peut être légèrement incohérente. Arrêtez le serveur pour une copie parfaite.");
                AlertCenter.Notify(serverName, "backup", "info", AppLanguage.Text("Backup saved: ", "Sauvegarde enregistrée : ") + made.Item1 + " (" + ServerBackup.FormatBytes(made.Item2) + ").", made.Item1);
                MessageBox.Show(this, message, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                AlertCenter.Notify(serverName, "backup", "warning", AppLanguage.Text("Backup failed: ", "Échec de la sauvegarde : ") + ex.Message, "failed");
                MessageBox.Show(this, AppLanguage.Text("Backup failed: ", "Échec de la sauvegarde : ") + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            try { Display(await Task.Run(() => backup.Read())); }
            catch (Exception ex) { info.Text = AppLanguage.Text("Could not refresh the status: ", "Impossible d’actualiser l’état : ") + ex.Message; }
            finally { SetBusy(false); }
        }
    }

    internal sealed class ServerBackup
    {
        internal sealed class State
        {
            internal bool Enabled;
            internal int Minutes, Keep, Scope;
            internal string Message;
        }

        private readonly string script;
        private static string Quote(string value) => "'" + value.Replace("'", "'\\''") + "'";

        internal string Folder { get; private set; }

        internal ServerBackup(string directory, string serverName)
        {
            string id;
            using (var sha = SHA256.Create())
                id = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(directory))).Replace("-", "").ToLowerInvariant();
            string encoded = ServerRegistry.EncodeName(serverName);
            Folder = ServerRegistry.DataDirectory + "/backups/" + encoded;
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("ServerHome.ServerBackup.sh"))
            {
                if (stream == null) throw new InvalidOperationException(AppLanguage.Text("The backup script is missing from the application.", "Le script de sauvegarde est absent de l’application."));
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    string template = reader.ReadToEnd().Replace("\r\n", "\n");
                    script = Regex.Replace(template, @"__ID__|__DIRECTORY__|__SESSION_NAME__|__SESSION__|__TARGET__|__NAME__", match =>
                    {
                        switch (match.Value)
                        {
                            case "__ID__": return id;
                            case "__DIRECTORY__": return Quote(directory);
                            case "__NAME__": return Quote(encoded);
                            case "__SESSION__": return Quote("=serverhome_" + id);
                            case "__TARGET__": return Quote("=serverhome_" + id + ":0.0");
                            default: throw new InvalidOperationException(AppLanguage.Text("Unexpected backup template parameter.", "Paramètre inattendu dans le modèle de sauvegarde."));
                        }
                    });
                }
            }
        }

        private string Execute(string arguments, TimeSpan timeout)
        {
            string encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(script));
            var info = new ConnectionInfo(Form_connection.IP, Form_connection.Nom_serveur,
                new PasswordAuthenticationMethod(Form_connection.Nom_serveur, Form_connection.MotDePasseGlobal)) { Timeout = TimeSpan.FromSeconds(10) };
            using (var ssh = new SshClient(info))
            {
                ssh.Connect();
                ssh.KeepAliveInterval = TimeSpan.FromSeconds(20);
                using (var command = ssh.CreateCommand("printf %s " + Quote(encoded) + " | base64 -d | /bin/bash -s -- " + arguments))
                {
                    command.CommandTimeout = timeout;
                    string result = command.Execute();
                    if (command.ExitStatus != 0)
                        throw new IOException(string.IsNullOrWhiteSpace(command.Error) ? AppLanguage.Text("Remote backup failed (exit ", "Échec de la sauvegarde distante (code de sortie ") + command.ExitStatus + ")." : command.Error.Trim());
                    return result;
                }
            }
        }

        internal static string FormatBytes(long bytes)
        {
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            double value = bytes;
            int index = 0;
            while (value >= 1024 && index < units.Length - 1) { value /= 1024; index++; }
            return value.ToString(index == 0 ? "0" : "0.#", CultureInfo.CurrentCulture) + " " + units[index];
        }

        internal State Read()
        {
            string[] lines = Execute("status", TimeSpan.FromSeconds(30)).Replace("\r", "").Split('\n');
            if (lines.Length < 5 || (lines[0] != "ENABLED" && lines[0] != "DISABLED")) throw new InvalidDataException(AppLanguage.Text("Invalid backup response.", "Réponse de sauvegarde invalide."));
            string[] fields = lines[1].Split(' ');
            int minutes, keep, scope; long next;
            if (fields.Length != 5 || !int.TryParse(fields[0], out minutes) || !long.TryParse(fields[1], out next) || !int.TryParse(fields[3], out keep) || !int.TryParse(fields[4], out scope)
                || minutes < 0 || minutes > 525600 || next < 0 || keep < 0 || keep > 100 || (scope != 0 && scope != 1) || (fields[2] != "0" && fields[2] != "1"))
                throw new InvalidDataException(AppLanguage.Text("The saved backup schedule is invalid.", "La planification de sauvegarde enregistrée est invalide."));
            bool active = lines[0] == "ENABLED";
            // Refuser un état incohérent entre cron et la configuration enregistrée, sans le corriger silencieusement.
            if (active != (fields[2] == "1") || (active && (minutes == 0 || next == 0))) throw new InvalidDataException(AppLanguage.Text("The cron entry and saved schedule do not agree; no automatic change was made.", "L’entrée cron et la planification enregistrée ne correspondent pas ; aucune modification automatique n’a été effectuée."));
            if (lines[2] != "CRON_ACTIVE" && lines[2] != "CRON_INACTIVE") throw new InvalidDataException(AppLanguage.Text("Invalid cron service status.", "État du service cron invalide."));
            string[] totals = lines[3].Split(' ');
            int count; long bytes;
            if (totals.Length != 2 || !int.TryParse(totals[0], out count) || !long.TryParse(totals[1], out bytes)) throw new InvalidDataException(AppLanguage.Text("Invalid backup list.", "Liste de sauvegardes invalide."));

            var text = new StringBuilder();
            text.AppendLine(active
                ? AppLanguage.Text("Automatic backups: every ", "Sauvegardes automatiques : toutes les ") + minutes.ToString(CultureInfo.InvariantCulture) + AppLanguage.Text(" min, keeping ", " min, en conservant ") + keep.ToString(CultureInfo.InvariantCulture)
                    + AppLanguage.Text(". Next one after ", ". Prochaine après ") + DateTimeOffset.FromUnixTimeSeconds(next).ToLocalTime().ToString("g") + "."
                : AppLanguage.Text("Automatic backups: disabled.", "Sauvegardes automatiques : désactivées."));
            if (lines[2] == "CRON_INACTIVE") text.AppendLine(AppLanguage.Text("Warning: Ubuntu cron service is not active.", "Attention : le service cron Ubuntu n’est pas actif."));
            text.AppendLine(AppLanguage.Text("Backups stored: ", "Sauvegardes présentes : ") + count.ToString(CultureInfo.InvariantCulture) + " (" + FormatBytes(bytes) + ")");
            int index = 4;
            for (; index < lines.Length && lines[index] != "---"; index++)
            {
                string[] parts = lines[index].Split(new[] { ' ' }, 3);
                long when, size;
                if (parts.Length != 3 || !long.TryParse(parts[0], out when) || !long.TryParse(parts[1], out size)) continue;
                text.AppendLine("  " + DateTimeOffset.FromUnixTimeSeconds(when).ToLocalTime().ToString("g") + "  " + FormatBytes(size).PadLeft(9) + "  " + parts[2]);
            }
            if (count > 12) text.AppendLine(AppLanguage.Text("  ... and older ones", "  ... et les plus anciennes"));
            string recent = index + 1 < lines.Length ? string.Join("\n", lines, index + 1, lines.Length - index - 1).Trim() : string.Empty;
            if (recent.Length > 0) text.AppendLine().AppendLine(AppLanguage.Text("Recent activity:", "Activité récente :")).Append(recent.Replace("\n", Environment.NewLine));
            return new State { Enabled = active, Minutes = minutes, Keep = keep, Scope = scope, Message = text.ToString().TrimEnd() };
        }

        internal void Save(bool active, int minutes, int keep, int scope)
        {
            if (minutes < 10 || minutes > 525600 || keep < 1 || keep > 100 || (scope != 0 && scope != 1)) throw new ArgumentOutOfRangeException(nameof(minutes));
            string encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(script));
            Execute((active ? "enable " : "disable ") + minutes.ToString(CultureInfo.InvariantCulture) + " " + keep.ToString(CultureInfo.InvariantCulture) + " " + scope.ToString(CultureInfo.InvariantCulture) + " " + Quote(encoded), TimeSpan.FromSeconds(30));
        }

        // Retourne le nom du fichier, sa taille et l'état du serveur pendant la copie (managed, external ou stopped).
        internal Tuple<string, long, string> BackupNow(int scope)
        {
            string[] fields = Execute("now " + (scope == 1 ? "1" : "0"), TimeSpan.FromHours(3)).Replace("\r", "").Trim().Split(' ');
            long size;
            if (fields.Length != 4 || fields[0] != "OK" || !Regex.IsMatch(fields[1], @"\A[a-z]+-\d{8}-\d{6}\.tar\.gz\z") || !long.TryParse(fields[2], out size))
                throw new InvalidDataException(AppLanguage.Text("Unexpected backup response.", "Réponse de sauvegarde inattendue."));
            return Tuple.Create(fields[1], size, fields[3]);
        }
    }
}
