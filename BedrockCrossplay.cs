using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Renci.SshNet;

namespace ProjetInfo
{
    [DataContract]
    internal sealed class GeyserDownloadInfo
    {
        [DataMember(Name = "name")] public string Name { get; set; }
        [DataMember(Name = "sha256")] public string Sha256 { get; set; }
    }

    [DataContract]
    internal sealed class GeyserBuildInfo
    {
        [DataMember(Name = "project_id")] public string ProjectId { get; set; }
        [DataMember(Name = "version")] public string Version { get; set; }
        [DataMember(Name = "build")] public int Build { get; set; }
        [DataMember(Name = "downloads")] public Dictionary<string, GeyserDownloadInfo> Downloads { get; set; }
    }

    internal sealed class BedrockState
    {
        internal bool Geyser, Floodgate, GeyserConfigFound;
        internal string AuthType;
        internal int Port = BedrockCrossplay.DefaultPort;
    }

    // Jeu Bedrock (mobile, console, Windows 10/11) sur un serveur Paper/Spigot/Purpur via Geyser + Floodgate, téléchargés depuis le site officiel GeyserMC.
    internal static class BedrockCrossplay
    {
        internal const int DefaultPort = 19132;
        private const string Host = "https://download.geysermc.org";
        private const long MaximumSize = 64L * 1024 * 1024;
        private const string GeyserConfigPath = "/plugins/Geyser-Spigot/config.yml";
        private static readonly HttpClient Client = CreateClient();

        private static HttpClient CreateClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("ServerHome");
            return client;
        }

        internal sealed class Component
        {
            internal string Project, PluginName;
        }

        internal static readonly Component Geyser = new Component { Project = "geyser", PluginName = "Geyser-Spigot" };
        internal static readonly Component Floodgate = new Component { Project = "floodgate", PluginName = "floodgate" };

