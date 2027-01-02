using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Renci.SshNet;

namespace ProjetInfo
{
    // Ce que l'analyse du dossier serveur a trouvé : fichiers de démarrage manquants et loader à (ré)installer.
    internal sealed class ServerRepairPlan
    {
        internal string Launcher = "", Kind = "", LoaderVersion = "", Installer = "";
        internal bool HasLibraries, HasLauncherCandidate;
        internal readonly List<string> Missing = new List<string>();
        internal readonly List<string> Installers = new List<string>();

        internal string MinecraftVersion { get { return ServerRepair.MinecraftOf(Kind, LoaderVersion); } }
        internal int JavaMajor { get { return ServerRepair.JavaMajorForMinecraft(MinecraftVersion); } }
        internal bool HasProblem { get { return Missing.Count > 0 || (Launcher.Length == 0 && !HasLauncherCandidate && Installers.Count > 0 && !HasLibraries); } }
        // Réparable = on sait quel loader installer (fichier manquant, ou installateur déjà dans le dossier).
        internal bool CanRepair { get { return HasProblem && Kind.Length > 0 && LoaderVersion.Length > 0; } }

        internal string LoaderLabel
        {
            get
            {
                string name = Kind == "neoforge" ? "NeoForge" : "Forge";
                return name + " " + LoaderVersion;
            }
        }
    }

    // Réparation universelle d'un serveur Forge/NeoForge sous Ubuntu : installateur du pack exécuté, ou téléchargé depuis le Maven officiel.
    internal static class ServerRepair
    {
        private static readonly Regex SafeVersion = new Regex(@"^[0-9][0-9A-Za-z._+-]{0,40}$", RegexOptions.CultureInvariant);
        private static readonly Regex SafePath = new Regex(@"^[A-Za-z0-9._+/-]{1,200}$", RegexOptions.CultureInvariant);
        private static readonly Regex LibraryPath = new Regex(@"^libraries/net/(?<group>minecraftforge/forge|neoforged/neoforge|neoforged/forge)/(?<v>[^/]+)/", RegexOptions.CultureInvariant);
        private static readonly Regex ForgeJar = new Regex(@"^forge-(?<v>\d+\.\d+(?:\.\d+)?-\d[0-9A-Za-z._+-]*?)(?:-universal|-server)?\.jar$", RegexOptions.CultureInvariant);
        private static readonly Regex InstallerName = new Regex(@"^(?:.*/)?(?<n>neoforge|forge)-(?<v>[0-9][0-9A-Za-z._+-]*)-installer\.jar$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        private static string Quote(string value) { return "'" + (value ?? string.Empty).Replace("'", "'\\''") + "'"; }

        private static string Script()
        {
            using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("ServerHome.ServerRepair.sh"))
            {
                if (stream == null) throw new InvalidOperationException(AppLanguage.Text("The repair script is missing from the application.", "Le script de réparation est absent de l’application."));
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                    return reader.ReadToEnd().Replace("\r\n", "\n").Replace("@@PREPARE@@", Form_choix_versions.PrepareLauncherShell);
            }
        }

        private static string CommandFor(string arguments)
        {
            string encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(Script()));
            return "bash -c \"$(printf %s " + Quote(encoded) + " | base64 -d)\" serverhome " + arguments;
        }

        // Lecture seule : aucun fichier n'est modifié.
        internal static ServerRepairPlan Inspect(string directory)
        {
            if (HostMode.IsLocal) return Parse(LocalRepair.Inspect(HostMode.ToWindows(directory)));
            string output = SshHub.Command(ssh =>
            {
                using (var command = ssh.CreateCommand(CommandFor("inspect " + Quote(directory))))
                {
                    command.CommandTimeout = TimeSpan.FromSeconds(30);
                    return command.Execute();
                }
            }, true);
            return Parse(output);
        }

