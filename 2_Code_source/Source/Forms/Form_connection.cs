using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.ComponentModel;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Renci.SshNet;


namespace ProjetInfo
{
    public partial class Form_connection : Form
    {
        public static event DataReceivedEventHandler OutputReceivedBroadcast;
        private const int MaximumUiOutputCharacters = 200000;
        private const int MaximumPendingOutputCharacters = 200000;
        private static readonly object CommandInputLock = new object();
        private static readonly object OutputQueueLock = new object();
        private static readonly Dictionary<RichTextBox, OutputQueue> PendingOutput = new Dictionary<RichTextBox, OutputQueue>();

        private sealed class OutputQueue
        {
            public readonly StringBuilder Text = new StringBuilder();
            public bool FlushScheduled;
        }

        // Regroupe les lignes de console avant de les afficher pour préserver la réactivité de l’interface.
        public static void PostOutput(RichTextBox output, string text, bool updateWhenHidden = false)
        {
            if (output == null || string.IsNullOrEmpty(text) || output.IsDisposed || !output.IsHandleCreated || (!updateWhenHidden && !output.Visible))
                return;

            text = text.Replace("\a", string.Empty);
            if (text.Length == 0)
                return;

            bool scheduleFlush = false;
            lock (OutputQueueLock)
            {
                if (!PendingOutput.TryGetValue(output, out OutputQueue queue))
                {
                    queue = new OutputQueue();
                    PendingOutput.Add(output, queue);
                }

                queue.Text.Append(text);
                if (queue.Text.Length > MaximumPendingOutputCharacters)
                {
                    int excessCharacters = queue.Text.Length - MaximumPendingOutputCharacters;
                    queue.Text.Remove(0, excessCharacters);
                    queue.Text.Insert(0, AppLanguage.Text("[Earlier console output omitted while processing a large output burst.]", "[Sortie précédente de la console omise pendant le traitement d’un grand volume de données.]") + Environment.NewLine);
                }

                if (!queue.FlushScheduled)
                {
                    queue.FlushScheduled = true;
                    scheduleFlush = true;
                }
            }

            if (scheduleFlush)
                Task.Delay(100).ContinueWith(task => FlushOutput(output), TaskScheduler.Default);
        }

        private static void FlushOutput(RichTextBox output)
        {
            if (output.IsDisposed || !output.IsHandleCreated)
            {
                lock (OutputQueueLock)
                    PendingOutput.Remove(output);
                return;
            }

            try
            {
                output.BeginInvoke(new Action(() =>
                {
                    string text = null;
                    lock (OutputQueueLock)
                    {
                        if (PendingOutput.TryGetValue(output, out OutputQueue queue))
                        {
                            text = queue.Text.ToString();
                            queue.Text.Clear();
                            queue.FlushScheduled = false;
                            if (text.Length == 0)
                                PendingOutput.Remove(output);
                        }
                    }

                    if (!string.IsNullOrEmpty(text) && !output.IsDisposed && output.IsHandleCreated)
                        AppendOutput(output, text);
                }));
            }
            catch (InvalidOperationException)
            {
                lock (OutputQueueLock)
                    PendingOutput.Remove(output);
            }
        }

        private static void AppendOutput(RichTextBox output, string text)
        {
            if (output.IsDisposed || !output.IsHandleCreated)
                return;

            output.AppendText(text);
            if (output.TextLength > MaximumUiOutputCharacters)
            {
                int excessCharacters = output.TextLength - MaximumUiOutputCharacters;
                output.Select(0, excessCharacters);
                output.SelectedText = string.Empty;
            }

            output.SelectionStart = output.TextLength;
            output.ScrollToCaret();
        }

        // Écrit une ligne en normalisant les fins de ligne pour le shell Linux distant.
        public static void WriteShellInput(Process process, string input)
        {
            if (process == null)
                throw new InvalidOperationException(AppLanguage.Text("No active SSH connection.", "Aucune connexion SSH active."));

            lock (CommandInputLock)
            {
                if (process.HasExited)
                    throw new InvalidOperationException(AppLanguage.Text("No active SSH connection.", "Aucune connexion SSH active."));

                string normalizedInput = input.Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd('\n');
                process.StandardInput.Write(normalizedInput + "\n");
                process.StandardInput.Flush();
            }
        }

        // Mode local : diffuse une ligne comme si elle venait du shell distant.
        internal static void RaiseLocalOutput(string line)
        {
            DataReceivedEventHandler handler = OutputReceivedBroadcast;
            if (handler == null)
                return;
            var args = (DataReceivedEventArgs)Activator.CreateInstance(typeof(DataReceivedEventArgs),
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public,
                null, new object[] { line }, null);
            handler(null, args);
        }

        internal static void SetLocalConnected(bool connected)
        {
            IsConnected = connected;
            manualDisconnectRequested = !connected;
            ConnectionStateChanged?.Invoke(connected);
        }

        // Envoie une commande au shell SSH et confirme son envoi dans la fenêtre appelante.
        public static bool SendCommand(string command, RichTextBox feedback, bool showCommandInOutput = true)
        {
            if (string.IsNullOrWhiteSpace(command))
                return false;

            if (HostMode.IsLocal)
                return LocalShell.Interactive(command, feedback, showCommandInOutput);

            Process process = CmdInfos;
            if (process == null)
            {
                PostOutput(feedback, AppLanguage.Text("[Error] No active SSH connection.", "[Erreur] Aucune connexion SSH active.") + Environment.NewLine);
                return false;
            }

            try
            {
                WriteShellInput(process, command);
                if (showCommandInOutput)
                    PostOutput(feedback, "$ " + command.Replace("\r", string.Empty).TrimEnd('\n') + Environment.NewLine);
                return true;
            }
            catch (IOException ex)
            {
                PostOutput(feedback, AppLanguage.Text("[Error] Could not send command: ", "[Erreur] Impossible d’envoyer la commande : ") + ex.Message + Environment.NewLine);
                return false;
            }
            catch (InvalidOperationException ex)
            {
                PostOutput(feedback, AppLanguage.Text("[Error] Could not send command: ", "[Erreur] Impossible d’envoyer la commande : ") + ex.Message + Environment.NewLine);
                return false;
            }
        }

        //Poste une action d’interface sans bloquer le thread appelant.
        public static void PostToUi(Control control, Action update)
        {
            if (control == null || update == null || control.IsDisposed || !control.IsHandleCreated || !control.Visible)
                return;

            try
            {
                control.BeginInvoke(new Action(() =>
                {
                    if (!control.IsDisposed && control.IsHandleCreated && control.Visible)
                        update();
                }));
            }
            catch (InvalidOperationException)
            {
                // La fenêtre peut se fermer entre la vérification et la mise en file de l’action.
            }
        }

