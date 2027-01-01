using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace ProjetInfo
{
    internal sealed class LocalShellResult
    {
        internal string Output = string.Empty;
        internal string Error = string.Empty;
        internal int ExitCode;
        internal static LocalShellResult Ok(string output) { return new LocalShellResult { Output = output ?? string.Empty }; }
        internal static LocalShellResult Fail(int code, string error) { return new LocalShellResult { ExitCode = code, Error = error ?? string.Empty }; }
    }

    // Émule, pour le mode local, le petit nombre de commandes shell que les écrans envoient au serveur Ubuntu.
    // Tout ce qui n'est pas reconnu échoue explicitement au lieu d'être exécuté.
    internal static class LocalShell
    {
        // Arguments entre apostrophes façon POSIX : 'a b' et la séquence '\'' pour une apostrophe littérale.
        internal static List<string> Arguments(string text)
        {
            var result = new List<string>();
            var current = new StringBuilder();
            bool inQuote = false, has = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (inQuote) { if (c == '\'') inQuote = false; else current.Append(c); continue; }
                if (c == '\'') { inQuote = true; has = true; continue; }
                if (c == '"')
                {
                    int end = text.IndexOf('"', i + 1);
                    if (end < 0) end = text.Length;
                    current.Append(text, i + 1, end - i - 1);
                    has = true; i = end; continue;
                }
                if (c == '\\' && i + 1 < text.Length) { current.Append(text[++i]); has = true; continue; }
                if (char.IsWhiteSpace(c)) { if (has || current.Length > 0) { result.Add(current.ToString()); current.Clear(); has = false; } continue; }
                current.Append(c);
            }
            if (has || current.Length > 0) result.Add(current.ToString());
            return result;
        }

        private static readonly Regex QuotedPattern = new Regex(@"'(?:[^']|'\\'')*'");

        internal static List<string> QuotedArguments(string text)
        {
            return QuotedPattern.Matches(text).Cast<Match>().Select(m => Arguments(m.Value)[0]).ToList();
        }

        private static bool IsLink(string path)
        {
            try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
            catch (IOException) { return false; }
        }

        private static string HashHex(string path, System.Security.Cryptography.HashAlgorithm algorithm)
        {
            using (algorithm)
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                return BitConverter.ToString(algorithm.ComputeHash(stream)).Replace("-", string.Empty).ToLowerInvariant();
        }

        internal static LocalShellResult Run(string command, TimeSpan timeout)
        {
            string text = (command ?? string.Empty).Trim();
            try
            {
                LocalShellResult script = LocalScripts.TryRun(text);
                if (script != null) return script;

                // Historique des joueurs : « ce serveur précis tourne-t-il ? »
                if (text.StartsWith("dir=$(readlink -f -- ", StringComparison.Ordinal) && text.Contains("echo RUNNING") && text.Contains("echo STOPPED"))
                {
                    List<string> paths = QuotedArguments(text);
                    bool running = paths.Count > 0 && LocalServerSession.For(paths[0]).IsServerProcessRunning();
                    return LocalShellResult.Ok(running ? "RUNNING\n" : "STOPPED\n");
                }

                if (text.Contains("pgrep") && (text.Contains("java") || text.Contains("[j]ava")))
                    return LocalProcesses.AnyServerJavaRunning() ? LocalShellResult.Ok(string.Empty) : LocalShellResult.Fail(1, string.Empty);

                Match du = Regex.Match(text, @"^du -sk --apparent-size -- (?<p>'(?:[^']|'\\'')*')$");
                if (du.Success)
                {
                    string remote = Arguments(du.Groups["p"].Value)[0];
                    return LocalShellResult.Ok((LocalProcesses.DirectorySizeBytes(HostMode.ToWindows(remote)) / 1024L) + "\t" + remote + "\n");
                }

                if (text.Contains("/proc/meminfo") && text.Contains("MemTotal") && !text.Contains("/proc/stat"))
                    return LocalShellResult.Ok(LocalServerFiles.TotalPhysicalKb() + "\n");

                Match rm = Regex.Match(text, @"rm -rf -- (?<p>'(?:[^']|'\\'')*')");
                if (rm.Success)
                {
                    DeletePath(HostMode.ToWindows(Arguments(rm.Groups["p"].Value)[0]));
                    return LocalShellResult.Ok(string.Empty);
                }

                Match mkdir = Regex.Match(text, @"^mkdir -p -- (?<p>'(?:[^']|'\\'')*')$");
                if (mkdir.Success)
                {
                    Directory.CreateDirectory(HostMode.ToWindows(Arguments(mkdir.Groups["p"].Value)[0]));
                    return LocalShellResult.Ok(string.Empty);
                }

                Match hashCheck = Regex.Match(text, @"^test ""\$\(sha256sum -- (?<p>'(?:[^']|'\\'')*') \| cut -d ' ' -f1\)"" = (?<h>'(?:[^']|'\\'')*')$");
                if (hashCheck.Success)
                {
                    string checkedPath = HostMode.ToWindows(Arguments(hashCheck.Groups["p"].Value)[0]);
                    bool same = File.Exists(checkedPath) && !IsLink(checkedPath)
                        && string.Equals(HashHex(checkedPath, System.Security.Cryptography.SHA256.Create()), Arguments(hashCheck.Groups["h"].Value)[0], StringComparison.OrdinalIgnoreCase);
                    return same ? LocalShellResult.Ok(string.Empty) : LocalShellResult.Fail(1, string.Empty);
                }

                List<string> quoted = QuotedArguments(text);

                if (text.StartsWith("mv -f -- ", StringComparison.Ordinal) && quoted.Count == 2)
                {
                    string from = HostMode.ToWindows(quoted[0]), to = HostMode.ToWindows(quoted[1]);
                    if (File.Exists(to)) File.Delete(to);
                    File.Move(from, to);
                    return LocalShellResult.Ok(string.Empty);
                }

                // « ln » sert à installer un fichier sans jamais écraser : une copie refusée si la destination existe.
                if (text.StartsWith("ln -- ", StringComparison.Ordinal) && quoted.Count == 2)
                {
                    string to = HostMode.ToWindows(quoted[1]);
                    if (File.Exists(to) || Directory.Exists(to)) return LocalShellResult.Fail(1, "ln: failed to create link: File exists");
                    File.Copy(HostMode.ToWindows(quoted[0]), to, false);
                    return LocalShellResult.Ok(string.Empty);
                }

                if (text.StartsWith("if [ -L ", StringComparison.Ordinal) && text.Contains("sha1sum") && quoted.Count > 0)
                {
                    string path = HostMode.ToWindows(quoted[0]);
                    if (IsLink(path)) return LocalShellResult.Fail(2, string.Empty);
                    if (!File.Exists(path)) return LocalShellResult.Fail(3, string.Empty);
                    return LocalShellResult.Ok(HashHex(path, System.Security.Cryptography.SHA1.Create()) + "  " + quoted[0] + "\n");
                }

                if (text.StartsWith("test -f ", StringComparison.Ordinal) && text.Contains("sha256sum") && quoted.Count > 0)
                {
                    string path = HostMode.ToWindows(quoted[0]);
                    if (!File.Exists(path) || IsLink(path)) return LocalShellResult.Fail(1, string.Empty);
                    return LocalShellResult.Ok(HashHex(path, System.Security.Cryptography.SHA256.Create()) + "  " + quoted[0] + "\n");
                }

                if (text.Contains("unzip -p") && text.Contains("version.json") && quoted.Count > 0)
                {
                    string path = HostMode.ToWindows(quoted[0]);
                    if (!File.Exists(path)) return LocalShellResult.Ok(string.Empty);
                    try
                    {
                        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                        using (var archive = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Read))
                        {
                            var entry = archive.GetEntry("version.json");
                            if (entry == null) return LocalShellResult.Ok(string.Empty);
                            using (var reader = new StreamReader(entry.Open(), Encoding.UTF8))
                            {
                                var buffer = new char[16385];
                                int count = reader.ReadBlock(buffer, 0, buffer.Length);
                                return LocalShellResult.Ok(new string(buffer, 0, count));
                            }
                        }
                    }
                    catch (InvalidDataException) { return LocalShellResult.Ok(string.Empty); }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return LocalShellResult.Fail(1, ex.Message);
            }
            return LocalShellResult.Fail(127, "This command is not available in local Windows mode: " + (text.Length > 80 ? text.Substring(0, 80) + "..." : text));
        }

        internal static void DeletePath(string windowsPath)
        {
            if (Directory.Exists(windowsPath)) LocalProcesses.DeleteDirectoryRobust(windowsPath);
            else if (File.Exists(windowsPath)) { File.SetAttributes(windowsPath, FileAttributes.Normal); File.Delete(windowsPath); }
        }

        // ---- Shell interactif : le script « cd / ls / mkdir / rm / echo » que les écrans envoient un à un ----
        private static string cwd;

        internal static void ResetCwd() { cwd = null; }

        private static string Cwd
        {
            get { return cwd ?? (cwd = HostMode.Home + "/VosServeurs"); }
        }

        private static void Emit(string line) { Form_connection.RaiseLocalOutput(line); }

        internal static bool Interactive(string command, RichTextBox feedback, bool showCommandInOutput)
        {
            string text = (command ?? string.Empty).Replace("\r", string.Empty).Trim();
            if (showCommandInOutput) Form_connection.PostOutput(feedback, "$ " + text + Environment.NewLine);
            System.Threading.ThreadPool.QueueUserWorkItem(_ =>
            {
                try { RunInteractive(text, feedback); }
                catch (Exception ex) { Form_connection.PostOutput(feedback, "[Error] " + ex.Message + Environment.NewLine); }
            });
            return true;
        }

        private static void RunInteractive(string text, RichTextBox feedback)
        {
            if (text.StartsWith("ls -1 -d */", StringComparison.Ordinal))
            {
                string dir = HostMode.ToWindows(Cwd);
                if (Directory.Exists(dir))
                    foreach (string name in Directory.GetDirectories(dir).Select(Path.GetFileName).OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
                        Emit(name);
                Emit("fin");
                return;
            }

            Match check = Regex.Match(text, @"^cd -- (?<p>'(?:[^']|'""'""')*') && if \[ -z ""\$\(ls -A\)"" \]; then echo (?<a>\S+); else echo (?<b>\S+); fi$");
            if (check.Success)
            {
                string name = Arguments(check.Groups["p"].Value.Replace("'\"'\"'", "'\\''"))[0];
                cwd = Cwd.TrimEnd('/') + "/" + name;
                string win = HostMode.ToWindows(cwd);
                if (!Directory.Exists(win)) { Form_connection.PostOutput(feedback, "cd: no such directory" + Environment.NewLine); return; }
                Emit(Directory.EnumerateFileSystemEntries(win).Any() ? check.Groups["b"].Value : check.Groups["a"].Value);
                return;
            }

            Match cd = Regex.Match(text, @"^cd(?: --)? (?<p>.+)$");
            if (cd.Success)
            {
                string target = cd.Groups["p"].Value.Trim();
                if (target.StartsWith("'", StringComparison.Ordinal)) target = Arguments(target.Replace("'\"'\"'", "'\\''"))[0];
                cwd = target.StartsWith("/", StringComparison.Ordinal) ? target : Cwd.TrimEnd('/') + "/" + target;
                return;
            }

            Match rm = Regex.Match(text, @"^rm -rf -- (?<p>'(?:[^']|'""'""')*')");
            if (rm.Success)
            {
                string name = Arguments(rm.Groups["p"].Value.Replace("'\"'\"'", "'\\''"))[0];
                if (name.Length > 0 && name != "." && name != ".." && name.IndexOfAny(new[] { '/', '\\' }) < 0)
                    DeletePath(HostMode.ToWindows(Cwd.TrimEnd('/') + "/" + name));
                return;
            }

            Match mkdir = Regex.Match(text, @"^mkdir -p(?: --)? (?<p>.+)$");
            if (mkdir.Success)
            {
                string target = mkdir.Groups["p"].Value.Trim();
                if (target.StartsWith("'", StringComparison.Ordinal)) target = Arguments(target.Replace("'\"'\"'", "'\\''"))[0];
                Directory.CreateDirectory(HostMode.ToWindows(target.StartsWith("/", StringComparison.Ordinal) ? target : Cwd.TrimEnd('/') + "/" + target));
                return;
            }

            Match echo = Regex.Match(text, @"^echo (?<t>.*)$");
            if (echo.Success) { Emit(echo.Groups["t"].Value.Trim('\'', '"')); return; }
            if (text == "exit") return;
            Form_connection.PostOutput(feedback, "[Local Windows mode] Command not available: " + text + Environment.NewLine);
        }
    }

    internal static class LocalProcesses
    {
        // « Un serveur tourne » : un serveur lancé par ServerHome, ou un java.exe issu du Java téléchargé par ServerHome.
        internal static bool AnyServerJavaRunning()
        {
            if (LocalServerSession.AnyManagedAlive()) return true;
            try
            {
                string javaRoot = Path.GetFullPath(LocalPaths.JavaRoot);
                foreach (Process p in Process.GetProcessesByName("java"))
                {
                    using (p)
                    {
                        try
                        {
                            string exe = p.MainModule.FileName;
                            if (exe.StartsWith(javaRoot, StringComparison.OrdinalIgnoreCase)) return true;
                        }
                        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException) { }
                    }
                }
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException) { }
            return false;
        }

        internal static long DirectorySizeBytes(string directory)
        {
            if (!Directory.Exists(directory)) return 0;
            long total = 0;
            foreach (string file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
            {
                try { total += new FileInfo(file).Length; }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return total;
        }

        // Windows refuse de supprimer les fichiers en lecture seule (ex. dossiers .git, jars Forge).
        internal static void DeleteDirectoryRobust(string directory)
        {
            foreach (string file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
            {
                try { File.SetAttributes(file, FileAttributes.Normal); } catch (IOException) { }
            }
            Directory.Delete(directory, true);
        }
    }
}
