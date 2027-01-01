using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace ProjetInfo
{
    // Mode Windows local : Java, serveur et chargeur de mods sont installés directement sur ce PC
    // au lieu de passer par apt, bash et Wine sur un serveur Ubuntu.
    public partial class Form_choix_versions
    {
        private string localMinecraftHint;
        private string localLoaderKind;
        private string localLoaderVersion;

        private string LocalServerPath(string remoteDirectory = null)
        {
            return HostMode.ToWindows(string.IsNullOrWhiteSpace(remoteDirectory)
                ? "/home/" + Form_connection.Nom_serveur + "/VosServeurs/" + Nom
                : remoteDirectory);
        }

        private Action<string> LocalStatus()
        {
            return status => SetTransferStatus(status, 0);
        }

        private async Task<bool> LocalEnsureJavaAsync(int requiredJavaMajor)
        {
            return !string.IsNullOrEmpty(await LocalJava.EnsureAsync(requiredJavaMajor, LocalStatus()));
        }

        private async Task LocalInstallVanillaAsync(string version)
        {
            Tuple<string, string> metadata = await GetOfficialServerDownloadMetadataAsync(version);
            string directory = LocalServerPath();
            await LocalServerSoftware.InstallAsync(LocalSoftware.Vanilla, version, directory, metadata.Item1, LocalStatus());
            File.WriteAllText(Path.Combine(directory, "eula.txt"), "eula=true\n");
        }

        // Mémorise ce que l'on sait du modpack avant de choisir le chargeur à installer.
        private void LocalRememberPack(string minecraftVersion, string loaderKind, string loaderVersion)
        {
            localMinecraftHint = string.IsNullOrWhiteSpace(minecraftVersion) ? null : minecraftVersion;
            localLoaderKind = string.IsNullOrWhiteSpace(loaderKind) ? null : loaderKind.ToLowerInvariant();
            localLoaderVersion = string.IsNullOrWhiteSpace(loaderVersion) ? null : loaderVersion;
        }

        private string LocalResolveMinecraft(string directory, string kind, string version)
        {
            string minecraft = localMinecraftHint;
            if (string.IsNullOrWhiteSpace(minecraft))
            {
                try { minecraft = GetModpackMinecraftVersion(directory); }
                catch (Exception ex) when (ex is IOException || ex is InvalidDataException) { minecraft = null; }
            }
            if (string.IsNullOrWhiteSpace(minecraft) && kind == "forge" && version != null)
            {
                Match prefix = Regex.Match(version, @"^(?<mc>\d+\.\d+(?:\.\d+)?)-");
                if (prefix.Success) minecraft = prefix.Groups["mc"].Value;
            }
            if (string.IsNullOrWhiteSpace(minecraft) && kind == "neoforge")
                minecraft = LocalServerSoftware.NeoForgeMinecraft(version);
            string variables = Path.Combine(directory, "variables.txt");
            if (string.IsNullOrWhiteSpace(minecraft) && File.Exists(variables))
            {
                try { minecraft = ReadServerPackVariable(File.ReadAllText(variables), "MINECRAFT_VERSION"); }
                catch (InvalidDataException) { minecraft = null; }
            }
            if (string.IsNullOrWhiteSpace(minecraft))
                throw new InvalidOperationException(AppLanguage.Text("The Minecraft version of this modpack could not be determined.", "La version de Minecraft de ce modpack n'a pas pu être déterminée."));
            return minecraft;
        }

        // Installe le chargeur du modpack (ou reprend celui déjà fourni) et écrit start.bat.
        private async Task LocalInstallLoaderAsync(string remoteDirectory, string kind, string version)
        {
            string directory = LocalServerPath(remoteDirectory);
            kind = (kind ?? localLoaderKind ?? string.Empty).ToLowerInvariant();
            version = version ?? localLoaderVersion;
            string fabricJar = Path.Combine(directory, "fabric-server-launch.jar");
            if (kind.Length == 0)
            {
                Tuple<string, string> detected = DetectModLoader(directory);
                kind = (detected.Item1 ?? string.Empty).ToLowerInvariant();
                version = detected.Item2;
                if (kind.Length == 0 && File.Exists(fabricJar)) kind = "fabric";
            }
            if (kind.Length == 0)
                throw new InvalidOperationException(AppLanguage.Text("No Forge, NeoForge or Fabric loader could be identified for this modpack.", "Aucun chargeur Forge, NeoForge ou Fabric n'a pu être identifié pour ce modpack."));

            string minecraft = LocalResolveMinecraft(directory, kind, version);
            if (kind == "fabric" && File.Exists(fabricJar))
            {
                int java = LocalJava.RequiredMajor(minecraft);
                if (!await LocalEnsureJavaAsync(java))
                    throw new InvalidOperationException("Java " + java + AppLanguage.Text(" could not be installed.", " n'a pas pu être installé."));
                LocalServerSoftware.WriteLauncher(directory, "-jar fabric-server-launch.jar nogui", java);
                return;
            }

            LocalSoftware software;
            switch (kind)
            {
                case "fabric": software = LocalSoftware.Fabric; break;
                case "forge": software = LocalSoftware.Forge; break;
                case "neoforge": software = LocalSoftware.NeoForge; break;
                default:
                    throw new InvalidOperationException(AppLanguage.Text("This mod loader is not supported in local mode: ", "Ce chargeur de mods n'est pas pris en charge en mode local : ") + kind);
            }
            await LocalServerSoftware.InstallAsync(software, minecraft, directory, null, LocalStatus(), version);
        }

        // Équivalent local de « préparer start.sh » : garantit un start.bat, en installant le chargeur si besoin.
        private async Task<bool> LocalPrepareScriptsAsync(string remoteDirectory)
        {
            string directory = LocalServerPath(remoteDirectory);
            string start = Path.Combine(directory, "start.bat");
            LocalServerFiles.EnsureStartScript(directory);
            if (File.Exists(start)) return true;
            await LocalInstallLoaderAsync(remoteDirectory, null, null);
            return File.Exists(start);
        }

        // Mise à jour avec un nouveau chargeur : l'ancien lanceur est mis de côté, les arguments JVM restent en place.
        private async Task LocalUpdateWithNewLoaderAsync(string remoteDirectory, PreparedServerPack pack)
        {
            string directory = LocalServerPath(remoteDirectory);
            string suffix = ".serverhome-old-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
            foreach (string name in new[] { "start.bat", "run.bat" })
            {
                string file = Path.Combine(directory, name);
                if (File.Exists(file)) File.Move(file, file + suffix);
            }
            await LocalInstallLoaderAsync(remoteDirectory, pack.LoaderKind, pack.LoaderVersion);
        }

        // Les commandes envoyées au shell Ubuntu n'ont pas d'équivalent direct : seules celles qui ont un sens sur Windows sont exécutées.
        private Task<bool> LocalRunShellAsync(string command)
        {
            return Task.Run(() =>
            {
                string text = command ?? string.Empty;
                if (text.StartsWith("python3 -c ", StringComparison.Ordinal))
                {
                    List<string> arguments = LocalShell.QuotedArguments(text);
                    if (arguments.Count < 3) return false;
                    string archive = HostMode.ToWindows(arguments[1]);
                    LocalDownloads.ExtractZip(archive, HostMode.ToWindows(arguments[2]));
                    try { File.Delete(archive); }
                    catch (IOException ex) { Form_connection.LogToFile("Could not remove temporary upload archive: " + ex.Message); }
                    return true;
                }
                if (text.Contains("bash --"))
                {
                    AppendWorkflowMessage(AppLanguage.Text("Linux installer script skipped: the mod loader is installed natively on Windows instead.", "Script d'installation Linux ignoré : le chargeur de mods est installé directement sous Windows."));
                    return true;
                }
                Form_connection.LogToFile("Local mode skipped shell command: " + (text.Length > 120 ? text.Substring(0, 120) : text));
                return true;
            });
        }
    }
}
