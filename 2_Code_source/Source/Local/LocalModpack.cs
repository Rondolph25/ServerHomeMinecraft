using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ProjetInfo
{
    internal sealed class FormeInstallationServeurLocale : Form
    {
        private static readonly HttpClient Client = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        private readonly string serveur;
        private readonly Action<Form> naviguer;
        private readonly ComboBox plateforme = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly TextBox recherche = new TextBox();
        private readonly TextBox cleCurseForge = new TextBox { UseSystemPasswordChar = true };
        private readonly Button enregistrerCle = new Button { Text = AppLanguage.Text("Save CurseForge API Key", "Enregistrer la clé API CurseForge"), Dock = DockStyle.Fill };
        private readonly Button rechercherBouton = new Button { Text = AppLanguage.Text("Search", "Rechercher"), Dock = DockStyle.Fill };
        private readonly ListBox projets = new ListBox();
        private readonly ComboBox versions = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly Button installerBouton = new Button { Text = AppLanguage.Text("Install / Update", "Installer / Mettre à jour") };
        private readonly TextBox source = new TextBox();
        private readonly Button choisirSource = new Button { Text = AppLanguage.Text("Choose Archive...", "Choisir une archive..."), Dock = DockStyle.Fill };
        private readonly Button choisirDossier = new Button { Text = AppLanguage.Text("Choose Folder...", "Choisir un dossier..."), Dock = DockStyle.Fill };
        private readonly Button importerBouton = new Button { Text = AppLanguage.Text("Install Source", "Installer la source"), Dock = DockStyle.Fill };
        private readonly ComboBox versionVanilla = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly Button mettreAJourVanilla = new Button { Text = AppLanguage.Text("Update Vanilla", "Mettre à jour Vanilla"), Dock = DockStyle.Fill };
        private readonly Dictionary<string, string> urlsVersionsVanilla = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Label etat = new Label { AutoEllipsis = true, Text = AppLanguage.Text("Choose a modpack or local source.", "Choisissez un modpack ou une source locale.") };
        private readonly RichTextBox journal = new RichTextBox { ReadOnly = true, WordWrap = false };
        private readonly ProgressBar progression = new ProgressBar();
        private readonly List<ModpackSearchItem> resultats = new List<ModpackSearchItem>();
        private string cleApi;
        private bool operationEnCours;
        private bool installationTerminee;

        public FormeInstallationServeurLocale(string serverDirectory, Action<Form> navigate)
        {
            serveur = Path.GetFullPath(serverDirectory);
            naviguer = navigate ?? throw new ArgumentNullException(nameof(navigate));
            try
            {
                cleApi = AppDataPaths.LoadCurseForgeApiKey();
            }
            catch (Exception ex)
            {
                cleApi = string.Empty;
                MessageBox.Show(AppLanguage.Text("The saved CurseForge API key could not be read: ", "Impossible de lire la clé API CurseForge enregistrée : ") + ex.Message, AppLanguage.Text("CurseForge API Key", "Clé API CurseForge"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            Text = AppLanguage.Text("Install or Update - ", "Installer ou mettre à jour - ") + Path.GetFileName(serveur);
            ClientSize = new Size(900, 720);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;

            var retour = new Button { Text = AppLanguage.Text("Back", "Retour"), Dock = DockStyle.Top, Height = 38, Name = "btn_retour" };
            retour.Click += (s, e) => Close();
            var titre = new Label { Text = AppLanguage.Text("Install / Update Local Server", "Installer / Mettre à jour le serveur local"), Dock = DockStyle.Top, Height = 48, Font = new Font("Segoe UI", 16, FontStyle.Bold), TextAlign = ContentAlignment.MiddleCenter };
            var recherchePanel = new TableLayoutPanel { Dock = DockStyle.Top, Height = 136, ColumnCount = 3, RowCount = 3, Padding = new Padding(8) };
            recherchePanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 140));
            recherchePanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            recherchePanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 180));
            recherchePanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            recherchePanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            recherchePanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            plateforme.Items.AddRange(new object[] { "CurseForge", "Modrinth" });
            plateforme.SelectedIndex = 0;
            recherchePanel.Controls.Add(MakeLabel(AppLanguage.Text("Platform", "Plateforme")), 0, 0);
            recherchePanel.Controls.Add(plateforme, 1, 0);
            recherchePanel.Controls.Add(MakeLabel(AppLanguage.Text("Search", "Rechercher")), 0, 1);
            recherchePanel.Controls.Add(recherche, 1, 1);
            recherchePanel.Controls.Add(rechercherBouton, 2, 1);
            recherchePanel.Controls.Add(MakeLabel(AppLanguage.Text("API Key", "Clé API")), 0, 2);
            recherchePanel.Controls.Add(cleCurseForge, 1, 2);
            recherchePanel.Controls.Add(enregistrerCle, 2, 2);
            rechercheBoutonClick();
            var sourcePanel = new TableLayoutPanel { Dock = DockStyle.Top, Height = 136, Padding = new Padding(8), ColumnCount = 4, RowCount = 3 };
            sourcePanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            sourcePanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130));
            sourcePanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 145));
            sourcePanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 165));
            sourcePanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            sourcePanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            sourcePanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            var sourceLabel = MakeLabel(AppLanguage.Text("Install from a server folder, archive, or HTTPS URL:", "Installer depuis un dossier de serveur, une archive ou une URL HTTPS :"));
            sourcePanel.Controls.Add(sourceLabel, 0, 0);
            sourcePanel.SetColumnSpan(sourceLabel, 4);
            sourcePanel.Controls.Add(source, 0, 1);
            sourcePanel.Controls.Add(choisirSource, 1, 1);
            sourcePanel.Controls.Add(choisirDossier, 2, 1);
            sourcePanel.Controls.Add(importerBouton, 3, 1);
            sourcePanel.Controls.Add(versionVanilla, 0, 2);
            sourcePanel.Controls.Add(mettreAJourVanilla, 3, 2);
            var packPanel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8) };
            projets.Dock = DockStyle.Fill;
            versions.Dock = DockStyle.Bottom;
            versions.Height = 30;
            installerBouton.Dock = DockStyle.Bottom;
            installerBouton.Height = 36;
            etat.Dock = DockStyle.Bottom;
            etat.Height = 28;
            progression.Dock = DockStyle.Bottom;
            progression.Height = 16;
            journal.Dock = DockStyle.Bottom;
            journal.Height = 116;
            packPanel.Controls.Add(projets);
            packPanel.Controls.Add(journal);
            packPanel.Controls.Add(progression);
            packPanel.Controls.Add(etat);
            packPanel.Controls.Add(installerBouton);
            packPanel.Controls.Add(versions);
            Controls.Add(packPanel);
            Controls.Add(sourcePanel);
            Controls.Add(recherchePanel);
            Controls.Add(titre);
            Controls.Add(retour);

            cleCurseForge.Text = cleApi;
            choisirDossier.Click += ChoisirDossier_Click;
            rechercherBouton.Click += async (s, e) => await RechercherModpacksAsync();
            enregistrerCle.Click += EnregistrerCle_Click;
            plateforme.SelectedIndexChanged += (s, e) => MettreAJourCleApi();
            projets.SelectedIndexChanged += async (s, e) => await ChargerVersionsAsync();
            installerBouton.Click += async (s, e) => await InstallerVersionMarketplaceAsync();
            choisirSource.Click += ChoisirSource_Click;
            importerBouton.Click += async (s, e) => await InstallerSourceLocaleAsync();
            mettreAJourVanilla.Click += async (s, e) => await MettreAJourVersionVanillaAsync();
            Shown += async (s, e) => await ChargerVersionsVanillaAsync();
            UiTheme.Apply(this, preserveTextColors: true);
            journal.BackColor = Color.FromArgb(20, 24, 30);
            journal.ForeColor = Color.Gainsboro;
            journal.Font = new Font("Consolas", 9);
            MettreAJourCleApi();
        }

        private void rechercheBoutonClick()
        {
            if (!Client.DefaultRequestHeaders.UserAgent.Any(agent => agent.Product != null && agent.Product.Name == "ServerHomeMinecraft"))
                Client.DefaultRequestHeaders.UserAgent.ParseAdd("ServerHomeMinecraft/1.0 (local server installer)");
        }

        private static Label MakeLabel(string text)
        {
            return new Label { Text = text, AutoSize = true, Anchor = AnchorStyles.Left, TextAlign = ContentAlignment.MiddleLeft };
        }

        private void MettreAJourCleApi()
        {
            bool curseForge = plateforme.SelectedIndex == 0;
            cleCurseForge.Enabled = curseForge;
            enregistrerCle.Enabled = curseForge;
            cleCurseForge.Visible = curseForge;
            enregistrerCle.Visible = curseForge;
        }

        private void EnregistrerCle_Click(object sender, EventArgs e)
        {
            try
            {
                AppDataPaths.SaveCurseForgeApiKey(cleCurseForge.Text);
                cleApi = AppDataPaths.LoadCurseForgeApiKey();
                EcrireJournal(AppLanguage.Text("CurseForge API key saved for this Windows account.", "Clé API CurseForge enregistrée pour ce compte Windows."));
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, AppLanguage.Text("Could not save the CurseForge API key: ", "Impossible d’enregistrer la clé API CurseForge : ") + ex.Message, AppLanguage.Text("API Key", "Clé API"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private async Task RechercherModpacksAsync()
        {
            string query = recherche.Text.Trim();
            bool curseForge = plateforme.SelectedIndex == 0;
            if (query.Length < 2)
            {
                MessageBox.Show(this, AppLanguage.Text("Enter at least two characters to search.", "Saisissez au moins deux caractères pour lancer la recherche."), AppLanguage.Text("Modpack Search", "Recherche de modpack"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (curseForge && string.IsNullOrWhiteSpace(cleApi))
            {
                MessageBox.Show(this, AppLanguage.Text("Save a CurseForge API key before searching this platform.", "Enregistrez une clé API CurseForge avant de rechercher sur cette plateforme."), AppLanguage.Text("API Key Required", "Clé API requise"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            rechercherBouton.Enabled = false;
            projets.Items.Clear();
            versions.Items.Clear();
            resultats.Clear();
            etat.Text = AppLanguage.Text("Searching...", "Recherche en cours…");
            try
            {
                if (curseForge)
                {
                    string uri = "https://api.curseforge.com/v1/mods/search?gameId=432&classId=4471&searchFilter=" + Uri.EscapeDataString(query) + "&sortField=2&sortOrder=desc&pageSize=20&index=0";
                    CurseForgeResponse<List<CurseForgeMod>> response = await LireCurseForgeAsync<List<CurseForgeMod>>(uri, cleApi);
                    resultats.AddRange((response.Data ?? new List<CurseForgeMod>()).Select(mod => new ModpackSearchItem { Platform = "CurseForge", Id = mod.Id.ToString(), Title = mod.Name, Slug = mod.Slug }));
                }
                else
                {
                    string uri = "https://api.modrinth.com/v2/search?query=" + Uri.EscapeDataString(query) + "&facets=%5B%5B%22project_type%3Amodpack%22%5D%5D&limit=20&index=relevance";
                    ModrinthSearchResponse response = await LireModrinthAsync<ModrinthSearchResponse>(uri);
                    resultats.AddRange((response.Hits ?? new List<ModrinthProject>()).Select(project => new ModpackSearchItem { Platform = "Modrinth", Id = project.ProjectId, Title = project.Title, Slug = project.Slug }));
                }
                foreach (ModpackSearchItem project in resultats)
                    projets.Items.Add(project);
                etat.Text = resultats.Count == 0 ? AppLanguage.Text("No modpacks found.", "Aucun modpack trouvé.") : resultats.Count + AppLanguage.Text(" result(s). Select a project.", " résultat(s). Sélectionnez un projet.");
            }
            catch (Exception ex)
            {
                etat.Text = AppLanguage.Text("Search failed.", "Échec de la recherche.");
                EcrireJournal(AppLanguage.Text("Search error: ", "Erreur de recherche : ") + ex.Message);
                MessageBox.Show(this, AppLanguage.Text("Search failed: ", "Échec de la recherche : ") + ex.Message, AppLanguage.Text("Modpack Search", "Recherche de modpack"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                rechercherBouton.Enabled = true;
            }
        }

        private async Task ChargerVersionsAsync()
        {
            ModpackSearchItem project = projets.SelectedItem as ModpackSearchItem;
            versions.Items.Clear();
            installerBouton.Enabled = false;
            if (project == null)
                return;
            projets.Enabled = false;
            etat.Text = AppLanguage.Text("Loading server pack versions...", "Chargement des versions du pack serveur...");
            try
            {
                List<ModpackRelease> releases;
                if (project.Platform == "CurseForge")
                {
                    string uri = "https://api.curseforge.com/v1/mods/" + Uri.EscapeDataString(project.Id) + "/files?pageSize=50&index=0";
                    CurseForgeResponse<List<CurseForgeFile>> response = await LireCurseForgeAsync<List<CurseForgeFile>>(uri, cleApi);
                    releases = new List<ModpackRelease>();
                    foreach (CurseForgeFile file in response.Data ?? new List<CurseForgeFile>())
                    {
                        long serverFileId = file.ServerPackFileId.GetValueOrDefault();
                        if (serverFileId <= 0 && file.IsServerPack)
                            serverFileId = file.Id;
                        if (serverFileId <= 0)
                            continue;
                        CurseForgeFile serverFile = serverFileId == file.Id ? file
                            : (await LireCurseForgeAsync<CurseForgeFile>("https://api.curseforge.com/v1/mods/" + Uri.EscapeDataString(project.Id) + "/files/" + serverFileId, cleApi)).Data;
                        if (serverFile == null)
                            continue;
                        if (string.IsNullOrWhiteSpace(serverFile.DownloadUrl))
                            serverFile.DownloadUrl = (await LireCurseForgeAsync<string>("https://api.curseforge.com/v1/mods/" + Uri.EscapeDataString(project.Id) + "/files/" + serverFile.Id + "/download-url", cleApi)).Data;
                        if (string.IsNullOrWhiteSpace(serverFile.DownloadUrl) || !serverFile.FileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                            continue;
                        releases.Add(new ModpackRelease { Id = serverFile.Id.ToString(), ReleaseName = serverFile.DisplayName ?? serverFile.FileName, ArchiveUrl = serverFile.DownloadUrl, ArchiveName = serverFile.FileName, ArchiveSize = serverFile.FileLength });
                    }
                }
                else
                {
                    List<ModrinthVersion> available = await LireModrinthAsync<List<ModrinthVersion>>("https://api.modrinth.com/v2/project/" + Uri.EscapeDataString(project.Id) + "/version");
                    releases = (available ?? new List<ModrinthVersion>())
                        .Where(version => !string.Equals(version.Environment, "client_only", StringComparison.OrdinalIgnoreCase))
                        .Select(version => version.Files == null ? null : version.Files.FirstOrDefault(file => file.Primary && SupportedArchive(file.FileName)) ?? version.Files.FirstOrDefault(file => SupportedArchive(file.FileName)))
                        .Where(file => file != null && !string.IsNullOrWhiteSpace(file.Url))
                        .Select(file => new ModpackRelease { Id = file.FileName, ReleaseName = file.FileName, ArchiveUrl = file.Url, ArchiveName = file.FileName, ArchiveSize = file.Size, Hashes = file.Hashes })
                        .ToList();
                }

                foreach (ModpackRelease release in releases)
                    versions.Items.Add(release);
                if (versions.Items.Count > 0)
                    versions.SelectedIndex = 0;
                installerBouton.Enabled = versions.SelectedItem != null;
                etat.Text = versions.Items.Count == 0 ? AppLanguage.Text("No server pack archive is available for this project.", "Aucune archive de pack serveur disponible pour ce projet.") : versions.Items.Count + AppLanguage.Text(" server version(s) available.", " version(s) de serveur disponible(s).");
            }
            catch (Exception ex)
            {
                etat.Text = AppLanguage.Text("Could not load versions.", "Impossible de charger les versions.");
                EcrireJournal(AppLanguage.Text("Version loading error: ", "Erreur de chargement des versions : ") + ex.Message);
                MessageBox.Show(this, AppLanguage.Text("Could not load versions: ", "Impossible de charger les versions : ") + ex.Message, AppLanguage.Text("Modpack Versions", "Versions du modpack"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                projets.Enabled = true;
            }
        }

        private async Task ChargerVersionsVanillaAsync()
        {
            mettreAJourVanilla.Enabled = false;
            etat.Text = AppLanguage.Text("Loading official Minecraft versions...", "Chargement des versions officielles de Minecraft...");
            try
            {
                string manifest = await Client.GetStringAsync("https://launchermeta.mojang.com/mc/game/version_manifest.json");
                foreach (Match match in Regex.Matches(manifest, "\\\"id\\\"\\s*:\\s*\\\"([^\\\"]+)\\\"\\s*,\\s*\\\"type\\\"\\s*:\\s*\\\"release\\\"\\s*,\\s*\\\"url\\\"\\s*:\\s*\\\"([^\\\"]+)\\\""))
                {
                    urlsVersionsVanilla[match.Groups[1].Value] = match.Groups[2].Value;
                    versionVanilla.Items.Add(match.Groups[1].Value);
                }
                if (versionVanilla.Items.Count > 0)
                    versionVanilla.SelectedIndex = 0;
                etat.Text = versionVanilla.Items.Count == 0 ? AppLanguage.Text("No official releases found.", "Aucune version officielle trouvée.") : AppLanguage.Text("Official Vanilla versions loaded.", "Versions officielles Vanilla chargées.");
            }
            catch (Exception ex)
            {
                etat.Text = AppLanguage.Text("Could not load Vanilla versions: ", "Impossible de charger les versions Vanilla : ") + ex.Message;
                EcrireJournal(etat.Text);
            }
            finally
            {
                mettreAJourVanilla.Enabled = versionVanilla.SelectedItem != null;
            }
        }

        private async Task MettreAJourVersionVanillaAsync()
        {
            string version = versionVanilla.SelectedItem as string;
            if (string.IsNullOrEmpty(version) || !urlsVersionsVanilla.TryGetValue(version, out string metadataUrl))
                return;
            if (MessageBox.Show(this, AppLanguage.Text("Replace the server files with Minecraft Vanilla ", "Remplacer les fichiers du serveur par Minecraft Vanilla ") + version + AppLanguage.Text("? The world and settings will be preserved, but loader/modpack files will be replaced.", " ? Le monde et les paramètres seront conservés, mais les fichiers du chargeur/modpack seront remplacés."), AppLanguage.Text("Vanilla Update", "Mise à jour Vanilla"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;
            await ExecuteInstallAsync(async staging =>
            {
                string metadata = await Client.GetStringAsync(metadataUrl);
                Match server = Regex.Match(metadata, "\\\"server\\\"\\s*:\\s*\\{[^}]*\\\"url\\\"\\s*:\\s*\\\"([^\\\"]+)\\\"");
                if (!server.Success)
                    throw new InvalidOperationException(AppLanguage.Text("Mojang has not published a Vanilla server for Minecraft ", "Mojang n’a pas publié de serveur Vanilla pour Minecraft ") + version + ".");
                Directory.CreateDirectory(staging);
                byte[] jar = await Client.GetByteArrayAsync(server.Groups[1].Value);
                if (jar.Length < 1024)
                    throw new InvalidDataException(AppLanguage.Text("The downloaded server.jar file is too small.", "Le fichier server.jar téléchargé est trop petit."));
                File.WriteAllBytes(Path.Combine(staging, "server.jar"), jar);
            }, "Minecraft Vanilla " + version);
        }

        private async Task InstallerVersionMarketplaceAsync()
        {
            ModpackSearchItem project = projets.SelectedItem as ModpackSearchItem;
            ModpackRelease release = versions.SelectedItem as ModpackRelease;
            if (project == null || release == null)
                return;
            await InstallerArchiveAsync(release.ArchiveUrl, release.ArchiveName, project.Platform == "Modrinth", project.Title + " — " + release.ReleaseName);
        }

        private void ChoisirSource_Click(object sender, EventArgs e)
        {
            using (var picker = new OpenFileDialog { Filter = AppLanguage.Text("Server archives (*.zip;*.mrpack)|*.zip;*.mrpack|All files (*.*)|*.*", "Archives de serveur (*.zip;*.mrpack)|*.zip;*.mrpack|Tous les fichiers (*.*)|*.*"), CheckFileExists = true })
                if (picker.ShowDialog(this) == DialogResult.OK)
                    source.Text = picker.FileName;
        }

        private void ChoisirDossier_Click(object sender, EventArgs e)
        {
            using (var picker = new FolderBrowserDialog { Description = AppLanguage.Text("Select the folder containing the server files", "Sélectionnez le dossier contenant les fichiers du serveur") })
                if (picker.ShowDialog(this) == DialogResult.OK)
                    source.Text = picker.SelectedPath;
        }

        private async Task InstallerSourceLocaleAsync()
        {
            string path = source.Text.Trim();
            if (Directory.Exists(path))
            {
                await InstallerDossierAsync(path);
                return;
            }
            if (File.Exists(path))
            {
                string extension = Path.GetExtension(path);
                await InstallerArchiveAsync(path, Path.GetFileName(path), extension.Equals(".mrpack", StringComparison.OrdinalIgnoreCase), path);
                return;
            }
            if (Uri.TryCreate(path, UriKind.Absolute, out Uri uri) && uri.Scheme == Uri.UriSchemeHttps)
            {
                string fileName = Path.GetFileName(uri.LocalPath);
                if (string.IsNullOrWhiteSpace(fileName) || !SupportedArchive(fileName))
                {
                    MessageBox.Show(this, AppLanguage.Text("The URL must point to a .zip or .mrpack file.", "L’URL doit pointer vers un fichier .zip ou .mrpack."), AppLanguage.Text("Unsupported Archive", "Archive non prise en charge"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                await InstallerArchiveAsync(uri.AbsoluteUri, fileName, fileName.EndsWith(".mrpack", StringComparison.OrdinalIgnoreCase), "Archive HTTPS");
                return;
            }
            MessageBox.Show(this, AppLanguage.Text("Select a folder, ZIP/.mrpack file, or valid HTTPS URL.", "Sélectionnez un dossier, un fichier ZIP/.mrpack ou une URL HTTPS valide."), AppLanguage.Text("Invalid Source", "Source invalide"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private async Task InstallerDossierAsync(string folder)
        {
            if (string.Equals(Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar), serveur.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show(this, AppLanguage.Text("The source folder is already the active server folder.", "Le dossier source est déjà le dossier du serveur actif."), AppLanguage.Text("Invalid Source", "Source invalide"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            await ExecuteInstallAsync(async staging => await Task.Run(() => LocalServerFiles.CopyDirectory(folder, staging)), AppLanguage.Text("Import Server Folder", "Importer un dossier de serveur"));
        }

        private async Task InstallerArchiveAsync(string url, string archiveName, bool modrinth, string label)
        {
            if (!SupportedArchive(archiveName))
            {
                MessageBox.Show(this, AppLanguage.Text("Only ZIP and MRPACK files are supported.", "Seuls les fichiers ZIP et MRPACK sont pris en charge."), AppLanguage.Text("Unsupported Archive", "Archive non prise en charge"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            await ExecuteInstallAsync(async staging =>
            {
                bool archiveLocale = File.Exists(url);
                string archivePath = archiveLocale
                    ? url
                    : Path.Combine(AppDataPaths.Temporary, "serverhome-" + Guid.NewGuid().ToString("N") + Path.GetExtension(archiveName));
                try
                {
                    if (!archiveLocale)
                        await TelechargerAsync(url, archivePath);
                    if (modrinth && Path.GetExtension(archivePath).Equals(".mrpack", StringComparison.OrdinalIgnoreCase))
                        await ExtraireModrinthAsync(archivePath, staging);
                    else
                        await Task.Run(() => ExtraireZipSecurise(archivePath, staging));
                }
                finally
                {
                    if (!archiveLocale && File.Exists(archivePath))
                        File.Delete(archivePath);
                }
            }, label);
        }

        private async Task ExecuteInstallAsync(Func<string, Task> prepareStaging, string label)
        {
            if (operationEnCours)
                return;
            operationEnCours = true;
            SetBusy(true, AppLanguage.Text("Preparing: ", "Préparation : ") + label);
            string parent = Directory.GetParent(serveur).FullName;
            string staging = Path.Combine(parent, ".serverhome-stage-" + Guid.NewGuid().ToString("N"));
            string backup = Path.Combine(AppDataPaths.Root, "Backups", "Windows", AppDataPaths.SafeDirectoryName(Path.GetFileName(serveur)) + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_" + Guid.NewGuid().ToString("N").Substring(0, 6));
            try
            {
                string existingEula = Path.Combine(serveur, "eula.txt");
                bool eulaAlreadyAccepted = File.Exists(existingEula) && Regex.IsMatch(File.ReadAllText(existingEula), "(?im)^\\s*eula\\s*=\\s*true\\s*$");
                await prepareStaging(staging);
                string[] installers = Directory.GetFiles(staging, "*.bat", SearchOption.AllDirectories)
                    .Where(path => Regex.IsMatch(Path.GetFileName(path), "(?i)(install|setup|serverpack)")
                        && !Regex.IsMatch(Path.GetFileName(path), "(?i)^(start|run)([-_.].*)?\\.bat$"))
                    .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                foreach (string script in installers)
                {
                    etat.Text = AppLanguage.Text("Running installer script ", "Exécution du script d’installation ") + Path.GetFileName(script) + "...";
                    EcrireJournal(AppLanguage.Text("Running author-provided script: ", "Exécution du script fourni par l’auteur : ") + Path.GetFileName(script));
                    await ExecuterScriptWindowsAsync(staging, script);
                }
                await Task.Run(() => NormaliserDossierServeur(staging));

                if (Directory.Exists(serveur))
                    await Task.Run(() => PreserverDonneesUtilisateur(serveur, staging));
                LocalServerFiles.EnsureStartScript(staging);
                if (!eulaAlreadyAccepted)
                {
                    if (MessageBox.Show(this, AppLanguage.Text("Do you accept the Minecraft End User License Agreement for this server?", "Acceptez-vous le contrat de licence utilisateur final de Minecraft pour ce serveur ?"), AppLanguage.Text("Minecraft End User License Agreement", "Contrat de licence utilisateur final de Minecraft"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                        throw new OperationCanceledException(AppLanguage.Text("The Minecraft End User License Agreement was not accepted.", "Le contrat de licence utilisateur final de Minecraft n’a pas été accepté."));
                    File.WriteAllText(Path.Combine(staging, "eula.txt"), "eula=true" + Environment.NewLine);
                }
                if (!File.Exists(Path.Combine(staging, "server.properties")))
                    LocalServerFiles.CreateDefaultProperties(staging);
                if (!File.Exists(LocalServerFiles.FindStartupScript(staging)))
                    throw new InvalidDataException(AppLanguage.Text("No usable run.bat, start.bat, or server.jar file was found after installation.", "Aucun fichier run.bat, start.bat ou server.jar utilisable trouvé après l’installation."));

                // Garder l'ancien dossier pour pouvoir le restaurer si le remplacement échoue.
                Directory.CreateDirectory(Path.GetDirectoryName(backup));
                bool oldMoved = false;
                if (Directory.Exists(serveur))
                {
                    Directory.Move(serveur, backup);
                    oldMoved = true;
                }
                try
                {
                    Directory.Move(staging, serveur);
                }
                catch
                {
                    if (oldMoved && !Directory.Exists(serveur))
                        Directory.Move(backup, serveur);
                    throw;
                }
                if (oldMoved)
                    EcrireJournal(AppLanguage.Text("Previous server folder backup saved at: ", "Sauvegarde du dossier précédent du serveur enregistrée dans : ") + backup);
                etat.Text = AppLanguage.Text("Installation complete. Existing world and settings were preserved.", "Installation terminée. Le monde et les paramètres existants ont été conservés.");
                EcrireJournal(AppLanguage.Text("Installation complete: ", "Installation terminée : ") + serveur);
                progression.Value = 100;
                installationTerminee = true;
            }
            catch (Exception ex)
            {
                etat.Text = AppLanguage.Text("Installation failed: ", "Échec de l’installation : ") + ex.Message;
                EcrireJournal(AppLanguage.Text("Failure: ", "Échec : ") + ex);
                MessageBox.Show(this, AppLanguage.Text("Could not install the local server: ", "Impossible d’installer le serveur local : ") + ex.Message, AppLanguage.Text("Installation", "Installation"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                if (Directory.Exists(staging))
                {
                    try { Directory.Delete(staging, true); }
                    catch (Exception ex) { EcrireJournal(AppLanguage.Text("Could not remove the temporary folder: ", "Impossible de supprimer le dossier temporaire : ") + ex.Message); }
                }
                SetBusy(false, etat.Text);
                operationEnCours = false;
                if (installationTerminee && !IsDisposed)
                    Close();
            }
        }

        private static void NormaliserDossierServeur(string root)
        {
            bool hasRootLauncher = File.Exists(Path.Combine(root, "run.bat"))
                || File.Exists(Path.Combine(root, "start.bat"))
                || File.Exists(Path.Combine(root, "server.jar"));
            if (hasRootLauncher)
                return;

            string launcher = Directory.GetFiles(root, "run.bat", SearchOption.AllDirectories).FirstOrDefault()
                ?? Directory.GetFiles(root, "start.bat", SearchOption.AllDirectories).FirstOrDefault()
                ?? Directory.GetFiles(root, "server.jar", SearchOption.AllDirectories).FirstOrDefault();
            if (launcher == null)
                return;

            string serverRoot = Path.GetDirectoryName(launcher);
            if (string.Equals(serverRoot, root, StringComparison.OrdinalIgnoreCase))
                return;

            foreach (string file in Directory.GetFiles(serverRoot))
            {
                string destination = Path.Combine(root, Path.GetFileName(file));
                File.Copy(file, destination, true);
                File.Delete(file);
            }
            foreach (string directory in Directory.GetDirectories(serverRoot))
            {
                string destination = Path.Combine(root, Path.GetFileName(directory));
                if (Directory.Exists(destination))
                {
                    LocalServerFiles.CopyDirectory(directory, destination);
                    Directory.Delete(directory, true);
                }
                else
                {
                    Directory.Move(directory, destination);
                }
            }
            if (Directory.Exists(serverRoot) && !Directory.EnumerateFileSystemEntries(serverRoot).Any())
                Directory.Delete(serverRoot);
        }

        private void PreserverDonneesUtilisateur(string current, string staging)
        {
            foreach (string fileName in new[] { "server.properties", "eula.txt", "ops.json", "whitelist.json", "banned-ips.json", "banned-players.json", "usercache.json" })
            {
                string sourceFile = Path.Combine(current, fileName);
                if (File.Exists(sourceFile))
                    File.Copy(sourceFile, Path.Combine(staging, fileName), true);
            }
            string properties = Path.Combine(current, "server.properties");
            string worldName = "world";
            if (File.Exists(properties))
            {
                Match world = Regex.Match(File.ReadAllText(properties), "(?im)^\\s*level-name\\s*=\\s*(?<name>[^\\r\\n]+)");
                if (world.Success && !string.IsNullOrWhiteSpace(world.Groups["name"].Value))
                    worldName = world.Groups["name"].Value.Trim();
            }
            if (Path.GetFileName(worldName) == worldName)
            {
                string worldPath = Path.Combine(current, worldName);
                if (Directory.Exists(worldPath))
                {
                    string destination = Path.Combine(staging, worldName);
                    if (Directory.Exists(destination)) Directory.Delete(destination, true);
                    LocalServerFiles.CopyDirectory(worldPath, destination);
                }
            }
        }

        private async Task ExtraireModrinthAsync(string archivePath, string staging)
        {
            using (ZipArchive archive = ZipFile.OpenRead(archivePath))
            {
                ZipArchiveEntry indexEntry = archive.GetEntry("modrinth.index.json");
                if (indexEntry == null || indexEntry.Length > 2 * 1024 * 1024)
                    throw new InvalidDataException(AppLanguage.Text("The MRPACK archive does not contain a valid manifest.", "L’archive MRPACK ne contient pas de manifeste valide."));
                ModrinthPackIndex index;
                using (Stream stream = indexEntry.Open())
                    index = (ModrinthPackIndex)new DataContractJsonSerializer(typeof(ModrinthPackIndex)).ReadObject(stream);
                if (index.Files == null || index.Files.Count == 0)
                    throw new InvalidDataException(AppLanguage.Text("The MRPACK manifest contains no files to install.", "Le manifeste MRPACK ne contient aucun fichier à installer."));
                foreach (ModrinthPackFile file in index.Files)
                {
                    if (file.Environment != null && string.Equals(file.Environment.Server, "unsupported", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (file.Downloads == null || file.Downloads.Count == 0 || !Uri.TryCreate(file.Downloads[0], UriKind.Absolute, out Uri uri) || uri.Scheme != Uri.UriSchemeHttps)
                        throw new InvalidDataException(AppLanguage.Text("A modpack file URL is invalid.", "L’URL d’un fichier du modpack est invalide."));
                    string destination = SafeDestination(staging, file.Path);
                    Directory.CreateDirectory(Path.GetDirectoryName(destination));
                    await TelechargerAsync(uri.AbsoluteUri, destination);
                }
                foreach (string prefix in new[] { "overrides/", "server-overrides/" })
                {
                    foreach (ZipArchiveEntry entry in archive.Entries.Where(item => item.FullName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                    {
                        string relative = entry.FullName.Substring(prefix.Length);
                        if (string.IsNullOrEmpty(relative)) continue;
                        string destination = SafeDestination(staging, relative);
                        if (entry.FullName.EndsWith("/", StringComparison.Ordinal))
                        {
                            Directory.CreateDirectory(destination);
                            continue;
                        }
                        Directory.CreateDirectory(Path.GetDirectoryName(destination));
                        using (Stream input = entry.Open())
                        using (var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None))
                            await input.CopyToAsync(output);
                    }
                }
            }
        }

        private static void ExtraireZipSecurise(string archivePath, string destination)
        {
            Directory.CreateDirectory(destination);
            using (ZipArchive archive = ZipFile.OpenRead(archivePath))
            {
                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    string output = SafeDestination(destination, entry.FullName.Replace('/', Path.DirectorySeparatorChar));
                    if (entry.FullName.EndsWith("/", StringComparison.Ordinal))
                    {
                        Directory.CreateDirectory(output);
                        continue;
                    }
                    Directory.CreateDirectory(Path.GetDirectoryName(output));
                    using (Stream input = entry.Open())
                    using (var file = new FileStream(output, FileMode.Create, FileAccess.Write, FileShare.None))
                        input.CopyTo(file);
                }
            }
        }

        private static string SafeDestination(string root, string relativePath)
        {
            if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath))
                throw new InvalidDataException(AppLanguage.Text("The archive contains an invalid file path.", "L’archive contient un chemin de fichier invalide."));
            string fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string fullPath = Path.GetFullPath(Path.Combine(fullRoot, relativePath.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar)));
            if (!fullPath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(AppLanguage.Text("An archive path resolves outside the installation folder.", "Un chemin de l’archive pointe hors du dossier d’installation."));
            return fullPath;
        }

        private async Task TelechargerAsync(string url, string destination)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out Uri uri) || uri.Scheme != Uri.UriSchemeHttps)
                throw new InvalidDataException(AppLanguage.Text("Only HTTPS URLs are accepted.", "Seules les URL HTTPS sont acceptées."));
            using (HttpResponseMessage response = await Client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead))
            {
                response.EnsureSuccessStatusCode();
                if (response.RequestMessage.RequestUri.Scheme != Uri.UriSchemeHttps)
                    throw new InvalidDataException(AppLanguage.Text("The download was redirected to a non-HTTPS URL.", "Le téléchargement a été redirigé vers une URL non HTTPS."));
                const long maximumDownloadSize = 2L * 1024 * 1024 * 1024;
                if (response.Content.Headers.ContentLength.HasValue && response.Content.Headers.ContentLength.Value > maximumDownloadSize)
                    throw new InvalidDataException(AppLanguage.Text("The download exceeds the 2 GiB limit.", "Le téléchargement dépasse la limite de 2 Gio."));
                using (Stream input = await response.Content.ReadAsStreamAsync())
                using (var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    byte[] buffer = new byte[81920];
                    long total = 0;
                    int read;
                    while ((read = await input.ReadAsync(buffer, 0, buffer.Length)) > 0)
                    {
                        total += read;
                        if (total > maximumDownloadSize)
                            throw new InvalidDataException(AppLanguage.Text("The download exceeds the 2 GiB limit.", "Le téléchargement dépasse la limite de 2 Gio."));
                        await output.WriteAsync(buffer, 0, read);
                    }
                }
            }
        }

        private async Task ExecuterScriptWindowsAsync(string root, string script)
        {
            var startInfo = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = "/d /s /c \"\"" + script + "\"\"",
                WorkingDirectory = Path.GetDirectoryName(script),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using (var process = new System.Diagnostics.Process { StartInfo = startInfo })
            {
                process.OutputDataReceived += (s, e) => { if (!string.IsNullOrEmpty(e.Data)) BeginInvoke(new Action(() => EcrireJournal(e.Data))); };
                process.ErrorDataReceived += (s, e) => { if (!string.IsNullOrEmpty(e.Data)) BeginInvoke(new Action(() => EcrireJournal(e.Data))); };
                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                bool exited = await Task.Run(() => process.WaitForExit(15 * 60 * 1000));
                if (!exited)
                {
                    try { process.Kill(); } catch (InvalidOperationException) { }
                    throw new TimeoutException(AppLanguage.Text("The installer script exceeded the 15-minute limit: ", "Le script d’installation a dépassé la limite de 15 minutes : ") + Path.GetFileName(script));
                }
                process.WaitForExit();
                if (process.ExitCode != 0)
                    throw new InvalidOperationException(AppLanguage.Text("The installer script ", "Le script d’installation ") + Path.GetFileName(script) + AppLanguage.Text(" exited with code ", " s’est terminé avec le code ") + process.ExitCode + ".");
            }
        }

        private static bool SupportedArchive(string fileName)
        {
            string extension = Path.GetExtension(fileName);
            return extension.Equals(".zip", StringComparison.OrdinalIgnoreCase) || extension.Equals(".mrpack", StringComparison.OrdinalIgnoreCase);
        }

        private static async Task<T> LireModrinthAsync<T>(string uri)
        {
            using (HttpResponseMessage response = await Client.GetAsync(uri))
            {
                response.EnsureSuccessStatusCode();
                using (Stream stream = await response.Content.ReadAsStreamAsync())
                    return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(stream);
            }
        }

        private static async Task<CurseForgeResponse<T>> LireCurseForgeAsync<T>(string uri, string key)
        {
            using (var request = new HttpRequestMessage(HttpMethod.Get, uri))
            {
                request.Headers.Add("x-api-key", key);
                using (HttpResponseMessage response = await Client.SendAsync(request))
                {
                    response.EnsureSuccessStatusCode();
                    using (Stream stream = await response.Content.ReadAsStreamAsync())
                        return (CurseForgeResponse<T>)new DataContractJsonSerializer(typeof(CurseForgeResponse<T>)).ReadObject(stream);
                }
            }
        }

        private void SetBusy(bool busy, string statusText)
        {
            choisirSource.Enabled = !busy;
            choisirDossier.Enabled = !busy;
            importerBouton.Enabled = !busy;
            versionVanilla.Enabled = !busy;
            mettreAJourVanilla.Enabled = !busy && versionVanilla.SelectedItem != null;
            rechercherBouton.Enabled = !busy;
            installerBouton.Enabled = !busy && versions.SelectedItem != null;
            projets.Enabled = !busy;
            versions.Enabled = !busy;
            etat.Text = statusText;
            if (busy)
                progression.Style = ProgressBarStyle.Marquee;
            else
            {
                progression.Style = ProgressBarStyle.Blocks;
                if (progression.Value < 100) progression.Value = 0;
            }
        }

        private void EcrireJournal(string text)
        {
            if (IsDisposed || !IsHandleCreated) return;
            if (InvokeRequired)
            {
                BeginInvoke(new Action<string>(EcrireJournal), text);
                return;
            }
            journal.AppendText(text + Environment.NewLine);
            journal.SelectionStart = journal.TextLength;
            journal.ScrollToCaret();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (operationEnCours)
            {
                e.Cancel = true;
                return;
            }
            base.OnFormClosing(e);
        }
    }
}
