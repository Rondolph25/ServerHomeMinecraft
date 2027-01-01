using System;
using System.Collections.Generic;
using System.Linq;

namespace ProjetInfo
{
    // Un signal (alerte, indicateur avancé ou résultat d’analyse) rattaché à un joueur, avec son poids et sa durée de validité.
    internal sealed class AntiCheatSignal
    {
        internal string Name, Uuid, Key, Label, Category;
        internal double Weight;
        internal DateTime Time;
        internal double HalfLifeMinutes;
    }

    internal sealed class AntiCheatSuspicion
    {
        internal string Name, Uuid;
        internal double Score;
        internal int Tier;
        internal readonly List<string> Reasons = new List<string>();
        internal readonly List<string> Cheats = new List<string>();

        internal string TierLabel { get { return AntiCheatFusion.TierName(Tier); } }
    }

    // Croise tous les signaux d’un joueur : un seul indice isolé pèse peu, plusieurs familles différentes (mouvement, combat, monde) se renforcent.
    // Le score ne sert qu’à ordonner la revue manuelle ; il ne déclenche aucune sanction.
    internal static class AntiCheatFusion
    {
        internal const double WatchScore = 2, SuspectScore = 4, HighScore = 7, CheaterScore = 12;
        internal const int MaxTier = 4;

        // 0 aucun, 1 à surveiller, 2 suspect, 3 très suspect, 4 tricheur (indices concordants et preuves fortes, ou verdict de l’administrateur).
        internal static string TierName(int tier)
        {
            return tier >= 4 ? AppLanguage.Text("Cheater", "Tricheur")
                : tier == 3 ? AppLanguage.Text("Very suspicious", "Très suspect")
                : tier == 2 ? AppLanguage.Text("Suspicious", "Suspect")
                : tier == 1 ? AppLanguage.Text("Watch", "À surveiller") : "";
        }

        private static bool IsItemHack(string key)
        { return key == "item-illegal" || key == "item-overstack" || key == "item-enchant" || key == "item-extreme" || key == "dupe-unique"; }

        // Type de triche d’une clé d’alerte externe : « ext-speed » ou « ext-punished-speed » donnent « speed ».
        private static readonly HashSet<string> OwnDetectors = new HashSet<string> { "fly", "speedlock", "angle", "reach", "reach-extreme", "click", "stat-nuker", "stat-place", "xray", "log-exploit", "trend-xray", "trend-nuker", "trend-speed", "trend-fly" };

        internal static string ExternalKind(string key)
        { return key.StartsWith("ext-punished-", StringComparison.Ordinal) ? key.Substring(13) : key.Substring(4); }

        internal static string Category(string kind)
        {
            if (kind.StartsWith("ext-", StringComparison.Ordinal)) return AntiCheatExternal.Category(ExternalKind(kind));
            switch (kind)
            {
                case "reach": case "reach-extreme": case "angle": case "click": case "log-invalid": case "stat-pvp": return "combat";
                case "xray": case "stat-nuker": case "stat-place": case "trend-xray": case "trend-nuker": return "world";
                case "item-illegal": case "item-overstack": case "item-enchant": case "item-nbt": case "item-extreme": case "dupe-gain": case "dupe-unique": return "economy";
                case "dupe-reconnect": case "log-exploit": case "adv-impossible": case "adv-rush": case "adv-burst": case "player-data": case "crash-player": return "exploit";
                case "alt-link": return "history";
                default: return "movement";
            }
        }

        internal static double Weight(string kind)
        {
            switch (kind)
            {
                case "fly": return 3;
                case "reach": return 2;
                case "reach-extreme": return 3.5;
                case "stat-place": return 1.5;
                case "angle": return 2.5;
                case "click": return 1;
                case "speedlock": return 2.5;
                case "peer": return 1.5;
                case "xray": return 3;
                case "log-invalid": return 2.5;
                case "log-floating": return 2;
                case "log-quick": return 1;
                case "stat-speed": return 2;
                case "stat-fly": return 1.5;
                case "item-nbt": return 2;
                case "item-extreme": return 3.5;
                case "adv-impossible": return 2.5;
                case "adv-rush": return 2;
                case "adv-burst": return 1.5;
                case "player-data": return 2.5;
                case "crash-player": return 2.5;
                case "stat-nuker": return 1.5;
                case "trend-xray": return 2.5;
                case "trend-nuker": return 2;
                case "trend-speed": return 2.5;
                case "trend-fly": return 2.5;
                case "stat-pvp": return 1.5;
                case "item-illegal": return 3.5;
                case "item-overstack": return 3.5;
                case "item-enchant": return 3;
                case "dupe-gain": return 1.5;
                case "dupe-unique": return 2.5;
                case "dupe-reconnect": return 1.5;
                case "log-exploit": return 2;
                case "alt-link": return 1.5;
                default: return 1;
            }
        }

