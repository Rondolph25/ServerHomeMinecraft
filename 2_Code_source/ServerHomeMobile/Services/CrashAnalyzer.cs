using System.Globalization;
using System.Text.RegularExpressions;

namespace ServerHomeMobile.Services;

// Résultat d'analyse d'un plantage : cause probable, mods suspects et conseil. Aucune action n'est effectuée ici.
public sealed class CrashDiagnosis
{
    public string Cause = "unknown";
    public string Summary = "";
    public string Advice = "";
    public string Detail = "";
    public readonly List<string> SuspectMods = new();
    public readonly List<string> MissingMods = new();
    public bool Found => Cause != "unknown" || SuspectMods.Count > 0;
}

// Même analyse que le logiciel Windows (expressions régulières sur le rapport et la fin du journal).
public static class CrashAnalyzer
{
    private static readonly HashSet<string> Ignored = new(StringComparer.OrdinalIgnoreCase)
    {
        "minecraft", "forge", "neoforge", "fml", "java", "fabricloader", "fabric", "fabric-api", "fabricapi", "mcp", "none", "unknown", "quilt_loader", "javafml", "lowcodefml",
        "net", "com", "org", "io", "me", "dev", "mojang", "minecraftforge", "neoforged", "fabricmc", "spongepowered", "cpw", "sun", "jdk", "the", "at", "by", "mixin"
    };

    private const string Id = @"[a-z0-9][a-z0-9_\-\.]{1,63}";
    private const RegexOptions Ci = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;
    private const RegexOptions Cv = RegexOptions.CultureInvariant;

