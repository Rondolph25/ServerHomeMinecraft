using System;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ProjetInfo
{
    // Aide facultative pour rendre un serveur joignable depuis Internet : analyse en lecture seule, rien n'est modifié.
    internal sealed class PublicAccessDialog : Form
    {
        private readonly string directory;
        private readonly TextBox domain = new TextBox { Width = 320 };
        private readonly TextBox report = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Width = 540, Height = 190 };
        private readonly Label status = new Label { AutoSize = true, MaximumSize = new Size(540, 0), Margin = new Padding(3, 8, 3, 3) };
        private readonly Button analyze = new Button { Text = AppLanguage.Text("Analyze", "Analyser"), AutoSize = true };
        private readonly Button copyAddress = new Button { Text = AppLanguage.Text("Copy the address", "Copier l’adresse"), AutoSize = true };
        private readonly Button copyDns = new Button { Text = AppLanguage.Text("Copy DNS records", "Copier les enregistrements DNS"), AutoSize = true };
        private readonly Button copyFirewall = new Button { Text = AppLanguage.Text("Copy firewall commands", "Copier les commandes pare-feu"), AutoSize = true };
        private PublicAccessReport last;
        private bool busy;

        internal PublicAccessDialog(string directory, string serverName)
        {
            this.directory = directory ?? string.Empty;
            Text = AppLanguage.Text("Public access", "Accès public") + (string.IsNullOrEmpty(serverName) ? string.Empty : " - " + serverName);
            ClientSize = new Size(600, 600);
            var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(16), AutoScroll = true };
            panel.Controls.Add(new Label
            {
                Text = AppLanguage.Text(
                    "Optional help to let players join from the Internet. It only reads the server (port, public IP, listening ports, firewall state) and tests the connection from this PC: nothing is changed on the server or in your DNS. The public IP is requested from api.ipify.org by the server.",
                    "Aide facultative pour que des joueurs se connectent depuis Internet. Elle lit seulement le serveur (port, IP publique, ports à l’écoute, état du pare-feu) et teste la connexion depuis ce PC : rien n’est modifié sur le serveur ni dans votre DNS. L’IP publique est demandée à api.ipify.org par le serveur."),
                AutoSize = true, MaximumSize = new Size(540, 0)
            });
            panel.Controls.Add(new Label { Text = AppLanguage.Text("Domain name players will type (optional)", "Nom de domaine que les joueurs taperont (facultatif)"), AutoSize = true, Margin = new Padding(3, 10, 3, 0) });
            panel.Controls.Add(domain);
            var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = true, MaximumSize = new Size(540, 0), Margin = new Padding(3, 8, 3, 0) };
            foreach (var button in new[] { analyze, copyAddress, copyDns, copyFirewall }) buttons.Controls.Add(button);
            panel.Controls.Add(buttons);
            panel.Controls.Add(report);
            panel.Controls.Add(status);
            panel.Controls.Add(new Label
            {
                Text = AppLanguage.Text(
                    "Never open the RCON port (rcon.port) to the Internet. Bedrock players cannot use the SRV record: they type the address and the UDP port. With Cloudflare, keep these DNS records on \"DNS only\" (no proxy). Your domain registrar does the DNS part: ServerHome cannot create the records for you.",
                    "N’ouvrez jamais le port RCON (rcon.port) sur Internet. Les joueurs Bedrock ne peuvent pas utiliser l’enregistrement SRV : ils saisissent l’adresse et le port UDP. Avec Cloudflare, laissez ces enregistrements en « DNS uniquement » (sans proxy). La partie DNS se fait chez votre registrar : ServerHome ne peut pas créer les enregistrements à votre place."),
                AutoSize = true, MaximumSize = new Size(540, 0), Margin = new Padding(3, 8, 3, 3)
            });
            Controls.Add(panel);
            analyze.Click += async (sender, e) => await AnalyzeAsync();
            copyAddress.Click += (sender, e) => CopyAddress();
            copyDns.Click += (sender, e) => CopyDns();
            copyFirewall.Click += (sender, e) => CopyFirewall();
            domain.TextChanged += (sender, e) => Render();
            FormClosing += (sender, e) => { if (busy) e.Cancel = true; };
            Shown += async (sender, e) => await AnalyzeAsync();
            UiTheme.Apply(this);
            UpdateButtons();
        }

        private void UpdateButtons()
        {
            analyze.Enabled = directory.Length > 0 && !busy;
            copyAddress.Enabled = last != null && Host() != null;
            copyDns.Enabled = last != null && last.PublicIp != null && PublicAccess.ValidateDomain(domain.Text) == null;
            copyFirewall.Enabled = last != null;
        }

        private string Host()
        {
            if (last == null) return null;
            return PublicAccess.ValidateDomain(domain.Text) == null ? PublicAccess.NormalizeDomain(domain.Text) : last.PublicIp;
        }

        private void Render()
        {
            if (last != null) report.Text = PublicAccess.BuildReport(last, domain.Text).Replace("\r\n", "\n").Replace("\n", Environment.NewLine);
            UpdateButtons();
        }

        private async Task AnalyzeAsync()
        {
            if (busy || directory.Length == 0) return;
            busy = true;
            UpdateButtons();
            status.Text = AppLanguage.Text("Analyzing the server...", "Analyse du serveur...");
            try
            {
                PublicAccessReport result = await Task.Run(() => PublicAccess.Inspect(directory));
                status.Text = AppLanguage.Text("Testing the connection from this PC...", "Test de la connexion depuis ce PC...");
                result.Reachable = await PublicAccess.CheckReachableAsync(result.PublicIp, result.Port, 4000);
                last = result;
                status.Text = string.Empty;
                Render();
            }
            catch (Exception ex)
            {
                status.Text = ex.Message;
            }
            finally
            {
                busy = false;
                if (!IsDisposed) UpdateButtons();
            }
        }

        private void Copy(string text, string done)
        {
            try
            {
                Clipboard.SetText(text);
                status.Text = done;
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                status.Text = AppLanguage.Text("The clipboard is busy, try again.", "Le presse-papiers est occupé, réessayez.");
            }
        }

        private void CopyAddress()
        {
            string host = Host();
            if (host != null) Copy(PublicAccess.ShareAddress(host, last.Port), AppLanguage.Text("Address copied.", "Adresse copiée."));
        }

        private void CopyDns()
        {
            if (last == null || last.PublicIp == null) return;
            Copy(PublicAccess.DnsRecords(domain.Text, last.PublicIp, last.Port), AppLanguage.Text("DNS records copied: create them at your domain registrar.", "Enregistrements DNS copiés : créez-les chez votre registrar."));
        }

        private void CopyFirewall()
        {
            if (last != null) Copy(PublicAccess.FirewallCommands(last.Port, last.BedrockPort), AppLanguage.Text("Commands copied: run them on the server.", "Commandes copiées : lancez-les sur le serveur."));
        }
    }
}