        // Nom court du type de triche suspecté pour un signal, affiché dans l’onglet Suspicion.
        internal static string Cheat(string key)
        {
            if (key.StartsWith("recidive:", StringComparison.Ordinal)) return Cheat(key.Substring(9));
            if (key.StartsWith("ext-", StringComparison.Ordinal)) return AntiCheatExternal.CheatLabel(ExternalKind(key));
            switch (key)
            {
                case "fly": case "log-floating": case "stat-fly": case "trend-fly": return AppLanguage.Text("Fly", "Vol (fly)");
                case "speedlock": case "peer": case "log-quick": case "alert-0": case "stat-speed": case "trend-speed": return AppLanguage.Text("Speed", "Vitesse (speed)");
                                case "stat-nuker": case "trend-nuker": return "Nuker / FastBreak";
                                case "stat-pvp": return AppLanguage.Text("Abnormal PvP", "PvP anormal");
                case "alert-2": return AppLanguage.Text("Elytra speed", "Vitesse en élytres");
                case "reach": case "reach-extreme": return AppLanguage.Text("Reach", "Portée (reach)");
                case "stat-place": return AntiCheatExternal.CheatLabel("scaffold");
                case "angle": case "log-invalid": return AppLanguage.Text("Kill-aura", "Kill-aura");
                case "click": case "alert-1": return AppLanguage.Text("Auto-click", "Auto-clic");
                case "xray": case "trend-xray": return "X-ray";
                case "item-illegal": case "item-overstack": case "item-enchant": case "item-nbt": case "item-extreme": return AppLanguage.Text("Item hack (illegal items)", "Triche d’objets (objets illégaux)");
                case "adv-impossible": case "adv-rush": case "adv-burst": return AppLanguage.Text("Impossible progression", "Progression impossible");
                case "player-data": return AppLanguage.Text("Impossible player data", "Données joueur impossibles");
                case "crash-player": return AppLanguage.Text("Crash exploit", "Exploit de crash");
                case "dupe-gain": case "dupe-unique": case "dupe-reconnect": return AppLanguage.Text("Duplication (dupe)", "Duplication (dupe)");
                case "log-exploit": return AppLanguage.Text("Exploit / crash", "Exploit / crash");
                case "alt-link": return AppLanguage.Text("Linked account (alt)", "Compte lié (alt)");
                default: return key;
            }
        }

        private static double Effective(AntiCheatSignal signal, DateTime now)
        {
            if (signal.HalfLifeMinutes <= 0) return signal.Weight;
            double age = Math.Max(0, (now - signal.Time).TotalMinutes);
            return signal.Weight * Math.Pow(0.5, age / signal.HalfLifeMinutes);
        }

