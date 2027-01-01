using ProjetInfo;
using Renci.SshNet;
using SshClient = ProjetInfo.SshClient;
using SftpClient = ProjetInfo.SftpClient;
using SshCommand = ProjetInfo.SshCommand;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ServerHome
{
    public partial class Form_Terminal_Linux : Form
    {
        private readonly DataReceivedEventHandler outputHandler;
        private RemoteServerSession serverSession;
        private string serverDirectory;
        private string serverName;
        private string serverState = "UNKNOWN";
        private CancellationTokenSource logCancellation;
        private DateTime nextLogRetryUtc;
        private bool sending;
        private bool monitoringStopped;
        private bool systemUpdateMode;
        private bool systemUpdateRunning;

        // Initialise la fenêtre du terminal distant et l’écoute du clavier.
        public Form_Terminal_Linux()
        {
            InitializeComponent();
            UiTheme.Apply(this, preserveTextColors: true);
            rtb_terminal.Font = new System.Drawing.Font("Consolas", 12F, System.Drawing.FontStyle.Regular);
            txtbox_terminal.KeyDown += Txtbox_terminal_KeyDown;
            outputHandler = HandleSshOutput;
            FormClosing += Form_Terminal_Linux_FormClosing;
            Disposed += (sender, e) =>
            {
                StopServerMonitoring();
                Form_connection.OutputReceivedBroadcast -= outputHandler;
            };
        }

        internal void ConfigureServer(RemoteServerSession session, string directory, string name)
        {
            serverSession = session;
            serverDirectory = directory;
            serverName = name;
            UpdateServerState("UNKNOWN");
        }

        internal void ConfigureSystemUpdate()
        {
            systemUpdateMode = true;
            systemUpdateRunning = true;
            Text = AppLanguage.Text("Ubuntu update", "Mise à jour Ubuntu");
            txtbox_terminal.Enabled = false;
            txtbox_terminal.Text = AppLanguage.Text("Commands are disabled during the update.", "Saisie de commandes désactivée pendant la mise à jour.");
            rtb_terminal.ReadOnly = true;
        }

        internal void FinishSystemUpdate(bool success)
        {
            systemUpdateRunning = false;
            if (success) DialogResult = DialogResult.OK;
        }

        internal void UpdateServerState(string state)
        {
            if (IsDisposed || monitoringStopped) return;
            if (serverState != state)
            {
                serverState = state;
                string description = state == "MANAGED" ? AppLanguage.Text("persistent server console", "console persistante du serveur")
                    : state == "EXTERNAL" ? AppLanguage.Text("external server (commands via RCON)", "serveur externe (commandes par RCON)")
                    : state == "STOPPED" ? AppLanguage.Text("server stopped", "serveur arrêté")
                    : state == "MISSING_TMUX" ? AppLanguage.Text("tmux unavailable", "tmux indisponible")
                    : AppLanguage.Text("server status unavailable", "état du serveur indisponible");
                Text = AppLanguage.Text("Remote Linux Terminal", "Terminal Linux distant") + " - " + serverName + " - " + description;
                if (IsHandleCreated) AppendMessage("[ServerHome] " + description + ".");
                if (state == "MANAGED") _ = ShowManagedSnapshotAsync();
            }
            txtbox_terminal.Enabled = !sending && (state == "MANAGED" || state == "EXTERNAL");
            if ((state == "MANAGED" || state == "EXTERNAL") && logCancellation == null && DateTime.UtcNow >= nextLogRetryUtc)
            {
                logCancellation = new CancellationTokenSource();
                _ = FollowServerLogAsync(logCancellation);
            }
        }

        internal void StopServerMonitoring()
        {
            monitoringStopped = true;
            if (logCancellation != null) logCancellation.Cancel();
        }

        private async Task ShowManagedSnapshotAsync()
        {
            try
            {
                string snapshot = await Task.Run(() => serverSession.Capture());
                if (IsDisposed || monitoringStopped || serverState != "MANAGED" || snapshot == null) return;
                if (!string.IsNullOrWhiteSpace(snapshot))
                    AppendMessage("[ServerHome] " + AppLanguage.Text("Recent console output (may overlap the log):\n", "Sortie récente de la console (peut répéter le journal) :\n") + snapshot);
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !monitoringStopped)
                {
                    AppendMessage("[ServerHome] " + AppLanguage.Text("Could not read recent console output: ", "Impossible de lire la console récente : ") + ex.Message);
                    Form_connection.LogToFile("Server console snapshot failed: " + ex.Message);
                }
            }
        }

        private async Task FollowServerLogAsync(CancellationTokenSource cancellation)
        {
            CancellationToken token = cancellation.Token;
            try
            {
                AppendMessage("[ServerHome] " + AppLanguage.Text("Following logs/latest.log (recent entries may predate this start).", "Suivi de logs/latest.log (les dernières lignes peuvent précéder ce démarrage)."));
                if (HostMode.IsLocal)
                {
                    await FollowLocalLogAsync(token);
                    return;
                }
                var info = new ConnectionInfo(Form_connection.IP, Form_connection.Nom_serveur,
                    new PasswordAuthenticationMethod(Form_connection.Nom_serveur, Form_connection.MotDePasseGlobal)) { Timeout = TimeSpan.FromSeconds(10) };
                using (var ssh = new SshClient(info))
                {
                    await Task.Run(() => ssh.Connect(), token);
                    token.ThrowIfCancellationRequested();
                    // Fermer SSH à l'annulation pour débloquer la lecture du flux distant.
                    using (token.Register(() => ssh.Dispose()))
                    using (var command = ssh.CreateCommand("cd -- " + QuoteShellArgument(serverDirectory) + " || exit 1; exec tail -n 100 --follow=name --retry --sleep-interval=0.25 -- logs/latest.log 2>&1"))
                    {
                        Task execution = command.ExecuteAsync(token);
                        using (var reader = new StreamReader(command.OutputStream, Encoding.UTF8))
                        {
                            char[] buffer = new char[4096];
                            int count;
                            while ((count = await reader.ReadAsync(buffer, 0, buffer.Length)) > 0)
                            {
                                if (token.IsCancellationRequested) break;
                                Form_connection.PostOutput(rtb_terminal, new string(buffer, 0, count).Replace("\n", Environment.NewLine), updateWhenHidden: true);
                            }
                        }
                        await execution;
                        if (!token.IsCancellationRequested)
                            throw new IOException(AppLanguage.Text("Log stream ended (exit code ", "Le flux du journal s'est arrêté (code de sortie ") + command.ExitStatus + "). " + command.Error);
                    }
                }
            }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested && !IsDisposed)
                {
                    nextLogRetryUtc = DateTime.UtcNow.AddSeconds(15);
                    AppendMessage("[ServerHome] " + AppLanguage.Text("Live log unavailable: ", "Journal en direct indisponible : ") + ex.Message + AppLanguage.Text(" Retrying shortly.", " Nouvelle tentative prochainement."));
                    Form_connection.LogToFile("Server log stream failed: " + ex.Message);
                }
            }
            finally
            {
                if (ReferenceEquals(logCancellation, cancellation)) logCancellation = null;
                cancellation.Dispose();
            }
        }

        // Équivalent local de « tail -f » : relit logs/latest.log toutes les 250 ms, même après une rotation du fichier.
        private async Task FollowLocalLogAsync(CancellationToken token)
        {
            string path = HostMode.ToWindows(serverDirectory.TrimEnd('/') + "/logs/latest.log");
            long position = -1;
            while (!token.IsCancellationRequested)
            {
                try
                {
                    if (File.Exists(path))
                    {
                        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                        {
                            if (position < 0)
                            {
                                long start = Math.Max(0, stream.Length - 65536);
                                stream.Position = start;
                                var head = new byte[stream.Length - start];
                                int read = stream.Read(head, 0, head.Length);
                                string[] all = Encoding.UTF8.GetString(head, 0, read).Split('\n');
                                int skip = Math.Max(start > 0 ? 1 : 0, all.Length - 101);
                                string text = string.Join("\n", all.Skip(skip));
                                position = stream.Length;
                                if (text.Length > 0) Form_connection.PostOutput(rtb_terminal, text.Replace("\r", string.Empty).Replace("\n", Environment.NewLine), updateWhenHidden: true);
                            }
                            else
                            {
                                if (stream.Length < position) position = 0;
                                if (stream.Length > position)
                                {
                                    stream.Position = position;
                                    var data = new byte[stream.Length - position];
                                    int read = stream.Read(data, 0, data.Length);
                                    position += read;
                                    Form_connection.PostOutput(rtb_terminal, Encoding.UTF8.GetString(data, 0, read).Replace("\r", string.Empty).Replace("\n", Environment.NewLine), updateWhenHidden: true);
                                }
                            }
                        }
                    }
                    else position = -1;
                }
                catch (IOException) { }
                await Task.Delay(250, token);
            }
        }

        private static string QuoteShellArgument(string value)
        {
            return "'" + value.Replace("'", "'\\''") + "'";
        }

        // Affiche dans le terminal les sorties reçues du processus SSH.
        private void Form_Terminal_Linux_Load(object sender, EventArgs e)
        {
            if (!systemUpdateMode)
                Form_connection.OutputReceivedBroadcast += outputHandler;
        }

        private void HandleSshOutput(object sender, DataReceivedEventArgs output)
        {
            if (!string.IsNullOrEmpty(output.Data))
                Form_connection.PostOutput(rtb_terminal, output.Data + Environment.NewLine, updateWhenHidden: true);
        }

        private void Form_Terminal_Linux_FormClosing(object sender, FormClosingEventArgs e)
        {
            if (systemUpdateMode)
            {
                if (systemUpdateRunning) e.Cancel = true;
                return;
            }
            if (e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
            }
        }

        internal void AppendSystemOutput(string text)
        {
            Form_connection.PostOutput(rtb_terminal, text, updateWhenHidden: true);
        }

        public bool SendRemoteCommand(string command, bool showCommandInOutput = true)
        {
            return Form_connection.SendCommand(command, rtb_terminal, showCommandInOutput);
        }

        public void AppendMessage(string message)
        {
            Form_connection.PostOutput(rtb_terminal, message + Environment.NewLine, updateWhenHidden: true);
        }

        // Envoie au serveur la commande saisie lorsque l’utilisateur appuie sur Entrée.
        private async void Txtbox_terminal_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            if (sending || string.IsNullOrWhiteSpace(txtbox_terminal.Text)) return;
            string command = txtbox_terminal.Text.Trim();
            if (command.Length > 2048 || command[0] == '/' || command.Any(char.IsControl))
            {
                MessageBox.Show(this, AppLanguage.Text("Enter one Minecraft console command without a leading slash or control characters.", "Saisissez une commande Minecraft sans / au début ni caractères de contrôle."), AppLanguage.Text("Server console", "Console du serveur"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            sending = true;
            txtbox_terminal.Enabled = false;
            try
            {
                string state = await Task.Run(() => serverSession.Status());
                if (IsDisposed || monitoringStopped) return;
                UpdateServerState(state);
                if (state == "MANAGED")
                {
                    string result = await Task.Run(() => serverSession.Send(command));
                    if (IsDisposed || monitoringStopped) return;
                    if (result != "SENT")
                    {
                        AppendMessage("[ServerHome] " + AppLanguage.Text("Command not sent: ", "Commande non envoyée : ") + result + AppLanguage.Text(". Check the server state before retrying.", ". Vérifiez l'état du serveur avant de réessayer."));
                        return;
                    }
                    AppendMessage("> " + command);
                    txtbox_terminal.Clear();
                }
                else if (state == "EXTERNAL")
                {
                    var settings = await Task.Run(() => ServerCommandTransport.ReadRconSettings(serverDirectory));
                    if (IsDisposed || monitoringStopped) return;
                    if (!settings.Item3 || string.IsNullOrEmpty(settings.Item2))
                    {
                        AppendMessage("[ServerHome] " + AppLanguage.Text("RCON is not configured. Configure it and restart the external server, or use its original console.", "RCON n'est pas configuré. Configurez-le et redémarrez le serveur externe, ou utilisez sa console d'origine."));
                        return;
                    }
                    string currentStatus = await Task.Run(() => serverSession.Status());
                    if (IsDisposed || monitoringStopped) return;
                    if (currentStatus != "EXTERNAL")
                    {
                        AppendMessage("[ServerHome] " + AppLanguage.Text("Server state changed. No command was sent.", "L'état du serveur a changé. Aucune commande n'a été envoyée."));
                        return;
                    }
                    var result = await Task.Run(() => ServerCommandTransport.SendRemote(settings.Item1, settings.Item2, command));
                    if (IsDisposed || monitoringStopped) return;
                    if (!result.Item1)
                    {
                        AppendMessage("[ServerHome] " + AppLanguage.Text("RCON command could not be confirmed: ", "Commande RCON non confirmée : ") + result.Item2 + AppLanguage.Text(" Check the server before retrying.", " Vérifiez le serveur avant de réessayer."));
                        return;
                    }
                    AppendMessage("[RCON] > " + command);
                    if (!string.IsNullOrWhiteSpace(result.Item2)) AppendMessage(result.Item2);
                    txtbox_terminal.Clear();
                }
                else AppendMessage("[ServerHome] " + AppLanguage.Text("Server is not ready to receive commands: ", "Le serveur ne peut pas recevoir de commande : ") + state + ".");
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !monitoringStopped) AppendMessage("[ServerHome] " + AppLanguage.Text("Command could not be confirmed: ", "Commande non confirmée : ") + ex.Message + AppLanguage.Text(" Check the server before retrying.", " Vérifiez le serveur avant de réessayer."));
            }
            finally
            {
                sending = false;
                if (!IsDisposed && !monitoringStopped) UpdateServerState(serverState);
            }
        }

    

        
    }
}
