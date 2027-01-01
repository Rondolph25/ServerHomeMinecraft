using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ProjetInfo
{
    // Photo des statistiques d’un joueur à un instant donné (compteurs cumulés du fichier de statistiques).
    internal sealed class AntiCheatTrendPoint
    {
        internal string Uuid, Name;
        internal DateTime Time;
        internal long Ticks, Bulk, Rare, Blocks, Jumps, GroundCm, FlyCm;
    }

    // Activité d’un joueur entre deux photos : ce qu’il a fait récemment, sans être dilué par des centaines d’heures de jeu honnête.
    internal sealed class AntiCheatTrendWindow
    {
        internal string Uuid, Name;
        internal double Hours, Speed, BlocksPerHour, OreRatio, FlyPerJump;
        internal long Bulk, Rare, Blocks, FlyMeters, GroundMeters;
        internal readonly List<string> Marks = new List<string>();
    }

    // Analyse en fenêtre glissante. Les moyennes sur tout le temps de jeu (AntiCheatProfiles) diluent un joueur qui se met à tricher après longtemps ;
    // ici on compare deux photos rapprochées des statistiques, et on ne retient un joueur que s’il dépasse aussi nettement les autres joueurs du serveur
    // (médiane et écart absolu médian), ce qui adapte l’analyse à chaque modpack sans réglage.
    internal static class AntiCheatTrend
    {
        internal const string HistoryFile = "stats-history.log";
        internal const long MaxBytes = 6L * 1024 * 1024;
        internal const long MinTicks = 36000;                       // 30 minutes de jeu entre les deux photos
        internal const int MaxPerPlayer = 90, MaxPlayers = 1000, MinPeers = 5;
        internal static readonly TimeSpan Spacing = TimeSpan.FromHours(2), MaxSpan = TimeSpan.FromHours(48), Retention = TimeSpan.FromDays(7);
        internal const long MinBulk = 400, MinRare = 8, MinBlocks = 3000, MinGroundMeters = 1500, MinFlyMeters = 2000;
        internal const double OreLimit = 0.05, BlocksLimit = 12000, SpeedLimit = 4.5, FlyPerJumpLimit = 30;
        private static readonly Regex UuidPattern = new Regex(@"\A[0-9a-fA-F\-]{36}\z", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static long Get(Dictionary<string, long> values, string key)
        {
            long value;
            return values != null && values.TryGetValue(key, out value) && value > 0 ? value : 0;
        }

        internal static AntiCheatTrendPoint From(string uuid, string name, Dictionary<string, long> custom, Dictionary<string, long> mined, long bulk, long rare, DateTime now)
        {
            long ticks = Get(custom, "minecraft:play_time");
            if (ticks <= 0) ticks = Get(custom, "minecraft:play_one_minute");
            return new AntiCheatTrendPoint
            {
                Uuid = uuid, Name = name, Time = now, Ticks = ticks, Bulk = bulk, Rare = rare,
                Blocks = mined == null ? 0 : mined.Values.Where(v => v > 0).Sum(),
                Jumps = Get(custom, "minecraft:jump"),
                GroundCm = Get(custom, "minecraft:walk_one_cm") + Get(custom, "minecraft:sprint_one_cm") + Get(custom, "minecraft:crouch_one_cm"),
                FlyCm = Get(custom, "minecraft:fly_one_cm")
            };
        }

        internal static List<AntiCheatTrendPoint> Parse(string text, DateTime now)
        {
            var result = new List<AntiCheatTrendPoint>();
            foreach (string raw in (text ?? "").Split('\n'))
            {
                string[] parts = raw.TrimEnd('\r').Split('\t');
                if (parts.Length != 9 || !UuidPattern.IsMatch(parts[1])) continue;
                long unix, ticks, bulk, rare, blocks, jumps, ground, fly;
                if (!long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out unix) || !long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out ticks)
                    || !long.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out bulk) || !long.TryParse(parts[4], NumberStyles.None, CultureInfo.InvariantCulture, out rare)
                    || !long.TryParse(parts[5], NumberStyles.None, CultureInfo.InvariantCulture, out blocks) || !long.TryParse(parts[6], NumberStyles.None, CultureInfo.InvariantCulture, out jumps)
                    || !long.TryParse(parts[7], NumberStyles.None, CultureInfo.InvariantCulture, out ground) || !long.TryParse(parts[8], NumberStyles.None, CultureInfo.InvariantCulture, out fly)) continue;
                DateTime time = AntiCheatInventory.FromUnix(unix);
                if (now - time > Retention || time > now.AddMinutes(5)) continue;
                result.Add(new AntiCheatTrendPoint { Time = time, Uuid = parts[1].ToLowerInvariant(), Ticks = ticks, Bulk = bulk, Rare = rare, Blocks = blocks, Jumps = jumps, GroundCm = ground, FlyCm = fly });
            }
            return result;
        }

        internal static string Serialize(IEnumerable<AntiCheatTrendPoint> points)
        {
            var text = new StringBuilder();
            foreach (var p in points)
                text.Append(AntiCheatInventory.ToUnix(p.Time).ToString(CultureInfo.InvariantCulture)).Append('\t').Append(p.Uuid.ToLowerInvariant()).Append('\t').Append(p.Ticks.ToString(CultureInfo.InvariantCulture)).Append('\t')
                    .Append(p.Bulk.ToString(CultureInfo.InvariantCulture)).Append('\t').Append(p.Rare.ToString(CultureInfo.InvariantCulture)).Append('\t').Append(p.Blocks.ToString(CultureInfo.InvariantCulture)).Append('\t')
                    .Append(p.Jumps.ToString(CultureInfo.InvariantCulture)).Append('\t').Append(p.GroundCm.ToString(CultureInfo.InvariantCulture)).Append('\t').Append(p.FlyCm.ToString(CultureInfo.InvariantCulture)).Append('\n');
            return text.ToString();
        }

        // Ajoute les photos actuelles (au plus une toutes les 2 h par joueur), oublie ce qui a plus de 7 jours et repart de zéro pour un joueur dont les compteurs ont diminué (statistiques réinitialisées).
        internal static List<AntiCheatTrendPoint> Merge(List<AntiCheatTrendPoint> history, IEnumerable<AntiCheatTrendPoint> current, DateTime now, out bool changed)
        {
            changed = false;
            var byPlayer = history.Where(p => now - p.Time <= Retention).GroupBy(p => p.Uuid.ToLowerInvariant()).ToDictionary(g => g.Key, g => g.OrderBy(p => p.Time).ToList());
            if (byPlayer.Values.Sum(l => l.Count) != history.Count) changed = true;
            foreach (var point in current)
            {
                string key = point.Uuid.ToLowerInvariant();
                List<AntiCheatTrendPoint> list;
                if (!byPlayer.TryGetValue(key, out list)) byPlayer[key] = list = new List<AntiCheatTrendPoint>();
                if (list.Count > 0 && list[list.Count - 1].Ticks > point.Ticks) { list.Clear(); changed = true; }
                if (list.Count > 0 && now - list[list.Count - 1].Time < Spacing) continue;
                list.Add(new AntiCheatTrendPoint { Uuid = key, Name = point.Name, Time = now, Ticks = point.Ticks, Bulk = point.Bulk, Rare = point.Rare, Blocks = point.Blocks, Jumps = point.Jumps, GroundCm = point.GroundCm, FlyCm = point.FlyCm });
                if (list.Count > MaxPerPlayer) list.RemoveRange(0, list.Count - MaxPerPlayer);
                changed = true;
            }
            return byPlayer.Values.OrderByDescending(l => l.Last().Time).Take(MaxPlayers).SelectMany(l => l).OrderBy(p => p.Time).ToList();
        }

        // Fenêtre la plus récente d’au moins 30 minutes de jeu, dans les 48 dernières heures. Null si l’historique est insuffisant ou incohérent.
        internal static AntiCheatTrendWindow Window(IList<AntiCheatTrendPoint> history, AntiCheatTrendPoint current, DateTime now)
        {
            AntiCheatTrendPoint reference = history.Where(p => string.Equals(p.Uuid, current.Uuid, StringComparison.OrdinalIgnoreCase) && now - p.Time <= MaxSpan && current.Ticks - p.Ticks >= MinTicks)
                .OrderByDescending(p => p.Time).FirstOrDefault();
            if (reference == null) return null;
            long ticks = current.Ticks - reference.Ticks;
            double wallSeconds = (now - reference.Time).TotalSeconds;
            if (ticks / 20.0 > wallSeconds * 1.1 + 60) return null; // plus de jeu que de temps écoulé : photos incohérentes
            double hours = ticks / 72000.0;
            var w = new AntiCheatTrendWindow
            {
                Uuid = current.Uuid, Name = current.Name, Hours = hours,
                Bulk = Math.Max(0, current.Bulk - reference.Bulk), Rare = Math.Max(0, current.Rare - reference.Rare), Blocks = Math.Max(0, current.Blocks - reference.Blocks),
                GroundMeters = Math.Max(0, current.GroundCm - reference.GroundCm) / 100, FlyMeters = Math.Max(0, current.FlyCm - reference.FlyCm) / 100
            };
            w.Speed = w.GroundMeters / (ticks / 20.0);
            w.BlocksPerHour = w.Blocks / hours;
            w.OreRatio = w.Bulk > 0 ? (double)w.Rare / w.Bulk : 0;
            w.FlyPerJump = w.FlyMeters / Math.Max(1, Math.Max(0, current.Jumps - reference.Jumps));
            return w;
        }

        private static double Median(List<double> values)
        {
            var sorted = values.OrderBy(v => v).ToList();
            int n = sorted.Count;
            return n == 0 ? 0 : n % 2 == 1 ? sorted[n / 2] : (sorted[n / 2 - 1] + sorted[n / 2]) / 2;
        }

        // Étalonnage sur le serveur : avec assez d’autres joueurs mesurés, la valeur doit aussi dépasser nettement leur médiane (un modpack qui accélère tout le monde ne déclenche rien).
        internal static bool Outlier(double value, List<double> peers)
        {
            if (peers.Count < MinPeers) return true;
            double median = Median(peers);
            double mad = Median(peers.Select(v => Math.Abs(v - median)).ToList());
            return value > Math.Max(1.8 * median, median + 5 * Math.Max(mad, 0.05 * median));
        }

        internal static List<AntiCheatTrendWindow> Evaluate(List<AntiCheatTrendPoint> history, IList<AntiCheatTrendPoint> current, DateTime now, ICollection<string> operators)
        {
            var windows = new List<AntiCheatTrendWindow>();
            foreach (var point in current)
            {
                var w = Window(history, point, now);
                if (w != null) windows.Add(w);
            }
            Func<AntiCheatTrendWindow, bool> peer = w => operators == null || !operators.Contains(w.Name);
            foreach (var w in windows)
            {
                var others = windows.Where(o => o != w && peer(o)).ToList();
                if (w.Bulk >= MinBulk && w.Rare >= MinRare && w.OreRatio >= OreLimit && Outlier(w.OreRatio, others.Where(o => o.Bulk >= MinBulk).Select(o => o.OreRatio).ToList())) w.Marks.Add("trend-xray");
                if (w.Blocks >= MinBlocks && w.BlocksPerHour >= BlocksLimit && Outlier(w.BlocksPerHour, others.Where(o => o.Blocks >= MinBlocks / 3).Select(o => o.BlocksPerHour).ToList())) w.Marks.Add("trend-nuker");
                if (w.GroundMeters >= MinGroundMeters && w.Speed >= SpeedLimit && Outlier(w.Speed, others.Where(o => o.GroundMeters >= MinGroundMeters / 3).Select(o => o.Speed).ToList())) w.Marks.Add("trend-speed");
                if (w.FlyMeters >= MinFlyMeters && w.FlyPerJump >= FlyPerJumpLimit && Outlier(w.FlyPerJump, others.Where(o => o.FlyMeters >= MinFlyMeters / 3).Select(o => o.FlyPerJump).ToList())) w.Marks.Add("trend-fly");
            }
            return windows;
        }

        internal static void Report(StringBuilder report, List<AntiCheatTrendWindow> windows, List<AntiCheatSignal> findings)
        {
            report.AppendLine().AppendLine("== " + AppLanguage.Text("Recent activity (last hours, compared with the other players)", "Activité récente (dernières heures, comparée aux autres joueurs)") + " ==");
            if (windows.Count == 0)
            {
                report.AppendLine(AppLanguage.Text("Not enough history yet: a reference snapshot of the statistics is saved on the server every 2 hours and at least 30 minutes of play are needed between two snapshots.",
                    "Pas encore assez d’historique : une photo des statistiques est enregistrée sur le serveur toutes les 2 heures et il faut au moins 30 minutes de jeu entre deux photos."));
                return;
            }
            CultureInfo culture = CultureInfo.CurrentCulture;
            foreach (var w in windows)
            {
                foreach (string mark in w.Marks)
                {
                    string label;
                    switch (mark)
                    {
                        case "trend-xray": label = AppLanguage.Text("Abnormal ore ratio over the last hours (", "Ratio de minerais anormal sur les dernières heures (") + w.Rare + "/" + w.Bulk + " = " + (w.OreRatio * 100).ToString("0.#", culture) + " %)"; break;
                        case "trend-nuker": label = AppLanguage.Text("Blocks mined per hour over the last hours (", "Blocs minés par heure sur les dernières heures (") + w.BlocksPerHour.ToString("N0", culture) + ")"; break;
                        case "trend-speed": label = AppLanguage.Text("Ground speed over the last hours (", "Vitesse au sol sur les dernières heures (") + w.Speed.ToString("0.0", culture) + AppLanguage.Text(" blocks/s)", " blocs/s)"); break;
                        default: label = AppLanguage.Text("Distance covered in the air per jump over the last hours (", "Distance parcourue en l’air par saut sur les dernières heures (") + w.FlyPerJump.ToString("N0", culture) + ")"; break;
                    }
                    findings.Add(AntiCheatAnalysis.Finding(w.Name, mark, label));
                }
            }
            report.AppendLine(AppLanguage.Text("Player | window | blocks/s | blocks mined/h | rare ores / common blocks | air per jump", "Joueur | fenêtre | blocs/s | blocs minés/h | minerais rares / blocs courants | air par saut"));
            foreach (var w in windows.OrderByDescending(x => x.Marks.Count).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase).Take(40))
                report.AppendLine((w.Marks.Count > 0 ? "(!) " : "    ") + w.Name + " | " + w.Hours.ToString("0.0", culture) + " h | " + w.Speed.ToString("0.00", culture) + " | " + w.BlocksPerHour.ToString("N0", culture)
                    + " | " + w.Rare.ToString("N0", culture) + " / " + w.Bulk.ToString("N0", culture) + " | " + (w.FlyMeters > 0 ? w.FlyPerJump.ToString("N0", culture) : "-")
                    + (w.Marks.Count > 0 ? " | " + string.Join(", ", w.Marks.Select(m => AntiCheatFusion.Cheat(m))) : ""));
            report.AppendLine(AppLanguage.Text(
                "(!) = over the last 30 min to 48 h of play: at least " + (OreLimit * 100).ToString("0") + " % rare ores (with " + MinRare + "+ ores in " + MinBulk + "+ blocks), " + BlocksLimit.ToString("N0", culture) + "+ blocks mined per hour, " + SpeedLimit.ToString("0.0", culture) + "+ blocks/s on the ground, or " + FlyPerJumpLimit.ToString("0") + "+ blocks per jump in the air, AND clearly above the other players of this server (1.8 times the median and 5 deviations), so a modpack that speeds everyone up does not trigger it. A hint, not proof.",
                "(!) = sur les dernières 30 min à 48 h de jeu : au moins " + (OreLimit * 100).ToString("0") + " % de minerais rares (avec " + MinRare + " minerais ou plus dans " + MinBulk + " blocs ou plus), " + BlocksLimit.ToString("N0", culture) + " blocs minés par heure ou plus, " + SpeedLimit.ToString("0.0", culture) + " blocs/s ou plus au sol, ou " + FlyPerJumpLimit.ToString("0") + " blocs ou plus par saut en l’air, ET nettement au-dessus des autres joueurs de ce serveur (1,8 fois la médiane et 5 écarts), donc un modpack qui accélère tout le monde ne déclenche rien. Un indice, pas une preuve."));
        }

        // Point d’entrée : relit l’historique du serveur, l’analyse, puis enregistre les nouvelles photos. Une panne de stockage n’interrompt pas l’analyse.
        internal static void Append(StringBuilder report, AntiCheatEndpoint endpoint, List<AntiCheatTrendPoint> current, ICollection<string> operators, List<AntiCheatSignal> findings)
        {
            if (endpoint == null || current.Count == 0) return;
            DateTime now = DateTime.UtcNow;
            try
            {
                using (var store = new AntiCheatStore(endpoint))
                {
                    byte[] bytes;
                    try { bytes = store.Read(HistoryFile, MaxBytes); }
                    catch (InvalidDataException) { bytes = null; Form_connection.LogToFile("Anti-cheat trend history ignored: size limit exceeded."); }
                    var history = Parse(bytes == null ? "" : new UTF8Encoding(false).GetString(bytes), now);
                    Report(report, Evaluate(history, current, now, operators), findings);
                    bool changed;
                    var merged = Merge(history, current, now, out changed);
                    if (changed) store.Write(HistoryFile, new UTF8Encoding(false).GetBytes(Serialize(merged)));
                }
            }
            catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is Renci.SshNet.Common.SshException || ex is System.Net.Sockets.SocketException)
            {
                Form_connection.LogToFile("Anti-cheat trend analysis skipped: " + ex.Message);
                report.AppendLine().AppendLine(AppLanguage.Text("Recent activity trend unavailable: ", "Tendance d’activité récente indisponible : ") + ex.Message);
            }
        }
    }
}
