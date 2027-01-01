namespace ProjetInfo
{
    partial class Form_selection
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
            this.lbl_creation = new System.Windows.Forms.Label();
            this.txtb_creation = new System.Windows.Forms.TextBox();
            this.lbl_list = new System.Windows.Forms.Label();
            this.btn_refresh = new System.Windows.Forms.Button();
            this.btn_retour = new System.Windows.Forms.Button();
            this.btn_telecharger = new System.Windows.Forms.Button();
            this.btn_creation = new System.Windows.Forms.Button();
            this.btn_delete = new System.Windows.Forms.Button();
            this.SuspendLayout();
            // 
            // lbl_creation
            // 
            this.lbl_creation.AutoSize = true;
            this.lbl_creation.Font = new System.Drawing.Font("Microsoft Sans Serif", 9.8F);
            this.lbl_creation.Location = new System.Drawing.Point(437, 78);
            this.lbl_creation.Margin = new System.Windows.Forms.Padding(2, 0, 2, 0);
            this.lbl_creation.Name = "lbl_creation";
            this.lbl_creation.Size = new System.Drawing.Size(272, 17);
            this.lbl_creation.TabIndex = 0;
            this.lbl_creation.Text = AppLanguage.Text("Manage your server folders", "Gérez vos dossiers de serveurs");
            // 
            // txtb_creation
            // 
            this.txtb_creation.BackColor = System.Drawing.SystemColors.ButtonHighlight;
            this.txtb_creation.Location = new System.Drawing.Point(488, 108);
            this.txtb_creation.Margin = new System.Windows.Forms.Padding(2);
            this.txtb_creation.Name = "txtb_creation";
            this.txtb_creation.Size = new System.Drawing.Size(121, 20);
            this.txtb_creation.TabIndex = 1;
            // 
            // lbl_list
            // 
            this.lbl_list.AutoSize = true;
            this.lbl_list.Font = new System.Drawing.Font("Microsoft Sans Serif", 7.9F);
            this.lbl_list.Location = new System.Drawing.Point(43, 53);
            this.lbl_list.Margin = new System.Windows.Forms.Padding(2, 0, 2, 0);
            this.lbl_list.Name = "lbl_list";
            this.lbl_list.Size = new System.Drawing.Size(95, 13);
            this.lbl_list.TabIndex = 5;
            this.lbl_list.Text = AppLanguage.Text("Your servers", "Vos serveurs");
            // 
            // btn_refresh
            // 
            this.btn_refresh.BackColor = System.Drawing.Color.Yellow;
            this.btn_refresh.Font = new System.Drawing.Font("Microsoft Sans Serif", 9.1F);
            this.btn_refresh.Location = new System.Drawing.Point(246, 41);
            this.btn_refresh.Margin = new System.Windows.Forms.Padding(2);
            this.btn_refresh.Name = "btn_refresh";
            this.btn_refresh.Size = new System.Drawing.Size(69, 35);
            this.btn_refresh.TabIndex = 6;
            this.btn_refresh.Text = AppLanguage.Text("Refresh", "Actualiser");
            this.btn_refresh.UseVisualStyleBackColor = false;
            this.btn_refresh.Click += new System.EventHandler(this.Btn_refresh_Click);
            // 
            // btn_retour
            // 
            this.btn_retour.BackColor = System.Drawing.Color.Red;
            this.btn_retour.Font = new System.Drawing.Font("Microsoft Sans Serif", 12.8F);
            this.btn_retour.Location = new System.Drawing.Point(9, 10);
            this.btn_retour.Margin = new System.Windows.Forms.Padding(2);
            this.btn_retour.Name = "btn_retour";
            this.btn_retour.Size = new System.Drawing.Size(145, 37);
            this.btn_retour.TabIndex = 8;
            this.btn_retour.Text = AppLanguage.Text("Disconnect", "Déconnexion");
            this.btn_retour.UseVisualStyleBackColor = false;
            this.btn_retour.Click += new System.EventHandler(this.Btn_retour_Click);
            // 
            // btn_telecharger
            // 
            this.btn_telecharger.BackColor = System.Drawing.Color.FromArgb(((int)(((byte)(255)))), ((int)(((byte)(128)))), ((int)(((byte)(0)))));
            this.btn_telecharger.Font = new System.Drawing.Font("Microsoft Sans Serif", 8.8F);
            this.btn_telecharger.ForeColor = System.Drawing.Color.White;
            this.btn_telecharger.Location = new System.Drawing.Point(630, 136);
            this.btn_telecharger.Margin = new System.Windows.Forms.Padding(2);
            this.btn_telecharger.Name = "btn_telecharger";
            this.btn_telecharger.Size = new System.Drawing.Size(84, 35);
            this.btn_telecharger.TabIndex = 10;
            this.btn_telecharger.Text = AppLanguage.Text("Download", "Télécharger");
            this.btn_telecharger.UseVisualStyleBackColor = false;
            this.btn_telecharger.Click += new System.EventHandler(this.btn_telecharger_Click);
            // 
            // btn_creation
            // 
            this.btn_creation.BackColor = System.Drawing.Color.Gray;
            this.btn_creation.Font = new System.Drawing.Font("Microsoft Sans Serif", 8.8F);
            this.btn_creation.ForeColor = System.Drawing.Color.White;
            this.btn_creation.Location = new System.Drawing.Point(535, 136);
            this.btn_creation.Margin = new System.Windows.Forms.Padding(2);
            this.btn_creation.Name = "btn_creation";
            this.btn_creation.Size = new System.Drawing.Size(84, 35);
            this.btn_creation.TabIndex = 2;
            this.btn_creation.Text = AppLanguage.Text("Create", "Créer");
            this.btn_creation.UseVisualStyleBackColor = false;
            this.btn_creation.Click += new System.EventHandler(this.btn_creation_Click_1);
            // 
            // btn_delete
            // 
            this.btn_delete.BackColor = System.Drawing.Color.Gray;
            this.btn_delete.Font = new System.Drawing.Font("Microsoft Sans Serif", 8.8F);
            this.btn_delete.ForeColor = System.Drawing.Color.White;
            this.btn_delete.Location = new System.Drawing.Point(444, 136);
            this.btn_delete.Margin = new System.Windows.Forms.Padding(2);
            this.btn_delete.Name = "btn_delete";
            this.btn_delete.Size = new System.Drawing.Size(84, 35);
            this.btn_delete.TabIndex = 9;
            this.btn_delete.Text = AppLanguage.Text("Delete", "Supprimer");
            this.btn_delete.UseVisualStyleBackColor = false;
            this.btn_delete.Click += new System.EventHandler(this.btn_delete_Click_1);
            // 
            // Form_selection
            // 
            this.AutoScaleDimensions = new System.Drawing.SizeF(6F, 13F);
            this.AutoScaleMode = System.Windows.Forms.AutoScaleMode.Font;
            this.ClientSize = new System.Drawing.Size(731, 590);
            this.Controls.Add(this.btn_telecharger);
            this.Controls.Add(this.btn_delete);
            this.Controls.Add(this.btn_retour);
            this.Controls.Add(this.btn_refresh);
            this.Controls.Add(this.lbl_list);
            this.Controls.Add(this.btn_creation);
            this.Controls.Add(this.txtb_creation);
            this.Controls.Add(this.lbl_creation);
            this.FormBorderStyle = System.Windows.Forms.FormBorderStyle.FixedSingle;
            this.Margin = new System.Windows.Forms.Padding(2);
            this.MaximizeBox = false;
            this.Name = "Form_selection";
            this.ShowIcon = false;
            this.Text = AppLanguage.Text("Select a Server", "Sélectionner un serveur");
            this.Load += new System.EventHandler(this.Form_selection_Load);
            this.ResumeLayout(false);
            this.PerformLayout();

        }

        #endregion

        private System.Windows.Forms.Label lbl_creation;
        private System.Windows.Forms.TextBox txtb_creation;
        private System.Windows.Forms.Label lbl_list;
        private System.Windows.Forms.Button btn_refresh;
        private System.Windows.Forms.Button btn_retour;
        private System.Windows.Forms.Button btn_telecharger;
        private System.Windows.Forms.Button btn_creation;
        private System.Windows.Forms.Button btn_delete;
    }
}