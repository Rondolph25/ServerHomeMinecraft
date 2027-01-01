using System.Text.Json;
using System.Text.RegularExpressions;

namespace ServerHomeMobile.Services;

public sealed class BedrockState
{
    public bool Geyser, Floodgate, GeyserConfigFound;
    public string? AuthType;
    public int Port = Bedrock.DefaultPort;
}

public sealed record GeyserBuild(string Project, string Version, int Build, string FileName, string Sha256);

// Jeu Bedrock sur un serveur Paper/Spigot via Geyser + Floodgate, téléchargés depuis le site officiel GeyserMC.
public static class Bedrock
{
    public const int DefaultPort = 19132;
    private const string Host = "https://download.geysermc.org";
    private const string ConfigPath = "/plugins/Geyser-Spigot/config.yml";

    public static readonly (string Project, string PluginName)[] Components = { ("geyser", "Geyser-Spigot"), ("floodgate", "floodgate") };

    // Rien n'est utilisé sans avoir été validé (projet, version, nom du fichier, empreinte).
    public static GeyserBuild ParseBuild(string json, string project)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            string id = root.GetProperty("project_id").GetString() ?? "";
            string version = root.GetProperty("version").GetString() ?? "";
            int build = root.GetProperty("build").GetInt32();
            JsonElement spigot = root.GetProperty("downloads").GetProperty("spigot");
            string name = spigot.GetProperty("name").GetString() ?? "";
            string sha = spigot.GetProperty("sha256").GetString() ?? "";
            if (id == project && build > 0 && Regex.IsMatch(version, @"^[0-9A-Za-z.+_-]{1,32}$")
                && Regex.IsMatch(name, @"^[A-Za-z0-9_.-]{1,64}\.jar$") && Regex.IsMatch(sha, "^[0-9a-fA-F]{64}$"))
                return new GeyserBuild(project, version, build, name, sha.ToLowerInvariant());
        }
        catch (Exception ex) when (ex is JsonException || ex is KeyNotFoundException || ex is InvalidOperationException || ex is FormatException) { }
        throw new InvalidDataException("Le service GeyserMC n'a pas fourni de build Spigot/Paper valide pour " + project + ".");
    }

    public static async Task<string> InstallAsync(Remote remote, ServerInfo info, string project, string pluginName)
    {
        if (info.Loader != "paper") throw new InvalidOperationException("Geyser et Floodgate ne fonctionnent que sur un serveur Paper/Spigot.");
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("ServerHomeMobile/1.1");
        GeyserBuild build = ParseBuild(await http.GetStringAsync(Host + "/v2/projects/" + project + "/versions/latest/builds/latest"), project);
        string url = Host + "/v2/projects/" + project + "/versions/" + build.Version + "/builds/" + build.Build + "/downloads/spigot";

        string dir = info.Directory + "/plugins";
        string dest = dir + "/" + build.FileName;
        string tmp = dest + ".part";
        string script = "mkdir -p -- " + Sh.Q(dir) + " && [ ! -e " + Sh.Q(dest) + " ] || { echo 'Déjà installé.' >&2; exit 1; }; "
            + "command -v curl >/dev/null 2>&1 || { echo 'curl est requis sur le serveur.' >&2; exit 1; }; "
            + "curl -fsSL --proto '=https' --max-time 240 -o " + Sh.Q(tmp) + " " + Sh.Q(url) + " || { rm -f -- " + Sh.Q(tmp) + "; echo 'Téléchargement impossible.' >&2; exit 1; }; "
            + "[ \"$(sha256sum -- " + Sh.Q(tmp) + " | cut -d ' ' -f1)\" = " + Sh.Q(build.Sha256) + " ] || { rm -f -- " + Sh.Q(tmp) + "; echo 'Somme de contrôle invalide.' >&2; exit 1; }; "
            + "mv -- " + Sh.Q(tmp) + " " + Sh.Q(dest) + " && echo OK";
        await Task.Run(() => remote.Run(script, TimeSpan.FromMinutes(5)));
        return pluginName + " " + build.Version;
    }

    // Remplace la valeur de « auth-type » en gardant commentaires et mise en forme ; null si la clé est absente.
    public static string? WithFloodgateAuth(string yaml)
        => AuthLine.IsMatch(yaml) ? AuthLine.Replace(yaml, "${pre}floodgate", 1) : null;

    private static readonly Regex AuthLine = new(@"(?m)^(?<pre>[ \t]*auth-type[ \t]*:[ \t]*)(?:""[^""\r\n]*""|'[^'\r\n]*'|[^\s#]+)", RegexOptions.CultureInvariant);

    public static string? ReadAuthType(string yaml)
    {
        Match match = Regex.Match(yaml, @"(?m)^[ \t]*auth-type[ \t]*:[ \t]*(?:""(?<v>[^""\r\n]*)""|'(?<v>[^'\r\n]*)'|(?<v>[^\s#]+))", RegexOptions.CultureInvariant);
        return match.Success ? match.Groups["v"].Value : null;
    }

    // Port UDP Bedrock de la section « bedrock: » (19132 par défaut).
    public static int ReadBedrockPort(string yaml)
    {
        Match section = Regex.Match(yaml, @"(?m)^bedrock[ \t]*:[ \t]*(?:#[^\r\n]*)?\r?\n(?<body>(?:(?:[ \t]+[^\r\n]*)?\r?\n?)*)", RegexOptions.CultureInvariant);
        if (!section.Success) return DefaultPort;
        Match port = Regex.Match(section.Groups["body"].Value, @"(?m)^[ \t]+port[ \t]*:[ \t]*(?<p>\d{1,5})\b", RegexOptions.CultureInvariant);
        return port.Success && int.TryParse(port.Groups["p"].Value, out int value) && value >= 1 && value <= 65535 ? value : DefaultPort;
    }

    public static BedrockState Inspect(Remote remote, string directory)
    {
        var state = new BedrockState();
        string plugins = remote.Run("cd -- " + Sh.Q(directory + "/plugins") + " 2>/dev/null && ls -1 -- *.jar 2>/dev/null; true").ToLowerInvariant();
        state.Geyser = plugins.Contains("geyser");
        state.Floodgate = plugins.Contains("floodgate");
        string config = directory + ConfigPath;
        if (remote.Exists(config))
        {
            state.GeyserConfigFound = true;
            string text = remote.ReadText(config);
            state.AuthType = ReadAuthType(text);
            state.Port = ReadBedrockPort(text);
        }
        return state;
    }

    // Retourne true si le fichier a été modifié, false s'il utilisait déjà Floodgate. Sauvegarde .serverhome-bak conservée.
    public static bool UseFloodgateAuth(Remote remote, string directory)
    {
        string path = directory + ConfigPath;
        if (!remote.Exists(path))
            throw new FileNotFoundException("Geyser n'a pas encore créé sa configuration. Démarrez le serveur une fois avec Geyser installé, arrêtez-le, puis réessayez.");
        string text = remote.ReadText(path);
        string? updated = WithFloodgateAuth(text) ?? throw new InvalidDataException("Le paramètre auth-type est introuvable dans la configuration de Geyser ; rien n'a été modifié.");
        if (updated == text) return false;
        string tmp = path + ".serverhome-tmp";
        remote.Run("cp -n -- " + Sh.Q(path) + " " + Sh.Q(path + ".serverhome-bak"));
        remote.WriteText(tmp, updated);
        remote.Run("mv -f -- " + Sh.Q(tmp) + " " + Sh.Q(path));
        return true;
    }
}