    public static CrashDiagnosis Analyze(string? crashReport, string? logTail)
    {
        string report = crashReport ?? "";
        string all = report + "\n" + (logTail ?? "");
        var d = new CrashDiagnosis();

        if (Regex.IsMatch(all, @"You need to agree to the EULA", Cv))
            return Set(d, "eula", "L'EULA n'a pas été acceptée.", "Mettez eula=true dans eula.txt (vous acceptez l'EULA de Mojang), puis relancez le serveur.");

        Match m = Regex.Match(all, @"class file version (\d+)\.\d+.*?(?:up to|to) (\d+)\.\d+", Cv | RegexOptions.Singleline);
        if (all.Contains("UnsupportedClassVersionError", StringComparison.Ordinal) || m.Success)
        {
            int need = 0, have = 0;
            if (m.Success) { int.TryParse(m.Groups[1].Value, out need); int.TryParse(m.Groups[2].Value, out have); }
            string java = need > 44 ? (need - 44).ToString(CultureInfo.InvariantCulture) : "?";
            string installed = have > 44 ? (have - 44).ToString(CultureInfo.InvariantCulture) : "?";
            Set(d, "java", "Mauvaise version de Java (Java " + java + " requis, le serveur utilise Java " + installed + ").",
                "Installez la version de Java requise par cette version de Minecraft / ce mod et faites-la utiliser par le serveur.");
            AddMod(d.SuspectMods, SuspectedMods(report).FirstOrDefault());
            return d;
        }

        if (Regex.IsMatch(all, @"java\.lang\.OutOfMemoryError|Out of memory|GC overhead limit exceeded|There is insufficient memory", Ci))
            return Suspects(Set(d, "memory", "Le serveur a manqué de mémoire (OutOfMemoryError).",
                "Augmentez la RAM allouée au serveur (-Xmx), ou retirez les mods lourds / réduisez la distance de rendu."), report);

        if (Regex.IsMatch(all, @"FAILED TO BIND TO PORT|Address already in use|Perhaps a server is already running on that port", Ci))
            return Set(d, "port", "Le port du serveur est déjà utilisé.",
                "Un autre serveur ou une ancienne instance utilise ce port. Arrêtez-la, ou changez server-port dans server.properties.");

        if (Regex.IsMatch(all, @"A single server tick took|Considering it to be crashed|Watchdog", Cv))
            return Suspects(Set(d, "watchdog", "Le serveur s'est figé (un tick a été trop long ; watchdog).",
                "Un mod/plugin, une ferme d'entités ou un chunk corrompu bloque le thread principal. Vérifiez les suspects, prégénérez le monde et réduisez le nombre d'entités."), report);

        bool missing = false;
        foreach (Match x in Regex.Matches(all, @"Mod ID: '(" + Id + @")', Requested by: '(" + Id + @")'", Ci))
        { AddMod(d.MissingMods, x.Groups[1].Value); AddMod(d.SuspectMods, x.Groups[2].Value); missing = true; }
        foreach (Match x in Regex.Matches(all, @"Mod '([^']+)' \((" + Id + @")\) \S+ requires (?:any version|version [^\n]*?) of (?:mod )?'?([^'\s,\)\n]+)'?(?: \((" + Id + @")\))?[^\n]*?, which is missing", Ci))
        { AddMod(d.SuspectMods, x.Groups[2].Value); AddMod(d.MissingMods, x.Groups[4].Success ? x.Groups[4].Value : x.Groups[3].Value); missing = true; }
        foreach (Match x in Regex.Matches(all, @"Mod (" + Id + @") requires (?:any version|version [^\n]*?) of (" + Id + @"), which is missing", Ci))
        { AddMod(d.SuspectMods, x.Groups[1].Value); AddMod(d.MissingMods, x.Groups[2].Value); missing = true; }
        // Forge 1.12.2 : « Mod Nom (modid) requires [dependance@[1.0,)] ».
        foreach (Match x in Regex.Matches(all, @"Mod [^\r\n(]*\((" + Id + @")\) requires \[?(" + Id + @")@", Ci))
        { AddMod(d.SuspectMods, x.Groups[1].Value); AddMod(d.MissingMods, x.Groups[2].Value); missing = true; }
        if (all.Contains("Missing or unsupported mandatory dependencies", StringComparison.Ordinal) || all.Contains("MissingModsException", StringComparison.Ordinal)) missing = true;
        if (missing || all.Contains("Incompatible mod set", StringComparison.Ordinal) || all.Contains("Some of your mods are incompatible", StringComparison.Ordinal))
        {
            string needs = d.MissingMods.Count > 0 ? " (" + string.Join(", ", d.MissingMods) + ")" : "";
            return Set(d, "dependency", "Un mod a besoin d'un autre mod absent ou dans la mauvaise version" + needs + ".",
                "Installez le mod manquant dans la bonne version pour votre chargeur et votre version de Minecraft, ou retirez le mod qui en dépend.");
        }

        if (Regex.IsMatch(all, @"MixinTransformerError|InvalidMixinException|Mixin apply failed|Mixin transformation of|MixinApplyError|Critical injection failure", Cv))
        {
            foreach (Match x in Regex.Matches(all, @"(?:mixins?\.(" + Id + @")\.json|(" + Id + @")\.mixins?\.json|\[(" + Id + @")\.mixins?\.json)", Ci))
                for (int g = 1; g <= 3; g++) if (x.Groups[g].Success) AddMod(d.SuspectMods, x.Groups[g].Value);
            return Suspects(Set(d, "mixin", "Un mod n'a pas pu modifier le jeu (erreur Mixin).",
                "Cela signifie en général qu'un mod n'est pas compatible avec votre version de Minecraft, votre chargeur ou un autre mod. Mettez à jour ou retirez le mod suspect."), report);
        }

        // Mod prévu pour le client seulement, installé sur le serveur.
        if (Regex.IsMatch(all, @"Attempted to load class \S+ for invalid side SERVER|(?:NoClassDefFoundError|ClassNotFoundException)[:\s]+net[./]minecraft[./]client[./]|Could not find class net[./]minecraft[./]client", Ci))
        {
            foreach (string mod in LoaderMods(all)) AddMod(d.SuspectMods, mod);
            return Suspects(Set(d, "clientonly", "Un mod prévu uniquement pour le client est installé sur le serveur.",
                "Retirez le ou les mods suspects du dossier mods du serveur (les joueurs les gardent sur leur ordinateur), ou remplacez-les par une version serveur."), report);
        }

        if (Regex.IsMatch(all, @"Unexpected end of ZLIB|Failed to load level|Failed to read level\.dat|Corrupt.*region|Couldn't load chunk|Region file .* is corrupt|Exception reading .*\.mca|level\.dat.*(?:corrupt|invalid)", Ci))
            return Set(d, "world", "Le monde ou un fichier de région semble corrompu.",
                "Restaurez une sauvegarde du monde, ou restaurez level.dat_old. Ne relancez pas le serveur avant la restauration.");

        m = Regex.Match(all, @"(java\.lang\.(?:NoSuchMethodError|NoSuchFieldError|AbstractMethodError|IncompatibleClassChangeError)|java\.lang\.NoClassDefFoundError|java\.lang\.ClassNotFoundException|ClassNotFoundException|NoClassDefFoundError)[:\s]+([^\r\n]*)", Cv);
        if (m.Success)
        {
            foreach (string guess in PackageGuesses(m.Groups[2].Value)) AddMod(d.SuspectMods, guess);
            foreach (string mod in SuspectedMods(report)) AddMod(d.SuspectMods, mod);
            d.Detail = Cut(m.Value, 200);
            return Suspects(Set(d, "incompatible", "Un mod appelle du code inexistant (versions incompatibles).",
                "Un mod a été construit pour une autre version du jeu ou d'un autre mod. Mettez tous les mods à jour pour la même version de Minecraft et le même chargeur."), report);
        }

        if (Regex.IsMatch(all, @"Ticking (?:entity|block entity|world|player)|Exception ticking world|Exception in server tick loop|Entity being ticked|Block entity being ticked", Ci))
        {
            foreach (Match x in Regex.Matches(report, @"(?:Entity Type|Block Entity Type|Block Entity Type ID):\s*(" + Id + @"):", Ci)) AddMod(d.SuspectMods, x.Groups[1].Value);
            foreach (Match x in Regex.Matches(report, @"Block\s*\{?(" + Id + @"):", Ci)) AddMod(d.SuspectMods, x.Groups[1].Value);
            return Suspects(Set(d, "ticking", "Une entité ou un bloc a planté pendant son traitement par le serveur.",
                "Le rapport donne l'emplacement. Mettez à jour ou retirez le mod propriétaire de cette entité/ce bloc, ou retirez-la du monde avec un éditeur."), report);
        }

        foreach (string mod in SuspectedMods(report)) AddMod(d.SuspectMods, mod);
        foreach (string mod in LoaderMods(all)) AddMod(d.SuspectMods, mod);
        m = Regex.Match(report, @"^Description:\s*(.+)$", RegexOptions.Multiline | Cv);
        string description = m.Success ? m.Groups[1].Value.Trim() : "";
        string root = RootCause(all);
        if (root.Length == 0) root = FirstException(report);
        if (d.SuspectMods.Count > 0 || description.Length > 0 || root.Length > 0)
        {
            d.Detail = Cut(root.Length > 0 ? root : description, 240);
            string what = Cut(description.Length > 0 ? description : root, 160);
            return Suspects(Set(d, d.SuspectMods.Count > 0 ? "mod" : "error",
                d.SuspectMods.Count > 0 ? "Le rapport de plantage désigne un ou plusieurs mods." : "Le serveur a planté : " + what,
                "Mettez à jour ou désactivez temporairement les mods suspects, puis relancez. Si rien n'est suspecté, envoyez le rapport aux auteurs des mods."), report);
        }
        return d;
    }

