using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace ProjetInfo
{
    // Enregistre les mesures de joueurs de confiance (dans le dossier anti-cheat du serveur) afin de proposer des seuils calibrés.
    internal sealed class AntiCheatBaseline
    {
        private const long MaxBytes = 20L * 1024 * 1024;
        private const int MinimumSamples = 300;
        private const string Header = "capturedUtc,uuid,name,movement,movementAvailable,combat,combatAvailable,elytra,elytraAvailable";
        private readonly Dictionary<string, long> lastSequence = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        private string session;
        private readonly AntiCheatEndpoint endpoint;
        private readonly StringBuilder pending = new StringBuilder();
        private readonly object gate = new object(), flushGate = new object();
        private long remoteSize;
        private DateTime lastFlush = DateTime.UtcNow;
        internal AntiCheatBaseline(AntiCheatEndpoint endpoint, AntiCheatStore store)
        { this.endpoint = endpoint; remoteSize = Math.Max(0, store.Length(AntiCheatStore.BaselineFile)); }

        internal long Size { get { lock (gate) return remoteSize + pending.Length; } }

        // Retourne false si la limite de taille est atteinte.
        internal bool Append(AntiCheatSnapshot snapshot)
        {
            if (session != snapshot.Session) { lastSequence.Clear(); session = snapshot.Session; }
            if (Size > MaxBytes) return false;
            var lines = new StringBuilder();
            foreach (var sample in snapshot.Players)
            {
                long previous;
                if (lastSequence.TryGetValue(sample.Uuid, out previous) && sample.Sequence <= previous) continue;
                lastSequence[sample.Uuid] = sample.Sequence;
                double tps = sample.Ticks / sample.Seconds;
                if (sample.Exempt || tps < 18 || tps > 22) continue;
                lines.Append(string.Join(",", sample.CapturedUtc, sample.Uuid, sample.Name,
                    Number(sample.HorizontalSpeed), sample.MovementAvailable ? "1" : "0",
                    Number(sample.HitsPerSecond), sample.CombatAvailable ? "1" : "0",
                    Number(sample.ElytraSpeed), sample.ElytraAvailable ? "1" : "0")).Append('\n');
            }
            if (lines.Length == 0) return true;
            lock (gate) pending.Append(lines.ToString());
            return true;
        }

        // Envoie les mesures en attente vers le dossier du serveur (toutes les 60 s ou 256 Ko, ou tout de suite si force) ; false si l’envoi a échoué.
        internal bool Flush(bool force)
        {
            lock (flushGate)
            {
                string text;
                lock (gate)
                {
                    if (pending.Length == 0 || (!force && pending.Length < 262144 && DateTime.UtcNow - lastFlush < TimeSpan.FromSeconds(60))) return true;
                    text = pending.ToString();
                }
                byte[] data = new UTF8Encoding(false).GetBytes((remoteSize == 0 ? Header + "\n" : "") + text);
                try
                {
                    using (var store = new AntiCheatStore(endpoint)) store.Append(AntiCheatStore.BaselineFile, data);
                }
                catch (IOException ex) { Form_connection.LogToFile("Anti-cheat calibration upload failed: " + ex.Message); return false; }
                lock (gate) { pending.Remove(0, text.Length); remoteSize += data.Length; lastFlush = DateTime.UtcNow; }
                return true;
            }
        }

        internal void Clear()
        {
            lock (flushGate)
            {
                using (var store = new AntiCheatStore(endpoint)) store.Delete(AntiCheatStore.BaselineFile);
                lock (gate) { pending.Clear(); remoteSize = 0; }
                lastSequence.Clear();
            }
        }

        private IEnumerable<string> Lines()
        {
            byte[] remote;
            using (var store = new AntiCheatStore(endpoint)) remote = store.Read(AntiCheatStore.BaselineFile, MaxBytes + 1024 * 1024);
            if (remote != null) foreach (string line in new UTF8Encoding(false).GetString(remote).Split('\n')) yield return line.TrimEnd('\r');
            string text;
            lock (gate) text = pending.ToString();
            foreach (string line in text.Split('\n')) if (line.Length > 0) yield return line;
        }

        private static string Number(double value) { return value.ToString("0.####", CultureInfo.InvariantCulture); }

        internal sealed class RuleStatistics
        {
            internal int Count;
            internal double P50, P99, P999, Max, Suggested;
            internal bool Enough { get { return Count >= MinimumSamples; } }
        }

        // Exclut les UUID donnés et les noms indiqués (joueurs non fiables ou signalés).
        internal RuleStatistics[] Analyze(ISet<string> excludedUuids, ISet<string> excludedNames, out int players)
        {
            var values = new[] { new List<double>(), new List<double>(), new List<double>() };
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            {
                foreach (string line in Lines())
                {
                    string[] f = line.Split(',');
                    if (f.Length != 9 || excludedUuids.Contains(f[1]) || excludedNames.Contains(f[2])) continue;
                    bool any = false;
                    for (int rule = 0; rule < 3; rule++)
                    {
                        double value;
                        if (f[4 + rule * 2] != "1" || !double.TryParse(f[3 + rule * 2], NumberStyles.Float, CultureInfo.InvariantCulture, out value)) continue;
                        values[rule].Add(value); any = true;
                    }
                    if (any) seen.Add(f[1]);
                }
            }
            players = seen.Count;
            return values.Select(list => Summarize(list)).ToArray();
        }

        private static RuleStatistics Summarize(List<double> list)
        {
            var result = new RuleStatistics { Count = list.Count };
            if (list.Count == 0) return result;
            list.Sort();
            result.P50 = Percentile(list, 0.5); result.P99 = Percentile(list, 0.99); result.P999 = Percentile(list, 0.999); result.Max = list[list.Count - 1];
            // Marge de 25 % au-dessus du comportement légitime observé, arrondie au 0,5 supérieur.
            result.Suggested = Math.Ceiling(Math.Max(result.P999, result.P99) * 1.25 * 2) / 2;
            return result;
        }

        private static double Percentile(List<double> sorted, double fraction)
        {
            int index = (int)Math.Ceiling(fraction * sorted.Count) - 1;
            return sorted[Math.Max(0, Math.Min(sorted.Count - 1, index))];
        }
    }
}
