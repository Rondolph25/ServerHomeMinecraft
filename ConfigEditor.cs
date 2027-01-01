using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using Renci.SshNet;

namespace ProjetInfo
{
    // Édition sûre des fichiers de configuration d'un serveur (SFTP) : liste fermée d'extensions, chemins relatifs contrôlés,
    // taille limitée, copie « .serverhome-bak » du contenu précédent et remplacement atomique du fichier.
    internal static class ConfigEditor
    {
        internal const int MaxBytes = 1024 * 1024;
        internal const int MaxFiles = 600;
        internal const string BackupSuffix = ".serverhome-bak";
        internal const string TemporarySuffix = ".serverhome-tmp";
        private static readonly string[] Extensions = { ".properties", ".yml", ".yaml", ".json", ".json5", ".toml", ".txt", ".conf", ".cfg", ".ini" };
        private static readonly string[] SkippedFolders = { "logs", "cache", "libraries", "versions", "crash-reports", "region", "playerdata", "stats", "advancements", "datapacks", "entities", "poi" };

        internal static bool IsEditableExtension(string name)
        {
            string lower = (name ?? "").ToLowerInvariant();
            return Extensions.Any(e => lower.EndsWith(e, StringComparison.Ordinal) && lower.Length > e.Length);
        }

        // Chemin relatif au dossier du serveur, avec "/" : ni "..", ni chemin absolu, ni caractère de contrôle.
        internal static bool IsSafeRelativePath(string path)
        {
            if (string.IsNullOrEmpty(path) || path.Length > 260 || path.StartsWith("/", StringComparison.Ordinal) || path.IndexOf('\\') >= 0 || path.Any(char.IsControl)) return false;
            foreach (string part in path.Split('/'))
                if (part.Length == 0 || part == "." || part == "..") return false;
            return true;
        }

        internal static bool IsEditablePath(string path)
        {
            return IsSafeRelativePath(path) && IsEditableExtension(path.Substring(path.LastIndexOf('/') + 1));
        }

        internal static string Combine(string directory, string relative)
        {
            if (!IsEditablePath(relative)) throw new ArgumentException(AppLanguage.Text("This file cannot be edited from ServerHome.", "Ce fichier ne peut pas être modifié depuis ServerHome."));
            return directory.TrimEnd('/') + "/" + relative;
        }

        // Retourne null si le contenu semble valide, sinon un message. Les vérifications restent volontairement légères.
        internal static string Validate(string path, string text)
        {
            string lower = (path ?? "").ToLowerInvariant();
            if (text.IndexOf('\0') >= 0) return AppLanguage.Text("The text contains an invalid character.", "Le texte contient un caractère invalide.");
            if (lower.EndsWith(".json", StringComparison.Ordinal))
            {
                try
                {
                    using (var reader = JsonReaderWriterFactory.CreateJsonReader(Encoding.UTF8.GetBytes(text), new System.Xml.XmlDictionaryReaderQuotas()))
                        while (reader.Read()) { }
                }
                catch (Exception ex) when (ex is System.Xml.XmlException || ex is ArgumentException || ex is InvalidOperationException)
                {
                    return AppLanguage.Text("Invalid JSON: ", "JSON invalide : ") + ex.Message;
                }
            }
            else if (lower.EndsWith(".yml", StringComparison.Ordinal) || lower.EndsWith(".yaml", StringComparison.Ordinal))
            {
                var tab = Regex.Match(text, @"(?m)^\t+");
                if (tab.Success)
                {
                    int line = text.Substring(0, tab.Index).Count(c => c == '\n') + 1;
                    return AppLanguage.Text("YAML does not allow tabs for indentation (line ", "Le YAML n’autorise pas les tabulations pour l’indentation (ligne ") + line + ").";
                }
            }
            return null;
        }

