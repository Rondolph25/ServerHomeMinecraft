using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ProjetInfo
{
    // Résultat d'analyse d'un plantage : cause probable, mods suspects et conseil. Aucune action n'est effectuée ici.
    internal sealed class CrashDiagnosis
    {
        internal string Cause = "unknown";
        internal string Summary = "";
        internal string Advice = "";
        internal string Detail = "";
        internal readonly List<string> SuspectMods = new List<string>();
        internal readonly List<string> MissingMods = new List<string>();
        internal bool Found { get { return Cause != "unknown" || SuspectMods.Count > 0; } }
    }

    internal static class CrashAnalyzer
    {
        private static readonly HashSet<string> Ignored = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "minecraft", "forge", "neoforge", "fml", "java", "fabricloader", "fabric", "fabric-api", "fabricapi", "mcp", "none", "unknown", "quilt_loader", "javafml", "lowcodefml",
            "net", "com", "org", "io", "me", "dev", "mojang", "minecraftforge", "neoforged", "fabricmc", "spongepowered", "cpw", "sun", "jdk", "the", "at", "by", "mixin"
        };

        private const string Id = @"[a-z0-9][a-z0-9_\-\.]{1,63}";

        internal static CrashDiagnosis Analyze(string crashReport, string logTail)
        {
            string report = crashReport ?? "";
            string log = logTail ?? "";
            string all = report + "\n" + log;
            var d = new CrashDiagnosis();
            Match m;

            if (Regex.IsMatch(all, @"You need to agree to the EULA", RegexOptions.CultureInvariant))
                return Set(d, "eula", Tr("The EULA has not been accepted.", "L’EULA n’a pas été acceptée."),
                    Tr("Set eula=true in eula.txt (you accept Mojang's EULA), then start the server again.", "Mettez eula=true dans eula.txt (vous acceptez l’EULA de Mojang), puis relancez le serveur."));

            m = Regex.Match(all, @"class file version (\d+)\.\d+.*?(?:up to|to) (\d+)\.\d+", RegexOptions.CultureInvariant | RegexOptions.Singleline);
            if (all.IndexOf("UnsupportedClassVersionError", StringComparison.Ordinal) >= 0 || m.Success)
            {
                int need = 0, have = 0;
                if (m.Success) { int.TryParse(m.Groups[1].Value, out need); int.TryParse(m.Groups[2].Value, out have); }
                string java = need > 44 ? (need - 44).ToString(CultureInfo.InvariantCulture) : "?";
                string installed = have > 44 ? (have - 44).ToString(CultureInfo.InvariantCulture) : "?";
                Set(d, "java", Tr("Wrong Java version (needs Java " + java + ", server uses Java " + installed + ").", "Mauvaise version de Java (Java " + java + " requis, le serveur utilise Java " + installed + ")."),
                    Tr("Install the Java version required by this Minecraft version / mod and make the server use it.", "Installez la version de Java requise par cette version de Minecraft / ce mod et faites-la utiliser par le serveur."));
                AddMod(d.SuspectMods, FirstMod(report));
                return d;
            }

            if (Regex.IsMatch(all, @"java\.lang\.OutOfMemoryError|Out of memory|GC overhead limit exceeded|There is insufficient memory", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase))
                return Suspects(Set(d, "memory", Tr("The server ran out of memory (OutOfMemoryError).", "Le serveur a manqué de mémoire (OutOfMemoryError)."),
                    Tr("Increase the RAM allocated to the server (-Xmx), or remove heavy mods / lower the view distance.", "Augmentez la RAM allouée au serveur (-Xmx), ou retirez les mods lourds / réduisez la distance de rendu.")), report);

            if (Regex.IsMatch(all, @"FAILED TO BIND TO PORT|Address already in use|Perhaps a server is already running on that port", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase))
                return Set(d, "port", Tr("The server port is already in use.", "Le port du serveur est déjà utilisé."),
                    Tr("Another server or a previous instance still uses this port. Stop it, or change server-port in server.properties.", "Un autre serveur ou une ancienne instance utilise ce port. Arrêtez-la, ou changez server-port dans server.properties."));

            if (Regex.IsMatch(all, @"A single server tick took|Considering it to be crashed|Watchdog", RegexOptions.CultureInvariant))
                return Suspects(Set(d, "watchdog", Tr("The server froze (a tick took too long; watchdog).", "Le serveur s’est figé (un tick a été trop long ; watchdog)."),
                    Tr("A mod/plugin, an entity farm or a corrupted chunk blocks the main thread. Check the suspects, pre-generate the world and lower the entity count.", "Un mod/plugin, une ferme d’entités ou un chunk corrompu bloque le thread principal. Vérifiez les suspects, prégénérez le monde et réduisez le nombre d’entités.")), report);

            // Dépendances manquantes (Forge / NeoForge / Fabric / Quilt).
            bool missing = false;
            foreach (Match x in Regex.Matches(all, @"Mod ID: '(" + Id + @")', Requested by: '(" + Id + @")'", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase))
            { AddMod(d.MissingMods, x.Groups[1].Value); AddMod(d.SuspectMods, x.Groups[2].Value); missing = true; }
            foreach (Match x in Regex.Matches(all, @"Mod '([^']+)' \((" + Id + @")\) \S+ requires (?:any version|version [^\n]*?) of (?:mod )?'?([^'\s,\)\n]+)'?(?: \((" + Id + @")\))?[^\n]*?, which is missing", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase))
            { AddMod(d.SuspectMods, x.Groups[2].Value); AddMod(d.MissingMods, x.Groups[4].Success ? x.Groups[4].Value : x.Groups[3].Value); missing = true; }
            foreach (Match x in Regex.Matches(all, @"Mod (" + Id + @") requires (?:any version|version [^\n]*?) of (" + Id + @"), which is missing", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase))
            { AddMod(d.SuspectMods, x.Groups[1].Value); AddMod(d.MissingMods, x.Groups[2].Value); missing = true; }
            // Forge 1.12.2 : « Mod Nom (modid) requires [dependance@[1.0,)] ».
            foreach (Match x in Regex.Matches(all, @"Mod [^\r\n(]*\((" + Id + @")\) requires \[?(" + Id + @")@", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase))
            { AddMod(d.SuspectMods, x.Groups[1].Value); AddMod(d.MissingMods, x.Groups[2].Value); missing = true; }
            foreach (Match x in Regex.Matches(all, @"Missing or unsupported mandatory dependencies|MissingModsException", RegexOptions.CultureInvariant)) missing = true;
            if (missing || all.IndexOf("Incompatible mod set", StringComparison.Ordinal) >= 0 || all.IndexOf("Some of your mods are incompatible", StringComparison.Ordinal) >= 0)
            {
                string needs = d.MissingMods.Count > 0 ? " (" + string.Join(", ", d.MissingMods) + ")" : "";
                return Set(d, "dependency", Tr("A mod needs another mod that is missing or has the wrong version" + needs + ".", "Un mod a besoin d’un autre mod absent ou dans la mauvaise version" + needs + "."),
                    Tr("Install the missing mod in the right version for your loader and Minecraft version, or remove the mod that requires it.", "Installez le mod manquant dans la bonne version pour votre chargeur et votre version de Minecraft, ou retirez le mod qui en dépend."));
            }

            // Mixin : l'identifiant du mod apparaît souvent dans le nom du fichier de mixins.
            if (Regex.IsMatch(all, @"MixinTransformerError|InvalidMixinException|Mixin apply failed|Mixin transformation of|MixinApplyError|Critical injection failure", RegexOptions.CultureInvariant))
            {
                foreach (Match x in Regex.Matches(all, @"(?:mixins?\.(" + Id + @")\.json|(" + Id + @")\.mixins?\.json|\[(" + Id + @")\.mixins?\.json)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase))
                    for (int g = 1; g <= 3; g++) if (x.Groups[g].Success) AddMod(d.SuspectMods, x.Groups[g].Value);
                return Suspects(Set(d, "mixin", Tr("A mod failed to patch the game (Mixin error).", "Un mod n’a pas pu modifier le jeu (erreur Mixin)."),
                    Tr("This usually means a mod is not compatible with your Minecraft version, loader or another mod. Update or remove the suspect mod.", "Cela signifie en général qu’un mod n’est pas compatible avec votre version de Minecraft, votre chargeur ou un autre mod. Mettez à jour ou retirez le mod suspect.")), report);
            }

            // Mod prévu pour le client seulement, installé sur le serveur.
            if (Regex.IsMatch(all, @"Attempted to load class \S+ for invalid side SERVER|(?:NoClassDefFoundError|ClassNotFoundException)[:\s]+net[./]minecraft[./]client[./]|Could not find class net[./]minecraft[./]client", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase))
            {
                foreach (string mod in LoaderMods(all)) AddMod(d.SuspectMods, mod);
                return Suspects(Set(d, "clientonly", Tr("A mod made for the client only is installed on the server.", "Un mod prévu uniquement pour le client est installé sur le serveur."),
                    Tr("Remove the suspect mod(s) from the server's mods folder (players keep them on their own computer), or replace them with a server version.", "Retirez le ou les mods suspects du dossier mods du serveur (les joueurs les gardent sur leur ordinateur), ou remplacez-les par une version serveur.")), report);
            }

            if (Regex.IsMatch(all, @"Unexpected end of ZLIB|Failed to load level|Failed to read level\.dat|Corrupt.*region|Couldn't load chunk|Region file .* is corrupt|Exception reading .*\.mca|level\.dat.*(?:corrupt|invalid)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase))
                return Set(d, "world", Tr("The world or a region file looks corrupted.", "Le monde ou un fichier de région semble corrompu."),
                    Tr("Restore a world backup (ServerHome keeps them), or restore level.dat_old. Do not start the server again until the world is restored.", "Restaurez une sauvegarde du monde (ServerHome les conserve), ou restaurez level.dat_old. Ne relancez pas le serveur avant la restauration."));

            m = Regex.Match(all, @"(java\.lang\.(?:NoSuchMethodError|NoSuchFieldError|AbstractMethodError|IncompatibleClassChangeError)|java\.lang\.NoClassDefFoundError|java\.lang\.ClassNotFoundException|ClassNotFoundException|NoClassDefFoundError)[:\s]+([^\r\n]*)", RegexOptions.CultureInvariant);
            if (m.Success)
            {
                foreach (string guess in PackageGuesses(m.Groups[2].Value)) AddMod(d.SuspectMods, guess);
                foreach (string mod in SuspectedMods(report)) AddMod(d.SuspectMods, mod);
                d.Detail = Trim(m.Value, 200);
                return Suspects(Set(d, "incompatible", Tr("A mod calls code that does not exist (incompatible versions).", "Un mod appelle du code inexistant (versions incompatibles)."),
                    Tr("A mod was built for another version of the game or of another mod. Update all mods for the same Minecraft version and loader.", "Un mod a été construit pour une autre version du jeu ou d’un autre mod. Mettez tous les mods à jour pour la même version de Minecraft et le même chargeur.")), report);
            }

            if (Regex.IsMatch(all, @"Ticking (?:entity|block entity|world|player)|Exception ticking world|Exception in server tick loop|Entity being ticked|Block entity being ticked", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase))
            {
                foreach (Match x in Regex.Matches(report, @"(?:Entity Type|Block Entity Type|Block Entity Type ID):\s*(" + Id + @"):", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)) AddMod(d.SuspectMods, x.Groups[1].Value);
                foreach (Match x in Regex.Matches(report, @"Block\s*\{?(" + Id + @"):", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)) AddMod(d.SuspectMods, x.Groups[1].Value);
                return Suspects(Set(d, "ticking", Tr("An entity or a block crashed while the server was processing it.", "Une entité ou un bloc a planté pendant son traitement par le serveur."),
                    Tr("The crash report gives the location. Update or remove the mod that owns this entity/block, or remove it from the world with an editor.", "Le rapport donne l’emplacement. Mettez à jour ou retirez le mod propriétaire de cette entité/ce bloc, ou retirez-la du monde avec un éditeur.")), report);
            }

            foreach (string mod in SuspectedMods(report)) AddMod(d.SuspectMods, mod);
            foreach (string mod in LoaderMods(all)) AddMod(d.SuspectMods, mod);
            m = Regex.Match(report, @"^Description:\s*(.+)$", RegexOptions.Multiline | RegexOptions.CultureInvariant);
            string description = m.Success ? m.Groups[1].Value.Trim() : "";
            string root = RootCause(all);
            if (root.Length == 0) root = FirstException(report);
            if (d.SuspectMods.Count > 0 || description.Length > 0 || root.Length > 0)
            {
                d.Detail = Trim(root.Length > 0 ? root : description, 240);
                return Suspects(Set(d, d.SuspectMods.Count > 0 ? "mod" : "error",
                    d.SuspectMods.Count > 0 ? Tr("The crash report points at one or more mods.", "Le rapport de plantage désigne un ou plusieurs mods.") : Tr("The server crashed: " + Trim(description.Length > 0 ? description : root, 160), "Le serveur a planté : " + Trim(description.Length > 0 ? description : root, 160)),
                    Tr("Update or temporarily disable the suspect mods, then start again. If nothing is suspected, send the crash report to the mod authors.", "Mettez à jour ou désactivez temporairement les mods suspects, puis relancez. Si rien n’est suspecté, envoyez le rapport aux auteurs des mods.")), report);
            }
            return d;
        }

        private static CrashDiagnosis Set(CrashDiagnosis d, string cause, string summary, string advice)
        {
            d.Cause = cause; d.Summary = summary; d.Advice = advice;
            return d;
        }

        private static CrashDiagnosis Suspects(CrashDiagnosis d, string report)
        {
            foreach (string mod in SuspectedMods(report)) AddMod(d.SuspectMods, mod);
            foreach (string mod in LoaderMods(report)) AddMod(d.SuspectMods, mod);
            return d;
        }

        // Forge 1.12.2 : « Caught exception from Nom (modid) » et table des mods dont l'état contient E (en erreur).
        internal static List<string> LoaderMods(string text)
        {
            var result = new List<string>();
            if (string.IsNullOrEmpty(text)) return result;
            foreach (Match x in Regex.Matches(text, @"Caught exception from [^\r\n]*\((" + Id + @")\)[ \t]*(?:\r?\n|$)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase))
                AddMod(result, x.Groups[1].Value);
            foreach (Match x in Regex.Matches(text, @"^[ \t]*\|?[ \t]*(?-i:[ULCHIJAD]*E[ULCHIJAD]*)[ \t]*\|[ \t]*(" + Id + @")[ \t]*\|", RegexOptions.Multiline | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase))
                AddMod(result, x.Groups[1].Value);
            return result;
        }

        // Première ligne d'exception du rapport (plus parlante qu'une description générique).
        private static string FirstException(string report)
        {
            Match m = Regex.Match(report ?? "", @"^(?:[\w$]+\.)+[\w$]*(?:Exception|Error)\b[^\r\n]*", RegexOptions.Multiline | RegexOptions.CultureInvariant);
            return m.Success ? m.Value.Trim() : "";
        }

        private static string FirstMod(string report)
        {
            return SuspectedMods(report).FirstOrDefault();
        }

        // « Suspected Mods: » (Forge/NeoForge) : soit sur la ligne, soit en liste indentée.
        internal static List<string> SuspectedMods(string report)
        {
            var result = new List<string>();
            if (string.IsNullOrEmpty(report)) return result;
            Match m = Regex.Match(report, @"Suspected Mods?:[ \t]*([^\r\n]*)((?:\r?\n[ \t]+[^\r\n]*)*)", RegexOptions.CultureInvariant);
            if (!m.Success) return result;
            string block = m.Groups[1].Value + "\n" + m.Groups[2].Value;
            foreach (string item in block.Split(new[] { ',', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries))
            {
                Match id = Regex.Match(item, @"^\s*(" + Id + @")\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
                if (id.Success) AddMod(result, id.Groups[1].Value);
            }
            return result;
        }

        private static void AddMod(List<string> list, string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return;
            id = id.Trim().Trim('\'', '"', '.');
            if (id.Length < 2 || Ignored.Contains(id)) return;
            if (!list.Contains(id, StringComparer.OrdinalIgnoreCase)) list.Add(id);
        }

        // Le nom d'une classe absente (com.exemple.mod.Classe) donne souvent l'identifiant du mod.
        private static IEnumerable<string> PackageGuesses(string text)
        {
            Match m = Regex.Match(text ?? "", @"([a-z][a-z0-9_]*(?:[./][a-z][a-z0-9_]*){2,})", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
            if (!m.Success) yield break;
            string[] parts = m.Groups[1].Value.Replace('/', '.').Split('.');
            int emitted = 0;
            foreach (string part in parts)
            {
                if (part.Length < 3 || Ignored.Contains(part)) continue;
                yield return part;
                if (++emitted >= 2) yield break;
            }
        }

        private static string RootCause(string text)
        {
            string last = "";
            foreach (Match m in Regex.Matches(text ?? "", @"^Caused by:\s*([^\r\n]+)", RegexOptions.Multiline | RegexOptions.CultureInvariant)) last = m.Groups[1].Value.Trim();
            return last;
        }

        private static string Trim(string text, int max)
        {
            text = (text ?? "").Trim();
            return text.Length <= max ? text : text.Substring(0, max) + "…";
        }

        private static string Tr(string en, string fr) { return AppLanguage.Text(en, fr); }

        private static string Normalize(string value)
        {
            var sb = new StringBuilder();
            foreach (char c in (value ?? "").ToLowerInvariant()) if (char.IsLetterOrDigit(c)) sb.Append(c);
            return sb.ToString();
        }

        // Associe des identifiants de mod à des fichiers .jar d'après leur nom (aucun jar n'est ouvert).
        internal static Dictionary<string, List<string>> MatchJars(IEnumerable<string> jarNames, IEnumerable<string> modIds)
        {
            var jars = jarNames.Where(j => j.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)).Select(j => Tuple.Create(j, Normalize(Path.GetFileNameWithoutExtension(j)))).ToList();
            var result = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (string id in modIds)
            {
                string key = Normalize(id);
                if (key.Length < 3) continue;
                var hits = jars.Where(j => j.Item2.StartsWith(key, StringComparison.Ordinal) || (key.Length >= 5 && j.Item2.Contains(key))).Select(j => j.Item1).Distinct().Take(3).ToList();
                if (hits.Count > 0) result[id] = hits;
            }
            return result;
        }

        internal static string ReportLine(CrashDiagnosis d)
        {
            string text = d.Summary;
            if (d.SuspectMods.Count > 0) text += " " + AppLanguage.Text("Suspects: ", "Suspects : ") + string.Join(", ", d.SuspectMods.Take(5)) + ".";
            return text;
        }

        // Lecture (SFTP ou disque local émulé) ---------------------------------------------------------

        internal static string ReadTail(SftpClient sftp, string path, int maxBytes)
        {
            if (!sftp.Exists(path)) return null;
            long size = sftp.GetAttributes(path).Size;
            using (var source = sftp.OpenRead(path))
            using (var buffer = new MemoryStream())
            {
                if (size > maxBytes && source.CanSeek) source.Seek(size - maxBytes, SeekOrigin.Begin);
                var chunk = new byte[16384];
                int read;
                while ((read = source.Read(chunk, 0, chunk.Length)) > 0)
                {
                    buffer.Write(chunk, 0, read);
                    if (buffer.Length > maxBytes + 65536) break;
                }
                return Encoding.UTF8.GetString(buffer.ToArray());
            }
        }

        internal sealed class CrashFile
        {
            internal string Name;
            internal DateTime WriteUtc;
        }

        internal static List<CrashFile> ListReports(SftpClient sftp, string directory)
        {
            string folder = directory + "/crash-reports";
            if (!sftp.Exists(folder)) return new List<CrashFile>();
            return sftp.ListDirectory(folder).Where(f => f.IsRegularFile && f.Name.StartsWith("crash-", StringComparison.OrdinalIgnoreCase) && f.Name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(f => f.LastWriteTimeUtc).Take(15).Select(f => new CrashFile { Name = f.Name, WriteUtc = f.LastWriteTimeUtc }).ToList();
        }

        internal static CrashDiagnosis AnalyzeReport(SftpClient sftp, string directory, string reportName)
        {
            string report = reportName == null ? "" : ReadTail(sftp, directory + "/crash-reports/" + reportName, 400000) ?? "";
            string log = ReadTail(sftp, directory + "/logs/latest.log", 200000) ?? "";
            // Le journal d'un ancien plantage ne doit pas contredire le rapport choisi.
            return Analyze(report, report.Length > 0 ? LastLines(log, 400) : log);
        }

        private static string LastLines(string text, int count)
        {
            string[] lines = text.Split('\n');
            return lines.Length <= count ? text : string.Join("\n", lines.Skip(lines.Length - count));
        }

        internal enum StopKind { Clean, Crash }

        // Distingue un arrêt normal (« Stopping server » dans le journal) d'un arrêt brutal ou d'un plantage récent.
        internal static Tuple<StopKind, CrashDiagnosis> ClassifyStop(SftpClient sftp, string directory, DateTime nowUtc)
        {
            var reports = ListReports(sftp, directory);
            var recent = reports.FirstOrDefault(r => nowUtc - r.WriteUtc < TimeSpan.FromMinutes(5) && nowUtc - r.WriteUtc > TimeSpan.FromMinutes(-1));
            if (recent != null) return Tuple.Create(StopKind.Crash, AnalyzeReport(sftp, directory, recent.Name));
            string log = ReadTail(sftp, directory + "/logs/latest.log", 60000) ?? "";
            string tail = LastLines(log, 60);
            if (tail.IndexOf("Stopping server", StringComparison.OrdinalIgnoreCase) >= 0 || tail.IndexOf("Stopping the server", StringComparison.OrdinalIgnoreCase) >= 0)
                return Tuple.Create(StopKind.Clean, new CrashDiagnosis());
            CrashDiagnosis fromLog = Analyze("", tail);
            return Tuple.Create(StopKind.Crash, fromLog);
        }

        // Désactivation réversible d'un mod : X.jar -> X.jar.disabled -------------------------------------

        internal static string ModsFolder(SftpClient sftp, string directory)
        {
            if (sftp.Exists(directory + "/mods")) return directory + "/mods";
            if (sftp.Exists(directory + "/plugins")) return directory + "/plugins";
            return null;
        }

        internal static void DisableJar(SftpClient sftp, string folder, string jar)
        {
            if (jar.IndexOf('/') >= 0 || jar.IndexOf('\\') >= 0 || !jar.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Invalid file name.");
            string source = folder + "/" + jar, target = source + ".disabled";
            if (!sftp.Exists(source)) throw new FileNotFoundException(jar);
            if (sftp.Exists(target)) sftp.DeleteFile(target);
            sftp.RenameFile(source, target);
        }

        internal static void EnableJar(SftpClient sftp, string folder, string disabledName)
        {
            if (disabledName.IndexOf('/') >= 0 || disabledName.IndexOf('\\') >= 0 || !disabledName.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Invalid file name.");
            string source = folder + "/" + disabledName, target = source.Substring(0, source.Length - ".disabled".Length);
            if (!sftp.Exists(source)) throw new FileNotFoundException(disabledName);
            if (sftp.Exists(target)) throw new IOException(AppLanguage.Text("A file with the original name already exists.", "Un fichier portant le nom d’origine existe déjà."));
            sftp.RenameFile(source, target);
        }
    }
}
