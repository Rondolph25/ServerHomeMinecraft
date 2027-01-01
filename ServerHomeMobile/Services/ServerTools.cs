using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ServerHomeMobile.Services;

public sealed record ModFile(string Name, long Size);

public sealed record RecommendedExtension(string Slug, string Name, string Description, bool PluginsOnly, bool ModsOnly);

public sealed record ServerInfo(string Name, string Directory, string Kind, string Loader, string? MinecraftVersion);

// Opérations sur un serveur : liste, réglages, mods/plugins, cœurs, joueurs, création.
public sealed class ServerTools
{
    private readonly Remote remote;
    public string Directory { get; }

    public ServerTools(Remote remote, string directory) { this.remote = remote; Directory = directory; }

    private string P(string relative) => Directory + "/" + relative;

    public static List<string> ListServers(Remote remote)
    {
        string output = remote.Run("mkdir -p -- " + Sh.Q(remote.ServersRoot) + " && cd -- " + Sh.Q(remote.ServersRoot) + " && for d in */; do [ -d \"$d\" ] && printf '%s\\n' \"${d%/}\"; done; true");
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s.Length > 0).OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static bool IsValidServerName(string name) => Regex.IsMatch(name, @"^[A-Za-z0-9][A-Za-z0-9 ._-]{0,63}$") && !name.Contains("..");

    public ServerInfo Detect()
    {
        string script = "cd -- " + Sh.Q(Directory) + " || exit 1; "
            + "loader=unknown; "
            + "if [ -d libraries/net/neoforged/neoforge ] || [ -d libraries/net/neoforged/forge ]; then loader=neoforge; "
            + "elif [ -d libraries/net/minecraftforge/forge ]; then loader=forge; "
            + "elif [ -d libraries/net/fabricmc/fabric-loader ]; then loader=fabric; "
            + "elif [ -d libraries/org/quiltmc/quilt-loader ]; then loader=quilt; "
            + "elif ls paper*.jar >/dev/null 2>&1 || [ -f config/paper-global.yml ] || [ -d plugins ]; then loader=paper; "
            + "elif [ -f server.jar ]; then loader=vanilla; fi; "
            + "kind=none; [ -d plugins ] && kind=plugins; [ -d mods ] && kind=mods; "
            + "ver=; [ -f logs/latest.log ] && ver=$(grep -m1 -o 'Starting minecraft server version [^ ]*' logs/latest.log | awk '{print $5}'); "
            + "printf '%s|%s|%s' \"$loader\" \"$kind\" \"$ver\"";
        string[] parts = remote.Run(script).Split('|');
        string name = Directory.Substring(Directory.LastIndexOf('/') + 1);
        string ver = parts.Length > 2 ? parts[2].Trim() : "";
        return new ServerInfo(name, Directory, parts.Length > 1 ? parts[1] : "none", parts[0], ver.Length == 0 ? null : ver);
    }

    // ---------- Registre du type de serveur (même fichier que le logiciel Windows) ----------

    public static string EncodeName(string name)
    {
        var sb = new StringBuilder();
        foreach (byte b in Encoding.UTF8.GetBytes(name))
        {
            char c = (char)b;
            if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-' || c == '_') sb.Append(c);
            else sb.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }

    private static string RecordPath(Remote remote, string name) => remote.Home + "/ServerHomeData/servers/" + EncodeName(name) + ".json";

    public static JsonElement? ReadRecord(Remote remote, string name)
    {
        string path = RecordPath(remote, name);
        if (!remote.Exists(path)) return null;
        try { return JsonDocument.Parse(remote.ReadText(path)).RootElement.Clone(); }
        catch (JsonException) { return null; }
    }

    public static void WriteRecord(Remote remote, string name, string type, string? minecraftVersion)
    {
        remote.Run("mkdir -p -- " + Sh.Q(remote.Home + "/ServerHomeData/servers"));
        var record = new Dictionary<string, object?> { ["schema"] = 1, ["serverName"] = name, ["type"] = type, ["updatedUtc"] = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture) };
        if (minecraftVersion != null) record["minecraftVersion"] = minecraftVersion;
        remote.WriteText(RecordPath(remote, name), JsonSerializer.Serialize(record));
    }

    // ---------- Réglages (server.properties) ----------

