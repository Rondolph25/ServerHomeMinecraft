using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using Renci.SshNet;
using ServerHome;

namespace ProjetInfo
{
    public partial class Form_page_accueil : Form
    {
        private readonly string Nom;
        private readonly HashSet<string> knownPlayers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> connectedPlayers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> playerDeathCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, CpuCoreControls> cpuCoreControls = new Dictionary<string, CpuCoreControls>(StringComparer.OrdinalIgnoreCase);
        private bool metricsPollInProgress;
        private bool playerRefreshInProgress;
        private DateTime nextPlayerRefreshUtc;
        private bool monitorShutdownRequested;
        private bool modpackUpdateInProgress;
        private bool serverStatusPollInProgress;
        private bool serverStatusErrorLogged;
        private DateTime nextServerStatusRefreshUtc;
        private int serverStatusGeneration;
        private readonly Label serverStatusLabel = new Label();
        private Button advancedOpenButton;
        private Button adminOpenButton;
        private readonly Label pluginAvailabilityLabel = new Label();
        private int pluginAvailabilityGeneration;
        private bool pluginManagerAvailable;
        private readonly RemoteServerSession serverSession;
        private bool serverActionInProgress;
        private bool tmuxInstallationInProgress;
        private bool worldDownloadInProgress;
        private bool logDownloadInProgress;
        private readonly Timer playerHistoryTimer = new Timer { Interval = 60 * 1000 };
        private bool playerHistoryInProgress;
        private DateTime nextPlayerHistoryUtc;
        private AntiCheatMonitor antiCheat;
        private AlertWatcher alertWatcher;
        private string lastServerState;
        private DateTime lastUserActionUtc = DateTime.MinValue;

        private sealed class CpuCoreControls
        {
            public Label NameLabel { get; set; }
            public ModernBar UsageBar { get; set; }
            public Label UsageLabel { get; set; }
        }

        private sealed class SystemMetrics
        {
            public long MemoryUsedKiB { get; set; }
            public long MemoryTotalKiB { get; set; }
            public Dictionary<string, int> CpuUsageByCore { get; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        }

        private sealed class PlayerSnapshot
        {
            public HashSet<string> KnownPlayers { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, string> UuidsByName { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public HashSet<string> ConnectedPlayers { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, int> DeathCounts { get; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            public bool HasLatestLog { get; set; }
        }
        private static readonly Regex PlayerCacheEntryPattern = new Regex(@"\{[^{}]*\}", RegexOptions.Singleline);
        private static readonly Regex PlayerUuidPattern = new Regex(@"""uuid""\s*:\s*""(?<uuid>[0-9a-fA-F-]+)""", RegexOptions.IgnoreCase);
        private static readonly Regex PlayerNamePattern = new Regex(@"""name""\s*:\s*""(?<name>[A-Za-z0-9_]{1,16})""", RegexOptions.IgnoreCase);
        private static readonly Regex PlayerDeathStatisticPattern = new Regex(@"""minecraft:custom""\s*:\s*\{(?<stats>[^}]*)\}", RegexOptions.Singleline);
        private static readonly Regex DeathCountPattern = new Regex(@"""minecraft:deaths""\s*:\s*(?<count>\d+)", RegexOptions.IgnoreCase);
        private static readonly Regex PlayerJoinedPattern = new Regex(@"(?<name>[A-Za-z0-9_]{1,16})(?:\[[^\]]+\])?\s+(?:joined the game|logged in with entity id)", RegexOptions.IgnoreCase);
        private static readonly Regex PlayerLeftPattern = new Regex(@"(?<name>[A-Za-z0-9_]{1,16})\s+(?:left the game|lost connection:)", RegexOptions.IgnoreCase);
        private static readonly Regex PlayerListPattern = new Regex(@"There are \d+ of a max of \d+ players online:\s*(?<names>.*)$", RegexOptions.IgnoreCase);
        private static readonly Regex ServerLifecyclePattern = new Regex(@"(?:^|\]:\s*)(?:Starting minecraft server version\b|Stopping server\b)", RegexOptions.IgnoreCase);

        // Initialise le panneau de contrôle du serveur sélectionné.
        public Form_page_accueil() : this(Form_selection.ServeurSelection)
        {
        }

        internal Form_page_accueil(string serverName)
        {
            if (string.IsNullOrWhiteSpace(serverName))
                throw new ArgumentException(AppLanguage.Text("No server was selected.", "Aucun serveur sélectionné."), nameof(serverName));
            Nom = serverName;
            string directory = "/home/" + Form_connection.Nom_serveur + "/VosServeurs/" + Nom;
            serverSession = new RemoteServerSession(directory);
            terminal_linux.ConfigureServer(serverSession, directory, Nom);
            InitializeComponent();
            UiTheme.Apply(this);
            btn_server_console.Click += (sender, e) => ShowRemoteTerminal();
            serverStatusLabel.Name = "lbl_server_status";
            serverStatusLabel.Location = new Point(660, 12);
            serverStatusLabel.Size = new Size(240, 32);
            serverStatusLabel.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            serverStatusLabel.Font = new Font("Segoe UI", 14F, FontStyle.Bold);
            serverStatusLabel.TextAlign = ContentAlignment.MiddleRight;
            Controls.Add(serverStatusLabel);
            DisplayServerStatus("UNKNOWN");
            pluginAvailabilityLabel.AutoSize = false;
            pluginAvailabilityLabel.AutoEllipsis = true;
            pluginAvailabilityLabel.Location = new Point(btn_update_modpack.Left, btn_update_modpack.Bottom + 8);
            pluginAvailabilityLabel.Size = new Size(btn_update_modpack.Width, 90);
            pluginAvailabilityLabel.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            pluginAvailabilityLabel.ForeColor = ForeColor;
            pluginAvailabilityLabel.Text = AppLanguage.Text("Checking server type...", "Vérification du type de serveur...");
            Controls.Add(pluginAvailabilityLabel);
            pluginAvailabilityLabel.BringToFront();
            btn_plugins.Enabled = false;
            antiCheat = AntiCheatMonitor.Attach(this, new AntiCheatEndpoint(directory), lst_connected_players, lst_offline_players);
            InitializeAdvancedPage();
            BuildDashboardLayout();
            string profileDescription = ProfileSession.Describe();
            if (profileDescription != null) Text += " [" + profileDescription + "]";
            tmr_console.Interval = 3000;
            tmr_console.Tick += Tmr_console_Tick;
            playerHistoryTimer.Tick += async (sender, e) => await CollectPlayerHistoryAsync();
            Shown += async (sender, e) => await CollectPlayerHistoryAsync();
            FormClosing += (sender, e) =>
            {
                if (tmuxInstallationInProgress && e.CloseReason == CloseReason.UserClosing)
                {
                    e.Cancel = true;
                    MessageBox.Show(this, AppLanguage.Text("Wait until tmux installation finishes before closing ServerHome.", "Attendez la fin de l’installation de tmux avant de fermer ServerHome."), AppLanguage.Text("Install tmux", "Installer tmux"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                else if (worldDownloadInProgress && e.CloseReason == CloseReason.UserClosing)
                {
                    e.Cancel = true;
                    MessageBox.Show(this, AppLanguage.Text("Wait until the world download finishes before closing this window.", "Attendez la fin du téléchargement du monde avant de fermer cette fenêtre."), AppLanguage.Text("Download world", "Télécharger le monde"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            };
            FormClosed += Form_page_accueil_FormClosed;
            VisibleChanged += Form_page_accueil_VisibleChanged;
            Form_connection.RegisterShutdownOnClose(this);
        }


        private void InitializeAdvancedPage()
        {
            var advancedPage = new Panel { Dock = DockStyle.Fill, Visible = false, AutoScroll = true };
            var title = new PageHeader(AppLanguage.Text("Advanced server configuration", "Configuration avancée du serveur"), AppLanguage.Text("Tools for this server, grouped by topic.", "Les outils de ce serveur, classés par thème.")) { Location = new Point(24, 14) };
            var back = new Button { Text = AppLanguage.Text("Back", "Retour"), Name = "btn_retour", Location = new Point(751, 20), Size = new Size(145, 32) };
            var open = new Button { Text = AppLanguage.Text("Advanced options", "Options avancées"), Name = "btn_advanced", Location = new Point(754, 56), Size = new Size(145, 32) };
            advancedOpenButton = open;
            var serverCard = new SectionCard(AppLanguage.Text("Server", "Serveur"));
            var performanceCard = new SectionCard(AppLanguage.Text("Performance and diagnosis", "Performances et diagnostic"));
            var accessCard = new SectionCard(AppLanguage.Text("Backups, automation and access", "Sauvegardes, automatisation et accès"));
            var cards = new TableLayoutPanel { Dock = DockStyle.Top, Height = 310, ColumnCount = 5, RowCount = 1 };
            cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F / 3F));
            cards.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 16F));
            cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F / 3F));
            cards.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 16F));
            cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F / 3F));
            cards.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            foreach (SectionCard card in new[] { serverCard, performanceCard, accessCard }) { card.Dock = DockStyle.Fill; card.Margin = new Padding(0); }
            cards.Controls.Add(serverCard, 0, 0);
            cards.Controls.Add(performanceCard, 2, 0);
            cards.Controls.Add(accessCard, 4, 0);
            advancedPage.Padding = new Padding(24, 72, 24, 16);
            advancedPage.Resize += (sender, e) => back.Left = Math.Max(24, advancedPage.ClientSize.Width - back.Width - 24);
            pluginAvailabilityLabel.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            pluginAvailabilityLabel.Dock = DockStyle.Top;
            pluginAvailabilityLabel.Height = 44;
            pluginAvailabilityLabel.Padding = new Padding(0, 12, 0, 0);
            advancedPage.Controls.Add(pluginAvailabilityLabel);
            advancedPage.Controls.Add(cards);
            var scheduledRestart = new Button { Text = AppLanguage.Text("Automatic restart", "Redémarrage automatique") };
            scheduledRestart.Click += (sender, e) =>
            {
                string directory = "/home/" + Form_connection.Nom_serveur + "/VosServeurs/" + Nom;
                try
                {
                    using (var dialog = new ScheduledRestartDialog(directory)) dialog.ShowDialog(this);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, AppLanguage.Text("Could not open automatic restart: ", "Impossible d’ouvrir le redémarrage automatique : ") + ex.Message, AppLanguage.Text("Automatic restart", "Redémarrage automatique"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            };
            var serverBackups = new Button { Text = AppLanguage.Text("Server backups", "Sauvegardes du serveur") };
            serverBackups.Click += (sender, e) =>
            {
                string directory = "/home/" + Form_connection.Nom_serveur + "/VosServeurs/" + Nom;
                try
                {
                    using (var dialog = new ServerBackupDialog(directory, Nom)) dialog.ShowDialog(this);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, AppLanguage.Text("Could not open server backups: ", "Impossible d’ouvrir les sauvegardes du serveur : ") + ex.Message, AppLanguage.Text("Server backups", "Sauvegardes du serveur"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            };
            var folia = new Button { Text = AppLanguage.Text("Multi-core (Folia)", "Multicœur (Folia)") };
            folia.Click += (sender, e) =>
            {
                string directory = "/home/" + Form_connection.Nom_serveur + "/VosServeurs/" + Nom;
                try
                {
                    using (var dialog = new FoliaDialog(directory, Nom)) dialog.ShowDialog(this);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, AppLanguage.Text("Could not open Folia: ", "Impossible d’ouvrir Folia : ") + ex.Message, AppLanguage.Text("Multi-core (Folia)", "Multicœur (Folia)"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            };
            var crashDiagnosis = new Button { Text = AppLanguage.Text("Crash diagnosis", "Diagnostic des plantages") };
            crashDiagnosis.Click += (sender, e) =>
            {
                string directory = "/home/" + Form_connection.Nom_serveur + "/VosServeurs/" + Nom;
                try
                {
                    using (var dialog = new CrashDiagnosticsDialog(directory, lastServerState == "STOPPED")) dialog.ShowDialog(this);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, AppLanguage.Text("Could not open the crash diagnosis: ", "Impossible d’ouvrir le diagnostic : ") + ex.Message, AppLanguage.Text("Crash diagnosis", "Diagnostic des plantages"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            };
            var bedrock = new Button { Text = AppLanguage.Text("Bedrock crossplay", "Jeu Bedrock (crossplay)") };
            bedrock.Click += (sender, e) =>
            {
                string directory = "/home/" + Form_connection.Nom_serveur + "/VosServeurs/" + Nom;
                try
                {
                    using (var dialog = new BedrockDialog(directory, Nom)) dialog.ShowDialog(this);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, AppLanguage.Text("Could not open Bedrock crossplay: ", "Impossible d’ouvrir le jeu Bedrock : ") + ex.Message, AppLanguage.Text("Bedrock crossplay", "Jeu Bedrock (crossplay)"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            };
            ProfileSession.Restrict(bedrock, ProfilePermission.InstallSoftware);
            var publicAccess = new Button { Text = AppLanguage.Text("Public access", "Accès public") };
            publicAccess.Click += (sender, e) =>
            {
                string directory = "/home/" + Form_connection.Nom_serveur + "/VosServeurs/" + Nom;
                try
                {
                    using (var dialog = new PublicAccessDialog(directory, Nom)) dialog.ShowDialog(this);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, AppLanguage.Text("Could not open public access: ", "Impossible d’ouvrir l’accès public : ") + ex.Message, AppLanguage.Text("Public access", "Accès public"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            };
            ProfileSession.Restrict(publicAccess, ProfilePermission.ServerSettings);
            var scheduledTasks = new Button { Text = AppLanguage.Text("Scheduled tasks", "Tâches planifiées") };
            scheduledTasks.Click += (sender, e) =>
            {
                string directory = "/home/" + Form_connection.Nom_serveur + "/VosServeurs/" + Nom;
                try
                {
                    if (HostMode.IsLocal) throw new InvalidOperationException(AppLanguage.Text("Scheduled tasks are only available when connected to an Ubuntu server.", "Les tâches planifiées ne sont disponibles que connecté à un serveur Ubuntu."));
                    using (var dialog = new ScheduledTasksDialog(directory, Nom)) dialog.ShowDialog(this);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, ex.Message, AppLanguage.Text("Scheduled tasks", "Tâches planifiées"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            };
            ProfileSession.Restrict(scheduledTasks, ProfilePermission.ServerSettings);
            var performance = new Button { Text = AppLanguage.Text("Performance history", "Historique des performances") };
            performance.Click += (sender, e) =>
            {
                try { using (var dialog = new PerformanceHistoryDialog(PerformanceIdentity(), Nom)) dialog.ShowDialog(this); }
                catch (Exception ex) { MessageBox.Show(this, ex.Message, AppLanguage.Text("Performance history", "Historique des performances"), MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            };
            var configEditor = new Button { Text = AppLanguage.Text("Config files", "Fichiers de config") };
            configEditor.Click += (sender, e) =>
            {
                string directory = "/home/" + Form_connection.Nom_serveur + "/VosServeurs/" + Nom;
                try
                {
                    using (var dialog = new ConfigEditorDialog(directory, Nom, lastServerState == "STOPPED")) dialog.ShowDialog(this);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, ex.Message, AppLanguage.Text("Config files", "Fichiers de config"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            };
            ProfileSession.Restrict(configEditor, ProfilePermission.ServerSettings);
            var serverIcon = new Button { Text = AppLanguage.Text("Server icon", "Logo du serveur"), AllowDrop = true };
            Action<string> openServerIcon = file =>
            {
                try { using (var dialog = new ServerIconDialog(Nom, file)) dialog.ShowDialog(this); }
                catch (Exception ex) when (ex is ArgumentException || ex is IOException) { MessageBox.Show(this, ex.Message, AppLanguage.Text("Server icon", "Logo du serveur"), MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            };
            serverIcon.Click += (sender, e) => openServerIcon(null);
            serverIcon.DragEnter += (sender, e) => e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            serverIcon.DragDrop += (sender, e) => { var files = e.Data.GetData(DataFormats.FileDrop) as string[]; if (files != null && files.Length > 0) openServerIcon(files[0]); };
            ProfileSession.Restrict(serverIcon, ProfilePermission.ServerSettings);
            serverCard.AddButton(btn_plugins);
            serverCard.AddButton(btn_update_modpack);
            serverCard.AddButton(configEditor);
            serverCard.AddButton(serverIcon);
            var repair = new Button { Text = AppLanguage.Text("Repair the server", "Réparer le serveur") };
            repair.Click += async (sender, e) => await RepairServerAsync();
            ProfileSession.Restrict(repair, ProfilePermission.InstallSoftware);
            serverCard.AddButton(bedrock);
            serverCard.AddButton(repair);
            performanceCard.AddButton(folia);
            performanceCard.AddButton(performance);
            performanceCard.AddButton(crashDiagnosis);
            accessCard.AddButton(serverBackups);
            accessCard.AddButton(scheduledRestart);
            accessCard.AddButton(scheduledTasks);
            accessCard.AddButton(publicAccess);
            ProfileSession.Restrict(btn_plugins, ProfilePermission.InstallSoftware);
            ProfileSession.Restrict(btn_update_modpack, ProfilePermission.InstallSoftware);
            ProfileSession.Restrict(scheduledRestart, ProfilePermission.ServerSettings);
            ProfileSession.Restrict(serverBackups, ProfilePermission.Backups);
            ProfileSession.Restrict(folia, ProfilePermission.ServerSettings);
            ProfileSession.Restrict(crashDiagnosis, ProfilePermission.InstallSoftware);
            advancedPage.Controls.Add(title);
            advancedPage.Controls.Add(back);
            Controls.Add(advancedPage);
            Controls.Add(open);
            open.Click += (sender, e) => { advancedPage.Visible = true; advancedPage.BringToFront(); };
            back.Click += (sender, e) => advancedPage.Visible = false;
            InitializeAdminPage();
            UiTheme.Apply(this);
        }

        private int Px(int value)
        {
            return (int)Math.Round(value * CurrentAutoScaleDimensions.Height / 13F);
        }

        private static TableLayoutPanel NewTable(int columns, int rows)
        {
            return new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = columns, RowCount = rows, Margin = Padding.Empty, Padding = Padding.Empty };
        }

        private static void Place(TableLayoutPanel table, Control control, int column, int row, Padding margin, int columnSpan = 1)
        {
            control.Anchor = AnchorStyles.None;
            control.Dock = DockStyle.Fill;
            control.Margin = margin;
            table.Controls.Add(control, column, row);
            if (columnSpan > 1) table.SetColumnSpan(control, columnSpan);
        }

        // Range les contrôles du tableau de bord dans des cartes qui suivent la taille de la fenêtre.
        private void BuildDashboardLayout()
        {
            var dashboard = new Panel { Dock = DockStyle.Fill, Padding = new Padding(Px(16), Px(10), Px(16), Px(14)) };
            var root = NewTable(1, 2);
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, Px(60)));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));

            var header = NewTable(3, 1);
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Px(96)));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Px(330)));
            header.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            Place(header, btn_selection_retour, 0, 0, new Padding(0, Px(10), Px(8), Px(10)));
            var names = NewTable(1, 2);
            names.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            names.RowStyles.Add(new RowStyle(SizeType.Percent, 58F));
            names.RowStyles.Add(new RowStyle(SizeType.Percent, 42F));
            lbl_nom.AutoSize = false;
            lbl_nom.TextAlign = ContentAlignment.BottomLeft;
            serverStatusLabel.AutoSize = false;
            serverStatusLabel.TextAlign = ContentAlignment.TopLeft;
            Place(names, lbl_nom, 0, 0, Padding.Empty);
            Place(names, serverStatusLabel, 0, 1, Padding.Empty);
            header.Controls.Add(names, 1, 0);
            names.Dock = DockStyle.Fill;
            var links = NewTable(2, 1);
            links.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
            links.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
            links.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            Place(links, advancedOpenButton, 0, 0, new Padding(0, Px(10), Px(6), Px(10)));
            Place(links, adminOpenButton, 1, 0, new Padding(Px(6), Px(10), 0, Px(10)));
            header.Controls.Add(links, 2, 0);
            root.Controls.Add(header, 0, 0);

            var body = NewTable(3, 1);
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38F));
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Px(16)));
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 62F));
            body.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

            var playersCard = new CardPanel(AppLanguage.Text("Players", "Joueurs")) { Dock = DockStyle.Fill, Margin = Padding.Empty };
            var players = NewTable(2, 3);
            players.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
            players.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
            players.RowStyles.Add(new RowStyle(SizeType.Absolute, Px(26)));
            players.RowStyles.Add(new RowStyle(SizeType.Absolute, Px(24)));
            players.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            lbl_player.AutoSize = false;
            lbl_player.AutoEllipsis = true;
            lbl_player.TextAlign = ContentAlignment.MiddleLeft;
            lbl_connected_players.AutoSize = false;
            lbl_connected_players.AutoEllipsis = true;
            lbl_connected_players.TextAlign = ContentAlignment.MiddleLeft;
            lbl_offline_players.AutoSize = false;
            lbl_offline_players.AutoEllipsis = true;
            lbl_offline_players.TextAlign = ContentAlignment.MiddleLeft;
            Place(players, lbl_player, 0, 0, Padding.Empty, 2);
            Place(players, lbl_connected_players, 0, 1, new Padding(0, 0, Px(4), 0));
            Place(players, lbl_offline_players, 1, 1, new Padding(Px(4), 0, 0, 0));
            Place(players, lst_connected_players, 0, 2, new Padding(0, 0, Px(4), 0));
            Place(players, lst_offline_players, 1, 2, new Padding(Px(4), 0, 0, 0));
            playersCard.Controls.Add(players);
            body.Controls.Add(playersCard, 0, 0);

            var right = NewTable(1, 3);
            right.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            right.RowStyles.Add(new RowStyle(SizeType.Absolute, Px(150)));
            right.RowStyles.Add(new RowStyle(SizeType.Absolute, Px(16)));
            right.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

            var controlCard = new CardPanel(AppLanguage.Text("Server control", "Contrôle du serveur")) { Dock = DockStyle.Fill, Margin = Padding.Empty };
            var buttons = NewTable(3, 2);
            for (int i = 0; i < 3; i++) buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F / 3F));
            buttons.RowStyles.Add(new RowStyle(SizeType.Percent, 50F));
            buttons.RowStyles.Add(new RowStyle(SizeType.Percent, 50F));
            var gap = new Padding(Px(3));
            Place(buttons, btn_start, 0, 0, gap);
            Place(buttons, btn_redemarrage, 1, 0, gap);
            Place(buttons, btn_stop, 2, 0, gap);
            Place(buttons, btn_kill, 0, 1, gap);
            Place(buttons, btn_server_console, 1, 1, gap, 2);
            btn_start.Tag = UiTheme.InstallationAction;
            controlCard.Controls.Add(buttons);
            right.Controls.Add(controlCard, 0, 0);

            var resourcesCard = new CardPanel(AppLanguage.Text("System resources", "Ressources du système")) { Dock = DockStyle.Fill, Margin = Padding.Empty };
            var resources = NewTable(1, 5);
            resources.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            resources.RowStyles.Add(new RowStyle(SizeType.Absolute, Px(22)));
            resources.RowStyles.Add(new RowStyle(SizeType.Absolute, Px(22)));
            resources.RowStyles.Add(new RowStyle(SizeType.Absolute, Px(24)));
            resources.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            resources.RowStyles.Add(new RowStyle(SizeType.Absolute, Px(22)));
            lbl_monitor_title.Visible = false;
            foreach (Label label in new[] { lbl_memory_usage, lbl_cpu_title, lbl_monitor_status })
            {
                label.AutoSize = false;
                label.AutoEllipsis = true;
                label.TextAlign = ContentAlignment.MiddleLeft;
            }
            prg_memory_usage.Height = Px(14);
            Place(resources, lbl_memory_usage, 0, 0, Padding.Empty);
            Place(resources, prg_memory_usage, 0, 1, new Padding(0, Px(4), 0, Px(4)));
            Place(resources, lbl_cpu_title, 0, 2, Padding.Empty);
            flp_cpu_cores.AutoScroll = true;
            Place(resources, flp_cpu_cores, 0, 3, Padding.Empty);
            Place(resources, lbl_monitor_status, 0, 4, Padding.Empty);
            resourcesCard.Controls.Add(resources);
            right.Controls.Add(resourcesCard, 0, 2);
            body.Controls.Add(right, 2, 0);

            root.Controls.Add(body, 0, 1);
            dashboard.Controls.Add(root);
            Controls.Add(dashboard);
            dashboard.SendToBack();
            ClientSize = new Size(ClientSize.Width, ClientSize.Height + Px(50));
            flp_cpu_cores.SizeChanged += (sender, e) =>
            {
                foreach (Control row in flp_cpu_cores.Controls)
                    row.Width = Math.Max(Px(200), flp_cpu_cores.ClientSize.Width - Px(4));
            };
            UiTheme.Apply(this);
            StyleDashboard();
        }

        // À appeler après UiTheme.Apply, qui impose police et fond à tous les libellés et listes.
        private void StyleDashboard()
        {
            var muted = Color.FromArgb(150, 162, 182);
            lbl_nom.Font = new Font("Segoe UI Semibold", 15F, FontStyle.Regular);
            serverStatusLabel.Font = new Font("Segoe UI", 10.5F, FontStyle.Bold);
            lbl_player.ForeColor = muted;
            lbl_cpu_title.ForeColor = muted;
            lbl_monitor_status.ForeColor = muted;
            foreach (Label label in new[] { lbl_connected_players, lbl_offline_players })
            {
                label.Font = new Font("Segoe UI Semibold", 9F, FontStyle.Regular);
                label.ForeColor = Color.FromArgb(110, 168, 255);
            }
            foreach (ListBox list in new[] { lst_connected_players, lst_offline_players })
            {
                list.BackColor = Color.FromArgb(27, 34, 47);
                list.BorderStyle = BorderStyle.None;
            }
        }

        private void OpenCommandDashboard()
        {
            string directory = "/home/" + Form_connection.Nom_serveur + "/VosServeurs/" + Nom;
            string identity = "ubuntu|" + Form_connection.IP + "|" + Form_connection.Nom_serveur + "|" + directory;
            try
            {
                using (var dashboard = new CommandDashboard(identity, directory)) dashboard.ShowDialog(this);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, AppLanguage.Text("Could not open commands: ", "Impossible d’ouvrir les commandes : ") + ex.Message, AppLanguage.Text("Commands", "Commandes"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void InitializeAdminPage()
        {
            var page = new Panel { Dock = DockStyle.Fill, Visible = false, Padding = new Padding(24, 72, 24, 16) };
            var title = new PageHeader(AppLanguage.Text("Server administration", "Administration du serveur"), AppLanguage.Text("History, players, settings and data of this server.", "Historique, joueurs, réglages et données de ce serveur.")) { Location = new Point(24, 14) };
            var back = new Button { Text = AppLanguage.Text("Back", "Retour"), Name = "btn_retour", Location = new Point(751, 20), Size = new Size(145, 32) };
            page.Resize += (sender, e) => back.Left = Math.Max(24, page.ClientSize.Width - back.Width - 24);
            var open = new Button { Text = "Admin", Name = "btn_admin", Location = new Point(754, 100), Size = new Size(145, 32) };
            adminOpenButton = open;
            var tips = new ToolTip();
            var storage = new Button { Text = AppLanguage.Text("History storage", "Stockage de l’historique") };
            tips.SetToolTip(storage, AppLanguage.Text("History limits and retention", "Limite de stockage de l’historique"));
            var players = new Button { Text = AppLanguage.Text("Player information", "Informations des joueurs") };
            tips.SetToolTip(players, AppLanguage.Text("Statistics and player history", "Statistiques et historique des joueurs"));
            btn_server_settings.Text = AppLanguage.Text("Server settings / RAM", "Paramètres serveur / RAM");
            tips.SetToolTip(btn_server_settings, AppLanguage.Text("RAM and server.properties", "RAM et propriétés du serveur"));
            var commands = new Button { Text = AppLanguage.Text("Commands and mods", "Commandes et mods") };
            var world = new Button { Text = AppLanguage.Text("Download world", "Télécharger le monde") };
            tips.SetToolTip(world, AppLanguage.Text("Stop the server before downloading the world. Other plugin worlds are not included.", "Arrêtez le serveur avant de télécharger le monde. Les autres mondes de plugins ne sont pas inclus."));
            var extensions = new Button { Text = AppLanguage.Text("Recommended extensions", "Extensions recommandées") };
            var antiCheatButton = new Button { Text = AppLanguage.Text("Anti-cheat / manual review", "Anti-cheat / revue manuelle"), Enabled = antiCheat != null };
            antiCheatButton.Click += (sender, e) => { using (var dialog = new AntiCheatDialog(antiCheat)) dialog.ShowDialog(this); };
            var moderation = new Button { Text = AppLanguage.Text("Bans and kicks", "Bans et kicks") };
            moderation.Click += (sender, e) => { using (var dialog = new ModerationHistoryDialog("/home/" + Form_connection.Nom_serveur + "/VosServeurs/" + Nom)) dialog.ShowDialog(this); };
            storage.Click += (sender, e) =>
            {
                try { using (var dialog = new AdminStorageDialog("/home/" + Form_connection.Nom_serveur + "/VosServeurs/" + Nom)) dialog.ShowDialog(this); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidDataException)
                {
                    MessageBox.Show(this, AppLanguage.Text("Could not load storage settings: ", "Impossible de charger les paramètres de stockage : ") + ex.Message, AppLanguage.Text("History storage", "Stockage de l’historique"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            };
            players.Click += (sender, e) => { using (var dialog = new PlayerInformationDialog("/home/" + Form_connection.Nom_serveur + "/VosServeurs/" + Nom) { IsPlayerConnected = name => connectedPlayers.Contains(name) }) dialog.ShowDialog(this); };
            commands.Click += (sender, e) => OpenCommandDashboard();
            world.Click += async (sender, e) => await DownloadWorldAsync(world);
            extensions.Click += (sender, e) => { using (var dialog = new SetupExtensionsDialog("/home/" + Form_connection.Nom_serveur + "/VosServeurs/" + Nom)) dialog.ShowDialog(this); };
            back.Click += (sender, e) => page.Visible = false;
            open.Click += (sender, e) => { page.Visible = true; page.BringToFront(); };
            btn_server_settings.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            btn_download_logs.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            var historyCard = new SectionCard(AppLanguage.Text("History and players", "Historique et joueurs"));
            var settingsCard = new SectionCard(AppLanguage.Text("Server", "Serveur"));
            var dataCard = new SectionCard(AppLanguage.Text("Data and logs", "Données et journaux"));
            var cards = new TableLayoutPanel { Dock = DockStyle.Top, Height = 232, ColumnCount = 5, RowCount = 1 };
            cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F / 3F));
            cards.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 16F));
            cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F / 3F));
            cards.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 16F));
            cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F / 3F));
            cards.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            foreach (SectionCard card in new[] { historyCard, settingsCard, dataCard }) { card.Dock = DockStyle.Fill; card.Margin = new Padding(0); }
            cards.Controls.Add(historyCard, 0, 0);
            cards.Controls.Add(settingsCard, 2, 0);
            cards.Controls.Add(dataCard, 4, 0);
            historyCard.AddButton(storage);
            historyCard.AddButton(players);
            historyCard.AddButton(moderation);
            historyCard.AddButton(antiCheatButton);
            settingsCard.AddButton(btn_server_settings);
            settingsCard.AddButton(commands);
            settingsCard.AddButton(extensions);
            dataCard.AddButton(btn_download_logs);
            dataCard.AddButton(world);
            page.Controls.Add(cards);
            page.Controls.Add(title); page.Controls.Add(back);
            ProfileSession.Restrict(storage, ProfilePermission.ServerSettings);
            ProfileSession.Restrict(btn_server_settings, ProfilePermission.ServerSettings);
            ProfileSession.Restrict(commands, ProfilePermission.InstallSoftware);
            ProfileSession.Restrict(world, ProfilePermission.DownloadWorld);
            ProfileSession.Restrict(extensions, ProfilePermission.InstallSoftware);
            Controls.Add(page); Controls.Add(open);
        }

