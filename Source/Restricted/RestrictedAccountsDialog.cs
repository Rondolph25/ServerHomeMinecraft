using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ProjetInfo
{
    // Gestion des comptes Linux restreints du serveur Ubuntu (création, mot de passe, suppression) via sudo.
    internal sealed class RestrictedAccountsDialog : Form
    {
        private readonly ListBox list = new ListBox { Width = 400, Height = 160, IntegralHeight = false };
        private readonly Button create = new Button { Text = AppLanguage.Text("Create an account...", "Créer un compte..."), AutoSize = true };
        private readonly Button changePassword = new Button { Text = AppLanguage.Text("Change password...", "Changer le mot de passe..."), AutoSize = true };
        private readonly Button remove = new Button { Text = AppLanguage.Text("Delete", "Supprimer"), AutoSize = true };
        private readonly Button refresh = new Button { Text = AppLanguage.Text("Refresh", "Actualiser"), AutoSize = true };
        private readonly Label status = new Label { AutoSize = true, MaximumSize = new Size(540, 0) };
        private bool busy;

        internal RestrictedAccountsDialog()
        {
            Text = AppLanguage.Text("Restricted Linux accounts", "Comptes Linux restreints");
            ClientSize = new Size(600, 540);
            var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(16), AutoScroll = true };
            panel.Controls.Add(new Label
            {
                Text = AppLanguage.Text(
                    "A restricted account is a real Linux account that can only be used from ServerHome to read the console, send console commands and start or stop your servers. It cannot open a shell, transfer files, or change settings, backups or worlds. Sign in with it on the ServerHome connection screen.",
                    "Un compte restreint est un vrai compte Linux qui ne peut servir que depuis ServerHome pour lire la console, envoyer des commandes console et démarrer ou arrêter vos serveurs. Il ne peut ni ouvrir de shell, ni transférer de fichiers, ni modifier les paramètres, les sauvegardes ou les mondes. Connectez-vous avec lui sur l’écran de connexion de ServerHome."),
                AutoSize = true, MaximumSize = new Size(540, 0)
            });
            panel.Controls.Add(new Label
            {
                Text = AppLanguage.Text(
                    "Requirements: your SSH account must be allowed to use sudo (its password is used once per operation and never stored). Limits: a moderator can run any Minecraft console command, including op and stop. SSH port forwarding is blocked only when /etc/ssh/sshd_config.d is enabled on the server; the scripts have been checked for syntax but not on every Ubuntu version.",
                    "Prérequis : votre compte SSH doit pouvoir utiliser sudo (son mot de passe sert une fois par opération et n’est jamais enregistré). Limites : un modérateur peut lancer n’importe quelle commande console Minecraft, dont op et stop. Les redirections de ports SSH ne sont bloquées que si /etc/ssh/sshd_config.d est actif sur le serveur ; les scripts ont été vérifiés pour la syntaxe mais pas sur toutes les versions d’Ubuntu."),
                AutoSize = true, MaximumSize = new Size(540, 0), Margin = new Padding(3, 8, 3, 8)
            });
            panel.Controls.Add(list);
            var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = true, MaximumSize = new Size(540, 0) };
            foreach (var button in new[] { create, changePassword, remove, refresh }) buttons.Controls.Add(button);
            panel.Controls.Add(buttons);
            panel.Controls.Add(status);
            Controls.Add(panel);
            create.Click += async (sender, e) => await Guard(CreateAsync);
            changePassword.Click += async (sender, e) => await Guard(ChangePasswordAsync);
            remove.Click += async (sender, e) => await Guard(RemoveAsync);
            refresh.Click += async (sender, e) => await Guard(() => ReloadAsync(null));
            list.SelectedIndexChanged += (sender, e) => UpdateButtons();
            FormClosing += (sender, e) => { if (busy) e.Cancel = true; };
            Shown += async (sender, e) => await Guard(() => ReloadAsync(null));
            UiTheme.Apply(this);
            UpdateButtons();
        }

        // Un échec inattendu (y compris dans une méthode async void) s'affiche au lieu de planter l'application.
        private async Task Guard(Func<Task> action)
        {
            try { await action(); }
            catch (Exception ex)
            {
                Form_connection.LogToFile("Restricted accounts: " + ex);
                if (!IsDisposed) status.Text = ex.Message;
            }
        }

        private string Selected { get { return list.SelectedItem as string; } }

        private void UpdateButtons()
        {
            bool available = !HostMode.IsLocal && !busy;
            create.Enabled = available;
            refresh.Enabled = available;
            changePassword.Enabled = available && Selected != null;
            remove.Enabled = available && Selected != null;
        }

        private async Task ReloadAsync(Action operation, string success = null)
        {
            if (busy) return;
            if (HostMode.IsLocal)
            {
                status.Text = AppLanguage.Text("Restricted accounts are not available in local mode.", "Les comptes restreints ne sont pas disponibles en mode local.");
                return;
            }
            busy = true;
            UpdateButtons();
            status.Text = AppLanguage.Text("Working on the server...", "Opération en cours sur le serveur...");
            try
            {
                List<string> accounts = await Task.Run(() =>
                {
                    if (operation != null) operation();
                    return RestrictedAccess.ListAccounts();
                });
                string previous = Selected;
                list.Items.Clear();
                foreach (string account in accounts) list.Items.Add(account);
                if (previous != null && accounts.Contains(previous)) list.SelectedItem = previous;
                status.Text = success ?? AppLanguage.Text("Restricted accounts: ", "Comptes restreints : ") + accounts.Count;
            }
            catch (Exception ex)
            {
                status.Text = ex.Message;
            }
            finally
            {
                busy = false;
                if (!IsDisposed) UpdateButtons();
            }
        }

        private async Task CreateAsync()
        {
            string[] input = Ask(AppLanguage.Text("New restricted account", "Nouveau compte restreint"), true);
            if (input == null) return;
            string account = input[0], password = input[1];
            SetupResult result = null;
            await ReloadAsync(() => { result = RestrictedAccess.RunSetup("create", account, password); }, null);
            if (result != null)
                status.Text = AppLanguage.Text("Account created: ", "Compte créé : ") + account + (string.IsNullOrEmpty(result.Notes) ? string.Empty : Environment.NewLine + result.Notes);
        }

        private async Task ChangePasswordAsync()
        {
            string account = Selected;
            if (account == null) return;
            string[] input = Ask(AppLanguage.Text("New password for ", "Nouveau mot de passe pour ") + account, false);
            if (input == null) return;
            await ReloadAsync(() => RestrictedAccess.RunSetup("password", account, input[1]), AppLanguage.Text("Password changed for ", "Mot de passe modifié pour ") + account);
        }

        private async Task RemoveAsync()
        {
            string account = Selected;
            if (account == null) return;
            if (MessageBox.Show(this, AppLanguage.Text("Delete the account ", "Supprimer le compte ") + account + AppLanguage.Text(" and its home folder?", " et son dossier personnel ?"), Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            await ReloadAsync(() => RestrictedAccess.RunSetup("delete", account, null), AppLanguage.Text("Account deleted: ", "Compte supprimé : ") + account);
        }

        // Renvoie { nom, mot de passe } ou null si l'utilisateur annule.
        private string[] Ask(string title, bool askName)
        {
            using (var form = new Form())
            {
                form.Text = title;
                form.ClientSize = new Size(380, askName ? 280 : 200);
                form.FormBorderStyle = FormBorderStyle.FixedDialog;
                form.MaximizeBox = false;
                form.MinimizeBox = false;
                form.StartPosition = FormStartPosition.CenterParent;
                var name = new TextBox { Width = 320 };
                var password = new TextBox { Width = 320, UseSystemPasswordChar = true };
                var confirm = new TextBox { Width = 320, UseSystemPasswordChar = true };
                var ok = new Button { Text = "OK", AutoSize = true, DialogResult = DialogResult.OK };
                var cancel = new Button { Text = AppLanguage.Text("Cancel", "Annuler"), AutoSize = true, DialogResult = DialogResult.Cancel };
                var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(16) };
                if (askName)
                {
                    panel.Controls.Add(new Label { Text = AppLanguage.Text("Account name (lowercase)", "Nom du compte (minuscules)"), AutoSize = true });
                    panel.Controls.Add(name);
                }
                panel.Controls.Add(new Label { Text = AppLanguage.Text("Password", "Mot de passe"), AutoSize = true, Margin = new Padding(3, 6, 3, 0) });
                panel.Controls.Add(password);
                panel.Controls.Add(new Label { Text = AppLanguage.Text("Confirm the password", "Confirmer le mot de passe"), AutoSize = true, Margin = new Padding(3, 6, 3, 0) });
                panel.Controls.Add(confirm);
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
                    string error = askName ? RestrictedAccess.ValidateAccountName(name.Text.Trim(), Form_connection.Nom_serveur) : null;
                    if (error == null) error = RestrictedAccess.ValidatePassword(password.Text);
                    if (error == null && password.Text != confirm.Text) error = AppLanguage.Text("The two passwords are different.", "Les deux mots de passe sont différents.");
                    if (error == null) return;
                    MessageBox.Show(form, error, title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    e.Cancel = true;
                };
                UiTheme.Apply(form);
                if (form.ShowDialog(this) != DialogResult.OK) return null;
                return new[] { name.Text.Trim(), password.Text };
            }
        }
    }
}