        // État de la session SSH et notification des formulaires abonnés.
        public static bool IsConnected { get; private set; }
        private static volatile bool manualDisconnectRequested;
        public static event Action<bool> ConnectionStateChanged;
        public static event Action ReturnedToModeSelection;
        // Suspend la reconnexion automatique pendant certaines opérations de transfert.
        public static bool SuppressAutoReconnect { get; set; } = false;
        private static bool applicationShutdownStarted;

        // Enregistre un formulaire dont la fermeture doit fermer l’application entière.
        public static void RegisterShutdownOnClose(Form form, bool exitApplication = true)
        {
            form.FormClosed += (sender, e) =>
            {
                if (!exitApplication)
                {
                    CloseRemoteSession();
                    ReturnedToModeSelection?.Invoke();
                    return;
                }

                if (applicationShutdownStarted)
                    return;

                applicationShutdownStarted = true;
                CloseRemoteSession();
                Application.Exit();
            };
        }

        internal static void NotifyReturnedToModeSelection()
        {
            ReturnedToModeSelection?.Invoke();
        }

        // Ferme la connexion SSH sans arrêter les sessions persistantes.
        private static void CloseRemoteSession()
        {
            if (HostMode.IsLocal)
            {
                manualDisconnectRequested = true;
                IsConnected = false;
                LocalServerSession.StopAllForExit();
                return;
            }
            manualDisconnectRequested = true;
            IsConnected = false;
            Process ssh = CmdInfos;
            if (ssh == null)
                return;

            try
            {
                if (!ssh.HasExited)
                {
                    WriteShellInput(ssh, "exit");

                    if (!ssh.WaitForExit(3000) && !ssh.HasExited)
                        ssh.Kill();
                }
            }
            catch (Exception ex)
            {
                LogToFile("Error while closing the remote session: " + ex.Message);
                try
                {
                    if (!ssh.HasExited)
                        ssh.Kill();
                }
                catch (Exception killException)
                {
                    LogToFile("Could not stop the SSH process: " + killException.Message);
                }
            }
        }

        // Vérifie que le shell SSH répond en lui envoyant un marqueur temporaire.
        public static async Task<bool> PingShellAsync(int timeoutMs = 5000)
        {
            try
            {
                if (HostMode.IsLocal)
                    return true;
                if (CmdInfos == null || CmdInfos.HasExited)
                    return false;

                string marker = "__PING__" + Guid.NewGuid().ToString("N");
                var tcs = new TaskCompletionSource<bool>();
                DataReceivedEventHandler handler = null;
                handler = (s, e) =>
                {
                    try
                    {
                        if (!string.IsNullOrEmpty(e.Data) && e.Data.Contains(marker))
                        {
                            OutputReceivedBroadcast -= handler;
                            tcs.TrySetResult(true);
                        }
                    }
                    catch { }
                };

                OutputReceivedBroadcast += handler;

                try
                {
                    WriteShellInput(CmdInfos, $"echo {marker}");
                }
                catch
                {
                    OutputReceivedBroadcast -= handler;
                    return false;
                }

                var delay = Task.Delay(timeoutMs);
                var completed = await Task.WhenAny(tcs.Task, delay).ConfigureAwait(false);
                if (completed == tcs.Task)
                    return tcs.Task.Result;

                OutputReceivedBroadcast -= handler;
                return false;
            }
            catch
            {
                return false;
            }
        }

        private static Process cmd;
        public static Process CmdInfos;
        public static string MotDePasseGlobal;
        public static string IP;
        public static string Nom_serveur;

        // Paramètres nécessaires pour relancer le client SSH en cas de déconnexion.
        private string sshArguments;
        private volatile bool sshWelcomeReceived;
        private int reconnectAttempts = 0;
        private const int maxReconnectAttempts = 3;
        private ComboBox languageSelector;
        private Label languageLabel;
        private Button ubuntuUpdateButton;
        private bool updatingLanguageSelector;
        private bool connectionStarted;
        private bool sshKeyCheckStarted;
        private int sshKeyCheckGeneration;

        // Prépare l’écran de connexion et initialise ses contrôles.
        public Form_connection()
        {
            InitializeComponent();
            languageLabel = new Label { AutoSize = true, Location = new System.Drawing.Point(18, 45) };
            languageSelector = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Location = new System.Drawing.Point(18, 65),
                Size = new System.Drawing.Size(270, 21),
                DropDownWidth = 300
            };
            languageSelector.Items.AddRange(AppLanguage.Languages);
            languageSelector.SelectedIndex = Array.FindIndex(AppLanguage.Languages, language => language.Code == AppLanguage.CurrentCode);
            languageSelector.SelectedIndexChanged += LanguageSelector_SelectedIndexChanged;
            Controls.Add(languageLabel);
            Controls.Add(languageSelector);
            ubuntuUpdateButton = new Button { Location = new System.Drawing.Point(88, 276), Size = new System.Drawing.Size(220, 38), Visible = false, Tag = UiTheme.InstallationAction };
            ubuntuUpdateButton.Click += UbuntuUpdateButton_Click;
            Controls.Add(ubuntuUpdateButton);
            ApplyConnectionLanguage();
            LoadSavedConnectionDetails();

            btn_enable_ssh_key.Tag = UiTheme.InstallationAction;
            UiTheme.Apply(this);
            RegisterShutdownOnClose(this, exitApplication: false);
        }

        private void LanguageSelector_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (updatingLanguageSelector || languageSelector.SelectedIndex < 0)
                return;

