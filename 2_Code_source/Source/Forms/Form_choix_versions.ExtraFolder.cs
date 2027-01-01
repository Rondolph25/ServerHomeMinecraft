using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using Renci.SshNet;

namespace ProjetInfo
{
    public partial class Form_choix_versions
    {
        private Label lbl_extra;
        private Label lbl_extraDest;
        private TextBox txtb_extra;
        private TextBox txtb_extraDest;
        private Button btn_extraFolder;
        private Button btn_extraFile;
        private Button btn_extraApply;

        private static readonly Regex ExtraDestinationSegment = new Regex(@"^[A-Za-z0-9._+()\-][A-Za-z0-9._+()\- ]*$", RegexOptions.Compiled);

        // Dossier ou fichier supplémentaire (ex. un mod) envoyé en plus de la mise à jour.
        private sealed class ExtraUploadRequest
        {
            public string LocalPath;
            public string Destination;
            public readonly List<KeyValuePair<string, string>> Files = new List<KeyValuePair<string, string>>();
        }

        private void InitializeExtraFolderControls()
        {
            if (!modpackUpdateMode)
                return;

            lbl_extra = new Label { AutoSize = false, Size = new Size(400, 18), Visible = false, Text = ProjetInfo.AppLanguage.Text("Extra folder or mod (optional, overwrites existing):", "Dossier ou mod en plus (facultatif, écrase l’existant) :") };
            lbl_extraDest = new Label { AutoSize = false, Size = new Size(300, 18), Visible = false, Text = ProjetInfo.AppLanguage.Text("Server destination (empty = root):", "Destination serveur (vide = racine) :") };
            txtb_extra = new TextBox { Size = new Size(230, 20), Visible = false };
            txtb_extraDest = new TextBox { Size = new Size(170, 20), Visible = false };
            btn_extraFolder = new Button { Size = new Size(78, 26), Visible = false, UseVisualStyleBackColor = true, Text = ProjetInfo.AppLanguage.Text("Folder...", "Dossier...") };
            btn_extraFile = new Button { Size = new Size(78, 26), Visible = false, UseVisualStyleBackColor = true, Text = ProjetInfo.AppLanguage.Text("File...", "Fichier...") };
            btn_extraApply = new Button { Size = new Size(124, 26), Visible = false, UseVisualStyleBackColor = true, Text = ProjetInfo.AppLanguage.Text("Add only", "Ajouter seul") };
            btn_extraFolder.Click += btn_extraFolder_Click;
            btn_extraFile.Click += btn_extraFile_Click;
            btn_extraApply.Click += btn_extraApply_Click;
            Controls.AddRange(new Control[] { lbl_extra, lbl_extraDest, txtb_extra, txtb_extraDest, btn_extraFolder, btn_extraFile, btn_extraApply });
        }

        // Place la zone sous le choix du dossier local et décale le bas de la fenêtre si l’espace manque.
        private void LayoutExtraFolderControls(int folderRowTop)
        {
            if (lbl_extra == null)
                return;

            bool show = chkBox_modpack.Checked;
            foreach (Control control in new Control[] { lbl_extra, lbl_extraDest, txtb_extra, txtb_extraDest, btn_extraFolder, btn_extraFile, btn_extraApply })
                control.Visible = show;

            int top = folderRowTop + 56;
            lbl_extra.Location = new Point(32, top);
            lbl_extraDest.Location = new Point(440, top);
            int row = top + 22;
            txtb_extra.Location = new Point(32, row + 3);
            btn_extraFolder.Location = new Point(268, row);
            btn_extraFile.Location = new Point(352, row);
            txtb_extraDest.Location = new Point(440, row + 3);
            btn_extraApply.Location = new Point(618, row);

            int shift = UsesSavedModpackIdentity ? 0 : 54;
            lbl_information.Location = new Point(32, 500 + shift);
            lbl_transferProgress.Location = new Point(32, 530 + shift);
            progressBar_transfer.Location = new Point(32, 556 + shift);
            rtb_cmd.Location = new Point(32, 578 + shift);
            rtb_cmd.Size = new Size(710, shift == 0 ? 82 : 60);
            ClientSize = new Size(780, shift == 0 ? 680 : 712);
        }

        private void btn_extraFolder_Click(object sender, EventArgs e)
        {
            using (var dialog = new FolderBrowserDialog())
            {
                dialog.Description = ProjetInfo.AppLanguage.Text("Select the extra folder to add to the server.", "Sélectionnez le dossier supplémentaire à ajouter au serveur.");
                dialog.ShowNewFolderButton = false;
                if (Directory.Exists(txtb_extra.Text))
                    dialog.SelectedPath = txtb_extra.Text;
                if (dialog.ShowDialog(this) == DialogResult.OK)
                    txtb_extra.Text = dialog.SelectedPath;
            }
        }

