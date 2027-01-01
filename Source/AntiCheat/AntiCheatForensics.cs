using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Renci.SshNet;

namespace ProjetInfo
{
    // Médecine légale des logs du serveur : signatures de duplication, kicks pour paquets invalides, reconnexions en rafale et comptes partageant une adresse IP.
    internal sealed class AntiCheatForensics
    {
        private const int BurstLogins = 6, BurstSeconds = 600, ExploitKicks = 3, MaxSamples = 8, MaxPlayers = 2000;
        private static readonly string[] Signatures =
        {
            "that already exists with UUID", "UUID of added entity already exists", "Trying to add entity with duplicated UUID",
            "marked as removed already", "Detected setBlock in a far chunk"
        };
        private static readonly Regex Login = new Regex(@"\]: (?<name>[A-Za-z0-9_]{1,16})\[/(?<ip>[^\]]+):\d+\] logged in with entity id", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex Lost = new Regex(@"\]: (?<name>[A-Za-z0-9_]{1,16}) lost connection: (?<reason>.{1,300})", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex ExploitReason = new Regex(
            @"Invalid .*packet|Invalid hotbar|spamming|Illegal characters|validation failure|DecoderException|IndexOutOfBounds|larger than I expected|Badly compressed|Out of order|Packet flood|Too many packets|exploit",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        private sealed class PlayerLog { internal readonly List<long> Logins = new List<long>(); internal int Exploit; internal string LastReason; }

        private readonly Dictionary<string, PlayerLog> players = new Dictionary<string, PlayerLog>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, HashSet<string>> ipNames = new Dictionary<string, HashSet<string>>();
        private readonly Dictionary<string, int> signatureCounts = new Dictionary<string, int>();
        private readonly List<string> samples = new List<string>();
        private DateTime day;
        private long lastTime, lagTime = -1;
        private const int LagSeconds = 15;
        internal string ServerVersion;
        internal int LagIgnored;
        internal readonly AntiCheatExternal External = new AntiCheatExternal();

        internal void BeginFile(DateTime date) { day = date.Date; lastTime = -1; lagTime = -1; }

        // Vrai si la ligne suit de moins de 15 s un message « Can't keep up » : les alertes de déplacement sont alors dues au retard du serveur, pas au joueur.
        internal bool Lagging(string line)
        {
            if (lagTime < 0) return false;
            long time = Time(line);
            return time >= lagTime && time - lagTime <= LagSeconds;
        }

        private PlayerLog Log(string name)
        {
            PlayerLog log;
            if (!players.TryGetValue(name, out log))
            {
                if (players.Count >= MaxPlayers) return null;
                players[name] = log = new PlayerLog();
            }
            return log;
        }

        // Horodatage de début de ligne : « [12:00:01] » (Paper), « [12:00:01 INFO] » (Spigot) ou « [04sept.2026 23:41:34.542] » (Forge, mois dans la langue du serveur).
        private static readonly Regex Stamp = new Regex(@"\A\[(?:(?<d>\d{1,2})[-\s]?(?<mon>[^\d\s\]\-\.]{3,9})\.?[-\s]?(?<y>\d{4})\s+)?(?<h>\d{2}):(?<m>\d{2}):(?<s>\d{2})(?:[.,]\d{1,3})?[\] ]", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        // Parties d’entités multiples de mods (dragons, serpents géants) : le doublon d’UUID est un bruit connu, pas une duplication.
        private static readonly Regex MultiPart = new Regex(@"\w*Part\['[^']*'/\d+", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        internal int PartsIgnored;

        private static int Month(string name)
        {
            string value = name.ToLowerInvariant();
            string[][] table =
            {
                new[] { "jan" }, new[] { "fév", "fev", "feb" }, new[] { "mar" }, new[] { "avr", "apr" }, new[] { "mai", "may" }, new[] { "juil", "jul" },
                new[] { "juin", "jun" }, new[] { "aoû", "aou", "aug" }, new[] { "sep" }, new[] { "oct" }, new[] { "nov" }, new[] { "déc", "dec" }
            };
            int[] months = { 1, 2, 3, 4, 5, 7, 6, 8, 9, 10, 11, 12 };
            for (int i = 0; i < table.Length; i++)
                if (table[i].Any(p => value.StartsWith(p, StringComparison.Ordinal))) return months[i];
            return 0;
        }

        private long Time(string line)
        {
            if (line.Length < 10 || line[0] != '[') return -1;
            Match stamp = Stamp.Match(line);
            if (!stamp.Success) return -1;
            int h = int.Parse(stamp.Groups["h"].Value, CultureInfo.InvariantCulture), m = int.Parse(stamp.Groups["m"].Value, CultureInfo.InvariantCulture), s = int.Parse(stamp.Groups["s"].Value, CultureInfo.InvariantCulture);
            long tod = h * 3600L + m * 60 + s;
            if (stamp.Groups["y"].Success)
            {
                int month = Month(stamp.Groups["mon"].Value), d = int.Parse(stamp.Groups["d"].Value, CultureInfo.InvariantCulture), y = int.Parse(stamp.Groups["y"].Value, CultureInfo.InvariantCulture);
                if (month > 0 && d >= 1 && d <= DateTime.DaysInMonth(y, month))
                    return AntiCheatInventory.ToUnix(new DateTime(y, month, d, 0, 0, 0, DateTimeKind.Utc)) + tod;
            }
            if (lastTime >= 0 && tod < lastTime - 3600) day = day.AddDays(1);
            lastTime = tod;
            return AntiCheatInventory.ToUnix(DateTime.SpecifyKind(day, DateTimeKind.Utc)) + tod;
        }

        internal void Feed(string line)
        {
            if (line.IndexOf("logged in with entity id", StringComparison.Ordinal) >= 0)
            {
                Match match = Login.Match(line);
                if (!match.Success) return;
                PlayerLog log = Log(match.Groups["name"].Value);
                long time = Time(line);
                if (log != null && time >= 0) log.Logins.Add(time);
                string ip = match.Groups["ip"].Value;
                HashSet<string> names;
                if (!ipNames.TryGetValue(ip, out names)) { if (ipNames.Count >= 20000) return; ipNames[ip] = names = new HashSet<string>(StringComparer.OrdinalIgnoreCase); }
                if (names.Count < 50) names.Add(match.Groups["name"].Value);
                return;
            }
            if (line.IndexOf(" lost connection: ", StringComparison.Ordinal) >= 0)
            {
                Match match = Lost.Match(line);
                if (!match.Success || !ExploitReason.IsMatch(match.Groups["reason"].Value)) return;
                PlayerLog log = Log(match.Groups["name"].Value);
                if (log != null) { log.Exploit++; log.LastReason = match.Groups["reason"].Value; }
                return;
            }
            if (line.IndexOf("Can't keep up", StringComparison.Ordinal) >= 0) { long lag = Time(line); if (lag >= 0) lagTime = lag; return; }
            if (AntiCheatExternal.Looks(line))
            {
                long time = Time(line);
                if (External.Feed(line, time, time >= 0 && lagTime >= 0 && time >= lagTime && time - lagTime <= LagSeconds)) return;
            }
            foreach (string signature in Signatures)
            {
                if (line.IndexOf(signature, StringComparison.Ordinal) < 0) continue;
                if (MultiPart.IsMatch(line)) { PartsIgnored++; return; }
                int count; signatureCounts.TryGetValue(signature, out count); signatureCounts[signature] = count + 1;
                if (samples.Count < MaxSamples) samples.Add(Clean(line));
                return;
            }
            if (ServerVersion == null)
            {
                int index = line.IndexOf("This server is running ", StringComparison.Ordinal);
                if (index >= 0) ServerVersion = Clean(line.Substring(index + 23));
            }
        }

        private static string Clean(string text)
        {
            text = new string(text.Where(c => !char.IsControl(c)).ToArray());
            return text.Length > 220 ? text.Substring(0, 220) : text;
        }

        private static int MaxBurst(List<long> times)
        {
            times.Sort();
            int best = 0, start = 0;
            for (int end = 0; end < times.Count; end++)
            {
                while (times[end] - times[start] > BurstSeconds) start++;
                best = Math.Max(best, end - start + 1);
            }
            return best;
        }

        private static bool PrivateOrLocal(string ip)
        {
            return ip.StartsWith("127.", StringComparison.Ordinal) || ip.StartsWith("10.", StringComparison.Ordinal) || ip.StartsWith("192.168.", StringComparison.Ordinal)
                || ip == "0:0:0:0:0:0:0:1" || ip == "::1" || Regex.IsMatch(ip, @"\A172\.(1[6-9]|2\d|3[01])\.");
        }

        private static string Mask(string ip)
        {
            string[] parts = ip.Split('.');
            if (parts.Length == 4) return parts[0] + "." + parts[1] + ".*.*";
            parts = ip.Split(':');
            return parts.Length > 2 ? parts[0] + ":" + parts[1] + ":*" : "*";
        }

        internal void Append(StringBuilder report, List<AntiCheatSignal> findings)
        {
            report.AppendLine("== " + AppLanguage.Text("Server logs: duplication and exploit traces", "Logs du serveur : traces de duplication et d’exploits") + " ==");
            if (ServerVersion != null) report.AppendLine(AppLanguage.Text("Server: ", "Serveur : ") + ServerVersion);
            if (signatureCounts.Count == 0) report.AppendLine(AppLanguage.Text("No duplicated-entity or chunk-exploit message found.", "Aucun message d’entité dupliquée ou d’exploit de chunk trouvé."));
            foreach (var pair in signatureCounts.OrderByDescending(p => p.Value)) report.AppendLine("(!) " + pair.Value + " x \"" + pair.Key + "\"");
            foreach (string sample in samples) report.AppendLine("    " + sample);
            if (PartsIgnored > 0)
                report.AppendLine(AppLanguage.Text(PartsIgnored + " duplicated-UUID message(s) ignored: they concern multi-part mod entities (dragon parts...), a known harmless noise.", PartsIgnored + " message(s) d’UUID dupliqué ignoré(s) : ils concernent des entités multi-parties de mods (parties de dragon...), un bruit connu et inoffensif."));
            if (signatureCounts.Count > 0)
                report.AppendLine(AppLanguage.Text(
                    "These messages are not attributed to a player: they mean the server rejected a duplicated entity or a far-chunk block change, which is the trace of a duplication or chunk exploit attempt. Look at the coordinates and the players online at that time (CoreProtect).",
                    "Ces messages ne sont pas attribués à un joueur : le serveur a rejeté une entité dupliquée ou un changement de bloc dans un chunk lointain, trace d’une tentative de duplication ou d’exploit de chunk. Regardez les coordonnées et les joueurs connectés à ce moment (CoreProtect)."));
            report.AppendLine();
            report.AppendLine("== " + AppLanguage.Text("Reconnections and rejected packets", "Reconnexions et paquets rejetés") + " ==");
            var rows = new List<KeyValuePair<int, string>>();
            foreach (var pair in players)
            {
                int burst = pair.Value.Logins.Count >= BurstLogins ? MaxBurst(pair.Value.Logins) : pair.Value.Logins.Count;
                bool bursting = burst >= BurstLogins, exploit = pair.Value.Exploit >= ExploitKicks;
                if (bursting)
                    findings.Add(AntiCheatAnalysis.Finding(pair.Key, "dupe-reconnect", burst + AppLanguage.Text(" logins within 10 minutes (connection-loss duplication pattern, or an unstable network)", " connexions en 10 minutes (schéma de duplication par coupure de connexion, ou réseau instable)")));
                if (exploit)
                    findings.Add(AntiCheatAnalysis.Finding(pair.Key, "log-exploit", pair.Value.Exploit + AppLanguage.Text(" disconnections for invalid or flooded packets (", " déconnexions pour paquets invalides ou en rafale (") + pair.Value.LastReason + ")"));
                if (bursting || exploit)
                    rows.Add(new KeyValuePair<int, string>(burst + pair.Value.Exploit * 3, "(!) " + pair.Key + " | " + burst + AppLanguage.Text(" logins / 10 min | ", " connexions / 10 min | ") + pair.Value.Exploit + AppLanguage.Text(" rejected-packet kicks", " kicks paquets rejetés")));
            }
            foreach (var row in rows.OrderByDescending(r => r.Key).Take(30)) report.AppendLine(row.Value);
            if (rows.Count == 0) report.AppendLine(AppLanguage.Text("Nothing abnormal found.", "Rien d’anormal trouvé."));
            report.AppendLine(AppLanguage.Text(
                "(!) = " + BurstLogins + "+ logins in 10 minutes, or " + ExploitKicks + "+ disconnections caused by invalid packets, spam or decoder errors. Disconnect-timing duplications and crash exploits leave exactly this trace, but a bad connection or a proxy produces it too.",
                "(!) = " + BurstLogins + " connexions ou plus en 10 minutes, ou " + ExploitKicks + " déconnexions ou plus dues à des paquets invalides, du spam ou des erreurs de décodage. Les duplications par coupure de connexion et les exploits de crash laissent cette trace, mais une mauvaise connexion ou un proxy aussi."));
        }

        // Comptes partageant une adresse IP : un compte lié à un joueur déjà très suspect reçoit un indice faible (jamais un verdict : foyers, écoles et partages de connexion existent).
        internal void AppendLinks(StringBuilder report, List<AntiCheatSignal> findings)
        {
            report.AppendLine().AppendLine("== " + AppLanguage.Text("Accounts sharing an IP address", "Comptes partageant une adresse IP") + " ==");
            var groups = ipNames.Where(p => p.Value.Count >= 2 && p.Value.Count <= 8 && !PrivateOrLocal(p.Key)).ToList();
            if (groups.Count == 0) { report.AppendLine(AppLanguage.Text("No account shares an IP address in the logs read.", "Aucun compte ne partage d’adresse IP dans les logs lus.")); return; }
            var strong = new HashSet<string>(findings.Where(f => f.Weight >= 2 && f.Key != "alt-link").Select(f => f.Name), StringComparer.OrdinalIgnoreCase);
            foreach (var group in groups.OrderByDescending(g => g.Value.Count(n => strong.Contains(n))).ThenByDescending(g => g.Value.Count).Take(40))
            {
                var flagged = group.Value.Where(n => strong.Contains(n)).ToList();
                report.AppendLine((flagged.Count > 0 ? "(!) " : "    ") + Mask(group.Key) + " | " + string.Join(", ", group.Value.OrderBy(n => n, StringComparer.OrdinalIgnoreCase)));
                if (flagged.Count == 0) continue;
                foreach (string other in group.Value.Where(n => !strong.Contains(n)))
                    findings.Add(AntiCheatAnalysis.Finding(other, "alt-link", AppLanguage.Text("Same IP address as flagged account ", "Même adresse IP que le compte signalé ") + flagged[0]));
            }
            report.AppendLine(AppLanguage.Text(
                "(!) = at least one account of the group is already suspicious. Shared homes, schools, mobile networks and VPNs also share addresses. Useful to spot ban evasion, never proof by itself. Addresses are masked and not saved.",
                "(!) = au moins un compte du groupe est déjà suspect. Foyers, écoles, réseaux mobiles et VPN partagent aussi des adresses. Utile pour repérer un contournement de ban, jamais une preuve en soi. Les adresses sont masquées et non enregistrées."));
        }
    }

    // Audit de configuration : réglages qui rendent la détection aveugle ou rouvrent des failles de duplication connues.
    internal static class AntiCheatAudit
    {
        private static readonly string[] AntiCheatPlugins = { "grim", "vulcan", "matrix", "nocheatplus", "spartan", "themis", "intave", "negativity", "godseye" };
        private static readonly string[] LoggerPlugins = { "coreprotect", "logblock", "prism", "ledger" };

        private static string ReadText(SftpClient sftp, string path)
        {
            if (!sftp.Exists(path) || sftp.GetAttributes(path).Size > 2 * 1024 * 1024) return null;
            using (var stream = new MemoryStream())
            {
                sftp.DownloadFile(path, stream);
                return Encoding.UTF8.GetString(stream.ToArray());
            }
        }

        private static string Property(string text, string key)
        {
            if (text == null) return null;
            Match match = Regex.Match(text, @"^\s*" + Regex.Escape(key) + @"\s*=\s*(.*?)\s*$", RegexOptions.Multiline | RegexOptions.CultureInvariant);
            return match.Success ? match.Groups[1].Value : null;
        }

        private static string Yaml(string text, string key)
        {
            if (text == null) return null;
            Match match = Regex.Match(text, @"^[ \t]*" + Regex.Escape(key) + @":[ \t]*([^\s#]+)", RegexOptions.Multiline | RegexOptions.CultureInvariant);
            return match.Success ? match.Groups[1].Value.Trim('"', '\'') : null;
        }

        private static string YamlBlock(string text, string block, string key)
        {
            if (text == null) return null;
            int start = text.IndexOf(block + ":", StringComparison.Ordinal);
            if (start < 0) return null;
            return Yaml(text.Substring(start + block.Length + 1, Math.Min(800, text.Length - start - block.Length - 1)), key);
        }

        internal static void Append(StringBuilder report, SftpClient sftp, string root)
        {
            report.AppendLine().AppendLine("== " + AppLanguage.Text("Configuration audit (detection blind spots and dupe fixes)", "Audit de configuration (angles morts de détection et correctifs de duplication)") + " ==");
            var lines = new List<string>();
            string properties = ReadText(sftp, root + "/server.properties");
            string global = ReadText(sftp, root + "/config/paper-global.yml") ?? ReadText(sftp, root + "/paper.yml");
            string world = ReadText(sftp, root + "/config/paper-world-defaults.yml") ?? ReadText(sftp, root + "/paper.yml");
            string spigot = ReadText(sftp, root + "/spigot.yml");
            bool modded = false;
            try { modded = sftp.Exists(root + "/mods") && sftp.ListDirectory(root + "/mods").Any(f => f.IsRegularFile && f.Name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)); }
            catch (Renci.SshNet.Common.SshException ex) { Form_connection.LogToFile("Anti-cheat audit could not list mods: " + ex.Message); }
            if (modded)
                lines.Add("[i] " + AppLanguage.Text("Modded server (mods folder): Grim and Vulcan only exist for Bukkit/Paper (Grim also for Fabric), so no external alert can be read on Forge/NeoForge. Mod mechanics (jetpacks, machines, custom enchantments) can trigger false hints: read the reasons before concluding.", "Serveur moddé (dossier mods) : Grim et Vulcan n’existent que pour Bukkit/Paper (Grim aussi pour Fabric), donc aucune alerte externe ne peut être lue sur Forge/NeoForge. Les mécaniques de mods (jetpacks, machines, enchantements personnalisés) peuvent donner de faux indices : lisez les raisons avant de conclure."));
            if (Property(properties, "online-mode") == "false")
                lines.Add("(!) online-mode=false : " + AppLanguage.Text("names and UUIDs can be spoofed and bans evaded. Acceptable only behind a proxy (Velocity/BungeeCord) with a firewall and secure forwarding.", "les pseudos et UUID peuvent être usurpés et les bans contournés. Acceptable seulement derrière un proxy (Velocity/BungeeCord) avec pare-feu et transfert sécurisé."));
            if (Property(properties, "allow-flight") == "true")
                lines.Add((modded ? "[i] " : "(!) ") + "allow-flight=true : " + AppLanguage.Text("the vanilla \"floating too long\" kick is disabled, so the log-based fly detection is blind. Rely on the collector's hover indicator or leave it false.", "le kick vanilla « floating too long » est désactivé : la détection de vol par les logs est aveugle. Appuyez-vous sur l’indicateur de sur-place du collecteur ou laissez false.") + (modded ? AppLanguage.Text(" On a modpack this is usually required by flight, jetpack or elytra mods: keep it.", " Sur un modpack, c’est généralement nécessaire aux mods de vol, jetpack ou élytres : gardez-le.") : ""));
            if (Property(properties, "enforce-secure-profile") == "false")
                lines.Add("[i] enforce-secure-profile=false : " + AppLanguage.Text("chat messages are not signed, so spoofed chat is possible.", "les messages ne sont pas signés, le chat usurpé est possible."));
            if (Property(properties, "enable-command-block") == "true")
                lines.Add("[i] enable-command-block=true : " + AppLanguage.Text("command blocks run with server rights; check who can place them.", "les command blocks s’exécutent avec les droits du serveur ; vérifiez qui peut en poser."));
            foreach (string key in new[] { "allow-piston-duplication", "allow-headless-pistons", "allow-permanent-block-break-exploits", "allow-unsafe-end-portal-teleportation" })
                if (Yaml(global, key) == "true")
                    lines.Add("(!) " + key + ": true : " + AppLanguage.Text("re-enables a known duplication or block exploit. Set it to false in config/paper-global.yml.", "réactive une duplication ou un exploit de blocs connu. Mettez false dans config/paper-global.yml."));
            string xray = YamlBlock(world, "anti-xray", "enabled");
            if (xray == "false")
                lines.Add("[i] anti-xray: " + AppLanguage.Text("Paper's built-in anti-xray is disabled. Enabling it (engine-mode 2) hides ores from x-ray clients, which no statistic can do.", "l’anti-xray intégré de Paper est désactivé. L’activer (engine-mode 2) cache les minerais aux clients x-ray, ce qu’aucune statistique ne peut faire."));
            double multiplier;
            string quick = Yaml(spigot, "moved-too-quickly-multiplier");
            if (quick != null && double.TryParse(quick, NumberStyles.Float, CultureInfo.InvariantCulture, out multiplier) && multiplier > 10)
                lines.Add("(!) moved-too-quickly-multiplier: " + quick + " : " + AppLanguage.Text("above the default 10; speed checks are loosened.", "supérieur à la valeur par défaut 10 ; les contrôles de vitesse sont relâchés."));
            double threshold;
            string wrong = Yaml(spigot, "moved-wrongly-threshold");
            if (wrong != null && double.TryParse(wrong, NumberStyles.Float, CultureInfo.InvariantCulture, out threshold) && threshold > 0.0625)
                lines.Add("(!) moved-wrongly-threshold: " + wrong + " : " + AppLanguage.Text("above the default 0.0625; movement checks are loosened.", "supérieur à la valeur par défaut 0,0625 ; les contrôles de déplacement sont relâchés."));
            try
            {
                var plugins = sftp.Exists(root + "/plugins") ? sftp.ListDirectory(root + "/plugins").Where(f => f.IsRegularFile && f.Name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)).Select(f => f.Name.ToLowerInvariant()).Take(500).ToList() : new List<string>();
                if (plugins.Count > 0)
                {
                    if (!plugins.Any(p => AntiCheatPlugins.Any(a => p.Contains(a))))
                        lines.Add("[i] " + AppLanguage.Text("No known packet-level anti-cheat plugin (Grim, Vulcan, Matrix...) found: ServerHome observes and ranks, it does not block in real time. A plugin like Grim adds weighted signals when it prints its alerts to the console.", "Aucun plugin anti-cheat au niveau des paquets (Grim, Vulcan, Matrix...) trouvé : ServerHome observe et classe, il ne bloque pas en temps réel. Un plugin comme Grim ajoute des signaux pondérés s’il affiche ses alertes dans la console."));
                    if (!plugins.Any(p => LoggerPlugins.Any(a => p.Contains(a))))
                        lines.Add("[i] " + AppLanguage.Text("No block/container logger (CoreProtect, LogBlock...) found: a duplication cannot be traced or rolled back afterwards.", "Aucun journal de blocs/conteneurs (CoreProtect, LogBlock...) trouvé : une duplication ne peut être ni retracée ni annulée après coup."));
                }
            }
            catch (Renci.SshNet.Common.SshException ex) { Form_connection.LogToFile("Anti-cheat audit could not list plugins: " + ex.Message); }
            if (lines.Count == 0) lines.Add(AppLanguage.Text("No risky setting found in the files that could be read.", "Aucun réglage risqué trouvé dans les fichiers lisibles."));
            foreach (string line in lines) report.AppendLine(line);
            report.AppendLine(AppLanguage.Text("Read-only: nothing is changed on the server. Keep Paper up to date, most known duplications are fixed in recent builds.", "Lecture seule : rien n’est modifié sur le serveur. Gardez Paper à jour : la plupart des duplications connues sont corrigées dans les builds récents."));
        }
    }
}