    public List<KeyValuePair<string, string>> ReadProperties()
    {
        var list = new List<KeyValuePair<string, string>>();
        string path = P("server.properties");
        if (!remote.Exists(path)) return list;
        foreach (string line in remote.ReadText(path).Split('\n'))
        {
            string l = line.TrimEnd('\r');
            if (l.Length == 0 || l.StartsWith('#')) continue;
            int eq = l.IndexOf('=');
            if (eq <= 0) continue;
            list.Add(new KeyValuePair<string, string>(l.Substring(0, eq), l.Substring(eq + 1)));
        }
        return list;
    }

    public void WriteProperties(Dictionary<string, string> changes)
    {
        string path = P("server.properties");
        string text = remote.Exists(path) ? remote.ReadText(path) : "";
        var lines = text.Replace("\r\n", "\n").Split('\n').ToList();
        foreach (var change in changes)
        {
            if (change.Key.IndexOfAny(new[] { '=', '\n', '\r' }) >= 0 || change.Value.IndexOfAny(new[] { '\n', '\r' }) >= 0) throw new ArgumentException("Valeur de réglage invalide.");
            int index = lines.FindIndex(l => l.StartsWith(change.Key + "=", StringComparison.Ordinal));
            string entry = change.Key + "=" + change.Value;
            if (index >= 0) lines[index] = entry; else lines.Insert(Math.Max(lines.Count - (lines.Count > 0 && lines[^1].Length == 0 ? 1 : 0), 0), entry);
        }
        remote.WriteText(path, string.Join("\n", lines));
    }

    // ---------- Mémoire (user_jvm_args.txt) ----------

    public (int? Xms, int? Xmx) ReadMemoryMb()
    {
        string path = P("user_jvm_args.txt");
        if (!remote.Exists(path)) return (null, null);
        string text = remote.ReadText(path);
        return (ParseMemory(text, "Xms"), ParseMemory(text, "Xmx"));
    }

    private static int? ParseMemory(string text, string option)
    {
        Match m = Regex.Match(text, @"(?m)^\s*-" + option + @"(\d+)([MmGg])\s*$");
        if (!m.Success) return null;
        int value = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        return char.ToUpperInvariant(m.Groups[2].Value[0]) == 'G' ? value * 1024 : value;
    }

    public long TotalRamMb() => long.Parse(remote.Run("awk '/MemTotal/ {printf \"%d\", $2/1024}' /proc/meminfo").Trim(), CultureInfo.InvariantCulture);

    public void WriteMemoryMb(int xmsMb, int xmxMb)
    {
        if (xmxMb < 512 || xmsMb < 256 || xmsMb > xmxMb) throw new ArgumentException("Mémoire invalide.");
        string path = P("user_jvm_args.txt");
        string text = remote.Exists(path) ? remote.ReadText(path) : "";
        var lines = text.Replace("\r\n", "\n").Split('\n').Where(l => !Regex.IsMatch(l, @"^\s*-Xm[sx]\d")).ToList();
        lines.RemoveAll(l => l.Length == 0);
        lines.Insert(0, "-Xmx" + xmxMb + "M");
        lines.Insert(0, "-Xms" + xmsMb + "M");
        remote.WriteText(path, string.Join("\n", lines) + "\n");
    }

    // ---------- Cœurs processeur ----------

    public int CoreCount() => int.Parse(remote.Run("nproc").Trim(), CultureInfo.InvariantCulture);

    public string? ReadCpus()
    {
        string path = P(".serverhome-cpus");
        if (!remote.Exists(path)) return null;
        string line = remote.ReadText(path).Split('\n')[0].Trim();
        return line.Length == 0 ? null : line;
    }

    public void WriteCpus(string? cpus)
    {
        string path = P(".serverhome-cpus");
        if (string.IsNullOrEmpty(cpus)) { remote.Run("rm -f -- " + Sh.Q(path)); return; }
        if (!Regex.IsMatch(cpus, @"^[0-9]+([,-][0-9]+)*$")) throw new ArgumentException("Liste de cœurs invalide.");
        remote.WriteText(path, cpus + "\n");
    }

    // ---------- Mods et plugins ----------

