using System;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ProjetInfo
{
    // Jeu Bedrock (mobile, console, Windows 10/11) sur un serveur Paper/Spigot/Purpur : installation de Geyser + Floodgate et réglage de l'authentification.
    internal sealed class BedrockDialog : Form
    {
        private readonly string directory;
        private readonly Label state = new Label { AutoSize = true, MaximumSize = new Size(540, 0) };
        private readonly Label status = new Label { AutoSize = true, MaximumSize = new Size(540, 0), Margin = new Padding(3, 10, 3, 3) };
        private readonly Button install = new Button { Text = AppLanguage.Text("Install Geyser + Floodgate", "Installer Geyser + Floodgate"), AutoSize = true };
        private readonly Button authenticate = new Button { Text = AppLanguage.Text("Use Floodgate sign-in", "Utiliser la connexion Floodgate"), AutoSize = true };
        private readonly Button refresh = new Button { Text = AppLanguage.Text("Refresh", "Actualiser"), AutoSize = true };
        private bool busy;

        internal BedrockDialog(string directory, string serverName)
        {
            this.directory = directory ?? string.Empty;
            Text = AppLanguage.Text("Bedrock crossplay", "Jeu Bedrock (crossplay)") + (string.IsNullOrEmpty(serverName) ? string.Empty : " - " + serverName);
            ClientSize = new Size(600, 540);
            var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(16), AutoScroll = true };
            panel.Controls.Add(new Label
            {
                Text = AppLanguage.Text(
                    "Lets Bedrock players (phone, console, Windows 10/11) join this Java server. It installs Geyser and Floodgate, downloaded from the official GeyserMC site and verified with their published SHA-256 checksum. Paper, Spigot or Purpur servers only; the server must be stopped.",
                    "Permet aux joueurs Bedrock (téléphone, console, Windows 10/11) de rejoindre ce serveur Java. Installe Geyser et Floodgate, téléchargés depuis le site officiel GeyserMC et vérifiés avec leur somme SHA-256 publiée. Serveurs Paper, Spigot ou Purpur uniquement ; le serveur doit être arrêté."),
                AutoSize = true, MaximumSize = new Size(540, 0)
            });
            panel.Controls.Add(new Label
            {
                Text = AppLanguage.Text(
                    "Steps: 1) install, 2) start the server once so Geyser creates its configuration, 3) stop it, 4) use Floodgate sign-in (Bedrock players then need no Java account; a backup of config.yml is kept), 5) start. Bedrock uses UDP port 19132: open it on your provider firewall and, if ufw is active, run: sudo ufw allow 19132/udp",
                    "Étapes : 1) installer, 2) démarrer le serveur une fois pour que Geyser crée sa configuration, 3) l’arrêter, 4) utiliser la connexion Floodgate (les joueurs Bedrock n’ont alors pas besoin de compte Java ; une copie de config.yml est conservée), 5) démarrer. Bedrock utilise le port UDP 19132 : ouvrez-le sur le pare-feu de votre hébergeur et, si ufw est actif, lancez : sudo ufw allow 19132/udp"),
                AutoSize = true, MaximumSize = new Size(540, 0), Margin = new Padding(3, 8, 3, 8)
            });
            panel.Controls.Add(state);
            var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = true, MaximumSize = new Size(540, 0), Margin = new Padding(3, 8, 3, 0) };
            foreach (var button in new[] { install, authenticate, refresh }) buttons.Controls.Add(button);
            panel.Controls.Add(buttons);
            panel.Controls.Add(status);
            Controls.Add(panel);
            install.Click += async (sender, e) => await InstallAsync();
            authenticate.Click += async (sender, e) => await AuthenticateAsync();
            refresh.Click += async (sender, e) => await ReloadAsync();
            FormClosing += (sender, e) => { if (busy) e.Cancel = true; };
            Shown += async (sender, e) => await ReloadAsync();
            UiTheme.Apply(this);
            SetButtons(false, null);
        }

        private void SetButtons(bool working, BedrockState current)
        {
            bool usable = directory.Length > 0 && !working;
            install.Enabled = usable;
            refresh.Enabled = usable;
            authenticate.Enabled = usable && current != null && current.GeyserConfigFound;
        }

        private async Task ReloadAsync()
        {
            if (busy || directory.Length == 0) return;
            busy = true;
            SetButtons(true, null);
            status.Text = AppLanguage.Text("Reading the server...", "Lecture du serveur...");
            BedrockState current = null;
            try
            {
                current = await Task.Run(() => BedrockCrossplay.Inspect(directory));
                state.Text = Describe(current);
                status.Text = string.Empty;
            }
            catch (Exception ex)
            {
                status.Text = ex.Message;
            }
            finally
            {
                busy = false;
                if (!IsDisposed) SetButtons(false, current);
            }
        }

        internal static string Describe(BedrockState current)
        {
            string yes = AppLanguage.Text("installed", "installé"), no = AppLanguage.Text("not installed", "non installé");
            string text = "Geyser: " + (current.Geyser ? yes : no) + Environment.NewLine + "Floodgate: " + (current.Floodgate ? yes : no) + Environment.NewLine;
            if (current.GeyserConfigFound)
                text += AppLanguage.Text("Sign-in mode: ", "Mode de connexion : ") + (current.AuthType ?? "?") + Environment.NewLine
                    + AppLanguage.Text("Bedrock port (UDP): ", "Port Bedrock (UDP) : ") + current.Port;
            else
                text += AppLanguage.Text("Geyser configuration: not created yet (start the server once).", "Configuration de Geyser : pas encore créée (démarrez le serveur une fois).");
            return text;
        }

        private async Task InstallAsync()
        {
            if (busy) return;
            busy = true;
            SetButtons(true, null);
            var progress = new Progress<string>(message => { if (!IsDisposed) status.Text = message; });
            string result;
            try
            {
                var messages = new System.Collections.Generic.List<string>();
                foreach (var component in new[] { BedrockCrossplay.Geyser, BedrockCrossplay.Floodgate })
                {
                    try
                    {
                        messages.Add(await BedrockCrossplay.InstallAsync(directory, component, progress));
                    }
                    catch (InvalidOperationException ex) when (IsAlreadyPresent(ex))
                    {
                        messages.Add(ex.Message);
                    }
                }
                result = string.Join(Environment.NewLine, messages) + Environment.NewLine + AppLanguage.Text("Start the server once, then stop it and use Floodgate sign-in.", "Démarrez le serveur une fois, puis arrêtez-le et utilisez la connexion Floodgate.");
            }
            catch (Exception ex)
            {
                result = AppLanguage.Text("Installation failed: ", "Échec de l’installation : ") + ex.Message;
            }
            busy = false;
            if (IsDisposed) return;
            status.Text = result;
            await ReloadAfterAsync(result);
        }

        private static bool IsAlreadyPresent(InvalidOperationException ex)
        {
            return ex.Message.Contains(AppLanguage.Text(" is already present in ", " est déjà présent dans "));
        }

        private async Task AuthenticateAsync()
        {
            if (busy) return;
            busy = true;
            SetButtons(true, null);
            status.Text = AppLanguage.Text("Updating the Geyser configuration...", "Mise à jour de la configuration de Geyser...");
            string result;
            try
            {
                bool changed = await Task.Run(() => BedrockCrossplay.UseFloodgateAuth(directory));
                result = changed
                    ? AppLanguage.Text("auth-type is now floodgate (backup: config.yml.serverhome-bak). You can start the server.", "auth-type est maintenant floodgate (copie : config.yml.serverhome-bak). Vous pouvez démarrer le serveur.")
                    : AppLanguage.Text("Floodgate sign-in was already enabled.", "La connexion Floodgate était déjà activée.");
            }
            catch (Exception ex)
            {
                result = ex.Message;
            }
            busy = false;
            if (IsDisposed) return;
            await ReloadAfterAsync(result);
        }

        private async Task ReloadAfterAsync(string result)
        {
            await ReloadAsync();
            if (!IsDisposed) status.Text = result;
        }
    }
}
