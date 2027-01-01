using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using Renci.SshNet;

namespace ProjetInfo
{
    // Enregistre sur le PC toutes les icônes d'objets : textures des mods lues dans leurs jars sur le serveur (sans les télécharger en entier),
    // et, avec accord de l'utilisateur, textures de Minecraft extraites du client officiel Mojang (absentes du jar serveur).
    // Les PNG sont gardés dans %LOCALAPPDATA%\ServerHomeMinecraft\ItemIcons\<mod>\<objet>.png ;
    // index.txt y mémorise les jars et versions déjà traités pour ne rien relire inutilement.
    // Le dossier est commun à tous les serveurs de l'utilisateur : les icônes déjà enregistrées sont réutilisées partout.
    internal static class ItemIconFetcher
    {
        internal sealed class Result
        {
            internal int Jars, FromMods, FromMinecraft;
            internal string Note;
        }

        private const string FormatLine = "v|2";
        private const int MaxIconBytes = 256 * 1024;
        private const int MaxModelBytes = 64 * 1024;
        private const int MaxJars = 600;
        private const int MaxIconsPerArchive = 6000;
        private const long MaxClientJarBytes = 80L * 1024 * 1024;
        private static readonly object IndexLock = new object();
        private static readonly Regex SafeId = new Regex(@"\A[a-z0-9_.\-]{1,64}\z");
        private static readonly Regex SafePath = new Regex(@"\A[a-z0-9_.\-/]{1,96}\z");
        private static readonly Regex ModelEntry = new Regex(@"\Aassets/(?<ns>[a-z0-9_.\-]{1,64})/models/item/(?<path>[a-z0-9_.\-/]{1,96})\.json\z");
        private static readonly Regex TextureEntry = new Regex(@"\Aassets/(?<ns>[a-z0-9_.\-]{1,64})/textures/(?<folder>item|items|block|blocks)/(?<path>[a-z0-9_.\-/]{1,96})\.png\z");
        private static readonly string[] TextureFolders = { "item", "items", "block", "blocks" };
        private static readonly string[] TextureKeys = { "layer0", "all", "top", "front", "side", "texture", "particle" };
        private static readonly string[] MojangHosts = { "piston-meta.mojang.com", "piston-data.mojang.com", "launchermeta.mojang.com", "launcher.mojang.com" };

        private static string IndexPath { get { return System.IO.Path.Combine(ItemIcons.CacheRoot, "index.txt"); } }

        // Enregistre toutes les icônes des jars de mods non encore traités et, si includeMinecraft, celles du client Mojang de la version du serveur.
        internal static Result Synchronize(ConnectionInfo connection, string directory, bool includeMinecraft, Action<string> progress)
        {
            var result = new Result();
            HashSet<string> done = ReadIndex();
            string minecraftVersion;
            using (var sftp = new SftpClient(connection))
            {
                sftp.OperationTimeout = TimeSpan.FromSeconds(60);
                sftp.Connect();
                minecraftVersion = DetectMinecraftVersion(sftp, directory);
                result.FromMods = ReadModJars(sftp, directory, done, result, progress);
            }
            if (includeMinecraft)
            {
                if (minecraftVersion == null) result.Note = AppLanguage.Text("Minecraft version not found in the server log: vanilla icons skipped.", "Version de Minecraft introuvable dans le journal du serveur : icônes de base ignorées.");
                else if (!done.Contains("mc|" + minecraftVersion))
                {
                    int saved = ReadMojangClient(minecraftVersion, archive => ExtractAll(archive, source => source == "minecraft"), progress);
                    if (saved >= 0)
                    {
                        result.FromMinecraft = saved;
                        MarkDone(done, "mc|" + minecraftVersion);
                    }
                }
            }
            return result;
        }

        private static HashSet<string> ReadIndex()
        {
            var done = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                if (File.Exists(IndexPath))
                    foreach (string line in File.ReadAllLines(IndexPath, Encoding.UTF8))
                        if (line.StartsWith("jar|", StringComparison.Ordinal) || line.StartsWith("mc|", StringComparison.Ordinal) || line == FormatLine) done.Add(line);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            if (!done.Contains(FormatLine))
            {
                // Nouveau format : les icônes de mods enregistrées avec l'ancienne extraction (planches de dépliage) sont refaites une fois.
                done.RemoveWhere(line => line.StartsWith("jar|", StringComparison.Ordinal));
                PurgeModIcons();
                MarkDone(done, FormatLine);
            }
            return done;
        }