        private Form_Terminal_Linux terminal_linux = new Form_Terminal_Linux();

        // Affiche et active la fenêtre du terminal distant.
        private void ShowRemoteTerminal()
        {
            if (!terminal_linux.Visible) terminal_linux.Show(this);
            terminal_linux.BringToFront();
        }

        // Revient à la liste des serveurs et masque le terminal dédié.
        private void Btn_selection_retour_Click(object sender, EventArgs e)
        {
            if (serverActionInProgress)
            {
                MessageBox.Show(this, AppLanguage.Text("Wait for the current server operation to finish before leaving this page.", "Attendez la fin de l’opération en cours avant de quitter cette page."), AppLanguage.Text("Server control", "Contrôle du serveur"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            Form_connection.SendCommand("cd -- " + QuoteShellArgument("/home/" + Form_connection.Nom_serveur + "/VosServeurs"), null, false);
            btn_selection_retour.ForeColor = Color.White;
            Form_selection selection = new Form_selection();
            this.Hide();
            selection.Show();
            terminal_linux.StopServerMonitoring();
            terminal_linux.Hide();

        }

        // Affiche le serveur actif et relaie la sortie SSH.
        private async void Form_page_accueil_Load(object sender, EventArgs e)
        {
            lbl_nom.Text = AppLanguage.Text("Server: ", "Serveur : ") + Nom;
            ShowRemoteTerminal();
            serverActionInProgress = true;
            try
            {
                await EnsureTmuxAsync();
                if (IsDisposed || Disposing || monitorShutdownRequested || !Visible) return;
                string state = await Task.Run(() => serverSession.Status());
                if (IsDisposed || Disposing || monitorShutdownRequested || !Visible) return;
                terminal_linux.UpdateServerState(state);
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !Disposing && Visible)
                {
                    Form_connection.LogToFile("Could not check server status when opening the page: " + ex.Message);
                    terminal_linux.UpdateServerState("UNKNOWN");
                    terminal_linux.AppendMessage(AppLanguage.Text("[ServerHome] Server status unavailable: ", "[ServerHome] État du serveur indisponible : ") + ex.Message);
                }
            }
            finally { serverActionInProgress = false; }
            await LoadKnownPlayersAsync();
            if (IsDisposed || monitorShutdownRequested || !Visible)
                return;

            tmr_console.Start();
            Tmr_console_Tick(this, EventArgs.Empty);
     




        }

        private async Task<bool> EnsureTmuxAsync()
        {
            try
            {
                bool installed = await Task.Run(() => serverSession.IsTmuxInstalled());
                if (IsDisposed || Disposing || !Visible) return false;
                if (installed) return true;
                terminal_linux.AppendMessage(AppLanguage.Text("[ServerHome] Installing required tmux package on Ubuntu using sudo. Please wait...", "[ServerHome] Installation du paquet tmux requis sur Ubuntu avec sudo. Veuillez patienter..."));
                tmuxInstallationInProgress = true;
                try { await Task.Run(() => serverSession.InstallTmux()); }
                finally { tmuxInstallationInProgress = false; }
                if (IsDisposed || Disposing || !Visible) return false;
                nextServerStatusRefreshUtc = DateTime.MinValue;
                terminal_linux.AppendMessage(AppLanguage.Text("[ServerHome] tmux installed. Persistent server sessions are available.", "[ServerHome] tmux est installé. Les sessions serveur persistantes sont disponibles."));
                return true;
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !Disposing && Visible)
                    MessageBox.Show(this, AppLanguage.Text("Could not check or install tmux: ", "Impossible de vérifier ou d’installer tmux : ") + ex.Message + AppLanguage.Text("\n\nCheck the SSH connection, internet access and sudo permission. If your sudo password differs from your SSH password, install tmux manually with sudo apt install tmux.", "\n\nVérifiez la connexion SSH, l’accès Internet et les droits sudo. Si votre mot de passe sudo diffère du mot de passe SSH, installez tmux manuellement avec sudo apt install tmux."), AppLanguage.Text("Install tmux", "Installer tmux"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
        }

        private static string QuoteShellArgument(string value)
        {
            return "'" + value.Replace("'", "'\\''") + "'";
        }

        private async Task LoadKnownPlayersAsync()
        {
            if (playerRefreshInProgress || monitorShutdownRequested || IsDisposed)
                return;

            playerRefreshInProgress = true;
            try
            {
                var connectionInfo = new ConnectionInfo(
                    Form_connection.IP,
                    Form_connection.Nom_serveur,
                    new PasswordAuthenticationMethod(Form_connection.Nom_serveur, Form_connection.MotDePasseGlobal));
                string remoteDirectory = "/home/" + Form_connection.Nom_serveur + "/VosServeurs/" + Nom;
                PlayerSnapshot snapshot = await Task.Run(() => ReadPlayerSnapshot(connectionInfo, remoteDirectory));
                if (IsDisposed || monitorShutdownRequested)
                    return;

                knownPlayers.Clear();
                knownPlayers.UnionWith(snapshot.KnownPlayers);
                antiCheat?.SetKnownPlayers(snapshot.UuidsByName);

                playerDeathCounts.Clear();
                foreach (var death in snapshot.DeathCounts)
                    playerDeathCounts[death.Key] = death.Value;

                connectedPlayers.Clear();
                if (snapshot.HasLatestLog)
                    connectedPlayers.UnionWith(snapshot.ConnectedPlayers);

                RefreshPlayerLists();
            }
            catch (Exception ex)
            {
                if (!IsDisposed && Visible)
                {
                    lbl_player.Text = AppLanguage.Text("Players unavailable: ", "Joueurs indisponibles : ") + ex.Message;
                    terminal_linux.AppendMessage(AppLanguage.Text("[Warning] Could not load player data: ", "[Attention] Impossible de charger les données des joueurs : ") + ex.Message);
                }
            }
            finally
            {
                nextPlayerRefreshUtc = DateTime.UtcNow.AddSeconds(10);
                playerRefreshInProgress = false;
            }
        }

        private static PlayerSnapshot ReadPlayerSnapshot(ConnectionInfo connectionInfo, string remoteDirectory)
        {
            var snapshot = new PlayerSnapshot();
            string serverDirectory = remoteDirectory.TrimEnd('/');
            string userCachePath = serverDirectory + "/usercache.json";
            string latestLogPath = serverDirectory + "/logs/latest.log";
            var playerNamesByUuid = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            using (var lease = SshHub.Sftp(connectionInfo, 15))
            {
                var sftp = lease.Client;
                string statsDirectory = serverDirectory + "/" + PlayerInformationDialog.ReadWorldName(sftp, serverDirectory) + "/stats";

                if (sftp.Exists(userCachePath))
                {
                    using (var contents = new MemoryStream())
                    {
                        sftp.DownloadFile(userCachePath, contents);
                        string json = Encoding.UTF8.GetString(contents.ToArray());
                        foreach (Match entryMatch in PlayerCacheEntryPattern.Matches(json))
                        {
                            Match uuidMatch = PlayerUuidPattern.Match(entryMatch.Value);
                            Match nameMatch = PlayerNamePattern.Match(entryMatch.Value);
                            if (uuidMatch.Success && nameMatch.Success && Guid.TryParse(uuidMatch.Groups["uuid"].Value, out Guid playerId))
                            {
                                string playerName = nameMatch.Groups["name"].Value;
                                playerNamesByUuid[playerId.ToString("D")] = playerName;
                                snapshot.UuidsByName[playerName] = playerId.ToString("D");
                                snapshot.KnownPlayers.Add(playerName);
                            }
                        }
                    }
                }

                if (sftp.Exists(statsDirectory))
                {
                    foreach (var entry in sftp.ListDirectory(statsDirectory))
                    {
                        if (entry.IsDirectory || !entry.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                            || !Guid.TryParse(Path.GetFileNameWithoutExtension(entry.Name), out Guid playerId)
                            || !playerNamesByUuid.TryGetValue(playerId.ToString("D"), out string playerName))
                            continue;

                        using (var contents = new MemoryStream())
                        {
                            sftp.DownloadFile(entry.FullName, contents);
                            string json = Encoding.UTF8.GetString(contents.ToArray());
                            Match customStats = PlayerDeathStatisticPattern.Match(json);
                            Match deathCount = customStats.Success ? DeathCountPattern.Match(customStats.Groups["stats"].Value) : Match.Empty;
                            int deaths = deathCount.Success && int.TryParse(deathCount.Groups["count"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int count)
                                ? count
                                : 0;
                            snapshot.KnownPlayers.Add(playerName);
                            snapshot.DeathCounts[playerName] = deaths;
                        }
                    }
                }

                if (sftp.Exists(latestLogPath))
                {
                    snapshot.HasLatestLog = true;
                    using (var contents = new MemoryStream())
                    {
                        sftp.DownloadFile(latestLogPath, contents);
                        contents.Position = 0;
                        using (var reader = new StreamReader(contents, Encoding.UTF8))
                        {
                            string line;
                            while ((line = reader.ReadLine()) != null)
                                ApplyPlayerEvent(line, snapshot.KnownPlayers, snapshot.ConnectedPlayers);
                        }
                    }
                }
            }

            return snapshot;
        }

        private static bool ApplyPlayerEvent(string line, HashSet<string> knownPlayers, HashSet<string> connectedPlayers)
        {
            if (ServerLifecyclePattern.IsMatch(line))
            {
                connectedPlayers.Clear();
                return true;
            }

            Match listMatch = PlayerListPattern.Match(line);
            if (listMatch.Success)
            {
                connectedPlayers.Clear();
                foreach (Match playerMatch in Regex.Matches(listMatch.Groups["names"].Value, @"[A-Za-z0-9_]{1,16}"))
                {
                    string player = playerMatch.Value;
                    knownPlayers.Add(player);
                    connectedPlayers.Add(player);
                }
                return true;
            }

            Match joinedMatch = PlayerJoinedPattern.Match(line);
            if (joinedMatch.Success)
            {
                string player = joinedMatch.Groups["name"].Value;
                knownPlayers.Add(player);
                connectedPlayers.Add(player);
                return true;
            }

            Match leftMatch = PlayerLeftPattern.Match(line);
            if (leftMatch.Success)
            {
                connectedPlayers.Remove(leftMatch.Groups["name"].Value);
                return true;
            }

            return false;
        }

        private void RefreshPlayerLists()
        {
            lst_connected_players.BeginUpdate();
            lst_offline_players.BeginUpdate();
            try
            {
                lst_connected_players.Items.Clear();
                lst_offline_players.Items.Clear();

                foreach (string player in connectedPlayers
                    .OrderByDescending(GetPlayerDeathCount)
                    .ThenBy(name => name, StringComparer.OrdinalIgnoreCase))
                    lst_connected_players.Items.Add(FormatPlayerDeathCount(player));

                foreach (string player in knownPlayers.Except(connectedPlayers, StringComparer.OrdinalIgnoreCase)
                    .OrderByDescending(GetPlayerDeathCount)
                    .ThenBy(name => name, StringComparer.OrdinalIgnoreCase))
                    lst_offline_players.Items.Add(FormatPlayerDeathCount(player));

                lbl_player.Text = AppLanguage.Text("Players (", "Joueurs (") + connectedPlayers.Count + AppLanguage.Text(" connected / ", " connectés / ") + knownPlayers.Count + AppLanguage.Text(" known; from log)", " connus ; d’après le journal)");
            }
            finally
            {
                lst_connected_players.EndUpdate();
                lst_offline_players.EndUpdate();
            }
        }

        private int GetPlayerDeathCount(string player)
        {
            return playerDeathCounts.TryGetValue(player, out int count) ? count : 0;
        }

        private string FormatPlayerDeathCount(string player)
        {
            int deaths = GetPlayerDeathCount(player);
            return player + " (" + deaths.ToString(CultureInfo.InvariantCulture) + AppLanguage.Text(" deaths)", " morts)");
        }

        private async void Tmr_console_Tick(object sender, EventArgs e)
        {
            if (monitorShutdownRequested || !Visible)
                return;

            if (!serverActionInProgress && !serverStatusPollInProgress && DateTime.UtcNow >= nextServerStatusRefreshUtc)
                _ = RefreshServerStatusAsync();
            // Lancé sans attendre : un relevé des joueurs lent ne doit pas retarder les métriques.
            if (!playerRefreshInProgress && DateTime.UtcNow >= nextPlayerRefreshUtc)
                _ = LoadKnownPlayersAsync();

            if (metricsPollInProgress)
                return;

            metricsPollInProgress = true;
            try
            {
                SystemMetrics metrics = await Task.Run(ReadSystemMetrics);
                if (metrics == null)
                {
                    if (!IsDisposed && Visible)
                        lbl_monitor_status.Text = AppLanguage.Text("Metrics delayed: the server is busy (update or heavy load). Retrying...", "Métriques en attente : le serveur est occupé (mise à jour ou forte charge). Nouvelle tentative...");
                }
                else if (!IsDisposed && Visible)
                {
                    DisplaySystemMetrics(metrics);
                    RecordPerformance(metrics);
                    if (alertWatcher != null) alertWatcher.OnMemory(metrics.MemoryUsedKiB, metrics.MemoryTotalKiB);
                    lbl_monitor_status.Text = AppLanguage.Text("Updated ", "Mis à jour à ") + DateTime.Now.ToString("HH:mm:ss");
                }
            }
            catch (Exception ex)
            {
                if (!IsDisposed && Visible)
                    lbl_monitor_status.Text = AppLanguage.Text("Metrics unavailable: ", "Métriques indisponibles : ") + ex.Message;
            }
            finally
            {
                metricsPollInProgress = false;
            }
        }

        private DateTime nextPerformanceSampleUtc = DateTime.MinValue;

        private string PerformanceIdentity()
        {
            return "ubuntu|" + Form_connection.IP + "|" + Form_connection.Nom_serveur + "|/home/" + Form_connection.Nom_serveur + "/VosServeurs/" + Nom;
        }

        // Un relevé par minute pour l'historique des performances ; une erreur d'écriture ne doit jamais gêner la page.
        private void RecordPerformance(SystemMetrics metrics)
        {
            if (DateTime.UtcNow < nextPerformanceSampleUtc || metrics.MemoryTotalKiB <= 0) return;
            nextPerformanceSampleUtc = DateTime.UtcNow + PerformanceHistory.Interval;
            try
            {
                PerformanceHistory.Append(PerformanceIdentity(), new PerformanceSample
                {
                    TimeUtc = DateTime.UtcNow,
                    Cpu = metrics.CpuUsageByCore.Count == 0 ? 0 : (int)Math.Round(metrics.CpuUsageByCore.Values.Average()),
                    Memory = (int)Math.Round(100.0 * metrics.MemoryUsedKiB / metrics.MemoryTotalKiB),
                    Players = lst_connected_players.Items.Count,
                    Running = lastServerState == "MANAGED" || lastServerState == "EXTERNAL"
                });
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Form_connection.LogToFile("Performance history not saved: " + ex.Message);
            }
        }

        private async Task RefreshServerStatusAsync()
        {
            serverStatusPollInProgress = true;
            int generation = serverStatusGeneration;
            try
            {
                string state = await Task.Run(() => serverSession.Status());
                if (!IsDisposed && Visible && !monitorShutdownRequested && generation == serverStatusGeneration)
                {
                    DisplayServerStatus(state);
                    terminal_linux.UpdateServerState(state);
                    serverStatusErrorLogged = false;
                    HandleAlertState(state);
                }
            }
            catch (Exception ex)
            {
                if (!IsDisposed && Visible && !monitorShutdownRequested && generation == serverStatusGeneration)
                {
                    DisplayServerStatus("UNKNOWN");
                    terminal_linux.UpdateServerState("UNKNOWN");
                    if (!serverStatusErrorLogged)
                        Form_connection.LogToFile("Could not check server status: " + ex.Message);
                    serverStatusErrorLogged = true;
                }
            }
            finally
            {
                nextServerStatusRefreshUtc = DateTime.UtcNow.AddSeconds(3);
                serverStatusPollInProgress = false;
            }
        }

        // Alertes : démarrage, arrêt normal ou plantage (avec diagnostic). Lecture des fichiers en arrière-plan.
        private void HandleAlertState(string state)
        {
            lastServerState = state;
            if (alertWatcher == null) alertWatcher = new AlertWatcher(Nom);
            var transition = alertWatcher.OnState(state);
            if (transition == AlertWatcher.Transition.Started) { alertWatcher.Started(); return; }
            if (transition != AlertWatcher.Transition.Stopped) return;
            bool userAction = serverActionInProgress || DateTime.UtcNow - lastUserActionUtc < TimeSpan.FromSeconds(90);
            string directory = "/home/" + Form_connection.Nom_serveur + "/VosServeurs/" + Nom;
            var watcher = alertWatcher;
            Task.Run(() =>
            {
                try
                {
                    Tuple<CrashAnalyzer.StopKind, CrashDiagnosis> result;
                    using (var lease = SshHub.Sftp(30)) result = CrashAnalyzer.ClassifyStop(lease.Client, directory, DateTime.UtcNow);
                    watcher.Stopped(result.Item1, result.Item2, userAction);
                }
                catch (Exception ex) { Form_connection.LogToFile("Could not classify the server stop: " + ex.Message); }
            });
        }

        private void DisplayServerStatus(string state)
        {
            serverStatusLabel.Text = state == "MANAGED" ? AppLanguage.Text("SESSION ACTIVE", "SESSION ACTIVE") : state == "EXTERNAL" ? AppLanguage.Text("EXTERNAL SERVER", "SERVEUR EXTERNE") : state == "STOPPED" ? AppLanguage.Text("SERVER STOPPED", "SERVEUR ARRÊTÉ") : state == "MISSING_TMUX" ? AppLanguage.Text("TMUX REQUIRED", "TMUX REQUIS") : AppLanguage.Text("STATUS UNKNOWN", "ÉTAT INCONNU");
            serverStatusLabel.ForeColor = state == "MANAGED" ? Color.FromArgb(95, 220, 135)
                : state == "STOPPED" ? Color.FromArgb(255, 110, 110) : Color.FromArgb(245, 200, 100);
        }

        private SystemMetrics ReadSystemMetrics()
        {
            if (HostMode.IsLocal)
            {
                var local = LocalServerFiles.ReadMetrics();
                var localMetrics = new SystemMetrics { MemoryTotalKiB = LocalServerFiles.TotalPhysicalKb(), MemoryUsedKiB = (long)(local.Item3 * 1024d * 1024d) };
                foreach (var core in local.Item4) localMetrics.CpuUsageByCore["cpu" + core.Key.ToString(CultureInfo.InvariantCulture)] = core.Value;
                return localMetrics;
            }
            const string commandText = "awk '/^cpu[0-9]+ / { total=0; for (i=2; i<=NF; i++) total += $i; idle=$5+$6; print $1, total, idle }' /proc/stat; echo CPU_SAMPLE_END; sleep 1; awk '/^cpu[0-9]+ / { total=0; for (i=2; i<=NF; i++) total += $i; idle=$5+$6; print $1, total, idle }' /proc/stat; awk '/^MemTotal:/ { total=$2 } /^MemAvailable:/ { available=$2 } END { print \"MEM\", total, available }' /proc/meminfo";
            return SshHub.Command(ssh =>
            {
                using (SshCommand remoteCommand = ssh.CreateCommand(commandText))
                {
                    remoteCommand.CommandTimeout = TimeSpan.FromSeconds(20);
                    string output;
                    try
                    {
                        output = remoteCommand.Execute();
                    }
                    catch (Renci.SshNet.Common.SshOperationTimeoutException)
                    {
                        // Serveur saturé (envoi de fichiers, installation du chargeur) : on abandonne cette mesure sans erreur.
                        return null;
                    }
                    if (remoteCommand.ExitStatus != 0)
                        throw new InvalidOperationException(AppLanguage.Text("Remote metrics command failed.", "Échec de la commande distante de métriques."));

                    return ParseSystemMetrics(output);
                }
            }, true);
        }

        private static SystemMetrics ParseSystemMetrics(string output)
        {
            var metrics = new SystemMetrics();
            var cpuSnapshots = new List<Dictionary<string, long[]>>();
            Dictionary<string, long[]> currentSnapshot = new Dictionary<string, long[]>(StringComparer.OrdinalIgnoreCase);

            foreach (string line in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (line == "CPU_SAMPLE_END")
                {
                    if (currentSnapshot.Count > 0)
                    {
                        cpuSnapshots.Add(currentSnapshot);
                        currentSnapshot = new Dictionary<string, long[]>(StringComparer.OrdinalIgnoreCase);
                    }

                    continue;
                }

                string[] parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 3 && parts[0].StartsWith("cpu", StringComparison.Ordinal) && char.IsDigit(parts[0][3]))
                {
                    if (long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long total) &&
                        long.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out long idle))
                        currentSnapshot[parts[0]] = new[] { total, idle };

                    continue;
                }

                if (parts.Length >= 3 && parts[0] == "MEM")
                {
                    long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long memoryTotal);
                    long.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out long memoryAvailable);
                    metrics.MemoryTotalKiB = memoryTotal;
                    metrics.MemoryUsedKiB = Math.Max(0, memoryTotal - memoryAvailable);
                    continue;
                }

                if (currentSnapshot.Count > 0)
                {
                    cpuSnapshots.Add(currentSnapshot);
                    currentSnapshot = new Dictionary<string, long[]>(StringComparer.OrdinalIgnoreCase);
                }
            }

            if (currentSnapshot.Count > 0)
                cpuSnapshots.Add(currentSnapshot);
            if (metrics.MemoryTotalKiB <= 0 || cpuSnapshots.Count < 2)
                throw new InvalidOperationException(AppLanguage.Text("The server returned incomplete system metrics.", "Le serveur a renvoyé des métriques système incomplètes."));

            foreach (var core in cpuSnapshots[0])
            {
                if (!cpuSnapshots[1].TryGetValue(core.Key, out long[] latest))
                    continue;

                long totalDelta = latest[0] - core.Value[0];
                long idleDelta = latest[1] - core.Value[1];
                int usage = totalDelta <= 0
                    ? 0
                    : (int)Math.Round(100.0 * (totalDelta - idleDelta) / totalDelta);
                metrics.CpuUsageByCore[core.Key] = Math.Max(0, Math.Min(100, usage));
            }

            return metrics;
        }

