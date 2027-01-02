using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace ProjetInfo
{
    // Emplacements du mode « serveur hébergé sur ce PC » : les serveurs sont sur le bureau, tout le reste (Java, caches) à côté de l'exécutable.
    internal static class LocalPaths
    {
        internal static string Servers
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "ServerHome Serveurs"); }
        }

        internal static readonly string JavaRoot = Path.Combine(AppDataPaths.Root, "Java");

        // Les serveurs créés avant ce changement étaient dans ServerHomeData\Servers\Windows : on les déplace sans rien écraser.
        internal static void MigrateLegacyServers()
        {
            string legacy = AppDataPaths.WindowsServers;
            if (!Directory.Exists(legacy)) return;
            string[] folders = Directory.GetDirectories(legacy);
            if (folders.Length == 0) return;
            Directory.CreateDirectory(Servers);
            foreach (string folder in folders)
            {
                string target = Path.Combine(Servers, Path.GetFileName(folder));
                if (Directory.Exists(target)) continue;
                try { Directory.Move(folder, target); }
                catch (IOException)
                {
                    LocalServerFiles.CopyDirectory(folder, target);
                    Directory.Delete(folder, true);
                }
            }
        }
    }

    internal static class LocalDownloads
    {
        private static readonly HttpClient Http = Create();

        private static HttpClient Create()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var client = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("ServerHomeMinecraft/1.0 (server manager)");
            return client;
        }

        internal static Task<string> GetStringAsync(string url)
        {
            return Http.GetStringAsync(url);
        }

        // Télécharge vers un fichier .part puis le renomme : un téléchargement interrompu ne laisse jamais un fichier tronqué.
        internal static async Task DownloadAsync(string url, string destination, Action<long, long> progress)
        {
            string partial = destination + ".part";
            Directory.CreateDirectory(Path.GetDirectoryName(destination));
            using (HttpResponseMessage response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead))
            {
                response.EnsureSuccessStatusCode();
                long total = response.Content.Headers.ContentLength ?? -1;
                using (Stream source = await response.Content.ReadAsStreamAsync())
                using (var output = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    byte[] buffer = new byte[81920];
                    long done = 0;
                    int count;
                    while ((count = await source.ReadAsync(buffer, 0, buffer.Length)) > 0)
                    {
                        output.Write(buffer, 0, count);
                        done += count;
                        if (progress != null) progress(done, total);
                    }
                }
            }
            if (File.Exists(destination)) File.Delete(destination);
            File.Move(partial, destination);
        }

        internal static string Sha256(string file)
        {
            using (var stream = File.OpenRead(file))
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }

        internal static void ExtractZip(string zip, string destination)
        {
            Directory.CreateDirectory(destination);
            string root = Path.GetFullPath(destination).TrimEnd('\\') + "\\";
            using (ZipArchive archive = ZipFile.OpenRead(zip))
            {
                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    string target = Path.GetFullPath(Path.Combine(destination, entry.FullName));
                    if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException(AppLanguage.Text("The archive contains an unsafe path.", "L’archive contient un chemin dangereux."));
                    if (entry.Name.Length == 0) { Directory.CreateDirectory(target); continue; }
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    entry.ExtractToFile(target, true);
                }
            }
        }

        internal static string Percent(long done, long total)
        {
            return total > 0 ? (done * 100 / total).ToString(CultureInfo.InvariantCulture) + " %" : (done / 1048576).ToString(CultureInfo.InvariantCulture) + " Mo";
        }
    }

    // Informations propres au mode local, conservées dans le dossier du serveur (jamais sur Ubuntu).
    internal sealed class LocalServerMeta
    {
        internal string Software = "vanilla";
        internal string Minecraft = "";
        internal int Java;

        private static string PathOf(string directory) { return Path.Combine(directory, "serverhome-local.txt"); }

        internal static LocalServerMeta Read(string directory)
        {
            var meta = new LocalServerMeta();
            string path = PathOf(directory);
            if (File.Exists(path))
            {
                foreach (string line in File.ReadAllLines(path))
                {
                    int separator = line.IndexOf('=');
                    if (separator <= 0) continue;
                    string key = line.Substring(0, separator).Trim().ToLowerInvariant();
                    string value = line.Substring(separator + 1).Trim();
                    if (key == "software") meta.Software = value;
                    else if (key == "minecraft") meta.Minecraft = value;
                    else if (key == "java") int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out meta.Java);
                }
            }
            if (meta.Minecraft.Length == 0) meta.Minecraft = DetectMinecraftVersion(directory);
            if (meta.Java == 0 && meta.Minecraft.Length > 0) meta.Java = LocalJava.RequiredMajor(meta.Minecraft);
            return meta;
        }

        internal void Write(string directory)
        {
            File.WriteAllText(PathOf(directory), "software=" + Software + "\r\nminecraft=" + Minecraft + "\r\njava=" + Java.ToString(CultureInfo.InvariantCulture) + "\r\n");
        }

        // Serveur importé : on retrouve la version dans le journal de démarrage ou dans les dossiers créés par le serveur.
        private static string DetectMinecraftVersion(string directory)
        {
            try
            {
                string log = Path.Combine(directory, "logs", "latest.log");
                if (File.Exists(log))
                {
                    using (var stream = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var reader = new StreamReader(stream))
                    {
                        char[] head = new char[65536];
                        int read = reader.Read(head, 0, head.Length);
                        Match match = Regex.Match(new string(head, 0, read), @"Starting minecraft server version (\d+\.\d+(?:\.\d+)?)");
                        if (match.Success) return match.Groups[1].Value;
                    }
                }
                string versions = Path.Combine(directory, "versions");
                if (Directory.Exists(versions))
                    foreach (string folder in Directory.GetDirectories(versions))
                        if (Regex.IsMatch(Path.GetFileName(folder), @"^\d+\.\d+(\.\d+)?$")) return Path.GetFileName(folder);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return "";
        }
    }

    // Java est téléchargé automatiquement (Eclipse Temurin) dans ServerHomeData\Java, dans la version exigée par Minecraft.
    internal static class LocalJava
    {
        private static readonly SemaphoreSlim Gate = new SemaphoreSlim(1, 1);

        internal static int RequiredMajor(string minecraft)
        {
            Match match = Regex.Match(minecraft ?? "", @"^(?<a>\d+)\.(?<b>\d+)(?:\.(?<c>\d+))?");
            if (!match.Success) return 21;
            int a = int.Parse(match.Groups["a"].Value, CultureInfo.InvariantCulture);
            int b = int.Parse(match.Groups["b"].Value, CultureInfo.InvariantCulture);
            int c = match.Groups["c"].Success ? int.Parse(match.Groups["c"].Value, CultureInfo.InvariantCulture) : 0;
            if (a >= 26) return 25;
            if (b >= 21 || (b == 20 && c >= 5)) return 21;
            if (b >= 17) return 17;
            return 8;
        }

        internal static string Home(int major) { return Path.Combine(LocalPaths.JavaRoot, "jre-" + major.ToString(CultureInfo.InvariantCulture)); }
        internal static string Exe(int major) { return Path.Combine(Home(major), "bin", "java.exe"); }

        private static bool IsArm()
        {
            string architecture = Environment.GetEnvironmentVariable("PROCESSOR_ARCHITEW6432") ?? Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE") ?? "";
            return architecture.Equals("ARM64", StringComparison.OrdinalIgnoreCase);
        }

        internal static async Task<string> EnsureAsync(int major, Action<string> status)
        {
            await Gate.WaitAsync();
            try
            {
                string exe = Exe(major);
                if (File.Exists(exe)) return exe;

                string label = "Java " + major.ToString(CultureInfo.InvariantCulture);
                status(AppLanguage.Text("Looking for ", "Recherche de ") + label + "...");
                string link = null, checksum = null;
                foreach (string architecture in IsArm() ? new[] { "aarch64", "x64" } : new[] { "x64" })
                {
                    string json = await LocalDownloads.GetStringAsync("https://api.adoptium.net/v3/assets/latest/" + major.ToString(CultureInfo.InvariantCulture)
                        + "/hotspot?architecture=" + architecture + "&image_type=jre&os=windows&vendor=eclipse");
                    Match package = Regex.Match(json, "\"package\"\\s*:\\s*\\{(?<p>[^{}]*)\\}");
                    if (!package.Success) continue;
                    Match sum = Regex.Match(package.Groups["p"].Value, "\"checksum\"\\s*:\\s*\"(?<v>[0-9a-fA-F]{64})\"");
                    Match url = Regex.Match(package.Groups["p"].Value, "\"link\"\\s*:\\s*\"(?<v>[^\"]+\\.zip)\"");
                    if (!sum.Success || !url.Success) continue;
                    checksum = sum.Groups["v"].Value;
                    link = url.Groups["v"].Value;
                    break;
                }
                if (link == null)
                    throw new InvalidOperationException(AppLanguage.Text("No Windows build of " + label + " is published.", "Aucune version Windows de " + label + " n’est publiée."));
                Uri uri = new Uri(link);
                if (uri.Scheme != Uri.UriSchemeHttps || !(uri.Host.EndsWith("github.com", StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith("adoptium.net", StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException(AppLanguage.Text("Unexpected Java download address.", "Adresse de téléchargement de Java inattendue."));

                Directory.CreateDirectory(AppDataPaths.Temporary);
                string zip = Path.Combine(AppDataPaths.Temporary, "java-" + major.ToString(CultureInfo.InvariantCulture) + ".zip");
                string extract = Path.Combine(AppDataPaths.Temporary, "java-" + major.ToString(CultureInfo.InvariantCulture) + "-extract");
                try
                {
                    DateTime lastReport = DateTime.MinValue;
                    await LocalDownloads.DownloadAsync(link, zip, (done, total) =>
                    {
                        if (DateTime.UtcNow - lastReport < TimeSpan.FromMilliseconds(400)) return;
                        lastReport = DateTime.UtcNow;
                        status(AppLanguage.Text("Downloading ", "Téléchargement de ") + label + " : " + LocalDownloads.Percent(done, total));
                    });
                    if (!string.Equals(LocalDownloads.Sha256(zip), checksum, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException(AppLanguage.Text("The downloaded Java archive is corrupted (checksum mismatch).", "L’archive Java téléchargée est corrompue (somme de contrôle différente)."));

                    status(AppLanguage.Text("Installing ", "Installation de ") + label + "...");
                    if (Directory.Exists(extract)) Directory.Delete(extract, true);
                    await Task.Run(() => LocalDownloads.ExtractZip(zip, extract));
                    string java = Directory.GetFiles(extract, "java.exe", SearchOption.AllDirectories).FirstOrDefault(f => Path.GetFileName(Path.GetDirectoryName(f)) == "bin");
                    if (java == null) throw new InvalidDataException(AppLanguage.Text("java.exe was not found in the archive.", "java.exe est introuvable dans l’archive."));
                    string root = Path.GetDirectoryName(Path.GetDirectoryName(java));
                    Directory.CreateDirectory(LocalPaths.JavaRoot);
                    string home = Home(major);
                    if (Directory.Exists(home)) Directory.Delete(home, true);
                    try { Directory.Move(root, home); }
                    catch (IOException) { LocalServerFiles.CopyDirectory(root, home); }
                }
                finally
                {
                    try { if (File.Exists(zip)) File.Delete(zip); } catch (IOException) { }
                    try { if (Directory.Exists(extract)) Directory.Delete(extract, true); } catch (IOException) { }
                }

                if (!await Task.Run(() => Works(exe)))
                {
                    try { Directory.Delete(Home(major), true); } catch (IOException) { }
                    throw new InvalidOperationException(label + AppLanguage.Text(" was downloaded but cannot run on this PC.", " a été téléchargé mais ne peut pas s’exécuter sur ce PC."));
                }
                return exe;
            }
            finally { Gate.Release(); }
        }

        private static bool Works(string exe)
        {
            try
            {
                var info = new ProcessStartInfo { FileName = exe, Arguments = "-version", UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
                using (var process = Process.Start(info))
                {
                    process.StandardError.ReadToEnd();
                    return process.WaitForExit(15000) && process.ExitCode == 0;
                }
            }
            catch (Exception ex) when (ex is IOException || ex is System.ComponentModel.Win32Exception) { return false; }
        }

        // Retourne le java.exe à utiliser, ou null pour laisser le Java du PATH (serveur importé dont la version est inconnue et Java déjà présent).
        internal static async Task<string> ResolveForServerAsync(string directory, Action<string> status)
        {
            LocalServerMeta meta = LocalServerMeta.Read(directory);
            if (meta.Java > 0) return await EnsureAsync(meta.Java, status);
            if (LocalServerFiles.JavaIsAvailable()) return null;
            return await EnsureAsync(21, status);
        }

        // Le Java téléchargé passe devant celui du système, pour start.bat/run.bat comme pour les installateurs.
        internal static void Apply(ProcessStartInfo info, string javaExe)
        {
            if (javaExe == null) return;
            string bin = Path.GetDirectoryName(javaExe);
            info.EnvironmentVariables["JAVA_HOME"] = Path.GetDirectoryName(bin);
            info.EnvironmentVariables["PATH"] = bin + ";" + (info.EnvironmentVariables["PATH"] ?? "");
        }
    }

    internal enum LocalSoftware { Vanilla, Paper, Folia, Fabric, Forge, NeoForge }

    [DataContract]
    internal sealed class PaperBuildInfo
    {
        [DataMember(Name = "id")] public int Id { get; set; }
        [DataMember(Name = "channel")] public string Channel { get; set; }
        [DataMember(Name = "downloads")] public Dictionary<string, PaperDownloadInfo> Downloads { get; set; }
    }

    [DataContract]
    internal sealed class PaperDownloadInfo
    {
        [DataMember(Name = "url")] public string Url { get; set; }
        [DataMember(Name = "size")] public long Size { get; set; }
        [DataMember(Name = "checksums")] public PaperChecksums Checksums { get; set; }
    }

    [DataContract]
    internal sealed class PaperChecksums
    {
        [DataMember(Name = "sha256")] public string Sha256 { get; set; }
    }

    // Téléchargement automatique du bon logiciel serveur pour une version de Minecraft, puis génération de start.bat.
    internal static class LocalServerSoftware
    {
        private static readonly Regex Release = new Regex(@"^\d+\.\d+(?:\.\d+)?$");

        internal static string Label(LocalSoftware software)
        {
            return software == LocalSoftware.Vanilla ? "Vanilla" : software.ToString();
        }

        internal static int CompareMinecraft(string a, string b)
        {
            int[] x = Parts(a), y = Parts(b);
            for (int i = 0; i < Math.Max(x.Length, y.Length); i++)
            {
                int left = i < x.Length ? x[i] : 0, right = i < y.Length ? y[i] : 0;
                if (left != right) return left.CompareTo(right);
            }
            return 0;
        }

        private static int[] Parts(string version)
        {
            return (version ?? "").Split(new[] { '.', '-' }).Select(p => { int n; return int.TryParse(p, NumberStyles.Integer, CultureInfo.InvariantCulture, out n) ? n : 0; }).ToArray();
        }

        private static List<string> Newest(IEnumerable<string> versions)
        {
            var list = versions.Where(v => Release.IsMatch(v)).Distinct().ToList();
            list.Sort((a, b) => CompareMinecraft(b, a));
            return list;
        }

        internal static async Task<List<string>> VersionsAsync(LocalSoftware software, ICollection<string> officialReleases)
        {
            switch (software)
            {
                case LocalSoftware.Paper:
                case LocalSoftware.Folia:
                    {
                        string project = await LocalDownloads.GetStringAsync("https://fill.papermc.io/v3/projects/" + software.ToString().ToLowerInvariant());
                        int start = Math.Max(0, project.IndexOf("\"versions\"", StringComparison.Ordinal));
                        // Les clés (familles « 1.21 ») ne sont pas des versions : on ne garde que les valeurs des tableaux.
                        var found = Regex.Matches(project.Substring(start), "\"(\\d+\\.\\d+(?:\\.\\d+)?)\"(?!\\s*:)").Cast<Match>().Select(m => m.Groups[1].Value);
                        return Newest(found);
                    }
                case LocalSoftware.Fabric:
                    {
                        string json = await LocalDownloads.GetStringAsync("https://meta.fabricmc.net/v2/versions/game");
                        return Newest(Regex.Matches(json, "\"version\"\\s*:\\s*\"(?<v>[^\"]+)\"\\s*,\\s*\"stable\"\\s*:\\s*true").Cast<Match>().Select(m => m.Groups["v"].Value));
                    }
                case LocalSoftware.Forge:
                    {
                        string json = await LocalDownloads.GetStringAsync("https://files.minecraftforge.net/net/minecraftforge/forge/promotions_slim.json");
                        var versions = Regex.Matches(json, "\"(?<v>\\d+\\.\\d+(?:\\.\\d+)?)-(?:latest|recommended)\"").Cast<Match>().Select(m => m.Groups["v"].Value)
                            .Where(v => CompareMinecraft(v, "1.13") >= 0);
                        return Newest(versions);
                    }
                case LocalSoftware.NeoForge:
                    {
                        var all = await NeoForgeVersionsAsync();
                        return Newest(all.Select(NeoForgeMinecraft).Where(v => v != null));
                    }
                default:
                    return Newest(officialReleases);
            }
        }

        private static async Task<List<string>> NeoForgeVersionsAsync()
        {
            string xml = await LocalDownloads.GetStringAsync("https://maven.neoforged.net/releases/net/neoforged/neoforge/maven-metadata.xml");
            return Regex.Matches(xml, "<version>([^<]+)</version>").Cast<Match>().Select(m => m.Groups[1].Value.Trim()).ToList();
        }

        // 21.1.269 -> 1.21.1 ; 26.1.2.131 -> 26.1.2 ; 26.3.0.120 -> 26.3
        internal static string NeoForgeMinecraft(string neoForge)
        {
            Match modern = Regex.Match(neoForge ?? "", @"^(?<a>\d+)\.(?<b>\d+)\.(?<c>\d+)\.\d+");
            if (modern.Success && int.Parse(modern.Groups["a"].Value, CultureInfo.InvariantCulture) >= 26)
                return modern.Groups["a"].Value + "." + modern.Groups["b"].Value + (modern.Groups["c"].Value == "0" ? "" : "." + modern.Groups["c"].Value);
            Match legacy = Regex.Match(neoForge ?? "", @"^(?<a>\d+)\.(?<b>\d+)\.\d+");
            if (!legacy.Success || int.Parse(legacy.Groups["a"].Value, CultureInfo.InvariantCulture) >= 26) return null;
            return "1." + legacy.Groups["a"].Value + (legacy.Groups["b"].Value == "0" ? "" : "." + legacy.Groups["b"].Value);
        }

        // Installe le serveur dans « directory ». vanillaServerUrl n'est utilisé que pour Vanilla (adresse du JAR officiel de Mojang).
        // loaderVersion (facultatif) impose la version exacte de Fabric, Forge ou NeoForge, comme l'exige un modpack.
        internal static async Task InstallAsync(LocalSoftware software, string minecraft, string directory, string vanillaServerUrl, Action<string> status, string loaderVersion = null)
        {
            int java = LocalJava.RequiredMajor(minecraft);
            string javaExe = await LocalJava.EnsureAsync(java, status);
            Directory.CreateDirectory(directory);
            string launcher;
            switch (software)
            {
                case LocalSoftware.Vanilla:
                    status(AppLanguage.Text("Downloading the Minecraft server...", "Téléchargement du serveur Minecraft..."));
                    await DownloadJarAsync(vanillaServerUrl, Path.Combine(directory, "server.jar"), status, "Minecraft");
                    launcher = "-jar server.jar nogui";
                    break;
                case LocalSoftware.Paper:
                case LocalSoftware.Folia:
                    await DownloadPaperFamilyAsync(software.ToString().ToLowerInvariant(), minecraft, Path.Combine(directory, "server.jar"), status);
                    launcher = "-jar server.jar nogui";
                    break;
                case LocalSoftware.Fabric:
                    await DownloadFabricAsync(minecraft, Path.Combine(directory, "fabric-server-launch.jar"), status, loaderVersion);
                    launcher = "-jar fabric-server-launch.jar nogui";
                    break;
                default:
                    launcher = await InstallForgeFamilyAsync(software, minecraft, directory, javaExe, status, loaderVersion);
                    break;
            }

            LocalServerFiles.EnsureMemoryArguments(directory);
            new LocalServerMeta { Software = software.ToString().ToLowerInvariant(), Minecraft = minecraft, Java = java }.Write(directory);
            WriteStartScript(directory, launcher, java);
        }

        // Écrit start.bat pour un lanceur déjà présent (ex. fabric-server-launch.jar fourni par un modpack).
        internal static void WriteLauncher(string directory, string launcher, int java)
        {
            LocalServerFiles.EnsureMemoryArguments(directory);
            WriteStartScript(directory, launcher, java);
        }

        // Java 8 ne comprend pas @fichier : les arguments sont alors écrits directement dans start.bat.
        private static void WriteStartScript(string directory, string launcher, int java)
        {
            string arguments = "@user_jvm_args.txt";
            if (java < 9)
            {
                string file = Path.Combine(directory, "user_jvm_args.txt");
                arguments = File.Exists(file)
                    ? string.Join(" ", File.ReadAllLines(file).Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith("#")))
                    : "";
            }
            string script = launcher.StartsWith("@") || launcher.IndexOf("%*", StringComparison.Ordinal) >= 0
                ? launcher
                : "java " + (arguments.Length == 0 ? "" : arguments + " ") + launcher;
            File.WriteAllText(Path.Combine(directory, "start.bat"), "@echo off\r\ncd /d \"%~dp0\"\r\n" + script + "\r\n");
        }

        private static async Task DownloadJarAsync(string url, string destination, Action<string> status, string label)
        {
            DateTime last = DateTime.MinValue;
            await LocalDownloads.DownloadAsync(url, destination, (done, total) =>
            {
                if (DateTime.UtcNow - last < TimeSpan.FromMilliseconds(400)) return;
                last = DateTime.UtcNow;
                status(AppLanguage.Text("Downloading ", "Téléchargement de ") + label + " : " + LocalDownloads.Percent(done, total));
            });
            if (new FileInfo(destination).Length < 1024)
                throw new InvalidDataException(AppLanguage.Text("The downloaded file is unexpectedly small.", "Le fichier téléchargé est anormalement petit."));
        }

        private static async Task DownloadPaperFamilyAsync(string project, string minecraft, string destination, Action<string> status)
        {
            status(AppLanguage.Text("Looking for the latest ", "Recherche de la dernière version de ") + project + "...");
            string json;
            try { json = await LocalDownloads.GetStringAsync("https://fill.papermc.io/v3/projects/" + project + "/versions/" + Uri.EscapeDataString(minecraft) + "/builds"); }
            catch (HttpRequestException ex)
            {
                throw new InvalidOperationException(AppLanguage.Text("No " + project + " build exists for Minecraft " + minecraft + ".", "Aucune version de " + project + " n’existe pour Minecraft " + minecraft + "."), ex);
            }
            List<PaperBuildInfo> builds;
            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(json)))
                builds = (List<PaperBuildInfo>)new DataContractJsonSerializer(typeof(List<PaperBuildInfo>), new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true }).ReadObject(stream);
            PaperBuildInfo build = (builds ?? new List<PaperBuildInfo>())
                .Where(b => b != null && b.Downloads != null && b.Downloads.ContainsKey("server:default"))
                .OrderByDescending(b => b.Channel == "STABLE").ThenByDescending(b => b.Channel == "BETA").ThenByDescending(b => b.Id).FirstOrDefault();
            if (build == null)
                throw new InvalidOperationException(AppLanguage.Text("No " + project + " build exists for Minecraft " + minecraft + ".", "Aucune version de " + project + " n’existe pour Minecraft " + minecraft + "."));
            PaperDownloadInfo download = build.Downloads["server:default"];
            Uri uri = new Uri(download.Url);
            if (uri.Scheme != Uri.UriSchemeHttps || !uri.Host.EndsWith("papermc.io", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(AppLanguage.Text("Unexpected download address.", "Adresse de téléchargement inattendue."));
            await DownloadJarAsync(download.Url, destination, status, project);
            string expected = download.Checksums == null ? null : download.Checksums.Sha256;
            if (!string.IsNullOrEmpty(expected) && !string.Equals(LocalDownloads.Sha256(destination), expected, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(destination);
                throw new InvalidDataException(AppLanguage.Text("The downloaded server does not match its SHA-256 checksum.", "Le serveur téléchargé ne correspond pas à sa somme SHA-256."));
            }
        }

        private static async Task DownloadFabricAsync(string minecraft, string destination, Action<string> status, string loaderVersion = null)
        {
            status(AppLanguage.Text("Looking for Fabric...", "Recherche de Fabric..."));
            string loaders = await LocalDownloads.GetStringAsync("https://meta.fabricmc.net/v2/versions/loader/" + Uri.EscapeDataString(minecraft));
            Match loader = string.IsNullOrWhiteSpace(loaderVersion)
                ? Regex.Match(loaders, "\"loader\"\\s*:\\s*\\{[^{}]*?\"version\"\\s*:\\s*\"(?<v>[^\"]+)\"\\s*,\\s*\"stable\"\\s*:\\s*true")
                : Regex.Match(loaders, "\"loader\"\\s*:\\s*\\{[^{}]*?\"version\"\\s*:\\s*\"(?<v>" + Regex.Escape(loaderVersion.Trim()) + ")\"");
            string installers = await LocalDownloads.GetStringAsync("https://meta.fabricmc.net/v2/versions/installer");
            Match installer = Regex.Match(installers, "\"version\"\\s*:\\s*\"(?<v>[^\"]+)\"\\s*,\\s*\"stable\"\\s*:\\s*true");
            if (!loader.Success || !installer.Success)
                throw new InvalidOperationException(AppLanguage.Text("Fabric is not available for Minecraft " + minecraft + ".", "Fabric n’est pas disponible pour Minecraft " + minecraft + "."));
            string url = "https://meta.fabricmc.net/v2/versions/loader/" + Uri.EscapeDataString(minecraft) + "/" + Uri.EscapeDataString(loader.Groups["v"].Value)
                + "/" + Uri.EscapeDataString(installer.Groups["v"].Value) + "/server/jar";
            await DownloadJarAsync(url, destination, status, "Fabric");
            using (ZipArchive archive = ZipFile.OpenRead(destination))
                if (archive.GetEntry("META-INF/MANIFEST.MF") == null)
                    throw new InvalidDataException(AppLanguage.Text("The Fabric launcher is not a valid jar.", "Le lanceur Fabric n’est pas un jar valide."));
        }

        private static async Task<string> InstallForgeFamilyAsync(LocalSoftware software, string minecraft, string directory, string javaExe, Action<string> status, string loaderVersion = null)
        {
            string name, url;
            if (software == LocalSoftware.Forge)
            {
                status(AppLanguage.Text("Looking for Forge...", "Recherche de Forge..."));
                string promos = await LocalDownloads.GetStringAsync("https://files.minecraftforge.net/net/minecraftforge/forge/promotions_slim.json");
                string full;
                if (!string.IsNullOrWhiteSpace(loaderVersion))
                    full = loaderVersion.StartsWith(minecraft + "-", StringComparison.Ordinal) ? loaderVersion.Trim() : minecraft + "-" + loaderVersion.Trim();
                else
                {
                    Match version = Regex.Match(promos, "\"" + Regex.Escape(minecraft) + "-recommended\"\\s*:\\s*\"(?<v>[^\"]+)\"");
                    if (!version.Success) version = Regex.Match(promos, "\"" + Regex.Escape(minecraft) + "-latest\"\\s*:\\s*\"(?<v>[^\"]+)\"");
                    if (!version.Success) throw new InvalidOperationException(AppLanguage.Text("Forge is not available for Minecraft " + minecraft + ".", "Forge n’est pas disponible pour Minecraft " + minecraft + "."));
                    full = minecraft + "-" + version.Groups["v"].Value;
                }
                name = "forge-" + full + "-installer.jar";
                url = "https://maven.minecraftforge.net/net/minecraftforge/forge/" + full + "/" + name;
            }
            else
            {
                status(AppLanguage.Text("Looking for NeoForge...", "Recherche de NeoForge..."));
                List<string> all = await NeoForgeVersionsAsync();
                var candidates = all.Where(v => NeoForgeMinecraft(v) == minecraft).ToList();
                string best;
                if (!string.IsNullOrWhiteSpace(loaderVersion))
                    best = loaderVersion.Trim();
                else
                {
                    if (candidates.Count == 0) throw new InvalidOperationException(AppLanguage.Text("NeoForge is not available for Minecraft " + minecraft + ".", "NeoForge n’est pas disponible pour Minecraft " + minecraft + "."));
                    // Les versions finales (sans « -beta ») passent avant les préversions.
                    best = candidates.OrderByDescending(v => v.IndexOf('-') < 0).ThenBy(v => 0)
                        .ThenByDescending(v => v, Comparer<string>.Create((a, b) => CompareMinecraft(a.Split('-')[0], b.Split('-')[0]))).First();
                }
                name = "neoforge-" + best + "-installer.jar";
                url = "https://maven.neoforged.net/releases/net/neoforged/neoforge/" + best + "/" + name;
            }

            string installer = Path.Combine(directory, name);
            await DownloadJarAsync(url, installer, status, software.ToString());
            status(AppLanguage.Text("Installing " + software + " (libraries download, this can take a few minutes)...", "Installation de " + software + " (téléchargement des bibliothèques, cela peut prendre quelques minutes)..."));
            var recent = new Queue<string>();
            await RunJavaAsync(javaExe, "-jar \"" + name + "\" --installServer", directory, line =>
            {
                if (string.IsNullOrWhiteSpace(line)) return;
                lock (recent) { recent.Enqueue(line); while (recent.Count > 12) recent.Dequeue(); }
                status(line.Length > 110 ? line.Substring(0, 110) : line);
            }, TimeSpan.FromMinutes(25), recent);
            try { File.Delete(installer); File.Delete(installer + ".log"); } catch (IOException) { }

            string run = Path.Combine(directory, "run.bat");
            if (File.Exists(run))
            {
                // run.bat se termine par « pause » : sans console, il bloquerait indéfiniment après l'arrêt du serveur.
                string content = string.Join("\r\n", File.ReadAllLines(run).Where(l => l.Trim().ToLowerInvariant() != "pause")
                    .Select(l => l.Replace("%*", "nogui %*")));
                return content;
            }
            string jar = Directory.GetFiles(directory, "forge-*.jar").Where(f => !f.EndsWith("-installer.jar", StringComparison.OrdinalIgnoreCase)).Select(Path.GetFileName).FirstOrDefault();
            if (jar == null) throw new InvalidDataException(AppLanguage.Text("The installer did not produce a server launcher.", "L’installateur n’a pas produit de lanceur de serveur."));
            return "-jar " + jar + " nogui";
        }

        internal static async Task RunJavaAsync(string javaExe, string arguments, string directory, Action<string> onLine, TimeSpan timeout, Queue<string> recent)
        {
            var info = new ProcessStartInfo { FileName = javaExe, Arguments = arguments, WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            LocalJava.Apply(info, javaExe);
            using (var process = new Process { StartInfo = info })
            {
                process.OutputDataReceived += (s, e) => onLine(e.Data);
                process.ErrorDataReceived += (s, e) => onLine(e.Data);
                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                bool exited = await Task.Run(() => process.WaitForExit((int)timeout.TotalMilliseconds));
                if (!exited)
                {
                    try { LocalServerFiles.KillProcessTree(process.Id); } catch (InvalidOperationException) { }
                    throw new TimeoutException(AppLanguage.Text("The installer took too long.", "L’installateur a pris trop de temps."));
                }
                process.WaitForExit();
                if (process.ExitCode != 0)
                {
                    string tail;
                    lock (recent) tail = string.Join("\r\n", recent);
                    throw new InvalidOperationException(AppLanguage.Text("The installer failed (code ", "L’installateur a échoué (code ") + process.ExitCode + ").\r\n" + tail);
                }
            }
        }
    }
}
