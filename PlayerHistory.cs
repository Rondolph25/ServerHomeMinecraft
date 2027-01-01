using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Renci.SshNet;
using Renci.SshNet.Sftp;

namespace ProjetInfo
{
    // The index is also the durable tombstone ledger: it must not be pruned while
    // remote logs can still be imported. Pending entries make interrupted writes recoverable.
    internal static class PlayerHistory
    {
        private const int MaxRemoteBytes = 64 * 1024 * 1024;
        private const int MaxPlainBytes = 128 * 1024 * 1024;
        private const int MaxLineBytes = 16384;
        private static readonly object Gate = new object();
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private static readonly Regex NamePattern = new Regex(@"\A[A-Za-z0-9_]{1,16}\z", RegexOptions.CultureInvariant);
        private static readonly Regex ArchivePattern = new Regex(@"\A(?<day>\d{4}-\d{2}-\d{2})(?:-\d+)?\.log\.gz\z", RegexOptions.CultureInvariant);
        private static readonly Regex Prefix = new Regex(@"\A\[(?:(?<day>\d{4}-\d{2}-\d{2})[ T])?(?<time>\d{2}:\d{2}:\d{2})\] \[Server thread/INFO\]: (?<body>.*)\z", RegexOptions.CultureInvariant);
        private static readonly Regex Chat = new Regex(@"\A<(?<name>[A-Za-z0-9_]{1,16})> (?<message>.*)\z", RegexOptions.CultureInvariant);
        private static readonly Regex Command = new Regex(@"\A(?<name>[A-Za-z0-9_]{1,16}) issued server command: (?<command>/[^\r\n]*)\z", RegexOptions.CultureInvariant);
        private static readonly Regex Moderation = new Regex(@"\A/(?:(?:minecraft|essentials|essentialsx):)?(?<action>ban|tempban|kick|warn|mute|tempmute|unmute|pardon|unban|jail)\s+(?<target>[A-Za-z0-9_]{1,16})(?:\s+(?<args>.*))?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        // Paper : [12:00:00 INFO]: ... ; Forge/NeoForge : [31Dec2026 12:00:00.123] [Server thread/INFO] [logger/]: ...
        private static readonly Regex PaperPrefix = new Regex(@"\A\[(?:(?<day>\d{4}-\d{2}-\d{2})[ T])?(?<time>\d{2}:\d{2}:\d{2}) INFO\]: (?<body>.*)\z", RegexOptions.CultureInvariant);
        private static readonly Regex ForgePrefix = new Regex(@"\A\[(?<day>\d{2}[A-Za-z]{3}\d{4}) (?<time>\d{2}:\d{2}:\d{2})(?:\.\d{1,3})?\] \[Server thread/INFO\] \[[^\]\r\n]*\]: (?<body>.*)\z", RegexOptions.CultureInvariant);
        private static readonly Regex SanctionWrapper = new Regex(@"\A\[(?<src>[^:\]\r\n]{1,64}): (?<text>.*)\]\z", RegexOptions.CultureInvariant);
        private static readonly Regex SanctionText = new Regex(@"\A(?<action>Kicked|Banned) (?<target>[A-Za-z0-9_]{1,16})(?:: (?<reason>[^\r\n]*))?\z", RegexOptions.CultureInvariant);
        private const string SanctionMarker = "Sanction enregistrée, action ";

        [DataContract]
        private sealed class Entry
        {
            [DataMember(Order = 1)] public string Id;
            [DataMember(Order = 2)] public string State;
            [DataMember(Order = 3)] public string Player;
            [DataMember(Order = 4)] public string Day;
            [DataMember(Order = 5)] public string Time;
            [DataMember(Order = 6)] public string Text;
            [DataMember(Order = 7)] public string ContentHash;
        }

        private sealed class Identity
        {
            public string Host, User, Password, Key;
            public long Limit;
        }

        private static string Hash(byte[] bytes)
        {
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        }
        private static string Hash(string text) { return Hash(Encoding.UTF8.GetBytes(text)); }
        private static bool IsId(string id) { return id != null && Regex.IsMatch(id, @"\A[0-9a-f]{64}\z", RegexOptions.CultureInvariant); }

        private static Identity Capture(string directory)
        {
            if (string.IsNullOrEmpty(directory) || directory[0] != '/' || directory.IndexOf('\\') >= 0 || directory.IndexOf('\0') >= 0 ||
                directory.Split('/').Any(x => x == "." || x == "..")) throw new ArgumentException("Invalid remote server directory.", nameof(directory));
            var result = new Identity { Host = Form_connection.IP, User = Form_connection.Nom_serveur, Password = Form_connection.MotDePasseGlobal };
            if (string.IsNullOrEmpty(result.Host) || string.IsNullOrEmpty(result.User) || result.Password == null) throw new InvalidOperationException("SSH identity is unavailable.");
            string settingsKey = Hash("ubuntu|" + result.Host + "|" + result.User + "|" + directory);
            result.Key = Hash("ubuntu-v1|" + result.Host.Length.ToString(CultureInfo.InvariantCulture) + ":" + result.Host + result.User.Length.ToString(CultureInfo.InvariantCulture) + ":" + result.User + directory.Length.ToString(CultureInfo.InvariantCulture) + ":" + directory);
            string actual = AdminStorage.ServerKey(directory);
            decimal limit = AdminStorage.ReadLimit(directory);
            if (actual != settingsKey || result.Host != Form_connection.IP || result.User != Form_connection.Nom_serveur || result.Password != Form_connection.MotDePasseGlobal)
                throw new InvalidOperationException("The SSH identity changed while capturing player history settings.");
            result.Limit = checked((long)(limit * 1024m * 1024m * 1024m));
            return result;
        }

        private static void Exclusive(string key, Action action)
        {
            lock (Gate)
            using (var mutex = new Mutex(false, @"Local\ServerHome.PlayerHistory." + key))
            {
                bool held = false;
                try
                {
                    try { held = mutex.WaitOne(TimeSpan.FromMinutes(5)); }
                    catch (AbandonedMutexException) { held = true; }
                    if (!held) throw new IOException("Player history is busy.");
                    action();
                }
                finally { if (held) mutex.ReleaseMutex(); }
            }
        }

        internal static void Collect(string directory)
        {
            Identity identity = Capture(directory);
            try { Exclusive(identity.Key, () => CollectLocked(directory, identity)); }
            finally { InvalidateCache(); }
        }

        internal static string CollectForModeration(string directory)
        {
            Identity identity = Capture(directory);
            try { Exclusive(identity.Key, () => CollectLocked(directory, identity, false)); }
            finally { InvalidateCache(); }
            return null;
        }

        internal static string ReadPlayerHistory(string directory, string name)
        {
            if (name == null || !NamePattern.IsMatch(name)) throw new ArgumentException("Invalid player name.", nameof(name));
            return ReadShared(Capture(directory), name, null);
        }

        internal static string ReadToday(string directory, string name)
        {
            if (name == null || !NamePattern.IsMatch(name)) throw new ArgumentException("Invalid player name.", nameof(name));
            string today = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            return ReadShared(Capture(directory), name, today);
        }

        // Index relu à chaque sélection de joueur (des milliers de petits fichiers) : gardé en mémoire jusqu'à la prochaine collecte.
        private static readonly object CacheGate = new object();
        private static string cacheKey;
        private static List<Entry> cacheEntries;
        private static DateTime cacheAt;
        private static readonly Dictionary<string, string> cacheText = new Dictionary<string, string>(StringComparer.Ordinal);
        private static readonly TimeSpan CacheLifetime = TimeSpan.FromSeconds(60);

        private static void InvalidateCache()
        {
            lock (CacheGate) { cacheKey = null; cacheEntries = null; cacheText.Clear(); }
        }

        internal static string CollectingNote { get { return AppLanguage.Text("Collection in progress: showing the history saved so far.", "Collecte en cours : historique enregistré jusqu’ici."); } }

        private static string ReadShared(Identity identity, string name, string day)
        {
            string textKey = (day ?? "*") + "|" + name.ToLowerInvariant();
            lock (CacheGate)
            {
                string hit;
                if (cacheKey == identity.Key && DateTime.UtcNow - cacheAt < CacheLifetime && cacheText.TryGetValue(textKey, out hit)) return hit;
            }
            string result = null;
            // Une collecte en cours (téléchargement des journaux) peut durer longtemps : la lecture ne l'attend pas et affiche l'historique déjà enregistré.
            if (TryExclusive(identity.Key, 400, () => result = ReadLocked(identity, name, day, false)))
            {
                lock (CacheGate) { if (cacheKey == identity.Key) cacheText[textKey] = result; }
                return result;
            }
            return CollectingNote + Environment.NewLine + ReadLocked(identity, name, day, true);
        }

        private static bool TryExclusive(string key, int milliseconds, Action action)
        {
            if (!Monitor.TryEnter(Gate, milliseconds)) return false;
            try
            {
                using (var mutex = new Mutex(false, @"Local\ServerHome.PlayerHistory." + key))
                {
                    bool held = false;
                    try
                    {
                        try { held = mutex.WaitOne(milliseconds); }
                        catch (AbandonedMutexException) { held = true; }
                        if (!held) return false;
                        action();
                        return true;
                    }
                    finally { if (held) mutex.ReleaseMutex(); }
                }
            }
            finally { Monitor.Exit(Gate); }
        }

        private static string Root(Identity identity) { return Path.Combine(AppDataPaths.Logs, "PlayerHistory-v1", identity.Key); }
        private static string IndexDir(string root) { return Path.Combine(root, "index"); }
        private static string IndexPath(string root, string id) { return Path.Combine(IndexDir(root), id + ".json"); }
        private static string EventPath(string root, Entry e)
        {
            return Path.Combine(root, "players", "p_" + e.Player.ToLowerInvariant(), e.Day, e.Id.Substring(0, 32) + ".json");
        }

        // Reject reparse points in every existing component, including the configured base.
        private static void CheckPath(string path)
        {
            string full = Path.GetFullPath(path);
            string part = Path.GetPathRoot(full);
            foreach (string component in full.Substring(part.Length).Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries))
            {
                part = Path.Combine(part, component);
                if (File.Exists(part) || Directory.Exists(part))
                {
                    if ((File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0) throw new IOException("A link or reparse point was found in the player history path.");
                }
            }
        }
        private static void EnsureDirectory(string path)
        {
            CheckPath(path);
            Directory.CreateDirectory(path);
            CheckPath(path);
        }
        private static bool ValidDay(string day)
        {
            DateTime d;
            return day == "unknown" || DateTime.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d);
        }
        private static void Validate(Entry e, string id)
        {
            if (e == null || e.Id != id || !IsId(id) || (e.State != "pending" && e.State != "live" && e.State != "deleted" && e.State != "upgrading")) throw new InvalidDataException("Invalid history index entry.");
            if (e.State != "deleted" && (e.Player == null || !NamePattern.IsMatch(e.Player) || !ValidDay(e.Day) || e.Time == null || e.Time.Length > 8 || ((e.State == "pending" || e.State == "upgrading") && (e.Text == null || e.Text.Length > MaxLineBytes * 2))))
                throw new InvalidDataException("Invalid history index entry.");
            if ((e.State == "live" || e.State == "upgrading" || (e.State == "deleted" && e.Player != null)) && !IsId(e.ContentHash))
                throw new InvalidDataException("Invalid history content fingerprint.");
            if (e.State == "upgrading" && e.Day == "unknown") throw new InvalidDataException("Invalid history date upgrade.");
        }
        private static byte[] Serialize(Entry e)
        {
            using (var stream = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(Entry)).WriteObject(stream, e);
                return stream.ToArray();
            }
        }
        private static Entry Deserialize(string path, int maximum)
        {
            CheckPath(path);
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (stream.Length > maximum) throw new InvalidDataException("History record exceeds its size limit.");
                return (Entry)new DataContractJsonSerializer(typeof(Entry)).ReadObject(stream);
            }
        }
        private static void AtomicWrite(string path, byte[] bytes, bool replace)
        {
            string parent = Path.GetDirectoryName(path);
            EnsureDirectory(parent);
            CheckPath(path);
            string temp = Path.Combine(parent, ".playerhistory-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }
                CheckPath(path);
                if (replace) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) { CheckPath(temp); File.Delete(temp); } }
        }
        // tolerant : lecture pendant une collecte ; un fichier en cours de remplacement est ignoré au lieu de faire échouer l'affichage.
        private static List<Entry> LoadIndex(string root, bool tolerant = false)
        {
            string dir = IndexDir(root);
            EnsureDirectory(dir);
            var entries = new List<Entry>();
            foreach (string file in Directory.EnumerateFiles(dir, "*.json"))
            {
                string id = Path.GetFileNameWithoutExtension(file);
                if (!IsId(id)) throw new InvalidDataException("Unexpected history index file.");
                try
                {
                    Entry e = Deserialize(file, 128 * 1024);
                    Validate(e, id);
                    entries.Add(e);
                }
                catch (Exception ex) when (tolerant && (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidDataException || ex is SerializationException)) { }
            }
            return entries;
        }
        private static void FinishPending(string root, Entry e)
        {
            string path = EventPath(root, e);
            byte[] expected = Serialize(e);
            if (!File.Exists(path)) AtomicWrite(path, expected, false);
            else VerifyEvent(path, e);
            e.ContentHash = Hash(expected);
            e.State = "live";
            e.Text = null;
            AtomicWrite(IndexPath(root, e.Id), Serialize(e), true);
        }
        private static Entry VerifyEvent(string path, Entry index)
        {
            CheckPath(path);
            byte[] bytes;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (stream.Length > 128 * 1024) throw new InvalidDataException("History event exceeds its size limit.");
                using (var buffer = new MemoryStream()) { stream.CopyTo(buffer); bytes = buffer.ToArray(); }
            }
            string expectedHash = index.State == "pending" ? Hash(Serialize(index)) : index.ContentHash;
            if (!IsId(expectedHash) || Hash(bytes) != expectedHash) throw new InvalidDataException("History event content does not match its index.");
            Entry e;
            using (var stream = new MemoryStream(bytes, false)) e = (Entry)new DataContractJsonSerializer(typeof(Entry)).ReadObject(stream);
            Validate(e, index.Id);
            if (e.State != "pending" || e.Player != index.Player || e.Day != index.Day || e.Time != index.Time || e.Text == null)
                throw new InvalidDataException("History event does not match its index.");
            return e;
        }
        private static void Recover(string root, List<Entry> entries)
        {
            foreach (Entry e in entries.Where(x => x.State == "pending")) FinishPending(root, e);
            foreach (Entry e in entries.Where(x => x.State == "upgrading")) FinishUpgrade(root, e);
            // A deletion is committed before the event is removed. Deleted entries retain
            // their location until that removal succeeds, so recovery never resurrects it.
            foreach (Entry e in entries.Where(x => x.State == "deleted" && x.Player != null)) FinishDeletion(root, e);
        }
        private static void FinishUpgrade(string root, Entry e)
        {
            // The upgrading index stores the old fingerprint and the new event payload.
            // Commit it before creating the dated event; remove the old event before live.
            var previous = new Entry { Id = e.Id, State = "live", Player = e.Player, Day = "unknown", Time = e.Time, ContentHash = e.ContentHash };
            var pending = new Entry { Id = e.Id, State = "pending", Player = e.Player, Day = e.Day, Time = e.Time, Text = e.Text };
            string oldPath = EventPath(root, previous), newPath = EventPath(root, pending);
            if (File.Exists(oldPath)) VerifyEvent(oldPath, previous);
            byte[] expected = Serialize(pending);
            if (File.Exists(newPath)) VerifyEvent(newPath, pending);
            else AtomicWrite(newPath, expected, false);
            if (File.Exists(oldPath)) { CheckPath(oldPath); File.Delete(oldPath); }
            e.ContentHash = Hash(expected);
            e.State = "live";
            e.Text = null;
            AtomicWrite(IndexPath(root, e.Id), Serialize(e), true);
        }
        private static void FinishDeletion(string root, Entry e)
        {
            if (!NamePattern.IsMatch(e.Player ?? "") || !ValidDay(e.Day)) throw new InvalidDataException("Invalid deleted history entry.");
            string path = EventPath(root, e);
            if (File.Exists(path)) { VerifyEvent(path, e); CheckPath(path); File.Delete(path); }
            e.Player = e.Day = e.Time = e.Text = e.ContentHash = null;
            AtomicWrite(IndexPath(root, e.Id), Serialize(e), true);
        }
        private static void Store(string root, Dictionary<string, Entry> entries, Entry e)
        {
            Entry existing;
            if (entries.TryGetValue(e.Id, out existing))
            {
                if (existing.State != "live" || existing.Day != "unknown" || e.Day == "unknown") return;
                Entry saved = VerifyEvent(EventPath(root, existing), existing);
                if (!string.Equals(existing.Player, e.Player, StringComparison.OrdinalIgnoreCase) || existing.Time != e.Time || saved.Text != e.Text)
                    throw new InvalidDataException("History date upgrade does not match the saved event.");
                var upgrade = new Entry { Id = existing.Id, State = "upgrading", Player = existing.Player, Day = e.Day, Time = existing.Time, Text = saved.Text, ContentHash = existing.ContentHash };
                AtomicWrite(IndexPath(root, e.Id), Serialize(upgrade), true);
                entries[e.Id] = upgrade;
                FinishUpgrade(root, upgrade);
                return;
            }
            e.State = "pending";
            AtomicWrite(IndexPath(root, e.Id), Serialize(e), false);
            entries.Add(e.Id, e);
            FinishPending(root, e);
        }
        private static void Retain(string root, List<Entry> entries, long limit)
        {
            long total = 0;
            foreach (Entry e in entries)
            {
                string index = IndexPath(root, e.Id);
                CheckPath(index);
                total = checked(total + new FileInfo(index).Length);
                if (e.State == "live")
                {
                    string path = EventPath(root, e);
                    CheckPath(path);
                    if (!File.Exists(path)) throw new InvalidDataException("A history event is missing.");
                    total = checked(total + new FileInfo(path).Length);
                }
            }
            foreach (Entry e in entries.Where(x => x.State == "live").OrderBy(x => x.Day == "unknown" ? "" : x.Day, StringComparer.Ordinal).ThenBy(x => x.Time, StringComparer.Ordinal).ThenBy(x => x.Id, StringComparer.Ordinal))
            {
                if (total <= limit) break;
                string index = IndexPath(root, e.Id), path = EventPath(root, e);
                VerifyEvent(path, e);
                long oldSize = new FileInfo(index).Length + new FileInfo(path).Length;
                e.State = "deleted";
                AtomicWrite(index, Serialize(e), true);
                FinishDeletion(root, e);
                total = checked(total - oldSize + new FileInfo(index).Length);
            }
            if (total > limit) throw new IOException("The history limit is too small for the permanent deduplication ledger; increase it. No server files were deleted.");
        }

        private static void SaveStatus(string root, IEnumerable<string> warnings)
        {
            var items = warnings.Take(31).ToList();
            string text = items.Count == 0 ? "" : AppLanguage.Text("Last collection: some sources were deferred or unavailable:", "Dernière collecte : certaines sources ont été reportées ou sont indisponibles :") + Environment.NewLine + string.Join(Environment.NewLine, items.Take(30)) + (items.Count > 30 ? Environment.NewLine + "..." : "");
            string path = Path.Combine(root, "status.txt");
            AtomicWrite(path, Utf8.GetBytes(text), File.Exists(path));
        }

        private static bool IsServerRunning(ConnectionInfo info, string directory)
        {
            string quoted = "'" + directory.Replace("'", "'\\''") + "'";
            string script = "dir=$(readlink -f -- " + quoted + ") || exit 1; test -d \"$dir\" || exit 1; " +
                "pids=$(pgrep -x java); code=$?; if [ \"$code\" -ne 0 ] && [ \"$code\" -ne 1 ]; then exit 1; fi; " +
                "for pid in $pids; do cwd=$(readlink -f -- /proc/$pid/cwd 2>/dev/null) || { [ ! -d /proc/$pid ] && continue; exit 1; }; " +
                "if [ \"$cwd\" = \"$dir\" ]; then echo RUNNING; exit 0; fi; done; echo STOPPED";
            using (var ssh = new SshClient(info))
            {
                ssh.Connect();
                using (var command = ssh.CreateCommand(script))
                {
                    command.CommandTimeout = TimeSpan.FromSeconds(20);
                    string result = command.Execute().Trim();
                    if (command.ExitStatus != 0 || (result != "RUNNING" && result != "STOPPED")) throw new IOException("Could not verify the remote server process.");
                    return result == "RUNNING";
                }
            }
        }

        private static void CollectLocked(string directory, Identity identity, bool checkRunning = true)
        {
            string root = Root(identity);
            var info = new ConnectionInfo(identity.Host, identity.User, new PasswordAuthenticationMethod(identity.User, identity.Password)) { Timeout = TimeSpan.FromSeconds(15) };
            if (checkRunning && !IsServerRunning(info, directory))
            {
                string message = AppLanguage.Text("Collection cancelled: the server is stopped. No history was imported.", "Collecte annulée : le serveur est arrêté. Aucun historique n’a été importé.");
                SaveStatus(root, new[] { message });
                throw new InvalidOperationException(message);
            }
            EnsureDirectory(root);
            List<Entry> list = LoadIndex(root);
            Recover(root, list);
            Retain(root, list, identity.Limit);
            var entries = list.ToDictionary(x => x.Id, StringComparer.Ordinal);
            var errors = new List<string>();
            using (var sftp = new SftpClient(info))
            {
                sftp.OperationTimeout = TimeSpan.FromSeconds(15);
                sftp.Connect();
                string logs = CheckRemoteDirectory(sftp, directory.TrimEnd('/') + "/logs");
                var sources = sftp.ListDirectory(logs).Where(f => f.Name == "latest.log" || ArchivePattern.IsMatch(f.Name)).OrderBy(f => f.Name == "latest.log" ? "~" : f.Name, StringComparer.Ordinal).ToList();
                if (!sources.Any(f => f.Name == "latest.log")) errors.Add("latest.log: " + AppLanguage.Text("missing", "absent"));
                foreach (var source in sources)
                {
                    byte[] bytes;
                    bool archive = source.Name != "latest.log";
                    try
                    {
                        string issue;
                        if (source.IsSymbolicLink || !source.IsRegularFile) { errors.Add(source.Name + ": linked or non-regular file"); continue; }
                        if (!TryReadRemote(sftp, logs + "/" + source.Name, out bytes, out issue)) { errors.Add(source.Name + ": " + issue); continue; }
                        if (archive && !TryInflate(bytes, out bytes)) { errors.Add(source.Name + ": " + AppLanguage.Text("incomplete or invalid gzip; deferred", "gzip incomplet ou invalide ; reporté")); continue; }
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is Renci.SshNet.Common.SshException)
                    {
                        errors.Add(source.Name + ": " + ex.GetType().Name);
                        continue;
                    }
                    string day = "unknown";
                    if (archive)
                    {
                        string value = ArchivePattern.Match(source.Name).Groups["day"].Value;
                        if (ValidDay(value)) day = value;
                    }
                    if (!Import(root, entries, bytes, day, archive))
                    {
                        errors.Add(source.Name + ": " + AppLanguage.Text("incomplete archive line; deferred", "ligne d’archive incomplète ; reportée"));
                        continue;
                    }
                    if (!archive && bytes.Length != 0 && bytes[bytes.Length - 1] != 10)
                        errors.Add(source.Name + ": " + AppLanguage.Text("unfinished line deferred", "ligne en cours reportée"));
                    list = entries.Values.ToList();
                    Retain(root, list, identity.Limit);
                }
            }
            SaveStatus(root, errors);
        }

        private static string CheckRemoteDirectory(SftpClient sftp, string path)
        {
            string current = "/";
            foreach (string part in path.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var item = sftp.ListDirectory(current).FirstOrDefault(f => f.Name == part);
                if (item == null || item.IsSymbolicLink || !item.IsDirectory) throw new IOException("Remote log path is missing, linked, or not a directory.");
                current = current == "/" ? "/" + part : current + "/" + part;
            }
            return current;
        }
        private static bool CheckRemoteFile(SftpClient sftp, string path)
        {
            int slash = path.LastIndexOf('/');
            string parent = slash == 0 ? "/" : path.Substring(0, slash);
            CheckRemoteDirectory(sftp, parent);
            string name = path.Substring(slash + 1);
            var item = sftp.ListDirectory(parent).FirstOrDefault(f => f.Name == name);
            return item != null && !item.IsSymbolicLink && item.IsRegularFile;
        }
        private static bool TryReadRemote(SftpClient sftp, string path, out byte[] result, out string issue)
        {
            result = null;
            issue = null;
            if (!CheckRemoteFile(sftp, path)) { issue = "missing, linked or non-regular file; deferred"; return false; }
            var before = sftp.GetAttributes(path);
            if (!before.IsRegularFile || before.IsSymbolicLink || before.Size > MaxRemoteBytes) { issue = "non-regular or oversized log"; return false; }
            using (var input = sftp.OpenRead(path))
            using (var output = new MemoryStream())
            {
                byte[] buffer = new byte[8192]; int n;
                while ((n = input.Read(buffer, 0, buffer.Length)) != 0)
                {
                    if (output.Length + n > MaxRemoteBytes) { issue = "log grew beyond size limit; deferred"; return false; }
                    output.Write(buffer, 0, n);
                }
                result = output.ToArray();
            }
            if (!CheckRemoteFile(sftp, path)) { result = null; issue = "missing, linked or non-regular file; deferred"; return false; }
            var after = sftp.GetAttributes(path);
            if (!after.IsRegularFile || after.IsSymbolicLink || before.Size != after.Size || before.LastWriteTimeUtc != after.LastWriteTimeUtc || result.LongLength != before.Size)
            {
                result = null;
                issue = AppLanguage.Text("changed during download; deferred", "modifié pendant la lecture ; reporté");
                return false;
            }
            return true;
        }
        private static uint ReadUInt32(byte[] data, int offset)
        {
            return (uint)(data[offset] | data[offset + 1] << 8 | data[offset + 2] << 16 | data[offset + 3] << 24);
        }
        private static bool TryInflate(byte[] data, out byte[] result)
        {
            result = null;
            if (data.Length < 18 || data[0] != 0x1f || data[1] != 0x8b || data[2] != 8) return false;
            try
            {
                using (var input = new MemoryStream(data, false))
                using (var gzip = new GZipStream(input, CompressionMode.Decompress))
                using (var output = new MemoryStream())
                {
                    byte[] buffer = new byte[8192]; int n;
                    while ((n = gzip.Read(buffer, 0, buffer.Length)) != 0)
                    {
                        if (output.Length + n > MaxPlainBytes) return false;
                        output.Write(buffer, 0, n);
                    }
                    result = output.ToArray();
                }
            }
            catch (InvalidDataException) { return false; }
            uint crc = 0xffffffff;
            foreach (byte b in result)
            {
                crc ^= b;
                for (int i = 0; i < 8; i++) crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xedb88320u : 0u);
            }
            if ((crc ^ 0xffffffff) != ReadUInt32(data, data.Length - 8) || (uint)result.Length != ReadUInt32(data, data.Length - 4)) { result = null; return false; }
            return true;
        }
        private static bool Import(string root, Dictionary<string, Entry> entries, byte[] data, string day, bool archive)
        {
            // Only CRC-validated, stable gzip archives reach this path as archives.
            // EOF is their final line terminator; an active latest.log needs a newline.
            if (archive && data.Length != 0 && data[data.Length - 1] != 10)
            {
                byte[] terminated = new byte[data.Length + 1];
                Buffer.BlockCopy(data, 0, terminated, 0, data.Length);
                terminated[data.Length] = 10;
                data = terminated;
            }
            var lines = new List<Tuple<byte[], string, Match>>();
            int start = 0;
            for (int i = 0; i < data.Length; i++)
            {
                if (data[i] != 10) continue;
                int length = i - start;
                if (length > MaxLineBytes) throw new InvalidDataException("Log line exceeds its size limit.");
                byte[] raw = new byte[length + 1]; Array.Copy(data, start, raw, 0, raw.Length);
                string line = Utf8.GetString(data, start, length).TrimEnd('\r');
                lines.Add(Tuple.Create(raw, line, MatchPrefix(line)));
                start = i + 1;
            }
            if (day != "unknown")
            {
                string previous = null;
                foreach (var line in lines.Where(x => x.Item3.Success))
                {
                    string time = line.Item3.Groups["time"].Value;
                    TimeSpan parsed;
                    if (!TimeSpan.TryParseExact(time, @"hh\:mm\:ss", CultureInfo.InvariantCulture, out parsed) || (previous != null && string.CompareOrdinal(time, previous) < 0)) { day = "unknown"; break; }
                    previous = time;
                }
            }
            byte[] chain = new byte[32];
            using (var sha = SHA256.Create())
            {
                foreach (var line in lines)
                {
                    byte[] input = new byte[chain.Length + line.Item1.Length];
                    Buffer.BlockCopy(chain, 0, input, 0, chain.Length); Buffer.BlockCopy(line.Item1, 0, input, chain.Length, line.Item1.Length);
                    chain = sha.ComputeHash(input);
                    Match prefix = line.Item3;
                    if (!prefix.Success) continue;
                    string time = prefix.Groups["time"].Value;
                    TimeSpan parsed;
                    if (!TimeSpan.TryParseExact(time, @"hh\:mm\:ss", CultureInfo.InvariantCulture, out parsed)) continue;
                    string explicitDay = prefix.Groups["day"].Value;
                    string eventDay = explicitDay.Length == 0 ? day : ValidDay(explicitDay) ? explicitDay : "unknown";
                    string body = prefix.Groups["body"].Value;
                    string kickedPlayer, kickReason;
                    if (TryReadKick(body, out kickedPlayer, out kickReason))
                        AddEvent(root, entries, chain, kickedPlayer, eventDay, time, "kick", "Kick recorded: " + kickReason);
                    else
                    {
                        string action, target, reason, origin;
                        if (TryReadSanction(body, out action, out target, out reason, out origin))
                            AddEvent(root, entries, chain, target, eventDay, time, "sanction-" + action, SanctionMarker + action + ", origine " + origin + ", motif: " + reason);
                    }
                    Match chat = Chat.Match(body), command = Command.Match(body);
                    if (chat.Success)
                        AddEvent(root, entries, chain, chat.Groups["name"].Value, eventDay, time, "chat", "Chat: " + chat.Groups["message"].Value);
                    else if (command.Success)
                    {
                        string actor = command.Groups["name"].Value, cmd = command.Groups["command"].Value;
                        AddEvent(root, entries, chain, actor, eventDay, time, "command", "Commande observée (résultat non confirmé), auteur " + actor + ": " + cmd);
                        Match moderation = Moderation.Match(cmd);
                        if (moderation.Success)
                            AddEvent(root, entries, chain, moderation.Groups["target"].Value, eventDay, time, "target", "Commande de modération observée (sanction non confirmée), auteur " + actor + ", cible " + moderation.Groups["target"].Value + ", action " + moderation.Groups["action"].Value + ", motif/arguments: " + moderation.Groups["args"].Value);
                    }
                }
            }
            return true;
        }
        // Ramène les formats Paper et Forge au format vanilla/Fabric pour réutiliser le même découpage.
        private static Match MatchPrefix(string line)
        {
            Match match = Prefix.Match(line);
            if (match.Success) return match;
            match = PaperPrefix.Match(line);
            if (match.Success)
            {
                string day = match.Groups["day"].Value;
                return Prefix.Match("[" + (day.Length == 0 ? "" : day + " ") + match.Groups["time"].Value + "] [Server thread/INFO]: " + match.Groups["body"].Value);
            }
            match = ForgePrefix.Match(line);
            DateTime parsed;
            if (match.Success && DateTime.TryParseExact(match.Groups["day"].Value, "ddMMMyyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed))
                return Prefix.Match("[" + parsed.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + " " + match.Groups["time"].Value + "] [Server thread/INFO]: " + match.Groups["body"].Value);
            return Prefix.Match(line);
        }

        // Bans et kicks confirmés par le serveur : console ("Banned X: motif") ou opérateur/RCON ("[Admin: Banned X: motif]").
        internal static bool TryReadSanction(string body, out string action, out string target, out string reason, out string origin)
        {
            action = target = reason = origin = null;
            string text = body, source = null;
            Match wrapped = SanctionWrapper.Match(body);
            if (wrapped.Success) { source = wrapped.Groups["src"].Value.Trim().Replace(',', ' '); text = wrapped.Groups["text"].Value; }
            Match match = SanctionText.Match(text);
            if (!match.Success) return false;
            action = match.Groups["action"].Value == "Kicked" ? "kick" : "ban";
            target = match.Groups["target"].Value;
            reason = match.Groups["reason"].Success ? match.Groups["reason"].Value.Trim() : string.Empty;
            if (source == null || source.Length == 0 || string.Equals(source, "Server", StringComparison.OrdinalIgnoreCase)) origin = "console";
            else if (string.Equals(source, "Rcon", StringComparison.OrdinalIgnoreCase)) origin = "rcon";
            else origin = "admin:" + source;
            return true;
        }

        internal static bool TryReadKick(string body, out string player, out string reason)
        {
            Match match = Regex.Match(body, @"\AKicked (?<player>[A-Za-z0-9_]{1,16}): (?<reason>[^\r\n]+)\z", RegexOptions.CultureInvariant);
            player = match.Success ? match.Groups["player"].Value : null;
            reason = match.Success ? match.Groups["reason"].Value : null;
            return match.Success;
        }
        internal static string ReadModerationHistory(string directory)
        {
            Identity identity = Capture(directory);
            string result = null;
            Exclusive(identity.Key, () =>
            {
                string root = Root(identity);
                var output = new StringBuilder();
                output.AppendLine(AppLanguage.Text("Bans and kicks read from the server logs (console, operators, RCON) with their reason, plus observed ban/kick commands. A command alone does not prove success; disconnects are not kicks. History is grouped by name, not UUID, and may be incomplete or pruned by retention settings. Plugin-specific messages may not be recognized.", "Bans et kicks lus dans les logs du serveur (console, opérateurs, RCON) avec leur motif, plus les commandes de ban/kick observées. Une commande seule ne prouve pas son succès ; une déconnexion n’est pas un kick. Historique par pseudo, pas UUID, potentiellement incomplet ou réduit par la rétention. Certains messages de plugins ne sont pas reconnus."));
                if (Directory.Exists(root))
                {
                    CheckPath(root);
                    var entries = LoadIndex(root); Recover(root, entries);
                    var rows = new List<Tuple<Entry, string>>();
                    foreach (var entry in entries.Where(x => x.State == "live").OrderByDescending(x => x.Day, StringComparer.Ordinal).ThenByDescending(x => x.Time, StringComparer.Ordinal))
                        rows.Add(Tuple.Create(entry, VerifyEvent(EventPath(root, entry), entry).Text));
                    // Un ban/kick confirmé par le log rend la commande correspondante (même cible, même seconde ou suivante) redondante.
                    var confirmed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var row in rows)
                    {
                        string kind = ConfirmedKind(row.Item2);
                        if (kind != null) confirmed.Add(row.Item1.Day + "|" + row.Item1.Player + "|" + kind + "|" + row.Item1.Time);
                    }
                    foreach (var row in rows)
                    {
                        Entry entry = row.Item1; string text = row.Item2;
                        bool kick = text.StartsWith("Kick recorded: ", StringComparison.Ordinal);
                        bool sanction = text.StartsWith(SanctionMarker, StringComparison.Ordinal);
                        Match command = Regex.Match(text, @"\ACommande de modération observée .*?, action (?<action>ban|tempban|kick), motif/arguments: ", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                        if (!kick && !sanction && !command.Success) continue;
                        if (command.Success && IsConfirmedElsewhere(confirmed, entry, command.Groups["action"].Value)) continue;
                        output.AppendLine(entry.Day + " " + entry.Time + " | " + entry.Player + " | " + LocalizeEventText(text));
                    }
                    string status = Path.Combine(root, "status.txt");
                    if (File.Exists(status))
                    {
                        CheckPath(status);
                        if (new FileInfo(status).Length > 16384) throw new InvalidDataException("Invalid history collection status.");
                        output.AppendLine(File.ReadAllText(status, Utf8));
                    }
                }
                result = output.ToString();
            });
            return result;
        }
        private static void AddEvent(string root, Dictionary<string, Entry> entries, byte[] chain, string player, string day, string time, string role, string text)
        {
            string id = Hash(BitConverter.ToString(chain) + "|" + player.ToLowerInvariant() + "|" + role);
            Store(root, entries, new Entry { Id = id, Player = player, Day = day, Time = time, Text = text });
        }
        private static string ConfirmedKind(string text)
        {
            if (text.StartsWith("Kick recorded: ", StringComparison.Ordinal)) return "kick";
            if (text.StartsWith(SanctionMarker + "kick,", StringComparison.Ordinal)) return "kick";
            if (text.StartsWith(SanctionMarker + "ban,", StringComparison.Ordinal)) return "ban";
            return null;
        }
        private static bool IsConfirmedElsewhere(HashSet<string> confirmed, Entry command, string action)
        {
            string kind = string.Equals(action, "kick", StringComparison.OrdinalIgnoreCase) ? "kick" : "ban";
            TimeSpan time;
            if (!TimeSpan.TryParseExact(command.Time, @"hh\:mm\:ss", CultureInfo.InvariantCulture, out time)) return false;
            for (int delay = 0; delay <= 2; delay++)
                if (confirmed.Contains(command.Day + "|" + command.Player + "|" + kind + "|" + time.Add(TimeSpan.FromSeconds(delay)).ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture))) return true;
            return false;
        }
        private static string OriginLabel(string origin)
        {
            if (origin == "console") return AppLanguage.Text("console", "console");
            if (origin == "rcon") return "RCON";
            return origin.StartsWith("admin:", StringComparison.Ordinal) ? AppLanguage.Text("operator ", "opérateur ") + origin.Substring(6) : origin;
        }
        // Keep persisted text unchanged so existing event hashes and reimports remain compatible.
        private static string LocalizeEventText(string text)
        {
            if (text.StartsWith("Kick recorded: ", StringComparison.Ordinal))
                return AppLanguage.Text("Kick recorded (console); reason: ", "Kick enregistré (console) ; motif : ") + text.Substring(15);
            Match sanction = Regex.Match(text, @"\ASanction enregistrée, action (?<action>kick|ban), origine (?<origin>[^\r\n]+?), motif: (?<reason>.*)\z", RegexOptions.CultureInvariant);
            if (sanction.Success)
            {
                string reason = sanction.Groups["reason"].Value.Length == 0 ? AppLanguage.Text("not specified", "non précisé") : sanction.Groups["reason"].Value;
                return string.Format(CultureInfo.CurrentCulture, sanction.Groups["action"].Value == "kick"
                    ? AppLanguage.Text("Kick recorded; source: {0}; reason: {1}", "Kick enregistré ; origine : {0} ; motif : {1}")
                    : AppLanguage.Text("Ban recorded; source: {0}; reason: {1}", "Ban enregistré ; origine : {0} ; motif : {1}"), OriginLabel(sanction.Groups["origin"].Value), reason);
            }
            if (text.StartsWith("Chat: ", StringComparison.Ordinal))
                return string.Format(CultureInfo.CurrentCulture, AppLanguage.Text("Chat: {0}", "Chat : {0}"), text.Substring(6));
            Match command = Regex.Match(text, @"\ACommande observée \(résultat non confirmé\), auteur (?<actor>[A-Za-z0-9_]{1,16}): (?<command>/[^\r\n]*)\z", RegexOptions.CultureInvariant);
            if (command.Success)
                return string.Format(CultureInfo.CurrentCulture, AppLanguage.Text("Observed command (result unconfirmed), author {0}: {1}", "Commande observée (résultat non confirmé), auteur {0}: {1}"), command.Groups["actor"].Value, command.Groups["command"].Value);
            Match moderation = Regex.Match(text, @"\ACommande de modération observée \(sanction non confirmée\), auteur (?<actor>[A-Za-z0-9_]{1,16}), cible (?<target>[A-Za-z0-9_]{1,16}), action (?<action>[A-Za-z]+), motif/arguments: (?<args>[^\r\n]*)\z", RegexOptions.CultureInvariant);
            if (moderation.Success)
                return string.Format(CultureInfo.CurrentCulture, AppLanguage.Text("Observed moderation command (sanction unconfirmed), author {0}, target {1}, action {2}, reason/arguments: {3}", "Commande de modération observée (sanction non confirmée), auteur {0}, cible {1}, action {2}, motif/arguments: {3}"), moderation.Groups["actor"].Value, moderation.Groups["target"].Value, moderation.Groups["action"].Value, moderation.Groups["args"].Value);
            return text;
        }

        private static string ReadLocked(Identity identity, string name, string day, bool tolerant)
        {
            string root = Root(identity);
            string identityNote = AppLanguage.Text("History is grouped by player name, not UUID. A name does not guarantee player identity; renames or reused names may split or mix histories.", "Historique classé par pseudo, pas par UUID. Un pseudo ne garantit pas l’identité du joueur ; renommages ou réutilisations peuvent séparer ou mélanger les historiques.");
            if (!Directory.Exists(root)) return AppLanguage.Text("No collected player history.", "Aucun historique joueur collecté.") + Environment.NewLine + identityNote;
            CheckPath(root);
            List<Entry> entries = null;
            lock (CacheGate)
            {
                if (cacheKey == identity.Key && cacheEntries != null && DateTime.UtcNow - cacheAt < CacheLifetime) entries = cacheEntries;
            }
            if (entries == null)
            {
                entries = LoadIndex(root, tolerant);
                if (!tolerant)
                {
                    Recover(root, entries);
                    lock (CacheGate) { cacheKey = identity.Key; cacheEntries = entries; cacheAt = DateTime.UtcNow; cacheText.Clear(); }
                }
            }
            var output = new StringBuilder();
            output.AppendLine(identityNote);
            output.AppendLine(AppLanguage.Text("Observed events only; sanctions are not confirmed. Unknown dates and older events may be discarded first. History can be incomplete.", "Événements observés uniquement ; sanctions non confirmées. Les dates inconnues et les événements anciens peuvent être supprimés en premier. Historique potentiellement incomplet."));
            string status = Path.Combine(root, "status.txt");
            if (File.Exists(status))
            {
                CheckPath(status);
                if (new FileInfo(status).Length > 16384) throw new InvalidDataException("Invalid history collection status.");
                string warning = File.ReadAllText(status, Utf8);
                if (warning.Length != 0) output.AppendLine(warning);
            }
            if (day != null) output.AppendLine(AppLanguage.Text("Day on this computer: ", "Jour sur ce PC : ") + day + AppLanguage.Text(". The server timezone may differ.", ". Le fuseau du serveur peut différer."));
            foreach (Entry e in entries.Where(x => x.State == "live" && (day == null || x.Day == day) && string.Equals(x.Player, name, StringComparison.OrdinalIgnoreCase)).OrderBy(x => x.Day == "unknown" ? "" : x.Day, StringComparer.Ordinal).ThenBy(x => x.Time, StringComparer.Ordinal).ThenBy(x => x.Id, StringComparer.Ordinal))
            {
                Entry record;
                try { record = VerifyEvent(EventPath(root, e), e); }
                catch (Exception ex) when (tolerant && (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidDataException || ex is SerializationException)) { continue; }
                output.AppendLine((e.Day == "unknown" ? AppLanguage.Text("unknown date", "date inconnue") : e.Day) + " " + e.Time + " — " + LocalizeEventText(record.Text));
            }
            if (day != null)
            {
                List<Entry> unknown = entries.Where(x => x.State == "live" && x.Day == "unknown" && string.Equals(x.Player, name, StringComparison.OrdinalIgnoreCase)).OrderByDescending(x => x.Time, StringComparer.Ordinal).ThenBy(x => x.Id, StringComparer.Ordinal).Take(50).ToList();
                if (unknown.Count > 0)
                {
                    output.AppendLine().AppendLine(AppLanguage.Text("Undated events (up to 50, ordered by time of day; they may be from another day):", "Événements non datés (50 au maximum, triés par heure ; ils peuvent provenir d’un autre jour) :"));
                    foreach (Entry e in unknown)
                        {
                            try { output.AppendLine(e.Time + " — " + LocalizeEventText(VerifyEvent(EventPath(root, e), e).Text)); }
                            catch (Exception ex) when (tolerant && (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidDataException || ex is SerializationException)) { }
                        }
                }
            }
            return output.ToString();
        }
    }
}
