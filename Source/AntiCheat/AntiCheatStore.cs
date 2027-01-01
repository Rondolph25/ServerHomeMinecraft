using System;
using System.IO;
using Renci.SshNet;

namespace ProjetInfo
{
    // Stockage des données anti-cheat sur Ubuntu : /home/<utilisateur>/ServerHomeData/anticheat/<nom du serveur>/
    // Un dossier par serveur, hors du dossier du serveur lui-même : les données ne se mélangent pas entre serveurs
    // et ne sont jamais écrasées par une installation ou une mise à jour.
    internal sealed class AntiCheatStore : IDisposable
    {
        internal const string StateFile = "state.json", JournalFile = "journal.log", BaselineFile = "baseline.csv",
            SignalsFile = "signals.log", SuspectsFile = "suspects.log", InventoryFile = "inventory.log", AutoFile = "auto.cfg", ClearedFile = "cleared.log";
        private readonly SftpLease lease;
        private SftpClient sftp { get { return lease.Client; } }
        private readonly string folder;
        private bool ready;

        internal static string FolderFor(AntiCheatEndpoint endpoint)
        {
            string name = endpoint.Directory.Substring(endpoint.Directory.LastIndexOf('/') + 1);
            return ServerRegistry.DataDirectory + "/anticheat/" + ServerRegistry.EncodeName(name);
        }

        internal AntiCheatStore(AntiCheatEndpoint endpoint)
        {
            folder = FolderFor(endpoint);
            lease = Wrap(() => SshHub.Sftp(endpoint.Connection, 15));
        }

        private static void Wrap(Action action) { Wrap<object>(() => { action(); return null; }); }

        private static T Wrap<T>(Func<T> action)
        {
            try { return action(); }
            catch (Exception ex) when (ex is Renci.SshNet.Common.SshException || ex is System.Net.Sockets.SocketException)
            {
                throw new IOException(AppLanguage.Text("Server data storage failed: ", "Échec du stockage des données sur le serveur : ") + ex.Message, ex);
            }
        }

        private string PathOf(string file) { return folder + "/" + file; }

        private void EnsureDirectory(string directory)
        {
            if (sftp.Exists(directory))
            {
                if (!sftp.GetAttributes(directory).IsDirectory) throw new IOException(AppLanguage.Text("Server data path is not a directory: ", "Le chemin des données serveur n’est pas un dossier : ") + directory);
                return;
            }
            sftp.CreateDirectory(directory);
            try { sftp.ChangePermissions(directory, 700); } // 0700
            catch (Exception ex) when (ex is Renci.SshNet.Common.SshException) { Form_connection.LogToFile("Could not restrict anti-cheat directory permissions: " + ex.Message); }
        }

        private void EnsureFolder()
        {
            if (ready) return;
            string data = ServerRegistry.DataDirectory;
            EnsureDirectory(data);
            EnsureDirectory(data + "/anticheat");
            EnsureDirectory(folder);
            ready = true;
        }

        private void Restrict(string path)
        {
            try { sftp.ChangePermissions(path, 600); } // 0600
            catch (Exception ex) when (ex is Renci.SshNet.Common.SshException) { Form_connection.LogToFile("Could not restrict anti-cheat file permissions: " + ex.Message); }
        }

        // Retourne null si le fichier n’existe pas.
        internal byte[] Read(string file, long maxBytes)
        {
            return Wrap(() =>
            {
                string path = PathOf(file);
                if (!sftp.Exists(path)) return null;
                if (sftp.GetAttributes(path).Size > maxBytes) throw new InvalidDataException(AppLanguage.Text("Anti-cheat file exceeds its size limit: ", "Le fichier anti-cheat dépasse sa limite de taille : ") + file);
                using (var contents = new MemoryStream())
                {
                    sftp.DownloadFile(path, contents);
                    return contents.ToArray();
                }
            });
        }

        // Retourne -1 si le fichier n’existe pas.
        internal long Length(string file)
        {
            return Wrap(() => { string path = PathOf(file); return sftp.Exists(path) ? sftp.GetAttributes(path).Size : -1L; });
        }

        // Écriture atomique : envoi dans un fichier temporaire puis renommage.
        internal void Write(string file, byte[] bytes)
        {
            Wrap(() =>
            {
                EnsureFolder();
                string path = PathOf(file), temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    using (var input = new MemoryStream(bytes, false)) sftp.UploadFile(input, temp, true);
                    Restrict(temp);
                    sftp.RenameFile(temp, path, true);
                }
                finally
                {
                    try { if (sftp.Exists(temp)) sftp.DeleteFile(temp); }
                    catch (Exception ex) when (ex is Renci.SshNet.Common.SshException || ex is System.Net.Sockets.SocketException)
                    { Form_connection.LogToFile("Could not remove a temporary anti-cheat file: " + ex.Message); }
                }
            });
        }

        internal void Append(string file, byte[] bytes)
        {
            Wrap(() =>
            {
                EnsureFolder();
                string path = PathOf(file);
                bool create = !sftp.Exists(path);
                using (var stream = sftp.Open(path, FileMode.Append, FileAccess.Write)) stream.Write(bytes, 0, bytes.Length);
                if (create) Restrict(path);
            });
        }

        internal void Delete(string file)
        {
            Wrap(() => { string path = PathOf(file); if (sftp.Exists(path)) sftp.DeleteFile(path); });
        }

        // Reprise des anciennes données locales (avant le stockage sur le serveur) si le serveur n’a encore rien ; la copie locale est conservée.
        internal void ImportLegacy(string file, string localPath, long maxBytes)
        {
            if (!File.Exists(localPath) || new FileInfo(localPath).Length > maxBytes || Length(file) >= 0) return;
            Write(file, File.ReadAllBytes(localPath));
            Form_connection.LogToFile("Anti-cheat data imported to the server: " + file);
        }

        public void Dispose() { lease.Dispose(); }
    }
}
