using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace ProjetInfo
{
    // Mode local : les fonctions qui envoient un script bash embarqué à Ubuntu (répartition des cœurs, redémarrage automatique,
    // sauvegardes, Folia) sont reprises ici en C# pour Windows. Les écrans restent identiques : ils lisent la même sortie texte.
    internal static class LocalScripts
    {
        private static readonly Regex Invocation = new Regex(@"^printf %s '(?<b64>[A-Za-z0-9+/=]*)' \| base64 -d \| /bin/bash -s -- (?<args>.*)$", RegexOptions.Singleline);

        // Retourne null si la commande n'est pas l'un de ces scripts embarqués.
        internal static LocalShellResult TryRun(string text)
        {
            Match match = Invocation.Match(text);
            if (!match.Success) return null;
            string script;
            try { script = Encoding.UTF8.GetString(Convert.FromBase64String(match.Groups["b64"].Value)); }
            catch (FormatException) { return null; }
            List<string> args = LocalShell.Arguments(match.Groups["args"].Value);
            try
            {
                if (script.Contains("serverhome-backup-")) return LocalBackup.Run(script, args);
                if (script.Contains("serverhome-restart-")) return LocalRestart.Run(script, args);
                if (script.Contains("xmx_of()")) return LocalCpu.Run(args);
                if (script.Contains("aide Folia")) return LocalFolia.Run(args);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is ArgumentException)
            {
                return LocalShellResult.Fail(1, ex.Message);
            }
            return null;
        }

        // Valeur « nom='...' » d'un script personnalisé par ServerHome (dossier du serveur, nom encodé...).
        internal static string Value(string script, string name)
        {
            Match match = Regex.Match(script, @"(?m)^" + name + @"=(?:.*?)('(?:[^']|'\\'')*')\s*$");
            return match.Success ? LocalShell.Arguments(match.Groups[1].Value)[0] : null;
        }

        internal static string Id(string script, string prefix)
        {
            Match match = Regex.Match(script, "'" + prefix + "-(?<id>[0-9a-f]+)'");
            if (!match.Success) throw new InvalidOperationException("Invalid script.");
            return match.Groups["id"].Value;
        }

        internal static string ScheduleRoot(string id)
        {
            return HostMode.ToWindows(HostMode.Home + "/.serverhome/schedules/" + id);
        }

        internal static long Now() { return DateTimeOffset.UtcNow.ToUnixTimeSeconds(); }

        internal static void Log(string file, string message)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.AppendAllText(file, DateTime.Now.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture) + " " + message + "\n");
        }

        internal static string Tail(string file, int count)
        {
            if (!File.Exists(file)) return string.Empty;
            string[] all = File.ReadAllLines(file);
            return string.Join("\n", all.Skip(Math.Max(0, all.Length - count))) + "\n";
        }

        internal static void WriteAtomic(string file, string content)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            string temporary = file + ".new";
            File.WriteAllText(temporary, content);
            if (File.Exists(file)) File.Delete(file);
            File.Move(temporary, file);
        }
    }

    // Énumère les processus enfants (cmd.exe -> java.exe) pour appliquer l'affinité CPU au vrai processus du serveur.
    internal static class ProcessTree
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct ProcessEntry
        {
            public uint Size, Usage, ProcessId;
            public IntPtr DefaultHeap;
            public uint ModuleId, Threads, ParentProcessId;
            public int PriorityClassBase;
            public uint Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string ExeFile;
        }

        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool Process32FirstW(IntPtr snapshot, ref ProcessEntry entry);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool Process32NextW(IntPtr snapshot, ref ProcessEntry entry);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr handle);

        internal static List<int> Descendants(int rootId)
        {
            var parents = new Dictionary<int, List<int>>();
            IntPtr snapshot = CreateToolhelp32Snapshot(2, 0);
            if (snapshot == IntPtr.Zero || snapshot == new IntPtr(-1)) return new List<int>();
            try
            {
                var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf(typeof(ProcessEntry)) };
                for (bool ok = Process32FirstW(snapshot, ref entry); ok; ok = Process32NextW(snapshot, ref entry))
                {
                    List<int> children;
                    if (!parents.TryGetValue((int)entry.ParentProcessId, out children)) parents[(int)entry.ParentProcessId] = children = new List<int>();
                    children.Add((int)entry.ProcessId);
                }
            }
            finally { CloseHandle(snapshot); }
            var result = new List<int>();
            var queue = new Queue<int>();
            queue.Enqueue(rootId);
            while (queue.Count > 0)
            {
                List<int> children;
                if (!parents.TryGetValue(queue.Dequeue(), out children)) continue;
                foreach (int child in children)
                {
                    if (result.Contains(child) || child == rootId) continue;
                    result.Add(child);
                    queue.Enqueue(child);
                }
            }
            return result;
        }
    }

    internal static class CpuList
    {
        private static int Count { get { return Math.Min(63, Environment.ProcessorCount); } }

        // Les 3 premiers cœurs restent à Windows et à l'utilisateur (au moins 1 cœur reste disponible pour les serveurs).
        internal static int Reserved { get { return CpuAffinity.ReservedCores(Count); } }

        internal static string DefaultList()
        {
            return Reserved.ToString(CultureInfo.InvariantCulture) + "-" + (Count - 1).ToString(CultureInfo.InvariantCulture);
        }

        // « 0-3,6 » -> masque d'affinité Windows ; 0 si la liste est invalide, hors des cœurs disponibles ou dans les cœurs réservés.
        internal static long Mask(string list)
        {
            if (string.IsNullOrWhiteSpace(list) || !Regex.IsMatch(list.Trim(), @"\A\d+(-\d+)?(,\d+(-\d+)?)*\z")) return 0;
            long mask = 0;
            int count = Count;
            int reserved = Reserved;
            foreach (string part in list.Trim().Split(','))
            {
                string[] range = part.Split('-');
                int from = int.Parse(range[0], CultureInfo.InvariantCulture), to = range.Length > 1 ? int.Parse(range[1], CultureInfo.InvariantCulture) : from;
                if (to < from || to >= count || from < reserved) return 0;
                for (int cpu = from; cpu <= to; cpu++) mask |= 1L << cpu;
            }
            return mask;
        }

        internal static string Format(long mask)
        {
            var parts = new List<string>();
            for (int cpu = 0; cpu < 63; cpu++)
            {
                if ((mask & (1L << cpu)) == 0) continue;
                int end = cpu;
                while (end + 1 < 63 && (mask & (1L << (end + 1))) != 0) end++;
                parts.Add(end == cpu ? cpu.ToString(CultureInfo.InvariantCulture) : cpu.ToString(CultureInfo.InvariantCulture) + "-" + end.ToString(CultureInfo.InvariantCulture));
                cpu = end;
            }
            return string.Join(",", parts);
        }
    }

    internal static class LocalCpu
    {
        private static string B64(string value) { return Convert.ToBase64String(Encoding.UTF8.GetBytes(value)); }

        internal static int XmxMb(string directory)
        {
            foreach (string file in new[] { "user_jvm_args.txt", "variables.txt", "start.bat", "run.bat" })
            {
                string path = Path.Combine(directory, file);
                if (!File.Exists(path)) continue;
                Match match = Regex.Match(File.ReadAllText(path), @"-Xmx(\d+)([MmGg])");
                if (!match.Success) continue;
                int value = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
                return char.ToUpperInvariant(match.Groups[2].Value[0]) == 'G' ? value * 1024 : value;
            }
            return 0;
        }

        // Refuse un démarrage si la RAM cumulée des serveurs lancés dépasse la limite (RAM totale moins 8 Gio réservés à Windows).
        internal static string CombinedRamViolation(string directory)
        {
            decimal safeRam = LocalServerFiles.GetMaximumSafeRamGiB();
            string self = Path.GetFullPath(directory).TrimEnd('\\');
            decimal totalMb = XmxMb(directory);
            var running = new List<string>();
            if (Directory.Exists(LocalPaths.Servers))
            {
                foreach (string other in Directory.GetDirectories(LocalPaths.Servers))
                {
                    if (string.Equals(Path.GetFullPath(other).TrimEnd('\\'), self, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!LocalServerSession.For(HostMode.ServerDirectory(Path.GetFileName(other))).IsServerProcessRunning()) continue;
                    totalMb += XmxMb(other);
                    running.Add(Path.GetFileName(other));
                }
            }
            if (running.Count == 0 || totalMb / 1024M <= safeRam) return null;
            return AppLanguage.Text("Starting this server would allocate ", "Démarrer ce serveur allouerait ") + (totalMb / 1024M).ToString("0.##", CultureInfo.InvariantCulture)
                + AppLanguage.Text(" GiB of JVM memory together with ", " Gio de mémoire JVM avec ") + string.Join(", ", running)
                + AppLanguage.Text(", but the limit is ", ", mais la limite est de ") + safeRam.ToString("0.0", CultureInfo.InvariantCulture)
                + AppLanguage.Text(" GiB (8 GiB are reserved for Windows). Stop a running server or lower the -Xmx values.", " Gio (8 Gio sont réservés à Windows). Arrêtez un serveur en cours ou réduisez les valeurs -Xmx.");
        }

        internal static LocalShellResult Run(List<string> args)
        {
            string operation = args.Count > 0 ? args[0] : string.Empty;
            if (operation == "scan") return Scan();
            if (operation == "apply" && args.Count >= 3) return Apply(args[1] == "1", args[2]);
            return LocalShellResult.Fail(1, "Invalid operation.");
        }

        private static LocalShellResult Scan()
        {
            var output = new StringBuilder();
            int count = Math.Min(64, Environment.ProcessorCount);
            output.Append("CPUS 0-").Append(count - 1).Append('\n');
            string model = string.Empty;
            try
            {
                using (var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
                    model = (key == null ? null : key.GetValue("ProcessorNameString") as string) ?? string.Empty;
            }
            catch (Exception ex) when (ex is System.Security.SecurityException || ex is UnauthorizedAccessException) { }
            output.Append("MODEL ").Append(B64(model.Trim())).Append('\n');
            output.Append("MEM ").Append(LocalServerFiles.TotalPhysicalKb() / 1024).Append(' ').Append(LocalServerFiles.AvailablePhysicalKb() / 1024).Append('\n');
            output.Append("TASKSET 1\n");
            if (Directory.Exists(LocalPaths.Servers))
            {
                foreach (string directory in Directory.GetDirectories(LocalPaths.Servers))
                {
                    if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) continue;
                    if (!File.Exists(Path.Combine(directory, "start.bat")) && !File.Exists(Path.Combine(directory, "run.bat"))) continue;
                    string name = Path.GetFileName(directory);
                    LocalServerSession session = LocalServerSession.For(HostMode.ServerDirectory(name));
                    string live = session.LiveAffinity();
                    string saved = "-";
                    string file = Path.Combine(directory, ".serverhome-cpus");
                    if (File.Exists(file))
                    {
                        string first = (File.ReadAllLines(file).FirstOrDefault() ?? string.Empty).Replace(" ", string.Empty).Trim();
                        if (Regex.IsMatch(first, @"\A[0-9,-]+\z")) saved = first;
                    }
                    output.Append("SRV ").Append(B64(name)).Append(' ').Append(session.IsServerProcessRunning() ? 1 : 0).Append(' ').Append(XmxMb(directory)).Append(' ')
                        .Append(saved).Append(' ').Append(string.IsNullOrEmpty(live) ? "-" : live).Append('\n');
                }
            }
            return LocalShellResult.Ok(output.ToString());
        }

        private static LocalShellResult Apply(bool live, string planBase64)
        {
            string plan;
            try { plan = Encoding.UTF8.GetString(Convert.FromBase64String(planBase64)); }
            catch (FormatException) { return LocalShellResult.Fail(1, "Invalid plan."); }
            var output = new StringBuilder();
            foreach (string raw in plan.Replace("\r", string.Empty).Split('\n'))
            {
                if (raw.Trim().Length == 0) continue;
                string[] parts = raw.Split(new[] { ' ' }, 2);
                string encoded = parts[0], list = parts.Length > 1 ? parts[1].Trim() : string.Empty;
                string name;
                try { name = Encoding.UTF8.GetString(Convert.FromBase64String(encoded)); }
                catch (FormatException) { output.Append("ERR ").Append(encoded).Append(" bad-name\n"); continue; }
                if (name.Length == 0 || name == "." || name == ".." || name.IndexOfAny(new[] { '/', '\\' }) >= 0 || name.Any(char.IsControl)) { output.Append("ERR ").Append(encoded).Append(" bad-name\n"); continue; }
                string directory = Path.Combine(LocalPaths.Servers, name);
                if (!Directory.Exists(directory)) { output.Append("ERR ").Append(encoded).Append(" missing\n"); continue; }
                string file = Path.Combine(directory, ".serverhome-cpus");
                string target;
                try
                {
                    if (list == "-")
                    {
                        if (File.Exists(file)) File.Delete(file);
                        target = CpuList.DefaultList();
                    }
                    else
                    {
                        if (CpuList.Mask(list) == 0) { output.Append("ERR ").Append(encoded).Append(" invalid-cpus\n"); continue; }
                        LocalScripts.WriteAtomic(file, list + "\n");
                        target = list;
                    }
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { output.Append("ERR ").Append(encoded).Append(" write\n"); continue; }
                int applied = live ? LocalServerSession.For(HostMode.ServerDirectory(name)).ApplyAffinityList(target) : 0;
                output.Append("OK ").Append(encoded).Append(' ').Append(applied).Append('\n');
            }
            return LocalShellResult.Ok(output.ToString());
        }
    }

    // Redémarrage automatique : planification enregistrée sur disque, exécutée par la minuterie de ServerHome (l'application doit rester ouverte).
    internal static class LocalRestart
    {
        internal static LocalShellResult Run(string script, List<string> args)
        {
            string id = LocalScripts.Id(script, "serverhome-restart");
            string directory = LocalScripts.Value(script, "dir");
            string root = LocalScripts.ScheduleRoot(id);
            string schedule = Path.Combine(root, "restart.schedule");
            string operation = args.Count > 0 ? args[0] : string.Empty;

            if (operation == "read")
            {
                string line = File.Exists(schedule) ? File.ReadAllLines(schedule).FirstOrDefault() : null;
                if (string.IsNullOrWhiteSpace(line)) line = "0 0 0";
                var output = new StringBuilder();
                output.Append(line.EndsWith(" 1", StringComparison.Ordinal) ? "ENABLED" : "DISABLED").Append('\n').Append(line).Append('\n').Append("CRON_ACTIVE\n");
                output.Append(LocalScripts.Tail(Path.Combine(root, "restart.log"), 4));
                return LocalShellResult.Ok(output.ToString());
            }
            if ((operation == "enable" || operation == "disable") && args.Count >= 2)
            {
                int interval;
                if (!int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out interval) || interval < 1 || interval > 525600)
                    return LocalShellResult.Fail(1, "Invalid interval.");
                LocalScripts.WriteAtomic(Path.Combine(root, "restart.dir"), directory);
                LocalScripts.WriteAtomic(schedule, interval.ToString(CultureInfo.InvariantCulture) + " " + (LocalScripts.Now() + interval * 60L).ToString(CultureInfo.InvariantCulture) + " " + (operation == "enable" ? "1" : "0") + "\n");
                LocalScheduler.Ensure();
                return LocalShellResult.Ok(string.Empty);
            }
            return LocalShellResult.Fail(1, "Invalid scheduler operation.");
        }

        internal static void Tick(string root)
        {
            string schedule = Path.Combine(root, "restart.schedule"), dirFile = Path.Combine(root, "restart.dir");
            if (!File.Exists(schedule) || !File.Exists(dirFile)) return;
            string[] fields = (File.ReadAllLines(schedule).FirstOrDefault() ?? string.Empty).Split(' ');
            int interval; long next;
            if (fields.Length != 3 || fields[2] != "1" || !int.TryParse(fields[0], out interval) || !long.TryParse(fields[1], out next)) return;
            long now = LocalScripts.Now();
            if (now < next) return;
            LocalScripts.WriteAtomic(schedule, interval.ToString(CultureInfo.InvariantCulture) + " " + (now + interval * 60L).ToString(CultureInfo.InvariantCulture) + " 1\n");
            string directory = File.ReadAllText(dirFile).Trim();
            string log = Path.Combine(root, "restart.log");
            if (!LocalScheduler.TryBegin(root)) return;
            Task.Run(() =>
            {
                try { Restart(directory, log); }
                catch (Exception ex) { LocalScripts.Log(log, "ERROR: " + ex.Message); }
                finally { LocalScheduler.End(root); }
            });
        }

        private static void Restart(string directory, string log)
        {
            LocalServerSession session = LocalServerSession.For(directory);
            if (session.Status() != "MANAGED") { LocalScripts.Log(log, "SKIPPED: no managed session; server was not started"); return; }
            LocalScripts.Log(log, "Sending stop to managed server");
            if (session.Send("stop") != "SENT") { LocalScripts.Log(log, "ERROR: stop could not be sent; no restart attempted"); return; }
            for (int attempt = 0; attempt < 150 && session.Status() == "MANAGED"; attempt++) Thread.Sleep(2000);
            if (session.Status() == "MANAGED") { LocalScripts.Log(log, "ERROR: server did not stop within 5 minutes; no restart attempted"); return; }
            for (int attempt = 0; attempt < 10 && session.Status() != "STOPPED"; attempt++) Thread.Sleep(1000);
            session.Start();
            LocalScripts.Log(log, "Start requested; check the server log for successful startup");
        }
    }

    // Sauvegardes : archives .tar.gz créées avec tar.exe (fourni par Windows 10 et 11), mêmes noms et même tri que sur Ubuntu.
    internal static class LocalBackup
    {
        private static readonly object Gate = new object();

        private static string StoreFolder(string script)
        {
            Match match = Regex.Match(script, @"(?m)^store=.*?/backups/""('(?:[^']|'\\'')*')");
            if (!match.Success) throw new InvalidOperationException("Invalid script.");
            return HostMode.ToWindows(HostMode.Home + "/ServerHomeData/backups/" + LocalShell.Arguments(match.Groups[1].Value)[0]);
        }

        private static bool ValidNumbers(string interval, string keep, string scope, out int i, out int k, out int s)
        {
            i = k = s = 0;
            return int.TryParse(interval, NumberStyles.None, CultureInfo.InvariantCulture, out i) && int.TryParse(keep, NumberStyles.None, CultureInfo.InvariantCulture, out k) && int.TryParse(scope, NumberStyles.None, CultureInfo.InvariantCulture, out s)
                && i >= 10 && i <= 525600 && k >= 1 && k <= 100 && (s == 0 || s == 1);
        }

        internal static LocalShellResult Run(string script, List<string> args)
        {
            string id = LocalScripts.Id(script, "serverhome-backup");
            string directory = LocalScripts.Value(script, "dir");
            string store = StoreFolder(script);
            string root = LocalScripts.ScheduleRoot(id);
            string schedule = Path.Combine(root, "backup.schedule");
            string operation = args.Count > 0 ? args[0] : string.Empty;

            if (operation == "status")
            {
                string line = File.Exists(schedule) ? File.ReadAllLines(schedule).FirstOrDefault() : null;
                if (string.IsNullOrWhiteSpace(line)) line = "0 0 0 7 0";
                var output = new StringBuilder();
                output.Append(line.Split(' ').Length > 2 && line.Split(' ')[2] == "1" ? "ENABLED" : "DISABLED").Append('\n').Append(line).Append('\n').Append("CRON_ACTIVE\n");
                FileInfo[] files = Directory.Exists(store) ? new DirectoryInfo(store).GetFiles("*.tar.gz") : new FileInfo[0];
                output.Append(files.Length).Append(' ').Append(files.Sum(f => f.Length)).Append('\n');
                foreach (FileInfo file in files.OrderByDescending(f => f.LastWriteTimeUtc).Take(12))
                    output.Append(new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero).ToUnixTimeSeconds()).Append(' ').Append(file.Length).Append(' ').Append(file.Name).Append('\n');
                output.Append("---\n").Append(LocalScripts.Tail(Path.Combine(root, "backup.log"), 6));
                return LocalShellResult.Ok(output.ToString());
            }
            if (operation == "now")
            {
                string scope = args.Count > 1 ? args[1] : "0";
                if (scope != "0" && scope != "1") return LocalShellResult.Fail(1, "Invalid backup scope.");
                if (!Monitor.TryEnter(Gate)) return LocalShellResult.Fail(1, "A backup is already running.");
                try { return LocalShellResult.Ok("OK " + Backup(root, directory, store, "manual", scope == "1") + "\n"); }
                finally { Monitor.Exit(Gate); }
            }
            if ((operation == "enable" || operation == "disable") && args.Count >= 4)
            {
                int interval, keep, scope;
                if (!ValidNumbers(args[1], args[2], args[3], out interval, out keep, out scope)) return LocalShellResult.Fail(1, "Invalid backup settings.");
                if (!Monitor.TryEnter(Gate, 5000)) return LocalShellResult.Fail(1, "A backup is in progress. Try again after it completes.");
                try
                {
                    LocalScripts.WriteAtomic(Path.Combine(root, "backup.dir"), directory + "\n" + store);
                    LocalScripts.WriteAtomic(schedule, interval.ToString(CultureInfo.InvariantCulture) + " " + (LocalScripts.Now() + interval * 60L).ToString(CultureInfo.InvariantCulture) + " " + (operation == "enable" ? "1" : "0") + " " + keep.ToString(CultureInfo.InvariantCulture) + " " + scope.ToString(CultureInfo.InvariantCulture) + "\n");
                }
                finally { Monitor.Exit(Gate); }
                LocalScheduler.Ensure();
                return LocalShellResult.Ok(string.Empty);
            }
            return LocalShellResult.Fail(1, "Invalid backup operation.");
        }

        internal static void Tick(string root)
        {
            string schedule = Path.Combine(root, "backup.schedule"), dirFile = Path.Combine(root, "backup.dir");
            if (!File.Exists(schedule) || !File.Exists(dirFile)) return;
            string[] fields = (File.ReadAllLines(schedule).FirstOrDefault() ?? string.Empty).Split(' ');
            int interval, keep, scope; long next;
            if (fields.Length != 5 || fields[2] != "1" || !long.TryParse(fields[1], out next) || !ValidNumbers(fields[0], fields[3], fields[4], out interval, out keep, out scope)) return;
            long now = LocalScripts.Now();
            if (now < next) return;
            LocalScripts.WriteAtomic(schedule, interval.ToString(CultureInfo.InvariantCulture) + " " + (now + interval * 60L).ToString(CultureInfo.InvariantCulture) + " 1 " + keep.ToString(CultureInfo.InvariantCulture) + " " + scope.ToString(CultureInfo.InvariantCulture) + "\n");
            string[] data = File.ReadAllText(dirFile).Split('\n');
            if (data.Length < 2) return;
            string directory = data[0].Trim(), store = data[1].Trim();
            string log = Path.Combine(root, "backup.log");
            if (!LocalScheduler.TryBegin(root + "#backup")) return;
            Task.Run(() =>
            {
                try
                {
                    lock (Gate)
                    {
                        Backup(root, directory, store, "auto", scope == 1);
                        Prune(store, keep, log);
                    }
                }
                catch (Exception ex) { LocalScripts.Log(log, "ERROR: " + ex.Message); }
                finally { LocalScheduler.End(root + "#backup"); }
            });
        }

        private static void Prune(string store, int keep, string log)
        {
            if (!Directory.Exists(store)) return;
            foreach (FileInfo old in new DirectoryInfo(store).GetFiles("auto-*.tar.gz").OrderByDescending(f => f.LastWriteTimeUtc).Skip(keep))
            {
                old.Delete();
                LocalScripts.Log(log, "Old automatic backup removed: " + old.Name);
            }
        }

        internal static int Tar(string arguments, out string error)
        {
            string exe = Path.Combine(Environment.SystemDirectory, "tar.exe");
            if (!File.Exists(exe)) throw new IOException("tar.exe is required (Windows 10 or newer).");
            var info = new ProcessStartInfo { FileName = exe, Arguments = arguments, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            var errors = new StringBuilder();
            using (var process = new Process { StartInfo = info })
            {
                process.OutputDataReceived += (s, e) => { };
                process.ErrorDataReceived += (s, e) => { if (e.Data != null) errors.AppendLine(e.Data); };
                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                process.WaitForExit();
                error = errors.ToString();
                return process.ExitCode;
            }
        }

        // Retourne « nom taille état » comme le script Ubuntu.
        private static string Backup(string root, string remoteDirectory, string store, string kind, bool worldOnly)
        {
            string log = Path.Combine(root, "backup.log");
            string real = HostMode.ToWindows(remoteDirectory);
            if (!Directory.Exists(real)) throw new IOException("Server directory not found.");
            Directory.CreateDirectory(store);
            long need = LocalProcesses.DirectorySizeBytes(real);
            long available = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(store))).AvailableFreeSpace;
            if (available <= need / 2) throw new IOException("Not enough free disk space for the backup.");

            LocalServerSession session = LocalServerSession.For(remoteDirectory);
            string status = session.Status();
            string state = status == "MANAGED" ? "managed" : status == "EXTERNAL" ? "external" : "stopped";
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            string final = Path.Combine(store, kind + "-" + stamp + ".tar.gz");
            string partial = Path.Combine(store, "." + kind + "-" + stamp + ".partial");
            bool saveOff = false;
            try
            {
                if (state == "managed")
                {
                    LocalScripts.Log(log, "Pausing world saving and flushing the world to disk");
                    if (session.Send("save-off") != "SENT") throw new IOException("Could not pause world saving.");
                    saveOff = true;
                    session.Send("save-all flush");
                    Thread.Sleep(10000);
                }
                var exclusions = new StringBuilder(" --exclude=./logs --exclude=./crash-reports --exclude=./cache --exclude=./.serverhome-control.lock");
                if (worldOnly) exclusions.Append(" --exclude=./mods --exclude=./libraries --exclude=./versions \"--exclude=./*.jar\"");
                LocalScripts.Log(log, "Backup started (kind " + kind + ", server " + state + ", scope " + (worldOnly ? 1 : 0) + ")");
                string error;
                int code = Tar("-C \"" + real + "\" -czf \"" + partial + "\"" + exclusions + " .", out error);
                if (code > 1) throw new IOException("tar failed (exit " + code + "). " + error.Trim());
                if (Tar("-tzf \"" + partial + "\"", out error) != 0) throw new IOException("The backup archive could not be verified.");
                if (File.Exists(final)) File.Delete(final);
                File.Move(partial, final);
                if (saveOff)
                {
                    if (session.Send("save-on") != "SENT") LocalScripts.Log(log, "WARNING: could not re-enable world saving; run save-on in the server console");
                    saveOff = false;
                }
                long size = new FileInfo(final).Length;
                LocalScripts.Log(log, "Backup finished: " + Path.GetFileName(final) + " (" + size.ToString(CultureInfo.InvariantCulture) + " bytes)");
                return Path.GetFileName(final) + " " + size.ToString(CultureInfo.InvariantCulture) + " " + state;
            }
            catch (Exception ex)
            {
                LocalScripts.Log(log, "ERROR: " + ex.Message);
                throw;
            }
            finally
            {
                if (File.Exists(partial)) { try { File.Delete(partial); } catch (IOException) { } }
                if (saveOff) session.Send("save-on");
            }
        }
    }

    // Folia : analyse, remplacement de server.jar, retour arrière et réglage des threads pour un serveur local.
    internal static class LocalFolia
    {
        internal static LocalShellResult Run(List<string> args)
        {
            string command = args.Count > 0 ? args[0] : string.Empty;
            string remote = args.Count > 1 ? args[1] : string.Empty;
            string directory = string.IsNullOrEmpty(remote) ? null : HostMode.ToWindows(remote);
            if (directory == null || !Directory.Exists(directory) || (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                return LocalShellResult.Fail(2, "Dossier du serveur invalide.");
            switch (command)
            {
                case "inspect": return Inspect(directory);
                case "swap": return Swap(directory, args.Count > 2 ? args[2] : string.Empty);
                case "revert": return Revert(directory);
                case "tune": return Tune(directory, args.Skip(2).ToList());
                default: return LocalShellResult.Fail(2, "Commande inconnue.");
            }
        }

        private static string ZipText(string zipPath, int limit, params string[] entries)
        {
            try
            {
                using (var stream = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var archive = new ZipArchive(stream, ZipArchiveMode.Read))
                {
                    var text = new StringBuilder();
                    foreach (string name in entries)
                    {
                        ZipArchiveEntry entry = archive.GetEntry(name);
                        if (entry == null) continue;
                        using (var reader = new StreamReader(entry.Open(), Encoding.UTF8))
                        {
                            var buffer = new char[limit];
                            int count = reader.ReadBlock(buffer, 0, buffer.Length);
                            text.Append(buffer, 0, count).Append('\n');
                        }
                    }
                    return text.ToString();
                }
            }
            catch (InvalidDataException) { return string.Empty; }
            catch (IOException) { return string.Empty; }
        }

        private static string Current(string config)
        {
            var output = new StringBuilder();
            string section = string.Empty;
            foreach (string line in File.ReadAllLines(config))
            {
                if (line.Length > 0 && line[0] != ' ' && line[0] != '#' && line[0] != '\t') section = line.Split(new[] { ' ', '\t' }, 2)[0];
                string[] tokens = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (tokens.Length < 2) continue;
                if (section == "threaded-regions:" && tokens[0] == "threads:") output.Append("TICK ").Append(tokens[1]).Append('\n');
                if (section == "chunk-system:" && tokens[0] == "io-threads:") output.Append("IO ").Append(tokens[1]).Append('\n');
                if (section == "chunk-system:" && tokens[0] == "worker-threads:") output.Append("WORKERS ").Append(tokens[1]).Append('\n');
            }
            return output.ToString();
        }

        private static LocalShellResult Inspect(string directory)
        {
            var output = new StringBuilder();
            output.Append("CORES ").Append(Environment.ProcessorCount - CpuList.Reserved).Append('\n');
            output.Append("MEM ").Append(LocalServerFiles.TotalPhysicalKb() / 1024).Append('\n');
            output.Append("JAVA openjdk version \"25\" (Java is downloaded automatically by ServerHome)\n");
            output.Append("RUNNING ").Append(LocalProcesses.AnyServerJavaRunning() ? 1 : 0).Append('\n');
            string jar = Path.Combine(directory, "server.jar");
            bool hasJar = File.Exists(jar) && (File.GetAttributes(jar) & FileAttributes.ReparsePoint) == 0;
            output.Append("JAR ").Append(hasJar ? 1 : 0).Append('\n');
            if (hasJar)
            {
                Match version = Regex.Match(ZipText(jar, 4096, "version.json"), "\"id\"\\s*:\\s*\"([0-9][0-9.]*)\"");
                output.Append("VERSION ").Append(version.Success ? version.Groups[1].Value : string.Empty).Append('\n');
            }
            string latest = Path.Combine(directory, "logs", "latest.log");
            if (File.Exists(latest))
            {
                string text;
                using (var stream = new FileStream(latest, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream, Encoding.UTF8)) text = reader.ReadToEnd();
                MatchCollection software = Regex.Matches(text, @"This server is running ([A-Za-z]+)");
                output.Append("SOFTWARE ").Append(software.Count > 0 ? software[software.Count - 1].Groups[1].Value : string.Empty).Append('\n');
                MatchCollection logVersion = Regex.Matches(text, @"Starting minecraft server version ([0-9.]+)");
                output.Append("LOGVERSION ").Append(logVersion.Count > 0 ? logVersion[logVersion.Count - 1].Groups[1].Value : string.Empty).Append('\n');
            }
            string mods = Path.Combine(directory, "mods");
            output.Append("MODS ").Append(Directory.Exists(mods) ? Directory.GetFiles(mods, "*.jar").Length : 0).Append('\n');
            bool loaders = new[] { "net\\minecraftforge", "net\\neoforged", "net\\fabricmc" }.Any(p => Directory.Exists(Path.Combine(directory, "libraries", p)));
            output.Append("LOADERS ").Append(loaders ? 1 : 0).Append('\n');
            string launcher = new[] { "start.bat", "run.bat" }.FirstOrDefault(f => File.Exists(Path.Combine(directory, f)) && File.ReadAllText(Path.Combine(directory, f)).Contains("-jar server.jar"));
            output.Append("LAUNCHER ").Append(launcher ?? string.Empty).Append('\n');
            string config = Path.Combine(directory, "config", "paper-global.yml");
            if (File.Exists(config)) output.Append("CONFIG 1\n").Append(Current(config));
            else output.Append("CONFIG 0\n");
            output.Append("PREVIOUS ").Append(Directory.GetFiles(directory, "server.jar.before-folia-*").Length).Append('\n');
            string plugins = Path.Combine(directory, "plugins");
            if (Directory.Exists(plugins))
            {
                foreach (string plugin in Directory.GetFiles(plugins, "*.jar").OrderBy(p => p, StringComparer.Ordinal))
                {
                    bool supported = Regex.IsMatch(ZipText(plugin, 65536, "plugin.yml", "paper-plugin.yml"), @"(?im)^folia-supported:\s*[""']?true");
                    output.Append("PLUGIN ").Append(supported ? 1 : 0).Append(' ').Append(Path.GetFileName(plugin)).Append('\n');
                }
            }
            return LocalShellResult.Ok(output.ToString());
        }

        private static LocalShellResult Swap(string directory, string stage)
        {
            if (stage.Length == 0 || Regex.IsMatch(stage, @"[^A-Za-z0-9._-]")) return LocalShellResult.Fail(2, "Nom de fichier temporaire invalide.");
            if (LocalProcesses.AnyServerJavaRunning()) return LocalShellResult.Fail(3, "Un processus Java fonctionne : arrêtez le serveur.");
            string jar = Path.Combine(directory, "server.jar"), staged = Path.Combine(directory, stage);
            if (!File.Exists(jar)) return LocalShellResult.Fail(4, "server.jar est absent ou n'est pas un fichier ordinaire.");
            if (!File.Exists(staged)) return LocalShellResult.Fail(5, "Le fichier Folia envoyé est introuvable.");
            string keep = "server.jar.before-folia-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            File.Move(jar, Path.Combine(directory, keep));
            try { File.Move(staged, jar); }
            catch (IOException) { File.Move(Path.Combine(directory, keep), jar); return LocalShellResult.Fail(7, string.Empty); }
            return LocalShellResult.Ok("OK " + keep + "\n");
        }

        private static LocalShellResult Revert(string directory)
        {
            if (LocalProcesses.AnyServerJavaRunning()) return LocalShellResult.Fail(3, "Un processus Java fonctionne : arrêtez le serveur.");
            FileInfo last = new DirectoryInfo(directory).GetFiles("server.jar.before-folia-*").OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
            if (last == null) return LocalShellResult.Fail(4, "Aucun jar précédent à restaurer.");
            string jar = Path.Combine(directory, "server.jar"), aside = Path.Combine(directory, "server.jar.folia");
            if (File.Exists(jar)) { if (File.Exists(aside)) File.Delete(aside); File.Move(jar, aside); }
            try { File.Move(last.FullName, jar); }
            catch (IOException)
            {
                if (File.Exists(aside)) File.Move(aside, jar);
                return LocalShellResult.Fail(7, string.Empty);
            }
            return LocalShellResult.Ok("OK " + last.Name + "\n");
        }

        private static LocalShellResult Tune(string directory, List<string> numbers)
        {
            var values = new int[3];
            if (numbers.Count < 3) return LocalShellResult.Fail(2, "Valeur de threads invalide.");
            for (int i = 0; i < 3; i++)
                if (!int.TryParse(numbers[i], NumberStyles.None, CultureInfo.InvariantCulture, out values[i]) || values[i] < 1 || values[i] > 256) return LocalShellResult.Fail(2, "Valeur de threads invalide.");
            string config = Path.Combine(directory, "config", "paper-global.yml");
            if (!File.Exists(config)) return LocalShellResult.Ok("NOCONFIG\n");
            string original = File.ReadAllText(config);
            string newline = original.Contains("\r\n") ? "\r\n" : "\n";
            string[] lines = original.Replace("\r\n", "\n").Split('\n');
            string section = string.Empty;
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                if (line.Length > 0 && line[0] != ' ' && line[0] != '#' && line[0] != '\t') section = line.Split(new[] { ' ', '\t' }, 2)[0];
                string token = line.Trim().Split(new[] { ' ', '\t' }, 2)[0];
                if (section == "threaded-regions:" && token == "threads:") lines[i] = Regex.Replace(line, @"threads:.*", "threads: " + values[0].ToString(CultureInfo.InvariantCulture));
                else if (section == "chunk-system:" && token == "io-threads:") lines[i] = Regex.Replace(line, @"io-threads:.*", "io-threads: " + values[1].ToString(CultureInfo.InvariantCulture));
                else if (section == "chunk-system:" && token == "worker-threads:") lines[i] = Regex.Replace(line, @"worker-threads:.*", "worker-threads: " + values[2].ToString(CultureInfo.InvariantCulture));
            }
            File.Copy(config, config + ".serverhome-bak", true);
            LocalScripts.WriteAtomic(config, string.Join(newline, lines));
            return LocalShellResult.Ok("OK\n" + Current(config));
        }
    }

    // Minuterie qui exécute les redémarrages et sauvegardes planifiés tant que ServerHome est ouvert.
    internal static class LocalScheduler
    {
        private static readonly object Gate = new object();
        private static readonly HashSet<string> Busy = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static Timer timer;

        internal static void Ensure()
        {
            lock (Gate)
                if (timer == null) timer = new Timer(state => Tick(), null, TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(30));
        }

        internal static bool TryBegin(string key) { lock (Gate) return Busy.Add(key); }
        internal static void End(string key) { lock (Gate) Busy.Remove(key); }

        private static void Tick()
        {
            if (!HostMode.IsLocal) return;
            try
            {
                string schedules = HostMode.ToWindows(HostMode.Home + "/.serverhome/schedules");
                if (!Directory.Exists(schedules)) return;
                foreach (string root in Directory.GetDirectories(schedules))
                {
                    LocalRestart.Tick(root);
                    LocalBackup.Tick(root);
                }
            }
            catch (Exception ex) { Form_connection.LogToFile("Scheduler: " + ex.Message); }
        }
    }
}
