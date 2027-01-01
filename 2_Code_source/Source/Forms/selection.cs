﻿using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using Renci.SshNet;

namespace ProjetInfo
{
    public partial class Form_selection : Form
    {
        private FlowLayoutPanel serverList;
        private Label serverListMessage;
        public static string ServeurSelection;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr handle, int message, IntPtr wParam, string lParam);

        private static string QuoteShellArgument(string value)
        {
            return "'" + value.Replace("'", "'\"'\"'") + "'";
        }
        // Initialise l’écran qui liste les serveurs distants.
        public Form_selection()
        {
            InitializeComponent();
            var cpuAffinity = new Button { Text = AppLanguage.Text("CPU core distribution", "Répartition des cœurs") };
            cpuAffinity.Click += (sender, e) => { using (var dialog = new CpuAffinityDialog()) dialog.ShowDialog(this); };
            var profilesButton = new Button { Text = AppLanguage.Text("ServerHome profiles", "Profils ServerHome") };
            profilesButton.Click += (sender, e) =>
            {
                if (!ProfileSession.Require(this, ProfilePermission.ManageProfiles)) return;
                try
                {
                    using (var dialog = new ProfilesDialog()) dialog.ShowDialog(this);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, AppLanguage.Text("Could not open profiles: ", "Impossible d’ouvrir les profils : ") + ex.Message, AppLanguage.Text("ServerHome profiles", "Profils ServerHome"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            };
            var restrictedButton = new Button { Text = AppLanguage.Text("Restricted Linux accounts", "Comptes Linux restreints") };
            restrictedButton.Click += (sender, e) =>
            {
                if (!ProfileSession.Require(this, ProfilePermission.ManageProfiles)) return;
                try
                {
                    using (var dialog = new RestrictedAccountsDialog()) dialog.ShowDialog(this);
                }
                catch (Exception ex)
                {
                    Form_connection.LogToFile("Restricted accounts dialog: " + ex);
                    MessageBox.Show(this, AppLanguage.Text("Could not open restricted accounts: ", "Impossible d’ouvrir les comptes restreints : ") + ex.Message, AppLanguage.Text("Restricted Linux accounts", "Comptes Linux restreints"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            };
            var alerts = new Button { Text = AppLanguage.Text("Alerts (webhook)", "Alertes (webhook)") };
            alerts.Click += (sender, e) =>
            {
                try
                {
                    using (var dialog = new AlertsDialog()) dialog.ShowDialog(this);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, AppLanguage.Text("Could not open alerts: ", "Impossible d’ouvrir les alertes : ") + ex.Message, AppLanguage.Text("Alerts", "Alertes"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            };
            var administration = new SectionCard(AppLanguage.Text("ServerHome administration", "Administration ServerHome"));
            administration.AddButton(profilesButton);
            if (!HostMode.IsLocal) administration.AddButton(restrictedButton);
            administration.AddButton(alerts);
            administration.AddButton(cpuAffinity);
            administration.FitToButtons(272);
            UiTheme.Apply(this);
            BuildSelectionLayout(administration);
            ProfileSession.Restrict(profilesButton, ProfilePermission.ManageProfiles);
            ProfileSession.Restrict(restrictedButton, ProfilePermission.ManageProfiles);
            ProfileSession.Restrict(alerts, ProfilePermission.ServerSettings);
            ProfileSession.Restrict(cpuAffinity, ProfilePermission.ServerSettings);
            ProfileSession.Restrict(btn_creation, ProfilePermission.ManageServers);
            ProfileSession.Restrict(btn_delete, ProfilePermission.ManageServers);
            ProfileSession.Restrict(btn_telecharger, ProfilePermission.ManageServers);
            Form_connection.RegisterShutdownOnClose(this);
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
            control.Dock = DockStyle.Fill;
            control.Margin = margin;
            table.Controls.Add(control, column, row);
            if (columnSpan > 1) table.SetColumnSpan(control, columnSpan);
        }

        // Range les contrôles de l’écran dans des cartes : liste des serveurs à gauche, dossiers et administration à droite.
        private void BuildSelectionLayout(SectionCard administration)
        {
            bool local = HostMode.IsLocal;
            int adminHeight = administration.Height;
            var page = new Panel { Dock = DockStyle.Fill, Padding = new Padding(Px(16), Px(10), Px(16), Px(16)) };
            var root = NewTable(1, 2);
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, Px(60)));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

            var header = NewTable(3, 1);
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Px(140)));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Px(130)));
            header.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            if (local) btn_retour.Text = AppLanguage.Text("Back", "Retour");
            Place(header, btn_retour, 0, 0, new Padding(0, Px(10), Px(8), Px(10)));
            string subtitle = local
                ? AppLanguage.Text("Servers hosted on this PC.", "Serveurs hébergés sur ce PC.")
                : AppLanguage.Text("Servers of ", "Serveurs de ") + Form_connection.Nom_serveur + "@" + Form_connection.IP;
            Place(header, new PageHeader(AppLanguage.Text("Select a server", "Sélectionner un serveur"), subtitle), 1, 0, new Padding(Px(8), Px(7), 0, 0));
            Place(header, btn_refresh, 2, 0, new Padding(Px(8), Px(10), 0, Px(10)));
            root.Controls.Add(header, 0, 0);

            var body = NewTable(3, 1);
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 56F));
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Px(16)));
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 44F));
            body.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

            var listCard = new CardPanel(AppLanguage.Text("Your servers", "Vos serveurs")) { Dock = DockStyle.Fill, Margin = Padding.Empty };
            serverList = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Margin = Padding.Empty, BackColor = SectionCard.CardColor, Visible = false };
            serverList.ClientSizeChanged += (sender, e) => SyncServerButtons();
            serverListMessage = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, AutoEllipsis = false, Text = AppLanguage.Text("Loading servers...", "Chargement des serveurs...") };
            listCard.Controls.Add(serverListMessage);
            listCard.Controls.Add(serverList);
            var iconHint = new Label { Dock = DockStyle.Bottom, Height = Px(22), TextAlign = ContentAlignment.MiddleLeft, Text = AppLanguage.Text("Tip: drop an image on a server to change its icon.", "Astuce : déposez une image sur un serveur pour changer son logo.") };
            listCard.Controls.Add(iconHint);
            lbl_list.Visible = false;
            body.Controls.Add(listCard, 0, 0);

            var folderCard = new CardPanel(AppLanguage.Text("Server folders", "Dossiers de serveurs")) { Dock = DockStyle.Fill, Margin = Padding.Empty };
            var folder = NewTable(3, 2);
            for (int column = 0; column < 3; column++) folder.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F / 3F));
            folder.RowStyles.Add(new RowStyle(SizeType.Absolute, Px(28)));
            folder.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            lbl_creation.Visible = false;
            txtb_creation.Dock = DockStyle.None;
            txtb_creation.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            txtb_creation.Margin = new Padding(0, Px(2), 0, 0);
            txtb_creation.HandleCreated += (sender, e) => SendMessage(txtb_creation.Handle, 0x1501, (IntPtr)1, AppLanguage.Text("Server folder name", "Nom du dossier du serveur"));
            folder.Controls.Add(txtb_creation, 0, 0);
            folder.SetColumnSpan(txtb_creation, 3);
            var folderButtons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = new Padding(0, Px(6), 0, 0), Padding = Padding.Empty };
            foreach (Button folderButton in new[] { btn_delete, btn_creation, btn_telecharger })
            {
                folderButton.Dock = DockStyle.None;
                folderButton.Anchor = AnchorStyles.Left | AnchorStyles.Top;
                folderButton.Size = new Size(Px(88), Px(28));
                folderButton.Margin = new Padding(0, 0, Px(6), 0);
                folderButtons.Controls.Add(folderButton);
            }
            folder.Controls.Add(folderButtons, 0, 1);
            folder.SetColumnSpan(folderButtons, 3);
            if (local) btn_telecharger.Text = AppLanguage.Text("Open", "Ouvrir");
            var tips = new ToolTip();
            tips.SetToolTip(btn_delete, AppLanguage.Text("Delete the folder whose name is typed above", "Supprimer le dossier dont le nom est saisi ci-dessus"));
            tips.SetToolTip(btn_creation, AppLanguage.Text("Create a server folder with the name typed above", "Créer un dossier de serveur portant le nom saisi ci-dessus"));
            tips.SetToolTip(btn_telecharger, local
                ? AppLanguage.Text("Open the server folder in Windows Explorer", "Ouvrir le dossier du serveur dans l’Explorateur Windows")
                : AppLanguage.Text("Download the server folder to this PC", "Télécharger le dossier du serveur sur ce PC"));
            folderCard.Controls.Add(folder);

            var right = NewTable(1, 3);
            right.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            right.RowStyles.Add(new RowStyle(SizeType.Absolute, Px(112)));
            right.RowStyles.Add(new RowStyle(SizeType.Absolute, Px(16)));
            right.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            right.Controls.Add(folderCard, 0, 0);
            administration.Dock = DockStyle.Fill;
            administration.Margin = Padding.Empty;
            right.Controls.Add(administration, 0, 2);
            body.Controls.Add(right, 2, 0);

            root.Controls.Add(body, 0, 1);
            page.Controls.Add(root);
            Controls.Add(page);
            page.SendToBack();
            int needed = Px(60) + Px(112) + Px(16) + adminHeight + page.Padding.Vertical;
            Rectangle area = Screen.FromControl(this).WorkingArea;
            int wantedWidth = Math.Min(Px(1000), area.Width - Px(40));
            int wantedHeight = Math.Min(Math.Max(needed, Px(600)), area.Height - Px(60));
            ClientSize = new Size(Math.Max(ClientSize.Width, wantedWidth), wantedHeight);
            UiTheme.Apply(this);
            serverListMessage.ForeColor = Color.FromArgb(150, 162, 182);
            iconHint.ForeColor = Color.FromArgb(150, 162, 182);
            txtb_creation.BackColor = Color.FromArgb(27, 34, 47);
            txtb_creation.ForeColor = Color.FromArgb(236, 241, 249);
        }

        private void Form_selection_Load(object sender, EventArgs e)
        {
            btn_refresh.PerformClick();
        }



        // Ferme la session SSH avant de revenir à l’écran de connexion.
        private async void Btn_retour_Click(object sender, EventArgs e)
        {
            if (HostMode.IsLocal)
            {
                Form_connection.SetLocalConnected(false);
                HostMode.LeaveLocal();
                Hide();
                Form_connection.NotifyReturnedToModeSelection();
                return;
            }
            DialogResult confirmation = MessageBox.Show(
                AppLanguage.Text("Disconnect from the SSH session and return to the connection screen? The Minecraft server will keep running.", "Déconnecter la session SSH et revenir à l’écran de connexion ? Le serveur Minecraft continuera de fonctionner."),
                AppLanguage.Text("Disconnect SSH", "Déconnexion SSH"),
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question);
            if (confirmation != DialogResult.Yes)
                return;

            btn_retour.Enabled = false;
            try
            {
                if (!await Form_connection.DisconnectRemoteSessionAsync())
                {
                    MessageBox.Show(AppLanguage.Text("The SSH session could not be closed. The connection screen remains unavailable until the session is disconnected.", "La session SSH n’a pas pu être fermée. L’écran de connexion reste indisponible jusqu’à sa déconnexion."), AppLanguage.Text("SSH disconnect", "Déconnexion SSH"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }

                Form_connection connection = new Form_connection();
                Hide();
                connection.Show();
            }
            finally
            {
                if (!IsDisposed)
                    btn_retour.Enabled = true;
            }
        }




        private readonly List<Button> BoutonDynamique = new List<Button>();

        
        // Récupère les dossiers de serveurs distants et recrée leurs boutons de sélection.
        private void Btn_refresh_Click(object sender, EventArgs e)
        {
            
            foreach (var btn in BoutonDynamique)
            {
                serverList.Controls.Remove(btn);
                btn.Dispose();
            }
            BoutonDynamique.Clear();
            ShowServerMessage(AppLanguage.Text("Loading servers...", "Chargement des serveurs..."));

            DataReceivedEventHandler handler = null;

            handler = (entree, sortie) => 
                {



                    if (!string.IsNullOrWhiteSpace(sortie.Data))
                    {
                        if(sortie.Data == ("fin"))
                        {
                            Form_connection.OutputReceivedBroadcast -= handler;
                            Form_connection.PostToUi(this, () =>
                            {
                                if (BoutonDynamique.Count == 0)
                                    ShowServerMessage(AppLanguage.Text("No server yet. Type a name on the right and click Create.", "Aucun serveur pour l’instant. Saisissez un nom à droite puis cliquez sur Créer."));
                            });
                            return;
                        }


                        Form_connection.PostToUi(this, () =>
                        {
                            // Crée un bouton pour chaque serveur détecté.
                            Button BoutonX = CreateServerButton(sortie.Data);
                            serverList.Controls.Add(BoutonX);
                            BoutonDynamique.Add(BoutonX);
                            serverList.Visible = true;
                            serverListMessage.Visible = false;
                            SyncServerButtons();
                            UiTheme.Apply(this);
                        });


                    }

                };
            Form_connection.OutputReceivedBroadcast += handler;
            Form_connection.SendCommand("ls -1 -d */ | sed 's:/$::'; echo fin", null, showCommandInOutput: false);
        }

        // Bouton d’un serveur : choisit le serveur puis ouvre l’installation (dossier vide) ou le panneau de contrôle.
        private Button CreateServerButton(string name)
        {
            var BoutonX = new Button { Text = name, Height = Px(44), Margin = new Padding(0, 0, 0, Px(8)), AllowDrop = true };
            // Une image déposée sur un serveur ouvre la fenêtre du logo de ce serveur.
            BoutonX.DragEnter += (clique, drag) => drag.Effect = drag.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            BoutonX.DragDrop += (clique, drag) =>
            {
                var files = drag.Data.GetData(DataFormats.FileDrop) as string[];
                if (files == null || files.Length == 0) return;
                if (!ProfileSession.Require(this, ProfilePermission.ServerSettings)) return;
                using (var dialog = new ServerIconDialog(((Button)clique).Text, files[0]))
                    dialog.ShowDialog(this);
            };
            BoutonX.Click += (clique, sortiebis) =>
            {
                ServeurSelection = ((Button)clique).Text;
                DataReceivedEventHandler outHandler = null;
                outHandler = (emmeteur, sortie2) =>
                {
                    if (string.IsNullOrWhiteSpace(sortie2.Data)) return;

                    if (sortie2.Data == "__EMPTY_SERVER__" || sortie2.Data == "__SERVER_READY__")
                    {
                        Form_connection.OutputReceivedBroadcast -= outHandler;
                        Form_connection.PostToUi(this, () =>
                        {
                            if (sortie2.Data == "__EMPTY_SERVER__" && !ProfileSession.Require(this, ProfilePermission.InstallSoftware))
                                return;
                            Form target = sortie2.Data == "__EMPTY_SERVER__"
                                ? (Form)new Form_choix_versions()
                                : new Form_page_accueil();
                            target.Show();
                            this.Hide();
                        });
                    }
                };

                Form_connection.OutputReceivedBroadcast += outHandler;
                Form_connection.SendCommand("cd -- " + QuoteShellArgument(ServeurSelection) + " && if [ -z \"$(ls -A)\" ]; then echo __EMPTY_SERVER__; else echo __SERVER_READY__; fi", null);
            };
            return BoutonX;
        }

        private void ShowServerMessage(string text)
        {
            serverListMessage.Text = text;
            serverListMessage.Visible = true;
            serverList.Visible = false;
        }

        private void SyncServerButtons()
        {
            int width = Math.Max(Px(120), serverList.ClientSize.Width - Px(2));
            foreach (Control button in serverList.Controls)
                if (button.Width != width)
                    button.Width = width;
        }
        // Supprime le dossier distant saisi puis actualise la liste des serveurs.
        private async void btn_delete_Click_1(object sender, EventArgs e)
        {
            btn_refresh.PerformClick();
            Form_connection.SendCommand("rm -rf -- " + QuoteShellArgument(txtb_creation.Text), null);
            string deletedServerName = txtb_creation.Text;
            try
            {
                // Le registre ServerHomeData est hors du dossier du serveur : il faut le supprimer séparément.
                if (!string.IsNullOrWhiteSpace(deletedServerName))
                    await Task.Run(() => ServerRegistry.Delete(deletedServerName));
            }
            catch (Exception ex)
            {
                Form_connection.LogToFile("Could not remove the server registry entry: " + ex.Message);
            }

            await Task.Delay(500);
            btn_refresh.PerformClick();
            
        }

        // Crée un dossier de serveur distant et actualise les boutons affichés.
        private async void btn_creation_Click_1(object sender, EventArgs e)
        {
            if (string.IsNullOrWhiteSpace(txtb_creation.Text)) return;
            Form_connection.SendCommand("mkdir -p -- " + QuoteShellArgument(txtb_creation.Text), null);
            await Task.Delay(500);
            btn_refresh.PerformClick();
        }
        // Télécharge le dossier du serveur sélectionné dans le répertoire local prévu.
        private async void btn_telecharger_Click(object sender, EventArgs e)
        {
            if (HostMode.IsLocal)
            {
                // Le serveur est déjà sur ce PC : on ouvre simplement son dossier.
                string serverFolder = HostMode.ToWindows(HostMode.ServerDirectory(txtb_creation.Text));
                if (!Directory.Exists(serverFolder))
                {
                    MessageBox.Show(AppLanguage.Text("The server folder does not exist.", "Le dossier du serveur n’existe pas."), AppLanguage.Text("Error: ", "Erreur : ") + txtb_creation.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                System.Diagnostics.Process.Start("explorer.exe", "\"" + serverFolder + "\"");
                return;
            }

            Form_connection.SendCommand("echo Please wait for the download to finish...", null);

            var connectionInfo = new ConnectionInfo(Form_connection.IP, Form_connection.Nom_serveur, new PasswordAuthenticationMethod(Form_connection.Nom_serveur, Form_connection.MotDePasseGlobal));
            string remoteDirectory = $"/home/{Form_connection.Nom_serveur}/VosServeurs/{txtb_creation.Text}";
            string locaDirectory = AppDataPaths.UbuntuDownloads;
            string dossierServer = Path.Combine(locaDirectory, AppDataPaths.SafeDirectoryName(txtb_creation.Text));

            // bloquer l'interface pendant le transfert
            this.Enabled = false;
            var previousCursor = Cursor;
            Cursor = Cursors.WaitCursor;
            try
            {
                await Task.Run(() =>
                {
                    using (var sftp = new SftpClient(connectionInfo))
                    {
                        Form_connection.SuppressAutoReconnect = true;
                        try
                        {
                            // Augmente le délai et la taille du tampon pour les téléchargements volumineux.
                            sftp.OperationTimeout = TimeSpan.FromMinutes(30);
                            sftp.BufferSize = 4 * 1024 * 1024;
                            sftp.Connect();

                            // Vérifie si le répertoire distant existe
                            if (!sftp.Exists(remoteDirectory))
                            {
                                this.Invoke(new Action(() => MessageBox.Show(AppLanguage.Text("The remote directory does not exist.", "Le répertoire distant n’existe pas."), AppLanguage.Text("Error: ", "Erreur : ") + remoteDirectory, MessageBoxButtons.OK, MessageBoxIcon.Warning)));
                                return;

                            }
                            // Crée le répertoire local si besoin
                            if (!Directory.Exists(locaDirectory))
                                Directory.CreateDirectory(locaDirectory);

                            if (!Directory.Exists(dossierServer))
                                Directory.CreateDirectory(dossierServer);

                            DownloadDirectory(sftp, remoteDirectory, dossierServer);
                        }
                        catch (Exception ex)
                        {
                            this.Invoke(new Action(() => MessageBox.Show(AppLanguage.Text("Transfer failed: ", "Échec du transfert : ") + ex.Message, AppLanguage.Text("SFTP Error", "Erreur SFTP"), MessageBoxButtons.OK, MessageBoxIcon.Error)));
                        }
                        finally
                        {
                            Form_connection.SuppressAutoReconnect = false;
                        }
                    }
                });
            }
            finally
            {
                Cursor = previousCursor;
                this.Enabled = true;
            }
           
        }
        // Télécharge récursivement les fichiers et sous-dossiers via SFTP.
        private void DownloadDirectory(SftpClient sftp, string remotePath, string localPath)
        {
           if(!Directory.Exists(localPath))
            {
                Directory.CreateDirectory(localPath);
            }
            var files = sftp.ListDirectory(remotePath);
            foreach (var file in files)
            {
                if (file.Name == "." || file.Name == "..")
                    continue;
                string localFilePath = Path.Combine(localPath, file.Name);
                string remoteFilePath = file.FullName;
                if (file.IsDirectory)
                {
                    // Crée le répertoire local
                    if (!Directory.Exists(localFilePath))
                    {
                        Directory.CreateDirectory(localFilePath);
                    }

                    // Appelle récursivement pour les sous-répertoires
                    DownloadDirectory(sftp, remoteFilePath, localFilePath);
                }
                else
                {
                   
                    // Télécharge le fichier
                    using (var fileStream = new FileStream(localFilePath,FileMode.Create, FileAccess.Write) )
                    {
                       
                        ulong totalBytes = (ulong)file.Attributes.Size;
                       
                        sftp.DownloadFile(remoteFilePath, fileStream, (downloaded) =>
                        {
                        
                        });

                  
                    }
                }
            }
        }
    }




}