    public List<ModFile> ListMods(string kind)
    {
        if (kind != "mods" && kind != "plugins") return new List<ModFile>();
        string output = remote.Run("cd -- " + Sh.Q(Directory + "/" + kind) + " 2>/dev/null && for f in *.jar; do [ -f \"$f\" ] && printf '%s|%s\\n' \"$(stat -c %s -- \"$f\")\" \"$f\"; done; true");
        var list = new List<ModFile>();
        foreach (string line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            int bar = line.IndexOf('|');
            if (bar > 0 && long.TryParse(line.Substring(0, bar), out long size)) list.Add(new ModFile(line.Substring(bar + 1).TrimEnd('\r'), size));
        }
        return list.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public void DeleteMod(string kind, string fileName)
    {
        if ((kind != "mods" && kind != "plugins") || fileName.Contains('/') || fileName.Contains("..") || !fileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Fichier invalide.");
        remote.Run("rm -f -- " + Sh.Q(Directory + "/" + kind + "/" + fileName));
    }

    public static readonly RecommendedExtension[] Recommended =
    {
        new RecommendedExtension("chunky", "Chunky", "Pré-génération du monde", false, false),
        new RecommendedExtension("worldedit", "WorldEdit", "Édition du monde", false, false),
        new RecommendedExtension("spark", "spark", "Profilage des performances", false, false),
        new RecommendedExtension("dimthread", "DimThread", "Une dimension par cœur (mods)", false, true),
        new RecommendedExtension("coreprotect", "CoreProtect", "Journal et restauration des blocs", true, false),
        new RecommendedExtension("grimac", "GrimAC", "Anti-triche serveur", true, false),
    };

    private static string[] LoadersFor(string loader) => loader switch
    {
        "paper" => new[] { "paper", "spigot", "bukkit" },
        "fabric" => new[] { "fabric" },
        "forge" => new[] { "forge" },
        "neoforge" => new[] { "neoforge" },
        "quilt" => new[] { "quilt", "fabric" },
        _ => throw new InvalidOperationException("Ce type de serveur ne prend pas en charge les mods ou plugins. Lancez une fois le serveur, puis réessayez.")
    };

    // Télécharge depuis Modrinth directement sur le serveur distant, vérifie le SHA-512, puis installe atomiquement.
    public async Task<string> InstallExtensionAsync(RecommendedExtension extension, ServerInfo info)
    {
        if (info.MinecraftVersion == null) throw new InvalidOperationException("Version de Minecraft inconnue : lancez le serveur une fois, puis réessayez.");
        string[] loaders = LoadersFor(info.Loader);
        string kind = info.Loader == "paper" ? "plugins" : "mods";
        if (extension.ModsOnly && kind != "mods") throw new InvalidOperationException(extension.Name + " est réservé aux serveurs avec mods.");
        if (extension.PluginsOnly && kind != "plugins") throw new InvalidOperationException(extension.Name + " est réservé aux serveurs de plugins.");

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("ServerHomeMobile/1.0");
        string url = "https://api.modrinth.com/v2/project/" + Uri.EscapeDataString(extension.Slug) + "/version?loaders=" + Uri.EscapeDataString(JsonSerializer.Serialize(loaders))
            + "&game_versions=" + Uri.EscapeDataString(JsonSerializer.Serialize(new[] { info.MinecraftVersion }));
        using JsonDocument doc = JsonDocument.Parse(await http.GetStringAsync(url));
        foreach (JsonElement version in doc.RootElement.EnumerateArray())
        {
            if (version.GetProperty("version_type").GetString() != "release") continue;
            bool needsDependency = version.GetProperty("dependencies").EnumerateArray().Any(d => d.GetProperty("dependency_type").GetString() == "required");
            if (needsDependency) continue;
            JsonElement file = version.GetProperty("files").EnumerateArray().FirstOrDefault(f => f.GetProperty("primary").GetBoolean());
            if (file.ValueKind != JsonValueKind.Object) file = version.GetProperty("files")[0];
            string fileName = file.GetProperty("filename").GetString() ?? "";
            string download = file.GetProperty("url").GetString() ?? "";
            string sha512 = file.GetProperty("hashes").GetProperty("sha512").GetString() ?? "";
            var uri = new Uri(download);
            if (uri.Scheme != Uri.UriSchemeHttps || uri.Host != "cdn.modrinth.com") throw new InvalidOperationException("Origine de téléchargement inattendue.");
            if (!Regex.IsMatch(fileName, @"^[A-Za-z0-9][A-Za-z0-9._+\-]*\.jar$") || !Regex.IsMatch(sha512, "^[0-9a-f]{128}$")) throw new InvalidOperationException("Fichier Modrinth invalide.");

            string dest = Directory + "/" + kind + "/" + fileName;
            string tmp = dest + ".part";
            string script = "mkdir -p -- " + Sh.Q(Directory + "/" + kind) + " && [ ! -e " + Sh.Q(dest) + " ] || { echo 'Déjà installé.' >&2; exit 1; }; "
                + "command -v curl >/dev/null 2>&1 || { echo 'curl est requis sur le serveur.' >&2; exit 1; }; "
                + "curl -fsSL --max-time 240 -o " + Sh.Q(tmp) + " " + Sh.Q(download) + " || { rm -f -- " + Sh.Q(tmp) + "; echo 'Téléchargement impossible.' >&2; exit 1; }; "
                + "[ \"$(sha512sum -- " + Sh.Q(tmp) + " | cut -d ' ' -f1)\" = " + Sh.Q(sha512) + " ] || { rm -f -- " + Sh.Q(tmp) + "; echo 'Somme de contrôle invalide.' >&2; exit 1; }; "
                + "mv -- " + Sh.Q(tmp) + " " + Sh.Q(dest) + " && echo OK";
            await Task.Run(() => remote.Run(script, TimeSpan.FromMinutes(5)));
            return fileName;
        }
        throw new InvalidOperationException("Aucune version compatible sans dépendance pour " + info.Loader + " " + info.MinecraftVersion + ".");
    }

    // ---------- Joueurs ----------

    public static readonly Regex PlayerName = new Regex(@"^[A-Za-z0-9_.]{1,32}$", RegexOptions.Compiled);

    public string ReadLog(int lines)
    {
        return remote.Run("tail -n " + lines.ToString(CultureInfo.InvariantCulture) + " -- " + Sh.Q(Directory + "/logs/latest.log") + " 2>/dev/null; true");
    }

    public List<string> ReadList(string fileName)
    {
        string path = P(fileName);
        var names = new List<string>();
        if (!remote.Exists(path)) return names;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(remote.ReadText(path));
            foreach (JsonElement e in doc.RootElement.EnumerateArray())
                if (e.TryGetProperty("name", out JsonElement n) && n.GetString() is string s) names.Add(s);
        }
        catch (JsonException) { }
        return names;
    }

    // ---------- Fiche joueur ----------

    public PlayerSheet LoadPlayer(string player)
    {
        string uuid = "";
        string cache = P("usercache.json");
        if (remote.Exists(cache))
        {
            using JsonDocument doc = JsonDocument.Parse(remote.ReadText(cache));
            foreach (JsonElement e in doc.RootElement.EnumerateArray())
                if (string.Equals(e.GetProperty("name").GetString(), player, StringComparison.OrdinalIgnoreCase)) { uuid = e.GetProperty("uuid").GetString() ?? ""; break; }
        }
        if (!Regex.IsMatch(uuid, "^[0-9a-fA-F-]{32,36}$")) throw new InvalidOperationException("Joueur inconnu : il ne s'est jamais connecté à ce serveur.");
        string level = ReadProperties().FirstOrDefault(p => p.Key == "level-name").Value ?? "world";
        if (level.Contains('/') || level.Contains("..")) throw new InvalidOperationException("Nom de monde invalide.");
        string path = Directory + "/" + level + "/playerdata/" + uuid + ".dat";
        if (!remote.Exists(path)) throw new InvalidOperationException("Aucune donnée enregistrée pour ce joueur.");
        return PlayerSheet.Parse(player, uuid, Nbt.ReadGzipCompound(remote.ReadBytes(path)));
    }

    // ---------- Anti-triche : lignes suspectes du journal ----------
    public List<string> ReadAntiCheatEvents(int max)
    {
        string output = remote.Run("cd -- " + Sh.Q(Directory) + " && grep -hiE 'grim|flag|cheat|violation|kicked for|moved too quickly|fly' logs/latest.log 2>/dev/null | tail -n " + max.ToString(CultureInfo.InvariantCulture) + "; true");
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')).ToList();
    }

    // ---------- Création d'un serveur Paper ----------

    public static async Task<List<string>> PaperVersionsAsync()
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("ServerHomeMobile/1.0");
        using JsonDocument doc = JsonDocument.Parse(await http.GetStringAsync("https://fill.papermc.io/v3/projects/paper"));
        var versions = new List<string>();
        foreach (JsonProperty group in doc.RootElement.GetProperty("versions").EnumerateObject())
            foreach (JsonElement v in group.Value.EnumerateArray()) versions.Add(v.GetString() ?? "");
        return versions.Where(v => v.Length > 0 && Regex.IsMatch(v, @"^\d+\.\d+(\.\d+)?$")).Take(12).ToList();
    }