        // Réponse de l'API officielle : rien n'est utilisé sans avoir été validé (noms, version, empreinte).
        internal static GeyserBuildInfo ParseBuild(string json, string project)
        {
            GeyserBuildInfo info;
            try
            {
                var serializer = new DataContractJsonSerializer(typeof(GeyserBuildInfo), new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true });
                using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(json ?? string.Empty)))
                    info = (GeyserBuildInfo)serializer.ReadObject(stream);
            }
            catch (Exception ex) when (ex is SerializationException || ex is ArgumentException || ex is InvalidOperationException)
            {
                throw new InvalidDataException(AppLanguage.Text("The GeyserMC download service returned an unreadable answer.", "Le service de téléchargement de GeyserMC a renvoyé une réponse illisible."), ex);
            }
            GeyserDownloadInfo download;
            if (info == null || info.ProjectId != project || string.IsNullOrEmpty(info.Version) || !Regex.IsMatch(info.Version, @"^[0-9A-Za-z.+_-]{1,32}$") || info.Build <= 0
                || info.Downloads == null || !info.Downloads.TryGetValue("spigot", out download) || download == null
                || string.IsNullOrEmpty(download.Name) || !Regex.IsMatch(download.Name, @"^[A-Za-z0-9_.-]{1,64}\.jar$")
                || string.IsNullOrEmpty(download.Sha256) || !Regex.IsMatch(download.Sha256, "^[0-9a-fA-F]{64}$"))
                throw new InvalidDataException(AppLanguage.Text("The GeyserMC download service did not provide a valid Spigot/Paper build for ", "Le service de téléchargement de GeyserMC n’a pas fourni de build Spigot/Paper valide pour ") + project + ".");
            return info;
        }

        private static string DownloadUrl(string project, GeyserBuildInfo info)
        {
            return Host + "/v2/projects/" + project + "/versions/" + info.Version + "/builds/" + info.Build + "/downloads/spigot";
        }

        internal static async Task<string> InstallAsync(string directory, Component component, IProgress<string> progress)
        {
            progress?.Report(AppLanguage.Text("Asking GeyserMC for the latest ", "Recherche de la dernière version de ") + component.PluginName + "...");
            string json;
            using (var response = await Client.GetAsync(Host + "/v2/projects/" + component.Project + "/versions/latest/builds/latest"))
            {
                response.EnsureSuccessStatusCode();
                json = await response.Content.ReadAsStringAsync();
            }
            GeyserBuildInfo info = ParseBuild(json, component.Project);
            GeyserDownloadInfo download = info.Downloads["spigot"];
            Directory.CreateDirectory(AppDataPaths.Temporary);
            string temporary = Path.Combine(AppDataPaths.Temporary, "serverhome-bedrock-" + Guid.NewGuid().ToString("N") + ".jar");
            try
            {
                progress?.Report(AppLanguage.Text("Downloading and verifying ", "Téléchargement et vérification de ") + component.PluginName + " " + info.Version + "...");
                using (var response = await Client.GetAsync(DownloadUrl(component.Project, info), HttpCompletionOption.ResponseHeadersRead))
                {
                    response.EnsureSuccessStatusCode();
                    if (response.RequestMessage.RequestUri.Scheme != Uri.UriSchemeHttps)
                        throw new InvalidDataException(AppLanguage.Text("The download was redirected to an insecure address.", "Le téléchargement a été redirigé vers une adresse non sécurisée."));
                    using (var input = await response.Content.ReadAsStreamAsync())
                    using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        var buffer = new byte[81920];
                        long size = 0;
                        int count;
                        while ((count = await input.ReadAsync(buffer, 0, buffer.Length)) > 0)
                        {
                            size += count;
                            if (size > MaximumSize) throw new InvalidDataException(AppLanguage.Text("The downloaded file is too large.", "Le fichier téléchargé est trop volumineux."));
                            await output.WriteAsync(buffer, 0, count);
                        }
                    }
                }
                using (var sha = SHA256.Create())
                using (var input = File.OpenRead(temporary))
                    if (!string.Equals(BitConverter.ToString(sha.ComputeHash(input)).Replace("-", ""), download.Sha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException(AppLanguage.Text("The download checksum did not match the one published by GeyserMC.", "La somme de contrôle du téléchargement ne correspond pas à celle publiée par GeyserMC."));
                return await Form_Plugins.InstallVerifiedPluginAsync(directory, temporary, download.Name, component.PluginName, info.Version, progress);
            }
            finally
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { Form_connection.LogToFile("Could not remove the temporary Bedrock plugin file: " + ex.Message); }
            }
        }

        // ---- Configuration Geyser (config.yml) ----

        // Remplace la valeur de « auth-type » en gardant commentaires et mise en forme ; null si la clé est absente.
        internal static string WithFloodgateAuth(string yaml)
        {
            if (yaml == null || !AuthLine.IsMatch(yaml)) return null;
            return AuthLine.Replace(yaml, "${pre}floodgate", 1);
        }

        private static readonly Regex AuthLine = new Regex(@"(?m)^(?<pre>[ \t]*auth-type[ \t]*:[ \t]*)(?:""[^""\r\n]*""|'[^'\r\n]*'|[^\s#]+)", RegexOptions.CultureInvariant);

        internal static string ReadAuthType(string yaml)
        {
            Match match = yaml == null ? Match.Empty : Regex.Match(yaml, @"(?m)^[ \t]*auth-type[ \t]*:[ \t]*(?:""(?<v>[^""\r\n]*)""|'(?<v>[^'\r\n]*)'|(?<v>[^\s#]+))", RegexOptions.CultureInvariant);
            return match.Success ? match.Groups["v"].Value : null;
        }

        // Port UDP Bedrock de la section « bedrock: » (19132 par défaut).
        internal static int ReadBedrockPort(string yaml)
        {
            if (yaml == null) return DefaultPort;
            Match section = Regex.Match(yaml, @"(?m)^bedrock[ \t]*:[ \t]*(?:#[^\r\n]*)?\r?\n(?<body>(?:(?:[ \t]+[^\r\n]*)?\r?\n?)*)", RegexOptions.CultureInvariant);
            if (!section.Success) return DefaultPort;
            Match port = Regex.Match(section.Groups["body"].Value, @"(?m)^[ \t]+port[ \t]*:[ \t]*(?<p>\d{1,5})\b", RegexOptions.CultureInvariant);
            int value;
            return port.Success && int.TryParse(port.Groups["p"].Value, out value) && value >= 1 && value <= 65535 ? value : DefaultPort;
        }

        private static string ConfigPath(string directory) { return directory.TrimEnd('/') + GeyserConfigPath; }

        private static string ReadText(SftpClient sftp, string path)
        {
            using (var stream = sftp.OpenRead(path))
            {
                if (stream.Length > 512 * 1024) throw new InvalidDataException(AppLanguage.Text("The Geyser configuration file is unexpectedly large.", "Le fichier de configuration de Geyser est anormalement volumineux."));
                using (var reader = new StreamReader(stream, new UTF8Encoding(false), true))
                    return reader.ReadToEnd();
            }
        }

        internal static BedrockState Inspect(string directory)
        {
            var state = new BedrockState();
            string plugins = directory.TrimEnd('/') + "/plugins";
            using (var lease = SshHub.Sftp(15))
            {
                SftpClient sftp = lease.Client;
                if (sftp.Exists(plugins))
                    foreach (var entry in sftp.ListDirectory(plugins).Where(e => e.IsRegularFile && e.Name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)))
                    {
                        string name = entry.Name.ToLowerInvariant();
                        if (name.Contains("geyser")) state.Geyser = true;
                        if (name.Contains("floodgate")) state.Floodgate = true;
                    }
                string config = ConfigPath(directory);
                if (sftp.Exists(config))
                {
                    state.GeyserConfigFound = true;
                    string text = ReadText(sftp, config);
                    state.AuthType = ReadAuthType(text);
                    state.Port = ReadBedrockPort(text);
                }
            }
            return state;
        }

        // Retourne true si le fichier a été modifié, false s'il utilisait déjà Floodgate.
        internal static bool UseFloodgateAuth(string directory)
        {
            var session = new RemoteServerSession(directory);
            bool changed = false;
            session.WithControlLock(() =>
            {
                string state = session.Status();
                if (state != "STOPPED")
                    throw new InvalidOperationException(AppLanguage.Text("Stop the server before changing the Geyser configuration. Current state: ", "Arrêtez le serveur avant de modifier la configuration de Geyser. État actuel : ") + state);
                using (var lease = SshHub.Sftp(15))
                {
                    SftpClient sftp = lease.Client;
                    string path = ConfigPath(directory);
                    if (!sftp.Exists(path))
                        throw new FileNotFoundException(AppLanguage.Text("Geyser has not created its configuration yet. Start the server once with Geyser installed, stop it, then try again.", "Geyser n’a pas encore créé sa configuration. Démarrez le serveur une fois avec Geyser installé, arrêtez-le, puis réessayez."));
                    string text = ReadText(sftp, path);
                    string updated = WithFloodgateAuth(text);
                    if (updated == null)
                        throw new InvalidDataException(AppLanguage.Text("The auth-type setting was not found in the Geyser configuration; nothing was changed.", "Le paramètre auth-type est introuvable dans la configuration de Geyser ; rien n’a été modifié."));
                    if (updated == text) return;
                    string backup = path + ".serverhome-bak";
                    if (!sftp.Exists(backup))
                        using (var input = new MemoryStream(new UTF8Encoding(false).GetBytes(text))) sftp.UploadFile(input, backup, false);
                    string temporary = path + ".serverhome-tmp";
                    using (var input = new MemoryStream(new UTF8Encoding(false).GetBytes(updated))) sftp.UploadFile(input, temporary, true);
                    sftp.RenameFile(temporary, path, true);
                    changed = true;
                }
            });
            return changed;
        }
    }
}
