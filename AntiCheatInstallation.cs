using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Renci.SshNet;

namespace ProjetInfo
{
    internal static class AntiCheatInstallation
    {
        private const int MaxJarBytes = 16 * 1024 * 1024;
        private static byte[] Read(Stream stream, int maximum)
        {
            using (var output = new MemoryStream())
            {
                var buffer = new byte[8192]; int count;
                while ((count = stream.Read(buffer, 0, buffer.Length)) > 0)
                { if (output.Length + count > maximum) throw new InvalidDataException(AppLanguage.Text("Collector installation file exceeds its size limit.", "Fichier d’installation du collecteur trop volumineux.")); output.Write(buffer, 0, count); }
                return output.ToArray();
            }
        }
        private static string Metadata(ZipArchive archive, string path)
        {
            var entry = archive.GetEntry(path);
            if (entry == null) throw new InvalidDataException(AppLanguage.Text("Collector metadata is missing: ", "Métadonnées du collecteur absentes : ") + path);
            using (var stream = entry.Open()) return new UTF8Encoding(false, true).GetString(Read(stream, 128 * 1024));
        }
        // NeoForge 1.20.2-1.20.4 reads META-INF/mods.toml; neoforge.mods.toml was introduced with 1.20.5.
        private static string NeoForgeMetadata(ZipArchive archive)
        {
            return Metadata(archive, archive.GetEntry("META-INF/neoforge.mods.toml") != null ? "META-INF/neoforge.mods.toml" : "META-INF/mods.toml");
        }
        internal sealed class CollectorInfo
        {
            internal string Loader;
            internal string Minecraft;
            internal string[] Versions;
        }
        internal static string Loader(byte[] jar) { return Inspect(jar).Loader; }
        internal static CollectorInfo Inspect(byte[] jar)
        {
            using (var stream = new MemoryStream(jar, false))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
            {
                string marker = Metadata(zip, "serverhome-collector.properties");
                var entries = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (string line in marker.Split('\n'))
                {
                    string value = line.Trim(); if (value.Length == 0 || value.StartsWith("#", StringComparison.Ordinal)) continue;
                    int equal = value.IndexOf('=');
                    if (equal <= 0 || entries.ContainsKey(value.Substring(0, equal))) throw new InvalidDataException(AppLanguage.Text("Invalid collector metadata.", "Métadonnées du collecteur invalides."));
                    entries.Add(value.Substring(0, equal), value.Substring(equal + 1));
                }
                string schema, minecraft, loader;
                if (!entries.TryGetValue("schema", out schema) || schema != "1" || !entries.TryGetValue("minecraft", out minecraft)
                    || !ValidVersion(minecraft) || !entries.TryGetValue("loader", out loader))
                    throw new InvalidDataException(AppLanguage.Text("Invalid ServerHome schema 1 collector or Minecraft version.", "Collecteur ServerHome de schéma 1 ou version Minecraft invalide."));
                string supported;
                string[] versions = entries.TryGetValue("minecraftVersions", out supported) ? supported.Split(',') : new[] { minecraft };
                if (versions.Length == 0 || versions.Length > 128 || versions.Any(v => !ValidVersion(v))
                    || versions.Distinct(StringComparer.Ordinal).Count() != versions.Length || !versions.Contains(minecraft, StringComparer.Ordinal))
                    throw new InvalidDataException(AppLanguage.Text("Invalid exact collector compatibility list.", "Liste de compatibilité exacte du collecteur invalide."));
                string metadata;
                switch (loader)
                {
                    case "paper": metadata = Metadata(zip, "plugin.yml"); break;
                    case "fabric": metadata = Metadata(zip, "fabric.mod.json"); break;
                    case "forge":
                        string mappings;
                        if (!entries.TryGetValue("productionMappings", out mappings) || mappings != "verified")
                            throw new InvalidDataException(AppLanguage.Text("This Forge collector has not been qualified for production mappings. Installation is blocked to protect server startup.", "Ce collecteur Forge n’a pas été qualifié avec les mappings de production. Installation bloquée pour protéger le démarrage du serveur."));
                        metadata = IsLegacyMinecraft(minecraft) ? Metadata(zip, "mcmod.info") : Metadata(zip, "META-INF/mods.toml");
                        break;
                    case "neoforge": metadata = NeoForgeMetadata(zip); break;
                    default: throw new InvalidDataException(AppLanguage.Text("Unsupported collector loader.", "Chargeur du collecteur non pris en charge."));
                }
                if (metadata.IndexOf("serverhome", StringComparison.OrdinalIgnoreCase) < 0) throw new InvalidDataException(AppLanguage.Text("Not a ServerHome collector.", "Ce fichier n’est pas un collecteur ServerHome."));
                return new CollectorInfo { Loader = loader, Minecraft = minecraft, Versions = versions };
            }
        }
        private static bool ValidVersion(string value)
        {
            Version version;
            return value != null && Regex.IsMatch(value, @"\A\d{1,3}\.\d{1,2}(?:\.\d{1,2})?\z")
                && Version.TryParse(value, out version) && version >= new Version(1, 6, 4);
        }
        // Forge avant 1.13 (FML 1.6.4 à 1.12.2) : métadonnées mcmod.info, pas de mods.toml ni de ModLauncher.
        internal static bool IsLegacyMinecraft(string minecraft)
        {
            Version version;
            return minecraft != null && Version.TryParse(minecraft, out version) && version < new Version(1, 13);
        }
        internal static void ValidateRuntime(string log, string loader) { ValidateRuntimeForVersions(log, loader, new[] { "1.21.1" }); }
        internal static string ValidateRuntimeForVersions(string log, string loader, string[] versions)
        {
            var starts = Regex.Matches(log, @"(?im)^.*?\bStarting minecraft server version\s+(?<version>\d+\.\d+(?:\.\d+)?)\s*$");
            if (starts.Count == 0)
            {
                // Démarrage interrompu pendant le chargement des mods (crash, dépendance manquante) : la ligne « Starting minecraft server »
                // n'existe pas encore, mais le chargeur annonce la version Minecraft. latest.log ne couvre qu'un seul lancement.
                Match early = Regex.Match(log, @"(?im)^.*?(?:\bmod loading, version\s+[^,\r\n]+,\s+for MC\s+(?<version>\d+\.\d+(?:\.\d+)?)\b|\bForge Mod Loader version\s+\S+\s+for Minecraft\s+(?<version>\d+\.\d+(?:\.\d+)?)\b|--fml\.mcVersion,\s*(?<version>\d+\.\d+(?:\.\d+)?)\b|\bLoading Minecraft\s+(?<version>\d+\.\d+(?:\.\d+)?)\s+with Fabric Loader\b)");
                if (early.Success && versions.Contains(early.Groups["version"].Value, StringComparer.Ordinal))
                {
                    string earlyMinecraft = early.Groups["version"].Value;
                    bool earlyCompatible = loader == "fabric" ? true
                        : loader == "neoforge" ? Regex.IsMatch(log, @"\b(?:NeoForge|net\.neoforged)\b")
                        : loader == "forge" && Regex.IsMatch(log, @"\b(?:MinecraftForge|net\.minecraftforge|Forge mod loading|Forge Mod Loader|cpw\.mods\.fml)\b") && (!Regex.IsMatch(log, @"\b(?:NeoForge|net\.neoforged)\b") || IsLegacyForgeFamily(log));
                    if (earlyCompatible) return earlyMinecraft;
                }
            }
            if (starts.Count == 0 || !versions.Contains(starts[starts.Count - 1].Groups["version"].Value, StringComparer.Ordinal))
                throw new InvalidOperationException(AppLanguage.Text("The latest startup does not match the collector's exact Minecraft versions. Start the server once, then stop it before installing.", "Le dernier démarrage ne correspond pas aux versions Minecraft exactes du collecteur. Démarrez une fois le serveur puis arrêtez-le avant installation."));
            string minecraft = starts[starts.Count - 1].Groups["version"].Value;
            int begin = starts.Count > 1 ? starts[starts.Count - 2].Index + starts[starts.Count - 2].Length : 0;
            string session = log.Substring(begin);
            var stops = Regex.Matches(log.Substring(begin, starts[starts.Count - 1].Index - begin), @"(?im)^.*?\bStopping server\b.*$");
            if (stops.Count > 0) session = log.Substring(begin + stops[stops.Count - 1].Index + stops[stops.Count - 1].Length);
            bool compatible = loader == "paper" ? Regex.IsMatch(session, @"\b(?:This server is running|Running)\s+(?:Paper|Spigot|Purpur|Folia)\b")
                : loader == "fabric" ? Regex.IsMatch(session, @"\bLoading Minecraft\s+" + Regex.Escape(minecraft) + @"\s+with Fabric Loader\b")
                : loader == "neoforge" ? Regex.IsMatch(session, @"\b(?:NeoForge|net\.neoforged)\b")
                : Regex.IsMatch(session, @"\b(?:MinecraftForge|net\.minecraftforge|Forge mod loading|Forge Mod Loader|cpw\.mods\.fml)\b") && (!Regex.IsMatch(session, @"\b(?:NeoForge|net\.neoforged)\b") || IsLegacyForgeFamily(session));
            if (!compatible) throw new InvalidOperationException(AppLanguage.Text("Collector loader was not confirmed in the latest server startup. Do not install a mismatched mod or plugin.", "Le chargeur du collecteur n’a pas été confirmé au dernier démarrage. N’installez pas de mod ou plugin incompatible."));
            return minecraft;
        }
        // Forge 47.x (Minecraft 1.20.1) et NeoForge 1.20.1 (47.1.x) partagent paquets, noms de production et mod « forge » : même collecteur.
        private static bool IsLegacyForgeFamily(string text)
        {
            return Regex.IsMatch(text, @"(?:Forge mod loading, version|--fml\.forgeVersion,?)\s+47\.");
        }
        private static string CanonicalLoader(string loader) { return loader == "spigot" || loader == "purpur" || loader == "folia" ? "paper" : loader; }
        private static string MissingCompatibility(string loader, string minecraft)
        {
            return AppLanguage.Text("No verified bundled collector for ", "Aucun collecteur fourni vérifié pour ") + loader + " / Minecraft " + minecraft
                + AppLanguage.Text(". Only exact versions declared by the supplied jars are installable. No collector installed or server version changed. Saved reviews remain accessible.", ". Seules les versions exactes déclarées par les jars fournis sont installables. Aucun collecteur installé ni version du serveur modifiée. Les revues enregistrées restent accessibles.");
        }
        internal static string FindBundledCollector(string directory, string loader, string minecraft)
        {
            loader = CanonicalLoader(loader);
            if (loader == "neoforge" && minecraft == "1.20.1") loader = "forge";
            if (!ValidVersion(minecraft) || (loader != "paper" && loader != "fabric" && loader != "forge" && loader != "neoforge") || !Directory.Exists(directory)) return null;
            var matches = new List<Tuple<string, CollectorInfo>>();
            foreach (string filename in Directory.EnumerateFiles(directory, "serverhome-anticheat-*.jar"))
            {
                byte[] jar;
                using (var stream = File.OpenRead(filename)) jar = Read(stream, MaxJarBytes);
                CollectorInfo info = Inspect(jar);
                if (info.Loader == loader && info.Versions.Contains(minecraft, StringComparer.Ordinal)) matches.Add(Tuple.Create(filename, info));
            }
            return matches.OrderByDescending(item => item.Item2.Minecraft == minecraft).ThenBy(item => item.Item1, StringComparer.Ordinal).Select(item => item.Item1).FirstOrDefault();
        }
        internal static string DescribeBundledCollectors(string directory)
        {
            var output = new StringBuilder();
            output.AppendLine(AppLanguage.Text("Actual bundled builds only. Each version must be explicitly declared by a jar; a target range is not universal compatibility. Compilation/static checks do not replace in-game validation.", "Builds réellement fournis uniquement. Chaque version doit être déclarée explicitement par un jar ; une plage ciblée n’est pas une compatibilité universelle. Compilation/vérifications statiques ne remplacent pas les tests en jeu."));
            if (!Directory.Exists(directory))
            {
                output.AppendLine(AppLanguage.Text("Collector folder missing from this application distribution.", "Dossier des collecteurs absent de cette distribution."));
                return output.ToString();
            }
            int count = 0;
            foreach (string filename in Directory.EnumerateFiles(directory, "serverhome-anticheat-*.jar").OrderBy(name => name, StringComparer.Ordinal))
            {
                byte[] jar;
                using (var stream = File.OpenRead(filename)) jar = Read(stream, MaxJarBytes);
                CollectorInfo info = Inspect(jar);
                output.AppendLine(info.Loader + " | Minecraft: " + string.Join(", ", info.Versions));
                count++;
            }
            if (count == 0) output.AppendLine(AppLanguage.Text("No bundled collectors found.", "Aucun collecteur fourni trouvé."));
            return output.ToString();
        }
        internal static string BundledCompatibilityError(string loader, string minecraft)
        {
            return FindBundledCollector(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "AntiCheatCollectors"), loader, minecraft) == null ? MissingCompatibility(loader, minecraft) : null;
        }
        internal static string BundledCollector(string directory, string loader, string minecraft)
        {
            string filename = FindBundledCollector(directory, loader, minecraft);
            if (filename == null) throw new InvalidOperationException(MissingCompatibility(loader, minecraft));
            return filename;
        }
        internal static string InstallBundled(AntiCheatEndpoint endpoint)
        {
            endpoint.CheckRemoteIdentity();
            var platform = Form_Plugins.GetCommandPlatform(endpoint.Directory);
            var runtime = Form_Plugins.GetExtensionRuntime(endpoint.Directory, platform.Item1);
            string filename = FindBundledCollector(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "AntiCheatCollectors"), runtime.Item1, runtime.Item2);
            if (filename == null) return MissingCompatibility(runtime.Item1, runtime.Item2);
            Install(endpoint, filename);
            return null;
        }
        // Compare le collecteur installé au serveur réel ; le corrige (remplacement ou retrait) seulement serveur arrêté.
        internal static string VerifyInstalledCollector(AntiCheatEndpoint endpoint)
        {
            endpoint.CheckRemoteIdentity();
            var session = new RemoteServerSession(endpoint.Directory);
            bool stopped = !session.IsServerProcessRunning() && session.Status() != "MANAGED";
            string loader = null, minecraft = null;
            try
            {
                var platform = Form_Plugins.GetCommandPlatform(endpoint.Directory);
                var runtime = Form_Plugins.GetExtensionRuntime(endpoint.Directory, platform.Item1);
                loader = runtime.Item1; minecraft = string.IsNullOrWhiteSpace(runtime.Item2) ? null : runtime.Item2;
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is IOException || ex is Renci.SshNet.Common.SshException)
            { Form_connection.LogToFile("Anti-cheat collector check: runtime from startup log unavailable: " + ex.Message); }
            bool found;
            List<string> messages = CheckInstalledCollector(endpoint.Directory, loader, null, minecraft, stopped, out found);
            if (!found)
                messages.Add(AppLanguage.Text("No ServerHome anti-cheat collector is installed on this server. Use \"Install matching collector automatically\".", "Aucun collecteur anti-triche ServerHome n’est installé sur ce serveur. Utilisez « Installer automatiquement le collecteur adapté »."));
            else if (!stopped)
                messages.Add(AppLanguage.Text("The server is running: nothing was changed. Stop it, then run the check again to fix the collector.", "Le serveur est en marche : rien n’a été modifié. Arrêtez-le puis relancez la vérification pour corriger le collecteur."));
            else
                messages.Add(AppLanguage.Text("If a collector was replaced or removed, restart the server.", "Si un collecteur a été remplacé ou supprimé, redémarrez le serveur."));
            return string.Join(Environment.NewLine, messages);
        }
