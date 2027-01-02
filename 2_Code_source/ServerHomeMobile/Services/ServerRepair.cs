using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ServerHomeMobile.Services;

// Ce que l'analyse du dossier serveur a trouvé : fichiers de démarrage manquants et loader à (ré)installer.
public sealed class ServerRepairPlan
{
    public string Launcher = "", Kind = "", LoaderVersion = "", Installer = "";
    public bool HasLibraries, HasLauncherCandidate;
    public readonly List<string> Missing = new List<string>();
    public readonly List<string> Installers = new List<string>();

    public string? MinecraftVersion => ServerRepair.MinecraftOf(Kind, LoaderVersion);
    public int JavaMajor => ServerRepair.JavaMajorForMinecraft(MinecraftVersion);
    public bool HasProblem => Missing.Count > 0 || (Launcher.Length == 0 && !HasLauncherCandidate && Installers.Count > 0 && !HasLibraries);
    // Réparable = on sait quel loader installer (fichier manquant, ou installateur déjà dans le dossier).
    public bool CanRepair => HasProblem && Kind.Length > 0 && LoaderVersion.Length > 0;
    public string LoaderLabel => (Kind == "neoforge" ? "NeoForge " : "Forge ") + LoaderVersion;
}

// Réparation universelle d'un serveur Forge/NeoForge : installateur du pack exécuté, ou téléchargé depuis le Maven officiel.
// Le script ServerRepair.sh est partagé avec le logiciel Windows (ressource intégrée).
public static class ServerRepair
{
    private static readonly Regex SafeVersion = new Regex(@"^[0-9][0-9A-Za-z._+-]{0,40}$", RegexOptions.CultureInvariant);
    private static readonly Regex SafePath = new Regex(@"^[A-Za-z0-9._+/-]{1,200}$", RegexOptions.CultureInvariant);
    private static readonly Regex LibraryPath = new Regex(@"^libraries/net/(?<group>minecraftforge/forge|neoforged/neoforge|neoforged/forge)/(?<v>[^/]+)/", RegexOptions.CultureInvariant);
    private static readonly Regex ForgeJar = new Regex(@"^forge-(?<v>\d+\.\d+(?:\.\d+)?-\d[0-9A-Za-z._+-]*?)(?:-universal|-server)?\.jar$", RegexOptions.CultureInvariant);
    private static readonly Regex InstallerName = new Regex(@"^(?:.*/)?(?<n>neoforge|forge)-(?<v>[0-9][0-9A-Za-z._+-]*)-installer\.jar$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    // Même préparation de start.sh que le logiciel Windows (renomme run.sh, adopte un lanceur du pack, ou en génère un).
    private const string PrepareLauncherShell =
        "if [ ! -f start.sh ] && [ -f run.sh ]; then mv -- run.sh start.sh || exit 1; fi; "
        + "if [ ! -f start.sh ]; then launcher=$(find . -maxdepth 1 -type f -iregex '\\./\\(startserver\\|start[-_]server\\|serverstart\\|server[-_]start\\|launchserver\\|launch[-_]server\\|launch\\|startup\\)\\.sh' | head -n 1); "
        + "if [ -n \"$launcher\" ]; then printf '#!/bin/bash\\ncd \"$(dirname \"$0\")\" || exit 1\\nexec bash \"./%s\" \"$@\"\\n' \"$(basename \"$launcher\")\" > start.sh || exit 1; echo \"[ServerHome] start.sh created from $(basename \"$launcher\")\"; fi; fi; "
        + "if [ ! -f start.sh ]; then args=$(find libraries/net -maxdepth 5 -name unix_args.txt 2>/dev/null | head -n 1); "
        + "if [ -n \"$args\" ]; then [ -f user_jvm_args.txt ] || touch user_jvm_args.txt; printf '#!/bin/bash\\ncd \"$(dirname \"$0\")\" || exit 1\\nexec java @user_jvm_args.txt @%s nogui \"$@\"\\n' \"$args\" > start.sh || exit 1; echo '[ServerHome] start.sh created from the Forge/NeoForge arguments file'; fi; fi; "
        + "if [ ! -f start.sh ] && [ -f fabric-server-launch.jar ]; then [ -f user_jvm_args.txt ] || touch user_jvm_args.txt; printf '#!/bin/bash\\ncd \"$(dirname \"$0\")\" || exit 1\\nexec java @user_jvm_args.txt -jar fabric-server-launch.jar nogui \"$@\"\\n' > start.sh || exit 1; echo '[ServerHome] start.sh created for Fabric'; fi; "
        + "if [ -f start.sh ]; then sed -i 's/\\r$//' start.sh && chmod +x -- start.sh; else echo '[Error] No start.sh, run.sh or known launcher was found' >&2; exit 1; fi";

    private static string CommandFor(string arguments)
    {
        using Stream stream = typeof(ServerRepair).Assembly.GetManifestResourceStream("ServerRepair.sh")
            ?? throw new InvalidOperationException("Le script de réparation est absent de l'application.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        string script = reader.ReadToEnd().Replace("\r\n", "\n").Replace("@@PREPARE@@", PrepareLauncherShell);
        string encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(script));
        return "bash -c \"$(printf %s " + Sh.Q(encoded) + " | base64 -d)\" serverhome " + arguments;
    }

    // Lecture seule : aucun fichier n'est modifié.
    public static ServerRepairPlan Inspect(Remote remote, string directory)
        => Parse(remote.Run(CommandFor("inspect " + Sh.Q(directory)), TimeSpan.FromSeconds(30)));

    public static ServerRepairPlan Parse(string output)
    {
        var plan = new ServerRepairPlan();
        foreach (string raw in (output ?? "").Replace("\r", "").Split('\n'))
        {
            int space = raw.IndexOf(' ');
            string key = space < 0 ? raw : raw.Substring(0, space), value = space < 0 ? "" : raw.Substring(space + 1).Trim();
            switch (key)
            {
                case "LAUNCHER": if (SafePath.IsMatch(value)) plan.Launcher = value; break;
                case "CANDIDATE": plan.HasLauncherCandidate = true; break;
                case "LIBRARIES": plan.HasLibraries = value == "1"; break;
                case "MISSING": if (SafePath.IsMatch(value) && !value.Contains("..") && plan.Missing.Count < 20) plan.Missing.Add(value); break;
                case "INSTALLER": if (SafePath.IsMatch(value) && !value.Contains("..") && value.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) && plan.Installers.Count < 10) plan.Installers.Add(value); break;
            }
        }
        Resolve(plan);
        return plan;
    }

