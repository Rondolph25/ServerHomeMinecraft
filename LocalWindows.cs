using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using Renci.SshNet;

namespace ProjetInfo
{
    internal sealed class FormeServeurFichier : Form
    {
        internal static string DossierServeurs { get { return LocalPaths.Servers; } }
        private readonly Action<Form> naviguer;
        private readonly ListBox serversList = new ListBox();
        private readonly Button openButton = new Button { Text = AppLanguage.Text("Open Server", "Ouvrir le serveur") };
        private readonly Button createButton = new Button { Text = AppLanguage.Text("Create / Import", "Créer / Importer") };
        private readonly Button deleteButton = new Button { Text = AppLanguage.Text("Delete", "Supprimer"), Name = "btn_delete" };
        private readonly Button backButton = new Button { Text = AppLanguage.Text("Back to Home", "Retour à l’accueil"), Name = "btn_retour" };

        public FormeServeurFichier(Action<Form> navigate)
        {
            naviguer = navigate ?? throw new ArgumentNullException(nameof(navigate));
            Text = AppLanguage.Text("Local Windows Servers", "Serveurs Windows locaux");
            ClientSize = new Size(900, 640);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            Directory.CreateDirectory(DossierServeurs);
            var title = new Label { Text = AppLanguage.Text("Your Minecraft Servers", "Vos serveurs Minecraft"), Dock = DockStyle.Fill, Font = new Font("Segoe UI", 20, FontStyle.Bold), TextAlign = ContentAlignment.MiddleCenter };
            serversList.Dock = DockStyle.Fill;
            serversList.DoubleClick += (s, e) => OpenSelectedServer();
            createButton.Size = new Size(180, 42);
            createButton.Click += CreateButton_Click;
            openButton.Size = new Size(160, 42);
            openButton.Click += (s, e) => OpenSelectedServer();
            deleteButton.Size = new Size(140, 42);
            deleteButton.Click += DeleteButton_Click;
            backButton.Size = new Size(180, 42);
            backButton.Click += (s, e) => Close();
            var buttons = new FlowLayoutPanel { AutoSize = true, Anchor = AnchorStyles.None, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Padding = new Padding(8) };
            buttons.Controls.AddRange(new Control[] { createButton, openButton, deleteButton, backButton });
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(36), ColumnCount = 1, RowCount = 3 };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 76));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 76));
            layout.Controls.Add(title, 0, 0);
            layout.Controls.Add(serversList, 0, 1);
            layout.Controls.Add(buttons, 0, 2);
            Controls.Add(layout);
            RefreshServers();
            UiTheme.Apply(this);
        }

        private void RefreshServers()
        {
            serversList.Items.Clear();
            if (!Directory.Exists(DossierServeurs))
                return;
            foreach (string directory in Directory.GetDirectories(DossierServeurs).OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
                serversList.Items.Add(Path.GetFileName(directory));
            if (serversList.Items.Count > 0 && serversList.SelectedIndex < 0)
                serversList.SelectedIndex = 0;
        }

        private void CreateButton_Click(object sender, EventArgs e)
        {
            var setup = new FormeChoixVersion(createdPath =>
            {
                RefreshServers();
                if (!string.IsNullOrEmpty(createdPath))
                    serversList.SelectedItem = Path.GetFileName(createdPath);
            });
            naviguer(setup);
        }

        private void OpenSelectedServer()
        {
            if (serversList.SelectedItem == null)
                return;
            string path = Path.Combine(DossierServeurs, serversList.SelectedItem.ToString());
            if (!Directory.Exists(path))
            {
                RefreshServers();
                return;
            }
            naviguer(new FormeAccueilServeur(path, naviguer));
        }

        private void DeleteButton_Click(object sender, EventArgs e)
        {
            if (serversList.SelectedItem == null)
                return;
            string path = Path.Combine(DossierServeurs, serversList.SelectedItem.ToString());
            if (MessageBox.Show(this, AppLanguage.Text("Permanently delete this server, including its worlds, mods, and logs?\r\n\r\n", "Supprimer définitivement ce serveur, y compris ses mondes, mods et journaux ?\r\n\r\n") + path, AppLanguage.Text("Delete Local Server", "Supprimer le serveur local"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;
            try
            {
                Directory.Delete(path, true);
                RefreshServers();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, AppLanguage.Text("Could not delete the server folder:\r\n", "Impossible de supprimer le dossier du serveur :\r\n") + ex.Message, AppLanguage.Text("Delete Failed", "Échec de la suppression"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }

    internal sealed class FormeChoixVersion : Form
    {
        private const string ManifestUrl = "https://launchermeta.mojang.com/mc/game/version_manifest.json";
        private readonly Action<string> serveurCree;
        private readonly TextBox nameInput = new TextBox { MaxLength = 48 };
        private readonly ComboBox versionInput = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly ComboBox typeInput = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly ComboBox softwareInput = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly TextBox importPathInput = new TextBox { ReadOnly = true };
        private readonly Button browseButton = new Button { Text = AppLanguage.Text("Browse...", "Parcourir...") };
        private readonly CheckBox eulaInput = new CheckBox { Text = AppLanguage.Text("I accept the Minecraft End User License Agreement", "J’accepte le contrat de licence utilisateur final de Minecraft"), AutoSize = true };
        private readonly Label statusLabel = new Label { Text = AppLanguage.Text("Loading official Minecraft versions...", "Chargement des versions officielles de Minecraft..."), AutoEllipsis = true };
        private readonly Button createButton = new Button { Text = AppLanguage.Text("Create", "Créer"), Name = "btn_create" };
        private readonly Button cancelButton = new Button { Text = AppLanguage.Text("Cancel", "Annuler"), DialogResult = DialogResult.Cancel, AutoSize = true };
        private readonly Dictionary<string, string> versionUrls = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> versionOrder = new List<string>();
        private string createdPath;
        private bool setupInProgress;
        internal string CheminCree => createdPath;

        public FormeChoixVersion(Action<string> onServerCreated)
        {
            serveurCree = onServerCreated ?? throw new ArgumentNullException(nameof(onServerCreated));
            Text = AppLanguage.Text("Create or Import a Server", "Créer ou importer un serveur");
            ClientSize = new Size(600, 420);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(16), ColumnCount = 2, RowCount = 8 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 170));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
            typeInput.Items.AddRange(new object[] { AppLanguage.Text("New Server", "Nouveau serveur"), AppLanguage.Text("New Server + World", "Nouveau serveur + monde"), AppLanguage.Text("Import Server Folder", "Importer un dossier de serveur"), AppLanguage.Text("Create Modpack Folder", "Créer un dossier de modpack") });
            typeInput.SelectedIndex = 0;
            softwareInput.Items.AddRange(new object[] { "Vanilla", "Paper", "Folia", "Fabric", "Forge", "NeoForge" });
            softwareInput.SelectedIndex = 0;
            var browsePanel = new Panel { Dock = DockStyle.Fill };
            importPathInput.Dock = DockStyle.Fill;
            browseButton.Dock = DockStyle.Right;
            browseButton.Width = 90;
            browsePanel.Controls.Add(importPathInput);
            browsePanel.Controls.Add(browseButton);
            layout.Controls.Add(MakeLabel(AppLanguage.Text("Server Name", "Nom du serveur")), 0, 0);
            layout.Controls.Add(nameInput, 1, 0);
            layout.Controls.Add(MakeLabel(AppLanguage.Text("Installation Type", "Type d’installation")), 0, 1);
            layout.Controls.Add(typeInput, 1, 1);
            layout.Controls.Add(MakeLabel(AppLanguage.Text("Server software", "Logiciel serveur")), 0, 2);
            layout.Controls.Add(softwareInput, 1, 2);
            layout.Controls.Add(MakeLabel(AppLanguage.Text("Minecraft Version", "Version de Minecraft")), 0, 3);
            layout.Controls.Add(versionInput, 1, 3);
            layout.Controls.Add(MakeLabel(AppLanguage.Text("World / Server Folder", "Dossier du monde / serveur")), 0, 4);
            layout.Controls.Add(browsePanel, 1, 4);
            layout.Controls.Add(eulaInput, 1, 5);
            layout.Controls.Add(statusLabel, 0, 6);
            layout.SetColumnSpan(statusLabel, 2);
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
            buttons.Controls.Add(createButton);
            buttons.Controls.Add(cancelButton);
            layout.Controls.Add(buttons, 0, 7);
            layout.SetColumnSpan(buttons, 2);
            Controls.Add(layout);
            typeInput.SelectedIndexChanged += (s, e) => UpdateTypeControls();
            softwareInput.SelectedIndexChanged += async (s, e) => await RefreshVersionsAsync();
            browseButton.Click += BrowseButton_Click;
            createButton.Click += CreateButton_Click;
            cancelButton.Click += (s, e) => Close();
            AcceptButton = createButton;
            CancelButton = cancelButton;
            FormClosing += (s, e) => { if (setupInProgress) e.Cancel = true; };
            Shown += LoadVersionsAsync;
            UpdateTypeControls();
            UiTheme.Apply(this);
        }

        private static Label MakeLabel(string text) => new Label { Text = text, AutoSize = true, Anchor = AnchorStyles.Left, TextAlign = ContentAlignment.MiddleLeft };

        private async void CreateButton_Click(object sender, EventArgs e)
        {
            if (!ValidateInputs()) return;
            setupInProgress = true;
            createButton.Enabled = false;
            cancelButton.Enabled = false;
            ControlBox = false;
            try
            {
                await CreateServerAsync();
                setupInProgress = false;
                serveurCree(createdPath);
                Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, AppLanguage.Text("Could not create the local server:\r\n", "Impossible de créer le serveur local :\r\n") + ex.Message, AppLanguage.Text("Setup failed", "Échec de la configuration"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                statusLabel.Text = AppLanguage.Text("Setup failed. Correct the problem and try again.", "Échec de la configuration. Corrigez le problème et réessayez.");
            }
            finally
            {
                setupInProgress = false;
                if (!IsDisposed)
                {
                    createButton.Enabled = true;
                    cancelButton.Enabled = true;
                    ControlBox = true;
                }
            }
        }

        private void UpdateTypeControls()
        {
            bool imported = typeInput.SelectedIndex == 2;
            bool world = typeInput.SelectedIndex == 1;
            bool modpackDestination = typeInput.SelectedIndex == 3;
            browseButton.Enabled = imported || world;
            softwareInput.Enabled = !imported && !modpackDestination;
            versionInput.Enabled = !imported && !modpackDestination;
            eulaInput.Enabled = true;
            importPathInput.Text = string.Empty;
            statusLabel.Text = imported
                ? AppLanguage.Text("Select an existing server folder (Forge/Fabric/Vanilla files are copied).", "Sélectionnez un dossier de serveur existant (les fichiers Forge/Fabric/Vanilla sont copiés).")
                : modpackDestination ? AppLanguage.Text("Creates an empty destination; install the pack from the server dashboard.", "Crée un dossier vide ; installez le pack depuis le tableau de bord du serveur.")
                : world ? AppLanguage.Text("Select a world folder; it will be copied into the server.", "Sélectionnez un dossier de monde ; il sera copié dans le serveur.") : AppLanguage.Text("Downloads the right server version and the right Java automatically.", "Télécharge automatiquement la bonne version du serveur et le bon Java.");
        }

        private void BrowseButton_Click(object sender, EventArgs e)
        {
            using (var picker = new FolderBrowserDialog { Description = typeInput.SelectedIndex == 1 ? AppLanguage.Text("Select the Minecraft world folder", "Sélectionnez le dossier du monde Minecraft") : AppLanguage.Text("Select the existing server / modpack folder", "Sélectionnez le dossier du serveur / modpack existant") })
                if (picker.ShowDialog(this) == DialogResult.OK)
                    importPathInput.Text = picker.SelectedPath;
        }

        private async void LoadVersionsAsync(object sender, EventArgs e)
        {
            try
            {
                using (var client = new HttpClient())
                {
                    client.Timeout = TimeSpan.FromSeconds(30);
                    string json = await client.GetStringAsync(ManifestUrl);
                    var matches = Regex.Matches(json, "\\\"id\\\"\\s*:\\s*\\\"([^\\\"]+)\\\"\\s*,\\s*\\\"type\\\"\\s*:\\s*\\\"release\\\"\\s*,\\s*\\\"url\\\"\\s*:\\s*\\\"([^\\\"]+)\\\"");
                    foreach (Match match in matches)
                    {
                        string version = match.Groups[1].Value;
                        versionUrls[version] = match.Groups[2].Value;
                        versionOrder.Add(version);
                    }
                }
                if (IsDisposed || Disposing) return;
                await RefreshVersionsAsync();
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !Disposing)
                    statusLabel.Text = AppLanguage.Text("Could not load versions: ", "Impossible de charger les versions : ") + ex.Message;
            }
        }

        private int versionRequest;

        // Chaque logiciel (Paper, Fabric, Forge...) ne prend en charge que certaines versions : la liste est relue à chaque changement.
        private async Task RefreshVersionsAsync()
        {
            if (versionOrder.Count == 0) return;
            int request = ++versionRequest;
            var software = (LocalSoftware)softwareInput.SelectedIndex;
            string previous = versionInput.SelectedItem as string;
            versionInput.Enabled = false;
            statusLabel.Text = AppLanguage.Text("Loading ", "Chargement des versions de ") + LocalServerSoftware.Label(software) + "...";
            try
            {
                List<string> versions = await LocalServerSoftware.VersionsAsync(software, versionOrder);
                if (request != versionRequest || IsDisposed || Disposing) return;
                // Vanilla : uniquement les versions que Mojang publie ; les autres : celles du logiciel, présentes dans le manifeste.
                versions = versions.Where(v => versionUrls.ContainsKey(v)).ToList();
                versionInput.Items.Clear();
                versionInput.Items.AddRange(versions.Cast<object>().ToArray());
                if (versionInput.Items.Count > 0)
                    versionInput.SelectedIndex = previous != null && versions.Contains(previous) ? versions.IndexOf(previous) : 0;
                statusLabel.Text = versions.Count == 0
                    ? AppLanguage.Text("No compatible version found.", "Aucune version compatible trouvée.")
                    : AppLanguage.Text("Versions loaded. The right Java is downloaded automatically.", "Versions chargées. Le bon Java est téléchargé automatiquement.");
            }
            catch (Exception ex)
            {
                if (request == versionRequest && !IsDisposed && !Disposing)
                    statusLabel.Text = AppLanguage.Text("Could not load versions: ", "Impossible de charger les versions : ") + ex.Message;
            }
            finally
            {
                if (request == versionRequest && !IsDisposed && !Disposing)
                    versionInput.Enabled = typeInput.SelectedIndex != 2 && typeInput.SelectedIndex != 3;
            }
        }

        private void Report(string text)
        {
            if (IsDisposed || Disposing) return;
            if (InvokeRequired) { try { BeginInvoke(new Action<string>(Report), text); } catch (InvalidOperationException) { } return; }
            statusLabel.Text = text;
        }

        private bool ValidateInputs()
        {
            string name = nameInput.Text.Trim();
            if (name.Length == 0 || !Regex.IsMatch(name, "^[A-Za-z0-9 _.-]{1,48}$") || name == "." || name == "..")
            {
                MessageBox.Show(this, AppLanguage.Text("Use a server name containing only letters, numbers, spaces, dots, underscores or hyphens.", "Utilisez un nom de serveur contenant uniquement des lettres, chiffres, espaces, points, tirets bas ou tirets."), AppLanguage.Text("Invalid server name", "Nom de serveur invalide"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            if (Directory.Exists(Path.Combine(FormeServeurFichier.DossierServeurs, name)))
            {
                MessageBox.Show(this, AppLanguage.Text("A local server with this name already exists.", "Un serveur local porte déjà ce nom."), AppLanguage.Text("Server exists", "Serveur existant"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            if (typeInput.SelectedIndex != 2 && typeInput.SelectedIndex != 3 && versionInput.SelectedItem == null)
            {
                MessageBox.Show(this, AppLanguage.Text("Wait for the official version list to load, then select a Minecraft release.", "Attendez le chargement des versions officielles, puis sélectionnez une version de Minecraft."), AppLanguage.Text("Version required", "Version requise"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            if ((typeInput.SelectedIndex == 1 || typeInput.SelectedIndex == 2) && (string.IsNullOrWhiteSpace(importPathInput.Text) || !Directory.Exists(importPathInput.Text)))
            {
                MessageBox.Show(this, AppLanguage.Text("Select a valid folder to import.", "Sélectionnez un dossier valide à importer."), AppLanguage.Text("Folder required", "Dossier requis"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            if (!eulaInput.Checked)
            {
                MessageBox.Show(this, AppLanguage.Text("You must accept the Minecraft EULA before creating or importing a server.", "Vous devez accepter le contrat de licence Minecraft avant de créer ou d’importer un serveur."), AppLanguage.Text("EULA required", "Contrat de licence requis"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            return true;
        }

        public async Task<string> CreateServerAsync()
        {
            string serverName = nameInput.Text.Trim();
            createdPath = Path.Combine(FormeServeurFichier.DossierServeurs, serverName);
            createButton.Enabled = false;
            versionInput.Enabled = false;
            try
            {
                Directory.CreateDirectory(createdPath);
                if (typeInput.SelectedIndex == 2)
                {
                    statusLabel.Text = AppLanguage.Text("Copying existing server files...", "Copie des fichiers du serveur existant...");
                    await Task.Run(() => LocalServerFiles.CopyDirectory(importPathInput.Text, createdPath));
                }
                else if (typeInput.SelectedIndex != 3)
                {
                    string version = versionInput.SelectedItem.ToString();
                    var software = (LocalSoftware)softwareInput.SelectedIndex;
                    string vanillaUrl = software == LocalSoftware.Vanilla ? await ResolveVanillaServerUrlAsync(version) : null;
                    await LocalServerSoftware.InstallAsync(software, version, createdPath, vanillaUrl, Report);
                    File.WriteAllText(Path.Combine(createdPath, "eula.txt"), "eula=true" + Environment.NewLine);
                    if (typeInput.SelectedIndex == 1)
                    {
                        string worldPath = importPathInput.Text;
                        string destination = Path.Combine(createdPath, "world");
                        if (Directory.Exists(destination)) Directory.Delete(destination, true);
                        await Task.Run(() => LocalServerFiles.CopyDirectory(worldPath, destination));
                    }
                }

                if (!File.Exists(Path.Combine(createdPath, "server.properties")))
                    LocalServerFiles.CreateDefaultProperties(createdPath);
                File.WriteAllText(Path.Combine(createdPath, "eula.txt"), "eula=true" + Environment.NewLine);
                LocalServerFiles.EnsureStartScript(createdPath);
                statusLabel.Text = AppLanguage.Text("Server files are ready.", "Les fichiers du serveur sont prêts.");
                return createdPath;
            }
            catch (Exception setupException)
            {
                if (Directory.Exists(createdPath))
                {
                    try { Directory.Delete(createdPath, true); }
                    catch (Exception cleanupException)
                    {
                        throw new AggregateException(AppLanguage.Text("Setup failed and the incomplete server folder could not be removed.", "La configuration a échoué et le dossier incomplet du serveur n’a pas pu être supprimé."), setupException, cleanupException);
                    }
                }
                throw;
            }
            finally
            {
                createButton.Enabled = true;
                versionInput.Enabled = typeInput.SelectedIndex != 2 && typeInput.SelectedIndex != 3;
            }
        }

        private async Task<string> ResolveVanillaServerUrlAsync(string version)
        {
            if (!versionUrls.TryGetValue(version, out string metadataUrl))
                throw new InvalidOperationException(AppLanguage.Text("The selected version was not found in the official manifest.", "La version sélectionnée est absente du manifeste officiel."));
            string metadata = await LocalDownloads.GetStringAsync(metadataUrl);
            Match serverMatch = Regex.Match(metadata, "\\\"server\\\"\\s*:\\s*\\{[^}]*\\\"url\\\"\\s*:\\s*\\\"([^\\\"]+)\\\"");
            if (!serverMatch.Success)
                throw new InvalidOperationException(AppLanguage.Text("Mojang did not publish a vanilla server JAR for version ", "Mojang n’a pas publié de JAR de serveur Vanilla pour la version ") + version + ".");
            return serverMatch.Groups[1].Value;
        }

        }

    internal sealed class FormeParametresServeur : Form
    {
        private readonly string propertiesPath;
        private readonly TextBox world = new TextBox { MaxLength = 64 };
        private readonly TextBox motd = new TextBox { MaxLength = 256 };
        private readonly NumericUpDown players = new NumericUpDown { Minimum = 1, Maximum = 1000, Value = 20 };
        private readonly NumericUpDown ram = new NumericUpDown { Minimum = 0.5M, Maximum = 256M, Increment = 0.5M, DecimalPlaces = 1, Value = 4M };
        private readonly NumericUpDown renderDistance = new NumericUpDown { Minimum = 2, Maximum = 32, Value = 10 };
        private readonly NumericUpDown simulationDistance = new NumericUpDown { Minimum = 2, Maximum = 32, Value = 8 };
        private readonly ComboBox difficulty = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly CheckBox commandBlocks = new CheckBox { Text = AppLanguage.Text("Enable Command Blocks", "Activer les blocs de commande"), AutoSize = true };
        private readonly Button deleteWorld = new Button { Text = AppLanguage.Text("Delete World Save...", "Supprimer la sauvegarde du monde..."), AutoSize = true, Anchor = AnchorStyles.Left };
        private readonly Label ramLimitStatus = new Label { AutoEllipsis = true, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
        private readonly Label diskSize = new Label { Text = AppLanguage.Text("Calculating...", "Calcul en cours..."), AutoEllipsis = true, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
        private readonly Dictionary<string, string> values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly bool serveurEnCours;

        public FormeParametresServeur(string path, bool serveurEnCours = false)
        {
            propertiesPath = path;
            this.serveurEnCours = serveurEnCours;
            decimal safeRam = LocalServerFiles.GetMaximumSafeRamGiB();
            ram.Maximum = Math.Max(ram.Minimum, safeRam);
            ram.Enabled = !serveurEnCours && safeRam >= ram.Minimum;
            ramLimitStatus.Text = safeRam < ram.Minimum
                ? AppLanguage.Text("This PC has less than 8.5 GiB available for a safe server allocation.", "Ce PC dispose de moins de 8,5 Gio pour une allocation sûre au serveur.")
                : AppLanguage.Text("Maximum server RAM: ", "RAM maximale du serveur : ") + safeRam.ToString("0.0", CultureInfo.InvariantCulture) + AppLanguage.Text(" GiB (8 GiB reserved for Windows).", " Gio (8 Gio réservés à Windows).");
            deleteWorld.Enabled = !serveurEnCours;
            Text = AppLanguage.Text("Server Settings", "Paramètres du serveur");
            ClientSize = new Size(580, 510);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            difficulty.FormattingEnabled = true;
            difficulty.Format += AppLanguage.FormatDifficulty;
            difficulty.Items.AddRange(new object[] { "peaceful", "easy", "normal", "hard" });
            LoadCurrentProperties();
            var table = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(16), ColumnCount = 2, RowCount = 12 };
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 44));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 56));
            table.Controls.Add(PropertyLabel(AppLanguage.Text("World Name", "Nom du monde")), 0, 0); table.Controls.Add(world, 1, 0);
            table.Controls.Add(PropertyLabel(AppLanguage.Text("Server List Description (MOTD)", "Description dans la liste des serveurs (MOTD)")), 0, 1); table.Controls.Add(motd, 1, 1);
            table.Controls.Add(PropertyLabel(AppLanguage.Text("Maximum Players", "Nombre maximal de joueurs")), 0, 2); table.Controls.Add(players, 1, 2);
            table.Controls.Add(PropertyLabel(AppLanguage.Text("Maximum RAM (GiB)", "RAM maximale (Gio)")), 0, 3); table.Controls.Add(ram, 1, 3);
            table.Controls.Add(PropertyLabel(AppLanguage.Text("View Distance", "Distance de vue")), 0, 4); table.Controls.Add(renderDistance, 1, 4);
            table.Controls.Add(PropertyLabel(AppLanguage.Text("Simulation Distance", "Distance de simulation")), 0, 5); table.Controls.Add(simulationDistance, 1, 5);
            table.Controls.Add(PropertyLabel(AppLanguage.Text("Difficulty", "Difficulté")), 0, 6); table.Controls.Add(difficulty, 1, 6);
            table.Controls.Add(PropertyLabel(AppLanguage.Text("Command Blocks", "Blocs de commande")), 0, 7); table.Controls.Add(commandBlocks, 1, 7);
            table.Controls.Add(PropertyLabel(AppLanguage.Text("Server files (GiB)", "Fichiers du serveur (Gio)")), 0, 8); table.Controls.Add(diskSize, 1, 8);
            table.Controls.Add(ramLimitStatus, 0, 9); table.SetColumnSpan(ramLimitStatus, 2);
            table.Controls.Add(deleteWorld, 0, 10); table.SetColumnSpan(deleteWorld, 2);
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
            var save = new Button { Text = AppLanguage.Text("Save", "Enregistrer"), AutoSize = true };
            var cancel = new Button { Text = AppLanguage.Text("Cancel", "Annuler"), DialogResult = DialogResult.Cancel, AutoSize = true };
            var advanced = new Button { Text = AppLanguage.Text("Edit all properties...", "Modifier toutes les propriétés..."), AutoSize = true };
            buttons.Controls.Add(save); buttons.Controls.Add(cancel); buttons.Controls.Add(advanced);
            table.Controls.Add(buttons, 0, 11); table.SetColumnSpan(buttons, 2);
            Controls.Add(table);
            Shown += async (s, e) => await RefreshDiskSizeAsync();
            advanced.Click += (s, e) =>
            {
                if (MessageBox.Show(this, AppLanguage.Text("Saving in the full editor will reload these simple settings and discard their unsaved changes. Continue?", "Enregistrer dans l’éditeur complet rechargera ces paramètres simples et annulera leurs modifications non enregistrées. Continuer ?"), AppLanguage.Text("Advanced properties", "Propriétés avancées"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                    return;
                using (var editor = AdvancedPropertiesEditor.ForLocal(propertiesPath))
                    if (editor.ShowDialog(this) == DialogResult.OK)
                    {
                        try { values.Clear(); LoadCurrentProperties(); }
                        catch (Exception ex) { MessageBox.Show(this, AppLanguage.Text("Could not reload server settings: ", "Impossible de recharger les paramètres du serveur : ") + ex.Message, AppLanguage.Text("Server properties", "Propriétés du serveur"), MessageBoxButtons.OK, MessageBoxIcon.Error); Close(); }
                    }
            };
            deleteWorld.Click += async (s, e) => await DeleteWorldAsync();
            save.Click += Save_Click;
            cancel.Click += (s, e) => Close();
            AcceptButton = save; CancelButton = cancel;
            UiTheme.Apply(this);
        }

        private static Label PropertyLabel(string text) => new Label { Text = text, AutoSize = true, Anchor = AnchorStyles.Left, TextAlign = ContentAlignment.MiddleLeft };

        private async Task RefreshDiskSizeAsync()
        {
            diskSize.Text = AppLanguage.Text("Calculating...", "Calcul en cours...");
            try
            {
                long bytes = await Task.Run(() => CalculateDirectorySize(Path.GetDirectoryName(propertiesPath)));
                if (!IsDisposed && !Disposing)
                    diskSize.Text = (bytes / 1073741824d).ToString("0.000", CultureInfo.CurrentCulture) + AppLanguage.Text(" GiB (file sizes)", " Gio (taille des fichiers)");
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
            {
                if (!IsDisposed && !Disposing)
                    diskSize.Text = AppLanguage.Text("Unavailable: ", "Indisponible : ") + ex.Message;
            }
        }

        private static long CalculateDirectorySize(string root)
        {
            long total = 0;
            var pending = new Stack<string>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                foreach (string entry in Directory.EnumerateFileSystemEntries(pending.Pop()))
                {
                    FileAttributes attributes = File.GetAttributes(entry);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                        continue;
                    if ((attributes & FileAttributes.Directory) != 0)
                        pending.Push(entry);
                    else
                        total = checked(total + new FileInfo(entry).Length);
                }
            }
            return total;
        }

        private void LoadCurrentProperties()
        {
            foreach (string line in File.ReadAllLines(propertiesPath))
            {
                if (line.StartsWith("#") || !line.Contains("=")) continue;
                int split = line.IndexOf('=');
                values[line.Substring(0, split).Trim()] = line.Substring(split + 1).Trim();
            }
            world.Text = values.ContainsKey("level-name") ? values["level-name"] : "world";
            motd.Text = values.ContainsKey("motd") ? values["motd"] : "A Minecraft Server";
            players.Value = 20;
            renderDistance.Value = 10;
            simulationDistance.Value = 8;
            if (int.TryParse(values.ContainsKey("max-players") ? values["max-players"] : "20", out int maxPlayers)) players.Value = Math.Max(players.Minimum, Math.Min(players.Maximum, maxPlayers));
            if (int.TryParse(values.ContainsKey("view-distance") ? values["view-distance"] : "10", out int render)) renderDistance.Value = Math.Max(renderDistance.Minimum, Math.Min(renderDistance.Maximum, render));
            if (int.TryParse(values.ContainsKey("simulation-distance") ? values["simulation-distance"] : "8", out int simulation)) simulationDistance.Value = Math.Max(simulationDistance.Minimum, Math.Min(simulationDistance.Maximum, simulation));
            string jvmArgumentsPath = Path.Combine(Path.GetDirectoryName(propertiesPath), "user_jvm_args.txt");
            if (File.Exists(jvmArgumentsPath))
            {
                Match allocation = Regex.Match(File.ReadAllText(jvmArgumentsPath), @"(?m)^\s*-Xmx(?<amount>[0-9]+(?:\.[0-9]+)?)(?<unit>[MG])\s*$", RegexOptions.IgnoreCase);
                if (allocation.Success && decimal.TryParse(allocation.Groups["amount"].Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal amount))
                    ram.Value = Math.Max(ram.Minimum, Math.Min(ram.Maximum, allocation.Groups["unit"].Value.Equals("M", StringComparison.OrdinalIgnoreCase) ? amount / 1024M : amount));
            }
            string selected = values.ContainsKey("difficulty") ? values["difficulty"] : "easy";
            difficulty.SelectedItem = new[] { "peaceful", "easy", "normal", "hard" }.Contains(selected, StringComparer.OrdinalIgnoreCase) ? selected.ToLowerInvariant() : "easy";
            commandBlocks.Checked = values.ContainsKey("enable-command-block") && values["enable-command-block"].Equals("true", StringComparison.OrdinalIgnoreCase);
        }

        private async Task DeleteWorldAsync()
        {
            if (serveurEnCours)
            {
                MessageBox.Show(this, AppLanguage.Text("Stop the server before deleting its world save.", "Arrêtez le serveur avant de supprimer la sauvegarde de son monde."), AppLanguage.Text("Delete World", "Supprimer le monde"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            string worldName = values.ContainsKey("level-name") ? values["level-name"] : "world";
            if (string.IsNullOrWhiteSpace(worldName) || worldName == "." || worldName == ".." || Path.GetFileName(worldName) != worldName)
            {
                MessageBox.Show(this, AppLanguage.Text("The configured world name is not safe; the save will not be deleted.", "Le nom du monde configuré n’est pas sûr ; la sauvegarde ne sera pas supprimée."), AppLanguage.Text("Delete World", "Supprimer le monde"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            string worldPath = Path.Combine(Path.GetDirectoryName(propertiesPath), worldName);
            if (!Directory.Exists(worldPath))
            {
                MessageBox.Show(this, AppLanguage.Text("No world save was found at this location: ", "Aucune sauvegarde de monde trouvée à cet emplacement : ") + worldPath, AppLanguage.Text("Delete World", "Supprimer le monde"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (MessageBox.Show(this, AppLanguage.Text("Permanently delete the world save '", "Supprimer définitivement la sauvegarde du monde « ") + worldName + AppLanguage.Text("'? This action cannot be undone.", " » ? Cette action est irréversible."), AppLanguage.Text("Delete World", "Supprimer le monde"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;

            deleteWorld.Enabled = false;
            try
            {
                await Task.Run(() => Directory.Delete(worldPath, true));
                MessageBox.Show(this, AppLanguage.Text("The world save was deleted.", "La sauvegarde du monde a été supprimée."), AppLanguage.Text("Delete World", "Supprimer le monde"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                await RefreshDiskSizeAsync();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, AppLanguage.Text("Could not delete the world save: ", "Impossible de supprimer la sauvegarde du monde : ") + ex.Message, AppLanguage.Text("Delete World", "Supprimer le monde"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                if (!IsDisposed)
                    deleteWorld.Enabled = !serveurEnCours;
            }
        }

        private void Save_Click(object sender, EventArgs e)
        {
            if (ram.Enabled && ram.Value > LocalServerFiles.GetMaximumSafeRamGiB())
            {
                MessageBox.Show(this, AppLanguage.Text("The selected RAM exceeds the current limit after reserving 8 GiB for Windows.", "La RAM sélectionnée dépasse la limite actuelle après réservation de 8 Gio pour Windows."), AppLanguage.Text("RAM Limit", "Limite de RAM"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            string worldName = world.Text.Trim();
            if (!Regex.IsMatch(worldName, "^[A-Za-z0-9 _.-]{1,64}$") || worldName == "." || worldName == "..")
            {
                MessageBox.Show(this, AppLanguage.Text("Enter a valid world folder name.", "Saisissez un nom de dossier de monde valide."), AppLanguage.Text("Invalid world name", "Nom de monde invalide"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            values["level-name"] = worldName;
            values["motd"] = motd.Text.Trim();
            if (values["motd"].Length == 0)
                values["motd"] = "A Minecraft Server";
            values["max-players"] = players.Value.ToString(CultureInfo.InvariantCulture);
            values["difficulty"] = difficulty.SelectedItem.ToString();
            values["enable-command-block"] = commandBlocks.Checked ? "true" : "false";
            values["view-distance"] = renderDistance.Value.ToString(CultureInfo.InvariantCulture);
            values["simulation-distance"] = simulationDistance.Value.ToString(CultureInfo.InvariantCulture);
            var lines = File.Exists(propertiesPath) ? File.ReadAllLines(propertiesPath).ToList() : new List<string>();
            foreach (string key in new[] { "level-name", "motd", "max-players", "difficulty", "enable-command-block", "view-distance", "simulation-distance" })
            {
                int index = lines.FindIndex(propertyLine => !propertyLine.StartsWith("#") && propertyLine.StartsWith(key + "=", StringComparison.OrdinalIgnoreCase));
                string line = key + "=" + values[key];
                if (index >= 0) lines[index] = line;
                else lines.Add(line);
            }
            File.WriteAllLines(propertiesPath, lines);
            if (ram.Enabled)
            {
                string jvmArgumentsPath = Path.Combine(Path.GetDirectoryName(propertiesPath), "user_jvm_args.txt");
                string jvmArguments = File.Exists(jvmArgumentsPath) ? File.ReadAllText(jvmArgumentsPath) : string.Empty;
                var jvmLines = jvmArguments.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None)
                    .Where(line => !Regex.IsMatch(line, @"^\s*-Xm[sx][0-9]+(?:\.[0-9]+)?[kKmMgG]?\s*$"))
                    .ToList();
                int maxMemoryMb = decimal.ToInt32(ram.Value * 1024M);
                int initialMemoryMb = decimal.ToInt32(Math.Min(1M, ram.Value) * 1024M);
                jvmLines.Insert(0, "-Xmx" + maxMemoryMb.ToString(CultureInfo.InvariantCulture) + "M");
                jvmLines.Insert(0, "-Xms" + initialMemoryMb.ToString(CultureInfo.InvariantCulture) + "M");
                File.WriteAllText(jvmArgumentsPath, string.Join(Environment.NewLine, jvmLines).TrimEnd() + Environment.NewLine);
            }
            DialogResult = DialogResult.OK;
            Close();
        }
    }

    internal sealed class FormeAccueilServeur : Form
    {
        private readonly string serverDirectory;
        private readonly RichTextBox console = new RichTextBox { ReadOnly = true, WordWrap = false, DetectUrls = false };
        private readonly TextBox commandInput = new TextBox();
        private readonly ListBox onlinePlayers = new ListBox();
        private readonly ListBox offlinePlayers = new ListBox();
        private readonly Label status = new Label { Text = AppLanguage.Text("Stopped", "Arrêté") };
        private readonly Label metrics = new Label { Text = AppLanguage.Text("CPU: --   Memory: --", "CPU : --   Mémoire : --") };
        private readonly FlowLayoutPanel cpuCorePanel = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoScroll = true };
        private readonly System.Windows.Forms.Timer refreshTimer = new System.Windows.Forms.Timer { Interval = 3000 };
        private Process serverProcess;
        private bool metricsInProgress;
        private bool closingAfterStop;
        private readonly HashSet<string> known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> online = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> deathsByPlayer = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private DateTime latestLogLastWriteUtc = DateTime.MinValue;
        private long latestLogLength = -1;
        private static readonly Regex JoinPattern = new Regex(@"(?<name>[A-Za-z0-9_]{1,16})(?:\[[^\]]+\])?\s+(?:joined the game|logged in with entity id)", RegexOptions.IgnoreCase);
        private static readonly Regex LeavePattern = new Regex(@"(?<name>[A-Za-z0-9_]{1,16})\s+(?:left the game|lost connection:)", RegexOptions.IgnoreCase);
        private static readonly Regex PlayerCacheEntryPattern = new Regex(@"\{[^{}]*\}", RegexOptions.Singleline);
        private static readonly Regex PlayerUuidPattern = new Regex(@"""uuid""\s*:\s*""(?<uuid>[0-9a-fA-F-]+)""", RegexOptions.IgnoreCase);
        private static readonly Regex PlayerNamePattern = new Regex(@"""name""\s*:\s*""(?<name>[A-Za-z0-9_]{1,16})""", RegexOptions.IgnoreCase);
        private static readonly Regex PlayerDeathStatisticPattern = new Regex(@"""minecraft:custom""\s*:\s*\{(?<stats>[^}]*)\}", RegexOptions.Singleline);
        private static readonly Regex DeathCountPattern = new Regex(@"""minecraft:deaths""\s*:\s*(?<count>\d+)", RegexOptions.IgnoreCase);

        private readonly Action<Form> naviguer;

        public FormeAccueilServeur(string path, Action<Form> navigate)
        {
            serverDirectory = path;
            naviguer = navigate ?? throw new ArgumentNullException(nameof(navigate));
            Text = AppLanguage.Text("Local Server - ", "Serveur local - ") + Path.GetFileName(path);
            ClientSize = new Size(900, 640);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            var title = new Label { Text = Path.GetFileName(path), Dock = DockStyle.Top, Height = 44, Font = new Font("Segoe UI", 16, FontStyle.Bold), TextAlign = ContentAlignment.MiddleCenter };
            var left = new Panel { Dock = DockStyle.Left, Width = 185, Padding = new Padding(8) };
            var right = new Panel { Dock = DockStyle.Right, Width = 235, Padding = new Padding(10) };
            var center = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8) };
            var back = new Button { Text = AppLanguage.Text("Back", "Retour"), Dock = DockStyle.Top, Height = 38, Name = "btn_retour" };
            var start = new Button { Text = AppLanguage.Text("Start", "Démarrer"), Dock = DockStyle.Top, Height = 42 };
            var restart = new Button { Text = AppLanguage.Text("Restart", "Redémarrer"), Dock = DockStyle.Top, Height = 42 };
            var stop = new Button { Text = AppLanguage.Text("Stop", "Arrêter"), Dock = DockStyle.Top, Height = 42, Name = "btn_stop" };
            var force = new Button { Text = AppLanguage.Text("Force Stop", "Forcer l’arrêt"), Dock = DockStyle.Top, Height = 42, Name = "btn_kill" };
            var edit = new Button { Text = AppLanguage.Text("Settings", "Paramètres"), Dock = DockStyle.Top, Height = 42 };
            var update = new Button { Text = AppLanguage.Text("Install / Update", "Installer / Mettre à jour"), Dock = DockStyle.Top, Height = 42 };
            var logs = new Button { Text = AppLanguage.Text("Export Logs", "Exporter les journaux"), Dock = DockStyle.Top, Height = 42 };
            status.Dock = DockStyle.Top; status.Height = 30; status.TextAlign = ContentAlignment.MiddleCenter;
            metrics.Dock = DockStyle.Bottom; metrics.Height = 35; metrics.TextAlign = ContentAlignment.MiddleCenter;
            back.Click += (s, e) => Close();
            start.Click += (s, e) => StartServer();
            stop.Click += async (s, e) => await StopServerAsync(false);
            force.Click += (s, e) => ForceStop();
            restart.Click += async (s, e) => { await StopServerAsync(false); if (!IsDisposed && !IsRunning()) StartServer(); };
            edit.Click += (s, e) => naviguer(new FormeParametresServeur(Path.Combine(serverDirectory, "server.properties"), IsRunning()));
            update.Click += async (s, e) =>
            {
                if (IsRunning())
                {
                    if (MessageBox.Show(this, AppLanguage.Text("The server must be stopped before its files can be replaced. Continue?", "Le serveur doit être arrêté avant de remplacer ses fichiers. Continuer ?"), AppLanguage.Text("Server Update", "Mise à jour du serveur"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                        return;
                    await StopServerAsync(false);
                    if (IsRunning())
                        return;
                }
                naviguer(new FormeInstallationServeurLocale(serverDirectory, naviguer));
            };
            logs.Click += (s, e) => ExportLogs();
            var advancedPage = new Panel { Dock = DockStyle.Fill, Visible = false, Padding = new Padding(24) };
            var advancedBack = new Button { Text = AppLanguage.Text("Back", "Retour"), Name = "btn_retour", Dock = DockStyle.Top, Height = 42 };
            var advancedTitle = new Label { Text = AppLanguage.Text("Advanced server configuration", "Configuration avancée du serveur"), Dock = DockStyle.Top, Height = 44, TextAlign = ContentAlignment.MiddleLeft };
            var advancedOpen = new Button { Text = AppLanguage.Text("Advanced options", "Options avancées"), Dock = DockStyle.Top, Height = 42 };
            advancedPage.Controls.Add(logs); advancedPage.Controls.Add(update); advancedPage.Controls.Add(edit); advancedPage.Controls.Add(advancedBack); advancedPage.Controls.Add(advancedTitle);
            advancedOpen.Click += (s, e) => { advancedPage.Visible = true; advancedPage.BringToFront(); };
            advancedBack.Click += (s, e) => advancedPage.Visible = false;
            left.Controls.Add(advancedOpen); left.Controls.Add(force); left.Controls.Add(stop); left.Controls.Add(restart); left.Controls.Add(start); left.Controls.Add(back);
            var playersLabel = new Label { Text = AppLanguage.Text("Online Players", "Joueurs en ligne"), Dock = DockStyle.Top, Height = 32 };
            onlinePlayers.Dock = DockStyle.Top; onlinePlayers.Height = 220;
            var offlineLabel = new Label { Text = AppLanguage.Text("Known / Offline Players", "Joueurs connus / hors ligne"), Dock = DockStyle.Top, Height = 32 };
            offlinePlayers.Dock = DockStyle.Fill;
            right.Controls.Add(offlinePlayers); right.Controls.Add(offlineLabel); right.Controls.Add(onlinePlayers); right.Controls.Add(playersLabel);
            console.Dock = DockStyle.Fill; console.BackColor = Color.FromArgb(20, 24, 30); console.ForeColor = Color.Gainsboro; console.Font = new Font("Consolas", 9);
            cpuCorePanel.Dock = DockStyle.Bottom; cpuCorePanel.Height = 90;
            commandInput.Dock = DockStyle.Bottom;
            commandInput.KeyDown += CommandInput_KeyDown;
            center.Controls.Add(console); center.Controls.Add(cpuCorePanel); center.Controls.Add(commandInput);
            Controls.Add(center); Controls.Add(right); Controls.Add(left); Controls.Add(title); Controls.Add(status); Controls.Add(metrics);
            Controls.Add(advancedPage);
            refreshTimer.Tick += async (s, e) => { RefreshPlayers(); await RefreshMetricsAsync(); UpdateStatus(); };
            Shown += (s, e) => { refreshTimer.Start(); RefreshPlayers(); };
            FormClosing += async (s, e) =>
            {
                if (closingAfterStop)
                    return;
                if (!IsRunning())
                {
                    refreshTimer.Stop();
                    return;
                }

                e.Cancel = true;
                closingAfterStop = true;
                refreshTimer.Stop();
                await StopServerAsync(false);
                if (IsRunning())
                {
                    closingAfterStop = false;
                    refreshTimer.Start();
                    return;
                }

                Close();
            };
            FormClosed += (s, e) => { refreshTimer.Dispose(); if (serverProcess != null) serverProcess.Dispose(); };
            UiTheme.Apply(this, preserveTextColors: true);
        }

        private bool IsRunning()
        {
            try { return serverProcess != null && !serverProcess.HasExited; }
            catch (InvalidOperationException) { return false; }
        }

        private bool startInProgress;

        private async void StartServer()
        {
            if (IsRunning() || startInProgress) return;
            startInProgress = true;
            try
            {
                string eulaPath = Path.Combine(serverDirectory, "eula.txt");
                if (!File.Exists(eulaPath) || !Regex.IsMatch(File.ReadAllText(eulaPath), "(?im)^\\s*eula\\s*=\\s*true\\s*$"))
                {
                    MessageBox.Show(this, AppLanguage.Text("The server EULA is not accepted. Review the EULA and set eula=true in eula.txt.", "Le contrat de licence du serveur n’est pas accepté. Consultez-le et définissez eula=true dans eula.txt."), AppLanguage.Text("EULA required", "Contrat de licence requis"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                online.Clear();
                latestLogLength = -1;
                latestLogLastWriteUtc = DateTime.MinValue;
                string script = LocalServerFiles.FindStartupScript(serverDirectory);
                if (script == null)
                    throw new FileNotFoundException(AppLanguage.Text("No start.bat, run.bat, or server.jar was found in this server folder.", "Aucun fichier start.bat, run.bat ou server.jar trouvé dans ce dossier de serveur."));
                string ramLimitIssue = LocalServerFiles.GetRamLimitViolation(serverDirectory, script);
                if (ramLimitIssue != null)
                {
                    MessageBox.Show(this, ramLimitIssue, AppLanguage.Text("RAM Limit", "Limite de RAM"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                status.Text = AppLanguage.Text("Checking Java...", "Vérification de Java...");
                string javaExe = await LocalJava.ResolveForServerAsync(serverDirectory, text => { if (!IsDisposed) BeginInvoke(new Action(() => status.Text = text)); });
                if (IsDisposed) return;
                var startInfo = new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = "/d /s /c \"\"" + script + "\"\"", 
                    WorkingDirectory = serverDirectory,
                    UseShellExecute = false,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                LocalJava.Apply(startInfo, javaExe);
                serverProcess = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
                serverProcess.OutputDataReceived += (s, e) => AppendConsole(e.Data);
                serverProcess.ErrorDataReceived += (s, e) => AppendConsole(e.Data);
                serverProcess.Exited += (s, e) => AppendConsole(AppLanguage.Text("[Server process exited]", "[Processus du serveur terminé]"));
                serverProcess.Start();
                serverProcess.BeginOutputReadLine();
                serverProcess.BeginErrorReadLine();
                status.Text = AppLanguage.Text("Starting...", "Démarrage...");
                AppendConsole(AppLanguage.Text("[Starting ", "[Démarrage de ") + Path.GetFileName(serverDirectory) + "]");
            }
            catch (Exception ex)
            {
                if (!IsDisposed)
                    MessageBox.Show(this, AppLanguage.Text("Could not start the server:\r\n", "Impossible de démarrer le serveur :\r\n") + ex.Message, AppLanguage.Text("Start failed", "Échec du démarrage"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                startInProgress = false;
            }
        }

        private async Task StopServerAsync(bool force)
        {
            if (!IsRunning()) return;
            try
            {
                if (force)
                {
                    LocalServerFiles.KillProcessTree(serverProcess.Id);
                    return;
                }
                serverProcess.StandardInput.WriteLine("stop");
                serverProcess.StandardInput.Flush();
                status.Text = AppLanguage.Text("Stopping...", "Arrêt en cours...");
                await Task.Run(() => serverProcess.WaitForExit(15000));
                if (IsRunning())
                {
                    if (MessageBox.Show(this, AppLanguage.Text("The server did not stop within 15 seconds. Force stop its process tree?", "Le serveur ne s’est pas arrêté en 15 secondes. Forcer l’arrêt de son arborescence de processus ?"), AppLanguage.Text("Stop timeout", "Délai d’arrêt dépassé"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
                        LocalServerFiles.KillProcessTree(serverProcess.Id);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, AppLanguage.Text("Could not stop the server cleanly:\r\n", "Impossible d’arrêter proprement le serveur :\r\n") + ex.Message, AppLanguage.Text("Stop failed", "Échec de l’arrêt"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void ForceStop()
        {
            if (!IsRunning()) return;
            if (MessageBox.Show(this, AppLanguage.Text("Forcefully terminate the server and its child processes? Unsaved world data may be lost.", "Forcer l’arrêt du serveur et de ses processus enfants ? Les données du monde non enregistrées peuvent être perdues."), AppLanguage.Text("Force stop", "Forcer l’arrêt"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            try { LocalServerFiles.KillProcessTree(serverProcess.Id); }
            catch (Exception ex) { MessageBox.Show(this, AppLanguage.Text("Could not force stop the server:\r\n", "Impossible de forcer l’arrêt du serveur :\r\n") + ex.Message, AppLanguage.Text("Force stop failed", "Échec de l’arrêt forcé"), MessageBoxButtons.OK, MessageBoxIcon.Error); }
        }

        private void CommandInput_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            if (!IsRunning()) { AppendConsole(AppLanguage.Text("[Server is not running]", "[Le serveur n’est pas démarré]")); return; }
            try
            {
                serverProcess.StandardInput.WriteLine(commandInput.Text);
                serverProcess.StandardInput.Flush();
                commandInput.Clear();
            }
            catch (Exception ex) { AppendConsole(AppLanguage.Text("[Command error: ", "[Erreur de commande : ") + ex.Message + "]"); }
        }

        private void AppendConsole(string line)
        {
            if (string.IsNullOrEmpty(line) || IsDisposed) return;
            try
            {
                if (InvokeRequired) { BeginInvoke(new Action<string>(AppendConsole), line); return; }
                console.AppendText(line + Environment.NewLine);
                console.SelectionStart = console.TextLength;
                console.ScrollToCaret();
            }
            catch (InvalidOperationException) { }
        }

        private void UpdateStatus() => status.Text = IsRunning() ? AppLanguage.Text("Running (PID ", "En cours (PID ") + serverProcess.Id + ")" : AppLanguage.Text("Stopped", "Arrêté");

        private void RefreshPlayers()
        {
            try
            {
                string cache = Path.Combine(serverDirectory, "usercache.json");
                var playerNamesByUuid = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (File.Exists(cache))
                {
                    string cacheJson = File.ReadAllText(cache);
                    foreach (Match entryMatch in PlayerCacheEntryPattern.Matches(cacheJson))
                    {
                        Match uuidMatch = PlayerUuidPattern.Match(entryMatch.Value);
                        Match nameMatch = PlayerNamePattern.Match(entryMatch.Value);
                        if (uuidMatch.Success && nameMatch.Success && Guid.TryParse(uuidMatch.Groups["uuid"].Value, out Guid playerId))
                            playerNamesByUuid[playerId.ToString("D")] = nameMatch.Groups["name"].Value;
                    }
                }

                deathsByPlayer.Clear();
                string statsDirectory = Path.Combine(serverDirectory, "stats");
                if (Directory.Exists(statsDirectory))
                {
                    foreach (string statsFile in Directory.GetFiles(statsDirectory, "*.json"))
                    {
                        string uuid = Path.GetFileNameWithoutExtension(statsFile);
                        if (!Guid.TryParse(uuid, out Guid playerId) || !playerNamesByUuid.TryGetValue(playerId.ToString("D"), out string playerName))
                            continue;

                        string statsJson = File.ReadAllText(statsFile);
                        Match customStats = PlayerDeathStatisticPattern.Match(statsJson);
                        Match deathCount = customStats.Success ? DeathCountPattern.Match(customStats.Groups["stats"].Value) : Match.Empty;
                        int deaths = deathCount.Success && int.TryParse(deathCount.Groups["count"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int count)
                            ? count
                            : 0;
                        deathsByPlayer[playerName] = deaths;
                        known.Add(playerName);
                    }
                }

                string latestLog = Path.Combine(serverDirectory, "logs", "latest.log");
                if (File.Exists(latestLog))
                {
                    var logInfo = new FileInfo(latestLog);
                    if (logInfo.Length != latestLogLength || logInfo.LastWriteTimeUtc != latestLogLastWriteUtc)
                    {
                        foreach (string line in File.ReadLines(latestLog))
                        {
                            Match joined = JoinPattern.Match(line);
                            Match left = LeavePattern.Match(line);
                            if (joined.Success) { string player = joined.Groups["name"].Value; known.Add(player); online.Add(player); }
                            if (left.Success) { string player = left.Groups["name"].Value; known.Add(player); online.Remove(player); }
                        }
                        latestLogLength = logInfo.Length;
                        latestLogLastWriteUtc = logInfo.LastWriteTimeUtc;
                    }
                }
                if (!IsRunning())
                    online.Clear();
                onlinePlayers.BeginUpdate(); onlinePlayers.Items.Clear();
                foreach (string player in online.OrderByDescending(GetDeathCount).ThenBy(x => x, StringComparer.OrdinalIgnoreCase)) onlinePlayers.Items.Add(FormatPlayer(player));
                onlinePlayers.EndUpdate();
                offlinePlayers.BeginUpdate(); offlinePlayers.Items.Clear();
                foreach (string player in known.Except(online, StringComparer.OrdinalIgnoreCase).OrderByDescending(GetDeathCount).ThenBy(x => x, StringComparer.OrdinalIgnoreCase)) offlinePlayers.Items.Add(FormatPlayer(player));
                offlinePlayers.EndUpdate();
            }
            catch (Exception ex) { AppendConsole(AppLanguage.Text("[Could not read player data: ", "[Impossible de lire les données des joueurs : ") + ex.Message + "]"); }
        }

        private int GetDeathCount(string player)
        {
            return deathsByPlayer.TryGetValue(player, out int count) ? count : 0;
        }

        private string FormatPlayer(string player)
        {
            return player + " (" + GetDeathCount(player).ToString(CultureInfo.InvariantCulture) + AppLanguage.Text(" deaths)", " morts)");
        }

        private async Task RefreshMetricsAsync()
        {
            if (metricsInProgress) return;
            metricsInProgress = true;
            try
            {
                var result = await Task.Run(() => LocalServerFiles.ReadMetrics());
                if (IsDisposed || Disposing) return;
                metrics.Text = AppLanguage.Text("CPU: ", "CPU : ") + result.Item1 + AppLanguage.Text("%   Memory used: ", "%   Mémoire utilisée : ") + result.Item2 + "% (" + result.Item3 + AppLanguage.Text(" GB)", " Go)");
                cpuCorePanel.Controls.Clear();
                foreach (var core in result.Item4.OrderBy(item => item.Key))
                    cpuCorePanel.Controls.Add(new Label { Text = "CPU " + (core.Key + 1) + ": " + core.Value + "%", AutoSize = true, Margin = new Padding(7, 5, 7, 2) });
            }
            catch (Exception ex) { metrics.Text = AppLanguage.Text("System metrics unavailable: ", "Statistiques système indisponibles : ") + ex.Message; }
            finally { metricsInProgress = false; }
        }

        private void ExportLogs()
        {
            string source = Path.Combine(serverDirectory, "logs");
            if (!Directory.Exists(source))
            {
                MessageBox.Show(this, AppLanguage.Text("This server does not have a logs folder yet.", "Ce serveur ne possède pas encore de dossier de journaux."), AppLanguage.Text("No logs", "Aucun journal"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            try
            {
                string destination = Path.Combine(AppDataPaths.WindowsLogExports, AppDataPaths.SafeDirectoryName(Path.GetFileName(serverDirectory)) + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
                LocalServerFiles.CopyDirectory(source, destination);
                MessageBox.Show(this, AppLanguage.Text("Logs exported to:\r\n", "Journaux exportés vers :\r\n") + destination, AppLanguage.Text("Logs exported", "Journaux exportés"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex) { MessageBox.Show(this, AppLanguage.Text("Could not export logs:\r\n", "Impossible d’exporter les journaux :\r\n") + ex.Message, AppLanguage.Text("Log export failed", "Échec de l’exportation des journaux"), MessageBoxButtons.OK, MessageBoxIcon.Error); }
        }
    }

    internal static class LocalServerFiles
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private class MemoryStatus
        {
            public uint Length;
            public uint MemoryLoad;
            public ulong TotalPhysical;
            public ulong AvailablePhysical;
            public ulong TotalPageFile;
            public ulong AvailablePageFile;
            public ulong TotalVirtual;
            public ulong AvailableVirtual;
            public ulong AvailableExtendedVirtual;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern bool GlobalMemoryStatusEx([In, Out] MemoryStatus buffer);

        internal static bool JavaIsAvailable()
        {
            try
            {
                var info = new ProcessStartInfo { FileName = "java.exe", Arguments = "-version", UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
                using (var process = Process.Start(info)) return process != null && process.WaitForExit(5000) && process.ExitCode == 0;
            }
            catch { return false; }
        }

        internal static void CreateDefaultProperties(string serverDirectory)
        {
            string destination = Path.Combine(serverDirectory, "server.properties");
            using (var template = EmbeddedServerFiles.OpenRead("server.properties"))
            using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                template.CopyTo(output);
        }

        internal static void EnsureStartScript(string directory)
        {
            string start = Path.Combine(directory, "start.bat");
            string run = Path.Combine(directory, "run.bat");
            string serverJar = Path.Combine(directory, "server.jar");
            string jvmArguments = Path.Combine(directory, "user_jvm_args.txt");
            if (!File.Exists(start) && File.Exists(run)) File.Copy(run, start);
            if (!File.Exists(start) && File.Exists(serverJar))
            {
                if (!File.Exists(jvmArguments))
                    File.WriteAllText(jvmArguments, CreateDefaultJvmArguments());
                File.WriteAllText(start, "@echo off\r\njava @user_jvm_args.txt -jar server.jar nogui\r\n");
            }
            else if (File.Exists(start) && File.Exists(serverJar))
            {
                string script = File.ReadAllText(start);
                const string oldVanillaCommand = "java -Xms1G -Xmx4G -jar server.jar nogui";
                if (script.IndexOf(oldVanillaCommand, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    if (!File.Exists(jvmArguments))
                        File.WriteAllText(jvmArguments, CreateDefaultJvmArguments());
                    File.WriteAllText(start, script.Replace(oldVanillaCommand, "java @user_jvm_args.txt -jar server.jar nogui"));
                }
            }
        }

        // Forge/NeoForge créent un user_jvm_args.txt dont les lignes sont en commentaire : on ajoute alors une mémoire raisonnable.
        internal static void EnsureMemoryArguments(string directory)
        {
            string file = Path.Combine(directory, "user_jvm_args.txt");
            string existing = File.Exists(file) ? File.ReadAllText(file) : string.Empty;
            if (Regex.IsMatch(existing, @"(?m)^\s*-Xmx")) return;
            string defaults = CreateDefaultJvmArguments();
            if (defaults.Length == 0) return;
            File.WriteAllText(file, existing + (existing.Length > 0 && !existing.EndsWith("\n") ? Environment.NewLine : string.Empty) + defaults);
        }

        internal static string CreateDefaultJvmArguments()
        {
            decimal safeRam = GetMaximumSafeRamGiB();
            if (safeRam < 0.5M)
                return string.Empty;
            decimal maximumRam = Math.Min(4M, safeRam);
            decimal initialRam = Math.Min(1M, maximumRam);
            int initialMemoryMb = decimal.ToInt32(initialRam * 1024M);
            int maximumMemoryMb = decimal.ToInt32(maximumRam * 1024M);
            return "-Xms" + initialMemoryMb.ToString(CultureInfo.InvariantCulture) + "M" + Environment.NewLine
                + "-Xmx" + maximumMemoryMb.ToString(CultureInfo.InvariantCulture) + "M" + Environment.NewLine;
        }

        internal static string GetRamLimitViolation(string serverDirectory, string startupScript)
        {
            decimal safeRam = GetMaximumSafeRamGiB();
            if (safeRam < 0.5M)
                return AppLanguage.Text("This PC needs at least 8.5 GiB of physical memory to allocate 0.5 GiB to the server while reserving 8 GiB for Windows.", "Ce PC nécessite au moins 8,5 Gio de mémoire physique pour allouer 0,5 Gio au serveur tout en réservant 8 Gio à Windows.");

            // Contrôler les arguments JVM dans les deux emplacements possibles, pas uniquement dans les paramètres affichés.
            var allocationPattern = new Regex(@"-(?<kind>Xmx|Xms)(?<amount>[0-9]+(?:\.[0-9]+)?)(?<unit>[kKmMgG]?)", RegexOptions.IgnoreCase);
            string[] files = { Path.Combine(serverDirectory, "user_jvm_args.txt"), startupScript };
            foreach (string file in files.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!File.Exists(file))
                    continue;
                string content = File.ReadAllText(file);
                foreach (Match allocation in allocationPattern.Matches(content))
                {
                    if (!decimal.TryParse(allocation.Groups["amount"].Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal amount))
                        continue;
                    switch (allocation.Groups["unit"].Value.ToUpperInvariant())
                    {
                        case "K": amount /= 1024M * 1024M; break;
                        case "M": amount /= 1024M; break;
                        case "G": break;
                        default: amount /= 1073741824M; break;
                    }
                    if (amount > safeRam)
                        return AppLanguage.Text("The server requests ", "Le serveur demande ") + amount.ToString("0.##", CultureInfo.InvariantCulture) + AppLanguage.Text(" GiB of JVM memory, but the current limit is ", " Gio de mémoire JVM, mais la limite actuelle est de ") + safeRam.ToString("0.0", CultureInfo.InvariantCulture) + AppLanguage.Text(" GiB with 8 GiB reserved for Windows. Reduce the -Xmx/-Xms values in the server startup files or server settings.", " Gio avec 8 Gio réservés à Windows. Réduisez les valeurs -Xmx/-Xms dans les fichiers de démarrage ou les paramètres du serveur.");
                }
            }
            return null;
        }

        internal static string FindStartupScript(string directory)
        {
            string[] candidates = { "start.bat", "run.bat", "user_jvm_args.txt" };
            foreach (string candidate in candidates)
            {
                string path = Path.Combine(directory, candidate);
                if (File.Exists(path) && candidate != "user_jvm_args.txt") return path;
            }
            return File.Exists(Path.Combine(directory, "server.jar")) ? Path.Combine(directory, "start.bat") : null;
        }

        internal static void CopyDirectory(string source, string destination)
        {
            string sourceFullPath = Path.GetFullPath(source).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string destinationFullPath = Path.GetFullPath(destination).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string sourcePrefix = sourceFullPath + Path.DirectorySeparatorChar;
            if (string.Equals(sourceFullPath, destinationFullPath, StringComparison.OrdinalIgnoreCase)
                || destinationFullPath.StartsWith(sourcePrefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(AppLanguage.Text("The destination cannot be the source folder or one of its descendants.", "La destination ne peut pas être le dossier source ni un de ses sous-dossiers."));
            var sourceInfo = new DirectoryInfo(source);
            if (!sourceInfo.Exists) throw new DirectoryNotFoundException(source);
            Directory.CreateDirectory(destination);
            foreach (FileInfo file in sourceInfo.GetFiles()) file.CopyTo(Path.Combine(destination, file.Name), true);
            foreach (DirectoryInfo child in sourceInfo.GetDirectories())
            {
                if ((child.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                CopyDirectory(child.FullName, Path.Combine(destination, child.Name));
            }
        }

        internal static void KillProcessTree(int processId)
        {
            var info = new ProcessStartInfo { FileName = "taskkill.exe", Arguments = "/PID " + processId + " /T /F", UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
            using (var process = Process.Start(info))
            {
                process.WaitForExit(10000);
                if (process.ExitCode != 0) throw new InvalidOperationException(process.StandardError.ReadToEnd());
            }
        }

        // Mémoire laissée à Windows pour que le PC reste utilisable pendant que le serveur tourne.
        internal const decimal WindowsReserveGiB = 8M;

        internal static long TotalPhysicalKb()
        {
            var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf(typeof(MemoryStatus)) };
            if (!GlobalMemoryStatusEx(memory))
                throw new InvalidOperationException(AppLanguage.Text("Windows could not report total physical memory.", "Windows n’a pas pu indiquer la mémoire physique totale."));
            return (long)(memory.TotalPhysical / 1024UL);
        }

        internal static long AvailablePhysicalKb()
        {
            var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf(typeof(MemoryStatus)) };
            if (!GlobalMemoryStatusEx(memory))
                throw new InvalidOperationException(AppLanguage.Text("Windows could not report available memory.", "Windows n’a pas pu indiquer la mémoire disponible."));
            return (long)(memory.AvailablePhysical / 1024UL);
        }

        internal static decimal GetMaximumSafeRamGiB()
        {
            var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf(typeof(MemoryStatus)) };
            if (!GlobalMemoryStatusEx(memory))
                throw new InvalidOperationException(AppLanguage.Text("Windows could not report total physical memory.", "Windows n’a pas pu indiquer la mémoire physique totale."));
            decimal totalGiB = memory.TotalPhysical / 1073741824M;
            decimal safeGiB = Math.Max(0M, totalGiB - WindowsReserveGiB);
            return Math.Min(256M, Math.Floor(safeGiB * 2M) / 2M);
        }

        internal static Tuple<int, int, double, Dictionary<int, int>> ReadMetrics()
        {
            string command = "Get-CimInstance Win32_PerfFormattedData_PerfOS_Processor | ForEach-Object { '{0}={1}' -f $_.Name,$_.PercentProcessorTime }";
            var info = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = "-NoProfile -NonInteractive -Command \"" + command + "\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            int cpu = 0;
            var cores = new Dictionary<int, int>();
            using (var process = Process.Start(info))
            {
                string output = process.StandardOutput.ReadToEnd();
                process.WaitForExit(5000);
                if (process.ExitCode != 0) throw new InvalidOperationException(process.StandardError.ReadToEnd());
                foreach (string line in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    int separator = line.IndexOf('=');
                    if (separator <= 0 || !int.TryParse(line.Substring(separator + 1).Trim(), out int usage)) continue;
                    string processor = line.Substring(0, separator).Trim();
                    usage = Math.Max(0, Math.Min(100, usage));
                    if (processor == "_Total") cpu = usage;
                    else if (int.TryParse(processor, out int coreNumber)) cores[coreNumber] = usage;
                }
                if (cores.Count == 0) throw new InvalidOperationException(AppLanguage.Text("Windows did not return per-core CPU counters.", "Windows n’a pas fourni les compteurs CPU par cœur."));
            }
            var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf(typeof(MemoryStatus)) };
            if (!GlobalMemoryStatusEx(memory)) throw new InvalidOperationException(AppLanguage.Text("Windows could not report physical memory usage.", "Windows n’a pas pu indiquer l’utilisation de la mémoire physique."));
            double usedGb = (memory.TotalPhysical - memory.AvailablePhysical) / 1073741824d;
            return Tuple.Create(cpu, (int)memory.MemoryLoad, Math.Round(usedGb, 1), cores);
        }
    }

    internal sealed class AdvancedPropertiesEditor : Form
    {
        private readonly Func<byte[]> readFile;
        private readonly Action<byte[], byte[]> writeFile;
        private readonly TextBox editor;
        private readonly Button save;
        private byte[] original;
        private string originalText;
        private string newline;
        private bool hasBom;
        private bool busy;

        private AdvancedPropertiesEditor(Func<byte[]> readFile, Action<byte[], byte[]> writeFile)
        {
            this.readFile = readFile;
            this.writeFile = writeFile;
            Text = AppLanguage.Text("Advanced server.properties", "server.properties avancé");
            ClientSize = new Size(760, 550);
            StartPosition = FormStartPosition.CenterParent;
            var description = new Label { Dock = DockStyle.Top, Height = 48, Text = AppLanguage.Text("Edit the complete server.properties file. Invalid values can prevent the server from starting. Restart the server to apply changes.", "Modifiez le fichier server.properties complet. Des valeurs invalides peuvent empêcher le démarrage du serveur. Redémarrez le serveur pour appliquer les modifications."), TextAlign = ContentAlignment.MiddleLeft };
            editor = new TextBox { Multiline = true, AcceptsReturn = true, AcceptsTab = true, ScrollBars = ScrollBars.Both, WordWrap = false, MaxLength = 0, Dock = DockStyle.Fill, Enabled = false };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 48, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(4) };
            save = new Button { Text = AppLanguage.Text("Save", "Enregistrer"), AutoSize = true, Enabled = false };
            var cancel = new Button { Text = AppLanguage.Text("Cancel", "Annuler"), AutoSize = true };
            buttons.Controls.Add(save);
            buttons.Controls.Add(cancel);
            Controls.Add(editor);
            Controls.Add(description);
            Controls.Add(buttons);
            save.Click += SaveAsync;
            cancel.Click += (sender, e) => Close();
            Shown += LoadAsync;
            FormClosing += (sender, e) =>
            {
                if (busy) { e.Cancel = true; return; }
                if (DialogResult != DialogResult.OK && originalText != null && editor.Text != originalText
                    && MessageBox.Show(this, AppLanguage.Text("Discard the changes to server.properties?", "Abandonner les modifications de server.properties ?"), AppLanguage.Text("Unsaved changes", "Modifications non enregistrées"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                    e.Cancel = true;
            };
            UiTheme.Apply(this);
        }

        internal static AdvancedPropertiesEditor ForLocal(string path)
        {
            return new AdvancedPropertiesEditor(
                () => File.ReadAllBytes(path),
                (expected, updated) =>
                {
                    if (!File.ReadAllBytes(path).SequenceEqual(expected))
                        throw new IOException(AppLanguage.Text("server.properties changed since it was opened. Close this editor and reopen it before saving.", "server.properties a changé depuis son ouverture. Fermez cet éditeur et rouvrez-le avant d’enregistrer."));
                    File.WriteAllBytes(path, updated);
                });
        }

        internal static AdvancedPropertiesEditor ForRemote(string directory)
        {
            string path = directory.TrimEnd('/') + "/server.properties";
            Func<SftpClient> connect = () =>
            {
                var client = new SftpClient(Form_connection.IP, Form_connection.Nom_serveur, Form_connection.MotDePasseGlobal);
                try { client.Connect(); return client; }
                catch { client.Dispose(); throw; }
            };
            Func<SftpClient, byte[]> read = client =>
            {
                using (var stream = new MemoryStream())
                {
                    client.DownloadFile(path, stream);
                    return stream.ToArray();
                }
            };
            return new AdvancedPropertiesEditor(
                () => { using (var client = connect()) return read(client); },
                (expected, updated) =>
                {
                    using (var client = connect())
                    {
                        if (!read(client).SequenceEqual(expected))
                            throw new IOException(AppLanguage.Text("server.properties changed since it was opened. Close this editor and reopen it before saving.", "server.properties a changé depuis son ouverture. Fermez cet éditeur et rouvrez-le avant d’enregistrer."));
                        using (var stream = new MemoryStream(updated))
                            client.UploadFile(stream, path, true);
                    }
                });
        }

        private async void LoadAsync(object sender, EventArgs e)
        {
            busy = true;
            try
            {
                original = await Task.Run(readFile);
                hasBom = original.Length >= 3 && original[0] == 0xef && original[1] == 0xbb && original[2] == 0xbf;
                string text = new UTF8Encoding(false, true).GetString(original, hasBom ? 3 : 0, original.Length - (hasBom ? 3 : 0));
                newline = text.Contains("\r\n") ? "\r\n" : text.Contains("\r") ? "\r" : "\n";
                editor.Text = text.Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", "\r\n");
                originalText = editor.Text;
                editor.Enabled = true;
                save.Enabled = true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, AppLanguage.Text("Could not load server.properties as UTF-8: ", "Impossible de charger server.properties en UTF-8 : ") + ex.Message, AppLanguage.Text("Server properties", "Propriétés du serveur"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally { busy = false; }
        }

        private async void SaveAsync(object sender, EventArgs e)
        {
            if (editor.Text == originalText) { DialogResult = DialogResult.Cancel; Close(); return; }
            busy = true;
            editor.Enabled = false;
            save.Enabled = false;
            try
            {
                string text = editor.Text.Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", newline);
                byte[] content = new UTF8Encoding(false, true).GetBytes(text);
                if (hasBom) content = new byte[] { 0xef, 0xbb, 0xbf }.Concat(content).ToArray();
                await Task.Run(() => writeFile(original, content));
                busy = false;
                DialogResult = DialogResult.OK;
                Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, AppLanguage.Text("Could not save server.properties: ", "Impossible d’enregistrer server.properties : ") + ex.Message, AppLanguage.Text("Server properties", "Propriétés du serveur"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                busy = false;
                if (!IsDisposed) { editor.Enabled = true; save.Enabled = true; }
            }
        }
    }
}
