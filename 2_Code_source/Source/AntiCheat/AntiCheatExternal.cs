using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ProjetInfo
{
    // Importe les alertes que les anti-cheats au niveau des paquets (Grim, Vulcan, Matrix, NoCheatPlus, Spartan, Themis, Intave...) écrivent dans la console du serveur.
    // Ces plugins voient ce que ServerHome ne voit pas (paquets, prédiction de mouvement, rotations) : leurs alertes deviennent des signaux pondérés, croisés avec les nôtres.
    // Une alerte seule pèse peu ; seuls le volume, plusieurs types de triche et la concordance avec nos propres indicateurs font monter le niveau.
    internal sealed class AntiCheatExternal
    {
        private const int MaxHits = 4000, MaxPlayers = 2000;
        private static readonly Regex PlayerName = new Regex(@"\A[A-Za-z0-9_]{1,16}\z", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        // Le message doit commencer par le nom du plugin (éventuellement entre crochets) : le chat des joueurs (« <nom> ... ») et les messages /me ne peuvent pas fabriquer une alerte.
        private static readonly Regex Head = new Regex(
            @"\A\s*(?:\[[^\]\r\n]{0,24}\]\s*)*\[?(?<plugin>grim(?:ac)?|vulcan|matrix|nocheatplus|ncp|spartan|themis|intave|negativity|godseye|karhu|verus|polar|sparky|flux|anticheat)(?![A-Za-z0-9_\-])\]?(?<after>.*)\z",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        private static readonly Regex Subject = new Regex(@"\A[\]\)\s\u00bb>:|\-]*(?:player\s+)?(?<name>[A-Za-z0-9_]{1,16})\b(?<rest>.*)\z", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        private static readonly Regex Verb = new Regex(
            @"\b(?:has\s+)?(?:failed|flagged(?:\s+for)?|violated|triggered|(?:is\s+)?suspected\s+of|may\s+be\s+using|is\s+using|detected\s+for|punished\s+for|banned\s+for|kicked\s+for)\s+(?<check>[A-Za-z][\w.\- ]{0,40})",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        private static readonly Regex Failure = new Regex(@"\b(?:fail(?:ed|s)?|flag(?:ged)?|violat\w*|suspect\w*|trigger\w*|detect\w*)\b", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        private static readonly Regex Punish = new Regex(@"\b(?:punish(?:ed|ment)?|banned|was\s+kicked|has\s+been\s+kicked|kicked\s+for)\b", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        private static readonly Regex Violations = new Regex(@"(?:\(x|\bx|\bvl\b[:= ]*|\[\s*vl[:= ]*|\[|\()\s*(?<v>\d{1,5}(?:[.,]\d{1,2})?)", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        // Codes couleur Minecraft et séquences ANSI que certains plugins laissent dans la console.
        private static readonly Regex Colors = new Regex(@"\u00a7[0-9a-fk-orx]|\u001b\[[0-9;]*m", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        // Contrôles de chat, de spam ou de commandes : ce n’est pas de la triche de jeu, on ne les compte pas.
        private static readonly Regex Ignored = new Regex(@"chat|spam|command|captcha|login|register|password|color|advert|caps|repeat|flood", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        private static readonly HashSet<string> NotNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "alerts", "alert", "enabled", "disabled", "loading", "loaded", "version", "check", "checks", "player", "players", "the", "all", "debug", "config", "failed", "flagged", "punished", "banned", "kicked", "lost", "was", "has", "is", "joined", "left", "to", "for", "grim", "vulcan", "matrix", "spartan", "themis", "intave" };

        // L’ordre compte : le premier motif qui correspond au nom du contrôle l’emporte (portée avant aura, chute avant vol, inventaire avant mouvement).
        private static readonly KeyValuePair<string, Regex>[] Kinds =
        {
            K("reach", @"reach|hit-?box"),
            K("autoclick", @"auto-?click|clicker|\bcps\b|click-?speed"),
            K("scaffold", @"scaffold|tower|place|bridg|fast-?place|air-?place"),
            K("nuker", @"nuker|fast-?break|fast-?dig|break|dig\b|mining"),
            K("xray", @"x-?ray|ore-?finder"),
            K("timer", @"timer|game-?speed|blink"),
            K("velocity", @"velocity|knock-?back|anti-?kb"),
            K("nofall", @"no-?fall|ground-?spoof|ground|fall"),
            K("jesus", @"jesus|water-?walk|liquid|dolphin"),
            K("noslow", @"no-?slow|item-?use|slow-?down|sprint"),
            K("inventory", @"inventory|inv-?move|inv-?walk|container|auto-?totem|auto-?armor|chest-?steal|stealer"),
            K("phase", @"phase|no-?clip|clip|collision|step"),
            K("fly", @"fly|flight|hover|glide|air-?jump|gravity|levitat|jetpack|elytra|boat|vehicle|vertical|air-?strafe|spider|climb"),
            K("speed", @"speed|strafe|bhop|bunny|motion"),
            K("killaura", @"kill-?aura|aura|force-?field|aim|angle|direction|rotation|trigger-?bot|critical|auto-?block|heuristic|fight|attack|entity|combat"),
            K("bot", @"baritone|\bbot\b|path-?find|auto-?walk|auto-?mine"),
            K("exploit", @"exploit|crash|disabler|payload|lagger"),
            K("badpackets", @"bad-?packets?|packet|post(?!ion)|transaction|protocol|ping-?spoof|invalid|order"),
            K("movement", @"simulation|prediction|offset|movement|moving|move")
        };
        private static KeyValuePair<string, Regex> K(string kind, string pattern)
        { return new KeyValuePair<string, Regex>(kind, new Regex(pattern, RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)); }

        internal const string Other = "other";

        private sealed class Hit
        {
            internal string Name, Kind, Plugin;
            internal int Count;
            internal double MaxVl;
            internal long Last;
            internal bool Punished;
        }

        private readonly Dictionary<string, Hit> hits = new Dictionary<string, Hit>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> plugins = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        internal static string Classify(string check)
        {
            if (string.IsNullOrWhiteSpace(check)) return null;
            foreach (var pair in Kinds) if (pair.Value.IsMatch(check)) return pair.Key;
            return null;
        }

        internal static string Category(string kind)
        {
            switch (kind)
            {
                case "killaura": case "reach": case "autoclick": case "velocity": case "inventory": return "combat";
                case "scaffold": case "nuker": case "xray": return "world";
                case "exploit": case "badpackets": case Other: return "exploit";
                default: return "movement";
            }
        }

        private static double BaseWeight(string kind)
        {
            switch (kind)
            {
                case "fly": case "killaura": case "reach": case "xray": return 3;
                case "speed": case "autoclick": case "scaffold": case "nuker": case "timer": case "velocity": case "phase": case "movement": case "bot": case "exploit": return 2.5;
                case "jesus": case "noslow": return 2;
                case "nofall": case "inventory": return 1.5;
                default: return 1;
            }
        }

        // Fiabilité relative selon le plugin : la prédiction de mouvement de Grim produit très peu de faux positifs, les contrôles heuristiques de NoCheatPlus ou Spartan davantage.
        private static double Credibility(string plugin)
        {
            switch ((plugin ?? "").ToLowerInvariant())
            {
                case "grim": return 1.0;
                case "vulcan": case "matrix": case "intave": case "polar": case "karhu": case "verus": case "themis": case "godseye": case "sparky": return 0.9;
                case "spartan": case "flux": return 0.8;
                default: return 0.75;
            }
        }

        private static string Plugin(string token)
        {
            string value = token.ToLowerInvariant();
            return value == "grimac" ? "grim" : value == "ncp" ? "nocheatplus" : value;
        }

        // Libellé du type de triche, identique à celui des indicateurs propres à ServerHome pour que les deux sources se recoupent.
        internal static string CheatLabel(string kind)
        {
            switch (kind)
            {
                case "speed": return AntiCheatFusion.Cheat("speedlock");
                case "fly": return AntiCheatFusion.Cheat("fly");
                case "killaura": return AntiCheatFusion.Cheat("angle");
                case "reach": return AntiCheatFusion.Cheat("reach");
                case "autoclick": return AntiCheatFusion.Cheat("click");
                case "nuker": return AntiCheatFusion.Cheat("stat-nuker");
                case "xray": return AntiCheatFusion.Cheat("xray");
                case "exploit": return AntiCheatFusion.Cheat("log-exploit");
                case "scaffold": return AppLanguage.Text("Scaffold / FastPlace", "Scaffold / FastPlace");
                case "timer": return "Timer";
                case "velocity": return AppLanguage.Text("Anti-knockback", "Anti-recul (velocity)");
                case "nofall": return "NoFall";
                case "jesus": return AppLanguage.Text("Jesus (water walking)", "Jesus (marche sur l’eau)");
                case "phase": return AppLanguage.Text("Phase / NoClip", "Phase / NoClip");
                case "noslow": return "NoSlow";
                case "inventory": return AppLanguage.Text("Inventory hack", "Triche d’inventaire");
                case "bot": return AppLanguage.Text("Bot / Baritone", "Bot / Baritone");
                case "badpackets": return AppLanguage.Text("Invalid packets", "Paquets invalides");
                case "movement": return AppLanguage.Text("Abnormal movement", "Mouvement anormal");
                default: return AppLanguage.Text("Other (external anti-cheat)", "Autre (anti-cheat externe)");
            }
        }

        // Types trop génériques pour servir de preuve en recoupant nos propres indicateurs.
        internal static bool Generic(string kind) { return kind == Other || kind == "badpackets" || kind == "movement"; }

        // Filtre rapide avant toute expression régulière : une alerte contient toujours l’un de ces mots.
        internal static bool Looks(string line)
        {
            int cut = line.IndexOf("]: ", StringComparison.Ordinal);
            if (cut < 0 || cut > 220 || line.Length - cut > 600) return false;
            return line.IndexOf("fail", cut, StringComparison.OrdinalIgnoreCase) >= 0 || line.IndexOf("flag", cut, StringComparison.OrdinalIgnoreCase) >= 0
                || line.IndexOf("VL", cut, StringComparison.Ordinal) >= 0 || line.IndexOf("punish", cut, StringComparison.OrdinalIgnoreCase) >= 0
                || line.IndexOf("banned", cut, StringComparison.OrdinalIgnoreCase) >= 0 || line.IndexOf("kicked", cut, StringComparison.OrdinalIgnoreCase) >= 0
                || line.IndexOf("violat", cut, StringComparison.OrdinalIgnoreCase) >= 0 || line.IndexOf("suspect", cut, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        internal sealed class Alert { internal string Name, Plugin, Kind; internal double Vl; internal bool Punished; }

        // Lit une ligne de console ; null si ce n’est pas une alerte d’un anti-cheat connu.
        internal static Alert Parse(string line)
        {
            int cut = line.IndexOf("]: ", StringComparison.Ordinal);
            if (cut < 0) return null;
            string message = line.Substring(cut + 3);
            if (message.Length > 600) return null;
            if (message.IndexOf('\u00a7') >= 0 || message.IndexOf('\u001b') >= 0) message = Colors.Replace(message, "");
            Match head = Head.Match(message);
            if (!head.Success) return null;
            Match subject = Subject.Match(head.Groups["after"].Value);
            if (!subject.Success) return null;
            string name = subject.Groups["name"].Value, rest = subject.Groups["rest"].Value;
            if (NotNames.Contains(name) || !PlayerName.IsMatch(name)) return null;
            bool punished = Punish.IsMatch(rest);
            Match verb = Verb.Match(rest);
            double vl = 0;
            Match number = Violations.Match(rest);
            if (number.Success) double.TryParse(number.Groups["v"].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out vl);
            if (!verb.Success && !punished && !Failure.IsMatch(rest) && !number.Success) return null;
            string check = verb.Success ? verb.Groups["check"].Value : rest.Trim();
            if (check.Length > 40) check = check.Substring(0, 40);
            if (Ignored.IsMatch(check)) return null;
            string kind = Classify(check) ?? (verb.Success ? null : Classify(rest)) ?? Other;
            // Un type inconnu n’est retenu que s’il porte un niveau de violation ou une sanction ; sinon ce n’est que du bruit de console.
            if (kind == Other && !number.Success && !punished) return null;
            return new Alert { Name = name, Plugin = Plugin(head.Groups["plugin"].Value), Kind = kind, Vl = Math.Min(vl, 100000), Punished = punished };
        }

        // time : secondes Unix de la ligne (-1 si inconnue) ; lagging : le serveur était en retard, les alertes de mouvement sont alors peu fiables.
        internal bool Feed(string line, long time, bool lagging)
        {
            var alert = Parse(line);
            if (alert == null) return false;
            if (lagging && !alert.Punished) { Lagged++; return true; }
            if (time < 0) time = AntiCheatInventory.ToUnix(DateTime.UtcNow);
            int count; plugins.TryGetValue(alert.Plugin, out count); plugins[alert.Plugin] = count + 1;
            string key = alert.Name + "|" + alert.Kind + "|" + (time / 86400).ToString(CultureInfo.InvariantCulture) + (alert.Punished ? "|P" : "");
            Hit hit;
            if (!hits.TryGetValue(key, out hit))
            {
                if (hits.Count >= MaxHits || (names.Count >= MaxPlayers && !names.Contains(alert.Name))) return true;
                names.Add(alert.Name);
                hits[key] = hit = new Hit { Name = alert.Name, Kind = alert.Kind, Plugin = alert.Plugin, Punished = alert.Punished };
            }
            hit.Count++;
            hit.MaxVl = Math.Max(hit.MaxVl, alert.Vl);
            hit.Last = Math.Max(hit.Last, time);
            if (Credibility(alert.Plugin) > Credibility(hit.Plugin)) hit.Plugin = alert.Plugin;
            return true;
        }

        internal int Lagged;

        // Poids d’un type d’alerte pour un joueur et un jour : croît lentement avec le nombre d’alertes et le niveau de violation, plafonné.
        internal static double WeightOf(string kind, string plugin, int count, double maxVl, bool punished)
        {
            double credibility = Credibility(plugin);
            if (punished) return Math.Min(8, 4 * credibility);
            double volume = Math.Min(1.6, 0.4 + 0.35 * Math.Log(1 + count, 2));
            double level = maxVl >= 30 ? 1.15 : maxVl >= 10 ? 1.05 : 1;
            return Math.Min(8, BaseWeight(kind) * volume * credibility * level);
        }

        internal static string Key(string kind, bool punished) { return punished ? "ext-punished-" + kind : "ext-" + kind; }

        internal void Append(StringBuilder report, List<AntiCheatSignal> findings)
        {
            report.AppendLine("== " + AppLanguage.Text("Alerts of packet-level anti-cheat plugins (Grim, Vulcan, Matrix, NoCheatPlus...)", "Alertes des plugins anti-cheat au niveau des paquets (Grim, Vulcan, Matrix, NoCheatPlus...)") + " ==");
            if (hits.Count == 0)
            {
                report.AppendLine(AppLanguage.Text(
                    "No alert found in the logs read. Without such a plugin ServerHome relies on its own indicators; with one, make sure it prints its alerts to the console (Grim: alerts console output, Vulcan: console alerts) so they can be read here.",
                    "Aucune alerte trouvée dans les logs lus. Sans ce type de plugin, ServerHome s’appuie sur ses seuls indicateurs ; avec un tel plugin, vérifiez qu’il affiche ses alertes dans la console (Grim : alertes en console, Vulcan : alertes console) pour qu’elles soient lues ici."));
                if (Lagged > 0) report.AppendLine(AppLanguage.Text(Lagged + " alert(s) ignored while the server was lagging.", Lagged + " alerte(s) ignorée(s) pendant un retard du serveur."));
                return;
            }
            report.AppendLine(AppLanguage.Text("Plugins seen: ", "Plugins vus : ") + string.Join(", ", plugins.OrderByDescending(p => p.Value).Select(p => p.Key + " (" + p.Value + ")")));
            DateTime now = DateTime.UtcNow;
            var rows = new List<KeyValuePair<double, string>>();
            foreach (var hit in hits.Values)
            {
                double weight = WeightOf(hit.Kind, hit.Plugin, hit.Count, hit.MaxVl, hit.Punished);
                DateTime time = AntiCheatInventory.FromUnix(hit.Last);
                if (time > now) time = now;
                string cheat = CheatLabel(hit.Kind);
                string label = (hit.Punished ? AppLanguage.Text("Punished by ", "Sanctionné par ") : "") + hit.Plugin + " : " + cheat + " x" + hit.Count
                    + (hit.MaxVl > 0 ? " (VL " + hit.MaxVl.ToString("0.#", CultureInfo.InvariantCulture) + ")" : "");
                findings.Add(new AntiCheatSignal { Name = hit.Name, Key = Key(hit.Kind, hit.Punished), Label = label, Category = Category(hit.Kind), Weight = weight, Time = time });
                rows.Add(new KeyValuePair<double, string>(weight, (hit.Punished || hit.Count >= 10 ? "(!) " : "    ") + hit.Name + " | " + AntiCheatInventory.FromUnix(hit.Last).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                    + " | " + cheat + " | " + hit.Count + " | " + (hit.MaxVl > 0 ? hit.MaxVl.ToString("0.#", CultureInfo.InvariantCulture) : "-") + " | " + hit.Plugin + (hit.Punished ? " | " + AppLanguage.Text("punished", "sanctionné") : "")));
            }
            report.AppendLine(AppLanguage.Text("Player | day | cheat type | alerts | max VL | plugin", "Joueur | jour | type de triche | alertes | VL max | plugin"));
            foreach (var row in rows.OrderByDescending(r => r.Key).Take(60)) report.AppendLine(row.Value);
            if (Lagged > 0) report.AppendLine(AppLanguage.Text(Lagged + " alert(s) ignored while the server was lagging (\"Can't keep up\" in the 15 s before).", Lagged + " alerte(s) ignorée(s) pendant un retard du serveur (« Can't keep up » dans les 15 s précédentes)."));
            report.AppendLine(AppLanguage.Text(
                "(!) = 10+ alerts of one type in a day, or a punishment applied by the plugin. One signal per player, cheat type and day; the weight grows slowly with the number of alerts and depends on the plugin's reliability. These alerts are an independent source: when they agree with ServerHome's own indicators for the same cheat, the player rises faster. Lag, ping spikes and unusual clients still cause false alerts.",
                "(!) = 10 alertes ou plus d’un même type dans la journée, ou une sanction appliquée par le plugin. Un signal par joueur, type de triche et jour ; le poids croît lentement avec le nombre d’alertes et dépend de la fiabilité du plugin. Ces alertes forment une source indépendante : lorsqu’elles concordent avec les indicateurs propres à ServerHome pour la même triche, le joueur monte plus vite. Lag, pics de ping et clients inhabituels causent encore de fausses alertes."));
        }
    }
}
