using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using Renci.SshNet;

namespace ProjetInfo
{
    internal static class VanillaPaperConversion
    {
        private const long MaximumPaperSize = 200L * 1024 * 1024;
        private const string GeneratedLauncher = "#!/bin/bash\ncd -- \"$(dirname -- \"$0\")\"\nJVM_ARGS=()\nif [ -f user_jvm_args.txt ]; then\n  while IFS= read -r arg || [ -n \"$arg\" ]; do\n    [ -z \"$arg\" ] && continue\n    case \"$arg\" in '#'*) continue ;; esac\n    JVM_ARGS+=(\"$arg\")\n  done < user_jvm_args.txt\nfi\nexec java \"${JVM_ARGS[@]}\" -jar server.jar nogui\n";

        [DataContract] private sealed class Manifest { [DataMember(Name = "versions")] public List<ManifestVersion> Versions { get; set; } }
        [DataContract] private sealed class ManifestVersion { [DataMember(Name = "id")] public string Id { get; set; } [DataMember(Name = "url")] public string Url { get; set; } [DataMember(Name = "sha1")] public string Sha1 { get; set; } }
        [DataContract] private sealed class VersionInfo { [DataMember(Name = "downloads")] public Downloads Downloads { get; set; } }
        [DataContract] private sealed class Downloads { [DataMember(Name = "server")] public VanillaDownload Server { get; set; } }
        [DataContract] private sealed class VanillaDownload { [DataMember(Name = "sha1")] public string Sha1 { get; set; } }
        [DataContract] private sealed class JarVersion { [DataMember(Name = "id")] public string Id { get; set; } }
        [DataContract] private sealed class PaperBuild { [DataMember(Name = "id")] public int Id { get; set; } [DataMember(Name = "channel")] public string Channel { get; set; } [DataMember(Name = "downloads")] public Dictionary<string, PaperDownload> Downloads { get; set; } }
        [DataContract] private sealed class PaperDownload { [DataMember(Name = "url")] public string Url { get; set; } [DataMember(Name = "size")] public long Size { get; set; } [DataMember(Name = "checksums")] public Checksums Checksums { get; set; } }
        [DataContract] private sealed class Checksums { [DataMember(Name = "sha256")] public string Sha256 { get; set; } }

        private sealed class ConversionResult
        {
            public string Backup { get; set; }
            public string Warning { get; set; }
        }