        private void DisplaySystemMetrics(SystemMetrics metrics)
        {
            double usedGiB = metrics.MemoryUsedKiB / 1024.0 / 1024.0;
            double totalGiB = metrics.MemoryTotalKiB / 1024.0 / 1024.0;
            int memoryPercent = metrics.MemoryTotalKiB == 0
                ? 0
                : (int)Math.Round(100.0 * metrics.MemoryUsedKiB / metrics.MemoryTotalKiB);
            prg_memory_usage.Value = Math.Max(prg_memory_usage.Minimum, Math.Min(prg_memory_usage.Maximum, memoryPercent));
            lbl_memory_usage.Text = string.Format(CultureInfo.CurrentCulture, AppLanguage.Text("Memory: {0:0.00} / {1:0.00} GiB ({2}%)", "Mémoire : {0:0.00} / {1:0.00} Gio ({2}%)"), usedGiB, totalGiB, memoryPercent);

            foreach (var core in metrics.CpuUsageByCore.OrderBy(item => int.Parse(item.Key.Substring(3), CultureInfo.InvariantCulture)))
            {
                if (!cpuCoreControls.TryGetValue(core.Key, out CpuCoreControls controls))
                {
                    var row = new TableLayoutPanel
                    {
                        Width = Math.Max(Px(200), flp_cpu_cores.ClientSize.Width - Px(4)),
                        Height = Px(26),
                        Margin = new Padding(0, 0, 0, Px(2)),
                        ColumnCount = 3,
                        RowCount = 1
                    };
                    row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Px(58)));
                    row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
                    row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Px(48)));
                    row.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
                    controls = new CpuCoreControls
                    {
                        NameLabel = new Label { Dock = DockStyle.Fill, Margin = Padding.Empty, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Color.FromArgb(150, 162, 182), Text = "CPU " + core.Key.Substring(3) },
                        UsageBar = new ModernBar { Dock = DockStyle.Fill, Maximum = 100, Margin = new Padding(0, Px(7), Px(6), Px(7)) },
                        UsageLabel = new Label { Dock = DockStyle.Fill, Margin = Padding.Empty, TextAlign = ContentAlignment.MiddleRight }
                    };
                    row.Controls.Add(controls.NameLabel, 0, 0);
                    row.Controls.Add(controls.UsageBar, 1, 0);
                    row.Controls.Add(controls.UsageLabel, 2, 0);
                    flp_cpu_cores.Controls.Add(row);
                    cpuCoreControls.Add(core.Key, controls);
                }