        private void btn_extraFile_Click(object sender, EventArgs e)
        {
            using (var dialog = new OpenFileDialog())
            {
                dialog.Title = ProjetInfo.AppLanguage.Text("Select a mod or file to add to the server.", "Sélectionnez un mod ou un fichier à ajouter au serveur.");
                dialog.Filter = ProjetInfo.AppLanguage.Text("Mods (*.jar)|*.jar|All files (*.*)|*.*", "Mods (*.jar)|*.jar|Tous les fichiers (*.*)|*.*");
                if (dialog.ShowDialog(this) != DialogResult.OK)
                    return;
                txtb_extra.Text = dialog.FileName;
                if (string.IsNullOrWhiteSpace(txtb_extraDest.Text) && string.Equals(Path.GetExtension(dialog.FileName), ".jar", StringComparison.OrdinalIgnoreCase))
                    txtb_extraDest.Text = "mods";
            }
        }

        // Ajoute seulement le dossier ou le mod supplémentaire, sans toucher au modpack.
        private async void btn_extraApply_Click(object sender, EventArgs e)
        {
            ExtraUploadRequest request;
            if (!TryPrepareExtraRequest(out request, true))
                return;

            SetInstallationBusy(true, ProjetInfo.AppLanguage.Text("Adding the extra files...", "Ajout des fichiers supplémentaires..."));
            try
            {
                await EnsureRemoteServerStoppedAsync();
                int sent = await UploadExtraAsync(request);
                AppendWorkflowMessage(string.Format(ProjetInfo.AppLanguage.Text("{0} extra file(s) added.", "{0} fichier(s) supplémentaire(s) ajouté(s)."), sent));
                SetInstallationBusy(false);
                MessageBox.Show(this, string.Format(ProjetInfo.AppLanguage.Text("{0} file(s) were added to the server.", "{0} fichier(s) ont été ajoutés au serveur."), sent),
                    ProjetInfo.AppLanguage.Text("Extra files", "Fichiers supplémentaires"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                SetInstallationBusy(false);
                SetTransferStatus(ProjetInfo.AppLanguage.Text("Extra files failed: ", "Échec des fichiers supplémentaires : ") + ex.Message, 0);
                MessageBox.Show(this, ProjetInfo.AppLanguage.Text("The extra files could not be added: ", "Impossible d’ajouter les fichiers supplémentaires : ") + ex.Message,
                    ProjetInfo.AppLanguage.Text("Extra files", "Fichiers supplémentaires"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                SetInstallationBusy(false);
            }
        }

        // Valide le chemin et la destination avant toute modification du serveur ; request reste null si rien n’est demandé.
        private bool TryPrepareExtraRequest(out ExtraUploadRequest request, bool required = false)
        {
            request = null;
            if (txtb_extra == null)
                return true;

            string path = txtb_extra.Text.Trim().Trim('"');
            if (path.Length == 0)
            {
                if (!required)
                    return true;
                MessageBox.Show(this, ProjetInfo.AppLanguage.Text("Choose an extra folder or file first.", "Choisissez d’abord un dossier ou un fichier supplémentaire."),
                    ProjetInfo.AppLanguage.Text("Extra files", "Fichiers supplémentaires"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }

            string destination;
            if (!TryNormalizeExtraDestination(txtb_extraDest.Text, out destination))
            {
                MessageBox.Show(this, ProjetInfo.AppLanguage.Text("The destination must be a relative server path such as mods or config/extra (letters, digits, . _ + ( ) - and spaces only; no \"..\").", "La destination doit être un chemin relatif du serveur, par exemple mods ou config/extra (lettres, chiffres, . _ + ( ) - et espaces uniquement ; pas de \"..\")."),
                    ProjetInfo.AppLanguage.Text("Extra files", "Fichiers supplémentaires"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }

            var result = new ExtraUploadRequest { LocalPath = path, Destination = destination };
            bool jarAtTop = false;
            try
            {
                if (Directory.Exists(path))
                {
                    if ((new DirectoryInfo(path).Attributes & FileAttributes.ReparsePoint) != 0)
                        throw new IOException(ProjetInfo.AppLanguage.Text("The selected folder is a link.", "Le dossier sélectionné est un lien."));
                    string root = Path.GetFullPath(path).TrimEnd('\\');
                    CollectExtraFiles(root, root, result.Files);
                    jarAtTop = result.Files.Any(file => file.Value.IndexOf('/') < 0 && file.Value.EndsWith(".jar", StringComparison.OrdinalIgnoreCase));
                }
                else if (File.Exists(path))
                {
                    if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                        throw new IOException(ProjetInfo.AppLanguage.Text("The selected file is a link.", "Le fichier sélectionné est un lien."));
                    result.Files.Add(new KeyValuePair<string, string>(path, Path.GetFileName(path)));
                }
                else
                    throw new FileNotFoundException(ProjetInfo.AppLanguage.Text("The extra folder or file does not exist.", "Le dossier ou le fichier supplémentaire n’existe pas."));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
            {
                MessageBox.Show(this, ex.Message, ProjetInfo.AppLanguage.Text("Extra files", "Fichiers supplémentaires"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }

            if (result.Files.Count == 0)
            {
                MessageBox.Show(this, ProjetInfo.AppLanguage.Text("The extra folder contains no files.", "Le dossier supplémentaire ne contient aucun fichier."),
                    ProjetInfo.AppLanguage.Text("Extra files", "Fichiers supplémentaires"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }

            string target = destination.Length == 0 ? ProjetInfo.AppLanguage.Text("the server root", "la racine du serveur") : "« " + destination + " »";
            string message = string.Format(ProjetInfo.AppLanguage.Text("Add {0} file(s) from this path to {1}?\r\n\r\n{2}\r\n\r\nFiles and folders with the same name on the server will be overwritten. World saves are always kept.", "Ajouter {0} fichier(s) depuis ce chemin vers {1} ?\r\n\r\n{2}\r\n\r\nLes fichiers et dossiers du serveur portant le même nom seront écrasés. Les mondes sont toujours conservés."), result.Files.Count, target, path);
            if (jarAtTop && destination.Length == 0)
                message += "\r\n\r\n" + ProjetInfo.AppLanguage.Text("Warning: this folder contains .jar files and the destination is empty, so they will be placed in the server root, not in mods.", "Attention : ce dossier contient des .jar et la destination est vide : ils seront placés à la racine du serveur, pas dans mods.");
            if (MessageBox.Show(this, message, ProjetInfo.AppLanguage.Text("Confirm extra files", "Confirmer les fichiers supplémentaires"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return false;

            request = result;
            return true;
        }

        private static bool TryNormalizeExtraDestination(string input, out string destination)
        {
            destination = string.Empty;
            string value = (input ?? string.Empty).Trim().Replace('\\', '/').Trim('/');
            if (value.Length == 0)
                return true;
            string[] parts = value.Split('/');
            foreach (string part in parts)
            {
                if (part.Length == 0 || part == "." || part == ".." || part != part.Trim() || !ExtraDestinationSegment.IsMatch(part))
                    return false;
            }
            destination = string.Join("/", parts);
            return true;
        }

        private static void CollectExtraFiles(string root, string current, List<KeyValuePair<string, string>> files)
        {
            foreach (string file in Directory.GetFiles(current))
            {
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                    continue;
                files.Add(new KeyValuePair<string, string>(file, file.Substring(root.Length + 1).Replace('\\', '/')));
            }
            foreach (string directory in Directory.GetDirectories(current))
            {
                if ((new DirectoryInfo(directory).Attributes & FileAttributes.ReparsePoint) != 0)
                    continue;
                CollectExtraFiles(root, directory, files);
            }
        }

        // Appelée après une mise à jour réussie : un échec ici n’annule pas la mise à jour déjà faite.
        private async Task ApplyExtraAfterUpdateAsync(ExtraUploadRequest request)
        {
            if (request == null)
                return;
            try
            {
                SetTransferStatus(ProjetInfo.AppLanguage.Text("Adding the extra files...", "Ajout des fichiers supplémentaires..."), 0);
                int sent = await UploadExtraAsync(request);
                AppendWorkflowMessage(string.Format(ProjetInfo.AppLanguage.Text("{0} extra file(s) added after the update.", "{0} fichier(s) supplémentaire(s) ajouté(s) après la mise à jour."), sent));
            }
            catch (Exception ex)
            {
                AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("Extra files failed: ", "Échec des fichiers supplémentaires : ") + ex.Message);
                MessageBox.Show(this, ProjetInfo.AppLanguage.Text("The update succeeded, but the extra files could not be added: ", "La mise à jour a réussi, mais les fichiers supplémentaires n’ont pas pu être ajoutés : ") + ex.Message + "\r\n\r\n" + ProjetInfo.AppLanguage.Text("Reopen the update screen and use \"Add only\" to retry.", "Rouvrez l’écran de mise à jour et utilisez « Ajouter seul » pour réessayer."),
                    ProjetInfo.AppLanguage.Text("Extra files", "Fichiers supplémentaires"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        // Envoie les fichiers en écrasant l’existant ; renvoie le nombre de fichiers envoyés.
        private async Task<int> UploadExtraAsync(ExtraUploadRequest request)
        {
            var connectionInfo = new ConnectionInfo(Form_connection.IP, Form_connection.Nom_serveur, new PasswordAuthenticationMethod(Form_connection.Nom_serveur, Form_connection.MotDePasseGlobal));
            string remoteRoot = "/home/" + Form_connection.Nom_serveur + "/VosServeurs/" + Nom;
            return await Task.Run(() =>
            {
                using (var sftp = new SftpClient(connectionInfo))
                {
                    sftp.Connect();
                    if (!sftp.Exists(remoteRoot))
                        throw new DirectoryNotFoundException(ProjetInfo.AppLanguage.Text("The server folder does not exist.", "Le dossier du serveur n’existe pas."));

                    string worldName = ReadRemoteWorldName(sftp, remoteRoot);
                    var items = request.Files
                        .Select(file => new KeyValuePair<string, string>(file.Key, request.Destination.Length == 0 ? file.Value : request.Destination + "/" + file.Value))
                        .Where(item => !IsWorldSavePath(item.Value, worldName))
                        .ToList();
                    if (items.Count == 0)
                        throw new InvalidOperationException(ProjetInfo.AppLanguage.Text("Every selected file targets a world save, which is always preserved.", "Tous les fichiers sélectionnés ciblent un monde, qui est toujours conservé."));

                    long totalBytes = items.Sum(item => new FileInfo(item.Key).Length);
                    long uploadedBytes = 0;
                    int completed = 0;
                    foreach (var item in items)
                    {
                        string remoteFile = remoteRoot + "/" + item.Value;
                        int separator = item.Value.LastIndexOf('/');
                        if (separator > 0)
                            EnsureExtraRemoteDirectory(sftp, remoteRoot, item.Value.Substring(0, separator));
                        PrepareExtraRemoteFile(sftp, remoteFile);

                        long fileLength = new FileInfo(item.Key).Length;
                        long lastBytes = 0;
                        string fileName = Path.GetFileName(item.Key);
                        using (var stream = new FileStream(item.Key, FileMode.Open, FileAccess.Read, FileShare.Read))
                        {
                            sftp.UploadFile(stream, remoteFile, true, transferred =>
                            {
                                long current = Math.Min((long)transferred, fileLength);
                                if (current > lastBytes)
                                {
                                    uploadedBytes += current - lastBytes;
                                    lastBytes = current;
                                }
                                ReportFileProgress(totalBytes == 0 ? 0 : (int)(uploadedBytes * 100 / totalBytes), completed, items.Count, fileName);
                            });
                        }
                        uploadedBytes += fileLength - lastBytes;
                        completed++;
                        ReportFileProgress(totalBytes == 0 ? completed * 100 / items.Count : (int)(uploadedBytes * 100 / totalBytes), completed, items.Count, fileName);
                    }
                    sftp.Disconnect();
                    return items.Count;
                }
            });
        }

        // Crée les dossiers manquants ; un fichier qui bloque le chemin est remplacé par un dossier.
        private static void EnsureExtraRemoteDirectory(SftpClient sftp, string remoteRoot, string relativeDirectory)
        {
            string current = remoteRoot;
            foreach (string part in relativeDirectory.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries))
            {
                current += "/" + part;
                if (sftp.Exists(current))
                {
                    var attributes = sftp.GetAttributes(current);
                    if (attributes.IsSymbolicLink)
                        throw new IOException(ProjetInfo.AppLanguage.Text("A symbolic link blocks the destination and was not replaced: ", "Un lien symbolique bloque la destination et n’a pas été remplacé : ") + current);
                    if (attributes.IsDirectory)
                        continue;
                    sftp.DeleteFile(current);
                }
                sftp.CreateDirectory(current);
            }
        }

        // Un dossier qui occupe l’emplacement d’un fichier est supprimé ; un fichier existant est écrasé par l’envoi.
        private static void PrepareExtraRemoteFile(SftpClient sftp, string remoteFile)
        {
            if (!sftp.Exists(remoteFile))
                return;
            var attributes = sftp.GetAttributes(remoteFile);
            if (attributes.IsSymbolicLink)
                throw new IOException(ProjetInfo.AppLanguage.Text("A symbolic link blocks the destination and was not replaced: ", "Un lien symbolique bloque la destination et n’a pas été remplacé : ") + remoteFile);
            if (attributes.IsDirectory)
                DeleteRemoteDirectoryTree(sftp, remoteFile);
        }

        private static void DeleteRemoteDirectoryTree(SftpClient sftp, string directory)
        {
            foreach (var entry in sftp.ListDirectory(directory))
            {
                if (entry.Name == "." || entry.Name == "..")
                    continue;
                if (entry.IsDirectory && !entry.IsSymbolicLink)
                    DeleteRemoteDirectoryTree(sftp, entry.FullName);
                else
                    sftp.DeleteFile(entry.FullName);
            }
            sftp.DeleteDirectory(directory);
        }
    }
}