    private static CrashDiagnosis Set(CrashDiagnosis d, string cause, string summary, string advice)
    {
        d.Cause = cause; d.Summary = summary; d.Advice = advice;
        return d;
    }

    private static CrashDiagnosis Suspects(CrashDiagnosis d, string report)
    {
        foreach (string mod in SuspectedMods(report)) AddMod(d.SuspectMods, mod);
        foreach (string mod in LoaderMods(report)) AddMod(d.SuspectMods, mod);
        return d;
    }

    // Forge 1.12.2 : « Caught exception from Nom (modid) » et table des mods dont l'état contient E (en erreur).
    public static List<string> LoaderMods(string text)
    {
        var result = new List<string>();
        if (string.IsNullOrEmpty(text)) return result;
        foreach (Match x in Regex.Matches(text, @"Caught exception from [^\r\n]*\((" + Id + @")\)[ \t]*(?:\r?\n|$)", Ci))
            AddMod(result, x.Groups[1].Value);
        foreach (Match x in Regex.Matches(text, @"^[ \t]*\|?[ \t]*(?-i:[ULCHIJAD]*E[ULCHIJAD]*)[ \t]*\|[ \t]*(" + Id + @")[ \t]*\|", RegexOptions.Multiline | Ci))
            AddMod(result, x.Groups[1].Value);
        return result;
    }

    // Première ligne d'exception du rapport (plus parlante qu'une description générique).
    private static string FirstException(string report)
    {
        Match m = Regex.Match(report ?? "", @"^(?:[\w$]+\.)+[\w$]*(?:Exception|Error)\b[^\r\n]*", RegexOptions.Multiline | Cv);
        return m.Success ? m.Value.Trim() : "";
    }

    // « Suspected Mods: » (Forge/NeoForge) : soit sur la ligne, soit en liste indentée.
    public static List<string> SuspectedMods(string report)
    {
        var result = new List<string>();
        if (string.IsNullOrEmpty(report)) return result;
        Match m = Regex.Match(report, @"Suspected Mods?:[ \t]*([^\r\n]*)((?:\r?\n[ \t]+[^\r\n]*)*)", Cv);
        if (!m.Success) return result;
        string block = m.Groups[1].Value + "\n" + m.Groups[2].Value;
        foreach (string item in block.Split(new[] { ',', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries))
        {
            Match id = Regex.Match(item, @"^\s*(" + Id + @")\b", Ci);
            if (id.Success) AddMod(result, id.Groups[1].Value);
        }
        return result;
    }

    private static void AddMod(List<string> list, string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        id = id.Trim().Trim('\'', '"', '.');
        if (id.Length < 2 || Ignored.Contains(id)) return;
        if (!list.Contains(id, StringComparer.OrdinalIgnoreCase)) list.Add(id);
    }

    // Le nom d'une classe absente (com.exemple.mod.Classe) donne souvent l'identifiant du mod.
    private static IEnumerable<string> PackageGuesses(string text)
    {
        Match m = Regex.Match(text ?? "", @"([a-z][a-z0-9_]*(?:[./][a-z][a-z0-9_]*){2,})", Ci);
        if (!m.Success) yield break;
        int emitted = 0;
        foreach (string part in m.Groups[1].Value.Replace('/', '.').Split('.'))
        {
            if (part.Length < 3 || Ignored.Contains(part)) continue;
            yield return part;
            if (++emitted >= 2) yield break;
        }
    }

    private static string RootCause(string text)
    {
        string last = "";
        foreach (Match m in Regex.Matches(text ?? "", @"^Caused by:\s*([^\r\n]+)", RegexOptions.Multiline | Cv)) last = m.Groups[1].Value.Trim();
        return last;
    }

    private static string Cut(string text, int max)
    {
        text = (text ?? "").Trim();
        return text.Length <= max ? text : text.Substring(0, max) + "…";
    }
}
