using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using Renci.SshNet;

namespace ProjetInfo
{
    // Folia : un seul serveur dont les régions (dimensions et zones d'une dimension) sont calculées en parallèle sur plusieurs cœurs.
    // Ne fonctionne qu'avec des serveurs à plugins (Vanilla/Paper/Spigot/Purpur) : pas avec Forge, NeoForge ni Fabric.
    internal sealed class FoliaInfo
    {
        internal int Cores = 1, MemoryMb;
        internal string Java = "", Version = "", Software = "", Launcher = "";
        internal bool Running, HasJar, Modded, ConfigExists;
        internal int Tick = -1, Io = -1, Workers = -1, Previous;
        internal readonly List<KeyValuePair<int, string>> Plugins = new List<KeyValuePair<int, string>>();
        internal bool IsFolia { get { return string.Equals(Software, "Folia", StringComparison.OrdinalIgnoreCase); } }
    }

    internal static class FoliaSetup
    {
        private const long MaximumDownload = 200L * 1024 * 1024;
        private static string Quote(string value) { return "'" + value.Replace("'", "'\\''") + "'"; }

        [DataContract] private sealed class FoliaBuild { [DataMember(Name = "id")] public int Id { get; set; } [DataMember(Name = "channel")] public string Channel { get; set; } [DataMember(Name = "downloads")] public Dictionary<string, FoliaDownload> Downloads { get; set; } }
        [DataContract] private sealed class FoliaDownload { [DataMember(Name = "url")] public string Url { get; set; } [DataMember(Name = "size")] public long Size { get; set; } [DataMember(Name = "checksums")] public FoliaChecksums Checksums { get; set; } }
        [DataContract] private sealed class FoliaChecksums { [DataMember(Name = "sha256")] public string Sha256 { get; set; } }

        private static ConnectionInfo Connection()
        {
            return new ConnectionInfo(Form_connection.IP, Form_connection.Nom_serveur,
                new PasswordAuthenticationMethod(Form_connection.Nom_serveur, Form_connection.MotDePasseGlobal)) { Timeout = TimeSpan.FromSeconds(10) };
        }

        private static string Script()
        {
            using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("ServerHome.FoliaSetup.sh"))
            {
                if (stream == null) throw new InvalidOperationException(AppLanguage.Text("The Folia script is missing from the application.", "Le script Folia est absent de l’application."));
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                    return reader.ReadToEnd().Replace("\r\n", "\n");
            }
        }

        private static string Remote(SshClient ssh, string arguments, TimeSpan timeout)
        {
            string encoded = System.Convert.ToBase64String(Encoding.UTF8.GetBytes(Script()));
            using (var command = ssh.CreateCommand("printf %s " + Quote(encoded) + " | base64 -d | /bin/bash -s -- " + arguments))
            {
                command.CommandTimeout = timeout;
                string result = command.Execute();
                if (command.ExitStatus != 0)
                    throw new IOException(string.IsNullOrWhiteSpace(command.Error) ? AppLanguage.Text("Remote command failed (exit ", "Échec de la commande distante (code ") + command.ExitStatus + ")." : command.Error.Trim());
                return result;
            }
        }

        internal static FoliaInfo Inspect(string directory)
        {
            using (var ssh = new SshClient(Connection()))
            {
                ssh.Connect();
                return Parse(Remote(ssh, "inspect " + Quote(directory), TimeSpan.FromSeconds(60)));
            }
        }