internal sealed class ServerRuntime
{
    internal string Loader;
    internal string LoaderVersion;
    internal string Minecraft;
    internal bool FabricApiPresent;
}

private static string MinecraftFromLoaderVersion(string loader, string loaderVersion)
{
    if (string.IsNullOrWhiteSpace(loaderVersion)) return null;
    if (loader == "forge")
    {
        Match forge = Regex.Match(loaderVersion, @"^(?<mc>\d+\.\d+(?:\.\d+)?)-");
        return forge.Success ? forge.Groups["mc"].Value : null;
    }
    if (loader == "neoforge")
    {
        Match neo = Regex.Match(loaderVersion, @"^(?<major>\d+)\.(?<minor>\d+)(?:\.|-|$)");
        if (!neo.Success) return null;
        return "1." + neo.Groups["major"].Value + (neo.Groups["minor"].Value != "0" ? "." + neo.Groups["minor"].Value : string.Empty);
    }
    return null;
}

private static string ComparableLoaderVersion(string loader, string loaderVersion)
{
    if (loader != "forge" || loaderVersion == null) return loaderVersion;
    int separator = loaderVersion.LastIndexOf('-');
    return separator >= 0 ? loaderVersion.Substring(separator + 1) : loaderVersion;
}

private static string HighestVersionDirectory(SftpClient sftp, string path, string loader)
{
    if (!sftp.Exists(path)) return null;
    string best = null;
    foreach (var entry in sftp.ListDirectory(path))
    {
        if (!entry.IsDirectory || entry.IsSymbolicLink || !Regex.IsMatch(entry.Name, @"\A\d+(?:\.\d+)*(?:-\d+(?:\.\d+)*)?(?:[-+][A-Za-z0-9.+-]+)?\z")) continue;
        try
        {
            if (best == null || Form_choix_versions.CompareModVersions(ComparableLoaderVersion(loader, entry.Name), ComparableLoaderVersion(loader, best)) > 0) best = entry.Name;
        }
        catch (InvalidDataException) { }
    }
    return best;
}

