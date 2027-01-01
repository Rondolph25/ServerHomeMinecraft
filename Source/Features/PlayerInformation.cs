using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml;
using System.Xml.Linq;
using Renci.SshNet;

namespace ProjetInfo
{
    [DataContract]
    internal sealed class PlayerCacheRecord
    {
        [DataMember(Name = "name")] public string Name { get; set; }
        [DataMember(Name = "uuid")] public string Uuid { get; set; }
    }

    [DataContract]
    internal sealed class PlayerStatisticsFile
    {
        [DataMember(Name = "stats")] public Dictionary<string, Dictionary<string, long>> Stats { get; set; }
    }

    [DataContract]
    internal sealed class PlayerBanRecord
    {
        [DataMember(Name = "uuid")] public string Uuid { get; set; }
        [DataMember(Name = "name")] public string Name { get; set; }
        [DataMember(Name = "created")] public string Created { get; set; }
        [DataMember(Name = "source")] public string Source { get; set; }
        [DataMember(Name = "expires")] public string Expires { get; set; }
        [DataMember(Name = "reason")] public string Reason { get; set; }
    }

    internal sealed class PlayerInformationDialog : Form
    {
        private sealed class PlayerDetails
        {
            public string Summary;
            public PlayerStatisticsFile Statistics;
            public string StatisticsMessage;
            public List<AdvancementItem> Advancements;
            public string AdvancementsMessage;
            public PlayerDataDetails PlayerData;
            public string PlayerDataMessage;
            public List<InfoGroup> StatGroups;
            public List<InfoGroup> AdvGroups;
        }

        // Joueurs déjà consultés pendant cette session du logiciel : revenir sur l'un d'eux est instantané (Actualiser les relit).
        private sealed class CachedPlayer
        {
            public PlayerDetails Details;
            public string Today, History;
            public DateTime At;
        }

        private static readonly Dictionary<string, CachedPlayer> sessionCache = new Dictionary<string, CachedPlayer>(StringComparer.OrdinalIgnoreCase);
        private const int SessionCacheLimit = 300;

        private static string SessionKey(string directory, PlayerCacheRecord player) { return directory.TrimEnd('/') + "|" + player.Uuid; }

        private static void ForgetSession(string directory)
        {
            string prefix = directory.TrimEnd('/') + "|";
            foreach (string key in sessionCache.Keys.Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList()) sessionCache.Remove(key);
        }

        private sealed class AdvancementItem
        {
            public string Id;
            public bool Done;
            public List<KeyValuePair<string, string>> Criteria = new List<KeyValuePair<string, string>>();
        }

        private readonly string directory;
        private readonly List<PlayerCacheRecord> allPlayers = new List<PlayerCacheRecord>();
        private readonly ListBox players = new ListBox { Dock = DockStyle.Fill };
        private readonly TextBox search = new TextBox { Dock = DockStyle.Top };
        private readonly Button searchButton = new Button { Dock = DockStyle.Top, Height = 32, Text = AppLanguage.Text("Search players", "Rechercher un joueur") };
        private readonly TextBox summary = CreateReadOnlyText();
        private readonly TextBox historyToday = CreateReadOnlyText();
        private readonly TextBox historyAll = CreateReadOnlyText();
        private readonly InfoListView statistics = new InfoListView(AppLanguage.Text("Statistic", "Statistique"), AppLanguage.Text("Value", "Valeur"), AppLanguage.Text("Source", "Source"));
        private readonly InfoListView advancements = new InfoListView(AppLanguage.Text("Advancement", "Progrès"), AppLanguage.Text("Status", "État"), AppLanguage.Text("Details", "Détails"));
        private readonly InventoryListView inventory = new InventoryListView();
        private readonly TextBox inventoryDetails = CreateReadOnlyText();
        private readonly Button fetchIcons = new Button { Dock = DockStyle.Fill, Text = AppLanguage.Text("Save item icons on this computer (mods and Minecraft)", "Enregistrer les icônes sur cet ordinateur (mods et Minecraft)") };
        private PlayerDataDetails lastInventoryData;
        private PlayerInventoryItem selectedInventoryItem;
        private bool editing;
        private readonly Button removeItem = new Button { Width = 250, Height = 30, Text = AppLanguage.Text("Remove selected item", "Supprimer l’objet sélectionné") };
        private readonly Button addItem = new Button { Width = 200, Height = 30, Text = AppLanguage.Text("Add an item...", "Ajouter un objet...") };
        private readonly Button clearInventory = new Button { Width = 250, Height = 30, Text = AppLanguage.Text("Clear whole inventory", "Vider tout l’inventaire") };
        // Fourni par la page du serveur ; si absent, la fenêtre demande à l’utilisateur si le joueur est connecté.
        internal Func<string, bool> IsPlayerConnected { get; set; }
        private PlayerDetails currentDetails;
        private bool inventoryShown, statisticsShown, advancementsShown;
        private TabControl tabs;
        private TabPage inventoryTab, statisticsTab, advancementsTab;
        private readonly Label status = new Label { Dock = DockStyle.Bottom, Height = 48, AutoEllipsis = true };
        private readonly Button refresh = new Button { Dock = DockStyle.Bottom, Height = 36, Text = AppLanguage.Text("Refresh", "Actualiser") };
        private readonly Button download = new Button { Dock = DockStyle.Bottom, Height = 36, Text = AppLanguage.Text("Download player history now", "Télécharger l’historique joueurs maintenant") };
        private int generation;
        private readonly string selectedUuid;
        private bool initialSelectionApplied;

