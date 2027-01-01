namespace ProjetInfo
{
    partial class Form_choix_versions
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
            this.btn_retour = new System.Windows.Forms.Button();
            this.cmb_box = new System.Windows.Forms.ComboBox();
            this.btn_ok = new System.Windows.Forms.Button();
            this.rtb_cmd = new System.Windows.Forms.RichTextBox();
            this.lbl_serveur = new System.Windows.Forms.Label();
            this.txtb_url = new System.Windows.Forms.TextBox();
            this.btn_url = new System.Windows.Forms.Button();
            this.lbl_url = new System.Windows.Forms.Label();
            this.lbl_version = new System.Windows.Forms.Label();
            this.chkbox_map = new System.Windows.Forms.CheckBox();
            this.btn_versionsMap = new System.Windows.Forms.Button();
            this.chkBox_modpack = new System.Windows.Forms.CheckBox();
            this.lbl_information = new System.Windows.Forms.Label();
            this.lbl_transferProgress = new System.Windows.Forms.Label();
            this.progressBar_transfer = new System.Windows.Forms.ProgressBar();
            this.lbl_modpackSearchInstruction = new System.Windows.Forms.Label();
            this.txt_modrinthSearch = new System.Windows.Forms.TextBox();
            this.btn_searchModpacks = new System.Windows.Forms.Button();
            this.lst_modpacks = new System.Windows.Forms.ListBox();
            this.lbl_modpackSelection = new System.Windows.Forms.Label();
            this.cmb_modpackVersions = new System.Windows.Forms.ComboBox();
            this.btn_downloadModpack = new System.Windows.Forms.Button();
            this.btn_browseFolder = new System.Windows.Forms.Button();
            this.cmb_modpackPlatform = new System.Windows.Forms.ComboBox();
            this.lbl_curseForgeApiKeyStatus = new System.Windows.Forms.Label();
            this.btn_manageCurseForgeApiKey = new System.Windows.Forms.Button();
            this.SuspendLayout();
            // 
            // btn_retour
            // 
            this.btn_retour.BackColor = System.Drawing.Color.Red;
            this.btn_retour.Font = new System.Drawing.Font("Microsoft Sans Serif", 12.8F);
            this.btn_retour.Location = new System.Drawing.Point(16, 14);
            this.btn_retour.Margin = new System.Windows.Forms.Padding(2);
            this.btn_retour.Name = "btn_retour";
            this.btn_retour.Size = new System.Drawing.Size(82, 36);
            this.btn_retour.TabIndex = 9;
            this.btn_retour.Text = ProjetInfo.AppLanguage.Text("Back", "Retour");
            this.btn_retour.UseVisualStyleBackColor = false;
            this.btn_retour.Click += new System.EventHandler(this.Btn_retour_Click);
            // 
            // cmb_box
            // 
            this.cmb_box.DropDownStyle = System.Windows.Forms.ComboBoxStyle.DropDownList;
            this.cmb_box.FormattingEnabled = true;
            this.cmb_box.Location = new System.Drawing.Point(32, 140);
            this.cmb_box.Margin = new System.Windows.Forms.Padding(2);
            this.cmb_box.Name = "cmb_box";
            this.cmb_box.Size = new System.Drawing.Size(180, 21);
            this.cmb_box.TabIndex = 10;
            this.cmb_box.SelectedIndexChanged += new System.EventHandler(this.cmb_box_SelectedIndexChanged);
            // 
            // btn_ok
            // 
            this.btn_ok.Font = new System.Drawing.Font("Microsoft Sans Serif", 10.1F);
            this.btn_ok.Location = new System.Drawing.Point(32, 184);
            this.btn_ok.Margin = new System.Windows.Forms.Padding(2);
            this.btn_ok.Name = "btn_ok";
            this.btn_ok.Size = new System.Drawing.Size(142, 34);
            this.btn_ok.TabIndex = 11;
            this.btn_ok.Text = ProjetInfo.AppLanguage.Text("Install", "Installer");
            this.btn_ok.UseVisualStyleBackColor = true;
            this.btn_ok.Click += new System.EventHandler(this.btn_ok_Click);
            // 
            // rtb_cmd
            // 
            this.rtb_cmd.Location = new System.Drawing.Point(32, 572);
            this.rtb_cmd.Margin = new System.Windows.Forms.Padding(2);
            this.rtb_cmd.Name = "rtb_cmd";
            this.rtb_cmd.ReadOnly = true;
            this.rtb_cmd.Size = new System.Drawing.Size(710, 82);
            this.rtb_cmd.TabIndex = 12;
            this.rtb_cmd.Text = "";
            // 
            // lbl_serveur
            // 
            this.lbl_serveur.Anchor = ((System.Windows.Forms.AnchorStyles)((((System.Windows.Forms.AnchorStyles.Top | System.Windows.Forms.AnchorStyles.Bottom) 
            | System.Windows.Forms.AnchorStyles.Left) 
            | System.Windows.Forms.AnchorStyles.Right)));
            this.lbl_serveur.AutoSize = true;
            this.lbl_serveur.Font = new System.Drawing.Font("Microsoft Sans Serif", 9.8F);
            this.lbl_serveur.Location = new System.Drawing.Point(136, 23);
            this.lbl_serveur.Margin = new System.Windows.Forms.Padding(2, 0, 2, 0);
            this.lbl_serveur.Name = "lbl_serveur";
            this.lbl_serveur.Size = new System.Drawing.Size(89, 17);
            this.lbl_serveur.TabIndex = 13;
            this.lbl_serveur.Text = ProjetInfo.AppLanguage.Text("Server name", "Nom du serveur");
            // 
            // txtb_url
            // 
            this.txtb_url.Location = new System.Drawing.Point(32, 466);
            this.txtb_url.Name = "txtb_url";
            this.txtb_url.Size = new System.Drawing.Size(488, 20);
            this.txtb_url.TabIndex = 14;
            // 
            // btn_url
            // 
            this.btn_url.Font = new System.Drawing.Font("Microsoft Sans Serif", 10.1F);
            this.btn_url.Location = new System.Drawing.Point(642, 460);
            this.btn_url.Margin = new System.Windows.Forms.Padding(2);
            this.btn_url.Name = "btn_url";
            this.btn_url.Size = new System.Drawing.Size(100, 32);
            this.btn_url.TabIndex = 15;
            this.btn_url.Text = ProjetInfo.AppLanguage.Text("Upload", "Envoyer");
            this.btn_url.UseVisualStyleBackColor = true;
            this.btn_url.Visible = false;
            this.btn_url.Click += new System.EventHandler(this.btn_url_Click);
            // 
            // lbl_url
            // 
            this.lbl_url.Anchor = ((System.Windows.Forms.AnchorStyles)((((System.Windows.Forms.AnchorStyles.Top | System.Windows.Forms.AnchorStyles.Bottom) 
            | System.Windows.Forms.AnchorStyles.Left) 
            | System.Windows.Forms.AnchorStyles.Right)));
            this.lbl_url.AutoSize = true;
            this.lbl_url.Font = new System.Drawing.Font("Microsoft Sans Serif", 9.8F);
            this.lbl_url.Location = new System.Drawing.Point(32, 442);
            this.lbl_url.Margin = new System.Windows.Forms.Padding(2, 0, 2, 0);
            this.lbl_url.Name = "lbl_url";
            this.lbl_url.Size = new System.Drawing.Size(410, 17);
            this.lbl_url.TabIndex = 16;
            this.lbl_url.Text = ProjetInfo.AppLanguage.Text("Select a folder to upload", "Sélectionnez un dossier à envoyer");
            // 
            // lbl_version
            // 
            this.lbl_version.Anchor = ((System.Windows.Forms.AnchorStyles)((((System.Windows.Forms.AnchorStyles.Top | System.Windows.Forms.AnchorStyles.Bottom) 
            | System.Windows.Forms.AnchorStyles.Left) 
            | System.Windows.Forms.AnchorStyles.Right)));
            this.lbl_version.AutoSize = true;
            this.lbl_version.Font = new System.Drawing.Font("Microsoft Sans Serif", 9.8F);
            this.lbl_version.Location = new System.Drawing.Point(32, 113);
            this.lbl_version.Margin = new System.Windows.Forms.Padding(2, 0, 2, 0);
            this.lbl_version.Name = "lbl_version";
            this.lbl_version.Size = new System.Drawing.Size(100, 17);
            this.lbl_version.TabIndex = 18;
            this.lbl_version.Text = ProjetInfo.AppLanguage.Text("Server version", "Version du serveur");
            // 
            // chkbox_map
            // 
            this.chkbox_map.AutoSize = true;
            this.chkbox_map.Location = new System.Drawing.Point(365, 79);
            this.chkbox_map.Name = "chkbox_map";
            this.chkbox_map.Size = new System.Drawing.Size(88, 17);
            this.chkbox_map.TabIndex = 19;
            this.chkbox_map.Text = ProjetInfo.AppLanguage.Text("This is a map", "C’est une carte");
            this.chkbox_map.UseVisualStyleBackColor = true;
            this.chkbox_map.CheckedChanged += new System.EventHandler(this.chkbox_map_CheckedChanged);
            // 
            // btn_versionsMap
            // 
            this.btn_versionsMap.Font = new System.Drawing.Font("Microsoft Sans Serif", 10.1F);
            this.btn_versionsMap.Location = new System.Drawing.Point(32, 184);
            this.btn_versionsMap.Margin = new System.Windows.Forms.Padding(2);
            this.btn_versionsMap.Name = "btn_versionsMap";
            this.btn_versionsMap.Size = new System.Drawing.Size(142, 34);
            this.btn_versionsMap.TabIndex = 20;
            this.btn_versionsMap.Text = ProjetInfo.AppLanguage.Text("Install Map", "Installer la carte");
            this.btn_versionsMap.UseVisualStyleBackColor = true;
            this.btn_versionsMap.Visible = false;
            this.btn_versionsMap.Click += new System.EventHandler(this.btn_versionsMap_Click);
            // 
            // chkBox_modpack
            // 
            this.chkBox_modpack.AutoSize = true;
            this.chkBox_modpack.Location = new System.Drawing.Point(215, 79);
            this.chkBox_modpack.Name = "chkBox_modpack";
            this.chkBox_modpack.Size = new System.Drawing.Size(112, 17);
            this.chkBox_modpack.TabIndex = 22;
            this.chkBox_modpack.Text = ProjetInfo.AppLanguage.Text("This is a modpack", "C’est un modpack");
            this.chkBox_modpack.UseVisualStyleBackColor = true;
            this.chkBox_modpack.CheckedChanged += new System.EventHandler(this.chkBox_modpack_CheckedChanged);
            // 
            // lbl_information
            // 
            this.lbl_information.AutoSize = false;
            this.lbl_information.Location = new System.Drawing.Point(32, 500);
            this.lbl_information.Name = "lbl_information";
            this.lbl_information.Size = new System.Drawing.Size(710, 26);
            this.lbl_information.TabIndex = 23;
            this.lbl_information.Text = ProjetInfo.AppLanguage.Text("Choose a Minecraft version", "Choisissez une version de Minecraft");
            // 
            // lbl_transferProgress
            // 
            this.lbl_transferProgress.AutoEllipsis = true;
            this.lbl_transferProgress.AutoSize = true;
            this.lbl_transferProgress.Location = new System.Drawing.Point(32, 530);
            this.lbl_transferProgress.MaximumSize = new System.Drawing.Size(710, 0);
            this.lbl_transferProgress.Name = "lbl_transferProgress";
            this.lbl_transferProgress.Size = new System.Drawing.Size(710, 18);
            this.lbl_transferProgress.TabIndex = 24;
            this.lbl_transferProgress.Text = ProjetInfo.AppLanguage.Text("Waiting for upload", "En attente du transfert");
            // 
            // progressBar_transfer
            // 
            this.progressBar_transfer.Location = new System.Drawing.Point(32, 550);
            this.progressBar_transfer.Name = "progressBar_transfer";
            this.progressBar_transfer.Size = new System.Drawing.Size(710, 14);
            this.progressBar_transfer.TabIndex = 25;
            // 
            // lbl_modpackSearchInstruction
            // 
            this.lbl_modpackSearchInstruction.AutoSize = false;
            this.lbl_modpackSearchInstruction.Location = new System.Drawing.Point(195, 113);
            this.lbl_modpackSearchInstruction.Name = "lbl_modpackSearchInstruction";
            this.lbl_modpackSearchInstruction.Size = new System.Drawing.Size(380, 18);
            this.lbl_modpackSearchInstruction.TabIndex = 37;
            this.lbl_modpackSearchInstruction.Text = ProjetInfo.AppLanguage.Text("Type your modpack search here:", "Recherchez un modpack :");
            this.lbl_modpackSearchInstruction.Visible = false;
            // 
            // txt_modrinthSearch
            // 
            this.txt_modrinthSearch.Location = new System.Drawing.Point(195, 140);
            this.txt_modrinthSearch.Name = "txt_modrinthSearch";
            this.txt_modrinthSearch.Size = new System.Drawing.Size(380, 20);
            this.txt_modrinthSearch.TabIndex = 26;
            // 
            // btn_searchModpacks
            // 
            this.btn_searchModpacks.Location = new System.Drawing.Point(590, 136);
            this.btn_searchModpacks.Name = "btn_searchModpacks";
            this.btn_searchModpacks.Size = new System.Drawing.Size(152, 28);
            this.btn_searchModpacks.TabIndex = 27;
            this.btn_searchModpacks.Text = ProjetInfo.AppLanguage.Text("Search CurseForge", "Rechercher sur CurseForge");
            this.btn_searchModpacks.UseVisualStyleBackColor = true;
            this.btn_searchModpacks.Visible = false;
            this.btn_searchModpacks.Click += new System.EventHandler(this.btn_searchModpacks_Click);
            // 
            // lst_modpacks
            // 
            this.lst_modpacks.FormattingEnabled = true;
            this.lst_modpacks.IntegralHeight = false;
            this.lst_modpacks.Location = new System.Drawing.Point(32, 222);
            this.lst_modpacks.Name = "lst_modpacks";
            this.lst_modpacks.Size = new System.Drawing.Size(710, 105);
            this.lst_modpacks.TabIndex = 28;
            this.lst_modpacks.Visible = false;
            this.lst_modpacks.SelectedIndexChanged += new System.EventHandler(this.lst_modpacks_SelectedIndexChanged);
            // 
            // lbl_modpackSelection
            // 
            this.lbl_modpackSelection.AutoEllipsis = true;
            this.lbl_modpackSelection.Location = new System.Drawing.Point(32, 333);
            this.lbl_modpackSelection.Name = "lbl_modpackSelection";
            this.lbl_modpackSelection.Size = new System.Drawing.Size(710, 44);
            this.lbl_modpackSelection.TabIndex = 29;
            this.lbl_modpackSelection.Text = ProjetInfo.AppLanguage.Text("Search for a Modrinth modpack or select a server folder.", "Recherchez un modpack Modrinth ou sélectionnez un dossier serveur.");
            this.lbl_modpackSelection.Visible = false;
            // 
            // cmb_modpackVersions
            // 
            this.cmb_modpackVersions.DropDownStyle = System.Windows.Forms.ComboBoxStyle.DropDownList;
            this.cmb_modpackVersions.FormattingEnabled = true;
            this.cmb_modpackVersions.Location = new System.Drawing.Point(32, 386);
            this.cmb_modpackVersions.Name = "cmb_modpackVersions";
            this.cmb_modpackVersions.Size = new System.Drawing.Size(420, 21);
            this.cmb_modpackVersions.TabIndex = 30;
            this.cmb_modpackVersions.Visible = false;
            // 
            // btn_downloadModpack
            // 
            this.btn_downloadModpack.Location = new System.Drawing.Point(592, 381);
            this.btn_downloadModpack.Name = "btn_downloadModpack";
            this.btn_downloadModpack.Size = new System.Drawing.Size(150, 32);
            this.btn_downloadModpack.TabIndex = 31;
            this.btn_downloadModpack.Text = ProjetInfo.AppLanguage.Text("Install server", "Installer le serveur");
            this.btn_downloadModpack.UseVisualStyleBackColor = true;
            this.btn_downloadModpack.Visible = false;
            this.btn_downloadModpack.Click += new System.EventHandler(this.btn_downloadModpack_Click);
            // 
            // btn_browseFolder
            // 
            this.btn_browseFolder.Location = new System.Drawing.Point(530, 460);
            this.btn_browseFolder.Name = "btn_browseFolder";
            this.btn_browseFolder.Size = new System.Drawing.Size(102, 32);
            this.btn_browseFolder.TabIndex = 32;
            this.btn_browseFolder.Text = ProjetInfo.AppLanguage.Text("Browse...", "Parcourir...");
            this.btn_browseFolder.UseVisualStyleBackColor = true;
            this.btn_browseFolder.Visible = false;
            this.btn_browseFolder.Click += new System.EventHandler(this.btn_browseFolder_Click);
            // 
            // cmb_modpackPlatform
            // 
            this.cmb_modpackPlatform.DropDownStyle = System.Windows.Forms.ComboBoxStyle.DropDownList;
            this.cmb_modpackPlatform.FormattingEnabled = true;
            this.cmb_modpackPlatform.Items.AddRange(new object[] { "CurseForge", "Modrinth" });
            this.cmb_modpackPlatform.Location = new System.Drawing.Point(32, 140);
            this.cmb_modpackPlatform.Name = "cmb_modpackPlatform";
            this.cmb_modpackPlatform.Size = new System.Drawing.Size(150, 21);
            this.cmb_modpackPlatform.TabIndex = 33;
            this.cmb_modpackPlatform.SelectedIndex = 0;
            this.cmb_modpackPlatform.SelectedIndexChanged += new System.EventHandler(this.cmb_modpackPlatform_SelectedIndexChanged);
            // 
            // lbl_curseForgeApiKeyStatus
            // 
            this.lbl_curseForgeApiKeyStatus.AutoSize = true;
            this.lbl_curseForgeApiKeyStatus.Location = new System.Drawing.Point(32, 172);
            this.lbl_curseForgeApiKeyStatus.Name = "lbl_curseForgeApiKeyStatus";
            this.lbl_curseForgeApiKeyStatus.Size = new System.Drawing.Size(280, 18);
            this.lbl_curseForgeApiKeyStatus.TabIndex = 34;
            this.lbl_curseForgeApiKeyStatus.Text = ProjetInfo.AppLanguage.Text("CurseForge API key: not set", "Clé API CurseForge : absente");
            this.lbl_curseForgeApiKeyStatus.Visible = false;
            // 
            // btn_manageCurseForgeApiKey
            // 
            this.btn_manageCurseForgeApiKey.Location = new System.Drawing.Point(554, 165);
            this.btn_manageCurseForgeApiKey.Name = "btn_manageCurseForgeApiKey";
            this.btn_manageCurseForgeApiKey.Size = new System.Drawing.Size(188, 28);
            this.btn_manageCurseForgeApiKey.TabIndex = 36;
            this.btn_manageCurseForgeApiKey.Text = ProjetInfo.AppLanguage.Text("Set up CurseForge API key...", "Configurer la clé API CurseForge...");
            this.btn_manageCurseForgeApiKey.UseVisualStyleBackColor = true;
            this.btn_manageCurseForgeApiKey.Visible = false;
            // 
            // Form_choix_versions
            // 
            this.AutoScaleDimensions = new System.Drawing.SizeF(6F, 13F);
            this.AutoScaleMode = System.Windows.Forms.AutoScaleMode.None;
            this.ClientSize = new System.Drawing.Size(780, 680);
            this.Controls.Add(this.btn_manageCurseForgeApiKey);
            this.Controls.Add(this.lbl_curseForgeApiKeyStatus);
            this.Controls.Add(this.cmb_modpackPlatform);
            this.Controls.Add(this.btn_browseFolder);
            this.Controls.Add(this.btn_downloadModpack);
            this.Controls.Add(this.cmb_modpackVersions);
            this.Controls.Add(this.lbl_modpackSelection);
            this.Controls.Add(this.lst_modpacks);
            this.Controls.Add(this.btn_searchModpacks);
            this.Controls.Add(this.txt_modrinthSearch);
            this.Controls.Add(this.progressBar_transfer);
            this.Controls.Add(this.lbl_transferProgress);
            this.Controls.Add(this.lbl_information);
            this.Controls.Add(this.lbl_modpackSearchInstruction);
            this.Controls.Add(this.chkBox_modpack);
            this.Controls.Add(this.btn_versionsMap);
            this.Controls.Add(this.chkbox_map);
            this.Controls.Add(this.lbl_version);
            this.Controls.Add(this.lbl_url);
            this.Controls.Add(this.btn_url);
            this.Controls.Add(this.txtb_url);
            this.Controls.Add(this.lbl_serveur);
            this.Controls.Add(this.rtb_cmd);
            this.Controls.Add(this.btn_ok);
            this.Controls.Add(this.cmb_box);
            this.Controls.Add(this.btn_retour);
            this.FormBorderStyle = System.Windows.Forms.FormBorderStyle.FixedSingle;
            this.Margin = new System.Windows.Forms.Padding(2);
            this.MaximizeBox = false;
            this.Name = "Form_choix_versions";
            this.ShowIcon = false;
            this.Text = ProjetInfo.AppLanguage.Text("Server Setup", "Configuration du serveur");
            this.Load += new System.EventHandler(this.Form_choix_versions_Load);
            this.ResumeLayout(false);
            this.PerformLayout();

        }

        #endregion
        private System.Windows.Forms.Button btn_retour;
        private System.Windows.Forms.ComboBox cmb_box;
        private System.Windows.Forms.Button btn_ok;
        private System.Windows.Forms.RichTextBox rtb_cmd;
        private System.Windows.Forms.Label lbl_serveur;
        private System.Windows.Forms.TextBox txtb_url;
        private System.Windows.Forms.Button btn_url;
        private System.Windows.Forms.Label lbl_url;
        private System.Windows.Forms.Label lbl_version;
        private System.Windows.Forms.CheckBox chkbox_map;
        private System.Windows.Forms.Button btn_versionsMap;
        private System.Windows.Forms.CheckBox chkBox_modpack;
        private System.Windows.Forms.Label lbl_information;
        private System.Windows.Forms.Label lbl_transferProgress;
        private System.Windows.Forms.ProgressBar progressBar_transfer;
        private System.Windows.Forms.Label lbl_modpackSearchInstruction;
        private System.Windows.Forms.TextBox txt_modrinthSearch;
        private System.Windows.Forms.Button btn_searchModpacks;
        private System.Windows.Forms.ListBox lst_modpacks;
        private System.Windows.Forms.Label lbl_modpackSelection;
        private System.Windows.Forms.ComboBox cmb_modpackVersions;
        private System.Windows.Forms.Button btn_downloadModpack;
        private System.Windows.Forms.Button btn_browseFolder;
        private System.Windows.Forms.ComboBox cmb_modpackPlatform;
        private System.Windows.Forms.Label lbl_curseForgeApiKeyStatus;
        private System.Windows.Forms.Button btn_manageCurseForgeApiKey;
    }
}