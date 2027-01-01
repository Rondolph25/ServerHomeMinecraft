using System;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ProjetInfo
{
    internal sealed class ProfileLoginDialog : Form
    {
        private readonly TextBox name = new TextBox { Width = 320 };
        private readonly TextBox password = new TextBox { Width = 320, UseSystemPasswordChar = true };
        private readonly Button ok = new Button { Text = AppLanguage.Text("Sign in", "Se connecter"), AutoSize = true };
        private readonly Button cancel = new Button { Text = AppLanguage.Text("Cancel", "Annuler"), AutoSize = true, DialogResult = DialogResult.Cancel };
        private readonly Label message = new Label { AutoSize = true, MaximumSize = new Size(340, 0), ForeColor = Color.Firebrick };
        private int attempts;

        internal Func<string, string, ServerProfile> Verifier { get; set; }
        internal ServerProfile Result { get; private set; }

        internal ProfileLoginDialog()
        {
            Text = AppLanguage.Text("ServerHome profile", "Profil ServerHome");
            ClientSize = new Size(400, 250);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(16) };
            panel.Controls.Add(new Label { Text = AppLanguage.Text("This server uses ServerHome profiles. Sign in to continue.", "Ce serveur utilise des profils ServerHome. Connectez-vous pour continuer."), AutoSize = true, MaximumSize = new Size(340, 0) });
            panel.Controls.Add(new Label { Text = AppLanguage.Text("Profile name", "Nom du profil"), AutoSize = true, Margin = new Padding(3, 10, 3, 0) });
            panel.Controls.Add(name);
            panel.Controls.Add(new Label { Text = AppLanguage.Text("Password", "Mot de passe"), AutoSize = true, Margin = new Padding(3, 6, 3, 0) });
            panel.Controls.Add(password);
            var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(3, 10, 3, 0) };
            buttons.Controls.Add(ok);
            buttons.Controls.Add(cancel);
            panel.Controls.Add(buttons);
            panel.Controls.Add(message);
            Controls.Add(panel);
            AcceptButton = ok;
            CancelButton = cancel;
            ok.Click += async (sender, e) => await SignInAsync();
            UiTheme.Apply(this);
        }

        private async Task SignInAsync()
        {
            ServerProfile profile = Verifier == null ? null : Verifier(name.Text.Trim(), password.Text);
            if (profile != null)
            {
                Result = profile;
                DialogResult = DialogResult.OK;
                return;
            }
            password.Clear();
            if (++attempts >= 5)
            {
                MessageBox.Show(this, AppLanguage.Text("Too many failed attempts.", "Trop de tentatives échouées."), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                DialogResult = DialogResult.Cancel;
                return;
            }
            message.Text = AppLanguage.Text("Incorrect profile name or password.", "Nom de profil ou mot de passe incorrect.");
            ok.Enabled = false;
            await Task.Delay(1000);
            if (!IsDisposed) ok.Enabled = true;
        }
    }

    // Saisie d’un profil (nom, rôle, mot de passe avec confirmation) ou d’un simple nouveau mot de passe.
    internal sealed class ProfilePromptResult
    {
        internal string Name;
        internal ProfileRole Role;
        internal string Password;
    }

    internal static class ProfilePrompt
    {
        internal static ProfilePromptResult Ask(IWin32Window owner, string title, bool askName, bool askRole, bool askPassword)
        {
            using (var form = new Form())
            {
                form.Text = title;
                form.ClientSize = new Size(380, 300);
                form.FormBorderStyle = FormBorderStyle.FixedDialog;
                form.MaximizeBox = false;
                form.MinimizeBox = false;
                form.StartPosition = FormStartPosition.CenterParent;
                var name = new TextBox { Width = 320 };
                var role = new ComboBox { Width = 320, DropDownStyle = ComboBoxStyle.DropDownList };
                role.Items.Add(ServerProfile.RoleLabel(ProfileRole.Moderator));
                role.Items.Add(ServerProfile.RoleLabel(ProfileRole.Admin));
                role.SelectedIndex = 0;
                var password = new TextBox { Width = 320, UseSystemPasswordChar = true };
                var confirm = new TextBox { Width = 320, UseSystemPasswordChar = true };
                var ok = new Button { Text = "OK", AutoSize = true, DialogResult = DialogResult.OK };
                var cancel = new Button { Text = AppLanguage.Text("Cancel", "Annuler"), AutoSize = true, DialogResult = DialogResult.Cancel };
                var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(16) };
                if (askName)
                {
                    panel.Controls.Add(new Label { Text = AppLanguage.Text("Profile name", "Nom du profil"), AutoSize = true });
                    panel.Controls.Add(name);
                }
                if (askRole)
                {
                    panel.Controls.Add(new Label { Text = AppLanguage.Text("Role", "Rôle"), AutoSize = true, Margin = new Padding(3, 6, 3, 0) });
                    panel.Controls.Add(role);
                }
                if (askPassword)
                {
                    panel.Controls.Add(new Label { Text = AppLanguage.Text("Password", "Mot de passe"), AutoSize = true, Margin = new Padding(3, 6, 3, 0) });
                    panel.Controls.Add(password);
                    panel.Controls.Add(new Label { Text = AppLanguage.Text("Confirm the password", "Confirmer le mot de passe"), AutoSize = true, Margin = new Padding(3, 6, 3, 0) });
                    panel.Controls.Add(confirm);
                }
                var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(3, 12, 3, 0) };
                buttons.Controls.Add(ok);
                buttons.Controls.Add(cancel);
                panel.Controls.Add(buttons);
                form.Controls.Add(panel);
                form.AcceptButton = ok;
                form.CancelButton = cancel;
                form.FormClosing += (sender, e) =>
                {
                    if (form.DialogResult != DialogResult.OK) return;
                    string error = askName ? ProfileFile.ValidateName(name.Text) : null;
                    if (error == null && askPassword)
                        error = ProfileFile.ValidatePassword(password.Text) ?? (password.Text != confirm.Text ? AppLanguage.Text("The two passwords are different.", "Les deux mots de passe sont différents.") : null);
                    if (error == null) return;
                    MessageBox.Show(form, error, title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    e.Cancel = true;
                };
                UiTheme.Apply(form);
                if (form.ShowDialog(owner) != DialogResult.OK) return null;
                return new ProfilePromptResult { Name = name.Text.Trim(), Role = role.SelectedIndex == 1 ? ProfileRole.Admin : ProfileRole.Moderator, Password = password.Text };
            }
        }
    }

    internal sealed class ProfilesDialog : Form
    {
        private readonly ListBox list = new ListBox { Width = 400, Height = 200, IntegralHeight = false };
        private readonly Button add = new Button { Text = AppLanguage.Text("Add a profile...", "Ajouter un profil..."), AutoSize = true };
        private readonly Button changePassword = new Button { Text = AppLanguage.Text("Change password...", "Changer le mot de passe..."), AutoSize = true };
        private readonly Button changeRole = new Button { Text = AppLanguage.Text("Switch role", "Changer de rôle"), AutoSize = true };
        private readonly Button remove = new Button { Text = AppLanguage.Text("Delete", "Supprimer"), AutoSize = true };
        private readonly Label status = new Label { AutoSize = true, MaximumSize = new Size(540, 0) };
        private ProfileFile file = new ProfileFile();
        private bool busy;

        internal ProfilesDialog()
        {
            Text = AppLanguage.Text("ServerHome profiles", "Profils ServerHome");
            ClientSize = new Size(600, 560);
            var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(16), AutoScroll = true };
            panel.Controls.Add(new Label
            {
                Text = AppLanguage.Text(
                    "Profiles are stored on the Ubuntu server, so every PC shares them. Once at least one profile exists, ServerHome asks for a profile at each connection. The Moderator role can use the console, start/stop/restart, see players, kick/ban and edit inventories; everything else (settings, installs, backups, downloads, servers, profiles) needs the Administrator role.",
                    "Les profils sont enregistrés sur le serveur Ubuntu : tous vos PC les partagent. Dès qu’un profil existe, ServerHome demande un profil à chaque connexion. Le rôle Modérateur peut utiliser la console, démarrer/arrêter/redémarrer, voir les joueurs, kick/ban et modifier les inventaires ; le reste (paramètres, installations, sauvegardes, téléchargements, serveurs, profils) demande le rôle Administrateur."),
                AutoSize = true, MaximumSize = new Size(540, 0)
            });
            panel.Controls.Add(new Label
            {
                Text = AppLanguage.Text(
                    "Limit: the profiles are enforced inside ServerHome only. Anyone who knows the SSH password can still bypass them (for example with another SSH client). For real isolation, use a restricted Linux account. If you lose every administrator password, delete ",
                    "Limite : les profils sont appliqués uniquement dans ServerHome. Quiconque connaît le mot de passe SSH peut les contourner (par exemple avec un autre client SSH). Pour une vraie isolation, utilisez un compte Linux restreint. Si vous perdez tous les mots de passe administrateur, supprimez ") + ProfileStore.FilePath + AppLanguage.Text(" over SSH.", " en SSH."),
                AutoSize = true, MaximumSize = new Size(540, 0), Margin = new Padding(3, 8, 3, 8)
            });
            panel.Controls.Add(list);
            var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = true, MaximumSize = new Size(540, 0) };
            foreach (var button in new[] { add, changePassword, changeRole, remove }) buttons.Controls.Add(button);
            panel.Controls.Add(buttons);
            panel.Controls.Add(status);
            Controls.Add(panel);
            add.Click += async (sender, e) => await AddAsync();
            changePassword.Click += async (sender, e) => await ChangePasswordAsync();
            changeRole.Click += async (sender, e) => await ChangeRoleAsync();
            remove.Click += async (sender, e) => await RemoveAsync();
            list.SelectedIndexChanged += (sender, e) => UpdateButtons();
            FormClosing += (sender, e) => { if (busy) e.Cancel = true; };
            Shown += async (sender, e) => await RunAsync(null, null);
            UiTheme.Apply(this);
            UpdateButtons();
        }

        private string SelectedName
        {
            get { var profile = list.SelectedItem as ServerProfile; return profile == null ? null : profile.Name; }
        }

        private void UpdateButtons()
        {
            bool available = !HostMode.IsLocal && !busy;
            add.Enabled = available;
            changePassword.Enabled = available && SelectedName != null;
            changeRole.Enabled = available && SelectedName != null;
            remove.Enabled = available && SelectedName != null;
        }

        private void RefreshList()
        {
            string selected = SelectedName;
            list.Items.Clear();
            foreach (ServerProfile profile in file.Profiles) list.Items.Add(profile);
            for (int i = 0; i < list.Items.Count; i++)
                if (string.Equals(((ServerProfile)list.Items[i]).Name, selected, StringComparison.OrdinalIgnoreCase)) list.SelectedIndex = i;
            UpdateButtons();
        }

        // Recharge toujours le fichier avant de modifier : deux PC peuvent gérer les profils en même temps.
        private async Task RunAsync(Action<ProfileFile> change, string success)
        {
            if (busy) return;
            if (HostMode.IsLocal)
            {
                status.Text = AppLanguage.Text("Profiles are not available in local mode: this PC is the only user.", "Les profils ne sont pas disponibles en mode local : ce PC est le seul utilisateur.");
                return;
            }
            busy = true;
            UpdateButtons();
            try
            {
                ProfileFile loaded = null;
                await Task.Run(() =>
                {
                    using (var lease = SshHub.Sftp(15))
                    {
                        loaded = ProfileStore.Load(lease.Client);
                        if (change != null)
                        {
                            change(loaded);
                            ProfileStore.Save(lease.Client, loaded);
                        }
                    }
                });
                file = loaded;
                status.Text = success ?? AppLanguage.Text("Profiles loaded: ", "Profils chargés : ") + file.Profiles.Count;
            }
            catch (Exception ex)
            {
                status.Text = ex.Message;
            }
            finally
            {
                busy = false;
                if (!IsDisposed) RefreshList();
            }
        }

        private async Task AddAsync()
        {
            ProfilePromptResult input = ProfilePrompt.Ask(this, AppLanguage.Text("New profile", "Nouveau profil"), true, true, true);
            if (input == null) return;
            await RunAsync(f => f.Add(input.Name, input.Role, input.Password), AppLanguage.Text("Profile added: ", "Profil ajouté : ") + input.Name);
        }

        private async Task ChangePasswordAsync()
        {
            string target = SelectedName;
            if (target == null) return;
            ProfilePromptResult input = ProfilePrompt.Ask(this, AppLanguage.Text("New password for ", "Nouveau mot de passe pour ") + target, false, false, true);
            if (input == null) return;
            await RunAsync(f => f.SetPassword(target, input.Password), AppLanguage.Text("Password changed for ", "Mot de passe modifié pour ") + target);
        }

        private async Task ChangeRoleAsync()
        {
            ServerProfile selected = list.SelectedItem as ServerProfile;
            if (selected == null) return;
            string target = selected.Name;
            ProfileRole newRole = selected.Role == ProfileRole.Admin ? ProfileRole.Moderator : ProfileRole.Admin;
            await RunAsync(f => f.SetRole(target, newRole), target + " : " + ServerProfile.RoleLabel(newRole));
        }

        private async Task RemoveAsync()
        {
            string target = SelectedName;
            if (target == null) return;
            if (MessageBox.Show(this, AppLanguage.Text("Delete the profile ", "Supprimer le profil ") + target + " ?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            await RunAsync(f => f.Remove(target), AppLanguage.Text("Profile deleted: ", "Profil supprimé : ") + target);
        }
    }
}