    public static async Task CreatePaperServerAsync(Remote remote, string name, string version, int ramGb)
    {
        if (!IsValidServerName(name)) throw new ArgumentException("Nom de serveur invalide (lettres, chiffres, espace, . _ -).");
        if (!Regex.IsMatch(version, @"^\d+\.\d+(\.\d+)?$")) throw new ArgumentException("Version invalide.");
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("ServerHomeMobile/1.0");
        using JsonDocument doc = JsonDocument.Parse(await http.GetStringAsync("https://fill.papermc.io/v3/projects/paper/versions/" + Uri.EscapeDataString(version) + "/builds"));
        string? url = null; string sha256 = "";
        foreach (JsonElement build in doc.RootElement.EnumerateArray())
        {
            if (build.TryGetProperty("channel", out JsonElement ch) && ch.GetString() != "STABLE") continue;
            JsonElement d = build.GetProperty("downloads").GetProperty("server:default");
            url = d.GetProperty("url").GetString();
            sha256 = d.GetProperty("checksums").GetProperty("sha256").GetString() ?? "";
            break;
        }
        if (url == null) throw new InvalidOperationException("Aucune build stable de Paper pour " + version + ".");
        var uri = new Uri(url);
        if (uri.Scheme != Uri.UriSchemeHttps || !uri.Host.EndsWith("papermc.io", StringComparison.OrdinalIgnoreCase) || !Regex.IsMatch(sha256, "^[0-9a-f]{64}$")) throw new InvalidOperationException("Téléchargement Paper invalide.");

        string dir = remote.ServersRoot + "/" + name;
        const string launcher = "#!/bin/bash\ncd -- \"$(dirname -- \"$0\")\"\nJVM_ARGS=()\nif [ -f user_jvm_args.txt ]; then\n  while IFS= read -r arg || [ -n \"$arg\" ]; do\n    [ -z \"$arg\" ] && continue\n    case \"$arg\" in '#'*) continue ;; esac\n    JVM_ARGS+=(\"$arg\")\n  done < user_jvm_args.txt\nfi\nexec java \"${JVM_ARGS[@]}\" -jar server.jar nogui\n";
        string script = "[ ! -e " + Sh.Q(dir) + " ] || { echo 'Un serveur porte déjà ce nom.' >&2; exit 1; }; "
            + "command -v curl >/dev/null 2>&1 || { echo 'curl est requis sur le serveur.' >&2; exit 1; }; "
            + "mkdir -p -- " + Sh.Q(dir) + " && cd -- " + Sh.Q(dir) + " || exit 1; "
            + "curl -fsSL --max-time 300 -o server.jar.part " + Sh.Q(url) + " || { cd / && rm -rf -- " + Sh.Q(dir) + "; echo 'Téléchargement impossible.' >&2; exit 1; }; "
            + "[ \"$(sha256sum -- server.jar.part | cut -d ' ' -f1)\" = " + Sh.Q(sha256) + " ] || { cd / && rm -rf -- " + Sh.Q(dir) + "; echo 'Somme de contrôle invalide.' >&2; exit 1; }; "
            + "{ mv -- server.jar.part server.jar && printf '%s' " + Sh.Q(launcher) + " > start.sh && chmod +x start.sh && "
            + "printf '%s\\n' '-Xms1G' '-Xmx" + ramGb.ToString(CultureInfo.InvariantCulture) + "G' > user_jvm_args.txt && printf '%s\\n' 'eula=true' > eula.txt; } "
            + "|| { cd / && rm -rf -- " + Sh.Q(dir) + "; echo 'Création du serveur impossible.' >&2; exit 1; }; echo OK";
        string result = await Task.Run(() => remote.Run(script, TimeSpan.FromMinutes(6)));
        if (!result.Contains("OK")) throw new RemoteException("Création du serveur non confirmée.");
        await Task.Run(() => WriteRecord(remote, name, "plugins", version));
    }

    public bool JavaInstalled() => remote.Run("command -v java >/dev/null 2>&1 && echo YES || echo NO").Trim() == "YES";

    public static void InstallJava(Remote remote) => remote.RunSudo("export DEBIAN_FRONTEND=noninteractive; apt-get update -qq && apt-get install -y -qq openjdk-21-jre-headless");
}
