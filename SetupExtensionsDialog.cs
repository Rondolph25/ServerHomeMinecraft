using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ProjetInfo
{
    internal static class ExtensionHelp
    {
        internal static string Description(string extension)
        {
            switch (extension)
            {
                case "Chunky": return AppLanguage.Text("Pre-generates world chunks to reduce exploration lag. Large selections need time and disk space; pause if the server becomes overloaded.", "Pré-génère les chunks du monde pour réduire les ralentissements pendant l’exploration. Les grandes zones demandent du temps et de l’espace disque ; faites une pause si le serveur surcharge.");
                case "WorldEdit": return AppLanguage.Text("Builds and edits large areas using in-game selections. Large edits can be expensive; back up the world and grant permissions carefully.", "Construit et modifie de grandes zones avec des sélections en jeu. Les grosses modifications peuvent être coûteuses ; sauvegardez le monde et accordez les permissions avec prudence.");
                case "EssentialsX": return AppLanguage.Text("Adds everyday server commands: homes, teleportation, messages and administration. Requires a compatible Bukkit plugin server and appropriate permissions.", "Ajoute les commandes pratiques du serveur : résidences, téléportation, messages et administration. Nécessite un serveur de plugins Bukkit compatible et les permissions adaptées.");
                case "Axiom": return AppLanguage.Text("Visual in-game building editor for Fabric. Players also need the client mod; check Fabric API requirements and multiplayer licensing before installation.", "Éditeur visuel de construction en jeu pour Fabric. Les joueurs doivent aussi installer le mod client ; vérifiez Fabric API et les conditions de licence multijoueur avant installation.");
                case "spark": return AppLanguage.Text("Profiles server activity to investigate lag, CPU usage and expensive code. Reports are samples, not a complete ranking; online report links can contain sensitive diagnostics. Paper 1.21+ includes spark.", "Profile l’activité du serveur pour comprendre les ralentissements, l’utilisation CPU et le code coûteux. Les rapports sont des échantillons, pas un classement complet ; leurs liens en ligne peuvent contenir des diagnostics sensibles. Paper 1.21+ inclut spark.");
                case "DimThread": return AppLanguage.Text("Runs each dimension (Overworld, Nether, End...) on its own thread to relieve the main core, for Forge, NeoForge and Fabric modpacks (Folia cannot run mods). Some mods are not thread-safe: back up and test first. Available for Forge/NeoForge up to 1.21.1 and Fabric 1.20.1/1.21.1 (beta).", "Fait tourner chaque dimension (Overworld, Nether, End...) sur son propre thread pour soulager le cœur principal, pour les modpacks Forge, NeoForge et Fabric (Folia ne gère pas les mods). Certains mods ne supportent pas le multithread : sauvegardez et testez d’abord. Disponible pour Forge/NeoForge jusqu’à 1.21.1 et Fabric 1.20.1/1.21.1 (beta).");
                case "CoreProtect": return AppLanguage.Text("Records block and player actions to investigate griefing and support manual restoration. Bukkit plugin, not a movement anti-cheat. It cannot recover history from before installation.", "Enregistre les actions sur les blocs et des joueurs pour enquêter sur le grief et aider à restaurer manuellement. Plugin Bukkit, pas un anti-cheat de mouvement. Il ne récupère pas l’historique antérieur à son installation.");
                case "GrimAC": return AppLanguage.Text("Independent anti-cheat with predictive movement checks for compatible Bukkit or Fabric servers. Review dependencies, setbacks and configured sanctions before enabling it. Its console alerts are read by the log analysis as an extra weighted signal, never as a verdict.", "Anti-cheat indépendant avec contrôles prédictifs des mouvements pour Bukkit ou Fabric compatibles. Vérifiez dépendances, corrections de position et sanctions configurées avant activation. Ses alertes console sont lues par l’analyse des logs comme un signal supplémentaire pondéré, jamais comme un verdict.");
                case "Server plugins": case "Plugins du serveur": return AppLanguage.Text("Choose server software and Minecraft version, search Modrinth, then select a compatible release. Recommended extensions explain the supported tools. Back up and stop the server before installation; verify dependencies and loading in its startup log.", "Choisissez logiciel serveur et version Minecraft, recherchez sur Modrinth puis sélectionnez une version compatible. Les extensions recommandées expliquent les outils proposés. Sauvegardez et arrêtez le serveur avant installation ; vérifiez dépendances et chargement dans son journal.");
                default: return AppLanguage.Text("Create reusable command buttons and categories. Check each command's permissions and effects before sending it. Installation status and filename matches do not prove a mod or plugin loaded; verify the startup log.", "Créez des boutons de commandes réutilisables et des catégories. Vérifiez les permissions et les effets de chaque commande avant envoi. L’installation et les noms de fichiers ne prouvent pas le chargement d’un mod ou plugin ; vérifiez le journal de démarrage.");
            }
        }
        internal static Button Button(IWin32Window owner, Func<string> selected)
        {
            var button = new Button { Text = "?", Width = 36, Height = 36, FlatStyle = FlatStyle.Flat,
                Font = new Font(SystemFonts.MessageBoxFont.FontFamily, 14, FontStyle.Bold), Cursor = Cursors.Hand,
                AccessibleName = AppLanguage.Text("Explain this mod or plugin", "Expliquer ce mod ou plugin"), Margin = new Padding(6, 3, 6, 3) };
            button.FlatAppearance.BorderSize = 0;
            button.Click += (sender, e) => { string name = selected(); MessageBox.Show(owner, Description(name), name, MessageBoxButtons.OK, MessageBoxIcon.Information); };
            return button;
        }
    }

    internal sealed class SetupExtensionsDialog : Form
    {
        private readonly string directory;
        private readonly FlowLayoutPanel entries = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(12) };
        private readonly Label status = new Label { Dock = DockStyle.Top, Height = 68, Padding = new Padding(12), AutoEllipsis = true };
        private readonly Button refresh = new Button { Text = AppLanguage.Text("Refresh", "Actualiser"), AutoSize = true };
        private readonly Button installAll = new Button { Text = AppLanguage.Text("Install compatible extensions", "Installer les extensions compatibles"), AutoSize = true, Tag = UiTheme.InstallationAction };
        private readonly bool installOnOpen;
        private bool busy;

        internal SetupExtensionsDialog(string directory, bool installOnOpen = false)
        {
            this.directory = directory;
            this.installOnOpen = installOnOpen;
            Text = AppLanguage.Text("Recommended extensions", "Extensions recommandées");
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(640, 430);
            MinimumSize = new Size(520, 360);
            var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 48, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(6) };
            var close = new Button { Text = AppLanguage.Text("Close", "Fermer"), AutoSize = true };
            close.Click += (sender, e) => Close();
            refresh.Click += async (sender, e) => await RefreshAsync();
            installAll.Click += async (sender, e) => await InstallAllAsync();
            bottom.Controls.Add(close);
            bottom.Controls.Add(refresh);
            bottom.Controls.Add(installAll);
            Controls.Add(entries);
            Controls.Add(status);
            Controls.Add(bottom);
            Shown += async (sender, e) => { if (installOnOpen) await InstallAllAsync(); else await RefreshAsync(); };
            FormClosing += (sender, e) => { if (busy) e.Cancel = true; };
            UiTheme.Apply(this);
        }

        private async Task RefreshAsync()
        {
            if (busy) return;
            busy = true;
            refresh.Enabled = false;
            installAll.Enabled = false;
            entries.Controls.Clear();
            status.Text = AppLanguage.Text("Detecting the server and installed extensions...", "Détection du serveur et des extensions installées...");
            try
            {
                var platform = await Task.Run(() => Form_Plugins.GetCommandPlatform(directory));
                if (IsDisposed) return;
                if (platform.Item1 != "mod" && platform.Item1 != "plugin")
                {
                    status.Text = platform.Item2 + AppLanguage.Text(" Start the server once, stop it, and retry detection.", " Démarrez le serveur une fois, arrêtez-le, puis réessayez.");
                    return;
                }
                var files = await Task.Run(() => ServerCommandTransport.ReadExtensionCandidates(directory, platform.Item1));
                if (IsDisposed || Disposing) return;
                string[] extensions = platform.Item1 == "mod" ? new[] { "Chunky", "WorldEdit", "spark", "Axiom", "DimThread" } : new[] { "Chunky", "WorldEdit", "EssentialsX", "spark" };
                var labels = new Dictionary<string, Label>();
                foreach (string extension in extensions) labels.Add(extension, AddEntry(extension, platform.Item1, files));
                foreach (string extension in new[] { "CoreProtect", "GrimAC" }) labels.Add(extension, AddEntry(extension, platform.Item1, files));
                status.Text = platform.Item2 + AppLanguage.Text(". Checking published versions...", ". Vérification des versions publiées...");
                UiTheme.Apply(this);
                StartPosition = FormStartPosition.CenterParent;
                Tuple<string, string> runtime;
                try
                {
                    runtime = await Task.Run(() => Form_Plugins.GetExtensionRuntime(directory, platform.Item1));
                }
                catch (Exception ex)
                {
                    if (IsDisposed || Disposing) return;
                    string problem = AppLanguage.Text("Version check unavailable: ", "Vérification des versions indisponible : ") + ex.Message;
                    foreach (var label in labels.Values) label.Text += "\r\n" + problem;
                    status.Text = platform.Item2 + " — " + problem;
                    return;
                }
                if (IsDisposed || Disposing) return;
                status.Text = AppLanguage.Text("Detected ", "Détecté : ") + runtime.Item1 + " / Minecraft " + runtime.Item2 + AppLanguage.Text(". Stop the server before installation; published versions are not necessarily installable.", ". Arrêtez le serveur pour installer ; les versions publiées ne sont pas forcément installables.");
                var checks = new List<Task>();
                foreach (var pair in labels) checks.Add(UpdateAvailabilityAsync(pair.Key, pair.Value, runtime));
                await Task.WhenAll(checks);
            }
            catch (Exception ex)
            {
                if (!IsDisposed) status.Text = AppLanguage.Text("Detection failed: ", "Échec de la détection : ") + ex.Message;
            }
            finally { busy = false; if (!IsDisposed) { refresh.Enabled = true; installAll.Enabled = true; } }
        }

        private async Task InstallAllAsync()
        {
            if (busy) return;
            busy = true;
            entries.Enabled = false;
            refresh.Enabled = false;
            installAll.Enabled = false;
            var report = new StringBuilder();
            try
            {
                status.Text = AppLanguage.Text("Checking the server and installed extensions...", "Vérification du serveur et des extensions installées...");
                string state = await Task.Run(() => new RemoteServerSession(directory).Status());
                if (state != "STOPPED") throw new InvalidOperationException(AppLanguage.Text("The server must be stopped before installing extensions. Current state: ", "Le serveur doit être arrêté avant l’installation des extensions. État actuel : ") + state);
                var platform = await Task.Run(() => Form_Plugins.GetCommandPlatform(directory));
                if (platform.Item1 != "mod" && platform.Item1 != "plugin") throw new InvalidOperationException(platform.Item2 + AppLanguage.Text(" Start the server once, stop it, and retry.", " Démarrez le serveur une fois, arrêtez-le et réessayez."));
                var files = await Task.Run(() => ServerCommandTransport.ReadExtensionCandidates(directory, platform.Item1));
                string[] extensions = platform.Item1 == "mod" ? new[] { "Chunky", "WorldEdit", "spark", "Axiom" } : new[] { "Chunky", "WorldEdit", "EssentialsX", "spark" };
                var optional = new List<string>();
                bool threadingPresent = files.TryGetValue("DimThread", out List<string> threading) && threading.Count > 0;
                if (platform.Item1 == "mod" && !threadingPresent && CommandDashboard.ConfirmProtectionInstallation(this, "DimThread")) optional.Add("DimThread");
                if (platform.Item1 == "plugin" && CommandDashboard.ConfirmProtectionInstallation(this, "CoreProtect")) optional.Add("CoreProtect");
                if (CommandDashboard.ConfirmProtectionInstallation(this, "GrimAC")) optional.Add("GrimAC");
                extensions = new List<string>(extensions).Concat(optional).ToArray();
                report.AppendLine(platform.Item2).AppendLine();
                if (platform.Item1 == "plugin") report.AppendLine(AppLanguage.Text("Multi-core: this plugin server can use Folia (Multi-core button in the advanced page).", "Multicœur : ce serveur de plugins peut utiliser Folia (bouton Multicœur de la page avancée).")).AppendLine();
                foreach (string extension in extensions)
                {
                    if (files.TryGetValue(extension, out List<string> found) && found.Count > 0)
                    {
                        report.AppendLine(extension + AppLanguage.Text(": existing file detected; skipped.", " : fichier existant détecté ; ignoré."));
                        continue;
                    }
                    if (extension == "Axiom" || (extension == "spark" && platform.Item1 == "plugin"))
                    {
                        report.AppendLine(extension + AppLanguage.Text(": automatic installation unavailable; skipped.", " : installation automatique indisponible ; ignoré."));
                        continue;
                    }
                    status.Text = AppLanguage.Text("Installing ", "Installation de ") + extension + "...";
                    var progress = new Progress<string>(message => { if (!IsDisposed && busy) status.Text = extension + " : " + message; });
                    try
                    {
                        string result = await CommandDashboard.InstallRecommendedExtensionAsync(directory, extension, progress);
                        report.AppendLine(result);
                    }
                    catch (Exception ex)
                    {
                        Form_connection.LogToFile("Automatic extension installation failed for " + extension + ": " + ex.Message);
                        report.AppendLine(extension + AppLanguage.Text(": not installed or not confirmed: ", " : non installé ou installation non confirmée : ") + ex.Message);
                        report.AppendLine(AppLanguage.Text("Check the server files before retrying this extension.", "Vérifiez les fichiers du serveur avant de réessayer cette extension."));
                    }
                    report.AppendLine();
                }
                report.AppendLine(AppLanguage.Text("Only matching versions are considered. Start the server and check its log to confirm loading.", "Seules les versions correspondantes sont retenues. Démarrez le serveur et consultez son journal pour confirmer le chargement."));
                if (!IsDisposed) MessageBox.Show(this, report.ToString(), AppLanguage.Text("Extension installation results", "Bilan des extensions"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                Form_connection.LogToFile("Automatic extensions could not start: " + ex.Message);
                if (!IsDisposed) MessageBox.Show(this, AppLanguage.Text("Automatic installation could not start: ", "L’installation automatique n’a pas pu démarrer : ") + ex.Message, AppLanguage.Text("Recommended extensions", "Extensions recommandées"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                busy = false;
                if (!IsDisposed) { entries.Enabled = true; refresh.Enabled = true; installAll.Enabled = true; await RefreshAsync(); }
            }
        }

        private Label AddEntry(string extension, string platform, Dictionary<string, List<string>> files)
        {
            bool installed = files.TryGetValue(extension, out List<string> found) && found.Count > 0;
            bool supported = extension != "Axiom" && !(extension == "spark" && platform == "plugin") && !(extension == "CoreProtect" && platform != "plugin");
            var row = new FlowLayoutPanel { Width = 580, Height = 160, WrapContents = false, Margin = new Padding(0, 3, 0, 3) };
            string description = extension + " — " + ExtensionHelp.Description(extension) + "\r\n"
                + (extension == "CoreProtect" ? "Plugin Bukkit" : platform == "mod" ? "Mod" : "Plugin") + " — "
                + (installed ? AppLanguage.Text("matching file found (loading not verified): ", "fichier correspondant détecté (chargement non vérifié) : ") + string.Join(", ", found)
                    : AppLanguage.Text("no matching file found; renamed files may not be detected", "aucun fichier correspondant ; les fichiers renommés peuvent ne pas être détectés"));
            var label = new Label { Text = description, Width = 355, Height = 150, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, Cursor = Cursors.Hand };
            label.Click += (sender, e) => MessageBox.Show(this, label.Text, extension, MessageBoxButtons.OK, MessageBoxIcon.Information);
            row.Controls.Add(label);
            var buttons = new FlowLayoutPanel { Width = 158, Height = 84, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0, 3, 0, 3) };
            var install = new Button { Text = installed ? AppLanguage.Text("File detected", "Fichier détecté") : supported ? AppLanguage.Text("Install", "Installer") : AppLanguage.Text("Manual", "Manuel"), Width = 150, Height = 36, Enabled = !installed && supported, Tag = UiTheme.InstallationAction };
            install.Click += async (sender, e) =>
            {
                await InstallAsync(extension);
            };
            buttons.Controls.Add(install);
            var remove = new Button { Text = AppLanguage.Text("Remove", "Supprimer"), Width = 150, Height = 36, Enabled = installed };
            remove.Click += async (sender, e) => await RemoveAsync(extension, platform);
            buttons.Controls.Add(remove);
            row.Controls.Add(buttons);
            row.Controls.Add(ExtensionHelp.Button(this, () => extension));
            entries.Controls.Add(row);
            return label;
        }

        private async Task UpdateAvailabilityAsync(string extension, Label label, Tuple<string, string> runtime)
        {
            string description = await ChunkyModInstaller.DescribePublishedVersionsAsync(extension, runtime);
            if (!IsDisposed && !Disposing && !label.IsDisposed) label.Text += "\r\n" + description;
        }

        private async Task RemoveAsync(string extension, string platform)
        {
            if (busy) return;
            busy = true;
            entries.Enabled = false;
            refresh.Enabled = false;
            installAll.Enabled = false;
            try { await CommandDashboard.RemoveExtensionWithConfirmationAsync(this, directory, platform, extension); }
            finally { busy = false; if (!IsDisposed) { entries.Enabled = true; refresh.Enabled = true; installAll.Enabled = true; await RefreshAsync(); } }
        }

        private async Task InstallAsync(string extension)
        {
            if (busy || !CommandDashboard.ConfirmProtectionInstallation(this, extension)) return;
            busy = true;
            entries.Enabled = false;
            refresh.Enabled = false;
            installAll.Enabled = false;
            var progress = new Progress<string>(message => { if (!IsDisposed) status.Text = message; });
            try
            {
                string result = await CommandDashboard.InstallRecommendedExtensionAsync(directory, extension, progress);
                if (!IsDisposed) MessageBox.Show(this, result, extension, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                Form_connection.LogToFile("Extension installation failed for " + extension + ": " + ex.Message);
                if (!IsDisposed) MessageBox.Show(this, AppLanguage.Text("Installation could not be confirmed: ", "Installation non confirmée : ") + ex.Message + AppLanguage.Text("\nCheck the server files before retrying.", "\nVérifiez les fichiers du serveur avant de réessayer."), extension, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally { busy = false; if (!IsDisposed) { entries.Enabled = true; refresh.Enabled = true; installAll.Enabled = true; await RefreshAsync(); } }
        }
    }
}