        internal static ServerRepairPlan Parse(string output)
        {
            var plan = new ServerRepairPlan();
            foreach (string raw in (output ?? string.Empty).Replace("\r", "").Split('\n'))
            {
                int space = raw.IndexOf(' ');
                string key = space < 0 ? raw : raw.Substring(0, space), value = space < 0 ? string.Empty : raw.Substring(space + 1).Trim();
                switch (key)
                {
                    case "LAUNCHER": if (SafePath.IsMatch(value)) plan.Launcher = value; break;
                    case "CANDIDATE": plan.HasLauncherCandidate = true; break;
                    case "LIBRARIES": plan.HasLibraries = value == "1"; break;
                    case "MISSING": if (SafePath.IsMatch(value) && !value.Contains("..") && plan.Missing.Count < 20) plan.Missing.Add(value); break;
                    case "INSTALLER": if (SafePath.IsMatch(value) && !value.Contains("..") && value.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) && plan.Installers.Count < 10) plan.Installers.Add(value); break;
                }
            }
            Resolve(plan);
            return plan;
        }

        // Déduit le loader : d'abord du chemin manquant (libraries/...), puis du nom du jar manquant, enfin de l'installateur présent.
        private static void Resolve(ServerRepairPlan plan)
        {
            foreach (string path in plan.Missing)
            {
                Match library = LibraryPath.Match(path);
                if (!library.Success || !SafeVersion.IsMatch(library.Groups["v"].Value)) continue;
                string group = library.Groups["group"].Value;
                plan.Kind = group == "neoforged/neoforge" ? "neoforge" : group == "neoforged/forge" ? "neoforgelegacy" : "forge";
                plan.LoaderVersion = library.Groups["v"].Value;
                break;
            }
            if (plan.Kind.Length == 0)
                foreach (string path in plan.Missing)
                {
                    Match jar = ForgeJar.Match(path);
                    if (!jar.Success || path.Contains("/") || !SafeVersion.IsMatch(jar.Groups["v"].Value)) continue;
                    plan.Kind = "forge";
                    plan.LoaderVersion = jar.Groups["v"].Value;
                    break;
                }

            foreach (string installer in plan.Installers)
            {
                Match match = InstallerName.Match(installer);
                if (!match.Success || !SafeVersion.IsMatch(match.Groups["v"].Value)) continue;
                if (plan.Kind.Length == 0)
                {
                    plan.Kind = string.Equals(match.Groups["n"].Value, "neoforge", StringComparison.OrdinalIgnoreCase) ? "neoforge" : "forge";
                    plan.LoaderVersion = match.Groups["v"].Value;
                    plan.Installer = installer;
                    break;
                }
                if (match.Groups["v"].Value == plan.LoaderVersion)
                {
                    plan.Installer = installer;
                    break;
                }
            }
        }

        // Version Minecraft visée par un loader : « 1.20.1-47.4.10 » → 1.20.1 ; NeoForge « 21.1.172 » → 1.21.1 ; « 26.1.0.5 » → 26.1.
        internal static string MinecraftOf(string kind, string loaderVersion)
        {
            if (string.IsNullOrEmpty(loaderVersion)) return null;
            if (kind == "neoforge")
            {
                Match neo = Regex.Match(loaderVersion, @"^(?<a>\d+)\.(?<b>\d+)");
                if (!neo.Success) return null;
                int major = int.Parse(neo.Groups["a"].Value, CultureInfo.InvariantCulture);
                string minor = neo.Groups["b"].Value;
                if (major >= 26) return major + "." + minor;
                return "1." + major + (minor == "0" ? string.Empty : "." + minor);
            }
            Match forge = Regex.Match(loaderVersion, @"^(?<v>\d+\.\d+(?:\.\d+)?)-");
            return forge.Success ? forge.Groups["v"].Value : null;
        }

        // Java exigé par Minecraft (0 = inconnu : on ne touche pas à Java).
        internal static int JavaMajorForMinecraft(string minecraft)
        {
            Match match = Regex.Match(minecraft ?? string.Empty, @"^(?<a>\d+)\.(?<b>\d+)(?:\.(?<c>\d+))?$");
            if (!match.Success) return 0;
            int a = int.Parse(match.Groups["a"].Value, CultureInfo.InvariantCulture), b = int.Parse(match.Groups["b"].Value, CultureInfo.InvariantCulture);
            int c = match.Groups["c"].Success ? int.Parse(match.Groups["c"].Value, CultureInfo.InvariantCulture) : 0;
            if (a >= 26) return 25;
            if (a != 1) return 0;
            if (b < 17) return 8;
            if (b >= 21 || (b == 20 && c >= 5)) return 21;
            return 17;
        }

        // Traduit les codes « @@... » du script ; les autres lignes (sortie de l'installateur) sont gardées telles quelles.
        internal static string Describe(string line)
        {
            if (line == null || !line.StartsWith("@@", StringComparison.Ordinal)) return line;
            string[] parts = line.Substring(2).Split(new[] { ' ' }, 3);
            string code = parts[0], first = parts.Length > 1 ? parts[1] : string.Empty, rest = parts.Length > 2 ? parts[2] : string.Empty;
            switch (code)
            {
                case "JAVA": return AppLanguage.Text("Installing / selecting Java " + first + "...", "Installation / sélection de Java " + first + "...");
                case "DOWNLOAD": return AppLanguage.Text("Downloading " + first + "...", "Téléchargement de " + first + "...");
                case "INSTALL": return AppLanguage.Text("Installing the server files (libraries download, this can take a few minutes)...", "Installation des fichiers du serveur (téléchargement des bibliothèques, cela peut prendre quelques minutes)...");
                case "DONE": return AppLanguage.Text("Repair completed.", "Réparation terminée.");
                case "ERR": return AppLanguage.Text("Error: ", "Erreur : ") + ErrorText(first, rest);
            }
            return line;
        }

        private static string ErrorText(string code, string detail)
        {
            switch (code)
            {
                case "NODIR": return AppLanguage.Text("the server folder was not found.", "le dossier du serveur est introuvable.");
                case "JAVA": return AppLanguage.Text("Java " + detail + " could not be installed (sudo access needed).", "Java " + detail + " n’a pas pu être installé (accès sudo nécessaire).");
                case "NOKIND": return AppLanguage.Text("the mod loader to install could not be identified.", "le chargeur de mods à installer n’a pas pu être identifié.");
                case "DOWNLOAD": return AppLanguage.Text("download failed: ", "téléchargement impossible : ") + detail;
                case "BADJAR": return AppLanguage.Text("the downloaded file is not a valid jar: ", "le fichier téléchargé n’est pas un jar valide : ") + detail;
                case "INSTALL": return AppLanguage.Text("the installer failed (code " + detail + ").", "l’installateur a échoué (code " + detail + ").");
                case "NOLAUNCHER": return AppLanguage.Text("no start script could be created.", "aucun script de démarrage n’a pu être créé.");
                case "MISSING": return AppLanguage.Text("files are still missing: ", "des fichiers manquent toujours : ") + detail;
            }
            return code + " " + detail;
        }

        // Exécute la réparation ; progress reçoit chaque ligne (thread d'arrière-plan). Lève une exception en cas d'échec.
        internal static void Repair(string directory, ServerRepairPlan plan, Action<string> progress)
        {
            if (!plan.CanRepair) throw new InvalidOperationException(AppLanguage.Text("This server cannot be repaired automatically.", "Ce serveur ne peut pas être réparé automatiquement."));
            if (HostMode.IsLocal)
            {
                LocalRepair.Repair(HostMode.ToWindows(directory), plan, progress);
                return;
            }
            string password = Form_connection.MotDePasseGlobal ?? string.Empty;
            if (password.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0) password = string.Empty;
            string arguments = "repair " + Quote(directory) + " " + Quote(plan.Kind) + " " + Quote(plan.LoaderVersion) + " " + plan.JavaMajor.ToString(CultureInfo.InvariantCulture) + " " + Quote(plan.Installer);

            using (var ssh = new SshClient(SshHub.CurrentInfo(10)))
            {
                ssh.Connect();
                using (var command = ssh.CreateCommand(CommandFor(arguments)))
                {
                    command.CommandTimeout = TimeSpan.FromMinutes(35);
                    Task execution = command.ExecuteAsync(CancellationToken.None);
                    byte[] bytes = Encoding.UTF8.GetBytes(password + "\n");
                    try
                    {
                        using (var input = command.CreateInputStream()) { input.Write(bytes, 0, bytes.Length); input.Flush(); }
                    }
                    finally { Array.Clear(bytes, 0, bytes.Length); }

                    string lastError = null;
                    using (var reader = new StreamReader(command.OutputStream))
                    {
                        string line;
                        while ((line = reader.ReadLine()) != null)
                        {
                            if (line.StartsWith("@@ERR", StringComparison.Ordinal)) lastError = Describe(line);
                            progress(Describe(line));
                        }
                    }
                    execution.GetAwaiter().GetResult();
                    if (command.ExitStatus != 0)
                        throw new IOException(lastError ?? (string.IsNullOrWhiteSpace(command.Error) ? AppLanguage.Text("Repair failed (code ", "Échec de la réparation (code ") + command.ExitStatus + ")." : command.Error.Trim()));
                }
            }
        }

        // Texte d'explication affiché avant de lancer la réparation (ce qui manque et ce qui sera fait).
        internal static string Explain(ServerRepairPlan plan)
        {
            var text = new StringBuilder();
            if (plan.Missing.Count > 0)
                text.AppendLine(AppLanguage.Text("Missing files: ", "Fichiers manquants : ") + string.Join(", ", plan.Missing.GetRange(0, Math.Min(3, plan.Missing.Count))));
            else
                text.AppendLine(AppLanguage.Text("The start script and the server libraries are missing.", "Le script de démarrage et les bibliothèques du serveur sont absents."));
            text.AppendLine();
            if (plan.CanRepair)
            {
                text.AppendLine(AppLanguage.Text("The server files of " + plan.LoaderLabel + " were never installed.", "Les fichiers serveur de " + plan.LoaderLabel + " n’ont jamais été installés."));
                text.AppendLine(plan.Installer.Length > 0
                    ? AppLanguage.Text("The installer found in the folder (" + plan.Installer + ") will be run.", "L’installateur présent dans le dossier (" + plan.Installer + ") sera exécuté.")
                    : AppLanguage.Text("The official installer will be downloaded from the " + (plan.Kind == "forge" ? "Forge" : "NeoForge") + " Maven repository and run.", "L’installateur officiel sera téléchargé depuis le dépôt Maven de " + (plan.Kind == "forge" ? "Forge" : "NeoForge") + " puis exécuté."));
                text.AppendLine(AppLanguage.Text("Your world, mods, configs and memory settings are kept.", "Le monde, les mods, les configurations et les réglages de mémoire sont conservés."));
            }
            return text.ToString().TrimEnd();
        }
    }

    // Fenêtre de progression : exécute la réparation et affiche la sortie en direct.
    internal sealed class ServerRepairDialog : Form
    {
        private readonly string directory;
        private readonly ServerRepairPlan plan;
        private readonly TextBox log = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, Font = new Font("Consolas", 9F), WordWrap = true };
        private readonly Label status = new Label { Dock = DockStyle.Top, Height = 44, Padding = new Padding(12, 12, 12, 0) };
        private readonly ProgressBar bar = new ProgressBar { Dock = DockStyle.Top, Height = 8, Style = ProgressBarStyle.Marquee, MarqueeAnimationSpeed = 30 };
        private readonly Button close = new Button { Text = AppLanguage.Text("Close", "Fermer"), Enabled = false, Size = new Size(110, 32) };
        private bool running = true;
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> pending = new System.Collections.Concurrent.ConcurrentQueue<string>();
        private readonly System.Windows.Forms.Timer flushTimer = new System.Windows.Forms.Timer { Interval = 250 };
        private const int MaxLogCharacters = 60000;

        internal bool Succeeded { get; private set; }

        internal ServerRepairDialog(string directory, ServerRepairPlan plan)
        {
            this.directory = directory;
            this.plan = plan;
            Text = AppLanguage.Text("Repair the server", "Réparer le serveur");
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(640, 420);
            MinimumSize = new Size(480, 300);
            ShowInTaskbar = false;
            status.Text = AppLanguage.Text("Repairing " + plan.LoaderLabel + "...", "Réparation de " + plan.LoaderLabel + "...");
            var bottom = new Panel { Dock = DockStyle.Bottom, Height = 48 };
            close.Location = new Point(bottom.Width - close.Width - 12, 8);
            close.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            close.Click += (sender, e) => Close();
            bottom.Controls.Add(close);
            Controls.Add(log);
            Controls.Add(bar);
            Controls.Add(status);
            Controls.Add(bottom);
            UiTheme.Apply(this);
            Shown += async (sender, e) => await RunAsync();
            FormClosing += (sender, e) => { if (running) e.Cancel = true; };
            flushTimer.Tick += (sender, e) => Flush();
            flushTimer.Start();
            Disposed += (sender, e) => flushTimer.Dispose();
        }

        // L'installateur écrit des milliers de lignes : elles sont mises en file (thread SSH) puis affichées par paquets.
        private void Append(string line)
        {
            if (line != null) pending.Enqueue(line);
        }

        private void Flush()
        {
            if (IsDisposed || pending.IsEmpty) return;
            var text = new StringBuilder();
            string line, lastStatus = null;
            while (pending.TryDequeue(out line))
            {
                text.AppendLine(line);
                if (line.Length > 0 && !line.StartsWith(" ", StringComparison.Ordinal) && line.Length < 140) lastStatus = line;
            }
            if (lastStatus != null) status.Text = lastStatus;
            log.AppendText(text.ToString());
            if (log.TextLength > MaxLogCharacters)
            {
                log.Select(0, log.TextLength - MaxLogCharacters / 2);
                log.SelectedText = string.Empty;
                log.SelectionStart = log.TextLength;
                log.ScrollToCaret();
            }
        }

        private async Task RunAsync()
        {
            try
            {
                await Task.Run(() => ServerRepair.Repair(directory, plan, Append));
                Succeeded = true;
            }
            catch (Exception ex)
            {
                Append(ex.Message);
            }
            finally
            {
                running = false;
                Flush();
                status.Text = Succeeded
                    ? AppLanguage.Text("Repair completed. You can start the server.", "Réparation terminée. Vous pouvez démarrer le serveur.")
                    : AppLanguage.Text("The repair failed.", "La réparation a échoué.");
                bar.Style = ProgressBarStyle.Continuous;
                bar.Value = Succeeded ? 100 : 0;
                close.Enabled = true;
                close.Text = Succeeded ? AppLanguage.Text("Continue", "Continuer") : AppLanguage.Text("Close", "Fermer");
            }
        }
    }
}
