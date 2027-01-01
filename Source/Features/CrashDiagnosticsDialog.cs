using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ProjetInfo
{
    // Analyse les rapports de plantage du serveur et propose (après confirmation) de désactiver un mod suspect.
    internal sealed class CrashDiagnosticsDialog : Form
    {
        private readonly string directory;
        private readonly bool serverStopped;
        private readonly ComboBox reports = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 420 };
        private readonly TextBox output = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Width = 540, Height = 190 };
        private readonly ListBox candidates = new ListBox { Width = 540, Height = 90 };
        private readonly Button disable = new Button { Text = AppLanguage.Text("Disable selected mod file", "Désactiver le fichier de mod sélectionné"), AutoSize = true, Enabled = false };
        private readonly Button enable = new Button { Text = AppLanguage.Text("Re-enable disabled mods...", "Réactiver des mods désactivés..."), AutoSize = true };
        private readonly Label status = new Label { AutoSize = true, MaximumSize = new Size(540, 0) };
        private List<CrashAnalyzer.CrashFile> files = new List<CrashAnalyzer.CrashFile>();
        private string folder;
        private bool busy;

        internal CrashDiagnosticsDialog(string directory, bool serverStopped)
        {
            this.directory = directory;
            this.serverStopped = serverStopped;
            Text = AppLanguage.Text("Crash diagnosis", "Diagnostic des plantages");
            ClientSize = new Size(590, 560);
            var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(16), AutoScroll = true };
            panel.Controls.Add(new Label { Text = AppLanguage.Text("Crash report to analyse:", "Rapport de plantage à analyser :"), AutoSize = true });
            panel.Controls.Add(reports);
            panel.Controls.Add(output);
            panel.Controls.Add(new Label { Text = AppLanguage.Text("Suspect mod files (matched by file name, probable only):", "Fichiers de mods suspects (repérés par nom de fichier, probable seulement) :"), AutoSize = true });
            panel.Controls.Add(candidates);
            var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            row.Controls.Add(disable);
            row.Controls.Add(enable);
            panel.Controls.Add(row);
            panel.Controls.Add(new Label { Text = AppLanguage.Text("Disabling renames the file to .jar.disabled; nothing is deleted and it can be undone. The server must be stopped.", "Désactiver renomme le fichier en .jar.disabled ; rien n’est supprimé et c’est réversible. Le serveur doit être arrêté."), AutoSize = true, MaximumSize = new Size(540, 0) });
            panel.Controls.Add(status);
            Controls.Add(panel);
            reports.SelectedIndexChanged += async (sender, e) => await AnalyzeSelectedAsync();
            candidates.SelectedIndexChanged += (sender, e) => disable.Enabled = !busy && candidates.SelectedIndex >= 0;
            disable.Click += async (sender, e) => await DisableAsync();
            enable.Click += async (sender, e) => await EnableAsync();
            Shown += async (sender, e) => await LoadAsync();
            FormClosing += (sender, e) => { if (busy) e.Cancel = true; };
            UiTheme.Apply(this);
        }

        private void SetBusy(bool value)
        {
            busy = value;
            reports.Enabled = !value;
            enable.Enabled = !value;
            disable.Enabled = !value && candidates.SelectedIndex >= 0;
        }

        private async Task LoadAsync()
        {
            SetBusy(true);
            status.Text = AppLanguage.Text("Reading crash reports...", "Lecture des rapports de plantage...");
            try
            {
                files = await Task.Run(() => { using (var lease = SshHub.Sftp(30)) return CrashAnalyzer.ListReports(lease.Client, directory); });
                reports.Items.Clear();
                reports.Items.Add(AppLanguage.Text("(latest.log only)", "(latest.log seulement)"));
                foreach (var file in files) reports.Items.Add(file.Name + "  " + file.WriteUtc.ToLocalTime().ToString("g"));
                status.Text = files.Count == 0 ? AppLanguage.Text("No crash report found; analysing latest.log.", "Aucun rapport de plantage ; analyse de latest.log.") : "";
            }
            catch (Exception ex)
            {
                status.Text = AppLanguage.Text("Could not read the server: ", "Impossible de lire le serveur : ") + ex.Message;
                SetBusy(false);
                return;
            }
            SetBusy(false);
            reports.SelectedIndex = files.Count > 0 ? 1 : 0;
        }

        private async Task AnalyzeSelectedAsync()
        {
            if (busy || reports.SelectedIndex < 0) return;
            string name = reports.SelectedIndex == 0 ? null : files[reports.SelectedIndex - 1].Name;
            SetBusy(true);
            candidates.Items.Clear();
            output.Text = AppLanguage.Text("Analysing...", "Analyse...");
            try
            {
                var outcome = await Task.Run(() =>
                {
                    using (var lease = SshHub.Sftp(40))
                    {
                        var diagnosis = CrashAnalyzer.AnalyzeReport(lease.Client, directory, name);
                        string modsFolder = CrashAnalyzer.ModsFolder(lease.Client, directory);
                        var jars = new List<string>();
                        if (modsFolder != null)
                            jars = lease.Client.ListDirectory(modsFolder).Where(f => f.IsRegularFile).Select(f => f.Name).ToList();
                        return Tuple.Create(diagnosis, modsFolder, jars);
                    }
                });
                if (IsDisposed) return;
                folder = outcome.Item2;
                var d = outcome.Item1;
                var text = new System.Text.StringBuilder();
                if (!d.Found) text.AppendLine(AppLanguage.Text("No known cause recognised. Open the crash report and send it to the mod authors.", "Aucune cause connue reconnue. Ouvrez le rapport de plantage et envoyez-le aux auteurs des mods."));
                else
                {
                    text.AppendLine(d.Summary);
                    if (d.Detail.Length > 0) text.AppendLine(d.Detail);
                    text.AppendLine();
                    if (d.SuspectMods.Count > 0) text.AppendLine(AppLanguage.Text("Suspects: ", "Suspects : ") + string.Join(", ", d.SuspectMods));
                    if (d.MissingMods.Count > 0) text.AppendLine(AppLanguage.Text("Missing: ", "Manquants : ") + string.Join(", ", d.MissingMods));
                    text.AppendLine();
                    text.AppendLine(AppLanguage.Text("Advice: ", "Conseil : ") + d.Advice);
                }
                output.Text = text.ToString().Replace("\r\n", "\n").Replace("\n", "\r\n");
                var matches = CrashAnalyzer.MatchJars(outcome.Item3, d.SuspectMods);
                foreach (var pair in matches)
                    foreach (string jar in pair.Value) if (!candidates.Items.Contains(jar)) candidates.Items.Add(jar);
                if (d.SuspectMods.Count > 0 && matches.Count == 0)
                    status.Text = AppLanguage.Text("No mod file matches the suspect names; search them manually in the mods folder.", "Aucun fichier de mod ne correspond aux suspects ; cherchez-les à la main dans le dossier des mods.");
            }
            catch (Exception ex)
            {
                if (!IsDisposed) output.Text = AppLanguage.Text("Analysis failed: ", "Analyse impossible : ") + ex.Message;
            }
            finally { if (!IsDisposed) SetBusy(false); }
        }

        private async Task DisableAsync()
        {
            string jar = candidates.SelectedItem as string;
            if (jar == null || folder == null) return;
            if (!serverStopped)
            {
                MessageBox.Show(this, AppLanguage.Text("Stop the server first, then reopen this window.", "Arrêtez d’abord le serveur, puis rouvrez cette fenêtre."), Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (MessageBox.Show(this, AppLanguage.Text("Disable \"", "Désactiver « ") + jar + AppLanguage.Text("\"?\nIt will be renamed to .jar.disabled and can be re-enabled.", " » ?\nIl sera renommé en .jar.disabled et pourra être réactivé."), Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            SetBusy(true);
            try
            {
                string target = folder;
                await Task.Run(() => { using (var lease = SshHub.Sftp(30)) CrashAnalyzer.DisableJar(lease.Client, target, jar); });
                candidates.Items.Remove(jar);
                status.Text = jar + AppLanguage.Text(" disabled.", " désactivé.");
            }
            catch (Exception ex)
            {
                status.Text = AppLanguage.Text("Could not disable: ", "Désactivation impossible : ") + ex.Message;
            }
            finally { if (!IsDisposed) SetBusy(false); }
        }

        private async Task EnableAsync()
        {
            SetBusy(true);
            try
            {
                string target = folder;
                List<string> disabled = await Task.Run(() =>
                {
                    using (var lease = SshHub.Sftp(30))
                    {
                        string f = target ?? CrashAnalyzer.ModsFolder(lease.Client, directory);
                        if (f == null) return new List<string>();
                        target = f;
                        return lease.Client.ListDirectory(f).Where(x => x.IsRegularFile && x.Name.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase)).Select(x => x.Name).OrderBy(x => x).ToList();
                    }
                });
                folder = target;
                if (disabled.Count == 0)
                {
                    status.Text = AppLanguage.Text("No disabled mod file found.", "Aucun fichier de mod désactivé.");
                    return;
                }
                string pick = Choose(disabled);
                if (pick == null) return;
                if (!serverStopped)
                {
                    MessageBox.Show(this, AppLanguage.Text("Stop the server first, then reopen this window.", "Arrêtez d’abord le serveur, puis rouvrez cette fenêtre."), Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                await Task.Run(() => { using (var lease = SshHub.Sftp(30)) CrashAnalyzer.EnableJar(lease.Client, target, pick); });
                status.Text = pick + AppLanguage.Text(" re-enabled.", " réactivé.");
            }
            catch (Exception ex)
            {
                status.Text = AppLanguage.Text("Could not re-enable: ", "Réactivation impossible : ") + ex.Message;
            }
            finally { if (!IsDisposed) SetBusy(false); }
        }

        private string Choose(List<string> names)
        {
            using (var form = new Form { Text = AppLanguage.Text("Re-enable a mod", "Réactiver un mod"), ClientSize = new Size(460, 300), StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false })
            {
                var list = new ListBox { Dock = DockStyle.Fill };
                list.Items.AddRange(names.Cast<object>().ToArray());
                list.SelectedIndex = 0;
                var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Dock = DockStyle.Bottom, Height = 34 };
                form.Controls.Add(list);
                form.Controls.Add(ok);
                form.AcceptButton = ok;
                UiTheme.Apply(form);
                return form.ShowDialog(this) == DialogResult.OK ? list.SelectedItem as string : null;
            }
        }
    }
}
