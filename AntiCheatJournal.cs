using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ProjetInfo
{
    // Journal des indicateurs en direct, stocké sur le serveur (dossier anti-cheat du serveur) : ils survivent à la fermeture de la fenêtre, ce qui permet de repérer les joueurs
    // signalés sur plusieurs jours (récidive). Fichier texte borné (30 jours, 3000 entrées).
    internal sealed class AntiCheatJournal
    {
        private const int MaxEntries = 3000;
        private const long MaxBytes = 16L * 1024 * 1024;
        private const string TimeFormat = "yyyy-MM-dd'T'HH:mm:ss'Z'";
        private static readonly TimeSpan Retention = TimeSpan.FromDays(30);
        private static readonly Regex PlayerName = new Regex(@"\A[A-Za-z0-9_]{1,16}\z", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex Uuid = new Regex(@"\A[0-9a-fA-F\-]{32,36}\z", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly string[] Kinds = { "fly", "reach", "reach-extreme", "angle", "click", "speedlock", "peer" };
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
        private readonly AntiCheatEndpoint endpoint;
        internal readonly List<AntiCheatAdvancedEvent> Entries = new List<AntiCheatAdvancedEvent>();

        internal AntiCheatJournal(AntiCheatEndpoint endpoint, AntiCheatStore store)
        {
            this.endpoint = endpoint;
            Load(store);
        }

        private static string Format(AntiCheatAdvancedEvent item)
        {
            return item.Time.ToUniversalTime().ToString(TimeFormat, System.Globalization.CultureInfo.InvariantCulture) + "\t" + item.Uuid + "\t" + item.Name + "\t" + item.Kind + "\t"
                + Regex.Replace(item.Detail ?? "", @"[\t\r\n]+", " ");
        }

        private static byte[] Serialize(IEnumerable<AntiCheatAdvancedEvent> items)
        {
            return Utf8.GetBytes(string.Concat(items.Select(item => Format(item) + "\n")));
        }

        internal static List<AntiCheatAdvancedEvent> ParseAll(string text, DateTime now, out int lines)
        {
            var result = new List<AntiCheatAdvancedEvent>();
            lines = 0;
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.TrimEnd('\r');
                if (line.Length == 0) continue;
                lines++;
                var item = Parse(line);
                if (item != null && now - item.Time <= Retention && item.Time <= now.AddMinutes(5)) result.Add(item);
            }
            result.Sort((a, b) => a.Time.CompareTo(b.Time));
            return result;
        }

        private static AntiCheatAdvancedEvent Parse(string line)
        {
            string[] parts = line.Split(new[] { '\t' }, 5);
            DateTime time;
            if (parts.Length != 5 || !DateTime.TryParseExact(parts[0], TimeFormat, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out time)) return null;
            if (!Uuid.IsMatch(parts[1]) || !PlayerName.IsMatch(parts[2]) || Array.IndexOf(Kinds, parts[3]) < 0) return null;
            return new AntiCheatAdvancedEvent { Time = time, Uuid = parts[1], Name = parts[2], Kind = parts[3], Detail = parts[4].Length > 200 ? parts[4].Substring(0, 200) : parts[4] };
        }

        private void Load(AntiCheatStore store)
        {
            byte[] bytes;
            try { bytes = store.Read(AntiCheatStore.JournalFile, MaxBytes); }
            catch (InvalidDataException) { Form_connection.LogToFile("Anti-cheat journal ignored: size limit exceeded."); return; }
            if (bytes == null) return;
            int lines;
            Entries.AddRange(ParseAll(Utf8.GetString(bytes), DateTime.UtcNow, out lines));
            if (Entries.Count > MaxEntries) Entries.RemoveRange(0, Entries.Count - MaxEntries);
            if (Entries.Count < lines)
            {
                try { store.Write(AntiCheatStore.JournalFile, Serialize(Entries)); }
                catch (IOException ex) { Form_connection.LogToFile("Anti-cheat journal could not be compacted: " + ex.Message); }
            }
        }

        internal void Append(IList<AntiCheatAdvancedEvent> items)
        {
            if (items == null || items.Count == 0) return;
            Entries.AddRange(items);
            try
            {
                using (var store = new AntiCheatStore(endpoint))
                {
                    if (Entries.Count > MaxEntries)
                    {
                        Entries.RemoveRange(0, Entries.Count - MaxEntries);
                        store.Write(AntiCheatStore.JournalFile, Serialize(Entries));
                    }
                    else store.Append(AntiCheatStore.JournalFile, Serialize(items));
                }
            }
            catch (IOException ex)
            { Form_connection.LogToFile("Anti-cheat journal could not be written: " + ex.Message); }
        }

        internal bool HasRecent(string uuid, TimeSpan age)
        {
            DateTime now = DateTime.UtcNow;
            return Entries.Any(e => string.Equals(e.Uuid, uuid, StringComparison.OrdinalIgnoreCase) && now - e.Time <= age);
        }

        // Un même indicateur relevé sur plusieurs jours différents est bien plus parlant qu’un pic isolé (lag, mod, mauvaise journée).
        internal IEnumerable<AntiCheatSignal> Repeats(DateTime now)
        {
            foreach (var group in Entries.Where(e => e.Kind != "click" && now - e.Time <= Retention).GroupBy(e => e.Name.ToLowerInvariant() + "|" + e.Kind))
            {
                var first = group.First();
                int days = group.Select(e => e.Time.Date).Distinct().Count();
                if (days < 2) continue;
                yield return new AntiCheatSignal
                {
                    Name = first.Name, Uuid = first.Uuid, Key = "recidive:" + first.Kind, Category = "history", Time = now,
                    Weight = Math.Min(2.5, 0.75 * days - 0.5),
                    Label = AppLanguage.Text("Repeated on " + days + " different days: ", "Répété sur " + days + " jours différents : ") + AntiCheatAdvancedEvent.Label(first.Kind)
                };
            }
        }
    }
}