        // Décode en UTF-8 strict : un fichier d'un autre encodage n'est pas ouvert, pour ne pas le corrompre à l'enregistrement.
        internal static string Decode(byte[] bytes, out bool bom, out string newline)
        {
            if (bytes.Length > MaxBytes) throw new InvalidDataException(AppLanguage.Text("The file is larger than 1 MB and cannot be edited here.", "Le fichier dépasse 1 Mo et ne peut pas être modifié ici."));
            bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
            string text;
            try { text = new UTF8Encoding(false, true).GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0)); }
            catch (DecoderFallbackException) { throw new InvalidDataException(AppLanguage.Text("The file is not valid UTF-8 and cannot be edited safely here.", "Le fichier n’est pas de l’UTF-8 valide et ne peut pas être modifié ici en toute sécurité.")); }
            if (text.IndexOf('\0') >= 0) throw new InvalidDataException(AppLanguage.Text("This looks like a binary file.", "Ce fichier semble binaire."));
            int crlf = Regex.Matches(text, "\r\n").Count, lf = Regex.Matches(text, "(?<!\r)\n").Count;
            newline = crlf > lf ? "\r\n" : "\n";
            return text.Replace("\r\n", "\n");
        }

        internal static byte[] Encode(string editorText, bool bom, string newline)
        {
            string text = editorText.Replace("\r\n", "\n").Replace("\r", "\n");
            if (newline == "\r\n") text = text.Replace("\n", "\r\n");
            byte[] body = new UTF8Encoding(false).GetBytes(text);
            if (!bom) return body;
            var result = new byte[body.Length + 3];
            result[0] = 0xEF; result[1] = 0xBB; result[2] = 0xBF;
            Buffer.BlockCopy(body, 0, result, 3, body.Length);
            return result;
        }

        private static void Walk(SftpClient sftp, string root, string relative, int depth, List<string> found)
        {
            string path = relative.Length == 0 ? root : root + "/" + relative;
            if (!sftp.Exists(path)) return;
            foreach (var entry in sftp.ListDirectory(path))
            {
                if (found.Count >= MaxFiles) return;
                if (entry.Name == "." || entry.Name == ".." || entry.IsSymbolicLink) continue;
                string child = relative.Length == 0 ? entry.Name : relative + "/" + entry.Name;
                if (entry.IsRegularFile)
                {
                    if (entry.Length <= MaxBytes && IsEditablePath(child)) found.Add(child);
                }
                else if (entry.IsDirectory && depth > 0 && !SkippedFolders.Contains(entry.Name.ToLowerInvariant()) && !entry.Name.StartsWith(".", StringComparison.Ordinal))
                    Walk(sftp, root, child, depth - 1, found);
            }
        }

        internal static List<string> Discover(string directory)
        {
            if (HostMode.IsLocal) throw new InvalidOperationException(AppLanguage.Text("The configuration editor is only available when connected to an Ubuntu server.", "L’éditeur de configuration n’est disponible que connecté à un serveur Ubuntu."));
            string root = directory.TrimEnd('/');
            var found = new List<string>();
            using (var lease = SshHub.Sftp(30))
            {
                SftpClient sftp = lease.Client;
                Walk(sftp, root, "", 0, found);
                Walk(sftp, root, "config", 3, found);
                Walk(sftp, root, "plugins", 3, found);
                Walk(sftp, root, "defaultconfigs", 2, found);
                Walk(sftp, root, "world/serverconfig", 1, found);
            }
            return found.Distinct(StringComparer.Ordinal).OrderBy(p => p.Contains("/") ? 1 : 0).ThenBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
        }

        internal static byte[] ReadBytes(string directory, string relative, bool backup)
        {
            string path = Combine(directory, relative) + (backup ? BackupSuffix : "");
            using (var lease = SshHub.Sftp(30))
            {
                SftpClient sftp = lease.Client;
                if (!sftp.Exists(path)) throw new FileNotFoundException(backup ? AppLanguage.Text("There is no previous version of this file yet.", "Il n’existe pas encore d’ancienne version de ce fichier.") : AppLanguage.Text("The file no longer exists.", "Le fichier n’existe plus."));
                var info = sftp.Get(path);
                if (!info.IsRegularFile || info.Length > MaxBytes) throw new InvalidDataException(AppLanguage.Text("The file cannot be edited here.", "Le fichier ne peut pas être modifié ici."));
                using (var stream = sftp.OpenRead(path))
                using (var memory = new MemoryStream())
                {
                    stream.CopyTo(memory);
                    return memory.ToArray();
                }
            }
        }

        // original : octets lus à l'ouverture ; refuse d'écraser un fichier modifié entre-temps par le serveur ou un autre outil.
        internal static void Save(string directory, string relative, byte[] original, byte[] updated)
        {
            if (updated.Length > MaxBytes) throw new InvalidDataException(AppLanguage.Text("The file would be larger than 1 MB.", "Le fichier dépasserait 1 Mo."));
            string path = Combine(directory, relative);
            using (var lease = SshHub.Sftp(30))
            {
                SftpClient sftp = lease.Client;
                byte[] current;
                using (var stream = sftp.OpenRead(path))
                using (var memory = new MemoryStream()) { stream.CopyTo(memory); current = memory.ToArray(); }
                if (!current.SequenceEqual(original))
                    throw new IOException(AppLanguage.Text("The file was changed on the server since you opened it. Reopen it to avoid losing those changes.", "Le fichier a été modifié sur le serveur depuis son ouverture. Rouvrez-le pour ne pas perdre ces changements."));
                using (var input = new MemoryStream(current)) sftp.UploadFile(input, path + BackupSuffix, true);
                string temporary = path + TemporarySuffix;
                using (var input = new MemoryStream(updated)) sftp.UploadFile(input, temporary, true);
                sftp.RenameFile(temporary, path, true);
            }
        }
    }

    internal sealed class ConfigEditorDialog : Form
    {
        private readonly string directory;
        private readonly bool serverStopped;
        private readonly TextBox filter = new TextBox { Width = 220 };
        private readonly ListBox files = new ListBox { Width = 220, Height = 420, HorizontalScrollbar = true };
        private readonly TextBox editor = new TextBox { Multiline = true, AcceptsTab = true, WordWrap = false, ScrollBars = ScrollBars.Both, Font = new Font(FontFamily.GenericMonospace, 9f), Width = 520, Height = 420, Enabled = false };
        private readonly Button save = new Button { Text = AppLanguage.Text("Save", "Enregistrer"), AutoSize = true, Enabled = false };
        private readonly Button previous = new Button { Text = AppLanguage.Text("Load previous version", "Charger l’ancienne version"), AutoSize = true, Enabled = false };
        private readonly Button reload = new Button { Text = AppLanguage.Text("Refresh the list", "Actualiser la liste"), AutoSize = true };
        private readonly Label status = new Label { AutoSize = true, MaximumSize = new Size(760, 0) };
        private List<string> all = new List<string>();
        private string current;
        private byte[] original;
        private bool bom;
        private string newline = "\n";
        private bool dirty, busy, loadingText;

        internal ConfigEditorDialog(string directory, string serverName, bool serverStopped)
        {
            this.directory = directory ?? "";
            this.serverStopped = serverStopped;
            Text = AppLanguage.Text("Configuration files", "Fichiers de configuration") + (string.IsNullOrEmpty(serverName) ? "" : " - " + serverName);
            ClientSize = new Size(800, 610);
            var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = true, Padding = new Padding(12), AutoScroll = true };
            panel.Controls.Add(new Label
            {
                Text = AppLanguage.Text(
                    "Edit server.properties, Paper/Spigot/Bukkit files, plugin and mod configs (yml, json, toml, cfg, properties...). Each save keeps the previous content in a .serverhome-bak file next to the original. Stop the server before editing: a running server may overwrite the file when it stops, and most changes apply after a restart.",
                    "Modifiez server.properties, les fichiers Paper/Spigot/Bukkit, les configurations de plugins et de mods (yml, json, toml, cfg, properties...). Chaque enregistrement garde l’ancien contenu dans un fichier .serverhome-bak à côté de l’original. Arrêtez le serveur avant de modifier : un serveur en marche peut réécrire le fichier en s’arrêtant, et la plupart des changements s’appliquent après un redémarrage."),
                AutoSize = true, MaximumSize = new Size(760, 0)
            });
            if (!serverStopped)
                panel.Controls.Add(new Label { Text = AppLanguage.Text("The server does not look stopped: changes may be overwritten.", "Le serveur ne semble pas arrêté : les changements peuvent être écrasés."), AutoSize = true, ForeColor = Color.DarkOrange });
            panel.SetFlowBreak(panel.Controls[panel.Controls.Count - 1], true);
            var left = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true };
            left.Controls.Add(filter);
            left.Controls.Add(files);
            panel.Controls.Add(left);
            var right = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true };
            right.Controls.Add(editor);
            var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            buttons.Controls.Add(save); buttons.Controls.Add(previous); buttons.Controls.Add(reload);
            right.Controls.Add(buttons);
            panel.Controls.Add(right);
            panel.SetFlowBreak(right, true);
            panel.Controls.Add(status);
            Controls.Add(panel);
            filter.TextChanged += (sender, e) => Fill();
            files.SelectedIndexChanged += async (sender, e) => await OpenSelectedAsync();
            editor.TextChanged += (sender, e) => { if (!loadingText && current != null) { dirty = true; save.Enabled = !busy; } };
            save.Click += async (sender, e) => await SaveAsync();
            previous.Click += async (sender, e) => await LoadPreviousAsync();
            reload.Click += async (sender, e) => await LoadListAsync();
            Shown += async (sender, e) => await LoadListAsync();
            FormClosing += (sender, e) =>
            {
                if (busy) { e.Cancel = true; return; }
                if (dirty && MessageBox.Show(this, AppLanguage.Text("Close without saving your changes?", "Fermer sans enregistrer vos modifications ?"), Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) e.Cancel = true;
            };
            UiTheme.Apply(this);
        }

        private void SetBusy(bool value)
        {
            busy = value;
            files.Enabled = !value; reload.Enabled = !value; filter.Enabled = !value;
            save.Enabled = !value && dirty && current != null;
            previous.Enabled = !value && current != null;
            editor.Enabled = !value && current != null;
        }

        private void Fill()
        {
            string needle = filter.Text.Trim();
            string selected = current;
            files.BeginUpdate();
            files.Items.Clear();
            foreach (string path in all)
                if (needle.Length == 0 || path.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0) files.Items.Add(path);
            files.EndUpdate();
            if (selected != null && files.Items.Contains(selected)) { suppress = true; files.SelectedItem = selected; suppress = false; }
        }

        private bool suppress;

        private async Task LoadListAsync()
        {
            if (dirty && MessageBox.Show(this, AppLanguage.Text("Discard your unsaved changes?", "Abandonner vos modifications non enregistrées ?"), Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            SetBusy(true);
            status.Text = AppLanguage.Text("Loading the file list...", "Chargement de la liste des fichiers...");
            try
            {
                all = await Task.Run(() => ConfigEditor.Discover(directory));
                ClearEditor();
                Fill();
                status.Text = all.Count == 0 ? AppLanguage.Text("No configuration file found yet. Start the server once to generate them.", "Aucun fichier de configuration trouvé. Démarrez le serveur une fois pour les générer.") : all.Count + AppLanguage.Text(" file(s) found.", " fichier(s) trouvé(s).");
            }
            catch (Exception ex) { status.Text = AppLanguage.Text("Could not list the files: ", "Impossible de lister les fichiers : ") + ex.Message; }
            finally { SetBusy(false); }
        }

        private void ClearEditor()
        {
            loadingText = true; editor.Text = ""; loadingText = false;
            current = null; original = null; dirty = false;
        }

        private async Task OpenSelectedAsync()
        {
            if (suppress || busy || files.SelectedItem == null) return;
            string path = (string)files.SelectedItem;
            if (path == current) return;
            if (dirty && MessageBox.Show(this, AppLanguage.Text("Discard your unsaved changes?", "Abandonner vos modifications non enregistrées ?"), Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                suppress = true; files.SelectedItem = current; suppress = false;
                return;
            }
            await OpenAsync(path, false);
        }

        private async Task OpenAsync(string path, bool backup)
        {
            SetBusy(true);
            status.Text = AppLanguage.Text("Opening ", "Ouverture de ") + path + "...";
            try
            {
                byte[] bytes = await Task.Run(() => ConfigEditor.ReadBytes(directory, path, backup));
                bool hasBom; string nl;
                string text = ConfigEditor.Decode(bytes, out hasBom, out nl);
                if (!backup)
                {
                    original = bytes; bom = hasBom; newline = nl; current = path;
                }
                loadingText = true; editor.Text = text.Replace("\n", "\r\n"); loadingText = false;
                dirty = backup;
                status.Text = backup ? AppLanguage.Text("Previous version loaded: save to make it current.", "Ancienne version chargée : enregistrez pour la rendre active.") : path;
            }
            catch (Exception ex)
            {
                status.Text = AppLanguage.Text("Could not open the file: ", "Impossible d’ouvrir le fichier : ") + ex.Message;
                if (!backup) { ClearEditor(); suppress = true; files.ClearSelected(); suppress = false; }
            }
            finally { SetBusy(false); }
        }

        private async Task LoadPreviousAsync()
        {
            if (current == null) return;
            if (dirty && MessageBox.Show(this, AppLanguage.Text("Replace the text with the previous version?", "Remplacer le texte par l’ancienne version ?"), Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            await OpenAsync(current, true);
        }

        private async Task SaveAsync()
        {
            if (current == null || original == null) return;
            string text = editor.Text;
            string error = ConfigEditor.Validate(current, text);
            if (error != null)
            {
                MessageBox.Show(this, error, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (!serverStopped && MessageBox.Show(this, AppLanguage.Text("The server does not look stopped. Save anyway?", "Le serveur ne semble pas arrêté. Enregistrer quand même ?"), Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            SetBusy(true);
            try
            {
                byte[] updated = ConfigEditor.Encode(text, bom, newline);
                string path = current; byte[] before = original;
                await Task.Run(() => ConfigEditor.Save(directory, path, before, updated));
                original = updated; dirty = false;
                status.Text = AppLanguage.Text("Saved ", "Enregistré : ") + path + AppLanguage.Text(" (previous version kept as .serverhome-bak).", " (ancienne version gardée en .serverhome-bak).");
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, AppLanguage.Text("Could not save: ", "Impossible d’enregistrer : ") + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally { SetBusy(false); }
        }
    }
}