            bool verificationFailed = lbl_connection_statut.Text == AppLanguage.Text("Password verification failed", "Échec de la vérification du mot de passe");
            try
            {
                AppLanguage.SetLanguage(((AppLanguage.Language)languageSelector.SelectedItem).Code);
                ApplyConnectionLanguage();
                if (verificationFailed)
                    lbl_connection_statut.Text = AppLanguage.Text("Password verification failed", "Échec de la vérification du mot de passe");
            }
            catch (Exception ex)
            {
                updatingLanguageSelector = true;
                languageSelector.SelectedIndex = Array.FindIndex(AppLanguage.Languages, language => language.Code == AppLanguage.CurrentCode);
                updatingLanguageSelector = false;
                ApplyConnectionLanguage();
                MessageBox.Show(AppLanguage.Text("Could not save the language setting: ", "Impossible d’enregistrer le choix de langue : ") + ex.Message,
                    AppLanguage.Text("Language", "Langue"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void ApplyConnectionLanguage()
        {
            bool verificationFailed = lbl_connection_statut.Text == "Password verification failed"
                || lbl_connection_statut.Text == "Échec de la vérification du mot de passe";
            languageLabel.Text = AppLanguage.Text("Language", "Langue");
            lbl_connection_bienvenue.Text = AppLanguage.Text("Connect to your Minecraft server", "Connectez-vous à votre serveur Minecraft");
            btn_connection.Text = AppLanguage.Text("Continue", "Continuer");
            label1.Text = AppLanguage.Text("Server address", "Adresse du serveur");
            label2.Text = AppLanguage.Text("Username", "Nom d’utilisateur");
            label3.Text = AppLanguage.Text("Password", "Mot de passe");
            btn_check.Text = AppLanguage.Text("Connect", "Se connecter");
            btn_enable_ssh_key.Text = AppLanguage.Text("Enable SSH key", "Activer la clé SSH");
            btn_remove_ssh_keys.Text = AppLanguage.Text("Remove authorized SSH keys", "Supprimer les clés SSH autorisées");
            ubuntuUpdateButton.Text = AppLanguage.Text("Update Ubuntu", "Mettre à jour Ubuntu");
            Text = AppLanguage.Text("Server Connection", "Connexion au serveur");
            if (verificationFailed)
                lbl_connection_statut.Text = AppLanguage.Text("Password verification failed", "Échec de la vérification du mot de passe");
        }

        // Réserve le point d’initialisation du formulaire, actuellement sans action spécifique.
        private void Form_connection_Load(object sender, EventArgs e)
        {
        }

        private void UbuntuUpdateButton_Click(object sender, EventArgs e)
        {
            if (!IsConnected)
            {
                MessageBox.Show(this, AppLanguage.Text("Connect to Ubuntu before starting the update.", "Connectez-vous à Ubuntu avant de lancer la mise à jour."), AppLanguage.Text("Ubuntu update", "Mise à jour Ubuntu"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            using (var terminal = new ServerHome.Form_Terminal_Linux())
            {
                terminal.ConfigureSystemUpdate();
                terminal.Shown += async (shownSender, shownArgs) =>
                {
                    try
                    {
                        terminal.AppendSystemOutput(AppLanguage.Text("Checking and updating Ubuntu packages. Services may restart; the machine will not reboot automatically.\r\n", "Vérification et mise à jour des paquets Ubuntu. Des services peuvent redémarrer ; la machine ne redémarrera pas automatiquement.\r\n"));
                        string remaining = await RunUbuntuUpdateAsync(terminal);
                        if (!string.IsNullOrEmpty(remaining))
                        {
                            terminal.AppendSystemOutput(AppLanguage.Text("\r\nSome updates remain available. Review the list above before closing this window.\r\n", "\r\nDes mises à jour restent disponibles. Consultez la liste ci-dessus avant de fermer cette fenêtre.\r\n"));
                            terminal.FinishSystemUpdate(false);
                            MessageBox.Show(terminal, AppLanguage.Text("The update finished, but some packages remain to be updated. See the terminal for details.", "La mise à jour est terminée, mais certains paquets restent à mettre à jour. Consultez le terminal pour les détails."), AppLanguage.Text("Ubuntu update", "Mise à jour Ubuntu"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                            return;
                        }
                        terminal.AppendSystemOutput(AppLanguage.Text("\r\nNo package updates remain in the configured repositories.\r\n", "\r\nAucune mise à jour de paquet ne reste dans les dépôts configurés.\r\n"));
                        await Task.Delay(2000);
                        terminal.FinishSystemUpdate(true);
                    }
                    catch (Exception ex)
                    {
                        LogToFile("Ubuntu update failed or could not be confirmed: " + ex.Message);
                        terminal.AppendSystemOutput(AppLanguage.Text("\r\nUpdate failed or could not be confirmed: ", "\r\nÉchec de la mise à jour ou résultat non confirmé : ") + ex.Message
                            + AppLanguage.Text("\r\nCheck the output and Ubuntu state before retrying. You can now close this window.\r\n", "\r\nVérifiez la sortie et l’état d’Ubuntu avant de réessayer. Vous pouvez fermer cette fenêtre.\r\n"));
                        terminal.FinishSystemUpdate(false);
                    }
                };
                if (terminal.ShowDialog(this) == DialogResult.OK)
                    MessageBox.Show(this, AppLanguage.Text("Ubuntu packages are up to date. A reboot may be required.", "Les paquets Ubuntu sont à jour. Un redémarrage peut être nécessaire."), AppLanguage.Text("Ubuntu update", "Mise à jour Ubuntu"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        private static async Task<string> RunUbuntuUpdateAsync(ServerHome.Form_Terminal_Linux terminal)
        {
            string password = MotDePasseGlobal;
            if (string.IsNullOrEmpty(password) || password.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0)
                throw new InvalidOperationException(AppLanguage.Text("The SSH password cannot be used with sudo.", "Le mot de passe SSH ne peut pas être utilisé avec sudo."));
            var info = new ConnectionInfo(IP, Nom_serveur, new PasswordAuthenticationMethod(Nom_serveur, password)) { Timeout = TimeSpan.FromSeconds(15) };
            using (var ssh = new SshClient(info))
            {
                await Task.Run(() => ssh.Connect());
                await RunUbuntuPackageCommandAsync(ssh, password, "apt-get -o APT::Update::Error-Mode=any update", terminal);
                string simulation = await RunUbuntuPackageCommandAsync(ssh, password, "apt-get -s full-upgrade", terminal);
                List<string> removals = ParseUbuntuRemovalPlan(simulation);
                bool allowRemovals = false;
                if (removals.Count > 0)
                {
                    string prompt = AppLanguage.Text("A full upgrade proposes removing these packages:\n\n", "La mise à jour complète propose de supprimer ces paquets :\n\n")
                        + string.Join("\n", removals)
                        + AppLanguage.Text("\n\nAllow these removals? Choose No to update without removing packages instead.", "\n\nAutoriser ces suppressions ? Choisissez Non pour mettre à jour sans supprimer de paquets.");
                    allowRemovals = MessageBox.Show(terminal, prompt, AppLanguage.Text("Packages to remove", "Paquets à supprimer"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
                }
                if (allowRemovals)
                {
                    string latestSimulation = await RunUbuntuPackageCommandAsync(ssh, password, "apt-get -s full-upgrade", terminal);
                    if (string.Join("\n", removals) != string.Join("\n", ParseUbuntuRemovalPlan(latestSimulation)))
                        throw new InvalidOperationException(AppLanguage.Text("The packages to remove changed. Start the update again to review the new plan.", "Les paquets à supprimer ont changé. Relancez la mise à jour pour vérifier le nouveau plan."));
                }
                string upgrade = allowRemovals ? "full-upgrade" : "--no-remove " + (removals.Count == 0 ? "full-upgrade" : "--with-new-pkgs upgrade");
                await RunUbuntuPackageCommandAsync(ssh, password, "apt-get -y -o Dpkg::Options::=--force-confdef -o Dpkg::Options::=--force-confold " + upgrade, terminal);
                string available = await RunUbuntuPackageCommandAsync(ssh, password, "apt list --upgradable", terminal);
                return ParseUbuntuAvailableUpdates(available);
            }
        }

        private static List<string> ParseUbuntuRemovalPlan(string simulation)
        {
            var removals = new List<string>();
            using (var lines = new StringReader(simulation))
            {
                string line;
                while ((line = lines.ReadLine()) != null)
                    if (line.StartsWith("Remv ", StringComparison.Ordinal) || line.StartsWith("Rem ", StringComparison.Ordinal) || line.StartsWith("Purg ", StringComparison.Ordinal)) removals.Add(line);
            }
            if (removals.Count == 0 && simulation.Contains("The following packages will be REMOVED:"))
                throw new InvalidDataException(AppLanguage.Text("Could not identify the packages proposed for removal.", "Impossible d’identifier les paquets proposés à la suppression."));
            return removals;
        }

        private static string ParseUbuntuAvailableUpdates(string available)
        {
            var remaining = new List<string>();
            bool listingFound = false;
            using (var lines = new StringReader(available))
            {
                string line;
                while ((line = lines.ReadLine()) != null)
                {
                    line = line.Trim();
                    if (line.Length == 0 || line.StartsWith("WARNING: apt does not have a stable CLI interface.", StringComparison.Ordinal)) continue;
                    if (line.StartsWith("Listing...", StringComparison.Ordinal)) { listingFound = true; continue; }
                    if (line.Contains("[upgradable from:")) { remaining.Add(line); continue; }
                    throw new InvalidDataException(AppLanguage.Text("Could not interpret the list of available updates: ", "Impossible d’interpréter la liste des mises à jour disponibles : ") + line);
                }
            }
            if (!listingFound)
                throw new InvalidDataException(AppLanguage.Text("The list of available updates was not returned.", "La liste des mises à jour disponibles n’a pas été renvoyée."));
            return string.Join("\n", remaining);
        }

        private static async Task<string> RunUbuntuPackageCommandAsync(SshClient ssh, string password, string packageCommand, ServerHome.Form_Terminal_Linux terminal)
        {
            string commandText = "sudo -S -k -p '' /bin/sh -c 'export LC_ALL=C DEBIAN_FRONTEND=noninteractive; " + packageCommand + "' 2>&1";
            using (var command = ssh.CreateCommand(commandText))
            {
                command.CommandTimeout = TimeSpan.FromHours(2);
                Task execution = command.ExecuteAsync(System.Threading.CancellationToken.None);
                using (var input = command.CreateInputStream())
                {
                    byte[] bytes = Encoding.UTF8.GetBytes(password + "\n");
                    try { await input.WriteAsync(bytes, 0, bytes.Length); await input.FlushAsync(); }
                    finally { Array.Clear(bytes, 0, bytes.Length); }
                }
                var result = new StringBuilder();
                using (var reader = new StreamReader(command.OutputStream, Encoding.UTF8))
                {
                    char[] buffer = new char[4096];
                    int count;
                    while ((count = await reader.ReadAsync(buffer, 0, buffer.Length)) > 0)
                    {
                        result.Append(buffer, 0, count);
                        terminal.AppendSystemOutput(new string(buffer, 0, count).Replace("\n", Environment.NewLine));
                    }
                }
                await execution;
                if (command.ExitStatus != 0 || !ssh.IsConnected)
                    throw new IOException(AppLanguage.Text("The update did not finish successfully or SSH disconnected. Exit code: ", "La mise à jour n’a pas réussi ou SSH s’est déconnecté. Code de sortie : ") + (command.ExitStatus.HasValue ? command.ExitStatus.Value.ToString() : "?"));
                return result.ToString();
            }
        }

        // Vérifie le mot de passe auprès du serveur avant d’ouvrir la session SSH habituelle.
        private async void btn_check_Click(object sender, EventArgs e)
        {
            IP = txtbox_adresse.Text.Trim();
            Nom_serveur = txtbox_nom.Text.Trim();
            MotDePasseGlobal = txt_mot_de_passe.Text;
            if (string.IsNullOrWhiteSpace(IP) || string.IsNullOrWhiteSpace(Nom_serveur) || string.IsNullOrEmpty(MotDePasseGlobal))
            {
                MessageBox.Show(AppLanguage.Text("Enter the server address, username, and password.", "Saisissez l’adresse du serveur, le nom d’utilisateur et le mot de passe."), AppLanguage.Text("SSH connection", "Connexion SSH"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            btn_check.Enabled = false;
            languageSelector.Enabled = false;
            lbl_connection_statut.Text = AppLanguage.Text("Verifying SSH password...", "Vérification du mot de passe SSH...");
            try
            {
                bool passwordAccepted = await Task.Run(() => VerifyPasswordAuthentication(IP, Nom_serveur, MotDePasseGlobal));
                if (!passwordAccepted)
                {
                    MotDePasseGlobal = null;
                    lbl_connection_statut.Text = AppLanguage.Text("Password verification failed", "Échec de la vérification du mot de passe");
                    MessageBox.Show(AppLanguage.Text("The server rejected the password. Check the username and password, then try again.", "Le serveur a refusé le mot de passe. Vérifiez le nom d’utilisateur et le mot de passe, puis réessayez."), AppLanguage.Text("SSH authentication", "Authentification SSH"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                // Un compte restreint ne peut pas ouvrir de shell : il a sa propre console réduite.
                if (await Task.Run(() => RestrictedAccess.DetectRestricted()))
                {
                    OpenRestrictedConsole();
                    return;
                }

                manualDisconnectRequested = false;
                reconnectAttempts = 0;
                sshArguments = BuildSshArguments(File.Exists(GetSshPrivateKeyPath()));
                StartSshClient();
                connectionStarted = true;
                tmr_debug.Start();
            }
            catch (Exception ex)
            {
                MotDePasseGlobal = null;
                lbl_connection_statut.Text = AppLanguage.Text("Password verification failed", "Échec de la vérification du mot de passe");
                MessageBox.Show(AppLanguage.Text("The password could not be verified, so the SSH session was not started. ", "Le mot de passe n’a pas pu être vérifié ; la session SSH n’a pas été démarrée. ") + ex.Message, AppLanguage.Text("SSH authentication", "Authentification SSH"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                if (!IsDisposed)
                {
                    btn_check.Enabled = true;
                    languageSelector.Enabled = !connectionStarted;
                }
            }
        }

        private void OpenRestrictedConsole()
        {
            var console = new RestrictedConsoleForm();
            console.FormClosed += (sender, e) =>
            {
                SshHub.CloseAll();
                MotDePasseGlobal = null;
                if (IsDisposed) return;
                lbl_connection_statut.Text = string.Empty;
                languageSelector.Enabled = true;
                Show();
            };
            Hide();
            console.Show();
        }

        public static async Task<bool> DisconnectRemoteSessionAsync()
        {
            manualDisconnectRequested = true;
            SuppressAutoReconnect = false;
            IsConnected = false;
            ProfileSession.Reset();
            ConnectionStateChanged?.Invoke(false);
            Process ssh = CmdInfos;
            if (ssh == null)
                return true;

            try
            {
                if (!ssh.HasExited)
                {
                    WriteShellInput(ssh, "exit");
                    bool exited = await Task.Run(() => ssh.WaitForExit(5000));
                    if (!exited && !ssh.HasExited)
                    {
                        ssh.Kill();
                        exited = await Task.Run(() => ssh.WaitForExit(3000));
                    }
                    if (!exited && !ssh.HasExited)
                        throw new InvalidOperationException(AppLanguage.Text("The SSH process did not stop after the disconnect request.", "La connexion SSH ne s'est pas arrêtée après la demande de déconnexion."));
                }

                if (ReferenceEquals(CmdInfos, ssh))
                    CmdInfos = null;
                if (ReferenceEquals(cmd, ssh))
                    cmd = null;
                ssh.Dispose();
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception)
            {
                LogToFile("Could not disconnect the SSH session: " + ex.Message);
                return false;
            }
        }

        private static bool VerifyPasswordAuthentication(string host, string username, string password)
        {
            var connectionInfo = new ConnectionInfo(
                host,
                username,
                new PasswordAuthenticationMethod(username, password))
            {
                Timeout = TimeSpan.FromSeconds(10)
            };

            using (var verifier = new SshClient(connectionInfo))
            {
                try
                {
                    verifier.Connect();
                    return verifier.IsConnected;
                }
                catch (Renci.SshNet.Common.SshAuthenticationException)
                {
                    return false;
                }
            }
        }

        // Lance SSH, relaie sa sortie vers l’interface et prépare la reconnexion automatique.
        private void StartSshClient()
        {
            try
            {
                sshWelcomeReceived = false;
                // Ferme la session SSH précédente avant d’en démarrer une nouvelle.
                if (cmd != null && !cmd.HasExited)
                {
                    try { cmd.Kill(); } catch { }
                }
                cmd = new Process();
                cmd.StartInfo.FileName = "ssh";
                cmd.StartInfo.WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                cmd.StartInfo.Arguments = sshArguments;
                cmd.StartInfo.UseShellExecute = false;
                cmd.StartInfo.RedirectStandardError = true;
                cmd.StartInfo.RedirectStandardInput = true;
                cmd.StartInfo.RedirectStandardOutput = true;
                // Conserve la console pour permettre à OpenSSH de demander le mot de passe SSH.
                cmd.StartInfo.CreateNoWindow = false;
                cmd.EnableRaisingEvents = true;

                cmd.Exited += async (s, e) =>
                {
                    if (applicationShutdownStarted || manualDisconnectRequested)
                        return;

                    // Signale la perte de connexion puis tente plusieurs reconnexions.
                    try
                    {
                        // Informe les écrans abonnés que la session est déconnectée.
                        IsConnected = false;
                        ConnectionStateChanged?.Invoke(false);
                        LogToFile("SSH connection lost. Reconnecting...");

                        // Laisse le temps à un transfert en cours de se terminer (maximum 60 secondes).
                        int waited = 0;
                        while (SuppressAutoReconnect && waited < 60000 && !manualDisconnectRequested)
                        {
                            await Task.Delay(500);
                            waited += 500;
                        }

                        if (manualDisconnectRequested)
                            return;

                        if (SuppressAutoReconnect)
                        {
                            // Si la reconnexion reste suspendue, effectue une seule tentative de redémarrage.
                            try { StartSshClient(); }
                            catch { }
                            return;
                        }

                        if (reconnectAttempts < maxReconnectAttempts)
                        {
                            reconnectAttempts++;
                            await Task.Delay(2000);
                            if (!manualDisconnectRequested && !applicationShutdownStarted)
                                StartSshClient();
                        }
                        else
                        {
                            LogToFile($"Could not reconnect after {maxReconnectAttempts} attempts.");
                        }
                    }
                    catch { }
                };

                cmd.Start();

                cmd.OutputDataReceived += (emmeteur, sortie) =>
                {
                    if (string.IsNullOrEmpty(sortie.Data))
                        return;

                    if (sortie.Data.IndexOf("Welcome", StringComparison.OrdinalIgnoreCase) >= 0)
                        MarkSshConnected();

                    OutputReceivedBroadcast?.Invoke(emmeteur, sortie);
                };

                // Affiche les erreurs OpenSSH (authentification, réseau ou clé) dans le journal de connexion.
                cmd.ErrorDataReceived += (emmeteur, erreur) =>
                {
                    if (string.IsNullOrEmpty(erreur.Data))
                        return;

                    LogToFile("SSH: " + erreur.Data);
                    if (erreur.Data.IndexOf("Welcome", StringComparison.OrdinalIgnoreCase) >= 0)
                        MarkSshConnected();
                    OutputReceivedBroadcast?.Invoke(emmeteur, erreur);
                };

                cmd.BeginErrorReadLine();
                cmd.BeginOutputReadLine();

                CmdInfos = cmd;
            }
            catch (Exception ex)
            {
                LogToFile($"SSH startup error: {ex.Message}");
           }
       }

        // Redémarre SSH et attend que la nouvelle session soit opérationnelle.
        public async Task<bool> RestartSshClientAsync(int timeoutMs = 10000)
        {
            try
            {
                // Arrête le processus SSH précédent s’il est encore actif.
                if (cmd != null && !cmd.HasExited)
                {
                    try { cmd.Kill(); } catch { }
                }

                // Démarre une nouvelle session SSH.
                StartSshClient();

                // Attend la confirmation de connexion ou vérifie directement le shell.
                var tcs = new TaskCompletionSource<bool>();
                Action<bool> handler = null;
                handler = (connected) =>
                {
                    if (connected)
                    {
                        ConnectionStateChanged -= handler;
                        tcs.TrySetResult(true);
                    }
                };
                ConnectionStateChanged += handler;

                var delay = Task.Delay(timeoutMs);
                var completed = await Task.WhenAny(tcs.Task, delay).ConfigureAwait(false);
                if (completed == tcs.Task)
                    return true;

                ConnectionStateChanged -= handler;

                // Vérifie la session en envoyant un marqueur au shell.
                return await PingShellAsync(Math.Min(3000, timeoutMs)).ConfigureAwait(false);
            }
            catch
            {
                return false;
            }
        }

        // Enregistre les paramètres de connexion puis ouvre la sélection des serveurs.
        private async void btn_connection_Click(object sender, EventArgs e)
        {
            SendCommand("mkdir -p VosServeurs", null);
            SendCommand("cd VosServeurs", null);
                    Tmr_bar.Start();
                    pb_chargement.Visible = true;
                    pb_chargement.Minimum = 0;
                    pb_chargement.Maximum = 20;
                    pb_chargement.Value = 0;
            // Store the connection details for the other screens.
            MotDePasseGlobal = txt_mot_de_passe.Text;
            IP = txtbox_adresse.Text;
            Nom_serveur = txtbox_nom.Text;
                   
            await Task.Delay(2000);
            if (!await ProfileSession.AuthenticateAsync(this))
            {
                Tmr_bar.Stop();
                pb_chargement.Visible = false;
                return;
            }
            Form_selection selection = new Form_selection();
                            this.Hide();
                            selection.Show();
                        


            //
            //verification du dossier des serveurs


        }
    

        

        // Fait progresser l’indicateur de chargement jusqu’à sa valeur maximale.
        private void Tmr_bar_Tick(object sender, EventArgs e)
        {
            if (pb_chargement.Value < 20)
            {
                pb_chargement.Value++;
            }
        }

        

        // Ajoute un message horodaté au fichier de journal quotidien.
        public static void LogToFile(string donnee)
        {
            string logs = AppDataPaths.ApplicationLogs;
            Directory.CreateDirectory(logs);

            string date = DateTime.Now.ToString("yyyy-MM-dd");
            string logPath = Path.Combine(logs, $"logs_{date}.txt");

            using (StreamWriter writer = new StreamWriter(logPath, append: true))
            {
                writer.WriteLine($"[{DateTime.Now:HH:mm:ss}] {donnee}");

            }
        }

        // Masque la fenêtre console OpenSSH pendant les opérations qui bloquent l’interface.
        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AttachConsole(uint processId);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetConsoleWindow();

        [DllImport("kernel32.dll")]
        private static extern bool FreeConsole();

        private const int SW_HIDE = 0;

        public static bool HideSshConsoleWindow()
        {
            Process sshProcess = CmdInfos ?? cmd;
            if (sshProcess == null || sshProcess.HasExited)
                return false;

            IntPtr windowHandle = sshProcess.MainWindowHandle;
            if (windowHandle != IntPtr.Zero)
            {
                ShowWindow(windowHandle, SW_HIDE);
                return true;
            }

            if (!AttachConsole((uint)sshProcess.Id))
                return false;

            try
            {
                windowHandle = GetConsoleWindow();
                if (windowHandle == IntPtr.Zero)
                    return false;

                ShowWindow(windowHandle, SW_HIDE);
                return true;
            }
            finally
            {
                FreeConsole();
            }
        }

        // Masque la console SSH et active les actions après connexion.
        private void tmr_debug_Tick(object sender, EventArgs e)
        {
            if (!sshWelcomeReceived)
                return;

            btn_connection.Enabled = true;
            btn_connection.Visible = true;
            if (!sshKeyCheckStarted)
            {
                sshKeyCheckStarted = true;
                _ = RefreshSshKeyStatusAsync();
            }
            btn_remove_ssh_keys.Visible = true;
            ubuntuUpdateButton.Visible = true;

            if (HideSshConsoleWindow())
                tmr_debug.Stop();
        }

        private void MarkSshConnected()
        {
            sshWelcomeReceived = true;
            IsConnected = true;
            try
            {
                SaveConnectionDetails();
                PostToUi(this, () => lbl_connection_statut.Text = AppLanguage.Text("SSH connected", "SSH connecté"));
            }
            catch (IOException ex)
            {
                LogToFile("Could not save the server address and username: " + ex.Message);
                PostToUi(this, () => lbl_connection_statut.Text = AppLanguage.Text("SSH connected; settings could not be saved", "SSH connecté ; les paramètres n’ont pas pu être enregistrés"));
            }
            catch (UnauthorizedAccessException ex)
            {
                LogToFile("Could not save the server address and username: " + ex.Message);
                PostToUi(this, () => lbl_connection_statut.Text = AppLanguage.Text("SSH connected; settings could not be saved", "SSH connecté ; les paramètres n’ont pas pu être enregistrés"));
            }

            ConnectionStateChanged?.Invoke(true);
        }

        private struct DataBlob
        {
            public int Size;
            public IntPtr Data;
        }

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CryptProtectData(ref DataBlob input, string description, IntPtr optionalEntropy, IntPtr reserved, IntPtr prompt, int flags, out DataBlob output);

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CryptUnprotectData(ref DataBlob input, out IntPtr description, IntPtr optionalEntropy, IntPtr reserved, IntPtr prompt, int flags, out DataBlob output);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr memory);

        private static string GetConnectionDetailsPath()
        {
            return Path.Combine(AppDataPaths.Settings, "connection.dat");
        }

        private void LoadSavedConnectionDetails()
        {
            string settingsPath = GetConnectionDetailsPath();
            if (!File.Exists(settingsPath))
                return;

            try
            {
                byte[] storedData = File.ReadAllBytes(settingsPath);
                string connectionDetails;
                bool needsEncryption = false;
                try
                {
                    byte[] clearData = UnprotectForCurrentUser(storedData);
                    connectionDetails = Encoding.UTF8.GetString(clearData);
                }
                catch (Win32Exception)
                {
                    // Essayer l'ancien format, puis le remplacer par le format protégé après validation.
                    connectionDetails = ReadLegacyConnectionDetails(storedData);
                    needsEncryption = true;
                }

                string[] values = connectionDetails.Split('\0');
                if (values.Length != 2)
                    throw new InvalidDataException("The saved connection details file has an invalid format.");

                txtbox_adresse.Text = values[0];
                txtbox_nom.Text = values[1];
                if (needsEncryption)
                    SaveConnectionDetails(values[0], values[1]);
            }
            catch (FormatException ex)
            {
                LogToFile("Could not read saved connection details: " + ex.Message);
            }
            catch (Win32Exception ex)
            {
                LogToFile("Could not decrypt saved connection details for this Windows user: " + ex.Message);
            }
            catch (IOException ex)
            {
                LogToFile("Could not read saved connection details: " + ex.Message);
            }
            catch (UnauthorizedAccessException ex)
            {
                LogToFile("Could not read saved connection details: " + ex.Message);
            }
            catch (InvalidDataException ex)
            {
                LogToFile("Could not read saved connection details: " + ex.Message);
            }
        }

        private static string ReadLegacyConnectionDetails(byte[] storedData)
        {
            string[] lines = Encoding.UTF8.GetString(storedData).Split(new[] { Environment.NewLine }, StringSplitOptions.None);
            if (lines.Length != 2)
                throw new InvalidDataException("The saved connection details file has an invalid format.");

            return Encoding.UTF8.GetString(Convert.FromBase64String(lines[0])) + '\0'
                + Encoding.UTF8.GetString(Convert.FromBase64String(lines[1]));
        }

        private void SaveConnectionDetails()
        {
            SaveConnectionDetails(IP, Nom_serveur);
        }

        private static void SaveConnectionDetails(string address, string username)
        {
            string settingsPath = GetConnectionDetailsPath();
            Directory.CreateDirectory(Path.GetDirectoryName(settingsPath));
            byte[] clearData = Encoding.UTF8.GetBytes((address ?? string.Empty) + '\0' + (username ?? string.Empty));
            byte[] protectedData = ProtectForCurrentUser(clearData);
            File.WriteAllBytes(settingsPath, protectedData);
        }

        internal static byte[] ProtectForCurrentUser(byte[] clearData)
        {
            DataBlob input = CreateDataBlob(clearData);
            DataBlob output = new DataBlob();
            try
            {
                if (!CryptProtectData(ref input, "ServerHome connection details", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, out output))
                    throw new Win32Exception(Marshal.GetLastWin32Error());

                byte[] protectedData = new byte[output.Size];
                Marshal.Copy(output.Data, protectedData, 0, output.Size);
                return protectedData;
            }
            finally
            {
                Marshal.FreeHGlobal(input.Data);
                if (output.Data != IntPtr.Zero)
                    LocalFree(output.Data);
            }
        }

        internal static byte[] UnprotectForCurrentUser(byte[] protectedData)
        {
            DataBlob input = CreateDataBlob(protectedData);
            DataBlob output = new DataBlob();
            IntPtr description = IntPtr.Zero;
            try
            {
                if (!CryptUnprotectData(ref input, out description, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, out output))
                    throw new Win32Exception(Marshal.GetLastWin32Error());

                byte[] clearData = new byte[output.Size];
                Marshal.Copy(output.Data, clearData, 0, output.Size);
                return clearData;
            }
            finally
            {
                Marshal.FreeHGlobal(input.Data);
                if (output.Data != IntPtr.Zero)
                    LocalFree(output.Data);
                if (description != IntPtr.Zero)
                    LocalFree(description);
            }
        }

        private static DataBlob CreateDataBlob(byte[] data)
        {
            if (data == null || data.Length == 0)
                throw new ArgumentException("Data to protect cannot be empty.", nameof(data));

            IntPtr buffer = Marshal.AllocHGlobal(data.Length);
            Marshal.Copy(data, 0, buffer, data.Length);
            return new DataBlob { Size = data.Length, Data = buffer };
        }

        private static string GetSshPrivateKeyPath()
        {
            return Path.Combine(AppDataPaths.SshKeys, "serverhome_ed25519");
        }

        private string BuildSshArguments(bool useKey)
        {
            string arguments = "-t -o ServerAliveInterval=60 -o ServerAliveCountMax=3";
            if (useKey)
                arguments += " -i " + QuoteProcessArgument(GetSshPrivateKeyPath()) + " -o IdentitiesOnly=yes";

            return arguments + " " + QuoteProcessArgument(Nom_serveur + "@" + IP);
        }

        private static string QuoteProcessArgument(string value)
        {
            var argument = new StringBuilder("\"");
            int backslashes = 0;
            foreach (char character in value)
            {
                if (character == '\\')
                {
                    backslashes++;
                    continue;
                }

                if (character == '\"')
                {
                    argument.Append('\\', backslashes * 2 + 1);
                    argument.Append('\"');
                    backslashes = 0;
                    continue;
                }

                argument.Append('\\', backslashes);
                argument.Append(character);
                backslashes = 0;
            }

            argument.Append('\\', backslashes * 2);
            argument.Append('\"');
            return argument.ToString();
        }

        private static string QuoteShellArgument(string value)
        {
            return "'" + value.Replace("'", "'\\''") + "'";
        }

        private static async Task<string> EnsureSshKeyPairAsync()
        {
            string privateKeyPath = GetSshPrivateKeyPath();
            string publicKeyPath = privateKeyPath + ".pub";
            Directory.CreateDirectory(Path.GetDirectoryName(privateKeyPath));

            if (File.Exists(privateKeyPath) && File.Exists(publicKeyPath))
                return File.ReadAllText(publicKeyPath).Trim();
            if (File.Exists(privateKeyPath) || File.Exists(publicKeyPath))
                throw new InvalidOperationException(AppLanguage.Text("The local SSH key pair is incomplete. Check or remove ", "La paire de clés SSH locale est incomplète. Vérifiez ou supprimez ") + privateKeyPath + AppLanguage.Text(" and its .pub file before retrying.", " et son fichier .pub avant de réessayer."));

            return await Task.Run(() =>
            {
                using (var keygen = new Process())
                {
                    keygen.StartInfo.FileName = "ssh-keygen";
                    keygen.StartInfo.Arguments = "-t ed25519 -f " + QuoteProcessArgument(privateKeyPath) + " -N \"\" -C \"ServerHome\"";
                    keygen.StartInfo.UseShellExecute = false;
                    keygen.StartInfo.CreateNoWindow = true;
                    keygen.StartInfo.RedirectStandardInput = true;
                    keygen.StartInfo.RedirectStandardOutput = true;
                    keygen.StartInfo.RedirectStandardError = true;
                    keygen.Start();
                    keygen.StandardInput.Close();
                    Task<string> standardOutput = keygen.StandardOutput.ReadToEndAsync();
                    Task<string> standardError = keygen.StandardError.ReadToEndAsync();
                    keygen.WaitForExit();
                    Task.WaitAll(standardOutput, standardError);
                    if (keygen.ExitCode != 0)
                        throw new InvalidOperationException(AppLanguage.Text("Could not generate the SSH key: ", "Impossible de générer la clé SSH : ") + standardError.Result + standardOutput.Result);
                }

                return File.ReadAllText(publicKeyPath).Trim();
            });
        }

        private async Task<bool> RunShellCommandAndWaitAsync(string command, string successMarker, int timeoutMs)
        {
            string failureMarker = successMarker + "_FAILED";
            var completion = new TaskCompletionSource<bool>();
            DataReceivedEventHandler handler = (sender, output) =>
            {
                if (string.IsNullOrEmpty(output.Data))
                    return;
                if (output.Data.Contains(failureMarker))
                    completion.TrySetResult(false);
                else if (output.Data.Contains(successMarker))
                    completion.TrySetResult(true);
            };

            OutputReceivedBroadcast += handler;
            try
            {
                WriteShellInput(CmdInfos, "(" + command + ") && echo " + successMarker + " || echo " + failureMarker);
                Task completed = await Task.WhenAny(completion.Task, Task.Delay(timeoutMs));
                return completed == completion.Task && completion.Task.Result;
            }
            finally
            {
                OutputReceivedBroadcast -= handler;
            }
        }

        private static async Task VerifySshKeyAuthenticationAsync(string privateKeyPath, string username, string host)
        {
            using (var sshTest = new Process())
            {
                sshTest.StartInfo.FileName = "ssh";
                sshTest.StartInfo.Arguments = "-T -i " + QuoteProcessArgument(privateKeyPath)
                    + " -o IdentitiesOnly=yes -o BatchMode=yes -o ConnectTimeout=10 "
                    + QuoteProcessArgument(username + "@" + host) + " true";
                sshTest.StartInfo.UseShellExecute = false;
                sshTest.StartInfo.CreateNoWindow = true;
                sshTest.StartInfo.RedirectStandardInput = true;
                sshTest.StartInfo.RedirectStandardOutput = true;
                sshTest.StartInfo.RedirectStandardError = true;
                sshTest.Start();
                sshTest.StandardInput.Close();
                Task<string> errorOutput = sshTest.StandardError.ReadToEndAsync();
                Task<string> standardOutput = sshTest.StandardOutput.ReadToEndAsync();
                if (!await Task.Run(() => sshTest.WaitForExit(15000)))
                {
                    sshTest.Kill();
                    await Task.Run(() => sshTest.WaitForExit());
                    throw new InvalidOperationException(AppLanguage.Text("Timed out while verifying SSH key authentication.", "Délai dépassé lors de la vérification de l’authentification par clé SSH."));
                }
                string error = await errorOutput;
                string output = await standardOutput;
                if (sshTest.ExitCode != 0)
                    throw new InvalidOperationException(AppLanguage.Text("SSH key authentication test failed: ", "Échec du test d’authentification par clé SSH : ") + error + output);
            }
        }

        private async Task RefreshSshKeyStatusAsync()
        {
            int generation = ++sshKeyCheckGeneration;
            btn_enable_ssh_key.Visible = false;
            bool keyActive = false;
            if (File.Exists(GetSshPrivateKeyPath()))
            {
                try
                {
                    await VerifySshKeyAuthenticationAsync(GetSshPrivateKeyPath(), Nom_serveur, IP);
                    keyActive = true;
                }
                catch (Exception ex) when (ex is IOException || ex is InvalidOperationException || ex is Win32Exception)
                {
                    LogToFile("SSH key verification failed: " + ex.Message);
                    if (!IsDisposed && generation == sshKeyCheckGeneration)
                        lbl_connection_statut.Text = AppLanguage.Text("SSH key could not be verified; you can enable it again.", "Clé SSH non vérifiée ; vous pouvez la réactiver.");
                }
            }
            if (!IsDisposed && generation == sshKeyCheckGeneration)
            {
                btn_enable_ssh_key.Enabled = true;
                btn_enable_ssh_key.Visible = !keyActive && IsConnected;
            }
        }

        private async void btn_enable_ssh_key_Click(object sender, EventArgs e)
        {
            btn_enable_ssh_key.Enabled = false;
            lbl_connection_statut.Text = AppLanguage.Text("Installing SSH key...", "Installation de la clé SSH...");
            try
            {
                string publicKey = await EnsureSshKeyPairAsync();
                if (!publicKey.StartsWith("ssh-ed25519 ", StringComparison.Ordinal))
                    throw new InvalidOperationException(AppLanguage.Text("The generated public key is not a valid Ed25519 key.", "La clé publique générée n’est pas une clé Ed25519 valide."));

                string marker = "__SSH_KEY_INSTALLED__" + Guid.NewGuid().ToString("N");
                string command = "mkdir -p \"$HOME/.ssh\" && chmod 700 \"$HOME/.ssh\" && touch \"$HOME/.ssh/authorized_keys\" && (grep -qxF -- "
                    + QuoteShellArgument(publicKey) + " \"$HOME/.ssh/authorized_keys\" || printf '%s\\n' "
                    + QuoteShellArgument(publicKey) + " >> \"$HOME/.ssh/authorized_keys\") && chmod 600 \"$HOME/.ssh/authorized_keys\"";
                if (!await RunShellCommandAndWaitAsync(command, marker, 15000))
                    throw new InvalidOperationException(AppLanguage.Text("The public key could not be installed on the server.", "La clé publique n’a pas pu être installée sur le serveur."));

                await VerifySshKeyAuthenticationAsync(GetSshPrivateKeyPath(), Nom_serveur, IP);

                sshArguments = BuildSshArguments(true);
                ++sshKeyCheckGeneration;
                btn_enable_ssh_key.Visible = false;
                lbl_connection_statut.Text = AppLanguage.Text("SSH key enabled", "Clé SSH activée");
            }
            catch (Exception ex)
            {
                lbl_connection_statut.Text = AppLanguage.Text("SSH key setup failed", "Échec de la configuration de la clé SSH");
                MessageBox.Show(AppLanguage.Text("Could not enable SSH key authentication: ", "Impossible d’activer l’authentification par clé SSH : ") + ex.Message, AppLanguage.Text("SSH key", "Clé SSH"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                btn_enable_ssh_key.Enabled = true;
            }
        }

        private async void btn_remove_ssh_keys_Click(object sender, EventArgs e)
        {
            DialogResult confirmation = MessageBox.Show(
                AppLanguage.Text("This removes every public key authorized for the current Linux account on this server. Password login will remain available. Continue?", "Toutes les clés publiques autorisées pour le compte Linux actuel sur ce serveur seront supprimées. La connexion par mot de passe restera disponible. Continuer ?"),
                AppLanguage.Text("Remove SSH keys", "Supprimer les clés SSH"),
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning);
            if (confirmation != DialogResult.Yes)
                return;

            btn_remove_ssh_keys.Enabled = false;
            lbl_connection_statut.Text = AppLanguage.Text("Removing authorized SSH keys...", "Suppression des clés SSH autorisées...");
            try
            {
                string marker = "__SSH_KEYS_REMOVED__" + Guid.NewGuid().ToString("N");
                string command = "if [ -f \"$HOME/.ssh/authorized_keys\" ]; then : > \"$HOME/.ssh/authorized_keys\" && chmod 600 \"$HOME/.ssh/authorized_keys\"; fi";
                if (!await RunShellCommandAndWaitAsync(command, marker, 15000))
                    throw new InvalidOperationException(AppLanguage.Text("The server did not confirm SSH key removal.", "Le serveur n’a pas confirmé la suppression des clés SSH."));

                ++sshKeyCheckGeneration;
                sshArguments = BuildSshArguments(false);
                btn_enable_ssh_key.Enabled = true;
                btn_enable_ssh_key.Visible = IsConnected;
                lbl_connection_statut.Text = AppLanguage.Text("Authorized SSH keys removed", "Clés SSH autorisées supprimées");
                MessageBox.Show(AppLanguage.Text("All authorized SSH public keys for the current Linux account were removed.", "Toutes les clés publiques SSH autorisées pour le compte Linux actuel ont été supprimées."), AppLanguage.Text("SSH keys removed", "Clés SSH supprimées"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                lbl_connection_statut.Text = AppLanguage.Text("SSH key removal failed", "Échec de la suppression des clés SSH");
                MessageBox.Show(AppLanguage.Text("Could not remove SSH keys: ", "Impossible de supprimer les clés SSH : ") + ex.Message, AppLanguage.Text("SSH key removal", "Suppression des clés SSH"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                if (!IsDisposed)
                    btn_remove_ssh_keys.Enabled = true;
            }
        }

        // Gestionnaire conservé pour le câblage du Designer ; le libellé n’a aucune action.
        private void label3_Click(object sender, EventArgs e)
        {
        }

      
    }
}