// Retrouve le chargeur réellement installé : version annoncée par le modpack, sinon bibliothèques présentes sur le serveur.
internal static ServerRuntime DetectRuntime(SftpClient sftp, string directory, string packLoader, string packLoaderVersion)
{
    string root = directory.TrimEnd('/');
    string kind = string.IsNullOrWhiteSpace(packLoader) ? null : CanonicalLoader(packLoader.Trim().ToLowerInvariant());
    if (kind != null && kind != "paper" && kind != "fabric" && kind != "forge" && kind != "neoforge") kind = null;
    if (kind == "paper") return new ServerRuntime { Loader = "paper" };
    if (kind == "neoforge" && packLoaderVersion != null && Regex.IsMatch(packLoaderVersion.Trim(), @"\A(?:1\.20\.1-)?47\."))
    {
        kind = "forge";
        packLoaderVersion = packLoaderVersion.Trim().StartsWith("1.20.1-", StringComparison.Ordinal) ? packLoaderVersion.Trim() : "1.20.1-" + packLoaderVersion.Trim();
    }
    if ((kind == "forge" || kind == "neoforge") && !string.IsNullOrWhiteSpace(packLoaderVersion))
    {
        string packMinecraft = MinecraftFromLoaderVersion(kind, packLoaderVersion);
        if (packMinecraft != null) return new ServerRuntime { Loader = kind, LoaderVersion = ComparableLoaderVersion(kind, packLoaderVersion), Minecraft = packMinecraft };
    }
    var libraries = new Dictionary<string, string>
    {
        { "forge", root + "/libraries/net/minecraftforge/forge" },
        { "neoforge", root + "/libraries/net/neoforged/neoforge" },
        { "fabric", root + "/libraries/net/fabricmc/fabric-loader" }
    };
    // NeoForge 1.20.1 (47.1.x) garde les noms et le mod « forge » : il est traité comme Forge 1.20.1, seul le dossier de bibliothèques change.
    if (!sftp.Exists(libraries["forge"]) && sftp.Exists(root + "/libraries/net/neoforged/forge")) libraries["forge"] = root + "/libraries/net/neoforged/forge";
    if (kind == "neoforge" && !sftp.Exists(libraries["neoforge"]) && sftp.Exists(root + "/libraries/net/neoforged/forge")) kind = "forge";
    if (kind == null)
    {
        var present = libraries.Where(item => sftp.Exists(item.Value)).Select(item => item.Key).ToList();
        if (present.Count != 1) return null;
        kind = present[0];
    }
    string version = HighestVersionDirectory(sftp, libraries[kind], kind);
    if (version == null) return null;
    var runtime = new ServerRuntime { Loader = kind, LoaderVersion = ComparableLoaderVersion(kind, version), Minecraft = MinecraftFromLoaderVersion(kind, version) };
    if (kind == "fabric")
    {
        runtime.Minecraft = HighestVersionDirectory(sftp, root + "/libraries/net/fabricmc/intermediary", kind);
        string mods = root + "/mods";
        runtime.FabricApiPresent = sftp.Exists(mods) && sftp.ListDirectory(mods).Any(f => f.Name.StartsWith("fabric-api", StringComparison.OrdinalIgnoreCase) && f.Name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase));
    }
    return runtime;
}