        internal static List<AntiCheatSuspicion> Compute(IEnumerable<AntiCheatSignal> signals, DateTime now)
        {
            var result = new List<AntiCheatSuspicion>();
            foreach (var player in signals.Where(s => s != null && !string.IsNullOrEmpty(s.Name)).GroupBy(s => s.Name, StringComparer.OrdinalIgnoreCase))
            {
                double sum = 0;
                var categories = new HashSet<string>();
                var reasons = new List<KeyValuePair<double, string>>();
                var cheatScores = new Dictionary<string, double>();
                var proofs = new List<string>();
                var ownCheats = new HashSet<string>();
                var externalCheats = new HashSet<string>();
                int concordant = 0;
                foreach (var group in player.GroupBy(s => s.Key))
                {
                    var weights = group.Select(s => Effective(s, now)).Where(w => w > 0.05).OrderByDescending(w => w).ToList();
                    if (weights.Count == 0) continue;
                    // Les répétitions comptent de moins en moins et ne dépassent jamais le double du plus fort signal.
                    double contribution = Math.Min(weights[0] * 2, weights[0] + 0.25 * weights.Skip(1).Sum());
                    sum += contribution;
                    string cheat = Cheat(group.Key);
                    double previous; cheatScores.TryGetValue(cheat, out previous); cheatScores[cheat] = previous + contribution;
                    string family = group.First().Category;
                    if (family != "history") categories.Add(family);
                    if (group.Key.StartsWith("ext-", StringComparison.Ordinal))
                    {
                        if (!AntiCheatExternal.Generic(ExternalKind(group.Key))) externalCheats.Add(cheat);
                    }
                    else if (OwnDetectors.Contains(group.Key)) ownCheats.Add(cheat);
                    // Preuves fortes : objet impossible, même indicateur sur plusieurs jours, ou revue manuelle « suspect » ; sinon des indices nombreux et concordants.
                    if (IsItemHack(group.Key)) proofs.Add(cheat);
                    else if (group.Key.StartsWith("ext-punished-", StringComparison.Ordinal)) proofs.Add(AppLanguage.Text("punished by an external anti-cheat: ", "sanctionné par un anti-cheat externe : ") + cheat);
                    else if (group.Key.StartsWith("recidive:", StringComparison.Ordinal)) proofs.Add(AppLanguage.Text("repeated on several days: ", "répété sur plusieurs jours : ") + cheat);
                    else if (group.Key.StartsWith("alert-", StringComparison.Ordinal) && group.Any(s => s.HalfLifeMinutes <= 0 && s.Weight >= 5)) proofs.Add(AppLanguage.Text("alert confirmed as suspicious by review", "alerte confirmée suspecte par la revue"));
                    if (family != "history" && contribution >= 1.5 && !group.Key.StartsWith("stat-", StringComparison.Ordinal) && !group.Key.StartsWith("trend-", StringComparison.Ordinal) && !group.Key.StartsWith("adv-", StringComparison.Ordinal) && group.Key != "crash-player" && group.Key != "player-data" && !group.Key.StartsWith("recidive:", StringComparison.Ordinal)) concordant++;
                    reasons.Add(new KeyValuePair<double, string>(contribution, group.First().Label + (weights.Count > 1 ? " x" + weights.Count : "") + " (+" + contribution.ToString("0.0") + ")"));
                }
                if (sum <= 0) continue;
                // Deux détecteurs indépendants (un plugin comme Grim et les indicateurs de ServerHome) qui visent la même triche valent une preuve.
                var corroborated = externalCheats.Intersect(ownCheats).ToList();
                foreach (string cheat in corroborated)
                    proofs.Add(AppLanguage.Text("confirmed by an external anti-cheat and by ServerHome: ", "confirmé par un anti-cheat externe et par ServerHome : ") + cheat);
                double factor = categories.Count >= 3 ? 1.8 : categories.Count == 2 ? 1.4 : 1.0;
                var suspicion = new AntiCheatSuspicion
                {
                    Name = player.Key,
                    Uuid = player.Select(s => s.Uuid).FirstOrDefault(u => !string.IsNullOrEmpty(u)),
                    Score = sum * factor * (1 + 0.15 * Math.Min(2, corroborated.Count))
                };
                suspicion.Tier = suspicion.Score >= HighScore ? 3 : suspicion.Score >= SuspectScore ? 2 : suspicion.Score >= WatchScore ? 1 : 0;
                bool convergent = concordant >= 4 && categories.Count >= 2;
                bool cheater = suspicion.Score >= CheaterScore && categories.Count >= 2 && (proofs.Count > 0 || convergent);
                if (cheater) suspicion.Tier = 4;
                foreach (var reason in reasons.OrderByDescending(r => r.Key)) suspicion.Reasons.Add(reason.Value);
                foreach (var cheat in cheatScores.OrderByDescending(c => c.Value)) suspicion.Cheats.Add(cheat.Key);
                if (cheater)
                    suspicion.Reasons.Insert(0, AppLanguage.Text("Cheater level: score ", "Niveau tricheur : score ") + CheaterScore.ToString("0") + AppLanguage.Text("+ in several families with ", " ou plus dans plusieurs familles avec ")
                        + (proofs.Count > 0 ? string.Join(", ", proofs.Distinct()) : AppLanguage.Text("4+ concordant indicators", "4 indicateurs concordants ou plus")));
                if (factor > 1)
                    suspicion.Reasons.Add(AppLanguage.Text("Several families of signals combined (", "Plusieurs familles de signaux combinées (") + string.Join(" + ", categories.OrderBy(c => c)) + "): x" + factor.ToString("0.0"));
                result.Add(suspicion);
            }
            return result.OrderByDescending(s => s.Score).ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }
}