    // Déduit le loader : d'abord du chemin manquant (libraries/...), puis du nom du jar manquant, enfin de l'installateur présent.
    private static void Resolve(ServerRepairPlan plan)
    {
        foreach (string path in plan.Missing)
        {
            Match library = LibraryPath.Match(path);
            if (!library.Success || !SafeVersion.IsMatch(library.Groups["v"].Value)) continue;
            string group = library.Groups["group"].Value;
            plan.Kind = group == "neoforged/neoforge" ? "neoforge" : group == "neoforged/forge" ? "neoforgelegacy" : "forge";
            plan.LoaderVersion = library.Groups["v"].Value;
            break;
        }
        if (plan.Kind.Length == 0)
            foreach (string path in plan.Missing)
            {
                Match jar = ForgeJar.Match(path);
                if (!jar.Success || path.Contains('/') || !SafeVersion.IsMatch(jar.Groups["v"].Value)) continue;
                plan.Kind = "forge";
                plan.LoaderVersion = jar.Groups["v"].Value;
                break;
            }

        foreach (string installer in plan.Installers)
        {
            Match match = InstallerName.Match(installer);
            if (!match.Success || !SafeVersion.IsMatch(match.Groups["v"].Value)) continue;
            if (plan.Kind.Length == 0)
            {
                plan.Kind = string.Equals(match.Groups["n"].Value, "neoforge", StringComparison.OrdinalIgnoreCase) ? "neoforge" : "forge";
                plan.LoaderVersion = match.Groups["v"].Value;
                plan.Installer = installer;
                break;
            }
            if (match.Groups["v"].Value == plan.LoaderVersion)
            {
                plan.Installer = installer;
                break;
            }
        }
    }

    // Version Minecraft visée par un loader : « 1.20.1-47.4.10 » → 1.20.1 ; NeoForge « 21.1.172 » → 1.21.1 ; « 26.1.0.5 » → 26.1.
    public static string? MinecraftOf(string kind, string loaderVersion)
    {
        if (string.IsNullOrEmpty(loaderVersion)) return null;
        if (kind == "neoforge")
        {
            Match neo = Regex.Match(loaderVersion, @"^(?<a>\d+)\.(?<b>\d+)");
            if (!neo.Success) return null;
            int major = int.Parse(neo.Groups["a"].Value, CultureInfo.InvariantCulture);
            string minor = neo.Groups["b"].Value;
            if (major >= 26) return major + "." + minor;
            return "1." + major + (minor == "0" ? "" : "." + minor);
        }
        Match forge = Regex.Match(loaderVersion, @"^(?<v>\d+\.\d+(?:\.\d+)?)-");
        return forge.Success ? forge.Groups["v"].Value : null;
    }