                controls.UsageBar.Value = core.Value;
                controls.UsageLabel.Text = core.Value.ToString(CultureInfo.InvariantCulture) + "%";
            }
        }

        private void Form_page_accueil_VisibleChanged(object sender, EventArgs e)
        {
            if (Visible)
            {
                if (!monitorShutdownRequested)
                {
                    nextServerStatusRefreshUtc = DateTime.MinValue;
                    tmr_console.Start();
                    playerHistoryTimer.Start();
                    _ = RefreshPluginAvailabilityAsync();
                }
            }
            else
            {
                pluginAvailabilityGeneration++;
                pluginManagerAvailable = false;
                btn_plugins.Enabled = false;
                serverStatusGeneration++;
                DisplayServerStatus("UNKNOWN");
                tmr_console.Stop();
                playerHistoryTimer.Stop();
            }
        }

        private void Form_page_accueil_FormClosed(object sender, FormClosedEventArgs e)
        {
            monitorShutdownRequested = true;
            tmr_console.Stop();
            playerHistoryTimer.Stop();
            playerHistoryTimer.Dispose();
            if (!terminal_linux.IsDisposed) terminal_linux.Dispose();
        }

        private async Task CollectPlayerHistoryAsync()
        {
            if (playerHistoryInProgress || monitorShutdownRequested || !Visible || DateTime.UtcNow < nextPlayerHistoryUtc) return;
            playerHistoryInProgress = true;
            string directory = "/home/" + Form_connection.Nom_serveur + "/VosServeurs/" + Nom;
            try
            {
                bool collected = await Task.Run(() =>
                {
                    if (!serverSession.IsServerProcessRunning()) return false;
                    PlayerHistory.Collect(directory);
                    return true;
                });
                if (collected) nextPlayerHistoryUtc = DateTime.UtcNow.AddHours(1);
            }
            catch (Exception ex)
            {
                nextPlayerHistoryUtc = DateTime.UtcNow.AddMinutes(5);
                Form_connection.LogToFile("Player history collection failed: " + ex.Message);
                if (!IsDisposed && !Disposing && Visible)
                    MessageBox.Show(this, AppLanguage.Text("Could not archive player history: ", "Impossible d’archiver l’historique des joueurs : ") + ex.Message, AppLanguage.Text("Player history", "Historique des joueurs"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally { playerHistoryInProgress = false; }
        }

        private async void Btn_stop_Click(object sender, EventArgs e)
        {
            await RunServerActionAsync(async () => await RequestStopAsync(false), AppLanguage.Text("Stop request sent. Check the console for shutdown.", "Demande d’arrêt envoyée. Vérifiez l’arrêt dans la console."));
        }

        private async void Btn_redemarrage_Click(object sender, EventArgs e)
        {
            if (MessageBox.Show(this, AppLanguage.Text("Stop this server and start it again after it exits? An external server will be started in a persistent session.", "Arrêter ce serveur puis le redémarrer ? Un serveur externe sera lancé dans une session persistante."), AppLanguage.Text("Restart", "Redémarrer"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            await RunServerActionAsync(async () =>
            {
                if (!await RequestStopAsync(true)) return false;
                for (int i = 0; i < 60; i++)
                {
                    await Task.Delay(2000);
                    if (IsDisposed || Disposing || !Visible) return false;
                    string state = await Task.Run(() => serverSession.Status());
                    if (IsDisposed || Disposing || !Visible) return false;
                    if (state == "STOPPED")
                    {
                        string result = await Task.Run(() => serverSession.Start());
                        if (result != "STARTED") throw new InvalidOperationException(AppLanguage.Text("Server was not restarted: ", "Le serveur n’a pas été redémarré : ") + result);
                        if (!IsDisposed && Visible) terminal_linux.UpdateServerState("MANAGED");
                        return true;
                    }
                    if (state == "MISSING_TMUX") throw new InvalidOperationException(AppLanguage.Text("tmux is no longer available. No restart was attempted.", "tmux n’est plus disponible. Aucun redémarrage n’a été tenté."));
                }
                throw new TimeoutException(AppLanguage.Text("The server did not stop in time. No restart was attempted; check the server console.", "Le serveur ne s’est pas arrêté à temps. Aucun redémarrage n’a été tenté ; vérifiez la console."));
            }, AppLanguage.Text("Restart requested. Check the console for startup.", "Redémarrage demandé. Vérifiez le démarrage dans la console."));
        }

        private async Task<bool> RequestStopAsync(bool restarting)
        {
            string result = await Task.Run(() => serverSession.Send("stop"));
            if (result == "SENT") return true;
            if (result != "NO_SESSION") return ReportSessionResult(result);

            string state = await Task.Run(() => serverSession.Status());
            if (state != "EXTERNAL") return ReportSessionResult(result);
            string directory = "/home/" + Form_connection.Nom_serveur + "/VosServeurs/" + Nom;
            var settings = await Task.Run(() => ServerCommandTransport.ReadRconSettings(directory));
            if (!settings.Item3 || string.IsNullOrEmpty(settings.Item2))
            {
                if (!IsDisposed && Visible) MessageBox.Show(this, AppLanguage.Text("RCON is not enabled or has no password. Configure RCON and restart the server to apply it, or stop the server using its original console.", "RCON est désactivé ou sans mot de passe. Configurez RCON puis redémarrez le serveur pour appliquer les changements, ou arrêtez-le depuis sa console d’origine."), AppLanguage.Text("RCON unavailable", "RCON indisponible"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }
            state = await Task.Run(() => serverSession.Status());
            if (state != "EXTERNAL")
            {
                if (!IsDisposed && Visible) MessageBox.Show(this, AppLanguage.Text("The server state changed. No RCON command was sent; check the server before retrying.", "L’état du serveur a changé. Aucune commande RCON n’a été envoyée ; vérifiez le serveur avant de réessayer."), AppLanguage.Text("Server control", "Contrôle du serveur"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            var response = await Task.Run(() => ServerCommandTransport.SendRemote(settings.Item1, settings.Item2, "stop"));
            if (!response.Item1)
            {
                if (!IsDisposed && Visible) MessageBox.Show(this, response.Item2 + AppLanguage.Text("\n\nCheck the server before retrying; no restart was attempted.", "\n\nVérifiez le serveur avant de réessayer ; aucun redémarrage n’a été tenté."), "RCON", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            if (!IsStoppingResponse(response.Item2))
            {
                if (!IsDisposed && Visible) MessageBox.Show(this, AppLanguage.Text("The stop response could not be confirmed: ", "La réponse à l’arrêt n’a pas pu être confirmée : ") + (string.IsNullOrWhiteSpace(response.Item2) ? AppLanguage.Text("(empty)", "(vide)") : response.Item2) + (restarting ? AppLanguage.Text("\nNo restart was attempted.", "\nAucun redémarrage n’a été tenté.") : "") + AppLanguage.Text("\nCheck the server before retrying.", "\nVérifiez le serveur avant de réessayer."), "RCON", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            return true;
        }

        private static bool IsStoppingResponse(string response)
        {
            return !string.IsNullOrWhiteSpace(response) && string.Equals(response.Trim(), "Stopping the server", StringComparison.OrdinalIgnoreCase);
        }

        private async void Btn_start_Click(object sender, EventArgs e)
        {
            await RunServerActionAsync(async () =>
            {
                if (!await EnsureTmuxAsync() || IsDisposed || Disposing || !Visible) return false;
                if (!await OfferRepairBeforeStartAsync() || IsDisposed || Disposing || !Visible) return false;
                string result = await Task.Run(() => serverSession.Start());
                if (result == "MANAGED" || result == "EXTERNAL")
                {
                    if (!IsDisposed && Visible) MessageBox.Show(this, result == "MANAGED" ? AppLanguage.Text("This server already has a managed session; no second server was started.", "Ce serveur possède déjà une session gérée ; aucun second serveur n’a été lancé.") : AppLanguage.Text("A Java process is already using this directory. Stop the old server through its original console before starting it here.", "Un processus Java utilise déjà ce dossier. Arrêtez l’ancien serveur depuis sa console d’origine avant de le démarrer ici."), AppLanguage.Text("Server control", "Contrôle du serveur"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return false;
                }
                // Un serveur qui s'arrête en quelques secondes n'a pas vraiment démarré : on explique pourquoi au lieu de laisser une console vide.
                await Task.Delay(4000);
                string diagnosis = null;
                try
                {
                    if (await Task.Run(() => serverSession.Status()) == "STOPPED")
                        diagnosis = await Task.Run(() => serverSession.DiagnoseFailedStart());
                }
                catch (Exception) { }
                if (diagnosis != null)
                {
                    if (!IsDisposed && Visible)
                    {
                        ShowRemoteTerminal();
                        terminal_linux.AppendMessage("[ServerHome] " + AppLanguage.Text("The server stopped right after starting. Diagnosis:", "Le serveur s’est arrêté juste après son démarrage. Diagnostic :") + "\n" + diagnosis);
                        MessageBox.Show(this, AppLanguage.Text("The server stopped right after starting.\n\n", "Le serveur s’est arrêté juste après son démarrage.\n\n") + diagnosis + AppLanguage.Text("\n\nYou can try Advanced options > Repair the server.", "\n\nVous pouvez essayer Options avancées > Réparer le serveur."), AppLanguage.Text("Server control", "Contrôle du serveur"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                    return false;
                }
                if (!IsDisposed && Visible) terminal_linux.UpdateServerState("MANAGED");
                return true;
            }, AppLanguage.Text("Start requested. Check the console to confirm that Minecraft starts successfully.", "Démarrage demandé. Vérifiez dans la console que Minecraft démarre correctement."));
        }

        private string RemoteServerDirectory()
        {
            return "/home/" + Form_connection.Nom_serveur + "/VosServeurs/" + Nom;
        }

        private bool RunRepairDialog(ServerRepairPlan plan)
        {
            using (var dialog = new ServerRepairDialog(RemoteServerDirectory(), plan))
            {
                dialog.ShowDialog(this);
                return dialog.Succeeded;
            }
        }

        // Avant chaque démarrage : si des fichiers Forge/NeoForge manquent et qu'on sait les réinstaller, on le propose. Renvoie true si le démarrage peut continuer.
        private async Task<bool> OfferRepairBeforeStartAsync()
        {
            if (HostMode.IsLocal) return true;
            ServerRepairPlan plan;
            try { plan = await Task.Run(() => ServerRepair.Inspect(RemoteServerDirectory())); }
            catch (Exception) { return true; }
            if (!plan.CanRepair || IsDisposed || Disposing || !Visible) return true;
            DialogResult answer = MessageBox.Show(this, AppLanguage.Text("This server cannot start as it is.", "Ce serveur ne peut pas démarrer en l’état.") + "\n\n" + ServerRepair.Explain(plan) + "\n\n" + AppLanguage.Text("Repair it now, then start? (No: start anyway.)", "Réparer maintenant puis démarrer ? (Non : démarrer quand même.)"), AppLanguage.Text("Repair the server", "Réparer le serveur"), MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning);
            if (answer == DialogResult.Cancel) return false;
            if (answer == DialogResult.No) return true;
            return RunRepairDialog(plan);
        }

        private async Task RepairServerAsync()
        {
            string title = AppLanguage.Text("Repair the server", "Réparer le serveur");
            await RunServerActionAsync(async () =>
            {
                if (HostMode.IsLocal)
                {
                    MessageBox.Show(this, AppLanguage.Text("Server repair is only available when connected to an Ubuntu server.", "La réparation du serveur n’est disponible que connecté à un serveur Ubuntu."), title, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return false;
                }
                string state = await Task.Run(() => serverSession.Status());
                if (state == "MANAGED" || state == "EXTERNAL")
                {
                    MessageBox.Show(this, AppLanguage.Text("Stop the server before repairing it.", "Arrêtez le serveur avant de le réparer."), title, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return false;
                }
                ServerRepairPlan plan = await Task.Run(() => ServerRepair.Inspect(RemoteServerDirectory()));
                if (!plan.HasProblem)
                {
                    MessageBox.Show(this, AppLanguage.Text("No missing start file was found: the launcher and the files it needs are present.", "Aucun fichier de démarrage manquant : le lanceur et les fichiers dont il a besoin sont présents."), title, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return false;
                }
                if (!plan.CanRepair)
                {
                    MessageBox.Show(this, AppLanguage.Text("Missing files: ", "Fichiers manquants : ") + string.Join(", ", plan.Missing.Take(5)) + "\n\n" + AppLanguage.Text("The mod loader to reinstall could not be identified, so the repair cannot be automatic.", "Le chargeur de mods à réinstaller n’a pas pu être identifié : la réparation ne peut pas être automatique."), title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return false;
                }
                if (MessageBox.Show(this, ServerRepair.Explain(plan) + "\n\n" + AppLanguage.Text("Repair the server now?", "Réparer le serveur maintenant ?"), title, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                    return false;
                return RunRepairDialog(plan);
            }, AppLanguage.Text("Repair completed. You can start the server.", "Réparation terminée. Vous pouvez démarrer le serveur."));
        }

        private bool ReportSessionResult(string result)
        {
            if (result == "SENT") return true;
            if (!IsDisposed && Visible)
                MessageBox.Show(this, result == "MISSING_TMUX" ? AppLanguage.Text("tmux is not installed. Click Start to install it and create a persistent session.", "tmux n’est pas installé. Cliquez sur Démarrer pour l’installer et créer une session persistante.") : AppLanguage.Text("No managed session is running. If an older server is running, stop it in its original console first. Then click Start to create a persistent session.", "Aucune session gérée n’est active. Si un ancien serveur fonctionne, arrêtez-le d’abord dans sa console d’origine. Cliquez ensuite sur Démarrer pour créer une session persistante."), AppLanguage.Text("Server control", "Contrôle du serveur"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return false;
        }

        private async Task RunServerActionAsync(Func<Task<bool>> action, string success)
        {
            if (serverActionInProgress || modpackUpdateInProgress) return;
            serverActionInProgress = true;
            serverStatusGeneration++;
            try
            {
                bool completed = await action();
                if (completed && !IsDisposed && Visible)
                {
                    ShowRemoteTerminal();
                    terminal_linux.AppendMessage("[ServerHome] " + success);
                }
            }
            catch (OperationCanceledException)
            {
                if (!IsDisposed && Visible)
                    MessageBox.Show(this, AppLanguage.Text("Operation cancelled. Check the server console before retrying.", "Opération annulée. Vérifiez la console du serveur avant de réessayer."), AppLanguage.Text("Server control", "Contrôle du serveur"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            catch (Exception ex)
            {
                if (!IsDisposed && Visible) MessageBox.Show(this, ex.Message + AppLanguage.Text("\n\nIf the connection failed after a command was sent, check the console before retrying.", "\n\nSi la connexion a échoué après l’envoi d’une commande, vérifiez la console avant de réessayer."), AppLanguage.Text("Server control", "Contrôle du serveur"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally { serverActionInProgress = false; lastUserActionUtc = DateTime.UtcNow; nextServerStatusRefreshUtc = DateTime.MinValue; }
        }

        private void Btn_server_settings_Click(object sender, EventArgs e)
        {
            try
            {
                string remoteDirectory = "/home/" + Form_connection.Nom_serveur + "/VosServeurs/" + Nom;
                using (var settings = new Form_ServerProperties(remoteDirectory))
                    settings.ShowDialog(this);
            }
            catch (Exception ex)
            {
                if (!IsDisposed)
                    MessageBox.Show(this, AppLanguage.Text("Could not open server settings: ", "Impossible d’ouvrir les paramètres du serveur : ") + ex.Message, AppLanguage.Text("Server properties", "Propriétés du serveur"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private async void Btn_plugins_Click(object sender, EventArgs e)
        {
            if (serverActionInProgress || modpackUpdateInProgress || !pluginManagerAvailable)
                return;

            modpackUpdateInProgress = true;
            btn_start.Enabled = false;
            btn_redemarrage.Enabled = false;
            try
            {
                await RefreshPluginAvailabilityAsync();
                if (IsDisposed || Disposing || !Visible || !pluginManagerAvailable)
                    return;
                string remoteDirectory = "/home/" + Form_connection.Nom_serveur + "/VosServeurs/" + Nom;
                using (var plugins = new Form_Plugins(remoteDirectory))
                    plugins.ShowDialog(this);
            }
            catch (Exception ex)
            {
                if (!IsDisposed)
                    MessageBox.Show(this, AppLanguage.Text("Could not open the plugin manager: ", "Impossible d’ouvrir le gestionnaire de plugins : ") + ex.Message, "Plugins", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                modpackUpdateInProgress = false;
                if (!IsDisposed)
                {
                    btn_start.Enabled = true;
                    btn_redemarrage.Enabled = true;
                }
            }
        }

        private async void Btn_update_modpack_Click(object sender, EventArgs e)
        {
            if (serverActionInProgress || modpackUpdateInProgress)
                return;

            modpackUpdateInProgress = true;
            btn_update_modpack.Enabled = false;
            btn_start.Enabled = false;
            btn_redemarrage.Enabled = false;
            try
            {
                ServerSetupMode updateMode;
                try
                {
                    updateMode = await Task.Run(DetectServerUpdateMode);
                }
                catch (UnidentifiedServerException ex)
                {
                    if (IsDisposed || Disposing || !Visible)
                        return;
                    // Serveur non reconnu automatiquement : on laisse l'utilisateur indiquer qu'il s'agit d'un modpack.
                    if (MessageBox.Show(this, ex.Message + "\r\n\r\n" + AppLanguage.Text("Is this server a modpack (CurseForge/Modrinth)? If so, you can search for it manually; the world and server settings will be preserved.", "Ce serveur est-il un modpack (CurseForge/Modrinth) ? Si oui, vous pourrez le rechercher manuellement ; le monde et les paramètres du serveur seront conservés."), AppLanguage.Text("Server update", "Mise à jour du serveur"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                        return;
                    updateMode = ServerSetupMode.ModpackUpdate;
                }
                if (IsDisposed || Disposing || !Visible)
                    return;

                using (var updateForm = new Form_choix_versions(updateMode, Nom))
                    updateForm.ShowDialog(this);
                if (!IsDisposed && !Disposing && Visible)
                    await RefreshPluginAvailabilityAsync();
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !Disposing && Visible)
                    MessageBox.Show(this, AppLanguage.Text("Could not identify this server type or open its update screen: ", "Impossible d’identifier le type de serveur ou d’ouvrir sa mise à jour : ") + ex.Message, AppLanguage.Text("Server update", "Mise à jour du serveur"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                modpackUpdateInProgress = false;
                if (!IsDisposed)
                {
                    btn_update_modpack.Enabled = true;
                    btn_start.Enabled = true;
                    btn_redemarrage.Enabled = true;
                }
            }
        }

        private async Task RefreshPluginAvailabilityAsync()
        {
            int generation = ++pluginAvailabilityGeneration;
            pluginManagerAvailable = false;
            btn_plugins.Enabled = false;
            pluginAvailabilityLabel.Text = AppLanguage.Text("Checking server type...", "Vérification du type de serveur...");
            try
            {
                bool isModpack = await Task.Run(CheckSelectedServerIsModpack);
                if (IsDisposed || Disposing || !Visible || generation != pluginAvailabilityGeneration)
                    return;
                pluginManagerAvailable = !isModpack;
                btn_plugins.Enabled = pluginManagerAvailable;
                pluginAvailabilityLabel.Text = isModpack ? AppLanguage.Text("Plugins unavailable for modpacks or modded servers.", "Plugins indisponibles pour les modpacks ou serveurs moddés.") : string.Empty;
            }
            catch (Exception ex)
            {
                if (IsDisposed || Disposing || !Visible || generation != pluginAvailabilityGeneration)
                    return;
                pluginAvailabilityLabel.Text = AppLanguage.Text("Server type unavailable. Reopen this page to retry.", "Type de serveur indisponible. Rouvrez cette page pour réessayer.");
                Form_connection.LogToFile("Could not check server type for plugins: " + ex.Message);
            }
        }

        private bool CheckSelectedServerIsModpack()
        {
            string remoteDirectory = "/home/" + Form_connection.Nom_serveur + "/VosServeurs/" + Nom;
            var connectionInfo = new ConnectionInfo(Form_connection.IP, Form_connection.Nom_serveur,
                new PasswordAuthenticationMethod(Form_connection.Nom_serveur, Form_connection.MotDePasseGlobal)) { Timeout = TimeSpan.FromSeconds(15) };
            using (var lease = SshHub.Sftp(connectionInfo, 15))
            {
                var sftp = lease.Client;
                ServerTypeRecord record = ServerRegistry.Read(sftp, Nom);
                if (record != null && string.Equals(record.Type, ServerRegistry.TypeModpack, StringComparison.OrdinalIgnoreCase))
                    return true;
                return HasModpackFiles(sftp, remoteDirectory);
            }
        }

        internal static bool HasModpackFiles(SftpClient sftp, string remoteDirectory)
        {
            if (!sftp.Exists(remoteDirectory))
                throw new DirectoryNotFoundException(AppLanguage.Text("The selected server directory does not exist.", "Le dossier du serveur sélectionné n’existe pas."));
            var entries = sftp.ListDirectory(remoteDirectory).Where(entry => entry.Name != "." && entry.Name != "..").ToList();
            return entries.Any(entry => entry.Name == ".serverhome-modpack.json")
                || entries.Any(entry => entry.IsDirectory && string.Equals(entry.Name, "mods", StringComparison.OrdinalIgnoreCase))
                || entries.Any(entry => !entry.IsDirectory && (entry.Name.StartsWith("fabric-server-launch", StringComparison.OrdinalIgnoreCase)
                    || entry.Name.StartsWith("fabric-server-mc.", StringComparison.OrdinalIgnoreCase)
                    || entry.Name.StartsWith("forge-", StringComparison.OrdinalIgnoreCase)
                    || entry.Name.StartsWith("neoforge-", StringComparison.OrdinalIgnoreCase)
                    || entry.Name.StartsWith("quilt-server-launch", StringComparison.OrdinalIgnoreCase)
                    || Regex.IsMatch(entry.Name, @"^(mohist|arclight|magma|catserver|banner|youer)[-_.]", RegexOptions.IgnoreCase)))
                || entries.Any(entry => entry.IsDirectory && (string.Equals(entry.Name, "kubejs", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(entry.Name, "defaultconfigs", StringComparison.OrdinalIgnoreCase)))
                // Paper embarque des utilitaires net/neoforged/* (remappage) : seuls les artefacts du chargeur lui-même comptent.
                || new[] { "/libraries/net/minecraftforge/forge", "/libraries/net/neoforged/neoforge", "/libraries/net/neoforged/forge", "/libraries/net/fabricmc/fabric-loader", "/libraries/org/quiltmc/quilt-loader" }
                    .Any(loaderPath => sftp.Exists(remoteDirectory.TrimEnd('/') + loaderPath));
        }

        private sealed class UnidentifiedServerException : InvalidOperationException
        {
            public UnidentifiedServerException(string message) : base(message) { }
        }

        private ServerSetupMode DetectServerUpdateMode()
        {
            string remoteDirectory = "/home/" + Form_connection.Nom_serveur + "/VosServeurs/" + Nom;
            var connectionInfo = new ConnectionInfo(Form_connection.IP, Form_connection.Nom_serveur,
                new PasswordAuthenticationMethod(Form_connection.Nom_serveur, Form_connection.MotDePasseGlobal));
            using (var lease = SshHub.Sftp(connectionInfo, 15))
            {
                var sftp = lease.Client;
                ServerTypeRecord record = ServerRegistry.Read(sftp, Nom);
                bool modpackFiles = HasModpackFiles(sftp, remoteDirectory);
                if (record != null)
                {
                    // Type enregistré lors de l'installation par ServerHome : prioritaire sur la détection par fichiers.
                    if (string.Equals(record.Type, ServerRegistry.TypeModpack, StringComparison.OrdinalIgnoreCase))
                        return ServerSetupMode.ModpackUpdate;
                    if (string.Equals(record.Type, ServerRegistry.TypePlugins, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException(AppLanguage.Text("This server may support plugins. The vanilla update cannot be used because it would replace the server software. The plugin server update workflow is not yet available.", "Ce serveur peut prendre en charge les plugins. La mise à jour vanilla remplacerait le logiciel serveur et ne peut pas être utilisée. La mise à jour des serveurs à plugins n’est pas encore disponible."));
                    // Un serveur enregistré vanilla dont le contenu a changé (mods, plugins) retombe sur la détection par fichiers.
                    if (string.Equals(record.Type, ServerRegistry.TypeVanilla, StringComparison.OrdinalIgnoreCase) && !modpackFiles
                        && sftp.Exists(remoteDirectory.TrimEnd('/') + "/server.jar")
                        && !sftp.Exists(remoteDirectory.TrimEnd('/') + "/plugins"))
                        return ServerSetupMode.VanillaUpdate;
                }
                if (modpackFiles)
                    return ServerSetupMode.ModpackUpdate;
                var entries = sftp.ListDirectory(remoteDirectory)
                    .Where(entry => entry.Name != "." && entry.Name != "..")
                    .ToList();
                if (entries.Any(entry => entry.IsDirectory && string.Equals(entry.Name, "plugins", StringComparison.OrdinalIgnoreCase))
                    || entries.Any(entry => !entry.IsDirectory && Regex.IsMatch(entry.Name, @"^(paper|spigot|purpur)[-_].*\.jar$", RegexOptions.IgnoreCase))
                    || Form_Plugins.GetDetectedPluginLoader(remoteDirectory) != null)
                    throw new UnidentifiedServerException(AppLanguage.Text("This server may support plugins. The vanilla update cannot be used because it would replace the server software. The plugin server update workflow is not yet available.", "Ce serveur peut prendre en charge les plugins. La mise à jour vanilla remplacerait le logiciel serveur et ne peut pas être utilisée. La mise à jour des serveurs à plugins n’est pas encore disponible."));

                if (!entries.Any(entry => !entry.IsDirectory && string.Equals(entry.Name, "server.jar", StringComparison.OrdinalIgnoreCase)))
                    throw new UnidentifiedServerException(AppLanguage.Text("No vanilla server.jar was found, and no saved modpack identity is available.", "Aucun server.jar vanilla trouvé et aucune identité de modpack enregistrée disponible."));

                return ServerSetupMode.VanillaUpdate;
            }
        }

        private async Task DownloadWorldAsync(Button button)
        {
            if (serverActionInProgress || modpackUpdateInProgress || worldDownloadInProgress)
            {
                MessageBox.Show(this, AppLanguage.Text("Wait for the current server operation to finish.", "Attendez la fin de l’opération en cours."), AppLanguage.Text("Download world", "Télécharger le monde"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            worldDownloadInProgress = true;
            serverActionInProgress = true;
            bool settingsWereEnabled = btn_server_settings.Enabled;
            btn_server_settings.Enabled = false;
            button.Enabled = false;
            button.Text = AppLanguage.Text("Downloading...", "Téléchargement...");
            string directory = "/home/" + Form_connection.Nom_serveur + "/VosServeurs/" + Nom;
            string root = Path.Combine(AppDataPaths.Root, "Backups", "Worlds", AppDataPaths.SafeDirectoryName(Nom));
            string destination = Path.Combine(root, "world-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N"));
            string archive = destination + ".zip.partial";
            string partialDirectory = destination + ".partial";
            try
            {
                await Task.Run(() =>
                {
                    // Empêcher les autres actions ServerHome de démarrer le serveur pendant la copie du monde.
                    serverSession.WithControlLock(() =>
                    {
                        if (serverSession.Status() != "STOPPED")
                            throw new InvalidOperationException(AppLanguage.Text("Stop the server and keep it stopped until the world download finishes.", "Arrêtez le serveur et gardez-le arrêté jusqu’à la fin du téléchargement du monde."));
                        Directory.CreateDirectory(root);
                        var connection = new ConnectionInfo(Form_connection.IP, Form_connection.Nom_serveur,
                            new PasswordAuthenticationMethod(Form_connection.Nom_serveur, Form_connection.MotDePasseGlobal)) { Timeout = TimeSpan.FromSeconds(10) };
                        Form_choix_versions.DownloadWorldBackup(connection, directory, archive, true);
                        if (serverSession.Status() != "STOPPED")
                            throw new InvalidOperationException(AppLanguage.Text("The server is no longer stopped. The downloaded copy cannot be confirmed.", "Le serveur n’est plus arrêté. La copie téléchargée ne peut pas être confirmée."));
                    });
                    ZipFile.ExtractToDirectory(archive, partialDirectory);
                    File.Delete(archive);
                    Directory.Move(partialDirectory, destination);
                });
                if (!IsDisposed && !Disposing)
                    MessageBox.Show(this, AppLanguage.Text("World folders were saved to:\r\n", "Dossiers du monde enregistrés dans :\r\n") + destination + AppLanguage.Text("\r\n\r\nThe configured world and matching Nether/End folders, when present, are included. Other plugin worlds are not included.", "\r\n\r\nLe monde configuré et les dossiers Nether/End correspondants, s’ils existent, sont inclus. Les autres mondes de plugins ne sont pas inclus."), AppLanguage.Text("World downloaded", "Monde téléchargé"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !Disposing)
                    MessageBox.Show(this, AppLanguage.Text("Could not complete the world download: ", "Impossible de terminer le téléchargement du monde : ") + ex.Message + AppLanguage.Text("\r\n\r\nA partial copy may remain at:\r\n", "\r\n\r\nUne copie partielle peut subsister à :\r\n") + archive + AppLanguage.Text("\r\nor\r\n", "\r\nou\r\n") + partialDirectory + AppLanguage.Text("\r\n\r\nExtraction needs additional free disk space.", "\r\n\r\nL’extraction nécessite de l’espace disque libre supplémentaire."), AppLanguage.Text("Download world", "Télécharger le monde"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                worldDownloadInProgress = false;
                serverActionInProgress = false;
                nextServerStatusRefreshUtc = DateTime.MinValue;
                if (!IsDisposed && !Disposing)
                {
                    btn_server_settings.Enabled = settingsWereEnabled;
                    button.Enabled = true;
                    button.Text = AppLanguage.Text("Download world", "Télécharger le monde");
                }
            }
        }

        private async void Btn_download_logs_Click(object sender, EventArgs e)
        {
            await DownloadLogsAsync(btn_download_logs);
        }

        private async Task DownloadLogsAsync(Button button)
        {
            if (logDownloadInProgress) return;
            logDownloadInProgress = true;
            button.Enabled = false;
            button.Text = AppLanguage.Text("Downloading...", "Téléchargement...");
            string remoteLogsDirectory = "/home/" + Form_connection.Nom_serveur + "/VosServeurs/" + Nom + "/logs";
            string exportDirectory = Path.Combine(
                AppDataPaths.UbuntuLogExports,
                AppDataPaths.SafeDirectoryName(Nom) + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture));

            try
            {
                await Task.Run(() => DownloadServerLogs(remoteLogsDirectory, exportDirectory));
                MessageBox.Show(
                    AppLanguage.Text("Server logs were saved to:", "Journaux du serveur enregistrés dans :") + Environment.NewLine + exportDirectory,
                    AppLanguage.Text("Logs downloaded", "Journaux téléchargés"),
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(AppLanguage.Text("Could not download server logs: ", "Impossible de télécharger les journaux du serveur : ") + ex.Message, AppLanguage.Text("Log download", "Téléchargement des journaux"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                logDownloadInProgress = false;
                if (!IsDisposed && !button.IsDisposed)
                {
                    button.Enabled = true;
                    button.Text = AppLanguage.Text("Download logs", "Télécharger les journaux");
                }
            }
        }

        private static void DownloadServerLogs(string remoteLogsDirectory, string exportDirectory)
        {
            var connectionInfo = new ConnectionInfo(
                Form_connection.IP,
                Form_connection.Nom_serveur,
                new PasswordAuthenticationMethod(Form_connection.Nom_serveur, Form_connection.MotDePasseGlobal));
            using (var sftp = new SftpClient(connectionInfo))
            {
                sftp.Connect();
                if (!sftp.Exists(remoteLogsDirectory))
                    throw new DirectoryNotFoundException(AppLanguage.Text("The server logs folder does not exist: ", "Le dossier des journaux du serveur n’existe pas : ") + remoteLogsDirectory);

                DownloadRemoteDirectory(sftp, remoteLogsDirectory, exportDirectory);
                sftp.Disconnect();
            }
        }

        private static void DownloadRemoteDirectory(SftpClient sftp, string remotePath, string localPath)
        {
            Directory.CreateDirectory(localPath);
            foreach (var entry in sftp.ListDirectory(remotePath))
            {
                if (entry.Name == "." || entry.Name == "..")
                    continue;

                string localEntryPath = Path.Combine(localPath, SanitizeLocalPathSegment(entry.Name));
                if (entry.IsDirectory)
                {
                    DownloadRemoteDirectory(sftp, entry.FullName, localEntryPath);
                    continue;
                }

                using (var output = new FileStream(localEntryPath, FileMode.Create, FileAccess.Write, FileShare.None))
                    sftp.DownloadFile(entry.FullName, output);
            }
        }

        private static string SanitizeLocalPathSegment(string name)
        {
            char[] invalidCharacters = Path.GetInvalidFileNameChars();
            string safeName = new string(name.Select(character =>
                character == '/' || character == '\\' || invalidCharacters.Contains(character) ? '_' : character).ToArray()).Trim().TrimEnd('.');
            return string.IsNullOrWhiteSpace(safeName) || safeName == "." || safeName == ".." ? "unnamed" : safeName;
        }

        private async void btn_kill_Click(object sender, EventArgs e)
        {
            if (MessageBox.Show(this, AppLanguage.Text("Force stop only this managed server? Unsaved data may be lost.", "Forcer l’arrêt de ce serveur géré uniquement ? Les données non enregistrées peuvent être perdues."), AppLanguage.Text("Force Stop", "Arrêt forcé"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            await RunServerActionAsync(async () => ReportSessionResult(await Task.Run(() => serverSession.ForceStop())), AppLanguage.Text("Force stop requested. Check server status before starting again.", "Arrêt forcé demandé. Vérifiez l’état du serveur avant de le redémarrer."));
        }
    }

    internal sealed class RemoteServerSession
    {
        private readonly string directory;
        private readonly string session;
        private static string Quote(string value) => "'" + value.Replace("'", "'\\''") + "'";
        private string Target => Quote("=" + session + ":0.0");
        private string Prefix => "command -v tmux >/dev/null 2>&1 || { echo 'tmux is required on Ubuntu (sudo apt install tmux).' >&2; exit 1; }; "
            + "dir=$(readlink -f -- " + Quote(directory) + ") || exit 1; test -d \"$dir\" || { echo 'Server directory not found.' >&2; exit 1; }; ";
        private string Lock => "command -v flock >/dev/null 2>&1 || { echo 'flock is required.' >&2; exit 1; }; "
            + "exec 9>\"$dir/.serverhome-control.lock\" || exit 1; flock -w 10 9 || { echo 'Another server operation is in progress.' >&2; exit 1; }; ";
        private string HasSession => "tmux has-session -t " + Quote("=" + session) + " 2>/dev/null";
        private string DetectExternal => "pids=$(pgrep -x java); code=$?; "
            + "if [ \"$code\" -ne 0 ] && [ \"$code\" -ne 1 ]; then echo 'Cannot inspect Java processes.' >&2; exit 1; fi; "
            + "for pid in $pids; do cwd=$(readlink -f -- /proc/$pid/cwd 2>/dev/null) || { [ ! -d /proc/$pid ] && continue; echo 'Cannot inspect a Java process.' >&2; exit 1; }; "
            + "if [ \"$cwd\" = \"$dir\" ]; then echo EXTERNAL; exit 0; fi; done; ";

        internal RemoteServerSession(string directory)
        {
            this.directory = directory;
            using (var hash = System.Security.Cryptography.SHA256.Create())
                session = "serverhome_" + BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(directory))).Replace("-", "").ToLowerInvariant();
        }

        // idempotent : lecture sans effet de bord, rejouée une fois si la connexion partagée était morte.
        private string Execute(string script, bool idempotent = false)
        {
            return SshHub.Command(ssh =>
            {
                using (var command = ssh.CreateCommand(script))
                {
                    command.CommandTimeout = TimeSpan.FromSeconds(20);
                    string result = command.Execute();
                    if (command.ExitStatus != 0)
                        throw new IOException(AppLanguage.Text("Remote operation failed: ", "Échec de l’opération distante : ") + (string.IsNullOrWhiteSpace(command.Error) ? AppLanguage.Text("exit code ", "code de sortie ") + command.ExitStatus : command.Error.Trim()));
                    return result;
                }
            }, idempotent);
        }

        private static readonly object statusGate = new object();
        private static readonly Dictionary<string, Tuple<DateTime, string>> statusCache = new Dictionary<string, Tuple<DateTime, string>>();
        private void ForgetStatus() { lock (statusGate) statusCache.Remove(session); }

        internal void WithControlLock(Action action)
        {
            if (HostMode.IsLocal) { LocalServerSession.For(directory).WithControlLock(action); return; }
            var info = new ConnectionInfo(Form_connection.IP, Form_connection.Nom_serveur,
                new PasswordAuthenticationMethod(Form_connection.Nom_serveur, Form_connection.MotDePasseGlobal)) { Timeout = TimeSpan.FromSeconds(10) };
            using (var ssh = new SshClient(info) { KeepAliveInterval = TimeSpan.FromSeconds(30) })
            {
                ssh.Connect();
                using (var command = ssh.CreateCommand(Prefix + Lock + "printf 'LOCKED\\n'; while IFS= read -r line; do [ \"$line\" = CHECK ] || exit 1; printf 'HELD\\n'; done"))
                {
                    Task execution = command.ExecuteAsync(System.Threading.CancellationToken.None);
                    using (var input = command.CreateInputStream())
                    using (var output = new StreamReader(command.OutputStream))
                    {
                        // Maintenir la commande SSH ouverte pendant l'action puis vérifier que le verrou est toujours détenu.
                        CheckLockReply(output, command, execution, "LOCKED");
                        action();
                        byte[] check = Encoding.ASCII.GetBytes("CHECK\n");
                        input.Write(check, 0, check.Length);
                        input.Flush();
                        CheckLockReply(output, command, execution, "HELD");
                    }
                    if (!execution.Wait(TimeSpan.FromSeconds(20)))
                        throw new IOException(AppLanguage.Text("Timed out releasing the server control lock.", "Délai dépassé lors de la libération du verrou de contrôle du serveur."));
                    execution.GetAwaiter().GetResult();
                    if (command.ExitStatus != 0)
                        throw new IOException(AppLanguage.Text("Could not release the server control lock: ", "Impossible de libérer le verrou de contrôle du serveur : ") + command.Error.Trim());
                }
            }
        }

        private static void CheckLockReply(StreamReader output, SshCommand command, Task execution, string expected)
        {
            Task<string> reply = output.ReadLineAsync();
            if (!reply.Wait(TimeSpan.FromSeconds(20)))
                throw new IOException(AppLanguage.Text("Timed out waiting for the server control lock.", "Délai dépassé lors de l’attente du verrou de contrôle du serveur."));
            if (reply.Result != expected || execution.IsCompleted)
            {
                string error = execution.IsCompleted ? command.Error.Trim() : string.Empty;
                throw new IOException(AppLanguage.Text("Could not hold the server control lock.", "Impossible de conserver le verrou de contrôle du serveur.") + (error.Length == 0 ? "" : " " + error));
            }
        }

        internal bool IsTmuxInstalled()
        {
            if (HostMode.IsLocal) return true;
            string result = Execute("if command -v tmux >/dev/null 2>&1; then echo INSTALLED; else echo MISSING; fi", true).Trim();
            if (result == "INSTALLED") return true;
            if (result == "MISSING") return false;
            throw new InvalidDataException(AppLanguage.Text("Unexpected tmux check response: ", "Réponse inattendue à la vérification de tmux : ") + result);
        }

        internal void InstallTmux()
        {
            if (HostMode.IsLocal) return;
            string password = Form_connection.MotDePasseGlobal;
            if (string.IsNullOrEmpty(password) || password.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0)
                throw new InvalidOperationException(AppLanguage.Text("The SSH password cannot be used for sudo. Install tmux manually or use an account with sudo access.", "Le mot de passe SSH ne peut pas être utilisé pour sudo. Installez tmux manuellement ou utilisez un compte ayant accès à sudo."));
            var info = new ConnectionInfo(Form_connection.IP, Form_connection.Nom_serveur,
                new PasswordAuthenticationMethod(Form_connection.Nom_serveur, password)) { Timeout = TimeSpan.FromSeconds(10) };
            using (var ssh = new SshClient(info))
            {
                ssh.Connect();
                using (var command = ssh.CreateCommand("command -v apt-get >/dev/null 2>&1 || { echo 'apt-get is unavailable.' >&2; exit 1; }; " +
                    "sudo -S -k -p '' /bin/sh -c 'export DEBIAN_FRONTEND=noninteractive; apt-get update -qq && apt-get install -y -qq tmux'"))
                {
                    command.CommandTimeout = TimeSpan.FromMinutes(10);
                    Task execution = command.ExecuteAsync(System.Threading.CancellationToken.None);
                    using (var input = command.CreateInputStream())
                    {
                        byte[] bytes = Encoding.UTF8.GetBytes(password + "\n");
                        try { input.Write(bytes, 0, bytes.Length); input.Flush(); }
                        finally { Array.Clear(bytes, 0, bytes.Length); }
                    }
                    execution.GetAwaiter().GetResult();
                    if (command.ExitStatus != 0)
                        throw new IOException(AppLanguage.Text("Installation failed: ", "Échec de l’installation : ") + (string.IsNullOrWhiteSpace(command.Error) ? AppLanguage.Text("exit code ", "code de sortie ") + command.ExitStatus : command.Error.Trim()));
                }
            }
            if (!IsTmuxInstalled()) throw new IOException(AppLanguage.Text("The installation completed but tmux is still unavailable on the remote PATH.", "Installation terminée, mais tmux reste introuvable dans le PATH distant."));
        }

        internal string Status()
        {
            if (HostMode.IsLocal) return LocalServerSession.For(directory).Status();
            // Page serveur, console et RCON interrogent l'état en même temps : une seule requête SSH par seconde et demie suffit.
            lock (statusGate)
            {
                Tuple<DateTime, string> cached;
                if (statusCache.TryGetValue(session, out cached) && DateTime.UtcNow - cached.Item1 < TimeSpan.FromMilliseconds(1500))
                    return cached.Item2;
            }
            string result = Execute("if ! command -v tmux >/dev/null 2>&1; then echo MISSING_TMUX; exit 0; fi; "
                + Prefix + "if " + HasSession + "; then echo MANAGED; exit 0; fi; " + DetectExternal + "echo STOPPED", true).Trim();
            if (result != "MANAGED" && result != "EXTERNAL" && result != "STOPPED" && result != "MISSING_TMUX") throw new InvalidDataException(AppLanguage.Text("Unexpected server status: ", "État du serveur inattendu : ") + result);
            lock (statusGate) statusCache[session] = Tuple.Create(DateTime.UtcNow, result);
            return result;
        }

        internal bool IsServerProcessRunning()
        {
            if (HostMode.IsLocal) return LocalServerSession.For(directory).IsServerProcessRunning();
            string result = Execute("dir=$(readlink -f -- " + Quote(directory) + ") || exit 1; test -d \"$dir\" || exit 1; " + DetectExternal + "echo STOPPED", true).Trim();
            if (result == "EXTERNAL") return true;
            if (result == "STOPPED") return false;
            throw new InvalidDataException(AppLanguage.Text("Unexpected server process status: ", "État inattendu du processus serveur : ") + result);
        }

        internal string Start()
        {
            if (HostMode.IsLocal) return LocalServerSession.For(directory).Start();
            string script = Prefix + Lock + "if " + HasSession + "; then echo MANAGED; exit 0; fi; " + DetectExternal
                // Même préparation qu'à l'installation : run.sh ou lanceur du pack adopté comme start.sh, fins de ligne corrigées, chmod +x, lanceur généré si besoin.
                + "( cd \"$dir\" && " + Form_choix_versions.PrepareLauncherShell + " ) >/dev/null || exit 1; "
                + "[ -f \"$dir/eula.txt\" ] || echo 'eula=true' > \"$dir/eula.txt\"; "
                + "script=./start.sh; "
                // Groupe de cœurs choisi dans « Répartition des cœurs » : ignoré s'il est absent ou invalide pour cette machine.
                + "launch=\"bash $script\"; if [ -s \"$dir/.serverhome-cpus\" ] && command -v taskset >/dev/null 2>&1; then cpus=$(head -n 1 \"$dir/.serverhome-cpus\" | tr -d ' \\r'); case \"$cpus\" in ''|*[!0-9,-]*) ;; *) taskset -c \"$cpus\" true 2>/dev/null && launch=\"taskset -c $cpus bash $script\";; esac; fi; "
                + "tmux new-session -d -s " + Quote(session) + " -c \"$dir\" \"$launch\" 9>&- || exit 1; echo STARTED";
            ForgetStatus();
            string result;
            try { result = Execute(script).Trim(); }
            finally { ForgetStatus(); }
            if (result != "STARTED" && result != "MANAGED" && result != "EXTERNAL") throw new InvalidDataException(AppLanguage.Text("Unexpected start response: ", "Réponse inattendue au démarrage : ") + result);
            return result;
        }

        // Lecture seule : explique pourquoi le serveur s'est arrêté juste après le démarrage (lanceur cassé, fichier manquant, Java absent...).
        internal string DiagnoseFailedStart()
        {
            if (HostMode.IsLocal) return null;
            string script = "dir=$(readlink -f -- " + Quote(directory) + ") || exit 1; cd \"$dir\" || exit 1; s=start.sh; [ -f \"$s\" ] || s=run.sh; "
                + "if [ ! -f \"$s\" ]; then echo '" + AppLanguage.Text("No start.sh or run.sh found", "Aucun start.sh ni run.sh trouvé") + "'; else "
                + "n=$(tr -cd '\\r' < \"$s\" | wc -c); [ \"$n\" -eq 0 ] || echo '" + AppLanguage.Text("Windows line endings (CRLF) in the launcher", "Fins de ligne Windows (CRLF) dans le lanceur") + "'; "
                + "bash -n \"$s\" 2>&1 | head -n 3; "
                + "for a in $(grep -o '@[^ \"]*' \"$s\" | tr -d '@'); do [ -f \"$a\" ] || echo \"" + AppLanguage.Text("Missing file: ", "Fichier manquant : ") + "$a\"; done; "
                + "for j in $(grep -o '[A-Za-z0-9_./-]*\\.jar' \"$s\" | sort -u); do [ -f \"$j\" ] || echo \"" + AppLanguage.Text("Missing file: ", "Fichier manquant : ") + "$j\"; done; fi; "
                + "if command -v java >/dev/null 2>&1; then echo \"Java : $(java -version 2>&1 | head -n 1)\"; else echo '" + AppLanguage.Text("Java was not found in the PATH", "Java introuvable dans le PATH") + "'; fi; "
                + "echo \"--- $s\"; head -n 12 \"$s\" 2>/dev/null; exit 0";
            return Execute(script, true).Trim();
        }

        internal void InstallUploadedMod(string temporaryPath, string destination, string launchPath, string launchHash, string logHash, string loaderSelectionPath, string loaderSelectionHash)
        {
            if (HostMode.IsLocal) { LocalServerSession.For(directory).InstallUploadedMod(temporaryPath, destination, launchPath, launchHash, logHash, loaderSelectionPath, loaderSelectionHash); return; }
            string selectionCheck = loaderSelectionPath == null ? string.Empty
                : "[ \"$(sha256sum -- " + Quote(loaderSelectionPath) + " | cut -d ' ' -f1)\" = " + Quote(loaderSelectionHash) + " ] || { echo 'Loader selection changed; try again.' >&2; exit 1; }; ";
            string script = Prefix + Lock
                + "if " + HasSession + "; then echo 'Stop this server before installing the mod.' >&2; exit 1; fi; "
                + "pids=$(pgrep -x java); code=$?; if [ \"$code\" -ne 0 ] && [ \"$code\" -ne 1 ]; then echo 'Cannot inspect Java processes.' >&2; exit 1; fi; "
                + "for pid in $pids; do cwd=$(readlink -f -- /proc/$pid/cwd 2>/dev/null) || { [ ! -d /proc/$pid ] && continue; echo 'Cannot inspect a Java process.' >&2; exit 1; }; "
                + "if [ \"$cwd\" = \"$dir\" ]; then echo 'Stop this server before installing the mod.' >&2; exit 1; fi; done; "
                + "[ \"$(sha256sum -- " + Quote(launchPath) + " | cut -d ' ' -f1)\" = " + Quote(launchHash) + " ] || { echo 'Launch script changed; try again.' >&2; exit 1; }; "
                + (logHash == null
                    ? "[ ! -e \"$dir/logs/latest.log\" ] || { echo 'Server log changed; try again.' >&2; exit 1; }; "
                    : "[ \"$(sha256sum -- \"$dir/logs/latest.log\" | cut -d ' ' -f1)\" = " + Quote(logHash) + " ] || { echo 'Server log changed; try again.' >&2; exit 1; }; ")
                + selectionCheck
                + "ln -- " + Quote(temporaryPath) + " " + Quote(destination) + " || { echo 'Could not install mod; destination may already exist.' >&2; exit 1; }; echo INSTALLED";
            if (Execute(script).Trim() != "INSTALLED") throw new InvalidDataException(AppLanguage.Text("Unexpected mod installation response.", "Réponse inattendue à l’installation du mod."));
        }

        internal void InstallCollector(string temporaryPath, string destination, string startupLog)
        {
            if (HostMode.IsLocal) { LocalServerSession.For(directory).InstallCollector(temporaryPath, destination, startupLog); return; }
            string hash;
            using (var sha = System.Security.Cryptography.SHA256.Create())
                hash = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(startupLog))).Replace("-", "").ToLowerInvariant();
            string script = Prefix + Lock
                + "if " + HasSession + "; then echo 'Stop the server before installing the collector.' >&2; exit 1; fi; "
                + "pids=$(pgrep -x java); code=$?; if [ \"$code\" -ne 0 ] && [ \"$code\" -ne 1 ]; then echo 'Cannot inspect Java processes.' >&2; exit 1; fi; "
                + "for pid in $pids; do cwd=$(readlink -f -- /proc/$pid/cwd 2>/dev/null) || { [ ! -d /proc/$pid ] && continue; echo 'Cannot inspect a Java process.' >&2; exit 1; }; "
                + "if [ \"$cwd\" = \"$dir\" ]; then echo 'Stop the server before installing the collector.' >&2; exit 1; fi; done; "
                + "[ \"$(sha256sum -- \"$dir/logs/latest.log\" | cut -d ' ' -f1)\" = " + Quote(hash) + " ] || { echo 'Startup log changed; retry detection.' >&2; exit 1; }; "
                + "parent=$(dirname -- " + Quote(destination) + "); [ -d \"$parent\" ] && [ ! -L \"$parent\" ] || { echo 'Collector destination is not a regular directory.' >&2; exit 1; }; "
                + "for file in \"$dir/mods\"/serverhome-anticheat*.jar \"$dir/plugins\"/serverhome-anticheat*.jar; do [ -e \"$file\" ] || [ -L \"$file\" ] || continue; [ -f \"$file\" ] && [ ! -L \"$file\" ] || { echo 'An existing collector is not a regular file; remove it manually.' >&2; exit 1; }; rm -f -- \"$file\" || { echo 'The existing collector could not be removed.' >&2; exit 1; }; done; "
                + "ln -- " + Quote(temporaryPath) + " " + Quote(destination) + " || { echo 'Collector destination already exists or cannot be written.' >&2; exit 1; }; echo INSTALLED";
            if (Execute(script).Trim() != "INSTALLED") throw new InvalidDataException(AppLanguage.Text("Collector installation was not confirmed.", "L’installation du collecteur n’a pas été confirmée."));
        }

        internal string Send(string input)
        {
            if (HostMode.IsLocal) return LocalServerSession.For(directory).Send(input);
            if (string.IsNullOrWhiteSpace(input) || input.Any(char.IsControl)) throw new ArgumentException(AppLanguage.Text("Enter a single console command without control characters.", "Saisissez une seule commande de console sans caractères de contrôle."));
            string result;
            try
            {
                result = Execute("if ! command -v tmux >/dev/null 2>&1; then echo MISSING_TMUX; exit 0; fi; " + Prefix + Lock
                    + "if ! " + HasSession + "; then echo NO_SESSION; exit 0; fi; "
                    + "tmux send-keys -t " + Target + " -l -- " + Quote(input) + " && tmux send-keys -t " + Target + " Enter && echo SENT").Trim();
            }
            finally { ForgetStatus(); }
            return ValidateSessionResult(result);
        }

        private static string ValidateSessionResult(string result)
        {
            if (result != "SENT" && result != "NO_SESSION" && result != "MISSING_TMUX") throw new InvalidDataException(AppLanguage.Text("Unexpected server control response: ", "Réponse inattendue au contrôle du serveur : ") + result);
            return result;
        }

        internal string Capture()
        {
            if (HostMode.IsLocal) return LocalServerSession.For(directory).Capture();
            string checkSession = "check_session() { session_error=$(tmux has-session -t " + Quote("=" + session) + " 2>&1); session_code=$?; "
                + "if [ \"$session_code\" -eq 0 ]; then return 0; fi; "
                + "case \"$session_error\" in \"can't find session: \"*|\"no server running on \"*|\"error connecting to \"*\" (No such file or directory)\") return 1;; "
                + "*) printf 'Could not check tmux session: %s\\n' \"$session_error\" >&2; return 2;; esac; }; ";
            string verifySession = "check_session; session_code=$?; "
                + "if [ \"$session_code\" -eq 1 ]; then printf 'SESSION_GONE\\n'; exit 0; fi; "
                + "if [ \"$session_code\" -ne 0 ]; then exit \"$session_code\"; fi; ";
            string result = Execute(Prefix + checkSession + verifySession
                + "output=$(tmux capture-pane -p -t " + Target + " -S -500); code=$?; "
                + "if [ \"$code\" -ne 0 ]; then " + verifySession + "exit \"$code\"; fi; "
                + "printf 'CAPTURED\\n%s' \"$output\"", true);
            return ParseCaptureResponse(result);
        }

        private static string ParseCaptureResponse(string result)
        {
            if (result == "SESSION_GONE\n") return null;
            const string prefix = "CAPTURED\n";
            if (!result.StartsWith(prefix, StringComparison.Ordinal))
                throw new InvalidDataException(AppLanguage.Text("Unexpected server console capture response.", "Réponse inattendue à la capture de la console du serveur."));
            return result.Substring(prefix.Length);
        }

        internal string ForceStop()
        {
            if (HostMode.IsLocal) return LocalServerSession.For(directory).ForceStop();
            ForgetStatus();
            string result = Execute("if ! command -v tmux >/dev/null 2>&1; then echo MISSING_TMUX; exit 0; fi; " + Prefix + Lock
                + "if ! " + HasSession + "; then echo NO_SESSION; exit 0; fi; "
                + "tty=$(tmux display-message -p -t " + Target + " '#{pane_tty}') || exit 1; case \"$tty\" in /dev/pts/[0-9]*) ;; *) echo 'Unexpected terminal; refusing force stop.' >&2; exit 1;; esac; "
                + "pkill -KILL -u \"$(id -u)\" -t \"${tty#/dev/}\" -x java; code=$?; [ \"$code\" -eq 0 ] || [ \"$code\" -eq 1 ] || { echo 'Could not stop Java.' >&2; exit 1; }; "
                + "if " + HasSession + "; then tmux kill-session -t " + Quote("=" + session) + " || exit 1; fi; echo SENT").Trim();
            ForgetStatus();
            return ValidateSessionResult(result);
        }
    }

    internal sealed class RemoteServerConsole : Form
    {
        private readonly RemoteServerSession session;
        private readonly string directory;
        private readonly RichTextBox output = new RichTextBox { ReadOnly = true, ScrollBars = RichTextBoxScrollBars.Both, WordWrap = false, Dock = DockStyle.Fill };
        private readonly TextBox input = new TextBox { Dock = DockStyle.Fill };
        private readonly Label notice = new Label { Dock = DockStyle.Fill, Text = AppLanguage.Text("Checking persistent session...", "Vérification de la session persistante...") };
        private readonly Timer timer = new Timer { Interval = 3000 };
        private bool refreshing;
        private bool sending;
        private string previousOutput;
        private string currentState;
        private readonly StringBuilder externalOutput = new StringBuilder();

        internal RemoteServerConsole(RemoteServerSession session, string name, string directory)
        {
            this.session = session;
            this.directory = directory;
            Text = AppLanguage.Text("Server console - ", "Console du serveur - ") + name;
            ClientSize = new Size(800, 480);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            layout.Controls.Add(notice, 0, 0);
            layout.Controls.Add(output, 0, 1);
            layout.Controls.Add(input, 0, 2);
            Controls.Add(layout);
            input.Enabled = false;
            input.KeyDown += SendInput;
            timer.Tick += async (sender, e) => await RefreshConsoleAsync();
            Shown += async (sender, e) => { timer.Start(); await RefreshConsoleAsync(); };
            FormClosed += (sender, e) => timer.Dispose();
            UiTheme.Apply(this);
            output.BackColor = Color.Black;
            output.ForeColor = Color.FromArgb(110, 190, 220);
            output.Font = new Font("Consolas", 12F);
            input.Font = new Font("Consolas", 11F);
        }

        internal void Notify(string message) { if (!IsDisposed) notice.Text = message; }

        private async Task RefreshConsoleAsync()
        {
            if (refreshing || IsDisposed) return;
            refreshing = true;
            try
            {
                string state = await Task.Run(() => session.Status());
                string text = state == "MANAGED" ? await Task.Run(() => session.Capture()) : state == "EXTERNAL" ? externalOutput.ToString() : string.Empty;
                if (IsDisposed) return;
                if (state == "MANAGED" && text == null)
                {
                    currentState = null;
                    input.Enabled = false;
                    notice.Text = AppLanguage.Text("The persistent session ended or changed. Checking server status...", "La session persistante s’est terminée ou a changé. Vérification de l’état du serveur...");
                    return;
                }
                currentState = state;
                notice.Text = state == "MANAGED" ? AppLanguage.Text("Persistent session connected. Type a Minecraft command below and press Enter.", "Session persistante connectée. Saisissez une commande Minecraft ci-dessous et appuyez sur Entrée.")
                    : state == "EXTERNAL" ? AppLanguage.Text("External server: commands require RCON configured for this server. Responses only; live console output is unavailable.", "Serveur externe : les commandes nécessitent que RCON soit configuré pour ce serveur. Seules les réponses sont affichées ; la sortie en direct est indisponible.")
                    : state == "MISSING_TMUX" ? AppLanguage.Text("tmux is required. Accept the installation prompt or click Start to try again.", "tmux est requis. Acceptez son installation ou cliquez sur Démarrer pour réessayer.")
                    : AppLanguage.Text("Server stopped. Use Start to create a persistent session.", "Serveur arrêté. Cliquez sur Démarrer pour créer une session persistante.");
                input.Enabled = (state == "MANAGED" || state == "EXTERNAL") && !sending;
                if (text != previousOutput)
                {
                    output.Text = text.Replace("\r\n", "\n").Replace("\n", "\r\n"); previousOutput = text;
                    output.SelectionStart = output.TextLength; output.ScrollToCaret();
                }
            }
            catch (Exception ex)
            {
                if (!IsDisposed) { currentState = null; notice.Text = AppLanguage.Text("Console unavailable: ", "Console indisponible : ") + ex.Message; input.Enabled = false; }
            }
            finally { refreshing = false; }
        }

        private async void SendInput(object sender, KeyEventArgs e)
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            if (sending || string.IsNullOrWhiteSpace(input.Text)) return;
            string command = input.Text.Trim();
            if (command.Length == 0 || command.Length > 2048 || command[0] == '/' || command.Any(char.IsControl))
            {
                MessageBox.Show(this, AppLanguage.Text("Enter one Minecraft console command without a leading slash or control characters.", "Saisissez une seule commande de console Minecraft sans barre oblique initiale ni caractères de contrôle."), AppLanguage.Text("Server console", "Console du serveur"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            string mode = currentState;
            sending = true; input.Enabled = false;
            try
            {
                if (mode == "EXTERNAL")
                {
                    var settings = await Task.Run(() => ServerCommandTransport.ReadRconSettings(directory));
                    if (IsDisposed) return;
                    if (!settings.Item3 || string.IsNullOrEmpty(settings.Item2))
                    {
                        MessageBox.Show(this, AppLanguage.Text("RCON is not enabled or has no password in this server's properties. Configure RCON in Advanced options, then restart Minecraft to apply it. Alternatively, stop the old server in its original console and start it here for a persistent console.", "RCON est désactivé ou sans mot de passe dans les propriétés de ce serveur. Configurez RCON dans les options avancées puis redémarrez Minecraft pour appliquer les changements. Vous pouvez aussi arrêter l’ancien serveur dans sa console d’origine et le démarrer ici pour obtenir une console persistante."), AppLanguage.Text("RCON unavailable", "RCON indisponible"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                        return;
                    }
                    string state = await Task.Run(() => session.Status());
                    if (state != "EXTERNAL")
                    {
                        MessageBox.Show(this, AppLanguage.Text("The server state changed. No command was sent. Check the console and try again.", "L’état du serveur a changé. Aucune commande n’a été envoyée. Vérifiez la console et réessayez."), AppLanguage.Text("Server console", "Console du serveur"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    var result = await Task.Run(() => ServerCommandTransport.SendRemote(settings.Item1, settings.Item2, command));
                    if (IsDisposed) return;
                    if (!result.Item1)
                    {
                        MessageBox.Show(this, result.Item2, "RCON", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    externalOutput.Append("[RCON port ").Append(settings.Item1).Append("] > ").AppendLine(command).AppendLine(string.IsNullOrWhiteSpace(result.Item2) ? AppLanguage.Text("(No response; check the server log.)", "(Aucune réponse ; vérifiez le journal du serveur.)") : result.Item2).AppendLine();
                    if (externalOutput.Length > 100000) externalOutput.Remove(0, externalOutput.Length - 100000);
                    input.Clear();
                }
                else if (mode == "MANAGED")
                {
                    string result = await Task.Run(() => session.Send(command));
                    if (!IsDisposed)
                    {
                        if (result == "SENT") { input.Clear(); notice.Text = AppLanguage.Text("Command sent. Check the console for its result.", "Commande envoyée. Consultez la console pour son résultat."); }
                        else MessageBox.Show(this, result == "MISSING_TMUX" ? AppLanguage.Text("tmux is not installed. Click Start on the server page to install it.", "tmux n’est pas installé. Cliquez sur Démarrer sur la page du serveur pour l’installer.") : AppLanguage.Text("There is no managed session. Stop any older server through its original console, then start it from ServerHome.", "Aucune session gérée. Arrêtez tout ancien serveur depuis sa console d’origine, puis démarrez-le depuis ServerHome."), AppLanguage.Text("Server console", "Console du serveur"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                }
                else if (!IsDisposed) MessageBox.Show(this, AppLanguage.Text("The server is not ready to receive commands. Check its status before trying again.", "Le serveur n’est pas prêt à recevoir des commandes. Vérifiez son état avant de réessayer."), AppLanguage.Text("Server console", "Console du serveur"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                if (!IsDisposed) MessageBox.Show(this, AppLanguage.Text("Command could not be confirmed: ", "La commande n’a pas pu être confirmée : ") + ex.Message + AppLanguage.Text("\nCheck the server console before retrying.", "\nVérifiez la console du serveur avant de réessayer."), AppLanguage.Text("Server console", "Console du serveur"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally { sending = false; if (!IsDisposed) await RefreshConsoleAsync(); }
        }
    }

    internal sealed class Form_Plugins : Form
    {
        private const long MaximumPluginSize = 100L * 1024 * 1024;
        private static readonly System.Net.Http.HttpClient Client = CreateClient();
        private readonly string remoteDirectory;
        private readonly ComboBox loader = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Left = 170, Top = 18, Width = 180 };
        private readonly TextBox minecraftVersion = new TextBox { Left = 510, Top = 18, Width = 130 };
        private readonly TextBox search = new TextBox { Left = 18, Top = 141, Width = 455 };
        private readonly Label searchLabel = new Label { Left = 18, Top = 115, Width = 400, Text = AppLanguage.Text("Search for a plugin on Modrinth:", "Rechercher un plugin sur Modrinth :") };
        private readonly Label versionsLabel = new Label { Left = 18, Top = 337, Width = 400, Text = AppLanguage.Text("Select a compatible plugin version:", "Sélectionnez une version de plugin compatible :") };
        private readonly Button searchButton = new Button { Left = 488, Top = 137, Width = 152, Height = 30, Text = AppLanguage.Text("Search Modrinth", "Rechercher sur Modrinth") };
        private readonly ListBox results = new ListBox { Left = 18, Top = 181, Width = 455, Height = 150 };
        private readonly Button versionsButton = new Button { Left = 488, Top = 181, Width = 152, Height = 34, Text = AppLanguage.Text("Show versions", "Afficher les versions") };
        private readonly ComboBox versions = new ComboBox { Left = 18, Top = 361, Width = 455, DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly Button installButton = new Button { Left = 488, Top = 357, Width = 152, Height = 34, Text = AppLanguage.Text("Install version", "Installer la version") };
        private readonly Button importButton = new Button { Left = 18, Top = 420, Width = 210, Height = 34, Text = AppLanguage.Text("Import plugin .jar...", "Importer un plugin .jar...") };
        private readonly Button detectButton = new Button { Left = 390, Top = 420, Width = 250, Height = 34, Text = AppLanguage.Text("Detect server again", "Détecter à nouveau le serveur") };
        private readonly Button convertButton = new Button { Left = 18, Top = 465, Width = 250, Height = 34, Enabled = false, Text = AppLanguage.Text("Convert Vanilla to Paper...", "Convertir Vanilla en Paper...") };
        private readonly CheckBox confirmVanillaConversion = new CheckBox { Left = 18, Top = 505, Width = 622, Height = 43, Text = AppLanguage.Text("I understand that only official Vanilla can be converted and that Paper may change the world.", "Je comprends que seul un Vanilla officiel peut être converti et que Paper peut modifier le monde.") };
        private readonly Button backupButton = new Button { Left = 390, Top = 465, Width = 250, Height = 34, Text = AppLanguage.Text("Back up server to PC...", "Sauvegarder le serveur sur le PC...") };
        private readonly Label status = new Label { Left = 18, Top = 52, Width = 622, Height = 58, Text = AppLanguage.Text("Detecting server software and Minecraft version...", "Détection du logiciel serveur et de la version de Minecraft...") };
        private bool busy;
        private bool detecting;
        private Task<ServerDetectionResult> detectionTask;
        private string detectedLoader;
        private string detectedVersion;
        private string detectedLaunchFiles;
        private bool detectedLogIsStale;
        private string detectionIssue;

        private sealed class PluginVersionOption
        {
            public ModrinthVersion Version { get; set; }
            public string MinecraftVersion { get; set; }

            public override string ToString()
            {
                return Version.VersionNumber + " (" + Version.VersionType + ") — Minecraft " + MinecraftVersion;
            }
        }

        private sealed class ServerDetectionResult
        {
            public string Loader { get; set; }
            public string Version { get; set; }
            public string Error { get; set; }
            public string LaunchFiles { get; set; }
            public bool LogIsStale { get; set; }
            public bool InferredFromLauncher { get; set; }
        }

        [System.Runtime.Serialization.DataContract]
        private sealed class FabricModMetadata
        {
            [System.Runtime.Serialization.DataMember(Name = "id")]
            public string Id { get; set; }
            [System.Runtime.Serialization.DataMember(Name = "environment")]
            public string Environment { get; set; }
        }

        [System.Runtime.Serialization.DataContract]
        private sealed class FabricWorldEditMetadata
        {
            [System.Runtime.Serialization.DataMember(Name = "id")]
            public string Id { get; set; }
            [System.Runtime.Serialization.DataMember(Name = "environment")]
            public string Environment { get; set; }
            [System.Runtime.Serialization.DataMember(Name = "depends")]
            public Dictionary<string, string> Depends { get; set; }
            [System.Runtime.Serialization.DataMember(Name = "jars")]
            public List<FabricNestedJar> Jars { get; set; }
        }

        [System.Runtime.Serialization.DataContract]
        private sealed class FabricNestedJar
        {
            [System.Runtime.Serialization.DataMember(Name = "file")]
            public string File { get; set; }
        }

        public Form_Plugins(string remoteDirectory)
        {
            this.remoteDirectory = remoteDirectory;
            Text = AppLanguage.Text("Server plugins", "Plugins du serveur");
            ClientSize = new Size(660, 520);
            AutoScroll = true;
            AutoScrollMinSize = new Size(0, convertButton.Bottom + 16);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            Controls.Add(new Label { Left = 18, Top = 21, Width = 145, Text = AppLanguage.Text("Server software:", "Logiciel serveur :") });
            Controls.Add(loader);
            Controls.Add(new Label { Left = 364, Top = 21, Width = 140, Text = AppLanguage.Text("Minecraft version:", "Version de Minecraft :") });
            Controls.Add(minecraftVersion);
            Controls.Add(searchLabel);
            Controls.Add(search);
            Controls.Add(searchButton);
            var pluginHelp = ExtensionHelp.Button(this, () => AppLanguage.Text("Server plugins", "Plugins du serveur"));
            pluginHelp.Location = new Point(600, 100);
            Controls.Add(pluginHelp);
            Controls.Add(results);
            Controls.Add(versionsButton);
            Controls.Add(versionsLabel);
            Controls.Add(versions);
            Controls.Add(installButton);
            Controls.Add(importButton);
            Controls.Add(detectButton);
            Controls.Add(convertButton);
            Controls.Add(confirmVanillaConversion);
            Controls.Add(backupButton);
            var rconButton = new Button { Left = 18, Top = 555, Width = 250, Height = 34, Text = AppLanguage.Text("Configure RCON...", "Configurer RCON...") };
            rconButton.Click += (sender, e) => { using (var dialog = new RconSettingsDialog(remoteDirectory)) dialog.ShowDialog(this); };
            Controls.Add(rconButton);
            AutoScrollMinSize = new Size(0, rconButton.Bottom + 16);
            Controls.Add(status);
            loader.Items.AddRange(new object[] { "Paper", "Spigot", "Purpur" });
            minecraftVersion.ReadOnly = false;
            loader.SelectedIndexChanged += (sender, e) => ClearResults();
            minecraftVersion.TextChanged += (sender, e) => { ClearResults(); confirmVanillaConversion.Checked = false; };
            confirmVanillaConversion.CheckedChanged += (sender, e) => convertButton.Enabled = !busy && detectedLoader == null && confirmVanillaConversion.Checked;
            results.DrawMode = DrawMode.OwnerDrawFixed;
            results.DrawItem += DrawPluginResult;
            results.SelectedIndexChanged += (sender, e) =>
            {
                versions.Items.Clear();
                if (!busy && results.SelectedItem != null)
                    Versions_Click(sender, e);
            };
            searchButton.Click += Search_Click;
            versionsButton.Click += Versions_Click;
            installButton.Click += Install_Click;
            importButton.Click += Import_Click;
            detectButton.Click += DetectServer_Click;
            convertButton.Click += (sender, e) => VanillaPaperConversion.Start(this, remoteDirectory, minecraftVersion.Text, SetBusy, text => status.Text = text, () => DetectServer_Click(this, EventArgs.Empty));
            backupButton.Click += (sender, e) => PluginServerBackup.Start(this, remoteDirectory, SetBusy, text => status.Text = text);
            Shown += (sender, e) =>
            {
                Rectangle workArea = Screen.FromControl(this).WorkingArea;
                if (Height > workArea.Height)
                    Height = workArea.Height;
                Top = Math.Max(workArea.Top, Math.Min(Top, workArea.Bottom - Height));
                DetectServer_Click(sender, e);
            };
            FormClosing += (sender, e) => { if (busy && !detecting) e.Cancel = true; };
            installButton.Tag = UiTheme.InstallationAction;
            importButton.Tag = UiTheme.InstallationAction;
            convertButton.Tag = UiTheme.InstallationAction;
            UiTheme.Apply(this);
        }

        private static System.Net.Http.HttpClient CreateClient()
        {
            var client = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromMinutes(2) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("ServerHomeMinecraft/1.0 (server plugin manager)");
            return client;
        }

        private void ClearResults()
        {
            results.Items.Clear();
            versions.Items.Clear();
        }

        private void DrawPluginResult(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= results.Items.Count)
                return;
            e.DrawBackground();
            TextRenderer.DrawText(e.Graphics, results.GetItemText(results.Items[e.Index]), e.Font, e.Bounds,
                (e.State & DrawItemState.Selected) != 0 ? SystemColors.HighlightText : results.ForeColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            e.DrawFocusRectangle();
        }

        private bool ValidateFilters()
        {
            string version = minecraftVersion.Text.Trim();
            if (version.Length > 0 && !Regex.IsMatch(version, @"^\d+(?:\.\d+){1,2}$"))
            {
                MessageBox.Show(this, AppLanguage.Text("Enter a Minecraft version such as 1.21.1, or leave it empty to search all versions.", "Saisissez une version de Minecraft telle que 1.21.1, ou laissez vide pour rechercher toutes les versions."), "Plugins", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            return true;
        }

        private async void DetectServer_Click(object sender, EventArgs e)
        {
            if (busy) return;
            if (detectionTask != null && !detectionTask.IsCompleted)
            {
                status.Text = AppLanguage.Text("The previous detection is still finishing. Please wait before retrying.", "La détection précédente n’est pas terminée. Attendez avant de réessayer.");
                return;
            }
            detectedLoader = null;
            detectedVersion = null;
            detectedLaunchFiles = null;
            detectedLogIsStale = false;
            detectionIssue = null;
            confirmVanillaConversion.Checked = false;
            loader.SelectedIndex = -1;
            minecraftVersion.Clear();
            ClearResults();
            detecting = true;
            SetBusy(true);
            status.Text = AppLanguage.Text("Detecting server software and Minecraft version. You can close this window while it checks...", "Détection du logiciel serveur et de la version de Minecraft. Vous pouvez fermer cette fenêtre pendant la vérification...");
            try
            {
                detectionTask = Task.Run(() => DetectServer(remoteDirectory));
                Task<ServerDetectionResult> currentTask = detectionTask;
                if (await Task.WhenAny(currentTask, Task.Delay(TimeSpan.FromSeconds(45))) != currentTask)
                {
                    _ = currentTask.ContinueWith(task => { var ignored = task.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
                    if (!IsDisposed && !Disposing)
                    {
                        detectionIssue = AppLanguage.Text("Server detection timed out. Check the SSH connection, then retry.", "Délai de détection du serveur dépassé. Vérifiez la connexion SSH puis réessayez.");
                        status.Text = detectionIssue + AppLanguage.Text(" Installation requires server detection.", " La détection du serveur est requise pour l’installation.");
                    }
                    return;
                }
                ServerDetectionResult detected = await currentTask;
                if (IsDisposed || Disposing) return;
                if (!string.IsNullOrEmpty(detected.Error))
                {
                    if (!string.IsNullOrEmpty(detected.Version))
                        minecraftVersion.Text = detected.Version;
                    detectionIssue = detected.Error;
                    status.Text = detectionIssue + AppLanguage.Text(" Installation requires server detection.", " La détection du serveur est requise pour l’installation.");
                    return;
                }
                if (IsFabric(detected.Loader))
                {
                    minecraftVersion.Text = detected.Version;
                    detectionIssue = AppLanguage.Text("Fabric does not support Bukkit plugins by itself; plugin installation is disabled.", "Fabric ne prend pas en charge les plugins Bukkit à lui seul ; leur installation est désactivée.");
                    status.Text = detectionIssue;
                    return;
                }

                detectedLoader = detected.Loader;
                detectedVersion = detected.Version;
                detectedLaunchFiles = detected.LaunchFiles;
                detectedLogIsStale = detected.LogIsStale || detected.InferredFromLauncher;
                bool fabric = IsFabric(detectedLoader);
                searchLabel.Text = fabric ? AppLanguage.Text("Search for a Fabric mod on Modrinth:", "Rechercher un mod Fabric sur Modrinth :") : AppLanguage.Text("Search for a plugin on Modrinth:", "Rechercher un plugin sur Modrinth :");
                versionsLabel.Text = fabric ? AppLanguage.Text("Select a compatible mod version:", "Sélectionnez une version de mod compatible :") : AppLanguage.Text("Select a compatible plugin version:", "Sélectionnez une version de plugin compatible :");
                importButton.Text = fabric ? AppLanguage.Text("Import Fabric mod .jar...", "Importer un mod Fabric .jar...") : AppLanguage.Text("Import plugin .jar...", "Importer un plugin .jar...");
                loader.SelectedItem = detectedLoader;
                minecraftVersion.Text = detectedVersion;
                status.Text = detected.InferredFromLauncher
                    ? AppLanguage.Text("Detected ", "Détecté : ") + detectedLoader + " / Minecraft " + detectedVersion + AppLanguage.Text(" from launch information. Verify before installing.", " d’après les informations de lancement. Vérifiez avant l’installation.")
                    : detected.LogIsStale
                        ? AppLanguage.Text("Last startup: ", "Dernier démarrage : ") + detectedLoader + " / " + detectedVersion + AppLanguage.Text(". Launch files changed since; restart to verify compatibility.", ". Les fichiers de lancement ont changé depuis ; redémarrez pour vérifier la compatibilité.")
                        : AppLanguage.Text("Detected ", "Détecté : ") + detectedLoader + " / Minecraft " + detectedVersion + AppLanguage.Text(". Stop the server before installing.", ". Arrêtez le serveur avant l’installation.");
            }
            catch (Exception ex)
            {
                if (IsDisposed || Disposing) return;
                detectionIssue = AppLanguage.Text("Detection failed: ", "Échec de la détection : ") + ex.Message;
                status.Text = detectionIssue;
                MessageBox.Show(this, AppLanguage.Text("Could not identify the server: ", "Impossible d’identifier le serveur : ") + ex.Message, "Plugins", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                detecting = false;
                if (!IsDisposed && !Disposing) SetBusy(false);
            }
        }

        internal static string GetDetectedPluginLoader(string serverDirectory)
        {
            ServerDetectionResult result = DetectServer(serverDirectory);
            if (!string.IsNullOrEmpty(result.Error))
                return null;
            return result.Loader == "Paper" || result.Loader == "Spigot" || result.Loader == "Purpur" || result.Loader == "Folia" ? result.Loader : null;
        }

        internal static Tuple<string, string> GetCommandPlatform(string serverDirectory)
        {
            ServerDetectionResult result = DetectServer(serverDirectory);
            var info = new ConnectionInfo(Form_connection.IP, Form_connection.Nom_serveur,
                new PasswordAuthenticationMethod(Form_connection.Nom_serveur, Form_connection.MotDePasseGlobal)) { Timeout = TimeSpan.FromSeconds(15) };
            bool modded;
            using (var lease = SshHub.Sftp(info, 15))
            {
                var sftp = lease.Client;
                modded = Form_page_accueil.HasModpackFiles(sftp, serverDirectory);
            }
            bool plugin = result.Loader == "Paper" || result.Loader == "Spigot" || result.Loader == "Purpur" || result.Loader == "Folia";
            if (plugin && modded)
                return Tuple.Create("unknown", AppLanguage.Text("Conflicting plugin and modpack indicators; hybrid or converted server. Verify its current loader manually.", "Indicateurs de plugin et de modpack contradictoires ; serveur hybride ou converti. Vérifiez manuellement son chargeur actuel."));
            if (plugin && !result.LogIsStale)
                return Tuple.Create("plugin", result.Loader + " / Minecraft " + result.Version + (result.InferredFromLauncher ? AppLanguage.Text(" (inferred from launch files; verify after startup)", " (déduit des fichiers de lancement ; à vérifier après démarrage)") : AppLanguage.Text(" (last startup)", " (dernier démarrage)")));
            if (result.Loader == "Fabric" && !result.LogIsStale)
                return Tuple.Create("mod", "Fabric / Minecraft " + result.Version + (result.InferredFromLauncher ? AppLanguage.Text(" (inferred; verify after startup)", " (déduit ; à vérifier après démarrage)") : AppLanguage.Text(" (last startup)", " (dernier démarrage)")));
            if (modded && !result.LogIsStale)
                return Tuple.Create("mod", AppLanguage.Text("Modpack/modded files detected; exact loader and loaded mods are not verified.", "Fichiers de modpack ou de mods détectés ; le chargeur exact et les mods chargés ne sont pas vérifiés."));
            return Tuple.Create("unknown", AppLanguage.Text("Server platform could not be verified. ", "Impossible de vérifier la plateforme du serveur. ") + (result.Error ?? AppLanguage.Text("Startup information may be stale.", "Les informations de démarrage peuvent être obsolètes.")));
        }

        internal static bool IsVerifiedFabricServer(string serverDirectory)
        {
            var result = DetectServer(serverDirectory);
            return result.Loader == "Fabric" && string.IsNullOrEmpty(result.Error) && !result.LogIsStale && !result.InferredFromLauncher;
        }

        internal static Tuple<string, string> GetExtensionRuntime(string serverDirectory, string platform)
        {
            ServerDetectionResult result = DetectServer(serverDirectory);
            if (string.IsNullOrEmpty(result.Error) && !result.LogIsStale && !result.InferredFromLauncher
                && !string.IsNullOrEmpty(result.Version)
                && (platform == "plugin" && (result.Loader == "Paper" || result.Loader == "Spigot" || result.Loader == "Purpur" || result.Loader == "Folia")
                    || platform == "mod" && result.Loader == "Fabric"))
                return Tuple.Create(result.Loader.ToLowerInvariant(), result.Version);
            if (platform == "mod")
                return ChunkyModInstaller.GetDetectedRuntime(serverDirectory);
            throw new InvalidOperationException(AppLanguage.Text("Start the server once to verify its current software and Minecraft version.", "Démarrez le serveur une fois pour vérifier son logiciel et sa version Minecraft."));
        }

        private static ServerDetectionResult DetectServer(string serverDirectory)
        {
            var connectionInfo = new ConnectionInfo(Form_connection.IP, Form_connection.Nom_serveur,
                new PasswordAuthenticationMethod(Form_connection.Nom_serveur, Form_connection.MotDePasseGlobal)) { Timeout = TimeSpan.FromSeconds(15) };
            return DetectServer(serverDirectory, connectionInfo);
        }

        private static ServerDetectionResult DetectServer(string serverDirectory, ConnectionInfo connectionInfo)
        {
            using (var lease = SshHub.Sftp(connectionInfo, 15))
            {
                var sftp = lease.Client;
                string logPath = serverDirectory.TrimEnd('/') + "/logs/latest.log";
                if (!sftp.Exists(logPath))
                {
                    ServerDetectionResult fromLauncher = DetectServerFromLaunchScript(sftp, serverDirectory);
                    if (string.IsNullOrEmpty(fromLauncher.Error))
                        return fromLauncher;
                    string vanillaVersion;
                    if (VanillaPaperConversion.TryIdentifyOfficialVanilla(sftp, serverDirectory, out vanillaVersion))
                        return new ServerDetectionResult { Version = vanillaVersion, Error = AppLanguage.Text("Official Vanilla ", "Vanilla officiel ") + vanillaVersion + AppLanguage.Text(" detected. Convert to Paper before installing plugins.", " détecté. Convertissez en Paper avant d’installer des plugins.") };
                    string paperVersion;
                    string paperFingerprint;
                    if (VanillaPaperConversion.TryIdentifyOfficialPaperWithoutLog(sftp, serverDirectory, out paperVersion, out paperFingerprint))
                        return new ServerDetectionResult { Loader = "Paper", Version = paperVersion, InferredFromLauncher = true, LaunchFiles = fromLauncher.LaunchFiles + "\nverified-paper:" + paperFingerprint };
                    return fromLauncher;
                }
                var logAttributes = sftp.GetAttributes(logPath);
                if (logAttributes.Size > 10 * 1024 * 1024)
                    return new ServerDetectionResult { Error = AppLanguage.Text("The latest startup log exceeds 10 MiB. Restart the server to create a fresh log.", "Le dernier journal de démarrage dépasse 10 Mio. Redémarrez le serveur pour créer un nouveau journal.") };
                var launchFiles = sftp.ListDirectory(serverDirectory)
                    .Where(entry => entry.IsRegularFile && (entry.Name.Equals("start.sh", StringComparison.OrdinalIgnoreCase)
                        || entry.Name.Equals("start.bat", StringComparison.OrdinalIgnoreCase)
                        || entry.Name.Equals("run.bat", StringComparison.OrdinalIgnoreCase)
                        || entry.Name.Equals("run.sh", StringComparison.OrdinalIgnoreCase)
                        || entry.Name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)))
                    .OrderBy(entry => entry.Name, StringComparer.Ordinal)
                    .ToList();
                bool logIsStale = launchFiles.Any(entry => entry.LastWriteTimeUtc > logAttributes.LastWriteTimeUtc);
                string launchFileState = string.Join("\n", launchFiles.Select(entry =>
                    entry.Name.Length.ToString(CultureInfo.InvariantCulture) + ":" + entry.Name + ":"
                    + entry.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture) + ":"
                    + entry.Attributes.Size.ToString(CultureInfo.InvariantCulture)));
                // Le journal (jusqu'à 10 Mio) n'est relu que s'il ou les fichiers de lancement ont changé : la détection est appelée plusieurs fois par action.
                string cacheKey = logAttributes.Size.ToString(CultureInfo.InvariantCulture) + "|" + logAttributes.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture) + "|" + logIsStale + "|" + launchFileState;
                lock (detectionGate)
                {
                    Tuple<string, DateTime, ServerDetectionResult> hit;
                    if (detectionCache.TryGetValue(serverDirectory, out hit) && hit.Item1 == cacheKey && DateTime.UtcNow - hit.Item2 < TimeSpan.FromMinutes(2))
                        return hit.Item3;
                }
                ServerDetectionResult detected = DetectFromStartupLog(sftp, serverDirectory, logPath, launchFiles, launchFileState, logIsStale);
                lock (detectionGate)
                    detectionCache[serverDirectory] = Tuple.Create(cacheKey, DateTime.UtcNow, detected);
                return detected;
            }
        }

        private static readonly object detectionGate = new object();
        private static readonly Dictionary<string, Tuple<string, DateTime, ServerDetectionResult>> detectionCache = new Dictionary<string, Tuple<string, DateTime, ServerDetectionResult>>();

        private static ServerDetectionResult DetectFromStartupLog(SftpClient sftp, string serverDirectory, string logPath, IList<Renci.SshNet.Sftp.ISftpFile> launchFiles, string launchFileState, bool logIsStale)
        {
            {
                using (var stream = new MemoryStream())
                {
                    sftp.DownloadFile(logPath, stream);
                    if (stream.Length > 10 * 1024 * 1024)
                        return new ServerDetectionResult { Error = AppLanguage.Text("The startup log exceeds 10 MiB. Restart the server to create a fresh log.", "Le journal de démarrage dépasse 10 Mio. Redémarrez le serveur pour créer un nouveau journal.") };
                    string log = Encoding.UTF8.GetString(stream.ToArray());
                    bool hasFabricLauncher = launchFiles.Any(entry =>
                        (entry.Name.StartsWith("fabric-server-launch", StringComparison.OrdinalIgnoreCase)
                            || entry.Name.StartsWith("fabric-server-mc.", StringComparison.OrdinalIgnoreCase))
                        && entry.Name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase));
                    ServerDetectionResult result = ParseServerStartupLog(log, hasFabricLauncher);
                    if (logIsStale)
                    {
                        string paperVersion;
                        string paperFingerprint;
                        if (VanillaPaperConversion.TryIdentifyOfficialPaperWithoutLog(sftp, serverDirectory, out paperVersion, out paperFingerprint))
                            return new ServerDetectionResult { Loader = "Paper", Version = paperVersion, InferredFromLauncher = true, LaunchFiles = launchFileState + "\nverified-paper:" + paperFingerprint };
                    }
                    if (!string.IsNullOrEmpty(result.Error))
                    {
                        ServerDetectionResult fromLauncher = DetectServerFromLaunchScript(sftp, serverDirectory);
                        if (string.IsNullOrEmpty(fromLauncher.Error))
                            return fromLauncher;
                        if (!string.IsNullOrEmpty(result.Version)
                            && VanillaPaperConversion.TryIdentifyOfficialPaper(sftp, serverDirectory, result.Version, out string fingerprint))
                        {
                            return new ServerDetectionResult
                            {
                                Loader = "Paper",
                                Version = result.Version,
                                InferredFromLauncher = true,
                                LaunchFiles = launchFileState + "\nverified-paper:" + fingerprint
                            };
                        }
                    }
                    result.LogIsStale = logIsStale;
                    result.LaunchFiles = launchFileState;
                    return result;
                }
            }
        }

        private static ServerDetectionResult DetectServerFromLaunchScript(SftpClient sftp, string serverDirectory)
        {
            var launchFiles = sftp.ListDirectory(serverDirectory)
                .Where(entry => entry.IsRegularFile && (entry.Name.Equals("start.sh", StringComparison.OrdinalIgnoreCase)
                    || entry.Name.Equals("start.bat", StringComparison.OrdinalIgnoreCase)
                    || entry.Name.Equals("run.bat", StringComparison.OrdinalIgnoreCase)
                    || entry.Name.Equals("run.sh", StringComparison.OrdinalIgnoreCase)
                    || entry.Name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)))
                .OrderBy(entry => entry.Name, StringComparer.Ordinal).ToList();
            var script = launchFiles.FirstOrDefault(entry => entry.Name == "start.sh")
                ?? launchFiles.FirstOrDefault(entry => entry.Name == "run.sh")
                ?? launchFiles.FirstOrDefault(entry => entry.Name == "start.bat")
                ?? launchFiles.FirstOrDefault(entry => entry.Name == "run.bat");
            if (script == null || script.Attributes.Size > 1024 * 1024)
                return new ServerDetectionResult { Error = AppLanguage.Text("No startup log or readable startup script was found. Start the server once, then retry detection.", "Aucun journal ni script de démarrage lisible trouvé. Démarrez le serveur une fois puis relancez la détection.") };

            string content;
            using (var stream = new MemoryStream())
            {
                sftp.DownloadFile(script.FullName, stream);
                if (stream.Length > 1024 * 1024)
                    return new ServerDetectionResult { Error = AppLanguage.Text("The startup script is too large to inspect. Start the server once, then retry detection.", "Le script de démarrage est trop volumineux pour être examiné. Démarrez le serveur une fois puis relancez la détection.") };
                content = Encoding.UTF8.GetString(stream.ToArray());
            }
            ServerDetectionResult result = ParseNamedServerLauncher(content, launchFiles.Select(entry => entry.Name));
            result.LaunchFiles = string.Join("\n", launchFiles.Select(entry => entry.Name.Length.ToString(CultureInfo.InvariantCulture) + ":" + entry.Name + ":"
                + entry.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture) + ":" + entry.Attributes.Size.ToString(CultureInfo.InvariantCulture)));
            return result;
        }

        private static ServerDetectionResult ParseNamedServerLauncher(string content, IEnumerable<string> fileNames)
        {
            var candidates = new List<ServerDetectionResult>();
            foreach (string file in fileNames)
            {
                Match name = Regex.Match(file, @"^(?<loader>paper|spigot|purpur)[-_](?<version>\d+\.\d+(?:\.\d+)?)(?:[-_][A-Za-z0-9._-]+)?\.jar$", RegexOptions.IgnoreCase);
                if (!name.Success || !Regex.IsMatch(content, @"(?m)^[ \t]*(?:exec[ \t]+)?(?:[A-Za-z0-9_./-]*/)?java[ \t]+[^#'""\r\n]*?-jar[ \t]+['""]?(?:\./)?" + Regex.Escape(file) + @"(?:['"" \t\r\n]|$)"))
                    continue;
                string value = name.Groups["loader"].Value.ToLowerInvariant();
                candidates.Add(new ServerDetectionResult { Loader = char.ToUpperInvariant(value[0]) + value.Substring(1), Version = name.Groups["version"].Value, InferredFromLauncher = true });
            }
            if (candidates.Count != 1)
                return new ServerDetectionResult { Error = AppLanguage.Text("No startup log was found and the server type or version could not be determined from its launch script. Start the server once, then retry detection.", "Aucun journal de démarrage trouvé et le type ou la version du serveur n’a pas pu être déterminé depuis son script de lancement. Démarrez le serveur une fois puis relancez la détection.") };
            return candidates[0];
        }

        private static ServerDetectionResult ParseServerStartupLog(string log, bool hasFabricLauncher)
        {
            // Sous Windows, les journaux sont en CRLF : le \r empêcherait les ancres $ des expressions ci-dessous.
            log = log.Replace("\r\n", "\n");
            MatchCollection starts = Regex.Matches(log, @"(?im)^[^\r\n]*?\bStarting minecraft server version[ \t]+(?<version>\d+\.\d+(?:\.\d+)?)[ \t\r]*$");
            if (starts.Count == 0)
            {
                MatchCollection fabricStarts = Regex.Matches(log, @"(?im)^[^\r\n]*?\bLoading Minecraft[ \t]+(?<version>\d+\.\d+(?:\.\d+)?)[ \t]+with Fabric Loader\b");
                return new ServerDetectionResult
                {
                    Version = fabricStarts.Count == 0 ? null : fabricStarts[fabricStarts.Count - 1].Groups["version"].Value,
                    Error = AppLanguage.Text("The latest log does not contain a complete Minecraft server startup.", "Le dernier journal ne contient pas de démarrage complet du serveur Minecraft.")
                };
            }
            Match start = starts[starts.Count - 1];
            string startup = log.Substring(start.Index);
            Match software = Regex.Match(startup, @"(?im)^[^\r\n]*?\b(?:This server is running|Running)[ \t]+(?<loader>Paper|Spigot|Purpur|Folia)\b(?:[ \t]+version\b|[ \t]+\d)[^\r\n]*$");
            if (software.Success)
            {
                string value = software.Groups["loader"].Value;
                string name = char.ToUpperInvariant(value[0]) + value.Substring(1).ToLowerInvariant();
                return new ServerDetectionResult { Loader = name, Version = start.Groups["version"].Value };
            }

            int previousStart = starts.Count > 1 ? starts[starts.Count - 2].Index + starts[starts.Count - 2].Length : 0;
            string beforeStart = log.Substring(previousStart, start.Index - previousStart);
            MatchCollection stops = Regex.Matches(beforeStart, @"(?im)^[^\r\n]*\bStopping server\b[^\r\n]*$");
            if (stops.Count > 0)
                beforeStart = beforeStart.Substring(stops[stops.Count - 1].Index + stops[stops.Count - 1].Length);
            MatchCollection bootMessages = Regex.Matches(beforeStart, @"(?im)^[^\r\n]*?\bRunning[ \t]+(?<loader>Paper|Spigot|Purpur|Folia)[ \t]+[^\r\n]*?\bfor Minecraft[ \t]+(?<version>\d+\.\d+(?:\.\d+)?)(?![\d.])[^\r\n]*$");
            if (bootMessages.Count > 0)
            {
                Match boot = bootMessages[bootMessages.Count - 1];
                if (string.Equals(boot.Groups["version"].Value, start.Groups["version"].Value, StringComparison.Ordinal))
                {
                    string value = boot.Groups["loader"].Value.ToLowerInvariant();
                    return new ServerDetectionResult { Loader = char.ToUpperInvariant(value[0]) + value.Substring(1), Version = start.Groups["version"].Value, InferredFromLauncher = true };
                }
            }
            string currentSession = log.Substring(previousStart);
            Match fabric = Regex.Match(currentSession, @"(?im)^.*?\bLoading Minecraft\s+(?<version>\d+\.\d+(?:\.\d+)?)\s+with Fabric Loader\b.*$");
            if (fabric.Success && string.Equals(fabric.Groups["version"].Value, start.Groups["version"].Value, StringComparison.Ordinal))
                return new ServerDetectionResult { Loader = "Fabric", Version = start.Groups["version"].Value };
            if (hasFabricLauncher)
                return new ServerDetectionResult { Loader = "Fabric", Version = start.Groups["version"].Value, InferredFromLauncher = true };
            return new ServerDetectionResult { Version = start.Groups["version"].Value, Error = AppLanguage.Text("Minecraft version found, but Paper, Spigot or Purpur was not identified in the latest startup.", "Version de Minecraft trouvée, mais Paper, Spigot ou Purpur n’a pas été identifié au dernier démarrage.") };
        }

        private static bool IsFabric(string loaderName)
        {
            return string.Equals(loaderName, "Fabric", StringComparison.OrdinalIgnoreCase);
        }

        private void SetBusy(bool value)
        {
            busy = value;
            loader.Enabled = !value && detectedLoader == null;
            minecraftVersion.ReadOnly = detectedLoader != null;
            minecraftVersion.Enabled = !value;
            detectButton.Enabled = !value;
            search.Enabled = !value;
            searchButton.Enabled = !value;
            results.Enabled = !value;
            versionsButton.Enabled = !value;
            versions.Enabled = !value;
            installButton.Enabled = !value && detectedLoader != null;
            importButton.Enabled = !value && detectedLoader != null;
            confirmVanillaConversion.Enabled = !value && detectedLoader == null;
            convertButton.Enabled = !value && detectedLoader == null && confirmVanillaConversion.Checked;
            backupButton.Enabled = !value;
        }

        private static async Task<T> ReadJsonAsync<T>(string url)
        {
            using (var response = await Client.GetAsync(url))
            {
                response.EnsureSuccessStatusCode();
                using (var stream = await response.Content.ReadAsStreamAsync())
                    return (T)new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(T)).ReadObject(stream);
            }
        }

        private async void Search_Click(object sender, EventArgs e)
        {
            if (!ValidateFilters()) return;
            string query = search.Text.Trim();
            if (query.Length < 2)
            {
                MessageBox.Show(this, AppLanguage.Text("Enter at least two characters to search.", "Saisissez au moins deux caractères pour rechercher."), "Plugins", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            ClearResults();
            bool selectFirstResult = false;
            SetBusy(true);
            status.Text = AppLanguage.Text("Searching Modrinth...", "Recherche sur Modrinth...");
            try
            {
                var filters = new List<string> { "[\"project_type:plugin\"]" };
                if (loader.SelectedItem != null)
                    filters.Add("[\"categories:" + loader.Text.ToLowerInvariant() + "\"]");
                if (!string.IsNullOrWhiteSpace(minecraftVersion.Text))
                    filters.Add("[\"versions:" + minecraftVersion.Text.Trim() + "\"]");
                string facets = "[" + string.Join(",", filters) + "]";
                string url = "https://api.modrinth.com/v2/search?limit=50&query=" + Uri.EscapeDataString(query) + "&facets=" + Uri.EscapeDataString(facets);
                ModrinthSearchResponse response = await ReadJsonAsync<ModrinthSearchResponse>(url);
                foreach (ModrinthProject project in response.Hits ?? new List<ModrinthProject>())
                    if (!string.Equals(project.ServerSide, "unsupported", StringComparison.OrdinalIgnoreCase))
                        results.Items.Add(project);
                status.Text = results.Items.Count + AppLanguage.Text(" plugin(s) found. Select one to show its latest compatible version.", " plugin(s) trouvé(s). Sélectionnez-en un pour afficher sa dernière version compatible.")
                    + (detectionIssue == null ? string.Empty : " " + detectionIssue);
                selectFirstResult = results.Items.Count > 0;
            }
            catch (Exception ex)
            {
                status.Text = AppLanguage.Text("Search failed.", "Échec de la recherche.");
                MessageBox.Show(this, AppLanguage.Text("Could not search Modrinth: ", "Impossible de rechercher sur Modrinth : ") + ex.Message, "Plugins", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally { SetBusy(false); }
            results.Refresh();
            if (selectFirstResult)
                results.SelectedIndex = 0;
        }

        private async void Versions_Click(object sender, EventArgs e)
        {
            if (busy || !ValidateFilters()) return;
            if (!(results.SelectedItem is ModrinthProject project))
            {
                string message = IsFabric(detectedLoader)
                    ? AppLanguage.Text("Select a mod first.", "Sélectionnez d’abord un mod.")
                    : AppLanguage.Text("Select a plugin first.", "Sélectionnez d’abord un plugin.");
                MessageBox.Show(this, message, AppLanguage.Text("Plugins and mods", "Plugins et mods"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            versions.Items.Clear();
            string selectedLoader = loader.Text.Trim();
            string selectedMinecraft = minecraftVersion.Text.Trim();
            if (loader.SelectedItem == null || selectedMinecraft.Length == 0)
            {
                status.Text = AppLanguage.Text("Select server software and enter a Minecraft version to find a compatible plugin version.", "Sélectionnez le logiciel serveur et saisissez une version de Minecraft pour trouver une version de plugin compatible.")
                    + (detectionIssue == null ? string.Empty : " " + detectionIssue);
                return;
            }
            SetBusy(true);
            status.Text = AppLanguage.Text("Loading the latest compatible version...", "Chargement de la dernière version compatible...");
            try
            {
                string url = "https://api.modrinth.com/v2/project/" + Uri.EscapeDataString(project.ProjectId) + "/version?loaders="
                    + Uri.EscapeDataString("[\"" + selectedLoader.ToLowerInvariant() + "\"]") + "&game_versions="
                    + Uri.EscapeDataString("[\"" + selectedMinecraft + "\"]");
                List<ModrinthVersion> available = await ReadJsonAsync<List<ModrinthVersion>>(url);
                ModrinthVersion latest = null;
                DateTimeOffset latestDate = DateTimeOffset.MinValue;
                foreach (ModrinthVersion version in available)
                {
                    if (version.GameVersions == null || !version.GameVersions.Contains(selectedMinecraft)
                        || version.Loaders == null || !version.Loaders.Any(item => string.Equals(item, selectedLoader, StringComparison.OrdinalIgnoreCase))
                        || version.Files == null || !version.Files.Any(file => file.FileName != null && file.FileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)))
                        continue;
                    if (!DateTimeOffset.TryParse(version.DatePublished, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset published))
                        throw new InvalidDataException(AppLanguage.Text("Modrinth returned a compatible version without a valid publication date.", "Modrinth a renvoyé une version compatible sans date de publication valide."));
                    if (latest == null || published > latestDate)
                    {
                        latest = version;
                        latestDate = published;
                    }
                }
                if (latest != null)
                {
                    versions.Items.Add(new PluginVersionOption { Version = latest, MinecraftVersion = selectedMinecraft });
                    versions.SelectedIndex = 0;
                }
                status.Text = latest == null ? AppLanguage.Text("No compatible plugin version found for ", "Aucune version de plugin compatible trouvée pour ") + selectedLoader + " / Minecraft " + selectedMinecraft + "."
                    : AppLanguage.Text("Latest version declared compatible with ", "Dernière version déclarée compatible avec ") + selectedLoader + " / Minecraft " + selectedMinecraft + AppLanguage.Text(" selected. Check dependencies before installation.", " sélectionnée. Vérifiez les dépendances avant l’installation.");
                if (detectionIssue != null) status.Text += " " + detectionIssue;
                versions.Refresh();
            }
            catch (Exception ex)
            {
                status.Text = AppLanguage.Text("Could not load versions.", "Impossible de charger les versions.");
                MessageBox.Show(this, AppLanguage.Text("Could not retrieve plugin versions: ", "Impossible de récupérer les versions du plugin : ") + ex.Message, "Plugins", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally { SetBusy(false); }
        }

        private async void Install_Click(object sender, EventArgs e)
        {
            if (string.IsNullOrEmpty(detectedLoader) || string.IsNullOrEmpty(detectedVersion))
            {
                MessageBox.Show(this, AppLanguage.Text("Start a Paper, Spigot or Purpur server and detect it before installing a plugin.", "Démarrez un serveur Paper, Spigot ou Purpur et détectez-le avant d’installer un plugin."), "Plugins", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (!(versions.SelectedItem is PluginVersionOption selectedVersion))
            {
                string message = IsFabric(detectedLoader)
                    ? AppLanguage.Text("Select a mod version first.", "Sélectionnez d’abord une version de mod.")
                    : AppLanguage.Text("Select a plugin version first.", "Sélectionnez d’abord une version de plugin.");
                MessageBox.Show(this, message, AppLanguage.Text("Plugins and mods", "Plugins et mods"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            ModrinthVersion version = selectedVersion.Version;
            ModrinthFile file = version.Files.FirstOrDefault(item => item.Primary && item.FileName != null && item.FileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
                ?? version.Files.First(item => item.FileName != null && item.FileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase));
            if (!ConfirmInstall(file.FileName)) return;
            SetBusy(true);
            string temporary = Path.Combine(AppDataPaths.Temporary, "serverhome-plugin-" + Guid.NewGuid().ToString("N") + ".jar");
            try
            {
                status.Text = AppLanguage.Text("Downloading ", "Téléchargement de ") + (IsFabric(detectedLoader) ? "mod" : "plugin") + AppLanguage.Text(" from Modrinth...", " depuis Modrinth...");
                if (!Uri.TryCreate(file.Url, UriKind.Absolute, out Uri downloadUri) || downloadUri.Scheme != Uri.UriSchemeHttps
                    || !downloadUri.Host.Equals("cdn.modrinth.com", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(AppLanguage.Text("The plugin download URL is not the official Modrinth CDN.", "L’URL de téléchargement du plugin ne correspond pas au CDN officiel de Modrinth."));
                using (var response = await Client.GetAsync(downloadUri, System.Net.Http.HttpCompletionOption.ResponseHeadersRead))
                {
                    response.EnsureSuccessStatusCode();
                    using (var input = await response.Content.ReadAsStreamAsync())
                    using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        byte[] buffer = new byte[81920];
                        long total = 0;
                        int count;
                        while ((count = await input.ReadAsync(buffer, 0, buffer.Length)) > 0)
                        {
                            total += count;
                            if (total > MaximumPluginSize) throw new InvalidDataException(AppLanguage.Text("Plugin exceeds the 100 MiB limit.", "Le plugin dépasse la limite de 100 Mio."));
                            await output.WriteAsync(buffer, 0, count);
                        }
                    }
                }
                if (file.Hashes == null || string.IsNullOrEmpty(file.Hashes.Sha512))
                    throw new InvalidDataException(AppLanguage.Text("Modrinth did not provide a SHA-512 checksum for this plugin.", "Modrinth n’a pas fourni de somme de contrôle SHA-512 pour ce plugin."));
                using (var hash = System.Security.Cryptography.SHA512.Create())
                using (var input = File.OpenRead(temporary))
                {
                    string actual = BitConverter.ToString(hash.ComputeHash(input)).Replace("-", string.Empty);
                    if (!string.Equals(actual, file.Hashes.Sha512, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException(AppLanguage.Text("The downloaded plugin failed its Modrinth checksum.", "La somme de contrôle Modrinth du plugin téléchargé est incorrecte."));
                }
                await InstallFileAsync(temporary, file.FileName);
            }
            catch (Exception ex) { ReportError(ex); }
            finally
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); }
                catch (IOException ex) { Form_connection.LogToFile("Could not remove temporary plugin file: " + ex.Message); }
                catch (UnauthorizedAccessException ex) { Form_connection.LogToFile("Could not remove temporary plugin file: " + ex.Message); }
                SetBusy(false);
            }
        }

        private async void Import_Click(object sender, EventArgs e)
        {
            if (string.IsNullOrEmpty(detectedLoader) || string.IsNullOrEmpty(detectedVersion))
            {
                MessageBox.Show(this, AppLanguage.Text("Start a Paper, Spigot or Purpur server and detect it before importing a plugin.", "Démarrez un serveur Paper, Spigot ou Purpur et détectez-le avant d’importer un plugin."), "Plugins", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            using (var picker = new OpenFileDialog { Filter = AppLanguage.Text("Java archive (*.jar)|*.jar", "Archive Java (*.jar)|*.jar"), CheckFileExists = true, Title = IsFabric(detectedLoader) ? AppLanguage.Text("Select a Fabric server mod", "Sélectionner un mod serveur Fabric") : AppLanguage.Text("Select a Paper, Spigot or Purpur plugin", "Sélectionner un plugin Paper, Spigot ou Purpur") })
            {
                if (picker.ShowDialog(this) != DialogResult.OK || !ConfirmInstall(Path.GetFileName(picker.FileName))) return;
                SetBusy(true);
                try { await InstallFileAsync(picker.FileName, Path.GetFileName(picker.FileName)); }
                catch (Exception ex) { ReportError(ex); }
                finally { SetBusy(false); }
            }
        }

        private bool ConfirmInstall(string filename)
        {
            string staleWarning = detectedLogIsStale
                ? AppLanguage.Text("\r\n\r\nWarning: the detection may be outdated or based only on launch files. The software and version may be incorrect. Restart the server and detect again; continue only if you verified them yourself.", "\r\n\r\nAttention : la détection peut être obsolète ou fondée uniquement sur les fichiers de lancement. Le logiciel et la version peuvent être incorrects. Redémarrez le serveur et relancez la détection ; continuez uniquement si vous les avez vérifiés vous-même.")
                : string.Empty;
            string kind = IsFabric(detectedLoader) ? "mod" : "plugin";
            return MessageBox.Show(this,
                AppLanguage.Text("Install ", "Installer ") + filename + AppLanguage.Text(" on ", " sur ") + detectedLoader + " / Minecraft " + detectedVersion + AppLanguage.Text("? Modrinth results are filtered by declared compatibility. Check imported files, loader version and dependencies manually; dependencies are not installed automatically. The server must be stopped. Only install trusted files; they execute code on the server.", " ? Les résultats Modrinth sont filtrés selon la compatibilité déclarée. Vérifiez manuellement les fichiers importés, la version du chargeur et les dépendances ; celles-ci ne sont pas installées automatiquement. Le serveur doit être arrêté. N’installez que des fichiers fiables : ils exécutent du code sur le serveur.") + staleWarning,
                AppLanguage.Text("Install ", "Installer ") + kind, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        }

        private async Task InstallFileAsync(string localPath, string filename)
        {
            if (string.IsNullOrWhiteSpace(filename) || filename != Path.GetFileName(filename)
                || filename.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || !filename.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(AppLanguage.Text("Invalid plugin file name.", "Nom de fichier du plugin invalide."));
            using (var stream = new FileStream(localPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (stream.Length == 0 || stream.Length > MaximumPluginSize)
                    throw new InvalidDataException(AppLanguage.Text("The file must be between 1 byte and 100 MiB.", "Le fichier doit mesurer entre 1 octet et 100 Mio."));
                using (var archive = new ZipArchive(stream, ZipArchiveMode.Read, true))
                    ValidateServerArchive(archive, detectedLoader);
            }
            status.Text = AppLanguage.Text("Checking server and uploading ", "Vérification du serveur et envoi du ") + (IsFabric(detectedLoader) ? "mod" : "plugin") + "...";
            string expectedLoader = detectedLoader;
            string expectedVersion = detectedVersion;
            string expectedLaunchFiles = detectedLaunchFiles;
            bool acceptedStaleLog = detectedLogIsStale;
            await Task.Run(() => UploadPlugin(remoteDirectory, localPath, filename, expectedLoader, expectedVersion, expectedLaunchFiles, acceptedStaleLog));
            status.Text = AppLanguage.Text("Installed ", "Installé : ") + filename + AppLanguage.Text(". Start the server to load it; check the logs for errors or missing dependencies.", ". Démarrez le serveur pour le charger ; vérifiez les journaux pour les erreurs ou dépendances manquantes.");
        }

        internal static string RecommendedProjectId(string extension)
        {
            switch (extension)
            {
                case "Chunky": return "fALzjamp";
                case "WorldEdit": return "1u6JkXh5";
                case "EssentialsX": return "hXiIvTyT";
                case "spark": return "l6YH9Als";
                case "CoreProtect": return "Lu3KuzdV";
                case "GrimAC": return "LJNGWSvH";
                case "DimThread": return "V92cR3aK";
                default: throw new ArgumentException(AppLanguage.Text("Unsupported plugin.", "Plugin non pris en charge."), nameof(extension));
            }
        }
        internal static ModrinthVersion SelectRecommendedVersion(List<ModrinthVersion> versions, string projectId, string loader, string minecraft, bool allowBeta = false)
        {
            return (versions ?? new List<ModrinthVersion>()).Where(v => v != null && v.ProjectId == projectId && (v.VersionType == "release" || (allowBeta && v.VersionType == "beta"))
                && v.GameVersions != null && v.GameVersions.Contains(minecraft)
                && v.Loaders != null && v.Loaders.Contains(loader, StringComparer.OrdinalIgnoreCase)
                && v.Dependencies != null && !v.Dependencies.Any(d => d == null || d.Type == "required")
                && v.Files != null && v.Files.Any(f => f != null && f.Primary && f.FileName != null && f.FileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(v => v.VersionType == "release").ThenByDescending(v => v.DatePublished, StringComparer.Ordinal).FirstOrDefault();
        }
        internal static async Task<string> InstallRecommendedAsync(string directory, string extension, IProgress<string> progress)
        {
            string projectId = RecommendedProjectId(extension);
            progress?.Report(AppLanguage.Text("Checking server software and version...", "Vérification du logiciel serveur et de sa version..."));
            var state = await Task.Run(() => new RemoteServerSession(directory).Status());
            if (state != "STOPPED") throw new InvalidOperationException(AppLanguage.Text("Stop the server before installing ", "Arrêtez le serveur avant d’installer ") + extension + AppLanguage.Text("; its state is ", " ; son état est ") + state + ".");
            ServerDetectionResult detected = await Task.Run(() => DetectServer(directory));
            bool fabric = (extension == "Chunky" || extension == "WorldEdit" || extension == "spark" || extension == "GrimAC" || extension == "DimThread") && IsFabric(detected.Loader);
            if (extension == "DimThread" && !fabric)
                throw new InvalidOperationException(AppLanguage.Text("DimThread is a mod for Forge, NeoForge or Fabric. On a Paper/Spigot/Purpur server, use the Folia button of the advanced page instead.", "DimThread est un mod pour Forge, NeoForge ou Fabric. Sur un serveur Paper/Spigot/Purpur, utilisez plutôt le bouton Folia de la page avancée."));
            if (!string.IsNullOrEmpty(detected.Error) || detected.LogIsStale || detected.InferredFromLauncher ||
                (!fabric && detected.Loader != "Paper" && detected.Loader != "Spigot" && detected.Loader != "Purpur") || string.IsNullOrEmpty(detected.Version))
                throw new InvalidOperationException(AppLanguage.Text("The server type and Minecraft version could not be verified from the current startup log. ", "Le type de serveur et la version de Minecraft n’ont pas pu être vérifiés dans le journal de démarrage actuel. ") + detected.Error);
            string loaderName = detected.Loader.ToLowerInvariant();
            string url = "https://api.modrinth.com/v2/project/" + projectId + "/version?loaders="
                + Uri.EscapeDataString("[\"" + loaderName + "\"]") + "&game_versions="
                + Uri.EscapeDataString("[\"" + detected.Version + "\"]");
            progress?.Report(AppLanguage.Text("Searching for a compatible ", "Recherche d’un plugin ") + extension + AppLanguage.Text(" plugin...", " compatible..."));
            List<ModrinthVersion> versions = await ReadJsonAsync<List<ModrinthVersion>>(url);
            var version = SelectRecommendedVersion(versions, projectId, loaderName, detected.Version, extension == "DimThread");
            if (version == null) throw new InvalidOperationException(AppLanguage.Text("No compatible ", "Aucune version de ") + extension + AppLanguage.Text(" release without additional required dependencies was found for ", " compatible sans dépendances supplémentaires obligatoires trouvée pour ") + detected.Loader + " / Minecraft " + detected.Version + ".");
            var file = version.Files.First(f => f != null && f.Primary && f.FileName != null && f.FileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase));
            if (file.FileName != Path.GetFileName(file.FileName) || file.FileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new InvalidDataException(AppLanguage.Text("Invalid plugin filename.", "Nom de fichier du plugin invalide."));
            Directory.CreateDirectory(AppDataPaths.Temporary);
            string temporary = Path.Combine(AppDataPaths.Temporary, "serverhome-plugin-" + Guid.NewGuid().ToString("N") + ".jar");
            try
            {
                progress?.Report(AppLanguage.Text("Downloading and verifying ", "Téléchargement et vérification de ") + extension + " " + version.VersionNumber + "...");
                await ChunkyModInstaller.DownloadAsync(file, temporary);
                using (var archive = ZipFile.OpenRead(temporary)) ValidateServerArchive(archive, detected.Loader);
                if (fabric)
                {
                    string loaderVersion = await Task.Run(() => ReadFabricLoaderVersion(directory, detected.Version));
                    var loadedMods = extension == "spark" || extension == "DimThread" ? await Task.Run(() => ReadFabricLoadedMods(directory)) : new HashSet<string>(StringComparer.Ordinal);
                    await Task.Run(() => ValidateFabricExtension(temporary, loaderVersion, detected.Version, extension.ToLowerInvariant(), loadedMods));
                }
                progress?.Report(AppLanguage.Text("Checking installed extensions and transferring ", "Vérification des extensions installées et transfert de ") + extension + "...");
                await Task.Run(() => UploadPlugin(directory, temporary, file.FileName, detected.Loader, detected.Version, detected.LaunchFiles, false, extension));
                return AppLanguage.Text("Installed ", "Installé : ") + extension + " " + version.VersionNumber + AppLanguage.Text(" for ", " pour ") + detected.Loader + " / Minecraft " + detected.Version + AppLanguage.Text(". Start the server and check its log to confirm it loads.", ". Démarrez le serveur et consultez son journal pour confirmer son chargement.");
            }
            finally
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); }
                catch (IOException ex) { Form_connection.LogToFile("Could not remove temporary plugin file: " + ex.Message); }
                catch (UnauthorizedAccessException ex) { Form_connection.LogToFile("Could not remove temporary plugin file: " + ex.Message); }
            }
        }

        // Installe un plugin Bukkit/Paper déjà téléchargé ET vérifié (somme de contrôle) par l'appelant, avec les mêmes garde-fous que les extensions recommandées.
        internal static async Task<string> InstallVerifiedPluginAsync(string directory, string localJar, string filename, string pluginName, string pluginVersion, IProgress<string> progress)
        {
            if (!Regex.IsMatch(filename ?? "", @"^[A-Za-z0-9_.+-]+\.jar$")) throw new InvalidDataException(AppLanguage.Text("Invalid plugin filename.", "Nom de fichier du plugin invalide."));
            progress?.Report(AppLanguage.Text("Checking server software and version...", "Vérification du logiciel serveur et de sa version..."));
            var state = await Task.Run(() => new RemoteServerSession(directory).Status());
            if (state != "STOPPED") throw new InvalidOperationException(AppLanguage.Text("Stop the server before installing ", "Arrêtez le serveur avant d’installer ") + pluginName + AppLanguage.Text("; its state is ", " ; son état est ") + state + ".");
            ServerDetectionResult detected = await Task.Run(() => DetectServer(directory));
            if (!string.IsNullOrEmpty(detected.Error) || detected.LogIsStale || detected.InferredFromLauncher
                || (detected.Loader != "Paper" && detected.Loader != "Spigot" && detected.Loader != "Purpur") || string.IsNullOrEmpty(detected.Version))
                throw new InvalidOperationException(AppLanguage.Text("Geyser and Floodgate need a Paper, Spigot or Purpur server, and its type and version must be verifiable in the current startup log. ", "Geyser et Floodgate demandent un serveur Paper, Spigot ou Purpur dont le type et la version sont vérifiables dans le journal de démarrage actuel. ") + detected.Error);
            using (var archive = ZipFile.OpenRead(localJar)) ValidateServerArchive(archive, detected.Loader);
            progress?.Report(AppLanguage.Text("Checking installed extensions and transferring ", "Vérification des extensions installées et transfert de ") + pluginName + "...");
            await Task.Run(() => UploadPlugin(directory, localJar, filename, detected.Loader, detected.Version, detected.LaunchFiles, false, pluginName));
            return AppLanguage.Text("Installed ", "Installé : ") + pluginName + " " + pluginVersion + AppLanguage.Text(" for ", " pour ") + detected.Loader + " / Minecraft " + detected.Version + ".";
        }

        private static string ReadFabricLoaderVersion(string directory, string minecraftVersion)
        {
            var info = new ConnectionInfo(Form_connection.IP, Form_connection.Nom_serveur,
                new PasswordAuthenticationMethod(Form_connection.Nom_serveur, Form_connection.MotDePasseGlobal)) { Timeout = TimeSpan.FromSeconds(15) };
            using (var sftp = new SftpClient(info))
            {
                sftp.OperationTimeout = TimeSpan.FromSeconds(15);
                sftp.Connect();
                using (var stream = sftp.OpenRead(directory.TrimEnd('/') + "/logs/latest.log"))
                {
                    if (stream.Length > 10 * 1024 * 1024) throw new InvalidDataException(AppLanguage.Text("The startup log is too large to inspect.", "Le journal de démarrage est trop volumineux pour être examiné."));
                    using (var reader = new StreamReader(stream, Encoding.UTF8))
                    {
                        string log = reader.ReadToEnd();
                        var matches = Regex.Matches(log, @"(?im)^.*?\bLoading Minecraft\s+(?<mc>\d+\.\d+(?:\.\d+)?)\s+with Fabric Loader\s+(?<loader>\d+(?:\.\d+){1,3})(?:\s|$)");
                        if (matches.Count == 0 || matches[matches.Count - 1].Groups["mc"].Value != minecraftVersion)
                            throw new InvalidDataException(AppLanguage.Text("The Fabric Loader version could not be verified in the latest startup log.", "La version de Fabric Loader n’a pas pu être vérifiée dans le dernier journal de démarrage."));
                        return matches[matches.Count - 1].Groups["loader"].Value;
                    }
                }
            }
        }

        private static HashSet<string> ReadFabricLoadedMods(string directory)
        {
            var info = new ConnectionInfo(Form_connection.IP, Form_connection.Nom_serveur,
                new PasswordAuthenticationMethod(Form_connection.Nom_serveur, Form_connection.MotDePasseGlobal)) { Timeout = TimeSpan.FromSeconds(15) };
            using (var sftp = new SftpClient(info))
            {
                sftp.OperationTimeout = TimeSpan.FromSeconds(15);
                sftp.Connect();
                using (var stream = sftp.OpenRead(directory.TrimEnd('/') + "/logs/latest.log"))
                {
                    if (stream.Length > 10 * 1024 * 1024) throw new InvalidDataException(AppLanguage.Text("The startup log is too large to inspect.", "Le journal de démarrage est trop volumineux pour être examiné."));
                    using (var reader = new StreamReader(stream, Encoding.UTF8))
                    {
                        string log = reader.ReadToEnd();
                        var lists = Regex.Matches(log, @"(?im)^.*\bLoading\s+\d+\s+mods:\s*\r?\n(?<mods>(?:[\t |+\\-]*-\s*[a-z][a-z0-9_-]*\s+[^\r\n]+\r?\n)+)");
                        if (lists.Count == 0) throw new InvalidDataException(AppLanguage.Text("The loaded Fabric mod list could not be verified in the latest startup log.", "La liste des mods Fabric chargés n’a pas pu être vérifiée dans le dernier journal de démarrage."));
                        var result = new HashSet<string>(StringComparer.Ordinal);
                        foreach (Match match in Regex.Matches(lists[lists.Count - 1].Groups["mods"].Value, @"(?m)^[\t |+\\-]*-\s*(?<id>[a-z][a-z0-9_-]*)\s+"))
                            result.Add(match.Groups["id"].Value);
                        return result;
                    }
                }
            }
        }

        // Fabric « ~1.21.1 » : même version mineure, correctif supérieur ou égal.
        private static bool IsTildeCompatible(string constraint, string minecraft)
        {
            Match match = Regex.Match(constraint ?? "", @"^\s*~\s*(?<v>\d+\.\d+(?:\.\d+)?)\s*$");
            return match.Success && Version.TryParse(match.Groups["v"].Value, out Version min) && Version.TryParse(minecraft, out Version actual)
                && actual >= min && actual.Major == min.Major && actual.Minor == min.Minor;
        }

        // Un serveur de cette version de Minecraft ne peut pas tourner avec un Java plus ancien que le minimum requis.
        private static bool IsJavaRequirementMet(string constraint, string minecraft)
        {
            Match match = Regex.Match(constraint ?? "", @"^\s*>=\s*(?<n>\d+)\s*$");
            return match.Success && int.Parse(match.Groups["n"].Value, CultureInfo.InvariantCulture) <= FoliaSetup.RequiredJava(minecraft);
        }

        private static void ValidateFabricExtension(string file, string loaderVersion, string minecraftVersion, string modId, HashSet<string> loadedMods)
        {
            using (var archive = ZipFile.OpenRead(file))
            {
                var entry = archive.GetEntry("fabric.mod.json");
                if (entry == null || entry.Length > 1024 * 1024) throw new InvalidDataException(AppLanguage.Text("Invalid Fabric metadata.", "Métadonnées Fabric invalides."));
                FabricWorldEditMetadata metadata;
                using (var stream = entry.Open())
                {
                    var serializer = new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(FabricWorldEditMetadata),
                        new System.Runtime.Serialization.Json.DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true });
                    metadata = (FabricWorldEditMetadata)serializer.ReadObject(stream);
                }
                if (metadata == null || metadata.Id != modId || metadata.Depends == null || !metadata.Depends.ContainsKey("fabricloader") || metadata.Environment == "client")
                    throw new InvalidDataException(modId + AppLanguage.Text(" Fabric metadata could not be verified.", " : les métadonnées Fabric n’ont pas pu être vérifiées."));
                string loaderConstraint = metadata.Depends["fabricloader"];
                var match = Regex.Match(loaderConstraint ?? "", @"^\s*>=\s*(?<version>\d+(?:\.\d+){1,3})\s*$");
                if (!match.Success || !Version.TryParse(loaderVersion, out Version actual) || !Version.TryParse(match.Groups["version"].Value, out Version required) || actual < required)
                    throw new InvalidDataException(AppLanguage.Text("The installed Fabric Loader does not satisfy ", "Le Fabric Loader installé ne satisfait pas à la condition vérifiée de ") + modId + AppLanguage.Text("'s verified loader requirement: ", " : ") + loaderConstraint);
                var bundled = new HashSet<string>(StringComparer.Ordinal);
                foreach (var nested in metadata.Jars ?? new List<FabricNestedJar>())
                {
                    var jar = nested == null || string.IsNullOrEmpty(nested.File) ? null : archive.GetEntry(nested.File);
                    if (jar == null || jar.Length > 20 * 1024 * 1024) throw new InvalidDataException(AppLanguage.Text("Invalid bundled Fabric dependency.", "Dépendance Fabric incluse invalide."));
                    using (var data = new MemoryStream())
                    {
                        using (var input = jar.Open()) input.CopyTo(data);
                        data.Position = 0;
                        using (var inner = new ZipArchive(data, ZipArchiveMode.Read))
                        {
                            var nestedMetadata = inner.GetEntry("fabric.mod.json");
                            if (nestedMetadata == null || nestedMetadata.Length > 1024 * 1024) throw new InvalidDataException(AppLanguage.Text("Invalid bundled Fabric dependency metadata.", "Métadonnées de dépendance Fabric incluse invalides."));
                            using (var input = nestedMetadata.Open())
                            {
                                var value = (FabricModMetadata)new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(FabricModMetadata)).ReadObject(input);
                                if (value == null || string.IsNullOrEmpty(value.Id)) throw new InvalidDataException(AppLanguage.Text("Bundled Fabric dependency has no mod ID.", "La dépendance Fabric incluse n’a pas d’identifiant de mod."));
                                bundled.Add(value.Id);
                            }
                        }
                    }
                }
                foreach (var dependency in metadata.Depends)
                {
                    if (dependency.Key == "fabricloader") continue;
                    if (dependency.Key == "minecraft" && (dependency.Value == minecraftVersion || IsTildeCompatible(dependency.Value, minecraftVersion))) continue;
                    if (dependency.Key == "java" && IsJavaRequirementMet(dependency.Value, minecraftVersion)) continue;
                    if (dependency.Value != "*" || (!bundled.Contains(dependency.Key) && !loadedMods.Contains(dependency.Key)))
                        throw new InvalidDataException(AppLanguage.Text("Cannot verify required Fabric dependency ", "Impossible de vérifier la dépendance Fabric requise ") + dependency.Key + " (" + dependency.Value + AppLanguage.Text("). Start the server with the required dependencies, then stop it and try again.", "). Démarrez le serveur avec les dépendances requises, puis arrêtez-le et réessayez."));
                }
            }
        }

        private static void ValidateServerArchive(ZipArchive archive, string serverLoader)
        {
            if (!IsFabric(serverLoader))
            {
                if (archive.GetEntry("plugin.yml") == null && archive.GetEntry("paper-plugin.yml") == null)
                    throw new InvalidDataException(AppLanguage.Text("This jar does not contain plugin.yml or paper-plugin.yml; it is not a supported Bukkit/Paper plugin.", "Ce jar ne contient ni plugin.yml ni paper-plugin.yml ; ce n’est pas un plugin Bukkit/Paper pris en charge."));
                return;
            }

            ZipArchiveEntry metadataEntry = archive.GetEntry("fabric.mod.json");
            if (metadataEntry == null || metadataEntry.Length > 1024 * 1024)
                throw new InvalidDataException(AppLanguage.Text("This jar has no valid Fabric metadata, or its metadata exceeds 1 MiB.", "Ce jar ne contient pas de métadonnées Fabric valides ou elles dépassent 1 Mio."));
            FabricModMetadata metadata;
            using (Stream contents = metadataEntry.Open())
                metadata = (FabricModMetadata)new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(FabricModMetadata)).ReadObject(contents);
            if (metadata == null || string.IsNullOrWhiteSpace(metadata.Id))
                throw new InvalidDataException(AppLanguage.Text("The Fabric mod metadata has no mod ID.", "Les métadonnées du mod Fabric n’ont pas d’identifiant de mod."));
            if (string.Equals(metadata.Environment, "client", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(AppLanguage.Text("This Fabric mod is marked client-only and cannot be installed on a server.", "Ce mod Fabric est marqué comme réservé au client et ne peut pas être installé sur un serveur."));
            if (!string.IsNullOrEmpty(metadata.Environment) && metadata.Environment != "*" && !string.Equals(metadata.Environment, "server", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(AppLanguage.Text("The Fabric mod declares an unrecognized environment: ", "Le mod Fabric déclare un environnement non reconnu : ") + metadata.Environment);
        }

        private static void UploadPlugin(string remoteDirectory, string localPath, string filename, string expectedLoader, string expectedVersion, string expectedLaunchFiles, bool acceptedStaleLog, string extension = null)
        {
            var session = new RemoteServerSession(remoteDirectory);
            session.WithControlLock(() => UploadPluginLocked(session, remoteDirectory, localPath, filename, expectedLoader, expectedVersion, expectedLaunchFiles, acceptedStaleLog, extension));
        }

        private static void UploadPluginLocked(RemoteServerSession session, string remoteDirectory, string localPath, string filename, string expectedLoader, string expectedVersion, string expectedLaunchFiles, bool acceptedStaleLog, string extension)
        {
            string state = session.Status();
            if (state != "STOPPED") throw new InvalidOperationException(AppLanguage.Text("Stop the selected server before installing extensions. Current state: ", "Arrêtez le serveur sélectionné avant d’installer des extensions. État actuel : ") + state);
            ServerDetectionResult currentServer = DetectServer(remoteDirectory);
            if (!string.IsNullOrEmpty(currentServer.Error))
                throw new InvalidOperationException(currentServer.Error);
            if (!string.Equals(currentServer.Loader, expectedLoader, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(currentServer.Version, expectedVersion, StringComparison.Ordinal)
                || !string.Equals(currentServer.LaunchFiles, expectedLaunchFiles, StringComparison.Ordinal)
                || ((currentServer.LogIsStale || currentServer.InferredFromLauncher) && !acceptedStaleLog))
                throw new InvalidOperationException(AppLanguage.Text("The server launch files or detected version changed. Detect it again before installing.", "Les fichiers de lancement ou la version détectée du serveur ont changé. Relancez la détection avant l’installation."));
            var connectionInfo = new ConnectionInfo(Form_connection.IP, Form_connection.Nom_serveur,
                new PasswordAuthenticationMethod(Form_connection.Nom_serveur, Form_connection.MotDePasseGlobal));
            string pluginDirectory = remoteDirectory.TrimEnd('/') + (IsFabric(expectedLoader) ? "/mods" : "/plugins");
            string temporaryPath = pluginDirectory + "/.serverhome-plugin-" + Guid.NewGuid().ToString("N") + ".tmp";
            string destination = pluginDirectory + "/" + filename;
            using (var ssh = new SshClient(connectionInfo))
            using (var sftp = new SftpClient(connectionInfo))
            {
                ssh.Connect();
                sftp.Connect();
                if (!sftp.Exists(pluginDirectory))
                    sftp.CreateDirectory(pluginDirectory);
                if (!sftp.GetAttributes(pluginDirectory).IsDirectory || sftp.GetAttributes(pluginDirectory).IsSymbolicLink)
                    throw new IOException(AppLanguage.Text("The plugins path is not a regular directory.", "Le chemin des plugins n’est pas un dossier ordinaire."));
                if (extension != null)
                {
                    string pluginName = extension == "EssentialsX" ? "Essentials" : extension;
                    foreach (var entry in sftp.ListDirectory(pluginDirectory).Where(item => item.IsRegularFile && item.Name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)))
                    {
                        using (var input = sftp.OpenRead(entry.FullName))
                        using (var archive = new ZipArchive(input, ZipArchiveMode.Read))
                        {
                            if (IsFabric(expectedLoader))
                            {
                                var modMetadata = archive.GetEntry("fabric.mod.json");
                                if (modMetadata != null)
                                {
                                    if (modMetadata.Length > 1024 * 1024) throw new InvalidDataException(AppLanguage.Text("Mod metadata is too large: ", "Métadonnées du mod trop volumineuses : ") + entry.Name);
                                    using (var inputMetadata = modMetadata.Open())
                                    {
                                        var mod = (FabricModMetadata)new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(FabricModMetadata)).ReadObject(inputMetadata);
                                        if (mod != null && string.Equals(mod.Id, extension, StringComparison.OrdinalIgnoreCase))
                                            throw new InvalidOperationException(extension + AppLanguage.Text(" is already present in ", " est déjà présent dans ") + entry.Name + AppLanguage.Text(". No file was replaced.", ". Aucun fichier n’a été remplacé."));
                                    }
                                }
                            }
                            foreach (string metadataName in new[] { "plugin.yml", "paper-plugin.yml" })
                            {
                                var metadata = archive.GetEntry(metadataName);
                                if (metadata == null) continue;
                                if (metadata.Length > 1024 * 1024) throw new InvalidDataException(AppLanguage.Text("Plugin metadata is too large: ", "Métadonnées du plugin trop volumineuses : ") + entry.Name);
                                using (var reader = new StreamReader(metadata.Open()))
                                    if (Regex.IsMatch(reader.ReadToEnd(), @"(?im)^\s*name\s*:\s*['"" ]*" + Regex.Escape(pluginName) + @"['"" ]*(?:#.*)?$"))
                                        throw new InvalidOperationException(extension + AppLanguage.Text(" is already present in ", " est déjà présent dans ") + entry.Name + AppLanguage.Text(". No file was replaced.", ". Aucun fichier n’a été remplacé."));
                            }
                        }
                    }
                }
                if (sftp.Exists(destination))
                    throw new IOException(AppLanguage.Text("A plugin with this filename already exists. It was not overwritten.", "Un plugin portant ce nom existe déjà. Il n’a pas été écrasé."));
                try
                {
                    using (var input = new FileStream(localPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                        sftp.UploadFile(input, temporaryPath, false);
                    string finalState = session.Status();
                    if (finalState != "STOPPED") throw new InvalidOperationException(AppLanguage.Text("The selected server is no longer stopped. Current state: ", "Le serveur sélectionné n’est plus arrêté. État actuel : ") + finalState);
                    ServerDetectionResult finalServer = DetectServer(remoteDirectory);
                    if (!string.IsNullOrEmpty(finalServer.Error) || !string.Equals(finalServer.Loader, expectedLoader, StringComparison.OrdinalIgnoreCase)
                        || !string.Equals(finalServer.Version, expectedVersion, StringComparison.Ordinal)
                        || !string.Equals(finalServer.LaunchFiles, expectedLaunchFiles, StringComparison.Ordinal)
                        || ((finalServer.LogIsStale || finalServer.InferredFromLauncher) && !acceptedStaleLog))
                        throw new InvalidOperationException(AppLanguage.Text("The server detection changed during upload. Detect it again before installing.", "La détection du serveur a changé pendant l’envoi. Relancez-la avant l’installation."));
                    var move = ssh.RunCommand("ln -- " + Quote(temporaryPath) + " " + Quote(destination));
                    if (move.ExitStatus != 0)
                        throw new IOException(AppLanguage.Text("Could not install the plugin (the destination may already exist): ", "Impossible d’installer le plugin (la destination existe peut-être déjà) : ") + move.Error);
                }
                finally
                {
                    if (sftp.Exists(temporaryPath)) sftp.DeleteFile(temporaryPath);
                }
            }
        }

        private static string Quote(string value)
        {
            return "'" + value.Replace("'", "'\\''") + "'";
        }

        private void ReportError(Exception ex)
        {
            status.Text = AppLanguage.Text("Plugin installation failed.", "Échec de l’installation du plugin.");
            MessageBox.Show(this, AppLanguage.Text("Could not install the plugin: ", "Impossible d’installer le plugin : ") + ex.Message, "Plugins", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