        internal PlayerInformationDialog(string directory, string selectedUuid = null)
        {
            this.directory = directory;
            this.selectedUuid = selectedUuid;
            Text = AppLanguage.Text("Player information", "Informations des joueurs");
            ClientSize = new System.Drawing.Size(1040, 650);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Padding = new Padding(12) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 190));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var playerPanel = new Panel { Dock = DockStyle.Fill };
            playerPanel.Controls.Add(players);
            playerPanel.Controls.Add(searchButton);
            playerPanel.Controls.Add(search);
            layout.Controls.Add(playerPanel, 0, 0);
            tabs = new TabControl { Dock = DockStyle.Fill };
            AddTab(tabs, AppLanguage.Text("Overview", "Vue d’ensemble"), summary);
            var inventoryLayout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 4, ColumnCount = 1 };
            inventoryLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            inventoryLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            inventoryLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 60));
            inventoryLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 40));
            var editRow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
            editRow.Controls.Add(removeItem);
            editRow.Controls.Add(addItem);
            editRow.Controls.Add(clearInventory);
            inventoryLayout.Controls.Add(fetchIcons, 0, 0);
            inventoryLayout.Controls.Add(editRow, 0, 1);
            inventoryLayout.Controls.Add(inventory, 0, 2);
            inventoryLayout.Controls.Add(inventoryDetails, 0, 3);
            fetchIcons.Click += async (sender, e) => await FetchIconsAsync();
            removeItem.Click += async (sender, e) => await EditInventoryAsync(InventoryEditKind.RemoveItem);
            addItem.Click += async (sender, e) => await EditInventoryAsync(InventoryEditKind.AddItem);
            clearInventory.Click += async (sender, e) => await EditInventoryAsync(InventoryEditKind.ClearAll);
            inventory.ItemSelected += item => { selectedInventoryItem = item; ShowInventoryDetails(item); };
            inventoryTab = AddTab(tabs, AppLanguage.Text("Inventory", "Inventaire"), inventoryLayout);
            statisticsTab = AddTab(tabs, AppLanguage.Text("Statistics", "Statistiques"), statistics);
            advancementsTab = AddTab(tabs, AppLanguage.Text("Advancements", "Progrès"), advancements);
            tabs.SelectedIndexChanged += (sender, e) => EnsureTabShown();
            AddTab(tabs, AppLanguage.Text("Today", "Aujourd’hui"), historyToday);
            AddTab(tabs, AppLanguage.Text("History", "Historique"), historyAll);
            layout.Controls.Add(tabs, 1, 0);
            Controls.Add(layout);
            Controls.Add(status);
            Controls.Add(download);
            Controls.Add(refresh);
            players.DisplayMember = "Name";
            players.SelectedIndexChanged += async (sender, e) => await LoadSelectedAsync();
            searchButton.Click += (sender, e) => FilterPlayers();
            search.KeyDown += (sender, e) =>
            {
                if (e.KeyCode != Keys.Enter) return;
                e.SuppressKeyPress = true;
                FilterPlayers();
            };
            refresh.Click += async (sender, e) => { ForgetSession(directory); await LoadPlayersAsync(); };
            download.Click += async (sender, e) => await DownloadHistoryAsync();
            Shown += async (sender, e) => await LoadPlayersAsync();
            UiTheme.Apply(this);
            StartPosition = FormStartPosition.CenterParent;
        }

        private static TextBox CreateReadOnlyText()
        {
            return new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, WordWrap = true };
        }

        private static TreeView CreateReadableTree()
        {
            return new TreeView { Dock = DockStyle.Fill, HideSelection = false, ShowNodeToolTips = true, BackColor = System.Drawing.Color.FromArgb(245, 247, 250), ForeColor = System.Drawing.Color.FromArgb(23, 29, 40) };
        }

        private static TabPage AddTab(TabControl tabs, string title, Control content)
        {
            var tab = new TabPage(title) { Padding = new Padding(8) };
            tab.Controls.Add(content);
            tabs.TabPages.Add(tab);
            return tab;
        }

        // Seul l'onglet visible est rempli : les deux autres listes (souvent des centaines de lignes) le sont à l'ouverture de leur onglet.
        private void EnsureTabShown()
        {
            PlayerDetails d = currentDetails;
            if (d == null) return;
            TabPage tab = tabs.SelectedTab;
            if (tab == inventoryTab && !inventoryShown) { inventoryShown = true; ShowInventory(d.PlayerData, d.PlayerDataMessage); }
            else if (tab == statisticsTab && !statisticsShown) { statisticsShown = true; ShowStatistics(d.StatGroups, d.StatisticsMessage); }
            else if (tab == advancementsTab && !advancementsShown) { advancementsShown = true; ShowAdvancements(d.AdvGroups, d.AdvancementsMessage); }
        }

        private void ApplyDetails(PlayerDetails data)
        {
            currentDetails = data;
            inventoryShown = statisticsShown = advancementsShown = false;
            lastInventoryData = data.PlayerData;
            summary.Text = data.Summary;
            EnsureTabShown();
        }

        private void ClearDetails(string message)
        {
            currentDetails = null;
            inventoryShown = statisticsShown = advancementsShown = false;
            summary.Text = message;
            historyToday.Text = message;
            historyAll.Text = message;
            statistics.ClearItems();
            advancements.ClearItems();
            inventory.ClearItems();
            inventoryDetails.Text = message;
            if (!string.IsNullOrEmpty(message))
            {
                inventory.ShowMessage(message);
                statistics.ShowMessage(message);
                advancements.ShowMessage(message);
            }
        }

        private async Task LoadPlayersAsync()
        {
            lock (detailsGate) { cachedWorldFor = null; cachedBansFor = null; }
            ++generation;
            refresh.Enabled = false;
            status.Text = AppLanguage.Text("Loading known players...", "Chargement des joueurs connus...");
            try
            {
                List<PlayerCacheRecord> records = await Task.Run(() => ReadPlayers(directory));
                if (IsDisposed || Disposing) return;
                allPlayers.Clear();
                allPlayers.AddRange(records.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase));
                FilterPlayers();
                if (selectedUuid != null && !initialSelectionApplied)
                {
                    var selected = allPlayers.FirstOrDefault(p => string.Equals(p.Uuid, selectedUuid, StringComparison.OrdinalIgnoreCase));
                    if (selected != null)
                    {
                        search.Clear();
                        if (!players.Items.Contains(selected)) FilterPlayers();
                        players.SelectedItem = selected;
                        initialSelectionApplied = true;
                    }
                    else
                    {
                        ++generation;
                        players.SelectedIndex = -1;
                        string message = AppLanguage.Text("The selected UUID is not in the server player cache.", "L’UUID sélectionné n’est pas dans le cache des joueurs du serveur.");
                        ClearDetails(message);
                        status.Text = message;
                    }
                }
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !Disposing)
                {
                    status.Text = AppLanguage.Text("Player data unavailable: ", "Données des joueurs indisponibles : ") + ex.Message;
                    Form_connection.LogToFile("Player information failed: " + ex.Message);
                }
            }
            finally { if (!IsDisposed && !Disposing) refresh.Enabled = true; }
        }

        private void FilterPlayers()
        {
            ++generation;
            string query = search.Text.Trim();
            players.Items.Clear();
            ClearDetails(string.Empty);
            foreach (PlayerCacheRecord player in allPlayers)
                if (player.Name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0) players.Items.Add(player);
            status.Text = players.Items.Count == 0
                ? AppLanguage.Text("No matching player.", "Aucun joueur correspondant.")
                : AppLanguage.Text("Select a player. History depends on available server logs.", "Sélectionnez un joueur. L’historique dépend des journaux disponibles sur le serveur.");
            if (players.Items.Count > 0) players.SelectedIndex = 0;
        }

        private async Task LoadSelectedAsync()
        {
            int request = ++generation;
            var player = players.SelectedItem as PlayerCacheRecord;
            if (player == null) return;
            string sessionKey = SessionKey(directory, player);
            CachedPlayer cached;
            if (sessionCache.TryGetValue(sessionKey, out cached))
            {
                historyToday.Text = cached.Today;
                historyAll.Text = cached.History;
                ApplyDetails(cached.Details);
                int minutes = (int)(DateTime.UtcNow - cached.At).TotalMinutes;
                status.Text = AppLanguage.Text("Already loaded in this session (", "Déjà chargé dans cette session (") + (minutes < 1 ? AppLanguage.Text("just now", "à l’instant") : AppLanguage.Text(minutes + " min ago", "il y a " + minutes + " min")) + AppLanguage.Text("). Refresh to read it again.", "). Actualiser pour le relire.");
                var cachedIcons = FetchIconsAsync(true);
                return;
            }
            ClearDetails(AppLanguage.Text("Loading...", "Chargement..."));
            // Anti-rebond : parcourir la liste aux flèches ne lance plus une lecture complète par joueur traversé.
            await Task.Delay(150);
            if (IsDisposed || Disposing || request != generation) return;
            Task<string[]> historyTask = Task.Run(() => new[] { PlayerHistory.ReadToday(directory, player.Name), PlayerHistory.ReadPlayerHistory(directory, player.Name) });
            Task<PlayerDetails> detailsTask = Task.Run(() => ReadDetails(directory, player));
            string[] historyTexts = null;
            try
            {
                var history = await historyTask;
                if (IsDisposed || Disposing || request != generation) return;
                historyToday.Text = history[0];
                historyAll.Text = history[1];
                historyTexts = history;
            }
            catch (Exception ex)
            {
                Form_connection.LogToFile("Player history read failed: " + ex.Message);
                if (IsDisposed || Disposing || request != generation) return;
                historyToday.Text = historyAll.Text = AppLanguage.Text("Could not read local history: ", "Impossible de lire l’historique local : ") + ex.Message;
            }
            try
            {
                PlayerDetails data = await detailsTask;
                if (IsDisposed || Disposing || request != generation) return;
                ApplyDetails(data);
                // L'historique peut être incomplet pendant une collecte : on ne le garde en mémoire que s'il a été lu en entier.
                string collecting = PlayerHistory.CollectingNote;
                if (historyTexts != null && !historyTexts[1].StartsWith(collecting, StringComparison.Ordinal) && !historyTexts[0].StartsWith(collecting, StringComparison.Ordinal))
                {
                    if (sessionCache.Count >= SessionCacheLimit) sessionCache.Clear();
                    sessionCache[sessionKey] = new CachedPlayer { Details = data, Today = historyTexts[0], History = historyTexts[1], At = DateTime.UtcNow };
                }
                var ignored = FetchIconsAsync(true);
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !Disposing && request == generation)
                {
                    string message = AppLanguage.Text("Could not read player information: ", "Impossible de lire les informations du joueur : ") + ex.Message;
                    ClearDetails(message);
                    Form_connection.LogToFile("Player detail read failed: " + ex.Message);
                }
            }
        }

        private bool iconsSynchronized;

        private static string ConsentPath { get { return Path.Combine(ItemIcons.CacheRoot, "minecraft-download.txt"); } }

        private static bool? ReadDownloadConsent()
        {
            try { return File.Exists(ConsentPath) ? (bool?)(File.ReadAllText(ConsentPath).Trim() == "yes") : null; }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        private static void SaveDownloadConsent(bool allowed)
        {
            try { Directory.CreateDirectory(ItemIcons.CacheRoot); File.WriteAllText(ConsentPath, allowed ? "yes" : "no"); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        // automatic : lancé une fois par ouverture de la fenêtre ; enregistre sur le PC les icônes de tous les mods du serveur (jars déjà traités ignorés) et, avec accord, celles de Minecraft.
        private async Task FetchIconsAsync(bool automatic = false)
        {
            if (!fetchIcons.Enabled || (automatic && iconsSynchronized)) return;
            var data = lastInventoryData;
            bool needsMinecraft = data != null && data.Items.Any(item => !string.IsNullOrEmpty(item.Id) && ItemIcons.Source(item.Id) == "minecraft" && !ItemIcons.HasFile(item.Id));
            bool? consent = ReadDownloadConsent();
            bool includeMinecraft = consent == true;
            if (consent != true && (needsMinecraft || !automatic) && !(automatic && consent == false))
            {
                DialogResult answer = MessageBox.Show(this,
                    AppLanguage.Text("Mod icons are read from the mod jars on your server.\n\nMinecraft's own icons are not on the server. Download the official client from Mojang (about 25 MB, checked by SHA-1) and keep only its item/block textures on this computer? Your choice is remembered.\n\nYes: mods + Minecraft\nNo: mods only",
                        "Les icônes des mods sont lues dans leurs jars sur votre serveur.\n\nCelles de Minecraft ne sont pas sur le serveur. Télécharger le client officiel chez Mojang (environ 25 Mo, vérifié par SHA-1) et ne garder que ses textures d’objets et de blocs sur cet ordinateur ? Votre choix est mémorisé.\n\nOui : mods + Minecraft\nNon : mods seulement"),
                    AppLanguage.Text("Item icons", "Icônes des objets"), automatic ? MessageBoxButtons.YesNo : MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                if (answer == DialogResult.Cancel) return;
                includeMinecraft = answer == DialogResult.Yes;
                SaveDownloadConsent(includeMinecraft);
                if (IsDisposed || Disposing) return;
            }
            iconsSynchronized = true;
            fetchIcons.Enabled = false;
            string idleText = fetchIcons.Text;
            fetchIcons.Text = AppLanguage.Text("Saving icons... (see the status bar)", "Enregistrement des icônes en cours... (voir la barre d’état)");
            try
            {
                var connection = Connection();
                Action<string> report = text => { try { if (!IsDisposed && IsHandleCreated) BeginInvoke(new Action(() => status.Text = text)); } catch (InvalidOperationException) { } };
                var result = await Task.Run(() => ItemIconFetcher.Synchronize(connection, directory, includeMinecraft, report));
                if (IsDisposed || Disposing) return;
                int saved = result.FromMods + result.FromMinecraft;
                if (saved > 0)
                {
                    ItemIcons.Reset();
                    inventoryShown = statisticsShown = false;
                    EnsureTabShown();
                }
                status.Text = result.Note ?? (saved > 0
                    ? AppLanguage.Text("Icons saved on this computer: ", "Icônes enregistrées sur cet ordinateur : ") + saved + " (mods " + result.FromMods + ", Minecraft " + result.FromMinecraft + "). "
                        + AppLanguage.Text("Items without a texture keep a colored badge.", "Les objets sans texture gardent une pastille colorée.")
                    : AppLanguage.Text("Item icons are up to date on this computer.", "Les icônes d’objets sont à jour sur cet ordinateur."));
            }
            catch (Exception ex)
            {
                Form_connection.LogToFile("Item icons fetch failed: " + ex.Message);
                if (!IsDisposed && !Disposing) status.Text = AppLanguage.Text("Could not fetch icons: ", "Impossible de récupérer les icônes : ") + ex.Message;
            }
            finally { if (!IsDisposed && !Disposing) { fetchIcons.Enabled = true; fetchIcons.Text = idleText; } }
        }

        private async Task DownloadHistoryAsync()
        {
            download.Enabled = false;
            status.Text = AppLanguage.Text("Downloading player history...", "Téléchargement de l’historique des joueurs...");
            try
            {
                bool collected = await Task.Run(() =>
                {
                    if (!new RemoteServerSession(directory).IsServerProcessRunning()) return false;
                    PlayerHistory.Collect(directory);
                    return true;
                });
                if (IsDisposed || Disposing) return;
                if (!collected)
                {
                    status.Text = AppLanguage.Text("The server is stopped; no history was downloaded.", "Le serveur est arrêté ; aucun historique n’a été téléchargé.");
                    return;
                }
                ForgetSession(directory);
                status.Text = AppLanguage.Text("Collection finished; check the selected player's history for any source warnings.", "Collecte terminée ; vérifiez les avertissements dans l’historique du joueur sélectionné.");
                await LoadSelectedAsync();
            }
            catch (Exception ex)
            {
                Form_connection.LogToFile("Player history download failed: " + ex.Message);
                if (!IsDisposed && !Disposing)
                    status.Text = AppLanguage.Text("Could not download player history: ", "Impossible de télécharger l’historique : ") + ex.Message;
            }
            finally { if (!IsDisposed && !Disposing) download.Enabled = true; }
        }

        private void SetEditButtons(bool enabled)
        {
            if (IsDisposed || Disposing) return;
            removeItem.Enabled = addItem.Enabled = clearInventory.Enabled = enabled;
        }

        private async Task EditInventoryAsync(InventoryEditKind kind)
        {
            if (editing) return;
            var player = players.SelectedItem as PlayerCacheRecord;
            if (player == null) { status.Text = AppLanguage.Text("Select a player first.", "Sélectionnez d’abord un joueur."); return; }
            if (!InventoryEditor.IsValidPlayerName(player.Name)) { status.Text = AppLanguage.Text("This player name cannot be used in a command.", "Ce nom de joueur ne peut pas être utilisé dans une commande."); return; }
            string itemId = null;
            int count = 1;
            if (kind == InventoryEditKind.RemoveItem)
            {
                var selected = selectedInventoryItem;
                if (selected == null || string.IsNullOrEmpty(selected.Id)) { status.Text = AppLanguage.Text("Select an item in the list first.", "Sélectionnez d’abord un objet dans la liste."); return; }
                if (selected.Container != "Inventory") { status.Text = AppLanguage.Text("Only the player inventory can be edited, not the Ender chest.", "Seul l’inventaire du joueur peut être modifié, pas le coffre de l’Ender."); return; }
                itemId = selected.Id;
                if (InventoryEditor.NormalizeItemId(itemId) != itemId) { status.Text = AppLanguage.Text("This item identifier cannot be used in a command.", "Cet identifiant d’objet ne peut pas être utilisé dans une commande."); return; }
            }
            editing = true;
            SetEditButtons(false);
            try
            {
                string state = await Task.Run(() => new RemoteServerSession(directory).Status());
                if (IsDisposed || Disposing) return;
                bool running = state == "MANAGED" || state == "EXTERNAL";
                bool online = false;
                if (running)
                {
                    var provider = IsPlayerConnected;
                    online = provider != null ? provider(player.Name)
                        : MessageBox.Show(this, AppLanguage.Text("The server is running. Is " + player.Name + " connected right now?", "Le serveur est démarré. " + player.Name + " est-il connecté en ce moment ?"), AppLanguage.Text("Inventory", "Inventaire"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
                }
                if (kind == InventoryEditKind.AddItem)
                {
                    var suggestions = lastInventoryData == null ? new List<string>() : lastInventoryData.Items.Select(i => i.Id).ToList();
                    if (!InventoryEditor.AskItem(this, player.Name, suggestions, online ? InventoryEditor.MaxOnlineCount : InventoryEditor.MaxOfflineCount, out itemId, out count)) return;
                }
                string question = kind == InventoryEditKind.ClearAll
                    ? AppLanguage.Text("Permanently delete the WHOLE inventory of " + player.Name + " (hotbar, armor, off hand)?", "Supprimer définitivement TOUT l’inventaire de " + player.Name + " (barre rapide, armure, main secondaire) ?")
                    : kind == InventoryEditKind.RemoveItem
                        ? AppLanguage.Text("Remove every stack of " + itemId + " from the inventory of " + player.Name + "?", "Retirer toutes les piles de " + itemId + " de l’inventaire de " + player.Name + " ?")
                        : AppLanguage.Text("Give " + count + " x " + itemId + " to " + player.Name + "?", "Donner " + count + " x " + itemId + " à " + player.Name + " ?");
                question += online
                    ? AppLanguage.Text("\n\nThe player is connected: the change is made with a server command.", "\n\nLe joueur est connecté : la modification passe par une commande du serveur.")
                    : AppLanguage.Text("\n\nThe player is offline: the saved file will be edited (a backup copy is kept next to it)." + (running ? " If the player is actually connected, the change will be overwritten when he leaves." : ""), "\n\nLe joueur est hors ligne : son fichier de sauvegarde sera modifié (une copie de secours est conservée à côté)." + (running ? " S’il est en réalité connecté, la modification sera écrasée à sa déconnexion." : ""));
                if (MessageBox.Show(this, question, AppLanguage.Text("Inventory", "Inventaire"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                string message;
                if (online)
                {
                    string command = kind == InventoryEditKind.ClearAll ? InventoryEditor.ClearAllCommand(player.Name)
                        : kind == InventoryEditKind.RemoveItem ? InventoryEditor.ClearItemCommand(player.Name, itemId)
                        : InventoryEditor.GiveCommand(player.Name, itemId, count);
                    message = await Task.Run(() => InventoryEditor.SendOnline(directory, command));
                    if (IsDisposed || Disposing) return;
                    status.Text = message + AppLanguage.Text(" Saving the world, then refreshing...", " Sauvegarde du monde puis actualisation...");
                    // Laisse au serveur le temps d'écrire le fichier du joueur avant de le relire.
                    await Task.Delay(3000);
                }
                else
                {
                    string uuid = player.Uuid, id = itemId;
                    int amount = count;
                    message = await Task.Run(() =>
                    {
                        using (var lease = SshHub.Sftp(Connection(), 15))
                            return InventoryEditor.EditOffline(lease.Client, directory, uuid, tree =>
                            {
                                if (kind == InventoryEditKind.ClearAll)
                                {
                                    int cleared = InventoryEditor.ClearInventory(tree);
                                    return AppLanguage.Text("Inventory cleared (" + cleared + " stacks removed).", "Inventaire vidé (" + cleared + " piles supprimées).");
                                }
                                if (kind == InventoryEditKind.RemoveItem)
                                {
                                    int removed = InventoryEditor.RemoveItem(tree, id);
                                    if (removed == 0) throw new InvalidOperationException(AppLanguage.Text("This item is no longer in the saved inventory.", "Cet objet n’est plus dans l’inventaire enregistré."));
                                    return AppLanguage.Text(removed + " stack(s) removed.", removed + " pile(s) supprimée(s).");
                                }
                                int slot = InventoryEditor.AddItem(tree, id, amount);
                                return AppLanguage.Text("Item added in slot " + slot + ".", "Objet ajouté à l’emplacement " + slot + ".");
                            });
                    });
                }
                Form_connection.LogToFile("Inventory edit (" + kind + ") for " + player.Name + ": " + message);
                if (IsDisposed || Disposing) return;
                ForgetSession(directory);
                status.Text = message;
                await LoadSelectedAsync();
                if (online && !IsDisposed && !Disposing) status.Text = message + AppLanguage.Text(" Inventory refreshed; use Refresh if it still looks outdated.", " Inventaire actualisé ; utilisez Actualiser s’il semble encore ancien.");
            }
            catch (Exception ex)
            {
                Form_connection.LogToFile("Inventory edit failed: " + ex.Message);
                if (!IsDisposed && !Disposing)
                {
                    status.Text = AppLanguage.Text("Inventory not modified: ", "Inventaire non modifié : ") + ex.Message;
                    MessageBox.Show(this, status.Text, AppLanguage.Text("Inventory", "Inventaire"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            finally { editing = false; SetEditButtons(true); }
        }

        private static ConnectionInfo Connection()
        {
            return new ConnectionInfo(Form_connection.IP, Form_connection.Nom_serveur,
                new PasswordAuthenticationMethod(Form_connection.Nom_serveur, Form_connection.MotDePasseGlobal)) { Timeout = TimeSpan.FromSeconds(15) };
        }

        private static byte[] ReadFile(SftpClient sftp, string path, int limit)
        {
            using (var stream = sftp.OpenRead(path))
            using (var result = new MemoryStream())
            {
                byte[] buffer = new byte[8192];
                int count;
                while ((count = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (result.Length + count > limit) throw new InvalidDataException(AppLanguage.Text("File exceeds the inspection limit: ", "Fichier trop volumineux pour être examiné : ") + path);
                    result.Write(buffer, 0, count);
                }
                return result.ToArray();
            }
        }

        private static T ReadJson<T>(SftpClient sftp, string path, int limit)
        {
            using (var stream = new MemoryStream(ReadFile(sftp, path, limit), false))
                return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(stream);
        }

        internal static List<PlayerCacheRecord> ReadPlayers(string directory)
        {
            using (var lease = SshHub.Sftp(Connection(), 15))
            {
                var sftp = lease.Client;
                string path = directory.TrimEnd('/') + "/usercache.json";
                if (!sftp.Exists(path)) throw new FileNotFoundException(AppLanguage.Text("The server has not created usercache.json yet.", "Le serveur n’a pas encore créé usercache.json."));
                var records = ReadJson<List<PlayerCacheRecord>>(sftp, path, 10 * 1024 * 1024);
                if (records == null) throw new InvalidDataException(AppLanguage.Text("The player cache is empty or invalid.", "Le cache des joueurs est vide ou invalide."));
                foreach (var record in records)
                {
                    if (record == null || string.IsNullOrEmpty(record.Name) || !System.Text.RegularExpressions.Regex.IsMatch(record.Name, @"^[A-Za-z0-9_]{1,16}$") || !Guid.TryParse(record.Uuid, out Guid id))
                        throw new InvalidDataException(AppLanguage.Text("The player cache contains an invalid player entry.", "Le cache contient une entrée joueur invalide."));
                    record.Uuid = id.ToString("D");
                }
                return records;
            }
        }

        internal static string ReadWorldName(SftpClient sftp, string directory)
        {
            string path = directory.TrimEnd('/') + "/server.properties";
            if (!sftp.Exists(path)) throw new FileNotFoundException(AppLanguage.Text("server.properties was not found.", "server.properties est introuvable."));
            return ServerCommandTransport.ParseWorldName(ServerCommandTransport.DecodeProperties(ReadFile(sftp, path, 1024 * 1024)));
        }

        // Lit un fichier distant en une seule ouverture (null s'il n'existe pas) avec sa propre connexion du réservoir, pour pouvoir en lire plusieurs en parallèle.
        private static byte[] ReadOptional(string path, int limit)
        {
            using (var lease = SshHub.Sftp(Connection(), 15))
            {
                try { return ReadFile(lease.Client, path, limit); }
                catch (Renci.SshNet.Common.SftpPathNotFoundException) { return null; }
            }
        }

        private static readonly object detailsGate = new object();
        private static string cachedWorldFor, cachedWorld;
        private static DateTime cachedWorldAt;
        private static string cachedBansFor;
        private static List<PlayerBanRecord> cachedBans;
        private static DateTime cachedBansAt;

        // Nom du monde et liste des bans sont communs à tous les joueurs : relus au plus toutes les 30 s.
        private static PlayerDetails ReadDetails(string directory, PlayerCacheRecord player)
        {
            string root = directory.TrimEnd('/');
            string world = null;
            bool bansKnown = false;
            List<PlayerBanRecord> bans = null;
            lock (detailsGate)
            {
                if (cachedWorldFor == root && DateTime.UtcNow - cachedWorldAt < TimeSpan.FromSeconds(30)) world = cachedWorld;
                if (cachedBansFor == root && DateTime.UtcNow - cachedBansAt < TimeSpan.FromSeconds(30)) { bans = cachedBans; bansKnown = true; }
            }
            string bansPath = root + "/banned-players.json";
            if (world == null || !bansKnown)
            {
                using (var lease = SshHub.Sftp(Connection(), 15))
                {
                    var sftp = lease.Client;
                    if (world == null)
                    {
                        world = ReadWorldName(sftp, root);
                        lock (detailsGate) { cachedWorldFor = root; cachedWorld = world; cachedWorldAt = DateTime.UtcNow; }
                    }
                    if (!bansKnown)
                    {
                        if (sftp.Exists(bansPath))
                        {
                            bans = ReadJson<List<PlayerBanRecord>>(sftp, bansPath, 10 * 1024 * 1024);
                            if (bans == null) throw new InvalidDataException(AppLanguage.Text("Invalid ban list.", "Liste des bans invalide."));
                        }
                        lock (detailsGate) { cachedBansFor = root; cachedBans = bans; cachedBansAt = DateTime.UtcNow; }
                    }
                }
            }
            string statsPath = root + "/" + world + "/stats/" + player.Uuid + ".json";
            string advancementsPath = root + "/" + world + "/advancements/" + player.Uuid + ".json";
            string dataPath = root + "/" + world + "/playerdata/" + player.Uuid + ".dat";
            var statsTask = Task.Run(() => ReadOptional(statsPath, 10 * 1024 * 1024));
            var advancementsTask = Task.Run(() => ReadOptional(advancementsPath, 10 * 1024 * 1024));
            var dataTask = Task.Run(() => ReadOptional(dataPath, 8 * 1024 * 1024));
            {
                var output = new StringBuilder();
                var data = new PlayerDetails();
                output.AppendLine(AppLanguage.Text("Player: ", "Joueur : ") + player.Name);
                output.AppendLine("UUID : " + player.Uuid);
                output.AppendLine(AppLanguage.Text("World: ", "Monde : ") + world).AppendLine();
                if (bans != null)
                {
                    var ban = bans.FirstOrDefault(b => b != null && Guid.TryParse(b.Uuid, out Guid id) && string.Equals(id.ToString("D"), player.Uuid, StringComparison.OrdinalIgnoreCase));
                    if (ban == null) output.AppendLine(AppLanguage.Text("No ban entry found.", "Aucune entrée de bannissement trouvée."));
                    else
                    {
                        output.AppendLine(AppLanguage.Text("Ban entry (may have expired)", "Entrée de bannissement (peut avoir expiré)"));
                        output.AppendLine(AppLanguage.Text("Date: ", "Date : ") + ban.Created);
                        output.AppendLine(AppLanguage.Text("By: ", "Par : ") + ban.Source);
                        output.AppendLine(AppLanguage.Text("Expires: ", "Expiration : ") + ban.Expires);
                        output.AppendLine(AppLanguage.Text("Reason: ", "Motif : ") + ban.Reason);
                    }
                }
                else output.AppendLine(AppLanguage.Text("Ban list unavailable.", "Liste des bannissements indisponible."));
                output.AppendLine(AppLanguage.Text("Other sanctions are not confirmed by this file.", "Ce fichier ne confirme pas les autres sanctions."));
                try
                {
                    byte[] bytes = statsTask.GetAwaiter().GetResult();
                    if (bytes != null) { data.Statistics = ParseStatistics(bytes); data.StatGroups = BuildStatistics(data.Statistics); }
                    else data.StatisticsMessage = AppLanguage.Text("No statistics file saved.", "Aucun fichier de statistiques enregistré.");
                }
                catch (Exception ex) { data.StatisticsMessage = AppLanguage.Text("Could not read statistics: ", "Impossible de lire les statistiques : ") + ex.Message; }
                try
                {
                    byte[] bytes = advancementsTask.GetAwaiter().GetResult();
                    if (bytes != null) { data.Advancements = ParseAdvancements(bytes); data.AdvGroups = BuildAdvancements(data.Advancements); }
                    else data.AdvancementsMessage = AppLanguage.Text("No advancements file saved.", "Aucun fichier de progrès enregistré.");
                }
                catch (Exception ex) { data.AdvancementsMessage = AppLanguage.Text("Could not read advancements: ", "Impossible de lire les progrès : ") + ex.Message; }
                output.AppendLine();
                try
                {
                    byte[] bytes = dataTask.GetAwaiter().GetResult();
                    if (bytes != null)
                    {
                        data.PlayerData = PlayerDataReader.Read(bytes);
                        output.AppendLine(data.PlayerData.Summary);
                    }
                    else data.PlayerDataMessage = AppLanguage.Text("No player data file saved.", "Aucun fichier de données du joueur enregistré.");
                }
                catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is Renci.SshNet.Common.SshException)
                {
                    Form_connection.LogToFile("Player data read failed: " + ex.Message);
                    data.PlayerDataMessage = AppLanguage.Text("Could not read saved player data: ", "Impossible de lire les données enregistrées du joueur : ") + ex.Message;
                }
                if (data.PlayerDataMessage != null) output.AppendLine(data.PlayerDataMessage);
                data.Summary = output.ToString();
                return data;
            }
        }

        private static PlayerStatisticsFile ParseStatistics(byte[] json)
        {
            var serializer = new DataContractJsonSerializer(typeof(PlayerStatisticsFile), new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true });
            PlayerStatisticsFile file;
            using (var stream = new MemoryStream(json, false)) file = (PlayerStatisticsFile)serializer.ReadObject(stream);
            if (file == null || file.Stats == null || file.Stats.Any(pair => pair.Value == null))
                throw new InvalidDataException(AppLanguage.Text("Unsupported statistics format.", "Format de statistiques non pris en charge."));
            return file;
        }

        internal static string FormatStatistics(byte[] json)
        {
            var output = new StringBuilder();
            foreach (var category in ParseStatistics(json).Stats.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
            {
                output.AppendLine("[" + category.Key + "]");
                foreach (var stat in category.Value.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
                    output.AppendLine(stat.Key + ": " + stat.Value.ToString("N0", CultureInfo.CurrentCulture));
            }
            return output.ToString();
        }

        private static List<AdvancementItem> ParseAdvancements(byte[] json)
        {
            XDocument document;
            using (var reader = JsonReaderWriterFactory.CreateJsonReader(json, XmlDictionaryReaderQuotas.Max)) document = XDocument.Load(reader);
            if (document.Root == null || (string)document.Root.Attribute("type") != "object") throw new InvalidDataException(AppLanguage.Text("Unsupported advancements format.", "Format de progrès non pris en charge."));
            var result = new List<AdvancementItem>();
            foreach (XElement element in document.Root.Elements())
            {
                string id = (string)element.Attribute("item") ?? element.Name.LocalName;
                if (id == "DataVersion") continue;
                if ((string)element.Attribute("type") != "object") throw new InvalidDataException(AppLanguage.Text("Invalid advancement entry.", "Entrée de progrès invalide."));
                XElement done = element.Elements().FirstOrDefault(e => e.Name.LocalName == "done");
                if (done == null || !bool.TryParse(done.Value, out bool completed)) throw new InvalidDataException(AppLanguage.Text("Invalid advancement status.", "État de progrès invalide."));
                var item = new AdvancementItem { Id = id, Done = completed };
                XElement criteria = element.Elements().FirstOrDefault(e => e.Name.LocalName == "criteria");
                if (criteria != null)
                {
                    if ((string)criteria.Attribute("type") != "object") throw new InvalidDataException(AppLanguage.Text("Invalid advancement criteria.", "Critères de progrès invalides."));
                    foreach (XElement criterion in criteria.Elements()) item.Criteria.Add(new KeyValuePair<string, string>((string)criterion.Attribute("item") ?? criterion.Name.LocalName, criterion.Value));
                }
                result.Add(item);
            }
            return result;
        }

        private void ShowInventory(PlayerDataDetails data, string message)
        {
            lastInventoryData = data;
            selectedInventoryItem = null;
            inventoryDetails.Text = AppLanguage.Text("Select an item to see its identifier and technical details. These are last saved values, not necessarily live.", "Sélectionnez un objet pour voir son identifiant et ses détails techniques. Il s’agit des dernières données enregistrées, pas nécessairement en temps réel.");
            if (data == null)
            {
                inventory.ShowMessage(message ?? AppLanguage.Text("Inventory unavailable.", "Inventaire indisponible."));
                return;
            }
            inventory.Fill(data.Items, data.Warnings, InventoryColumnName);
        }

        // Nom affiché dans la colonne « Objet » : le mod d'origine a sa propre colonne.
        private static string InventoryColumnName(string id)
        {
            string name = InventoryItemName(id);
            string suffix = " (" + ItemIcons.Source(id) + ")";
            return name.EndsWith(suffix, StringComparison.Ordinal) ? name.Substring(0, name.Length - suffix.Length) : name;
        }

        private void ShowInventoryDetails(PlayerInventoryItem item)
        {
            if (item == null)
            {
                inventoryDetails.Text = AppLanguage.Text("Select an item for details.", "Sélectionnez un objet pour afficher ses détails.");
                return;
            }
            inventoryDetails.Text = InventoryItemName(item.Id) + Environment.NewLine
                + AppLanguage.Text("Location: ", "Emplacement : ") + item.Slot + Environment.NewLine
                + AppLanguage.Text("Quantity: ", "Quantité : ") + item.Quantity + Environment.NewLine
                + AppLanguage.Text("Identifier: ", "Identifiant : ") + item.Id + Environment.NewLine + Environment.NewLine
                + (string.IsNullOrEmpty(item.Details) ? AppLanguage.Text("No additional saved data.", "Aucune donnée supplémentaire enregistrée.")
                    : AppLanguage.Text("Additional data (Minecraft/mod identifiers):", "Données supplémentaires (identifiants Minecraft/mods) :") + Environment.NewLine + item.Details);
        }

        private static string InventoryItemName(string id)
        {
            switch (id)
            {
                case "minecraft:diamond": return AppLanguage.Text("Diamond", "Diamant");
                case "minecraft:iron_ingot": return AppLanguage.Text("Iron ingot", "Lingot de fer");
                case "minecraft:gold_ingot": return AppLanguage.Text("Gold ingot", "Lingot d’or");
                case "minecraft:netherite_ingot": return AppLanguage.Text("Netherite ingot", "Lingot de netherite");
                case "minecraft:emerald": return AppLanguage.Text("Emerald", "Émeraude");
                case "minecraft:shulker_box": return AppLanguage.Text("Shulker box", "Boîte de Shulker");
                default: return ReadableId(id);
            }
        }

        private static string ReadableId(string id)
        {
            int colon = id.IndexOf(':');
            string source = colon >= 0 ? id.Substring(0, colon) : string.Empty;
            string name = (colon >= 0 ? id.Substring(colon + 1) : id).Replace('_', ' ').Replace("/", " › ");
            if (name.Length > 0) name = char.ToUpper(name[0], CultureInfo.CurrentCulture) + name.Substring(1);
            return source.Length == 0 || source == "minecraft" ? name : name + " (" + source + ")";
        }

        private static string StatisticCategory(string category)
        {
            switch (category)
            {
                case "minecraft:custom": return AppLanguage.Text("General", "Général");
                case "minecraft:mined": return AppLanguage.Text("Blocks mined", "Blocs minés");
                case "minecraft:crafted": return AppLanguage.Text("Items crafted", "Objets fabriqués");
                case "minecraft:used": return AppLanguage.Text("Items used", "Objets utilisés");
                case "minecraft:broken": return AppLanguage.Text("Items broken", "Objets cassés");
                case "minecraft:picked_up": return AppLanguage.Text("Items picked up", "Objets ramassés");
                case "minecraft:dropped": return AppLanguage.Text("Items dropped", "Objets jetés");
                case "minecraft:killed": return AppLanguage.Text("Creatures defeated", "Créatures vaincues");
                case "minecraft:killed_by": return AppLanguage.Text("Killed by", "Tué par");
                default: return ReadableId(category);
            }
        }

        private static string StatisticName(string id)
        {
            switch (id)
            {
                case "minecraft:play_time": return AppLanguage.Text("Play time", "Temps de jeu");
                case "minecraft:total_world_time": return AppLanguage.Text("Total world time", "Temps total dans le monde");
                case "minecraft:deaths": return AppLanguage.Text("Deaths", "Morts");
                case "minecraft:player_kills": return AppLanguage.Text("Players defeated", "Joueurs vaincus");
                case "minecraft:mob_kills": return AppLanguage.Text("Creatures defeated", "Créatures vaincues");
                case "minecraft:jump": return AppLanguage.Text("Jumps", "Sauts");
                case "minecraft:walk_one_cm": return AppLanguage.Text("Distance walked", "Distance parcourue à pied");
                case "minecraft:walk_on_water_one_cm": return AppLanguage.Text("Distance walked on water", "Distance parcourue sur l’eau");
                case "minecraft:walk_under_water_one_cm": return AppLanguage.Text("Distance walked underwater", "Distance parcourue sous l’eau");
                case "minecraft:sprint_one_cm": return AppLanguage.Text("Distance sprinted", "Distance parcourue en sprint");
                case "minecraft:swim_one_cm": return AppLanguage.Text("Distance swum", "Distance parcourue à la nage");
                case "minecraft:fly_one_cm": return AppLanguage.Text("Distance flown", "Distance parcourue en vol");
                case "minecraft:traded_with_villager": return AppLanguage.Text("Villager trades", "Échanges avec les villageois");
                case "minecraft:trigger_trapped_chest": return AppLanguage.Text("Trapped chests opened", "Coffres piégés ouverts");
                case "minecraft:tune_noteblock": return AppLanguage.Text("Note blocks tuned", "Blocs musicaux accordés");
                case "minecraft:use_cauldron": return AppLanguage.Text("Cauldron uses", "Utilisations d’un chaudron");
                default: return ReadableId(id);
            }
        }

        private static string StatisticValue(string category, string id, long value)
        {
            string raw = value.ToString("N0", CultureInfo.CurrentCulture);
            if (category == "minecraft:custom" && (id == "minecraft:play_time" || id == "minecraft:total_world_time") && value >= 0 && value / 20d < TimeSpan.MaxValue.TotalSeconds)
                return TimeSpan.FromSeconds(value / 20d).ToString(@"d\.hh\:mm\:ss", CultureInfo.InvariantCulture) + AppLanguage.Text(" (days.hours:minutes:seconds; 20 ticks/s)", " (jours.heures:minutes:secondes ; 20 ticks/s)");
            if (category == "minecraft:custom" && id.StartsWith("minecraft:", StringComparison.Ordinal) && id.EndsWith("_one_cm", StringComparison.Ordinal))
                return (value / 100d).ToString("N2", CultureInfo.CurrentCulture) + " m";
            return raw;
        }

        private void ShowStatistics(List<InfoGroup> groups, string message)
        {
            if (groups == null) { statistics.ShowMessage(message ?? AppLanguage.Text("No statistics.", "Aucune statistique.")); return; }
            statistics.Fill(groups, AppLanguage.Text("No statistics saved.", "Aucune statistique enregistrée."));
        }

        // Calculé sur un thread d'arrière-plan avec la lecture : ne touche à aucun contrôle.
        private static List<InfoGroup> BuildStatistics(PlayerStatisticsFile file)
        {
            var groups = new List<InfoGroup>();
            // Général en premier, puis les catégories par ordre alphabétique.
            foreach (var category in file.Stats.OrderBy(pair => pair.Key == "minecraft:custom" ? 0 : 1).ThenBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
            {
                bool hasItems = category.Key == "minecraft:mined" || category.Key == "minecraft:crafted" || category.Key == "minecraft:used" || category.Key == "minecraft:broken" || category.Key == "minecraft:picked_up" || category.Key == "minecraft:dropped";
                var group = new InfoGroup { Title = StatisticCategory(category.Key) + " (" + category.Value.Count + ")", Expanded = category.Key == "minecraft:custom" };
                IEnumerable<KeyValuePair<string, long>> stats = category.Key == "minecraft:custom"
                    ? category.Value.OrderBy(pair => StatisticName(pair.Key), StringComparer.CurrentCultureIgnoreCase)
                    : category.Value.OrderByDescending(pair => pair.Value).ThenBy(pair => StatisticName(pair.Key), StringComparer.CurrentCultureIgnoreCase);
                foreach (var stat in stats)
                {
                    group.Rows.Add(new InfoRow
                    {
                        Name = ShortName(stat.Key),
                        Value = StatisticValue(category.Key, stat.Key, stat.Value),
                        Detail = ItemIcons.Source(stat.Key),
                        ToolTip = stat.Key + " : " + stat.Value.ToString(CultureInfo.InvariantCulture),
                        IconId = hasItems ? stat.Key : null
                    });
                }
                groups.Add(group);
            }
            return groups;
        }

        // Le mod d'origine a sa propre colonne : on retire le suffixe « (mod) » de ReadableId/StatisticName.
        private static string ShortName(string id)
        {
            string name = StatisticName(id);
            string source = ItemIcons.Source(id);
            string suffix = " (" + source + ")";
            return source != "minecraft" && name.EndsWith(suffix, StringComparison.Ordinal) ? name.Substring(0, name.Length - suffix.Length) : name;
        }

        private void ShowAdvancements(List<InfoGroup> groups, string message)
        {
            if (groups == null) { advancements.ShowMessage(message ?? AppLanguage.Text("No advancements.", "Aucun progrès.")); return; }
            advancements.Fill(groups, AppLanguage.Text("No advancements saved.", "Aucun progrès enregistré."));
        }

        private static List<InfoGroup> BuildAdvancements(List<AdvancementItem> items)
        {
            var groups = new List<InfoGroup>();
            var green = System.Drawing.Color.FromArgb(30, 130, 70);
            var grey = System.Drawing.Color.FromArgb(110, 118, 130);
            // Progrès classés par onglet (story, nether, end...), recettes à la fin et repliées.
            foreach (var bucket in items.GroupBy(AdvancementGroupKey).OrderBy(g => g.Key.EndsWith("recipes", StringComparison.Ordinal) ? 1 : 0).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
            {
                bool recipes = bucket.Key.EndsWith("recipes", StringComparison.Ordinal);
                int done = bucket.Count(item => item.Done);
                string title = recipes ? AppLanguage.Text("Recipes", "Recettes") : ReadableId(bucket.Key);
                var group = new InfoGroup { Title = title + " (" + done + "/" + bucket.Count() + " " + AppLanguage.Text("completed", "terminés") + ")", Expanded = !recipes };
                foreach (AdvancementItem item in bucket.OrderByDescending(item => item.Done).ThenBy(item => item.Id, StringComparer.OrdinalIgnoreCase))
                {
                    int slash = item.Id.IndexOf('/');
                    string display = ReadableId(slash >= 0 ? item.Id.Substring(0, item.Id.IndexOf(':') + 1) + item.Id.Substring(slash + 1) : item.Id);
                    group.Rows.Add(new InfoRow
                    {
                        Name = display,
                        Value = item.Done ? AppLanguage.Text("Completed", "Terminé") : AppLanguage.Text("In progress", "En cours"),
                        ValueColor = item.Done ? green : grey,
                        Done = item.Done,
                        Detail = item.Criteria.Count == 0 ? string.Empty : item.Criteria.Count + " " + (item.Criteria.Count == 1 ? AppLanguage.Text("criterion met", "critère validé") : AppLanguage.Text("criteria met", "critères validés")),
                        ToolTip = item.Id + (item.Criteria.Count == 0 ? string.Empty : Environment.NewLine + string.Join(Environment.NewLine, item.Criteria.Select(c => ReadableId(c.Key) + " : " + c.Value)))
                    });
                }
                groups.Add(group);
            }
            return groups;
        }

        // "minecraft:story/root" -> "minecraft:story" ; "minecraft:recipes/x/y" -> "minecraft:recipes".
        private static string AdvancementGroupKey(AdvancementItem item)
        {
            int slash = item.Id.IndexOf('/');
            return slash >= 0 ? item.Id.Substring(0, slash) : item.Id;
        }
    }
}