        internal static FoliaInfo Parse(string output)
        {
            var info = new FoliaInfo();
            string logVersion = "";
            int mods = 0, loaders = 0;
            foreach (string raw in output.Replace("\r", "").Split('\n'))
            {
                int space = raw.IndexOf(' ');
                string key = space < 0 ? raw : raw.Substring(0, space), value = space < 0 ? "" : raw.Substring(space + 1).Trim();
                int number;
                switch (key)
                {
                    case "CORES": if (int.TryParse(value, out number) && number > 0) info.Cores = number; break;
                    case "MEM": if (int.TryParse(value, out number)) info.MemoryMb = number; break;
                    case "JAVA": info.Java = value; break;
                    case "RUNNING": info.Running = value == "1"; break;
                    case "JAR": info.HasJar = value == "1"; break;
                    case "VERSION": info.Version = Regex.IsMatch(value, @"\A\d+\.\d+(?:\.\d+)?\z") ? value : ""; break;
                    case "LOGVERSION": logVersion = Regex.IsMatch(value, @"\A\d+\.\d+(?:\.\d+)?\z") ? value : ""; break;
                    case "SOFTWARE": info.Software = value; break;
                    case "MODS": int.TryParse(value, out mods); break;
                    case "LOADERS": int.TryParse(value, out loaders); break;
                    case "LAUNCHER": info.Launcher = value; break;
                    case "CONFIG": info.ConfigExists = value == "1"; break;
                    case "TICK": if (int.TryParse(value, out number)) info.Tick = number; break;
                    case "IO": if (int.TryParse(value, out number)) info.Io = number; break;
                    case "WORKERS": if (int.TryParse(value, out number)) info.Workers = number; break;
                    case "PREVIOUS": int.TryParse(value, out info.Previous); break;
                    case "PLUGIN":
                        string[] parts = value.Split(new[] { ' ' }, 2);
                        if (parts.Length == 2 && int.TryParse(parts[0], out number)) info.Plugins.Add(new KeyValuePair<int, string>(number, parts[1]));
                        break;
                }
            }
            if (info.Version.Length == 0) info.Version = logVersion;
            info.Modded = mods > 0 || loaders > 0;
            return info;
        }

        // Un cœur par thread de chargement des chunks ; le reste calcule les régions (les threads réseau sont presque toujours au repos).
        internal static void Suggest(int cores, out int tick, out int io, out int workers)
        {
            cores = Math.Max(1, cores);
            workers = cores <= 4 ? 1 : cores <= 8 ? 2 : cores / 4;
            io = cores <= 8 ? 1 : 2;
            tick = Math.Max(cores >= 3 ? 2 : 1, cores - workers - io);
        }

        private static readonly object SupportLock = new object();
        private static HashSet<string> supportedVersions;
        private static DateTime supportedAt;