    // Java exigé par Minecraft (0 = inconnu : on ne touche pas à Java).
    public static int JavaMajorForMinecraft(string? minecraft)
    {
        Match match = Regex.Match(minecraft ?? "", @"^(?<a>\d+)\.(?<b>\d+)(?:\.(?<c>\d+))?$");
        if (!match.Success) return 0;
        int a = int.Parse(match.Groups["a"].Value, CultureInfo.InvariantCulture), b = int.Parse(match.Groups["b"].Value, CultureInfo.InvariantCulture);
        int c = match.Groups["c"].Success ? int.Parse(match.Groups["c"].Value, CultureInfo.InvariantCulture) : 0;
        if (a >= 26) return 25;
        if (a != 1) return 0;
        if (b < 17) return 8;
        if (b >= 21 || (b == 20 && c >= 5)) return 21;
        return 17;
    }

    // Traduit les codes « @@... » du script ; les autres lignes (sortie de l'installateur) sont gardées telles quelles.
    public static string Describe(string line)
    {
        if (!line.StartsWith("@@", StringComparison.Ordinal)) return line;
        string[] parts = line.Substring(2).Split(' ', 3);
        string code = parts[0], first = parts.Length > 1 ? parts[1] : "", rest = parts.Length > 2 ? parts[2] : "";
        return code switch
        {
            "JAVA" => "Installation / sélection de Java " + first + "...",
            "DOWNLOAD" => "Téléchargement de " + first + "...",
            "INSTALL" => "Installation des fichiers du serveur (téléchargement des bibliothèques, cela peut prendre quelques minutes)...",
            "DONE" => "Réparation terminée.",
            "ERR" => "Erreur : " + ErrorText(first, rest),
            _ => line
        };
    }

    private static string ErrorText(string code, string detail) => code switch
    {
        "NODIR" => "le dossier du serveur est introuvable.",
        "JAVA" => "Java " + detail + " n'a pas pu être installé (accès sudo nécessaire).",
        "NOKIND" => "le chargeur de mods à installer n'a pas pu être identifié.",
        "DOWNLOAD" => "téléchargement impossible : " + detail,
        "BADJAR" => "le fichier téléchargé n'est pas un jar valide : " + detail,
        "INSTALL" => "l'installateur a échoué (code " + detail + ").",
        "NOLAUNCHER" => "aucun script de démarrage n'a pu être créé.",
        "MISSING" => "des fichiers manquent toujours : " + detail,
        _ => code + " " + detail
    };

    // Exécute la réparation ; onLine reçoit chaque ligne (thread d'arrière-plan). Lève une exception en cas d'échec.
    public static void Repair(Remote remote, string directory, ServerRepairPlan plan, Action<string> onLine)
    {
        if (!plan.CanRepair) throw new InvalidOperationException("Ce serveur ne peut pas être réparé automatiquement.");
        string arguments = "repair " + Sh.Q(directory) + " " + Sh.Q(plan.Kind) + " " + Sh.Q(plan.LoaderVersion) + " " + plan.JavaMajor.ToString(CultureInfo.InvariantCulture) + " " + Sh.Q(plan.Installer);
        string? lastError = null;
        (int code, string error) = remote.RunStreaming(CommandFor(arguments), TimeSpan.FromMinutes(35), true, line =>
        {
            string text = Describe(line);
            if (line.StartsWith("@@ERR", StringComparison.Ordinal)) lastError = text;
            onLine(text);
        });
        if (code != 0)
            throw new RemoteException(lastError ?? (string.IsNullOrWhiteSpace(error) ? "Échec de la réparation (code " + code + ")." : error.Trim()));
    }

    // Texte d'explication affiché avant de lancer la réparation (ce qui manque et ce qui sera fait).
    public static string Explain(ServerRepairPlan plan)
    {
        var text = new StringBuilder();
        if (plan.Missing.Count > 0)
            text.AppendLine("Fichiers manquants : " + string.Join(", ", plan.Missing.Take(3)));
        else
            text.AppendLine("Le script de démarrage et les bibliothèques du serveur sont absents.");
        text.AppendLine();
        if (plan.CanRepair)
        {
            text.AppendLine("Les fichiers serveur de " + plan.LoaderLabel + " n'ont jamais été installés.");
            text.AppendLine(plan.Installer.Length > 0
                ? "L'installateur présent dans le dossier (" + plan.Installer + ") sera exécuté."
                : "L'installateur officiel sera téléchargé depuis le dépôt Maven de " + (plan.Kind == "forge" ? "Forge" : "NeoForge") + " puis exécuté.");
            text.AppendLine("Le monde, les mods, les configurations et les réglages de mémoire sont conservés.");
        }
        return text.ToString().TrimEnd();
    }
}
