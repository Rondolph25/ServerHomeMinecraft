namespace ProjetInfo
{
    partial class Form_page_accueil
    {
        // Required designer variable.
        private System.ComponentModel.IContainer components = null;

        // Clean up any resources being used.
        // disposing is true if managed resources should be disposed; otherwise, false.
        protected override void Dispose(bool disposing)
        {
            if (disposing && (components != null))
            {
                components.Dispose();
            }
            base.Dispose(disposing);
        }

        #region Windows Form Designer generated code

        // Required method for Designer support - do not modify the contents of this method with the code editor.
        private void InitializeComponent()
        {
            this.components = new System.ComponentModel.Container();
            this.lbl_nom = new System.Windows.Forms.Label();
            this.lbl_player = new System.Windows.Forms.Label();
            this.lbl_connected_players = new System.Windows.Forms.Label();
            this.lst_connected_players = new System.Windows.Forms.ListBox();
            this.lbl_offline_players = new System.Windows.Forms.Label();
            this.lst_offline_players = new System.Windows.Forms.ListBox();
            this.lbl_monitor_title = new System.Windows.Forms.Label();
            this.lbl_memory_usage = new System.Windows.Forms.Label();
            this.prg_memory_usage = new System.Windows.Forms.ProgressBar();
            this.lbl_cpu_title = new System.Windows.Forms.Label();
            this.flp_cpu_cores = new System.Windows.Forms.FlowLayoutPanel();
            this.lbl_monitor_status = new System.Windows.Forms.Label();
            this.btn_selection_retour = new System.Windows.Forms.Button();
            this.btn_start = new System.Windows.Forms.Button();
            this.btn_stop = new System.Windows.Forms.Button();
            this.btn_redemarrage = new System.Windows.Forms.Button();
            this.btn_kill = new System.Windows.Forms.Button();
            this.btn_server_console = new System.Windows.Forms.Button();
            this.btn_download_logs = new System.Windows.Forms.Button();
            this.btn_server_settings = new System.Windows.Forms.Button();
            this.btn_update_modpack = new System.Windows.Forms.Button();
            this.btn_plugins = new System.Windows.Forms.Button();
            this.tmr_console = new System.Windows.Forms.Timer(this.components);
            this.SuspendLayout();
            // 
            // lbl_nom
            // 
            this.lbl_nom.AutoSize = true;
            this.lbl_nom.BackColor = System.Drawing.Color.Transparent;
            this.lbl_nom.Font = new System.Drawing.Font("Microsoft Sans Serif", 12.8F);
            this.lbl_nom.Location = new System.Drawing.Point(324, 18);
            this.lbl_nom.Margin = new System.Windows.Forms.Padding(2, 0, 2, 0);
            this.lbl_nom.Name = "lbl_nom";
            this.lbl_nom.Size = new System.Drawing.Size(112, 22);
            this.lbl_nom.TabIndex = 3;
            this.lbl_nom.Text = AppLanguage.Text("Server name", "Nom du serveur");
            // 
            // lbl_player
            // 
            this.lbl_player.AutoSize = true;
            this.lbl_player.Font = new System.Drawing.Font("Microsoft Sans Serif", 12.8F);
            this.lbl_player.Location = new System.Drawing.Point(18, 88);
            this.lbl_player.Margin = new System.Windows.Forms.Padding(2, 0, 2, 0);
            this.lbl_player.Name = "lbl_player";
            this.lbl_player.Size = new System.Drawing.Size(70, 22);
            this.lbl_player.TabIndex = 4;
            this.lbl_player.Text = AppLanguage.Text("Players", "Joueurs");
            // 
            // lbl_connected_players
            // 
            this.lbl_connected_players.AutoSize = true;
            this.lbl_connected_players.Location = new System.Drawing.Point(18, 123);
            this.lbl_connected_players.Name = "lbl_connected_players";
            this.lbl_connected_players.Size = new System.Drawing.Size(59, 13);
            this.lbl_connected_players.TabIndex = 11;
            this.lbl_connected_players.Text = AppLanguage.Text("Connected (deaths)", "Connectés (morts)");
            // 
            // lst_connected_players
            // 
            this.lst_connected_players.FormattingEnabled = true;
            this.lst_connected_players.Location = new System.Drawing.Point(18, 143);
            this.lst_connected_players.Name = "lst_connected_players";
            this.lst_connected_players.Size = new System.Drawing.Size(145, 251);
            this.lst_connected_players.TabIndex = 12;
            // 
            // lbl_offline_players
            // 
            this.lbl_offline_players.AutoSize = true;
            this.lbl_offline_players.Location = new System.Drawing.Point(175, 123);
            this.lbl_offline_players.Name = "lbl_offline_players";
            this.lbl_offline_players.Size = new System.Drawing.Size(37, 13);
            this.lbl_offline_players.TabIndex = 13;
            this.lbl_offline_players.Text = AppLanguage.Text("Offline (deaths)", "Hors ligne (morts)");
            // 
            // lst_offline_players
            // 
            this.lst_offline_players.FormattingEnabled = true;
            this.lst_offline_players.Location = new System.Drawing.Point(175, 143);
            this.lst_offline_players.Name = "lst_offline_players";
            this.lst_offline_players.Size = new System.Drawing.Size(145, 251);
            this.lst_offline_players.TabIndex = 14;
            // 
            // lbl_monitor_title
            // 
            this.lbl_monitor_title.AutoSize = true;
            this.lbl_monitor_title.Font = new System.Drawing.Font("Microsoft Sans Serif", 12F);
            this.lbl_monitor_title.Location = new System.Drawing.Point(324, 151);
            this.lbl_monitor_title.Name = "lbl_monitor_title";
            this.lbl_monitor_title.Size = new System.Drawing.Size(110, 20);
            this.lbl_monitor_title.TabIndex = 15;
            this.lbl_monitor_title.Text = AppLanguage.Text("System usage", "Utilisation système");
            // 
            // lbl_memory_usage
            // 
            this.lbl_memory_usage.AutoSize = true;
            this.lbl_memory_usage.Location = new System.Drawing.Point(324, 181);
            this.lbl_memory_usage.Name = "lbl_memory_usage";
            this.lbl_memory_usage.Size = new System.Drawing.Size(92, 13);
            this.lbl_memory_usage.TabIndex = 16;
            this.lbl_memory_usage.Text = AppLanguage.Text("Memory: waiting...", "Mémoire : en attente...");
            // 
            // prg_memory_usage
            // 
            this.prg_memory_usage.Location = new System.Drawing.Point(324, 201);
            this.prg_memory_usage.Name = "prg_memory_usage";
            this.prg_memory_usage.Size = new System.Drawing.Size(400, 18);
            this.prg_memory_usage.TabIndex = 17;
            // 
            // lbl_cpu_title
            // 
            this.lbl_cpu_title.AutoSize = true;
            this.lbl_cpu_title.Location = new System.Drawing.Point(324, 230);
            this.lbl_cpu_title.Name = "lbl_cpu_title";
            this.lbl_cpu_title.Size = new System.Drawing.Size(71, 13);
            this.lbl_cpu_title.TabIndex = 18;
            this.lbl_cpu_title.Text = AppLanguage.Text("CPU per core", "CPU par cœur");
            // 
            // flp_cpu_cores
            // 
            this.flp_cpu_cores.AutoScroll = true;
            this.flp_cpu_cores.FlowDirection = System.Windows.Forms.FlowDirection.TopDown;
            this.flp_cpu_cores.Location = new System.Drawing.Point(324, 249);
            this.flp_cpu_cores.Name = "flp_cpu_cores";
            this.flp_cpu_cores.Size = new System.Drawing.Size(400, 145);
            this.flp_cpu_cores.TabIndex = 19;
            this.flp_cpu_cores.WrapContents = false;
            // 
            // lbl_monitor_status
            // 
            this.lbl_monitor_status.AutoEllipsis = true;
            this.lbl_monitor_status.Location = new System.Drawing.Point(324, 399);
            this.lbl_monitor_status.Name = "lbl_monitor_status";
            this.lbl_monitor_status.Size = new System.Drawing.Size(400, 13);
            this.lbl_monitor_status.TabIndex = 20;
            this.lbl_monitor_status.Text = AppLanguage.Text("Connecting to server metrics...", "Connexion aux métriques du serveur...");
            // 
            // btn_selection_retour
            // 
            this.btn_selection_retour.BackColor = System.Drawing.Color.Red;
            this.btn_selection_retour.Font = new System.Drawing.Font("Microsoft Sans Serif", 12.8F);
            this.btn_selection_retour.Location = new System.Drawing.Point(9, 10);
            this.btn_selection_retour.Margin = new System.Windows.Forms.Padding(2);
            this.btn_selection_retour.Name = "btn_selection_retour";
            this.btn_selection_retour.Size = new System.Drawing.Size(74, 37);
            this.btn_selection_retour.TabIndex = 5;
            this.btn_selection_retour.Text = AppLanguage.Text("Back", "Retour");
            this.btn_selection_retour.UseVisualStyleBackColor = false;
            this.btn_selection_retour.Click += new System.EventHandler(this.Btn_selection_retour_Click);
            // 
            // btn_start
            // 
            this.btn_start.BackColor = System.Drawing.Color.Lime;
            this.btn_start.Font = new System.Drawing.Font("Microsoft Sans Serif", 8.8F);
            this.btn_start.Location = new System.Drawing.Point(324, 55);
            this.btn_start.Margin = new System.Windows.Forms.Padding(2);
            this.btn_start.Name = "btn_start";
            this.btn_start.Size = new System.Drawing.Size(63, 27);
            this.btn_start.TabIndex = 6;
            this.btn_start.Text = AppLanguage.Text("Start", "Démarrer");
            this.btn_start.UseVisualStyleBackColor = false;
            this.btn_start.Click += new System.EventHandler(this.Btn_start_Click);
            // 
            // btn_stop
            // 
            this.btn_stop.BackColor = System.Drawing.Color.FromArgb(((int)(((byte)(192)))), ((int)(((byte)(0)))), ((int)(((byte)(0)))));
            this.btn_stop.Font = new System.Drawing.Font("Microsoft Sans Serif", 8.8F);
            this.btn_stop.Location = new System.Drawing.Point(485, 55);
            this.btn_stop.Margin = new System.Windows.Forms.Padding(2);
            this.btn_stop.Name = "btn_stop";
            this.btn_stop.Size = new System.Drawing.Size(73, 27);
            this.btn_stop.TabIndex = 7;
            this.btn_stop.Text = AppLanguage.Text("Stop", "Arrêter");
            this.btn_stop.UseVisualStyleBackColor = false;
            this.btn_stop.Click += new System.EventHandler(this.Btn_stop_Click);
            // 
            // btn_redemarrage
            // 
            this.btn_redemarrage.BackColor = System.Drawing.Color.Fuchsia;
            this.btn_redemarrage.Font = new System.Drawing.Font("Microsoft Sans Serif", 8.8F);
            this.btn_redemarrage.Location = new System.Drawing.Point(397, 55);
            this.btn_redemarrage.Margin = new System.Windows.Forms.Padding(2);
            this.btn_redemarrage.Name = "btn_redemarrage";
            this.btn_redemarrage.Size = new System.Drawing.Size(86, 27);
            this.btn_redemarrage.TabIndex = 8;
            this.btn_redemarrage.Text = AppLanguage.Text("Restart", "Redémarrer");
            this.btn_redemarrage.UseVisualStyleBackColor = false;
            this.btn_redemarrage.Click += new System.EventHandler(this.Btn_redemarrage_Click);
            // 
            // btn_kill
            // 
            this.btn_kill.BackColor = System.Drawing.Color.Red;
            this.btn_kill.Font = new System.Drawing.Font("Microsoft Sans Serif", 8.8F);
            this.btn_kill.Location = new System.Drawing.Point(397, 88);
            this.btn_kill.Margin = new System.Windows.Forms.Padding(2);
            this.btn_kill.Name = "btn_kill";
            this.btn_kill.Size = new System.Drawing.Size(96, 27);
            this.btn_kill.TabIndex = 10;
            this.btn_kill.Text = AppLanguage.Text("Force Stop", "Arrêt forcé");
            this.btn_kill.UseVisualStyleBackColor = false;
            this.btn_kill.Click += new System.EventHandler(this.btn_kill_Click);
            //
            // btn_server_console
            //
            this.btn_server_console.Location = new System.Drawing.Point(510, 88);
            this.btn_server_console.Name = "btn_server_console";
            this.btn_server_console.Size = new System.Drawing.Size(130, 27);
            this.btn_server_console.TabIndex = 11;
            this.btn_server_console.Text = AppLanguage.Text("Server console", "Console du serveur");
            this.btn_server_console.UseVisualStyleBackColor = true;
            // 
            // btn_download_logs
            // 
            this.btn_download_logs.Location = new System.Drawing.Point(754, 100);
            this.btn_download_logs.Name = "btn_download_logs";
            this.btn_download_logs.Size = new System.Drawing.Size(145, 32);
            this.btn_download_logs.TabIndex = 22;
            this.btn_download_logs.Text = AppLanguage.Text("Download logs", "Télécharger les journaux");
            this.btn_download_logs.UseVisualStyleBackColor = true;
            this.btn_download_logs.Click += new System.EventHandler(this.Btn_download_logs_Click);
            // 
            // btn_server_settings
            // 
            this.btn_server_settings.Location = new System.Drawing.Point(754, 56);
            this.btn_server_settings.Name = "btn_server_settings";
            this.btn_server_settings.Size = new System.Drawing.Size(145, 32);
            this.btn_server_settings.TabIndex = 23;
            this.btn_server_settings.Text = AppLanguage.Text("Settings", "Paramètres");
            this.btn_server_settings.UseVisualStyleBackColor = true;
            this.btn_server_settings.Click += new System.EventHandler(this.Btn_server_settings_Click);
            // 
            // btn_update_modpack
            // 
            this.btn_update_modpack.Location = new System.Drawing.Point(754, 188);
            this.btn_update_modpack.Name = "btn_update_modpack";
            this.btn_update_modpack.Size = new System.Drawing.Size(145, 32);
            this.btn_update_modpack.TabIndex = 24;
            this.btn_update_modpack.Text = AppLanguage.Text("Update server", "Mettre à jour le serveur");
            this.btn_update_modpack.UseVisualStyleBackColor = true;
            this.btn_update_modpack.Click += new System.EventHandler(this.Btn_update_modpack_Click);
            // 
            // btn_plugins
            // 
            this.btn_plugins.Location = new System.Drawing.Point(754, 144);
            this.btn_plugins.Name = "btn_plugins";
            this.btn_plugins.Size = new System.Drawing.Size(145, 32);
            this.btn_plugins.TabIndex = 25;
            this.btn_plugins.Text = "Plugins";
            this.btn_plugins.UseVisualStyleBackColor = true;
            this.btn_plugins.Click += new System.EventHandler(this.Btn_plugins_Click);
            // 
            // Form_page_accueil
            // 
            this.AutoScaleDimensions = new System.Drawing.SizeF(6F, 13F);
            this.AutoScaleMode = System.Windows.Forms.AutoScaleMode.Font;
            this.ClientSize = new System.Drawing.Size(920, 440);
            this.Controls.Add(this.btn_plugins);
            this.Controls.Add(this.btn_kill);
            this.Controls.Add(this.btn_server_console);
            this.Controls.Add(this.btn_download_logs);
            this.Controls.Add(this.btn_server_settings);
            this.Controls.Add(this.btn_update_modpack);
            this.Controls.Add(this.lbl_monitor_status);
            this.Controls.Add(this.flp_cpu_cores);
            this.Controls.Add(this.lbl_cpu_title);
            this.Controls.Add(this.prg_memory_usage);
            this.Controls.Add(this.lbl_memory_usage);
            this.Controls.Add(this.lbl_monitor_title);
            this.Controls.Add(this.lst_offline_players);
            this.Controls.Add(this.lbl_offline_players);
            this.Controls.Add(this.lst_connected_players);
            this.Controls.Add(this.lbl_connected_players);
            this.Controls.Add(this.btn_redemarrage);
            this.Controls.Add(this.btn_stop);
            this.Controls.Add(this.btn_start);
            this.Controls.Add(this.btn_selection_retour);
            this.Controls.Add(this.lbl_player);
            this.Controls.Add(this.lbl_nom);
            this.FormBorderStyle = System.Windows.Forms.FormBorderStyle.FixedSingle;
            this.Margin = new System.Windows.Forms.Padding(2);
            this.MaximizeBox = false;
            this.Name = "Form_page_accueil";
            this.ShowIcon = false;
            this.Text = AppLanguage.Text("Server Control Panel", "Panneau de contrôle du serveur");
            this.Load += new System.EventHandler(this.Form_page_accueil_Load);
            this.ResumeLayout(false);
            this.PerformLayout();

        }

        #endregion

        private System.Windows.Forms.Label lbl_nom;
        private System.Windows.Forms.Label lbl_player;
        private System.Windows.Forms.Label lbl_connected_players;
        private System.Windows.Forms.ListBox lst_connected_players;
        private System.Windows.Forms.Label lbl_offline_players;
        private System.Windows.Forms.ListBox lst_offline_players;
        private System.Windows.Forms.Label lbl_monitor_title;
        private System.Windows.Forms.Label lbl_memory_usage;
        private System.Windows.Forms.ProgressBar prg_memory_usage;
        private System.Windows.Forms.Label lbl_cpu_title;
        private System.Windows.Forms.FlowLayoutPanel flp_cpu_cores;
        private System.Windows.Forms.Label lbl_monitor_status;
        private System.Windows.Forms.Button btn_selection_retour;
        private System.Windows.Forms.Button btn_start;
        private System.Windows.Forms.Button btn_stop;
        private System.Windows.Forms.Button btn_redemarrage;
        private System.Windows.Forms.Button btn_kill;
        private System.Windows.Forms.Button btn_server_console;
        private System.Windows.Forms.Button btn_download_logs;
        private System.Windows.Forms.Button btn_server_settings;
        private System.Windows.Forms.Button btn_update_modpack;
        private System.Windows.Forms.Button btn_plugins;
        private System.Windows.Forms.Timer tmr_console;
    }
}