using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace ProjetInfo
{
    // Équivalent Windows de Scripts\ServerRepair.sh : même sortie texte pour l'analyse (lue par ServerRepair.Parse), même déroulement pour la réparation.
    internal static class LocalRepair
    {
        private static readonly Regex ArgumentsFile = new Regex(@"(?<![\w@])@(?<a>[^\s""]+\.(?:txt|args))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex JarReference = new Regex(@"(?:^|[\s""=])(?<j>[A-Za-z0-9_./\\-]+\.jar)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex CandidateName = new Regex(@"^(startserver|start[-_]server|serverstart|server[-_]start|launchserver|launch[-_]server|launch|startup)\.bat$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static string FindLauncher(string directory)
        {
            foreach (string name in new[] { "start.bat", "run.bat" })
                if (File.Exists(Path.Combine(directory, name))) return name;
            return string.Empty;
        }

        private static string FindCandidate(string directory)
        {
            try
            {
                return Directory.EnumerateFiles(directory, "*.bat").Select(Path.GetFileName).FirstOrDefault(n => CandidateName.IsMatch(n));
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        private static string Reference(string value)
        {
            string path = value.Replace("%~dp0", string.Empty).Replace('\\', '/');
            while (path.StartsWith("./", StringComparison.Ordinal)) path = path.Substring(2);
            if (path.Length == 0 || path.Contains("%") || path.Contains(":") || path.Contains("..") || path.StartsWith("/", StringComparison.Ordinal)) return null;
            return path;
        }

        // Fichiers référencés par le lanceur (@arguments.txt, *.jar) qui n'existent pas.
        internal static List<string> FindMissing(string directory)
        {
            var missing = new List<string>();
            string launcher = FindLauncher(directory);
            if (launcher.Length == 0) return missing;
            string body;
            try
            {
                body = string.Join("\n", File.ReadAllLines(Path.Combine(directory, launcher))
                    .Where(l => { string t = l.TrimStart(); return !t.StartsWith("rem ", StringComparison.OrdinalIgnoreCase) && !t.StartsWith("::", StringComparison.Ordinal); }));
            }
            catch (IOException) { return missing; }
            catch (UnauthorizedAccessException) { return missing; }

            foreach (Match match in ArgumentsFile.Matches(body))
            {
                string path = Reference(match.Groups["a"].Value);
                if (path == null || path.Equals("user_jvm_args.txt", StringComparison.OrdinalIgnoreCase)) continue;
                if (!File.Exists(Path.Combine(directory, path.Replace('/', '\\'))) && !missing.Contains(path)) missing.Add(path);
            }
            foreach (Match match in JarReference.Matches(body.Replace("%~dp0", string.Empty)))
            {
                string path = Reference(match.Groups["j"].Value);
                if (path == null) continue;
                if (!File.Exists(Path.Combine(directory, path.Replace('/', '\\'))) && !missing.Contains(path)) missing.Add(path);
            }
            return missing;
        }

        // Lecture seule : aucun fichier n'est modifié. Même format que « ServerRepair.sh inspect ».
        internal static string Inspect(string directory)
        {
            var output = new StringBuilder();
            if (!Directory.Exists(directory)) return "@@ERR NODIR\n";
            output.Append("LAUNCHER ").Append(FindLauncher(directory)).Append('\n');
            foreach (string path in FindMissing(directory)) output.Append("MISSING ").Append(path).Append('\n');
            output.Append(Directory.Exists(Path.Combine(directory, "libraries", "net")) ? "LIBRARIES 1\n" : "LIBRARIES 0\n");
            if (FindCandidate(directory) != null) output.Append("CANDIDATE 1\n");
            foreach (string installer in FindInstallers(directory).Take(10)) output.Append("INSTALLER ").Append(installer).Append('\n');
            return output.ToString();
        }

        private static IEnumerable<string> FindInstallers(string directory)
        {
            var found = new List<string>();
            try
            {
                found.AddRange(Directory.EnumerateFiles(directory, "*installer*.jar").Select(f => Path.GetFileName(f)));
                foreach (string folder in Directory.EnumerateDirectories(directory))
                    found.AddRange(Directory.EnumerateFiles(folder, "*installer*.jar").Select(f => Path.GetFileName(folder) + "/" + Path.GetFileName(f)));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return found;
        }

        // Après un démarrage raté : ce qui manque au lanceur (null si rien de visible).
        internal static string Diagnose(string directory)
        {
            try
            {
                if (!Directory.Exists(directory)) return null;
                if (FindLauncher(directory).Length == 0) return AppLanguage.Text("Neither start.bat nor run.bat was found", "Ni start.bat ni run.bat n’a été trouvé");
                List<string> missing = FindMissing(directory);
                return missing.Count == 0 ? null : string.Join("\n", missing.Select(m => AppLanguage.Text("Missing file: ", "Fichier manquant : ") + m));
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        private static void Say(Action<string> progress, string code)
        {
            progress(ServerRepair.Describe(code));
        }

        internal static void Repair(string directory, ServerRepairPlan plan, Action<string> progress)
        {
            Task.Run(() => RepairAsync(directory, plan, progress)).GetAwaiter().GetResult();
        }

        private static async Task RepairAsync(string directory, ServerRepairPlan plan, Action<string> progress)
        {
            if (!Directory.Exists(directory)) throw new IOException(ServerRepair.Describe("@@ERR NODIR"));
            int java = plan.JavaMajor > 0 ? plan.JavaMajor : 21;
            Say(progress, "@@JAVA " + java.ToString(CultureInfo.InvariantCulture));
            string javaExe = await LocalJava.EnsureAsync(java, text => progress(text));

            string installer;
            bool downloaded = false;
            string root = Path.GetFullPath(directory).TrimEnd('\\') + "\\";
            if (plan.Installer.Length > 0)
            {
                installer = Path.GetFullPath(Path.Combine(directory, plan.Installer.Replace('/', '\\')));
                if (!installer.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !File.Exists(installer))
                    throw new IOException(ServerRepair.Describe("@@ERR DOWNLOAD " + plan.Installer));
            }
            else
            {
                string name, url;
                switch (plan.Kind)
                {
                    case "forge": name = "forge-" + plan.LoaderVersion + "-installer.jar"; url = "https://maven.minecraftforge.net/net/minecraftforge/forge/" + plan.LoaderVersion + "/" + name; break;
                    case "neoforge": name = "neoforge-" + plan.LoaderVersion + "-installer.jar"; url = "https://maven.neoforged.net/releases/net/neoforged/neoforge/" + plan.LoaderVersion + "/" + name; break;
                    case "neoforgelegacy": name = "forge-" + plan.LoaderVersion + "-installer.jar"; url = "https://maven.neoforged.net/releases/net/neoforged/forge/" + plan.LoaderVersion + "/" + name; break;
                    default: throw new IOException(ServerRepair.Describe("@@ERR NOKIND"));
                }
                Say(progress, "@@DOWNLOAD " + name);
                installer = Path.Combine(directory, name);
                DateTime last = DateTime.MinValue;
                try
                {
                    await LocalDownloads.DownloadAsync(url, installer, (done, total) =>
                    {
                        if (DateTime.UtcNow - last < TimeSpan.FromMilliseconds(500)) return;
                        last = DateTime.UtcNow;
                        progress(AppLanguage.Text("Downloading ", "Téléchargement de ") + name + " : " + LocalDownloads.Percent(done, total));
                    });
                }
                catch (Exception ex) when (ex is System.Net.Http.HttpRequestException || ex is IOException || ex is TaskCanceledException)
                {
                    throw new IOException(ServerRepair.Describe("@@ERR DOWNLOAD " + url), ex);
                }
                downloaded = true;
                if (!HasZipSignature(installer))
                {
                    TryDelete(installer);
                    throw new IOException(ServerRepair.Describe("@@ERR BADJAR " + url));
                }
            }

            // L'installateur réécrit user_jvm_args.txt (mémoire du serveur) : on le remet tel qu'il était.
            string jvmFile = Path.Combine(directory, "user_jvm_args.txt");
            byte[] jvmBackup = File.Exists(jvmFile) ? File.ReadAllBytes(jvmFile) : null;
            Say(progress, "@@INSTALL");
            var recent = new Queue<string>();
            try
            {
                await LocalServerSoftware.RunJavaAsync(javaExe, "-jar \"" + installer + "\" --installServer", directory, line =>
                {
                    if (string.IsNullOrWhiteSpace(line)) return;
                    lock (recent) { recent.Enqueue(line); while (recent.Count > 12) recent.Dequeue(); }
                    progress(line);
                }, TimeSpan.FromMinutes(25), recent);
            }
            finally
            {
                if (jvmBackup != null) File.WriteAllBytes(jvmFile, jvmBackup);
                if (downloaded) TryDelete(installer);
                TryDelete(installer + ".log");
            }

            PrepareLauncher(directory, java);
            if (!File.Exists(jvmFile)) File.WriteAllText(jvmFile, string.Empty);
            string eula = Path.Combine(directory, "eula.txt");
            if (!File.Exists(eula)) File.WriteAllText(eula, "eula=true\r\n");
            string metaFile = Path.Combine(directory, "serverhome-local.txt");
            if (!File.Exists(metaFile))
                new LocalServerMeta { Software = plan.Kind == "forge" ? "forge" : "neoforge", Minecraft = plan.MinecraftVersion ?? string.Empty, Java = java }.Write(directory);

            List<string> left = FindMissing(directory);
            if (left.Count > 0) throw new IOException(ServerRepair.Describe("@@ERR MISSING " + string.Join(" ", left.Take(3))));
            Say(progress, "@@DONE");
        }

        // Comme PrepareLauncherShell sous Ubuntu : le lanceur généré par l'installateur (run.bat) ou un script de démarrage reconnu devient start.bat.
        private static void PrepareLauncher(string directory, int java)
        {
            string start = Path.Combine(directory, "start.bat");
            if (File.Exists(start)) return;
            string run = Path.Combine(directory, "run.bat");
            if (File.Exists(run))
            {
                // run.bat se termine par « pause » : sans console, il bloquerait indéfiniment après l'arrêt du serveur.
                string content = string.Join("\r\n", File.ReadAllLines(run).Where(l => l.Trim().ToLowerInvariant() != "pause").Select(l => l.Replace("%*", "nogui %*")));
                LocalServerSoftware.WriteLauncher(directory, content, java);
                return;
            }
            string candidate = FindCandidate(directory);
            if (candidate != null)
            {
                File.WriteAllText(start, "@echo off\r\ncd /d \"%~dp0\"\r\ncall \"" + candidate + "\" %*\r\n");
                return;
            }
            throw new IOException(ServerRepair.Describe("@@ERR NOLAUNCHER"));
        }

        private static bool HasZipSignature(string file)
        {
            try
            {
                using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
                    return stream.ReadByte() == 'P' && stream.ReadByte() == 'K';
            }
            catch (IOException) { return false; }
        }

        private static void TryDelete(string file)
        {
            try { if (File.Exists(file)) File.Delete(file); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
