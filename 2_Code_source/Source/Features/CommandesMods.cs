using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Renci.SshNet;

namespace ProjetInfo
{
    [DataContract]
    internal sealed class SavedServerCommand
    {
        [DataMember] public string Category { get; set; }
        [DataMember] public string Name { get; set; }
        [DataMember] public string Command { get; set; }
    }

    [DataContract]
    internal sealed class SharedCommandData
    {
        [DataMember] public List<SavedServerCommand> Commands { get; set; }
        [DataMember] public List<string> ImportedStores { get; set; }
    }

    internal sealed class SharedCommandStore
    {
        private readonly string path;
        private readonly bool local;
        private readonly string mutexName;
        private byte[] snapshot;

        internal SharedCommandStore(string path, bool local)
        {
            this.path = path;
            this.local = local;
            using (var sha = SHA256.Create())
                mutexName = @"Local\ServerHome.SharedCommands." + BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant()))).Replace("-", "");
        }

        private T Locked<T>(Func<T> action)
        {
            using (var mutex = new System.Threading.Mutex(false, mutexName))
            {
                bool acquired = false;
                try
                {
                    try { acquired = mutex.WaitOne(TimeSpan.FromSeconds(15)); }
                    catch (System.Threading.AbandonedMutexException) { acquired = true; }
                    if (!acquired) throw new IOException(AppLanguage.Text("The shared command library is busy.", "La bibliothèque de commandes partagées est occupée."));
                    return action();
                }
                finally { if (acquired) mutex.ReleaseMutex(); }
            }
        }

        private static void ValidateCommands(List<SavedServerCommand> entries)
        {
            if (entries == null || entries.Any(c => c == null || string.IsNullOrWhiteSpace(c.Name) || string.IsNullOrWhiteSpace(c.Category) || string.IsNullOrWhiteSpace(c.Command)))
                throw new InvalidDataException(AppLanguage.Text("The saved command library is invalid.", "La bibliothèque de commandes enregistrées est invalide."));
        }

        private SharedCommandData ReadData(byte[] bytes)
        {
            if (bytes == null) return new SharedCommandData { Commands = new List<SavedServerCommand>(), ImportedStores = new List<string>() };
            using (var stream = new MemoryStream(bytes, false))
            {
                if (local)
                {
                    var entries = (List<SavedServerCommand>)new DataContractJsonSerializer(typeof(List<SavedServerCommand>)).ReadObject(stream);
                    ValidateCommands(entries);
                    return new SharedCommandData { Commands = entries, ImportedStores = new List<string>() };
                }
                var data = (SharedCommandData)new DataContractJsonSerializer(typeof(SharedCommandData)).ReadObject(stream);
                if (data == null || data.ImportedStores == null || data.ImportedStores.Any(string.IsNullOrWhiteSpace))
                    throw new InvalidDataException(AppLanguage.Text("The saved command library is invalid.", "La bibliothèque de commandes enregistrées est invalide."));
                ValidateCommands(data.Commands);
                return data;
            }
        }

        private byte[] ReadBytes() { return File.Exists(path) ? File.ReadAllBytes(path) : null; }

        private byte[] WriteData(SharedCommandData data)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    if (local) new DataContractJsonSerializer(typeof(List<SavedServerCommand>)).WriteObject(stream, data.Commands);
                    else new DataContractJsonSerializer(typeof(SharedCommandData)).WriteObject(stream, data);
                    stream.Flush(true);
                }
                byte[] written = File.ReadAllBytes(temporary);
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
                return written;
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        internal List<SavedServerCommand> Load()
        {
            return Locked(() =>
            {
                byte[] bytes = ReadBytes();
                SharedCommandData data = ReadData(bytes);
                snapshot = bytes;
                return data.Commands;
            });
        }

        internal void Save(List<SavedServerCommand> commands)
        {
            ValidateCommands(commands);
            Locked(() =>
            {
                byte[] bytes = ReadBytes();
                if ((bytes == null) != (snapshot == null) || (bytes != null && !bytes.SequenceEqual(snapshot)))
                    throw new IOException(AppLanguage.Text("The shared command library changed elsewhere. Close and reopen this window before saving.", "La bibliothèque de commandes a été modifiée ailleurs. Fermez puis rouvrez cette fenêtre avant d’enregistrer."));
                SharedCommandData data = ReadData(bytes);
                data.Commands = commands;
                snapshot = WriteData(data);
                return true;
            });
        }
    }

    internal sealed class CommandDashboard : Form
    {
        private readonly SharedCommandStore store;
        private readonly SharedCommandStore localStore;
        private readonly string remoteDirectory;
        private readonly List<SavedServerCommand> commands;
        private readonly List<SavedServerCommand> localCommands;
        private readonly FlowLayoutPanel categoryButtons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true };
        private readonly NumericUpDown port = new NumericUpDown { Minimum = 1, Maximum = 65535, Value = 25575, Width = 90 };
        private readonly TextBox password = new TextBox { UseSystemPasswordChar = true, Width = 170 };
        private readonly Label status = new Label { Dock = DockStyle.Bottom, Height = 50, Text = AppLanguage.Text("Commands are sent through an SSH tunnel to RCON on 127.0.0.1. Check that the port belongs to the selected server.", "Les commandes passent par un tunnel SSH vers RCON sur 127.0.0.1. Vérifiez que le port correspond au serveur sélectionné."), AutoEllipsis = true };
        private readonly Label detectionStatus = new Label { Dock = DockStyle.Bottom, Height = 40, AutoEllipsis = true, Text = AppLanguage.Text("Checking installed mod and plugin files...", "Vérification des fichiers de mods et plugins installés...") };
        private readonly ComboBox chunkyWorld = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Width = 220 };
        private readonly Label dimensionStatus = new Label { AutoSize = true, MaximumSize = new Size(660, 0), Text = AppLanguage.Text("Checking world folders...", "Vérification des dossiers des mondes...") };
        private readonly Label platformStatus = new Label { AutoSize = true, MaximumSize = new Size(680, 0), Text = AppLanguage.Text("Checking server platform...", "Vérification de la plateforme du serveur...") };
        private readonly Label dimThreadStatus = new Label { AutoSize = true, MaximumSize = new Size(680, 0) };
        private readonly NumericUpDown dimThreadCount = new NumericUpDown { Minimum = 1, Maximum = 64, Value = 3, Width = 90 };
        private readonly Label dimThreadLimit = new Label { AutoSize = true, MaximumSize = new Size(680, 0), Margin = new Padding(3, 0, 3, 8) };
        private readonly Button essentialsBroadcast = new Button { Text = AppLanguage.Text("Broadcast", "Annonce"), Width = 150, Height = 36, Enabled = false };
        private readonly InstallationProgressOverlay installationOverlay = new InstallationProgressOverlay();
        private readonly Dictionary<string, Label> extensionStates = new Dictionary<string, Label>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Button> removeButtons = new Dictionary<string, Button>(StringComparer.OrdinalIgnoreCase);
        private string extensionPlatform = "unknown";
        private bool detectingExtensions;
        private bool extensionRefreshPending;
        private bool loadingDimensions;
        private bool updatingDimensionChoices;
        private bool chunkyWorldEdited;
        private bool sending;
        private bool loadingRcon = true;

        internal CommandDashboard(string identity, string remoteDirectory, string selectedExtension = null)
        {
            this.remoteDirectory = remoteDirectory;
            string legacyId;
            using (var sha = SHA256.Create())
                legacyId = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(identity))).Replace("-", "").ToLowerInvariant();
            store = new SharedCommandStore(Path.Combine(AppDataPaths.Settings, "shared-commands-v1.json"), false);
            localStore = new SharedCommandStore(Path.Combine(AppDataPaths.Settings, "commands-" + legacyId + ".json"), true);
            commands = store.Load();
            localCommands = localStore.Load();
            Text = AppLanguage.Text("Commands and mods", "Commandes et mods");
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(780, 560);
            var tabs = new TabControl { Dock = DockStyle.Fill };
            var custom = new TabPage(AppLanguage.Text("Custom commands", "Commandes personnalisées"));
            var chunky = new TabPage("Chunky");
            var worldEdit = new TabPage("WorldEdit");
            var essentials = new TabPage("EssentialsX");
            var axiom = new TabPage("Axiom");
            var spark = new TabPage("spark");
            var dimThread = new TabPage("DimThread");
            var coreProtect = new TabPage("CoreProtect");
            var grim = new TabPage("GrimAC");
            foreach (TabPage page in new[] { custom, chunky, worldEdit, essentials, axiom, spark, dimThread, coreProtect, grim })
                page.BackColor = Color.FromArgb(23, 29, 40);
            tabs.TabPages.AddRange(new[] { custom, chunky, worldEdit, essentials, axiom, spark, dimThread, coreProtect, grim });
            if (selectedExtension == "DimThread") tabs.SelectedTab = dimThread;
            if (selectedExtension == "CoreProtect") tabs.SelectedTab = coreProtect;
            if (selectedExtension == "GrimAC") tabs.SelectedTab = grim;
            var connection = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 62, Padding = new Padding(6), WrapContents = false };
            connection.Controls.Add(new Label { Text = AppLanguage.Text("RCON port:", "Port RCON :"), AutoSize = true, Margin = new Padding(3, 10, 3, 3) });
            connection.Controls.Add(port);
            connection.Controls.Add(new Label { Text = AppLanguage.Text("RCON password:", "Mot de passe RCON :"), AutoSize = true, Margin = new Padding(12, 10, 3, 3) });
            connection.Controls.Add(password);
            var rconHelp = new Button { Text = AppLanguage.Text("Configure RCON...", "Configurer RCON..."), AutoSize = true };
            rconHelp.Click += async (sender, e) =>
            {
                if (loadingRcon || sending) return;
                using (var dialog = new RconSettingsDialog(remoteDirectory))
                    if (dialog.ShowDialog(this) == DialogResult.OK)
                    {
                        loadingRcon = true;
                        await LoadRconSettingsAsync();
                    }
            };
            connection.Controls.Add(rconHelp);
            var refreshExtensions = new Button { Text = AppLanguage.Text("Refresh", "Actualiser"), AutoSize = true };
            refreshExtensions.Click += async (sender, e) => await DetectExtensionsAsync();
            connection.Controls.Add(refreshExtensions);
            detectionStatus.Cursor = Cursors.Hand;
            detectionStatus.Click += (sender, e) => MessageBox.Show(this, detectionStatus.Text, AppLanguage.Text("Mod and plugin detection", "Détection des mods et plugins"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            var helpBar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 46, Padding = new Padding(6, 0, 6, 0), WrapContents = false };
            Func<string> selectedHelp = () => tabs.SelectedTab?.Text ?? custom.Text;
            helpBar.Controls.Add(ExtensionHelp.Button(this, selectedHelp));
            var helpTitle = new Label { AutoSize = true, Margin = new Padding(3, 10, 3, 3) };
            Action updateHelp = () => { if (!helpTitle.IsDisposed && !Disposing && !IsDisposed) helpTitle.Text = AppLanguage.Text("What is it for? ", "À quoi ça sert ? ") + selectedHelp(); };
            tabs.SelectedIndexChanged += (sender, e) => updateHelp();
            helpBar.Controls.Add(helpTitle);
            Controls.Add(tabs); Controls.Add(helpBar); Controls.Add(connection); Controls.Add(detectionStatus); Controls.Add(status);
            if (tabs.SelectedIndex < 0) tabs.SelectedIndex = 0;
            updateHelp();
            BuildCustomTab(custom);
            BuildChunkyTab(chunky);
            BuildWorldEditTab(worldEdit);
            BuildEssentialsTab(essentials);
            BuildAxiomTab(axiom);
            BuildSparkTab(spark);
            BuildDimThreadTab(dimThread);
            BuildProtectionTab(coreProtect, false);
            BuildProtectionTab(grim, true);
            AddExtensionState(coreProtect, "CoreProtect");
            AddExtensionState(grim, "GrimAC");
            AddExtensionState(chunky, "Chunky");
            AddExtensionState(worldEdit, "WorldEdit");
            AddExtensionState(essentials, "EssentialsX");
            AddExtensionState(axiom, "Axiom");
            AddExtensionState(spark, "spark");
            AddExtensionState(dimThread, "DimThread");
            Shown += async (sender, e) => await LoadRconSettingsAsync();
            Shown += async (sender, e) => await DetectExtensionsAsync();
            FormClosing += (sender, e) => { if (sending) e.Cancel = true; };
            UiTheme.Apply(this);
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = true;
            MinimumSize = new Size(700, 500);
            var workArea = Screen.FromControl(this).WorkingArea;
            ClientSize = new Size(Math.Max(700, Math.Min(980, workArea.Width - 40)), Math.Max(500, Math.Min(760, workArea.Height - 80)));
            Controls.Add(installationOverlay);
            installationOverlay.BringToFront();
        }

        private async Task LoadRconSettingsAsync()
        {
            port.Enabled = false;
            password.Enabled = false;
            status.Text = AppLanguage.Text("Reading RCON settings from the selected server...", "Lecture des paramètres RCON du serveur sélectionné...");
            try
            {
                var settings = await Task.Run(() => ServerCommandTransport.ReadRconSettings(remoteDirectory));
                if (IsDisposed || Disposing) return;
                port.Value = settings.Item1;
                password.Text = settings.Item2;
                status.Text = settings.Item3
                    ? AppLanguage.Text("RCON settings loaded from server.properties. Restart the server after changing them.", "Paramètres RCON chargés depuis server.properties. Redémarrez le serveur après modification.")
                    : AppLanguage.Text("RCON is disabled. Choose Configure RCON, enable it, then restart the server.", "RCON est désactivé. Utilisez Configurer RCON pour l’activer, puis redémarrez le serveur.");
                if (settings.Item2.Length == 0)
                    status.Text = AppLanguage.Text("RCON password is empty. Choose Configure RCON, set a password, then restart the server.", "Le mot de passe RCON est vide. Configurez-le puis redémarrez le serveur.");
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !Disposing)
                {
                    status.Text = AppLanguage.Text("Could not load RCON settings; enter them manually or see RCON setup.", "Impossible de charger les paramètres RCON ; saisissez-les ou consultez la configuration RCON.");
                    MessageBox.Show(this, AppLanguage.Text("Could not read RCON settings from the selected server: ", "Impossible de lire les paramètres RCON du serveur sélectionné : ") + ex.Message + AppLanguage.Text("\n\nYou can enter them manually.", "\n\nVous pouvez les saisir manuellement."), "RCON", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            finally
            {
                loadingRcon = false;
                if (!IsDisposed && !Disposing) { port.Enabled = true; password.Enabled = true; }
            }
        }

        private void AddExtensionState(TabPage page, string extension)
        {
            var label = new Label { Dock = DockStyle.Top, Height = 64, Padding = new Padding(12, 4, 12, 4), AutoEllipsis = true, Cursor = Cursors.Hand, Text = AppLanguage.Text("Checking extension status...", "Vérification de l’état de l’extension...") };
            label.Click += (sender, e) => MessageBox.Show(this, label.Text, extension, MessageBoxButtons.OK, MessageBoxIcon.Information);
            extensionStates.Add(extension, label);
            var remove = new Button { Text = AppLanguage.Text("Remove ", "Supprimer ") + extension, AutoSize = true, Enabled = false };
            remove.Click += async (sender, e) =>
            {
                if (sending) return;
                sending = true;
                try { await RemoveExtensionWithConfirmationAsync(this, remoteDirectory, extensionPlatform, extension); }
                finally { sending = false; if (!IsDisposed && !Disposing) await DetectExtensionsAsync(); }
            };
            removeButtons.Add(extension, remove);
            var removePanel = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 42, Padding = new Padding(12, 2, 12, 2) };
            removePanel.Controls.Add(remove);
            page.Controls.Add(removePanel);
            removePanel.SendToBack();
            page.Controls.Add(label);
            label.SendToBack();
        }

        private async Task DetectExtensionsAsync()
        {
            if (detectingExtensions) { extensionRefreshPending = true; return; }
            detectingExtensions = true;
            try
            {
                do
                {
                    extensionRefreshPending = false;
                    await DetectExtensionsCoreAsync();
                }
                while (extensionRefreshPending && !IsDisposed && !Disposing);
            }
            finally { detectingExtensions = false; }
        }

        private async Task DetectExtensionsCoreAsync()
        {
            foreach (var state in extensionStates)
                state.Value.Text = state.Key + AppLanguage.Text(": checking...", " : vérification...");
            Tuple<string, string> platform;
            try
            {
                platform = await Task.Run(() => Form_Plugins.GetCommandPlatform(remoteDirectory));
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !Disposing)
                {
                    extensionPlatform = "unknown";
                    essentialsBroadcast.Enabled = false;
                    platformStatus.Text = AppLanguage.Text("Server platform unavailable. EssentialsX is disabled until it can be identified.", "Plateforme du serveur indisponible. EssentialsX reste désactivé tant qu’elle n’est pas identifiée.");
                    detectionStatus.Text = AppLanguage.Text("Server detection failed: ", "Échec de la détection du serveur : ") + ex.Message;
                    dimensionStatus.Text = AppLanguage.Text("Server type unavailable. Enter a loaded world identifier manually.", "Type de serveur indisponible. Saisissez l’identifiant d’un monde chargé.");
                    foreach (var state in extensionStates)
                        state.Value.Text = state.Key + AppLanguage.Text(": status unavailable. ", " : état indisponible. ") + ex.Message;
                }
                return;
            }
            if (IsDisposed || Disposing) return;
            extensionPlatform = platform.Item1;
            platformStatus.Text = AppLanguage.Text("Server: ", "Serveur : ") + platform.Item2 + AppLanguage.Text(" EssentialsX requires a compatible plugin server; WorldEdit commands are used in game.", " EssentialsX nécessite un serveur compatible avec les plugins ; les commandes WorldEdit s’utilisent en jeu.");
            essentialsBroadcast.Enabled = extensionPlatform == "plugin";
            await RefreshDimensionsAsync();
            if (IsDisposed || Disposing) return;
            Dictionary<string, List<string>> files = null;
            try
            {
                files = await Task.Run(() => ServerCommandTransport.ReadExtensionCandidates(remoteDirectory, "unknown"));
                if (IsDisposed || Disposing) return;
                detectionStatus.Text = platform.Item2 + " " + ServerCommandTransport.FormatExtensionCandidates(files);
            }
            catch (Exception ex)
            {
                if (IsDisposed || Disposing) return;
                detectionStatus.Text = AppLanguage.Text("Extension detection failed: ", "Échec de la détection des extensions : ") + ex.Message;
            }
            foreach (var state in extensionStates)
            {
                if (removeButtons.TryGetValue(state.Key, out Button removeButton))
                    removeButton.Enabled = files != null && files[state.Key].Count > 0;
                string type = state.Key == "EssentialsX" || state.Key == "CoreProtect" ? "Plugin (Bukkit)"
                    : state.Key == "GrimAC" ? "Plugin / Fabric"
                    : state.Key == "Axiom" ? "Mod (Fabric)"
                    : platform.Item1 == "mod" ? "Mod" : platform.Item1 == "plugin" ? "Plugin"
                    : AppLanguage.Text("Mod or plugin", "Mod ou plugin");
                string installed = files == null ? AppLanguage.Text("File detection unavailable.", "Détection des fichiers indisponible.")
                    : files[state.Key].Count == 0 ? AppLanguage.Text("No matching file found; renamed files may not be detected.", "Aucun fichier correspondant trouvé ; les fichiers renommés peuvent échapper à la détection.")
                    : AppLanguage.Text("File detected (loading not verified): ", "Fichier détecté (chargement non vérifié) : ") + string.Join(", ", files[state.Key]);
                state.Value.Text = type + " — " + installed + "\n" + AppLanguage.Text("Checking available versions...", "Vérification des versions disponibles...");
            }
            if (platform.Item1 == "unknown")
            {
                foreach (var state in extensionStates)
                    state.Value.Text = state.Value.Text.Replace(AppLanguage.Text("Checking available versions...", "Vérification des versions disponibles..."), AppLanguage.Text("Compatibility unknown: server type not verified.", "Compatibilité inconnue : type de serveur non vérifié."));
                return;
            }
            Tuple<string, string> runtime;
            try
            {
                runtime = await Task.Run(() => Form_Plugins.GetExtensionRuntime(remoteDirectory, platform.Item1));
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !Disposing)
                    foreach (var state in extensionStates)
                        state.Value.Text = state.Value.Text.Replace(AppLanguage.Text("Checking available versions...", "Vérification des versions disponibles..."), AppLanguage.Text("Compatibility unknown: ", "Compatibilité inconnue : ") + ex.Message);
                return;
            }
            if (IsDisposed || Disposing) return;
            await Task.WhenAll(extensionStates.Select(state => UpdateVersionAvailabilityAsync(state.Key, state.Value, runtime)));
        }

        private async Task UpdateVersionAvailabilityAsync(string extension, Label label, Tuple<string, string> runtime)
        {
            string availability = await ChunkyModInstaller.DescribePublishedVersionsAsync(extension, runtime);
            if (!IsDisposed && !Disposing)
                label.Text = label.Text.Replace(AppLanguage.Text("Checking available versions...", "Vérification des versions disponibles..."), availability);
        }

        private async Task RefreshDimensionsAsync()
        {
            if (loadingDimensions) return;
            if (extensionPlatform != "plugin" && extensionPlatform != "mod")
            {
                dimensionStatus.Text = AppLanguage.Text("Server type unknown: enter a loaded world identifier manually.", "Type de serveur inconnu : saisissez l’identifiant d’un monde chargé.");
                return;
            }
            loadingDimensions = true;
            dimensionStatus.Text = AppLanguage.Text("Reading world folders...", "Lecture des dossiers des mondes...");
            try
            {
                string[] dimensions = await Task.Run(() => ServerCommandTransport.FindWorldDimensions(remoteDirectory, extensionPlatform));
                if (IsDisposed || Disposing) return;
                string current = chunkyWorld.Text;
                updatingDimensionChoices = true;
                try
                {
                    chunkyWorld.Items.Clear();
                    chunkyWorld.Items.AddRange(dimensions);
                    chunkyWorld.Text = chunkyWorldEdited ? current : dimensions.FirstOrDefault() ?? string.Empty;
                }
                finally { updatingDimensionChoices = false; }
                dimensionStatus.Text = dimensions.Length == 0 ? AppLanguage.Text("No saved dimensions found. Enter the loaded identifier manually.", "Aucune dimension enregistrée trouvée. Saisissez l’identifiant chargé.")
                    : AppLanguage.Text("Found ", "Nombre de mondes enregistrés : ") + dimensions.Length + AppLanguage.Text(" saved world(s). Verify the selected world is loaded; you may also type an identifier.", ". Vérifiez que le monde sélectionné est chargé ; vous pouvez aussi saisir un identifiant.");
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !Disposing)
                    dimensionStatus.Text = AppLanguage.Text("Could not read world folders: ", "Impossible de lire les dossiers des mondes : ") + ex.Message + AppLanguage.Text(" Enter an identifier or refresh.", " Saisissez un identifiant ou actualisez.");
            }
            finally { loadingDimensions = false; }
        }

        private void SaveCommands(List<SavedServerCommand> updated, bool local)
        {
            var target = local ? localCommands : commands;
            (local ? localStore : store).Save(updated);
            target.Clear();
            target.AddRange(updated);
        }

        private void BuildCustomTab(TabPage page)
        {
            var top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 82 };
            var add = new Button { Text = AppLanguage.Text("Add command", "Ajouter une commande"), AutoSize = true };
            top.Controls.Add(add);
            top.Controls.Add(new Label { Text = AppLanguage.Text("New commands are shared on this PC. Existing server-specific commands stay on their server. Shared edits affect all servers. Stored in plaintext: do not include passwords.", "Les nouvelles commandes sont partagées sur ce PC. Les anciennes restent propres à leur serveur. Toute modification partagée concerne tous les serveurs. Enregistrées en clair : aucun mot de passe."), AutoSize = true, MaximumSize = new Size(570, 75) });
            page.Controls.Add(categoryButtons); page.Controls.Add(top);
            add.Click += (sender, e) => EditCommand(null, false);
            RefreshCategories();
        }

        private void RefreshCategories()
        {
            categoryButtons.Controls.Clear();
            AddCategories(localCommands, true);
            AddCategories(commands, false);
        }

        private void AddCategories(List<SavedServerCommand> source, bool local)
        {
            foreach (string category in source.Select(c => c.Category).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(c => c, StringComparer.OrdinalIgnoreCase))
            {
                string selected = category;
                var button = new Button { Text = selected + (local ? AppLanguage.Text(" (this server)", " (ce serveur)") : AppLanguage.Text(" (shared)", " (partagée)")), Width = 200, Height = 48 };
                button.Click += (sender, e) => OpenCategory(selected, local);
                categoryButtons.Controls.Add(button);
            }
        }

        private void OpenCategory(string category, bool local)
        {
            using (var window = new Form { Text = category, ClientSize = new Size(610, 460), StartPosition = FormStartPosition.CenterParent })
            {
                var list = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
                window.Controls.Add(list);
                Action refresh = () =>
                {
                    list.Controls.Clear();
                    var source = local ? localCommands : commands;
                    foreach (SavedServerCommand item in source.Where(c => string.Equals(c.Category, category, StringComparison.OrdinalIgnoreCase)).ToList())
                    {
                        var row = new FlowLayoutPanel { Width = 565, Height = 43, WrapContents = false };
                        var run = new Button { Text = item.Name, Width = 240, Height = 34 };
                        var edit = new Button { Text = AppLanguage.Text("Edit", "Modifier"), Width = 80, Height = 34 };
                        var delete = new Button { Text = AppLanguage.Text("Delete", "Supprimer"), Width = 80, Height = 34 };
                        run.Click += async (sender, e) => await RunCommandAsync(item.Command);
                        edit.Click += (sender, e) => { EditCommand(item, local); window.Close(); };
                        delete.Click += (sender, e) =>
                        {
                            string question = local ? AppLanguage.Text("Delete this server's command '", "Supprimer la commande de ce serveur '") + item.Name + "' ?" : AppLanguage.Text("Delete the shared command '", "Supprimer la commande partagée '") + item.Name + AppLanguage.Text("' for all servers?", "' pour tous les serveurs ?");
                            if (MessageBox.Show(window, question, AppLanguage.Text("Delete command", "Supprimer la commande"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
                            try { var next = source.Where(c => !ReferenceEquals(c, item)).ToList(); SaveCommands(next, local); RefreshCategories(); window.Close(); }
                            catch (Exception ex) { MessageBox.Show(window, AppLanguage.Text("Could not save commands: ", "Impossible d’enregistrer les commandes : ") + ex.Message, AppLanguage.Text("Commands", "Commandes"), MessageBoxButtons.OK, MessageBoxIcon.Error); }
                        };
                        row.Controls.Add(run); row.Controls.Add(edit); row.Controls.Add(delete); list.Controls.Add(row);
                    }
                };
                refresh();
                window.FormClosing += (sender, e) => { if (sending) e.Cancel = true; };
                UiTheme.Apply(window);
                window.ShowDialog(this);
            }
        }

        private void EditCommand(SavedServerCommand existing, bool local)
        {
            using (var dialog = new Form { Text = existing == null ? AppLanguage.Text("Add command", "Ajouter une commande") : AppLanguage.Text("Edit command", "Modifier la commande"), ClientSize = new Size(570, 270), StartPosition = FormStartPosition.CenterParent })
            {
                var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 2, RowCount = 5 };
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 115)); layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                var category = new TextBox { Dock = DockStyle.Fill, MaxLength = 60, Text = existing == null ? "General" : existing.Category };
                var name = new TextBox { Dock = DockStyle.Fill, MaxLength = 80, Text = existing == null ? "" : existing.Name };
                var command = new TextBox { Dock = DockStyle.Fill, MaxLength = 2048, Text = existing == null ? "" : existing.Command };
                layout.Controls.Add(new Label { Text = AppLanguage.Text("Category", "Catégorie"), AutoSize = true }, 0, 0); layout.Controls.Add(category, 1, 0);
                layout.Controls.Add(new Label { Text = AppLanguage.Text("Button name", "Nom du bouton"), AutoSize = true }, 0, 1); layout.Controls.Add(name, 1, 1);
                layout.Controls.Add(new Label { Text = AppLanguage.Text("Console command", "Commande console"), AutoSize = true }, 0, 2); layout.Controls.Add(command, 1, 2);
                var note = new Label { Text = AppLanguage.Text("One Minecraft console command, without a leading slash. Stored as plaintext. It will run with server-console permissions.", "Une commande console Minecraft sans slash initial, enregistrée en clair et exécutée avec les permissions de la console."), Dock = DockStyle.Fill };
                layout.Controls.Add(note, 0, 3); layout.SetColumnSpan(note, 2);
                var save = new Button { Text = AppLanguage.Text("Save", "Enregistrer"), AutoSize = true };
                layout.Controls.Add(save, 1, 4); dialog.Controls.Add(layout);
                save.Click += (sender, e) =>
                {
                    string text = command.Text.Trim();
                    if (string.IsNullOrWhiteSpace(category.Text) || string.IsNullOrWhiteSpace(name.Text) || !IsValidCommand(text))
                    {
                        MessageBox.Show(dialog, AppLanguage.Text("Enter a category, name and a single console command without a leading slash or control characters.", "Saisissez une catégorie, un nom et une commande console sans slash initial ni caractères de contrôle."), AppLanguage.Text("Invalid command", "Commande invalide"), MessageBoxButtons.OK, MessageBoxIcon.Warning); return;
                    }
                    var next = (local ? localCommands : commands).Where(c => !ReferenceEquals(c, existing)).ToList();
                    next.Add(new SavedServerCommand { Category = category.Text.Trim(), Name = name.Text.Trim(), Command = text });
                    try { SaveCommands(next, local); RefreshCategories(); dialog.Close(); }
                    catch (Exception ex) { MessageBox.Show(dialog, AppLanguage.Text("Could not save commands: ", "Impossible d’enregistrer les commandes : ") + ex.Message, AppLanguage.Text("Commands", "Commandes"), MessageBoxButtons.OK, MessageBoxIcon.Error); }
                };
                UiTheme.Apply(dialog); dialog.ShowDialog(this);
            }
        }

        private void BuildChunkyTab(TabPage page)
        {
            var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
            var layout = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(12), ColumnCount = 2, RowCount = 7 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 160)); layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < 4; i++) layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 85));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 120));
            var world = chunkyWorld;
            world.TextChanged += (sender, e) => { if (!updatingDimensionChoices) chunkyWorldEdited = true; };
            var shape = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 160 }; shape.Items.AddRange(new object[] { AppLanguage.Text("Square", "Carré"), AppLanguage.Text("Circle", "Cercle") }); shape.SelectedIndex = 0;
            var x = new NumericUpDown { Minimum = -30000000, Maximum = 30000000, Width = 120 };
            var z = new NumericUpDown { Minimum = -30000000, Maximum = 30000000, Width = 120 };
            var radius = new NumericUpDown { Minimum = 1, Maximum = 30000000, Value = 500, Width = 120 };
            layout.Controls.Add(new Label { Text = AppLanguage.Text("World / dimension", "Monde / dimension"), AutoSize = true }, 0, 0);
            var worldControls = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
            worldControls.Controls.Add(world);
            var refreshWorlds = new Button { Text = AppLanguage.Text("Refresh", "Actualiser"), AutoSize = true };
            refreshWorlds.Click += async (sender, e) => await RefreshDimensionsAsync();
            worldControls.Controls.Add(refreshWorlds);
            layout.Controls.Add(worldControls, 1, 0);
            layout.Controls.Add(new Label { Text = AppLanguage.Text("Shape", "Forme"), AutoSize = true }, 0, 1); layout.Controls.Add(shape, 1, 1);
            layout.Controls.Add(new Label { Text = AppLanguage.Text("Center X / Z", "Centre X / Z"), AutoSize = true }, 0, 2);
            var coords = new FlowLayoutPanel { Dock = DockStyle.Fill }; coords.Controls.Add(x); coords.Controls.Add(z); layout.Controls.Add(coords, 1, 2);
            layout.Controls.Add(new Label { Text = AppLanguage.Text("Radius (blocks)", "Rayon (blocs)"), AutoSize = true }, 0, 3); layout.Controls.Add(radius, 1, 3);
            layout.Controls.Add(dimensionStatus, 0, 4); layout.SetColumnSpan(dimensionStatus, 2);
            var note = new Label { Text = AppLanguage.Text("Stop the server before installing a compatible mod or plugin, then restart it. Check Chunky before generation. World names vary by server; each setting must be confirmed. No automatic CPU limit: large radii use substantial CPU and disk.", "Arrêtez le serveur avant d’installer le mod ou plugin compatible, puis redémarrez-le. Vérifiez Chunky avant la génération. Les noms des mondes varient selon le serveur ; chaque réglage doit être confirmé. Aucune limite CPU automatique : les grands rayons consomment beaucoup de CPU et de disque."), Dock = DockStyle.Fill };
            layout.Controls.Add(note, 0, 5); layout.SetColumnSpan(note, 2);
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = true, AutoScroll = true };
            var diagnostic = new Button { Text = AppLanguage.Text("Check Chunky", "Vérifier Chunky"), AutoSize = true };
            diagnostic.Click += async (sender, e) => await DiagnoseChunkyAsync();
            buttons.Controls.Add(diagnostic);
            var install = new Button { Text = AppLanguage.Text("Install Chunky mod", "Installer le mod Chunky"), AutoSize = true, Tag = UiTheme.InstallationAction };
            install.Click += async (sender, e) => await InstallExtensionAsync("Chunky");
            buttons.Controls.Add(install);
            var start = new Button { Text = AppLanguage.Text("Start generation", "Démarrer la génération"), AutoSize = true };
            start.Click += async (sender, e) =>
            {
                string w = world.Text.Trim();
                if (!System.Text.RegularExpressions.Regex.IsMatch(w, @"^[A-Za-z0-9_./:-]+$"))
                {
                    MessageBox.Show(this, AppLanguage.Text("Enter the exact loaded world or dimension identifier without spaces.", "Saisissez l’identifiant exact du monde ou de la dimension chargée, sans espaces."), "Chunky", MessageBoxButtons.OK, MessageBoxIcon.Warning); return;
                }
                string selectedShape = shape.SelectedIndex == 0 ? "square" : "circle";
                string centerX = x.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
                string centerZ = z.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
                string selectedRadius = radius.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
                await StartChunkyAsync(w, selectedShape, centerX, centerZ, selectedRadius);
            };
            buttons.Controls.Add(start);
            foreach (string action in new[] { "pause", "continue", "progress", "selection" })
            {
                string command = "chunky " + action;
                string label = action == "pause" ? AppLanguage.Text("Pause", "Pause")
                    : action == "continue" ? AppLanguage.Text("Continue", "Reprendre")
                    : action == "progress" ? AppLanguage.Text("Progress", "Progression")
                    : AppLanguage.Text("Selection", "Sélection");
                var button = new Button { Text = label, AutoSize = true };
                button.Click += async (sender, e) => await RunCommandAsync(command);
                buttons.Controls.Add(button);
            }
            layout.Controls.Add(buttons, 0, 6); layout.SetColumnSpan(buttons, 2);
            scroll.Controls.Add(layout);
            page.Controls.Add(scroll);
        }

        private async Task InstallExtensionAsync(string extension)
        {
            if (sending || !ConfirmProtectionInstallation(this, extension)) return;
            sending = true;
            bool showingProgress = true;
            status.Text = AppLanguage.Text("Checking server and installing ", "Vérification du serveur et installation de ") + extension + "...";
            installationOverlay.SetProgress(AppLanguage.Text("Checking that the server is stopped...", "Vérification de l’arrêt du serveur..."));
            installationOverlay.Visible = true;
            installationOverlay.BringToFront();
            installationOverlay.Focus();
            Cursor = Cursors.WaitCursor;
            var progress = new Progress<string>(message =>
            {
                if (showingProgress && !IsDisposed && !Disposing)
                    installationOverlay.SetProgress(message);
            });
            try
            {
                string result = await InstallRecommendedExtensionAsync(remoteDirectory, extension, progress);
                showingProgress = false;
                if (!IsDisposed && !Disposing)
                {
                    installationOverlay.Visible = false;
                    Cursor = Cursors.Default;
                    status.Text = result;
                    MessageBox.Show(this, result, AppLanguage.Text("Install ", "Installer ") + extension, MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
            catch (Exception ex)
            {
                Form_connection.LogToFile("Extension installation failed for " + extension + ": " + ex.Message);
                showingProgress = false;
                if (!IsDisposed && !Disposing)
                {
                    installationOverlay.Visible = false;
                    Cursor = Cursors.Default;
                    status.Text = extension + AppLanguage.Text(" installation could not be confirmed; no server restart was performed.", " : installation non confirmée ; le serveur n’a pas été redémarré.");
                    MessageBox.Show(this, extension + AppLanguage.Text(" installation could not be confirmed: ", " : installation non confirmée : ") + ex.Message + AppLanguage.Text("\n\nCheck the mods or plugins folder before retrying, especially after a connection error.", "\n\nVérifiez le dossier mods ou plugins avant de réessayer, surtout après une erreur de connexion."), AppLanguage.Text("Install ", "Installer ") + extension, MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
            finally
            {
                showingProgress = false;
                if (!IsDisposed && !Disposing)
                {
                    installationOverlay.Visible = false;
                    Cursor = Cursors.Default;
                }
                sending = false;
                if (!IsDisposed && !Disposing)
                    await DetectExtensionsAsync();
            }
        }

        // Choisit l'installateur selon le chargeur vérifié, sans traiter un modpack comme un serveur de plugins.
        internal static async Task<string> InstallRecommendedExtensionAsync(string remoteDirectory, string extension, IProgress<string> progress)
        {
            progress?.Report(AppLanguage.Text("Detecting server type...", "Détection du type de serveur..."));
            var platform = await Task.Run(() => Form_Plugins.GetCommandPlatform(remoteDirectory));
            if (extension == "DimThread")
            {
                if (platform.Item1 != "mod")
                    throw new InvalidOperationException(AppLanguage.Text("DimThread is a mod for Forge, NeoForge or Fabric. On a Paper/Spigot/Purpur server, use the Folia button of the advanced page instead.", "DimThread est un mod pour Forge, NeoForge ou Fabric. Sur un serveur Paper/Spigot/Purpur, utilisez plutôt le bouton Folia de la page avancée."));
                return await Task.Run(() => Form_Plugins.IsVerifiedFabricServer(remoteDirectory))
                    ? await Form_Plugins.InstallRecommendedAsync(remoteDirectory, extension, progress)
                    : await ChunkyModInstaller.InstallDimThreadAsync(remoteDirectory, progress);
            }
            if (platform.Item1 == "plugin")
            {
                if (extension == "spark")
                    throw new InvalidOperationException(AppLanguage.Text("Paper 1.21+ includes spark: start the server and use Check spark. For other plugin servers, install the compatible plugin from spark's official download page; automatic compatibility verification is not available.", "Paper 1.21+ inclut spark : démarrez le serveur et utilisez Vérifier spark. Pour les autres serveurs de plugins, installez le plugin compatible depuis la page officielle de spark ; la compatibilité ne peut pas être vérifiée automatiquement."));
                return await Form_Plugins.InstallRecommendedAsync(remoteDirectory, extension, progress);
            }
            if (platform.Item1 == "mod" && (extension == "Chunky" || extension == "WorldEdit" || extension == "spark"))
            {
                bool fabric = await Task.Run(() => Form_Plugins.IsVerifiedFabricServer(remoteDirectory));
                return fabric ? await Form_Plugins.InstallRecommendedAsync(remoteDirectory, extension, progress)
                    : extension == "Chunky" ? await ChunkyModInstaller.InstallAsync(remoteDirectory, progress)
                    : extension == "spark" ? await ChunkyModInstaller.InstallSparkAsync(remoteDirectory, progress)
                    : await ChunkyModInstaller.InstallWorldEditAsync(remoteDirectory, progress);
            }
            if (platform.Item1 == "mod" && extension == "GrimAC")
            {
                if (await Task.Run(() => Form_Plugins.IsVerifiedFabricServer(remoteDirectory)))
                    return await Form_Plugins.InstallRecommendedAsync(remoteDirectory, extension, progress);
                throw new InvalidOperationException(AppLanguage.Text("GrimAC requires a verified Bukkit or Fabric server, not Forge/NeoForge. Use the ServerHome collector for manual review instead.", "GrimAC nécessite un serveur Bukkit ou Fabric vérifié, pas Forge/NeoForge. Utilisez plutôt le collecteur ServerHome pour la revue manuelle."));
            }
            if (platform.Item1 == "mod" && extension == "CoreProtect")
                throw new InvalidOperationException(AppLanguage.Text("CoreProtect is a Bukkit plugin, not a Fabric/Forge/NeoForge mod. No file was installed.", "CoreProtect est un plugin Bukkit, pas un mod Fabric/Forge/NeoForge. Aucun fichier installé."));
            if (platform.Item1 == "mod" && extension == "EssentialsX")
                throw new InvalidOperationException(AppLanguage.Text("EssentialsX is a Bukkit plugin and cannot be installed on a Forge or NeoForge modpack without a verified plugin platform.", "EssentialsX est un plugin Bukkit et ne peut pas être installé sur un modpack Forge ou NeoForge sans plateforme de plugins vérifiée."));
            throw new InvalidOperationException(AppLanguage.Text("The server type could not be verified: ", "Impossible de vérifier le type de serveur : ") + platform.Item2);
        }

        private async Task DiagnoseChunkyAsync()
        {
            if (sending) return;
            if (loadingRcon) { MessageBox.Show(this, AppLanguage.Text("Wait until RCON settings finish loading.", "Attendez la fin du chargement des paramètres RCON."), "RCON", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            if (password.Text.Length == 0) { ShowRconHelp(this); return; }
            sending = true;
            status.Text = AppLanguage.Text("Checking Chunky files and command...", "Vérification des fichiers et de la commande Chunky...");
            int selectedPort = (int)port.Value;
            string secret = password.Text;
            try
            {
                string files = await Task.Run(() => ServerCommandTransport.FindExtensionCandidates(remoteDirectory, extensionPlatform));
                var result = await Task.Run(() => ServerCommandTransport.SendRemoteForServer(remoteDirectory, selectedPort, secret, "chunky"));
                string response = string.IsNullOrWhiteSpace(result.Item2) ? AppLanguage.Text("(empty response)", "(réponse vide)") : result.Item2;
                string advice = !result.Item1 ? AppLanguage.Text("The command could not be confirmed. See the details below.", "La commande n’a pas pu être confirmée. Voir les détails ci-dessous.")
                    : IsRejectedCommandResponse(response) ? AppLanguage.Text("The server did not recognize the Chunky command. Install the Chunky build for this server's loader and Minecraft version, then restart it. If already installed, check the startup log for load errors.", "Le serveur n’a pas reconnu la commande Chunky. Installez la version adaptée au chargeur et à la version Minecraft, puis redémarrez. Si elle est déjà installée, vérifiez les erreurs dans le journal de démarrage.")
                    : AppLanguage.Text("Review the response below. Chunky help confirms the command is available; a blank or unrelated response does not. If it is available, check the exact world identifier in the server console.", "Vérifiez la réponse ci-dessous. L’aide Chunky confirme la disponibilité de la commande, contrairement à une réponse vide ou sans rapport. Si elle est disponible, vérifiez l’identifiant exact du monde dans la console.");
                status.Text = AppLanguage.Text("Chunky check completed. Review the result.", "Vérification de Chunky terminée. Consultez le résultat.");
                MessageBox.Show(this, advice + "\n\n" + platformStatus.Text + AppLanguage.Text("\n\nCommand: chunky\nServer response:\n", "\n\nCommande : chunky\nRéponse du serveur :\n") + response + "\n\n" + files + AppLanguage.Text("\n\nNo generation was started. Confirm the RCON port belongs to the selected server.", "\n\nAucune génération n’a été lancée. Vérifiez que le port RCON correspond au serveur sélectionné."), AppLanguage.Text("Check Chunky", "Vérifier Chunky"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                status.Text = AppLanguage.Text("Chunky check failed.", "Échec de la vérification de Chunky.");
                MessageBox.Show(this, AppLanguage.Text("Could not check Chunky: ", "Impossible de vérifier Chunky : ") + ex.Message + AppLanguage.Text("\nNo generation was started.", "\nAucune génération n’a été lancée."), AppLanguage.Text("Check Chunky", "Vérifier Chunky"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally { sending = false; }
        }

        private async Task StartChunkyAsync(string world, string shape, string x, string z, string radius)
        {
            if (sending) return;
            if (loadingRcon) { MessageBox.Show(this, AppLanguage.Text("Wait until RCON settings finish loading.", "Attendez la fin du chargement des paramètres RCON."), "RCON", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            if (password.Text.Length == 0) { ShowRconHelp(this); return; }
            string shapeLabel = shape == "square" ? AppLanguage.Text("Square", "Carré") : AppLanguage.Text("Circle", "Cercle");
            string summary = AppLanguage.Text("World: ", "Monde : ") + world + AppLanguage.Text("\nShape: ", "\nForme : ") + shapeLabel + AppLanguage.Text("\nCenter: ", "\nCentre : ") + x + ", " + z + AppLanguage.Text("\nRadius: ", "\nRayon : ") + radius + AppLanguage.Text(" blocks", " blocs");
            if (MessageBox.Show(this, AppLanguage.Text("Apply these Chunky settings and start generation?\n\n", "Appliquer ces réglages Chunky et démarrer la génération ?\n\n") + summary + AppLanguage.Text("\n\nLarge areas can use substantial CPU and disk. Confirm the RCON port belongs to this server.", "\n\nLes grandes zones peuvent consommer beaucoup de CPU et de disque. Vérifiez que le port RCON correspond à ce serveur."), AppLanguage.Text("Start Chunky", "Démarrer Chunky"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            sending = true;
            status.Text = AppLanguage.Text("Configuring Chunky...", "Configuration de Chunky...");
            int selectedPort = (int)port.Value;
            string secret = password.Text;
            try
            {
                var steps = new[]
                {
                    Tuple.Create("chunky world " + world, "World changed to " + world + "."),
                    Tuple.Create("chunky shape " + shape, "Shape changed to " + shape + "."),
                    Tuple.Create("chunky center " + x + " " + z, "Center changed to " + x + ", " + z + "."),
                    Tuple.Create("chunky radius " + radius, "Radius changed to " + radius + ".")
                };
                // Ne lancer la génération que si Chunky confirme chacun des réglages précédents.
                foreach (var step in steps)
                {
                    var result = await Task.Run(() => ServerCommandTransport.SendRemoteForServer(remoteDirectory, selectedPort, secret, step.Item1));
                    if (!result.Item1 || !ChunkySettingConfirmed(step.Item2, result.Item2))
                    {
                        status.Text = AppLanguage.Text("Chunky setup stopped; generation was not started.", "Configuration Chunky interrompue ; la génération n’a pas démarré.");
                        MessageBox.Show(this, AppLanguage.Text("Chunky did not confirm the setting: ", "Chunky n’a pas confirmé le réglage : ") + step.Item1 + AppLanguage.Text("\n\nServer response: ", "\n\nRéponse du serveur : ") + (string.IsNullOrWhiteSpace(result.Item2) ? AppLanguage.Text("(empty)", "(vide)") : result.Item2) + AppLanguage.Text("\n\nGeneration was not started, but earlier settings may have changed. Use Check Chunky to verify the command and installation. Check the loaded world identifier and server version. Some versions or languages may not provide a recognizable confirmation.", "\n\nLa génération n’a pas démarré, mais les réglages précédents ont pu changer. Utilisez Vérifier Chunky pour contrôler la commande et l’installation. Vérifiez l’identifiant du monde chargé et la version du serveur. Certaines versions ou langues ne fournissent pas de confirmation reconnaissable."), AppLanguage.Text("Chunky setup", "Configuration Chunky"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                }
                var startResult = await Task.Run(() => ServerCommandTransport.SendRemoteForServer(remoteDirectory, selectedPort, secret, "chunky start"));
                if (!startResult.Item1)
                {
                    status.Text = AppLanguage.Text("Chunky start could not be confirmed; check the console before retrying.", "Démarrage de Chunky non confirmé ; vérifiez la console avant de réessayer.");
                    MessageBox.Show(this, startResult.Item2, "Chunky", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                bool rejected = IsRejectedCommandResponse(startResult.Item2);
                status.Text = rejected ? AppLanguage.Text("The server rejected the Chunky start command.", "Le serveur a rejeté la commande de démarrage Chunky.") : AppLanguage.Text("Start command sent; check the server response.", "Commande de démarrage envoyée ; vérifiez la réponse du serveur.");
                MessageBox.Show(this, string.IsNullOrWhiteSpace(startResult.Item2) ? AppLanguage.Text("No response received. Check the server console before retrying.", "Aucune réponse reçue. Vérifiez la console du serveur avant de réessayer.") : startResult.Item2, AppLanguage.Text("Chunky response", "Réponse Chunky"), MessageBoxButtons.OK, rejected ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                status.Text = AppLanguage.Text("Chunky could not be confirmed; check the server console before retrying.", "Opération Chunky non confirmée ; vérifiez la console avant de réessayer.");
                MessageBox.Show(this, AppLanguage.Text("Chunky operation failed: ", "Échec de l’opération Chunky : ") + ex.Message + AppLanguage.Text("\n\nCheck the server console before retrying.", "\n\nVérifiez la console du serveur avant de réessayer."), "Chunky", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally { sending = false; }
        }

        private static bool ChunkySettingConfirmed(string expected, string response)
        {
            if (string.IsNullOrWhiteSpace(response)) return false;
            string text = System.Text.RegularExpressions.Regex.Replace(response, @"\u00a7[0-9a-fk-or]", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();
            if (text.StartsWith("[Chunky] ", StringComparison.OrdinalIgnoreCase)) text = text.Substring("[Chunky] ".Length);
            if (string.Equals(text, expected, StringComparison.OrdinalIgnoreCase)) return true;
            return string.Equals(expected, "World changed to overworld.", StringComparison.OrdinalIgnoreCase)
                && string.Equals(text, "World changed to minecraft:overworld.", StringComparison.OrdinalIgnoreCase)
                || string.Equals(expected, "World changed to minecraft:overworld.", StringComparison.OrdinalIgnoreCase)
                && string.Equals(text, "World changed to overworld.", StringComparison.OrdinalIgnoreCase);
        }

        private async Task CheckExtensionAsync(string extension)
        {
            if (sending) return;
            sending = true;
            status.Text = AppLanguage.Text("Checking ", "Vérification de ") + extension + "...";
            try
            {
                var platform = await Task.Run(() => Form_Plugins.GetCommandPlatform(remoteDirectory));
                string files = await Task.Run(() => ServerCommandTransport.FindExtensionCandidates(remoteDirectory, platform.Item1));
                string state = await Task.Run(() => new RemoteServerSession(remoteDirectory).Status());
                if (IsDisposed || Disposing) return;
                status.Text = extension + AppLanguage.Text(" check completed.", " : vérification terminée.");
                MessageBox.Show(this, platform.Item2 + AppLanguage.Text("\nServer state: ", "\nÉtat du serveur : ") + state + "\n\n" + files
                    + AppLanguage.Text("\n\nA matching filename does not prove that the extension loaded. Start the server and check its startup log.", "\n\nUn nom de fichier correspondant ne prouve pas que l’extension est chargée. Démarrez le serveur et vérifiez son journal de démarrage.")
                    + (extension == "WorldEdit" ? AppLanguage.Text(" WorldEdit selection commands must be used by a player in game.", " Les commandes de sélection WorldEdit doivent être utilisées en jeu par un joueur.")
                        : extension == "EssentialsX" ? AppLanguage.Text(" EssentialsX requires a compatible plugin server.", " EssentialsX nécessite un serveur compatible avec les plugins.")
                        : AppLanguage.Text(" Axiom requires a compatible Fabric server and client. Check its official license and multiplayer requirements.", " Axiom nécessite un serveur et un client Fabric compatibles. Consultez sa licence officielle et ses exigences multijoueur.")),
                    AppLanguage.Text("Check ", "Vérifier ") + extension, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !Disposing)
                {
                    status.Text = extension + AppLanguage.Text(" check failed.", " : échec de la vérification.");
                    MessageBox.Show(this, AppLanguage.Text("Could not check ", "Impossible de vérifier ") + extension + ": " + ex.Message, AppLanguage.Text("Check ", "Vérifier ") + extension, MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
            finally { sending = false; }
        }

        private void BuildSparkTab(TabPage page)
        {
            var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(12), AutoScroll = true };
            panel.Controls.Add(new Label { Text = AppLanguage.Text("spark samples CPU activity to help identify expensive mods, plugins and server code. Profile while the lag occurs; the results are estimates, not a complete per-mod ranking.", "spark échantillonne l’activité CPU pour identifier les mods, plugins et parties du serveur coûteux. Profilez pendant les ralentissements ; les résultats sont des estimations, pas un classement complet par mod."), MaximumSize = new Size(680, 0), AutoSize = true });
            panel.Controls.Add(new Label { Text = AppLanguage.Text("Paper 1.21+ includes spark. For other plugin servers, use the official download page. Mod installation requires a stopped server and compatible loader and Minecraft version. Fabric dependencies are checked against the last startup log: restart if mods changed.", "Paper 1.21+ inclut spark. Pour les autres serveurs de plugins, utilisez la page officielle. L’installation du mod nécessite un serveur arrêté et un chargeur et une version Minecraft compatibles. Les dépendances Fabric sont vérifiées dans le dernier journal de démarrage : redémarrez si les mods ont changé."), MaximumSize = new Size(680, 0), AutoSize = true });
            var install = new Button { Text = AppLanguage.Text("Install spark mod", "Installer le mod spark"), Width = 220, Height = 36, Tag = UiTheme.InstallationAction };
            install.Click += async (sender, e) => await InstallExtensionAsync("spark");
            panel.Controls.Add(install);
            var check = new Button { Text = AppLanguage.Text("Check spark command", "Vérifier la commande spark"), Width = 220, Height = 36 };
            check.Click += async (sender, e) => await RunSparkCommandAsync("spark", false);
            panel.Controls.Add(check);
            var durationRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            durationRow.Controls.Add(new Label { Text = AppLanguage.Text("Profile duration (seconds):", "Durée du profilage (secondes) :"), AutoSize = true, Margin = new Padding(3, 10, 3, 3) });
            var duration = new NumericUpDown { Minimum = 30, Maximum = 3600, Value = 300, Width = 90 };
            durationRow.Controls.Add(duration);
            var start = new Button { Text = AppLanguage.Text("Start timed CPU profile", "Démarrer le profilage CPU chronométré"), AutoSize = true, Height = 36 };
            start.Click += async (sender, e) => await RunSparkCommandAsync("spark profiler start --timeout " + duration.Value.ToString(System.Globalization.CultureInfo.InvariantCulture), true);
            durationRow.Controls.Add(start);
            panel.Controls.Add(durationRow);
            panel.Controls.Add(new Label { Text = AppLanguage.Text("When the timer ends, check the server console for the report link. In the viewer, choose Sources to explore sampled activity by mod or plugin. Stopping or completing a profile normally uploads diagnostic data to spark's online viewer; treat the link as sensitive. For external servers, run profiling commands in their original console so the link is not lost.", "À la fin du chronomètre, consultez la console pour obtenir le lien du rapport. Dans le visualiseur, choisissez Sources pour examiner l’activité par mod ou plugin. L’arrêt ou la fin d’un profil envoie normalement des données de diagnostic au visualiseur en ligne de spark ; le lien est sensible. Pour les serveurs externes, exécutez les commandes de profilage dans leur console d’origine pour conserver le lien."), MaximumSize = new Size(680, 0), AutoSize = true });
            foreach (var item in new[] { Tuple.Create(AppLanguage.Text("Profile status", "État du profilage"), "spark profiler info"), Tuple.Create(AppLanguage.Text("Stop and get report", "Arrêter et obtenir le rapport"), "spark profiler stop"), Tuple.Create(AppLanguage.Text("Cancel without upload", "Annuler sans envoi"), "spark profiler cancel"), Tuple.Create(AppLanguage.Text("TPS and CPU", "TPS et CPU"), "spark tps"), Tuple.Create(AppLanguage.Text("Health summary", "Résumé de santé"), "spark health show") })
            {
                var button = new Button { Text = item.Item1, Width = 220, Height = 36 };
                string command = item.Item2;
                button.Click += async (sender, e) => await RunSparkCommandAsync(command, command == "spark profiler stop");
                panel.Controls.Add(button);
            }
            var website = new LinkLabel { Text = AppLanguage.Text("Official spark downloads and documentation", "Téléchargements et documentation officiels de spark"), AutoSize = true };
            website.LinkClicked += (sender, e) =>
            {
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://spark.lucko.me/download") { UseShellExecute = true }); }
                catch (Exception ex) { MessageBox.Show(this, AppLanguage.Text("Could not open spark downloads: ", "Impossible d’ouvrir les téléchargements spark : ") + ex.Message, "spark", MessageBoxButtons.OK, MessageBoxIcon.Error); }
            };
            panel.Controls.Add(website);
            page.Controls.Add(panel);
        }

        private async Task RunSparkCommandAsync(string command, bool needsPersistentConsole)
        {
            if (sending) return;
            sending = true;
            bool useRcon = false;
            try
            {
                var session = new RemoteServerSession(remoteDirectory);
                string state = await Task.Run(() => session.Status());
                if (state == "MANAGED")
                {
                    string result = await Task.Run(() => session.Send(command));
                    if (result != "SENT") throw new InvalidOperationException(AppLanguage.Text("The command was not sent: ", "La commande n’a pas été envoyée : ") + result + ".");
                    status.Text = AppLanguage.Text("Command sent to the server console; check its output.", "Commande envoyée à la console du serveur ; vérifiez sa sortie.");
                    MessageBox.Show(this, AppLanguage.Text("Command sent. Check the server console for the response and any report link.", "Commande envoyée. Consultez la console du serveur pour la réponse et le lien éventuel du rapport."), "spark", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                else if (state == "EXTERNAL" && !needsPersistentConsole)
                    useRcon = true;
                else if (state == "EXTERNAL")
                    MessageBox.Show(this, AppLanguage.Text("This server uses an external console. Run this command in that console to receive the report link:\n\n", "Ce serveur utilise une console externe. Exécutez-y cette commande pour obtenir le lien du rapport :\n\n") + command, "spark", MessageBoxButtons.OK, MessageBoxIcon.Information);
                else
                    MessageBox.Show(this, AppLanguage.Text("The server is not available for commands: ", "Le serveur n’est pas disponible pour les commandes : ") + state + ".", "spark", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            catch (Exception ex)
            {
                status.Text = AppLanguage.Text("spark command could not be confirmed; check the server console before retrying.", "Commande spark non confirmée ; vérifiez la console avant de réessayer.");
                MessageBox.Show(this, AppLanguage.Text("Could not confirm the spark command: ", "Impossible de confirmer la commande spark : ") + ex.Message, "spark", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally { sending = false; }
            if (useRcon && !IsDisposed && !Disposing) await RunCommandAsync(command);
        }

        private void BuildDimThreadTab(TabPage page)
        {
            var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(12), AutoScroll = true };
            Func<string, string, Label> text = (en, fr) => new Label { Text = AppLanguage.Text(en, fr), MaximumSize = new Size(680, 0), AutoSize = true, Margin = new Padding(3, 3, 3, 8) };
            panel.Controls.Add(text("DimThread runs each dimension (Overworld, Nether, End...) on its own thread so the main core is less loaded. It is a server mod for Forge, NeoForge and Fabric: players do not need it. It works out of the box; the settings below are optional. They are game rules saved in the world, so they are applied once and need a running server with RCON.",
                "DimThread fait tourner chaque dimension (Overworld, Nether, End...) sur son propre thread pour soulager le cœur principal. C’est un mod serveur pour Forge, NeoForge et Fabric : les joueurs n’en ont pas besoin. Il fonctionne sans réglage ; les options ci-dessous sont facultatives. Ce sont des règles de jeu enregistrées dans le monde : elles s’appliquent une seule fois et demandent un serveur démarré avec RCON."));
            var install = new Button { Text = AppLanguage.Text("Install DimThread", "Installer DimThread"), Width = 260, Height = 36, Tag = UiTheme.InstallationAction };
            install.Click += async (sender, e) => await InstallExtensionAsync("DimThread");
            panel.Controls.Add(install);

            panel.Controls.Add(new Label { Text = AppLanguage.Text("Automatic mode", "Mode automatique"), AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(3, 14, 3, 3) });
            panel.Controls.Add(text("Reads the number of CPU cores of the Ubuntu machine, picks one thread per dimension (at least one core is kept for the main thread), shows the plan, then activates DimThread and sets the thread count.",
                "Lit le nombre de cœurs de la machine Ubuntu, choisit un thread par dimension (au moins un cœur reste pour le thread principal), affiche le plan, puis active DimThread et règle le nombre de threads."));
            var auto = new Button { Text = AppLanguage.Text("Configure automatically", "Configurer automatiquement"), Width = 260, Height = 36 };
            auto.Click += async (sender, e) => await ConfigureDimThreadAutomaticallyAsync();
            panel.Controls.Add(auto);

            panel.Controls.Add(new Label { Text = AppLanguage.Text("Manual mode", "Mode manuel"), AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(3, 14, 3, 3) });
            var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            row.Controls.Add(new Label { Text = AppLanguage.Text("Threads (one per dimension):", "Threads (un par dimension) :"), AutoSize = true, Margin = new Padding(3, 10, 3, 3) });
            row.Controls.Add(dimThreadCount);
            var apply = new Button { Text = AppLanguage.Text("Apply thread count", "Appliquer le nombre de threads"), AutoSize = true, Height = 36 };
            apply.Click += async (sender, e) =>
            {
                dimThreadCount.Value = Math.Min(dimThreadCount.Maximum, Math.Max(dimThreadCount.Minimum, dimThreadCount.Value));
                await RunDimThreadCommandsAsync(new[] { "gamerule dimthread_thread_count " + ((int)dimThreadCount.Value).ToString(System.Globalization.CultureInfo.InvariantCulture) });
            };
            row.Controls.Add(apply);
            panel.Controls.Add(row);
            panel.Controls.Add(dimThreadLimit);
            dimThreadLimit.Text = AppLanguage.Text("Reading the number of CPU cores of the machine...", "Lecture du nombre de cœurs de la machine...");
            var ignored = LimitDimThreadToCoresAsync();
            var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            foreach (var item in new[] { Tuple.Create(AppLanguage.Text("Enable", "Activer"), "gamerule dimthread_active true"), Tuple.Create(AppLanguage.Text("Disable", "Désactiver"), "gamerule dimthread_active false") })
            {
                var button = new Button { Text = item.Item1, Width = 130, Height = 36 };
                string command = item.Item2;
                button.Click += async (sender, e) => await RunDimThreadCommandsAsync(new[] { command });
                buttons.Controls.Add(button);
            }
            var read = new Button { Text = AppLanguage.Text("Read current state", "Lire l’état actuel"), AutoSize = true, Height = 36 };
            read.Click += async (sender, e) => await RunDimThreadCommandsAsync(new[] { "gamerule dimthread_active", "gamerule dimthread_thread_count" });
            buttons.Controls.Add(read);
            panel.Controls.Add(buttons);
            panel.Controls.Add(text("The same commands can be typed in the server console: /gamerule dimthread_active true|false and /gamerule dimthread_thread_count <number>. Keep at least dimensions + 1 CPU cores available, otherwise the server gets slower.",
                "Ces commandes peuvent aussi être tapées dans la console du serveur : /gamerule dimthread_active true|false et /gamerule dimthread_thread_count <nombre>. Gardez au moins dimensions + 1 cœurs disponibles, sinon le serveur ralentit."));

            panel.Controls.Add(new Label { Text = AppLanguage.Text("CPU cores between servers", "Cœurs du processeur entre serveurs"), AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(3, 14, 3, 3) });
            panel.Controls.Add(text("DimThread needs free cores. If several servers share the machine, choose by hand which cores each server may use.",
                "DimThread a besoin de cœurs libres. Si plusieurs serveurs se partagent la machine, choisissez à la main les cœurs que chaque serveur peut utiliser."));
            var affinity = new Button { Text = AppLanguage.Text("Distribute CPU cores...", "Répartir les cœurs du processeur..."), Width = 260, Height = 36 };
            affinity.Click += (sender, e) => { using (var dialog = new CpuAffinityDialog()) dialog.ShowDialog(this); };
            panel.Controls.Add(affinity);
            panel.Controls.Add(dimThreadStatus);
            page.Controls.Add(panel);
        }

        // Le nombre de threads ne peut pas dépasser le nombre de cœurs de la machine Ubuntu.
        private void ApplyDimThreadCoreLimit(int cores)
        {
            if (IsDisposed || Disposing || cores < 1) return;
            dimThreadCount.Maximum = cores;
            if (dimThreadCount.Value > cores) dimThreadCount.Value = cores;
            dimThreadLimit.Text = AppLanguage.Text("This machine has ", "Cette machine a ") + cores + AppLanguage.Text(" CPU cores: the thread count cannot exceed this number.", " cœurs : le nombre de threads ne peut pas dépasser ce nombre.");
        }

        private async Task LimitDimThreadToCoresAsync()
        {
            try
            {
                int cores = (await Task.Run(() => new CpuAffinity().Scan())).UsableCount;
                ApplyDimThreadCoreLimit(cores);
            }
            catch (Exception)
            {
                if (!IsDisposed && !Disposing)
                    dimThreadLimit.Text = AppLanguage.Text("The number of cores could not be read: the maximum is not enforced.", "Le nombre de cœurs n’a pas pu être lu : le maximum n’est pas appliqué.");
            }
        }

        private async Task ConfigureDimThreadAutomaticallyAsync()
        {
            if (sending) return;
            dimThreadStatus.Text = AppLanguage.Text("Reading the machine...", "Lecture de la machine...");
            int cores;
            try { cores = (await Task.Run(() => new CpuAffinity().Scan())).UsableCount; }
            catch (Exception ex)
            {
                if (!IsDisposed && !Disposing) dimThreadStatus.Text = AppLanguage.Text("Could not read the CPU cores: ", "Impossible de lire les cœurs du processeur : ") + ex.Message + AppLanguage.Text(" Use the manual mode.", " Utilisez le mode manuel.");
                return;
            }
            if (IsDisposed || Disposing) return;
            ApplyDimThreadCoreLimit(cores);
            int dimensions = extensionPlatform == "mod" ? Math.Max(3, chunkyWorld.Items.Count) : 3;
            int threads = Math.Max(1, Math.Min(dimensions, cores - 1));
            string plan = AppLanguage.Text("Machine: ", "Machine : ") + cores + AppLanguage.Text(" CPU cores.\nDimensions counted: ", " cœurs.\nDimensions comptées : ") + dimensions + ".\n\n"
                + "gamerule dimthread_active true\ngamerule dimthread_thread_count " + threads
                + (cores <= dimensions ? "\n\n" + AppLanguage.Text("The machine has few cores: the gain will be small and other servers may be slowed down.", "La machine a peu de cœurs : le gain sera faible et d’autres serveurs peuvent être ralentis.") : string.Empty)
                + "\n\n" + AppLanguage.Text("Send these commands to the running server?", "Envoyer ces commandes au serveur en cours d’exécution ?");
            if (MessageBox.Show(this, plan, "DimThread", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            {
                dimThreadStatus.Text = AppLanguage.Text("Cancelled: nothing was changed.", "Annulé : rien n’a été modifié.");
                return;
            }
            if (await RunDimThreadCommandsAsync(new[] { "gamerule dimthread_active true", "gamerule dimthread_thread_count " + threads.ToString(System.Globalization.CultureInfo.InvariantCulture) }) && !IsDisposed && !Disposing)
                dimThreadCount.Value = threads;
        }

        private async Task<bool> RunDimThreadCommandsAsync(IList<string> commandList)
        {
            if (sending) return false;
            if (loadingRcon) { dimThreadStatus.Text = AppLanguage.Text("Wait until the RCON settings have finished loading.", "Attendez la fin du chargement des paramètres RCON."); return false; }
            if (password.Text.Length == 0) { ShowRconHelp(this); return false; }
            sending = true;
            dimThreadStatus.Text = AppLanguage.Text("Sending...", "Envoi...");
            string secret = password.Text;
            int selectedPort = (int)port.Value;
            try
            {
                var report = new StringBuilder();
                foreach (string command in commandList)
                {
                    Tuple<bool, string> result = await Task.Run(() => ServerCommandTransport.SendRemoteForServer(remoteDirectory, selectedPort, secret, command));
                    if (IsDisposed || Disposing) return false;
                    if (!result.Item1)
                    {
                        dimThreadStatus.Text = result.Item2;
                        MessageBox.Show(this, result.Item2, "RCON", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return false;
                    }
                    if (IsRejectedCommandResponse(result.Item2))
                    {
                        dimThreadStatus.Text = AppLanguage.Text("The server rejected the command: DimThread is probably not installed or not loaded yet (restart the server after installing it). ", "Le serveur a rejeté la commande : DimThread n’est probablement pas installé ou pas encore chargé (redémarrez le serveur après l’installation). ") + result.Item2;
                        return false;
                    }
                    report.AppendLine(command + " → " + (string.IsNullOrWhiteSpace(result.Item2) ? AppLanguage.Text("no response", "pas de réponse") : result.Item2.Trim()));
                }
                dimThreadStatus.Text = report.ToString().TrimEnd();
                return true;
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !Disposing) dimThreadStatus.Text = AppLanguage.Text("Command could not be confirmed; check the server console: ", "Commande non confirmée ; vérifiez la console du serveur : ") + ex.Message;
                return false;
            }
            finally { sending = false; }
        }

        private void BuildProtectionTab(TabPage page, bool grim)
        {
            string extension = grim ? "GrimAC" : "CoreProtect";
            var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(12), AutoScroll = true };
            panel.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(680, 0), Text = grim
                ? AppLanguage.Text("GrimAC provides independent movement checks on compatible Bukkit or Fabric servers. Do not install a Bukkit jar on Forge/NeoForge. Review its exact version and dependencies. Its console alerts are read by the ServerHome log analysis as an extra weighted signal (never a verdict, never proof on their own). Grim can apply setbacks or configured commands: review its configuration before enabling it; ServerHome does not disable those actions for you.", "GrimAC effectue ses propres contrôles de mouvement sur les serveurs Bukkit ou Fabric compatibles. N’installez pas un jar Bukkit sur Forge/NeoForge. Vérifiez version et dépendances. Ses alertes console sont lues par l’analyse des logs ServerHome comme un signal supplémentaire pondéré (jamais un verdict, jamais une preuve à elles seules). Grim peut appliquer des corrections de position ou commandes configurées : examinez sa configuration avant activation ; ServerHome ne désactive pas ces actions à votre place.")
                : AppLanguage.Text("CoreProtect is a Bukkit plugin for action history and investigating griefing, not a movement anti-cheat. Use a compatible plugin server, not a plain Fabric/Forge/NeoForge modpack. Lookups require its own recorded history; it cannot recover events from before installation. No automatic rollback or purge is offered here.", "CoreProtect est un plugin Bukkit d’historique des actions et d’enquête sur le grief, pas un anti-cheat de mouvement. Utilisez un serveur de plugins compatible, pas un modpack Fabric/Forge/NeoForge ordinaire. Les recherches nécessitent son historique enregistré ; les événements antérieurs à l’installation ne sont pas récupérables. Aucun rollback ni purge automatique n’est proposé ici.") });
            var website = new LinkLabel { AutoSize = true, Text = AppLanguage.Text("Official downloads and configuration", "Téléchargements et configuration officiels") };
            website.LinkClicked += (sender, e) => OpenProtectionWebsite(this, grim);
            panel.Controls.Add(website);
            var automatic = new Button { AutoSize = true, Height = 36, Text = AppLanguage.Text("Install automatically: ", "Installer automatiquement : ") + extension, Tag = UiTheme.InstallationAction };
            automatic.Click += async (sender, e) => await InstallExtensionAsync(extension);
            panel.Controls.Add(automatic);
            var install = new Button { AutoSize = true, Height = 36, Text = AppLanguage.Text("Choose/import a compatible jar...", "Choisir/importer un jar compatible..."), Tag = UiTheme.InstallationAction };
            install.Click += (sender, e) =>
            {
                if (sending) return;
                if (MessageBox.Show(this, AppLanguage.Text("Back up and stop the server first. Review compatibility, dependencies and the extension's actions before installing. Use the official download; installation does not confirm loading.", "Sauvegardez et arrêtez le serveur. Vérifiez compatibilité, dépendances et actions de l’extension avant installation. Utilisez le téléchargement officiel ; l’installation ne confirme pas le chargement."), extension, MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
                using (var dialog = new Form_Plugins(remoteDirectory)) dialog.ShowDialog(this);
            };
            panel.Controls.Add(install);
            foreach (string command in grim ? new[] { "grim help", "grim version" } : new[] { "co help", "co status" })
            {
                string value = command;
                var button = new Button { AutoSize = true, Height = 36, Text = value };
                button.Click += async (sender, e) => await RunCommandAsync(value);
                panel.Controls.Add(button);
            }
            panel.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(680, 0), Text = AppLanguage.Text("Without these extensions: ServerHome manual review uses its own compatible collector. Missing extensions never mean a player is clean. If the collector is also absent, measurements are unavailable, but saved reviews and statistics remain accessible.", "Sans ces extensions : la revue manuelle ServerHome utilise son propre collecteur compatible. Leur absence ne signifie jamais qu’un joueur est sain. Si le collecteur est aussi absent, les mesures sont indisponibles, mais les revues enregistrées et statistiques restent accessibles.") });
            var fallback = new Button { AutoSize = true, Height = 36, Text = AppLanguage.Text("ServerHome review / fallback collector", "Revue ServerHome / collecteur de secours") };
            fallback.Click += (sender, e) =>
            {
                try
                {
                    using (var monitor = new AntiCheatMonitor(new AntiCheatEndpoint(remoteDirectory)))
                    using (var dialog = new AntiCheatDialog(monitor)) dialog.ShowDialog(this);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Runtime.Serialization.SerializationException || ex is ArgumentException)
                { Form_connection.LogToFile("Protection review failed: " + ex.Message); MessageBox.Show(this, ex.Message, extension, MessageBoxButtons.OK, MessageBoxIcon.Error); }
            };
            panel.Controls.Add(fallback);
            page.Controls.Add(panel);
        }

        internal static bool ConfirmProtectionInstallation(IWin32Window owner, string extension)
        {
            if (extension == "DimThread")
                return MessageBox.Show(owner, AppLanguage.Text("DimThread runs each dimension (Overworld, Nether, End...) on its own thread so the main core is less loaded and a freeze in one dimension no longer blocks the others.\n\nUnlike Folia it is a mod added to your modpack: some mods are not thread-safe, which can cause crashes or odd behaviour, especially around portals and teleports. Keep a backup and test before opening the server.\n\nOnly a release matching the loader and Minecraft version is installed (Forge/NeoForge up to 1.21.1; Fabric only as a beta). The server must be stopped; no existing file is replaced and it is not restarted automatically. Install it?", "DimThread fait tourner chaque dimension (Overworld, Nether, End...) sur son propre thread : le cœur principal est moins chargé et un freeze dans une dimension ne bloque plus les autres.\n\nContrairement à Folia, c’est un mod ajouté à votre modpack : certains mods ne supportent pas le multithread, ce qui peut causer des crashs ou des comportements étranges, surtout autour des portails et téléportations. Gardez une sauvegarde et testez avant d’ouvrir le serveur.\n\nSeule une version correspondant au chargeur et à la version de Minecraft est installée (Forge/NeoForge jusqu’à 1.21.1 ; Fabric uniquement en beta). Le serveur doit être arrêté ; aucun fichier existant n’est remplacé et il n’est pas redémarré automatiquement. L’installer ?"), extension, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes;
            if (extension != "CoreProtect" && extension != "GrimAC") return true;
            string message = AppLanguage.Text("Download a compatible stable release from the official Modrinth project and install it after backing up and stopping the server? No existing extension will be replaced; the server will not restart automatically.", "Télécharger une version stable compatible depuis le projet officiel Modrinth et l’installer après sauvegarde et arrêt du serveur ? Aucune extension existante ne sera remplacée ; aucun redémarrage automatique.");
            message += extension == "GrimAC"
                ? AppLanguage.Text("\n\nGrimAC can apply setbacks and configured commands. ServerHome does not disable them. Review its configuration before restarting; its console alerts are read by the ServerHome log analysis as a weighted signal. Unverifiable dependencies or versions are refused.", "\n\nGrimAC peut appliquer des corrections de position et commandes configurées. ServerHome ne les désactive pas. Vérifiez sa configuration avant redémarrage ; ses alertes console sont lues par l’analyse des logs ServerHome comme un signal pondéré. Dépendances ou versions non vérifiables refusées.")
                : AppLanguage.Text("\n\nCoreProtect records action history from installation onward. It is not a movement anti-cheat and does not reconstruct earlier events.", "\n\nCoreProtect enregistre l’historique à partir de son installation. Ce n’est pas un anti-cheat de mouvement et il ne reconstitue pas les événements antérieurs.");
            return MessageBox.Show(owner, message, extension, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes;
        }

        // Supprime uniquement les jars confirmés par l'utilisateur ; la configuration et les données de l'extension restent en place.
        internal static async Task RemoveExtensionWithConfirmationAsync(IWin32Window owner, string directory, string platform, string extension)
        {
            try
            {
                var current = await Task.Run(() => ServerCommandTransport.ReadExtensionCandidates(directory, platform));
                var names = current.TryGetValue(extension, out List<string> found) ? new List<string>(found) : new List<string>();
                if (names.Count == 0)
                {
                    MessageBox.Show(owner, AppLanguage.Text("No matching file found in mods/plugins; nothing to remove.", "Aucun fichier correspondant trouvé dans mods/plugins ; rien à supprimer."), extension, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                string message = AppLanguage.Text("Delete these files from the server?", "Supprimer ces fichiers du serveur ?") + "\n\n" + string.Join("\n", names) + "\n\n"
                    + AppLanguage.Text("The server must be stopped. Only these jar files are deleted; settings and data (config/, plugins/<name>/) are kept. This cannot be undone, but you can reinstall the extension later.", "Le serveur doit être arrêté. Seuls ces fichiers jar sont supprimés ; la configuration et les données (config/, plugins/<nom>/) sont conservées. Action irréversible, mais vous pourrez réinstaller l’extension ensuite.");
                if (MessageBox.Show(owner, message, AppLanguage.Text("Remove ", "Supprimer ") + extension, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                var removed = await Task.Run(() => ServerCommandTransport.RemoveExtensionFiles(directory, platform, extension, names));
                MessageBox.Show(owner, removed.Count == 0
                    ? AppLanguage.Text("No file was removed: the files changed since the list was read.", "Aucun fichier supprimé : les fichiers ont changé depuis la lecture de la liste.")
                    : AppLanguage.Text("Removed: ", "Supprimé : ") + string.Join(", ", removed), extension, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                Form_connection.LogToFile("Extension removal failed for " + extension + ": " + ex.Message);
                MessageBox.Show(owner, AppLanguage.Text("Could not remove ", "Impossible de supprimer ") + extension + " : " + ex.Message, extension, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        internal static void OpenProtectionWebsite(IWin32Window owner, bool grim)
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(grim ? "https://github.com/GrimAnticheat/Grim/tree/2.0" : "https://docs.coreprotect.net/") { UseShellExecute = true }); }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException)
            { Form_connection.LogToFile("Protection documentation failed: " + ex.Message); MessageBox.Show(owner, ex.Message, grim ? "GrimAC" : "CoreProtect", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        }

        private void BuildWorldEditTab(TabPage page)
        {
            var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(12), AutoScroll = true };
            panel.Controls.Add(new Label { Text = AppLanguage.Text("Install the WorldEdit mod for Fabric/Forge/NeoForge or the plugin for Paper/Spigot/Purpur. Stop the server before installation, then start it to load WorldEdit. These selection commands are used in game, not from the server console. Grant the appropriate permissions first.", "Installez le mod WorldEdit pour Fabric/Forge/NeoForge ou le plugin pour Paper/Spigot/Purpur. Arrêtez le serveur avant l’installation, puis démarrez-le pour charger WorldEdit. Ces commandes de sélection s’utilisent en jeu, pas dans la console du serveur. Accordez d’abord les permissions nécessaires."), MaximumSize = new Size(680, 0), AutoSize = true });
            var install = new Button { Text = AppLanguage.Text("Install WorldEdit", "Installer WorldEdit"), Width = 220, Height = 36, Tag = UiTheme.InstallationAction };
            install.Click += async (sender, e) => await InstallExtensionAsync("WorldEdit");
            panel.Controls.Add(install);
            var check = new Button { Text = AppLanguage.Text("Check WorldEdit", "Vérifier WorldEdit"), Width = 220, Height = 36 };
            check.Click += async (sender, e) => await CheckExtensionAsync("WorldEdit");
            panel.Controls.Add(check);
            foreach (string example in new[] { "//wand", "//pos1", "//pos2", "//undo" })
            {
                string value = example;
                var button = new Button { Text = AppLanguage.Text("Copy ", "Copier ") + value, Width = 220, Height = 36 };
                button.Click += (sender, e) => { try { Clipboard.SetText(value); status.Text = AppLanguage.Text("Copied ", "Copié : ") + value + AppLanguage.Text(". Paste it in game.", ". Collez-le en jeu."); } catch (Exception ex) { MessageBox.Show(this, AppLanguage.Text("Could not copy: ", "Impossible de copier : ") + ex.Message); } };
                panel.Controls.Add(button);
            }
            page.Controls.Add(panel);
        }

        private void BuildEssentialsTab(TabPage page)
        {
            var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(12), AutoScroll = true };
            panel.Controls.Add(platformStatus);
            panel.Controls.Add(new Label { Text = AppLanguage.Text("Requires the EssentialsX plugin on Paper, Spigot or Purpur. A modpack does not necessarily support Bukkit plugins. Stop the server before installation, then start it to load the plugin. Send an announcement through the server console.", "Nécessite le plugin EssentialsX sur Paper, Spigot ou Purpur. Un modpack ne prend pas nécessairement en charge les plugins Bukkit. Arrêtez le serveur avant l’installation, puis démarrez-le pour charger le plugin. Envoyez une annonce par la console du serveur."), MaximumSize = new Size(680, 0), AutoSize = true });
            var install = new Button { Text = AppLanguage.Text("Install EssentialsX", "Installer EssentialsX"), Width = 220, Height = 36, Tag = UiTheme.InstallationAction };
            install.Click += async (sender, e) => await InstallExtensionAsync("EssentialsX");
            panel.Controls.Add(install);
            var check = new Button { Text = AppLanguage.Text("Check EssentialsX", "Vérifier EssentialsX"), Width = 220, Height = 36 };
            check.Click += async (sender, e) => await CheckExtensionAsync("EssentialsX");
            panel.Controls.Add(check);
            var message = new TextBox { Width = 550, MaxLength = 500 };
            var send = essentialsBroadcast;
            send.Click += async (sender, e) =>
            {
                if (string.IsNullOrWhiteSpace(message.Text) || message.Text.Any(char.IsControl)) { MessageBox.Show(this, AppLanguage.Text("Enter a single-line announcement.", "Saisissez une annonce sur une seule ligne."), "EssentialsX", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
                await RunCommandAsync("essentials:broadcast " + message.Text.Trim());
            };
            panel.Controls.Add(message); panel.Controls.Add(send); page.Controls.Add(panel);
        }

        private void BuildAxiomTab(TabPage page)
        {
            var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(12), AutoScroll = true };
            panel.Controls.Add(new Label { Text = AppLanguage.Text("Axiom is an in-game editor. Its official mod uses Fabric and requires Fabric API; players also need the client mod. Forge/NeoForge and Bukkit plugins are not officially supported. Multiplayer use can require a license or whitelist. Review the official terms before installing.", "Axiom est un éditeur en jeu. Son mod officiel utilise Fabric et nécessite Fabric API ; les joueurs ont aussi besoin du mod client. Forge/NeoForge et les plugins Bukkit ne sont pas officiellement pris en charge. Le multijoueur peut nécessiter une licence ou une liste blanche. Consultez les conditions officielles avant l’installation."), MaximumSize = new Size(680, 0), AutoSize = true });
            panel.Controls.Add(new Label { Text = AppLanguage.Text("Automatic Axiom installation is not available yet. Use the official project to review its terms and installation instructions.", "L’installation automatique d’Axiom n’est pas encore disponible. Consultez le projet officiel pour ses conditions et instructions d’installation."), MaximumSize = new Size(680, 0), AutoSize = true });
            var check = new Button { Text = AppLanguage.Text("Check Axiom", "Vérifier Axiom"), Width = 220, Height = 36 };
            check.Click += async (sender, e) => await CheckExtensionAsync("Axiom");
            panel.Controls.Add(check);
            var website = new LinkLabel { Text = AppLanguage.Text("Open the official Axiom project", "Ouvrir le projet officiel Axiom"), AutoSize = true };
            website.LinkClicked += (sender, e) =>
            {
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://modrinth.com/mod/axiom") { UseShellExecute = true }); }
                catch (Exception ex) { MessageBox.Show(this, AppLanguage.Text("Could not open the Axiom project: ", "Impossible d’ouvrir le projet Axiom : ") + ex.Message, "Axiom", MessageBoxButtons.OK, MessageBoxIcon.Error); }
            };
            panel.Controls.Add(website);
            page.Controls.Add(panel);
        }

        private static bool IsValidCommand(string command)
        {
            return !string.IsNullOrWhiteSpace(command) && command.Length <= 2048 && command[0] != '/' && !command.Any(char.IsControl);
        }

        private static bool IsRejectedCommandResponse(string response)
        {
            return !string.IsNullOrEmpty(response) && (response.IndexOf("Unknown or incomplete command", StringComparison.OrdinalIgnoreCase) >= 0
                || response.IndexOf("Unknown command", StringComparison.OrdinalIgnoreCase) >= 0
                || response.IndexOf("Incorrect argument", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private static void ShowRconHelp(IWin32Window owner)
        {
            MessageBox.Show(owner,
                AppLanguage.Text("RCON has no username; its password is separate from SSH.\n\n", "RCON n’a pas de nom d’utilisateur ; son mot de passe est distinct de SSH.\n\n") +
                AppLanguage.Text("Use Configure RCON... in Commands and mods or Plugins to set the port, password and activation. Save and restart the Minecraft server.\n\n", "Dans Commandes et mods ou Plugins, utilisez Configurer RCON... pour définir le port, le mot de passe et l’activation. Enregistrez et redémarrez le serveur Minecraft.\n\n") +
                AppLanguage.Text("ServerHome reads server.properties over SSH. The password is stored there and grants console access: use a strong, unique password.\n\n", "ServerHome lit server.properties via SSH. Le mot de passe y est enregistré et donne accès à la console : utilisez un mot de passe fort et unique.\n\n") +
                AppLanguage.Text("ServerHome connects over SSH to Ubuntu's local RCON port. Do not expose it to the internet; restrict external access with the firewall.", "ServerHome se connecte via SSH au port RCON local d’Ubuntu. Ne l’exposez pas à Internet ; limitez les accès externes avec le pare-feu."),
                AppLanguage.Text("RCON setup", "Configuration RCON"), MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private async Task RunCommandAsync(string command)
        {
            if (sending) return;
            Form owner = Form.ActiveForm ?? this;
            if (loadingRcon) { MessageBox.Show(owner, AppLanguage.Text("Wait until the RCON settings have finished loading.", "Attendez la fin du chargement des paramètres RCON."), "RCON", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            if (!IsValidCommand(command)) { MessageBox.Show(owner, AppLanguage.Text("Invalid console command.", "Commande console invalide."), AppLanguage.Text("Commands", "Commandes"), MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            if (password.Text.Length == 0) { ShowRconHelp(owner); return; }
            sending = true;
            status.Text = AppLanguage.Text("Sending command...", "Envoi de la commande...");
            string secret = password.Text;
            int selectedPort = (int)port.Value;
            try
            {
                Tuple<bool, string> result = await Task.Run(() => ServerCommandTransport.SendRemoteForServer(remoteDirectory, selectedPort, secret, command));
                if (!result.Item1)
                {
                    status.Text = AppLanguage.Text("Command not confirmed. See the message for what to check.", "Commande non confirmée. Consultez le message pour les vérifications à effectuer.");
                    MessageBox.Show(owner, result.Item2, "RCON", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                bool rejected = IsRejectedCommandResponse(result.Item2);
                status.Text = rejected ? AppLanguage.Text("The server rejected the command. Check the response before continuing.", "Le serveur a rejeté la commande. Vérifiez la réponse avant de continuer.") : AppLanguage.Text("Command sent. Review the response and server console.", "Commande envoyée. Consultez la réponse et la console du serveur.");
                MessageBox.Show(owner, string.IsNullOrEmpty(result.Item2) ? AppLanguage.Text("Command sent; no response was returned. Check the server console.", "Commande envoyée sans réponse. Vérifiez la console du serveur.") : result.Item2 + AppLanguage.Text("\n\nLong responses may be truncated; check the server console.", "\n\nLes réponses longues peuvent être tronquées ; vérifiez la console du serveur."), rejected ? AppLanguage.Text("Command rejected", "Commande rejetée") : AppLanguage.Text("Server response", "Réponse du serveur"), MessageBoxButtons.OK, rejected ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
            }
            catch (Exception ex) { status.Text = AppLanguage.Text("Command could not be confirmed; check the server console before retrying.", "Commande non confirmée ; vérifiez la console du serveur avant de réessayer."); MessageBox.Show(owner, AppLanguage.Text("Command failed or response was unavailable: ", "Échec de la commande ou réponse indisponible : ") + ex.Message, AppLanguage.Text("Commands", "Commandes"), MessageBoxButtons.OK, MessageBoxIcon.Error); }
            finally { sending = false; }
        }
    }

    internal sealed class RconSettingsDialog : Form
    {
        private readonly string remoteDirectory;
        private readonly CheckBox enabled = new CheckBox { Text = AppLanguage.Text("Enable RCON", "Activer RCON"), AutoSize = true };
        private readonly NumericUpDown port = new NumericUpDown { Minimum = 1, Maximum = 65535, Value = 25575, Width = 120 };
        private readonly TextBox password = new TextBox { UseSystemPasswordChar = true, Width = 250, MaxLength = 128 };
        private readonly Button save = new Button { Text = AppLanguage.Text("Save", "Enregistrer"), AutoSize = true, Enabled = false };
        private readonly Button generate = new Button { Text = AppLanguage.Text("Generate password", "Générer un mot de passe"), AutoSize = true, Enabled = false };
        private readonly Label info = new Label { Dock = DockStyle.Fill, Text = AppLanguage.Text("Loading settings...", "Chargement des paramètres..."), AutoSize = false };
        private byte[] original;
        private bool busy;

        internal RconSettingsDialog(string remoteDirectory)
        {
            this.remoteDirectory = remoteDirectory;
            Text = AppLanguage.Text("Configure RCON", "Configurer RCON");
            ClientSize = new Size(620, 340);
            StartPosition = FormStartPosition.CenterParent;
            var table = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 6, Padding = new Padding(16) };
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 140));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < 3; i++) table.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, 45));
            table.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            table.Controls.Add(enabled, 1, 0);
            table.Controls.Add(new Label { Text = AppLanguage.Text("Port", "Port"), AutoSize = true }, 0, 1); table.Controls.Add(port, 1, 1);
            table.Controls.Add(new Label { Text = AppLanguage.Text("RCON password", "Mot de passe RCON"), AutoSize = true }, 0, 2); table.Controls.Add(password, 1, 2);
            var options = new FlowLayoutPanel { Dock = DockStyle.Fill };
            var show = new CheckBox { Text = AppLanguage.Text("Show password", "Afficher le mot de passe"), AutoSize = true };
            show.CheckedChanged += (sender, e) => password.UseSystemPasswordChar = !show.Checked;
            generate.Click += (sender, e) =>
            {
                var bytes = new byte[24];
                using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
                password.Text = Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
                Array.Clear(bytes, 0, bytes.Length);
            };
            options.Controls.Add(show); options.Controls.Add(generate); table.Controls.Add(options, 1, 3);
            table.Controls.Add(info, 0, 4); table.SetColumnSpan(info, 2);
            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
            var cancel = new Button { Text = AppLanguage.Text("Cancel", "Annuler"), AutoSize = true };
            cancel.Click += (sender, e) => Close();
            actions.Controls.Add(save); actions.Controls.Add(cancel); table.Controls.Add(actions, 0, 5); table.SetColumnSpan(actions, 2);
            Controls.Add(table);
            save.Click += SaveAsync;
            Shown += LoadAsync;
            FormClosing += (sender, e) => { if (busy) e.Cancel = true; };
            UiTheme.Apply(this);
        }

        private async void LoadAsync(object sender, EventArgs e)
        {
            busy = true;
            enabled.Enabled = false; port.Enabled = false; password.Enabled = false;
            try
            {
                byte[] data = await Task.Run(() => ServerCommandTransport.ReadPropertiesBytes(remoteDirectory));
                var settings = ServerCommandTransport.ParseRconSettings(ServerCommandTransport.DecodeProperties(data));
                if (IsDisposed || Disposing) return;
                if (settings.Item2.Length > password.MaxLength)
                    throw new InvalidDataException(AppLanguage.Text("The existing RCON password is too long to edit here; use the full properties editor.", "Le mot de passe RCON existant est trop long pour être modifié ici ; utilisez l’éditeur complet des propriétés."));
                original = data;
                enabled.Checked = settings.Item3; port.Value = settings.Item1; password.Text = settings.Item2;
                enabled.Enabled = true; port.Enabled = true; password.Enabled = true;
                info.Text = AppLanguage.Text("Changes apply after restarting the Minecraft server. RCON gives console access; use a unique password. Do not expose its port to the internet; restrict it with the firewall.", "Les modifications s’appliquent après redémarrage du serveur Minecraft. RCON donne accès à la console : utilisez un mot de passe unique. N’exposez pas son port à Internet ; limitez-le avec le pare-feu.");
                save.Enabled = true; generate.Enabled = true;
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !Disposing)
                {
                    info.Text = AppLanguage.Text("Could not load server.properties. No changes were made.", "Impossible de charger server.properties. Aucune modification effectuée.");
                    MessageBox.Show(this, AppLanguage.Text("Could not load RCON settings: ", "Impossible de charger les paramètres RCON : ") + ex.Message, "RCON", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
            finally { busy = false; }
        }

        private async void SaveAsync(object sender, EventArgs e)
        {
            if (enabled.Checked && string.IsNullOrWhiteSpace(password.Text))
            {
                MessageBox.Show(this, AppLanguage.Text("Choose or generate an RCON password before enabling RCON.", "Choisissez ou générez un mot de passe RCON avant de l’activer."), "RCON", MessageBoxButtons.OK, MessageBoxIcon.Warning); return;
            }
            if (!System.Text.RegularExpressions.Regex.IsMatch(password.Text, @"^[A-Za-z0-9._-]*$"))
            {
                MessageBox.Show(this, AppLanguage.Text("Use only letters, numbers, '.', '_' or '-' in the RCON password, or generate one.", "Utilisez uniquement des lettres, chiffres, « . », « _ » ou « - » dans le mot de passe RCON, ou générez-en un."), "RCON", MessageBoxButtons.OK, MessageBoxIcon.Warning); return;
            }
            busy = true; save.Enabled = false; generate.Enabled = false;
            try
            {
                byte[] updated = ServerCommandTransport.UpdateRconProperties(original, (int)port.Value, password.Text, enabled.Checked);
                await Task.Run(() => ServerCommandTransport.SavePropertiesBytes(remoteDirectory, original, updated));
                busy = false;
                MessageBox.Show(this, AppLanguage.Text("RCON settings saved. Restart the Minecraft server to apply them. Keep the RCON port closed to the internet.", "Paramètres RCON enregistrés. Redémarrez le serveur Minecraft pour les appliquer. Gardez le port RCON fermé à Internet."), "RCON", MessageBoxButtons.OK, MessageBoxIcon.Information);
                DialogResult = DialogResult.OK;
                Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, AppLanguage.Text("Could not save RCON settings: ", "Impossible d’enregistrer les paramètres RCON : ") + ex.Message, "RCON", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally { busy = false; if (!IsDisposed) { save.Enabled = true; generate.Enabled = true; } }
        }
    }

    internal static class ChunkyModInstaller
    {
        private const long MaximumArchiveSize = 100L * 1024 * 1024;
        private static readonly System.Net.Http.HttpClient Client = CreateClient();

        private static System.Net.Http.HttpClient CreateClient()
        {
            var client = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromMinutes(2) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("ServerHomeMinecraft/1.0 (Chunky installer)");
            return client;
        }

        private sealed class RuntimeInfo
        {
            public string Loader;
            public string LoaderVersion;
            public string MinecraftVersion;
            public string LaunchPath;
            public string LaunchHash;
            public string LogHash;
            public string LoaderSelectionPath;
            public string LoaderSelectionHash;
        }

        internal static Tuple<string, string> GetDetectedRuntime(string directory)
        {
            Tuple<string, string> legacy = DetectLegacyForge(directory);
            if (legacy != null) return legacy;
            RuntimeInfo runtime = DetectRuntime(directory);
            return Tuple.Create(runtime.Loader, runtime.MinecraftVersion);
        }

        // Forge 1.6.4 à 1.12.2 (FML) n'utilise pas ModLauncher : le chargeur et la version se lisent dans les journaux du dernier démarrage.
        internal static Tuple<string, string> ParseLegacyForgeLog(string log)
        {
            var starts = System.Text.RegularExpressions.Regex.Matches(log, @"(?im)^.*?\bStarting minecraft server version\s+(?<version>\d+\.\d+(?:\.\d+)?)\s*$");
            string version = starts.Count > 0 ? starts[starts.Count - 1].Groups["version"].Value : null;
            if (version == null)
            {
                var banner = System.Text.RegularExpressions.Regex.Match(log, @"(?im)^.*?\bForge Mod Loader version\s+\S+\s+for Minecraft\s+(?<version>\d+\.\d+(?:\.\d+)?)\b");
                if (banner.Success) version = banner.Groups["version"].Value;
            }
            Version parsed;
            if (version == null || !Version.TryParse(version, out parsed) || parsed >= new Version(1, 13)) return null;
            if (!System.Text.RegularExpressions.Regex.IsMatch(log, @"\b(?:MinecraftForge v|Forge Mod Loader|cpw\.mods\.fml|net\.minecraftforge\.fml)")) return null;
            return Tuple.Create("forge", version);
        }

        private static Tuple<string, string> DetectLegacyForge(string directory)
        {
            string root = directory.TrimEnd('/');
            using (var sftp = new SftpClient(Connection()))
            {
                sftp.OperationTimeout = TimeSpan.FromSeconds(20);
                sftp.Connect();
                string logPath = root + "/logs/latest.log";
                if (!sftp.Exists(logPath)) return null;
                string text = Encoding.UTF8.GetString(ReadFile(sftp, logPath, 10 * 1024 * 1024));
                // Forge 1.7.10 n'écrit l'identification de FML que dans fml-server-latest.log.
                string fmlPath = root + "/logs/fml-server-latest.log";
                if (sftp.Exists(fmlPath) && sftp.GetAttributes(fmlPath).Size <= 10 * 1024 * 1024)
                    text += "\n" + Encoding.UTF8.GetString(ReadFile(sftp, fmlPath, 10 * 1024 * 1024));
                return ParseLegacyForgeLog(text);
            }
        }

        internal static async Task<int> CountPublishedVersionsAsync(string extension, string loader, string minecraft)
        {
            string project = extension == "Axiom" ? "axiom" : Form_Plugins.RecommendedProjectId(extension);
            string url = "https://api.modrinth.com/v2/project/" + project + "/version?loaders="
                + Uri.EscapeDataString("[\"" + loader + "\"]") + "&game_versions=" + Uri.EscapeDataString("[\"" + minecraft + "\"]");
            using (var response = await Client.GetAsync(url))
            {
                response.EnsureSuccessStatusCode();
                using (var input = await response.Content.ReadAsStreamAsync())
                {
                    var versions = (List<ModrinthVersion>)new DataContractJsonSerializer(typeof(List<ModrinthVersion>)).ReadObject(input);
                    if (versions == null) throw new InvalidDataException(AppLanguage.Text("Invalid Modrinth response.", "Réponse Modrinth invalide."));
                    return versions.Count(version => version != null && version.Loaders != null && version.GameVersions != null
                        && version.Loaders.Contains(loader, StringComparer.OrdinalIgnoreCase) && version.GameVersions.Contains(minecraft));
                }
            }
        }

        internal static async Task<string> DescribePublishedVersionsAsync(string extension, Tuple<string, string> runtime)
        {
            if ((extension == "CoreProtect" && runtime.Item1 != "paper" && runtime.Item1 != "spigot" && runtime.Item1 != "purpur")
                || (extension == "GrimAC" && runtime.Item1 != "paper" && runtime.Item1 != "spigot" && runtime.Item1 != "purpur" && runtime.Item1 != "fabric"))
                return AppLanguage.Text("Unsupported server platform for ", "Plateforme serveur non prise en charge pour ") + extension + ": " + runtime.Item1 + ".";
            try
            {
                int count = await CountPublishedVersionsAsync(extension, runtime.Item1, runtime.Item2);
                string result = count == 0
                    ? AppLanguage.Text("No versions listed on Modrinth for ", "Aucune version référencée sur Modrinth pour ") + runtime.Item1 + " / Minecraft " + runtime.Item2 + "."
                    : count + AppLanguage.Text(" version(s) listed on Modrinth for ", " version(s) référencée(s) sur Modrinth pour ") + runtime.Item1 + " / Minecraft " + runtime.Item2 + AppLanguage.Text("; compatibility and dependencies require verification.", " ; compatibilité et dépendances à vérifier.");
                if (extension == "Axiom" || (extension == "spark" && (runtime.Item1 == "paper" || runtime.Item1 == "spigot" || runtime.Item1 == "purpur")))
                    result += AppLanguage.Text(" Automatic installation unavailable.", " Installation automatique indisponible.");
                return result;
            }
            catch (Exception ex)
            {
                return AppLanguage.Text("Version availability could not be checked: ", "Impossible de vérifier les versions disponibles : ") + ex.Message;
            }
        }

        internal static Task<string> InstallAsync(string directory, IProgress<string> progress = null)
            => InstallModAsync(directory, "Chunky", "chunky", "fALzjamp", progress);

        internal static Task<string> InstallWorldEditAsync(string directory, IProgress<string> progress = null)
            => InstallModAsync(directory, "WorldEdit", "worldedit", "1u6JkXh5", progress);

        internal static Task<string> InstallSparkAsync(string directory, IProgress<string> progress = null)
            => InstallModAsync(directory, "spark", "spark", "l6YH9Als", progress);

        internal static Task<string> InstallDimThreadAsync(string directory, IProgress<string> progress = null)
            => InstallModAsync(directory, "DimThread", "dimthread", "V92cR3aK", progress);

        private static async Task<string> InstallModAsync(string directory, string name, string modId, string projectId, IProgress<string> progress)
        {
            progress?.Report(AppLanguage.Text("Checking that the server is stopped...", "Vérification de l’arrêt du serveur..."));
            var session = new RemoteServerSession(directory);
            string state = await Task.Run(() => session.Status());
            if (state != "STOPPED") throw new InvalidOperationException(state == "MISSING_TMUX" ? AppLanguage.Text("tmux is required to verify server state.", "tmux est nécessaire pour vérifier l’état du serveur.") : AppLanguage.Text("Stop the selected server before installing ", "Arrêtez le serveur sélectionné avant d’installer ") + name + AppLanguage.Text("; it will not be stopped automatically.", " ; il ne sera pas arrêté automatiquement."));
            progress?.Report(AppLanguage.Text("Detecting Minecraft and the installed mod loader...", "Détection de Minecraft et du chargeur de mods installé..."));
            RuntimeInfo runtime = await Task.Run(() => DetectRuntime(directory));
            progress?.Report(AppLanguage.Text("Searching Modrinth for compatible ", "Recherche sur Modrinth de versions compatibles de ") + name + AppLanguage.Text(" versions...", "..."));
            string url = "https://api.modrinth.com/v2/project/" + projectId + "/version?loaders="
                + Uri.EscapeDataString("[\"" + runtime.Loader + "\"]") + "&game_versions="
                + Uri.EscapeDataString("[\"" + runtime.MinecraftVersion + "\"]") + "&include_changelog=false";
            List<ModrinthVersion> versions;
            using (var response = await Client.GetAsync(url))
            {
                response.EnsureSuccessStatusCode();
                using (var input = await response.Content.ReadAsStreamAsync())
                    versions = (List<ModrinthVersion>)new DataContractJsonSerializer(typeof(List<ModrinthVersion>)).ReadObject(input);
            }
            var candidates = (versions ?? new List<ModrinthVersion>()).Where(v => v != null && v.ProjectId == projectId
                && v.GameVersions != null && v.GameVersions.Contains(runtime.MinecraftVersion)
                && v.Loaders != null && v.Loaders.Contains(runtime.Loader, StringComparer.OrdinalIgnoreCase)
                && v.VersionType == "release" && v.Dependencies != null && !v.Dependencies.Any(d => d == null || d.Type == "required")
                && v.Files != null && v.Files.Any(f => f != null && f.Primary && f.FileName != null && f.FileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(v => v.DatePublished, StringComparer.Ordinal).ToList();
            if (candidates.Count == 0) throw new InvalidOperationException(AppLanguage.Text("No compatible ", "Aucune version stable compatible de ") + name + AppLanguage.Text(" release without additional required dependencies was found for ", " sans dépendances supplémentaires obligatoires trouvée pour ") + runtime.Loader + " " + runtime.LoaderVersion + " / Minecraft " + runtime.MinecraftVersion + ".");
            Directory.CreateDirectory(AppDataPaths.Temporary);
            string temporary = Path.Combine(AppDataPaths.Temporary, "chunky-" + Guid.NewGuid().ToString("N") + ".jar");
            try
            {
                foreach (var version in candidates)
                {
                    var file = version.Files.First(f => f != null && f.Primary && f.FileName != null && f.FileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase));
                    progress?.Report(AppLanguage.Text("Downloading and verifying ", "Téléchargement et vérification de ") + name + " " + version.VersionNumber + "...");
                    await DownloadAsync(file, temporary);
                    progress?.Report(AppLanguage.Text("Checking ", "Vérification de ") + name + " " + version.VersionNumber + AppLanguage.Text(" against the installed loader...", " avec le chargeur installé..."));
                    if (!await Task.Run(() => Form_choix_versions.IsExtensionModCompatible(temporary, modId, runtime.MinecraftVersion, runtime.Loader, runtime.LoaderVersion)))
                    {
                        File.Delete(temporary);
                        continue;
                    }
                    progress?.Report(AppLanguage.Text("Checking installed mods on the server...", "Vérification des mods installés sur le serveur..."));
                    string existingFile = await Task.Run(() => Upload(directory, session, runtime, temporary, file.FileName, name, modId, progress));
                    if (existingFile != null)
                        return name + AppLanguage.Text(" is already present in mods/", " est déjà présent dans mods/") + existingFile + AppLanguage.Text(". No file was replaced. Start the server and check its log to confirm it loads.", ". Aucun fichier n’a été remplacé. Démarrez le serveur et vérifiez son journal pour confirmer son chargement.");
                    return AppLanguage.Text("Installed ", "Installation de ") + name + " " + version.VersionNumber + AppLanguage.Text(" for ", " pour ") + runtime.Loader + " " + runtime.LoaderVersion + " / Minecraft " + runtime.MinecraftVersion + AppLanguage.Text(". Start the server and check its log to confirm it loads.", " terminée. Démarrez le serveur et vérifiez son journal pour confirmer le chargement.");
                }
                throw new InvalidOperationException(AppLanguage.Text("No ", "Aucune version de ") + name + AppLanguage.Text(" release passed the installed loader's version constraints for ", " ne respecte les contraintes de version du chargeur installé pour ") + runtime.Loader + " " + runtime.LoaderVersion + " / Minecraft " + runtime.MinecraftVersion + ".");
            }
            finally
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); }
                catch (IOException ex) { Form_connection.LogToFile("Could not remove temporary Chunky file: " + ex.Message); }
                catch (UnauthorizedAccessException ex) { Form_connection.LogToFile("Could not remove temporary Chunky file: " + ex.Message); }
            }
        }

        private static ConnectionInfo Connection() => new ConnectionInfo(Form_connection.IP, Form_connection.Nom_serveur,
            new PasswordAuthenticationMethod(Form_connection.Nom_serveur, Form_connection.MotDePasseGlobal)) { Timeout = TimeSpan.FromSeconds(15) };

        private static byte[] ReadFile(SftpClient sftp, string path, long maximum)
        {
            using (var input = sftp.OpenRead(path))
            using (var output = new MemoryStream())
            {
                if (input.Length > maximum) throw new InvalidDataException(AppLanguage.Text("File is too large to inspect: ", "Fichier trop volumineux pour être examiné : ") + path);
                var buffer = new byte[8192];
                int count;
                while ((count = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (output.Length + count > maximum) throw new InvalidDataException(AppLanguage.Text("File is too large to inspect: ", "Fichier trop volumineux pour être examiné : ") + path);
                    output.Write(buffer, 0, count);
                }
                return output.ToArray();
            }
        }

        private static string Hash(byte[] bytes)
        {
            using (var hash = SHA256.Create()) return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        }

        private static bool IsSelectedServerHomeLoader(string launchText, string expectedArgs, string selection)
        {
            if (!launchText.Contains("IFS= read -r PREFERRED_LOADER_ARGS < .serverhome-loader-args")
                || !launchText.Contains("exec java \"${JVM_ARGS[@]}\" @\"$PREFERRED_LOADER_ARGS\" nogui")) return false;
            string selected = selection.Trim();
            if (selected.StartsWith("./", StringComparison.Ordinal)) selected = selected.Substring(2);
            return string.Equals(selected, expectedArgs, StringComparison.Ordinal);
        }

        private static RuntimeInfo DetectRuntime(string directory)
        {
            string root = directory.TrimEnd('/');
            using (var sftp = new SftpClient(Connection()))
            {
                sftp.OperationTimeout = TimeSpan.FromSeconds(20);
                sftp.Connect();
                string launchPath = HostMode.IsLocal
                    ? (sftp.Exists(root + "/start.bat") ? root + "/start.bat" : root + "/run.bat")
                    : (sftp.Exists(root + "/start.sh") ? root + "/start.sh" : root + "/run.sh");
                if (!sftp.Exists(launchPath))
                    throw new FileNotFoundException(AppLanguage.Text("No launch script (start.bat/run.bat/start.sh/run.sh) was found in the server folder.", "Aucun script de lancement (start.bat/run.bat/start.sh/run.sh) trouvé dans le dossier du serveur."));
                string logPath = root + "/logs/latest.log";
                byte[] launch = ReadFile(sftp, launchPath, 1024 * 1024);
                string launchText = Encoding.UTF8.GetString(launch);
                byte[] log = sftp.Exists(logPath) ? ReadFile(sftp, logPath, 10 * 1024 * 1024) : null;
                var matches = log == null ? null : System.Text.RegularExpressions.Regex.Matches(Encoding.UTF8.GetString(log), @"(?im)^.*ModLauncher running: args \[(?<args>[^\r\n]*)\].*$");
                // Serveur jamais démarré (modpack tout juste transféré) ou journal sans arguments : le chargeur se lit dans les fichiers installés.
                if (matches == null || matches.Count == 0)
                    return DetectRuntimeFromFiles(sftp, root, launchPath, launch, launchText, log);
                string args = matches[matches.Count - 1].Groups["args"].Value;
                var loader = System.Text.RegularExpressions.Regex.Match(args, @"--fml\.(?<kind>neoForgeVersion|forgeVersion),\s*(?<version>[0-9][0-9A-Za-z.+_-]*)");
                var minecraft = System.Text.RegularExpressions.Regex.Match(args, @"--fml\.mcVersion,\s*(?<version>\d+(?:\.\d+){1,2})\b");
                if (!loader.Success || !minecraft.Success) throw new InvalidDataException(AppLanguage.Text("Could not determine the loader and Minecraft versions from the last startup.", "Impossible de déterminer les versions du chargeur et de Minecraft à partir du dernier démarrage."));
                string kind = loader.Groups["kind"].Value == "neoForgeVersion" ? "neoforge" : "forge";
                string version = loader.Groups["version"].Value;
                string argsFile = HostMode.IsLocal ? "/win_args.txt" : "/unix_args.txt";
                string expectedArgs = kind == "neoforge" ? "libraries/net/neoforged/neoforge/" + version + argsFile
                    : "libraries/net/minecraftforge/forge/" + minecraft.Groups["version"].Value + "-" + version + argsFile;
                if (kind == "forge")
                {
                    // NeoForge 1.20.1 (47.1.x) annonce --fml.forgeVersion mais installe ses bibliothèques sous net/neoforged/forge.
                    string neoForgeLegacyArgs = "libraries/net/neoforged/forge/" + minecraft.Groups["version"].Value + "-" + version + argsFile;
                    if (!sftp.Exists(root + "/" + expectedArgs) && sftp.Exists(root + "/" + neoForgeLegacyArgs)) expectedArgs = neoForgeLegacyArgs;
                }
                string selectionPath = null;
                byte[] selection = null;
                if (!System.Text.RegularExpressions.Regex.IsMatch(launchText, System.Text.RegularExpressions.Regex.Escape(expectedArgs)))
                {
                    string candidate = root + "/.serverhome-loader-args";
                    if (sftp.Exists(candidate) && sftp.Exists(root + "/" + expectedArgs))
                    {
                        selection = ReadFile(sftp, candidate, 4096);
                        if (IsSelectedServerHomeLoader(launchText, expectedArgs, Encoding.UTF8.GetString(selection))) selectionPath = candidate;
                    }
                    if (selectionPath == null)
                        throw new InvalidDataException(AppLanguage.Text("The launch script does not confirm the loader version from the last log. Restart and stop the server before retrying.", "Le script de lancement ne confirme pas la version du chargeur du dernier journal. Redémarrez puis arrêtez le serveur avant de réessayer."));
                }
                return new RuntimeInfo { Loader = kind, LoaderVersion = version, MinecraftVersion = minecraft.Groups["version"].Value,
                    LaunchPath = launchPath, LaunchHash = Hash(launch), LogHash = Hash(log),
                    LoaderSelectionPath = selectionPath, LoaderSelectionHash = selection == null ? null : Hash(selection) };
            }
        }

        // Chemin d'arguments Forge/NeoForge cité littéralement par un script de lancement : (chargeur, version du chargeur, version Minecraft, chemin relatif).
        internal static Tuple<string, string, string, string> ParseLauncherLoader(string text)
        {
            var matches = System.Text.RegularExpressions.Regex.Matches(text ?? string.Empty,
                @"libraries/net/(?<group>minecraftforge/forge|neoforged/neoforge|neoforged/forge)/(?<dir>[0-9][0-9A-Za-z.+_-]*)/(?:unix|win)_args\.txt");
            if (matches.Count == 0) return null;
            var match = matches[matches.Count - 1];
            string directory = match.Groups["dir"].Value, kind = match.Groups["group"].Value == "neoforged/neoforge" ? "neoforge" : "forge";
            string version = kind == "forge" && directory.LastIndexOf('-') >= 0 ? directory.Substring(directory.LastIndexOf('-') + 1) : directory;
            string minecraft = Form_choix_versions.InferMinecraftVersionFromLoader(kind, directory);
            if (minecraft == null) return null;
            return Tuple.Create(kind, version, minecraft, match.Value);
        }

        // variables.txt (ServerPackCreator, All the Mods) : MODLOADER, MODLOADER_VERSION, MINECRAFT_VERSION.
        internal static Tuple<string, string, string> ParseVariablesLoader(string variables)
        {
            if (string.IsNullOrEmpty(variables)) return null;
            string Read(string name)
            {
                var match = System.Text.RegularExpressions.Regex.Match(variables, @"(?m)^\s*" + name + @"\s*=\s*[""']?(?<value>[^""'\r\n#]+?)[""']?\s*$");
                return match.Success ? match.Groups["value"].Value.Trim() : null;
            }
            string loader = (Read("MODLOADER") ?? string.Empty).ToLowerInvariant(), version = Read("MODLOADER_VERSION"), minecraft = Read("MINECRAFT_VERSION");
            if ((loader != "forge" && loader != "neoforge") || version == null) return null;
            if (minecraft == null || !Version.TryParse(minecraft, out _)) minecraft = Form_choix_versions.InferMinecraftVersionFromLoader(loader, version);
            if (minecraft == null) return null;
            if (loader == "forge" && version.StartsWith(minecraft + "-", StringComparison.Ordinal)) version = version.Substring(minecraft.Length + 1);
            return Tuple.Create(loader, version, minecraft);
        }

        // Cherche Forge/NeoForge dans libraries/ ; sans bibliothèque (pas encore installée), utilise variables.txt.
        private static Tuple<string, string, string> PickForgeFamilyLoader(SftpClient sftp, string root, string combined, string variables)
        {
            var candidates = new List<Tuple<string, string, string>>();
            foreach (var source in new[] { Tuple.Create("forge", "/libraries/net/minecraftforge/forge"), Tuple.Create("neoforge", "/libraries/net/neoforged/neoforge"), Tuple.Create("forge", "/libraries/net/neoforged/forge") })
            {
                string folder = root + source.Item2;
                if (!sftp.Exists(folder)) continue;
                foreach (var entry in sftp.ListDirectory(folder))
                {
                    if (!entry.IsDirectory || !System.Text.RegularExpressions.Regex.IsMatch(entry.Name, @"\A[0-9][0-9A-Za-z.+_-]*\z")) continue;
                    if (!sftp.Exists(entry.FullName + "/unix_args.txt") && !sftp.Exists(entry.FullName + "/win_args.txt")) continue;
                    string minecraft = Form_choix_versions.InferMinecraftVersionFromLoader(source.Item1, entry.Name);
                    if (minecraft == null) continue;
                    string version = source.Item1 == "forge" && entry.Name.LastIndexOf('-') >= 0 ? entry.Name.Substring(entry.Name.LastIndexOf('-') + 1) : entry.Name;
                    candidates.Add(Tuple.Create(source.Item1, version, minecraft));
                }
            }
            var declared = ParseVariablesLoader(variables);
            if (declared != null && candidates.Count > 0)
            {
                var match = candidates.Where(c => c.Item1 == declared.Item1 && c.Item2 == declared.Item2).FirstOrDefault();
                if (match != null) return match;
            }
            if (candidates.Count > 0)
            {
                var kinds = candidates.Select(c => c.Item1).Distinct().ToList();
                if (kinds.Count > 1)
                {
                    string hinted = declared != null ? declared.Item1 : combined.IndexOf("neoforge", StringComparison.OrdinalIgnoreCase) >= 0 ? "neoforge" : "forge";
                    candidates = candidates.Where(c => c.Item1 == hinted).ToList();
                }
                Tuple<string, string, string> best = null;
                foreach (var candidate in candidates)
                {
                    try { if (best == null || Form_choix_versions.CompareModVersions(candidate.Item2, best.Item2) > 0) best = candidate; }
                    catch (InvalidDataException) { }
                }
                return best;
            }
            return declared;
        }

        private static string DescribeServerFiles(SftpClient sftp, string root)
        {
            try
            {
                string libraries = root + "/libraries/net";
                string found = sftp.Exists(libraries) ? string.Join(",", sftp.ListDirectory(libraries).Where(e => e.IsDirectory && !e.Name.StartsWith(".")).Select(e => e.Name).Take(12)) : AppLanguage.Text("no libraries folder", "pas de dossier libraries");
                return "libraries/net: " + found;
            }
            catch (Exception ex) when (ex is Renci.SshNet.Common.SshException || ex is IOException)
            {
                return ex.Message;
            }
        }

        private static RuntimeInfo DetectRuntimeFromFiles(SftpClient sftp, string root, string launchPath, byte[] launch, string launchText, byte[] log)
        {
            string combined = launchText;
            // start.sh généré autour d'un lanceur du modpack (exec bash ./lanceur.sh) : le lanceur référence le chargeur.
            var wrapped = System.Text.RegularExpressions.Regex.Match(launchText, @"(?m)^\s*exec\s+bash\s+""?\./(?<file>[A-Za-z0-9_. -]+\.sh)""?");
            if (wrapped.Success)
            {
                string wrappedPath = root + "/" + wrapped.Groups["file"].Value;
                if (sftp.Exists(wrappedPath) && sftp.GetAttributes(wrappedPath).Size <= 1024 * 1024)
                    combined += "\n" + Encoding.UTF8.GetString(ReadFile(sftp, wrappedPath, 1024 * 1024));
            }
            string selectionPath = null;
            byte[] selection = null;
            string candidate = root + "/.serverhome-loader-args";
            if (launchText.Contains("PREFERRED_LOADER_ARGS < .serverhome-loader-args") && sftp.Exists(candidate))
            {
                selection = ReadFile(sftp, candidate, 4096);
                selectionPath = candidate;
                combined += "\n" + Encoding.UTF8.GetString(selection);
            }

            string kind, loaderVersion, minecraft;
            var literal = ParseLauncherLoader(combined);
            if (literal != null && sftp.Exists(root + "/" + literal.Item4))
            {
                kind = literal.Item1; loaderVersion = literal.Item2; minecraft = literal.Item3;
            }
            else
            {
                string variables = null;
                string variablesPath = root + "/variables.txt";
                if (sftp.Exists(variablesPath) && sftp.GetAttributes(variablesPath).Size <= 64 * 1024)
                    variables = Encoding.UTF8.GetString(ReadFile(sftp, variablesPath, 64 * 1024));
                // Un lanceur Fabric sans arguments Forge ne doit pas être confondu avec un chargeur Forge/NeoForge présent dans libraries/.
                bool fabricLauncher = combined.Contains("fabric-server-launch") && !System.Text.RegularExpressions.Regex.IsMatch(combined, @"(?:unix|win)_args\.txt");
                var picked = fabricLauncher ? null : PickForgeFamilyLoader(sftp, root, combined, variables);
                if (picked == null)
                    throw new InvalidDataException(AppLanguage.Text("The Forge/NeoForge loader could not be identified from the server files (", "Le chargeur Forge/NeoForge n’a pas pu être identifié depuis les fichiers du serveur (") + DescribeServerFiles(sftp, root)
                        + AppLanguage.Text("). Start the server once, then stop it and try again.", "). Démarrez le serveur une fois, puis arrêtez-le et réessayez."));
                kind = picked.Item1; loaderVersion = picked.Item2; minecraft = picked.Item3;
            }

            return new RuntimeInfo { Loader = kind, LoaderVersion = loaderVersion, MinecraftVersion = minecraft,
                LaunchPath = launchPath, LaunchHash = Hash(launch), LogHash = log == null ? null : Hash(log),
                LoaderSelectionPath = selectionPath, LoaderSelectionHash = selection == null ? null : Hash(selection) };
        }

        internal static async Task DownloadAsync(ModrinthFile file, string path)
        {
            if (!Uri.TryCreate(file.Url, UriKind.Absolute, out Uri uri) || uri.Scheme != Uri.UriSchemeHttps || !uri.Host.Equals("cdn.modrinth.com", StringComparison.OrdinalIgnoreCase)
                || file.Hashes == null || string.IsNullOrEmpty(file.Hashes.Sha512)) throw new InvalidDataException(AppLanguage.Text("Invalid Modrinth download URL or checksum.", "URL de téléchargement ou somme de contrôle Modrinth invalide."));
            using (var response = await Client.GetAsync(uri, System.Net.Http.HttpCompletionOption.ResponseHeadersRead))
            {
                response.EnsureSuccessStatusCode();
                using (var input = await response.Content.ReadAsStreamAsync())
                using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    byte[] buffer = new byte[81920]; long size = 0; int count;
                    while ((count = await input.ReadAsync(buffer, 0, buffer.Length)) > 0)
                    {
                        size += count;
                        if (size > MaximumArchiveSize) throw new InvalidDataException(AppLanguage.Text("The downloaded archive is too large.", "L’archive téléchargée est trop volumineuse."));
                        await output.WriteAsync(buffer, 0, count);
                    }
                }
            }
            using (var sha = SHA512.Create())
            using (var input = File.OpenRead(path))
                if (!string.Equals(BitConverter.ToString(sha.ComputeHash(input)).Replace("-", ""), file.Hashes.Sha512, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(AppLanguage.Text("The download checksum did not match Modrinth.", "La somme de contrôle du téléchargement ne correspond pas à celle de Modrinth."));
        }

        internal static bool DeclaresModId(string metadata, string modId)
        {
            var blocks = System.Text.RegularExpressions.Regex.Matches(metadata, @"(?ms)^\s*\[\[mods\]\]\s*(?<body>.*?)(?=^\s*\[\[|\z)");
            foreach (System.Text.RegularExpressions.Match block in blocks)
            {
                var id = System.Text.RegularExpressions.Regex.Match(block.Groups["body"].Value, @"(?m)^\s*modId\s*=\s*[""'](?<id>[^""']+)[""']");
                if (id.Success && string.Equals(id.Groups["id"].Value, modId, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private static string Upload(string directory, RemoteServerSession session, RuntimeInfo runtime, string localFile, string filename, string name, string modId, IProgress<string> progress)
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(filename ?? "", @"^[A-Za-z0-9_.+-]+\.jar$")) throw new InvalidDataException(AppLanguage.Text("Invalid mod filename.", "Nom de fichier du mod invalide."));
            if (session.Status() != "STOPPED") throw new InvalidOperationException(AppLanguage.Text("The server is no longer stopped.", "Le serveur n’est plus arrêté."));
            string root = directory.TrimEnd('/');
            string mods = root + "/mods";
            using (var sftp = new SftpClient(Connection()))
            {
                sftp.OperationTimeout = TimeSpan.FromSeconds(30);
                sftp.Connect();
                if (!sftp.Exists(mods) || !sftp.GetAttributes(mods).IsDirectory || sftp.GetAttributes(mods).IsSymbolicLink)
                    throw new InvalidDataException(AppLanguage.Text("The mods folder is missing or is not a regular directory.", "Le dossier mods est absent ou n’est pas un dossier ordinaire."));
                foreach (var entry in sftp.ListDirectory(mods).Where(e => e.IsRegularFile && e.Name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)))
                {
                    using (var input = sftp.OpenRead(entry.FullName))
                    using (var archive = new System.IO.Compression.ZipArchive(input, System.IO.Compression.ZipArchiveMode.Read))
                    {
                        foreach (string metadata in new[] { "META-INF/mods.toml", "META-INF/neoforge.mods.toml" })
                        {
                            var item = archive.GetEntry(metadata);
                            if (item == null) continue;
                            if (item.Length > 1024 * 1024) throw new InvalidDataException(AppLanguage.Text("Mod metadata is too large: ", "Métadonnées du mod trop volumineuses : ") + entry.Name);
                            using (var reader = new StreamReader(item.Open()))
                                if (DeclaresModId(reader.ReadToEnd(), modId))
                                    return entry.Name;
                        }
                    }
                }
                string temporary = mods + "/.serverhome-chunky-" + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    progress?.Report(AppLanguage.Text("Transferring ", "Transfert de ") + name + AppLanguage.Text(" to the server...", " vers le serveur..."));
                    using (var input = File.OpenRead(localFile)) sftp.UploadFile(input, temporary, false);
                    progress?.Report(AppLanguage.Text("Rechecking server state and finalizing ", "Nouvelle vérification du serveur et finalisation de l’installation de ") + name + AppLanguage.Text(" installation...", "..."));
                    session.InstallUploadedMod(temporary, mods + "/" + filename, runtime.LaunchPath, runtime.LaunchHash, runtime.LogHash, runtime.LoaderSelectionPath, runtime.LoaderSelectionHash);
                }
                finally { if (sftp.Exists(temporary)) sftp.DeleteFile(temporary); }
            }
            return null;
        }
    }

    internal static class ServerCommandTransport
    {
        internal static string[] FindWorldDimensions(string directory, string platform)
        {
            if (platform != "mod" && platform != "plugin") throw new InvalidOperationException(AppLanguage.Text("Server platform is unknown.", "La plateforme du serveur est inconnue."));
            var info = new ConnectionInfo(Form_connection.IP, Form_connection.Nom_serveur, new PasswordAuthenticationMethod(Form_connection.Nom_serveur, Form_connection.MotDePasseGlobal)) { Timeout = TimeSpan.FromSeconds(10) };
            using (var lease = SshHub.Sftp(info, 15))
            {
                var sftp = lease.Client;
                string root = directory.TrimEnd('/');
                string level = ParseWorldName(DecodeProperties(ReadPropertiesBytes(sftp, root + "/server.properties")));
                var worlds = new HashSet<string>(StringComparer.Ordinal);
                if (platform == "plugin")
                {
                    foreach (var entry in sftp.ListDirectory(root))
                    {
                        if (!entry.IsDirectory || entry.IsSymbolicLink || entry.Name == "." || entry.Name == "..") continue;
                        if (!System.Text.RegularExpressions.Regex.IsMatch(entry.Name, @"^[A-Za-z0-9_./:-]+$")) continue;
                        if (sftp.Exists(root + "/" + entry.Name + "/level.dat")) worlds.Add(entry.Name);
                    }
                }
                else
                {
                    string worldRoot = root + "/" + level;
                    if (!sftp.Exists(worldRoot)) return new string[0];
                    var attrs = sftp.GetAttributes(worldRoot);
                    if (!attrs.IsDirectory || attrs.IsSymbolicLink) throw new InvalidDataException(AppLanguage.Text("The configured world is not a regular directory.", "Le monde configuré n’est pas un dossier ordinaire."));
                    if (sftp.Exists(worldRoot + "/level.dat")) worlds.Add("minecraft:overworld");
                    if (sftp.Exists(worldRoot + "/DIM-1/region")) worlds.Add("minecraft:the_nether");
                    if (sftp.Exists(worldRoot + "/DIM1/region")) worlds.Add("minecraft:the_end");
                    string dimensions = worldRoot + "/dimensions";
                    if (sftp.Exists(dimensions))
                    {
                        var dimensionAttributes = sftp.GetAttributes(dimensions);
                        if (!dimensionAttributes.IsDirectory || dimensionAttributes.IsSymbolicLink)
                            throw new InvalidDataException(AppLanguage.Text("The dimensions path is not a regular directory.", "Le chemin des dimensions n’est pas un dossier ordinaire."));
                        int visited = 0;
                        foreach (var ns in sftp.ListDirectory(dimensions))
                        {
                            if (!ns.IsDirectory || ns.IsSymbolicLink || !System.Text.RegularExpressions.Regex.IsMatch(ns.Name, @"^[a-z0-9_.-]+$") || ns.Name == "." || ns.Name == "..") continue;
                            ReadDimensionDirectories(sftp, dimensions + "/" + ns.Name, ns.Name, "", worlds, ref visited, 0);
                        }
                    }
                }
                string first = platform == "plugin" ? level : "minecraft:overworld";
                return worlds.OrderBy(name => name == first ? 0 : 1).ThenBy(name => name, StringComparer.Ordinal).ToArray();
            }
        }

        private static void ReadDimensionDirectories(SftpClient sftp, string path, string ns, string relative, HashSet<string> worlds, ref int visited, int depth)
        {
            if (++visited > 2048 || depth > 16) throw new InvalidDataException(AppLanguage.Text("Too many dimension folders to inspect safely.", "Trop de dossiers de dimensions pour les examiner en sécurité."));
            var directories = sftp.ListDirectory(path).Where(entry => entry.IsDirectory && !entry.IsSymbolicLink && entry.Name != "." && entry.Name != "..").ToList();
            if (relative.Length > 0 && directories.Any(entry => entry.Name == "region")) worlds.Add(ns + ":" + relative);
            foreach (var entry in directories)
            {
                if (entry.Name == "region" || entry.Name == "entities" || entry.Name == "poi" || entry.Name == "data") continue;
                if (!System.Text.RegularExpressions.Regex.IsMatch(entry.Name, @"^[a-z0-9_.-]+$")) continue;
                ReadDimensionDirectories(sftp, path + "/" + entry.Name, ns, relative.Length == 0 ? entry.Name : relative + "/" + entry.Name, worlds, ref visited, depth + 1);
            }
        }

        internal static string ParseWorldName(string contents)
        {
            string world = null;
            foreach (string original in contents.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None))
            {
                string line = original.TrimStart(' ', '\t', '\f');
                if (line.Length == 0 || line[0] == '#' || line[0] == '!') continue;
                if (line.EndsWith("\\", StringComparison.Ordinal)) throw new InvalidDataException(AppLanguage.Text("Continued properties cannot be read automatically.", "Les propriétés sur plusieurs lignes ne peuvent pas être lues automatiquement."));
                int separator = line.IndexOfAny(new[] { '=', ':', ' ', '\t', '\f' });
                string key = separator < 0 ? line : line.Substring(0, separator);
                if (key.IndexOf('\\') >= 0) throw new InvalidDataException(AppLanguage.Text("Escaped property names cannot be read automatically.", "Les noms de propriétés avec caractères échappés ne peuvent pas être lus automatiquement."));
                if (key != "level-name") continue;
                if (world != null) throw new InvalidDataException(AppLanguage.Text("Multiple level-name entries are ambiguous.", "Plusieurs entrées level-name sont ambiguës."));
                string value = separator < 0 ? string.Empty : line.Substring(separator).TrimStart(' ', '\t', '\f');
                if (value.StartsWith("=", StringComparison.Ordinal) || value.StartsWith(":", StringComparison.Ordinal)) value = value.Substring(1).TrimStart(' ', '\t', '\f');
                world = value;
            }
            if (world == null) return "world";
            if (!System.Text.RegularExpressions.Regex.IsMatch(world, @"^[A-Za-z0-9_.-]+$") || world == "." || world == "..")
                throw new InvalidDataException(AppLanguage.Text("The configured level-name cannot be inspected safely.", "Le level-name configuré ne peut pas être examiné en sécurité."));
            return world;
        }

        internal static string FindExtensionCandidates(string directory, string platform = "unknown")
        {
            return FormatExtensionCandidates(ReadExtensionCandidates(directory, platform));
        }

        internal static Dictionary<string, List<string>> ReadExtensionCandidates(string directory, string platform)
        {
            var info = new ConnectionInfo(Form_connection.IP, Form_connection.Nom_serveur, new PasswordAuthenticationMethod(Form_connection.Nom_serveur, Form_connection.MotDePasseGlobal)) { Timeout = TimeSpan.FromSeconds(10) };
            var found = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (string name in new[] { "Chunky", "WorldEdit", "EssentialsX", "Axiom", "spark", "CoreProtect", "GrimAC", "DimThread" }) found[name] = new List<string>();
            using (var lease = SshHub.Sftp(info, 15))
            {
                var sftp = lease.Client;
                string[] folders = platform == "mod" ? new[] { "mods" } : platform == "plugin" ? new[] { "plugins" } : new[] { "mods", "plugins" };
                foreach (string folder in folders)
                {
                    string path = directory.TrimEnd('/') + "/" + folder;
                    if (!sftp.Exists(path)) continue;
                    foreach (var entry in sftp.ListDirectory(path))
                    {
                        if (!entry.IsRegularFile || !entry.Name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)) continue;
                        foreach (var pair in new[] { Tuple.Create("Chunky", @"^chunky(?:[-_.]|\d|$)"), Tuple.Create("WorldEdit", @"^(?:worldedit|world-edit)(?:[-_.]|\d|$)"), Tuple.Create("EssentialsX", @"^essentials(?:x)?(?:[-_.]|\d|$)"), Tuple.Create("Axiom", @"^axiom(?:[-_.]|\d|$)"), Tuple.Create("spark", @"^spark(?:[-_.]|\d|$)"), Tuple.Create("CoreProtect", @"^coreprotect(?:[-_.]|\d|$)"), Tuple.Create("GrimAC", @"^grim(?:ac)?(?:[-_.]|\d|$)"), Tuple.Create("DimThread", @"^dimthreads?(?:[-_.]|\d|$)") })
                            if (System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileNameWithoutExtension(entry.Name), pair.Item2, System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                                found[pair.Item1].Add(folder + "/" + entry.Name);
                    }
                }
            }
            return found;
        }

        internal static List<string> RemoveExtensionFiles(string directory, string platform, string extension, IList<string> confirmed)
        {
            var session = new RemoteServerSession(directory);
            var removed = new List<string>();
            session.WithControlLock(() =>
            {
                string state = session.Status();
                if (state != "STOPPED")
                    throw new InvalidOperationException(AppLanguage.Text("Stop the server before removing files. Current state: ", "Arrêtez le serveur avant de supprimer des fichiers. État actuel : ") + state);
                var current = ReadExtensionCandidates(directory, platform);
                if (!current.TryGetValue(extension, out List<string> names)) return;
                var info = new ConnectionInfo(Form_connection.IP, Form_connection.Nom_serveur, new PasswordAuthenticationMethod(Form_connection.Nom_serveur, Form_connection.MotDePasseGlobal)) { Timeout = TimeSpan.FromSeconds(10) };
                using (var sftp = new SftpClient(info))
                {
                    sftp.OperationTimeout = TimeSpan.FromSeconds(15);
                    sftp.Connect();
                    foreach (string relative in names.Where(name => confirmed.Contains(name)))
                    {
                        int slash = relative.IndexOf('/');
                        string folder = slash < 0 ? "" : relative.Substring(0, slash), file = slash < 0 ? "" : relative.Substring(slash + 1);
                        if ((folder != "mods" && folder != "plugins") || file.Length == 0 || file.IndexOf('/') >= 0 || !file.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)) continue;
                        string path = directory.TrimEnd('/') + "/" + folder + "/" + file;
                        if (!sftp.Exists(path)) continue;
                        var attributes = sftp.GetAttributes(path);
                        if (!attributes.IsRegularFile || attributes.IsSymbolicLink) continue;
                        sftp.DeleteFile(path);
                        removed.Add(relative);
                    }
                }
            });
            return removed;
        }

        internal static string FormatExtensionCandidates(Dictionary<string, List<string>> found)
        {
            string summary = string.Join("; ", found.Select(pair => pair.Key + ": " + (pair.Value.Count == 0 ? AppLanguage.Text("not identified", "non identifié") : string.Join(", ", pair.Value))));
            return AppLanguage.Text("Filename matches (not proof of loading): ", "Fichiers correspondants (ne prouve pas leur chargement) : ") + summary + AppLanguage.Text(". Renamed files may not be identified. Check the server log to confirm loading; click here for details.", ". Les fichiers renommés peuvent ne pas être identifiés. Vérifiez le journal du serveur pour confirmer le chargement ; cliquez ici pour les détails.");
        }

        internal static Tuple<int, string, bool> ReadRconSettings(string remoteDirectory)
        {
            return ParseRconSettings(DecodeProperties(ReadPropertiesBytes(remoteDirectory)));
        }

        internal static byte[] ReadPropertiesBytes(string remoteDirectory)
        {
            var info = new ConnectionInfo(Form_connection.IP, Form_connection.Nom_serveur, new PasswordAuthenticationMethod(Form_connection.Nom_serveur, Form_connection.MotDePasseGlobal)) { Timeout = TimeSpan.FromSeconds(10) };
            using (var lease = SshHub.Sftp(info, 15))
            {
                var sftp = lease.Client;
                return ReadPropertiesBytes(sftp, remoteDirectory.TrimEnd('/') + "/server.properties");
            }
        }

        internal static byte[] ReadPropertiesBytes(SftpClient sftp, string path)
        {
            using (var source = sftp.OpenRead(path))
            using (var result = new MemoryStream())
            {
                if (source.Length > 1024 * 1024) throw new InvalidDataException(AppLanguage.Text("server.properties exceeds 1 MiB.", "server.properties dépasse 1 Mio."));
                var buffer = new byte[8192];
                int count;
                while ((count = source.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (result.Length + count > 1024 * 1024) throw new InvalidDataException(AppLanguage.Text("server.properties exceeds 1 MiB.", "server.properties dépasse 1 Mio."));
                    result.Write(buffer, 0, count);
                }
                return result.ToArray();
            }
        }

        internal static string DecodeProperties(byte[] data)
        {
            bool bom = data.Length >= 3 && data[0] == 0xef && data[1] == 0xbb && data[2] == 0xbf;
            return new UTF8Encoding(false, true).GetString(data, bom ? 3 : 0, data.Length - (bom ? 3 : 0));
        }

        internal static byte[] UpdateRconProperties(byte[] original, int port, string password, bool enabled)
        {
            string text = DecodeProperties(original);
            ParseRconSettings(text);
            // Préserver les autres lignes et le style de fin de ligne du fichier de propriétés.
            string newline = text.Contains("\r\n") ? "\r\n" : text.Contains("\n") ? "\n" : text.Contains("\r") ? "\r" : "\n";
            var replacements = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["enable-rcon"] = enabled ? "true" : "false",
                ["rcon.port"] = port.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["rcon.password"] = password
            };
            var found = new HashSet<string>(StringComparer.Ordinal);
            var result = new StringBuilder();
            foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(text, @"[^\r\n]*(?:\r\n|\r|\n|$)"))
            {
                if (match.Length == 0) continue;
                string line = match.Value.TrimEnd('\r', '\n');
                string ending = match.Value.Substring(line.Length);
                string trimmed = line.TrimStart(' ', '\t', '\f');
                int separator = trimmed.IndexOfAny(new[] { '=', ':', ' ', '\t', '\f' });
                string key = separator < 0 ? trimmed : trimmed.Substring(0, separator);
                if (replacements.TryGetValue(key, out string value))
                {
                    result.Append(key).Append('=').Append(value).Append(ending);
                    found.Add(key);
                }
                else result.Append(match.Value);
            }
            foreach (var pair in replacements)
            {
                if (found.Contains(pair.Key)) continue;
                if (result.Length > 0 && result[result.Length - 1] != '\n' && result[result.Length - 1] != '\r') result.Append(newline);
                result.Append(pair.Key).Append('=').Append(pair.Value).Append(newline);
            }
            byte[] contents = new UTF8Encoding(false, true).GetBytes(result.ToString());
            if (original.Length >= 3 && original[0] == 0xef && original[1] == 0xbb && original[2] == 0xbf)
                contents = new byte[] { 0xef, 0xbb, 0xbf }.Concat(contents).ToArray();
            return contents;
        }

        internal static void SavePropertiesBytes(string directory, byte[] original, byte[] updated)
        {
            var info = new ConnectionInfo(Form_connection.IP, Form_connection.Nom_serveur, new PasswordAuthenticationMethod(Form_connection.Nom_serveur, Form_connection.MotDePasseGlobal)) { Timeout = TimeSpan.FromSeconds(10) };
            using (var lease = SshHub.Sftp(info, 15))
            {
                var sftp = lease.Client;
                string path = directory.TrimEnd('/') + "/server.properties";
                // Détecter une modification concurrente avant d'écraser la version ouverte dans la fenêtre.
                if (!ReadPropertiesBytes(sftp, path).SequenceEqual(original))
                    throw new IOException(AppLanguage.Text("server.properties changed since it was opened. Close this window and reopen it before saving.", "server.properties a changé depuis son ouverture. Fermez puis rouvrez cette fenêtre avant d’enregistrer."));
                using (var input = new MemoryStream(updated)) sftp.UploadFile(input, path, true);
            }
        }

        internal static Tuple<int, string, bool> ParseRconSettings(string contents)
        {
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string originalLine in contents.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None))
            {
                string line = originalLine.TrimStart(' ', '\t', '\f');
                if (line.Length == 0 || line[0] == '#' || line[0] == '!') continue;
                if (line.EndsWith("\\", StringComparison.Ordinal))
                    throw new InvalidDataException(AppLanguage.Text("Continued properties cannot be read automatically.", "Les propriétés sur plusieurs lignes ne peuvent pas être lues automatiquement."));
                int separator = line.IndexOfAny(new[] { '=', ':', ' ', '\t', '\f' });
                string key = separator < 0 ? line : line.Substring(0, separator);
                if (key.IndexOf('\\') >= 0)
                    throw new InvalidDataException(AppLanguage.Text("Escaped property names cannot be read automatically.", "Les noms de propriétés avec caractères échappés ne peuvent pas être lus automatiquement."));
                if (key != "rcon.port" && key != "rcon.password" && key != "enable-rcon") continue;
                string value = separator < 0 ? string.Empty : line.Substring(separator).TrimStart(' ', '\t', '\f');
                if (value.StartsWith("=", StringComparison.Ordinal) || value.StartsWith(":", StringComparison.Ordinal))
                    value = value.Substring(1).TrimStart(' ', '\t', '\f');
                if (value.IndexOf('\\') >= 0)
                    throw new InvalidDataException(AppLanguage.Text("Escaped RCON values cannot be read automatically; enter them manually.", "Les valeurs RCON avec caractères échappés ne peuvent pas être lues automatiquement ; saisissez-les manuellement."));
                values[key] = value;
            }
            int port = 25575;
            if (values.TryGetValue("rcon.port", out string portValue) &&
                (!int.TryParse(portValue, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out port) || port < 1 || port > 65535))
                throw new InvalidDataException(AppLanguage.Text("The configured RCON port is invalid.", "Le port RCON configuré est invalide."));
            string password = values.TryGetValue("rcon.password", out string configuredPassword) ? configuredPassword : string.Empty;
            bool enabled = values.TryGetValue("enable-rcon", out string enabledValue) && string.Equals(enabledValue, "true", StringComparison.OrdinalIgnoreCase);
            return Tuple.Create(port, password, enabled);
        }

        internal static Tuple<bool, string> SendRemoteForServer(string directory, int port, string password, string command)
        {
            string state = new RemoteServerSession(directory).Status();
            if (state == "STOPPED")
                return Tuple.Create(false, AppLanguage.Text("The selected server is stopped. Start it and wait until it has finished loading before sending commands. No command was sent.", "Le serveur sélectionné est arrêté. Démarrez-le et attendez la fin de son chargement avant d’envoyer des commandes. Aucune commande n’a été envoyée."));
            if (state == "MISSING_TMUX")
                return Tuple.Create(false, AppLanguage.Text("Cannot verify the selected server state because tmux is unavailable. No command was sent.", "Impossible de vérifier l’état du serveur sélectionné car tmux est indisponible. Aucune commande n’a été envoyée."));
            return SendRemote(port, password, command);
        }

        internal static Tuple<bool, string> SendRemote(int port, string password, string command)
        {
            if (HostMode.IsLocal) return RconExchange(port, password, command);
            return SshHub.Command(ssh =>
            {
                var tunnel = new ForwardedPortLocal("127.0.0.1", 0, "127.0.0.1", (uint)port);
                ssh.AddForwardedPort(tunnel);
                try
                {
                    tunnel.Start();
                    return RconExchange((int)tunnel.BoundPort, password, command);
                }
                finally
                {
                    try { tunnel.Stop(); } catch (Exception ex) when (ex is InvalidOperationException || ex is Renci.SshNet.Common.SshException || ex is ObjectDisposedException) { }
                    try { ssh.RemoveForwardedPort(tunnel); } catch (Exception ex) when (ex is InvalidOperationException || ex is ObjectDisposedException) { }
                    tunnel.Dispose();
                }
            }, false);
        }

        private static Tuple<bool, string> RconExchange(int port, string password, string command)
        {
                using (var client = new TcpClient())
                {
                    client.ReceiveTimeout = 10000; client.SendTimeout = 10000;
                    client.Connect("127.0.0.1", port);
                    using (var stream = client.GetStream())
                    using (var reader = new BinaryReader(stream, Encoding.UTF8, true))
                    using (var writer = new BinaryWriter(stream, Encoding.UTF8, true))
                    {
                        WritePacket(writer, 1, 3, password);
                        Tuple<int, int, string> auth = ReadPacket(reader);
                        if (auth != null && auth.Item2 == 0 && auth.Item1 == 1) auth = ReadPacket(reader);
                        if (auth == null)
                            return Tuple.Create(false, AppLanguage.Text("The RCON connection closed before authentication completed. The command was not sent. Make sure the Minecraft server finished starting, RCON is enabled, the server was restarted after changing RCON settings, and the port belongs to this server. Check the server console and SSH connection.", "La connexion RCON s’est fermée avant la fin de l’authentification. La commande n’a pas été envoyée. Vérifiez que le serveur Minecraft a fini de démarrer, que RCON est activé, que le serveur a été redémarré après modification des paramètres RCON et que le port correspond à ce serveur. Vérifiez la console et la connexion SSH."));
                        if (auth.Item1 != 1 || auth.Item2 != 2) throw new InvalidOperationException(AppLanguage.Text("RCON authentication failed. Verify the configured password and restart the server after changing it.", "Échec de l’authentification RCON. Vérifiez le mot de passe configuré et redémarrez le serveur après l’avoir modifié."));
                        WritePacket(writer, 2, 2, command);
                        Tuple<int, int, string> result = ReadPacket(reader);
                        if (result == null)
                            return Tuple.Create(false, AppLanguage.Text("The RCON connection closed after sending the command. Its outcome is unknown: check the server console before retrying.", "La connexion RCON s’est fermée après l’envoi de la commande. Son résultat est inconnu : vérifiez la console avant de réessayer."));
                        if (result.Item1 != 2 || result.Item2 != 0) throw new InvalidDataException(AppLanguage.Text("Unexpected RCON response.", "Réponse RCON inattendue."));
                        return Tuple.Create(true, result.Item3);
                    }
                }
        }

        private static void WritePacket(BinaryWriter writer, int id, int type, string text)
        {
            byte[] data = Encoding.UTF8.GetBytes(text);
            using (var buffer = new MemoryStream())
            {
                using (var packet = new BinaryWriter(buffer, Encoding.UTF8, true))
                {
                    packet.Write(data.Length + 10);
                    packet.Write(id);
                    packet.Write(type);
                    packet.Write(data);
                    packet.Write((byte)0);
                    packet.Write((byte)0);
                    packet.Flush();
                }
                writer.Write(buffer.ToArray());
                writer.Flush();
            }
        }

        private static Tuple<int, int, string> ReadPacket(BinaryReader reader)
        {
            byte[] header = reader.ReadBytes(4);
            if (header.Length == 0) return null;
            if (header.Length != 4) throw new EndOfStreamException(AppLanguage.Text("Incomplete RCON packet header.", "En-tête de paquet RCON incomplet."));
            int length = BitConverter.ToInt32(header, 0);
            if (length < 10 || length > 1024 * 1024) throw new InvalidDataException(AppLanguage.Text("Invalid RCON packet length.", "Longueur de paquet RCON invalide."));
            byte[] data = reader.ReadBytes(length);
            if (data.Length != length || data[length - 1] != 0 || data[length - 2] != 0) throw new EndOfStreamException(AppLanguage.Text("Incomplete RCON response.", "Réponse RCON incomplète."));
            return Tuple.Create(BitConverter.ToInt32(data, 0), BitConverter.ToInt32(data, 4), Encoding.UTF8.GetString(data, 8, length - 10));
        }
    }
}
