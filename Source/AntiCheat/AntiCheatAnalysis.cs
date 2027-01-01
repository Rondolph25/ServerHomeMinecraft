using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Renci.SshNet;
using Renci.SshNet.Sftp;

namespace ProjetInfo
{
    // Analyse en lecture seule des logs et statistiques du serveur : indices de vitesse, vol, attaques invalides et x-ray.
    internal static class AntiCheatAnalysis
    {
        private const int MaxLogFiles = 10, MaxStatsFiles = 1000;
        private const long MaxLogBytes = 50L * 1024 * 1024, MaxCompressedBytes = 10L * 1024 * 1024;
        private const int MinBulk = 1500, MinRare = 8;
        private const double Floor = 0.03, RelativeFactor = 3;
        private static readonly string[] OverworldBulk = { "stone", "deepslate", "granite", "diorite", "andesite", "tuff" };
        private static readonly string[] OverworldRare = { "diamond_ore", "deepslate_diamond_ore", "emerald_ore", "deepslate_emerald_ore" };
        private static readonly string[] NetherBulk = { "netherrack", "basalt", "blackstone" };
        private static readonly string[] NetherRare = { "ancient_debris" };
        private static readonly Regex LogEvent = new Regex(
            @"\]: (?:(?<name>[A-Za-z0-9_]{1,16}) (?<event>moved too quickly!|moved wrongly!|was kicked for floating too long!)|(?:Player )?(?<name2>[A-Za-z0-9_]{1,16}) tried to attack an invalid entity)",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private sealed class LogCounts { internal int Quick, Wrong, Floating, Invalid; }
        private sealed class MiningRow { internal string Name; internal long Bulk, Rare; internal double Ratio, Factor; }

        // quick = contrôle périodique automatique : seulement latest.log et les statistiques, sans audit ni relecture des inventaires (planifiée à part).
        internal static string Run(AntiCheatEndpoint endpoint, List<AntiCheatSignal> findings = null, bool quick = false)
        {
            findings = findings ?? new List<AntiCheatSignal>();
            var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var report = new StringBuilder();
            using (var lease = SshHub.Sftp(endpoint.Connection, 15))
            {
                var sftp = lease.Client;
                string root = endpoint.Directory;
                string cache = root + "/usercache.json";
                if (sftp.Exists(cache))
                {
                    try { foreach (var record in PlayerInformationDialog.ReadPlayers(root)) names[record.Uuid] = record.Name; }
                    catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is System.Runtime.Serialization.SerializationException)
                    { Form_connection.LogToFile("Anti-cheat analysis could not read player names: " + ex.Message); }
                }
                int files;
                var forensics = new AntiCheatForensics();
                var logs = ScanLogs(sftp, root, forensics, quick ? 1 : MaxLogFiles, out files);
                AppendLogs(report, logs, files, findings);
                if (forensics.LagIgnored > 0)
                    report.AppendLine(AppLanguage.Text(forensics.LagIgnored + " movement message(s) ignored: the server was lagging (\"Can't keep up\" in the 15 s before).", forensics.LagIgnored + " message(s) de déplacement ignoré(s) : le serveur était en retard (« Can't keep up » dans les 15 s précédentes)."));
                report.AppendLine();
                forensics.Append(report, findings);
                report.AppendLine();
                forensics.External.Append(report, findings);
                report.AppendLine();
                string world = PlayerInformationDialog.ReadWorldName(sftp, root);
                var operators = ReadOperators(sftp, root);
                AppendMining(report, sftp, root + "/" + world + "/stats", names, findings, endpoint, operators);
                if (!quick) AntiCheatAdvancements.Append(report, sftp, root, world, names, findings);
                // Les op ont le créatif, WorldEdit et le vol : leurs statistiques et leur progression ne prouvent rien.
                int exempt = findings.RemoveAll(f => operators.Contains(f.Name) && (f.Key == "xray" || f.Key.StartsWith("stat-", StringComparison.Ordinal) || f.Key.StartsWith("trend-", StringComparison.Ordinal) || f.Key.StartsWith("adv-", StringComparison.Ordinal)));
                if (exempt > 0) report.AppendLine(AppLanguage.Text(exempt + " statistics-based finding(s) ignored for server operators.", exempt + " constat(s) fondé(s) sur les statistiques ignoré(s) pour les opérateurs du serveur."));
                if (!quick)
                    using (var store = new AntiCheatStore(endpoint)) AntiCheatInventory.Append(report, sftp, store, root, world, names, findings);
                forensics.AppendLinks(report, findings);
                if (!quick) AntiCheatCrashes.Append(report, sftp, root, findings);
                if (!quick) AntiCheatAudit.Append(report, sftp, root);
            }
            return report.ToString();
        }

