using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ProjetInfo
{
    internal sealed class AntiCheatSuspect
    {
        internal string Name, Uuid, Cheats, Reasons;
        internal DateTime First, Last;
        internal double Peak;
        internal int Tier;
    }

    // Registre côté serveur (dossier anti-cheat du serveur Ubuntu) : constats des analyses (signals.log) et joueurs suspects (suspects.log).
    // Ils survivent à la fermeture de la fenêtre et permettent de repérer la récidive d’un même constat sur plusieurs jours.
    internal sealed class AntiCheatRegister
    {
        private const int MaxSignals = 4000;
        private const long MaxBytes = 4L * 1024 * 1024;
        private static readonly TimeSpan SignalRetention = TimeSpan.FromDays(30), SuspectRetention = TimeSpan.FromDays(90);
        private static readonly Regex PlayerName = new Regex(@"\A[A-Za-z0-9_]{1,16}\z", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex Uuid = new Regex(@"\A[0-9a-fA-F\-]{32,36}\z", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex KeyPattern = new Regex(@"\A[a-z0-9:\-]{1,40}\z", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly string[] Categories = { "movement", "combat", "world", "economy", "exploit", "history" };
        // Constats cumulés sur tout le temps de jeu : les relire chaque jour n’est pas une récidive.
        private static readonly HashSet<string> Cumulative = new HashSet<string> { "stat-speed", "stat-nuker", "stat-pvp", "stat-place", "stat-fly", "adv-impossible", "adv-rush", "adv-burst", "player-data", "xray", "alt-link" };
        internal static bool IsCumulative(string key) { return key != null && Cumulative.Contains(key); }

        private readonly AntiCheatEndpoint endpoint;
        private readonly List<AntiCheatSignal> history = new List<AntiCheatSignal>();
        private readonly Dictionary<string, AntiCheatSuspect> suspects = new Dictionary<string, AntiCheatSuspect>(StringComparer.OrdinalIgnoreCase);
        private readonly object gate = new object(), flushGate = new object();
        private bool dirty;

        internal AntiCheatRegister(AntiCheatEndpoint endpoint, AntiCheatStore store)
        {
            this.endpoint = endpoint;
            DateTime now = DateTime.UtcNow;
            history.AddRange(ParseSignals(ReadText(store, AntiCheatStore.SignalsFile), now));
            foreach (var suspect in ParseSuspects(ReadText(store, AntiCheatStore.SuspectsFile), now)) suspects[suspect.Name] = suspect;
        }

        private static string ReadText(AntiCheatStore store, string file)
        {
            try
            {
                byte[] bytes = store.Read(file, MaxBytes);
                return bytes == null ? "" : new UTF8Encoding(false).GetString(bytes);
            }
            catch (InvalidDataException) { Form_connection.LogToFile("Anti-cheat register ignored: size limit exceeded for " + file); return ""; }
        }

        private static string Clean(string text, int max)
        {
            text = Regex.Replace(text ?? "", @"[\t\r\n]+", " ");
            return text.Length > max ? text.Substring(0, max) : text;
        }

        private static string DedupeKey(AntiCheatSignal s)
        {
            return s.Name.ToLowerInvariant() + "|" + s.Key + "|" + (Cumulative.Contains(s.Key) ? "" : s.Time.ToString("yyyyMMdd", CultureInfo.InvariantCulture))
                + (s.Key.StartsWith("item-", StringComparison.Ordinal) || s.Key == "dupe-gain" ? "|" + s.Label : "");
        }

        private static void MergeSignal(List<AntiCheatSignal> list, AntiCheatSignal signal)
        {
            string key = DedupeKey(signal);
            int index = list.FindIndex(s => DedupeKey(s) == key);
            if (index < 0) list.Add(signal);
            else if (signal.Time >= list[index].Time) list[index] = signal;
        }

        private static bool Valid(AntiCheatSignal s)
        {
            return s != null && s.Name != null && PlayerName.IsMatch(s.Name) && s.Key != null && KeyPattern.IsMatch(s.Key) && Array.IndexOf(Categories, s.Category) >= 0
                && (string.IsNullOrEmpty(s.Uuid) || Uuid.IsMatch(s.Uuid)) && !double.IsNaN(s.Weight) && s.Weight > 0 && s.Weight <= 10 && !string.IsNullOrEmpty(s.Label);
        }

        internal static List<AntiCheatSignal> ParseSignals(string text, DateTime now)
        {
            var result = new List<AntiCheatSignal>();
            foreach (string raw in (text ?? "").Split('\n'))
            {
                string[] parts = raw.TrimEnd('\r').Split(new[] { '\t' }, 7);
                long unix; double weight;
                if (parts.Length != 7 || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out unix)
                    || !double.TryParse(parts[4], NumberStyles.Float, CultureInfo.InvariantCulture, out weight)) continue;
                var signal = new AntiCheatSignal { Time = AntiCheatInventory.FromUnix(unix), Name = parts[1], Uuid = parts[2], Key = parts[3], Weight = weight, Category = parts[5], Label = parts[6] };
                if (!Valid(signal) || now - signal.Time > SignalRetention || signal.Time > now.AddMinutes(5)) continue;
                MergeSignal(result, signal);
            }
            return result;
        }

        private static string Serialize(IEnumerable<AntiCheatSignal> signals)
        {
            var text = new StringBuilder();
            foreach (var s in signals)
                text.Append(AntiCheatInventory.ToUnix(s.Time).ToString(CultureInfo.InvariantCulture)).Append('\t').Append(s.Name).Append('\t').Append(s.Uuid ?? "").Append('\t').Append(s.Key).Append('\t')
                    .Append(s.Weight.ToString("0.###", CultureInfo.InvariantCulture)).Append('\t').Append(s.Category).Append('\t').Append(Clean(s.Label, 260)).Append('\n');
            return text.ToString();
        }

        internal static List<AntiCheatSuspect> ParseSuspects(string text, DateTime now)
        {
            var result = new List<AntiCheatSuspect>();
            foreach (string raw in (text ?? "").Split('\n'))
            {
                string[] parts = raw.TrimEnd('\r').Split(new[] { '\t' }, 8);
                long first, last; double peak; int tier;
                if (parts.Length != 8 || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out first) || !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out last)
                    || !PlayerName.IsMatch(parts[2]) || !(parts[3].Length == 0 || Uuid.IsMatch(parts[3])) || !double.TryParse(parts[4], NumberStyles.Float, CultureInfo.InvariantCulture, out peak)
                    || !int.TryParse(parts[5], NumberStyles.None, CultureInfo.InvariantCulture, out tier) || tier > AntiCheatFusion.MaxTier) continue;
                var suspect = new AntiCheatSuspect { First = AntiCheatInventory.FromUnix(first), Last = AntiCheatInventory.FromUnix(last), Name = parts[2], Uuid = parts[3], Peak = peak, Tier = tier, Cheats = parts[6], Reasons = parts[7] };
                if (now - suspect.Last > SuspectRetention) continue;
                result.Add(suspect);
            }
            return result;
        }

        private static string Serialize(IEnumerable<AntiCheatSuspect> list)
        {
            var text = new StringBuilder();
            foreach (var s in list)
                text.Append(AntiCheatInventory.ToUnix(s.First).ToString(CultureInfo.InvariantCulture)).Append('\t').Append(AntiCheatInventory.ToUnix(s.Last).ToString(CultureInfo.InvariantCulture)).Append('\t')
                    .Append(s.Name).Append('\t').Append(s.Uuid ?? "").Append('\t').Append(s.Peak.ToString("0.##", CultureInfo.InvariantCulture)).Append('\t').Append(s.Tier.ToString(CultureInfo.InvariantCulture)).Append('\t')
                    .Append(Clean(s.Cheats, 120)).Append('\t').Append(Clean(s.Reasons, 400)).Append('\n');
            return text.ToString();
        }

        internal void Add(IEnumerable<AntiCheatSignal> findings)
        {
            lock (gate)
            {
                foreach (var finding in findings)
                {
                    if (!Valid(finding)) continue;
                    MergeSignal(history, new AntiCheatSignal { Name = finding.Name, Uuid = finding.Uuid, Key = finding.Key, Label = Clean(finding.Label, 260), Category = finding.Category, Weight = finding.Weight, Time = finding.Time });
                    dirty = true;
                }
                Trim();
            }
        }

        private void Trim()
        {
            DateTime now = DateTime.UtcNow;
            history.RemoveAll(s => now - s.Time > SignalRetention);
            if (history.Count > MaxSignals) { history.Sort((a, b) => a.Time.CompareTo(b.Time)); history.RemoveRange(0, history.Count - MaxSignals); }
        }

        // Constats conservés, avec une demi-vie de 7 jours : un constat qui n’est plus relevé s’estompe.
        internal List<AntiCheatSignal> Signals()
        {
            lock (gate)
                return history.Select(s => new AntiCheatSignal { Name = s.Name, Uuid = s.Uuid, Key = s.Key, Label = s.Label, Category = s.Category, Weight = s.Weight, Time = s.Time, HalfLifeMinutes = 7 * 24 * 60 }).ToList();
        }

        // Un même constat relevé sur 2 jours différents ou plus (hors constats cumulés) ajoute un signal de récidive.
        internal List<AntiCheatSignal> Repeats(DateTime now)
        {
            var result = new List<AntiCheatSignal>();
            lock (gate)
            {
                foreach (var group in history.Where(s => !Cumulative.Contains(s.Key) && now - s.Time <= SignalRetention).GroupBy(s => s.Name.ToLowerInvariant() + "|" + s.Key))
                {
                    int days = group.Select(s => s.Time.Date).Distinct().Count();
                    if (days < 2) continue;
                    var first = group.First();
                    result.Add(new AntiCheatSignal
                    {
                        Name = first.Name, Uuid = first.Uuid, Key = "recidive:" + first.Key, Category = "history", Time = now, Weight = Math.Min(2, 0.6 * days - 0.4),
                        Label = AppLanguage.Text("Found again on " + days + " different days: ", "Relevé à nouveau sur " + days + " jours différents : ") + first.Label
                    });
                }
            }
            return result;
        }

        internal void Observe(IEnumerable<AntiCheatSuspicion> list, DateTime now)
        {
            lock (gate)
            {
                foreach (var s in list)
                {
                    if (s.Tier <= 0 || s.Name == null || !PlayerName.IsMatch(s.Name)) continue;
                    AntiCheatSuspect record;
                    if (!suspects.TryGetValue(s.Name, out record))
                    {
                        suspects[s.Name] = record = new AntiCheatSuspect { Name = s.Name, First = now };
                        dirty = true;
                    }
                    if (now - record.Last > TimeSpan.FromMinutes(10)) dirty = true;
                    record.Last = now;
                    if (!string.IsNullOrEmpty(s.Uuid) && Uuid.IsMatch(s.Uuid)) record.Uuid = s.Uuid;
                    if (s.Score > record.Peak + 0.05)
                    {
                        record.Peak = s.Score; record.Tier = Math.Max(record.Tier, s.Tier);
                        record.Cheats = string.Join(", ", s.Cheats); record.Reasons = string.Join(" | ", s.Reasons.Take(3));
                        dirty = true;
                    }
                }
            }
        }

        internal List<AntiCheatSuspect> Suspects()
        {
            lock (gate) return suspects.Values.OrderByDescending(s => s.Last).ToList();
        }

        // Écrit sur le serveur en fusionnant avec ce qu’une autre fenêtre a pu y laisser.
        internal void Flush(bool force)
        {
            lock (flushGate)
            {
                List<AntiCheatSignal> localSignals; List<AntiCheatSuspect> localSuspects;
                lock (gate)
                {
                    if (!dirty && !force) return;
                    dirty = false;
                    localSignals = history.ToList();
                    localSuspects = suspects.Values.ToList();
                }
                try
                {
                    DateTime now = DateTime.UtcNow;
                    using (var store = new AntiCheatStore(endpoint))
                    {
                        var mergedSignals = ParseSignals(ReadText(store, AntiCheatStore.SignalsFile), now);
                        foreach (var s in localSignals) MergeSignal(mergedSignals, s);
                        mergedSignals.Sort((a, b) => a.Time.CompareTo(b.Time));
                        if (mergedSignals.Count > MaxSignals) mergedSignals.RemoveRange(0, mergedSignals.Count - MaxSignals);
                        var mergedSuspects = ParseSuspects(ReadText(store, AntiCheatStore.SuspectsFile), now).ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase);
                        foreach (var s in localSuspects)
                        {
                            AntiCheatSuspect remote;
                            if (!mergedSuspects.TryGetValue(s.Name, out remote)) { mergedSuspects[s.Name] = s; continue; }
                            var winner = s.Peak >= remote.Peak ? s : remote;
                            mergedSuspects[s.Name] = new AntiCheatSuspect
                            {
                                Name = s.Name, Uuid = string.IsNullOrEmpty(s.Uuid) ? remote.Uuid : s.Uuid, First = s.First < remote.First ? s.First : remote.First, Last = s.Last > remote.Last ? s.Last : remote.Last,
                                Peak = winner.Peak, Tier = Math.Max(s.Tier, remote.Tier), Cheats = winner.Cheats, Reasons = winner.Reasons
                            };
                        }
                        store.Write(AntiCheatStore.SignalsFile, new UTF8Encoding(false).GetBytes(Serialize(mergedSignals)));
                        store.Write(AntiCheatStore.SuspectsFile, new UTF8Encoding(false).GetBytes(Serialize(mergedSuspects.Values.OrderByDescending(s => s.Last))));
                        lock (gate)
                        {
                            foreach (var s in mergedSignals) MergeSignal(history, s);
                            foreach (var pair in mergedSuspects) suspects[pair.Key] = pair.Value;
                        }
                    }
                }
                catch (IOException ex)
                {
                    lock (gate) dirty = true;
                    Form_connection.LogToFile("Anti-cheat register could not be saved: " + ex.Message);
                }
            }
        }
    }
}