        private static void PurgeModIcons()
        {
            try
            {
                if (!Directory.Exists(ItemIcons.CacheRoot)) return;
                foreach (string folder in Directory.GetDirectories(ItemIcons.CacheRoot))
                    if (!string.Equals(System.IO.Path.GetFileName(folder), "minecraft", StringComparison.OrdinalIgnoreCase))
                        Directory.Delete(folder, true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static void MarkDone(HashSet<string> done, string key)
        {
            lock (IndexLock)
            {
                done.Add(key);
                try
                {
                    Directory.CreateDirectory(ItemIcons.CacheRoot);
                    string temp = IndexPath + ".tmp";
                    File.WriteAllLines(temp, done, new UTF8Encoding(false));
                    if (File.Exists(IndexPath)) File.Delete(IndexPath);
                    File.Move(temp, IndexPath);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        private static string DetectMinecraftVersion(SftpClient sftp, string directory)
        {
            try
            {
                string log = directory.TrimEnd('/') + "/logs/latest.log";
                if (!sftp.Exists(log)) return null;
                using (var stream = sftp.OpenRead(log))
                {
                    var buffer = new byte[Math.Min(1024 * 1024, stream.Length)];
                    int read = 0, count;
                    while (read < buffer.Length && (count = stream.Read(buffer, read, buffer.Length - read)) > 0) read += count;
                    Match match = Regex.Match(Encoding.UTF8.GetString(buffer, 0, read), @"Starting minecraft server version\s+(?<v>\d+\.\d+(?:\.\d+)?)");
                    return match.Success ? match.Groups["v"].Value : null;
                }
            }
            catch (Exception ex) when (ex is IOException || ex is Renci.SshNet.Common.SshException) { return null; }
        }

        private static int ReadModJars(SftpClient sftp, string directory, HashSet<string> done, Result result, Action<string> progress)
        {
            string mods = directory.TrimEnd('/') + "/mods";
            if (!sftp.Exists(mods)) return 0;
            var jars = sftp.ListDirectory(mods).Where(f => f.IsRegularFile && !f.IsSymbolicLink && f.Name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)).Take(MaxJars).ToList();
            int found = 0, index = 0;
            foreach (var jar in jars)
            {
                index++;
                // Nom + taille seulement (pas la date) : le même mod déjà traité sur un autre serveur n'est pas relu.
                string key = "jar|" + jar.Name.Replace('\r', '_').Replace('\n', '_') + "|" + jar.Length;
                if (done.Contains(key)) continue;
                progress?.Invoke(AppLanguage.Text("Reading mods ", "Lecture des mods ") + index + "/" + jars.Count + " : " + jar.Name);
                try
                {
                    // Le zip est lu en accès aléatoire : le télécharger d'abord (transfert en flux) évite des centaines d'allers-retours réseau par jar.
                    string temporary = null;
                    Stream local = jar.Length <= 48L * 1024 * 1024 ? (Stream)new MemoryStream((int)jar.Length) : null;
                    if (local == null)
                    {
                        temporary = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "serverhome-jar-" + Guid.NewGuid().ToString("N") + ".tmp");
                        local = new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.DeleteOnClose);
                    }
                    using (local)
                    {
                        sftp.DownloadFile(jar.FullName, local);
                        local.Position = 0;
                        using (var zip = new ZipArchive(local, ZipArchiveMode.Read, true))
                            found += ExtractAll(zip, source => source != "minecraft");
                    }
                    result.Jars++;
                    MarkDone(done, key);
                }
                catch (Exception ex) when (ex is InvalidDataException || ex is IOException || ex is Renci.SshNet.Common.SshException || ex is NotSupportedException)
                { Form_connection.LogToFile("Item icons: could not read " + jar.Name + ": " + ex.Message); }
            }
            return found;
        }

        // Enregistre toutes les icônes d'une archive : d'abord celles désignées par les modèles d'objets (models/item), puis les textures item/block.
        internal static int ExtractAll(ZipArchive zip, Func<string, bool> sourceFilter)
        {
            var files = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
            foreach (var entry in zip.Entries)
            {
                string name = entry.FullName;
                if (name.StartsWith("assets/", StringComparison.Ordinal) && (name.EndsWith(".png", StringComparison.Ordinal) || name.EndsWith(".json", StringComparison.Ordinal))) files[name] = entry;
                if (files.Count >= 40000) break;
            }
            int found = 0;
            // Objets dont le modèle existe mais n'a aucune texture 2D (modèle 3D/animé) : leur PNG est une planche de dépliage, pas une icône.
            var withoutFlatIcon = new HashSet<string>(StringComparer.Ordinal);
            foreach (string name in files.Keys.ToList())
            {
                if (found >= MaxIconsPerArchive) return found;
                Match model = ModelEntry.Match(name);
                if (!model.Success || !sourceFilter(model.Groups["ns"].Value)) continue;
                string source = model.Groups["ns"].Value, path = model.Groups["path"].Value;
                string texture = ModelTexture(files, source, "item/" + path);
                if (texture == null)
                {
                    withoutFlatIcon.Add(source + "/" + path);
                    continue;
                }
                int colon = texture.IndexOf(':');
                string textureSource = colon >= 0 ? texture.Substring(0, colon) : "minecraft", texturePath = colon >= 0 ? texture.Substring(colon + 1) : texture;
                ZipArchiveEntry png;
                if (!SafeId.IsMatch(textureSource) || !SafePath.IsMatch(texturePath) || !files.TryGetValue("assets/" + textureSource + "/textures/" + texturePath + ".png", out png)) continue;
                if (SaveEntry(source, path, png)) found++;
            }
            foreach (string folder in TextureFolders)
                foreach (string name in files.Keys.ToList())
                {
                    if (found >= MaxIconsPerArchive) return found;
                    Match match = TextureEntry.Match(name);
                    if (!match.Success || match.Groups["folder"].Value != folder || !sourceFilter(match.Groups["ns"].Value)) continue;
                    if ((folder == "item" || folder == "items") && withoutFlatIcon.Contains(match.Groups["ns"].Value + "/" + match.Groups["path"].Value)) continue;
                    if (SaveEntry(match.Groups["ns"].Value, match.Groups["path"].Value, files[name])) found++;
                }
            return found;
        }

        // Texture désignée par un modèle d'objet, en suivant ses modèles parents (ex. item/generated -> layer0, modèle de bloc -> top).
        private static string ModelTexture(Dictionary<string, ZipArchiveEntry> files, string source, string model)
        {
            var textures = new Dictionary<string, string>(StringComparer.Ordinal);
            string current = source + ":" + model;
            for (int depth = 0; depth < 5 && current != null; depth++)
            {
                int colon = current.IndexOf(':');
                string currentSource = colon >= 0 ? current.Substring(0, colon) : "minecraft", path = colon >= 0 ? current.Substring(colon + 1) : current;
                ZipArchiveEntry entry;
                if (!SafeId.IsMatch(currentSource) || !SafePath.IsMatch(path) || !files.TryGetValue("assets/" + currentSource + "/models/" + path + ".json", out entry) || entry.Length > MaxModelBytes) break;
                XElement root;
                try
                {
                    using (var reader = new StreamReader(entry.Open(), Encoding.UTF8))
                        root = ParseJson(reader.ReadToEnd());
                }
                catch (Exception ex) when (ex is XmlException || ex is IOException || ex is InvalidDataException || ex is ArgumentException || ex is System.Runtime.Serialization.SerializationException)
                { break; }
                XElement list = Child(root, "textures");
                if (list != null)
                    foreach (XElement texture in list.Elements())
                    {
                        string key = texture.Name.LocalName;
                        XAttribute named = texture.Attribute("item");
                        if (key == "item" && named != null) key = named.Value;
                        if (!textures.ContainsKey(key)) textures[key] = (string)texture;
                    }
                current = (string)Child(root, "parent");
            }
            foreach (string key in TextureKeys)
            {
                string value;
                if (!textures.TryGetValue(key, out value)) continue;
                for (int hops = 0; hops < 4 && value != null && value.StartsWith("#", StringComparison.Ordinal); hops++)
                    if (!textures.TryGetValue(value.Substring(1), out value)) value = null;
                if (!string.IsNullOrEmpty(value) && !value.StartsWith("#", StringComparison.Ordinal)) return value;
            }
            return null;
        }

        private static bool SaveEntry(string source, string path, ZipArchiveEntry entry)
        {
            string name = path.Replace('/', '_');
            if (!SafeId.IsMatch(source) || !SafePath.IsMatch(path) || !SafeId.IsMatch(name) || name.StartsWith(".", StringComparison.Ordinal) || path.Split('/').Any(part => part.Length == 0 || part.StartsWith(".", StringComparison.Ordinal))) return false;
            if (entry.Length > MaxIconBytes || ItemIcons.HasFile(source + ":" + path)) return false;
            try
            {
                byte[] png;
                using (var input = entry.Open())
                using (var copy = new MemoryStream())
                { input.CopyTo(copy); png = copy.ToArray(); }
                return Save(source, path, png);
            }
            catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is NotSupportedException) { return false; }
        }

        private static bool Save(string source, string path, byte[] png)
        {
            try
            {
                using (var stream = new MemoryStream(png))
                using (var image = new Bitmap(stream))
                {
                    int width = image.Width, height = image.Height;
                    if (width < 8 || width > 1024 || height < 8 || height > 32768) return false;
                    // Texture animée : une bande verticale d'images, on garde la première.
                    using (var frame = image.Clone(new Rectangle(0, 0, width, Math.Min(height, width)), PixelFormat.Format32bppArgb))
                    {
                        string file = ItemIcons.CacheFile(source + ":" + path);
                        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file));
                        string temp = file + ".tmp";
                        frame.Save(temp, ImageFormat.Png);
                        if (File.Exists(file)) File.Delete(file);
                        File.Move(temp, file);
                        return true;
                    }
                }
            }
            catch (Exception ex) when (ex is ArgumentException || ex is IOException || ex is UnauthorizedAccessException || ex is OutOfMemoryException || ex is InvalidOperationException || ex is System.Runtime.InteropServices.ExternalException)
            { return false; }
        }

