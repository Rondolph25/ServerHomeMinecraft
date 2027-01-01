using System.Drawing;

namespace ProjetInfo
{
    partial class Form_connection
    {
        // Variable nécessaire au concepteur.
        private System.ComponentModel.IContainer components = null;

        // Nettoyage des ressources utilisées.
        // disposing est true si les ressources managées doivent être supprimées ; sinon, false.
        protected override void Dispose(bool disposing)
        {
            if (disposing && (components != null))
            {
                components.Dispose();
            }
            base.Dispose(disposing);
        }

        #region Code généré par le Concepteur Windows Form

        // Méthode requise pour la prise en charge du concepteur - ne modifiez pas le contenu avec l'éditeur de code.
        private void InitializeComponent()
        {
            this.components = new System.ComponentModel.Container();
            this.lbl_connection_bienvenue = new System.Windows.Forms.Label();
            this.btn_connection = new System.Windows.Forms.Button();
            this.lbl_connection_statut = new System.Windows.Forms.Label();
            this.txtbox_adresse = new System.Windows.Forms.TextBox();
            this.btn_enable_ssh_key = new System.Windows.Forms.Button();
            this.btn_remove_ssh_keys = new System.Windows.Forms.Button();
            this.label1 = new System.Windows.Forms.Label();
            this.pb_chargement = new System.Windows.Forms.ProgressBar();
            this.Tmr_bar = new System.Windows.Forms.Timer(this.components);
            this.txtbox_nom = new System.Windows.Forms.TextBox();
            this.label2 = new System.Windows.Forms.Label();
            this.btn_check = new System.Windows.Forms.Button();
            this.tmr_debug = new System.Windows.Forms.Timer(this.components);
            this.label3 = new System.Windows.Forms.Label();
            this.txt_mot_de_passe = new System.Windows.Forms.TextBox();
            this.SuspendLayout();
            // 
            // lbl_connection_bienvenue
            // 
            this.lbl_connection_bienvenue.AutoSize = true;
            this.lbl_connection_bienvenue.Font = new System.Drawing.Font("Microsoft Sans Serif", 15.8F);
            this.lbl_connection_bienvenue.Location = new System.Drawing.Point(8, 10);
            this.lbl_connection_bienvenue.Margin = new System.Windows.Forms.Padding(2, 0, 2, 0);
            this.lbl_connection_bienvenue.Name = "lbl_connection_bienvenue";
            this.lbl_connection_bienvenue.Size = new System.Drawing.Size(395, 26);
            this.lbl_connection_bienvenue.TabIndex = 3;
            this.lbl_connection_bienvenue.Text = AppLanguage.Text("Connect to your Minecraft server", "Connectez-vous à votre serveur Minecraft");
            // 
            // btn_connection
            // 
            this.btn_connection.BackColor = System.Drawing.Color.Lime;
            this.btn_connection.Enabled = false;
            this.btn_connection.Font = new System.Drawing.Font("Microsoft Sans Serif", 10.8F);
            this.btn_connection.Location = new System.Drawing.Point(341, 245);
            this.btn_connection.Margin = new System.Windows.Forms.Padding(2);
            this.btn_connection.Name = "btn_connection";
            this.btn_connection.Size = new System.Drawing.Size(204, 83);
            this.btn_connection.TabIndex = 0;
            this.btn_connection.Text = AppLanguage.Text("Continue", "Continuer");
            this.btn_connection.UseVisualStyleBackColor = false;
            this.btn_connection.Visible = false;
            this.btn_connection.Click += new System.EventHandler(this.btn_connection_Click);
            // 
            // lbl_connection_statut
            // 
            this.lbl_connection_statut.AutoSize = true;
            this.lbl_connection_statut.Location = new System.Drawing.Point(416, 233);
            this.lbl_connection_statut.Margin = new System.Windows.Forms.Padding(2, 0, 2, 0);
            this.lbl_connection_statut.Name = "lbl_connection_statut";
            this.lbl_connection_statut.Size = new System.Drawing.Size(0, 13);
            this.lbl_connection_statut.TabIndex = 3;
            // 
            // txtbox_adresse
            // 
            this.txtbox_adresse.BackColor = System.Drawing.SystemColors.ButtonFace;
            this.txtbox_adresse.Location = new System.Drawing.Point(373, 64);
            this.txtbox_adresse.Margin = new System.Windows.Forms.Padding(2);
            this.txtbox_adresse.Name = "txtbox_adresse";
            this.txtbox_adresse.Size = new System.Drawing.Size(174, 20);
            this.txtbox_adresse.TabIndex = 9;
            // 
            // label1
            // 
            this.label1.AutoSize = true;
            this.label1.Font = new System.Drawing.Font("Microsoft Sans Serif", 10.8F);
            this.label1.Location = new System.Drawing.Point(378, 44);
            this.label1.Margin = new System.Windows.Forms.Padding(2, 0, 2, 0);
            this.label1.Name = "label1";
            this.label1.Size = new System.Drawing.Size(142, 18);
            this.label1.TabIndex = 10;
            this.label1.Text = AppLanguage.Text("Server address", "Adresse du serveur");
            // 
            // pb_chargement
            // 
            this.pb_chargement.BackColor = System.Drawing.Color.Blue;
            this.pb_chargement.Location = new System.Drawing.Point(308, 337);
            this.pb_chargement.Margin = new System.Windows.Forms.Padding(2);
            this.pb_chargement.Name = "pb_chargement";
            this.pb_chargement.Size = new System.Drawing.Size(256, 19);
            this.pb_chargement.TabIndex = 11;
            this.pb_chargement.Visible = false;
            // 
            // Tmr_bar
            // 
            this.Tmr_bar.Interval = 50;
            this.Tmr_bar.Tick += new System.EventHandler(this.Tmr_bar_Tick);
            // 
            // txtbox_nom
            // 
            this.txtbox_nom.BackColor = System.Drawing.SystemColors.ButtonFace;
            this.txtbox_nom.Location = new System.Drawing.Point(373, 139);
            this.txtbox_nom.Margin = new System.Windows.Forms.Padding(2);
            this.txtbox_nom.Name = "txtbox_nom";
            this.txtbox_nom.Size = new System.Drawing.Size(174, 20);
            this.txtbox_nom.TabIndex = 12;
            // 
            // label2
            // 
            this.label2.AutoSize = true;
            this.label2.Font = new System.Drawing.Font("Microsoft Sans Serif", 10.8F);
            this.label2.Location = new System.Drawing.Point(378, 102);
            this.label2.Margin = new System.Windows.Forms.Padding(2, 0, 2, 0);
            this.label2.Name = "label2";
            this.label2.Size = new System.Drawing.Size(144, 18);
            this.label2.TabIndex = 13;
            this.label2.Text = AppLanguage.Text("Username", "Nom d’utilisateur");
            // 
            // btn_check
            // 
            this.btn_check.BackColor = System.Drawing.Color.DarkOrange;
            this.btn_check.Font = new System.Drawing.Font("Microsoft Sans Serif", 10.8F);
            this.btn_check.Location = new System.Drawing.Point(395, 191);
            this.btn_check.Margin = new System.Windows.Forms.Padding(2);
            this.btn_check.Name = "btn_check";
            this.btn_check.Size = new System.Drawing.Size(110, 30);
            this.btn_check.TabIndex = 14;
            this.btn_check.Text = AppLanguage.Text("Connect", "Se connecter");
            this.btn_check.UseVisualStyleBackColor = false;
            this.btn_check.Click += new System.EventHandler(this.btn_check_Click);
            // 
            // tmr_debug
            // 
            this.tmr_debug.Tick += new System.EventHandler(this.tmr_debug_Tick);
            // 
            // label3
            // 
            this.label3.AutoSize = true;
            this.label3.Font = new System.Drawing.Font("Microsoft Sans Serif", 10.8F);
            this.label3.Location = new System.Drawing.Point(131, 127);
            this.label3.Margin = new System.Windows.Forms.Padding(2, 0, 2, 0);
            this.label3.Name = "label3";
            this.label3.Size = new System.Drawing.Size(79, 18);
            this.label3.TabIndex = 16;
            this.label3.Text = AppLanguage.Text("Password", "Mot de passe");
            this.label3.Click += new System.EventHandler(this.label3_Click);
            // 
            // txt_mot_de_passe
            // 
            this.txt_mot_de_passe.BackColor = System.Drawing.SystemColors.ButtonFace;
            this.txt_mot_de_passe.Location = new System.Drawing.Point(120, 164);
            this.txt_mot_de_passe.Margin = new System.Windows.Forms.Padding(2);
            this.txt_mot_de_passe.Name = "txt_mot_de_passe";
            this.txt_mot_de_passe.Size = new System.Drawing.Size(90, 20);
            this.txt_mot_de_passe.TabIndex = 15;
            this.txt_mot_de_passe.UseSystemPasswordChar = true;
            // 
            // btn_enable_ssh_key
            // 
            this.btn_enable_ssh_key.Location = new System.Drawing.Point(88, 204);
            this.btn_enable_ssh_key.Name = "btn_enable_ssh_key";
            this.btn_enable_ssh_key.Size = new System.Drawing.Size(220, 30);
            this.btn_enable_ssh_key.TabIndex = 17;
            this.btn_enable_ssh_key.Text = AppLanguage.Text("Enable SSH key", "Activer la clé SSH");
            this.btn_enable_ssh_key.UseVisualStyleBackColor = true;
            this.btn_enable_ssh_key.Visible = false;
            this.btn_enable_ssh_key.Click += new System.EventHandler(this.btn_enable_ssh_key_Click);
            // 
            // btn_remove_ssh_keys
            // 
            this.btn_remove_ssh_keys.Location = new System.Drawing.Point(88, 240);
            this.btn_remove_ssh_keys.Name = "btn_remove_ssh_keys";
            this.btn_remove_ssh_keys.Size = new System.Drawing.Size(220, 30);
            this.btn_remove_ssh_keys.TabIndex = 18;
            this.btn_remove_ssh_keys.Text = AppLanguage.Text("Remove authorized SSH keys", "Supprimer les clés SSH autorisées");
            this.btn_remove_ssh_keys.UseVisualStyleBackColor = true;
            this.btn_remove_ssh_keys.Visible = false;
            this.btn_remove_ssh_keys.Click += new System.EventHandler(this.btn_remove_ssh_keys_Click);
            // 
            // Form_connection
            // 
            this.AutoScaleDimensions = new System.Drawing.SizeF(6F, 13F);
            this.AutoScaleMode = System.Windows.Forms.AutoScaleMode.Font;
            this.BackColor = System.Drawing.SystemColors.ButtonFace;
            this.ClientSize = new System.Drawing.Size(600, 366);
            this.Controls.Add(this.label3);
            this.Controls.Add(this.txt_mot_de_passe);
            this.Controls.Add(this.btn_check);
            this.Controls.Add(this.label2);
            this.Controls.Add(this.txtbox_nom);
            this.Controls.Add(this.pb_chargement);
            this.Controls.Add(this.label1);
            this.Controls.Add(this.txtbox_adresse);
            this.Controls.Add(this.btn_enable_ssh_key);
            this.Controls.Add(this.btn_remove_ssh_keys);
            this.Controls.Add(this.lbl_connection_statut);
            this.Controls.Add(this.lbl_connection_bienvenue);
            this.Controls.Add(this.btn_connection);
            this.FormBorderStyle = System.Windows.Forms.FormBorderStyle.FixedSingle;
            this.Margin = new System.Windows.Forms.Padding(2);
            this.MaximizeBox = false;
            this.Name = "Form_connection";
            this.ShowIcon = false;
            this.Text = AppLanguage.Text("Server Connection", "Connexion au serveur");
            this.Load += new System.EventHandler(this.Form_connection_Load);
            this.ResumeLayout(false);
            this.PerformLayout();

        }

        #endregion
        private System.Windows.Forms.Label lbl_connection_bienvenue;
        private System.Windows.Forms.Button btn_connection;
        private System.Windows.Forms.Label lbl_connection_statut;
        private System.Windows.Forms.TextBox txtbox_adresse;
        private System.Windows.Forms.Button btn_enable_ssh_key;
        private System.Windows.Forms.Button btn_remove_ssh_keys;
        private System.Windows.Forms.Label label1;
        private System.Windows.Forms.ProgressBar pb_chargement;
        private System.Windows.Forms.Timer Tmr_bar;
        private System.Windows.Forms.TextBox txtbox_nom;
        private System.Windows.Forms.Label label2;
        private System.Windows.Forms.Button btn_check;
        private System.Windows.Forms.Timer tmr_debug;
        private System.Windows.Forms.Label label3;
        private System.Windows.Forms.TextBox txt_mot_de_passe;
    }
}

