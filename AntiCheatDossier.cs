using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ProjetInfo
{
    // Verdicts de l’administrateur, enregistrés côté serveur (cleared.log) : « sûr » ou « tricheur confirmé ».
    // Pour un joueur sûr, seuls les signaux postérieurs à la date du verdict comptent : un joueur qui se met à tricher plus tard réapparaît.
    internal sealed class AntiCheatClearance
    {
        internal sealed class Entry { internal string Name, Note; internal DateTime Time; internal bool Cheater; }

        private const int MaxEntries = 500;
        private static readonly Regex PlayerName = new Regex(@"\A[A-Za-z0-9_]{1,16}\z", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        private readonly AntiCheatEndpoint endpoint;
        private readonly Dictionary<string, Entry> items = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> removed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly object gate = new object();

        internal AntiCheatClearance(AntiCheatEndpoint endpoint, AntiCheatStore store)
        {
            this.endpoint = endpoint;
            foreach (var entry in Parse(ReadText(store))) items[entry.Name] = entry;
        }

        private static string ReadText(AntiCheatStore store)
        {
            try
            {
                byte[] bytes = store.Read(AntiCheatStore.ClearedFile, 256 * 1024);
                return bytes == null ? "" : new UTF8Encoding(false).GetString(bytes);
            }
            catch (InvalidDataException) { Form_connection.LogToFile("Anti-cheat clearance list ignored: size limit exceeded."); return ""; }
        }

        internal static List<Entry> Parse(string text)
        {
            var list = new List<Entry>();
            foreach (string line in (text ?? "").Split('\n'))
            {
                string[] parts = line.TrimEnd('\r').Split('\t');
                long unix;
                if (parts.Length < 2 || !PlayerName.IsMatch(parts[0]) || !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out unix) || unix > 4102444800L) continue;
                list.Add(new Entry { Name = parts[0], Time = Epoch.AddSeconds(unix), Note = parts.Length > 2 ? Clean(parts[2]) : "", Cheater = parts.Length > 3 && parts[3] == "cheater" });
                if (list.Count >= MaxEntries) break;
            }
            return list;
        }

        private static string Clean(string note)
        {
            note = Regex.Replace(note ?? "", @"[\t\r\n]+", " ").Trim();
            return note.Length > 120 ? note.Substring(0, 120) : note;
        }

        internal static string Serialize(IEnumerable<Entry> entries)
        {
            var text = new StringBuilder();
            foreach (var entry in entries)
                text.Append(entry.Name).Append('\t').Append(((long)(entry.Time - Epoch).TotalSeconds).ToString(CultureInfo.InvariantCulture)).Append('\t').Append(Clean(entry.Note)).Append('\t').Append(entry.Cheater ? "cheater" : "safe").Append('\n');
            return text.ToString();
        }

        // Date à partir de laquelle les signaux comptent à nouveau ; null si le joueur n’est pas marqué sûr.
        internal DateTime? Cutoff(string name)
        {
            if (name == null) return null;
            lock (gate) { Entry entry; return items.TryGetValue(name, out entry) && !entry.Cheater ? entry.Time : (DateTime?)null; }
        }

        internal Entry Get(string name)
        {
            if (name == null) return null;
            lock (gate) { Entry entry; return items.TryGetValue(name, out entry) ? entry : null; }
        }

        internal List<Entry> All()
        {
            lock (gate) return items.Values.OrderByDescending(e => e.Time).ToList();
        }

        internal void Clear(string name, string note, bool cheater = false)
        {
            if (name == null || !PlayerName.IsMatch(name)) throw new ArgumentException(AppLanguage.Text("Invalid player name.", "Nom de joueur invalide."));
            Entry previous;
            lock (gate)
            {
                items.TryGetValue(name, out previous);
                items[name] = new Entry { Name = name, Note = Clean(note), Time = DateTime.UtcNow, Cheater = cheater };
                removed.Remove(name);
            }
            try { Save(); }
            catch { lock (gate) { if (previous != null) items[name] = previous; else items.Remove(name); } throw; }
        }

        internal void Remove(string name)
        {
            Entry previous;
            lock (gate)
            {
                if (name == null || !items.TryGetValue(name, out previous)) return;
                items.Remove(name); removed.Add(name);
            }
            try { Save(); }
            catch { lock (gate) { items[name] = previous; removed.Remove(name); } throw; }
        }

        // Relit le fichier avant d’écrire pour ne pas effacer ce qu’une autre fenêtre vient d’ajouter.
        private void Save()
        {
            using (var store = new AntiCheatStore(endpoint))
            {
                lock (gate)
                {
                    foreach (var other in Parse(ReadText(store)))
                    {
                        Entry mine;
                        if (!removed.Contains(other.Name) && (!items.TryGetValue(other.Name, out mine) || mine.Time < other.Time)) items[other.Name] = other;
                    }
                    store.Write(AntiCheatStore.ClearedFile, new UTF8Encoding(false).GetBytes(Serialize(items.Values.OrderByDescending(e => e.Time).Take(MaxEntries))));
                }
            }
        }
    }

    // Dossier d’enquête d’un joueur : tout ce que l’anti-cheat sait de lui et les commandes pour vérifier à la main.
    internal static class AntiCheatDossier
    {
        private const int MaxLines = 60;
        private static string T(string en, string fr) { return AppLanguage.Text(en, fr); }
        private static string Stamp(DateTime time) { return time.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture); }

        internal static string Build(string server, string name, AntiCheatSuspicion live, AntiCheatSuspect record, AntiCheatClearance.Entry cleared,
            IEnumerable<AntiCheatSignal> signals, IEnumerable<AntiCheatAdvancedEvent> events, IEnumerable<AntiCheatAlert> alerts)
        {
            var text = new StringBuilder();
            text.AppendLine("== " + T("Player file: ", "Dossier du joueur : ") + name + " ==");
            text.AppendLine(T("Server: ", "Serveur : ") + server);
            text.AppendLine(T("Generated (UTC): ", "Généré (UTC) : ") + Stamp(DateTime.UtcNow));
            text.AppendLine();

            if (cleared != null && cleared.Cheater)
                text.AppendLine(T("Status: confirmed cheater by the administrator on ", "Statut : tricheur confirmé par l’administrateur le ") + Stamp(cleared.Time) + (string.IsNullOrEmpty(cleared.Note) ? "" : " (" + cleared.Note + ")") + ".");
            else if (cleared != null)
                text.AppendLine(T("Status: marked safe on ", "Statut : marqué sûr le ") + Stamp(cleared.Time) + (string.IsNullOrEmpty(cleared.Note) ? "" : " (" + cleared.Note + ")")
                    + T(". Only newer signals count; statistics-based findings are ignored.", ". Seuls les signaux plus récents comptent ; les constats basés sur les statistiques sont ignorés."));
            if (live != null && live.Tier > 0)
            {
                text.AppendLine(T("Current level: ", "Niveau actuel : ") + live.TierLabel + " (" + live.Score.ToString("0.0", CultureInfo.InvariantCulture) + ")");
                if (live.Cheats.Count > 0) text.AppendLine(T("Suspected cheat: ", "Triche suspectée : ") + string.Join(", ", live.Cheats));
                foreach (string reason in live.Reasons) text.AppendLine("  - " + reason);
            }
            else text.AppendLine(T("Current level: none.", "Niveau actuel : aucun."));
            if (record != null)
                text.AppendLine(T("Register: highest level ", "Registre : niveau le plus haut ") + record.Peak.ToString("0.0", CultureInfo.InvariantCulture) + ", "
                    + T("first seen ", "premier signalement ") + Stamp(record.First) + ", " + T("last seen ", "dernier ") + Stamp(record.Last) + ".");

            var findings = (signals ?? Enumerable.Empty<AntiCheatSignal>()).OrderByDescending(s => s.Time).Take(MaxLines).ToList();
            text.AppendLine().AppendLine("-- " + T("Recorded findings (30 days)", "Constats enregistrés (30 jours)") + " --");
            if (findings.Count == 0) text.AppendLine(T("None.", "Aucun."));
            foreach (var item in findings) text.AppendLine(Stamp(item.Time) + " | " + item.Key + " | " + item.Label);

            var journal = (events ?? Enumerable.Empty<AntiCheatAdvancedEvent>()).OrderByDescending(e => e.Time).Take(MaxLines).ToList();
            text.AppendLine().AppendLine("-- " + T("Live indicators (journal, 30 days)", "Indicateurs en direct (journal, 30 jours)") + " --");
            if (journal.Count == 0) text.AppendLine(T("None.", "Aucun."));
            foreach (var item in journal) text.AppendLine(Stamp(item.Time) + " | " + AntiCheatAdvancedEvent.Label(item.Kind) + " | " + item.Detail);

            var reviewed = (alerts ?? Enumerable.Empty<AntiCheatAlert>()).Take(MaxLines).ToList();
            text.AppendLine().AppendLine("-- " + T("Review alerts", "Alertes de revue") + " --");
            if (reviewed.Count == 0) text.AppendLine(T("None.", "Aucune."));
            foreach (var alert in reviewed)
                text.AppendLine(alert.Sample.CapturedUtc + " | " + AntiCheatRules.Label(alert.Rule) + " | " + alert.Decision + (string.IsNullOrEmpty(alert.Note) ? "" : " | " + alert.Note));

            text.AppendLine().AppendLine("-- " + T("Manual verification (commands to run on the server)", "Vérification manuelle (commandes à lancer sur le serveur)") + " --");
            text.AppendLine("/co lookup u:" + name + " t:3d a:container r:#global   " + T("(chests: dupes, hidden stashes)", "(coffres : dupes, stocks cachés)"));
            text.AppendLine("/co lookup u:" + name + " t:3d a:-block r:#global   " + T("(broken blocks: x-ray path, nuker)", "(blocs cassés : trajet x-ray, nuker)"));
            text.AppendLine("/co lookup u:" + name + " t:3d a:kill r:#global   " + T("(kills)", "(kills)"));
            text.AppendLine("/co lookup u:" + name + " t:1d a:session   " + T("(logins and logouts)", "(connexions et déconnexions)"));
            text.AppendLine("/grim profile " + name + "   " + T("(GrimAC only)", "(GrimAC uniquement)"));
            text.AppendLine();
            text.AppendLine(T("Indicators are a review order, never proof. Confirm in game or with the action history before any decision.",
                "Les indicateurs sont un ordre de revue, jamais une preuve. Confirmez en jeu ou avec l’historique des actions avant toute décision."));
            return text.ToString();
        }
    }
}