        private static string Get(HttpClient http, string url)
        {
            var uri = new Uri(url);
            if (uri.Scheme != Uri.UriSchemeHttps || !MojangHosts.Contains(uri.Host, StringComparer.OrdinalIgnoreCase)) throw new InvalidDataException("Unexpected Mojang URL.");
            return http.GetStringAsync(uri).GetAwaiter().GetResult();
        }

        private static XElement Child(XElement parent, string name)
        {
            return parent == null ? null : parent.Elements().FirstOrDefault(e => e.Name.LocalName == name);
        }

        private static XElement ParseJson(string json)
        {
            using (var reader = JsonReaderWriterFactory.CreateJsonReader(Encoding.UTF8.GetBytes(json), XmlDictionaryReaderQuotas.Max))
                return XDocument.Load(reader).Root;
        }

        // Retourne le nombre d'icônes enregistrées, ou -1 si le client n'a pas pu être récupéré ou vérifié.
        private static int ReadMojangClient(string version, Func<ZipArchive, int> extract, Action<string> progress)
        {
            if (!Regex.IsMatch(version, @"\A\d+\.\d+(?:\.\d+)?\z")) return -1;
            string temp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "serverhome-client-" + Guid.NewGuid().ToString("N") + ".jar");
            try
            {
                using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) })
                {
                    http.DefaultRequestHeaders.UserAgent.ParseAdd("ServerHomeMinecraft/1.0 (item icons)");
                    progress?.Invoke(AppLanguage.Text("Looking up the official Minecraft " + version + " client...", "Recherche du client officiel Minecraft " + version + "..."));
                    XElement manifest = ParseJson(Get(http, "https://piston-meta.mojang.com/mc/game/version_manifest_v2.json"));
                    XElement entry = Child(manifest, "versions") == null ? null : Child(manifest, "versions").Elements().FirstOrDefault(v => (string)Child(v, "id") == version);
                    string versionUrl = entry == null ? null : (string)Child(entry, "url");
                    if (versionUrl == null) return -1;
                    XElement client = Child(Child(ParseJson(Get(http, versionUrl)), "downloads"), "client");
                    string url = (string)Child(client, "url"), sha1 = (string)Child(client, "sha1");
                    if (url == null || sha1 == null) return -1;
                    var uri = new Uri(url);
                    if (uri.Scheme != Uri.UriSchemeHttps || !MojangHosts.Contains(uri.Host, StringComparer.OrdinalIgnoreCase)) return -1;
                    progress?.Invoke(AppLanguage.Text("Downloading the official Minecraft client (textures only are kept)...", "Téléchargement du client officiel Minecraft (seules les textures sont conservées)..."));
                    using (var response = http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult())
                    {
                        response.EnsureSuccessStatusCode();
                        if (response.Content.Headers.ContentLength.HasValue && response.Content.Headers.ContentLength.Value > MaxClientJarBytes) return -1;
                        using (var input = response.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
                        using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        {
                            var buffer = new byte[81920]; long total = 0; int count;
                            while ((count = input.Read(buffer, 0, buffer.Length)) > 0)
                            {
                                total += count;
                                if (total > MaxClientJarBytes) return -1;
                                output.Write(buffer, 0, count);
                            }
                        }
                    }
                    using (var sha = SHA1.Create())
                    using (var check = File.OpenRead(temp))
                        if (!string.Equals(BitConverter.ToString(sha.ComputeHash(check)).Replace("-", ""), sha1, StringComparison.OrdinalIgnoreCase)) return -1;
                    progress?.Invoke(AppLanguage.Text("Saving Minecraft icons on this computer...", "Enregistrement des icônes de Minecraft sur cet ordinateur..."));
                    using (var archive = new ZipArchive(File.OpenRead(temp), ZipArchiveMode.Read))
                        return extract(archive);
                }
            }
            catch (Exception ex) when (ex is HttpRequestException || ex is IOException || ex is InvalidDataException || ex is UriFormatException || ex is XmlException || ex is TaskCanceledException || ex is System.Runtime.Serialization.SerializationException)
            {
                Form_connection.LogToFile("Item icons: Minecraft client download failed: " + ex.Message);
                return -1;
            }
            finally { try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        }
    }
}