        internal static async void Start(Form owner, string directory, string version, Action<bool> setBusy, Action<string> setStatus, Action refreshDetection)
        {
            version = (version ?? string.Empty).Trim();
            if (!Regex.IsMatch(version, @"^\d+\.\d+(?:\.\d+)?$"))
            {
                MessageBox.Show(owner, AppLanguage.Text("Enter the current Vanilla Minecraft version. The installed jar must match the official Mojang file for that version.", "Saisissez la version Minecraft Vanilla actuelle. Le fichier installé doit correspondre au fichier officiel Mojang de cette version."), AppLanguage.Text("Convert to Paper", "Convertir en Paper"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (MessageBox.Show(owner, AppLanguage.Text("Convert this Vanilla server to Paper for Minecraft ", "Convertir ce serveur Vanilla en Paper pour Minecraft ") + version + AppLanguage.Text("?\n\nKeep the server stopped during conversion. A verified full backup will be created beside it. The launcher and settings will not change. A plugins directory may be created and may remain if conversion fails. Paper may migrate worlds on first start; returning to Vanilla may not be safe. Keep a separate backup too.\n\nOnly the standard ServerHome Vanilla launcher and an official, unmodified Mojang server.jar are supported.", " ?\n\nGardez le serveur arrêté pendant la conversion. Une sauvegarde complète vérifiée sera créée à côté du serveur. Le lanceur et les paramètres ne changeront pas. Un dossier plugins peut être créé et rester présent en cas d'échec. Paper peut migrer les mondes au premier démarrage ; un retour à Vanilla peut être risqué. Conservez aussi une sauvegarde indépendante.\n\nSeuls le lanceur Vanilla standard de ServerHome et un server.jar officiel Mojang non modifié sont compatibles."), AppLanguage.Text("Confirm conversion to Paper", "Confirmer la conversion en Paper"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;
            var connection = new ConnectionInfo(Form_connection.IP, Form_connection.Nom_serveur,
                new PasswordAuthenticationMethod(Form_connection.Nom_serveur, Form_connection.MotDePasseGlobal));
            setBusy(true);
            setStatus(AppLanguage.Text("Verifying Vanilla and preparing Paper conversion...", "Vérification de Vanilla et préparation de la conversion Paper..."));
            bool completed = false;
            try
            {
                PaperBuild build = await Task.Run(() => GetPreferredPaperBuild(version));
                if (build.Channel == "BETA" && MessageBox.Show(owner,
                    AppLanguage.Text("No stable Paper build is available for Minecraft ", "Aucune version stable de Paper n'est disponible pour Minecraft ") + version + ".\n\n"
                    + AppLanguage.Text("Paper build ", "La version Paper ") + build.Id + AppLanguage.Text(" is a beta and may contain bugs or cause compatibility or world issues. Keep an independent backup before continuing.\n\nInstall this beta build?", " est une bêta : elle peut provoquer des erreurs ou des problèmes de compatibilité ou de monde. Conservez une sauvegarde indépendante avant de continuer.\n\nInstaller cette version bêta ?"),
                    AppLanguage.Text("Paper beta warning", "Attention : Paper bêta"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                {
                    setStatus(AppLanguage.Text("Conversion cancelled: Paper beta was not accepted.", "Conversion annulée : version bêta refusée."));
                    return;
                }
                ConversionResult result = await Task.Run(() => Convert(connection, directory, version, build));
                if (result.Warning != null)
                {
                    setStatus(AppLanguage.Text("Conversion cancelled: the server jar could not be confirmed as Vanilla.", "Conversion annulée : le fichier du serveur n'a pas pu être identifié comme Vanilla."));
                    MessageBox.Show(owner, result.Warning, AppLanguage.Text("Convert to Paper", "Convertir en Paper"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                setStatus(AppLanguage.Text("Paper installed. Start the server once, then detect it again.", "Paper est installé. Démarrez le serveur une fois, puis relancez la détection."));
                MessageBox.Show(owner, AppLanguage.Text("Paper was installed without changing the launcher. Full server backup: ", "Paper a été installé sans modifier le lanceur. Sauvegarde complète du serveur : ") + result.Backup + AppLanguage.Text("\n\nKeep this backup: Paper may migrate the world on first startup.", "\n\nConservez cette sauvegarde : Paper peut migrer le monde au premier démarrage."), AppLanguage.Text("Conversion complete", "Conversion terminée"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                completed = true;
            }
            catch (Exception ex)
            {
                setStatus(AppLanguage.Text("Conversion did not complete; review the error and any backup path shown.", "Conversion inachevée ; consultez l'erreur et le chemin de sauvegarde éventuel."));
                MessageBox.Show(owner, AppLanguage.Text("Conversion failed: ", "Échec de la conversion : ") + ex.Message, AppLanguage.Text("Convert to Paper", "Convertir en Paper"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally { setBusy(false); }
            if (completed) refreshDetection();
        }

        private static PaperBuild GetPreferredPaperBuild(string version)
        {
            using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) })
            {
                http.DefaultRequestHeaders.UserAgent.ParseAdd("ServerHomeMinecraft/1.0 (server plugin manager)");
                List<PaperBuild> builds = GetJson<List<PaperBuild>>(http,
                    "https://fill.papermc.io/v3/projects/paper/versions/" + Uri.EscapeDataString(version) + "/builds", "fill.papermc.io");
                return SelectPaperBuild(builds);
            }
        }

        private static PaperBuild SelectPaperBuild(IEnumerable<PaperBuild> builds)
        {
            if (builds == null) throw new InvalidDataException(AppLanguage.Text("Paper returned invalid build metadata.", "Paper a renvoyé des informations de version invalides."));
            var available = builds.Where(b => b != null && b.Downloads != null && b.Downloads.ContainsKey("server:default")).ToList();
            PaperBuild build = available.Where(b => b.Channel == "STABLE").OrderByDescending(b => b.Id).FirstOrDefault()
                ?? available.Where(b => b.Channel == "BETA").OrderByDescending(b => b.Id).FirstOrDefault();
            if (build == null) throw new InvalidOperationException(AppLanguage.Text("No stable or beta Paper build exists for this exact Minecraft version. Alpha builds are not installed.", "Aucune version stable ou bêta de Paper n'existe pour cette version exacte de Minecraft. Les versions alpha ne sont pas installées."));
            return build;
        }

        private static ConversionResult Convert(ConnectionInfo connection, string directory, string version, PaperBuild build)
        {
            if (HostMode.IsLocal) return ConvertLocal(connection, directory, version, build);
            directory = (directory ?? "").TrimEnd('/');
            int slash = directory.LastIndexOf('/');
            if (!directory.StartsWith("/", StringComparison.Ordinal) || slash <= 0 || directory.Substring(slash + 1) == "." || directory.Substring(slash + 1) == "..")
                throw new InvalidOperationException(AppLanguage.Text("Invalid server directory.", "Dossier du serveur invalide."));
            string backupDirectory = directory.Substring(0, slash) + "/.serverhome-backup-" + Guid.NewGuid().ToString("N");
            string archive = backupDirectory + "/server.tar";
            string stage = directory + "/.serverhome-paper-" + Guid.NewGuid().ToString("N") + ".tmp";
            string jar = directory + "/server.jar";
            string launcher = directory + "/start.sh";
            string plugins = directory + "/plugins";
            bool backupStarted = false;
            using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) })
            using (var ssh = new SshClient(connection))
            using (var sftp = new SftpClient(connection))
            {
                http.DefaultRequestHeaders.UserAgent.ParseAdd("ServerHomeMinecraft/1.0 (server plugin manager)");
                ssh.Connect();
                sftp.Connect();
                EnsureStopped(ssh);
                Run(ssh, "test -d " + Q(directory) + " && test ! -L " + Q(directory) + " && test -f " + Q(jar) + " && test ! -L " + Q(jar) + " && test -f " + Q(launcher) + " && test ! -L " + Q(launcher), AppLanguage.Text("Server directory, launcher or jar is not a regular non-symlink path.", "Le dossier du serveur, son lanceur ou son fichier JAR n'est pas un chemin ordinaire sans lien symbolique."));
                byte[] script;
                using (var input = sftp.OpenRead(launcher))
                using (var copy = new MemoryStream())
                {
                    if (input.Length > 16384) throw new InvalidDataException(AppLanguage.Text("Unsupported launcher.", "Lanceur non pris en charge."));
                    input.CopyTo(copy);
                    script = copy.ToArray();
                }
                if (Encoding.UTF8.GetString(script).Replace("\r\n", "\n") != GeneratedLauncher)
                    throw new InvalidOperationException(AppLanguage.Text("Unsupported or modified launcher. Conversion is limited to the standard ServerHome Vanilla launcher; no files were changed.", "Lanceur modifié ou non pris en charge. La conversion nécessite le lanceur Vanilla standard de ServerHome ; aucun fichier n'a été modifié."));
                string scriptHash = Hex(SHA256.Create().ComputeHash(script));
                Manifest manifest = GetJson<Manifest>(http, "https://piston-meta.mojang.com/mc/game/version_manifest_v2.json", "piston-meta.mojang.com");
                ManifestVersion entry = (manifest.Versions ?? new List<ManifestVersion>()).SingleOrDefault(v => v.Id == version);
                if (entry == null || !Regex.IsMatch(entry.Sha1 ?? "", "^[a-fA-F0-9]{40}$")) throw new InvalidDataException(AppLanguage.Text("Version not found in the official Mojang manifest.", "Version introuvable dans le manifeste officiel Mojang."));
                byte[] versionJson = GetBytes(http, entry.Url, "piston-meta.mojang.com", 8 * 1024 * 1024);
                if (!string.Equals(Hex(SHA1.Create().ComputeHash(versionJson)), entry.Sha1, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException(AppLanguage.Text("Mojang version metadata checksum mismatch.", "La somme de contrôle des informations Mojang ne correspond pas."));
                VersionInfo info = Deserialize<VersionInfo>(versionJson);
                string vanillaHash = info.Downloads == null || info.Downloads.Server == null ? null : info.Downloads.Server.Sha1;
                if (!Regex.IsMatch(vanillaHash ?? "", "^[a-fA-F0-9]{40}$")) throw new InvalidDataException(AppLanguage.Text("No official Vanilla server checksum is available for this version.", "Aucune somme de contrôle officielle du serveur Vanilla n'est disponible pour cette version."));
                string warning = CheckOfficialVanilla(ssh, jar, vanillaHash, version);
                if (warning != null)
                {
                    if (TryIdentifyOfficialPaper(sftp, directory, version, out string paperFingerprint))
                        return new ConversionResult { Warning = AppLanguage.Text("This server already uses the official Paper build for Minecraft ", "Ce serveur utilise déjà la version officielle de Paper pour Minecraft ") + version + AppLanguage.Text(". No conversion or file change is necessary. Close this message and detect the server again.", ". Aucune conversion ni modification de fichier n'est nécessaire. Fermez ce message et relancez la détection.") };
                    string diagnostic = sftp.Exists(jar) ? DescribeJar(sftp, jar) : AppLanguage.Text("The server jar is not present for inspection.", "Le fichier du serveur est introuvable pour la vérification.");
                    return new ConversionResult { Warning = warning + "\n\n" + diagnostic };
                }
                PaperDownload download = build.Downloads["server:default"];
                if (download == null || download.Size <= 0 || download.Size > MaximumPaperSize || download.Checksums == null || !Regex.IsMatch(download.Checksums.Sha256 ?? "", "^[a-fA-F0-9]{64}$")) throw new InvalidDataException(AppLanguage.Text("Invalid Paper download metadata.", "Informations de téléchargement Paper invalides."));
                byte[] paper = GetBytes(http, download.Url, "fill-data.papermc.io", MaximumPaperSize);
                string paperHash = Hex(SHA256.Create().ComputeHash(paper));
                if (paper.LongLength != download.Size || !string.Equals(paperHash, download.Checksums.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException(AppLanguage.Text("Paper download size or SHA-256 checksum mismatch.", "La taille ou la somme de contrôle SHA-256 du téléchargement Paper ne correspond pas."));
                EnsureStopped(ssh);
                RequireHash(ssh, jar, vanillaHash, "sha1sum");
                ValidateWorldLocation(sftp, directory);
                Run(ssh, "bad=$(find " + Q(directory) + " ! -type d ! -type f -print -quit) || exit 1; test -z \"$bad\"", AppLanguage.Text("Server contains symbolic links or special files, or cannot be inspected safely.", "Le serveur contient des liens symboliques ou des fichiers spéciaux, ou ne peut pas être vérifié sans risque."));
                try
                {
                    using (var source = new MemoryStream(paper, false)) sftp.UploadFile(source, stage, false);
                    RequireHash(ssh, stage, paperHash, "sha256sum");
                    EnsureStopped(ssh);
                    Run(ssh, "if [ -L " + Q(plugins) + " ]; then exit 1; elif [ -e " + Q(plugins) + " ]; then test -d " + Q(plugins) + "; else mkdir -- " + Q(plugins) + "; fi && test -d " + Q(plugins) + " && test ! -L " + Q(plugins), AppLanguage.Text("Cannot safely create or verify the plugins directory; server.jar was not replaced.", "Impossible de créer ou vérifier le dossier des plugins sans risque ; server.jar n'a pas été remplacé."));
                    Run(ssh, "umask 077; mkdir -- " + Q(backupDirectory), AppLanguage.Text("Could not create backup directory.", "Impossible de créer le dossier de sauvegarde."));
                    backupStarted = true;
                    string exclude = "./" + stage.Substring(stage.LastIndexOf('/') + 1);
                    // Exclut le fichier temporaire Paper et compare la sauvegarde avant de remplacer le serveur.
                    Run(ssh, "tar -C " + Q(directory) + " --exclude=" + Q(exclude) + " -cf " + Q(archive) + " . && tar -C " + Q(directory) + " -df " + Q(archive), AppLanguage.Text("Full backup creation or comparison failed.", "La création ou la vérification de la sauvegarde complète a échoué."));
                    EnsureStopped(ssh);
                    Run(ssh, "tar -C " + Q(directory) + " -df " + Q(archive), AppLanguage.Text("Server files changed after backup; conversion stopped.", "Les fichiers du serveur ont changé après la sauvegarde ; la conversion est arrêtée."));
                    string command = "set -eu; test -d " + Q(directory) + "; test ! -L " + Q(directory) + "; test -f " + Q(jar) + "; test ! -L " + Q(jar) + "; test -f " + Q(launcher) + "; test ! -L " + Q(launcher) + "; "
                        + "test -d " + Q(plugins) + "; test ! -L " + Q(plugins) + "; "
                        + "test \"$(sha1sum -- " + Q(jar) + " | cut -d ' ' -f1)\" = " + Q(vanillaHash.ToLowerInvariant()) + "; "
                        + "test \"$(sha256sum -- " + Q(launcher) + " | cut -d ' ' -f1)\" = " + Q(scriptHash) + "; "
                        + "test \"$(sha256sum -- " + Q(stage) + " | cut -d ' ' -f1)\" = " + Q(paperHash) + "; "
                        + "if pgrep -f '[j]ava' >/dev/null; then exit 1; else test $? -eq 1; fi; "
                        + "chmod --reference=" + Q(jar) + " -- " + Q(stage) + "; mv -f -- " + Q(stage) + " " + Q(jar);
                    Run(ssh, command, AppLanguage.Text("Final checks or atomic replacement failed; inspect the server and backup before starting it.", "Les dernières vérifications ou le remplacement ont échoué ; vérifiez le serveur et sa sauvegarde avant de le démarrer."));
                    return new ConversionResult { Backup = archive };
                }
                catch (Exception ex)
                {
                    throw new IOException(ex.Message + (backupStarted ? AppLanguage.Text(" Backup or partial backup: ", " Sauvegarde ou sauvegarde partielle : ") + archive : ""), ex);
                }
                finally
                {
                    try { if (sftp.Exists(stage)) sftp.DeleteFile(stage); }
                    catch (Exception ex) { System.Diagnostics.Trace.TraceWarning("Could not remove conversion staging file {0}: {1}", stage, ex); }
                }
            }
        }

        // Mode local : mêmes vérifications que sur Ubuntu, mais avec des opérations Windows (SHA, tar.exe, remplacement de fichier).
        private static ConversionResult ConvertLocal(ConnectionInfo connection, string directory, string version, PaperBuild build)
        {
            string real = HostMode.ToWindows((directory ?? "").TrimEnd('/'));
            string jar = Path.Combine(real, "server.jar");
            if (!Directory.Exists(real) || !File.Exists(jar))
                throw new InvalidOperationException(AppLanguage.Text("Server directory or jar not found.", "Dossier du serveur ou fichier JAR introuvable."));
            if (LocalProcesses.AnyServerJavaRunning())
                throw new InvalidOperationException(AppLanguage.Text("A Java process is running on the host. Stop it before conversion.", "Un processus Java fonctionne sur l'hôte. Arrêtez-le avant la conversion."));
            using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) })
            {
                http.DefaultRequestHeaders.UserAgent.ParseAdd("ServerHomeMinecraft/1.0 (server plugin manager)");
                Manifest manifest = GetJson<Manifest>(http, "https://piston-meta.mojang.com/mc/game/version_manifest_v2.json", "piston-meta.mojang.com");
                ManifestVersion entry = (manifest.Versions ?? new List<ManifestVersion>()).SingleOrDefault(v => v.Id == version);
                if (entry == null || !Regex.IsMatch(entry.Sha1 ?? "", "^[a-fA-F0-9]{40}$")) throw new InvalidDataException(AppLanguage.Text("Version not found in the official Mojang manifest.", "Version introuvable dans le manifeste officiel Mojang."));
                byte[] versionJson = GetBytes(http, entry.Url, "piston-meta.mojang.com", 8 * 1024 * 1024);
                if (!string.Equals(Hex(SHA1.Create().ComputeHash(versionJson)), entry.Sha1, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException(AppLanguage.Text("Mojang version metadata checksum mismatch.", "La somme de contrôle des informations Mojang ne correspond pas."));
                VersionInfo info = Deserialize<VersionInfo>(versionJson);
                string vanillaHash = info.Downloads == null || info.Downloads.Server == null ? null : info.Downloads.Server.Sha1;
                if (!Regex.IsMatch(vanillaHash ?? "", "^[a-fA-F0-9]{40}$")) throw new InvalidDataException(AppLanguage.Text("No official Vanilla server checksum is available for this version.", "Aucune somme de contrôle officielle du serveur Vanilla n'est disponible pour cette version."));
                string actual;
                using (var input = File.OpenRead(jar)) actual = Hex(SHA1.Create().ComputeHash(input));
                if (!string.Equals(actual, vanillaHash, StringComparison.OrdinalIgnoreCase))
                    return new ConversionResult { Warning = AppLanguage.Text("The server.jar file does not match the official Vanilla file for Minecraft ", "Le fichier server.jar ne correspond pas au fichier Vanilla officiel de Minecraft ") + version + AppLanguage.Text(". Conversion was cancelled; no files were changed.", ". Conversion annulée ; aucun fichier n'a été modifié.") };
                PaperDownload download = build.Downloads["server:default"];
                if (download == null || download.Size <= 0 || download.Size > MaximumPaperSize || download.Checksums == null || !Regex.IsMatch(download.Checksums.Sha256 ?? "", "^[a-fA-F0-9]{64}$")) throw new InvalidDataException(AppLanguage.Text("Invalid Paper download metadata.", "Informations de téléchargement Paper invalides."));
                byte[] paper = GetBytes(http, download.Url, "fill-data.papermc.io", MaximumPaperSize);
                string paperHash = Hex(SHA256.Create().ComputeHash(paper));
                if (paper.LongLength != download.Size || !string.Equals(paperHash, download.Checksums.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException(AppLanguage.Text("Paper download size or SHA-256 checksum mismatch.", "La taille ou la somme de contrôle SHA-256 du téléchargement Paper ne correspond pas."));
                string parent = Path.GetDirectoryName(real.TrimEnd('\\'));
                string backupDirectory = Path.Combine(parent, ".serverhome-backup-" + Guid.NewGuid().ToString("N"));
                string archive = Path.Combine(backupDirectory, "server.tar.gz");
                string stage = jar + ".paper.tmp";
                try
                {
                    Directory.CreateDirectory(Path.Combine(real, "plugins"));
                    Directory.CreateDirectory(backupDirectory);
                    string error;
                    if (LocalBackup.Tar("-C \"" + real + "\" -czf \"" + archive + "\" .", out error) != 0 || LocalBackup.Tar("-tzf \"" + archive + "\"", out error) != 0)
                        throw new IOException(AppLanguage.Text("Full backup creation or verification failed. ", "La création ou la vérification de la sauvegarde complète a échoué. ") + error);
                    File.WriteAllBytes(stage, paper);
                    if (LocalProcesses.AnyServerJavaRunning())
                        throw new InvalidOperationException(AppLanguage.Text("A Java process is running on the host. Stop it before conversion.", "Un processus Java fonctionne sur l'hôte. Arrêtez-le avant la conversion."));
                    File.Delete(jar);
                    File.Move(stage, jar);
                    return new ConversionResult { Backup = archive };
                }
                catch (Exception ex)
                {
                    throw new IOException(ex.Message + AppLanguage.Text(" Backup or partial backup: ", " Sauvegarde ou sauvegarde partielle : ") + archive, ex);
                }
                finally
                {
                    try { if (File.Exists(stage)) File.Delete(stage); }
                    catch (IOException ex) { System.Diagnostics.Trace.TraceWarning("Could not remove conversion staging file {0}: {1}", stage, ex); }
                }
            }
        }

        internal static void ValidateWorldLocation(SftpClient sftp, string directory)
        {
            string path = directory + "/server.properties";
            if (!sftp.Exists(path)) return;
            using (var input = sftp.OpenRead(path))
            using (var reader = new StreamReader(input, Encoding.UTF8, true))
            {
                if (input.Length > 1024 * 1024) throw new InvalidDataException(AppLanguage.Text("server.properties is too large to validate.", "server.properties est trop volumineux pour être vérifié."));
                bool found = false;
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    string text = line.Trim();
                    if (text.Length == 0 || text.StartsWith("#") || text.StartsWith("!")) continue;
                    if (text.EndsWith("\\")) throw new InvalidDataException(AppLanguage.Text("Continued server.properties lines cannot be validated safely.", "Les lignes prolongées de server.properties ne peuvent pas être vérifiées sans risque."));
                    int separator = text.IndexOfAny(new[] { '=', ':', ' ', '\t' });
                    string key = separator < 0 ? text : text.Substring(0, separator);
                    if (key.IndexOf('\\') >= 0) throw new InvalidDataException(AppLanguage.Text("Escaped server.properties keys cannot be validated safely.", "Les clés échappées de server.properties ne peuvent pas être vérifiées sans risque."));
                    if (key != "level-name") continue;
                    Match match = Regex.Match(text, @"^level-name\s*[=:]\s*([A-Za-z0-9_.-]+)\s*$");
                    if (found || !match.Success || match.Groups[1].Value == "." || match.Groups[1].Value == "..")
                        throw new InvalidDataException(AppLanguage.Text("The configured world location is ambiguous or outside the server directory.", "L'emplacement du monde est ambigu ou se trouve hors du dossier du serveur."));
                    found = true;
                }
            }
        }

        private static void EnsureStopped(SshClient ssh)
        {
            using (var command = ssh.CreateCommand("pgrep -f '[j]ava' >/dev/null"))
            {
                command.Execute();
                if (command.ExitStatus == 0) throw new InvalidOperationException(AppLanguage.Text("A Java process is running on the host. Stop it before conversion.", "Un processus Java fonctionne sur l'hôte. Arrêtez-le avant la conversion."));
                if (command.ExitStatus != 1) throw new InvalidOperationException(AppLanguage.Text("Cannot verify the server is stopped: ", "Impossible de vérifier si le serveur est arrêté : ") + command.Error);
            }
        }
        private static void Run(SshClient ssh, string text, string error)
        {
            using (var command = ssh.CreateCommand(text))
            {
                command.CommandTimeout = TimeSpan.FromHours(4);
                command.Execute();
                if (command.ExitStatus != 0) throw new IOException(error + " " + command.Error);
            }
        }
        private static string CheckOfficialVanilla(SshClient ssh, string path, string expected, string version, TimeSpan? timeout = null)
        {
            using (var command = ssh.CreateCommand("if [ -L " + Q(path) + " ]; then exit 2; elif [ ! -f " + Q(path) + " ]; then exit 3; else sha1sum -- " + Q(path) + "; fi"))
            {
                command.CommandTimeout = timeout ?? TimeSpan.FromMinutes(5);
                string output = command.Execute();
                return InterpretVanillaCheck(command.ExitStatus, output, command.Error, expected, version);
            }
        }

        private static string InterpretVanillaCheck(int? exitStatus, string output, string error, string expected, string version)
        {
            if (exitStatus == 2 || exitStatus == 3)
                return AppLanguage.Text("The server.jar file is missing, is not a regular file, or is a symbolic link. Conversion was cancelled; no files were changed.", "Le fichier server.jar est absent, n'est pas un fichier ordinaire ou est un lien symbolique. Conversion annulée ; aucun fichier n'a été modifié.");
            if (exitStatus != 0)
                throw new IOException(AppLanguage.Text("Could not read the server jar for verification: ", "Impossible de lire le fichier du serveur pour le vérifier : ") + error);
            Match hash = Regex.Match(output ?? string.Empty, @"\A(?<hash>[a-fA-F0-9]{40})[ \t]");
            if (!hash.Success)
                throw new InvalidDataException(AppLanguage.Text("The server returned an invalid checksum result. Conversion was cancelled.", "La somme de contrôle renvoyée par le serveur est invalide. Conversion annulée."));
            return string.Equals(hash.Groups["hash"].Value, expected, StringComparison.OrdinalIgnoreCase) ? null
                : AppLanguage.Text("server.jar does not match the official unmodified Vanilla server for Minecraft ", "server.jar ne correspond pas au serveur Vanilla officiel non modifié pour Minecraft ") + version
                    + AppLanguage.Text(". It may belong to another version, have been modified, or already be a different server software. Conversion was cancelled; no files were changed. Verify the server software and version before retrying.", ". Il peut appartenir à une autre version, avoir été modifié ou correspondre à un autre logiciel serveur. Conversion annulée ; aucun fichier n'a été modifié. Vérifiez le logiciel et sa version avant de réessayer.");
        }

        private static string LauncherName { get { return HostMode.IsLocal ? "start.bat" : "start.sh"; } }

        // En local, start.bat est généré par ServerHome ; le JAR reste vérifié par empreinte officielle.
        private static bool IsGeneratedLauncher(string text)
        {
            text = text.Replace("\r\n", "\n");
            if (!HostMode.IsLocal) return text == GeneratedLauncher;
            return Regex.IsMatch(text, @"(?m)^\s*\""?[^\r\n]*java(\.exe)?\""?\s+(@user_jvm_args\.txt\s+)?[^\r\n]*-jar\s+server\.jar(\s+nogui)?\s*$")
                && !Regex.IsMatch(text, @"(?i)fabric-server|\.serverhome-loader-args|libraries[\\/]");
        }

        internal static bool TryIdentifyOfficialVanilla(SftpClient sftp, string directory, out string version)
        {
            version = null;
            directory = directory.TrimEnd('/');
            var entries = sftp.ListDirectory(directory).Where(entry => entry.Name == LauncherName || entry.Name == "server.jar").ToList();
            var script = entries.SingleOrDefault(entry => entry.Name == LauncherName);
            var jar = entries.SingleOrDefault(entry => entry.Name == "server.jar");
            if (script == null || jar == null || !script.IsRegularFile || script.IsSymbolicLink || !jar.IsRegularFile || jar.IsSymbolicLink
                || script.Attributes.Size > 16384 || jar.Attributes.Size <= 0 || jar.Attributes.Size > 256L * 1024 * 1024)
                return false;
            using (var stream = sftp.OpenRead(script.FullName))
            using (var copy = new MemoryStream())
            {
                stream.CopyTo(copy);
                if (copy.Length > 16384 || !IsGeneratedLauncher(Encoding.UTF8.GetString(copy.ToArray())))
                    return false;
            }
            using (var ssh = new SshClient(sftp.ConnectionInfo))
            using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) })
            {
                ssh.Connect();
                string metadata;
                using (var command = ssh.CreateCommand("command -v unzip >/dev/null 2>&1 || exit 10; unzip -p " + Q(jar.FullName) + " version.json 2>/dev/null | head -c 16385"))
                {
                    command.CommandTimeout = TimeSpan.FromSeconds(15);
                    metadata = command.Execute();
                    if (command.ExitStatus == 10)
                        throw new InvalidOperationException(AppLanguage.Text("The unzip utility is required to detect Vanilla without a startup log. Install it or start the server once.", "L'outil unzip est nécessaire pour détecter Vanilla sans journal de démarrage. Installez-le ou démarrez le serveur une fois."));
                    if (command.ExitStatus != 0)
                        throw new IOException(AppLanguage.Text("Could not read server version metadata: ", "Impossible de lire les informations de version du serveur : ") + command.Error);
                }
                if (string.IsNullOrEmpty(metadata) || Encoding.UTF8.GetByteCount(metadata) > 16384)
                    return false;
                JarVersion candidate;
                try { candidate = Deserialize<JarVersion>(Encoding.UTF8.GetBytes(metadata)); }
                catch (SerializationException) { return false; }
                if (candidate == null || !Regex.IsMatch(candidate.Id ?? string.Empty, @"^\d+\.\d+(?:\.\d+)?$"))
                    return false;
                http.DefaultRequestHeaders.UserAgent.ParseAdd("ServerHomeMinecraft/1.0 (server plugin manager)");
                Manifest manifest = GetJson<Manifest>(http, "https://piston-meta.mojang.com/mc/game/version_manifest_v2.json", "piston-meta.mojang.com");
                ManifestVersion entry = (manifest.Versions ?? new List<ManifestVersion>()).SingleOrDefault(v => v.Id == candidate.Id);
                if (entry == null || !Regex.IsMatch(entry.Sha1 ?? "", "^[a-fA-F0-9]{40}$")) return false;
                byte[] versionJson = GetBytes(http, entry.Url, "piston-meta.mojang.com", 8 * 1024 * 1024);
                if (!string.Equals(Hex(SHA1.Create().ComputeHash(versionJson)), entry.Sha1, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(AppLanguage.Text("Mojang version metadata checksum mismatch.", "La somme de contrôle des informations Mojang ne correspond pas."));
                VersionInfo info = Deserialize<VersionInfo>(versionJson);
                string expected = info.Downloads == null || info.Downloads.Server == null ? null : info.Downloads.Server.Sha1;
                if (!Regex.IsMatch(expected ?? "", "^[a-fA-F0-9]{40}$")) return false;
                if (CheckOfficialVanilla(ssh, jar.FullName, expected, candidate.Id, TimeSpan.FromSeconds(15)) != null) return false;
                var afterJar = sftp.GetAttributes(jar.FullName);
                var afterScript = sftp.GetAttributes(script.FullName);
                if (afterJar.Size != jar.Attributes.Size || afterJar.LastWriteTimeUtc != jar.LastWriteTimeUtc
                    || afterScript.Size != script.Attributes.Size || afterScript.LastWriteTimeUtc != script.LastWriteTimeUtc)
                    throw new IOException(AppLanguage.Text("The server launch files changed during Vanilla detection. Try again.", "Les fichiers de démarrage ont changé pendant la détection Vanilla. Réessayez."));
                version = candidate.Id;
                return true;
            }
        }

        internal static bool TryIdentifyOfficialPaperWithoutLog(SftpClient sftp, string directory, out string version, out string fingerprint)
        {
            version = null;
            fingerprint = null;
            string jar = directory.TrimEnd('/') + "/server.jar";
            var entry = sftp.ListDirectory(directory).SingleOrDefault(item => item.Name == "server.jar");
            if (entry == null || !entry.IsRegularFile || entry.IsSymbolicLink || entry.Attributes.Size <= 0 || entry.Attributes.Size > 256L * 1024 * 1024)
                return false;
            string metadata;
            using (var ssh = new SshClient(sftp.ConnectionInfo))
            {
                ssh.Connect();
                using (var command = ssh.CreateCommand("command -v unzip >/dev/null 2>&1 || exit 10; unzip -p " + Q(jar) + " version.json 2>/dev/null | head -c 16385"))
                {
                    command.CommandTimeout = TimeSpan.FromSeconds(15);
                    metadata = command.Execute();
                    if (command.ExitStatus == 10)
                        throw new InvalidOperationException(AppLanguage.Text("The unzip utility is required to detect Paper without a startup log. Install it or start the server once.", "L'outil unzip est nécessaire pour détecter Paper sans journal de démarrage. Installez-le ou démarrez le serveur une fois."));
                    if (command.ExitStatus != 0)
                        throw new IOException(AppLanguage.Text("Could not read server version metadata: ", "Impossible de lire les informations de version du serveur : ") + command.Error);
                }
            }
            if (string.IsNullOrEmpty(metadata) || Encoding.UTF8.GetByteCount(metadata) > 16384)
                return false;
            JarVersion candidate;
            try { candidate = Deserialize<JarVersion>(Encoding.UTF8.GetBytes(metadata)); }
            catch (SerializationException) { return false; }
            if (candidate == null || !Regex.IsMatch(candidate.Id ?? string.Empty, @"^\d+\.\d+(?:\.\d+)?$"))
                return false;
            var afterJar = sftp.GetAttributes(jar);
            if (afterJar.Size != entry.Attributes.Size || afterJar.LastWriteTimeUtc != entry.LastWriteTimeUtc)
                throw new IOException(AppLanguage.Text("The server jar changed during Paper detection. Try again.", "Le fichier du serveur a changé pendant la détection Paper. Réessayez."));
            if (!TryIdentifyOfficialPaper(sftp, directory, candidate.Id, out fingerprint))
                return false;
            version = candidate.Id;
            return true;
        }

        internal static bool TryIdentifyOfficialPaper(SftpClient sftp, string directory, string version, out string fingerprint)
        {
            fingerprint = null;
            if (!Regex.IsMatch(version ?? string.Empty, @"^\d+\.\d+(?:\.\d+)?$"))
                return false;
            directory = directory.TrimEnd('/');
            var entries = sftp.ListDirectory(directory).Where(entry => entry.Name == LauncherName || entry.Name == "server.jar").ToList();
            var script = entries.SingleOrDefault(entry => entry.Name == LauncherName);
            var jar = entries.SingleOrDefault(entry => entry.Name == "server.jar");
            if (script == null || jar == null || !script.IsRegularFile || script.IsSymbolicLink || !jar.IsRegularFile || jar.IsSymbolicLink
                || script.Attributes.Size > 16384 || jar.Attributes.Size <= 0 || jar.Attributes.Size > 256L * 1024 * 1024)
                return false;
            byte[] scriptBytes;
            using (var stream = sftp.OpenRead(script.FullName))
            using (var copy = new MemoryStream())
            {
                stream.CopyTo(copy);
                scriptBytes = copy.ToArray();
            }
            if (scriptBytes.Length > 16384 || !IsGeneratedLauncher(Encoding.UTF8.GetString(scriptBytes)))
                return false;
            string hash;
            using (var ssh = new SshClient(sftp.ConnectionInfo))
            {
                ssh.Connect();
                using (var command = ssh.CreateCommand("test -f " + Q(jar.FullName) + " && test ! -L " + Q(jar.FullName) + " && sha256sum -- " + Q(jar.FullName)))
                {
                    command.CommandTimeout = TimeSpan.FromSeconds(30);
                    string output = command.Execute();
                    if (command.ExitStatus != 0)
                        throw new IOException(AppLanguage.Text("Could not verify the server jar: ", "Impossible de vérifier le fichier du serveur : ") + command.Error);
                    Match digest = Regex.Match(output ?? string.Empty, @"\A(?<hash>[a-fA-F0-9]{64})[ \t]");
                    if (!digest.Success)
                        throw new InvalidDataException(AppLanguage.Text("The server returned an invalid SHA-256 checksum.", "Le serveur a renvoyé une somme de contrôle SHA-256 invalide."));
                    hash = digest.Groups["hash"].Value;
                }
            }
            // Les indices présents dans le JAR ne suffisent pas : comparer sa taille et son empreinte aux versions officielles.
            using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) })
            {
                http.DefaultRequestHeaders.UserAgent.ParseAdd("ServerHomeMinecraft/1.0 (server plugin manager)");
                byte[] metadata = GetBytes(http,
                    "https://fill.papermc.io/v3/projects/paper/versions/" + Uri.EscapeDataString(version) + "/builds", "fill.papermc.io", 16 * 1024 * 1024, true);
                if (metadata == null || !MatchesOfficialPaper(Deserialize<List<PaperBuild>>(metadata), hash, jar.Attributes.Size))
                    return false;
            }
            var afterJar = sftp.GetAttributes(jar.FullName);
            var afterScript = sftp.GetAttributes(script.FullName);
            if (afterJar.Size != jar.Attributes.Size || afterJar.LastWriteTimeUtc != jar.LastWriteTimeUtc
                || afterScript.Size != script.Attributes.Size || afterScript.LastWriteTimeUtc != script.LastWriteTimeUtc)
                throw new IOException(AppLanguage.Text("The server launch files changed during Paper detection. Try again.", "Les fichiers de démarrage ont changé pendant la détection Paper. Réessayez."));
            using (var sha = SHA256.Create())
                fingerprint = hash + ":" + Hex(sha.ComputeHash(scriptBytes));
            return true;
        }

        private static bool MatchesOfficialPaper(IEnumerable<PaperBuild> builds, string hash, long size)
        {
            if (builds == null) throw new InvalidDataException(AppLanguage.Text("Paper returned invalid build metadata.", "Paper a renvoyé des informations de version invalides."));
            return builds.Where(build => build != null && build.Downloads != null)
                .SelectMany(build => build.Downloads.Values)
                .Any(download => download != null && download.Size == size && download.Checksums != null
                    && Regex.IsMatch(download.Checksums.Sha256 ?? string.Empty, @"^[a-fA-F0-9]{64}$")
                    && string.Equals(download.Checksums.Sha256, hash, StringComparison.OrdinalIgnoreCase));
        }

        private static string DescribeJar(SftpClient sftp, string path)
        {
            var before = sftp.GetAttributes(path);
            if (!before.IsRegularFile || before.IsSymbolicLink || before.Size > 256L * 1024 * 1024)
                return AppLanguage.Text("The server jar cannot be inspected safely; its type remains unknown.", "Le fichier du serveur ne peut pas être vérifié sans risque ; son type reste inconnu.");
            string description;
            using (var stream = sftp.OpenRead(path))
                description = DescribeJarContents(stream);
            var after = sftp.GetAttributes(path);
            if (after.Size != before.Size || after.LastWriteTimeUtc != before.LastWriteTimeUtc)
                throw new IOException(AppLanguage.Text("The server jar changed during inspection. Retry after stopping the server.", "Le fichier du serveur a changé pendant la vérification. Arrêtez le serveur avant de réessayer."));
            return description;
        }

        private static string DescribeJarContents(Stream stream)
        {
            try
            {
                using (var archive = new ZipArchive(stream, ZipArchiveMode.Read, true))
                {
                    bool paper = HasPaperMarkers(archive);
                    string version = null;
                    ZipArchiveEntry metadata = archive.GetEntry("version.json");
                    if (metadata != null && metadata.Length <= 16384)
                    {
                        using (Stream contents = metadata.Open())
                        {
                            var data = (JarVersion)new DataContractJsonSerializer(typeof(JarVersion)).ReadObject(contents);
                            if (data != null && Regex.IsMatch(data.Id ?? string.Empty, @"^\d+\.\d+(?:\.\d+)?$"))
                                version = data.Id;
                        }
                    }
                    ZipArchiveEntry versions = archive.GetEntry("META-INF/versions.list");
                    if (version == null && versions != null && versions.Length <= 16384)
                    {
                        using (var reader = new StreamReader(versions.Open(), Encoding.UTF8, true))
                        {
                            string list = reader.ReadToEnd();
                            var matches = Regex.Matches(list, @"(?m)^[a-fA-F0-9]{64}\t(?<version>\d+\.\d+(?:\.\d+)?)\t[^\r\n]+\r?$");
                            if (matches.Count == 1)
                                version = matches[0].Groups["version"].Value;
                        }
                    }
                    string hint = paper ? AppLanguage.Text("The archive contains Paper launcher markers.", "L'archive contient des indices du lanceur Paper.") : AppLanguage.Text("The archive does not contain recognizable Paper launcher markers.", "L'archive ne contient aucun indice reconnaissable du lanceur Paper.");
                    if (version != null) hint += AppLanguage.Text(" Its metadata declares Minecraft ", " Ses métadonnées indiquent Minecraft ") + version + ".";
                    return hint + AppLanguage.Text(" These are hints only; the server type and version are not verified.", " Ce sont uniquement des indices ; le type et la version du serveur ne sont pas vérifiés.");
                }
            }
            catch (InvalidDataException)
            {
                return AppLanguage.Text("The server jar is not a readable archive or has invalid metadata; its type remains unknown.", "Le fichier du serveur n'est pas une archive lisible ou contient des métadonnées invalides ; son type reste inconnu.");
            }
            catch (System.Runtime.Serialization.SerializationException)
            {
                return AppLanguage.Text("The server jar has invalid version metadata; its type remains unknown.", "Les métadonnées de version du fichier serveur sont invalides ; son type reste inconnu.");
            }
        }

        private static bool HasPaperMarkers(ZipArchive archive)
        {
            return archive.GetEntry("io/papermc/paperclip/Paperclip.class") != null
                || (archive.GetEntry("META-INF/main-class") != null && archive.GetEntry("META-INF/patches.list") != null);
        }

        private static void RequireHash(SshClient ssh, string path, string expected, string utility)
        {
            Run(ssh, "test -f " + Q(path) + " && test ! -L " + Q(path) + " && test \"$(" + utility + " -- " + Q(path) + " | cut -d ' ' -f1)\" = " + Q(expected.ToLowerInvariant()), "File verification failed: " + path);
        }
        private static string Q(string value) { return "'" + value.Replace("'", "'\\''") + "'"; }
        private static string Hex(byte[] value) { return BitConverter.ToString(value).Replace("-", "").ToLowerInvariant(); }
        private static T Deserialize<T>(byte[] bytes) { using (var stream = new MemoryStream(bytes, false)) return (T)new DataContractJsonSerializer(typeof(T), new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true }).ReadObject(stream); }
        private static T GetJson<T>(HttpClient client, string url, string host) { return Deserialize<T>(GetBytes(client, url, host, 16 * 1024 * 1024)); }
        private static byte[] GetBytes(HttpClient client, string url, string host, long limit, bool allowNotFound = false)
        {
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri) || uri.Scheme != Uri.UriSchemeHttps || !string.Equals(uri.Host, host, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException(AppLanguage.Text("Unexpected download URL.", "Adresse de téléchargement inattendue."));
            using (var response = client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult())
            {
                Uri final = response.RequestMessage.RequestUri;
                if (final.Scheme != Uri.UriSchemeHttps || !string.Equals(final.Host, host, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException(AppLanguage.Text("Unexpected download redirect.", "Redirection de téléchargement inattendue."));
                if (allowNotFound && response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
                response.EnsureSuccessStatusCode();
                if (response.Content.Headers.ContentLength > limit) throw new InvalidDataException(AppLanguage.Text("Download exceeds the allowed size.", "Le téléchargement dépasse la taille autorisée."));
                using (var source = response.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
                using (var output = new MemoryStream())
                {
                    byte[] buffer = new byte[81920]; int count;
                    while ((count = source.Read(buffer, 0, buffer.Length)) != 0)
                    {
                        if (output.Length + count > limit) throw new InvalidDataException(AppLanguage.Text("Download exceeds the allowed size.", "Le téléchargement dépasse la taille autorisée."));
                        output.Write(buffer, 0, count);
                    }
                    return output.ToArray();
                }
            }
        }
    }
}