        private static HashSet<string> ReadOperators(SftpClient sftp, string root)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string path = root + "/ops.json";
            try
            {
                if (!sftp.Exists(path) || sftp.GetAttributes(path).Size > 1024 * 1024) return set;
                foreach (Match match in Regex.Matches(Encoding.UTF8.GetString(Download(sftp, path)), "\"name\"\\s*:\\s*\"(?<n>[A-Za-z0-9_]{1,16})\"")) set.Add(match.Groups["n"].Value);
            }
            catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is Renci.SshNet.Common.SshException)
            { Form_connection.LogToFile("Anti-cheat analysis could not read the operator list: " + ex.Message); }
            return set;
        }

        private static Dictionary<string, LogCounts> ScanLogs(SftpClient sftp, string root, AntiCheatForensics forensics, int maxFiles, out int files)
        {
            var counts = new Dictionary<string, LogCounts>(StringComparer.OrdinalIgnoreCase);
            files = 0;
            string dir = root + "/logs";
            if (!sftp.Exists(dir)) return counts;
            var candidates = sftp.ListDirectory(dir).Where(f => f.IsRegularFile && (f.Name == "latest.log" || Regex.IsMatch(f.Name, @"\A[\w.\-]+\.log\.gz\z")))
                .OrderByDescending(f => f.LastWriteTimeUtc).Take(maxFiles).ToList();
            foreach (ISftpFile file in candidates)
            {
                bool compressed = file.Name.EndsWith(".gz", StringComparison.Ordinal);
                if (compressed ? file.Length > MaxCompressedBytes : file.Length > MaxLogBytes) continue;
                Match dated = Regex.Match(file.Name, @"\A(\d{4})-(\d{2})-(\d{2})-");
                DateTime day = file.LastWriteTimeUtc;
                if (dated.Success)
                {
                    try { day = new DateTime(int.Parse(dated.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(dated.Groups[2].Value, CultureInfo.InvariantCulture), int.Parse(dated.Groups[3].Value, CultureInfo.InvariantCulture)); }
                    catch (ArgumentOutOfRangeException) { }
                }
                forensics.BeginFile(day);
                using (var remote = sftp.OpenRead(file.FullName))
                using (Stream stream = compressed ? (Stream)new GZipStream(remote, CompressionMode.Decompress) : remote)
                    CountEvents(stream, counts, forensics);
                files++;
            }
            return counts;
        }

        private static void CountEvents(Stream stream, Dictionary<string, LogCounts> counts, AntiCheatForensics forensics)
        {
            long read = 0;
            using (var reader = new StreamReader(stream, Encoding.UTF8, true, 65536))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    read += line.Length + 1;
                    if (read > MaxLogBytes) return;
                    forensics.Feed(line);
                    if (line.IndexOf("moved ", StringComparison.Ordinal) < 0 && line.IndexOf("floating", StringComparison.Ordinal) < 0 && line.IndexOf("invalid entity", StringComparison.Ordinal) < 0) continue;
                    Match match = LogEvent.Match(line);
                    if (!match.Success) continue;
                    string name = match.Groups["name"].Success ? match.Groups["name"].Value : match.Groups["name2"].Value;
                    if (match.Groups["event"].Success && forensics.Lagging(line)) { forensics.LagIgnored++; continue; }
                    LogCounts entry;
                    if (!counts.TryGetValue(name, out entry)) counts[name] = entry = new LogCounts();
                    switch (match.Groups["event"].Success ? match.Groups["event"].Value : "")
                    {
                        case "moved too quickly!": entry.Quick++; break;
                        case "moved wrongly!": entry.Wrong++; break;
                        case "was kicked for floating too long!": entry.Floating++; break;
                        default: entry.Invalid++; break;
                    }
                }
            }
        }

        internal static AntiCheatSignal Finding(string name, string kind, string label)
        {
            return new AntiCheatSignal { Name = name, Key = kind, Label = label, Category = AntiCheatFusion.Category(kind), Weight = AntiCheatFusion.Weight(kind), Time = DateTime.UtcNow };
        }

        private static void AppendLogs(StringBuilder report, Dictionary<string, LogCounts> counts, int files, List<AntiCheatSignal> findings)
        {
            report.AppendLine("== " + AppLanguage.Text("Server logs: speed, fly and invalid attacks", "Logs du serveur : vitesse, vol et attaques invalides") + " ==");
            report.AppendLine(AppLanguage.Text("Log files read: ", "Fichiers de logs lus : ") + files);
            if (counts.Count == 0) { report.AppendLine(AppLanguage.Text("No matching events found.", "Aucun événement correspondant trouvé.")); return; }
            report.AppendLine(AppLanguage.Text("Player | moved too quickly | moved wrongly | floating kicks | invalid attacks", "Joueur | déplacement trop rapide | déplacement incorrect | kicks vol | attaques invalides"));
            foreach (var pair in counts.OrderByDescending(p => p.Value.Floating * 10 + p.Value.Invalid * 10 + p.Value.Quick + p.Value.Wrong).Take(50))
            {
                LogCounts c = pair.Value;
                if (c.Invalid >= 1) findings.Add(Finding(pair.Key, "log-invalid", AppLanguage.Text("Invalid attacks in the logs (", "Attaques invalides dans les logs (") + c.Invalid + ")"));
                if (c.Floating >= 2) findings.Add(Finding(pair.Key, "log-floating", AppLanguage.Text("Kicked for floating in the logs (", "Kicks pour vol dans les logs (") + c.Floating + ")"));
                if (c.Quick >= 10) findings.Add(Finding(pair.Key, "log-quick", AppLanguage.Text("Moved too quickly in the logs (", "Déplacements trop rapides dans les logs (") + c.Quick + ")"));
                bool flag = c.Quick >= 10 || c.Floating >= 2 || c.Invalid >= 1;
                report.AppendLine((flag ? "(!) " : "    ") + pair.Key + " | " + c.Quick + " | " + c.Wrong + " | " + c.Floating + " | " + c.Invalid);
            }
            report.AppendLine(AppLanguage.Text("(!) = 10+ fast moves, 2+ floating kicks or any invalid attack. Lag, ender pearls, elytra boosts and vehicles also trigger these messages.",
                "(!) = 10 déplacements rapides ou plus, 2 kicks de vol ou plus, ou une attaque invalide. Lag, perles du Néant, boosts d’élytres et véhicules provoquent aussi ces messages."));
        }

        private static void AppendMining(StringBuilder report, SftpClient sftp, string statsDirectory, Dictionary<string, string> names, List<AntiCheatSignal> findings, AntiCheatEndpoint endpoint, ICollection<string> operators)
        {
            report.AppendLine("== " + AppLanguage.Text("X-ray indicator (mined blocks statistics)", "Indicateur x-ray (statistiques de blocs minés)") + " ==");
            if (!sftp.Exists(statsDirectory)) { report.AppendLine(AppLanguage.Text("No statistics folder found.", "Aucun dossier de statistiques trouvé.")); return; }
            var overworld = new Dictionary<string, long[]>(StringComparer.OrdinalIgnoreCase);
            var nether = new Dictionary<string, long[]>(StringComparer.OrdinalIgnoreCase);
            var profiles = new List<AntiCheatProfile>();
            var trend = new List<AntiCheatTrendPoint>();
            DateTime captured = DateTime.UtcNow;
            var files = sftp.ListDirectory(statsDirectory).Where(f => f.IsRegularFile && Regex.IsMatch(f.Name, @"\A[0-9a-fA-F\-]{36}\.json\z") && f.Length <= 10 * 1024 * 1024).Take(MaxStatsFiles).ToList();
            foreach (ISftpFile file in files)
            {
                string uuid = file.Name.Substring(0, 36);
                PlayerStatisticsFile stats;
                try { using (var stream = new MemoryStream(Download(sftp, file.FullName), false)) stats = ParseStats(stream); }
                catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is System.Runtime.Serialization.SerializationException)
                { Form_connection.LogToFile("Anti-cheat analysis skipped a statistics file: " + ex.Message); continue; }
                Dictionary<string, long> mined, custom, used;
                string name = names.ContainsKey(uuid) ? names[uuid] : uuid.Substring(0, 8);
                stats.Stats.TryGetValue("minecraft:custom", out custom);
                stats.Stats.TryGetValue("minecraft:used", out used);
                bool hasMined = stats.Stats.TryGetValue("minecraft:mined", out mined);
                if (custom != null) profiles.Add(AntiCheatProfile.From(name, custom, hasMined ? mined : null, used));
                long[] ow = hasMined ? new[] { Sum(mined, OverworldBulk), Sum(mined, OverworldRare) } : new long[2];
                long[] ne = hasMined ? new[] { Sum(mined, NetherBulk), Sum(mined, NetherRare) } : new long[2];
                if (custom != null) trend.Add(AntiCheatTrend.From(uuid, name, custom, hasMined ? mined : null, ow[0] + ne[0], ow[1] + ne[1], captured));
                if (!hasMined) continue;
                overworld[name] = ow;
                nether[name] = ne;
            }
            report.AppendLine(AppLanguage.Text("Statistics files read: ", "Fichiers de statistiques lus : ") + files.Count);
            AppendMiningSection(report, AppLanguage.Text("Overworld (diamond and emerald ore / stone)", "Overworld (minerai de diamant et d’émeraude / pierre)"), overworld, findings);
            AppendMiningSection(report, AppLanguage.Text("Nether (ancient debris / netherrack)", "Nether (débris antiques / netherrack)"), nether, findings);
            report.AppendLine(AppLanguage.Text(
                "(!) = ratio of at least 3% and 3 times the rest of the server, with at least " + MinBulk + " common blocks and " + MinRare + " rare ores mined. This is only an indicator: strip mining, caves, mods and small servers distort it. Compare with the player's world, mining logs or CoreProtect before any decision.",
                "(!) = ratio d’au moins 3 % et 3 fois celui du reste du serveur, avec au moins " + MinBulk + " blocs courants et " + MinRare + " minerais rares minés. Ce n’est qu’un indicateur : minage en tranchée, grottes, mods et petits serveurs le faussent. Comparez avec le monde du joueur, les logs de minage ou CoreProtect avant toute décision."));
            AntiCheatProfiles.Append(report, profiles, findings);
            AntiCheatTrend.Append(report, endpoint, trend, operators, findings);
        }

        internal static PlayerStatisticsFile ParseStats(Stream stream)
        {
            byte[] bytes;
            using (var copy = new MemoryStream()) { stream.CopyTo(copy); bytes = copy.ToArray(); }
            // Avant 1.13 : format plat « stat.walkOneCm » converti au format actuel.
            string text = Encoding.UTF8.GetString(bytes);
            if (AntiCheatLegacyStats.IsLegacy(text)) return AntiCheatLegacyStats.Convert(text);
            var serializer = new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(PlayerStatisticsFile),
                new System.Runtime.Serialization.Json.DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true });
            PlayerStatisticsFile file;
            using (var input = new MemoryStream(bytes, false)) file = (PlayerStatisticsFile)serializer.ReadObject(input);
            if (file == null || file.Stats == null || file.Stats.Any(pair => pair.Value == null)) throw new InvalidDataException("Unsupported statistics format.");
            return file;
        }

        internal static byte[] Download(SftpClient sftp, string path)
        {
            using (var stream = sftp.OpenRead(path))
            using (var result = new MemoryStream())
            {
                byte[] buffer = new byte[8192]; int count;
                while ((count = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (result.Length + count > 10 * 1024 * 1024) throw new InvalidDataException("File exceeds the inspection limit.");
                    result.Write(buffer, 0, count);
                }
                return result.ToArray();
            }
        }

        private static long Sum(Dictionary<string, long> mined, string[] blocks)
        {
            long total = 0;
            foreach (string block in blocks) { long value; if (mined.TryGetValue("minecraft:" + block, out value) && value > 0) total += value; }
            return total;
        }

        private static void AppendMiningSection(StringBuilder report, string title, Dictionary<string, long[]> totals, List<AntiCheatSignal> findings)
        {
            long totalBulk = totals.Values.Sum(v => v[0]), totalRare = totals.Values.Sum(v => v[1]);
            var rows = new List<MiningRow>();
            foreach (var pair in totals)
            {
                long bulk = pair.Value[0], rare = pair.Value[1];
                if (bulk < MinBulk || rare < MinRare) continue;
                long otherBulk = totalBulk - bulk;
                double reference = otherBulk > 0 ? Math.Max((double)(totalRare - rare) / otherBulk, 0.002) : 0.002;
                double ratio = (double)rare / bulk;
                rows.Add(new MiningRow { Name = pair.Key, Bulk = bulk, Rare = rare, Ratio = ratio, Factor = ratio / reference });
            }
            report.AppendLine().AppendLine(title);
            if (rows.Count == 0) { report.AppendLine(AppLanguage.Text("Not enough mining data.", "Pas assez de données de minage.")); return; }
            foreach (var row in rows.OrderByDescending(r => r.Factor).Take(30))
            {
                bool flagged = row.Ratio >= Floor && row.Factor >= RelativeFactor;
                if (flagged) findings.Add(Finding(row.Name, "xray", AppLanguage.Text("Abnormal ore ratio (x-ray indicator, x", "Ratio de minerais anormal (indicateur x-ray, x") + row.Factor.ToString("0.#", CultureInfo.CurrentCulture) + ")"));
                report.AppendLine((flagged ? "(!) " : "    ") + row.Name + " | " + row.Rare.ToString("N0", CultureInfo.CurrentCulture) + " / "
                    + row.Bulk.ToString("N0", CultureInfo.CurrentCulture) + " | " + (row.Ratio * 100).ToString("0.##", CultureInfo.CurrentCulture) + " % | x" + row.Factor.ToString("0.#", CultureInfo.CurrentCulture));
            }
        }
    }

    internal sealed class AntiCheatReportDialog : Form
    {
        internal AntiCheatReportDialog(string report, string title = null)
        {
            Text = title ?? AppLanguage.Text("Anti-cheat analysis (logs and statistics)", "Analyse anti-cheat (logs et statistiques)");
            ClientSize = new Size(900, 640); MinimumSize = new Size(600, 400); StartPosition = FormStartPosition.CenterParent;
            var box = new RichTextBox { Dock = DockStyle.Fill, ReadOnly = true, DetectUrls = false, Font = new Font(FontFamily.GenericMonospace, 9f), Text = report, WordWrap = false };
            var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(6) };
            var save = new Button { Text = AppLanguage.Text("Save as text...", "Enregistrer en texte..."), AutoSize = true };
            save.Click += (sender, e) =>
            {
                using (var dialog = new SaveFileDialog { Filter = "Text (*.txt)|*.txt", FileName = "anticheat-report.txt" })
                    if (dialog.ShowDialog(this) == DialogResult.OK)
                        try { File.WriteAllText(dialog.FileName, report, new UTF8Encoding(true)); }
                        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                        { MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error); }
            };
            var copy = new Button { Text = AppLanguage.Text("Copy", "Copier"), AutoSize = true };
            copy.Click += (sender, e) => { try { Clipboard.SetText(report); } catch (System.Runtime.InteropServices.ExternalException) { } };
            bar.Controls.Add(save); bar.Controls.Add(copy);
            Controls.Add(box); Controls.Add(bar);
            UiTheme.Apply(this);
        }
    }
}
