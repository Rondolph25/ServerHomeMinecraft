using System;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Windows.Forms;
using Renci.SshNet;
using ServerHome;

namespace ProjetInfo
{
    internal static class PluginServerBackup
    {
        private sealed class BackupResult
        {
            public string Path { get; set; }
            public string CleanupWarning { get; set; }
        }

        internal static async void Start(Form owner, string directory, Action<bool> setBusy, Action<string> setStatus)
        {
            if (MessageBox.Show(owner,
                AppLanguage.Text("Save a complete copy of this server to this PC? Keep the server stopped until the backup finishes. This can take time and requires free space on both machines.", "Enregistrer une copie complète du serveur sur ce PC ? Gardez le serveur arrêté jusqu'à la fin. L'opération peut être longue et nécessite de l'espace libre sur les deux machines."),
                AppLanguage.Text("Back up server", "Sauvegarder le serveur"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;

            var connection = new ConnectionInfo(Form_connection.IP, Form_connection.Nom_serveur,
                new PasswordAuthenticationMethod(Form_connection.Nom_serveur, Form_connection.MotDePasseGlobal));
            setBusy(true);
            setStatus(AppLanguage.Text("Backing up the complete server to this PC...", "Sauvegarde complète du serveur sur ce PC..."));
            try
            {
                BackupResult backup = await Task.Run(() => DownloadBackup(connection, directory));
                setStatus(AppLanguage.Text("Server backup saved and verified on this PC.", "Sauvegarde du serveur enregistrée et vérifiée sur ce PC."));
                MessageBox.Show(owner, AppLanguage.Text("The server backup was saved and verified:\r\n", "La sauvegarde du serveur a été enregistrée et vérifiée :\r\n") + backup.Path
                    + AppLanguage.Text("\r\n\r\nKeep this archive before updating or migrating the server. It is not restored automatically.", "\r\n\r\nConservez cette archive avant une mise à jour ou une migration. Elle n'est pas restaurée automatiquement.")
                    + (backup.CleanupWarning == null ? string.Empty : "\r\n\r\n" + backup.CleanupWarning),
                    AppLanguage.Text("Server backup", "Sauvegarde du serveur"), MessageBoxButtons.OK, backup.CleanupWarning == null ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
            }
            catch (Exception ex)
            {
                setStatus(AppLanguage.Text("Server backup failed; no server update was performed.", "La sauvegarde a échoué ; aucune mise à jour du serveur n'a été effectuée."));
                MessageBox.Show(owner, AppLanguage.Text("Could not back up the server: ", "Impossible de sauvegarder le serveur : ") + ex.Message,
                    AppLanguage.Text("Server backup", "Sauvegarde du serveur"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally { setBusy(false); }
        }

        private static BackupResult DownloadBackup(ConnectionInfo connection, string directory)
        {
            directory = (directory ?? string.Empty).TrimEnd('/');
            int slash = directory.LastIndexOf('/');
            if (!directory.StartsWith("/", StringComparison.Ordinal) || slash <= 0
                || directory.Substring(slash + 1) == "." || directory.Substring(slash + 1) == "..")
                throw new InvalidOperationException(AppLanguage.Text("Invalid server directory.", "Dossier du serveur invalide."));

            if (HostMode.IsLocal) return LocalBackupToDisk(directory, directory.Substring(slash + 1));

            string id = Guid.NewGuid().ToString("N");
            string root = Path.Combine(AppDataPaths.Root, "Backups", "Ubuntu", AppDataPaths.SafeDirectoryName(directory.Substring(slash + 1)));
            Directory.CreateDirectory(root);
            string path = Path.Combine(root, "server-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + id + ".tar");
            string partial = path + ".partial";
            string remote = directory.Substring(0, slash) + "/.serverhome-backup-" + id + ".tar";
            var result = new BackupResult { Path = path };
            bool remoteCreated = false;
            bool complete = false;
            using (var ssh = new SshClient(connection))
            using (var sftp = new SftpClient(connection))
            {
                ssh.Connect();
                sftp.Connect();
                try
                {
                    EnsureStopped(ssh);
                    Run(ssh, "test -d " + Quote(directory) + " && test ! -L " + Quote(directory)
                        + " && bad=$(find " + Quote(directory) + " ! -type d ! -type f -print -quit) && test -z \"$bad\"",
                        AppLanguage.Text("The server contains unsupported links or special files, or cannot be inspected.", "Le serveur contient des liens ou fichiers spéciaux non pris en charge, ou ne peut pas être vérifié."));
                    VanillaPaperConversion.ValidateWorldLocation(sftp, directory);
                    Run(ssh, "umask 077; set -C; : > " + Quote(remote), AppLanguage.Text("Cannot create the temporary remote archive.", "Impossible de créer l'archive temporaire distante."));
                    remoteCreated = true;
                    Run(ssh, "tar -C " + Quote(directory) + " -cf " + Quote(remote) + " . && tar -C " + Quote(directory) + " -df " + Quote(remote),
                        AppLanguage.Text("Could not create or verify the remote archive; the server may have changed.", "Impossible de créer ou vérifier l'archive distante ; le serveur a peut-être changé."));
                    EnsureStopped(ssh);
                    // Comparer les empreintes des archives distante et locale avant de valider la copie.
                    string remoteHash = Run(ssh, "sha256sum -- " + Quote(remote), AppLanguage.Text("Could not verify the remote backup.", "Impossible de vérifier la sauvegarde distante.")).Trim().Split(' ')[0];
                    using (var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        sftp.DownloadFile(remote, output);
                    string localHash;
                    using (var input = File.OpenRead(partial))
                    using (var sha = SHA256.Create())
                        localHash = BitConverter.ToString(sha.ComputeHash(input)).Replace("-", string.Empty).ToLowerInvariant();
                    if (!string.Equals(remoteHash, localHash, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException(AppLanguage.Text("The local archive does not match the remote archive.", "L'archive locale ne correspond pas à l'archive distante."));
                    EnsureStopped(ssh);
                    Run(ssh, "tar -C " + Quote(directory) + " -df " + Quote(remote), AppLanguage.Text("Server files changed during the backup.", "Les fichiers du serveur ont changé pendant la sauvegarde."));
                    File.Move(partial, path);
                    complete = true;
                }
                finally
                {
                    if (remoteCreated)
                    {
                        try { Run(ssh, "rm -f -- " + Quote(remote), AppLanguage.Text("Cannot remove the temporary remote archive.", "Impossible de supprimer l'archive temporaire distante.")); }
                        catch (Exception ex)
                        {
                            result.CleanupWarning = AppLanguage.Text("The temporary remote archive could not be removed: ", "L'archive temporaire distante n'a pas pu être supprimée : ") + remote + ". " + ex.Message;
                            Form_connection.LogToFile(result.CleanupWarning);
                        }
                    }
                    if (!complete && File.Exists(partial))
                    {
                        try { File.Delete(partial); }
                        catch (IOException ex) { Form_connection.LogToFile("Cannot remove partial local server backup: " + ex.Message); }
                        catch (UnauthorizedAccessException ex) { Form_connection.LogToFile("Cannot remove partial local server backup: " + ex.Message); }
                    }
                }
            }
            return result;
        }

        // Mode local : le serveur est déjà sur ce PC, on crée simplement l'archive et on la vérifie.
        private static BackupResult LocalBackupToDisk(string directory, string name)
        {
            string real = HostMode.ToWindows(directory);
            if (!Directory.Exists(real)) throw new IOException(AppLanguage.Text("Server directory not found.", "Dossier du serveur introuvable."));
            if (LocalProcesses.AnyServerJavaRunning())
                throw new InvalidOperationException(AppLanguage.Text("A Java process is running. Stop the server and keep it stopped during backup.", "Un processus Java est actif. Arrêtez le serveur pendant toute la sauvegarde."));
            string root = Path.Combine(AppDataPaths.Root, "Backups", "Local", AppDataPaths.SafeDirectoryName(name));
            Directory.CreateDirectory(root);
            string path = Path.Combine(root, "server-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N") + ".tar.gz");
            string partial = path + ".partial";
            bool complete = false;
            try
            {
                string error;
                if (LocalBackup.Tar("-C \"" + real + "\" -czf \"" + partial + "\" .", out error) != 0)
                    throw new IOException(AppLanguage.Text("Could not create the archive. ", "Impossible de créer l'archive. ") + error);
                if (LocalBackup.Tar("-tzf \"" + partial + "\"", out error) != 0)
                    throw new InvalidDataException(AppLanguage.Text("The archive could not be verified.", "L'archive n'a pas pu être vérifiée."));
                File.Move(partial, path);
                complete = true;
            }
            finally
            {
                if (!complete && File.Exists(partial))
                {
                    try { File.Delete(partial); }
                    catch (IOException ex) { Form_connection.LogToFile("Cannot remove partial local server backup: " + ex.Message); }
                    catch (UnauthorizedAccessException ex) { Form_connection.LogToFile("Cannot remove partial local server backup: " + ex.Message); }
                }
            }
            return new BackupResult { Path = path };
        }

        private static void EnsureStopped(SshClient ssh)
        {
            using (var command = ssh.CreateCommand("pgrep -f '[j]ava' >/dev/null"))
            {
                command.Execute();
                if (command.ExitStatus == 0)
                    throw new InvalidOperationException(AppLanguage.Text("A Java process is running. Stop the server and keep it stopped during backup.", "Un processus Java est actif. Arrêtez le serveur pendant toute la sauvegarde."));
                if (command.ExitStatus != 1)
                    throw new InvalidOperationException(AppLanguage.Text("Could not check whether the server is stopped: ", "Impossible de vérifier si le serveur est arrêté : ") + command.Error);
            }
        }

        private static string Run(SshClient ssh, string text, string error)
        {
            using (var command = ssh.CreateCommand(text))
            {
                command.CommandTimeout = TimeSpan.FromHours(4);
                string output = command.Execute();
                if (command.ExitStatus != 0)
                    throw new IOException(error + " " + command.Error);
                return output;
            }
        }

        private static string Quote(string value)
        {
            return "'" + value.Replace("'", "'\\''") + "'";
        }
    }
}
