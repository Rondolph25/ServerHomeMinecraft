using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace ProjetInfo
{
    public partial class Form_choix_versions
    {
        // Scripts qui démarrent le serveur : ils ne sont jamais exécutés comme installateurs, mais peuvent devenir start.sh.
        private static readonly Regex LauncherScriptName = new Regex(@"^(start|launch|run|serverstart|server[-_ ]start)[^/]*\.sh$", RegexOptions.IgnoreCase);

        private static readonly Regex InstallOnlyVariable = new Regex(@"\b(?<name>[A-Z][A-Z0-9_]*_INSTALL_ONLY)\b", RegexOptions.CultureInvariant);

        private static bool IsLauncherOnlyScript(string path)
        {
            string name = Path.GetFileName(path);
            return !IsRecognizedShellInstaller(path) && LauncherScriptName.IsMatch(name);
        }

        // Noms que PrepareLauncherShell sait transformer en start.sh (doit rester aligné avec la commande find ci-dessous).
        private static readonly Regex AdoptableLauncherName = new Regex(@"^(startserver|start[-_]server|serverstart|server[-_]start|launchserver|launch[-_]server|launch|startup)\.sh$", RegexOptions.IgnoreCase);

        private static bool IsAdoptableLauncher(string path)
        {
            return AdoptableLauncherName.IsMatch(Path.GetFileName(path));
        }

        // Version Minecraft d'un modpack local : manifeste, sinon chargeur choisi, sinon dossier libraries/ d'un serveur déjà installé.
        private static string DetectCustomPackMinecraftVersion(string localPath, string loaderKind, string loaderVersion)
        {
            try
            {
                string fromManifest = GetModpackMinecraftVersion(localPath);
                if (fromManifest != null)
                    return fromManifest;
            }
            catch (IOException) { }
            catch (InvalidDataException) { }
            string fromLoader = InferMinecraftVersionFromLoader(loaderKind, loaderVersion);
            if (fromLoader != null)
                return fromLoader;
            foreach (var source in new[] { Tuple.Create("forge", @"libraries\net\minecraftforge\forge"), Tuple.Create("neoforge", @"libraries\net\neoforged\neoforge"), Tuple.Create("forge", @"libraries\net\neoforged\forge") })
            {
                string root = Path.Combine(localPath, source.Item2);
                if (!Directory.Exists(root))
                    continue;
                foreach (string name in Directory.GetDirectories(root).Select(Path.GetFileName).OrderByDescending(item => item, StringComparer.Ordinal))
                {
                    string inferred = InferMinecraftVersionFromLoader(source.Item1, name);
                    if (inferred != null)
                        return inferred;
                }
            }
            return null;
        }

        // Retire les lanceurs (launch.sh, start-server.sh...) de la liste des installateurs : les exécuter démarrerait le serveur pendant 15 minutes puis échouerait.
        private static string[] ExcludeLauncherScripts(IEnumerable<string> scripts)
        {
            return scripts.Where(path => !IsLauncherOnlyScript(path)).ToArray();
        }

        // Construit la commande d'un script d'installation : fins de ligne Windows corrigées, mode « installation seule » si le script le propose.
        private static string BuildInstallerCommand(string remoteDirectory, string relativeScript, string localScriptPath, out bool installOnly)
        {
            var variables = new List<string>();
            try
            {
                if (localScriptPath != null && File.Exists(localScriptPath) && new FileInfo(localScriptPath).Length <= 1024 * 1024)
                {
                    foreach (Match match in InstallOnlyVariable.Matches(File.ReadAllText(localScriptPath)))
                    {
                        string name = match.Groups["name"].Value;
                        if (!variables.Contains(name))
                            variables.Add(name);
                    }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }

            if (variables.Count == 0 && string.Equals(Path.GetFileName(relativeScript), "startserver.sh", StringComparison.OrdinalIgnoreCase))
                variables.Add("ATM10_INSTALL_ONLY");
            installOnly = variables.Count > 0;

            string environment = string.Concat(variables.Select(name => name + "=true "));
            return "cd -- " + QuoteShellArgument(remoteDirectory)
                + " && script_dir=$(dirname -- " + QuoteShellArgument(relativeScript) + ")"
                + " && script_file=$(basename -- " + QuoteShellArgument(relativeScript) + ")"
                + " && cd -- \"$script_dir\""
                + " && sed -i 's/\\r$//' -- \"$script_file\""
                + " && " + environment + "timeout --signal=TERM --kill-after=10s 900s bash -- \"$script_file\" </dev/null";
        }

        // Prépare start.sh : renomme run.sh, adopte un lanceur du pack (launch.sh, startserver.sh...) ou en génère un pour Forge/NeoForge/Fabric.
        internal const string PrepareLauncherShell =
            "if [ ! -f start.sh ] && [ -f run.sh ]; then mv -- run.sh start.sh || exit 1; fi; "
            + "if [ ! -f start.sh ]; then launcher=$(find . -maxdepth 1 -type f -iregex '\\./\\(startserver\\|start[-_]server\\|serverstart\\|server[-_]start\\|launchserver\\|launch[-_]server\\|launch\\|startup\\)\\.sh' | head -n 1); "
            + "if [ -n \"$launcher\" ]; then printf '#!/bin/bash\\ncd \"$(dirname \"$0\")\" || exit 1\\nexec bash \"./%s\" \"$@\"\\n' \"$(basename \"$launcher\")\" > start.sh || exit 1; echo \"[ServerHome] start.sh created from $(basename \"$launcher\")\"; fi; fi; "
            + "if [ ! -f start.sh ]; then args=$(find libraries/net -maxdepth 5 -name unix_args.txt 2>/dev/null | head -n 1); "
            + "if [ -n \"$args\" ]; then [ -f user_jvm_args.txt ] || touch user_jvm_args.txt; printf '#!/bin/bash\\ncd \"$(dirname \"$0\")\" || exit 1\\nexec java @user_jvm_args.txt @%s nogui \"$@\"\\n' \"$args\" > start.sh || exit 1; echo '[ServerHome] start.sh created from the Forge/NeoForge arguments file'; fi; fi; "
            + "if [ ! -f start.sh ] && [ -f fabric-server-launch.jar ]; then [ -f user_jvm_args.txt ] || touch user_jvm_args.txt; printf '#!/bin/bash\\ncd \"$(dirname \"$0\")\" || exit 1\\nexec java @user_jvm_args.txt -jar fabric-server-launch.jar nogui \"$@\"\\n' > start.sh || exit 1; echo '[ServerHome] start.sh created for Fabric'; fi; "
            + "if [ -f start.sh ]; then sed -i 's/\\r$//' start.sh && chmod +x -- start.sh; else echo '[Error] No start.sh, run.sh or known launcher was found' >&2; exit 1; fi";
    }
}
