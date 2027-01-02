using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace ProjetInfo
{
    // Équivalent local de la session tmux du mode distant : un processus Windows par serveur, avec console mémorisée.
    internal sealed class LocalServerSession
    {
        private static readonly Dictionary<string, LocalServerSession> Sessions = new Dictionary<string, LocalServerSession>(StringComparer.OrdinalIgnoreCase);
        private const int MaxLines = 2000;

        private readonly string directory;
        private readonly object gate = new object();
        private readonly LinkedList<string> lines = new LinkedList<string>();
        private readonly SemaphoreSlim controlLock = new SemaphoreSlim(1, 1);
        private Process process;

        private LocalServerSession(string directory) { this.directory = directory; }

        internal static LocalServerSession For(string remoteDirectory)
        {
            string windows = Path.GetFullPath(HostMode.ToWindows(remoteDirectory)).TrimEnd('\\');
            lock (Sessions)
            {
                LocalServerSession session;
                if (!Sessions.TryGetValue(windows, out session))
                    Sessions[windows] = session = new LocalServerSession(windows);
                return session;
            }
        }

        internal static bool AnyManagedAlive()
        {
            lock (Sessions) return Sessions.Values.Any(s => s.IsAlive());
        }

        // À la fermeture de l'application : arrête proprement les serveurs lancés par ServerHome.
        internal static List<LocalServerSession> RunningSessions()
        {
            lock (Sessions) return Sessions.Values.Where(s => s.IsAlive()).ToList();
        }

        internal string ServerDirectory { get { return directory; } }

        // Les serveurs sont des processus enfants de ServerHome : on les arrête proprement (commande stop) avant de quitter.
        internal static void StopAllForExit()
        {
            List<LocalServerSession> running = RunningSessions();
            foreach (LocalServerSession session in running)
                session.Send("stop");
            DateTime limit = DateTime.UtcNow.AddSeconds(45);
            foreach (LocalServerSession session in running)
            {
                Process process;
                lock (session.gate) process = session.process;
                try
                {
                    if (process != null && !process.WaitForExit((int)Math.Max(0, (limit - DateTime.UtcNow).TotalMilliseconds)))
                        LocalServerFiles.KillProcessTree(process.Id);
                }
                catch (InvalidOperationException) { }
            }
        }

        private bool IsAlive()
        {
            lock (gate)
            {
                try { return process != null && !process.HasExited; }
                catch (InvalidOperationException) { return false; }
            }
        }

        // Le serveur Minecraft garde session.lock ouvert : s'il est verrouillé, un serveur externe tourne dans ce dossier.
        private bool ExternalLockHeld()
        {
            try
            {
                string level = "world";
                string properties = Path.Combine(directory, "server.properties");
                if (File.Exists(properties))
                {
                    Match match = Regex.Match(File.ReadAllText(properties), @"(?m)^level-name=(.+?)\s*$");
                    if (match.Success) level = match.Groups[1].Value;
                }
                string lockFile = Path.Combine(directory, level, "session.lock");
                if (!File.Exists(lockFile)) return false;
                using (new FileStream(lockFile, FileMode.Open, FileAccess.Read, FileShare.None)) return false;
            }
            catch (IOException) { return true; }
            catch (UnauthorizedAccessException) { return false; }
        }

        internal bool IsTmuxInstalled() { return true; }
        internal void InstallTmux() { }

        internal string Status()
        {
            if (IsAlive()) return "MANAGED";
            return ExternalLockHeld() ? "EXTERNAL" : "STOPPED";
        }

        internal bool IsServerProcessRunning() { return IsAlive() || ExternalLockHeld(); }

        internal void WithControlLock(Action action)
        {
            if (!controlLock.Wait(TimeSpan.FromSeconds(10)))
                throw new IOException(AppLanguage.Text("Another server operation is in progress.", "Une autre opération sur le serveur est en cours."));
            try { action(); }
            finally { controlLock.Release(); }
        }

        private void AppendLine(string line)
        {
            if (line == null) return;
            lock (gate)
            {
                lines.AddLast(line);
                while (lines.Count > MaxLines) lines.RemoveFirst();
            }
        }

        private static string FindScript(string directory)
        {
            foreach (string name in new[] { "start.bat", "run.bat" })
            {
                string path = Path.Combine(directory, name);
                if (File.Exists(path)) return path;
            }
            return null;
        }

        internal string Start()
        {
            if (!controlLock.Wait(TimeSpan.FromSeconds(10)))
                throw new IOException(AppLanguage.Text("Another server operation is in progress.", "Une autre opération sur le serveur est en cours."));
            try
            {
                if (IsAlive()) return "MANAGED";
                if (ExternalLockHeld()) return "EXTERNAL";
                string script = FindScript(directory);
                if (script == null)
                    throw new FileNotFoundException(AppLanguage.Text("Neither start.bat nor run.bat was found.", "Ni start.bat ni run.bat n’a été trouvé."));
                string ramIssue = LocalServerFiles.GetRamLimitViolation(directory, script);
                if (ramIssue != null) throw new IOException(ramIssue);
                string combinedIssue = LocalCpu.CombinedRamViolation(directory);
                if (combinedIssue != null) throw new IOException(combinedIssue);

                // Le bon Java est téléchargé au besoin ; Task.Run évite tout blocage avec le contexte de l'interface.
                string java = Task.Run(() => LocalJava.ResolveForServerAsync(directory, text => AppendLine("[ServerHome] " + text))).GetAwaiter().GetResult();
                var info = new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = "/d /s /c \"\"" + script + "\"\"",
                    WorkingDirectory = directory,
                    UseShellExecute = false,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                LocalJava.Apply(info, java);
                var started = new Process { StartInfo = info, EnableRaisingEvents = true };
                started.OutputDataReceived += (s, e) => AppendLine(e.Data);
                started.ErrorDataReceived += (s, e) => AppendLine(e.Data);
                started.Exited += (s, e) => AppendLine("[Server process exited]");
                lock (gate) { lines.Clear(); process = started; }
                started.Start();
                ApplyAffinity(started);
                started.BeginOutputReadLine();
                started.BeginErrorReadLine();
                AppendLine("[ServerHome] " + Path.GetFileName(directory));
                return "STARTED";
            }
            finally { controlLock.Release(); }
        }

        // Groupe de cœurs choisi dans « Répartition des cœurs » (.serverhome-cpus, ex. « 0-3,6 »).
        private void ApplyAffinity(Process started)
        {
            try
            {
                string file = Path.Combine(directory, ".serverhome-cpus");
                string list = File.Exists(file) ? File.ReadAllText(file).Trim() : string.Empty;
                long mask = CpuList.Mask(list);
                if (mask == 0)
                {
                    // Aucun groupe valide enregistré : le serveur évite quand même les cœurs réservés à Windows.
                    list = CpuList.DefaultList();
                    mask = CpuList.Mask(list);
                }
                if (mask == 0) return;
                started.ProcessorAffinity = (IntPtr)mask;
                // Java démarre quelques instants après cmd.exe : on réapplique le groupe au vrai processus du serveur.
                Task.Delay(4000).ContinueWith(t => ApplyAffinityList(list));
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception || ex is IOException) { }
        }

        // Applique un groupe de cœurs au processus du serveur et à ses enfants ; retourne le nombre de processus Java modifiés.
        internal int ApplyAffinityList(string list)
        {
            long mask = CpuList.Mask(list);
            Process current;
            lock (gate) current = process;
            if (mask == 0 || current == null || !IsAlive()) return 0;
            int applied = 0;
            var ids = new List<int> { current.Id };
            ids.AddRange(ProcessTree.Descendants(current.Id));
            foreach (int id in ids)
            {
                try
                {
                    using (Process target = Process.GetProcessById(id))
                    {
                        target.ProcessorAffinity = (IntPtr)mask;
                        if (id != current.Id && string.Equals(target.ProcessName, "java", StringComparison.OrdinalIgnoreCase)) applied++;
                    }
                }
                catch (Exception ex) when (ex is InvalidOperationException || ex is ArgumentException || ex is System.ComponentModel.Win32Exception) { }
            }
            return applied;
        }

        // Groupe de cœurs actuellement utilisé par le Java du serveur (null si le serveur est arrêté).
        internal string LiveAffinity()
        {
            Process current;
            lock (gate) current = process;
            if (current == null || !IsAlive()) return null;
            foreach (int id in ProcessTree.Descendants(current.Id))
            {
                try
                {
                    using (Process target = Process.GetProcessById(id))
                        if (string.Equals(target.ProcessName, "java", StringComparison.OrdinalIgnoreCase))
                            return CpuList.Format((long)target.ProcessorAffinity);
                }
                catch (Exception ex) when (ex is InvalidOperationException || ex is ArgumentException || ex is System.ComponentModel.Win32Exception) { }
            }
            return null;
        }

        internal string Send(string input)
        {
            if (string.IsNullOrWhiteSpace(input) || input.Any(char.IsControl))
                throw new ArgumentException(AppLanguage.Text("Enter a single console command without control characters.", "Saisissez une seule commande de console sans caractères de contrôle."));
            Process current;
            lock (gate) current = process;
            if (current == null || !IsAlive()) return "NO_SESSION";
            try
            {
                current.StandardInput.WriteLine(input);
                current.StandardInput.Flush();
                return "SENT";
            }
            catch (IOException) { return "NO_SESSION"; }
        }

        internal string Capture()
        {
            lock (gate)
            {
                if (!IsAlive()) return null;
                return string.Join("\n", lines.Skip(Math.Max(0, lines.Count - 500)));
            }
        }

        internal string ForceStop()
        {
            Process current;
            lock (gate) current = process;
            if (current == null || !IsAlive()) return "NO_SESSION";
            LocalServerFiles.KillProcessTree(current.Id);
            return "SENT";
        }

        private static string HashFile(string path)
        {
            using (var sha = SHA256.Create())
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", string.Empty).ToLowerInvariant();
        }

        private static void CheckHash(string remotePath, string expected, string message)
        {
            string path = HostMode.ToWindows(remotePath);
            if (!File.Exists(path) || !string.Equals(HashFile(path), expected, StringComparison.OrdinalIgnoreCase))
                throw new IOException(message);
        }

        internal void InstallUploadedMod(string temporaryPath, string destination, string launchPath, string launchHash, string logHash, string loaderSelectionPath, string loaderSelectionHash)
        {
            WithControlLock(() =>
            {
                if (IsServerProcessRunning()) throw new IOException("Stop this server before installing the mod.");
                CheckHash(launchPath, launchHash, "Launch script changed; try again.");
                string log = Path.Combine(directory, "logs", "latest.log");
                // logHash nul : le serveur n'a jamais démarré, aucun journal ne doit exister.
                bool logUnchanged = logHash == null ? !File.Exists(log) : File.Exists(log) && string.Equals(HashFile(log), logHash, StringComparison.OrdinalIgnoreCase);
                if (!logUnchanged) throw new IOException("Server log changed; try again.");
                if (loaderSelectionPath != null) CheckHash(loaderSelectionPath, loaderSelectionHash, "Loader selection changed; try again.");
                string target = HostMode.ToWindows(destination);
                if (File.Exists(target)) throw new IOException("Could not install mod; destination may already exist.");
                File.Copy(HostMode.ToWindows(temporaryPath), target, false);
            });
        }

        internal void InstallCollector(string temporaryPath, string destination, string startupLog)
        {
            string hash;
            using (var sha = SHA256.Create())
                hash = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(startupLog))).Replace("-", string.Empty).ToLowerInvariant();
            WithControlLock(() =>
            {
                if (IsServerProcessRunning()) throw new IOException("Stop the server before installing the collector.");
                string log = Path.Combine(directory, "logs", "latest.log");
                if (!File.Exists(log) || !string.Equals(HashFile(log), hash, StringComparison.OrdinalIgnoreCase)) throw new IOException("Startup log changed; retry detection.");
                string target = HostMode.ToWindows(destination);
                if (!Directory.Exists(Path.GetDirectoryName(target))) throw new IOException("Collector destination is not a regular directory.");
                foreach (string folder in new[] { "mods", "plugins" })
                {
                    string root = Path.Combine(directory, folder);
                    if (!Directory.Exists(root)) continue;
                    foreach (string old in Directory.GetFiles(root, "serverhome-anticheat*.jar")) File.Delete(old);
                }
                if (File.Exists(target)) throw new IOException("Collector destination already exists or cannot be written.");
                File.Copy(HostMode.ToWindows(temporaryPath), target, false);
            });
        }
    }
}
