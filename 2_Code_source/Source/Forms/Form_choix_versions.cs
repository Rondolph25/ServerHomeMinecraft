using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.IO.Compression;
using System.Windows.Forms;
using Renci.SshNet;

namespace ProjetInfo
{
    internal enum ServerSetupMode
    {
        Install,
        ModpackUpdate,
        VanillaUpdate
    }

    public partial class Form_choix_versions : Form
    {
        // Identifiants et nom du serveur utilisés pour les opérations SSH/SFTP.
        private readonly string Mdp = Form_connection.MotDePasseGlobal;
        private readonly string Nom;
        private readonly DataReceivedEventHandler outputHandler;
        private readonly Action<bool> connectionStateHandler;
        private bool consoleListenersAttached;
        private bool suppressJavaCommandOutput;
        private InstallationProgressOverlay installationOverlay;
        private Form lockedTerminalWindow;
        private bool lockedTerminalWasEnabled;
        private string preservedWorldNameForInstall;
        private string javaRuntimeCheckedVersion;
        private string curseForgeApiKey = string.Empty;
        private readonly bool modpackUpdateMode;
        private readonly bool vanillaUpdateMode;
        private bool manualModpackSearchMode;
        private bool UsesSavedModpackIdentity { get { return modpackUpdateMode && !manualModpackSearchMode; } }
        private bool curseForgeApiKeyVerified;
        private bool modpackVersionsLoading;
        private string currentModpackSearchQuery = string.Empty;
        private List<ModpackSearchItem> currentModpackSearchResults = new List<ModpackSearchItem>();
        private static readonly Dictionary<string, string> VersionMetadataUrls = new Dictionary<string, string>(StringComparer.Ordinal);
        private static readonly HashSet<string> PreservedModpackConfigurationFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "server.properties", "eula.txt", "start.sh", "run.sh", "user_jvm_args.txt",
            "ops.json", "whitelist.json", "banned-ips.json", "banned-players.json", "usercache.json", "server-icon.png",
            ".serverhome-modpack.json", ".serverhome-fabric-mods.json"
        };
        private const string FabricModInventoryName = ".serverhome-fabric-mods.json";
        private static readonly HttpClient VersionManifestClient = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        private static readonly HttpClient LoaderMetadataClient = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        private static readonly HttpClient ModrinthClient = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };

        // Initialise l’écran de choix de version, de map ou de modpack.
        public Form_choix_versions() : this(ServerSetupMode.Install)
        {
        }

        internal Form_choix_versions(bool modpackUpdateMode) : this(modpackUpdateMode ? ServerSetupMode.ModpackUpdate : ServerSetupMode.Install)
        {
        }

        internal Form_choix_versions(ServerSetupMode setupMode) : this(setupMode, Form_selection.ServeurSelection)
        {
        }

        internal Form_choix_versions(ServerSetupMode setupMode, string serverName)
        {
            if (string.IsNullOrWhiteSpace(serverName))
                throw new ArgumentException(ProjetInfo.AppLanguage.Text("No server was selected.", "Aucun serveur sélectionné."), nameof(serverName));
            Nom = serverName;
            modpackUpdateMode = setupMode == ServerSetupMode.ModpackUpdate;
            vanillaUpdateMode = setupMode == ServerSetupMode.VanillaUpdate;
            InitializeComponent();
            try
            {
                curseForgeApiKey = AppDataPaths.LoadCurseForgeApiKey();
            }
            catch (Exception ex) when (ex is Win32Exception || ex is IOException || ex is UnauthorizedAccessException)
            {
                MessageBox.Show(this, ProjetInfo.AppLanguage.Text("The saved CurseForge API key could not be read. Use Manage API key to enter and save it again. Details: ", "Impossible de lire la clé API CurseForge enregistrée. Configurez-la et enregistrez-la à nouveau. Détails : ") + ex.Message, ProjetInfo.AppLanguage.Text("CurseForge API key", "Clé API CurseForge"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            InitializeExtraFolderControls();
            InitializeServerIconButton();
            btn_manageCurseForgeApiKey.Click += btn_manageCurseForgeApiKey_Click;
            txt_modrinthSearch.KeyDown += ModpackSearch_KeyDown;
            cmb_modpackPlatform.KeyDown += ModpackSearch_KeyDown;
            UpdateCurseForgeApiKeyStatus();
            if (!ModrinthClient.DefaultRequestHeaders.UserAgent.Any(agent => agent.Product != null && agent.Product.Name == "ServerHomeMinecraft"))
                ModrinthClient.DefaultRequestHeaders.UserAgent.ParseAdd("ServerHomeMinecraft/1.0 (modpack server installer)");
            btn_ok.Tag = UiTheme.InstallationAction;
            btn_versionsMap.Tag = UiTheme.InstallationAction;
            btn_downloadModpack.Tag = UiTheme.InstallationAction;
            UiTheme.Apply(this);
            InitializeInstallationOverlay();
            outputHandler = HandleSshOutput;
            connectionStateHandler = HandleConnectionStateChanged;
            VisibleChanged += Form_choix_versions_VisibleChanged;
            FormClosing += (sender, e) =>
            {
                if (e.CloseReason == CloseReason.UserClosing && installationOverlay.Visible)
                    e.Cancel = true;
            };
            FormClosed += Form_choix_versions_FormClosed;
            if (!modpackUpdateMode && !vanillaUpdateMode)
                Form_connection.RegisterShutdownOnClose(this);
        }

        // Prépare le menu officiel des versions et vérifie les outils distants requis.
        private async void Form_choix_versions_Load(object sender, EventArgs e)
        {
            StartListeningToConsole();
            lbl_serveur.Text = modpackUpdateMode
                ? ProjetInfo.AppLanguage.Text("Update modpack for server: ", "Mettre à jour le modpack du serveur : ") + Nom
                : vanillaUpdateMode ? ProjetInfo.AppLanguage.Text("Update vanilla server: ", "Mettre à jour le serveur vanilla : ") + Nom : ProjetInfo.AppLanguage.Text("Choose settings for server: ", "Configurer le serveur : ") + Nom;
            UpdateSelectionPanel();
            if (modpackUpdateMode)
            {
                await InitializeModpackUpdateModeAsync();
                return;
            }

            cmb_box.Enabled = false;
            lbl_information.Text = ProjetInfo.AppLanguage.Text("Loading official Minecraft releases...", "Chargement des versions officielles de Minecraft...");
            try
            {
                List<string> versions = await LoadOfficialReleaseVersionsAsync();
                if (IsDisposed || Disposing)
                    return;

                cmb_box.Items.AddRange(versions.Cast<object>().ToArray());
                if (cmb_box.Items.Count == 0)
                    throw new InvalidOperationException(ProjetInfo.AppLanguage.Text("The official manifest did not contain any Minecraft releases.", "Le manifeste officiel ne contient aucune version de Minecraft."));

                cmb_box.Enabled = !chkBox_modpack.Checked;
                lbl_version.Enabled = !chkBox_modpack.Checked;
                lbl_information.Enabled = true;
                UpdateSelectionPanel();
                lbl_information.Text = vanillaUpdateMode
                    ? ProjetInfo.AppLanguage.Text("Select the new official Minecraft version. The world save and server settings will be preserved.", "Choisissez la nouvelle version officielle de Minecraft. Le monde et les paramètres seront conservés.")
                    : chkBox_modpack.Checked ? ProjetInfo.AppLanguage.Text("Search for a Modrinth modpack or select a server folder.", "Recherchez un modpack Modrinth ou sélectionnez un dossier serveur.") : ProjetInfo.AppLanguage.Text("Choose a Minecraft version", "Choisissez une version de Minecraft");
                if (vanillaUpdateMode)
                    return;
            }
            catch (Exception ex)
            {
                if (IsDisposed || Disposing)
                    return;

                lbl_information.Text = ProjetInfo.AppLanguage.Text("Could not load Minecraft versions.", "Impossible de charger les versions de Minecraft.");
                MessageBox.Show(this, ProjetInfo.AppLanguage.Text("Could not load the official Minecraft version list: ", "Impossible de charger la liste officielle des versions de Minecraft : ") + ex.Message, ProjetInfo.AppLanguage.Text("Minecraft versions", "Versions de Minecraft"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                if (vanillaUpdateMode)
                    return;
            }

            if (IsDisposed || Disposing)
                return;

            if (HostMode.IsLocal)
                return;

            string sudoPassword = "printf '%s\\n' " + QuoteShellArgument(Mdp ?? string.Empty) + " | sudo -S ";
            string installToolsCommand =
                "missing_tools=; for tool in dos2unix curl jq; do if ! command -v \"$tool\" >/dev/null 2>&1; then missing_tools=\"$missing_tools $tool\"; fi; done; " +
                "if [ -n \"$missing_tools\" ]; then " +
                sudoPassword + "apt-get update -qq >/dev/null 2>&1 && " +
                sudoPassword + "apt-get install -y -qq $missing_tools >/dev/null 2>&1 || { echo '[Error] Could not install required Ubuntu tools.' >&2; exit 1; }; fi";
            Form_connection.SendCommand(installToolsCommand, rtb_cmd);
        }

        private async Task InitializeModpackUpdateModeAsync()
        {
            chkBox_modpack.Checked = true;
            UpdateSelectionPanel();
            try
            {
                InstalledModpackMetadata metadata = await ReadInstalledModpackMetadataAsync();
                if (IsDisposed || Disposing)
                    return;
                if (metadata == null)
                {
                    await StartManualModpackSelectionAsync();
                    return;
                }
                ValidateInstalledModpackMetadata(metadata);
                await LoadOfficialReleaseVersionsAsync();
                if (IsDisposed || Disposing)
                    return;
                cmb_modpackPlatform.SelectedIndex = string.Equals(metadata.Platform, "CurseForge", StringComparison.OrdinalIgnoreCase) ? 0 : 1;
                txt_modrinthSearch.Text = string.IsNullOrWhiteSpace(metadata.SearchQuery)
                    ? metadata.Title ?? metadata.Slug ?? metadata.ProjectId
                    : metadata.SearchQuery;
                txt_modrinthSearch.ReadOnly = true;
                btn_searchModpacks.Enabled = false;
                cmb_modpackPlatform.Enabled = false;
                lst_modpacks.Items.Add(new ModpackSearchItem
                {
                    Platform = metadata.Platform,
                    Id = metadata.ProjectId,
                    Title = metadata.Title,
                    Slug = metadata.Slug
                });
                lst_modpacks.SelectedIndex = 0;
                UpdateSelectionPanel();
            }
            catch (Exception ex)
            {
                if (IsDisposed || Disposing)
                    return;
                lbl_modpackSelection.Text = ProjetInfo.AppLanguage.Text("The previously installed modpack could not be loaded.", "Impossible de charger le modpack précédemment installé.");
                btn_downloadModpack.Enabled = false;
                MessageBox.Show(this, ProjetInfo.AppLanguage.Text("Could not load the modpack previously installed on this server: ", "Impossible de charger le modpack précédemment installé sur ce serveur : ") + ex.Message, ProjetInfo.AppLanguage.Text("Modpack update", "Mise à jour du modpack"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        // Modpack installé manuellement : aucune identité enregistrée, l'utilisateur le recherche lui-même.
        private async Task StartManualModpackSelectionAsync()
        {
            manualModpackSearchMode = true;
            await LoadOfficialReleaseVersionsAsync();
            if (IsDisposed || Disposing)
                return;
            cmb_modpackPlatform.Enabled = true;
            txt_modrinthSearch.Text = Nom;
            UpdateSelectionPanel();
            cmb_modpackPlatform_SelectedIndexChanged(cmb_modpackPlatform, EventArgs.Empty);
            lbl_modpackSelection.Text = ProjetInfo.AppLanguage.Text("This server was installed manually. Search for its modpack on CurseForge or Modrinth and choose a server version; the world and server settings will be preserved.", "Ce serveur a été installé manuellement. Recherchez son modpack sur CurseForge ou Modrinth puis choisissez une version serveur ; le monde et les paramètres du serveur seront conservés.");
            AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("No saved modpack identity: manual modpack search enabled.", "Aucune identité de modpack enregistrée : recherche manuelle du modpack activée."));
            MessageBox.Show(this,
                ProjetInfo.AppLanguage.Text("This modpack was installed manually, so the app does not know its origin.\r\n\r\nChoose the platform, search for the modpack and select a server version. World saves, server.properties and other server settings will be preserved.", "Ce modpack a été installé manuellement : l’application ne connaît pas son origine.\r\n\r\nChoisissez la plateforme, recherchez le modpack puis sélectionnez une version serveur. Les mondes, server.properties et les autres paramètres du serveur seront conservés."),
                ProjetInfo.AppLanguage.Text("Manual modpack", "Modpack manuel"), MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private async Task<InstalledModpackMetadata> ReadInstalledModpackMetadataAsync()
        {
            string remoteDirectory = "/home/" + Form_connection.Nom_serveur + "/VosServeurs/" + Nom;
            string metadataPath = remoteDirectory.TrimEnd('/') + "/.serverhome-modpack.json";
            var connectionInfo = new ConnectionInfo(Form_connection.IP, Form_connection.Nom_serveur,
                new PasswordAuthenticationMethod(Form_connection.Nom_serveur, Form_connection.MotDePasseGlobal));
            return await Task.Run(() =>
            {
                using (var sftp = new SftpClient(connectionInfo))
                {
                    sftp.Connect();
                    // Source principale : le registre ServerHomeData, hors du dossier du serveur.
                    ServerTypeRecord record = ServerRegistry.Read(sftp, Nom);
                    if (record != null && record.Modpack != null)
                        return record.Modpack;
                    // Ancien emplacement : fichier d'identité placé dans le dossier du serveur.
                    if (!sftp.Exists(metadataPath))
                        return null;
                    if (sftp.GetAttributes(metadataPath).Size > 65536)
                        throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The saved modpack identity file is too large.", "Le fichier d’identité du modpack enregistré est trop volumineux."));
                    using (var contents = new MemoryStream())
                    {
                        sftp.DownloadFile(metadataPath, contents);
                        contents.Position = 0;
                        var serializer = new DataContractJsonSerializer(typeof(InstalledModpackMetadata));
                        return (InstalledModpackMetadata)serializer.ReadObject(contents);
                    }
                }
            });
        }

        private static void ValidateInstalledModpackMetadata(InstalledModpackMetadata metadata)
        {
            if (metadata == null || string.IsNullOrWhiteSpace(metadata.Platform) || string.IsNullOrWhiteSpace(metadata.ProjectId))
                throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The saved modpack identity is incomplete.", "L’identité du modpack enregistré est incomplète."));
            if (string.Equals(metadata.Platform, "Modrinth", StringComparison.OrdinalIgnoreCase))
            {
                if (!Regex.IsMatch(metadata.ProjectId, @"^[A-Za-z0-9]{8}$"))
                    throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The saved Modrinth project ID is invalid.", "L’identifiant du projet Modrinth enregistré est invalide."));
            }
            else if (string.Equals(metadata.Platform, "CurseForge", StringComparison.OrdinalIgnoreCase))
            {
                if (!long.TryParse(metadata.ProjectId, out long projectId) || projectId <= 0)
                    throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The saved CurseForge project ID is invalid.", "L’identifiant du projet CurseForge enregistré est invalide."));
            }
            else
            {
                throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The saved modpack platform is not supported.", "La plateforme du modpack enregistré n’est pas prise en charge."));
            }
        }

        private async Task SaveInstalledModpackMetadataAsync(ModpackSearchItem project, ModpackRelease release, string searchQuery)
        {
            var metadata = new InstalledModpackMetadata
            {
                Platform = project.Platform,
                ProjectId = project.Id,
                Title = project.Title,
                Slug = project.Slug,
                SearchQuery = string.IsNullOrWhiteSpace(searchQuery) ? project.Title : searchQuery.Trim(),
                ReleaseId = release.Id,
                ReleaseName = release.ReleaseName
            };
            ValidateInstalledModpackMetadata(metadata);
            await Task.Run(() => ServerRegistry.Write(Nom, new ServerTypeRecord { Type = ServerRegistry.TypeModpack, Modpack = metadata }));
        }

        // L'enregistrement du type ne doit jamais faire échouer une installation déjà terminée.
        private async Task RecordServerTypeAsync(string type, string minecraftVersion)
        {
            try
            {
                await Task.Run(() => ServerRegistry.Write(Nom, new ServerTypeRecord { Type = type, MinecraftVersion = minecraftVersion }));
            }
            catch (Exception ex)
            {
                Form_connection.LogToFile("Could not save the server type in ServerHomeData: " + ex.Message);
                AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("Warning: the server type could not be saved in ServerHomeData (", "Attention : le type de serveur n’a pas pu être enregistré dans ServerHomeData (") + ex.Message + ").");
            }
        }

        private static async Task EnsureRemoteServerStoppedAsync()
        {
            var connectionInfo = new ConnectionInfo(Form_connection.IP, Form_connection.Nom_serveur,
                new PasswordAuthenticationMethod(Form_connection.Nom_serveur, Form_connection.MotDePasseGlobal));
            await Task.Run(() =>
            {
                using (var client = new SshClient(connectionInfo))
                {
                    client.Connect();
                    var processCheck = client.RunCommand("pgrep -u \"$(id -u)\" -f '[j]ava' >/dev/null");
                    client.Disconnect();
                    if (processCheck.ExitStatus == 0)
                        throw new InvalidOperationException(ProjetInfo.AppLanguage.Text("Stop the Minecraft server before updating it.", "Arrêtez le serveur Minecraft avant sa mise à jour."));
                    if (processCheck.ExitStatus != 1)
                        throw new InvalidOperationException(ProjetInfo.AppLanguage.Text("Could not determine whether the Minecraft server is stopped: ", "Impossible de vérifier si le serveur Minecraft est arrêté : ") + processCheck.Error);
                }
            });
        }

        private async Task<string> BackupWorldBeforeFabricUpdateAsync()
        {
            await EnsureRemoteServerStoppedAsync();
            SetTransferStatus(ProjetInfo.AppLanguage.Text("Backing up world files to this PC...", "Sauvegarde du monde sur ce PC..."), 0);
            string root = Path.Combine(AppDataPaths.Root, "Backups", "Worlds", AppDataPaths.SafeDirectoryName(Nom));
            Directory.CreateDirectory(root);
            string path = Path.Combine(root, "world-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture)
                + "-" + Guid.NewGuid().ToString("N") + ".zip");
            string partialPath = path + ".partial";
            string remoteDirectory = "/home/" + Form_connection.Nom_serveur + "/VosServeurs/" + Nom;
            var connectionInfo = new ConnectionInfo(Form_connection.IP, Form_connection.Nom_serveur,
                new PasswordAuthenticationMethod(Form_connection.Nom_serveur, Form_connection.MotDePasseGlobal));
            try
            {
                // Ne rendre la sauvegarde définitive qu'après vérification du ZIP et du serveur arrêté.
                await Task.Run(() => DownloadWorldBackup(connectionInfo, remoteDirectory, partialPath));
                await EnsureRemoteServerStoppedAsync();
                File.Move(partialPath, path);
                AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("Verified world backup saved locally: ", "Sauvegarde vérifiée du monde enregistrée localement : ") + path);
                return path;
            }
            catch
            {
                if (File.Exists(partialPath))
                    File.Delete(partialPath);
                throw;
            }
        }

        internal static void DownloadWorldBackup(ConnectionInfo connectionInfo, string remoteDirectory, string path, bool configuredWorldOnly = false)
        {
            var checksums = new Dictionary<string, string>(StringComparer.Ordinal);
            var sizes = new Dictionary<string, long>(StringComparer.Ordinal);
            using (var sftp = new SftpClient(connectionInfo))
            {
                sftp.Connect();
                string configured = configuredWorldOnly
                    ? ServerCommandTransport.ParseWorldName(ServerCommandTransport.DecodeProperties(ServerCommandTransport.ReadPropertiesBytes(sftp, remoteDirectory.TrimEnd('/') + "/server.properties")))
                    : ReadRemoteWorldName(sftp, remoteDirectory);
                if (!string.IsNullOrWhiteSpace(configured) && (configured == "." || configured == ".."
                    || configured.IndexOfAny(new[] { '/', '\\', '\0' }) >= 0))
                    throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The configured world name is not a single directory name; back it up manually.", "Le nom du monde configuré ne correspond pas à un seul dossier ; sauvegardez-le manuellement."));
                var roots = configuredWorldOnly ? new HashSet<string>(StringComparer.Ordinal)
                    : new HashSet<string>(StringComparer.Ordinal) { "world", "world_nether", "world_the_end" };
                if (!string.IsNullOrWhiteSpace(configured))
                {
                    roots.Add(configured);
                    roots.Add(configured + "_nether");
                    roots.Add(configured + "_the_end");
                }
                using (var target = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                using (var archive = new ZipArchive(target, ZipArchiveMode.Create))
                {
                    int count = 0;
                    bool foundConfigured = string.IsNullOrWhiteSpace(configured);
                    foreach (var entry in sftp.ListDirectory(remoteDirectory))
                    {
                        if (!roots.Contains(entry.Name))
                            continue;
                        if (entry.IsSymbolicLink || !entry.IsDirectory)
                            throw new InvalidDataException(ProjetInfo.AppLanguage.Text("World path is not a regular directory: ", "Le chemin du monde n’est pas un dossier ordinaire : ") + entry.Name);
                        BackupWorldDirectory(sftp, entry.FullName, entry.Name, archive, checksums, sizes);
                        foundConfigured |= string.Equals(entry.Name, configured, StringComparison.Ordinal);
                        count++;
                    }
                    if (count == 0 || !foundConfigured)
                        throw new InvalidOperationException(ProjetInfo.AppLanguage.Text("The configured world directory was not found. Check the server and level-name.", "Dossier du monde configuré introuvable. Vérifiez le serveur et level-name."));
                }
                sftp.Disconnect();
            }
            // Relire le ZIP terminé pour vérifier les tailles et empreintes des fichiers reçus.
            using (var archive = ZipFile.OpenRead(path))
            {
                foreach (var pair in checksums)
                {
                    ZipArchiveEntry entry = archive.GetEntry(pair.Key);
                    if (entry == null || entry.Length != sizes[pair.Key])
                        throw new InvalidDataException(ProjetInfo.AppLanguage.Text("A world file is missing or incomplete in the backup: ", "Un fichier du monde est absent ou incomplet dans la sauvegarde : ") + pair.Key);
                    using (Stream input = entry.Open())
                    using (SHA256 hash = SHA256.Create())
                        if (!string.Equals(BitConverter.ToString(hash.ComputeHash(input)), pair.Value, StringComparison.Ordinal))
                            throw new InvalidDataException(ProjetInfo.AppLanguage.Text("World backup verification failed for ", "Échec de la vérification de la sauvegarde du monde pour ") + pair.Key);
                }
            }
        }

        private static void BackupWorldDirectory(SftpClient sftp, string remotePath, string relativePath,
            ZipArchive archive, Dictionary<string, string> checksums, Dictionary<string, long> sizes)
        {
            archive.CreateEntry(relativePath + "/");
            foreach (var entry in sftp.ListDirectory(remotePath))
            {
                if (entry.Name == "." || entry.Name == "..")
                    continue;
                if (entry.Name.IndexOfAny(new[] { '/', '\\', '\0' }) >= 0 || entry.IsSymbolicLink)
                    throw new InvalidDataException(ProjetInfo.AppLanguage.Text("Unsupported world entry: ", "Entrée du monde non prise en charge : ") + entry.FullName);
                string relative = relativePath + "/" + entry.Name;
                if (entry.IsDirectory)
                {
                    BackupWorldDirectory(sftp, entry.FullName, relative, archive, checksums, sizes);
                    continue;
                }
                if (!entry.IsRegularFile)
                    throw new InvalidDataException(ProjetInfo.AppLanguage.Text("Unsupported world entry: ", "Entrée du monde non prise en charge : ") + entry.FullName);
                long size = entry.Attributes.Size;
                sizes.Add(relative, size);
                DateTime modified = entry.LastWriteTimeUtc;
                using (var output = archive.CreateEntry(relative, CompressionLevel.NoCompression).Open())
                using (SHA256 hash = SHA256.Create())
                using (var hashing = new CryptoStream(output, hash, CryptoStreamMode.Write))
                {
                    sftp.DownloadFile(entry.FullName, hashing);
                    hashing.FlushFinalBlock();
                    checksums.Add(relative, BitConverter.ToString(hash.Hash));
                }
                var after = sftp.GetAttributes(entry.FullName);
                if (after.Size != size || after.LastWriteTimeUtc != modified)
                    throw new InvalidOperationException(ProjetInfo.AppLanguage.Text("A world file changed during backup: ", "Un fichier du monde a changé pendant la sauvegarde : ") + relative);
            }
        }

        private static async Task<List<string>> LoadOfficialReleaseVersionsAsync()
        {
            const string manifestUrl = "https://launchermeta.mojang.com/mc/game/version_manifest.json";
            System.Net.ServicePointManager.SecurityProtocol |= System.Net.SecurityProtocolType.Tls12;
            string manifest = await VersionManifestClient.GetStringAsync(manifestUrl);
            int versionsStart = manifest.IndexOf("\"versions\"", StringComparison.Ordinal);
            if (versionsStart < 0)
                throw new InvalidOperationException(ProjetInfo.AppLanguage.Text("The official manifest does not contain a versions list.", "Le manifeste officiel ne contient aucune liste de versions."));

            string versionsJson = manifest.Substring(versionsStart);
            var versions = new List<string>();
            VersionMetadataUrls.Clear();
            foreach (Match entry in Regex.Matches(versionsJson, @"\{[^{}]*\}"))
            {
                Match id = Regex.Match(entry.Value, "\\\"id\\\"\\s*:\\s*\\\"([^\\\"]+)\\\"");
                Match type = Regex.Match(entry.Value, "\\\"type\\\"\\s*:\\s*\\\"([^\\\"]+)\\\"");
                Match url = Regex.Match(entry.Value, "\\\"url\\\"\\s*:\\s*\\\"([^\\\"]+)\\\"");
                if (!id.Success || !type.Success || !url.Success || !string.Equals(type.Groups[1].Value, "release", StringComparison.OrdinalIgnoreCase))
                    continue;

                versions.Add(id.Groups[1].Value);
                VersionMetadataUrls[id.Groups[1].Value] = url.Groups[1].Value;
            }

            versions = versions.Distinct(StringComparer.Ordinal).ToList();
            if (versions.Count == 0)
                throw new InvalidOperationException(ProjetInfo.AppLanguage.Text("The official manifest does not contain any stable Minecraft releases.", "Le manifeste officiel ne contient aucune version stable de Minecraft."));

            return versions;
        }
        private void Form_choix_versions_VisibleChanged(object sender, EventArgs e)
        {
            if (Visible)
                StartListeningToConsole();
            else
                StopListeningToConsole();
        }

        private void StartListeningToConsole()
        {
            if (consoleListenersAttached)
                return;

            Form_connection.OutputReceivedBroadcast += outputHandler;
            Form_connection.ConnectionStateChanged += connectionStateHandler;
            consoleListenersAttached = true;
        }

        private void Form_choix_versions_FormClosed(object sender, FormClosedEventArgs e)
        {
            StopListeningToConsole();
        }

        private void StopListeningToConsole()
        {
            if (!consoleListenersAttached)
                return;

            Form_connection.OutputReceivedBroadcast -= outputHandler;
            Form_connection.ConnectionStateChanged -= connectionStateHandler;
            consoleListenersAttached = false;
        }

        private void HandleSshOutput(object sender, DataReceivedEventArgs output)
        {
            if (string.IsNullOrEmpty(output.Data))
                return;

            if (suppressJavaCommandOutput && !output.Data.Contains("[Java Error]"))
                return;

            Form_connection.PostOutput(rtb_cmd, output.Data + Environment.NewLine);
        }

        private void HandleConnectionStateChanged(bool connected)
        {
            Form_connection.PostOutput(rtb_cmd, connected
                ? "[Info] Status: Connected" + Environment.NewLine
                : "[Info] Status: Disconnected" + Environment.NewLine);
        }

        // Retourne à la sélection des serveurs et remonte d’un niveau dans le shell distant.
        private void Btn_retour_Click(object sender, EventArgs e)
        {
            if (modpackUpdateMode || vanillaUpdateMode)
            {
                Close();
                return;
            }

            Form_selection selection = new Form_selection();
            selection.Show();
            this.Hide();
            Form_connection.SendCommand("cd ..", rtb_cmd);

        }

       
        // Configure un serveur standard puis ouvre son panneau de contrôle.
        private async void btn_ok_Click(object sender, EventArgs e)
        {
            if (vanillaUpdateMode)
            {
                await UpdateVanillaServerAsync();
                return;
            }

            SetInstallationBusy(true, ProjetInfo.AppLanguage.Text("Preparing the Minecraft server...", "Préparation du serveur Minecraft..."));
            try
            {
                if (await ConfigureServerAsync() && !chkbox_map.Checked)
                {
                    SetInstallationBusy(false);
                    await CompleteSetupAsync();
                }
            }
            finally
            {
                SetInstallationBusy(false);
            }
        }

        private async Task UpdateVanillaServerAsync()
        {
            string version = cmb_box.Text;
            if (string.IsNullOrWhiteSpace(version))
            {
                MessageBox.Show(this, ProjetInfo.AppLanguage.Text("Select a Minecraft release before continuing.", "Sélectionnez une version de Minecraft avant de continuer."), ProjetInfo.AppLanguage.Text("Minecraft version", "Version de Minecraft"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (MessageBox.Show(this,
                string.Format(ProjetInfo.AppLanguage.Text("Update this vanilla server to Minecraft {0}? The server must be stopped. Its world save, server.properties, and startup files will be preserved.", "Mettre à jour ce serveur vanilla vers Minecraft {0} ? Le serveur doit être arrêté. Le monde, server.properties et les fichiers de démarrage seront conservés."), version),
                ProjetInfo.AppLanguage.Text("Update vanilla server", "Mise à jour du serveur vanilla"),
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning) != DialogResult.Yes)
                return;

            string temporaryJar = Path.Combine(AppDataPaths.Temporary, "serverhome-minecraft-" + Guid.NewGuid().ToString("N") + ".jar");
            btn_ok.Enabled = false;
            SetInstallationBusy(true, ProjetInfo.AppLanguage.Text("Updating vanilla server to Minecraft ", "Mise à jour du serveur vanilla vers Minecraft ") + version + "...");
            try
            {
                await EnsureRemoteServerStoppedAsync();
                int requiredJavaMajor = await GetRequiredJavaMajorAsync(version);
                SetTransferStatus(ProjetInfo.AppLanguage.Text("Verifying Java ", "Vérification de Java ") + requiredJavaMajor + "...", 0);
                if (!await EnsureJavaRuntimeAsync(requiredJavaMajor))
                    throw new InvalidOperationException("Java " + requiredJavaMajor + ProjetInfo.AppLanguage.Text(" could not be installed or verified on the server.", " n’a pas pu être installé ou vérifié sur le serveur."));
                javaRuntimeCheckedVersion = version;

                SetTransferStatus(ProjetInfo.AppLanguage.Text("Downloading the official Minecraft ", "Téléchargement du serveur officiel Minecraft ") + version + ProjetInfo.AppLanguage.Text(" server jar...", " au format jar..."), 10);
                Tuple<string, string> downloadMetadata = await GetOfficialServerDownloadMetadataAsync(version);
                await DownloadAndValidateOfficialServerJarAsync(downloadMetadata.Item1, downloadMetadata.Item2, temporaryJar);

                string remoteDirectory = "/home/" + Form_connection.Nom_serveur + "/VosServeurs/" + Nom;
                string remoteTemporaryJar = remoteDirectory.TrimEnd('/') + "/.serverhome-server-update-" + Guid.NewGuid().ToString("N") + ".tmp";
                var connectionInfo = new ConnectionInfo(Form_connection.IP, Form_connection.Nom_serveur,
                    new PasswordAuthenticationMethod(Form_connection.Nom_serveur, Form_connection.MotDePasseGlobal));
                await Task.Run(() =>
                {
                    using (var sftp = new SftpClient(connectionInfo))
                    {
                        sftp.Connect();
                        if (!sftp.Exists(remoteDirectory.TrimEnd('/') + "/server.jar"))
                            throw new FileNotFoundException(ProjetInfo.AppLanguage.Text("The vanilla server.jar no longer exists; no server files were replaced.", "Le fichier server.jar vanilla n’existe plus ; aucun fichier serveur n’a été remplacé."));
                        using (var source = new FileStream(temporaryJar, FileMode.Open, FileAccess.Read, FileShare.Read))
                            sftp.UploadFile(source, remoteTemporaryJar, true);
                        sftp.Disconnect();
                    }

                    try
                    {
                        using (var client = new SshClient(connectionInfo))
                        {
                            client.Connect();
                            // Le serveur a pu redémarrer pendant l'envoi : contrôler à nouveau avant le remplacement.
                            var processCheck = client.RunCommand("pgrep -u \"$(id -u)\" -f '[j]ava' >/dev/null");
                            if (processCheck.ExitStatus == 0)
                                throw new InvalidOperationException(ProjetInfo.AppLanguage.Text("Stop the Minecraft server before replacing server.jar.", "Arrêtez le serveur Minecraft avant de remplacer server.jar."));
                            if (processCheck.ExitStatus != 1)
                                throw new InvalidOperationException(ProjetInfo.AppLanguage.Text("Could not verify that the Minecraft server is stopped: ", "Impossible de vérifier que le serveur Minecraft est arrêté : ") + processCheck.Error);

                            string commandText = "mv -f -- " + QuoteShellArgument(remoteTemporaryJar) + " "
                                + QuoteShellArgument(remoteDirectory.TrimEnd('/') + "/server.jar");
                            var replaceCommand = client.RunCommand(commandText);
                            client.Disconnect();
                            if (replaceCommand.ExitStatus != 0)
                                throw new InvalidOperationException(ProjetInfo.AppLanguage.Text("Could not replace the vanilla server jar: ", "Impossible de remplacer le fichier jar du serveur vanilla : ") + replaceCommand.Error);
                        }
                    }
                    catch
                    {
                        try
                        {
                            using (var cleanup = new SftpClient(connectionInfo))
                            {
                                cleanup.Connect();
                                if (cleanup.Exists(remoteTemporaryJar))
                                    cleanup.DeleteFile(remoteTemporaryJar);
                                cleanup.Disconnect();
                            }
                        }
                        catch (Exception cleanupException)
                        {
                            Form_connection.LogToFile("Could not remove temporary remote server jar: " + cleanupException.Message);
                        }
                        throw;
                    }
                });

                await RecordServerTypeAsync(ServerRegistry.TypeVanilla, version);
                SetTransferStatus(ProjetInfo.AppLanguage.Text("Minecraft ", "Minecraft ") + version + ProjetInfo.AppLanguage.Text(" installed. The world save and server settings were preserved.", " installé. Le monde et les paramètres du serveur ont été conservés."), 100);
                lbl_information.Text = ProjetInfo.AppLanguage.Text("Updated to Minecraft ", "Mise à jour vers Minecraft ") + version + ProjetInfo.AppLanguage.Text(". Start the server when ready; its world save was preserved.", ". Le monde a été conservé ; vous pouvez démarrer le serveur.");
                AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("Vanilla server updated to Minecraft ", "Serveur vanilla mis à jour vers Minecraft ") + version + ProjetInfo.AppLanguage.Text("; only server.jar was replaced.", " ; seul server.jar a été remplacé."));
                SetInstallationBusy(false);
                Close();
            }
            catch (Exception ex)
            {
                SetTransferStatus(ProjetInfo.AppLanguage.Text("Vanilla server update failed: ", "Échec de la mise à jour du serveur vanilla : ") + ex.Message, progressBar_transfer.Value);
                AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("Vanilla server update failed: ", "Échec de la mise à jour du serveur vanilla : ") + ex.Message);
                MessageBox.Show(this, ProjetInfo.AppLanguage.Text("Could not update the vanilla server: ", "Impossible de mettre à jour le serveur vanilla : ") + ex.Message, ProjetInfo.AppLanguage.Text("Server update", "Mise à jour du serveur"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                try
                {
                    if (File.Exists(temporaryJar))
                        File.Delete(temporaryJar);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    Form_connection.LogToFile("Could not remove temporary vanilla server jar: " + ex.Message);
                }
                SetInstallationBusy(false);
                if (!IsDisposed)
                    btn_ok.Enabled = cmb_box.SelectedItem != null;
            }
        }

        private static async Task<Tuple<string, string>> GetOfficialServerDownloadMetadataAsync(string version)
        {
            if (!VersionMetadataUrls.TryGetValue(version, out string metadataUrl))
                throw new InvalidOperationException(ProjetInfo.AppLanguage.Text("The selected version is not in the official Minecraft release manifest.", "La version sélectionnée ne figure pas dans le manifeste officiel des versions Minecraft."));

            string metadata = await VersionManifestClient.GetStringAsync(metadataUrl);
            Match serverDownload = Regex.Match(metadata,
                "\\\"server\\\"\\s*:\\s*\\{[^}]*?\\\"url\\\"\\s*:\\s*\\\"(?<url>[^\\\"]+)\\\"[^}]*?\\\"sha1\\\"\\s*:\\s*\\\"(?<sha1>[a-fA-F0-9]{40})\\\"|\\\"server\\\"\\s*:\\s*\\{[^}]*?\\\"sha1\\\"\\s*:\\s*\\\"(?<sha1First>[a-fA-F0-9]{40})\\\"[^}]*?\\\"url\\\"\\s*:\\s*\\\"(?<urlAfterSha1>[^\\\"]+)\\\"");
            if (!serverDownload.Success)
                throw new InvalidOperationException(ProjetInfo.AppLanguage.Text("Mojang does not provide a dedicated server jar for Minecraft ", "Mojang ne fournit pas de jar serveur dédié pour Minecraft ") + version + ".");

            string downloadUrl = serverDownload.Groups["url"].Success
                ? serverDownload.Groups["url"].Value
                : serverDownload.Groups["urlAfterSha1"].Value;
            string sha1 = serverDownload.Groups["sha1"].Success
                ? serverDownload.Groups["sha1"].Value
                : serverDownload.Groups["sha1First"].Value;
            if (!Uri.TryCreate(downloadUrl, UriKind.Absolute, out Uri uri)
                || uri.Scheme != Uri.UriSchemeHttps
                || !(uri.Host.Equals("mojang.com", StringComparison.OrdinalIgnoreCase)
                    || uri.Host.EndsWith(".mojang.com", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The official manifest returned an untrusted server download URL.", "Le manifeste officiel a fourni une URL de téléchargement serveur non fiable."));

            return Tuple.Create(uri.AbsoluteUri, sha1.ToLowerInvariant());
        }

        private static async Task DownloadAndValidateOfficialServerJarAsync(string downloadUrl, string expectedSha1, string destinationPath)
        {
            using (var response = await ModrinthClient.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead))
            {
                response.EnsureSuccessStatusCode();
                if (response.Content.Headers.ContentLength.HasValue && response.Content.Headers.ContentLength.Value > 1024L * 1024 * 1024)
                    throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The official server jar exceeds the 1 GiB safety limit.", "Le jar officiel du serveur dépasse la limite de sécurité de 1 Gio."));

                using (var input = await response.Content.ReadAsStreamAsync())
                using (var output = new FileStream(destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    await input.CopyToAsync(output);
            }

            string actualSha1;
            using (var sha1 = SHA1.Create())
            using (var file = new FileStream(destinationPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                actualSha1 = BitConverter.ToString(sha1.ComputeHash(file)).Replace("-", string.Empty).ToLowerInvariant();
            if (!string.Equals(actualSha1, expectedSha1, StringComparison.Ordinal))
                throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The downloaded server jar failed Mojang's SHA-1 integrity check.", "Le jar serveur téléchargé a échoué au contrôle d’intégrité SHA-1 de Mojang."));

            using (var file = new FileStream(destinationPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var archive = new ZipArchive(file, ZipArchiveMode.Read))
            {
                if (archive.Entries.Count == 0)
                    throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The downloaded server jar is not a valid Minecraft archive.", "Le jar serveur téléchargé n’est pas une archive Minecraft valide."));
            }
        }

        // Transfère les paramètres et installe le serveur demandé avec le script distant.
        private async Task<bool> ConfigureServerAsync()
        {
            string versions = cmb_box.Text;
            if (string.IsNullOrWhiteSpace(versions))
            {
                MessageBox.Show(ProjetInfo.AppLanguage.Text("Select a Minecraft release before continuing.", "Sélectionnez une version de Minecraft avant de continuer."), ProjetInfo.AppLanguage.Text("Minecraft version", "Version de Minecraft"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }

            int requiredJavaMajor;
            try
            {
                requiredJavaMajor = await GetRequiredJavaMajorAsync(versions);
            }
            catch (Exception ex)
            {
                MessageBox.Show(ProjetInfo.AppLanguage.Text("Could not determine the Java version required by Minecraft ", "Impossible de déterminer la version de Java requise par Minecraft ") + versions + ": " + ex.Message, ProjetInfo.AppLanguage.Text("Java version", "Version de Java"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }

            if (javaRuntimeCheckedVersion != versions)
            {
                SetMinecraftVersionStatus(ProjetInfo.AppLanguage.Text("Downloading / verifying Java ", "Téléchargement / vérification de Java ") + requiredJavaMajor + ProjetInfo.AppLanguage.Text(" for Minecraft ", " pour Minecraft ") + versions + "...");
                SetTransferStatus(ProjetInfo.AppLanguage.Text("Downloading / verifying Java ", "Téléchargement / vérification de Java ") + requiredJavaMajor + "...", 0);
                try
                {
                    if (!await EnsureJavaRuntimeAsync(requiredJavaMajor))
                    {
                        MessageBox.Show("Java " + requiredJavaMajor + ProjetInfo.AppLanguage.Text(" could not be installed or verified. Check the SSH connection and sudo permissions, then try again.", " n’a pas pu être installé ou vérifié. Vérifiez la connexion SSH et les permissions sudo, puis réessayez."), ProjetInfo.AppLanguage.Text("Java version", "Version de Java"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                        return false;
                    }

                    javaRuntimeCheckedVersion = versions;
                    SetMinecraftVersionStatus("Java " + requiredJavaMajor + ProjetInfo.AppLanguage.Text(" is ready for Minecraft ", " est prêt pour Minecraft ") + versions + ".");
                }
                catch (Exception ex)
                {
                    SetMinecraftVersionStatus(ProjetInfo.AppLanguage.Text("Java verification failed.", "Échec de la vérification de Java."));
                    MessageBox.Show(ProjetInfo.AppLanguage.Text("Could not verify the remote Java runtime: ", "Impossible de vérifier Java sur le serveur distant : ") + ex.Message, ProjetInfo.AppLanguage.Text("Java version", "Version de Java"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return false;
                }
            }

            SetTransferStatus(ProjetInfo.AppLanguage.Text("Uploading server configuration...", "Transfert de la configuration du serveur..."), 0);
            var connectionInfo = new ConnectionInfo(Form_connection.IP, Form_connection.Nom_serveur, new PasswordAuthenticationMethod(Form_connection.Nom_serveur, Form_connection.MotDePasseGlobal));

            this.Enabled = false;
            var previousCursor = Cursor;
            Cursor = Cursors.WaitCursor;
            try
            {
                await Task.Run(() =>
                {
                    using (var sftp = new SftpClient(connectionInfo))
                    {
                        sftp.Connect();
                        string remoteDirectory = $"/home/{Form_connection.Nom_serveur}/VosServeurs/{Nom}";
                        string remoteFile = remoteDirectory.TrimEnd('/') + "/server.properties";

                        if (!sftp.Exists(remoteDirectory))
                            sftp.CreateDirectory(remoteDirectory);

                        using (var fileStream = EmbeddedServerFiles.OpenRead("server.properties"))
                            sftp.UploadFile(fileStream, remoteFile);

                        using (var jvmStream = EmbeddedServerFiles.OpenRead("user_jvm_args.txt"))
                            sftp.UploadFile(jvmStream, remoteDirectory.TrimEnd('/') + "/user_jvm_args.txt", true);

                        sftp.Disconnect();
                    }
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show(ProjetInfo.AppLanguage.Text("Upload failed: ", "Échec du transfert : ") + ex.Message, ProjetInfo.AppLanguage.Text("SFTP Error", "Erreur SFTP"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
            finally
            {
                Cursor = previousCursor;
                this.Enabled = true;
            }

            if (HostMode.IsLocal)
            {
                try
                {
                    SetInstallationBusy(true, ProjetInfo.AppLanguage.Text("Installing the Minecraft server...", "Installation du serveur Minecraft..."));
                    await LocalInstallVanillaAsync(versions);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(ProjetInfo.AppLanguage.Text("Could not install the server: ", "Impossible d’installer le serveur : ") + ex.Message, "Installation", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return false;
                }
                await RecordServerTypeAsync(ServerRegistry.TypeVanilla, versions);
                return true;
            }

            if (!await EnsureShellResponsiveAsync())
            {
                MessageBox.Show(ProjetInfo.AppLanguage.Text("The transfer finished, but SSH is not responding. Check the connection and try again.", "Le transfert est terminé, mais SSH ne répond pas. Vérifiez la connexion et réessayez."), ProjetInfo.AppLanguage.Text("SSH Connection", "Connexion SSH"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }

            try
            {
                var shell = Form_connection.CmdInfos;
                Form_connection.WriteShellInput(shell, "ls -la");
                Form_connection.WriteShellInput(shell, "echo __TRANSFER_DONE__");

                string scriptBase64 = Convert.ToBase64String(EmbeddedServerFiles.ReadAllBytes("setup.sh"));
                Form_connection.WriteShellInput(shell, "printf %s " + QuoteShellArgument(scriptBase64) + " | base64 -d > setup.sh");
                Form_connection.WriteShellInput(shell, "echo setup script copied");
                Form_connection.WriteShellInput(shell, "dos2unix setup.sh");
                Form_connection.WriteShellInput(shell, "chmod +x setup.sh");

                string marker = "__SERVER_SETUP_DONE__" + Guid.NewGuid().ToString("N");
                bool setupCompleted = await RunShellCommandAndWaitAsync("./setup.sh " + versions, marker, 600000);
                if (!setupCompleted)
                {
                    MessageBox.Show(ProjetInfo.AppLanguage.Text("The server installation timed out. Check the terminal before trying again.", "Le délai d’installation du serveur a expiré. Vérifiez le terminal avant de réessayer."), "Installation", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return false;
                }

                if (!await PrepareServerScriptsAsync())
                {
                    MessageBox.Show(ProjetInfo.AppLanguage.Text("The server was installed, but its startup scripts could not be prepared. Check the terminal before continuing.", "Le serveur est installé, mais ses scripts de démarrage n’ont pas pu être préparés. Vérifiez le terminal avant de continuer."), "Installation", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return false;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(ProjetInfo.AppLanguage.Text("Could not finish server setup: ", "Impossible de terminer la configuration du serveur : ") + ex.Message, ProjetInfo.AppLanguage.Text("SSH Error", "Erreur SSH"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }

            await RecordServerTypeAsync(ServerRegistry.TypeVanilla, versions);
            return true;
        }

        private static async Task<int> GetRequiredJavaMajorAsync(string minecraftVersion)
        {
            if (VersionMetadataUrls.TryGetValue(minecraftVersion, out string metadataUrl))
            {
                string metadata = await VersionManifestClient.GetStringAsync(metadataUrl);
                Match javaVersion = Regex.Match(metadata, "\\\"javaVersion\\\"\\s*:\\s*\\{[^}]*\\\"majorVersion\\\"\\s*:\\s*(?<major>[0-9]+)");
                if (javaVersion.Success && int.TryParse(javaVersion.Groups["major"].Value, out int metadataMajor))
                    return metadataMajor;
            }

            if (!Version.TryParse(minecraftVersion, out Version parsedVersion))
                throw new InvalidOperationException(ProjetInfo.AppLanguage.Text("The release metadata did not include a valid Java runtime requirement.", "Les métadonnées de la version ne précisent pas une version de Java valide."));

            if (parsedVersion.Major >= 26)
                return 25;
            if (parsedVersion.Major != 1)
                throw new InvalidOperationException(ProjetInfo.AppLanguage.Text("The release metadata did not include a Java runtime requirement.", "Les métadonnées de la version ne précisent pas la version de Java requise."));
            if (parsedVersion >= new Version(1, 20, 5))
                return 21;
            if (parsedVersion >= new Version(1, 17))
                return 17;
            return 8;
        }

        private async void cmb_box_SelectedIndexChanged(object sender, EventArgs e)
        {
            string selectedVersion = cmb_box.Text;
            if (string.IsNullOrWhiteSpace(selectedVersion))
                return;

            javaRuntimeCheckedVersion = null;
            Enabled = false;
            Cursor previousCursor = Cursor;
            Cursor = Cursors.WaitCursor;
            SetMinecraftVersionStatus(ProjetInfo.AppLanguage.Text("Checking the Java version required for Minecraft ", "Vérification de la version Java requise pour Minecraft ") + selectedVersion + "...");
            SetTransferStatus(ProjetInfo.AppLanguage.Text("Checking Java for Minecraft ", "Vérification de Java pour Minecraft ") + selectedVersion + "...", 0);
            try
            {
                int requiredJavaMajor = await GetRequiredJavaMajorAsync(selectedVersion);
                if (IsDisposed || Disposing)
                    return;
                SetMinecraftVersionStatus(ProjetInfo.AppLanguage.Text("Downloading / verifying Java ", "Téléchargement / vérification de Java ") + requiredJavaMajor + ProjetInfo.AppLanguage.Text(" for Minecraft ", " pour Minecraft ") + selectedVersion + "...");
                SetTransferStatus(ProjetInfo.AppLanguage.Text("Downloading / verifying Java ", "Téléchargement / vérification de Java ") + requiredJavaMajor + "...", 0);
                bool javaReady = await EnsureJavaRuntimeAsync(requiredJavaMajor);
                if (IsDisposed || Disposing)
                    return;
                if (javaReady)
                {
                    javaRuntimeCheckedVersion = selectedVersion;
                    SetMinecraftVersionStatus("Java " + requiredJavaMajor + ProjetInfo.AppLanguage.Text(" is ready for Minecraft ", " est prêt pour Minecraft ") + selectedVersion + ".");
                    SetTransferStatus(ProjetInfo.AppLanguage.Text("Java is installed and compatible.", "Java est installé et compatible."), 0);
                }
                else
                {
                    SetMinecraftVersionStatus(ProjetInfo.AppLanguage.Text("Java installation or verification failed.", "Échec de l’installation ou de la vérification de Java."));
                    MessageBox.Show("Java " + requiredJavaMajor + ProjetInfo.AppLanguage.Text(" could not be installed or verified. Check the SSH connection and sudo permissions, then try again.", " n’a pas pu être installé ou vérifié. Vérifiez la connexion SSH et les permissions sudo, puis réessayez."), ProjetInfo.AppLanguage.Text("Java version", "Version de Java"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !Disposing)
                {
                    SetMinecraftVersionStatus(ProjetInfo.AppLanguage.Text("Could not verify Java for this version.", "Impossible de vérifier Java pour cette version."));
                    MessageBox.Show(ProjetInfo.AppLanguage.Text("Could not verify the remote Java runtime: ", "Impossible de vérifier Java sur le serveur distant : ") + ex.Message, ProjetInfo.AppLanguage.Text("Java version", "Version de Java"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
            finally
            {
                if (!IsDisposed && !Disposing)
                {
                    Cursor = previousCursor;
                    Enabled = true;
                    if (vanillaUpdateMode)
                        btn_ok.Enabled = cmb_box.SelectedItem != null;
                }
            }
        }

        private void InitializeInstallationOverlay()
        {
            installationOverlay = new InstallationProgressOverlay();
            Controls.Add(installationOverlay);
            installationOverlay.BringToFront();
        }

        private void SetInstallationBusy(bool busy, string status = null)
        {
            if (IsDisposed || !IsHandleCreated)
                return;
            if (InvokeRequired)
            {
                BeginInvoke(new Action(() => SetInstallationBusy(busy, status)));
                return;
            }

            if (installationOverlay == null)
                return;
            if (busy)
            {
                Form_connection.HideSshConsoleWindow();
                installationOverlay.SetProgress(string.IsNullOrWhiteSpace(status) ? ProjetInfo.AppLanguage.Text("Preparing...", "Préparation...") : status);
                installationOverlay.Visible = true;
                installationOverlay.BringToFront();
                installationOverlay.Focus();
                Cursor = Cursors.WaitCursor;
                lockedTerminalWindow = Application.OpenForms.Cast<Form>()
                    .FirstOrDefault(form => string.Equals(form.GetType().Name, "Form_Terminal_Linux", StringComparison.Ordinal));
                if (lockedTerminalWindow != null)
                {
                    lockedTerminalWasEnabled = lockedTerminalWindow.Enabled;
                    lockedTerminalWindow.Enabled = false;
                }
            }
            else
            {
                installationOverlay.Visible = false;
                Cursor = Cursors.Default;
                if (lockedTerminalWindow != null && !lockedTerminalWindow.IsDisposed)
                    lockedTerminalWindow.Enabled = lockedTerminalWasEnabled;
                lockedTerminalWindow = null;
            }
        }

        private void SetMinecraftVersionStatus(string status)
        {
            if (IsDisposed || !IsHandleCreated)
                return;

            if (InvokeRequired)
            {
                BeginInvoke(new Action(() => SetMinecraftVersionStatus(status)));
                return;
            }

            lbl_information.Text = status;
            lbl_information.Enabled = true;
        }

        private async Task<bool> EnsureJavaRuntimeAsync(int requiredJavaMajor)
        {
            if (HostMode.IsLocal)
                return await LocalEnsureJavaAsync(requiredJavaMajor);
            string marker = "__JAVA_RUNTIME_READY__" + Guid.NewGuid().ToString("N");
            string password = QuoteShellArgument(Form_connection.MotDePasseGlobal ?? string.Empty);
            string sudoPassword = "printf '%s\\n' " + password + " | sudo -S ";
            string logFile = QuoteShellArgument("/tmp/serverhome-java-" + Guid.NewGuid().ToString("N") + ".log");
            string command =
                "required_java=" + requiredJavaMajor + "; log_file=" + logFile + "; " +
                "if ! { " + sudoPassword + "apt-get update -qq && " + sudoPassword + "apt-get install -y -qq openjdk-\"$required_java\"-jre-headless; } >\"$log_file\" 2>&1; then " +
                "echo '[Java Error] Ubuntu could not install Java '\"$required_java\"'; package manager output follows:' >&2; " +
                "tail -n 12 \"$log_file\" | sed 's/^/[Java Error] /' >&2; rm -f \"$log_file\"; exit 1; fi; rm -f \"$log_file\"; " +
                "java_path=$(update-alternatives --list java 2>/dev/null | grep -E \"/java-${required_java}-openjdk[^/]*/(jre/)?bin/java$\" | head -n 1); " +
                "if [ -z \"$java_path\" ]; then echo '[Java Error] Java '\"$required_java\"' was installed, but no matching runtime was registered.' >&2; " +
                "update-alternatives --list java 2>&1 | sed 's/^/[Java Error] /' >&2; exit 1; fi; " +
                sudoPassword + "update-alternatives --set java \"$java_path\" >/dev/null 2>&1 || { echo '[Java Error] Could not select Java '\"$required_java\"'.' >&2; exit 1; }; " +
                "current_java=$(java -version 2>&1 | awk -F '\"' '/version/ { split($2, version, /\\./); if (version[1] == 1) print version[2]; else print version[1]; exit }'); " +
                "if [ -z \"$current_java\" ] || [ \"$current_java\" -ne \"$required_java\" ]; then " +
                "echo '[Java Error] Expected Java '\"$required_java\"' but the selected runtime reported:' >&2; " +
                "java -version 2>&1 | sed 's/^/[Java Error] /' >&2; exit 1; fi; " +
                "echo '[Java] OpenJDK '\"$current_java\"' is ready.'";

            suppressJavaCommandOutput = true;
            try
            {
                return await RunShellCommandAndWaitAsync(command, marker, 300000);
            }
            finally
            {
                suppressJavaCommandOutput = false;
            }
        }

        // Bouton pour choisir le dossier de son serveur
        // Transfère le dossier choisi et revient au panneau du serveur si l’envoi réussit.
        private async void btn_url_Click(object sender, EventArgs e)
        {
            if (modpackUpdateMode && MessageBox.Show(this,
                ProjetInfo.AppLanguage.Text("Update this modded server from the selected folder? The server will be stopped, and the existing world, server settings, and launch files will be preserved.", "Mettre à jour ce serveur moddé depuis le dossier sélectionné ? Le serveur sera arrêté ; le monde, les paramètres et les fichiers de démarrage seront conservés."),
                ProjetInfo.AppLanguage.Text("Confirm custom modpack update", "Confirmer la mise à jour du modpack local"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;
            ExtraUploadRequest extraRequest = null;
            if (modpackUpdateMode && !TryPrepareExtraRequest(out extraRequest))
                return;

            SetInstallationBusy(true, modpackUpdateMode ? ProjetInfo.AppLanguage.Text("Updating the custom modpack...", "Mise à jour du modpack local...") : chkBox_modpack.Checked ? ProjetInfo.AppLanguage.Text("Preparing the custom modpack...", "Préparation du modpack local...") : ProjetInfo.AppLanguage.Text("Preparing the selected server files...", "Préparation des fichiers serveur sélectionnés..."));
            try
            {
                bool uploadSucceeded = chkBox_modpack.Checked
                    ? await InstallCustomModpackAsync(txtb_url.Text)
                    : await UploadSelectedFolderAsync();
                if (uploadSucceeded && modpackUpdateMode)
                {
                    if (!chkBox_modpack.Checked)
                        await RefreshAntiCheatCollectorAsync("/home/" + Form_connection.Nom_serveur + "/VosServeurs/" + Nom, null, null);
                    await ApplyExtraAfterUpdateAsync(extraRequest);
                    SetInstallationBusy(false);
                    Close();
                    return;
                }
                if (uploadSucceeded && !chkbox_map.Checked)
                {
                    SetInstallationBusy(false);
                    await CompleteSetupAsync();
                }
            }
            finally
            {
                SetInstallationBusy(false);
            }
        }

        private async Task<bool> InstallCustomModpackAsync(string localPath)
        {
            if (!Directory.Exists(localPath))
            {
                MessageBox.Show(this, ProjetInfo.AppLanguage.Text("The selected modpack folder does not exist.", "Le dossier du modpack sélectionné n’existe pas."), ProjetInfo.AppLanguage.Text("Modpack upload", "Transfert du modpack"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }

            try
            {
                bool fabricServerPack = IsServerPackCreatorFabric(localPath);
                if (modpackUpdateMode && fabricServerPack)
                {
                    string backup = await BackupWorldBeforeFabricUpdateAsync();
                    throw new InvalidOperationException(ProjetInfo.AppLanguage.Text("The world was backed up to ", "Le monde a été sauvegardé dans ") + backup + ProjetInfo.AppLanguage.Text(". The Fabric update remains blocked because replacing mods and the launcher is not yet recoverable. No server files were changed.", ". La mise à jour Fabric reste bloquée car le remplacement des mods et du lanceur n’est pas encore récupérable. Aucun fichier serveur n’a été modifié."));
                }
                if (fabricServerPack)
                    await ValidateAndPrepareFabricServerPackAsync(localPath);

                string[] candidateScripts = (fabricServerPack ? new string[0] : Directory.GetFiles(localPath, "*.sh", SearchOption.AllDirectories))
                    .Where(path => !string.Equals(Path.GetFileName(path), "start.sh", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(Path.GetFileName(path), "run.sh", StringComparison.OrdinalIgnoreCase)
                        && !IsServerPackCreatorJavaHelper(path))
                    .OrderBy(path => string.Equals(Path.GetFileName(path), "startserver.sh", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                    .ThenBy(path => path, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                bool hasAdoptableLauncher = candidateScripts.Any(path => IsAdoptableLauncher(path) && string.Equals(Path.GetDirectoryName(path), localPath.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
                string[] installerScripts = ExcludeLauncherScripts(candidateScripts);
                string remoteDirectory = "/home/" + Form_connection.Nom_serveur + "/VosServeurs/" + Nom;
                PreparedServerPack fallback = null;
                string[] recognizedScripts = installerScripts.Where(IsRecognizedShellInstaller).ToArray();
                string windowsInstaller = !fabricServerPack && recognizedScripts.Length == 0 ? FindWindowsInstaller(localPath) : null;
                if (windowsInstaller != null)
                    installerScripts = recognizedScripts;
                bool needsFallback = !fabricServerPack && installerScripts.Length == 0 && !hasAdoptableLauncher
                    && !Directory.GetFiles(localPath, "start.sh", SearchOption.AllDirectories).Any()
                    && !Directory.GetFiles(localPath, "run.sh", SearchOption.AllDirectories).Any();
                if (windowsInstaller != null || needsFallback)
                {
                    fallback = windowsInstaller == null ? FindFallbackModLoader(localPath) : PrepareWindowsInstallerPack(windowsInstaller, null, null);
                    if (windowsInstaller != null)
                    {
                        string[] launchers = Directory.GetFiles(localPath, "start.sh", SearchOption.AllDirectories)
                            .Concat(Directory.GetFiles(localPath, "run.sh", SearchOption.AllDirectories)).ToArray();
                        if (launchers.Any(path => !string.Equals(Path.GetDirectoryName(path), fallback.ServerDirectory, StringComparison.OrdinalIgnoreCase)))
                            throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The Windows installer and Linux launcher are in different server folders.", "L’installateur Windows et le lanceur Linux se trouvent dans des dossiers serveur différents."));
                    }
                    if (fallback.RequiresGeneratedLoader)
                        await ValidateFallbackModLoaderAsync(fallback);
                    localPath = fallback.ServerDirectory;
                    if (modpackUpdateMode)
                        await BackupWorldBeforeLoaderUpdateAsync();
                    else
                        await EnsureFallbackDestinationAsync(remoteDirectory);
                    if (fallback.WindowsInstaller != null)
                        await EnsureWineAsync(fallback.WindowsInstallerIs32Bit);
                }
                if (!fabricServerPack)
                {
                    // Le bon Java est nécessaire dès l'installateur du chargeur ; le pack Fabric le vérifie déjà dans sa préparation.
                    string packMinecraft = DetectCustomPackMinecraftVersion(localPath, fallback?.LoaderKind, fallback?.LoaderVersion);
                    if (packMinecraft == null)
                        AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("Minecraft version of the pack not found; the Java check was skipped.", "Version Minecraft du pack introuvable ; la vérification de Java est ignorée."));
                    else if (!await EnsureModpackJavaRuntimeAsync(localPath, packMinecraft))
                        return false;
                }
                if (modpackUpdateMode)
                    await EnsureRemoteServerStoppedAsync();
                if (HostMode.IsLocal)
                {
                    string hint = null;
                    try { hint = GetModpackMinecraftVersion(localPath); }
                    catch (Exception hintException) when (hintException is IOException || hintException is InvalidDataException) { }
                    LocalRememberPack(hint, fallback?.LoaderKind, fallback?.LoaderVersion);
                }
                if (!await UploadSelectedFolderAsync(localPath, verifyLocalModpack: false,
                    finalizeServerFiles: false, prepareStartupScripts: false, preserveServerConfiguration: modpackUpdateMode,
                    recordFabricModInventory: fabricServerPack))
                    return false;

                foreach (string script in installerScripts)
                {
                    string relativeScript = GetRelativePath(localPath, script).Replace('\\', '/');
                    string marker = "__CUSTOM_MODPACK_INSTALLER_DONE__" + Guid.NewGuid().ToString("N");
                    bool installOnly;
                    string command = BuildInstallerCommand(remoteDirectory, relativeScript, script, out installOnly);
                    AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("Running custom modpack installer ", "Exécution du programme d’installation du modpack local ") + relativeScript + ".");
                    SetTransferStatus(ProjetInfo.AppLanguage.Text("Running modpack installer ", "Exécution du programme d’installation du modpack ") + Path.GetFileName(script) + "...", 0);
                    if (!await RunShellCommandAndWaitAsync(command, marker, 920000))
                        throw new InvalidOperationException(ProjetInfo.AppLanguage.Text("Custom modpack installer ", "Le programme d’installation du modpack local ") + relativeScript + ProjetInfo.AppLanguage.Text(" failed or timed out. Review the Linux terminal output.", " a échoué ou son délai a expiré. Consultez la sortie du terminal Linux."));
                }

                if (fallback != null)
                {
                    if (modpackUpdateMode)
                        await UpdateWithNewLoaderAsync(remoteDirectory, fallback);
                    else
                        await CompleteFallbackInstallationAsync(remoteDirectory, fallback);
                }
                if (modpackUpdateMode)
                {
                    // Mise à jour : ne pas réécrire eula.txt ni server.properties, seulement préparer le script de démarrage.
                    if (!await PrepareServerScriptsAsync(remoteDirectory))
                        throw new InvalidOperationException(ProjetInfo.AppLanguage.Text("The modpack files were uploaded, but the server startup script could not be prepared.", "Les fichiers du modpack ont été envoyés, mais le script de démarrage du serveur n’a pas pu être préparé."));
                    await RefreshAntiCheatCollectorAsync(remoteDirectory, fallback?.LoaderKind, fallback?.LoaderVersion);
                }
                else
                    await FinalizeInstalledModpackAsync(remoteDirectory);
                // Origine du modpack inconnue : l'identité précédente n'est plus valable.
                await RecordServerTypeAsync(ServerRegistry.TypeModpack, null);
                AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("Custom modpack upload, installer scripts, and final server configuration completed.", "Transfert du modpack local, scripts d’installation et configuration finale du serveur terminés."));
                return true;
            }
            catch (Exception ex)
            {
                SetMinecraftVersionStatus(ProjetInfo.AppLanguage.Text("Custom modpack setup failed.", "Échec de la configuration du modpack local."));
                SetTransferStatus(ProjetInfo.AppLanguage.Text("Installation failed: ", "Échec de l’installation : ") + ex.Message, 0);
                AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("Custom modpack failed (", "Échec du modpack local (") + ex.GetType().Name + "): " + ex.Message);
                MessageBox.Show(this, ProjetInfo.AppLanguage.Text("The custom modpack could not be installed: ", "Impossible d’installer le modpack local : ") + ex.Message, ProjetInfo.AppLanguage.Text("Modpack upload", "Transfert du modpack"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
        }

        private async Task<bool> EnsureModpackJavaRuntimeAsync(string modpackDirectory, string knownMinecraftVersion = null)
        {
            string minecraftVersion;
            try
            {
                minecraftVersion = knownMinecraftVersion ?? GetModpackMinecraftVersion(modpackDirectory);
                if (string.IsNullOrWhiteSpace(minecraftVersion))
                {
                    MessageBox.Show(this, ProjetInfo.AppLanguage.Text("The modpack's Minecraft version could not be found. Select a CurseForge or Modrinth pack folder containing its manifest.", "Version Minecraft du modpack introuvable. Sélectionnez un dossier CurseForge ou Modrinth contenant son manifeste."), ProjetInfo.AppLanguage.Text("Modpack Java version", "Version Java du modpack"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return false;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ProjetInfo.AppLanguage.Text("Could not read the modpack version metadata: ", "Impossible de lire les métadonnées de version du modpack : ") + ex.Message, ProjetInfo.AppLanguage.Text("Modpack Java version", "Version Java du modpack"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }

            int requiredJavaMajor;
            try
            {
                requiredJavaMajor = await GetRequiredJavaMajorAsync(minecraftVersion);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ProjetInfo.AppLanguage.Text("Could not determine the Java version required by Minecraft ", "Impossible de déterminer la version de Java requise par Minecraft ") + minecraftVersion + ": " + ex.Message, ProjetInfo.AppLanguage.Text("Modpack Java version", "Version Java du modpack"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }

            if (javaRuntimeCheckedVersion == minecraftVersion)
                return true;

            SetMinecraftVersionStatus(ProjetInfo.AppLanguage.Text("Modpack Minecraft ", "Modpack Minecraft ") + minecraftVersion + ProjetInfo.AppLanguage.Text(": downloading / verifying Java ", " : téléchargement / vérification de Java ") + requiredJavaMajor + "...");
            SetTransferStatus(ProjetInfo.AppLanguage.Text("Downloading / verifying Java ", "Téléchargement / vérification de Java ") + requiredJavaMajor + ProjetInfo.AppLanguage.Text(" for the modpack...", " pour le modpack..."), 0);
            try
            {
                if (!await EnsureJavaRuntimeAsync(requiredJavaMajor))
                {
                    SetMinecraftVersionStatus("Java " + requiredJavaMajor + ProjetInfo.AppLanguage.Text(" installation or verification failed.", " : échec de l’installation ou de la vérification."));
                    MessageBox.Show(this, "Java " + requiredJavaMajor + ProjetInfo.AppLanguage.Text(" could not be installed or verified for this modpack. Check the SSH connection and sudo permissions, then try again.", " n’a pas pu être installé ou vérifié pour ce modpack. Vérifiez la connexion SSH et les permissions sudo, puis réessayez."), ProjetInfo.AppLanguage.Text("Modpack Java version", "Version Java du modpack"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return false;
                }

                javaRuntimeCheckedVersion = minecraftVersion;
                SetMinecraftVersionStatus("Java " + requiredJavaMajor + ProjetInfo.AppLanguage.Text(" is ready for Minecraft modpack ", " est prêt pour le modpack Minecraft ") + minecraftVersion + ".");
                return true;
            }
            catch (Exception ex)
            {
                SetMinecraftVersionStatus(ProjetInfo.AppLanguage.Text("Could not verify Java for this modpack.", "Impossible de vérifier Java pour ce modpack."));
                MessageBox.Show(this, ProjetInfo.AppLanguage.Text("Could not verify Java for Minecraft ", "Impossible de vérifier Java pour Minecraft ") + minecraftVersion + ": " + ex.Message, ProjetInfo.AppLanguage.Text("Modpack Java version", "Version Java du modpack"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
        }

        internal static string InferMinecraftVersionFromLoader(string loaderKind, string loaderVersion)
        {
            if (string.IsNullOrWhiteSpace(loaderKind) || string.IsNullOrWhiteSpace(loaderVersion))
                return null;

            if (string.Equals(loaderKind, "forge", StringComparison.OrdinalIgnoreCase))
            {
                Match forgeMinecraft = Regex.Match(loaderVersion, @"^(?<version>\d+(?:\.\d+){1,2})-");
                if (forgeMinecraft.Success && Version.TryParse(forgeMinecraft.Groups["version"].Value, out _))
                    return forgeMinecraft.Groups["version"].Value;
            }
            else if (string.Equals(loaderKind, "neoforge", StringComparison.OrdinalIgnoreCase))
            {
                Match neoForgeBranch = Regex.Match(loaderVersion, @"^(?<major>\d+)\.(?<minor>\d+)(?:\.|$)");
                if (neoForgeBranch.Success)
                {
                    string minecraftVersion = "1." + neoForgeBranch.Groups["major"].Value;
                    if (neoForgeBranch.Groups["minor"].Value != "0")
                        minecraftVersion += "." + neoForgeBranch.Groups["minor"].Value;
                    if (Version.TryParse(minecraftVersion, out _))
                        return minecraftVersion;
                }
            }

            return null;
        }

        private static string GetModpackMinecraftVersion(string modpackDirectory)
        {
            string[] manifestFiles = { "manifest.json", "modrinth.index.json", "minecraftinstance.json", "instance.json" };
            foreach (string manifestFile in manifestFiles)
            {
                string manifestPath = Path.Combine(modpackDirectory, manifestFile);
                if (!File.Exists(manifestPath))
                    continue;

                var manifestInfo = new FileInfo(manifestPath);
                if (manifestInfo.Length > 2 * 1024 * 1024)
                    throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The modpack manifest is larger than 2 MB.", "Le manifeste du modpack dépasse 2 Mo."));

                string manifest = File.ReadAllText(manifestPath);
                string[] versionPatterns =
                {
                    "\\\"minecraft\\\"\\s*:\\s*\\{[^{}]*?\\\"version\\\"\\s*:\\s*\\\"(?<version>[^\\\"]+)\\\"",
                    "\\\"dependencies\\\"\\s*:\\s*\\{[^{}]*?\\\"minecraft\\\"\\s*:\\s*\\\"(?<version>[^\\\"]+)\\\"",
                    "\\\"(?:gameVersion|game_version|minecraftVersion)\\\"\\s*:\\s*\\\"(?<version>[^\\\"]+)\\\""
                };

                foreach (string pattern in versionPatterns)
                {
                    Match match = Regex.Match(manifest, pattern, RegexOptions.IgnoreCase);
                    if (match.Success && Version.TryParse(match.Groups["version"].Value, out _))
                        return match.Groups["version"].Value;
                }
            }

            return null;
        }

        private void cmb_modpackPlatform_SelectedIndexChanged(object sender, EventArgs e)
        {
            lst_modpacks.Items.Clear();
            cmb_modpackVersions.Items.Clear();
            currentModpackSearchResults.Clear();
            currentModpackSearchQuery = string.Empty;
            btn_downloadModpack.Enabled = false;
            UpdateSelectionPanel();
            btn_searchModpacks.Text = ProjetInfo.AppLanguage.Text("Search ", "Rechercher ") + (cmb_modpackPlatform.SelectedIndex == 0 ? "CurseForge" : "Modrinth");
            lbl_modpackSelection.Text = cmb_modpackPlatform.SelectedIndex == 0
                ? ProjetInfo.AppLanguage.Text("Search CurseForge for modpacks and their published server files. Leave the field empty to browse the most popular.", "Recherchez des modpacks CurseForge et leurs fichiers serveur publiés. Champ vide : les plus populaires.")
                : ProjetInfo.AppLanguage.Text("Search Modrinth for modpacks and their published server files. Leave the field empty to browse the most popular.", "Recherchez des modpacks Modrinth et leurs fichiers serveur publiés. Champ vide : les plus populaires.");
        }

        private void UpdateCurseForgeApiKeyStatus()
        {
            lbl_curseForgeApiKeyStatus.Text = string.IsNullOrWhiteSpace(curseForgeApiKey)
                ? ProjetInfo.AppLanguage.Text("CurseForge API key: not set", "Clé API CurseForge : absente")
                : curseForgeApiKeyVerified ? ProjetInfo.AppLanguage.Text("CurseForge API key: saved and verified", "Clé API CurseForge : enregistrée et vérifiée") : ProjetInfo.AppLanguage.Text("CurseForge API key: saved (verification pending)", "Clé API CurseForge : enregistrée (vérification en attente)");
        }

        private async void btn_manageCurseForgeApiKey_Click(object sender, EventArgs e)
        {
            using (var dialog = new Form
            {
                Text = ProjetInfo.AppLanguage.Text("Set up CurseForge API key", "Configurer la clé API CurseForge"),
                ClientSize = new System.Drawing.Size(620, 228),
                FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterParent,
                MaximizeBox = false,
                MinimizeBox = false,
                ShowIcon = false
            })
            {
                var instructions = new Label
                {
                    Text = ProjetInfo.AppLanguage.Text("To search CurseForge, create an API key in the official portal and paste it below. You can verify it before saving or save it without verification. The key is encrypted for this Windows account.", "Pour rechercher sur CurseForge, créez une clé API sur le portail officiel et collez-la ci-dessous. Enregistrez-la avec ou sans vérification. Elle est chiffrée pour ce compte Windows."),
                    Location = new System.Drawing.Point(16, 14),
                    Size = new System.Drawing.Size(588, 40)
                };
                var portalLink = new LinkLabel
                {
                    Text = ProjetInfo.AppLanguage.Text("Open CurseForge developer portal", "Ouvrir le portail développeur CurseForge"),
                    Location = new System.Drawing.Point(16, 58),
                    AutoSize = true
                };
                var keyInput = new TextBox
                {
                    Location = new System.Drawing.Point(16, 88),
                    Size = new System.Drawing.Size(588, 23),
                    UseSystemPasswordChar = true,
                    Text = curseForgeApiKey
                };
                var verifyButton = new Button
                {
                    Text = ProjetInfo.AppLanguage.Text("Verify and save", "Vérifier et enregistrer"),
                    Location = new System.Drawing.Point(144, 176),
                    Size = new System.Drawing.Size(126, 32)
                };
                var saveWithoutVerificationButton = new Button
                {
                    Text = ProjetInfo.AppLanguage.Text("Save without verification", "Enregistrer sans vérifier"),
                    Location = new System.Drawing.Point(278, 176),
                    Size = new System.Drawing.Size(170, 32)
                };
                var removeButton = new Button
                {
                    Text = ProjetInfo.AppLanguage.Text("Remove saved key", "Supprimer la clé"),
                    Location = new System.Drawing.Point(16, 176),
                    Size = new System.Drawing.Size(120, 32),
                    Enabled = !string.IsNullOrWhiteSpace(curseForgeApiKey)
                };
                var cancelButton = new Button
                {
                    Text = ProjetInfo.AppLanguage.Text("Cancel", "Annuler"),
                    Location = new System.Drawing.Point(456, 176),
                    Size = new System.Drawing.Size(148, 32),
                    DialogResult = DialogResult.Cancel
                };
                var status = new Label
                {
                    Text = ProjetInfo.AppLanguage.Text("Verification checks whether CurseForge currently accepts this key.", "La vérification contrôle si CurseForge accepte actuellement cette clé."),
                    Location = new System.Drawing.Point(16, 116),
                    Size = new System.Drawing.Size(588, 48),
                    AutoEllipsis = true
                };

                portalLink.LinkClicked += (linkSender, linkEvent) =>
                {
                    try
                    {
                        Process.Start(new ProcessStartInfo("https://console.curseforge.com/") { UseShellExecute = true });
                    }
                    catch (Exception ex) when (ex is Win32Exception || ex is InvalidOperationException || ex is System.Security.SecurityException)
                    {
                        MessageBox.Show(dialog, ProjetInfo.AppLanguage.Text("Could not open the CurseForge developer portal: ", "Impossible d’ouvrir le portail développeur CurseForge : ") + ex.Message, ProjetInfo.AppLanguage.Text("CurseForge API key", "Clé API CurseForge"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                };
                verifyButton.Click += async (buttonSender, buttonEvent) =>
                {
                    string enteredKey = keyInput.Text.Trim();
                    if (string.IsNullOrWhiteSpace(enteredKey))
                    {
                        status.Text = ProjetInfo.AppLanguage.Text("Enter an API key before verifying.", "Saisissez une clé API avant de la vérifier.");
                        return;
                    }

                    verifyButton.Enabled = false;
                    saveWithoutVerificationButton.Enabled = false;
                    removeButton.Enabled = false;
                    cancelButton.Enabled = false;
                    status.Text = ProjetInfo.AppLanguage.Text("Checking the API key with CurseForge...", "Vérification de la clé API auprès de CurseForge...");
                    try
                    {
                        await VerifyCurseForgeApiKeyAsync(enteredKey);
                        if (dialog.IsDisposed || dialog.Disposing || IsDisposed || Disposing)
                            return;
                        AppDataPaths.SaveCurseForgeApiKey(enteredKey);
                        curseForgeApiKey = enteredKey;
                        curseForgeApiKeyVerified = true;
                        UpdateCurseForgeApiKeyStatus();
                        dialog.DialogResult = DialogResult.OK;
                        dialog.Close();
                    }
                    catch (Exception ex) when (ex is HttpRequestException || ex is OperationCanceledException || ex is SerializationException
                        || ex is Win32Exception || ex is IOException || ex is UnauthorizedAccessException)
                    {
                        if (!dialog.IsDisposed && !dialog.Disposing)
                            status.Text = ProjetInfo.AppLanguage.Text("Verification or saving failed: ", "Échec de la vérification ou de l’enregistrement : ") + ex.Message;
                    }
                    finally
                    {
                        if (!dialog.IsDisposed)
                        {
                            verifyButton.Enabled = true;
                            saveWithoutVerificationButton.Enabled = true;
                            removeButton.Enabled = !string.IsNullOrWhiteSpace(curseForgeApiKey);
                            cancelButton.Enabled = true;
                        }
                    }
                };
                saveWithoutVerificationButton.Click += (buttonSender, buttonEvent) =>
                {
                    string enteredKey = keyInput.Text.Trim();
                    if (string.IsNullOrWhiteSpace(enteredKey))
                    {
                        status.Text = ProjetInfo.AppLanguage.Text("Enter an API key before saving.", "Saisissez une clé API avant de l’enregistrer.");
                        return;
                    }

                    saveWithoutVerificationButton.Enabled = false;
                    verifyButton.Enabled = false;
                    removeButton.Enabled = false;
                    cancelButton.Enabled = false;
                    try
                    {
                        AppDataPaths.SaveCurseForgeApiKey(enteredKey);
                        curseForgeApiKey = enteredKey;
                        curseForgeApiKeyVerified = false;
                        UpdateCurseForgeApiKeyStatus();
                        MessageBox.Show(dialog, ProjetInfo.AppLanguage.Text("The API key was saved securely, but CurseForge has not verified it. Searches may still be rejected by CurseForge.", "La clé API est enregistrée de manière sécurisée, mais CurseForge ne l’a pas vérifiée. Les recherches peuvent encore être refusées."), ProjetInfo.AppLanguage.Text("CurseForge API key", "Clé API CurseForge"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                        dialog.DialogResult = DialogResult.OK;
                        dialog.Close();
                    }
                    catch (Exception ex) when (ex is Win32Exception || ex is IOException || ex is UnauthorizedAccessException)
                    {
                        status.Text = ProjetInfo.AppLanguage.Text("The API key could not be saved: ", "Impossible d’enregistrer la clé API : ") + ex.Message;
                    }
                    finally
                    {
                        if (!dialog.IsDisposed)
                        {
                            saveWithoutVerificationButton.Enabled = true;
                            verifyButton.Enabled = true;
                            removeButton.Enabled = !string.IsNullOrWhiteSpace(curseForgeApiKey);
                            cancelButton.Enabled = true;
                        }
                    }
                };
                removeButton.Click += (buttonSender, buttonEvent) =>
                {
                    try
                    {
                        AppDataPaths.SaveCurseForgeApiKey(string.Empty);
                        curseForgeApiKey = string.Empty;
                        curseForgeApiKeyVerified = false;
                        UpdateCurseForgeApiKeyStatus();
                        dialog.DialogResult = DialogResult.OK;
                        dialog.Close();
                    }
                    catch (Exception ex) when (ex is Win32Exception || ex is IOException || ex is UnauthorizedAccessException)
                    {
                        MessageBox.Show(dialog, ProjetInfo.AppLanguage.Text("The saved API key could not be removed: ", "Impossible de supprimer la clé API enregistrée : ") + ex.Message, ProjetInfo.AppLanguage.Text("CurseForge API key", "Clé API CurseForge"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                };

                dialog.Controls.Add(instructions);
                dialog.Controls.Add(portalLink);
                dialog.Controls.Add(keyInput);
                dialog.Controls.Add(status);
                dialog.Controls.Add(removeButton);
                dialog.Controls.Add(verifyButton);
                dialog.Controls.Add(saveWithoutVerificationButton);
                dialog.Controls.Add(cancelButton);
                dialog.AcceptButton = verifyButton;
                dialog.CancelButton = cancelButton;
                UiTheme.Apply(dialog);
                dialog.ShowDialog(this);
            }
        }

        private static async Task VerifyCurseForgeApiKeyAsync(string apiKey)
        {
            const string verificationUrl = "https://api.curseforge.com/v1/mods/search?gameId=432&classId=4471&pageSize=1&index=0";
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
                await ReadCurseForgeJsonAsync<List<CurseForgeMod>>(verificationUrl, apiKey, timeout.Token);
        }

        private void ModpackSearch_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode != Keys.Enter || e.Modifiers != Keys.None || UsesSavedModpackIdentity)
                return;
            if (sender == cmb_modpackPlatform && cmb_modpackPlatform.DroppedDown)
                return;
            e.Handled = true;
            e.SuppressKeyPress = true;
            if (btn_searchModpacks.Visible && btn_searchModpacks.Enabled)
                btn_searchModpacks.PerformClick();
        }

        private async void btn_searchModpacks_Click(object sender, EventArgs e)
        {
            if (UsesSavedModpackIdentity)
            {
                await LoadSelectedModpackVersionsAsync();
                return;
            }

            bool curseForge = cmb_modpackPlatform.SelectedIndex == 0;
            string query = txt_modrinthSearch.Text.Trim();
            string apiKey = curseForgeApiKey;
            if (curseForge && string.IsNullOrWhiteSpace(apiKey))
            {
                MessageBox.Show(this, ProjetInfo.AppLanguage.Text("Use Manage API key to enter and securely save your CurseForge key before searching.", "Configurez et enregistrez votre clé API CurseForge avant de rechercher."), ProjetInfo.AppLanguage.Text("CurseForge API key", "Clé API CurseForge"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (query.Length == 1)
            {
                MessageBox.Show(this, ProjetInfo.AppLanguage.Text("Enter at least two characters to search for a modpack, or leave the field empty to browse the most popular ones.", "Saisissez au moins deux caractères pour rechercher un modpack, ou laissez le champ vide pour parcourir les plus populaires."), ProjetInfo.AppLanguage.Text("Search ", "Rechercher ") + (curseForge ? "CurseForge" : "Modrinth"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            currentModpackSearchQuery = query;
            btn_searchModpacks.Enabled = false;
            lst_modpacks.Items.Clear();
            cmb_modpackVersions.Items.Clear();
            string platform = curseForge ? "CurseForge" : "Modrinth";
            lbl_modpackSelection.Text = ProjetInfo.AppLanguage.Text("Searching ", "Recherche de modpacks sur ") + platform + ProjetInfo.AppLanguage.Text(" modpacks...", "...");
            AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("Searching ", "Recherche sur ") + platform + ": " + query);
            try
            {
                if (curseForge)
                {
                    string uri = "https://api.curseforge.com/v1/mods/search?gameId=432&classId=4471&searchFilter=" + Uri.EscapeDataString(query) + "&sortField=2&sortOrder=desc&pageSize=50&index=0";
                    CurseForgeResponse<List<CurseForgeMod>> result = await ReadCurseForgeJsonAsync<List<CurseForgeMod>>(uri, apiKey);
                    if (IsDisposed || Disposing)
                        return;
                    curseForgeApiKeyVerified = true;
                    UpdateCurseForgeApiKeyStatus();
                    currentModpackSearchResults = (result.Data ?? new List<CurseForgeMod>()).Select(mod => new ModpackSearchItem
                    {
                        Platform = "CurseForge",
                        Id = mod.Id.ToString(),
                        Title = mod.Name,
                        Slug = mod.Slug,
                        Description = mod.Summary,
                        Downloads = (long)mod.DownloadCount
                    }).ToList();
                }
                else
                {
                    string uri = "https://api.modrinth.com/v2/search?query=" + Uri.EscapeDataString(query) + "&facets=%5B%5B%22project_type%3Amodpack%22%5D%5D&limit=50&index=" + (query.Length == 0 ? "downloads" : "relevance");
                    ModrinthSearchResponse result = await ReadModrinthJsonAsync<ModrinthSearchResponse>(uri);
                    currentModpackSearchResults = (result.Hits ?? new List<ModrinthProject>()).Select(project => new ModpackSearchItem
                    {
                        Platform = "Modrinth",
                        Id = project.ProjectId,
                        Title = project.Title,
                        Slug = project.Slug,
                        Description = project.Description,
                        Downloads = project.Downloads
                    }).ToList();
                }

                if (IsDisposed || Disposing)
                    return;

                foreach (ModpackSearchItem project in currentModpackSearchResults)
                    lst_modpacks.Items.Add(project);

                lbl_modpackSelection.Text = currentModpackSearchResults.Count == 0
                    ? ProjetInfo.AppLanguage.Text("No modpacks found. Try another name.", "Aucun modpack trouvé. Essayez un autre nom.")
                    : currentModpackSearchResults.Count + ProjetInfo.AppLanguage.Text(" modpack(s) found. Select a project.", " modpack(s) trouvé(s). Sélectionnez un projet.");
                AppendWorkflowMessage(currentModpackSearchResults.Count + " " + platform + ProjetInfo.AppLanguage.Text(" result(s) received.", " résultat(s) reçu(s)."));
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !Disposing)
                {
                    lbl_modpackSelection.Text = platform + ProjetInfo.AppLanguage.Text(" search failed.", " : échec de la recherche.");
                    AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("Search error: ", "Erreur de recherche : ") + ex.Message);
                    MessageBox.Show(this, ProjetInfo.AppLanguage.Text("Could not search ", "Recherche impossible sur ") + platform + ": " + ex.Message, ProjetInfo.AppLanguage.Text("Search ", "Rechercher ") + platform, MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
            finally
            {
                if (!IsDisposed && !Disposing)
                    btn_searchModpacks.Enabled = true;
            }
        }

        private async void lst_modpacks_SelectedIndexChanged(object sender, EventArgs e)
        {
            await LoadSelectedModpackVersionsAsync();
        }

        private async Task LoadSelectedModpackVersionsAsync()
        {
            if (modpackVersionsLoading)
                return;

            ModpackSearchItem project = lst_modpacks.SelectedItem as ModpackSearchItem;
            cmb_modpackVersions.Items.Clear();
            btn_downloadModpack.Enabled = false;
            if (project == null)
                return;

            if (project.Platform == "CurseForge" && string.IsNullOrWhiteSpace(curseForgeApiKey))
            {
                lbl_modpackSelection.Text = ProjetInfo.AppLanguage.Text("CurseForge API key missing. Set up the key, then retry loading versions.", "Clé API CurseForge absente. Configurez-la puis rechargez les versions.");
                return;
            }

            modpackVersionsLoading = true;
            if (UsesSavedModpackIdentity)
                btn_searchModpacks.Enabled = false;
            btn_manageCurseForgeApiKey.Enabled = false;
            lst_modpacks.Enabled = false;
            lbl_modpackSelection.Text = project.Title + ProjetInfo.AppLanguage.Text(" — loading available versions…", " — chargement des versions disponibles…");
            AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("Selected project: ", "Projet sélectionné : ") + project.Title + ProjetInfo.AppLanguage.Text(". Loading published server files.", ". Chargement des fichiers serveur publiés."));
            if (!string.IsNullOrWhiteSpace(project.Description))
                AppendWorkflowMessage(project.Description.Trim());
            try
            {
                List<ModpackRelease> releases;
                if (project.Platform == "CurseForge")
                {
                    string apiKey = curseForgeApiKey;
                    string uri = "https://api.curseforge.com/v1/mods/" + Uri.EscapeDataString(project.Id) + "/files?pageSize=50&index=0";
                    CurseForgeResponse<List<CurseForgeFile>> result = await ReadCurseForgeJsonAsync<List<CurseForgeFile>>(uri, apiKey);
                    releases = new List<ModpackRelease>();
                    foreach (CurseForgeFile file in result.Data ?? new List<CurseForgeFile>())
                    {
                        if (IsDisposed || Disposing)
                            return;
                        long serverPackFileId = file.ServerPackFileId.GetValueOrDefault();
                                long serverFileId = serverPackFileId > 0 ? serverPackFileId : file.IsServerPack ? file.Id : 0;
                        if (serverFileId <= 0)
                            continue;

                        CurseForgeFile serverFile = serverFileId == file.Id ? file
                            : (await ReadCurseForgeJsonAsync<CurseForgeFile>("https://api.curseforge.com/v1/mods/" + Uri.EscapeDataString(project.Id) + "/files/" + serverFileId, apiKey)).Data;
                        if (serverFile == null)
                            continue;
                        if (string.IsNullOrWhiteSpace(serverFile.DownloadUrl))
                        {
                            CurseForgeResponse<string> download = await ReadCurseForgeJsonAsync<string>("https://api.curseforge.com/v1/mods/" + Uri.EscapeDataString(project.Id) + "/files/" + serverFile.Id + "/download-url", apiKey);
                            serverFile.DownloadUrl = download.Data;
                        }
                        if (!string.IsNullOrWhiteSpace(serverFile.DownloadUrl) && IsSupportedModpackArchive(serverFile.FileName))
                        {
                            ModpackRelease release = CreateCurseForgeRelease(serverFile);
                            if (file.Id != serverFile.Id)
                                release.CurseForgeManifestFileId = file.Id;
                            releases.Add(release);
                        }
                    }
                }
                else
                {
                    List<ModrinthVersion> versions = await ReadModrinthJsonAsync<List<ModrinthVersion>>(
                        "https://api.modrinth.com/v2/project/" + Uri.EscapeDataString(project.Id) + "/version");
                    releases = (versions ?? new List<ModrinthVersion>())
                        .Where(version => !string.Equals(version.Environment, "client_only", StringComparison.OrdinalIgnoreCase))
                        .Select(CreateModrinthRelease)
                        .Where(release => release != null)
                        .ToList();
                }

                if (IsDisposed || Disposing)
                    return;

                foreach (ModpackRelease release in releases)
                    cmb_modpackVersions.Items.Add(release);

                if (cmb_modpackVersions.Items.Count > 0)
                {
                    cmb_modpackVersions.SelectedIndex = 0;
                    btn_downloadModpack.Enabled = true;
                    lbl_modpackSelection.Text = modpackUpdateMode
                        ? project.Platform + " — " + project.Title + ProjetInfo.AppLanguage.Text(". Select an available version below.", ". Sélectionnez une version ci-dessous.")
                        : project.Title + ProjetInfo.AppLanguage.Text(" — select a server version to install.", " — sélectionnez une version serveur à installer.");
                    AppendWorkflowMessage(cmb_modpackVersions.Items.Count + ProjetInfo.AppLanguage.Text(" server version(s) available.", " version(s) serveur disponible(s)."));
                }
                else
                {
                    lbl_modpackSelection.Text = project.Title + ProjetInfo.AppLanguage.Text(" has no compatible server files.", " ne possède aucun fichier serveur compatible.");
                    AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("No downloadable server version was found for this project.", "Aucune version serveur téléchargeable trouvée pour ce projet."));
                }
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !Disposing)
                {
                    bool forbidden = project.Platform == "CurseForge" && ex is HttpRequestException
                        && (ex.Message.IndexOf("HTTP 403", StringComparison.OrdinalIgnoreCase) >= 0
                            || ex.Message.IndexOf("HTTP 401", StringComparison.OrdinalIgnoreCase) >= 0);
                    if (forbidden)
                    {
                        curseForgeApiKeyVerified = false;
                        UpdateCurseForgeApiKeyStatus();
                    }
                    lbl_modpackSelection.Text = forbidden
                        ? ProjetInfo.AppLanguage.Text("CurseForge denied access. Check the API key and permissions, then retry.", "Accès refusé par CurseForge. Vérifiez la clé API et ses permissions, puis réessayez.")
                        : ProjetInfo.AppLanguage.Text("Could not load modpack versions.", "Impossible de charger les versions du modpack.");
                    AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("Could not load versions: ", "Impossible de charger les versions : ") + ex.Message);
                    string guidance = forbidden ? ProjetInfo.AppLanguage.Text("\r\n\r\nCheck the CurseForge API key and its permissions, then retry loading versions. A 403 can also indicate another access restriction.", "\r\n\r\nVérifiez la clé API CurseForge et ses permissions, puis rechargez les versions. Une erreur 403 peut aussi indiquer une autre restriction d’accès.") : string.Empty;
                    MessageBox.Show(this, ProjetInfo.AppLanguage.Text("Could not retrieve modpack versions: ", "Impossible de récupérer les versions du modpack : ") + ex.Message + guidance, project.Platform + " modpack", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
            finally
            {
                modpackVersionsLoading = false;
                if (!IsDisposed && !Disposing)
                {
                    lst_modpacks.Enabled = true;
                    btn_manageCurseForgeApiKey.Enabled = true;
                    if (UsesSavedModpackIdentity)
                        btn_searchModpacks.Enabled = true;
                }
            }
        }

        private async void btn_downloadModpack_Click(object sender, EventArgs e)
        {
            ModpackSearchItem project = lst_modpacks.SelectedItem as ModpackSearchItem;
            ModpackRelease release = cmb_modpackVersions.SelectedItem as ModpackRelease;
            if (project == null || release == null)
                return;

            if (modpackUpdateMode && MessageBox.Show(this,
                string.Format(ProjetInfo.AppLanguage.Text("Update {0} to {1}? The server must be stopped. World saves, user.json, server settings, and launch files will be preserved.", "Mettre à jour {0} vers {1} ? Le serveur doit être arrêté. Les mondes, user.json, les paramètres et les fichiers de démarrage seront conservés."), project.Title, release.ReleaseName),
                ProjetInfo.AppLanguage.Text("Confirm modpack update", "Confirmer la mise à jour du modpack"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;
            ExtraUploadRequest extraRequest = null;
            if (modpackUpdateMode && !TryPrepareExtraRequest(out extraRequest))
                return;

            SetInstallationBusy(true, modpackUpdateMode ? ProjetInfo.AppLanguage.Text("Updating the selected modpack version...", "Mise à jour de la version du modpack sélectionnée...") : ProjetInfo.AppLanguage.Text("Starting the modpack installation...", "Démarrage de l’installation du modpack..."));
            btn_downloadModpack.Enabled = false;
            btn_searchModpacks.Enabled = false;
            string stagingRoot = null;
            bool stagingOwned = false;
            bool cleanupAttempted = false;
            try
            {
                if (modpackUpdateMode)
                    await EnsureRemoteServerStoppedAsync();

                AppendWorkflowMessage((modpackUpdateMode ? ProjetInfo.AppLanguage.Text("Updating to version: ", "Mise à jour vers la version : ") : ProjetInfo.AppLanguage.Text("Selected version: ", "Version sélectionnée : ")) + release.ReleaseName + ProjetInfo.AppLanguage.Text(" of ", " de ") + project.Title + ".");
                AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("Downloading the selected modpack archive and preparing its server files.", "Téléchargement de l’archive du modpack sélectionné et préparation de ses fichiers serveur."));
                SetMinecraftVersionStatus(ProjetInfo.AppLanguage.Text("Downloading the selected modpack for ", "Téléchargement du modpack sélectionné pour ") + project.Title + "...");
                SetTransferStatus(ProjetInfo.AppLanguage.Text("Preparing modpack download...", "Préparation du téléchargement du modpack..."), 0);
                stagingRoot = Path.Combine(AppDataPaths.UbuntuDownloads, "Modpacks", Guid.NewGuid().ToString("N"));
                if (Directory.Exists(stagingRoot) || File.Exists(stagingRoot))
                    throw new IOException(ProjetInfo.AppLanguage.Text("The modpack staging directory already exists; choose a new download.", "Le dossier temporaire du modpack existe déjà ; choisissez un nouveau téléchargement."));
                Directory.CreateDirectory(stagingRoot);
                stagingOwned = true;
                PreparedServerPack preparedPack = await DownloadAndPrepareServerPackAsync(project, release, stagingRoot);
                bool hasInstaller = preparedPack.InstallerScriptRelativePaths.Count > 0;
                string localServerDirectory = preparedPack.ServerDirectory;
                if (preparedPack.RequiresGeneratedLoader || preparedPack.WindowsInstaller != null)
                {
                    if (preparedPack.RequiresGeneratedLoader)
                        await ValidateFallbackModLoaderAsync(preparedPack);
                    if (modpackUpdateMode)
                        await BackupWorldBeforeLoaderUpdateAsync();
                }
                AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("Server files extracted to ", "Fichiers serveur extraits dans ") + localServerDirectory + ".");

                AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("Uploading the prepared server files. Check the modpack's required dependencies and compatibility.", "Transfert des fichiers serveur préparés. Vérifiez les dépendances requises et la compatibilité du modpack."));
                SetMinecraftVersionStatus(ProjetInfo.AppLanguage.Text("Uploading the prepared server files...", "Transfert des fichiers serveur préparés..."));
                SetTransferStatus(ProjetInfo.AppLanguage.Text("Preparing server file upload...", "Préparation du transfert des fichiers serveur..."), 0);
                string remoteDirectory = "/home/" + Form_connection.Nom_serveur + "/VosServeurs/" + Nom;
                LocalRememberPack(release.GameVersions == null ? null : release.GameVersions.FirstOrDefault(v => Regex.IsMatch(v ?? "", @"^\d+\.\d+(\.\d+)?$")), preparedPack.LoaderKind, preparedPack.LoaderVersion);
                if (preparedPack.RequiresGeneratedLoader || preparedPack.WindowsInstaller != null)
                {
                    if (modpackUpdateMode)
                        await EnsureRemoteServerStoppedAsync();
                    else
                        await EnsureFallbackDestinationAsync(remoteDirectory);
                    if (preparedPack.WindowsInstaller != null)
                        await EnsureWineAsync(preparedPack.WindowsInstallerIs32Bit);
                }
                if (!await UploadSelectedFolderAsync(localServerDirectory, false, false, false, modpackUpdateMode,
                    recordFabricModInventory: !modpackUpdateMode && string.Equals(preparedPack.LoaderKind, "fabric", StringComparison.OrdinalIgnoreCase)))
                    return;

                if (hasInstaller)
                {
                    SetTransferStatus(ProjetInfo.AppLanguage.Text("Installing modpack files on Ubuntu. The server will not start yet...", "Installation des fichiers du modpack sur Ubuntu. Le serveur ne démarrera pas encore..."), 0);
                    foreach (string script in preparedPack.InstallerScriptRelativePaths)
                    {
                        string marker = "__MODPACK_INSTALLER_DONE__" + Guid.NewGuid().ToString("N");
                        string installerPath = script.Replace('\\', '/');
                        bool isStartServerInstaller;
                        string installerCommand = BuildInstallerCommand(remoteDirectory, installerPath, Path.Combine(localServerDirectory, installerPath.Replace('/', Path.DirectorySeparatorChar)), out isStartServerInstaller);
                        AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("Running modpack script ", "Exécution du script du modpack ") + installerPath + ProjetInfo.AppLanguage.Text(" on Ubuntu", " sur Ubuntu") + (isStartServerInstaller ? ProjetInfo.AppLanguage.Text(" in install-only mode (the server will not start yet).", " en mode installation uniquement (le serveur ne démarrera pas encore).") : "."));
                        SetTransferStatus(ProjetInfo.AppLanguage.Text("Running modpack script ", "Exécution du script du modpack ") + Path.GetFileName(installerPath) + "...", 0);
                        if (!await RunShellCommandAndWaitAsync(installerCommand, marker, 920000))
                            throw new InvalidOperationException(ProjetInfo.AppLanguage.Text("Modpack script ", "Le script du modpack ") + installerPath + ProjetInfo.AppLanguage.Text(" failed or timed out. Review the SSH terminal output before retrying.", " a échoué ou son délai a expiré. Consultez la sortie du terminal SSH avant de réessayer."));
                    }
                }

                if (preparedPack.RequiresGeneratedLoader || preparedPack.WindowsInstaller != null)
                {
                    if (modpackUpdateMode)
                        await UpdateWithNewLoaderAsync(remoteDirectory, preparedPack);
                    else
                        await CompleteFallbackInstallationAsync(remoteDirectory, preparedPack);
                }

                if (modpackUpdateMode)
                {
                    if (!await PrepareServerScriptsAsync(remoteDirectory))
                        throw new InvalidOperationException(ProjetInfo.AppLanguage.Text("The modpack files were uploaded, but the server startup script could not be prepared.", "Les fichiers du modpack ont été envoyés, mais le script de démarrage du serveur n’a pas pu être préparé."));

                    await SaveInstalledModpackMetadataAsync(project, release, txt_modrinthSearch.Text);
                    await RefreshAntiCheatCollectorAsync(remoteDirectory, preparedPack.LoaderKind, preparedPack.LoaderVersion);
                    await ApplyExtraAfterUpdateAsync(extraRequest);
                    AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("The selected modpack version was updated. World saves, user.json, server settings, and launch files were preserved.", "La version sélectionnée du modpack a été mise à jour. Les mondes, user.json, les paramètres et les fichiers de démarrage ont été conservés."));
                    cleanupAttempted = true;
                    await CleanupInstalledModpackAsync(stagingRoot);
                    SetInstallationBusy(false);
                    Close();
                    return;
                }

                AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("Modpack scripts finished. Applying ServerHome's EULA and server settings at the end.", "Scripts du modpack terminés. Application de l’EULA et des paramètres serveur de ServerHome."));
                SetTransferStatus(ProjetInfo.AppLanguage.Text("Applying EULA and server settings...", "Application de l’EULA et des paramètres du serveur..."), 100);
                await FinalizeInstalledModpackAsync(remoteDirectory);
                await SaveInstalledModpackMetadataAsync(project, release, currentModpackSearchQuery);
                cleanupAttempted = true;
                await CleanupInstalledModpackAsync(stagingRoot);
                AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("Upload complete. Opening server settings.", "Transfert terminé. Ouverture des paramètres serveur."));
                SetInstallationBusy(false);
                await CompleteSetupAsync();
            }
            catch (Exception ex)
            {
                SetMinecraftVersionStatus(ProjetInfo.AppLanguage.Text("Modpack setup failed.", "Échec de la configuration du modpack."));
                SetTransferStatus(ProjetInfo.AppLanguage.Text("Installation failed: ", "Échec de l’installation : ") + ex.Message, 0);
                AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("Failed (", "Échec (") + ex.GetType().Name + "): " + ex.Message);
                MessageBox.Show(this, ProjetInfo.AppLanguage.Text("The modpack server could not be installed: ", "Impossible d’installer le serveur du modpack : ") + ex.Message, ProjetInfo.AppLanguage.Text("Modpack installation", "Installation du modpack"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                if (stagingOwned && !cleanupAttempted)
                    await CleanupInstalledModpackAsync(stagingRoot);
                SetInstallationBusy(false);
                btn_downloadModpack.Enabled = lst_modpacks.SelectedItem != null && cmb_modpackVersions.SelectedItem != null;
                btn_searchModpacks.Enabled = true;
            }
        }

        private async Task CleanupInstalledModpackAsync(string stagingRoot)
        {
            try
            {
                SetTransferStatus(ProjetInfo.AppLanguage.Text("Removing local modpack download...", "Suppression du téléchargement local du modpack..."), 100);
                await Task.Run(() => DeleteInstalledModpackStaging(stagingRoot));
                AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("The local modpack download and extracted files were removed.", "Le téléchargement local du modpack et les fichiers extraits ont été supprimés."));
            }
            catch (IOException ex)
            {
                Form_connection.LogToFile("Could not remove temporary modpack download: " + ex.Message);
                MessageBox.Show(this, ProjetInfo.AppLanguage.Text("The local modpack download could not be removed: ", "Impossible de supprimer le téléchargement local du modpack : ") + ex.Message + "\n\n" + stagingRoot, ProjetInfo.AppLanguage.Text("Modpack cleanup", "Nettoyage du modpack"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            catch (UnauthorizedAccessException ex)
            {
                Form_connection.LogToFile("Could not remove temporary modpack download: " + ex.Message);
                MessageBox.Show(this, ProjetInfo.AppLanguage.Text("The local modpack download could not be removed: ", "Impossible de supprimer le téléchargement local du modpack : ") + ex.Message + "\n\n" + stagingRoot, ProjetInfo.AppLanguage.Text("Modpack cleanup", "Nettoyage du modpack"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private static void DeleteInstalledModpackStaging(string stagingRoot)
        {
            string parent = Path.GetFullPath(Path.Combine(AppDataPaths.UbuntuDownloads, "Modpacks")).TrimEnd(Path.DirectorySeparatorChar);
            string target = Path.GetFullPath(stagingRoot).TrimEnd(Path.DirectorySeparatorChar);
            if (!string.Equals(Path.GetDirectoryName(target), parent, StringComparison.OrdinalIgnoreCase)
                || !Guid.TryParseExact(Path.GetFileName(target), "N", out Guid stagingId))
                throw new IOException(ProjetInfo.AppLanguage.Text("Invalid modpack staging directory; no files were removed.", "Dossier temporaire du modpack invalide ; aucun fichier n’a été supprimé."));
            if (!Directory.Exists(target))
                throw new DirectoryNotFoundException(ProjetInfo.AppLanguage.Text("The modpack staging directory no longer exists.", "Le dossier temporaire du modpack n’existe plus."));
            for (DirectoryInfo current = new DirectoryInfo(target); current != null; current = current.Parent)
                if ((current.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException(ProjetInfo.AppLanguage.Text("The staging directory or one of its parents is a link; no files were removed.", "Le dossier temporaire ou l’un de ses parents est un lien ; aucun fichier n’a été supprimé."));
            EnsureNoStagingLinks(target);
            Directory.Delete(target, true);
        }

        private static void EnsureNoStagingLinks(string directory)
        {
            foreach (string path in Directory.EnumerateFileSystemEntries(directory))
            {
                FileAttributes attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException(ProjetInfo.AppLanguage.Text("The staging directory contains a link; no files were removed.", "Le dossier temporaire contient un lien ; aucun fichier n’a été supprimé."));
                if ((attributes & FileAttributes.Directory) != 0)
                    EnsureNoStagingLinks(path);
            }
        }

        private async Task<PreparedServerPack> DownloadAndPrepareServerPackAsync(ModpackSearchItem project, ModpackRelease release, string stagingRoot)
        {
            if (release == null || string.IsNullOrWhiteSpace(release.ArchiveUrl) || !IsSupportedModpackArchive(release.ArchiveName))
                throw new InvalidDataException(ProjetInfo.AppLanguage.Text("This release does not contain a downloadable official server archive.", "Cette version ne contient aucune archive serveur officielle téléchargeable."));

            string serverDirectory = Path.Combine(stagingRoot, "server");
            Directory.CreateDirectory(serverDirectory);

            string archivePath = Path.Combine(stagingRoot, Path.GetFileName(release.ArchiveName));
            AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("Downloading official archive: ", "Téléchargement de l’archive officielle : ") + release.ArchiveName + ".");
            await DownloadFileAsync(release.ArchiveUrl, archivePath, release.ArchiveSize);
            VerifyDownloadedFile(archivePath, release.Hashes);
            SetTransferStatus(ProjetInfo.AppLanguage.Text("Download complete. Extracting server archive...", "Téléchargement terminé. Extraction de l’archive serveur..."), 100);
            AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("Extracting the server archive.", "Extraction de l’archive serveur."));
            SetTransferStatus(ProjetInfo.AppLanguage.Text("Extracting server archive...", "Extraction de l’archive serveur..."), 0);
            string detectedLoaderKind = null;
            string detectedLoaderVersion = null;
            if (project.Platform == "Modrinth" && string.Equals(Path.GetExtension(archivePath), ".mrpack", StringComparison.OrdinalIgnoreCase))
            {
                ModrinthPackIndex index;
                using (var archive = ZipFile.OpenRead(archivePath))
                {
                    ZipArchiveEntry indexEntry = archive.GetEntry("modrinth.index.json");
                    if (indexEntry == null || indexEntry.Length > 2 * 1024 * 1024)
                        throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The Modrinth archive does not contain a valid manifest.", "L’archive Modrinth ne contient pas de manifeste valide."));
                    using (Stream indexStream = indexEntry.Open())
                        index = (ModrinthPackIndex)new DataContractJsonSerializer(typeof(ModrinthPackIndex)).ReadObject(indexStream);

                    if (index.Dependencies == null || string.IsNullOrWhiteSpace(index.Dependencies.Minecraft))
                        throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The Modrinth manifest does not specify a Minecraft version.", "Le manifeste Modrinth ne précise pas de version Minecraft."));
                    if (!string.IsNullOrWhiteSpace(index.Dependencies.Fabric))
                    {
                        if (!string.IsNullOrWhiteSpace(index.Dependencies.Forge) || !string.IsNullOrWhiteSpace(index.Dependencies.NeoForge))
                            throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The modpack declares multiple incompatible mod loaders.", "Le modpack déclare plusieurs chargeurs de mods incompatibles."));
                        if (modpackUpdateMode)
                        {
                            string backup = await BackupWorldBeforeFabricUpdateAsync();
                            throw new InvalidOperationException(ProjetInfo.AppLanguage.Text("The world was backed up to ", "Le monde a été sauvegardé dans ") + backup + ProjetInfo.AppLanguage.Text(". The Fabric update remains blocked because replacing mods and the launcher is not yet recoverable. No server files were changed.", ". La mise à jour Fabric reste bloquée car le remplacement des mods et du lanceur n’est pas encore récupérable. Aucun fichier serveur n’a été modifié."));
                        }
                        detectedLoaderKind = "fabric";
                        detectedLoaderVersion = index.Dependencies.Fabric;
                    }
                    else if (!string.IsNullOrWhiteSpace(index.Dependencies.NeoForge))
                    {
                        detectedLoaderKind = "neoforge";
                        detectedLoaderVersion = index.Dependencies.NeoForge;
                    }
                    else if (!string.IsNullOrWhiteSpace(index.Dependencies.Forge))
                    {
                        detectedLoaderKind = "forge";
                        detectedLoaderVersion = index.Dependencies.Forge.StartsWith(index.Dependencies.Minecraft + "-", StringComparison.Ordinal)
                            ? index.Dependencies.Forge
                            : index.Dependencies.Minecraft + "-" + index.Dependencies.Forge;
                    }
                    if (index.Files == null || index.Files.Count == 0)
                        throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The Modrinth manifest does not contain any files to install.", "Le manifeste Modrinth ne contient aucun fichier à installer."));

                    await DownloadModrinthServerFilesAsync(index.Files, serverDirectory);
                    ExtractModrinthOverrides(archive, "overrides/", serverDirectory);
                    ExtractModrinthOverrides(archive, "server-overrides/", serverDirectory);
                }

                File.WriteAllText(Path.Combine(serverDirectory, "modrinth.index.json"),
                    "{\"dependencies\":{\"minecraft\":\"" + index.Dependencies.Minecraft + "\"}}", Encoding.UTF8);
                if (string.Equals(detectedLoaderKind, "fabric", StringComparison.Ordinal))
                    await PrepareFabricServerAsync(serverDirectory, index.Dependencies.Minecraft, detectedLoaderVersion);
            }
            else
            {
                using (var archive = ZipFile.OpenRead(archivePath))
                    await Task.Run(() => ExtractCompleteServerArchive(archive, serverDirectory));
            }

            string[] fabricPackRoots = Directory.GetFiles(serverDirectory, "variables.txt", SearchOption.AllDirectories)
                .Select(Path.GetDirectoryName).Where(IsServerPackCreatorFabric).ToArray();
            if (fabricPackRoots.Length > 1)
                throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The archive contains multiple Fabric server pack roots; select a pack with one server root.", "L’archive contient plusieurs racines de pack serveur Fabric ; sélectionnez un pack avec une seule racine serveur."));
            if (fabricPackRoots.Length == 1)
            {
                if (modpackUpdateMode)
                {
                    string backup = await BackupWorldBeforeFabricUpdateAsync();
                    throw new InvalidOperationException(ProjetInfo.AppLanguage.Text("The world was backed up to ", "Le monde a été sauvegardé dans ") + backup + ProjetInfo.AppLanguage.Text(". The Fabric update remains blocked because replacing mods and the launcher is not yet recoverable. No server files were changed.", ". La mise à jour Fabric reste bloquée car le remplacement des mods et du lanceur n’est pas encore récupérable. Aucun fichier serveur n’a été modifié."));
                }
                await ValidateAndPrepareFabricServerPackAsync(fabricPackRoots[0]);
                return new PreparedServerPack { ServerDirectory = fabricPackRoots[0], LoaderKind = "fabric" };
            }

            Tuple<string, string> modLoader = DetectModLoader(serverDirectory, detectedLoaderKind, detectedLoaderVersion);
            if (string.Equals(detectedLoaderKind, "fabric", StringComparison.Ordinal))
            {
                AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("Fabric server prepared from the Modrinth manifest; extra shell scripts will not be executed automatically.", "Serveur Fabric préparé à partir du manifeste Modrinth ; les scripts shell supplémentaires ne seront pas exécutés automatiquement."));
                return new PreparedServerPack { ServerDirectory = serverDirectory, LoaderKind = detectedLoaderKind, LoaderVersion = detectedLoaderVersion };
            }
            if (string.Equals(project.Platform, "CurseForge", StringComparison.OrdinalIgnoreCase))
                AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("Using the author-published CurseForge server pack as-is; client-manifest mods will not be added or downloaded.", "Utilisation du pack serveur CurseForge publié par son auteur tel quel ; les mods du manifeste client ne seront ni ajoutés ni téléchargés."));
            SetTransferStatus(ProjetInfo.AppLanguage.Text("Extraction complete. Looking for server scripts...", "Extraction terminée. Recherche des scripts serveur..."), 100);
            string[] candidateScripts = Directory.GetFiles(serverDirectory, "*.sh", SearchOption.AllDirectories)
                .Where(path => !string.Equals(Path.GetFileName(path), "start.sh", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(Path.GetFileName(path), "run.sh", StringComparison.OrdinalIgnoreCase)
                    && !IsServerPackCreatorJavaHelper(path))
                .OrderBy(path => string.Equals(Path.GetFileName(path), "startserver.sh", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            string[] shellScripts = ExcludeLauncherScripts(candidateScripts);

            string launchScript = Directory.GetFiles(serverDirectory, "start.sh", SearchOption.AllDirectories).FirstOrDefault()
                ?? Directory.GetFiles(serverDirectory, "run.sh", SearchOption.AllDirectories).FirstOrDefault()
                ?? candidateScripts.FirstOrDefault(IsAdoptableLauncher);
            string[] recognizedScripts = shellScripts.Where(IsRecognizedShellInstaller).ToArray();
            string windowsInstaller = recognizedScripts.Length == 0 ? FindWindowsInstaller(serverDirectory) : null;
            if (windowsInstaller != null)
            {
                shellScripts = recognizedScripts;
                if (shellScripts.Length == 0)
                {
                    if (launchScript != null && !string.Equals(Path.GetDirectoryName(launchScript), Path.GetDirectoryName(windowsInstaller), StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The Windows installer and Linux launcher are in different server folders.", "L’installateur Windows et le lanceur Linux se trouvent dans des dossiers serveur différents."));
                    return PrepareWindowsInstallerPack(windowsInstaller, detectedLoaderKind, detectedLoaderVersion);
                }
            }
            if (shellScripts.Length > 0)
            {
                List<string> relativeScripts = shellScripts
                    .Select(path => GetRelativePath(serverDirectory, path).Replace('\\', '/'))
                    .ToList();
                AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("Found ", "Détection de ") + relativeScripts.Count + ProjetInfo.AppLanguage.Text(" installer script(s): ", " script(s) d’installation : ") + string.Join(", ", relativeScripts) + ProjetInfo.AppLanguage.Text(". They will run on Ubuntu before server settings are applied.", ". Ils seront exécutés sur Ubuntu avant l’application des paramètres serveur."));
                return new PreparedServerPack
                {
                    ServerDirectory = serverDirectory,
                    InstallerScriptRelativePaths = relativeScripts,
                    LoaderKind = modLoader.Item1,
                    LoaderVersion = modLoader.Item2
                };
            }
            if (launchScript == null)
            {
                PreparedServerPack fallback = FindFallbackModLoader(serverDirectory, detectedLoaderKind, detectedLoaderVersion);
                AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("No Linux launcher found. ServerHome will prepare the identified mod loader: ", "Aucun lanceur Linux trouvé. ServerHome préparera le chargeur identifié : ") + fallback.LoaderKind + " " + fallback.LoaderVersion + ".");
                return fallback;
            }

            string serverRoot = Path.GetDirectoryName(launchScript);
            modLoader = DetectModLoader(serverRoot, detectedLoaderKind, detectedLoaderVersion);
            AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("Author-provided launch script found: ", "Script de démarrage fourni par l’auteur trouvé : ") + Path.GetFileName(launchScript) + ".");
            return new PreparedServerPack { ServerDirectory = serverRoot, LoaderKind = modLoader.Item1, LoaderVersion = modLoader.Item2 };
        }

        private static bool IsRecognizedShellInstaller(string path)
        {
            string name = Path.GetFileName(path);
            return string.Equals(name, "startserver.sh", StringComparison.OrdinalIgnoreCase)
                || Regex.IsMatch(name, "install|setup", RegexOptions.IgnoreCase);
        }

        private static string FindWindowsInstaller(string directory)
        {
            string[] executables = Directory.GetFiles(directory, "*.exe", SearchOption.AllDirectories);
            string[] installers = executables.Where(path => Regex.IsMatch(Path.GetFileNameWithoutExtension(path), "install|setup", RegexOptions.IgnoreCase)).ToArray();
            string[] choices = installers.Length == 0 ? executables : installers;
            if (choices.Length > 1)
                throw new InvalidDataException(ProjetInfo.AppLanguage.Text("Several Windows executables were found; the installer cannot be selected safely.", "Plusieurs exécutables Windows ont été trouvés ; impossible de choisir l’installateur en sécurité."));
            return choices.SingleOrDefault();
        }

        private static PreparedServerPack PrepareWindowsInstallerPack(string installer, string knownLoaderKind, string knownLoaderVersion)
        {
            string root = Path.GetDirectoryName(installer);
            PreparedServerPack pack = FindFallbackModLoader(root, knownLoaderKind, knownLoaderVersion, true);
            if (!string.Equals(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar), Path.GetFullPath(pack.ServerDirectory).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The Windows installer and mod loader are in different server folders.", "L’installateur Windows et le chargeur se trouvent dans des dossiers serveur différents."));
            pack.WindowsInstaller = Path.GetFileName(installer);
            pack.WindowsInstallerIs32Bit = Is32BitWindowsExecutable(installer);
            return pack;
        }

        private static bool Is32BitWindowsExecutable(string path)
        {
            using (var stream = File.OpenRead(path))
            using (var reader = new BinaryReader(stream))
            {
                if (stream.Length < 64 || reader.ReadUInt16() != 0x5a4d)
                    throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The selected installer is not a valid Windows executable.", "L’installateur sélectionné n’est pas un exécutable Windows valide."));
                stream.Position = 0x3c;
                uint offset = reader.ReadUInt32();
                if (offset > stream.Length - 6)
                    throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The Windows executable header is invalid.", "L’en-tête de l’exécutable Windows est invalide."));
                stream.Position = offset;
                if (reader.ReadUInt32() != 0x00004550)
                    throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The Windows executable header is invalid.", "L’en-tête de l’exécutable Windows est invalide."));
                ushort machine = reader.ReadUInt16();
                if (machine == 0x014c) return true;
                if (machine == 0x8664) return false;
                throw new InvalidDataException(ProjetInfo.AppLanguage.Text("Only x86 and x64 Windows installers are supported by this Wine setup.", "Seuls les installateurs Windows x86 et x64 sont pris en charge par cette configuration Wine."));
            }
        }

        private static PreparedServerPack FindFallbackModLoader(string directory, string knownLoaderKind = null, string knownLoaderVersion = null, bool allowMissingLoader = false)
        {
            var candidates = new List<Tuple<string, string, string>>();
            foreach (string file in Directory.GetFiles(directory, "*-installer.jar", SearchOption.AllDirectories))
            {
                Match match = Regex.Match(Path.GetFileName(file), @"^(?<kind>forge|neoforge)-(?<version>[0-9][A-Za-z0-9._+-]*)-installer\.jar$", RegexOptions.IgnoreCase);
                if (match.Success)
                    candidates.Add(Tuple.Create(Path.GetDirectoryName(file), match.Groups["kind"].Value.ToLowerInvariant(), match.Groups["version"].Value));
            }
            foreach (string file in Directory.GetFiles(directory, "unix_args.txt", SearchOption.AllDirectories))
            {
                string relative = GetRelativePath(directory, file).Replace('\\', '/');
                Match match = Regex.Match(relative, @"^(?<root>.*?)(?:libraries/net/)(?<vendor>minecraftforge/forge|neoforged/neoforge)/(?<version>[^/]+)/unix_args\.txt$", RegexOptions.IgnoreCase);
                if (match.Success)
                {
                    string root = Path.GetFullPath(Path.Combine(directory, match.Groups["root"].Value.Replace('/', Path.DirectorySeparatorChar)));
                    string kind = match.Groups["vendor"].Value.StartsWith("minecraftforge", StringComparison.OrdinalIgnoreCase) ? "forge" : "neoforge";
                    candidates.Add(Tuple.Create(root.TrimEnd(Path.DirectorySeparatorChar), kind, match.Groups["version"].Value));
                }
            }
            var distinct = candidates.GroupBy(item => item.Item1 + "|" + item.Item2 + "|" + item.Item3, StringComparer.OrdinalIgnoreCase).Select(group => group.First()).ToList();
            if (distinct.Count > 1)
                throw new InvalidDataException(ProjetInfo.AppLanguage.Text("Several different mod loaders or server roots were found. Select a pack with one unambiguous server loader.", "Plusieurs chargeurs ou dossiers serveur différents ont été trouvés. Choisissez un pack avec un seul chargeur serveur clairement identifié."));
            string rootDirectory = distinct.Count == 1 ? distinct[0].Item1 : directory;
            Tuple<string, string> loader = distinct.Count == 1 ? Tuple.Create(distinct[0].Item2, distinct[0].Item3)
                : DetectModLoader(rootDirectory, knownLoaderKind, knownLoaderVersion);
            if (!string.IsNullOrEmpty(knownLoaderKind) && !string.IsNullOrEmpty(knownLoaderVersion)
                && (!string.Equals(loader.Item1, knownLoaderKind, StringComparison.OrdinalIgnoreCase) || !string.Equals(loader.Item2, knownLoaderVersion, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The modpack metadata and loader files disagree.", "Les métadonnées du modpack et les fichiers du chargeur ne correspondent pas."));
            bool identified = (loader.Item1 == "forge" || loader.Item1 == "neoforge") && !string.IsNullOrWhiteSpace(InferMinecraftVersionFromLoader(loader.Item1, loader.Item2));
            if (!identified && (!allowMissingLoader || !string.IsNullOrWhiteSpace(loader.Item1) || !string.IsNullOrWhiteSpace(loader.Item2)))
                throw new InvalidDataException(ProjetInfo.AppLanguage.Text("No Linux launcher or unambiguous Forge/NeoForge loader version was found. Install the correct server pack manually.", "Aucun lanceur Linux ni version Forge/NeoForge identifiable sans ambiguïté n’a été trouvé. Installez manuellement le pack serveur adapté."));
            return new PreparedServerPack { ServerDirectory = rootDirectory, LoaderKind = loader.Item1, LoaderVersion = loader.Item2, RequiresGeneratedLoader = identified };
        }

        private async Task ValidateFallbackModLoaderAsync(PreparedServerPack pack)
        {
            List<string> officialVersions = await LoadOfficialLoaderVersionsAsync(pack.LoaderKind);
            if (!officialVersions.Contains(pack.LoaderVersion, StringComparer.OrdinalIgnoreCase))
                throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The loader version is not listed by the official project: ", "La version du chargeur ne figure pas dans la liste officielle : ") + pack.LoaderKind + " " + pack.LoaderVersion);
            string minecraftVersion = InferMinecraftVersionFromLoader(pack.LoaderKind, pack.LoaderVersion);
            if (!await EnsureModpackJavaRuntimeAsync(pack.ServerDirectory, minecraftVersion))
                throw new InvalidOperationException(ProjetInfo.AppLanguage.Text("Java could not be verified for this modpack.", "Impossible de vérifier Java pour ce modpack."));
        }

        private static bool IsServerPackCreatorJavaHelper(string path)
        {
            if (!string.Equals(Path.GetFileName(path), "install_java.sh", StringComparison.OrdinalIgnoreCase))
                return false;

            string directory = Path.GetDirectoryName(path);
            string start = Path.Combine(directory, "start.sh");
            return File.Exists(start) && File.Exists(Path.Combine(directory, "variables.txt"))
                && File.ReadAllText(start).IndexOf("ServerPackCreator", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsServerPackCreatorFabric(string directory)
        {
            string helper = Path.Combine(directory, "install_java.sh");
            if (!File.Exists(helper) || !IsServerPackCreatorJavaHelper(helper))
                return false;

            string variables = File.ReadAllText(Path.Combine(directory, "variables.txt"));
            return Regex.IsMatch(variables, @"(?im)^\s*MODLOADER\s*=\s*['"" ]*Fabric['"" ]*\s*$");
        }

        private static string ReadServerPackVariable(string variables, string name)
        {
            string prefix = @"(?m)^[ \t]*" + Regex.Escape(name) + @"[ \t]*=";
            MatchCollection assignments = Regex.Matches(variables, prefix);
            MatchCollection matches = Regex.Matches(variables, prefix + @"[ \t]*(?:""(?<value>[A-Za-z0-9._+-]+)""|'(?<value>[A-Za-z0-9._+-]+)'|(?<value>[A-Za-z0-9._+-]+))[ \t]*(?:#[^\r\n]*)?\r?$");
            if (assignments.Count != 1 || matches.Count != 1)
                throw new InvalidDataException(ProjetInfo.AppLanguage.Text("variables.txt must specify exactly one valid ", "variables.txt doit indiquer exactement une valeur valide pour ") + name + ".");
            return matches[0].Groups["value"].Value;
        }

        private async Task ValidateAndPrepareFabricServerPackAsync(string directory)
        {
            string variablesPath = Path.Combine(directory, "variables.txt");
            if (new FileInfo(variablesPath).Length > 1024 * 1024)
                throw new InvalidDataException(ProjetInfo.AppLanguage.Text("variables.txt exceeds the 1 MiB limit.", "variables.txt dépasse la limite de 1 Mio."));
            string variables = File.ReadAllText(variablesPath);
            string minecraftVersion = ReadServerPackVariable(variables, "MINECRAFT_VERSION");
            string loaderVersion = ReadServerPackVariable(variables, "MODLOADER_VERSION");
            string manifestVersion = GetModpackMinecraftVersion(directory);
            if (!string.IsNullOrEmpty(manifestVersion) && !string.Equals(manifestVersion, minecraftVersion, StringComparison.Ordinal))
                throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The server pack manifest and variables.txt specify different Minecraft versions.", "Le manifeste du pack serveur et variables.txt indiquent des versions Minecraft différentes."));
            await ValidateFabricVersionsAsync(minecraftVersion, loaderVersion);
            if (!await EnsureModpackJavaRuntimeAsync(directory, minecraftVersion))
                throw new InvalidOperationException(ProjetInfo.AppLanguage.Text("Java could not be verified for the Fabric server pack.", "Impossible de vérifier Java pour le pack serveur Fabric."));
            AppendWorkflowMessage("Fabric " + loaderVersion + ProjetInfo.AppLanguage.Text(" and Minecraft ", " et Minecraft ") + minecraftVersion + ProjetInfo.AppLanguage.Text(" verified. The pack's start script installs the launcher on first start; other scripts are not run automatically.", " vérifiés. Le script de démarrage du pack installe le lanceur au premier démarrage ; les autres scripts ne sont pas exécutés automatiquement."));
        }

        private static async Task ValidateFabricVersionsAsync(string minecraftVersion, string loaderVersion)
        {
            if (!Regex.IsMatch(minecraftVersion ?? string.Empty, @"^\d+(?:\.\d+){1,2}$")
                || !Regex.IsMatch(loaderVersion ?? string.Empty, @"^\d+(?:\.\d+){1,3}(?:[-+][A-Za-z0-9._-]+)?$"))
                throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The modpack declares an invalid Minecraft or Fabric Loader version.", "Le modpack déclare une version Minecraft ou Fabric Loader invalide."));
            FabricLoaderPair pair = await ReadModrinthJsonAsync<FabricLoaderPair>("https://meta.fabricmc.net/v2/versions/loader/"
                + Uri.EscapeDataString(minecraftVersion) + "/" + Uri.EscapeDataString(loaderVersion));
            if (pair == null || pair.Loader == null || pair.Intermediary == null
                || !string.Equals(pair.Loader.Version, loaderVersion, StringComparison.Ordinal)
                || !string.Equals(pair.Intermediary.Version, minecraftVersion, StringComparison.Ordinal))
                throw new InvalidDataException(ProjetInfo.AppLanguage.Text("Fabric metadata did not confirm the requested Minecraft and loader versions.", "Les métadonnées Fabric n’ont pas confirmé les versions demandées de Minecraft et du chargeur."));
        }

        private async Task PrepareFabricServerAsync(string serverDirectory, string minecraftVersion, string loaderVersion)
        {
            await ValidateFabricVersionsAsync(minecraftVersion, loaderVersion);

            List<FabricInstallerVersion> installers = await ReadModrinthJsonAsync<List<FabricInstallerVersion>>("https://meta.fabricmc.net/v2/versions/installer");
            FabricInstallerVersion installer = installers == null ? null : installers.FirstOrDefault(item => item.Stable && Regex.IsMatch(item.Version ?? string.Empty, @"^\d+(?:\.\d+){1,3}$"));
            if (installer == null)
                throw new InvalidDataException(ProjetInfo.AppLanguage.Text("Fabric did not provide a stable server launcher version.", "Fabric n’a fourni aucune version stable du lanceur serveur."));

            string launcher = Path.Combine(serverDirectory, "fabric-server-launch.jar");
            if (File.Exists(launcher))
                throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The modpack already contains fabric-server-launch.jar; its launcher cannot be replaced safely.", "Le modpack contient déjà fabric-server-launch.jar ; son lanceur ne peut pas être remplacé en sécurité."));
            string url = "https://meta.fabricmc.net/v2/versions/loader/" + Uri.EscapeDataString(minecraftVersion)
                + "/" + Uri.EscapeDataString(loaderVersion) + "/" + Uri.EscapeDataString(installer.Version) + "/server/jar";
            AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("Preparing Fabric Loader ", "Préparation de Fabric Loader ") + loaderVersion + ProjetInfo.AppLanguage.Text(" for Minecraft ", " pour Minecraft ") + minecraftVersion + ".");
            await DownloadFileAsync(url, launcher, 0);
            using (var archive = ZipFile.OpenRead(launcher))
                if (archive.GetEntry("META-INF/MANIFEST.MF") == null)
                    throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The Fabric server launcher is not a valid executable jar.", "Le lanceur serveur Fabric n’est pas un jar exécutable valide."));

            string start = Path.Combine(serverDirectory, "start.sh");
            string run = Path.Combine(serverDirectory, "run.sh");
            if (!File.Exists(start) && !File.Exists(run))
            {
                if (File.Exists(Path.Combine(serverDirectory, "variables.txt")))
                    throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The Fabric pack has variables.txt but no launch script; its RAM settings cannot be used safely by the generated launcher.", "Le pack Fabric contient variables.txt mais aucun script de démarrage ; ses paramètres de RAM ne peuvent pas être utilisés en sécurité par le lanceur généré."));
                string jvmArguments = Path.Combine(serverDirectory, "user_jvm_args.txt");
                if (!File.Exists(jvmArguments))
                    File.WriteAllText(jvmArguments, "-Xms1G\n-Xmx4G\n", new UTF8Encoding(false));
                File.WriteAllText(start, "#!/bin/sh\ncd -- \"$(dirname -- \"$0\")\" || exit 1\nexec java @user_jvm_args.txt -jar fabric-server-launch.jar nogui\n", new UTF8Encoding(false));
            }

            int javaVersion = await GetRequiredJavaMajorAsync(minecraftVersion);
            if (!await EnsureJavaRuntimeAsync(javaVersion))
                throw new InvalidOperationException("Java " + javaVersion + ProjetInfo.AppLanguage.Text(" could not be installed or verified on the server.", " n’a pas pu être installé ou vérifié sur le serveur."));
        }

        private static ModpackRelease CreateModrinthRelease(ModrinthVersion version)
        {
            if (version.Files == null)
                return null;
            ModrinthFile file = version.Files.FirstOrDefault(candidate =>
                    !string.IsNullOrWhiteSpace(candidate.FileName)
                    && string.Equals(Path.GetExtension(candidate.FileName), ".zip", StringComparison.OrdinalIgnoreCase)
                    && candidate.FileName.IndexOf("server", StringComparison.OrdinalIgnoreCase) >= 0)
                ?? version.Files.FirstOrDefault(candidate => candidate.Primary && IsSupportedModpackArchive(candidate.FileName))
                ?? version.Files.FirstOrDefault(candidate => IsSupportedModpackArchive(candidate.FileName));
            if (file == null)
                return null;
            return new ModpackRelease
            {
                Id = version.Id,
                ReleaseName = version.VersionNumber,
                GameVersions = version.GameVersions,
                ArchiveUrl = file.Url,
                ArchiveName = file.FileName,
                ArchiveSize = file.Size,
                Hashes = file.Hashes
            };
        }

        private static ModpackRelease CreateCurseForgeRelease(CurseForgeFile file)
        {
            CurseForgeHash sha1 = file.Hashes == null ? null : file.Hashes.FirstOrDefault(hash => hash.Algorithm == 1);
            CurseForgeHash md5 = file.Hashes == null ? null : file.Hashes.FirstOrDefault(hash => hash.Algorithm == 2);
            return new ModpackRelease
            {
                Id = file.Id.ToString(),
                ReleaseName = file.DisplayName ?? file.FileName,
                GameVersions = file.GameVersions,
                ArchiveUrl = file.DownloadUrl,
                ArchiveName = file.FileName,
                ArchiveSize = file.FileLength,
                Hashes = sha1 == null && md5 == null ? null : new ModrinthHashes
                {
                    Sha1 = sha1 == null ? null : sha1.Value,
                    Md5 = md5 == null ? null : md5.Value
                }
            };
        }

        private async Task SynchronizeCurseForgeServerModsAsync(string projectId, ModpackRelease release, string serverDirectory,
            string minecraftVersion, string loaderKind, string loaderVersion)
        {
            CurseForgeManifest manifest = ReadCurseForgeManifestFromDirectory(serverDirectory);
            string manifestArchivePath = null;
            try
            {
                if (manifest == null && release != null && release.CurseForgeManifestFileId > 0)
                {
                    CurseForgeFile manifestFile = (await ReadCurseForgeJsonAsync<CurseForgeFile>(
                        "https://api.curseforge.com/v1/mods/" + Uri.EscapeDataString(projectId) + "/files/" + release.CurseForgeManifestFileId,
                        curseForgeApiKey)).Data;
                    if (manifestFile == null || manifestFile.Id != release.CurseForgeManifestFileId
                        || manifestFile.FileLength <= 0 || !string.Equals(Path.GetExtension(manifestFile.FileName), ".zip", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException(ProjetInfo.AppLanguage.Text("CurseForge did not return valid metadata for the selected client modpack manifest.", "CurseForge n’a pas fourni de métadonnées valides pour le manifeste du modpack client sélectionné."));
                    if (string.IsNullOrWhiteSpace(manifestFile.DownloadUrl))
                    {
                        CurseForgeResponse<string> download = await ReadCurseForgeJsonAsync<string>(
                            "https://api.curseforge.com/v1/mods/" + Uri.EscapeDataString(projectId) + "/files/" + manifestFile.Id + "/download-url",
                            curseForgeApiKey);
                        manifestFile.DownloadUrl = download.Data;
                    }
                    if (string.IsNullOrWhiteSpace(manifestFile.DownloadUrl))
                        throw new InvalidDataException(ProjetInfo.AppLanguage.Text("CurseForge did not provide a download URL for the client modpack manifest.", "CurseForge n’a fourni aucune URL de téléchargement pour le manifeste du modpack client."));

                    manifestArchivePath = Path.Combine(Path.GetDirectoryName(serverDirectory), ".curseforge-client-pack-" + Guid.NewGuid().ToString("N") + ".zip");
                    AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("Checking the selected CurseForge client manifest so the server receives the same required mod versions.", "Vérification du manifeste client CurseForge sélectionné pour que le serveur reçoive les mêmes versions des mods requis."));
                    await DownloadFileAsync(manifestFile.DownloadUrl, manifestArchivePath, manifestFile.FileLength);
                    VerifyCurseForgeFileHash(manifestArchivePath, manifestFile.Hashes);
                    using (ZipArchive archive = ZipFile.OpenRead(manifestArchivePath))
                        manifest = ReadCurseForgeManifest(archive);
                }

                if (manifest == null)
                    throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The CurseForge server pack has no readable mod manifest and no linked client release was available. The server cannot be synchronized safely with the players' selected pack version.", "Le pack serveur CurseForge ne contient aucun manifeste de mods lisible et aucune version client associée n’est disponible. Le serveur ne peut pas être synchronisé en sécurité avec la version du pack choisie par les joueurs."));
                if (manifest.Files == null || manifest.Files.Count == 0)
                    throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The selected CurseForge manifest contains no mod files.", "Le manifeste CurseForge sélectionné ne contient aucun fichier de mod."));
                if (manifest.Files.Count > 2000)
                    throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The selected CurseForge manifest contains too many mod files to verify safely.", "Le manifeste CurseForge sélectionné contient trop de fichiers de mods pour une vérification sûre."));
                string manifestMinecraftVersion = manifest.MinecraftVersion;
                if (string.IsNullOrWhiteSpace(minecraftVersion))
                    minecraftVersion = manifestMinecraftVersion
                        ?? (release.GameVersions == null ? null : release.GameVersions.FirstOrDefault(version => Version.TryParse(version, out _)));
                if (string.IsNullOrWhiteSpace(minecraftVersion))
                    throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The selected CurseForge pack does not identify a Minecraft version, so its server mods cannot be verified.", "Le pack CurseForge sélectionné n’indique aucune version Minecraft ; ses mods serveur ne peuvent donc pas être vérifiés."));
                if (!string.IsNullOrWhiteSpace(manifestMinecraftVersion)
                    && !string.Equals(manifestMinecraftVersion, minecraftVersion, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The selected CurseForge client manifest targets Minecraft ", "Le manifeste client CurseForge sélectionné cible Minecraft ") + manifestMinecraftVersion
                        + ProjetInfo.AppLanguage.Text(", but its server pack targets Minecraft ", ", mais son pack serveur cible Minecraft ") + minecraftVersion + ProjetInfo.AppLanguage.Text(". Select matching pack versions.", ". Sélectionnez des versions de pack correspondantes."));

                Tuple<string, string> manifestLoader = DetectCurseForgeManifestLoader(manifest, minecraftVersion);
                if (manifestLoader != null)
                {
                    if (!string.IsNullOrWhiteSpace(loaderKind)
                        && !string.Equals(loaderKind, manifestLoader.Item1, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The selected CurseForge client manifest and server pack use different mod loaders.", "Le manifeste client et le pack serveur CurseForge sélectionnés utilisent des chargeurs de mods différents."));
                    if (string.IsNullOrWhiteSpace(loaderKind))
                        loaderKind = manifestLoader.Item1;
                    if (string.IsNullOrWhiteSpace(loaderVersion))
                        loaderVersion = manifestLoader.Item2;
                }

                List<CurseForgeManifestFile> requiredFiles = manifest.Files
                    .Where(file => file.Required != false && file.ProjectId > 0 && file.FileId > 0)
                    .GroupBy(file => file.FileId)
                    .Select(group => group.First())
                    .ToList();
                if (requiredFiles.Count == 0)
                    throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The selected CurseForge manifest has no required mod files to synchronize.", "Le manifeste CurseForge sélectionné ne contient aucun fichier de mod requis à synchroniser."));

                string modsDirectory = Path.Combine(serverDirectory, "mods");
                Directory.CreateDirectory(modsDirectory);
                int installedCount = 0;
                for (int offset = 0; offset < requiredFiles.Count; offset += 50)
                {
                    List<CurseForgeManifestFile> batch = requiredFiles.Skip(offset).Take(50).ToList();
                    List<CurseForgeFile> officialFiles = await ReadCurseForgeFilesAsync(batch);
                    Dictionary<long, CurseForgeFile> officialFilesById = officialFiles.ToDictionary(file => file.Id);
                    foreach (CurseForgeManifestFile entry in batch)
                    {
                        if (!officialFilesById.TryGetValue(entry.FileId, out CurseForgeFile officialFile))
                            throw new InvalidDataException(ProjetInfo.AppLanguage.Text("CurseForge could not verify required mod file ", "CurseForge n’a pas pu vérifier le fichier de mod requis ") + entry.FileId + ProjetInfo.AppLanguage.Text(" from the selected manifest.", " du manifeste sélectionné."));
                        if (!string.Equals(Path.GetExtension(officialFile.FileName), ".jar", StringComparison.OrdinalIgnoreCase)
                            || !string.Equals(Path.GetFileName(officialFile.FileName), officialFile.FileName, StringComparison.Ordinal)
                            || officialFile.FileLength <= 0 || officialFile.Hashes == null
                            || !officialFile.Hashes.Any(hash => (hash.Algorithm == 1 || hash.Algorithm == 2) && !string.IsNullOrWhiteSpace(hash.Value)))
                            throw new InvalidDataException(ProjetInfo.AppLanguage.Text("CurseForge returned invalid or unverifiable metadata for required mod ", "CurseForge a fourni des métadonnées invalides ou invérifiables pour le mod requis ") + entry.FileId + ".");

                        string targetPath = Path.Combine(modsDirectory, officialFile.FileName);
                        if (File.Exists(targetPath) && IsCurseForgeFileHashValid(targetPath, officialFile.Hashes))
                            continue;
                        if (string.IsNullOrWhiteSpace(officialFile.DownloadUrl))
                        {
                            try
                            {
                                CurseForgeResponse<string> download = await ReadCurseForgeJsonAsync<string>(
                                    "https://api.curseforge.com/v1/mods/" + entry.ProjectId + "/files/" + entry.FileId + "/download-url",
                                    curseForgeApiKey);
                                officialFile.DownloadUrl = download.Data;
                            }
                            catch (HttpRequestException ex) when (ex.Message.IndexOf("HTTP 403", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                throw new InvalidOperationException(ProjetInfo.AppLanguage.Text("CurseForge denied access to the required mod file ", "CurseForge a refusé l’accès au fichier de mod requis ") + officialFile.FileName
                                    + ProjetInfo.AppLanguage.Text(" (project ", " (projet ") + entry.ProjectId + ProjetInfo.AppLanguage.Text(", file ", ", fichier ") + entry.FileId + ProjetInfo.AppLanguage.Text("). The server pack cannot be synchronized safely, so installation was stopped before upload. ", "). Le pack serveur ne peut pas être synchronisé en sécurité ; l’installation a été arrêtée avant le transfert. ")
                                    + ProjetInfo.AppLanguage.Text("Check whether this file is downloadable through your CurseForge API access, or use an official server pack/local server folder that already contains it.", "Vérifiez si ce fichier est téléchargeable avec votre accès API CurseForge, ou utilisez un pack serveur officiel ou dossier serveur local qui le contient déjà."), ex);
                            }
                        }
                        if (string.IsNullOrWhiteSpace(officialFile.DownloadUrl))
                            throw new InvalidDataException(ProjetInfo.AppLanguage.Text("CurseForge did not provide a download URL for required mod ", "CurseForge n’a fourni aucune URL de téléchargement pour le mod requis ") + officialFile.FileName + ".");

                        string temporaryPath = Path.Combine(modsDirectory, ".manifest-mod-" + Guid.NewGuid().ToString("N") + ".tmp");
                        try
                        {
                            await DownloadFileAsync(officialFile.DownloadUrl, temporaryPath, officialFile.FileLength);
                            VerifyCurseForgeFileHash(temporaryPath, officialFile.Hashes);
                            if (IsExplicitlyClientOnlyMod(temporaryPath))
                            {
                                AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("Excluded client-only CurseForge mod from the server manifest: ", "Mod CurseForge exclusivement client exclu du manifeste serveur : ") + officialFile.FileName + ".");
                                continue;
                            }

                            List<ModpackModDescriptor> descriptors = ReadModDescriptorsFromJar(temporaryPath, loaderKind);
                            if (descriptors.Count == 0 || descriptors.Any(descriptor => !IsModMetadataCompatible(
                                temporaryPath, descriptor.ModId, minecraftVersion, loaderKind, loaderVersion)))
                            {
                                AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("Skipped CurseForge mod outside the selected server runtime: ", "Mod CurseForge hors de l’environnement serveur sélectionné ignoré : ") + officialFile.FileName + ".");
                                continue;
                            }

                            HashSet<string> candidateIds = new HashSet<string>(descriptors.Select(descriptor => descriptor.ModId), StringComparer.OrdinalIgnoreCase);
                            List<string> conflictingFiles = Directory.GetDirectories(serverDirectory, "mods", SearchOption.AllDirectories)
                                .SelectMany(directory => Directory.GetFiles(directory, "*.jar", SearchOption.AllDirectories))
                                .Distinct(StringComparer.OrdinalIgnoreCase)
                                .Where(path => !string.Equals(path, temporaryPath, StringComparison.OrdinalIgnoreCase))
                                .Where(path => ReadModDescriptorsFromJar(path, loaderKind).Any(descriptor => candidateIds.Contains(descriptor.ModId)))
                                .ToList();
                            foreach (string conflictingPath in conflictingFiles)
                            {
                                List<ModpackModDescriptor> existingDescriptors = ReadModDescriptorsFromJar(conflictingPath, loaderKind);
                                if (existingDescriptors.Any(descriptor => !candidateIds.Contains(descriptor.ModId)))
                                    throw new InvalidDataException(ProjetInfo.AppLanguage.Text("Cannot safely synchronize ", "Impossible de synchroniser en sécurité ") + officialFile.FileName + ProjetInfo.AppLanguage.Text(" because it would replace a JAR containing other mods: ", " car cela remplacerait un JAR contenant d’autres mods : ") + Path.GetFileName(conflictingPath) + ".");
                            }
                            foreach (string conflictingPath in conflictingFiles)
                            {
                                File.Delete(conflictingPath);
                                AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("Replaced outdated server mod ", "Mod serveur obsolète remplacé : ") + Path.GetFileName(conflictingPath) + ProjetInfo.AppLanguage.Text(" with the exact CurseForge manifest version.", " par la version exacte du manifeste CurseForge."));
                            }
                            if (File.Exists(targetPath))
                                File.Delete(targetPath);
                            File.Move(temporaryPath, targetPath);
                            installedCount++;
                            AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("Synchronized server mod from the selected CurseForge manifest: ", "Mod serveur synchronisé depuis le manifeste CurseForge sélectionné : ") + officialFile.FileName + ".");
                        }
                        finally
                        {
                            if (File.Exists(temporaryPath))
                                File.Delete(temporaryPath);
                        }
                    }
                }

                if (installedCount > 0)
                    AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("Synchronized ", "Synchronisation de ") + installedCount + ProjetInfo.AppLanguage.Text(" required CurseForge mod file(s) to the selected client pack version.", " fichier(s) de mods CurseForge requis avec la version sélectionnée du pack client."));
                else
                    AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("All server-compatible required CurseForge mods already match the selected pack, or are explicitly client-only.", "Tous les mods CurseForge requis compatibles serveur correspondent déjà au pack sélectionné ou sont explicitement réservés au client."));
            }
            finally
            {
                if (!string.IsNullOrWhiteSpace(manifestArchivePath) && File.Exists(manifestArchivePath))
                    File.Delete(manifestArchivePath);
            }
        }

        private static Tuple<string, string> DetectCurseForgeManifestLoader(CurseForgeManifest manifest, string minecraftVersion)
        {
            CurseForgeManifestLoader loader = manifest.Minecraft == null || manifest.Minecraft.ModLoaders == null
                ? null
                : manifest.Minecraft.ModLoaders.FirstOrDefault(candidate => candidate.Primary)
                    ?? (manifest.Minecraft.ModLoaders.Count == 1 ? manifest.Minecraft.ModLoaders[0] : null);
            if (loader == null)
                return null;

            Match match = Regex.Match(loader.Id ?? string.Empty,
                "^(?<kind>neoforge|forge)-(?<version>[0-9][A-Za-z0-9._+-]*)$", RegexOptions.IgnoreCase);
            if (!match.Success)
                return null;

            string kind = match.Groups["kind"].Value.ToLowerInvariant();
            string version = match.Groups["version"].Value;
            if (kind == "forge" && !string.IsNullOrWhiteSpace(minecraftVersion)
                && !version.StartsWith(minecraftVersion + "-", StringComparison.Ordinal))
                version = minecraftVersion + "-" + version;
            return Tuple.Create(kind, version);
        }

        private static CurseForgeManifest ReadCurseForgeManifestFromDirectory(string serverDirectory)
        {
            string manifestPath = Path.Combine(serverDirectory, "manifest.json");
            if (!File.Exists(manifestPath))
                return null;
            var file = new FileInfo(manifestPath);
            if (file.Length > 2 * 1024 * 1024)
                throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The CurseForge manifest is larger than 2 MB.", "Le manifeste CurseForge dépasse 2 Mo."));
            using (Stream stream = File.OpenRead(manifestPath))
                return (CurseForgeManifest)new DataContractJsonSerializer(typeof(CurseForgeManifest)).ReadObject(stream);
        }

        private static CurseForgeManifest ReadCurseForgeManifest(ZipArchive archive)
        {
            ZipArchiveEntry manifest = archive.GetEntry("manifest.json");
            if (manifest == null)
                return null;
            if (manifest.Length > 2 * 1024 * 1024)
                throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The CurseForge manifest is larger than 2 MB.", "Le manifeste CurseForge dépasse 2 Mo."));
            using (Stream stream = manifest.Open())
                return (CurseForgeManifest)new DataContractJsonSerializer(typeof(CurseForgeManifest)).ReadObject(stream);
        }

        private async Task<List<CurseForgeFile>> ReadCurseForgeFilesAsync(List<CurseForgeManifestFile> manifestFiles)
        {
            string ids = string.Join(",", manifestFiles.Select(file => file.FileId).Distinct()
                .Select(id => id.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            try
            {
                using (var request = new HttpRequestMessage(HttpMethod.Post, "https://api.curseforge.com/v1/mods/files"))
                {
                    request.Headers.Add("x-api-key", curseForgeApiKey);
                    request.Content = new StringContent("{\"fileIds\":[" + ids + "]}", Encoding.UTF8, "application/json");
                    using (HttpResponseMessage response = await ModrinthClient.SendAsync(request))
                    {
                        await EnsureCurseForgeSuccessAsync(response);
                        using (Stream stream = await response.Content.ReadAsStreamAsync())
                            return ((CurseForgeResponse<List<CurseForgeFile>>)new DataContractJsonSerializer(
                                typeof(CurseForgeResponse<List<CurseForgeFile>>)).ReadObject(stream)).Data ?? new List<CurseForgeFile>();
                    }
                }
            }
            catch (HttpRequestException ex) when (ex.Message.IndexOf("HTTP 403", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("CurseForge denied POST /v1/mods/files with HTTP 403. Retrying the manifest file lookups individually.", "CurseForge a refusé POST /v1/mods/files avec HTTP 403. Nouvelle recherche individuelle des fichiers du manifeste."));
                var files = new List<CurseForgeFile>();
                foreach (CurseForgeManifestFile manifestFile in manifestFiles)
                {
                    string uri = "https://api.curseforge.com/v1/mods/" + manifestFile.ProjectId
                        + "/files/" + manifestFile.FileId;
                    CurseForgeResponse<CurseForgeFile> result = await ReadCurseForgeJsonAsync<CurseForgeFile>(uri, curseForgeApiKey);
                    if (result.Data != null)
                        files.Add(result.Data);
                }
                return files;
            }
        }

        private static bool IsCurseForgeFileHashValid(string path, List<CurseForgeHash> hashes)
        {
            CurseForgeHash sha1 = hashes == null ? null : hashes.FirstOrDefault(hash => hash.Algorithm == 1 && !string.IsNullOrWhiteSpace(hash.Value));
            if (sha1 != null)
                return string.Equals(ComputeFileHash<SHA1>(path), sha1.Value, StringComparison.OrdinalIgnoreCase);
            CurseForgeHash md5 = hashes == null ? null : hashes.FirstOrDefault(hash => hash.Algorithm == 2 && !string.IsNullOrWhiteSpace(hash.Value));
            return md5 != null && string.Equals(ComputeFileHash<MD5>(path), md5.Value, StringComparison.OrdinalIgnoreCase);
        }

        private static void VerifyCurseForgeFileHash(string path, List<CurseForgeHash> hashes)
        {
            if (!IsCurseForgeFileHashValid(path, hashes))
                throw new InvalidDataException(ProjetInfo.AppLanguage.Text("CurseForge file checksum verification failed for ", "Échec de la vérification de la somme de contrôle CurseForge pour ") + Path.GetFileName(path) + ".");
        }

        private int RemoveExplicitlyClientOnlyMods(string serverDirectory)
        {
            string rootModsDirectory = Path.Combine(serverDirectory, "mods");
            string[] modDirectories = Directory.GetDirectories(serverDirectory, "mods", SearchOption.AllDirectories);
            if (Directory.Exists(rootModsDirectory) && !modDirectories.Contains(rootModsDirectory, StringComparer.OrdinalIgnoreCase))
                modDirectories = modDirectories.Concat(new[] { rootModsDirectory }).ToArray();

            string[] modFiles = modDirectories
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .SelectMany(directory => Directory.GetFiles(directory, "*.jar", SearchOption.AllDirectories))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            int removedCount = 0;
            foreach (string modFile in modFiles)
            {
                if (!IsExplicitlyClientOnlyMod(modFile))
                    continue;

                File.Delete(modFile);
                removedCount++;
                AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("Removed client-only mod from the server pack: ", "Mod exclusivement client supprimé du pack serveur : ") + Path.GetFileName(modFile) + ".");
            }

            if (removedCount > 0)
                AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("Removed ", "Suppression de ") + removedCount + ProjetInfo.AppLanguage.Text(" mod(s) explicitly marked as client-only. Other mods were preserved.", " mod(s) explicitement réservés au client. Les autres mods ont été conservés."));
            return removedCount;
        }

        private static bool IsExplicitlyClientOnlyMod(string modFile)
        {
            using (ZipArchive archive = ZipFile.OpenRead(modFile))
            {
                foreach (string metadataPath in new[] { "fabric.mod.json", "quilt.mod.json", "mcmod.info", "META-INF/mods.toml", "META-INF/neoforge.mods.toml" })
                {
                    ZipArchiveEntry metadata = archive.GetEntry(metadataPath);
                    if (metadata == null)
                        continue;
                    if (metadata.Length > 1024 * 1024)
                        throw new InvalidDataException(ProjetInfo.AppLanguage.Text("Mod metadata is larger than 1 MB in ", "Les métadonnées du mod dépassent 1 Mo dans ") + Path.GetFileName(modFile) + ".");

                    string contents;
                    using (Stream stream = metadata.Open())
                    using (var reader = new StreamReader(stream))
                        contents = reader.ReadToEnd();

                    bool clientEnvironment = (metadataPath == "fabric.mod.json" || metadataPath == "quilt.mod.json")
                        && Regex.IsMatch(contents, "\\\"environment\\\"\\s*:\\s*\\\"client\\\"", RegexOptions.IgnoreCase);
                    bool legacyClientSide = metadataPath == "mcmod.info"
                        && (Regex.IsMatch(contents, "\\\"modSide\\\"\\s*:\\s*\\\"CLIENT\\\"", RegexOptions.IgnoreCase)
                            || Regex.IsMatch(contents, "\\\"clientSideOnly\\\"\\s*:\\s*true", RegexOptions.IgnoreCase));
                    bool tomlClientSide = (metadataPath == "META-INF/mods.toml" || metadataPath == "META-INF/neoforge.mods.toml")
                        && Regex.IsMatch(contents, "(?m)^\\s*clientSideOnly\\s*=\\s*true\\s*(?:#.*)?$", RegexOptions.IgnoreCase);
                    if (clientEnvironment || legacyClientSide || tomlClientSide)
                        return true;
                }

                return IsClientOnlyMixinMod(archive, modFile);
            }
        }

        private static bool IsClientOnlyMixinMod(ZipArchive archive, string modFile)
        {
            bool hasClientOnlyMixin = false;
            foreach (ZipArchiveEntry config in archive.Entries.Where(entry => entry.FullName.EndsWith(".mixins.json", StringComparison.OrdinalIgnoreCase)))
            {
                if (config.Length > 1024 * 1024)
                    throw new InvalidDataException(ProjetInfo.AppLanguage.Text("Mixin configuration is larger than 1 MB in ", "La configuration Mixin dépasse 1 Mo dans ") + Path.GetFileName(modFile) + ".");

                string contents;
                using (Stream stream = config.Open())
                using (var reader = new StreamReader(stream))
                    contents = reader.ReadToEnd();

                Match clientMixins = Regex.Match(contents, "(?s)\\\"client\\\"\\s*:\\s*\\[(?<entries>[^\\]]*)\\]");
                bool hasClientEntries = clientMixins.Success
                    && Regex.IsMatch(clientMixins.Groups["entries"].Value, "\\\"[^\\\"\\r\\n]+\\\"");
                if (!hasClientEntries)
                    continue;

                bool hasCommonMixins = Regex.IsMatch(contents, "(?s)\\\"mixins\\\"\\s*:\\s*\\[\\s*\\\"[^\\\"\\r\\n]+\\\"");
                bool hasServerMixins = Regex.IsMatch(contents, "(?s)\\\"server\\\"\\s*:\\s*\\[\\s*\\\"[^\\\"\\r\\n]+\\\"");
                if (hasCommonMixins || hasServerMixins)
                    return false;

                hasClientOnlyMixin = true;
            }

            return hasClientOnlyMixin;
        }

        private async Task DownloadModrinthServerFilesAsync(List<ModrinthPackFile> files, string serverDirectory)
        {
            int unsupportedServerFiles = files.Count(file => file.Environment != null
                && string.Equals(file.Environment.Server, "unsupported", StringComparison.OrdinalIgnoreCase));
            List<ModrinthPackFile> serverFiles = files.Where(file => file.Environment == null || !string.Equals(file.Environment.Server, "unsupported", StringComparison.OrdinalIgnoreCase)).ToList();
            if (unsupportedServerFiles > 0)
                AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("Excluded ", "Exclusion de ") + unsupportedServerFiles + ProjetInfo.AppLanguage.Text(" Modrinth file(s) marked as unsupported on servers.", " fichier(s) Modrinth indiqués comme incompatibles avec les serveurs."));
            long totalSize = serverFiles.Sum(file => Math.Max(0, file.FileSize));
            if (totalSize > 8L * 1024 * 1024 * 1024)
                throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The modpack server files exceed the 8 GiB limit.", "Les fichiers serveur du modpack dépassent la limite de 8 Gio."));

            AppendWorkflowMessage(serverFiles.Count + ProjetInfo.AppLanguage.Text(" server file(s) will be downloaded from the official manifest URLs.", " fichier(s) serveur seront téléchargés depuis les URL du manifeste officiel."));
            int completed = 0;
            long downloadedSize = 0;
            foreach (ModrinthPackFile file in serverFiles)
            {
                string relativePath = ValidateRelativePackPath(file.Path);
                if (file.Downloads == null || file.Downloads.Count == 0)
                    throw new InvalidDataException(ProjetInfo.AppLanguage.Text("No official download URL was provided for ", "Aucune URL de téléchargement officielle n’a été fournie pour ") + relativePath + ".");
                if (file.Hashes == null || (string.IsNullOrWhiteSpace(file.Hashes.Sha1) && string.IsNullOrWhiteSpace(file.Hashes.Sha512)))
                    throw new InvalidDataException(ProjetInfo.AppLanguage.Text("No verification hash was provided for ", "Aucune empreinte de vérification n’a été fournie pour ") + relativePath + ".");

                string destination = GetSafePackDestination(serverDirectory, relativePath);
                Directory.CreateDirectory(Path.GetDirectoryName(destination));
                await DownloadFileAsync(file.Downloads[0], destination, file.FileSize);
                VerifyDownloadedFile(destination, file.Hashes);
                downloadedSize += new FileInfo(destination).Length;
                if (downloadedSize > 8L * 1024 * 1024 * 1024)
                    throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The downloaded server files exceed the 8 GiB limit.", "Les fichiers serveur téléchargés dépassent la limite de 8 Gio."));
                completed++;
                if (completed == serverFiles.Count || completed % 10 == 0)
                    AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("Server files downloaded: ", "Fichiers serveur téléchargés : ") + completed + "/" + serverFiles.Count + ".");
            }
        }

        private void ExtractModrinthOverrides(ZipArchive archive, string prefix, string destinationRoot)
        {
            int extractedFiles = 0;
            long extractedBytes = 0;
            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                if (!entry.FullName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || entry.FullName.EndsWith("/", StringComparison.Ordinal))
                    continue;

                string relativePath = ValidateRelativePackPath(entry.FullName.Substring(prefix.Length));
                extractedBytes += entry.Length;
                if (extractedBytes > 4L * 1024 * 1024 * 1024)
                    throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The modpack custom files exceed the 4 GiB limit.", "Les fichiers personnalisés du modpack dépassent la limite de 4 Gio."));
                string destination = GetSafePackDestination(destinationRoot, relativePath);
                Directory.CreateDirectory(Path.GetDirectoryName(destination));
                using (Stream source = entry.Open())
                using (var target = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None))
                    source.CopyTo(target);
                extractedFiles++;
            }

            if (extractedFiles > 0)
                AppendWorkflowMessage(extractedFiles + ProjetInfo.AppLanguage.Text(" custom file(s) extracted from ", " fichier(s) personnalisés extraits de ") + prefix.TrimEnd('/') + ".");
        }

        private void ExtractCompleteServerArchive(ZipArchive archive, string destinationRoot)
        {
            if (archive.Entries.Count > 20000)
                throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The archive contains too many files.", "L’archive contient trop de fichiers."));
            long totalBytes = 0;
            int completedEntries = 0;
            int lastReportedPercent = -1;
            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                string relativePath = ValidateRelativePackPath(entry.FullName);
                string destination = GetSafePackDestination(destinationRoot, relativePath);
                if (entry.FullName.EndsWith("/", StringComparison.Ordinal))
                {
                    Directory.CreateDirectory(destination);
                }
                else
                {
                    totalBytes += entry.Length;
                    if (totalBytes > 8L * 1024 * 1024 * 1024)
                        throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The extracted server archive exceeds the 8 GiB limit.", "L’archive serveur extraite dépasse la limite de 8 Gio."));
                    Directory.CreateDirectory(Path.GetDirectoryName(destination));
                    using (Stream source = entry.Open())
                    using (var target = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None))
                        source.CopyTo(target);
                }

                completedEntries++;
                int percent = completedEntries * 100 / archive.Entries.Count;
                if (percent != lastReportedPercent)
                {
                    lastReportedPercent = percent;
                    SetTransferStatus(ProjetInfo.AppLanguage.Text("Extracting server files: ", "Extraction des fichiers serveur : ") + percent + "% — " + completedEntries + "/" + archive.Entries.Count, percent);
                }
            }
        }

        private static string ValidateRelativePackPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path))
                throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The archive contains an invalid file path.", "L’archive contient un chemin de fichier invalide."));
            string normalized = path.Replace('\\', '/');
            if (normalized.Split('/').Any(segment => segment == ".." || segment == "."))
                throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The archive contains a disallowed relative path.", "L’archive contient un chemin relatif interdit."));
            return normalized.Replace('/', Path.DirectorySeparatorChar);
        }

        private static string GetSafePackDestination(string root, string relativePath)
        {
            string fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string fullPath = Path.GetFullPath(Path.Combine(fullRoot, relativePath));
            // Comparer les chemins normalisés, avec un séparateur final, pour rester dans la racine d'extraction.
            if (!fullPath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(ProjetInfo.AppLanguage.Text("A file path escapes the extraction directory.", "Un chemin de fichier sort du dossier d’extraction."));
            return fullPath;
        }

        private static bool IsSupportedModpackArchive(string fileName)
        {
            string extension = Path.GetExtension(fileName);
            return string.Equals(extension, ".mrpack", StringComparison.OrdinalIgnoreCase)
                || string.Equals(extension, ".zip", StringComparison.OrdinalIgnoreCase);
        }

        private async Task DownloadFileAsync(string url, string destination, long expectedSize)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out Uri downloadUri) || downloadUri.Scheme != Uri.UriSchemeHttps)
                throw new InvalidDataException(ProjetInfo.AppLanguage.Text("An invalid HTTPS download URL was provided.", "Une URL de téléchargement HTTPS invalide a été fournie."));

            using (HttpResponseMessage response = await ModrinthClient.GetAsync(downloadUri, HttpCompletionOption.ResponseHeadersRead))
            {
                response.EnsureSuccessStatusCode();
                const long maximumDownloadSize = 2L * 1024 * 1024 * 1024;
                if (response.Content.Headers.ContentLength.HasValue && response.Content.Headers.ContentLength.Value > maximumDownloadSize)
                    throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The file exceeds the 2 GiB download limit.", "Le fichier dépasse la limite de téléchargement de 2 Gio."));
                if (expectedSize > maximumDownloadSize)
                    throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The file exceeds the 2 GiB download limit.", "Le fichier dépasse la limite de téléchargement de 2 Gio."));
                if (expectedSize > 0 && response.Content.Headers.ContentLength.HasValue && response.Content.Headers.ContentLength.Value != expectedSize)
                    throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The download size does not match the official metadata.", "La taille du téléchargement ne correspond pas aux métadonnées officielles."));

                using (Stream source = await response.Content.ReadAsStreamAsync())
                using (var target = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    byte[] buffer = new byte[81920];
                    long downloadedBytes = 0;
                    long totalBytes = expectedSize > 0 ? expectedSize : response.Content.Headers.ContentLength.GetValueOrDefault();
                    int lastReportedPercent = -1;
                    int bytesRead;
                    while ((bytesRead = await source.ReadAsync(buffer, 0, buffer.Length)) > 0)
                    {
                        downloadedBytes += bytesRead;
                        if (downloadedBytes > maximumDownloadSize || (expectedSize > 0 && downloadedBytes > expectedSize))
                            throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The download exceeds the size allowed by the official metadata.", "Le téléchargement dépasse la taille autorisée par les métadonnées officielles."));
                        await target.WriteAsync(buffer, 0, bytesRead);

                        int percent = totalBytes > 0 ? (int)(downloadedBytes * 100 / totalBytes) : 0;
                        if (percent != lastReportedPercent)
                        {
                            lastReportedPercent = percent;
                            string progress = totalBytes > 0
                                ? ProjetInfo.AppLanguage.Text("Downloading ", "Téléchargement de ") + Path.GetFileName(destination) + ": " + percent + "% (" + FormatBytes(downloadedBytes) + " / " + FormatBytes(totalBytes) + ")"
                                : ProjetInfo.AppLanguage.Text("Downloading ", "Téléchargement de ") + Path.GetFileName(destination) + ": " + FormatBytes(downloadedBytes);
                            SetTransferStatus(progress, percent);
                        }
                    }

                    if (expectedSize > 0 && downloadedBytes != expectedSize)
                        throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The download size does not match the official metadata.", "La taille du téléchargement ne correspond pas aux métadonnées officielles."));
                }
            }
        }

        private static string FormatBytes(long byteCount)
        {
            return (byteCount / (1024.0 * 1024.0)).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " MiB";
        }

        private static void VerifyDownloadedFile(string path, ModrinthHashes hashes)
        {
            if (hashes == null)
                return;
            if (!string.IsNullOrWhiteSpace(hashes.Sha512) && !string.Equals(ComputeFileHash<SHA512>(path), hashes.Sha512, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(ProjetInfo.AppLanguage.Text("SHA-512 verification failed for ", "Échec de la vérification SHA-512 pour ") + Path.GetFileName(path) + ".");
            if (!string.IsNullOrWhiteSpace(hashes.Sha1) && !string.Equals(ComputeFileHash<SHA1>(path), hashes.Sha1, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(ProjetInfo.AppLanguage.Text("SHA-1 verification failed for ", "Échec de la vérification SHA-1 pour ") + Path.GetFileName(path) + ".");
            if (!string.IsNullOrWhiteSpace(hashes.Md5) && !string.Equals(ComputeFileHash<MD5>(path), hashes.Md5, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(ProjetInfo.AppLanguage.Text("MD5 verification failed for ", "Échec de la vérification MD5 pour ") + Path.GetFileName(path) + ".");
        }

        private static string ComputeFileHash<T>(string path) where T : HashAlgorithm
        {
            using (HashAlgorithm algorithm = CreateHashAlgorithm(typeof(T)))
            using (Stream input = File.OpenRead(path))
                return BitConverter.ToString(algorithm.ComputeHash(input)).Replace("-", string.Empty);
        }

        private static HashAlgorithm CreateHashAlgorithm(Type algorithmType)
        {
            if (algorithmType == typeof(SHA512))
                return SHA512.Create();
            if (algorithmType == typeof(SHA1))
                return SHA1.Create();
            if (algorithmType == typeof(MD5))
                return MD5.Create();
            throw new NotSupportedException(ProjetInfo.AppLanguage.Text("The requested checksum algorithm is not supported.", "L’algorithme de somme de contrôle demandé n’est pas pris en charge."));
        }

        private void AppendWorkflowMessage(string message)
        {
            Form_connection.PostOutput(rtb_cmd, "[Modpack] " + message + Environment.NewLine);
        }

        private async Task<bool> PrepareServerScriptsAsync(string remoteDirectory = null)
        {
            if (HostMode.IsLocal)
                return await LocalPrepareScriptsAsync(remoteDirectory);
            string marker = "__SERVER_SCRIPTS_READY__" + Guid.NewGuid().ToString("N");
            string changeDirectory = string.IsNullOrWhiteSpace(remoteDirectory) ? string.Empty : "cd -- " + QuoteShellArgument(remoteDirectory) + " && ";
            return await RunShellCommandAndWaitAsync(changeDirectory + PrepareLauncherShell, marker, 30000);
        }

        private static Tuple<string, string> DetectModLoader(string serverDirectory, string knownLoaderKind = null, string knownLoaderVersion = null)
        {
            if (!string.IsNullOrWhiteSpace(knownLoaderKind) && !string.IsNullOrWhiteSpace(knownLoaderVersion))
                return Tuple.Create(knownLoaderKind, knownLoaderVersion);

            string manifestPath = Path.Combine(serverDirectory, "manifest.json");
            if (File.Exists(manifestPath))
            {
                var manifestInfo = new FileInfo(manifestPath);
                if (manifestInfo.Length > 2 * 1024 * 1024)
                    throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The modpack manifest is larger than 2 MB.", "Le manifeste du modpack dépasse 2 Mo."));

                string manifest = File.ReadAllText(manifestPath);
                Match loaderList = Regex.Match(manifest, "\\\"modLoaders\\\"\\s*:\\s*\\[(?<loaders>[^\\]]*)\\]", RegexOptions.IgnoreCase);
                if (loaderList.Success)
                {
                    MatchCollection loaders = Regex.Matches(loaderList.Groups["loaders"].Value, "\\{[^{}]*\\\"id\\\"\\s*:\\s*\\\"(?<id>[^\\\"]+)\\\"[^{}]*\\}", RegexOptions.IgnoreCase);
                    Match selectedLoader = loaders.Cast<Match>().FirstOrDefault(loader => Regex.IsMatch(loader.Value, "\\\"primary\\\"\\s*:\\s*true", RegexOptions.IgnoreCase))
                        ?? (loaders.Count == 1 ? loaders[0] : null);
                    if (selectedLoader != null)
                    {
                        Match loaderId = Regex.Match(selectedLoader.Groups["id"].Value, "^(?<kind>neoforge|forge)-(?<version>[0-9][A-Za-z0-9._+-]*)$", RegexOptions.IgnoreCase);
                        if (loaderId.Success)
                        {
                            string kind = loaderId.Groups["kind"].Value.ToLowerInvariant();
                            string version = loaderId.Groups["version"].Value;
                            if (kind == "forge")
                            {
                                string minecraftVersion = GetModpackMinecraftVersion(serverDirectory);
                                if (!string.IsNullOrWhiteSpace(minecraftVersion)
                                    && !version.StartsWith(minecraftVersion + "-", StringComparison.Ordinal))
                                    version = minecraftVersion + "-" + version;
                            }
                            return Tuple.Create(kind, version);
                        }
                    }
                }
            }

            foreach (string argsFile in Directory.GetFiles(serverDirectory, "unix_args.txt", SearchOption.AllDirectories))
            {
                string relativePath = GetRelativePath(serverDirectory, argsFile).Replace('\\', '/');
                Match argsVersion = Regex.Match(relativePath, @"^libraries/net/(?<loader>neoforged|minecraftforge)/(?<version>[^/]+)/unix_args\.txt$", RegexOptions.IgnoreCase);
                if (argsVersion.Success)
                    return Tuple.Create(argsVersion.Groups["loader"].Value.Equals("neoforged", StringComparison.OrdinalIgnoreCase) ? "neoforge" : "forge", argsVersion.Groups["version"].Value);
            }

            string[] scripts = Directory.GetFiles(serverDirectory, "*.sh", SearchOption.AllDirectories);
            foreach (string script in scripts)
            {
                Match version = Regex.Match(File.ReadAllText(script), @"(?im)^\s*NEOFORGE_VERSION\s*=\s*['""]?(?<version>[0-9][A-Za-z0-9._+-]*)");
                if (version.Success)
                    return Tuple.Create("neoforge", version.Groups["version"].Value);
            }
            foreach (string script in scripts)
            {
                Match version = Regex.Match(File.ReadAllText(script), @"(?im)^\s*FORGE_VERSION\s*=\s*['""]?(?<version>[0-9][A-Za-z0-9._+-]*)");
                if (version.Success)
                    return Tuple.Create("forge", version.Groups["version"].Value);
            }
            foreach (string installer in Directory.GetFiles(serverDirectory, "*.jar", SearchOption.AllDirectories))
            {
                string name = Path.GetFileName(installer);
                Match neoforge = Regex.Match(name, @"^neoforge-(?<version>[0-9][A-Za-z0-9._+-]*)-installer\.jar$", RegexOptions.IgnoreCase);
                if (neoforge.Success)
                    return Tuple.Create("neoforge", neoforge.Groups["version"].Value);
            }
            foreach (string installer in Directory.GetFiles(serverDirectory, "*.jar", SearchOption.AllDirectories))
            {
                string name = Path.GetFileName(installer);
                Match forge = Regex.Match(name, @"^forge-(?<version>[0-9]+\.[0-9]+(?:\.[0-9]+)?-[A-Za-z0-9._+-]+)-installer\.jar$", RegexOptions.IgnoreCase);
                if (forge.Success)
                    return Tuple.Create("forge", forge.Groups["version"].Value);
            }

            foreach (string script in scripts)
            {
                Match loaderJar = Regex.Match(File.ReadAllText(script), @"(?i)(?<loader>neoforge|forge)-(?<version>[0-9]+\.[0-9]+(?:\.[0-9]+)?-[A-Za-z0-9._+-]+)\.jar");
                if (loaderJar.Success)
                    return Tuple.Create(loaderJar.Groups["loader"].Value.ToLowerInvariant(), loaderJar.Groups["version"].Value);
            }

            return Tuple.Create<string, string>(null, null);
        }

        private async Task<ModpackRuntimeResolution> ResolveModpackRuntimeAsync(string serverDirectory, string declaredMinecraftVersion,
            string declaredLoaderKind, string declaredLoaderVersion, int conflictRepairAttempt = 0,
            HashSet<string> verifiedMinecraftCompatibilityOverrides = null, bool skipMissingDependencyDownloads = false)
        {
            if (conflictRepairAttempt > 4)
                throw new InvalidDataException(ProjetInfo.AppLanguage.Text("Automatic mod compatibility repair exceeded four attempts. Check the listed mod warnings and update the modpack manually.", "La réparation automatique de la compatibilité des mods a dépassé quatre tentatives. Vérifiez les avertissements concernant les mods et mettez à jour le modpack manuellement."));

            var minecraftOverrides = verifiedMinecraftCompatibilityOverrides ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            ModpackRuntimeRequirements requirements = ReadModpackRuntimeRequirements(serverDirectory, declaredLoaderKind, declaredMinecraftVersion);
            // Les exceptions déjà vérifiées ne doivent pas recréer le même conflit lors d'une nouvelle tentative.
            requirements.MinecraftRequirements.RemoveAll(item => minecraftOverrides.Contains(item.ModFile));
            var forgeModFiles = new HashSet<string>(requirements.ForgeRequirements.Select(item => item.ModFile), StringComparer.OrdinalIgnoreCase);
            var neoForgeModFiles = new HashSet<string>(requirements.NeoForgeRequirements.Select(item => item.ModFile), StringComparer.OrdinalIgnoreCase);
            List<string> forgeOnlyMods = forgeModFiles.Except(neoForgeModFiles, StringComparer.OrdinalIgnoreCase).ToList();
            List<string> neoForgeOnlyMods = neoForgeModFiles.Except(forgeModFiles, StringComparer.OrdinalIgnoreCase).ToList();
            string loaderKind = requirements.DetectedLoaderKind;
            if (string.IsNullOrWhiteSpace(loaderKind))
                loaderKind = neoForgeOnlyMods.Count > forgeOnlyMods.Count ? "neoforge"
                    : forgeOnlyMods.Count > neoForgeOnlyMods.Count ? "forge" : null;
            List<string> foreignLoaderMods = string.Equals(loaderKind, "neoforge", StringComparison.OrdinalIgnoreCase)
                ? forgeOnlyMods : string.Equals(loaderKind, "forge", StringComparison.OrdinalIgnoreCase) ? neoForgeOnlyMods : new List<string>();
            List<ModpackVersionRequirement> foreignLoaderRequirements = foreignLoaderMods.Select(file => new ModpackVersionRequirement
            {
                ModFile = file,
                VersionRange = "incompatible loader"
            }).ToList();
            AppendWorkflowMessage(string.Format(ProjetInfo.AppLanguage.Text("Inspected {0} mod JAR(s): {1} Forge metadata file(s), {2} NeoForge metadata file(s); selected {3} metadata.", "{0} JAR de mod inspecté(s) : {1} fichier(s) de métadonnées Forge, {2} NeoForge ; métadonnées {3} sélectionnées."), requirements.ModCount, requirements.ForgeMetadataCount, requirements.NeoForgeMetadataCount, requirements.DetectedLoaderKind));
            List<ModpackVersionRequirement> loaderRequirements = loaderKind == "neoforge"
                ? requirements.NeoForgeRequirements
                : loaderKind == "forge" ? requirements.ForgeRequirements : new List<ModpackVersionRequirement>();
            bool resolveOfficialLoader = !string.IsNullOrWhiteSpace(loaderKind);

            List<string> minecraftCandidates = new List<string>();
            List<string> officialVersions = null;
            bool declaredMinecraftSatisfiesRequirements = requirements.MinecraftRequirements.All(item =>
                IsVersionWithinRange(declaredMinecraftVersion, item.VersionRange));
            if (declaredMinecraftSatisfiesRequirements)
                minecraftCandidates.Add(declaredMinecraftVersion);
            if (!declaredMinecraftSatisfiesRequirements || requirements.MinecraftRequirements.Count > 0)
            {
                officialVersions = await LoadOfficialReleaseVersionsAsync();
                minecraftCandidates.AddRange(officialVersions
                    .Where(candidate => requirements.MinecraftRequirements.All(item => IsVersionWithinRange(candidate, item.VersionRange)))
                    .OrderByDescending(candidate => Version.Parse(candidate)));
            }

            minecraftCandidates = minecraftCandidates
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(candidate => Version.Parse(candidate))
                .ToList();
            if (minecraftCandidates.Count == 0)
            {
                if (officialVersions == null)
                    officialVersions = await LoadOfficialReleaseVersionsAsync();
                var bestCandidate = officialVersions
                    .Select(candidate => new
                    {
                        Version = candidate,
                        MatchingRequirements = requirements.MinecraftRequirements.Count(item => IsVersionWithinRange(candidate, item.VersionRange)),
                        RejectedRequirements = requirements.MinecraftRequirements.Where(item => !IsVersionWithinRange(candidate, item.VersionRange)).ToList(),
                        MatchesDeclaredVersion = string.Equals(candidate, declaredMinecraftVersion, StringComparison.OrdinalIgnoreCase)
                    })
                    .OrderByDescending(candidate => candidate.MatchingRequirements)
                    .ThenByDescending(candidate => candidate.MatchesDeclaredVersion)
                    .ThenByDescending(candidate => Version.Parse(candidate.Version))
                    .FirstOrDefault();
                if (bestCandidate != null)
                {
                    string candidateLoader = null;
                    List<ModpackVersionRequirement> rejectedLoaderRequirements = new List<ModpackVersionRequirement>();
                    if (resolveOfficialLoader)
                    {
                        List<string> officialLoaderVersions = await LoadOfficialLoaderVersionsAsync(loaderKind);
                        candidateLoader = SelectOfficialLoaderVersion(loaderKind, bestCandidate.Version, loaderRequirements, officialLoaderVersions);
                        if (candidateLoader == null)
                        {
                            candidateLoader = SelectBestOfficialLoaderVersion(loaderKind, bestCandidate.Version, loaderRequirements, officialLoaderVersions);
                            rejectedLoaderRequirements = loaderRequirements.Where(item => !IsVersionWithinRange(
                                GetLoaderVersionForComparison(loaderKind, candidateLoader), item.VersionRange)).ToList();
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(candidateLoader))
                    {
                        ModpackConflictRepairResult repair = await RepairConflictingModsAsync(serverDirectory,
                            bestCandidate.RejectedRequirements.Concat(rejectedLoaderRequirements).Concat(foreignLoaderRequirements).ToList(),
                            bestCandidate.RejectedRequirements.Select(item => item.ModFile).ToList(),
                            bestCandidate.Version, loaderKind, candidateLoader);
                        if (repair.Changed)
                        {
                            minecraftOverrides.UnionWith(repair.VerifiedMinecraftCompatibilityOverrides);
                            return await ResolveModpackRuntimeAsync(serverDirectory, declaredMinecraftVersion,
                                loaderKind, candidateLoader, conflictRepairAttempt + 1, minecraftOverrides, skipMissingDependencyDownloads);
                        }
                    }

                    string candidateDescription = ProjetInfo.AppLanguage.Text(" Best matching official candidate: Minecraft ", " Meilleur candidat officiel : Minecraft ") + bestCandidate.Version
                        + (candidateLoader == null ? string.Empty : ProjetInfo.AppLanguage.Text(" with ", " avec ") + loaderKind + " " + candidateLoader)
                        + ProjetInfo.AppLanguage.Text(". Mods rejecting this runtime: ", ". Mods refusant cet environnement : ") + FormatModRequirements(bestCandidate.RejectedRequirements.Concat(rejectedLoaderRequirements)) + ".";
                    throw new InvalidDataException(ProjetInfo.AppLanguage.Text("No official Minecraft release satisfies every mandatory server-mod requirement.", "Aucune version officielle de Minecraft ne satisfait toutes les exigences obligatoires des mods serveur.") + candidateDescription);
                }
                throw new InvalidDataException(ProjetInfo.AppLanguage.Text("No official Minecraft release could be found for the modpack.", "Aucune version officielle de Minecraft trouvée pour le modpack."));
            }

            string minecraftVersion = null;
            string loaderVersion = declaredLoaderVersion;
            if (resolveOfficialLoader)
            {
                List<string> officialLoaderVersions = await LoadOfficialLoaderVersionsAsync(loaderKind);
                string repairMinecraftVersion = null;
                string repairLoaderVersion = null;
                List<ModpackVersionRequirement> repairLoaderRequirements = new List<ModpackVersionRequirement>();
                foreach (string candidateMinecraft in minecraftCandidates)
                {
                    string candidateLoader = SelectOfficialLoaderVersion(loaderKind, candidateMinecraft, loaderRequirements, officialLoaderVersions);
                    if (candidateLoader != null)
                    {
                        minecraftVersion = candidateMinecraft;
                        loaderVersion = candidateLoader;
                        break;
                    }

                    string bestCandidateLoader = SelectBestOfficialLoaderVersion(loaderKind, candidateMinecraft, loaderRequirements, officialLoaderVersions);
                    if (repairLoaderVersion == null && bestCandidateLoader != null)
                    {
                        repairMinecraftVersion = candidateMinecraft;
                        repairLoaderVersion = bestCandidateLoader;
                        repairLoaderRequirements = loaderRequirements
                            .Where(item => !IsVersionWithinRange(GetLoaderVersionForComparison(loaderKind, bestCandidateLoader), item.VersionRange)).ToList();
                    }
                }

                if (minecraftVersion == null && repairLoaderVersion != null)
                {
                    ModpackConflictRepairResult repair = await RepairConflictingModsAsync(serverDirectory,
                        repairLoaderRequirements.Concat(foreignLoaderRequirements).ToList(), new List<string>(),
                        repairMinecraftVersion, loaderKind, repairLoaderVersion);
                    if (repair.Changed)
                    {
                        minecraftOverrides.UnionWith(repair.VerifiedMinecraftCompatibilityOverrides);
                        return await ResolveModpackRuntimeAsync(serverDirectory, declaredMinecraftVersion,
                            loaderKind, repairLoaderVersion, conflictRepairAttempt + 1, minecraftOverrides, skipMissingDependencyDownloads);
                    }
                }

                if (minecraftVersion == null)
                    throw new InvalidDataException(ProjetInfo.AppLanguage.Text("No official Minecraft + ", "Aucune combinaison officielle Minecraft + ") + loaderKind + ProjetInfo.AppLanguage.Text(" version pair satisfies all mandatory server-mod requirements. Minecraft requirements: ", " ne satisfait toutes les exigences obligatoires des mods serveur. Exigences Minecraft : ")
                        + FormatModRequirements(requirements.MinecraftRequirements) + ProjetInfo.AppLanguage.Text(". Loader requirements: ", ". Exigences du chargeur : ") + FormatModRequirements(loaderRequirements));
            }
            else
            {
                minecraftVersion = minecraftCandidates[0];
            }

            if (foreignLoaderRequirements.Count > 0)
            {
                ModpackConflictRepairResult repair = await RepairConflictingModsAsync(serverDirectory, foreignLoaderRequirements,
                    new List<string>(), minecraftVersion, loaderKind, loaderVersion);
                if (repair.Changed)
                {
                    minecraftOverrides.UnionWith(repair.VerifiedMinecraftCompatibilityOverrides);
                    return await ResolveModpackRuntimeAsync(serverDirectory, declaredMinecraftVersion,
                        loaderKind, loaderVersion, conflictRepairAttempt + 1, minecraftOverrides, skipMissingDependencyDownloads);
                }
            }

            if (await InstallMissingRequiredModDependenciesAsync(serverDirectory, minecraftVersion, loaderKind, loaderVersion,
                skipMissingDependencyDownloads))
                return await ResolveModpackRuntimeAsync(serverDirectory, declaredMinecraftVersion,
                    loaderKind, loaderVersion, conflictRepairAttempt + 1, minecraftOverrides, skipMissingDependencyDownloads);

            return new ModpackRuntimeResolution { MinecraftVersion = minecraftVersion, LoaderKind = loaderKind, LoaderVersion = loaderVersion };
        }

        private async Task<ModpackConflictRepairResult> RepairConflictingModsAsync(string serverDirectory,
            List<ModpackVersionRequirement> conflictingRequirements, List<string> minecraftConflictFiles,
            string minecraftVersion, string loaderKind, string loaderVersion)
        {
            var result = new ModpackConflictRepairResult();
            List<string> conflictingFiles = conflictingRequirements.Select(item => item.ModFile)
                .Where(file => !string.IsNullOrWhiteSpace(file)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (conflictingFiles.Count == 0)
                return result;

            string[] modFiles = Directory.GetDirectories(serverDirectory, "mods", SearchOption.AllDirectories)
                .SelectMany(directory => Directory.GetFiles(directory, "*.jar", SearchOption.AllDirectories))
                .ToArray();
            foreach (string conflictingFile in conflictingFiles)
            {
                List<string> matchingPaths = modFiles.Where(path => string.Equals(Path.GetFileName(path), conflictingFile, StringComparison.OrdinalIgnoreCase)).ToList();
                if (matchingPaths.Count > 1)
                    throw new InvalidDataException(ProjetInfo.AppLanguage.Text("Cannot safely repair conflicting mod ", "Impossible de réparer en sécurité le mod incompatible ") + conflictingFile + ProjetInfo.AppLanguage.Text(" because multiple server JARs have the same file name.", " car plusieurs JAR serveur portent le même nom."));
                string modPath = matchingPaths.FirstOrDefault();
                if (modPath == null)
                    continue;

                string updatedVersion = await TryUpdateConflictingModAsync(modPath, minecraftVersion, loaderKind, loaderVersion);
                if (!string.IsNullOrWhiteSpace(updatedVersion))
                {
                    AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("Updated conflicting mod ", "Mod incompatible mis à jour : ") + conflictingFile + ProjetInfo.AppLanguage.Text(" to official release ", " vers la version officielle ") + updatedVersion + ".");
                    result.Changed = true;
                    if (minecraftConflictFiles.Contains(conflictingFile, StringComparer.OrdinalIgnoreCase))
                        result.VerifiedMinecraftCompatibilityOverrides.Add(conflictingFile);
                }
                else
                {
                    result.ModsToRemove.Add(modPath);
                }
            }

            if (result.ModsToRemove.Count > 0)
            {
                string warning = "WARNING: These server mods conflict with Minecraft " + minecraftVersion + " / " + loaderKind + " " + loaderVersion
                    + " and no verified compatible Modrinth update was found:\r\n\r\n"
                    + string.Join("\r\n", result.ModsToRemove.Select(Path.GetFileName))
                    + "\r\n\r\nRemoving them may disable features or cause dependent mods to fail. Remove these files and continue?";
                AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("WARNING: no compatible official update was found for ", "ATTENTION : aucune mise à jour officielle compatible trouvée pour ")
                    + string.Join(", ", result.ModsToRemove.Select(Path.GetFileName)) + ProjetInfo.AppLanguage.Text(". Asking before removing conflicting server mods.", ". Confirmation demandée avant suppression des mods serveur incompatibles."));
                string displayedWarning = ProjetInfo.AppLanguage.Text(warning,
                    "ATTENTION : ces mods serveur sont incompatibles avec Minecraft " + minecraftVersion + " / " + loaderKind + " " + loaderVersion
                    + " et aucune mise à jour Modrinth compatible vérifiée n’a été trouvée :\r\n\r\n"
                    + string.Join("\r\n", result.ModsToRemove.Select(Path.GetFileName))
                    + "\r\n\r\nLes supprimer peut désactiver des fonctions ou provoquer l’échec des mods dépendants. Supprimer ces fichiers et continuer ?");
                if (MessageBox.Show(this, displayedWarning, ProjetInfo.AppLanguage.Text("Conflicting server mods", "Mods serveur incompatibles"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                    throw new InvalidOperationException(ProjetInfo.AppLanguage.Text("Installation cancelled because conflicting mods were not removed.", "Installation annulée car les mods incompatibles n’ont pas été supprimés."));

                foreach (string modPath in result.ModsToRemove)
                {
                    File.Delete(modPath);
                    AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("WARNING: removed incompatible server mod ", "ATTENTION : mod serveur incompatible supprimé après confirmation : ") + Path.GetFileName(modPath) + ProjetInfo.AppLanguage.Text(" after confirmation.", "."));
                    result.Changed = true;
                }
            }

            return result;
        }

        private async Task<string> TryUpdateConflictingModAsync(string modPath, string minecraftVersion, string loaderKind, string loaderVersion)
        {
            if (string.IsNullOrWhiteSpace(loaderKind))
                return null;

            string currentHash = ComputeFileHash<SHA1>(modPath).ToLowerInvariant();
            ModrinthVersion currentVersion = await TryReadModrinthJsonAsync<ModrinthVersion>(
                "https://api.modrinth.com/v2/version_file/" + Uri.EscapeDataString(currentHash) + "?algorithm=sha1");
            if (currentVersion == null || !Regex.IsMatch(currentVersion.ProjectId ?? string.Empty, "^[A-Za-z0-9]{8}$"))
                return null;

            ModrinthProject project = await TryReadModrinthJsonAsync<ModrinthProject>(
                "https://api.modrinth.com/v2/project/" + Uri.EscapeDataString(currentVersion.ProjectId));
            if (project == null || string.Equals(project.ServerSide, "unsupported", StringComparison.OrdinalIgnoreCase))
                return null;

            string gameVersions = Uri.EscapeDataString("[\"" + minecraftVersion + "\"]");
            string loaders = Uri.EscapeDataString("[\"" + loaderKind + "\"]");
            List<ModrinthVersion> compatibleVersions = await ReadModrinthJsonAsync<List<ModrinthVersion>>(
                "https://api.modrinth.com/v2/project/" + Uri.EscapeDataString(currentVersion.ProjectId)
                    + "/version?game_versions=" + gameVersions + "&loaders=" + loaders);
            ModrinthVersion replacement = (compatibleVersions ?? new List<ModrinthVersion>())
                .FirstOrDefault(version => string.Equals(version.VersionType, "release", StringComparison.OrdinalIgnoreCase)
                    && version.GameVersions != null && version.GameVersions.Contains(minecraftVersion, StringComparer.OrdinalIgnoreCase)
                    && version.Loaders != null && version.Loaders.Contains(loaderKind, StringComparer.OrdinalIgnoreCase));
            ModrinthFile replacementFile = replacement == null || replacement.Files == null ? null
                : replacement.Files.FirstOrDefault(file => file.Primary && string.Equals(Path.GetExtension(file.FileName), ".jar", StringComparison.OrdinalIgnoreCase))
                    ?? replacement.Files.FirstOrDefault(file => string.Equals(Path.GetExtension(file.FileName), ".jar", StringComparison.OrdinalIgnoreCase));
            if (replacementFile == null || replacementFile.Size <= 0 || replacementFile.Hashes == null
                || string.IsNullOrWhiteSpace(replacementFile.Hashes.Sha1) || string.IsNullOrWhiteSpace(replacementFile.Url))
                return null;

            string modId = ReadModIdFromJar(modPath, loaderKind);
            string temporaryPath = Path.Combine(Path.GetDirectoryName(modPath), ".mod-update-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                await DownloadFileAsync(replacementFile.Url, temporaryPath, replacementFile.Size);
                VerifyDownloadedFile(temporaryPath, replacementFile.Hashes);
                string replacementModId = ReadModIdFromJar(temporaryPath, loaderKind);
                if (string.IsNullOrWhiteSpace(modId) || !string.Equals(modId, replacementModId, StringComparison.OrdinalIgnoreCase)
                    || !IsModLoaderCompatible(temporaryPath, loaderKind, loaderVersion))
                    return null;

                File.Replace(temporaryPath, modPath, null);
                return replacement.VersionNumber;
            }
            finally
            {
                if (File.Exists(temporaryPath))
                    File.Delete(temporaryPath);
            }
        }

        private static string ReadModIdFromJar(string modFile, string loaderKind)
        {
            string metadataPath = string.Equals(loaderKind, "neoforge", StringComparison.OrdinalIgnoreCase)
                ? "META-INF/neoforge.mods.toml" : "META-INF/mods.toml";
            using (ZipArchive archive = ZipFile.OpenRead(modFile))
            {
                ZipArchiveEntry metadata = archive.GetEntry(metadataPath);
                if (metadata == null)
                {
                    string fallbackMetadataPath = string.Equals(loaderKind, "neoforge", StringComparison.OrdinalIgnoreCase)
                        ? "META-INF/mods.toml" : "META-INF/neoforge.mods.toml";
                    metadata = archive.GetEntry(fallbackMetadataPath);
                }
                if (metadata == null || metadata.Length > 1024 * 1024)
                    return null;
                string contents;
                using (Stream stream = metadata.Open())
                using (var reader = new StreamReader(stream))
                    contents = reader.ReadToEnd();
                Match modBlock = Regex.Match(contents, @"(?ms)^\s*\[\[mods\]\]\s*(?<body>.*?)(?=^\s*\[\[|\z)");
                Match modId = modBlock.Success ? Regex.Match(modBlock.Groups["body"].Value,
                    @"(?m)^\s*modId\s*=\s*[""'](?<id>[^""']+)[""']") : Match.Empty;
                return modId.Success ? modId.Groups["id"].Value : null;
            }
        }

        private static bool IsModLoaderCompatible(string modFile, string loaderKind, string loaderVersion)
        {
            string metadataPath = string.Equals(loaderKind, "neoforge", StringComparison.OrdinalIgnoreCase)
                ? "META-INF/neoforge.mods.toml" : "META-INF/mods.toml";
            using (ZipArchive archive = ZipFile.OpenRead(modFile))
            {
                ZipArchiveEntry metadata = archive.GetEntry(metadataPath);
                if (metadata == null || metadata.Length > 1024 * 1024)
                    return false;
                string contents;
                using (Stream stream = metadata.Open())
                using (var reader = new StreamReader(stream))
                    contents = reader.ReadToEnd();
                MatchCollection blocks = Regex.Matches(contents,
                    @"(?ms)^\s*\[\[dependencies\.[^\]]+\]\]\s*(?<body>.*?)(?=^\s*\[\[|\z)");
                foreach (Match block in blocks)
                {
                    string body = block.Groups["body"].Value;
                    Match id = Regex.Match(body, @"(?m)^\s*modId\s*=\s*[""'](?<id>[^""']+)[""']");
                    Match range = Regex.Match(body, @"(?m)^\s*versionRange\s*=\s*[""'](?<range>[^""']+)[""']");
                    if (!id.Success || !range.Success || !string.Equals(id.Groups["id"].Value, loaderKind, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (!IsModDependencyRequiredOnServer(body))
                        continue;
                    string versionRange = NormalizeLoaderVersionRange(range.Groups["range"].Value.Trim());
                    if (!IsVersionWithinRange(GetLoaderVersionForComparison(loaderKind, loaderVersion), versionRange))
                        return false;
                }
                return true;
            }
        }

        private static string SelectBestOfficialLoaderVersion(string loaderKind, string minecraftVersion,
            List<ModpackVersionRequirement> requirements, IEnumerable<string> officialVersions)
        {
            string forgePrefix = minecraftVersion + "-";
            string neoForgePrefix = GetNeoForgeMinecraftPrefix(minecraftVersion);
            if (string.Equals(loaderKind, "neoforge", StringComparison.OrdinalIgnoreCase) && neoForgePrefix == null)
                return null;
            return officialVersions
                .Where(version => string.Equals(loaderKind, "forge", StringComparison.OrdinalIgnoreCase)
                    ? version.StartsWith(forgePrefix, StringComparison.OrdinalIgnoreCase)
                    : version.StartsWith(neoForgePrefix, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(version => requirements.Count(item => IsVersionWithinRange(
                    GetLoaderVersionForComparison(loaderKind, version), item.VersionRange)))
                .ThenByDescending(version => GetLoaderVersionForComparison(loaderKind, version), Comparer<string>.Create(CompareModVersions))
                .FirstOrDefault();
        }

        private async Task<T> TryReadModrinthJsonAsync<T>(string uri)
        {
            using (HttpResponseMessage response = await ModrinthClient.GetAsync(uri))
            {
                if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                    return default(T);
                response.EnsureSuccessStatusCode();
                using (Stream stream = await response.Content.ReadAsStreamAsync())
                    return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(stream);
            }
        }

        private async Task<bool> InstallMissingRequiredModDependenciesAsync(string serverDirectory, string minecraftVersion,
            string loaderKind, string loaderVersion, bool skipDependencyDownloads)
        {
            if (skipDependencyDownloads)
            {
                AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("Skipped required-mod dependency scanning and downloads for this modpack, as requested.", "Analyse et téléchargement des dépendances de mods requis ignorés pour ce modpack, comme demandé."));
                return false;
            }

            bool installedAnyDependency = false;
            string modsDirectory = Path.Combine(serverDirectory, "mods");
            Directory.CreateDirectory(modsDirectory);
            for (int pass = 0; pass < 16; pass++)
            {
                ModpackRuntimeRequirements requirements = ReadModpackRuntimeRequirements(serverDirectory, loaderKind, minecraftVersion);
                List<ModpackModDependency> unspecifiedVersionDependencies = requirements.RequiredModDependencies
                    .Where(dependency => IsUnspecifiedModVersionRange(dependency.VersionRange))
                    .ToList();
                if (pass == 0 && unspecifiedVersionDependencies.Count > 0)
                    AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("WARNING: Some mods declare required dependencies with a placeholder version range (TODO). Their dependency will still be installed and checked for Minecraft/loader compatibility, but the mod's metadata does not specify an exact dependency version: ", "ATTENTION : certains mods déclarent des dépendances requises avec une plage de versions provisoire (TODO). Elles seront installées et leur compatibilité Minecraft/chargeur sera vérifiée, mais les métadonnées ne précisent pas de version exacte : ")
                        + string.Join("; ", unspecifiedVersionDependencies.Select(dependency => dependency.ModId + ProjetInfo.AppLanguage.Text(" required by ", " requis par ") + dependency.ModFile).Distinct(StringComparer.OrdinalIgnoreCase)) + ".");

                var installedVersions = requirements.ModDescriptors
                    .GroupBy(descriptor => descriptor.ModId, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(group => group.Key, group => group.Select(descriptor => NormalizeModDependencyVersion(descriptor.Version, minecraftVersion)).ToList(), StringComparer.OrdinalIgnoreCase);
                List<IGrouping<string, ModpackModDependency>> unresolved = requirements.RequiredModDependencies
                    .GroupBy(dependency => dependency.ModId, StringComparer.OrdinalIgnoreCase)
                    .Where(group => !installedVersions.TryGetValue(group.Key, out List<string> versions)
                        || !versions.Any(version => group.All(dependency => IsVersionWithinRange(version, dependency.VersionRange))))
                    .ToList();
                if (unresolved.Count == 0)
                    return installedAnyDependency;

                IGrouping<string, ModpackModDependency> missing = unresolved[0];
                if (installedVersions.ContainsKey(missing.Key))
                {
                    string conflict = "Installed server mod(s) do not satisfy the required " + missing.Key + " version range(s): "
                        + string.Join("; ", missing.Select(dependency => dependency.ModFile + " requires [" + dependency.VersionRange + "]"))
                        + ". Update the conflicting dependency manually before starting this server.";
                    string displayedConflict = ProjetInfo.AppLanguage.Text(conflict,
                        "Les mods serveur installés ne satisfont pas les plages de versions requises pour " + missing.Key + " : "
                        + string.Join("; ", missing.Select(dependency => dependency.ModFile + " requiert [" + dependency.VersionRange + "]"))
                        + ". Mettez à jour manuellement la dépendance incompatible avant de démarrer le serveur.");
                    AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("WARNING: ", "ATTENTION : ") + displayedConflict);
                    MessageBox.Show(this, displayedConflict, ProjetInfo.AppLanguage.Text("Conflicting mod dependency", "Dépendance de mod incompatible"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    throw new InvalidDataException(displayedConflict);
                }

                string installedVersion = await DownloadRequiredModDependencyAsync(missing.Key,
                    missing.Select(dependency => dependency.VersionRange).ToList(), minecraftVersion, loaderKind, loaderVersion, modsDirectory);
                if (installedVersion == null)
                {
                    string warning = "Required server mod " + missing.Key + " is missing (required by "
                        + string.Join(", ", missing.Select(dependency => dependency.ModFile).Distinct(StringComparer.OrdinalIgnoreCase))
                        + ") and no compatible CurseForge or Modrinth file could be verified. The server would fail to start without it.";
                    string displayedWarning = ProjetInfo.AppLanguage.Text(warning,
                        "Le mod serveur requis " + missing.Key + " est absent (requis par "
                        + string.Join(", ", missing.Select(dependency => dependency.ModFile).Distinct(StringComparer.OrdinalIgnoreCase))
                        + ") et aucun fichier compatible CurseForge ou Modrinth n’a pu être vérifié. Le serveur ne démarrera pas sans ce mod.");
                    AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("WARNING: ", "ATTENTION : ") + displayedWarning);
                    MessageBox.Show(this, displayedWarning, ProjetInfo.AppLanguage.Text("Missing required mod", "Mod requis manquant"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    throw new InvalidDataException(displayedWarning);
                }

                AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("Installed missing required server dependency ", "Dépendance serveur requise manquante installée : ") + missing.Key + " " + installedVersion + ProjetInfo.AppLanguage.Text(" from a verified official mod platform.", " depuis une plateforme officielle de mods vérifiée."));
                installedAnyDependency = true;
            }

            throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The modpack has more than 16 levels of missing mandatory dependencies; automatic dependency installation stopped for safety.", "Le modpack comporte plus de 16 niveaux de dépendances obligatoires manquantes ; leur installation automatique a été arrêtée par sécurité."));
        }

        private async Task<string> DownloadRequiredModDependencyAsync(string modId, List<string> requiredVersionRanges,
            string minecraftVersion, string loaderKind, string loaderVersion, string modsDirectory)
        {
            if (string.IsNullOrWhiteSpace(loaderKind))
                return null;

            if (!string.IsNullOrWhiteSpace(curseForgeApiKey))
            {
                try
                {
                    string curseForgeVersion = await DownloadRequiredModDependencyFromCurseForgeAsync(
                        modId, requiredVersionRanges, minecraftVersion, loaderKind, loaderVersion, modsDirectory);
                    if (curseForgeVersion != null)
                        return curseForgeVersion;
                }
                catch (HttpRequestException ex) when (ex.Message.IndexOf("HTTP 403", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("CurseForge denied dependency lookup with HTTP 403. Continuing the verified lookup on Modrinth; check the CurseForge API key if dependencies should be sourced there.", "CurseForge a refusé la recherche de dépendance avec HTTP 403. Recherche vérifiée poursuivie sur Modrinth ; vérifiez la clé API CurseForge si les dépendances doivent provenir de cette plateforme."));
                }
            }

            string searchTerm = Regex.Replace(modId, "[^A-Za-z0-9]", string.Empty).ToLowerInvariant();
            if (searchTerm.Length < 2)
                return null;
            string facets = Uri.EscapeDataString("[[\"project_type:mod\"]]");
            ModrinthSearchResponse search = await ReadModrinthJsonAsync<ModrinthSearchResponse>(
                "https://api.modrinth.com/v2/search?query=" + Uri.EscapeDataString(searchTerm) + "&facets=" + facets + "&limit=20");
            foreach (ModrinthProject project in search.Hits ?? new List<ModrinthProject>())
            {
                if (string.IsNullOrWhiteSpace(project.ProjectId) || string.Equals(project.ServerSide, "unsupported", StringComparison.OrdinalIgnoreCase))
                    continue;

                string gameVersions = Uri.EscapeDataString("[\"" + minecraftVersion + "\"]");
                string loaders = Uri.EscapeDataString("[\"" + loaderKind + "\"]");
                List<ModrinthVersion> versions = await ReadModrinthJsonAsync<List<ModrinthVersion>>(
                    "https://api.modrinth.com/v2/project/" + Uri.EscapeDataString(project.ProjectId)
                        + "/version?game_versions=" + gameVersions + "&loaders=" + loaders);
                foreach (ModrinthVersion version in versions ?? new List<ModrinthVersion>())
                {
                    if (version.GameVersions == null || !version.GameVersions.Contains(minecraftVersion, StringComparer.OrdinalIgnoreCase)
                        || version.Loaders == null || !version.Loaders.Contains(loaderKind, StringComparer.OrdinalIgnoreCase))
                        continue;
                    ModrinthFile file = version.Files == null ? null
                        : version.Files.FirstOrDefault(candidate => candidate.Primary && string.Equals(Path.GetExtension(candidate.FileName), ".jar", StringComparison.OrdinalIgnoreCase))
                            ?? version.Files.FirstOrDefault(candidate => string.Equals(Path.GetExtension(candidate.FileName), ".jar", StringComparison.OrdinalIgnoreCase));
                    if (file == null || file.Size <= 0 || file.Hashes == null
                        || (string.IsNullOrWhiteSpace(file.Hashes.Sha1) && string.IsNullOrWhiteSpace(file.Hashes.Sha512))
                        || string.IsNullOrWhiteSpace(file.Url))
                        continue;
                    string fileName = Path.GetFileName(file.FileName ?? string.Empty);
                    if (string.IsNullOrWhiteSpace(fileName) || !string.Equals(fileName, file.FileName, StringComparison.Ordinal))
                        continue;

                    string destination = Path.Combine(modsDirectory, fileName);
                    if (File.Exists(destination))
                        continue;
                    string temporaryPath = Path.Combine(modsDirectory, ".dependency-" + Guid.NewGuid().ToString("N") + ".tmp");
                    try
                    {
                        await DownloadFileAsync(file.Url, temporaryPath, file.Size);
                        VerifyDownloadedFile(temporaryPath, file.Hashes);
                        List<ModpackModDescriptor> descriptors = ReadModDescriptorsFromJar(temporaryPath, loaderKind);
                        ModpackModDescriptor installedMod = descriptors.FirstOrDefault(descriptor =>
                            string.Equals(descriptor.ModId, modId, StringComparison.OrdinalIgnoreCase)
                            && requiredVersionRanges.All(range => IsVersionWithinRange(
                                NormalizeModDependencyVersion(descriptor.Version, minecraftVersion), range)));
                        if (installedMod == null || descriptors.Any(descriptor => !IsModMetadataCompatible(
                            temporaryPath, descriptor.ModId, minecraftVersion, loaderKind, loaderVersion)))
                            continue;

                        File.Move(temporaryPath, destination);
                        return installedMod.Version;
                    }
                    finally
                    {
                        if (File.Exists(temporaryPath))
                            File.Delete(temporaryPath);
                    }
                }
            }

            return null;
        }

        private async Task<string> DownloadRequiredModDependencyFromCurseForgeAsync(string modId, List<string> requiredVersionRanges,
            string minecraftVersion, string loaderKind, string loaderVersion, string modsDirectory)
        {
            string searchTerm = Regex.Replace(modId, "[^A-Za-z0-9]", string.Empty).ToLowerInvariant();
            if (searchTerm.Length < 2)
                return null;

            string searchUrl = "https://api.curseforge.com/v1/mods/search?gameId=432&classId=6&searchFilter="
                + Uri.EscapeDataString(searchTerm) + "&pageSize=20&index=0";
            CurseForgeResponse<List<CurseForgeMod>> search = await ReadCurseForgeJsonAsync<List<CurseForgeMod>>(searchUrl, curseForgeApiKey);
            IEnumerable<CurseForgeMod> projects = (search.Data ?? new List<CurseForgeMod>())
                .Where(project => project.Id > 0)
                .OrderByDescending(project => string.Equals(Regex.Replace(project.Slug ?? string.Empty, "[^A-Za-z0-9]", string.Empty), searchTerm, StringComparison.OrdinalIgnoreCase));
            int modLoaderType = string.Equals(loaderKind, "neoforge", StringComparison.OrdinalIgnoreCase) ? 6 : 1;

            foreach (CurseForgeMod project in projects)
            {
                string filesUrl = "https://api.curseforge.com/v1/mods/" + project.Id
                    + "/files?pageSize=50&index=0&gameVersion=" + Uri.EscapeDataString(minecraftVersion)
                    + "&modLoaderType=" + modLoaderType;
                CurseForgeResponse<List<CurseForgeFile>> filesResponse = await ReadCurseForgeJsonAsync<List<CurseForgeFile>>(filesUrl, curseForgeApiKey);
                foreach (CurseForgeFile file in filesResponse.Data ?? new List<CurseForgeFile>())
                {
                    if (string.IsNullOrWhiteSpace(file.DownloadUrl) && file.Id > 0)
                    {
                        CurseForgeResponse<string> download = await ReadCurseForgeJsonAsync<string>(
                            "https://api.curseforge.com/v1/mods/" + project.Id + "/files/" + file.Id + "/download-url", curseForgeApiKey);
                        file.DownloadUrl = download.Data;
                    }
                    if (file.FileLength <= 0 || file.Hashes == null
                        || !file.Hashes.Any(hash => (hash.Algorithm == 1 || hash.Algorithm == 2) && !string.IsNullOrWhiteSpace(hash.Value))
                        || string.IsNullOrWhiteSpace(file.DownloadUrl)
                        || !string.Equals(Path.GetExtension(file.FileName), ".jar", StringComparison.OrdinalIgnoreCase)
                        || !string.Equals(Path.GetFileName(file.FileName), file.FileName, StringComparison.Ordinal)
                        || file.GameVersions == null
                        || !file.GameVersions.Contains(minecraftVersion, StringComparer.OrdinalIgnoreCase))
                        continue;

                    string destination = Path.Combine(modsDirectory, file.FileName);
                    if (File.Exists(destination))
                        continue;
                    string temporaryPath = Path.Combine(modsDirectory, ".dependency-" + Guid.NewGuid().ToString("N") + ".tmp");
                    try
                    {
                        await DownloadFileAsync(file.DownloadUrl, temporaryPath, file.FileLength);
                        CurseForgeHash sha1 = file.Hashes.FirstOrDefault(hash => hash.Algorithm == 1 && !string.IsNullOrWhiteSpace(hash.Value));
                        CurseForgeHash md5 = file.Hashes.FirstOrDefault(hash => hash.Algorithm == 2 && !string.IsNullOrWhiteSpace(hash.Value));
                        if (sha1 != null && !string.Equals(ComputeFileHash<SHA1>(temporaryPath), sha1.Value, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException(ProjetInfo.AppLanguage.Text("CurseForge SHA-1 verification failed for ", "Échec de la vérification SHA-1 CurseForge pour ") + file.FileName + ".");
                        if (sha1 == null && !string.Equals(ComputeFileHash<MD5>(temporaryPath), md5.Value, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException(ProjetInfo.AppLanguage.Text("CurseForge MD5 verification failed for ", "Échec de la vérification MD5 CurseForge pour ") + file.FileName + ".");

                        List<ModpackModDescriptor> descriptors = ReadModDescriptorsFromJar(temporaryPath, loaderKind);
                        ModpackModDescriptor installedMod = descriptors.FirstOrDefault(descriptor =>
                            string.Equals(descriptor.ModId, modId, StringComparison.OrdinalIgnoreCase)
                            && requiredVersionRanges.All(range => IsVersionWithinRange(
                                NormalizeModDependencyVersion(descriptor.Version, minecraftVersion), range)));
                        if (installedMod == null || descriptors.Any(descriptor => !IsModMetadataCompatible(
                            temporaryPath, descriptor.ModId, minecraftVersion, loaderKind, loaderVersion)))
                            continue;

                        File.Move(temporaryPath, destination);
                        return installedMod.Version;
                    }
                    finally
                    {
                        if (File.Exists(temporaryPath))
                            File.Delete(temporaryPath);
                    }
                }
            }

            return null;
        }

        private static List<ModpackModDescriptor> ReadModDescriptorsFromJar(string modFile, string loaderKind)
        {
            var descriptors = new List<ModpackModDescriptor>();
            using (ZipArchive archive = ZipFile.OpenRead(modFile))
            {
                foreach (string contents in ReadModMetadataContents(archive, loaderKind, Path.GetFileName(modFile)))
                {
                    MatchCollection modBlocks = Regex.Matches(contents,
                        @"(?ms)^\s*\[\[mods\]\]\s*(?<body>.*?)(?=^\s*\[\[|\z)");
                    foreach (Match block in modBlocks)
                    {
                        Match id = Regex.Match(block.Groups["body"].Value, @"(?m)^\s*modId\s*=\s*[""'](?<id>[^""']+)[""']");
                        Match version = Regex.Match(block.Groups["body"].Value, @"(?m)^\s*version\s*=\s*[""'](?<version>[^""']+)[""']");
                        if (id.Success && version.Success)
                            descriptors.Add(new ModpackModDescriptor { ModFile = Path.GetFileName(modFile), ModId = id.Groups["id"].Value, Version = version.Groups["version"].Value });
                    }
                }
            }
            return descriptors;
        }

        internal static bool IsExtensionModCompatible(string modFile, string modId, string minecraftVersion, string loaderKind, string loaderVersion)
        {
            var descriptors = ReadModDescriptorsFromJar(modFile, loaderKind);
            return descriptors.Any(item => string.Equals(item.ModId, modId, StringComparison.OrdinalIgnoreCase))
                && IsModMetadataCompatible(modFile, modId, minecraftVersion, loaderKind, loaderVersion);
        }

        private static bool IsModMetadataCompatible(string modFile, string modId, string minecraftVersion, string loaderKind, string loaderVersion)
        {
            using (ZipArchive archive = ZipFile.OpenRead(modFile))
            {
                foreach (string contents in ReadModMetadataContents(archive, loaderKind, Path.GetFileName(modFile)))
                {
                    MatchCollection blocks = Regex.Matches(contents,
                        @"(?ms)^\s*\[\[dependencies\.[^\]]+\]\]\s*(?<body>.*?)(?=^\s*\[\[|\z)");
                    foreach (Match block in blocks)
                    {
                        string body = block.Groups["body"].Value;
                        Match dependencyId = Regex.Match(body, @"(?m)^\s*modId\s*=\s*[""'](?<id>[^""']+)[""']");
                        Match range = Regex.Match(body, @"(?m)^\s*versionRange\s*=\s*[""'](?<range>[^""']+)[""']");
                        if (!dependencyId.Success || !range.Success)
                            continue;
                        if (!IsModDependencyRequiredOnServer(body))
                            continue;
                        string requiredId = dependencyId.Groups["id"].Value;
                        string requiredRange = range.Groups["range"].Value.Trim();
                        string actualVersion = string.Equals(requiredId, "minecraft", StringComparison.OrdinalIgnoreCase) ? minecraftVersion
                            : string.Equals(requiredId, "forge", StringComparison.OrdinalIgnoreCase) || string.Equals(requiredId, "neoforge", StringComparison.OrdinalIgnoreCase)
                                ? (string.Equals(requiredId, loaderKind, StringComparison.OrdinalIgnoreCase) ? GetLoaderVersionForComparison(loaderKind, loaderVersion) : null)
                                : null;
                        if (actualVersion != null && !IsVersionWithinRange(actualVersion,
                            string.Equals(requiredId, "forge", StringComparison.OrdinalIgnoreCase) || string.Equals(requiredId, "neoforge", StringComparison.OrdinalIgnoreCase)
                                ? NormalizeLoaderVersionRange(requiredRange) : requiredRange))
                            return false;
                        if ((string.Equals(requiredId, "forge", StringComparison.OrdinalIgnoreCase)
                                || string.Equals(requiredId, "neoforge", StringComparison.OrdinalIgnoreCase))
                            && !string.Equals(requiredId, loaderKind, StringComparison.OrdinalIgnoreCase))
                            return false;
                    }
                }
            }
            return true;
        }

        private static List<string> ReadModMetadataContents(ZipArchive archive, string loaderKind, string modFile)
        {
            var metadataContents = new List<string>();
            string selectedPath = string.Equals(loaderKind, "neoforge", StringComparison.OrdinalIgnoreCase)
                ? "META-INF/neoforge.mods.toml" : "META-INF/mods.toml";
            string fallbackPath = selectedPath == "META-INF/neoforge.mods.toml" ? "META-INF/mods.toml" : "META-INF/neoforge.mods.toml";
            ZipArchiveEntry metadata = archive.GetEntry(selectedPath) ?? archive.GetEntry(fallbackPath);
            if (metadata != null)
                metadataContents.Add(ReadModMetadataEntry(metadata, modFile));

            foreach (ZipArchiveEntry embeddedJar in archive.Entries.Where(entry =>
                entry.FullName.StartsWith("META-INF/jarjar/", StringComparison.OrdinalIgnoreCase)
                && entry.FullName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)).Take(32))
            {
                if (embeddedJar.Length > 64L * 1024 * 1024)
                    throw new InvalidDataException(ProjetInfo.AppLanguage.Text("Embedded mod archive is larger than 64 MB in ", "L’archive de mod intégrée dépasse 64 Mo dans ") + modFile + ".");
                using (Stream stream = embeddedJar.Open())
                using (var embeddedArchive = new ZipArchive(stream, ZipArchiveMode.Read, false))
                {
                    ZipArchiveEntry embeddedMetadata = embeddedArchive.GetEntry(selectedPath) ?? embeddedArchive.GetEntry(fallbackPath);
                    if (embeddedMetadata != null)
                        metadataContents.Add(ReadModMetadataEntry(embeddedMetadata, modFile));
                }
            }
            return metadataContents;
        }

        private static string ReadModMetadataEntry(ZipArchiveEntry metadata, string modFile)
        {
            if (metadata.Length > 1024 * 1024)
                throw new InvalidDataException(ProjetInfo.AppLanguage.Text("Mod metadata is larger than 1 MB in ", "Les métadonnées du mod dépassent 1 Mo dans ") + modFile + ".");
            using (Stream stream = metadata.Open())
            using (var reader = new StreamReader(stream))
                return reader.ReadToEnd();
        }

        private static string ReadManifestImplementationVersion(ZipArchive archive)
        {
            ZipArchiveEntry manifest = archive.GetEntry("META-INF/MANIFEST.MF");
            if (manifest == null)
                return null;

            const int maximumMainSectionLength = 1024 * 1024;
            const int maximumLineLength = 64 * 1024;
            using (Stream stream = manifest.Open())
            using (var reader = new StreamReader(stream))
            {
                var line = new StringBuilder();
                int mainSectionLength = 0;
                while (true)
                {
                    int nextCharacter = reader.Read();
                    if (nextCharacter < 0)
                        break;

                    char character = (char)nextCharacter;
                    mainSectionLength++;
                    if (character == '\r' || character == '\n')
                    {
                        if (character == '\r' && reader.Peek() == '\n')
                        {
                            reader.Read();
                            mainSectionLength++;
                        }

                        if (line.Length == 0)
                            return null;

                        Match version = Regex.Match(line.ToString(), @"^Implementation-Version:\s*(?<version>.*)$", RegexOptions.IgnoreCase);
                        if (version.Success)
                            return version.Groups["version"].Value.Trim();
                        line.Clear();
                    }
                    else
                    {
                        if (line.Length >= maximumLineLength)
                            throw new InvalidDataException(ProjetInfo.AppLanguage.Text("A mod manifest line is larger than 64 KB.", "Une ligne de manifeste de mod dépasse 64 Ko."));
                        line.Append(character);
                    }

                            if (mainSectionLength > maximumMainSectionLength)
                            throw new InvalidDataException(ProjetInfo.AppLanguage.Text("Mod manifest main section is larger than 1 MB.", "La section principale du manifeste de mod dépasse 1 Mo."));
                    }

                    Match finalVersion = Regex.Match(line.ToString(), @"^Implementation-Version:\s*(?<version>.*)$", RegexOptions.IgnoreCase);
                    return finalVersion.Success ? finalVersion.Groups["version"].Value.Trim() : null;
            }
        }

        private static string ResolveModMetadataVersion(string version, string manifestVersion)
        {
            return string.Equals(version, "${file.jarVersion}", StringComparison.Ordinal)
                && !string.IsNullOrWhiteSpace(manifestVersion) ? manifestVersion : version;
        }

        private static ModpackRuntimeRequirements ReadModpackRuntimeRequirements(string serverDirectory, string declaredLoaderKind, string minecraftVersion)
        {
            var requirements = new ModpackRuntimeRequirements();
            string[] modDirectories = Directory.GetDirectories(serverDirectory, "mods", SearchOption.AllDirectories);
            string rootModsDirectory = Path.Combine(serverDirectory, "mods");
            if (Directory.Exists(rootModsDirectory) && !modDirectories.Contains(rootModsDirectory, StringComparer.OrdinalIgnoreCase))
                modDirectories = modDirectories.Concat(new[] { rootModsDirectory }).ToArray();
            string[] modFiles = modDirectories.Distinct(StringComparer.OrdinalIgnoreCase)
                .SelectMany(directory => Directory.GetFiles(directory, "*.jar", SearchOption.AllDirectories))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            int forgeOnlyMetadataCount = 0;
            int neoForgeOnlyMetadataCount = 0;

            foreach (string modFile in modFiles)
            {
                requirements.ModCount++;
                using (ZipArchive modArchive = ZipFile.OpenRead(modFile))
                {
                    bool hasForgeMetadata = modArchive.GetEntry("META-INF/mods.toml") != null;
                    bool hasNeoForgeMetadata = modArchive.GetEntry("META-INF/neoforge.mods.toml") != null;
                    if (hasForgeMetadata)
                        requirements.ForgeMetadataCount++;
                    if (hasNeoForgeMetadata)
                        requirements.NeoForgeMetadataCount++;
                    if (hasForgeMetadata && !hasNeoForgeMetadata)
                        forgeOnlyMetadataCount++;
                    else if (hasNeoForgeMetadata && !hasForgeMetadata)
                        neoForgeOnlyMetadataCount++;
                }
            }

            if (neoForgeOnlyMetadataCount > forgeOnlyMetadataCount)
                requirements.DetectedLoaderKind = "neoforge";
            else if (forgeOnlyMetadataCount > neoForgeOnlyMetadataCount)
                requirements.DetectedLoaderKind = "forge";
            else if (string.Equals(declaredLoaderKind, "forge", StringComparison.OrdinalIgnoreCase)
                || string.Equals(declaredLoaderKind, "neoforge", StringComparison.OrdinalIgnoreCase))
                requirements.DetectedLoaderKind = declaredLoaderKind.ToLowerInvariant();
            else
                requirements.DetectedLoaderKind = requirements.NeoForgeMetadataCount > requirements.ForgeMetadataCount ? "neoforge"
                    : requirements.ForgeMetadataCount > requirements.NeoForgeMetadataCount ? "forge" : null;

            foreach (string modFile in modFiles)
            {
                using (ZipArchive modArchive = ZipFile.OpenRead(modFile))
                {
                    string manifestVersion = ReadManifestImplementationVersion(modArchive);
                    List<string> modMetadataContents = ReadModMetadataContents(modArchive, requirements.DetectedLoaderKind, Path.GetFileName(modFile));
                    foreach (string contents in modMetadataContents)
                    {
                        MatchCollection modBlocks = Regex.Matches(contents,
                            @"(?ms)^\s*\[\[mods\]\]\s*(?<body>.*?)(?=^\s*\[\[|\z)");
                        foreach (Match modBlock in modBlocks)
                        {
                            Match modId = Regex.Match(modBlock.Groups["body"].Value, @"(?m)^\s*modId\s*=\s*[""'](?<id>[^""']+)[""']");
                            Match modVersion = Regex.Match(modBlock.Groups["body"].Value, @"(?m)^\s*version\s*=\s*[""'](?<version>[^""']+)[""']");
                            if (modId.Success)
                                requirements.ModDescriptors.Add(new ModpackModDescriptor
                                {
                                    ModFile = Path.GetFileName(modFile),
                                    ModId = modId.Groups["id"].Value,
                                    Version = modVersion.Success
                                        ? ResolveModMetadataVersion(modVersion.Groups["version"].Value, manifestVersion)
                                        : string.Empty
                                });
                        }

                        MatchCollection dependencyBlocks = Regex.Matches(contents,
                            @"(?ms)^\s*\[\[dependencies\.[^\]]+\]\]\s*(?<body>.*?)(?=^\s*\[\[|\z)");
                        foreach (Match block in dependencyBlocks)
                        {
                            string body = block.Groups["body"].Value;
                            Match id = Regex.Match(body, @"(?m)^\s*modId\s*=\s*[""'](?<id>[^""']+)[""']");
                            Match range = Regex.Match(body, @"(?m)^\s*versionRange\s*=\s*[""'](?<range>[^""']+)[""']");
                            if (!id.Success || !range.Success)
                                continue;

                            if (!IsModDependencyRequiredOnServer(body))
                                continue;

                            string dependencyId = id.Groups["id"].Value;
                            string versionRange = range.Groups["range"].Value.Trim();
                            if (string.Equals(dependencyId, "forge", StringComparison.OrdinalIgnoreCase)
                                || string.Equals(dependencyId, "neoforge", StringComparison.OrdinalIgnoreCase))
                                versionRange = NormalizeLoaderVersionRange(versionRange);
                            else if (!string.Equals(dependencyId, "minecraft", StringComparison.OrdinalIgnoreCase))
                                versionRange = NormalizeModDependencyVersionRange(versionRange, minecraftVersion);
                            var item = new ModpackVersionRequirement
                            {
                                ModFile = Path.GetFileName(modFile),
                                VersionRange = versionRange
                            };
                            if (string.Equals(dependencyId, "minecraft", StringComparison.OrdinalIgnoreCase))
                                requirements.MinecraftRequirements.Add(item);
                            else if (string.Equals(dependencyId, "forge", StringComparison.OrdinalIgnoreCase))
                                requirements.ForgeRequirements.Add(item);
                            else if (string.Equals(dependencyId, "neoforge", StringComparison.OrdinalIgnoreCase))
                                requirements.NeoForgeRequirements.Add(item);
                            else
                                requirements.RequiredModDependencies.Add(new ModpackModDependency
                                {
                                    ModFile = Path.GetFileName(modFile),
                                    ModId = dependencyId,
                                    VersionRange = versionRange
                                });
                        }
                    }
                }
            }

            return requirements;
        }

        private static async Task<List<string>> LoadOfficialLoaderVersionsAsync(string loaderKind)
        {
            string metadataUrl = string.Equals(loaderKind, "neoforge", StringComparison.OrdinalIgnoreCase)
                ? "https://maven.neoforged.net/releases/net/neoforged/neoforge/maven-metadata.xml"
                : "https://maven.minecraftforge.net/net/minecraftforge/forge/maven-metadata.xml";
            using (HttpResponseMessage response = await LoaderMetadataClient.GetAsync(metadataUrl))
            {
                response.EnsureSuccessStatusCode();
                string xml = await response.Content.ReadAsStringAsync();
                var document = System.Xml.Linq.XDocument.Parse(xml);
                return document.Descendants()
                    .Where(element => string.Equals(element.Name.LocalName, "version", StringComparison.OrdinalIgnoreCase))
                    .Select(element => element.Value.Trim())
                    .Where(version => !string.IsNullOrWhiteSpace(version))
                    .ToList();
            }
        }

        private static string SelectOfficialLoaderVersion(string loaderKind, string minecraftVersion,
            List<ModpackVersionRequirement> requirements, IEnumerable<string> officialVersions)
        {
            string forgePrefix = minecraftVersion + "-";
            string neoForgePrefix = GetNeoForgeMinecraftPrefix(minecraftVersion);
            if (string.Equals(loaderKind, "neoforge", StringComparison.OrdinalIgnoreCase) && neoForgePrefix == null)
                return null;

            return officialVersions
                .Where(version => string.Equals(loaderKind, "forge", StringComparison.OrdinalIgnoreCase)
                    ? version.StartsWith(forgePrefix, StringComparison.OrdinalIgnoreCase)
                    : version.StartsWith(neoForgePrefix, StringComparison.OrdinalIgnoreCase))
                .Where(version => requirements.All(item => IsVersionWithinRange(GetLoaderVersionForComparison(loaderKind, version), item.VersionRange)))
                .OrderByDescending(version => GetLoaderVersionForComparison(loaderKind, version), Comparer<string>.Create(CompareModVersions))
                .FirstOrDefault();
        }

        private static string GetNeoForgeMinecraftPrefix(string minecraftVersion)
        {
            if (!Version.TryParse(minecraftVersion, out Version version) || version.Build < 0)
                return null;
            return version.Minor + "." + version.Build + ".";
        }

        private static string GetLoaderVersionForComparison(string loaderKind, string loaderVersion)
        {
            if (string.Equals(loaderKind, "forge", StringComparison.OrdinalIgnoreCase))
            {
                int separator = (loaderVersion ?? string.Empty).LastIndexOf('-');
                return separator >= 0 ? loaderVersion.Substring(separator + 1) : loaderVersion;
            }
            return loaderVersion;
        }

        private static string FormatModRequirements(IEnumerable<ModpackVersionRequirement> requirements)
        {
            return string.Join("; ", requirements.Select(item => item.ModFile + ProjetInfo.AppLanguage.Text(" requires [", " requiert [") + item.VersionRange + "]").Distinct().Take(16));
        }

        internal static string NormalizeLoaderVersionRange(string range)
        {
            return Regex.Replace(range ?? string.Empty,
                @"(?<minecraft>\d+(?:\.\d+){1,2})-(?<loader>\d+(?:\.\d+)+)",
                match => match.Groups["loader"].Value);
        }

        private static string NormalizeModDependencyVersionRange(string range, string minecraftVersion)
        {
            string[] minecraftParts = (minecraftVersion ?? string.Empty).Split('.');
            if (minecraftParts.Length < 2 || !minecraftParts.All(part => part.All(char.IsDigit)))
                return range;

            string minecraftFamily = minecraftParts[0] + "." + minecraftParts[1];
            return Regex.Replace(range ?? string.Empty,
                @"(?<boundary>^|[\[\(,]\s*)(?<minecraft>\d+(?:\.\d+){1,2})-(?=\d+(?:\.\d+)+(?:[-+]|[,\)\]]|$))",
                match => string.Equals(match.Groups["minecraft"].Value, minecraftFamily, StringComparison.Ordinal)
                    || string.Equals(match.Groups["minecraft"].Value, minecraftVersion, StringComparison.Ordinal)
                    ? match.Groups["boundary"].Value : match.Value);
        }

        private static string NormalizeModDependencyVersion(string version, string minecraftVersion)
        {
            string[] minecraftParts = (minecraftVersion ?? string.Empty).Split('.');
            if (minecraftParts.Length < 2 || !minecraftParts.All(part => part.All(char.IsDigit)))
                return version;

            Match combinedVersion = Regex.Match(version ?? string.Empty,
                @"^(?<minecraft>\d+(?:\.\d+){1,2})-(?<modVersion>\d+(?:\.\d+)+(?:[-+][A-Za-z0-9][A-Za-z0-9.-]*)?)$");
            if (!combinedVersion.Success)
                return version;

            string minecraftFamily = minecraftParts[0] + "." + minecraftParts[1];
            string prefix = combinedVersion.Groups["minecraft"].Value;
            return string.Equals(prefix, minecraftFamily, StringComparison.Ordinal)
                || string.Equals(prefix, minecraftVersion, StringComparison.Ordinal)
                ? combinedVersion.Groups["modVersion"].Value : version;
        }

        internal static bool IsModDependencyRequiredOnServer(string dependencyBody)
        {
            Match mandatory = Regex.Match(dependencyBody ?? string.Empty,
                "(?m)^\\s*mandatory\\s*=\\s*(?<value>true|false)", RegexOptions.IgnoreCase);
            if (mandatory.Success && !bool.Parse(mandatory.Groups["value"].Value))
                return false;

            Match side = Regex.Match(dependencyBody ?? string.Empty,
                "(?m)^\\s*side\\s*=\\s*[\\\"'](?<value>CLIENT|SERVER|BOTH)[\\\"']", RegexOptions.IgnoreCase);
            return !side.Success || !string.Equals(side.Groups["value"].Value, "CLIENT", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsUnspecifiedModVersionRange(string range)
        {
            return string.Equals((range ?? string.Empty).Trim(), "TODO", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool IsVersionWithinRange(string version, string range)
        {
            if (string.IsNullOrWhiteSpace(range) || range.Trim() == "*" || IsUnspecifiedModVersionRange(range))
                return true;

            MatchCollection intervals = Regex.Matches(range, @"(?<open>\[|\()\s*(?<minimum>[^,\]\)]*)\s*,\s*(?<maximum>[^,\]\)]*)\s*(?<close>\]|\))");
            if (intervals.Count > 0)
            {
                foreach (Match interval in intervals)
                {
                    string minimumText = interval.Groups["minimum"].Value.Trim();
                    string maximumText = interval.Groups["maximum"].Value.Trim();
                    int minimumComparison = string.IsNullOrWhiteSpace(minimumText) ? 1 : CompareModVersions(version, minimumText);
                    int maximumComparison = string.IsNullOrWhiteSpace(maximumText) ? -1 : CompareModVersions(version, maximumText);
                    bool aboveMinimum = string.IsNullOrWhiteSpace(minimumText) || minimumComparison > 0
                        || (minimumComparison == 0 && interval.Groups["open"].Value == "[");
                    bool belowMaximum = string.IsNullOrWhiteSpace(maximumText) || maximumComparison < 0
                        || (maximumComparison == 0 && interval.Groups["close"].Value == "]");
                    if (aboveMinimum && belowMaximum)
                        return true;
                }
                return false;
            }

            string exactVersion = range.Trim().Trim('[', ']');
            if (exactVersion.IndexOf(',') >= 0)
            {
                return exactVersion.Split(',')
                    .Select(candidate => candidate.Trim().Trim('[', ']', '(', ')'))
                    .Where(candidate => candidate.Length > 0)
                    .Any(candidate => candidate == "*" || IsVersionWithinRange(version, candidate));
            }

            Match openEndedMinimum = Regex.Match(exactVersion, @"^(?<minimum>\d+(?:\.\d+)*)(?:-\.?|-)$");
            if (openEndedMinimum.Success)
                return CompareModVersions(version, openEndedMinimum.Groups["minimum"].Value) >= 0;

            exactVersion = Regex.Replace(exactVersion, @"[.-]+$", string.Empty);
            if (string.IsNullOrWhiteSpace(exactVersion))
                return true;
            return CompareModVersions(version, exactVersion) == 0;
        }

        internal static int CompareModVersions(string left, string right)
        {
            Match leftMatch = Regex.Match(left ?? string.Empty, @"^(?<numbers>\d+(?:\.\d+)*)(?:[-+]?(?<suffix>[A-Za-z0-9][A-Za-z0-9.+-]*))?$");
            Match rightMatch = Regex.Match(right ?? string.Empty, @"^(?<numbers>\d+(?:\.\d+)*)(?:[-+]?(?<suffix>[A-Za-z0-9][A-Za-z0-9.+-]*))?$");
            if (!leftMatch.Success || !rightMatch.Success)
                throw new InvalidDataException(ProjetInfo.AppLanguage.Text("Unsupported mod version range value: ", "Valeur de plage de versions de mod non prise en charge : ") + (!leftMatch.Success ? left : right) + ".");

            int[] leftParts = leftMatch.Groups["numbers"].Value.Split('.').Select(int.Parse).ToArray();
            int[] rightParts = rightMatch.Groups["numbers"].Value.Split('.').Select(int.Parse).ToArray();
            string leftSuffix = leftMatch.Groups["suffix"].Value;
            string rightSuffix = rightMatch.Groups["suffix"].Value;
            if (leftParts.Length >= rightParts.Length && rightSuffix.Equals("z", StringComparison.OrdinalIgnoreCase)
                && !leftSuffix.Equals("z", StringComparison.OrdinalIgnoreCase)
                && leftParts.Take(rightParts.Length).SequenceEqual(rightParts))
                return -1;
            if (rightParts.Length >= leftParts.Length && leftSuffix.Equals("z", StringComparison.OrdinalIgnoreCase)
                && !rightSuffix.Equals("z", StringComparison.OrdinalIgnoreCase)
                && rightParts.Take(leftParts.Length).SequenceEqual(leftParts))
                return 1;

            for (int index = 0; index < Math.Max(leftParts.Length, rightParts.Length); index++)
            {
                int leftPart = index < leftParts.Length ? leftParts[index] : 0;
                int rightPart = index < rightParts.Length ? rightParts[index] : 0;
                if (leftPart != rightPart)
                    return leftPart.CompareTo(rightPart);
            }

            if (leftSuffix.Length == 0 || rightSuffix.Length == 0)
                return leftSuffix.Length == rightSuffix.Length ? 0 : leftSuffix.Length == 0 ? 1 : -1;
            return StringComparer.OrdinalIgnoreCase.Compare(leftSuffix, rightSuffix);
        }

        private async Task EnsureWineAsync(bool needs32Bit)
        {
            if (HostMode.IsLocal)
                return;
            SetTransferStatus(ProjetInfo.AppLanguage.Text("Checking Wine on Ubuntu...", "Vérification de Wine sur Ubuntu..."), 0);
            string password = Form_connection.MotDePasseGlobal;
            var info = new ConnectionInfo(Form_connection.IP, Form_connection.Nom_serveur,
                new PasswordAuthenticationMethod(Form_connection.Nom_serveur, password)) { Timeout = TimeSpan.FromSeconds(15) };
            await Task.Run(() =>
            {
                using (var ssh = new SshClient(info))
                {
                    ssh.Connect();
                    using (var architecture = ssh.CreateCommand("test \"$(dpkg --print-architecture)\" = amd64"))
                    {
                        architecture.CommandTimeout = TimeSpan.FromSeconds(15);
                        architecture.Execute();
                        if (architecture.ExitStatus != 0)
                            throw new InvalidOperationException(ProjetInfo.AppLanguage.Text("Automatic Wine installation requires an amd64 Ubuntu system.", "L’installation automatique de Wine nécessite un système Ubuntu amd64."));
                    }
                    string check = "command -v wine >/dev/null 2>&1 && command -v wineserver >/dev/null 2>&1";
                    if (needs32Bit) check += " && test \"$(dpkg-query -W -f='${db:Status-Status}' wine32:i386 2>/dev/null)\" = installed";
                    using (var existing = ssh.CreateCommand(check))
                    {
                        existing.CommandTimeout = TimeSpan.FromSeconds(15);
                        existing.Execute();
                        if (existing.ExitStatus == 0) return;
                    }
                    if (string.IsNullOrEmpty(password) || password.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0)
                        throw new InvalidOperationException(ProjetInfo.AppLanguage.Text("The SSH password cannot be used for sudo to install Wine.", "Le mot de passe SSH ne peut pas être utilisé avec sudo pour installer Wine."));
                    SetTransferStatus(ProjetInfo.AppLanguage.Text("Installing Wine on Ubuntu...", "Installation de Wine sur Ubuntu..."), 0);
                    string install = "export DEBIAN_FRONTEND=noninteractive; "
                        + (needs32Bit ? "dpkg --add-architecture i386 && " : string.Empty)
                        + "apt-get update -qq && apt-get install -y -qq wine wine64" + (needs32Bit ? " wine32:i386" : string.Empty)
                        + " && command -v wine >/dev/null && command -v wineserver >/dev/null";
                    using (var command = ssh.CreateCommand("sudo -S -k -p '' /bin/sh -c " + QuoteShellArgument(install)))
                    {
                        command.CommandTimeout = TimeSpan.FromMinutes(20);
                        Task execution = command.ExecuteAsync(CancellationToken.None);
                        Task<string> output = Task.Run(() => CollectWineOutput(command.OutputStream));
                        Task<string> error = Task.Run(() => CollectWineOutput(command.ExtendedOutputStream));
                        using (var input = command.CreateInputStream())
                        {
                            byte[] bytes = Encoding.UTF8.GetBytes(password + "\n");
                            try { input.Write(bytes, 0, bytes.Length); input.Flush(); }
                            finally { Array.Clear(bytes, 0, bytes.Length); }
                        }
                        execution.GetAwaiter().GetResult();
                        Task.WaitAll(output, error);
                        if (command.ExitStatus != 0 || !ssh.IsConnected)
                        {
                            string details = string.IsNullOrWhiteSpace(error.Result) ? output.Result : error.Result;
                            throw new IOException(ProjetInfo.AppLanguage.Text("Wine installation failed or SSH disconnected: ", "Échec de l’installation de Wine ou déconnexion SSH : ") + (string.IsNullOrWhiteSpace(details) ? ProjetInfo.AppLanguage.Text("exit code ", "code de sortie ") + command.ExitStatus : details.Trim()));
                        }
                    }
                }
            });
        }

        private string CollectWineOutput(Stream stream)
        {
            var tail = new StringBuilder();
            using (var reader = new StreamReader(stream, Encoding.UTF8))
            {
                char[] buffer = new char[4096];
                int count;
                while ((count = reader.Read(buffer, 0, buffer.Length)) > 0)
                {
                    string text = new string(buffer, 0, count);
                    Form_connection.PostOutput(rtb_cmd, text);
                    tail.Append(text);
                    if (tail.Length > 8192) tail.Remove(0, tail.Length - 8192);
                }
            }
            return tail.ToString();
        }

        private async Task CompleteFallbackInstallationAsync(string remoteDirectory, PreparedServerPack pack)
        {
            if (HostMode.IsLocal)
            {
                string localDirectory = LocalServerPath(remoteDirectory);
                if (File.Exists(Path.Combine(localDirectory, "start.bat")) || File.Exists(Path.Combine(localDirectory, "run.bat")))
                    return;
                SetTransferStatus(ProjetInfo.AppLanguage.Text("Installing the mod loader on this PC...", "Installation du chargeur de mods sur ce PC..."), 0);
                await LocalInstallLoaderAsync(remoteDirectory, pack.LoaderKind, pack.LoaderVersion);
                return;
            }
            if (pack.WindowsInstaller != null)
            {
                await EnsureRemoteServerStoppedAsync();
                SetTransferStatus(ProjetInfo.AppLanguage.Text("Running the Windows installer with Wine...", "Exécution de l’installateur Windows avec Wine..."), 0);
                string prefix = "/tmp/serverhome-wine-" + Guid.NewGuid().ToString("N");
                AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("Running Windows installer with Wine: ", "Exécution de l’installateur Windows avec Wine : ") + pack.WindowsInstaller
                    + ProjetInfo.AppLanguage.Text(". Its Wine prefix will remain at ", ". Son préfixe Wine restera dans ") + prefix + ".");
                string wineScript = "wine \"$1\"; rc=$?; wineserver -w; waitrc=$?; if [ \"$rc\" -ne 0 ]; then exit \"$rc\"; fi; exit \"$waitrc\"";
                string runWine = "timeout --signal=TERM --kill-after=10s 900s bash -c " + QuoteShellArgument(wineScript)
                    + " _ " + QuoteShellArgument("./" + pack.WindowsInstaller) + " </dev/null; rc=$?; if [ \"$rc\" -ne 0 ]; then wineserver -k || echo '[Wine] Could not stop the isolated Wine processes.' >&2; fi; exit \"$rc\"";
                string command = "cd -- " + QuoteShellArgument(remoteDirectory) + " && umask 077 && mkdir -- " + QuoteShellArgument(prefix)
                    + " && export WINEPREFIX=" + QuoteShellArgument(prefix) + " && (" + runWine + ")";
                if (!await RunShellCommandAndWaitAsync(command, "__WINDOWS_INSTALLER_DONE__" + Guid.NewGuid().ToString("N"), 920000))
                    throw new InvalidOperationException(ProjetInfo.AppLanguage.Text("The Wine installer failed or timed out. It may require a graphical desktop; check the SSH terminal.", "L’installateur Wine a échoué ou son délai a expiré. Il peut nécessiter un bureau graphique ; consultez le terminal SSH."));
                await EnsureRemoteServerStoppedAsync();
                if (await HasRemoteLauncherAsync(remoteDirectory)) return;
            }
            if (!pack.RequiresGeneratedLoader)
                throw new InvalidOperationException(ProjetInfo.AppLanguage.Text("The installer finished without a Linux launcher, and no Forge/NeoForge version could be identified. No launcher was generated.", "L’installateur s’est terminé sans lanceur Linux et aucune version Forge/NeoForge n’a pu être identifiée. Aucun lanceur n’a été généré."));
            SetTransferStatus(ProjetInfo.AppLanguage.Text("Installing the mod loader and preparing the Linux launcher...", "Installation du chargeur et préparation du lanceur Linux..."), 0);
            if (!await EnsureModLoaderAndStartupScriptAsync(remoteDirectory, pack.LoaderKind, pack.LoaderVersion))
                throw new InvalidOperationException(ProjetInfo.AppLanguage.Text("The mod loader or Linux launcher could not be prepared. Check the SSH terminal before retrying.", "Impossible de préparer le chargeur ou le lanceur Linux. Consultez le terminal SSH avant de réessayer."));
        }

        // Met à jour ou désactive le collecteur anti-triche ServerHome déjà installé ; n'échoue jamais la mise à jour.
        private async Task RefreshAntiCheatCollectorAsync(string remoteDirectory, string loaderKind, string loaderVersion)
        {
            try
            {
                SetTransferStatus(ProjetInfo.AppLanguage.Text("Checking the anti-cheat collector...", "Vérification du collecteur anti-triche..."), 100);
                List<string> messages = await Task.Run(() => AntiCheatInstallation.RefreshInstalledCollector(remoteDirectory, loaderKind, loaderVersion));
                foreach (string message in messages)
                    AppendWorkflowMessage(message);
            }
            catch (Exception ex)
            {
                Form_connection.LogToFile("Anti-cheat collector refresh failed: " + ex.Message);
                AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("The anti-cheat collector could not be refreshed automatically: ", "Le collecteur anti-triche n’a pas pu être rafraîchi automatiquement : ") + ex.Message
                    + ProjetInfo.AppLanguage.Text(" If the server fails to start, remove serverhome-anticheat-*.jar from mods/plugins.", " Si le serveur ne démarre pas, supprimez serverhome-anticheat-*.jar dans mods/plugins."));
            }
        }

        // Sauvegarde le monde avant de changer de chargeur ; en cas d'échec, l'utilisateur choisit de continuer ou non.
        private async Task BackupWorldBeforeLoaderUpdateAsync()
        {
            try
            {
                await BackupWorldBeforeFabricUpdateAsync();
            }
            catch (Exception ex)
            {
                if (MessageBox.Show(this,
                    ProjetInfo.AppLanguage.Text("The world backup failed: ", "La sauvegarde du monde a échoué : ") + ex.Message
                    + "\n\n" + ProjetInfo.AppLanguage.Text("Continue anyway? The world is never overwritten by the update, but a backup is recommended.", "Continuer quand même ? Le monde n’est jamais écrasé par la mise à jour, mais une sauvegarde est recommandée."),
                    ProjetInfo.AppLanguage.Text("World backup", "Sauvegarde du monde"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                    throw;
            }
        }

        // Mise à jour avec nouveau chargeur : l'ancien lanceur est mis de côté, le nouveau est généré, puis les arguments JVM sont restaurés.
        private async Task UpdateWithNewLoaderAsync(string remoteDirectory, PreparedServerPack pack)
        {
            if (HostMode.IsLocal)
            {
                await LocalUpdateWithNewLoaderAsync(remoteDirectory, pack);
                return;
            }
            string stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
            string dir = QuoteShellArgument(remoteDirectory);
            string suffix = ".serverhome-old-" + stamp;
            await EnsureRemoteServerStoppedAsync();
            AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("Setting the previous launcher aside (*" + suffix + ") before installing the new loader.", "Mise de côté de l’ancien lanceur (*" + suffix + ") avant l’installation du nouveau chargeur."));
            string setAside = "cd -- " + dir + " && for f in start.sh run.sh; do if [ -e \"$f\" ] || [ -L \"$f\" ]; then mv -- \"$f\" \"$f" + suffix + "\" || exit 1; fi; done; if [ -f user_jvm_args.txt ]; then cp -p -- user_jvm_args.txt user_jvm_args.txt" + suffix + " || exit 1; fi";
            if (!await RunShellCommandAndWaitAsync(setAside, "__LAUNCHER_ASIDE__" + Guid.NewGuid().ToString("N"), 60000))
                throw new InvalidOperationException(ProjetInfo.AppLanguage.Text("The previous launcher could not be set aside; no launcher was replaced.", "L’ancien lanceur n’a pas pu être mis de côté ; aucun lanceur n’a été remplacé."));

            try
            {
                await CompleteFallbackInstallationAsync(remoteDirectory, pack);
            }
            catch
            {
                string restore = "cd -- " + dir + " && for f in start.sh run.sh user_jvm_args.txt; do if [ -e \"$f" + suffix + "\" ]; then rm -f -- \"$f\"; cp -p -- \"$f" + suffix + "\" \"$f\"; fi; done";
                bool restored = await RunShellCommandAndWaitAsync(restore, "__LAUNCHER_RESTORED__" + Guid.NewGuid().ToString("N"), 60000);
                AppendWorkflowMessage(restored
                    ? ProjetInfo.AppLanguage.Text("The previous launcher was restored.", "L’ancien lanceur a été restauré.")
                    : ProjetInfo.AppLanguage.Text("The previous launcher could not be restored automatically; look for *" + suffix + " files in the server folder.", "L’ancien lanceur n’a pas pu être restauré automatiquement ; cherchez les fichiers *" + suffix + " dans le dossier du serveur."));
                throw;
            }

            string restoreJvm = "cd -- " + dir + " && if [ -f user_jvm_args.txt" + suffix + " ]; then cp -p -- user_jvm_args.txt" + suffix + " user_jvm_args.txt; fi";
            if (!await RunShellCommandAndWaitAsync(restoreJvm, "__JVM_RESTORED__" + Guid.NewGuid().ToString("N"), 60000))
                AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("The previous JVM arguments could not be restored; see user_jvm_args.txt" + suffix + ".", "Les anciens arguments JVM n’ont pas pu être restaurés ; voir user_jvm_args.txt" + suffix + "."));
        }

        private static async Task<bool> HasRemoteLauncherAsync(string directory)
        {
            if (HostMode.IsLocal)
            {
                string localDirectory = HostMode.ToWindows(directory);
                return File.Exists(Path.Combine(localDirectory, "start.bat")) || File.Exists(Path.Combine(localDirectory, "run.bat"));
            }
            var info = new ConnectionInfo(Form_connection.IP, Form_connection.Nom_serveur,
                new PasswordAuthenticationMethod(Form_connection.Nom_serveur, Form_connection.MotDePasseGlobal)) { Timeout = TimeSpan.FromSeconds(15) };
            return await Task.Run(() =>
            {
                using (var ssh = new SshClient(info))
                {
                    ssh.Connect();
                    string start = QuoteShellArgument(directory.TrimEnd('/') + "/start.sh");
                    string run = QuoteShellArgument(directory.TrimEnd('/') + "/run.sh");
                    using (var command = ssh.CreateCommand("if [ -f " + start + " ] && [ ! -L " + start + " ]; then exit 0; elif [ -f " + run + " ] && [ ! -L " + run + " ]; then exit 0; elif [ -e " + start + " ] || [ -L " + start + " ] || [ -e " + run + " ] || [ -L " + run + " ]; then exit 2; else exit 1; fi"))
                    {
                        command.CommandTimeout = TimeSpan.FromSeconds(15);
                        command.Execute();
                        if (command.ExitStatus == 0) return true;
                        if (command.ExitStatus == 1) return false;
                        throw new IOException(ProjetInfo.AppLanguage.Text("The Linux launcher could not be checked safely.", "Le lanceur Linux ne peut pas être vérifié sans risque."));
                    }
                }
            });
        }

        private static async Task EnsureFallbackDestinationAsync(string remoteDirectory)
        {
            await EnsureRemoteServerStoppedAsync();
            if (HostMode.IsLocal)
                return;
            var info = new ConnectionInfo(Form_connection.IP, Form_connection.Nom_serveur,
                new PasswordAuthenticationMethod(Form_connection.Nom_serveur, Form_connection.MotDePasseGlobal));
            await Task.Run(() =>
            {
                using (var ssh = new SshClient(info))
                {
                    ssh.Connect();
                    string start = QuoteShellArgument(remoteDirectory.TrimEnd('/') + "/start.sh");
                    string run = QuoteShellArgument(remoteDirectory.TrimEnd('/') + "/run.sh");
                    using (var command = ssh.CreateCommand("test ! -e " + start + " && test ! -L " + start + " && test ! -e " + run + " && test ! -L " + run))
                    {
                        command.CommandTimeout = TimeSpan.FromSeconds(15);
                        command.Execute();
                        if (command.ExitStatus != 0)
                            throw new InvalidOperationException(ProjetInfo.AppLanguage.Text("A Linux launcher already exists or could not be checked. It will not be replaced.", "Un lanceur Linux existe déjà ou n’a pas pu être vérifié. Il ne sera pas remplacé."));
                    }
                }
            });
        }

        private async Task<bool> EnsureModLoaderAndStartupScriptAsync(string remoteDirectory, string loaderKind, string loaderVersion)
        {
            if (HostMode.IsLocal)
            {
                await LocalInstallLoaderAsync(remoteDirectory, loaderKind, loaderVersion);
                return true;
            }
            string remoteScript = remoteDirectory.TrimEnd('/') + "/.serverhome-modloader-" + Guid.NewGuid().ToString("N") + ".sh";
            var connectionInfo = new ConnectionInfo(Form_connection.IP, Form_connection.Nom_serveur,
                new PasswordAuthenticationMethod(Form_connection.Nom_serveur, Form_connection.MotDePasseGlobal));
            await Task.Run(() =>
            {
                using (var sftp = new SftpClient(connectionInfo))
                {
                    sftp.Connect();
                    using (var scriptStream = EmbeddedServerFiles.OpenRead("setup.sh"))
                        sftp.UploadFile(scriptStream, remoteScript, true);
                    sftp.Disconnect();
                }
            });

            string marker = "__MOD_LOADER_READY__" + Guid.NewGuid().ToString("N");
            string command = "cd -- " + QuoteShellArgument(remoteDirectory)
                + " && if [ -e start.sh ] || [ -L start.sh ] || [ -e run.sh ] || [ -L run.sh ]; then echo '[Loader Error] A Linux launcher already exists; it was not replaced.' >&2; rm -f -- " + QuoteShellArgument(Path.GetFileName(remoteScript)) + "; exit 1; fi"
                + " && dos2unix -- " + QuoteShellArgument(Path.GetFileName(remoteScript))
                + " >/dev/null 2>&1 && bash -- " + QuoteShellArgument(Path.GetFileName(remoteScript)) + " --prepare-modloader"
                + " " + QuoteShellArgument(loaderKind ?? string.Empty) + " " + QuoteShellArgument(loaderVersion ?? string.Empty);
            return await RunShellCommandAndWaitAsync(command, marker, 920000);
        }

        private async Task FinalizeInstalledModpackAsync(string remoteDirectory)
        {
            await Task.Run(() =>
            {
                var connectionInfo = new ConnectionInfo(Form_connection.IP, Form_connection.Nom_serveur,
                    new PasswordAuthenticationMethod(Form_connection.Nom_serveur, Form_connection.MotDePasseGlobal));
                using (var sftp = new SftpClient(connectionInfo))
                {
                    sftp.Connect();
                    FinalizeTransferredServerFiles(sftp, remoteDirectory, preservedWorldNameForInstall);
                    sftp.Disconnect();
                }
            });

            if (!await PrepareServerScriptsAsync(remoteDirectory))
                throw new InvalidOperationException(ProjetInfo.AppLanguage.Text("The installer finished, but no start.sh or run.sh could be prepared. Review the SSH terminal output.", "L’installation est terminée, mais aucun script start.sh ou run.sh n’a pu être préparé. Consultez la sortie du terminal SSH."));
        }

        // Vérifie la session SSH après SFTP et tente de la relancer si nécessaire.
        private async Task<bool> EnsureShellResponsiveAsync()
        {
            if (HostMode.IsLocal)
                return true;
            var connectionForm = Application.OpenForms.OfType<Form_connection>().FirstOrDefault();
            for (int attempt = 0; attempt < 4; attempt++)
            {
                if (await Form_connection.PingShellAsync(4000))
                {
                    try
                    {
                        var shell = Form_connection.CmdInfos;
                        string remoteDirectory = $"/home/{Form_connection.Nom_serveur}/VosServeurs/{Nom}";
                        Form_connection.WriteShellInput(shell, "cd " + QuoteShellArgument(remoteDirectory));
                        if (await Form_connection.PingShellAsync(3000))
                            return true;
                    }
                    catch (IOException ex)
                    {
                        Form_connection.LogToFile("Shell recovery error: " + ex.Message);
                    }
                    catch (InvalidOperationException ex)
                    {
                        Form_connection.LogToFile("Shell recovery error: " + ex.Message);
                    }
                }

                if (attempt < 3 && connectionForm != null)
                    await connectionForm.RestartSshClientAsync(8000);
                else if (attempt < 3)
                    await Task.Delay(2000);
            }

            return false;
        }

        // Exécute une commande distante et attend son marqueur de fin jusqu’au délai maximal.
        private async Task<bool> RunShellCommandAndWaitAsync(string command, string marker, int timeoutMs)
        {
            if (HostMode.IsLocal)
                return await LocalRunShellAsync(command);
            var completion = new TaskCompletionSource<bool>();
            string failureMarker = marker + "_FAILED";
            DataReceivedEventHandler handler = null;
            handler = (sender, output) =>
            {
                if (string.IsNullOrEmpty(output.Data))
                    return;

                if (output.Data.Contains(failureMarker))
                    completion.TrySetResult(false);
                else if (output.Data.Contains(marker))
                    completion.TrySetResult(true);
            };

            Form_connection.OutputReceivedBroadcast += handler;
            try
            {
                var shell = Form_connection.CmdInfos;
                if (shell == null || shell.HasExited)
                    return false;

                Form_connection.WriteShellInput(shell, "(" + command + ") && echo " + marker + " || echo " + failureMarker);
                var completed = await Task.WhenAny(completion.Task, Task.Delay(timeoutMs));
                return completed == completion.Task && completion.Task.Result;
            }
            finally
            {
                Form_connection.OutputReceivedBroadcast -= handler;
            }
        }

        // Protège une valeur entre guillemets simples pour l’utiliser comme argument shell.
        private static string QuoteShellArgument(string value)
        {
            return "'" + value.Replace("'", "'\\''") + "'";
        }

        // Demande les propriétés du serveur avant d’ouvrir son panneau de contrôle.
        private Task CompleteSetupAsync()
        {
            string remoteDirectory = $"/home/{Form_connection.Nom_serveur}/VosServeurs/{Nom}";
            bool installExtensions;
            using (var propertiesForm = new Form_ServerProperties(remoteDirectory, true))
            {
                if (propertiesForm.ShowDialog(this) != DialogResult.OK)
                    return Task.CompletedTask;
                installExtensions = propertiesForm.InstallRecommendedExtensions;
            }
            if (installExtensions)
                using (var dialog = new SetupExtensionsDialog(remoteDirectory, true)) dialog.ShowDialog(this);

            Form_page_accueil accueil = new Form_page_accueil(Nom);
            accueil.Show();
            this.Hide();
            return Task.CompletedTask;
        }

        private void UpdateFolderInputState()
        {
            bool folderSelectionNeeded = chkbox_map.Checked || chkBox_modpack.Checked;
            lbl_url.Visible = folderSelectionNeeded;
            txtb_url.Visible = folderSelectionNeeded;
            btn_browseFolder.Visible = folderSelectionNeeded;
            lbl_url.Enabled = folderSelectionNeeded;
            txtb_url.Enabled = folderSelectionNeeded;
            btn_browseFolder.Enabled = folderSelectionNeeded;
        }

        private void UpdateSelectionPanel()
        {
            bool isModpack = chkBox_modpack.Checked;
            bool isMap = chkbox_map.Checked;
            lbl_version.Text = isMap ? ProjetInfo.AppLanguage.Text("Map version", "Version de la carte") : vanillaUpdateMode ? ProjetInfo.AppLanguage.Text("New Minecraft version", "Nouvelle version de Minecraft") : ProjetInfo.AppLanguage.Text("Server version", "Version du serveur");
            lbl_version.Visible = !isModpack;
            cmb_box.Visible = !isModpack;
            lbl_version.Enabled = true;
            cmb_box.Enabled = !isModpack && cmb_box.Items.Count > 0;
            lbl_version.Location = new System.Drawing.Point(32, 113);
            cmb_box.Location = new System.Drawing.Point(32, 140);
            lbl_information.Visible = true;
            lbl_information.Enabled = true;
            btn_ok.Visible = !isModpack && !isMap;
            btn_versionsMap.Visible = isMap;
            btn_versionsMap.Enabled = isMap;
            chkbox_map.Enabled = !isModpack;
            chkBox_modpack.Enabled = !isMap;
            chkbox_map.Visible = !modpackUpdateMode && !vanillaUpdateMode;
            chkBox_modpack.Visible = !modpackUpdateMode && !vanillaUpdateMode;

            bool showModpackSearch = isModpack;
            lbl_modpackSearchInstruction.Visible = showModpackSearch;
            lbl_modpackSearchInstruction.Text = UsesSavedModpackIdentity ? ProjetInfo.AppLanguage.Text("Previously installed modpack:", "Modpack précédemment installé :") : manualModpackSearchMode ? ProjetInfo.AppLanguage.Text("Search the modpack this server was installed from:", "Recherchez le modpack d’origine de ce serveur :") : ProjetInfo.AppLanguage.Text("Type your modpack search here:", "Recherchez un modpack :");
            lbl_modpackSearchInstruction.Location = new System.Drawing.Point(32, 113);
            txt_modrinthSearch.Location = new System.Drawing.Point(32, 140);
            txt_modrinthSearch.Size = new System.Drawing.Size(400, 20);
            cmb_modpackPlatform.Location = new System.Drawing.Point(442, 140);
            cmb_modpackPlatform.Size = new System.Drawing.Size(140, 21);
            btn_searchModpacks.Location = new System.Drawing.Point(592, 136);
            btn_searchModpacks.Size = new System.Drawing.Size(150, 28);
            lbl_curseForgeApiKeyStatus.Location = new System.Drawing.Point(32, 174);
            btn_manageCurseForgeApiKey.Size = new System.Drawing.Size(240, 28);
            btn_manageCurseForgeApiKey.Location = new System.Drawing.Point(502, 168);
            cmb_modpackPlatform.Visible = showModpackSearch && !UsesSavedModpackIdentity;
            bool showCurseForgeKeyControls = showModpackSearch && cmb_modpackPlatform.SelectedIndex == 0;
            lbl_curseForgeApiKeyStatus.Visible = showCurseForgeKeyControls;
            btn_manageCurseForgeApiKey.Visible = showCurseForgeKeyControls;
            UpdateCurseForgeApiKeyStatus();
            txt_modrinthSearch.Visible = showModpackSearch;
            txt_modrinthSearch.ReadOnly = UsesSavedModpackIdentity;
            if (UsesSavedModpackIdentity)
            {
                lbl_modpackSearchInstruction.Location = new System.Drawing.Point(32, 113);
                lbl_modpackSearchInstruction.Size = new System.Drawing.Size(710, 18);
                txt_modrinthSearch.Location = new System.Drawing.Point(32, 140);
                txt_modrinthSearch.Size = new System.Drawing.Size(710, 20);
            }
            else
            {
                lbl_modpackSearchInstruction.Size = new System.Drawing.Size(380, 18);
            }
            btn_searchModpacks.Visible = showModpackSearch;
            if (UsesSavedModpackIdentity)
            {
                btn_searchModpacks.Text = ProjetInfo.AppLanguage.Text("Retry versions", "Réessayer les versions");
                btn_searchModpacks.Size = new System.Drawing.Size(180, 28);
                btn_searchModpacks.Location = new System.Drawing.Point(562, 280);
                btn_searchModpacks.Enabled = !modpackVersionsLoading;
                lbl_curseForgeApiKeyStatus.Location = new System.Drawing.Point(32, 247);
                btn_manageCurseForgeApiKey.Location = new System.Drawing.Point(502, 240);
            }
            else
            {
                btn_searchModpacks.Text = ProjetInfo.AppLanguage.Text("Search ", "Rechercher ") + (cmb_modpackPlatform.SelectedIndex == 0 ? "CurseForge" : "Modrinth");
            }
            lst_modpacks.Visible = showModpackSearch && !UsesSavedModpackIdentity;
            lbl_modpackSelection.Visible = isModpack;
            if (UsesSavedModpackIdentity)
            {
                lbl_modpackSelection.Location = new System.Drawing.Point(32, 172);
                lbl_modpackSelection.Size = new System.Drawing.Size(710, 24);
                cmb_modpackVersions.Location = new System.Drawing.Point(32, 204);
                btn_downloadModpack.Location = new System.Drawing.Point(592, 198);
            }
            else
            {
                lbl_modpackSelection.Location = new System.Drawing.Point(32, 333);
                lbl_modpackSelection.Size = new System.Drawing.Size(710, 44);
                cmb_modpackVersions.Location = new System.Drawing.Point(32, 386);
                btn_downloadModpack.Location = new System.Drawing.Point(592, 381);
            }
            cmb_modpackVersions.Visible = showModpackSearch;
            btn_downloadModpack.Visible = showModpackSearch;
            btn_downloadModpack.Text = modpackUpdateMode ? ProjetInfo.AppLanguage.Text("Update version", "Mettre à jour") : ProjetInfo.AppLanguage.Text("Install server", "Installer le serveur");
            btn_downloadModpack.Enabled = showModpackSearch && lst_modpacks.SelectedItem != null && cmb_modpackVersions.SelectedItem != null;
            btn_ok.Text = vanillaUpdateMode ? ProjetInfo.AppLanguage.Text("Update version", "Mettre à jour") : ProjetInfo.AppLanguage.Text("Install", "Installer");

            UpdateFolderInputState();
            if (modpackUpdateMode && isModpack)
                lbl_url.Text = ProjetInfo.AppLanguage.Text("Or update from a local server folder (world and settings are preserved):", "Ou mettre à jour depuis un dossier serveur local (le monde et les paramètres sont conservés) :");
            else if (isModpack)
                lbl_url.Text = ProjetInfo.AppLanguage.Text("Or select an already downloaded server folder:", "Ou sélectionnez un dossier serveur déjà téléchargé :");
            else if (isMap)
                lbl_url.Text = ProjetInfo.AppLanguage.Text("Map folder to upload:", "Dossier de carte à envoyer :");
            else
                lbl_url.Text = "";
            btn_url.Visible = isModpack;
            if (isModpack)
                btn_url.Text = modpackUpdateMode ? ProjetInfo.AppLanguage.Text("Update", "Mettre à jour") : ProjetInfo.AppLanguage.Text("Upload", "Envoyer");
            // Avec l'identité enregistrée, le panneau est compact : rapprocher la sélection du dossier local.
            int folderOffset = UsesSavedModpackIdentity ? -142 : 0;
            lbl_url.Location = new System.Drawing.Point(32, 442 + folderOffset);
            txtb_url.Location = new System.Drawing.Point(32, 466 + folderOffset);
            btn_browseFolder.Location = new System.Drawing.Point(530, 460 + folderOffset);
            btn_url.Location = new System.Drawing.Point(642, 460 + folderOffset);
            LayoutExtraFolderControls(442 + folderOffset);
        }

        private void chkBox_modpack_CheckedChanged(object sender, EventArgs e)
        {
            if (chkBox_modpack.Checked && chkbox_map.Checked)
                chkbox_map.Checked = false;
            UpdateSelectionPanel();
            string platform = cmb_modpackPlatform.SelectedIndex == 0 ? "CurseForge" : "Modrinth";
            lbl_modpackSelection.Text = ProjetInfo.AppLanguage.Text("Search for a ", "Recherchez un modpack sur ") + platform + ProjetInfo.AppLanguage.Text(" modpack, choose a server version, then install it.", ", choisissez une version serveur puis installez-la.");
            AppendWorkflowMessage(chkBox_modpack.Checked ? ProjetInfo.AppLanguage.Text("Modpack mode enabled. Search online or select a local server folder.", "Mode modpack activé. Recherchez en ligne ou sélectionnez un dossier serveur local.") : ProjetInfo.AppLanguage.Text("Modpack mode disabled.", "Mode modpack désactivé."));
        }

        private void chkbox_map_CheckedChanged(object sender, EventArgs e)
        {
            if (chkbox_map.Checked && chkBox_modpack.Checked)
                chkBox_modpack.Checked = false;
            UpdateSelectionPanel();
        }

        private void btn_browseFolder_Click(object sender, EventArgs e)
        {
            using (var dialog = new FolderBrowserDialog())
            {
                dialog.Description = chkBox_modpack.Checked ? ProjetInfo.AppLanguage.Text("Select the modpack server folder.", "Sélectionnez le dossier serveur du modpack.") : ProjetInfo.AppLanguage.Text("Select the map folder.", "Sélectionnez le dossier de la carte.");
                dialog.ShowNewFolderButton = false;
                if (Directory.Exists(txtb_url.Text))
                    dialog.SelectedPath = txtb_url.Text;
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    txtb_url.Text = dialog.SelectedPath;
                    AppendWorkflowMessage(ProjetInfo.AppLanguage.Text("Selected local folder: ", "Dossier local sélectionné : ") + dialog.SelectedPath);
                }
            }
        }

        // Configure la version de la map, transfère son dossier puis ouvre le panneau serveur.
        private async void btn_versionsMap_Click(object sender, EventArgs e)
        {
            btn_versionsMap.Enabled = false;
            SetInstallationBusy(true, ProjetInfo.AppLanguage.Text("Installing the selected map...", "Installation de la carte sélectionnée..."));
            try
            {
                if (await ConfigureServerAsync() && await UploadSelectedFolderAsync())
                {
                    SetInstallationBusy(false);
                    await CompleteSetupAsync();
                }
            }
            finally
            {
                SetInstallationBusy(false);
                btn_versionsMap.Enabled = true;
            }
        }
    }

    [DataContract]
    internal sealed class FabricModInventory
    {
        [DataMember(Name = "formatVersion")]
        public int FormatVersion { get; set; }
        [DataMember(Name = "mods")]
        public List<FabricInventoryMod> Mods { get; set; } = new List<FabricInventoryMod>();
    }

    [DataContract]
    internal sealed class FabricInventoryMod
    {
        [DataMember(Name = "path")]
        public string Path { get; set; }
        [DataMember(Name = "sha256")]
        public string Sha256 { get; set; }
    }

    [DataContract]
    internal sealed class InstalledModpackMetadata
    {
        [DataMember(Name = "platform")]
        public string Platform { get; set; }
        [DataMember(Name = "projectId")]
        public string ProjectId { get; set; }
        [DataMember(Name = "title")]
        public string Title { get; set; }
        [DataMember(Name = "slug")]
        public string Slug { get; set; }
        [DataMember(Name = "searchQuery", EmitDefaultValue = false)]
        public string SearchQuery { get; set; }
        [DataMember(Name = "releaseId")]
        public string ReleaseId { get; set; }
        [DataMember(Name = "releaseName")]
        public string ReleaseName { get; set; }
    }

    internal sealed class ModpackRuntimeResolution
    {
        public string MinecraftVersion { get; set; }
        public string LoaderKind { get; set; }
        public string LoaderVersion { get; set; }
    }

    internal sealed class ModpackConflictRepairResult
    {
        public bool Changed { get; set; }
        public List<string> ModsToRemove { get; } = new List<string>();
        public HashSet<string> VerifiedMinecraftCompatibilityOverrides { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }

    internal sealed class ModpackModDescriptor
    {
        public string ModFile { get; set; }
        public string ModId { get; set; }
        public string Version { get; set; }
    }

    internal sealed class ModpackModDependency
    {
        public string ModFile { get; set; }
        public string ModId { get; set; }
        public string VersionRange { get; set; }
    }

    internal sealed class ModpackRuntimeRequirements
    {
        public int ModCount { get; set; }
        public int ForgeMetadataCount { get; set; }
        public int NeoForgeMetadataCount { get; set; }
        public string DetectedLoaderKind { get; set; }
        public List<ModpackModDescriptor> ModDescriptors { get; } = new List<ModpackModDescriptor>();
        public List<ModpackModDependency> RequiredModDependencies { get; } = new List<ModpackModDependency>();
        public List<ModpackVersionRequirement> MinecraftRequirements { get; } = new List<ModpackVersionRequirement>();
        public List<ModpackVersionRequirement> ForgeRequirements { get; } = new List<ModpackVersionRequirement>();
        public List<ModpackVersionRequirement> NeoForgeRequirements { get; } = new List<ModpackVersionRequirement>();
    }

    internal sealed class ModpackVersionRequirement
    {
        public string ModFile { get; set; }
        public string VersionRange { get; set; }
    }

    internal sealed class PreparedServerPack
    {
        public string ServerDirectory { get; set; }
        public List<string> InstallerScriptRelativePaths { get; set; } = new List<string>();
        public string LoaderKind { get; set; }
        public string LoaderVersion { get; set; }
        public bool RequiresGeneratedLoader { get; set; }
        public string WindowsInstaller { get; set; }
        public bool WindowsInstallerIs32Bit { get; set; }
    }

    internal sealed class ModpackSearchItem
    {
        public string Platform { get; set; }
        public string Id { get; set; }
        public string Title { get; set; }
        public string Slug { get; set; }
        public string Description { get; set; }
        public long Downloads { get; set; }

        public override string ToString()
        {
            return "[" + Platform + "] " + (Title ?? Slug ?? Id) + (Downloads > 0 ? " — " + FormatDownloads(Downloads) : string.Empty);
        }

        internal static string FormatDownloads(long count)
        {
            string number = count >= 1000000000 ? (count / 1e9).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " G"
                : count >= 1000000 ? (count / 1e6).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " M"
                : count >= 1000 ? (count / 1e3).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " k"
                : count.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return number + ProjetInfo.AppLanguage.Text(" downloads", " téléchargements");
        }
    }

    internal sealed class ModpackRelease
    {
        public string Id { get; set; }
        public string ReleaseName { get; set; }
        public List<string> GameVersions { get; set; }
        public string ArchiveUrl { get; set; }
        public string ArchiveName { get; set; }
        public long ArchiveSize { get; set; }
        public ModrinthHashes Hashes { get; set; }
        public long CurseForgeManifestFileId { get; set; }

        public override string ToString()
        {
            string gameVersion = GameVersions == null ? null : GameVersions.FirstOrDefault(version => Version.TryParse(version, out _));
            return (ReleaseName ?? Id) + (gameVersion == null ? string.Empty : " — Minecraft " + gameVersion);
        }
    }

    [DataContract]
    internal sealed class CurseForgeManifest
    {
        [DataMember(Name = "minecraft")]
        public CurseForgeManifestMinecraft Minecraft { get; set; }
        [DataMember(Name = "files")]
        public List<CurseForgeManifestFile> Files { get; set; }

        [IgnoreDataMember]
        public string MinecraftVersion { get { return Minecraft == null ? null : Minecraft.Version; } }
    }

    [DataContract]
    internal sealed class CurseForgeManifestMinecraft
    {
        [DataMember(Name = "version")]
        public string Version { get; set; }
        [DataMember(Name = "modLoaders")]
        public List<CurseForgeManifestLoader> ModLoaders { get; set; }
    }

    [DataContract]
    internal sealed class CurseForgeManifestLoader
    {
        [DataMember(Name = "id")]
        public string Id { get; set; }
        [DataMember(Name = "primary")]
        public bool Primary { get; set; }
    }

    [DataContract]
    internal sealed class CurseForgeManifestFile
    {
        [DataMember(Name = "projectID")]
        public long ProjectId { get; set; }
        [DataMember(Name = "fileID")]
        public long FileId { get; set; }
        [DataMember(Name = "required")]
        public bool? Required { get; set; }
    }

    [DataContract]
    internal sealed class CurseForgeResponse<T>
    {
        [DataMember(Name = "data")]
        public T Data { get; set; }
    }

    [DataContract]
    internal sealed class CurseForgeMod
    {
        [DataMember(Name = "id")]
        public long Id { get; set; }
        [DataMember(Name = "name")]
        public string Name { get; set; }
        [DataMember(Name = "slug")]
        public string Slug { get; set; }
        [DataMember(Name = "summary")]
        public string Summary { get; set; }
        [DataMember(Name = "downloadCount")]
        public double DownloadCount { get; set; }
    }

    [DataContract]
    internal sealed class CurseForgeFile
    {
        [DataMember(Name = "id")]
        public long Id { get; set; }
        [DataMember(Name = "displayName")]
        public string DisplayName { get; set; }
        [DataMember(Name = "fileName")]
        public string FileName { get; set; }
        [DataMember(Name = "fileLength")]
        public long FileLength { get; set; }
        [DataMember(Name = "downloadUrl")]
        public string DownloadUrl { get; set; }
        [DataMember(Name = "serverPackFileId")]
        public long? ServerPackFileId { get; set; }
        [DataMember(Name = "isServerPack")]
        public bool IsServerPack { get; set; }
        [DataMember(Name = "gameVersions")]
        public List<string> GameVersions { get; set; }
        [DataMember(Name = "hashes")]
        public List<CurseForgeHash> Hashes { get; set; }
    }

    [DataContract]
    internal sealed class CurseForgeHash
    {
        [DataMember(Name = "algo")]
        public int Algorithm { get; set; }
        [DataMember(Name = "value")]
        public string Value { get; set; }
    }

    [DataContract]
    internal sealed class ModrinthSearchResponse
    {
        [DataMember(Name = "hits")]
        public List<ModrinthProject> Hits { get; set; }
    }

    [DataContract]
    internal sealed class ModrinthProject
    {
        [DataMember(Name = "project_id")]
        public string ProjectId { get; set; }
        [DataMember(Name = "server_side")]
        public string ServerSide { get; set; }
        [DataMember(Name = "title")]
        public string Title { get; set;}
        [DataMember(Name = "slug")]
        public string Slug { get; set; }
        [DataMember(Name = "description")]
        public string Description { get; set; }
        [DataMember(Name = "downloads")]
        public long Downloads { get; set; }

        public override string ToString()
        {
            return Title ?? Slug ?? ProjectId;
        }
    }

    [DataContract]
    internal sealed class ModrinthVersion
    {
        [DataMember(Name = "id")]
        public string Id { get; set; }
        [DataMember(Name = "project_id")]
        public string ProjectId { get; set; }
        [DataMember(Name = "version_number")]
        public string VersionNumber { get; set;}
        [DataMember(Name = "version_type")]
        public string VersionType { get; set; }
        [DataMember(Name = "date_published")]
        public string DatePublished { get; set; }
        [DataMember(Name = "environment")]
        public string Environment { get; set; }
        [DataMember(Name = "game_versions")]
        public List<string> GameVersions { get; set; }
        [DataMember(Name = "loaders")]
        public List<string> Loaders { get; set; }
        [DataMember(Name = "files")]
        public List<ModrinthFile> Files { get; set; }
        [DataMember(Name = "dependencies")]
        public List<ModrinthDependency> Dependencies { get; set; }

        public override string ToString()
        {
            string minecraft = GameVersions == null || GameVersions.Count == 0 ? "Minecraft ?" : "Minecraft " + string.Join(", ", GameVersions.Take(3));
            return "v" + VersionNumber + " — " + minecraft;
        }
    }

    [DataContract]
    internal sealed class ModrinthDependency
    {
        [DataMember(Name = "dependency_type")]
        public string Type { get; set; }
    }

    [DataContract]
    internal sealed class ModrinthFile
    {
        [DataMember(Name = "url")]
        public string Url { get; set; }
        [DataMember(Name = "filename")]
        public string FileName { get; set; }
        [DataMember(Name = "primary")]
        public bool Primary { get; set; }
        [DataMember(Name = "size")]
        public long Size { get; set; }
        [DataMember(Name = "hashes")]
        public ModrinthHashes Hashes { get; set; }
    }

    [DataContract]
    internal sealed class ModrinthHashes
    {
        [DataMember(Name = "sha1")]
        public string Sha1 { get; set; }
        [DataMember(Name = "sha512")]
        public string Sha512 { get; set; }
        [DataMember(Name = "md5")]
        public string Md5 { get; set; }
    }

    [DataContract]
    internal sealed class ModrinthPackIndex
    {
        [DataMember(Name = "dependencies")]
        public ModrinthPackDependencies Dependencies { get; set; }
        [DataMember(Name = "files")]
        public List<ModrinthPackFile> Files { get; set; }
    }

    [DataContract]
    internal sealed class ModrinthPackDependencies
    {
        [DataMember(Name = "minecraft")]
        public string Minecraft { get; set; }
        [DataMember(Name = "fabric-loader")]
        public string Fabric { get; set; }
        [DataMember(Name = "forge")]
        public string Forge { get; set; }
        [DataMember(Name = "neoforge")]
        public string NeoForge { get; set; }
    }

    [DataContract]
    internal sealed class FabricInstallerVersion
    {
        [DataMember(Name = "version")]
        public string Version { get; set; }
        [DataMember(Name = "stable")]
        public bool Stable { get; set; }
    }

    [DataContract]
    internal sealed class FabricLoaderPair
    {
        [DataMember(Name = "loader")]
        public FabricInstallerVersion Loader { get; set; }
        [DataMember(Name = "intermediary")]
        public FabricInstallerVersion Intermediary { get; set; }
    }

    [DataContract]
    internal sealed class ModrinthPackFile
    {
        [DataMember(Name = "path")]
        public string Path { get; set; }
        [DataMember(Name = "downloads")]
        public List<string> Downloads { get; set; }
        [DataMember(Name = "fileSize")]
        public long FileSize { get; set; }
        [DataMember(Name = "hashes")]
        public ModrinthHashes Hashes { get; set; }
        [DataMember(Name = "env")]
        public ModrinthPackEnvironment Environment { get; set; }
    }

    [DataContract]
    internal sealed class ModrinthPackEnvironment
    {
        [DataMember(Name = "server")]
        public string Server { get; set; }
    }

    internal sealed class Form_ServerProperties : Form
    {
        private readonly string remoteDirectory;
        private readonly TextBox serverMotdInput;
        private readonly NumericUpDown maxPlayersInput;
        private readonly NumericUpDown maximumRamInput;
        private readonly NumericUpDown renderDistanceInput;
        private readonly NumericUpDown simulationDistanceInput;
        private readonly ComboBox difficultyInput;
        private readonly CheckBox commandBlocksInput;
        private readonly Button saveButton;
        private readonly Button deleteWorldButton;
        private readonly Label statusLabel;
        private readonly Label diskSizeLabel;
        private readonly CheckBox installRecommendedExtensions = new CheckBox();
        internal bool InstallRecommendedExtensions => installRecommendedExtensions.Checked;
        private string configuredWorldName = "world";
        private bool loading;
        private bool savingOrDeleting;

        public Form_ServerProperties(string remoteDirectory, bool initialSetup = false)
        {
            this.remoteDirectory = remoteDirectory;
            Text = ProjetInfo.AppLanguage.Text("Server properties", "Propriétés du serveur");
            ClientSize = new System.Drawing.Size(500, initialSetup ? 610 : 550);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;

            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 12,
                Padding = new Padding(16),
                AutoSize = false
            };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 48));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 52));
            for (int row = 0; row < 7; row++)
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, initialSetup ? 60 : 0));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));

            serverMotdInput = new TextBox { Dock = DockStyle.Fill, MaxLength = 256 };
            maxPlayersInput = new NumericUpDown { Minimum = 1, Maximum = 1000, Value = 20, Dock = DockStyle.Fill };
            maximumRamInput = new NumericUpDown { Minimum = 0.5M, Maximum = 256M, Increment = 0.5M, DecimalPlaces = 1, Value = 4M, Dock = DockStyle.Fill };
            renderDistanceInput = new NumericUpDown { Minimum = 2, Maximum = 32, Value = 10, Dock = DockStyle.Fill };
            simulationDistanceInput = new NumericUpDown { Minimum = 2, Maximum = 32, Value = 8, Dock = DockStyle.Fill };
            difficultyInput = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, FormattingEnabled = true };
            difficultyInput.Format += ProjetInfo.AppLanguage.FormatDifficulty;
            difficultyInput.Items.AddRange(new object[] { "peaceful", "easy", "normal", "hard" });
            difficultyInput.SelectedItem = "easy";
            commandBlocksInput = new CheckBox { Text = ProjetInfo.AppLanguage.Text("Enable command blocks", "Activer les blocs de commande"), AutoSize = true, Anchor = AnchorStyles.Left };
            statusLabel = new Label { Text = ProjetInfo.AppLanguage.Text("Loading current server properties...", "Chargement des propriétés du serveur..."), AutoEllipsis = true, Dock = DockStyle.Fill, TextAlign = System.Drawing.ContentAlignment.MiddleLeft };
            diskSizeLabel = new Label { Text = ProjetInfo.AppLanguage.Text("Calculating...", "Calcul en cours..."), AutoEllipsis = true, Dock = DockStyle.Fill, TextAlign = System.Drawing.ContentAlignment.MiddleLeft };
            deleteWorldButton = new Button { Text = ProjetInfo.AppLanguage.Text("Delete world save...", "Supprimer le monde..."), AutoSize = true, Anchor = AnchorStyles.Left, Enabled = false };
            saveButton = new Button { Text = ProjetInfo.AppLanguage.Text("Save and continue", "Enregistrer et continuer"), AutoSize = true, Anchor = AnchorStyles.Right };
            var cancelButton = new Button { Text = ProjetInfo.AppLanguage.Text("Cancel", "Annuler"), AutoSize = true, DialogResult = DialogResult.Cancel, Anchor = AnchorStyles.Right };
            var advancedButton = new Button { Text = ProjetInfo.AppLanguage.Text("Edit all properties...", "Modifier toutes les propriétés..."), AutoSize = true };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
            buttons.Controls.Add(saveButton);
            buttons.Controls.Add(cancelButton);
            buttons.Controls.Add(advancedButton);
            advancedButton.Click += (sender, e) =>
            {
                if (loading || savingOrDeleting)
                    return;
                if (MessageBox.Show(this, ProjetInfo.AppLanguage.Text("Saving in the full editor will reload these simple settings and discard their unsaved changes. Continue?", "L’enregistrement dans l’éditeur complet rechargera ces paramètres et annulera leurs modifications non enregistrées. Continuer ?"), ProjetInfo.AppLanguage.Text("Advanced properties", "Propriétés avancées"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                    return;
                using (var editor = AdvancedPropertiesEditor.ForRemote(remoteDirectory))
                    if (editor.ShowDialog(this) == DialogResult.OK)
                        LoadPropertiesAsync(this, EventArgs.Empty);
            };

            layout.Controls.Add(CreatePropertyLabel(ProjetInfo.AppLanguage.Text("Name in multiplayer list (MOTD)", "Nom dans la liste multijoueur (MOTD)")), 0, 0);
            layout.Controls.Add(serverMotdInput, 1, 0);
            layout.Controls.Add(CreatePropertyLabel(ProjetInfo.AppLanguage.Text("Maximum players", "Nombre maximal de joueurs")), 0, 1);
            layout.Controls.Add(maxPlayersInput, 1, 1);
            layout.Controls.Add(CreatePropertyLabel(ProjetInfo.AppLanguage.Text("Difficulty", "Difficulté")), 0, 2);
            layout.Controls.Add(difficultyInput, 1, 2);
            layout.Controls.Add(new Label { Text = ProjetInfo.AppLanguage.Text("Command blocks", "Blocs de commande"), AutoSize = true, Anchor = AnchorStyles.Left }, 0, 3);
            layout.Controls.Add(commandBlocksInput, 1, 3);
            layout.Controls.Add(CreatePropertyLabel(ProjetInfo.AppLanguage.Text("Maximum RAM (GiB)", "RAM maximale (Gio)")), 0, 4);
            layout.Controls.Add(maximumRamInput, 1, 4);
            layout.Controls.Add(CreatePropertyLabel(ProjetInfo.AppLanguage.Text("World render distance", "Distance d’affichage du monde")), 0, 5);
            layout.Controls.Add(renderDistanceInput, 1, 5);
            layout.Controls.Add(CreatePropertyLabel(ProjetInfo.AppLanguage.Text("Simulation distance", "Distance de simulation")), 0, 6);
            layout.Controls.Add(simulationDistanceInput, 1, 6);
            layout.Controls.Add(CreatePropertyLabel(ProjetInfo.AppLanguage.Text("Server files (GiB)", "Fichiers serveur (Gio)")), 0, 7);
            layout.Controls.Add(diskSizeLabel, 1, 7);
            layout.Controls.Add(deleteWorldButton, 0, 8);
            if (initialSetup)
            {
                var extensionsButton = new Button { Text = ProjetInfo.AppLanguage.Text("Recommended mods / plugins...", "Mods / plugins recommandés..."), AutoSize = true, Anchor = AnchorStyles.Right };
                extensionsButton.Click += (sender, e) =>
                {
                    if (loading || savingOrDeleting) return;
                    using (var dialog = new SetupExtensionsDialog(remoteDirectory)) dialog.ShowDialog(this);
                };
                layout.Controls.Add(extensionsButton, 1, 8);
                installRecommendedExtensions.Text = ProjetInfo.AppLanguage.Text("Automatically install compatible recommended extensions after saving (server must be stopped and detected).", "Installer automatiquement les extensions recommandées compatibles après l’enregistrement (serveur arrêté et détecté). ");
                installRecommendedExtensions.Dock = DockStyle.Fill;
                layout.Controls.Add(installRecommendedExtensions, 0, 9);
                layout.SetColumnSpan(installRecommendedExtensions, 2);
            }
            layout.Controls.Add(statusLabel, 0, 10);
            layout.SetColumnSpan(statusLabel, 2);
            layout.Controls.Add(buttons, 0, 11);
            layout.SetColumnSpan(buttons, 2);
            Controls.Add(layout);

            AcceptButton = saveButton;
            CancelButton = cancelButton;
            saveButton.Click += SaveButton_Click;
            deleteWorldButton.Click += DeleteWorldButton_Click;
            Shown += LoadPropertiesAsync;
            Shown += async (sender, e) => await RefreshDiskSizeAsync();
            FormClosing += (sender, e) => { if (savingOrDeleting && e.CloseReason == CloseReason.UserClosing) e.Cancel = true; };
            UiTheme.Apply(this);
        }

        private static Label CreatePropertyLabel(string text)
        {
            return new Label { Text = text, AutoSize = true, Anchor = AnchorStyles.Left };
        }

        private async Task RefreshDiskSizeAsync()
        {
            diskSizeLabel.Text = ProjetInfo.AppLanguage.Text("Calculating...", "Calcul en cours...");
            try
            {
                long kib = await Task.Run(() =>
                {
                    var connection = new ConnectionInfo(Form_connection.IP, Form_connection.Nom_serveur,
                        new PasswordAuthenticationMethod(Form_connection.Nom_serveur, Form_connection.MotDePasseGlobal)) { Timeout = TimeSpan.FromSeconds(15) };
                    using (var client = new SshClient(connection))
                    {
                        client.Connect();
                        using (var command = client.CreateCommand("du -sk --apparent-size -- " + QuoteRemotePath(remoteDirectory)))
                        {
                            command.CommandTimeout = TimeSpan.FromMinutes(2);
                            string output = command.Execute();
                            if (command.ExitStatus != 0)
                                throw new IOException(ProjetInfo.AppLanguage.Text("Could not measure server files: ", "Impossible de mesurer les fichiers serveur : ") + command.Error.Trim());
                            string value = output.Split(new[] { '\t', ' ', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                            if (!long.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out long result) || result < 0)
                                throw new InvalidDataException(ProjetInfo.AppLanguage.Text("Invalid disk usage response.", "Réponse d’utilisation du disque invalide."));
                            return result;
                        }
                    }
                });
                if (!IsDisposed && !Disposing)
                    diskSizeLabel.Text = (kib / 1048576d).ToString("0.000", System.Globalization.CultureInfo.CurrentCulture) + ProjetInfo.AppLanguage.Text(" GiB (file sizes)", " Gio (taille des fichiers)");
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !Disposing)
                    diskSizeLabel.Text = ProjetInfo.AppLanguage.Text("Unavailable: ", "Indisponible : ") + ex.Message;
            }
        }

        private async void LoadPropertiesAsync(object sender, EventArgs e)
        {
            loading = true;
            saveButton.Enabled = false;
            deleteWorldButton.Enabled = false;
            try
            {
                Tuple<Dictionary<string, string>, decimal, bool, decimal> settings = await Task.Run(DownloadProperties);
                if (IsDisposed || Disposing)
                    return;
                Dictionary<string, string> properties = settings.Item1;
                decimal allowedMaximumRam = GetAllowedMaximumRam(settings.Item4);
                decimal currentRam = settings.Item2;
                maximumRamInput.Maximum = Math.Max(maximumRamInput.Minimum, Math.Max(allowedMaximumRam, settings.Item3 ? currentRam : maximumRamInput.Minimum));
                maximumRamInput.Value = Math.Max(maximumRamInput.Minimum, Math.Min(maximumRamInput.Maximum, currentRam));
                maximumRamInput.Enabled = !settings.Item3 && allowedMaximumRam >= maximumRamInput.Minimum;

                configuredWorldName = properties.TryGetValue("level-name", out string worldName) && !string.IsNullOrWhiteSpace(worldName)
                    ? worldName
                    : "world";
                serverMotdInput.Text = properties.TryGetValue("motd", out string motd) ? motd : "A Minecraft Server";
                maxPlayersInput.Value = 20;
                difficultyInput.SelectedItem = "easy";
                commandBlocksInput.Checked = false;
                renderDistanceInput.Value = 10;
                simulationDistanceInput.Value = 8;
                if (properties.TryGetValue("max-players", out string maxPlayers) && int.TryParse(maxPlayers, out int parsedMaxPlayers))
                    maxPlayersInput.Value = Math.Max((int)maxPlayersInput.Minimum, Math.Min((int)maxPlayersInput.Maximum, parsedMaxPlayers));
                if (properties.TryGetValue("difficulty", out string difficulty)
                    && difficultyInput.Items.Contains(difficulty))
                    difficultyInput.SelectedItem = difficulty;
                if (properties.TryGetValue("enable-command-block", out string commandBlocks))
                    commandBlocksInput.Checked = string.Equals(commandBlocks, "true", StringComparison.OrdinalIgnoreCase);
                if (properties.TryGetValue("view-distance", out string renderDistance) && int.TryParse(renderDistance, out int parsedRenderDistance))
                    renderDistanceInput.Value = Math.Max((int)renderDistanceInput.Minimum, Math.Min((int)renderDistanceInput.Maximum, parsedRenderDistance));
                if (properties.TryGetValue("simulation-distance", out string simulationDistance) && int.TryParse(simulationDistance, out int parsedSimulationDistance))
                    simulationDistanceInput.Value = Math.Max((int)simulationDistanceInput.Minimum, Math.Min((int)simulationDistanceInput.Maximum, parsedSimulationDistance));
                statusLabel.Text = settings.Item3
                    ? currentRam > allowedMaximumRam
                        ? ProjetInfo.AppLanguage.Text("Server is running; RAM cannot be changed. Current allocation exceeds the safe host limit.", "Le serveur est en marche ; sa RAM ne peut pas être modifiée. L’allocation actuelle dépasse la limite sûre de l’hôte.")
                        : ProjetInfo.AppLanguage.Text("Server is running; RAM cannot be changed until it is stopped.", "Arrêtez le serveur pour modifier sa RAM.")
                    : allowedMaximumRam < maximumRamInput.Minimum
                        ? ProjetInfo.AppLanguage.Text("Host has less than 2 GiB of RAM; no safe server RAM allocation is available.", "L’hôte dispose de moins de 2 Gio de RAM ; aucune allocation sûre n’est disponible.")
                        : ProjetInfo.AppLanguage.Text("Maximum RAM: ", "RAM maximale : ") + allowedMaximumRam.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + ProjetInfo.AppLanguage.Text(" GiB (1.5 GiB reserved for Ubuntu).", " Gio (1,5 Gio réservés à Ubuntu).");
                deleteWorldButton.Enabled = true;
                saveButton.Enabled = true;
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !Disposing)
                {
                    statusLabel.Text = ProjetInfo.AppLanguage.Text("Could not load server settings.", "Impossible de charger les paramètres du serveur.");
                    MessageBox.Show(this, ProjetInfo.AppLanguage.Text("Could not load server settings: ", "Impossible de charger les paramètres du serveur : ") + ex.Message, ProjetInfo.AppLanguage.Text("Server properties", "Propriétés du serveur"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
            finally
            {
                loading = false;
            }
        }

        private Tuple<Dictionary<string, string>, decimal, bool, decimal> DownloadProperties()
        {
            var connectionInfo = new ConnectionInfo(
                Form_connection.IP,
                Form_connection.Nom_serveur,
                new PasswordAuthenticationMethod(Form_connection.Nom_serveur, Form_connection.MotDePasseGlobal));
            string propertiesPath = remoteDirectory.TrimEnd('/') + "/server.properties";
            string variablesPath = remoteDirectory.TrimEnd('/') + "/variables.txt";
            string jvmArgumentsPath = remoteDirectory.TrimEnd('/') + "/user_jvm_args.txt";
            var properties = new Dictionary<string, string>(StringComparer.Ordinal);
            string jvmArguments = string.Empty;
            bool usesVariables = false;
            using (var sftp = new SftpClient(connectionInfo))
            {
                sftp.Connect();
                if (sftp.Exists(propertiesPath))
                {
                    using (var stream = new MemoryStream())
                    {
                        sftp.DownloadFile(propertiesPath, stream);
                        using (var reader = new StringReader(Encoding.UTF8.GetString(stream.ToArray())))
                        {
                            string line;
                            while ((line = reader.ReadLine()) != null)
                            {
                                if (line.Length == 0 || line[0] == '#')
                                    continue;
                                int separator = line.IndexOf('=');
                                if (separator > 0)
                                    properties[line.Substring(0, separator)] = line.Substring(separator + 1);
                            }
                        }
                    }
                }

                usesVariables = sftp.Exists(variablesPath);
                string memoryPath = usesVariables ? variablesPath : jvmArgumentsPath;
                if (sftp.Exists(memoryPath))
                {
                    using (var stream = new MemoryStream())
                    {
                        sftp.DownloadFile(memoryPath, stream);
                        jvmArguments = Encoding.UTF8.GetString(stream.ToArray());
                    }
                }
                sftp.Disconnect();
            }

            bool serverRunning = IsServerRunning(connectionInfo);
            decimal totalHostRam = ReadTotalHostRam(connectionInfo);
            return Tuple.Create(properties, usesVariables ? ReadVariablesMaximumRam(jvmArguments) : ReadMaximumRam(jvmArguments), serverRunning, totalHostRam);
        }

        private static decimal ReadTotalHostRam(ConnectionInfo connectionInfo)
        {
            using (var client = new SshClient(connectionInfo))
            {
                client.Connect();
                var command = client.RunCommand("awk '/^MemTotal:/ { print $2; found=1; exit } END { if (!found) exit 1 }' /proc/meminfo");
                client.Disconnect();
                if (command.ExitStatus != 0 || !decimal.TryParse(command.Result.Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out decimal totalKiB) || totalKiB <= 0)
                    throw new InvalidOperationException(ProjetInfo.AppLanguage.Text("Could not determine the Ubuntu host's total physical memory: ", "Impossible de déterminer la mémoire physique totale de l’hôte Ubuntu : ") + command.Error);
                return totalKiB / 1024M / 1024M;
            }
        }

        private static decimal GetAllowedMaximumRam(decimal totalHostRam)
        {
            const decimal reservedRamGiB = 1.5M;
            decimal allocatableRam = totalHostRam - reservedRamGiB;
            if (allocatableRam < 0.5M)
                return 0M;
            return Math.Floor(allocatableRam * 2M) / 2M;
        }

        private static bool IsServerRunning(ConnectionInfo connectionInfo)
        {
            using (var client = new SshClient(connectionInfo))
            {
                client.Connect();
                var command = client.RunCommand("pgrep -u \"$(id -u)\" -f '[j]ava' >/dev/null");
                client.Disconnect();
                if (command.ExitStatus > 1)
                    throw new InvalidOperationException(ProjetInfo.AppLanguage.Text("Could not determine whether a Java server is running: ", "Impossible de déterminer si un serveur Java est en cours d’exécution : ") + command.Error);
                return command.ExitStatus == 0;
            }
        }

        private static decimal ReadMaximumRam(string jvmArguments)
        {
            Match match = Regex.Match(jvmArguments, @"(?m)^\s*-Xmx(?<amount>[0-9]+(?:\.[0-9]+)?)(?<unit>[MG])\s*$", RegexOptions.IgnoreCase);
            if (!match.Success || !decimal.TryParse(match.Groups["amount"].Value, System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out decimal amount))
                return 4M;

            decimal gib = string.Equals(match.Groups["unit"].Value, "M", StringComparison.OrdinalIgnoreCase) ? amount / 1024M : amount;
            return Math.Max(0.5M, Math.Min(256M, Math.Round(gib * 2M, MidpointRounding.AwayFromZero) / 2M));
        }

        private static Match GetVariablesJavaArgs(string variables)
        {
            MatchCollection assignments = Regex.Matches(variables, @"(?m)^[ \t]*JAVA_ARGS[ \t]*=");
            MatchCollection matches = Regex.Matches(variables, @"(?m)^(?<prefix>[ \t]*JAVA_ARGS[ \t]*=[ \t]*)(?:""(?<double>[^""\r\n]*)""|'(?<single>[^'\r\n]*)'|(?<unquoted>[^ \t\r\n#]+))(?<suffix>[ \t]*(?:#[^\r\n]*)?)(?=\r?$)");
            if (assignments.Count != 1 || matches.Count != 1)
                throw new InvalidDataException(ProjetInfo.AppLanguage.Text("variables.txt must contain one supported JAVA_ARGS assignment to manage RAM safely.", "variables.txt doit contenir une affectation JAVA_ARGS prise en charge pour gérer la RAM en sécurité."));
            Match match = matches[0];
            Group args = match.Groups["double"].Success ? match.Groups["double"] : match.Groups["single"].Success ? match.Groups["single"] : match.Groups["unquoted"];
            if (args.Value.IndexOfAny(new[] { '$', '`', '\\' }) >= 0)
                throw new InvalidDataException(ProjetInfo.AppLanguage.Text("JAVA_ARGS contains shell expressions that cannot be changed safely.", "JAVA_ARGS contient des expressions shell qui ne peuvent pas être modifiées en sécurité."));
            return match;
        }

        private static string GetVariablesArguments(Match assignment)
        {
            return assignment.Groups["double"].Success ? assignment.Groups["double"].Value
                : assignment.Groups["single"].Success ? assignment.Groups["single"].Value : assignment.Groups["unquoted"].Value;
        }

        private static decimal ReadVariablesMaximumRam(string variables)
        {
            string arguments = GetVariablesArguments(GetVariablesJavaArgs(variables));
            MatchCollection matches = Regex.Matches(arguments, @"(?<!\S)-Xmx(?<amount>[0-9]+(?:\.[0-9]+)?)(?<unit>[MG])(?=\s|$)", RegexOptions.IgnoreCase);
            MatchCollection maximumOptions = Regex.Matches(arguments, @"(?<!\S)-Xmx\S*", RegexOptions.IgnoreCase);
            MatchCollection initialOptions = Regex.Matches(arguments, @"(?<!\S)-Xms\S*", RegexOptions.IgnoreCase);
            if (matches.Count != 1 || maximumOptions.Count != 1 || initialOptions.Count > 1
                || (initialOptions.Count == 1 && !Regex.IsMatch(initialOptions[0].Value, @"^-Xms[0-9]+(?:\.[0-9]+)?[MG]$", RegexOptions.IgnoreCase)))
                throw new InvalidDataException(ProjetInfo.AppLanguage.Text("variables.txt must contain one -Xmx value and at most one -Xms value in JAVA_ARGS, in M or G.", "variables.txt doit contenir une valeur -Xmx et au plus une valeur -Xms dans JAVA_ARGS, en M ou G."));
            if (!decimal.TryParse(matches[0].Groups["amount"].Value, System.Globalization.NumberStyles.AllowDecimalPoint,
                System.Globalization.CultureInfo.InvariantCulture, out decimal amount) || amount <= 0)
                throw new InvalidDataException(ProjetInfo.AppLanguage.Text("The -Xmx value in variables.txt is invalid.", "La valeur -Xmx dans variables.txt est invalide."));
            return ReadMaximumRam(matches[0].Value);
        }

        private static string UpdateVariablesRam(string variables, decimal maximumRam)
        {
            Match assignment = GetVariablesJavaArgs(variables);
            ReadVariablesMaximumRam(variables);
            Group args = assignment.Groups["double"].Success ? assignment.Groups["double"] : assignment.Groups["single"].Success ? assignment.Groups["single"] : assignment.Groups["unquoted"];
            string maximum = decimal.ToInt32(maximumRam * 1024M).ToString(System.Globalization.CultureInfo.InvariantCulture) + "M";
            string initial = decimal.ToInt32(Math.Min(1M, maximumRam) * 1024M).ToString(System.Globalization.CultureInfo.InvariantCulture) + "M";
            string updated = Regex.Replace(args.Value, @"(?<!\S)-Xmx[0-9]+(?:\.[0-9]+)?[MG](?=\s|$)", "-Xmx" + maximum, RegexOptions.IgnoreCase);
            updated = Regex.Replace(updated, @"(?<!\S)-Xms[0-9]+(?:\.[0-9]+)?[MG](?=\s|$)", "-Xms" + initial, RegexOptions.IgnoreCase);
            return variables.Substring(0, args.Index) + updated + variables.Substring(args.Index + args.Length);
        }

        private async void DeleteWorldButton_Click(object sender, EventArgs e)
        {
            if (loading)
                return;

            string worldName = configuredWorldName;
            if (!IsValidWorldName(worldName))
            {
                MessageBox.Show(this, ProjetInfo.AppLanguage.Text("The configured world name is invalid, so its save cannot be deleted safely.", "Le nom du monde configuré est invalide ; sa sauvegarde ne peut pas être supprimée en sécurité."), ProjetInfo.AppLanguage.Text("Delete world save", "Supprimer le monde"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (MessageBox.Show(this,
                string.Format(ProjetInfo.AppLanguage.Text("Permanently delete the save folder '{0}'? This cannot be undone. The server must be stopped.", "Supprimer définitivement le dossier de sauvegarde '{0}' ? Cette action est irréversible. Le serveur doit être arrêté."), worldName),
                ProjetInfo.AppLanguage.Text("Delete world save", "Supprimer le monde"),
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning) != DialogResult.Yes)
                return;

            savingOrDeleting = true;
            deleteWorldButton.Enabled = false;
            saveButton.Enabled = false;
            statusLabel.Text = ProjetInfo.AppLanguage.Text("Checking server status and deleting the world save...", "Vérification du serveur et suppression du monde...");
            try
            {
                await Task.Run(() => DeleteWorldSave(worldName));
                statusLabel.Text = ProjetInfo.AppLanguage.Text("World save deletion request completed. If the folder did not exist, nothing was changed.", "Demande de suppression terminée. Si le dossier n’existait pas, rien n’a été modifié.");
                await RefreshDiskSizeAsync();
            }
            catch (Exception ex)
            {
                statusLabel.Text = ProjetInfo.AppLanguage.Text("Could not delete the world save.", "Impossible de supprimer le monde.");
                MessageBox.Show(this, ProjetInfo.AppLanguage.Text("Could not delete the world save: ", "Impossible de supprimer le monde : ") + ex.Message, ProjetInfo.AppLanguage.Text("Delete world save", "Supprimer le monde"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                savingOrDeleting = false;
                if (!IsDisposed)
                {
                    deleteWorldButton.Enabled = true;
                    saveButton.Enabled = true;
                }
            }
        }

        private void DeleteWorldSave(string worldName)
        {
            var connectionInfo = new ConnectionInfo(
                Form_connection.IP,
                Form_connection.Nom_serveur,
                new PasswordAuthenticationMethod(Form_connection.Nom_serveur, Form_connection.MotDePasseGlobal));
            if (IsServerRunning(connectionInfo))
                throw new InvalidOperationException(ProjetInfo.AppLanguage.Text("Stop the server before deleting its world save.", "Arrêtez le serveur avant de supprimer la sauvegarde de son monde."));

            string worldPath = remoteDirectory.TrimEnd('/') + "/" + worldName;
            string quotedPath = QuoteRemotePath(worldPath);
            using (var client = new SshClient(connectionInfo))
            {
                client.Connect();
                var command = client.RunCommand("if [ -e " + quotedPath + " ] || [ -L " + quotedPath + " ]; then rm -rf -- " + quotedPath + "; fi");
                client.Disconnect();
                if (command.ExitStatus != 0)
                    throw new InvalidOperationException(ProjetInfo.AppLanguage.Text("The remote delete command failed: ", "La commande de suppression distante a échoué : ") + command.Error);
            }
        }

        private static string QuoteRemotePath(string path)
        {
            return "'" + path.Replace("'", "'\\''") + "'";
        }

        private async void SaveButton_Click(object sender, EventArgs e)
        {
            if (loading || difficultyInput.SelectedItem == null)
                return;

            string worldName = configuredWorldName;
            int maxPlayers = (int)maxPlayersInput.Value;
            string serverMotd = serverMotdInput.Text.Trim();
            if (serverMotd.Length == 0)
                serverMotd = "A Minecraft Server";
            string difficulty = (string)difficultyInput.SelectedItem;
            bool enableCommandBlocks = commandBlocksInput.Checked;
            decimal maximumRam = maximumRamInput.Value;
            int renderDistance = (int)renderDistanceInput.Value;
            int simulationDistance = (int)simulationDistanceInput.Value;
            savingOrDeleting = true;
            saveButton.Enabled = false;
            deleteWorldButton.Enabled = false;
            statusLabel.Text = ProjetInfo.AppLanguage.Text("Saving server properties...", "Enregistrement des propriétés du serveur...");
            try
            {
                await Task.Run(() => UploadProperties(worldName, serverMotd, maxPlayers, difficulty, enableCommandBlocks, maximumRam, renderDistance, simulationDistance));
                savingOrDeleting = false;
                DialogResult = DialogResult.OK;
                Close();
            }
            catch (Exception ex)
            {
                statusLabel.Text = ProjetInfo.AppLanguage.Text("Could not save server settings.", "Impossible d’enregistrer les paramètres du serveur.");
                MessageBox.Show(this, ProjetInfo.AppLanguage.Text("Could not save server settings: ", "Impossible d’enregistrer les paramètres du serveur : ") + ex.Message, ProjetInfo.AppLanguage.Text("Server properties", "Propriétés du serveur"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                savingOrDeleting = false;
                if (!IsDisposed)
                {
                    saveButton.Enabled = true;
                    deleteWorldButton.Enabled = true;
                }
            }
        }

        private static bool IsValidWorldName(string worldName)
        {
            if (string.IsNullOrWhiteSpace(worldName) || worldName == "." || worldName == "..")
                return false;

            return worldName.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
                && worldName.IndexOf('/') < 0
                && worldName.IndexOf('\\') < 0
                && !worldName.Any(char.IsControl);
        }

        private void UploadProperties(string worldName, string serverMotd, int maxPlayers, string difficulty, bool enableCommandBlocks, decimal maximumRam, int renderDistance, int simulationDistance)
        {
            var connectionInfo = new ConnectionInfo(
                Form_connection.IP,
                Form_connection.Nom_serveur,
                new PasswordAuthenticationMethod(Form_connection.Nom_serveur, Form_connection.MotDePasseGlobal));
            bool serverRunning = IsServerRunning(connectionInfo);
            decimal allowedMaximumRam = GetAllowedMaximumRam(ReadTotalHostRam(connectionInfo));
            string propertiesPath = remoteDirectory.TrimEnd('/') + "/server.properties";
            string variablesPath = remoteDirectory.TrimEnd('/') + "/variables.txt";
            string jvmArgumentsPath = remoteDirectory.TrimEnd('/') + "/user_jvm_args.txt";
            using (var sftp = new SftpClient(connectionInfo))
            {
                sftp.Connect();
                string jvmArguments = string.Empty;
                bool usesVariables = sftp.Exists(variablesPath);
                string memoryPath = usesVariables ? variablesPath : jvmArgumentsPath;
                bool hasJvmArguments = sftp.Exists(memoryPath);
                if (hasJvmArguments)
                {
                    using (var stream = new MemoryStream())
                    {
                        sftp.DownloadFile(memoryPath, stream);
                        jvmArguments = Encoding.UTF8.GetString(stream.ToArray());
                    }
                }

                decimal currentRam = usesVariables ? ReadVariablesMaximumRam(jvmArguments) : ReadMaximumRam(jvmArguments);
                bool hasMaximumRamArgument = usesVariables || Regex.IsMatch(jvmArguments, @"(?m)^\s*-Xmx[0-9]+[MG]\s*$", RegexOptions.IgnoreCase);
                if (maximumRam != currentRam && (allowedMaximumRam < maximumRamInput.Minimum || maximumRam > allowedMaximumRam))
                    throw new InvalidOperationException(ProjetInfo.AppLanguage.Text("The requested RAM exceeds the safe host limit of ", "La RAM demandée dépasse la limite sûre de l’hôte de ") + allowedMaximumRam.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + ProjetInfo.AppLanguage.Text(" GiB, after reserving 1.5 GiB for Ubuntu.", " Gio, après réservation de 1,5 Gio pour Ubuntu."));
                if (serverRunning && maximumRam != currentRam)
                    throw new InvalidOperationException(ProjetInfo.AppLanguage.Text("Stop the Minecraft server before changing its RAM allocation.", "Arrêtez le serveur Minecraft avant de modifier son allocation de RAM."));
                if (!serverRunning && usesVariables && maximumRam != currentRam)
                {
                    string updatedVariables = UpdateVariablesRam(jvmArguments, maximumRam);
                    using (var upload = new MemoryStream(Encoding.UTF8.GetBytes(updatedVariables)))
                        sftp.UploadFile(upload, variablesPath, true);
                }
                else if (!serverRunning && !usesVariables && (!hasJvmArguments || !hasMaximumRamArgument || maximumRam != currentRam))
                {
                    var jvmLines = new List<string>();
                    using (var reader = new StringReader(jvmArguments))
                    {
                        string line;
                        while ((line = reader.ReadLine()) != null)
                            if (!Regex.IsMatch(line, @"^\s*-Xm[sx][0-9]+(?:\.[0-9]+)?[kKmMgG]?\s*$"))
                                jvmLines.Add(line);
                    }

                    string maximum = decimal.ToInt32(maximumRam * 1024M).ToString(System.Globalization.CultureInfo.InvariantCulture) + "M";
                    string initial = decimal.ToInt32(Math.Min(1M, maximumRam) * 1024M).ToString(System.Globalization.CultureInfo.InvariantCulture) + "M";
                    jvmLines.Insert(0, "-Xmx" + maximum);
                    jvmLines.Insert(0, "-Xms" + initial);
                    using (var upload = new MemoryStream(Encoding.UTF8.GetBytes(string.Join("\n", jvmLines) + "\n")))
                        sftp.UploadFile(upload, jvmArgumentsPath, true);
                }

                var lines = new List<string>();
                if (sftp.Exists(propertiesPath))
                {
                    using (var stream = new MemoryStream())
                    {
                        sftp.DownloadFile(propertiesPath, stream);
                        using (var reader = new StringReader(Encoding.UTF8.GetString(stream.ToArray())))
                        {
                            string line;
                            while ((line = reader.ReadLine()) != null)
                                lines.Add(line);
                        }
                    }
                }

                SetProperty(lines, "level-name", worldName);
                SetProperty(lines, "motd", serverMotd);
                SetProperty(lines, "max-players", maxPlayers.ToString(System.Globalization.CultureInfo.InvariantCulture));
                SetProperty(lines, "difficulty", difficulty);
                SetProperty(lines, "enable-command-block", enableCommandBlocks ? "true" : "false");
                SetProperty(lines, "view-distance", renderDistance.ToString(System.Globalization.CultureInfo.InvariantCulture));
                SetProperty(lines, "simulation-distance", simulationDistance.ToString(System.Globalization.CultureInfo.InvariantCulture));
                string contents = string.Join("\n", lines) + "\n";
                using (var upload = new MemoryStream(Encoding.UTF8.GetBytes(contents)))
                    sftp.UploadFile(upload, propertiesPath, true);
                sftp.Disconnect();
            }
        }

        private static void SetProperty(List<string> lines, string key, string value)
        {
            string prefix = key + "=";
            bool found = false;
            for (int index = 0; index < lines.Count; index++)
            {
                if (!lines[index].StartsWith(prefix, StringComparison.Ordinal))
                    continue;
                if (!found)
                {
                    lines[index] = prefix + value;
                    found = true;
                }
                else
                {
                    lines.RemoveAt(index--);
                }
            }

            if (!found)
                lines.Add(prefix + value);
        }
    }
}