        // Liste officielle des versions publiées ; hors ligne, Folia n'existant qu'à partir de la 1.19.4, on se rabat sur cette règle.
        internal static bool IsSupported(string version)
        {
            Match match = Regex.Match(version ?? "", @"\A(?<a>\d+)\.(?<b>\d+)(?:\.(?<c>\d+))?\z");
            if (!match.Success) return false;
            HashSet<string> list = null;
            lock (SupportLock)
                if (supportedVersions != null && DateTime.UtcNow - supportedAt < TimeSpan.FromMinutes(30)) list = supportedVersions;
            if (list == null)
            {
                try
                {
                    using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) })
                    {
                        http.DefaultRequestHeaders.UserAgent.ParseAdd("ServerHomeMinecraft/1.0 (server manager)");
                        string project = Encoding.UTF8.GetString(Download(http, "https://fill.papermc.io/v3/projects/folia", "fill.papermc.io", 1024 * 1024));
                        list = new HashSet<string>(Regex.Matches(project.Substring(Math.Max(0, project.IndexOf("\"versions\"", StringComparison.Ordinal))), "\"(\\d+\\.\\d+(?:\\.\\d+)?)\"").Cast<Match>().Select(m => m.Groups[1].Value), StringComparer.Ordinal);
                    }
                    lock (SupportLock) { supportedVersions = list; supportedAt = DateTime.UtcNow; }
                }
                catch (Exception ex) when (ex is HttpRequestException || ex is IOException || ex is InvalidDataException || ex is TaskCanceledException)
                {
                    System.Diagnostics.Trace.TraceWarning("Could not list Folia versions: {0}", ex);
                    list = null;
                }
            }
            if (list != null && list.Count > 0) return list.Contains(version);
            int a = int.Parse(match.Groups["a"].Value, CultureInfo.InvariantCulture), b = int.Parse(match.Groups["b"].Value, CultureInfo.InvariantCulture);
            int c = match.Groups["c"].Success ? int.Parse(match.Groups["c"].Value, CultureInfo.InvariantCulture) : 0;
            return a > 1 || b > 19 || (b == 19 && c >= 4);
        }

        internal static int RequiredJava(string version)
        {
            Match match = Regex.Match(version ?? "", @"\A(?<a>\d+)\.(?<b>\d+)(?:\.(?<c>\d+))?\z");
            if (!match.Success) return 21;
            int a = int.Parse(match.Groups["a"].Value, CultureInfo.InvariantCulture), b = int.Parse(match.Groups["b"].Value, CultureInfo.InvariantCulture);
            int c = match.Groups["c"].Success ? int.Parse(match.Groups["c"].Value, CultureInfo.InvariantCulture) : 0;
            if (a >= 26) return 25;
            if (b >= 21 || (b == 20 && c >= 5)) return 21;
            return 17;
        }

        internal static int JavaMajor(string line)
        {
            Match match = Regex.Match(line ?? "", "\"(?<v>\\d+)(?:\\.(?<m>\\d+))?");
            if (!match.Success) return 0;
            int first = int.Parse(match.Groups["v"].Value, CultureInfo.InvariantCulture);
            return first == 1 && match.Groups["m"].Success ? int.Parse(match.Groups["m"].Value, CultureInfo.InvariantCulture) : first;
        }

        // Retourne le texte à afficher. progress est appelé depuis un thread d'arrière-plan.
        internal static string Convert(string directory, string serverName, string version, Action<string> progress)
        {
            if (!Regex.IsMatch(version ?? "", @"\A\d+\.\d+(?:\.\d+)?\z")) throw new InvalidOperationException(AppLanguage.Text("Enter the Minecraft version of this server.", "Saisissez la version Minecraft de ce serveur."));
            FoliaInfo info = Inspect(directory);
            if (info.Running) throw new InvalidOperationException(AppLanguage.Text("A Java process is running on the host. Stop the server first.", "Un processus Java fonctionne sur l’hôte. Arrêtez d’abord le serveur."));
            if (info.Modded) throw new InvalidOperationException(AppLanguage.Text("This server uses mods (Forge, NeoForge or Fabric). Folia only runs plugins, so it cannot replace it. Use Recommended extensions > DimThread for a modpack.", "Ce serveur utilise des mods (Forge, NeoForge ou Fabric). Folia ne gère que les plugins : il ne peut pas le remplacer. Pour un modpack, utilisez Extensions recommandées > DimThread."));
            if (!info.HasJar || info.Launcher.Length == 0) throw new InvalidOperationException(AppLanguage.Text("Only servers started with 'java -jar server.jar' (start.sh or run.sh) can be converted.", "Seuls les serveurs lancés avec « java -jar server.jar » (start.sh ou run.sh) peuvent être convertis."));
            if (info.IsFolia) throw new InvalidOperationException(AppLanguage.Text("This server already runs Folia.", "Ce serveur utilise déjà Folia."));

            progress(AppLanguage.Text("Looking for the Folia build...", "Recherche de la version Folia..."));
            FoliaDownload download;
            using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) })
            {
                http.DefaultRequestHeaders.UserAgent.ParseAdd("ServerHomeMinecraft/1.0 (server manager)");
                download = FindDownload(http, version);
                progress(AppLanguage.Text("Downloading Folia...", "Téléchargement de Folia..."));
                byte[] jar = Download(http, download.Url, "fill-data.papermc.io", MaximumDownload);
                string hash = Hex(SHA256.Create().ComputeHash(jar));
                if (jar.LongLength != download.Size || !string.Equals(hash, download.Checksums.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(AppLanguage.Text("Folia download size or SHA-256 checksum mismatch.", "La taille ou la somme SHA-256 du téléchargement Folia ne correspond pas."));

                progress(AppLanguage.Text("Backing up the server on Ubuntu...", "Sauvegarde du serveur sur Ubuntu..."));
                Tuple<string, long, string> backup = new ServerBackup(directory, serverName).BackupNow(0);

                string stage = ".serverhome-folia-" + Guid.NewGuid().ToString("N") + ".tmp";
                string remoteStage = directory.TrimEnd('/') + "/" + stage;
                using (var ssh = new SshClient(Connection()))
                using (var sftp = new SftpClient(Connection()))
                {
                    ssh.Connect();
                    sftp.Connect();
                    try
                    {
                        progress(AppLanguage.Text("Uploading Folia to the server...", "Envoi de Folia vers le serveur..."));
                        using (var source = new MemoryStream(jar, false)) sftp.UploadFile(source, remoteStage, false);
                        using (var check = ssh.CreateCommand("test \"$(sha256sum -- " + Quote(remoteStage) + " | cut -d ' ' -f1)\" = " + Quote(hash)))
                        {
                            check.Execute();
                            if (check.ExitStatus != 0) throw new IOException(AppLanguage.Text("The uploaded Folia file is corrupted.", "Le fichier Folia envoyé est corrompu."));
                        }
                        progress(AppLanguage.Text("Replacing server.jar...", "Remplacement de server.jar..."));
                        string result = Remote(ssh, "swap " + Quote(directory) + " " + Quote(stage), TimeSpan.FromMinutes(2)).Trim();
                        return AppLanguage.Text("Folia is installed. Your previous jar was kept as ", "Folia est installé. Votre ancien jar est conservé sous ") + result.Replace("OK ", "")
                            + AppLanguage.Text(". Backup: ", ". Sauvegarde : ") + backup.Item1 + ".";
                    }
                    finally
                    {
                        try { if (sftp.Exists(remoteStage)) sftp.DeleteFile(remoteStage); }
                        catch (Exception ex) { System.Diagnostics.Trace.TraceWarning("Could not remove Folia staging file {0}: {1}", remoteStage, ex); }
                    }
                }
            }
        }

        private static FoliaDownload FindDownload(HttpClient http, string version)
        {
            string url = "https://fill.papermc.io/v3/projects/folia/versions/" + Uri.EscapeDataString(version) + "/builds";
            byte[] data = Download(http, url, "fill.papermc.io", 16 * 1024 * 1024, true);
            if (data == null)
            {
                string supported = "";
                try
                {
                    string project = Encoding.UTF8.GetString(Download(http, "https://fill.papermc.io/v3/projects/folia", "fill.papermc.io", 1024 * 1024));
                    var versions = Regex.Matches(project.Substring(Math.Max(0, project.IndexOf("\"versions\"", StringComparison.Ordinal))), "\"(\\d+\\.\\d+(?:\\.\\d+)?)\"").Cast<Match>().Select(m => m.Groups[1].Value).Distinct().ToList();
                    if (versions.Count > 0) supported = " " + AppLanguage.Text("Supported versions: ", "Versions prises en charge : ") + string.Join(", ", versions) + ".";
                }
                catch (Exception ex) { System.Diagnostics.Trace.TraceWarning("Could not list Folia versions: {0}", ex); }
                throw new InvalidOperationException(AppLanguage.Text("Folia does not publish a build for Minecraft ", "Folia ne publie aucune version pour Minecraft ") + version + "." + supported);
            }
            List<FoliaBuild> builds;
            using (var stream = new MemoryStream(data, false))
                builds = (List<FoliaBuild>)new DataContractJsonSerializer(typeof(List<FoliaBuild>), new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true }).ReadObject(stream);
            FoliaBuild build = (builds ?? new List<FoliaBuild>()).Where(b => b != null && b.Downloads != null && b.Downloads.ContainsKey("server:default"))
                .OrderByDescending(b => b.Channel == "STABLE").ThenByDescending(b => b.Channel == "BETA").ThenByDescending(b => b.Id).FirstOrDefault();
            if (build == null || (build.Channel != "STABLE" && build.Channel != "BETA"))
                throw new InvalidOperationException(AppLanguage.Text("No stable or beta Folia build exists for Minecraft ", "Aucune version stable ou bêta de Folia n’existe pour Minecraft ") + version + ".");
            FoliaDownload download = build.Downloads["server:default"];
            if (download == null || download.Size <= 0 || download.Size > MaximumDownload || download.Checksums == null || !Regex.IsMatch(download.Checksums.Sha256 ?? "", "^[a-fA-F0-9]{64}$"))
                throw new InvalidDataException(AppLanguage.Text("Invalid Folia download metadata.", "Informations de téléchargement Folia invalides."));
            return download;
        }

        private static byte[] Download(HttpClient client, string url, string host, long limit, bool allowNotFound = false)
        {
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri) || uri.Scheme != Uri.UriSchemeHttps || !string.Equals(uri.Host, host, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(AppLanguage.Text("Unexpected download URL.", "Adresse de téléchargement inattendue."));
            using (var response = client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult())
            {
                Uri final = response.RequestMessage.RequestUri;
                if (final.Scheme != Uri.UriSchemeHttps || !string.Equals(final.Host, host, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(AppLanguage.Text("Unexpected download redirect.", "Redirection de téléchargement inattendue."));
                if (allowNotFound && response.StatusCode == HttpStatusCode.NotFound) return null;
                response.EnsureSuccessStatusCode();
                if (response.Content.Headers.ContentLength > limit) throw new InvalidDataException(AppLanguage.Text("Download exceeds the allowed size.", "Le téléchargement dépasse la taille autorisée."));
                using (var source = response.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
                using (var output = new MemoryStream())
                {
                    byte[] buffer = new byte[81920]; int count;
                    while ((count = source.Read(buffer, 0, buffer.Length)) != 0)
                    {
                        if (output.Length + count > limit) throw new InvalidDataException(AppLanguage.Text("Download exceeds the allowed size.", "Le téléchargement dépasse la taille autorisée."));
                        output.Write(buffer, 0, count);
                    }
                    return output.ToArray();
                }
            }
        }

        private static string Hex(byte[] value) { return BitConverter.ToString(value).Replace("-", "").ToLowerInvariant(); }

        // Retourne false si la configuration de Folia n'existe pas encore (elle est créée au premier démarrage).
        internal static bool Tune(string directory, int tick, int io, int workers)
        {
            using (var ssh = new SshClient(Connection()))
            {
                ssh.Connect();
                string result = Remote(ssh, "tune " + Quote(directory) + " " + tick.ToString(CultureInfo.InvariantCulture) + " " + io.ToString(CultureInfo.InvariantCulture) + " " + workers.ToString(CultureInfo.InvariantCulture), TimeSpan.FromSeconds(30));
                return result.TrimStart().StartsWith("OK", StringComparison.Ordinal);
            }
        }

        internal static string Revert(string directory)
        {
            using (var ssh = new SshClient(Connection()))
            {
                ssh.Connect();
                return Remote(ssh, "revert " + Quote(directory), TimeSpan.FromSeconds(60)).Trim().Replace("OK ", "");
            }
        }
    }

    internal sealed class FoliaDialog : Form
    {
        private readonly string directory, serverName;
        private readonly TextBox info = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Width = 600, Height = 230 };
        private readonly TextBox version = new TextBox { Width = 90 };
        private readonly Button analyse = new Button { Text = AppLanguage.Text("Analyse", "Analyser"), AutoSize = true };
        private readonly Button convert = new Button { Text = AppLanguage.Text("Convert to Folia", "Convertir en Folia"), AutoSize = true, Enabled = false };
        private readonly Button revert = new Button { Text = AppLanguage.Text("Go back to the previous jar", "Revenir au jar précédent"), AutoSize = true, Enabled = false };
        private readonly NumericUpDown tick = new NumericUpDown { Minimum = 1, Maximum = 256, Value = 2, Width = 70 };
        private readonly NumericUpDown io = new NumericUpDown { Minimum = 1, Maximum = 64, Value = 1, Width = 70 };
        private readonly NumericUpDown workers = new NumericUpDown { Minimum = 1, Maximum = 64, Value = 1, Width = 70 };
        private readonly Button apply = new Button { Text = AppLanguage.Text("Apply thread settings", "Appliquer les réglages de threads"), AutoSize = true, Enabled = false };
        private readonly Label status = new Label { AutoSize = true, MaximumSize = new Size(600, 0) };
        private FoliaInfo current;
        private bool busy;
        private bool versionSupported;

        internal FoliaDialog(string directory, string serverName)
        {
            this.directory = directory;
            this.serverName = serverName;
            Text = AppLanguage.Text("Multi-core server (Folia)", "Serveur multicœur (Folia)");
            ClientSize = new Size(660, 720);
            var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(16), AutoScroll = true };
            panel.Controls.Add(new Label
            {
                Text = AppLanguage.Text(
                    "Folia is a version of Paper that runs ONE server but computes its regions (each dimension and each area of a dimension) in parallel on several CPU cores. The Overworld no longer slows down the Nether or the End, and far-apart players do not slow each other down.\n\nLimits: plugins only (no Forge, NeoForge or Fabric mods or modpacks), and every plugin must declare Folia support, otherwise it is not loaded.",
                    "Folia est une version de Paper qui fait tourner UN seul serveur mais calcule ses régions (chaque dimension et chaque zone d’une dimension) en parallèle sur plusieurs cœurs. L’Overworld ne ralentit plus le Nether ni l’End, et des joueurs éloignés ne se ralentissent plus entre eux.\n\nLimites : plugins uniquement (pas de mods ni de modpacks Forge, NeoForge ou Fabric), et chaque plugin doit déclarer la prise en charge de Folia, sinon il n’est pas chargé."),
                AutoSize = true, MaximumSize = new Size(600, 0)
            });
            var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            row.Controls.Add(new Label { Text = AppLanguage.Text("Minecraft version", "Version Minecraft"), AutoSize = true, Margin = new Padding(3, 8, 8, 3) });
            row.Controls.Add(version);
            row.Controls.Add(analyse);
            panel.Controls.Add(row);
            info.Text = AppLanguage.Text("Analysing...", "Analyse...");
            panel.Controls.Add(info);
            var actions = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            actions.Controls.Add(convert);
            actions.Controls.Add(revert);
            panel.Controls.Add(actions);
            panel.Controls.Add(new Label { Text = AppLanguage.Text("CPU threads used by Folia (suggested from the cores of the machine)", "Threads utilisés par Folia (suggérés d’après les cœurs de la machine)"), AutoSize = true, Margin = new Padding(3, 14, 3, 3) });
            var threads = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            threads.Controls.Add(new Label { Text = AppLanguage.Text("Region ticking", "Calcul des régions"), AutoSize = true, Margin = new Padding(3, 8, 3, 3) });
            threads.Controls.Add(tick);
            threads.Controls.Add(new Label { Text = AppLanguage.Text("Chunk I/O", "E/S des chunks"), AutoSize = true, Margin = new Padding(12, 8, 3, 3) });
            threads.Controls.Add(io);
            threads.Controls.Add(new Label { Text = AppLanguage.Text("Chunk workers", "Chunks (calcul)"), AutoSize = true, Margin = new Padding(12, 8, 3, 3) });
            threads.Controls.Add(workers);
            panel.Controls.Add(threads);
            panel.Controls.Add(new Label
            {
                Text = AppLanguage.Text(
                    "By default Folia only uses 1 thread to compute regions, which gives no gain. Applying these settings writes config/paper-global.yml (a .serverhome-bak copy is kept) and takes effect at the next start. The file is created by Folia at its first start.",
                    "Par défaut Folia n’utilise qu’1 thread pour calculer les régions, ce qui n’apporte aucun gain. Appliquer ces réglages écrit config/paper-global.yml (une copie .serverhome-bak est conservée) et prend effet au prochain démarrage. Ce fichier est créé par Folia à son premier démarrage."),
                AutoSize = true, MaximumSize = new Size(600, 0)
            });
            panel.Controls.Add(apply);
            panel.Controls.Add(status);
            Controls.Add(panel);
            version.TextChanged += (sender, e) => { versionSupported = false; UpdateButtons(); };
            analyse.Click += async (sender, e) => await AnalyseAsync();
            convert.Click += async (sender, e) => await ConvertAsync();
            revert.Click += async (sender, e) => await RevertAsync();
            apply.Click += async (sender, e) => await ApplyAsync();
            Shown += async (sender, e) => await AnalyseAsync();
            FormClosing += (sender, e) =>
            {
                if (!busy) return;
                e.Cancel = true;
                MessageBox.Show(this, AppLanguage.Text("Wait until the current operation finishes.", "Attendez la fin de l’opération en cours."), Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            };
            UiTheme.Apply(this);
        }

        private void SetBusy(bool value)
        {
            busy = value;
            analyse.Enabled = !value;
            version.Enabled = !value;
            UpdateButtons();
        }

        private void UpdateButtons()
        {
            FoliaInfo i = current;
            bool idle = !busy && i != null;
            convert.Enabled = idle && !i.Running && !i.Modded && i.HasJar && i.Launcher.Length > 0 && !i.IsFolia && versionSupported;
            revert.Enabled = idle && !i.Running && i.Previous > 0;
            apply.Enabled = idle;
        }

        private async Task AnalyseAsync()
        {
            SetBusy(true);
            try
            {
                FoliaInfo result = await Task.Run(() => FoliaSetup.Inspect(directory));
                current = result;
                if (version.Text.Trim().Length == 0 || !version.Modified) version.Text = result.Version;
                int suggestedTick, suggestedIo, suggestedWorkers;
                FoliaSetup.Suggest(result.Cores, out suggestedTick, out suggestedIo, out suggestedWorkers);
                tick.Value = Clamp(result.Tick > 0 ? result.Tick : suggestedTick, tick);
                io.Value = Clamp(result.Io > 0 ? result.Io : suggestedIo, io);
                workers.Value = Clamp(result.Workers > 0 ? result.Workers : suggestedWorkers, workers);
                string wantedVersion = version.Text.Trim();
                bool supported = wantedVersion.Length > 0 && await Task.Run(() => FoliaSetup.IsSupported(wantedVersion));
                versionSupported = supported && version.Text.Trim() == wantedVersion;
                info.Text = Describe(result);
            }
            catch (Exception ex)
            {
                current = null;
                info.Text = AppLanguage.Text("Analysis failed: ", "Analyse impossible : ") + ex.Message;
            }
            finally { SetBusy(false); }
        }

        private static decimal Clamp(int value, NumericUpDown box) { return Math.Max(box.Minimum, Math.Min(box.Maximum, value)); }

        private string Describe(FoliaInfo i)
        {
            var text = new StringBuilder();
            text.AppendLine(AppLanguage.Text("Machine: ", "Machine : ") + i.Cores + AppLanguage.Text(" CPU cores, ", " cœurs, ") + (i.MemoryMb / 1024.0).ToString("0.#", CultureInfo.CurrentCulture) + " GB RAM");
            text.AppendLine("Java: " + (i.Java.Length == 0 ? AppLanguage.Text("not found", "introuvable") : i.Java));
            string software = i.Software.Length == 0 ? AppLanguage.Text("unknown (start the server once)", "inconnu (démarrez une fois le serveur)") : i.Software;
            text.AppendLine(AppLanguage.Text("Server software: ", "Logiciel du serveur : ") + software + (i.Version.Length > 0 ? " / Minecraft " + i.Version : ""));
            if (i.Running) text.AppendLine(AppLanguage.Text("! A Java process is running: stop the server before converting.", "! Un processus Java fonctionne : arrêtez le serveur avant de convertir."));
            if (i.Modded) text.AppendLine(AppLanguage.Text("! This server has mods (Forge/NeoForge/Fabric): Folia cannot run them. Recommended extensions > DimThread threads the dimensions instead.", "! Ce serveur a des mods (Forge/NeoForge/Fabric) : Folia ne peut pas les exécuter. Extensions recommandées > DimThread répartit les dimensions à la place."));
            else if (!i.HasJar || i.Launcher.Length == 0) text.AppendLine(AppLanguage.Text("! No 'java -jar server.jar' launcher found (start.sh or run.sh).", "! Aucun lanceur « java -jar server.jar » trouvé (start.sh ou run.sh)."));
            int needed = FoliaSetup.RequiredJava(version.Text.Trim().Length > 0 ? version.Text.Trim() : i.Version), have = FoliaSetup.JavaMajor(i.Java);
            if (have > 0 && have < needed) text.AppendLine(AppLanguage.Text("! Java ", "! Java ") + needed + AppLanguage.Text(" or newer is needed for this Minecraft version.", " ou plus récent est nécessaire pour cette version de Minecraft."));
            if (!versionSupported)
                text.AppendLine(AppLanguage.Text("! Folia does not exist for this Minecraft version (or the version is not set): conversion is disabled.", "! Folia n’existe pas pour cette version de Minecraft (ou la version n’est pas renseignée) : la conversion est désactivée."));
            if (i.IsFolia) text.AppendLine(AppLanguage.Text("This server already runs Folia.", "Ce serveur utilise déjà Folia."));
            if (i.ConfigExists)
                text.AppendLine(AppLanguage.Text("Current threads: region ticking ", "Threads actuels : calcul des régions ") + (i.Tick > 0 ? i.Tick.ToString() : "auto") + AppLanguage.Text(", chunk I/O ", ", E/S chunks ") + (i.Io > 0 ? i.Io.ToString() : "auto") + AppLanguage.Text(", chunk workers ", ", chunks ") + (i.Workers > 0 ? i.Workers.ToString() : "auto"));
            else
                text.AppendLine(AppLanguage.Text("Folia configuration not created yet (it appears after the first start).", "Configuration Folia pas encore créée (elle apparaît après le premier démarrage)."));
            if (i.Previous > 0) text.AppendLine(AppLanguage.Text("Previous jars kept: ", "Anciens jars conservés : ") + i.Previous);
            if (i.Plugins.Count > 0)
            {
                text.AppendLine().AppendLine(AppLanguage.Text("Plugins:", "Plugins :"));
                foreach (var plugin in i.Plugins.OrderBy(p => p.Key).ThenBy(p => p.Value, StringComparer.OrdinalIgnoreCase))
                    text.AppendLine("  " + (plugin.Key == 1 ? "[OK] " : plugin.Key == 0 ? "[X]  " : "[?]  ") + plugin.Value);
                text.AppendLine(AppLanguage.Text("[X] = does not declare Folia support and will not load.", "[X] = ne déclare pas la prise en charge de Folia et ne sera pas chargé."));
            }
            return text.ToString().TrimEnd();
        }

        private async Task ConvertAsync()
        {
            string wanted = version.Text.Trim();
            int incompatible = current == null ? 0 : current.Plugins.Count(p => p.Key != 1);
            string warning = AppLanguage.Text("Convert this server to Folia?\n\nA backup of the whole server is made on Ubuntu first and the current server.jar is kept so you can go back. The world stays the same.\n\nPlugins that do not support Folia will not load", "Convertir ce serveur en Folia ?\n\nUne sauvegarde complète du serveur est d’abord faite sur Ubuntu et le server.jar actuel est conservé pour pouvoir revenir en arrière. Le monde reste le même.\n\nLes plugins qui ne prennent pas Folia en charge ne se chargeront pas")
                + (incompatible > 0 ? " (" + incompatible + ")" : "") + ".";
            if (MessageBox.Show(this, warning, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            SetBusy(true);
            status.Text = "";
            var progress = new Progress<string>(message => status.Text = message);
            try
            {
                string result = await Task.Run(() => FoliaSetup.Convert(directory, serverName, wanted, message => ((IProgress<string>)progress).Report(message)));
                MessageBox.Show(this, result + AppLanguage.Text("\n\nStart the server once so Folia creates its configuration, stop it, then apply the thread settings here.", "\n\nDémarrez le serveur une fois pour que Folia crée sa configuration, arrêtez-le, puis appliquez ici les réglages de threads."), Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                status.Text = result;
            }
            catch (Exception ex)
            {
                status.Text = "";
                MessageBox.Show(this, AppLanguage.Text("Conversion failed: ", "Échec de la conversion : ") + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally { SetBusy(false); }
            await AnalyseAsync();
        }

        private async Task RevertAsync()
        {
            if (MessageBox.Show(this, AppLanguage.Text("Put the previous server.jar back? The current one is kept as server.jar.folia.", "Remettre l’ancien server.jar ? L’actuel est conservé sous server.jar.folia."), Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            SetBusy(true);
            try
            {
                string restored = await Task.Run(() => FoliaSetup.Revert(directory));
                status.Text = AppLanguage.Text("Restored: ", "Restauré : ") + restored;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, AppLanguage.Text("Could not go back: ", "Impossible de revenir en arrière : ") + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally { SetBusy(false); }
            await AnalyseAsync();
        }

        private async Task ApplyAsync()
        {
            int t = (int)tick.Value, i = (int)io.Value, w = (int)workers.Value;
            int cores = current == null ? 1 : current.Cores;
            if (t + i + w > cores + 1 && MessageBox.Show(this, AppLanguage.Text("These settings use more threads than the machine has cores. Continue?", "Ces réglages utilisent plus de threads que la machine n’a de cœurs. Continuer ?"), Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            SetBusy(true);
            try
            {
                bool written = await Task.Run(() => FoliaSetup.Tune(directory, t, i, w));
                status.Text = written
                    ? AppLanguage.Text("Thread settings saved. They apply at the next server start.", "Réglages de threads enregistrés. Ils s’appliquent au prochain démarrage du serveur.")
                    : AppLanguage.Text("Folia has not created its configuration yet: start the server once, stop it, then apply again.", "Folia n’a pas encore créé sa configuration : démarrez le serveur une fois, arrêtez-le, puis appliquez à nouveau.");
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, AppLanguage.Text("Could not apply the settings: ", "Impossible d’appliquer les réglages : ") + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally { SetBusy(false); }
            await AnalyseAsync();
        }
    }
}
