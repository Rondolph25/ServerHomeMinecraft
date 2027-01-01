using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Renci.SshNet;
using Renci.SshNet.Sftp;

namespace ProjetInfo
{
    // Fichiers de statistiques d’avant 1.13 (« stat.walkOneCm », « stat.mineBlock.minecraft.stone »...) convertis au format actuel pour que toutes les analyses fonctionnent quelle que soit la version.
    internal static class AntiCheatLegacyStats
    {
        private const int MaxEntries = 20000;
        private static readonly Regex Entry = new Regex("\"stat\\.(?<key>[A-Za-z0-9_.:\\-]{1,120})\"\\s*:\\s*(?<value>\\d{1,18})", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex Modern = new Regex("\"stats\"\\s*:", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex Camel = new Regex("(?<=[a-z0-9])(?=[A-Z])", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly KeyValuePair<string, string>[] Categories =
        {
            new KeyValuePair<string, string>("mineBlock.", "minecraft:mined"), new KeyValuePair<string, string>("useItem.", "minecraft:used"),
            new KeyValuePair<string, string>("craftItem.", "minecraft:crafted"), new KeyValuePair<string, string>("pickup.", "minecraft:picked_up"),
            new KeyValuePair<string, string>("drop.", "minecraft:dropped"), new KeyValuePair<string, string>("breakItem.", "minecraft:broken"),
            new KeyValuePair<string, string>("killEntity.", "minecraft:killed"), new KeyValuePair<string, string>("entityKilledBy.", "minecraft:killed_by")
        };

        internal static bool IsLegacy(string text) { return !Modern.IsMatch(text) && Entry.IsMatch(text); }

        private static string ItemId(string rest)
        {
            if (rest.StartsWith("minecraft.", StringComparison.Ordinal)) return "minecraft:" + rest.Substring(10);
            int dot = rest.IndexOf('.');
            return dot > 0 ? rest.Substring(0, dot) + ":" + rest.Substring(dot + 1) : "minecraft:" + rest;
        }

        internal static PlayerStatisticsFile Convert(string text)
        {
            var file = new PlayerStatisticsFile { Stats = new Dictionary<string, Dictionary<string, long>>() };
            int entries = 0;
            foreach (Match match in Entry.Matches(text))
            {
                if (++entries > MaxEntries) break;
                long value;
                if (!long.TryParse(match.Groups["value"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out value)) continue;
                string key = match.Groups["key"].Value, category = "minecraft:custom", id = null;
                foreach (var pair in Categories)
                    if (key.StartsWith(pair.Key, StringComparison.Ordinal)) { category = pair.Value; id = ItemId(key.Substring(pair.Key.Length)); break; }
                if (id == null) id = "minecraft:" + Camel.Replace(key, "_").ToLowerInvariant();
                Dictionary<string, long> values;
                if (!file.Stats.TryGetValue(category, out values)) file.Stats[category] = values = new Dictionary<string, long>();
                values[id] = value;
            }
            if (file.Stats.Count == 0) throw new InvalidDataException("Unsupported statistics format.");
            return file;
        }
    }

    // Progression (advancements) : un joueur ne peut pas avoir terminé l’étape d’un monde qu’il n’a jamais visité, ni atteint l’End en quelques minutes, ni débloqué des dizaines de succès à la seconde.
    internal static class AntiCheatAdvancements
    {
        private const int MaxFiles = 1000, BurstLimit = 25;
        private const long MaxBytes = 4L * 1024 * 1024;
        private static readonly TimeSpan RushEnd = TimeSpan.FromMinutes(30), RushDragon = TimeSpan.FromMinutes(60);
        private static readonly Regex Entry = new Regex("\"(?<id>[a-z0-9_.\\-]+:[a-z0-9_./\\-]+)\"\\s*:\\s*\\{\\s*\"criteria\"\\s*:\\s*\\{(?<crit>[^{}]*)\\}\\s*,\\s*\"done\"\\s*:\\s*(?<done>true|false)", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex Stamp = new Regex(@"(\d{4})-(\d{2})-(\d{2}) (\d{2}):(\d{2}):(\d{2}) ([+-])(\d{2})(\d{2})", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private sealed class Done { internal DateTime First, Last; }

        private static bool TryStamp(Match m, out DateTime utc)
        {
            utc = default(DateTime);
            try
            {
                var local = new DateTime(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture),
                    int.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture), int.Parse(m.Groups[5].Value, CultureInfo.InvariantCulture), int.Parse(m.Groups[6].Value, CultureInfo.InvariantCulture), DateTimeKind.Unspecified);
                var offset = new TimeSpan(int.Parse(m.Groups[8].Value, CultureInfo.InvariantCulture), int.Parse(m.Groups[9].Value, CultureInfo.InvariantCulture), 0);
                utc = DateTime.SpecifyKind(m.Groups[7].Value == "-" ? local + offset : local - offset, DateTimeKind.Utc);
                return true;
            }
            catch (ArgumentOutOfRangeException) { return false; }
        }

        // Retourne les constats (clé, libellé) d’un fichier de progression ; fonction pure pour pouvoir la tester.
        internal static List<KeyValuePair<string, string>> Evaluate(string text)
        {
            var result = new List<KeyValuePair<string, string>>();
            var done = new Dictionary<string, Done>(StringComparer.Ordinal);
            foreach (Match match in Entry.Matches(text))
            {
                string id = match.Groups["id"].Value;
                if (match.Groups["done"].Value != "true" || !id.StartsWith("minecraft:", StringComparison.Ordinal) || id.StartsWith("minecraft:recipes/", StringComparison.Ordinal)) continue;
                var entry = new Done { First = DateTime.MaxValue, Last = DateTime.MinValue };
                foreach (Match stamp in Stamp.Matches(match.Groups["crit"].Value))
                {
                    DateTime utc;
                    if (!TryStamp(stamp, out utc)) continue;
                    if (utc < entry.First) entry.First = utc;
                    if (utc > entry.Last) entry.Last = utc;
                }
                done[id] = entry;
            }
            if (done.Count == 0) return result;
            Func<string, bool> has = id => done.ContainsKey("minecraft:" + id);
            string skipped = done.Keys.Where(k => k.StartsWith("minecraft:nether/", StringComparison.Ordinal)).OrderBy(k => k, StringComparer.Ordinal).FirstOrDefault();
            if (skipped != null && !has("story/enter_the_nether"))
                result.Add(new KeyValuePair<string, string>("adv-impossible", AppLanguage.Text("Nether advancement completed without ever entering the Nether (", "Succès du Nether obtenu sans jamais être entré dans le Nether (") + skipped.Substring(10) + ")"));
            skipped = done.Keys.Where(k => k.StartsWith("minecraft:end/", StringComparison.Ordinal)).OrderBy(k => k, StringComparer.Ordinal).FirstOrDefault();
            if (skipped != null && !has("story/enter_the_end"))
                result.Add(new KeyValuePair<string, string>("adv-impossible", AppLanguage.Text("End advancement completed without ever entering the End (", "Succès de l’End obtenu sans jamais être entré dans l’End (") + skipped.Substring(10) + ")"));
            DateTime start = done.Values.Min(d => d.First);
            Done end, dragon;
            if (start != DateTime.MaxValue && done.Count >= 3)
            {
                if (done.TryGetValue("minecraft:story/enter_the_end", out end) && end.Last != DateTime.MinValue && end.Last - start < RushEnd)
                    result.Add(new KeyValuePair<string, string>("adv-rush", AppLanguage.Text("The End reached ", "L’End atteint ") + Math.Max(0, (int)(end.Last - start).TotalMinutes) + AppLanguage.Text(" min after the first advancement", " min après le premier succès")));
                else if (done.TryGetValue("minecraft:end/kill_dragon", out dragon) && dragon.Last != DateTime.MinValue && dragon.Last - start < RushDragon)
                    result.Add(new KeyValuePair<string, string>("adv-rush", AppLanguage.Text("Ender Dragon killed ", "Dragon tué ") + Math.Max(0, (int)(dragon.Last - start).TotalMinutes) + AppLanguage.Text(" min after the first advancement", " min après le premier succès")));
            }
            int burst = done.Values.Where(d => d.Last != DateTime.MinValue).GroupBy(d => d.Last.Ticks / TimeSpan.TicksPerMinute).Select(g => g.Count()).DefaultIfEmpty(0).Max();
            if (burst >= BurstLimit)
                result.Add(new KeyValuePair<string, string>("adv-burst", burst + AppLanguage.Text(" advancements unlocked within the same minute (granted by command or exploit)", " succès débloqués dans la même minute (donnés par commande ou exploit)")));
            return result;
        }

        internal static void Append(StringBuilder report, SftpClient sftp, string root, string world, Dictionary<string, string> names, List<AntiCheatSignal> findings)
        {
            report.AppendLine().AppendLine("== " + AppLanguage.Text("Progression (advancements)", "Progression (succès)") + " ==");
            string directory = root + "/" + world + "/advancements";
            if (!sftp.Exists(directory)) { report.AppendLine(AppLanguage.Text("No advancements folder (Minecraft before 1.12).", "Aucun dossier de succès (Minecraft d’avant la 1.12).")); return; }
            int read = 0, flagged = 0;
            var rows = new List<string>();
            foreach (ISftpFile file in sftp.ListDirectory(directory).Where(f => f.IsRegularFile && Regex.IsMatch(f.Name, @"\A[0-9a-fA-F\-]{36}\.json\z") && f.Length <= MaxBytes).Take(MaxFiles))
            {
                string uuid = file.Name.Substring(0, 36), name;
                if (!names.TryGetValue(uuid, out name) || !Regex.IsMatch(name, @"\A[A-Za-z0-9_]{1,16}\z")) continue;
                string text;
                try { text = Encoding.UTF8.GetString(AntiCheatAnalysis.Download(sftp, file.FullName)); }
                catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is Renci.SshNet.Common.SshException)
                { Form_connection.LogToFile("Anti-cheat advancements scan skipped a file: " + ex.Message); continue; }
                read++;
                foreach (var finding in Evaluate(text))
                {
                    var signal = AntiCheatAnalysis.Finding(name, finding.Key, finding.Value);
                    signal.Uuid = uuid;
                    findings.Add(signal);
                    rows.Add("(!) " + name + " | " + finding.Value);
                    flagged++;
                }
            }
            report.AppendLine(AppLanguage.Text("Progression files read: ", "Fichiers de progression lus : ") + read);
            if (flagged == 0) report.AppendLine(AppLanguage.Text("No impossible progression found.", "Aucune progression impossible trouvée."));
            foreach (string row in rows.Take(40)) report.AppendLine(row);
            report.AppendLine(AppLanguage.Text(
                "(!) = a Nether or End advancement without having entered that dimension, the End reached less than 30 minutes (or the dragon killed less than 60 minutes) after the first advancement, or " + BurstLimit + "+ advancements in one minute. Datapacks, advancement commands by staff and servers whose world was reset can produce this; operators are ignored.",
                "(!) = un succès du Nether ou de l’End sans être entré dans cette dimension, l’End atteint moins de 30 minutes (ou le dragon tué moins de 60 minutes) après le premier succès, ou " + BurstLimit + " succès ou plus en une minute. Les datapacks, les commandes de succès du staff et les mondes réinitialisés peuvent le provoquer ; les opérateurs sont ignorés."));
        }
    }

    // Rapports de crash du serveur : un crash qui survient pendant le traitement d’un joueur (« Ticking entity » + joueur) est la signature d’un exploit de crash, mais aussi parfois d’un bug de mod.
    internal static class AntiCheatCrashes
    {
        private const int MaxFiles = 10;
        private const long MaxBytes = 512L * 1024;
        private static readonly TimeSpan Window = TimeSpan.FromDays(30);
        private static readonly Regex Description = new Regex(@"^Description:[ \t]*(?<d>[^\r\n]{1,160})", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.Multiline);
        private static readonly Regex PlayerType = new Regex(@"Entity Type:[^\r\n]*(?:minecraft:player|EntityPlayerMP|ServerPlayer)", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex EntityName = new Regex(@"Entity Name:[ \t]*(?<n>[A-Za-z0-9_]{1,16})[ \t]*\r?$", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.Multiline);

        internal static string DescriptionOf(string text)
        {
            Match match = Description.Match(text);
            return match.Success ? new string(match.Groups["d"].Value.Where(c => !char.IsControl(c)).ToArray()).Trim() : null;
        }

        // Nom du joueur en cours de traitement au moment du crash, ou null.
        internal static string PlayerOf(string text)
        {
            Match type = PlayerType.Match(text);
            if (!type.Success) return null;
            int end = Math.Min(text.Length, type.Index + 600);
            Match name = EntityName.Match(text.Substring(type.Index, end - type.Index));
            return name.Success ? name.Groups["n"].Value : null;
        }

        internal static void Append(StringBuilder report, SftpClient sftp, string root, List<AntiCheatSignal> findings)
        {
            report.AppendLine().AppendLine("== " + AppLanguage.Text("Server crash reports", "Rapports de crash du serveur") + " ==");
            string directory = root + "/crash-reports";
            if (!sftp.Exists(directory)) { report.AppendLine(AppLanguage.Text("No crash report folder: the server did not crash.", "Aucun dossier de rapports de crash : le serveur n’a pas planté.")); return; }
            DateTime limit = DateTime.UtcNow - Window;
            var files = sftp.ListDirectory(directory).Where(f => f.IsRegularFile && f.Name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) && f.LastWriteTimeUtc >= limit && f.Length <= MaxBytes)
                .OrderByDescending(f => f.LastWriteTimeUtc).Take(MaxFiles).ToList();
            if (files.Count == 0) { report.AppendLine(AppLanguage.Text("No crash in the last 30 days.", "Aucun crash dans les 30 derniers jours.")); return; }
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (ISftpFile file in files)
            {
                string text;
                try { text = Encoding.UTF8.GetString(AntiCheatAnalysis.Download(sftp, file.FullName)); }
                catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is Renci.SshNet.Common.SshException)
                { Form_connection.LogToFile("Anti-cheat crash scan skipped a file: " + ex.Message); continue; }
                string description = DescriptionOf(text) ?? "?", player = PlayerOf(text);
                string when = file.LastWriteTimeUtc.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
                report.AppendLine((player != null ? "(!) " : "    ") + when + " UTC | " + description + (player != null ? " | " + player : ""));
                if (player == null) continue;
                int count; counts.TryGetValue(player, out count); counts[player] = count + 1;
                if (count > 0) continue;
                var signal = AntiCheatAnalysis.Finding(player, "crash-player", AppLanguage.Text("Server crash while processing this player (", "Crash du serveur pendant le traitement de ce joueur (") + description + ", " + when + " UTC)");
                signal.Time = file.LastWriteTimeUtc;
                findings.Add(signal);
            }
            report.AppendLine(AppLanguage.Text(
                "(!) = the crash report names a player as the entity being processed. That is the signature of a crash exploit (invalid item, packet or entity data), but a mod or plugin bug triggered by that player's gear gives the same report: check the stack trace before blaming the player.",
                "(!) = le rapport de crash désigne un joueur comme entité en cours de traitement. C’est la signature d’un exploit de crash (objet, paquet ou donnée d’entité invalide), mais un bug de mod ou de plugin déclenché par l’équipement du joueur donne le même rapport : lisez la pile d’appels avant d’accuser le joueur."));
        }
    }
}
