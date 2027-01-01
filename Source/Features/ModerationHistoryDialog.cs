using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Renci.SshNet;

namespace ProjetInfo
{
    internal sealed class ModerationHistoryDialog : Form
    {
        private readonly string directory;
        private readonly RichTextBox bans = new RichTextBox { Dock = DockStyle.Fill, ReadOnly = true, DetectUrls = false };
        private readonly RichTextBox kicks = new RichTextBox { Dock = DockStyle.Fill, ReadOnly = true, DetectUrls = false };
        private readonly Label status = new Label { Dock = DockStyle.Top, Height = 56, Padding = new Padding(8) };
        private readonly Button refresh = new Button { Text = AppLanguage.Text("Refresh", "Actualiser"), AutoSize = true };
        private bool busy;

        internal ModerationHistoryDialog(string directory)
        {
            this.directory = directory;
            Text = AppLanguage.Text("Bans and kicks / reasons", "Bans et kicks / motifs");
            ClientSize = new Size(900, 620);
            MinimumSize = new Size(650, 450);
            StartPosition = FormStartPosition.CenterParent;
            var tabs = new TabControl { Dock = DockStyle.Fill };
            var banPage = new TabPage(AppLanguage.Text("Ban entries", "Bannissements enregistrés"));
            var kickPage = new TabPage(AppLanguage.Text("Bans, kicks and commands from logs", "Bans, kicks et commandes (logs)"));
            banPage.Controls.Add(bans); kickPage.Controls.Add(kicks);
            tabs.TabPages.Add(banPage); tabs.TabPages.Add(kickPage);
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46, Padding = new Padding(6) };
            buttons.Controls.Add(refresh);
            refresh.Click += async (sender, e) => await RefreshAsync();
            Controls.Add(tabs); Controls.Add(status); Controls.Add(buttons);
            Shown += async (sender, e) => await RefreshAsync();
            UiTheme.Apply(this);
        }

        private async Task RefreshAsync()
        {
            if (busy) return;
            busy = true; refresh.Enabled = false;
            status.Text = AppLanguage.Text("Reading ban entries and collecting moderation history...", "Lecture des bannissements et collecte de l’historique de modération...");
            bans.Clear(); kicks.Clear();
            try
            {
                string text = await Task.Run(() => ReadBans(directory));
                if (IsDisposed) return;
                bans.Text = text;
                string warning = await Task.Run(() => PlayerHistory.CollectForModeration(directory));
                if (IsDisposed) return;
                string history = await Task.Run(() => PlayerHistory.ReadModerationHistory(directory));
                if (IsDisposed) return;
                kicks.Text = history;
                status.Text = warning ?? AppLanguage.Text("Read-only view. The first tab is the server's ban list (may contain expired bans); the second one is rebuilt from the logs (console, operators, plugins). No sanction commands are sent.", "Vue en lecture seule. Le premier onglet est la liste de bans du serveur (peut contenir des bans expirés) ; le second est reconstitué depuis les logs (console, opérateurs, plugins). Aucune commande de sanction envoyée.");
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is SerializationException || ex is InvalidOperationException || ex is ArgumentException || ex is Renci.SshNet.Common.SshException || ex is System.Net.Sockets.SocketException)
            {
                Form_connection.LogToFile("Moderation history failed: " + ex.Message);
                if (!IsDisposed)
                {
                    status.Text = AppLanguage.Text("Moderation data unavailable: ", "Données de modération indisponibles : ") + ex.Message;
                    MessageBox.Show(this, status.Text, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
            finally { busy = false; if (!IsDisposed) refresh.Enabled = true; }
        }

        private static string ReadBans(string directory)
        {
            var info = new ConnectionInfo(Form_connection.IP, Form_connection.Nom_serveur,
                new PasswordAuthenticationMethod(Form_connection.Nom_serveur, Form_connection.MotDePasseGlobal)) { Timeout = TimeSpan.FromSeconds(10) };
            using (var sftp = new SftpClient(info))
            {
                sftp.OperationTimeout = TimeSpan.FromSeconds(15); sftp.Connect();
                string path = directory.TrimEnd('/') + "/banned-players.json";
                if (!sftp.Exists(path)) return AppLanguage.Text("The server has no banned-players.json file. This does not confirm the absence of plugin-managed bans.", "Le serveur n’a pas de fichier banned-players.json. Cela ne confirme pas l’absence de bans gérés par des plugins.");
                using (var input = sftp.OpenRead(path))
                using (var buffer = new MemoryStream())
                {
                    var bytes = new byte[8192]; int count;
                    while ((count = input.Read(bytes, 0, bytes.Length)) > 0)
                    {
                        if (buffer.Length + count > 10 * 1024 * 1024) throw new InvalidDataException(AppLanguage.Text("Ban list exceeds its size limit.", "La liste des bannissements dépasse sa limite de taille."));
                        buffer.Write(bytes, 0, count);
                    }
                    buffer.Position = 0;
                    var records = (List<PlayerBanRecord>)new DataContractJsonSerializer(typeof(List<PlayerBanRecord>)).ReadObject(buffer);
                    if (records == null) throw new InvalidDataException(AppLanguage.Text("Invalid ban list.", "Liste de bannissements invalide."));
                    var output = new StringBuilder();
                    output.AppendLine(AppLanguage.Text("Entries from banned-players.json, not a complete ban history. Expired entries may remain; plugin databases and IP bans are not included.", "Entrées de banned-players.json, pas un historique complet. Des entrées expirées peuvent rester ; bases de plugins et bans IP non inclus."));
                    foreach (var record in records)
                    {
                        Guid uuid;
                        if (record == null || !Guid.TryParse(record.Uuid, out uuid) || string.IsNullOrWhiteSpace(record.Name))
                            throw new InvalidDataException(AppLanguage.Text("Invalid banned player entry.", "Entrée de joueur banni invalide."));
                        output.AppendLine().AppendLine(record.Name + " | UUID: " + uuid.ToString("D"));
                        output.AppendLine(AppLanguage.Text("Date: ", "Date : ") + record.Created + AppLanguage.Text(" | By: ", " | Par : ") + record.Source);
                        output.AppendLine(AppLanguage.Text("Expires: ", "Expiration : ") + record.Expires);
                        output.AppendLine(AppLanguage.Text("Reason: ", "Motif : ") + (string.IsNullOrWhiteSpace(record.Reason) ? AppLanguage.Text("Not recorded", "Non enregistré") : record.Reason));
                    }
                    if (records.Count == 0) output.AppendLine(AppLanguage.Text("No entries in this file.", "Aucune entrée dans ce fichier."));
                    return output.ToString();
                }
            }
        }
    }
}
