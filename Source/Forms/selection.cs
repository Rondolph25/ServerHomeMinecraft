using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;
using Renci.SshNet;

namespace ProjetInfo
{
    public partial class Form_selection : Form
    {
        // Position verticale et nombre maximal de boutons affichés dans la liste des serveurs.
        private int y = 85;
        int max = 9;
        int i = 0;
        public static string ServeurSelection;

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
            var administration = new SectionCard(AppLanguage.Text("ServerHome administration", "Administration ServerHome")) { Location = new Point(437, 240) };
            administration.AddButton(profilesButton);
            administration.AddButton(restrictedButton);
            administration.AddButton(alerts);
            administration.AddButton(cpuAffinity);
            administration.FitToButtons(272);
            Controls.Add(administration);
            UiTheme.Apply(this);
            ProfileSession.Restrict(profilesButton, ProfilePermission.ManageProfiles);
            ProfileSession.Restrict(restrictedButton, ProfilePermission.ManageProfiles);
            ProfileSession.Restrict(alerts, ProfilePermission.ServerSettings);
            ProfileSession.Restrict(cpuAffinity, ProfilePermission.ServerSettings);
            ProfileSession.Restrict(btn_creation, ProfilePermission.ManageServers);
            ProfileSession.Restrict(btn_delete, ProfilePermission.ManageServers);
            ProfileSession.Restrict(btn_telecharger, ProfilePermission.ManageServers);
            Form_connection.RegisterShutdownOnClose(this);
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
                Controls.Remove(btn); // enlève le bouton du formulaire
                btn.Dispose();        // libère les ressources
               
                
               

            }
            BoutonDynamique.Clear(); // vide la liste des anciens boutons
            i = 0;
            y = 85;
            
            
            DataReceivedEventHandler handler = null;
            
            handler = (entree, sortie) => 
                {

                    

                    if (!string.IsNullOrWhiteSpace(sortie.Data))
                    {
                        if(sortie.Data == ("fin"))
                        {
                            Form_connection.OutputReceivedBroadcast -= handler;
                           
                            return;
                        }


                        Form_connection.PostToUi(this, () =>
                        {
                            if (i <= max)
                            {
                                // Crée un bouton pour chaque serveur distant détecté.
                                Button BoutonX = new Button();
                            BoutonX.Text = sortie.Data;
                            BoutonX.Location = new Point(73, y);
                            y += 49;
                            BoutonX.Size = new Size(220, 43);
                            BoutonX.BackColor = Color.Green;
                            BoutonX.ForeColor = Color.White;
                                // clique sur le bouton souhaité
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

                                Controls.Add(BoutonX);
                                BoutonDynamique.Add(BoutonX);
                                UiTheme.Apply(this);
                                i++;
                            }
                        });

                        
                    }

                };
            Form_connection.OutputReceivedBroadcast += handler;
            Form_connection.SendCommand("ls -1 -d */ | sed 's:/$::'; echo fin", null, showCommandInOutput: false);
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
            if (i <= max)
            {
                
                Button BoutonX = new Button();
                BoutonX.Text = txtb_creation.Text;
                Form_connection.SendCommand("mkdir -p -- " + QuoteShellArgument(txtb_creation.Text), null);
                BoutonX.Location = new Point(73, y);
                y += 49;
                BoutonX.Size = new Size(220, 43);
                BoutonX.BackColor = Color.Green;
                BoutonX.ForeColor = Color.White;

                Controls.Add(BoutonX);
                BoutonDynamique.Add(BoutonX);
                UiTheme.Apply(this);
                i++;
                await Task.Delay(500);
                btn_refresh.PerformClick();
                

            }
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

