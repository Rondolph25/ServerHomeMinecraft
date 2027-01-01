using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.IO.Compression;
using System.Windows.Forms;
using Renci.SshNet;

namespace ProjetInfo
{
    public partial class Form_choix_versions
    {
        // Envoie récursivement le dossier local, prépare les fichiers du serveur et actualise l’interface.
        private async Task<bool> UploadSelectedFolderAsync(string selectedPath = null, bool verifyLocalModpack = true, bool finalizeServerFiles = true, bool prepareStartupScripts = true, bool preserveServerConfiguration = false, bool recordFabricModInventory = false)
        {
            string localPath = string.IsNullOrWhiteSpace(selectedPath) ? txtb_url.Text : selectedPath;
            if (!Directory.Exists(localPath))
            {
                MessageBox.Show(ProjetInfo.AppLanguage.Text("The selected folder does not exist.", "Le dossier sélectionné n’existe pas."), ProjetInfo.AppLanguage.Text("Upload", "Envoyer"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }

            if (chkBox_modpack.Checked && verifyLocalModpack && !await EnsureModpackJavaRuntimeAsync(localPath))
                return false;

            // Un transfert de modpack conserve les mondes existants sur le serveur distant.
            bool preserveWorldSaves = chkBox_modpack.Checked;
            if (recordFabricModInventory && !preserveWorldSaves)
                throw new InvalidOperationException(ProjetInfo.AppLanguage.Text("Fabric mod inventory requires a modpack upload.", "L’inventaire des mods Fabric nécessite le transfert d’un modpack."));
            SetTransferStatus(preserveWorldSaves ? ProjetInfo.AppLanguage.Text("Preparing upload. World-save folders are being preserved...", "Préparation du transfert. Les dossiers de sauvegarde du monde sont conservés...") : ProjetInfo.AppLanguage.Text("Preparing upload...", "Préparation du transfert..."), 0);

            var connectionInfo = new ConnectionInfo(Form_connection.IP, Form_connection.Nom_serveur, new PasswordAuthenticationMethod(Form_connection.Nom_serveur, Form_connection.MotDePasseGlobal));
            string remoteDirectory = $"/home/{Form_connection.Nom_serveur}/VosServeurs/{Nom}";
            string localArchivePath = preserveWorldSaves
                ? Path.Combine(AppDataPaths.Temporary, "serverhome-upload-" + Guid.NewGuid().ToString("N") + ".zip")
                : null;
            string remoteArchivePath = preserveWorldSaves
                ? remoteDirectory.TrimEnd('/') + "/.serverhome-upload-" + Guid.NewGuid().ToString("N") + ".zip"
                : null;
            var previousCursor = Cursor;
            Cursor = Cursors.WaitCursor;
            try
            {
                await Task.Run(() =>
                {
                    using (var sftp = new SftpClient(connectionInfo))
                    {
                        sftp.Connect();
                        if (!sftp.Exists(remoteDirectory))
                            sftp.CreateDirectory(remoteDirectory);
                        if (recordFabricModInventory && sftp.Exists(remoteDirectory.TrimEnd('/') + "/" + FabricModInventoryName))
                            throw new InvalidOperationException(ProjetInfo.AppLanguage.Text("A Fabric mod inventory already exists for this server. It cannot be replaced by a new installation.", "Un inventaire de mods Fabric existe déjà pour ce serveur. Une nouvelle installation ne peut pas le remplacer."));
                        preservedWorldNameForInstall = ReadRemoteWorldName(sftp, remoteDirectory);
                        string[] files = GetServerUploadFiles(localPath, preserveWorldSaves, preservedWorldNameForInstall, preserveServerConfiguration);
                        if (files.Length == 0)
                            throw new InvalidOperationException(ProjetInfo.AppLanguage.Text("The selected modpack version contains no files that can be safely uploaded.", "La version du modpack sélectionnée ne contient aucun fichier pouvant être transféré en sécurité."));
                        long totalBytes = files.Sum(file => new FileInfo(file).Length);

                        if (preserveWorldSaves)
                        {
                            SetTransferStatus(ProjetInfo.AppLanguage.Text("Packaging ", "Préparation de ") + files.Length + ProjetInfo.AppLanguage.Text(" modpack files for a single SFTP transfer...", " fichiers du modpack pour un seul transfert SFTP..."), 0);
                            CreateModpackUploadArchive(localPath, files, localArchivePath, totalBytes, recordFabricModInventory);
                            long archiveLength = new FileInfo(localArchivePath).Length;
                            using (var archiveStream = new FileStream(localArchivePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                            {
                                sftp.UploadFile(archiveStream, remoteArchivePath, true, transferred =>
                                {
                                    int percent = archiveLength == 0 ? 100 : (int)(Math.Min((long)transferred, archiveLength) * 100 / archiveLength);
                                    SetTransferStatus(string.Format(ProjetInfo.AppLanguage.Text("{0}% uploaded — {1}% remaining | modpack package", "{0}% envoyés — {1}% restants | archive du modpack"), percent, 100 - percent), percent);
                                });
                            }
                        }
                        else
                        {
                            UploadDirectory(sftp, localPath, remoteDirectory, files, totalBytes, preserveWorldSaves, preservedWorldNameForInstall, preserveServerConfiguration);
                            if (finalizeServerFiles)
                            {
                                SetTransferStatus(ProjetInfo.AppLanguage.Text("Finalizing server files...", "Finalisation des fichiers serveur..."), 100);
                                FinalizeTransferredServerFiles(sftp, remoteDirectory, preservedWorldNameForInstall);
                            }
                        }
                        sftp.Disconnect();
                    }
                });

                if (preserveWorldSaves)
                {
                    string extractMarker = "__MODPACK_EXTRACTED__" + Guid.NewGuid().ToString("N");
                    string extractCommand = "python3 -c " + QuoteShellArgument("import sys,zipfile; zipfile.ZipFile(sys.argv[1]).extractall(sys.argv[2])")
                        + " " + QuoteShellArgument(remoteArchivePath) + " " + QuoteShellArgument(remoteDirectory)
                        + " && rm -f -- " + QuoteShellArgument(remoteArchivePath);
                    if (!await RunShellCommandAndWaitAsync(extractCommand, extractMarker, 600000))
                        throw new InvalidOperationException(ProjetInfo.AppLanguage.Text("The modpack archive could not be extracted on the remote server.", "Impossible d’extraire l’archive du modpack sur le serveur distant."));

                    if (finalizeServerFiles)
                    {
                        await Task.Run(() =>
                        {
                            using (var sftp = new SftpClient(connectionInfo))
                            {
                                sftp.Connect();
                                FinalizeTransferredServerFiles(sftp, remoteDirectory, preservedWorldNameForInstall);
                                sftp.Disconnect();
                            }
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                SetTransferStatus(ProjetInfo.AppLanguage.Text("Upload failed", "Échec du transfert"), progressBar_transfer.Value);
                MessageBox.Show(ProjetInfo.AppLanguage.Text("Transfer failed: ", "Échec du transfert : ") + ex.Message, ProjetInfo.AppLanguage.Text("SFTP Error", "Erreur SFTP"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
            finally
            {
                Cursor = previousCursor;
                if (localArchivePath != null && File.Exists(localArchivePath))
                {
                    try
                    {
                        File.Delete(localArchivePath);
                    }
                    catch (IOException ex)
                    {
                        Form_connection.LogToFile("Could not remove temporary modpack upload archive: " + ex.Message);
                    }
                    catch (UnauthorizedAccessException ex)
                    {
                        Form_connection.LogToFile("Could not remove temporary modpack upload archive: " + ex.Message);
                    }
                }
            }

            SetTransferStatus(ProjetInfo.AppLanguage.Text("Upload complete — 100% (0% remaining)", "Transfert terminé — 100 % (0 % restant)"), 100);
            SetTransferStatus(ProjetInfo.AppLanguage.Text("Checking SSH connection...", "Vérification de la connexion SSH..."), 100);
            if (!await EnsureShellResponsiveAsync())
            {
                MessageBox.Show(ProjetInfo.AppLanguage.Text("The transfer finished, but SSH is not responding. Check the connection and try again.", "Le transfert est terminé, mais SSH ne répond pas. Vérifiez la connexion et réessayez."), ProjetInfo.AppLanguage.Text("SSH Connection", "Connexion SSH"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }

            if (prepareStartupScripts && !await PrepareServerScriptsAsync())
            {
                MessageBox.Show(ProjetInfo.AppLanguage.Text("The files were uploaded, but the startup scripts could not be prepared. Check the terminal before continuing.", "Les fichiers ont été envoyés, mais les scripts de démarrage n’ont pas pu être préparés. Vérifiez le terminal avant de continuer."), ProjetInfo.AppLanguage.Text("Upload", "Envoyer"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }

            return true;
        }

        // Uniformise le script de démarrage et dépose l’EULA et les propriétés du serveur.
        private static string ReadRemoteWorldName(SftpClient sftp, string remoteDirectory)
        {
            string propertiesPath = remoteDirectory.TrimEnd('/') + "/server.properties";
            if (!sftp.Exists(propertiesPath))
                return null;

            using (var stream = new MemoryStream())
            {
                sftp.DownloadFile(propertiesPath, stream);
                string contents = Encoding.UTF8.GetString(stream.ToArray());
                Match match = Regex.Match(contents, @"(?m)^\s*level-name\s*=\s*(?<name>[^\r\n#]+)");
                return match.Success ? match.Groups["name"].Value.Trim() : null;
            }
        }

        private void FinalizeTransferredServerFiles(SftpClient sftp, string remoteDirectory, string preservedWorldName = null)
        {
            string startFile = remoteDirectory.TrimEnd('/') + "/start.sh";
            string runFile = remoteDirectory.TrimEnd('/') + "/run.sh";
            if (!sftp.Exists(startFile) && sftp.Exists(runFile))
                sftp.RenameFile(runFile, startFile);

            byte[] eulaContents = Encoding.UTF8.GetBytes("eula=true\n");
            using (var eulaStream = new MemoryStream(eulaContents))
                sftp.UploadFile(eulaStream, remoteDirectory.TrimEnd('/') + "/eula.txt", true);

            string propertiesPath = remoteDirectory.TrimEnd('/') + "/server.properties";
            string propertiesExamplePath = remoteDirectory.TrimEnd('/') + "/server.properties.example";
            if (sftp.Exists(remoteDirectory.TrimEnd('/') + "/variables.txt") && sftp.Exists(propertiesPath))
                return;

            byte[] propertiesContents;
            if (sftp.Exists(remoteDirectory.TrimEnd('/') + "/variables.txt") && sftp.Exists(propertiesExamplePath))
            {
                using (var example = new MemoryStream())
                {
                    sftp.DownloadFile(propertiesExamplePath, example);
                    propertiesContents = example.ToArray();
                }
            }
            else
                propertiesContents = EmbeddedServerFiles.ReadAllBytes("server.properties");
            if (!string.IsNullOrWhiteSpace(preservedWorldName))
            {
                string propertiesText = Encoding.UTF8.GetString(propertiesContents);
                Match levelName = Regex.Match(propertiesText, @"(?m)^\s*level-name\s*=");
                if (levelName.Success)
                    propertiesText = Regex.Replace(propertiesText, @"(?m)^\s*level-name\s*=.*$", "level-name=" + preservedWorldName);
                else
                    propertiesText += (propertiesText.EndsWith("\n", StringComparison.Ordinal) ? string.Empty : "\n") + "level-name=" + preservedWorldName + "\n";
                propertiesContents = Encoding.UTF8.GetBytes(propertiesText);
            }
            using (var propertiesStream = new MemoryStream(propertiesContents))
                sftp.UploadFile(propertiesStream, remoteDirectory.TrimEnd('/') + "/server.properties", true);

            string remoteJvmArguments = remoteDirectory.TrimEnd('/') + "/user_jvm_args.txt";
            if (!sftp.Exists(remoteDirectory.TrimEnd('/') + "/variables.txt") && !sftp.Exists(remoteJvmArguments))
            {
                using (var jvmStream = EmbeddedServerFiles.OpenRead("user_jvm_args.txt"))
                    sftp.UploadFile(jvmStream, remoteJvmArguments, true);
            }
        }

        // Envoie les fichiers avec SFTP et calcule la progression à partir des octets transférés.
        private void UploadDirectory(SftpClient sftp, string localRoot, string remoteRoot, string[] files, long totalBytes, bool preserveWorldSaves, string preservedWorldName, bool preserveServerConfiguration)
        {
            foreach (string directory in Directory.GetDirectories(localRoot, "*", SearchOption.AllDirectories))
            {
                string relativeDirectory = GetRelativePath(localRoot, directory).Replace("\\", "/");
                if (preserveWorldSaves && IsWorldSavePath(relativeDirectory, preservedWorldName))
                    continue;
                EnsureDirectoryExists(sftp, remoteRoot.TrimEnd('/') + "/" + relativeDirectory);
            }

            long uploadedBytes = 0;
            int completedFiles = 0;
            int lastReportedPercent = -1;
            foreach (string file in files)
            {
                string relativeFilePath = GetRelativePath(localRoot, file).Replace("\\", "/");
                if (ShouldPreserveModpackUpdatePath(relativeFilePath, preserveWorldSaves, preservedWorldName, preserveServerConfiguration))
                    continue;
                string remoteFile = remoteRoot.TrimEnd('/') + "/" + relativeFilePath;
                int separator = remoteFile.LastIndexOf('/');
                EnsureDirectoryExists(sftp, remoteFile.Substring(0, separator));

                long fileLength = new FileInfo(file).Length;
                long lastFileBytes = 0;
                using (var fileStream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    sftp.UploadFile(fileStream, remoteFile, true, transferred =>
                    {
                        long currentFileBytes = Math.Min((long)transferred, fileLength);
                        long delta = currentFileBytes - lastFileBytes;
                        if (delta > 0)
                        {
                            uploadedBytes += delta;
                            lastFileBytes = currentFileBytes;
                        }

                        int percent = totalBytes == 0 ? 0 : (int)(uploadedBytes * 100 / totalBytes);
                        if (percent != lastReportedPercent)
                        {
                            lastReportedPercent = percent;
                            ReportFileProgress(percent, completedFiles, files.Length, Path.GetFileName(file));
                        }
                    });
                }

                uploadedBytes += fileLength - lastFileBytes;
                completedFiles++;
                int completedPercent = totalBytes == 0 ? (files.Length == 0 ? 100 : completedFiles * 100 / files.Length) : (int)(uploadedBytes * 100 / totalBytes);
                lastReportedPercent = completedPercent;
                ReportFileProgress(completedPercent, completedFiles, files.Length, Path.GetFileName(file));
            }

            SetTransferStatus(ProjetInfo.AppLanguage.Text("File upload complete", "Transfert des fichiers terminé"), 100);
        }

        private void CreateModpackUploadArchive(string localRoot, string[] files, string archivePath, long totalBytes, bool recordFabricModInventory)
        {
            CreateModpackUploadArchiveCore(localRoot, files, archivePath, totalBytes, recordFabricModInventory,
                message => SetTransferStatus(message, 0));
        }

        private static void CreateModpackUploadArchiveCore(string localRoot, string[] files, string archivePath, long totalBytes,
            bool recordFabricModInventory, Action<string> reportProgress)
        {
            long packagedBytes = 0;
            var inventory = recordFabricModInventory ? new FabricModInventory { FormatVersion = 1 } : null;
            var modPaths = new HashSet<string>(StringComparer.Ordinal);
            using (var archiveStream = new FileStream(archivePath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            using (var archive = new ZipArchive(archiveStream, ZipArchiveMode.Create))
            {
                foreach (string file in files)
                {
                    string relativePath = GetRelativePath(localRoot, file).Replace('\\', '/');
                    if (inventory != null && string.Equals(relativePath, FabricModInventoryName, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The pack contains a reserved ServerHome inventory file.", "Le pack contient un fichier d’inventaire réservé à ServerHome."));
                    bool isMod = inventory != null && relativePath.StartsWith("mods/", StringComparison.Ordinal)
                        && relativePath.EndsWith(".jar", StringComparison.OrdinalIgnoreCase);
                    if (isMod && !modPaths.Add(relativePath))
                        throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The Fabric pack contains duplicate mod paths: ", "Le pack Fabric contient des chemins de mods en double : ") + relativePath);
                    ZipArchiveEntry entry = archive.CreateEntry(relativePath, CompressionLevel.NoCompression);
                    using (Stream source = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
                    using (Stream destination = entry.Open())
                    {
                        if (isMod)
                        {
                            using (SHA256 hash = SHA256.Create())
                            using (var hashingStream = new CryptoStream(destination, hash, CryptoStreamMode.Write))
                            {
                                source.CopyTo(hashingStream);
                                hashingStream.FlushFinalBlock();
                                inventory.Mods.Add(new FabricInventoryMod
                                {
                                    Path = relativePath,
                                    Sha256 = BitConverter.ToString(hash.Hash).Replace("-", "").ToLowerInvariant()
                                });
                            }
                        }
                        else
                            source.CopyTo(destination);
                    }

                    packagedBytes += new FileInfo(file).Length;
                    int percent = totalBytes == 0 ? 100 : (int)(packagedBytes * 100 / totalBytes);
                    if (reportProgress != null)
                        reportProgress(ProjetInfo.AppLanguage.Text("Preparing modpack package: ", "Préparation de l’archive du modpack : ") + percent + "% | " + Path.GetFileName(file));
                }
                if (inventory != null)
                {
                    ZipArchiveEntry inventoryEntry = archive.CreateEntry(FabricModInventoryName, CompressionLevel.NoCompression);
                    using (Stream output = inventoryEntry.Open())
                        new DataContractJsonSerializer(typeof(FabricModInventory)).WriteObject(output, inventory);
                }
            }
        }

        // Présente le pourcentage effectué, le reste à envoyer et le fichier courant.
        private void ReportFileProgress(int percent, int completedFiles, int totalFiles, string fileName)
        {
            int remaining = 100 - percent;
            SetTransferStatus(string.Format(ProjetInfo.AppLanguage.Text("{0}% uploaded — {1}% remaining | {2}/{3} | {4}", "{0}% envoyés — {1}% restants | {2}/{3} | {4}"), percent, remaining, completedFiles, totalFiles, fileName), percent);
        }

        // Met à jour le texte et la barre de progression depuis le thread de l’interface.
        private void SetTransferStatus(string status, int percent)
        {
            if (IsDisposed || !IsHandleCreated)
                return;

            if (InvokeRequired)
            {
                BeginInvoke(new Action(() => SetTransferStatus(status, percent)));
                return;
            }

            lbl_transferProgress.Text = status;
            progressBar_transfer.Value = Math.Max(progressBar_transfer.Minimum, Math.Min(progressBar_transfer.Maximum, percent));
            if (installationOverlay != null)
                installationOverlay.SetProgress(status, percent);
        }

        private static string[] GetServerUploadFiles(string rootPath, bool preserveWorldSaves, string preservedWorldName, bool preserveServerConfiguration)
        {
            var files = new List<string>();
            CollectServerUploadFiles(rootPath, rootPath, files, preserveWorldSaves, preservedWorldName, preserveServerConfiguration);
            return files.ToArray();
        }

        private static void CollectServerUploadFiles(string rootPath, string currentDirectory, List<string> files, bool preserveWorldSaves, string preservedWorldName, bool preserveServerConfiguration)
        {
            foreach (string file in Directory.GetFiles(currentDirectory))
            {
                string relativeFile = GetRelativePath(rootPath, file).Replace('\\', '/');
                if (!ShouldPreserveModpackUpdatePath(relativeFile, preserveWorldSaves, preservedWorldName, preserveServerConfiguration))
                    files.Add(file);
            }

            foreach (string directory in Directory.GetDirectories(currentDirectory))
            {
                if ((new DirectoryInfo(directory).Attributes & FileAttributes.ReparsePoint) != 0)
                    continue;
                string relativeDirectory = GetRelativePath(rootPath, directory).Replace('\\', '/');
                if (preserveWorldSaves && IsWorldSavePath(relativeDirectory, preservedWorldName))
                    continue;
                CollectServerUploadFiles(rootPath, directory, files, preserveWorldSaves, preservedWorldName, preserveServerConfiguration);
            }
        }

        private static bool ShouldPreserveModpackUpdatePath(string relativePath, bool preserveWorldSaves, string preservedWorldName, bool preserveServerConfiguration)
        {
            if (!preserveWorldSaves)
                return false;
            // Ces fichiers sont exclus de l'envoi pour ne pas écraser les données déjà présentes sur le serveur.
            if (IsWorldSavePath(relativePath, preservedWorldName))
                return true;
            if (string.Equals(Path.GetFileName(relativePath), "user.json", StringComparison.OrdinalIgnoreCase))
                return true;
            if (!preserveServerConfiguration || relativePath.IndexOf('/') >= 0)
                return false;

            return PreservedModpackConfigurationFiles.Contains(relativePath);
        }

        private static bool IsWorldSavePath(string relativePath, string preservedWorldName)
        {
            string normalized = relativePath.Replace('\\', '/').TrimEnd('/');
            var worldRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "world", "world_nether", "world_the_end"
            };
            if (!string.IsNullOrWhiteSpace(preservedWorldName))
            {
                string configuredWorld = preservedWorldName.Trim().Replace('\\', '/').Trim('/');
                if (configuredWorld.Split('/').All(part => part != "." && part != ".."))
                {
                    worldRoots.Add(configuredWorld);
                    worldRoots.Add(configuredWorld + "_nether");
                    worldRoots.Add(configuredWorld + "_the_end");
                }
            }

            return worldRoots.Any(world => string.Equals(normalized, world, StringComparison.OrdinalIgnoreCase)
                || normalized.StartsWith(world + "/", StringComparison.OrdinalIgnoreCase));
        }

        // Calcule le chemin d’un fichier par rapport à la racine du dossier transféré.
        private static string GetRelativePath(string rootPath, string fullPath)
        {
            Uri rootUri = new Uri(rootPath.EndsWith("\\") ? rootPath : rootPath + "\\");
            Uri fullPathUri = new Uri(fullPath);
            return Uri.UnescapeDataString(rootUri.MakeRelativeUri(fullPathUri).ToString().Replace('/', Path.DirectorySeparatorChar));
        }
        // Crée récursivement les répertoires distants manquants avant un envoi.
        private void EnsureDirectoryExists(SftpClient sftp, string remoteDir)
        {
            if (string.IsNullOrEmpty(remoteDir) || remoteDir == "/") return;
            if (sftp.Exists(remoteDir)) return;

            string parentDir = Path.GetDirectoryName(remoteDir)?.Replace("\\", "/");
            if (!string.IsNullOrEmpty(parentDir) && parentDir != remoteDir)
            {
                EnsureDirectoryExists(sftp, parentDir);
            }
            sftp.CreateDirectory(remoteDir);
        }
    }
}