private static bool FabricRangeAllows(string version, string range)
{
    foreach (string alternative in range.Split(new[] { "||" }, StringSplitOptions.RemoveEmptyEntries))
    {
        bool all = true, any = false;
        foreach (string token in alternative.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
        {
            Match match = Regex.Match(token, @"\A(?<op>>=|<=|>|<|=|\^|~)?(?<v>\*|[0-9][0-9A-Za-z.+*-]*)\z");
            if (!match.Success) throw new FormatException(token);
            any = true;
            string op = match.Groups["op"].Value, wanted = match.Groups["v"].Value;
            if (wanted == "*") continue;
            if (wanted.IndexOfAny(new[] { 'x', 'X', '*' }) >= 0)
            {
                string prefix = Regex.Replace(wanted, @"\.?[xX*].*$", string.Empty);
                if (!(version == prefix || version.StartsWith(prefix + ".", StringComparison.Ordinal))) all = false;
                continue;
            }
            int compare = Form_choix_versions.CompareModVersions(version, wanted);
            string[] parts = wanted.Split('.');
            bool ok = op == ">=" ? compare >= 0 : op == ">" ? compare > 0 : op == "<=" ? compare <= 0 : op == "<" ? compare < 0
                : op == "^" ? compare >= 0 && version.Split('.')[0] == parts[0]
                : op == "~" ? compare >= 0 && version.Split('.').Take(2).SequenceEqual(parts.Take(2))
                : compare == 0;
            if (!ok) all = false;
        }
        if (any && all) return true;
    }
    return false;
}

// Retourne null si le collecteur est compatible avec le serveur, sinon la raison de l'incompatibilité.
internal static string IncompatibilityReason(byte[] jar, ServerRuntime runtime)
{
    if (runtime == null) return null;
    CollectorInfo info;
    try { info = Inspect(jar); }
    catch (Exception ex) { return AppLanguage.Text("unreadable collector: ", "collecteur illisible : ") + ex.Message; }
    if (runtime.Loader != null && info.Loader != runtime.Loader)
        return AppLanguage.Text("built for " + info.Loader + " but the server uses " + runtime.Loader, "conçu pour " + info.Loader + " alors que le serveur utilise " + runtime.Loader);
    if (runtime.Minecraft != null && !info.Versions.Contains(runtime.Minecraft, StringComparer.Ordinal))
        return AppLanguage.Text("built for Minecraft " + string.Join("/", info.Versions) + " but the server runs " + runtime.Minecraft, "conçu pour Minecraft " + string.Join("/", info.Versions) + " alors que le serveur est en " + runtime.Minecraft);
    try
    {
        using (var stream = new MemoryStream(jar, false))
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
        {
            if ((info.Loader == "forge" || info.Loader == "neoforge") && !(info.Loader == "forge" && IsLegacyMinecraft(info.Minecraft)))
            {
                string contents = info.Loader == "forge" ? Metadata(zip, "META-INF/mods.toml") : NeoForgeMetadata(zip);
                foreach (Match block in Regex.Matches(contents, @"(?ms)^\s*\[\[dependencies\.[^\]]+\]\]\s*(?<body>.*?)(?=^\s*\[\[|\z)"))
                {
                    string body = block.Groups["body"].Value;
                    Match id = Regex.Match(body, @"(?m)^\s*modId\s*=\s*[""'](?<id>[^""']+)[""']");
                    Match range = Regex.Match(body, @"(?m)^\s*versionRange\s*=\s*[""'](?<range>[^""']+)[""']");
                    if (!id.Success || !range.Success || !Form_choix_versions.IsModDependencyRequiredOnServer(body)) continue;
                    string modId = id.Groups["id"].Value.ToLowerInvariant(), required = range.Groups["range"].Value.Trim();
                    if (modId == info.Loader && runtime.LoaderVersion != null
                        && !Form_choix_versions.IsVersionWithinRange(runtime.LoaderVersion, Form_choix_versions.NormalizeLoaderVersionRange(required)))
                        return AppLanguage.Text("requires " + info.Loader + " " + required + " but the server has " + runtime.LoaderVersion, "exige " + info.Loader + " " + required + " alors que le serveur a " + runtime.LoaderVersion);
                    if (modId == "minecraft" && runtime.Minecraft != null && !Form_choix_versions.IsVersionWithinRange(runtime.Minecraft, required))
                        return AppLanguage.Text("requires Minecraft " + required + " but the server runs " + runtime.Minecraft, "exige Minecraft " + required + " alors que le serveur est en " + runtime.Minecraft);
                }
            }
            else if (info.Loader == "fabric")
            {
                string json = Metadata(zip, "fabric.mod.json");
                Match loaderRange = Regex.Match(json, "\"fabricloader\"\\s*:\\s*\"(?<r>[^\"]+)\"");
                if (loaderRange.Success && runtime.LoaderVersion != null && !FabricRangeAllows(runtime.LoaderVersion, loaderRange.Groups["r"].Value))
                    return AppLanguage.Text("requires Fabric Loader " + loaderRange.Groups["r"].Value + " but the server has " + runtime.LoaderVersion, "exige Fabric Loader " + loaderRange.Groups["r"].Value + " alors que le serveur a " + runtime.LoaderVersion);
                Match minecraftRange = Regex.Match(json, "\"minecraft\"\\s*:\\s*\"(?<r>[^\"]+)\"");
                if (minecraftRange.Success && runtime.Minecraft != null && !FabricRangeAllows(runtime.Minecraft, minecraftRange.Groups["r"].Value))
                    return AppLanguage.Text("requires Minecraft " + minecraftRange.Groups["r"].Value + " but the server runs " + runtime.Minecraft, "exige Minecraft " + minecraftRange.Groups["r"].Value + " alors que le serveur est en " + runtime.Minecraft);
                if (Regex.IsMatch(json, "\"fabric-api\"\\s*:") && runtime.LoaderVersion != null && !runtime.FabricApiPresent)
                    return AppLanguage.Text("requires Fabric API, which is not installed", "exige Fabric API, qui n’est pas installé");
            }
        }
    }
    catch (Exception ex)
    {
        return AppLanguage.Text("compatibility could not be verified: ", "compatibilité non vérifiable : ") + ex.Message;
    }
    return null;
}

private static string DescribeRuntime(ServerRuntime runtime)
{
    return runtime == null ? AppLanguage.Text("not detected", "non détecté")
        : (runtime.Loader ?? "?") + " " + (runtime.LoaderVersion ?? "?") + " / Minecraft " + (runtime.Minecraft ?? "?");
}

// Après une mise à jour du modpack : vérifie le collecteur ServerHome présent contre le chargeur réellement installé.
// Compatible : mis à jour si besoin. Incompatible : remplacé par la version fournie adaptée, sinon supprimé (il ferait planter le démarrage).
internal static List<string> RefreshInstalledCollector(string remoteDirectory, string packLoader, string packLoaderVersion)
{
    bool found;
    return CheckInstalledCollector(remoteDirectory, packLoader, packLoaderVersion, null, true, out found);
}

// Bouton « Vérifier le collecteur » : mêmes règles, mais sans rien modifier quand apply vaut false (serveur en marche).
internal static List<string> CheckInstalledCollector(string remoteDirectory, string packLoader, string packLoaderVersion, string knownMinecraft, bool apply, out bool found)
{
    found = false;
    var messages = new List<string>();
    string bundled = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "AntiCheatCollectors");
    var connection = new ConnectionInfo(Form_connection.IP, Form_connection.Nom_serveur,
        new PasswordAuthenticationMethod(Form_connection.Nom_serveur, Form_connection.MotDePasseGlobal));
    using (var sftp = new SftpClient(connection))
    {
        sftp.OperationTimeout = TimeSpan.FromSeconds(30); sftp.Connect();
        ServerRuntime runtime = DetectRuntime(sftp, remoteDirectory, packLoader, packLoaderVersion);
        string knownLoader = string.IsNullOrWhiteSpace(packLoader) ? null : CanonicalLoader(packLoader.Trim().ToLowerInvariant());
        if (knownLoader == "neoforge" && knownMinecraft == "1.20.1") knownLoader = "forge";
        if (runtime == null && knownMinecraft != null && (knownLoader == "paper" || knownLoader == "fabric" || knownLoader == "forge" || knownLoader == "neoforge"))
            runtime = new ServerRuntime { Loader = knownLoader, Minecraft = knownMinecraft };
        else if (runtime != null && runtime.Minecraft == null && knownMinecraft != null)
            runtime.Minecraft = knownMinecraft;
        bool announced = false;
        foreach (string folder in new[] { "mods", "plugins" })
        {
            string directory = remoteDirectory.TrimEnd('/') + "/" + folder;
            if (!sftp.Exists(directory) || !sftp.GetAttributes(directory).IsDirectory) continue;
            foreach (var file in sftp.ListDirectory(directory).ToList())
            {
                Match match = Regex.Match(file.Name, @"\Aserverhome-anticheat-(?<loader>paper|fabric|forge|neoforge)-(?<mc>\d{1,3}\.\d{1,2}(?:\.\d{1,2})?)\.jar\z", RegexOptions.IgnoreCase);
                if (!match.Success) continue;
                found = true;
                if (!announced)
                {
                    messages.Add(AppLanguage.Text("Checking the anti-cheat collector against the server: ", "Vérification du collecteur anti-triche avec le serveur : ") + DescribeRuntime(runtime));
                    announced = true;
                }
                if (file.IsSymbolicLink || !file.IsRegularFile)
                {
                    messages.Add(AppLanguage.Text("Anti-cheat collector skipped (not a regular file): ", "Collecteur anti-triche ignoré (fichier non ordinaire) : ") + file.Name);
                    continue;
                }
                string jarLoader = match.Groups["loader"].Value.ToLowerInvariant(), jarMinecraft = match.Groups["mc"].Value;
                byte[] current;
                using (var stream = sftp.OpenRead(file.FullName)) current = Read(stream, MaxJarBytes);
                string reason = IncompatibilityReason(current, runtime);

                string targetLoader = runtime != null && runtime.Loader != null ? runtime.Loader : jarLoader;
                string targetMinecraft = runtime != null && runtime.Minecraft != null ? runtime.Minecraft : jarMinecraft;
                string replacementFile = FindBundledCollector(bundled, targetLoader, targetMinecraft);
                byte[] replacement = null;
                if (replacementFile != null)
                {
                    using (var stream = File.OpenRead(replacementFile)) replacement = Read(stream, MaxJarBytes);
                    string replacementReason = IncompatibilityReason(replacement, runtime);
                    if (replacementReason != null)
                    {
                        messages.Add(AppLanguage.Text("The bundled collector for this server is not compatible either: ", "Le collecteur fourni pour ce serveur n’est pas compatible non plus : ") + replacementReason);
                        replacement = null;
                    }
                }

                if (replacement == null)
                {
                    if (reason == null)
                    {
                        messages.Add(AppLanguage.Text("Anti-cheat collector compatible, kept: ", "Collecteur anti-triche compatible, conservé : ") + file.Name);
                        continue;
                    }
                    if (apply) sftp.DeleteFile(file.FullName);
                    messages.Add(apply
                        ? AppLanguage.Text("Incompatible anti-cheat collector removed (" + reason + "): ", "Collecteur anti-triche incompatible supprimé (" + reason + ") : ") + file.Name
                        : AppLanguage.Text("Incompatible anti-cheat collector, no replacement available (" + reason + "): ", "Collecteur anti-triche incompatible, aucun remplaçant disponible (" + reason + ") : ") + file.Name);
                    continue;
                }

                string targetFolder = targetLoader == "paper" ? "plugins" : "mods";
                string targetDirectory = remoteDirectory.TrimEnd('/') + "/" + targetFolder;
                string newName = "serverhome-anticheat-" + targetLoader + "-" + targetMinecraft + ".jar";
                string newPath = targetDirectory + "/" + newName;
                if (newPath == file.FullName && current.SequenceEqual(replacement))
                {
                    messages.Add(AppLanguage.Text("Anti-cheat collector compatible and up to date: ", "Collecteur anti-triche compatible et à jour : ") + file.Name);
                    continue;
                }
                if (!apply)
                {
                    messages.Add(AppLanguage.Text("Anti-cheat collector out of date or wrong version (" + (reason ?? "different build") + "), it will be replaced by " + newName + ": ", "Collecteur anti-triche obsolète ou de mauvaise version (" + (reason ?? "build différent") + "), il sera remplacé par " + newName + " : ") + file.Name);
                    continue;
                }
                if (!sftp.Exists(targetDirectory) || !sftp.GetAttributes(targetDirectory).IsDirectory)
                {
                    sftp.DeleteFile(file.FullName);
                    messages.Add(AppLanguage.Text("Anti-cheat collector removed (no " + targetFolder + " folder for its replacement): ", "Collecteur anti-triche supprimé (pas de dossier " + targetFolder + " pour son remplaçant) : ") + file.Name);
                    continue;
                }
                string temporary = targetDirectory + "/.serverhome-anticheat-" + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    using (var stream = new MemoryStream(replacement, false)) sftp.UploadFile(stream, temporary, false);
                    sftp.DeleteFile(file.FullName);
                    if (newPath != file.FullName && sftp.Exists(newPath)) sftp.DeleteFile(newPath);
                    sftp.RenameFile(temporary, newPath);
                }
                finally { if (sftp.Exists(temporary)) sftp.DeleteFile(temporary); }
                messages.Add(AppLanguage.Text("Anti-cheat collector replaced: ", "Collecteur anti-triche remplacé : ") + file.Name + " -> " + newName
                    + (reason != null ? " (" + reason + ")" : string.Empty));
            }
        }
        sftp.Disconnect();
    }
    return messages;
}

        internal static void Install(AntiCheatEndpoint endpoint, string filename)
        {
            byte[] jar;
            using (var stream = File.OpenRead(filename)) jar = Read(stream, MaxJarBytes);
            CollectorInfo collector = Inspect(jar);
            string loader = collector.Loader;
            string folder = loader == "paper" ? "plugins" : "mods";
            endpoint.CheckRemoteIdentity();
            var session = new RemoteServerSession(endpoint.Directory);
            if (session.IsServerProcessRunning() || session.Status() == "MANAGED")
                throw new InvalidOperationException(AppLanguage.Text("Stop the server before installing the collector.", "Arrêtez le serveur avant d’installer le collecteur."));
            using (var sftp = new SftpClient(endpoint.Connection))
            {
                sftp.OperationTimeout = TimeSpan.FromSeconds(20); sftp.Connect();
                string logPath = endpoint.Directory + "/logs/latest.log";
                string log;
                using (var stream = sftp.OpenRead(logPath)) log = Encoding.UTF8.GetString(Read(stream, 10 * 1024 * 1024));
                // Forge 1.7.10 n'écrit l'identification de FML que dans logs/fml-server-latest.log.
                string validationLog = log;
                string fmlLogPath = endpoint.Directory + "/logs/fml-server-latest.log";
                if (loader == "forge" && collector.Versions.Any(IsLegacyMinecraft) && sftp.Exists(fmlLogPath) && sftp.GetAttributes(fmlLogPath).Size <= 10 * 1024 * 1024)
                    using (var stream = sftp.OpenRead(fmlLogPath)) validationLog = log + "\n" + Encoding.UTF8.GetString(Read(stream, 10 * 1024 * 1024));
                string minecraft = ValidateRuntimeForVersions(validationLog, loader, collector.Versions);
                ServerRuntime runtime = DetectRuntime(sftp, endpoint.Directory, loader, null);
                string incompatibility = IncompatibilityReason(jar, runtime);
                if (incompatibility != null)
                    throw new InvalidOperationException(AppLanguage.Text("This collector is not compatible with the installed server (", "Ce collecteur n’est pas compatible avec le serveur installé (") + DescribeRuntime(runtime) + "): " + incompatibility + AppLanguage.Text(". Nothing was installed.", ". Rien n’a été installé."));
                string name = "serverhome-anticheat-" + loader + "-" + minecraft + ".jar";
                string target = endpoint.Directory + "/" + folder;
                if (!sftp.Exists(target) || !sftp.GetAttributes(target).IsDirectory || sftp.GetAttributes(target).IsSymbolicLink)
                    throw new InvalidDataException(AppLanguage.Text("Collector destination must be an existing regular directory.", "La destination du collecteur doit être un dossier ordinaire existant."));
                // Un collecteur ServerHome existant (ancienne version ou autre chargeur) est retiré par le script d'installation, serveur arrêté.
                string temporary = target + "/.serverhome-anticheat-" + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    using (var stream = new MemoryStream(jar, false)) sftp.UploadFile(stream, temporary, false);
                    endpoint.CheckRemoteIdentity();
                    session.InstallCollector(temporary, target + "/" + name, log);
                }
                finally { if (sftp.Exists(temporary)) sftp.DeleteFile(temporary); }
            }
        }
    }
}
