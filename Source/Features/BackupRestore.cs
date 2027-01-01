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

namespace ProjetInfo
{
    internal sealed class BackupEntry
    {
        internal string Name = "";
        internal long Size;
        internal DateTime TimeUtc;
        internal string Kind = "";
    }

    internal sealed class RestoreResult
    {
        internal string Name = "";
        internal string Safety = "";
        internal int Worlds;
    }

    // Restauration d'une sauvegarde de ServerHome (Ubuntu uniquement). Le script refuse de travailler serveur allumé,
    // vérifie l'archive, crée une copie de sécurité « pre-restore » et remet l'état précédent en cas d'échec.
    internal sealed class BackupRestore
    {
        private static readonly Regex NamePattern = new Regex(@"\A(auto|manual|pre-restore)-\d{8}-\d{6}\.tar\.gz\z", RegexOptions.CultureInvariant);
        private readonly string directory;
        private readonly string script;
        private static string Quote(string value) => "'" + value.Replace("'", "'\\''") + "'";

        internal BackupRestore(string directory, string serverName)
        {
            this.directory = directory ?? "";
            string id;
            using (var sha = SHA256.Create())
                id = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(this.directory))).Replace("-", "").ToLowerInvariant();
            string encoded = ServerRegistry.EncodeName(serverName ?? "");
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("ServerHome.BackupRestore.sh"))
            {
                if (stream == null) throw new InvalidOperationException(AppLanguage.Text("The restore script is missing from the application.", "Le script de restauration est absent de l’application."));
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    string template = reader.ReadToEnd().Replace("\r\n", "\n");
                    script = Regex.Replace(template, @"__ID__|__DIRECTORY__|__SESSION__|__NAME__", match =>
                    {
                        switch (match.Value)
                        {
                            case "__ID__": return id;
                            case "__DIRECTORY__": return Quote(this.directory);
                            case "__NAME__": return Quote(encoded);
                            default: return Quote("=serverhome_" + id);
                        }
                    });
                }
            }
        }

        internal string Script { get { return script; } }

        internal static bool IsValidName(string name) { return name != null && NamePattern.IsMatch(name); }

        internal static List<BackupEntry> ParseList(string output)
        {
            var list = new List<BackupEntry>();
            foreach (string raw in (output ?? "").Replace("\r", "").Split('\n'))
            {
                string[] fields = raw.Trim().Split(' ');
                long epoch, size;
                if (fields.Length != 3 || !long.TryParse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture, out epoch) || !long.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out size) || !IsValidName(fields[2])) continue;
                list.Add(new BackupEntry { Name = fields[2], Size = size, TimeUtc = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(epoch), Kind = fields[2].Substring(0, fields[2].IndexOf('-')) });
            }
            return list;
        }

        internal static RestoreResult ParseResult(string output)
        {
            string[] fields = (output ?? "").Replace("\r", "").Trim().Split(' ');
            int worlds;
            if (fields.Length != 4 || fields[0] != "OK" || !IsValidName(fields[1]) || !IsValidName(fields[2]) || !int.TryParse(fields[3], NumberStyles.None, CultureInfo.InvariantCulture, out worlds))
                throw new InvalidDataException(AppLanguage.Text("Unexpected restore response.", "Réponse de restauration inattendue."));
            return new RestoreResult { Name = fields[1], Safety = fields[2], Worlds = worlds };
        }

        private string Execute(string arguments, TimeSpan timeout, bool idempotent)
        {
            if (HostMode.IsLocal)
                throw new InvalidOperationException(AppLanguage.Text("Restoring a backup is only available when connected to an Ubuntu server.", "La restauration d’une sauvegarde n’est disponible que connecté à un serveur Ubuntu."));
            string encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(script));
            return SshHub.Command(ssh =>
            {
                using (var command = ssh.CreateCommand("printf %s " + Quote(encoded) + " | base64 -d | /bin/bash -s -- " + arguments))
                {
                    command.CommandTimeout = timeout;
                    string result = command.Execute();
                    if (command.ExitStatus != 0)
                        throw new IOException(string.IsNullOrWhiteSpace(command.Error) ? AppLanguage.Text("Remote restore failed (exit ", "Échec de la restauration distante (code de sortie ") + command.ExitStatus + ")." : command.Error.Trim());
                    return result;
                }
            }, idempotent);
        }

        internal List<BackupEntry> List() { return ParseList(Execute("list", TimeSpan.FromSeconds(30), true)); }

        internal RestoreResult Restore(string name)
        {
            if (!IsValidName(name)) throw new ArgumentException(AppLanguage.Text("Invalid backup name.", "Nom de sauvegarde invalide."));
            RestoreResult result = null;
            new RemoteServerSession(directory).WithControlLock(() => result = ParseResult(Execute("restore " + Quote(name), TimeSpan.FromHours(2), false)));
            return result;
        }
    }

    internal sealed class BackupRestoreDialog : Form
    {
        private readonly BackupRestore restore;
        private readonly string serverName;
        private readonly ListView list = new ListView { View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false, Width = 560, Height = 240 };
        private readonly Button restoreButton = new Button { Text = AppLanguage.Text("Restore the selected backup", "Restaurer la sauvegarde sélectionnée"), AutoSize = true };
        private readonly Button refresh = new Button { Text = AppLanguage.Text("Refresh", "Actualiser"), AutoSize = true };
        private readonly Label status = new Label { AutoSize = true, MaximumSize = new Size(560, 0) };
        private bool busy;

        internal BackupRestoreDialog(string directory, string serverName)
        {
            this.serverName = serverName ?? "";
            restore = new BackupRestore(directory, serverName);
            Text = AppLanguage.Text("Restore a backup", "Restaurer une sauvegarde");
            ClientSize = new Size(610, 470);
            var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(16), AutoScroll = true };
            panel.Controls.Add(new Label
            {
                Text = AppLanguage.Text(
                    "The server must be stopped. Before anything is replaced, ServerHome verifies the archive and makes a safety copy of the current server (pre-restore, the last 3 are kept). World folders found in the backup are replaced; if the restore fails, the previous state is put back automatically. Logs and caches are not touched.",
                    "Le serveur doit être arrêté. Avant tout remplacement, ServerHome vérifie l’archive et fait une copie de sécurité du serveur actuel (pre-restore, les 3 dernières sont conservées). Les dossiers de monde présents dans la sauvegarde sont remplacés ; si la restauration échoue, l’état précédent est remis automatiquement. Les journaux et caches ne sont pas touchés."),
                AutoSize = true, MaximumSize = new Size(560, 0)
            });
            list.Columns.Add(AppLanguage.Text("Date", "Date"), 160);
            list.Columns.Add(AppLanguage.Text("Type", "Type"), 90);
            list.Columns.Add(AppLanguage.Text("Size", "Taille"), 90);
            list.Columns.Add(AppLanguage.Text("File", "Fichier"), 200);
            panel.Controls.Add(list);
            var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            buttons.Controls.Add(restoreButton);
            buttons.Controls.Add(refresh);
            panel.Controls.Add(buttons);
            panel.Controls.Add(status);
            Controls.Add(panel);
            restoreButton.Enabled = false;
            list.SelectedIndexChanged += (sender, e) => restoreButton.Enabled = !busy && list.SelectedItems.Count == 1;
            refresh.Click += async (sender, e) => await LoadAsync();
            restoreButton.Click += async (sender, e) => await RestoreAsync();
            Shown += async (sender, e) => await LoadAsync();
            FormClosing += (sender, e) => { if (busy) e.Cancel = true; };
            UiTheme.Apply(this);
        }

        private void SetBusy(bool value)
        {
            busy = value;
            refresh.Enabled = !value;
            restoreButton.Enabled = !value && list.SelectedItems.Count == 1;
            list.Enabled = !value;
        }

        private static string Kind(string kind)
        {
            switch (kind)
            {
                case "auto": return AppLanguage.Text("Automatic", "Automatique");
                case "manual": return AppLanguage.Text("Manual", "Manuelle");
                default: return AppLanguage.Text("Safety copy", "Copie de sécurité");
            }
        }

        private async Task LoadAsync()
        {
            SetBusy(true);
            status.Text = AppLanguage.Text("Loading...", "Chargement...");
            try
            {
                var entries = await Task.Run(() => restore.List());
                list.Items.Clear();
                foreach (var entry in entries)
                {
                    var item = new ListViewItem(entry.TimeUtc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)) { Tag = entry.Name };
                    item.SubItems.Add(Kind(entry.Kind));
                    item.SubItems.Add(ServerBackup.FormatBytes(entry.Size));
                    item.SubItems.Add(entry.Name);
                    list.Items.Add(item);
                }
                status.Text = entries.Count == 0 ? AppLanguage.Text("No backup found for this server.", "Aucune sauvegarde trouvée pour ce serveur.") : "";
            }
            catch (Exception ex)
            {
                status.Text = AppLanguage.Text("Could not list the backups: ", "Impossible de lister les sauvegardes : ") + ex.Message;
            }
            finally { SetBusy(false); }
        }

        private async Task RestoreAsync()
        {
            if (list.SelectedItems.Count != 1) return;
            string name = (string)list.SelectedItems[0].Tag;
            if (MessageBox.Show(this,
                AppLanguage.Text("Restore ", "Restaurer ") + name + AppLanguage.Text("?\n\nThe current world and files will be replaced by the backup content. A safety copy of the current server is made first.", " ?\n\nLe monde et les fichiers actuels seront remplacés par le contenu de la sauvegarde. Une copie de sécurité du serveur actuel est faite d’abord."),
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            SetBusy(true);
            status.Text = AppLanguage.Text("Restoring on Ubuntu. This can take several minutes; keep this window open.", "Restauration en cours sur Ubuntu. Cela peut prendre plusieurs minutes ; gardez cette fenêtre ouverte.");
            try
            {
                var result = await Task.Run(() => restore.Restore(name));
                status.Text = AppLanguage.Text("Restored: ", "Restauré : ") + result.Name + " (" + result.Worlds.ToString(CultureInfo.InvariantCulture) + AppLanguage.Text(" world folder(s) replaced). Safety copy: ", " dossier(s) de monde remplacé(s)). Copie de sécurité : ") + result.Safety;
                AlertCenter.Notify(serverName, "restore", "info", AppLanguage.Text("Backup restored: ", "Sauvegarde restaurée : ") + result.Name, result.Name);
                MessageBox.Show(this, status.Text, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                status.Text = AppLanguage.Text("Restore failed: ", "Échec de la restauration : ") + ex.Message;
                AlertCenter.Notify(serverName, "restore", "warning", status.Text, name);
                MessageBox.Show(this, status.Text, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally { SetBusy(false); }
            await LoadAsync();
        }
    }
}
