using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ProjetInfo
{
    internal sealed class ScheduledTask
    {
        internal bool Enabled = true;
        internal int Minutes;              // minutes depuis minuit
        internal string Days = "1234567";  // 1 = lundi ... 7 = dimanche
        internal string Action = "restart"; // restart, stop, start, command
        internal int[] Warnings = new int[0];
        internal string Command = "";
    }

    internal sealed class ScheduledTasksState
    {
        internal bool CronEnabled;
        internal bool CronActive;
        internal List<ScheduledTask> Tasks = new List<ScheduledTask>();
        internal string RestartMessage = "";
        internal string StopMessage = "";
        internal string Log = "";
    }

    // Tâches planifiées à heure fixe (redémarrage, arrêt, démarrage, commande) avec avertissements aux joueurs.
    // Elles tournent via cron sur Ubuntu, même ServerHome fermé. Ubuntu uniquement.
    internal sealed class ScheduledTasks
    {
        internal const int MaxTasks = 20;
        internal const int MaxCommandBytes = 250;
        private readonly string script;
        private static string Quote(string value) => "'" + value.Replace("'", "'\\''") + "'";

        internal ScheduledTasks(string directory)
        {
            string id;
            using (var sha = SHA256.Create())
                id = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(directory ?? ""))).Replace("-", "").ToLowerInvariant();
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("ServerHome.ScheduledTasks.sh"))
            {
                if (stream == null) throw new InvalidOperationException(AppLanguage.Text("The scheduler script is missing from the application.", "Le script du planificateur est absent de l’application."));
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    string template = reader.ReadToEnd().Replace("\r\n", "\n");
                    script = Regex.Replace(template, @"__ID__|__DIRECTORY__|__SESSION_NAME__|__SESSION__|__TARGET__", match =>
                    {
                        switch (match.Value)
                        {
                            case "__ID__": return id;
                            case "__DIRECTORY__": return Quote(directory ?? "");
                            case "__SESSION_NAME__": return Quote("serverhome_" + id);
                            case "__SESSION__": return Quote("=serverhome_" + id);
                            default: return Quote("=serverhome_" + id + ":0.0");
                        }
                    });
                }
            }
        }

        internal string Script { get { return script; } }

        internal static string TimeText(int minutes)
        {
            return (minutes / 60).ToString("00", CultureInfo.InvariantCulture) + ":" + (minutes % 60).ToString("00", CultureInfo.InvariantCulture);
        }

        internal static string DaysText(string days)
        {
            if (days == "1234567") return AppLanguage.Text("Every day", "Tous les jours");
            string[] names = { AppLanguage.Text("Mon", "Lun"), AppLanguage.Text("Tue", "Mar"), AppLanguage.Text("Wed", "Mer"), AppLanguage.Text("Thu", "Jeu"), AppLanguage.Text("Fri", "Ven"), AppLanguage.Text("Sat", "Sam"), AppLanguage.Text("Sun", "Dim") };
            return string.Join(" ", days.Select(c => names[c - '1']));
        }

        // Retourne null si la liste est valide, sinon un message d'erreur.
        internal static string Validate(ScheduledTask task)
        {
            if (task == null) return AppLanguage.Text("Invalid task.", "Tâche invalide.");
            if (task.Minutes < 0 || task.Minutes > 1439) return AppLanguage.Text("Invalid time.", "Heure invalide.");
            if (string.IsNullOrEmpty(task.Days) || task.Days.Length > 7 || !Regex.IsMatch(task.Days, "^[1-7]+$") || task.Days.Distinct().Count() != task.Days.Length || task.Days != new string(task.Days.OrderBy(c => c).ToArray()))
                return AppLanguage.Text("Choose at least one day.", "Choisissez au moins un jour.");
            switch (task.Action)
            {
                case "restart":
                case "stop":
                    if (task.Warnings == null || task.Warnings.Length > 5 || task.Warnings.Any(w => w < 1 || w > 120) || task.Warnings.Distinct().Count() != task.Warnings.Length)
                        return AppLanguage.Text("Warnings must be up to 5 different values between 1 and 120 minutes.", "Les avertissements doivent être au plus 5 valeurs différentes entre 1 et 120 minutes.");
                    if (!string.IsNullOrEmpty(task.Command)) return AppLanguage.Text("Invalid task.", "Tâche invalide.");
                    return null;
                case "start":
                    return task.Warnings != null && task.Warnings.Length > 0 || !string.IsNullOrEmpty(task.Command) ? AppLanguage.Text("Invalid task.", "Tâche invalide.") : null;
                case "command":
                    if (task.Warnings != null && task.Warnings.Length > 0) return AppLanguage.Text("Invalid task.", "Tâche invalide.");
                    return ValidateCommand(task.Command);
                default:
                    return AppLanguage.Text("Unknown action.", "Action inconnue.");
            }
        }

        internal static string ValidateCommand(string command)
        {
            if (string.IsNullOrWhiteSpace(command)) return AppLanguage.Text("Enter a console command.", "Saisissez une commande de console.");
            if (command.Any(c => char.IsControl(c))) return AppLanguage.Text("The command must be on a single line without control characters.", "La commande doit tenir sur une ligne, sans caractère de contrôle.");
            if (Encoding.UTF8.GetByteCount(command) > MaxCommandBytes) return AppLanguage.Text("The command is too long.", "La commande est trop longue.");
            return null;
        }

        internal static bool TryParseWarnings(string text, out int[] warnings)
        {
            warnings = new int[0];
            if (string.IsNullOrWhiteSpace(text)) return true;
            var list = new List<int>();
            foreach (string part in text.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int value;
                if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out value) || value < 1 || value > 120) return false;
                list.Add(value);
            }
            list = list.Distinct().OrderByDescending(v => v).ToList();
            if (list.Count > 5) return false;
            warnings = list.ToArray();
            return true;
        }

        private static string B64(string text) { return Convert.ToBase64String(new UTF8Encoding(false).GetBytes(text)); }
        private static string FromB64(string text) { return new UTF8Encoding(false).GetString(Convert.FromBase64String(text)); }

        internal static string Serialize(IList<ScheduledTask> tasks, string restartMessage, string stopMessage)
        {
            if (tasks.Count > MaxTasks) throw new ArgumentException(AppLanguage.Text("Too many tasks (20 maximum).", "Trop de tâches (20 au maximum)."));
            var sb = new StringBuilder();
            sb.Append("MSG|restart|").Append(B64(restartMessage)).Append('\n');
            sb.Append("MSG|stop|").Append(B64(stopMessage)).Append('\n');
            foreach (var task in tasks)
            {
                string error = Validate(task);
                if (error != null) throw new ArgumentException(error);
                sb.Append(task.Enabled ? '1' : '0').Append('|')
                  .Append((task.Minutes / 60).ToString("00", CultureInfo.InvariantCulture)).Append((task.Minutes % 60).ToString("00", CultureInfo.InvariantCulture)).Append('|')
                  .Append(task.Days).Append('|').Append(task.Action).Append('|')
                  .Append(string.Join(",", task.Warnings.Select(w => w.ToString(CultureInfo.InvariantCulture)))).Append('|')
                  .Append(task.Action == "command" ? B64(task.Command) : "").Append('\n');
            }
            return sb.ToString();
        }

        internal static void ParseTasks(string text, ScheduledTasksState state)
        {
            foreach (string raw in (text ?? "").Replace("\r", "").Split('\n'))
            {
                string row = raw.Trim();
                if (row.Length == 0) continue;
                string[] f = row.Split('|');
                try
                {
                    if (f.Length == 3 && f[0] == "MSG")
                    {
                        if (f[1] == "restart") state.RestartMessage = FromB64(f[2]);
                        else if (f[1] == "stop") state.StopMessage = FromB64(f[2]);
                        continue;
                    }
                    int hhmm;
                    if (f.Length != 6 || (f[0] != "0" && f[0] != "1") || f[1].Length != 4 || !int.TryParse(f[1], NumberStyles.None, CultureInfo.InvariantCulture, out hhmm)) continue;
                    var task = new ScheduledTask { Enabled = f[0] == "1", Minutes = hhmm / 100 * 60 + hhmm % 100, Days = f[2], Action = f[3] };
                    int[] warnings;
                    if (!TryParseWarnings(f[4], out warnings)) continue;
                    task.Warnings = warnings;
                    if (f[5].Length > 0) task.Command = FromB64(f[5]);
                    if (Validate(task) == null) state.Tasks.Add(task);
                }
                catch (FormatException) { }
            }
        }

        internal static ScheduledTasksState ParseState(string output)
        {
            string[] lines = (output ?? "").Replace("\r", "").Split('\n');
            if (lines.Length < 4 || (lines[0] != "ENABLED" && lines[0] != "DISABLED") || (lines[1] != "CRON_ACTIVE" && lines[1] != "CRON_INACTIVE") || lines[2] != "---")
                throw new InvalidDataException(AppLanguage.Text("Invalid scheduler response.", "Réponse du planificateur invalide."));
            var state = new ScheduledTasksState { CronEnabled = lines[0] == "ENABLED", CronActive = lines[1] == "CRON_ACTIVE" };
            int end = Array.IndexOf(lines, "---", 3);
            if (end < 0) throw new InvalidDataException(AppLanguage.Text("Invalid scheduler response.", "Réponse du planificateur invalide."));
            ParseTasks(string.Join("\n", lines.Skip(3).Take(end - 3)), state);
            state.Log = string.Join(Environment.NewLine, lines.Skip(end + 1)).Trim();
            return state;
        }

        private string Execute(string arguments, TimeSpan timeout, bool idempotent)
        {
            if (HostMode.IsLocal)
                throw new InvalidOperationException(AppLanguage.Text("Scheduled tasks are only available when connected to an Ubuntu server.", "Les tâches planifiées ne sont disponibles que connecté à un serveur Ubuntu."));
            string encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(script));
            return SshHub.Command(ssh =>
            {
                using (var command = ssh.CreateCommand("printf %s " + Quote(encoded) + " | base64 -d | /bin/bash -s -- " + arguments))
                {
                    command.CommandTimeout = timeout;
                    string result = command.Execute();
                    if (command.ExitStatus != 0)
                        throw new IOException(string.IsNullOrWhiteSpace(command.Error) ? AppLanguage.Text("Remote scheduler failed (exit ", "Échec du planificateur distant (code de sortie ") + command.ExitStatus + ")." : command.Error.Trim());
                    return result;
                }
            }, idempotent);
        }

        internal ScheduledTasksState Read() { return ParseState(Execute("read", TimeSpan.FromSeconds(30), true)); }

        internal void Save(bool enabled, IList<ScheduledTask> tasks, string restartMessage, string stopMessage)
        {
            string list = B64(Serialize(tasks, restartMessage, stopMessage));
            Execute("write " + (enabled ? "1" : "0") + " " + Quote(Convert.ToBase64String(Encoding.UTF8.GetBytes(script))) + " " + Quote(list), TimeSpan.FromSeconds(30), false);
        }

        internal static string DefaultRestartMessage() { return AppLanguage.Text("Server restarting in {m} minute(s).", "Redemarrage du serveur dans {m} minute(s)."); }
        internal static string DefaultStopMessage() { return AppLanguage.Text("Server stopping in {m} minute(s).", "Arret du serveur dans {m} minute(s)."); }
    }

    internal sealed class ScheduledTasksDialog : Form
    {
        private readonly ScheduledTasks scheduler;
        private readonly string serverName;
        private readonly List<ScheduledTask> tasks = new List<ScheduledTask>();
        private readonly CheckBox enabled = new CheckBox { Text = AppLanguage.Text("Enable the scheduler", "Activer le planificateur"), AutoSize = true };
        private readonly ListView list = new ListView { View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false, Width = 580, Height = 150 };
        private readonly DateTimePicker time = new DateTimePicker { Format = DateTimePickerFormat.Custom, CustomFormat = "HH:mm", ShowUpDown = true, Width = 70, Value = new DateTime(2000, 1, 1, 4, 0, 0) };
        private readonly CheckBox[] days = new CheckBox[7];
        private readonly ComboBox action = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
        private readonly TextBox warnings = new TextBox { Width = 120, Text = "5, 1" };
        private readonly TextBox command = new TextBox { Width = 400 };
        private readonly CheckBox active = new CheckBox { Text = AppLanguage.Text("Task enabled", "Tâche active"), AutoSize = true, Checked = true };
        private readonly Button add = new Button { Text = AppLanguage.Text("Add", "Ajouter"), AutoSize = true };
        private readonly Button update = new Button { Text = AppLanguage.Text("Update selected", "Modifier la sélection"), AutoSize = true };
        private readonly Button remove = new Button { Text = AppLanguage.Text("Remove selected", "Supprimer la sélection"), AutoSize = true };
        private readonly Button save = new Button { Text = AppLanguage.Text("Save to Ubuntu", "Enregistrer sur Ubuntu"), AutoSize = true };
        private readonly TextBox info = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Width = 580, Height = 90 };
        private string restartMessage = ScheduledTasks.DefaultRestartMessage();
        private string stopMessage = ScheduledTasks.DefaultStopMessage();
        private bool busy, loaded;

        private static readonly string[] Actions = { "restart", "stop", "start", "command" };

        internal ScheduledTasksDialog(string directory, string serverName)
        {
            this.serverName = serverName ?? "";
            scheduler = new ScheduledTasks(directory);
            Text = AppLanguage.Text("Scheduled tasks", "Tâches planifiées");
            ClientSize = new Size(630, 720);
            var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(16), AutoScroll = true };
            panel.Controls.Add(new Label
            {
                Text = AppLanguage.Text(
                    "Run a restart, stop, start or console command at a fixed time on chosen days. Restarts and stops can warn players first (say message). Tasks run on Ubuntu through cron, even when ServerHome is closed, and only act on a server started by ServerHome (tmux). The server clock of Ubuntu is used.",
                    "Lancez un redémarrage, un arrêt, un démarrage ou une commande de console à heure fixe, les jours choisis. Les redémarrages et arrêts peuvent prévenir les joueurs avant (message say). Les tâches tournent sur Ubuntu via cron, même ServerHome fermé, et n’agissent que sur un serveur lancé par ServerHome (tmux). L’horloge d’Ubuntu est utilisée."),
                AutoSize = true, MaximumSize = new Size(580, 0)
            });
            panel.Controls.Add(enabled);
            list.Columns.Add(AppLanguage.Text("On", "Actif"), 50);
            list.Columns.Add(AppLanguage.Text("Time", "Heure"), 60);
            list.Columns.Add(AppLanguage.Text("Days", "Jours"), 150);
            list.Columns.Add(AppLanguage.Text("Action", "Action"), 110);
            list.Columns.Add(AppLanguage.Text("Details", "Détails"), 190);
            panel.Controls.Add(list);
            var when = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            when.Controls.Add(new Label { Text = AppLanguage.Text("Time", "Heure"), AutoSize = true, Margin = new Padding(3, 6, 8, 3) });
            when.Controls.Add(time);
            when.Controls.Add(new Label { Text = AppLanguage.Text("Action", "Action"), AutoSize = true, Margin = new Padding(18, 6, 8, 3) });
            action.Items.AddRange(new object[] { ActionName("restart"), ActionName("stop"), ActionName("start"), ActionName("command") });
            action.SelectedIndex = 0;
            when.Controls.Add(action);
            panel.Controls.Add(when);
            var dayRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            string[] names = { AppLanguage.Text("Mon", "Lun"), AppLanguage.Text("Tue", "Mar"), AppLanguage.Text("Wed", "Mer"), AppLanguage.Text("Thu", "Jeu"), AppLanguage.Text("Fri", "Ven"), AppLanguage.Text("Sat", "Sam"), AppLanguage.Text("Sun", "Dim") };
            for (int i = 0; i < 7; i++)
            {
                days[i] = new CheckBox { Text = names[i], AutoSize = true, Checked = true };
                dayRow.Controls.Add(days[i]);
            }
            panel.Controls.Add(dayRow);
            var warnRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            warnRow.Controls.Add(new Label { Text = AppLanguage.Text("Warn players (minutes before, e.g. 5, 1)", "Prévenir les joueurs (minutes avant, ex. 5, 1)"), AutoSize = true, Margin = new Padding(3, 6, 8, 3) });
            warnRow.Controls.Add(warnings);
            panel.Controls.Add(warnRow);
            var commandRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            commandRow.Controls.Add(new Label { Text = AppLanguage.Text("Command", "Commande"), AutoSize = true, Margin = new Padding(3, 6, 8, 3) });
            commandRow.Controls.Add(command);
            panel.Controls.Add(commandRow);
            panel.Controls.Add(active);
            var edit = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            edit.Controls.Add(add); edit.Controls.Add(update); edit.Controls.Add(remove);
            panel.Controls.Add(edit);
            panel.Controls.Add(save);
            info.Text = AppLanguage.Text("Loading...", "Chargement...");
            panel.Controls.Add(info);
            Controls.Add(panel);
            action.SelectedIndexChanged += (sender, e) => UpdateFields();
            list.SelectedIndexChanged += (sender, e) => LoadSelection();
            add.Click += (sender, e) => AddOrUpdate(false);
            update.Click += (sender, e) => AddOrUpdate(true);
            remove.Click += (sender, e) => Remove();
            save.Click += async (sender, e) => await SaveAsync();
            Shown += async (sender, e) => await LoadAsync();
            FormClosing += (sender, e) => { if (busy) e.Cancel = true; };
            UpdateFields();
            UiTheme.Apply(this);
            SetBusy(false);
        }

        private static string ActionName(string key)
        {
            switch (key)
            {
                case "restart": return AppLanguage.Text("Restart the server", "Redémarrer le serveur");
                case "stop": return AppLanguage.Text("Stop the server", "Arrêter le serveur");
                case "start": return AppLanguage.Text("Start the server", "Démarrer le serveur");
                default: return AppLanguage.Text("Send a console command", "Envoyer une commande de console");
            }
        }

        private void UpdateFields()
        {
            string key = Actions[Math.Max(0, action.SelectedIndex)];
            warnings.Enabled = key == "restart" || key == "stop";
            command.Enabled = key == "command";
        }

        private void SetBusy(bool value)
        {
            busy = value;
            bool on = !value && loaded;
            enabled.Enabled = on; list.Enabled = on; time.Enabled = on; action.Enabled = on; active.Enabled = on;
            foreach (var d in days) d.Enabled = on;
            add.Enabled = on; update.Enabled = on; remove.Enabled = on; save.Enabled = on;
            if (on) UpdateFields(); else { warnings.Enabled = false; command.Enabled = false; }
        }

        private void Render()
        {
            list.Items.Clear();
            foreach (var task in tasks)
            {
                var item = new ListViewItem(task.Enabled ? AppLanguage.Text("Yes", "Oui") : AppLanguage.Text("No", "Non"));
                item.SubItems.Add(ScheduledTasks.TimeText(task.Minutes));
                item.SubItems.Add(ScheduledTasks.DaysText(task.Days));
                item.SubItems.Add(ActionName(task.Action));
                item.SubItems.Add(task.Action == "command" ? task.Command : task.Warnings.Length == 0 ? "" : AppLanguage.Text("Warnings: ", "Avertissements : ") + string.Join(", ", task.Warnings) + " min");
                list.Items.Add(item);
            }
        }

        private void LoadSelection()
        {
            if (list.SelectedIndices.Count != 1) return;
            var task = tasks[list.SelectedIndices[0]];
            time.Value = new DateTime(2000, 1, 1, task.Minutes / 60, task.Minutes % 60, 0);
            action.SelectedIndex = Array.IndexOf(Actions, task.Action);
            for (int i = 0; i < 7; i++) days[i].Checked = task.Days.IndexOf((char)('1' + i)) >= 0;
            warnings.Text = string.Join(", ", task.Warnings);
            command.Text = task.Command;
            active.Checked = task.Enabled;
        }

        private ScheduledTask FromForm()
        {
            string key = Actions[Math.Max(0, action.SelectedIndex)];
            int[] warn = new int[0];
            if ((key == "restart" || key == "stop") && !ScheduledTasks.TryParseWarnings(warnings.Text, out warn))
            {
                MessageBox.Show(this, AppLanguage.Text("Warnings must be up to 5 different values between 1 and 120 minutes.", "Les avertissements doivent être au plus 5 valeurs différentes entre 1 et 120 minutes."), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return null;
            }
            var task = new ScheduledTask
            {
                Enabled = active.Checked,
                Minutes = time.Value.Hour * 60 + time.Value.Minute,
                Days = new string(Enumerable.Range(0, 7).Where(i => days[i].Checked).Select(i => (char)('1' + i)).ToArray()),
                Action = key,
                Warnings = warn,
                Command = key == "command" ? command.Text.Trim() : ""
            };
            string error = ScheduledTasks.Validate(task);
            if (error != null) { MessageBox.Show(this, error, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); return null; }
            return task;
        }

        private void AddOrUpdate(bool replace)
        {
            var task = FromForm();
            if (task == null) return;
            if (replace)
            {
                if (list.SelectedIndices.Count != 1) return;
                tasks[list.SelectedIndices[0]] = task;
            }
            else
            {
                if (tasks.Count >= ScheduledTasks.MaxTasks) { MessageBox.Show(this, AppLanguage.Text("Too many tasks (20 maximum).", "Trop de tâches (20 au maximum)."), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
                tasks.Add(task);
            }
            Render();
        }

        private void Remove()
        {
            if (list.SelectedIndices.Count != 1) return;
            tasks.RemoveAt(list.SelectedIndices[0]);
            Render();
        }

        private void Display(ScheduledTasksState state)
        {
            tasks.Clear();
            tasks.AddRange(state.Tasks);
            if (state.RestartMessage.Length > 0) restartMessage = state.RestartMessage;
            if (state.StopMessage.Length > 0) stopMessage = state.StopMessage;
            enabled.Checked = state.CronEnabled;
            Render();
            var text = new StringBuilder();
            if (!state.CronActive) text.AppendLine(AppLanguage.Text("Warning: the Ubuntu cron service is not active.", "Attention : le service cron d’Ubuntu n’est pas actif."));
            if (state.Log.Length > 0) text.AppendLine(AppLanguage.Text("Recent activity:", "Activité récente :")).Append(state.Log);
            info.Text = text.Length == 0 ? AppLanguage.Text("No activity yet.", "Aucune activité pour l’instant.") : text.ToString();
        }

        private async Task LoadAsync()
        {
            SetBusy(true);
            try { Display(await Task.Run(() => scheduler.Read())); loaded = true; }
            catch (Exception ex)
            {
                info.Text = AppLanguage.Text("Scheduler unavailable: ", "Planificateur indisponible : ") + ex.Message;
            }
            finally { SetBusy(false); }
        }

        private async Task SaveAsync()
        {
            SetBusy(true);
            try
            {
                bool on = enabled.Checked;
                var copy = tasks.ToList();
                string restart = restartMessage, stop = stopMessage;
                await Task.Run(() => scheduler.Save(on, copy, restart, stop));
                var state = await Task.Run(() => scheduler.Read());
                if (state.CronEnabled != on || state.Tasks.Count != copy.Count)
                    throw new IOException(AppLanguage.Text("Saved tasks could not be verified.", "Impossible de vérifier les tâches enregistrées."));
                Display(state);
                MessageBox.Show(this, AppLanguage.Text("Scheduled tasks saved.", "Tâches planifiées enregistrées."), Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                loaded = false;
                info.Text = AppLanguage.Text("Tasks could not be confirmed; reopen this window to check the current state.", "Tâches non confirmées ; rouvrez cette fenêtre pour vérifier l’état actuel.");
                MessageBox.Show(this, AppLanguage.Text("Could not save the tasks: ", "Impossible d’enregistrer les tâches : ") + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally { SetBusy(false); }
        }
    }
}
