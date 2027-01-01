using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using Renci.SshNet;

namespace ProjetInfo
{
    // Répartit les serveurs de ~/VosServeurs sur les cœurs de la machine Ubuntu.
    // Chaque serveur reçoit un groupe de cœurs (taskset) enregistré dans <serveur>/.serverhome-cpus,
    // relu à chaque démarrage par ServerHome, y compris les redémarrages planifiés.
    internal sealed class CpuAffinityDialog : Form
    {
        private readonly CpuAffinity affinity = new CpuAffinity();
        private readonly Label machine = new Label { AutoSize = true, MaximumSize = new Size(820, 0) };
        private readonly ListView list = new ListView { View = View.Details, CheckBoxes = true, FullRowSelect = true, HideSelection = false, Dock = DockStyle.Fill };
        private readonly Label info = new Label { AutoSize = true, MaximumSize = new Size(820, 0) };
        private readonly CheckBox applyLive = new CheckBox { Text = AppLanguage.Text("Also apply to running servers (no restart)", "Appliquer aussi aux serveurs en cours (sans redémarrage)"), AutoSize = true, Checked = true };
        private readonly Button refresh = new Button { Text = AppLanguage.Text("Refresh", "Actualiser"), AutoSize = true };
        private readonly Button auto = new Button { Text = AppLanguage.Text("Distribute automatically", "Répartir automatiquement"), AutoSize = true };
        private readonly Button manual = new Button { Text = AppLanguage.Text("Set cores...", "Définir les cœurs..."), AutoSize = true };
        private readonly Button apply = new Button { Text = AppLanguage.Text("Apply", "Appliquer"), AutoSize = true };
        private readonly Button remove = new Button { Text = AppLanguage.Text("Remove limits", "Retirer les limites"), AutoSize = true };
        private CpuAffinity.Machine current;
        private readonly List<string> planned = new List<string>();
        private bool busy;

        internal CpuAffinityDialog()
        {
            Text = AppLanguage.Text("CPU core distribution", "Répartition des cœurs du processeur");
            ClientSize = new Size(860, 600);
            list.Columns.Add(AppLanguage.Text("Server", "Serveur"), 230);
            list.Columns.Add(AppLanguage.Text("State", "État"), 90);
            list.Columns.Add(AppLanguage.Text("Max RAM", "RAM max"), 80);
            list.Columns.Add(AppLanguage.Text("Planned cores", "Cœurs prévus"), 120);
            list.Columns.Add(AppLanguage.Text("Saved cores", "Cœurs enregistrés"), 120);
            list.Columns.Add(AppLanguage.Text("Actual cores", "Cœurs réels"), 120);

            var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(12, 12, 12, 4) };
            top.Controls.Add(machine);
            top.Controls.Add(new Label
            {
                Text = AppLanguage.Text(
                    "Each Minecraft server has one main thread that cannot be split. Giving each server its own cores stops servers from competing for the same one, so one busy dimension or modpack no longer slows the others. The choice is saved on Ubuntu and used at every start, including scheduled restarts.",
                    "Un serveur Minecraft a un fil principal qu’on ne peut pas diviser. Donner à chaque serveur ses propres cœurs évite qu’ils se disputent le même : une dimension ou un modpack chargé ne ralentit plus les autres. Le choix est enregistré sur Ubuntu et utilisé à chaque démarrage, y compris les redémarrages planifiés."),
                AutoSize = true, MaximumSize = new Size(820, 0), Margin = new Padding(3, 6, 3, 3)
            });

            var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(12) };
            bottom.Controls.Add(info);
            bottom.Controls.Add(applyLive);
            var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            buttons.Controls.AddRange(new Control[] { refresh, auto, manual, apply, remove });
            bottom.Controls.Add(buttons);

            Controls.Add(list);
            Controls.Add(bottom);
            Controls.Add(top);
            machine.Text = AppLanguage.Text("Detecting the machine...", "Détection de la machine...");
            SetBusy(true);

            refresh.Click += async (sender, e) => await LoadAsync();
            auto.Click += (sender, e) => Distribute();
            manual.Click += (sender, e) => SetManually();
            apply.Click += async (sender, e) => await ApplyAsync(false);
            remove.Click += async (sender, e) => await ApplyAsync(true);
            list.ItemChecked += (sender, e) => { if (!busy) UpdateButtons(); };
            list.SelectedIndexChanged += (sender, e) => UpdateButtons();
            Shown += async (sender, e) => await LoadAsync();
            FormClosing += (sender, e) =>
            {
                if (!busy) return;
                e.Cancel = true;
                MessageBox.Show(this, AppLanguage.Text("Wait until the current operation finishes.", "Attendez la fin de l’opération en cours."), Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            };
            UiTheme.Apply(this);
        }

        private void SetBusy(bool value)
        {
            busy = value;
            list.Enabled = !value;
            refresh.Enabled = !value;
            applyLive.Enabled = !value;
            UpdateButtons();
        }

        private void UpdateButtons()
        {
            bool ready = !busy && current != null && current.HasTaskset;
            bool anyChecked = ready && list.CheckedItems.Count > 0;
            auto.Enabled = anyChecked;
            manual.Enabled = ready && list.SelectedItems.Count == 1;
            apply.Enabled = anyChecked && planned.Any(p => p.Length > 0);
            remove.Enabled = anyChecked;
        }

        private async Task LoadAsync()
        {
            SetBusy(true);
            try
            {
                current = await Task.Run(() => affinity.Scan());
                planned.Clear();
                list.Items.Clear();
                foreach (CpuAffinity.ServerInfo server in current.Servers)
                {
                    planned.Add(string.Empty);
                    var item = new ListViewItem(server.Name) { Checked = true };
                    item.SubItems.Add(server.Running ? AppLanguage.Text("Running", "En cours") : AppLanguage.Text("Stopped", "Arrêté"));
                    item.SubItems.Add(server.XmxMb > 0 ? CpuAffinity.FormatMemory(server.XmxMb) : "?");
                    item.SubItems.Add(string.Empty);
                    item.SubItems.Add(server.Saved.Length == 0 ? AppLanguage.Text("none", "aucun") : server.Saved);
                    item.SubItems.Add(!server.Running ? "-" : server.Live.Length == 0 ? "?" : server.Live);
                    list.Items.Add(item);
                }
                machine.Text = AppLanguage.Text("Detected: ", "Détecté : ") + current.Cores.Count.ToString(CultureInfo.InvariantCulture) + AppLanguage.Text(" logical cores", " cœurs logiques")
                    + (current.Model.Length == 0 ? "" : " (" + current.Model + ")") + AppLanguage.Text(", RAM ", ", RAM ") + CpuAffinity.FormatMemory(current.MemTotalMb)
                    + AppLanguage.Text(" (", " (") + CpuAffinity.FormatMemory(current.MemAvailableMb) + AppLanguage.Text(" available)", " disponibles)")
                    + " - " + current.Servers.Count.ToString(CultureInfo.InvariantCulture) + AppLanguage.Text(" server(s) found", " serveur(s) trouvé(s)");
                info.Text = !current.HasTaskset
                    ? AppLanguage.Text("The taskset tool is missing on Ubuntu (sudo apt install util-linux).", "L’outil taskset est absent sur Ubuntu (sudo apt install util-linux).")
                    : current.Servers.Count == 0
                        ? AppLanguage.Text("No server with start.sh or run.sh was found in VosServeurs.", "Aucun serveur avec start.sh ou run.sh trouvé dans VosServeurs.")
                        : AppLanguage.Text("Click \"Distribute automatically\" to preview the distribution, then \"Apply\".", "Cliquez sur « Répartir automatiquement » pour voir la répartition, puis sur « Appliquer ».");
            }
            catch (Exception ex)
            {
                machine.Text = AppLanguage.Text("Could not read the machine: ", "Impossible de lire la machine : ") + ex.Message;
                current = null;
            }
            finally { SetBusy(false); }
        }

        private void Distribute()
        {
            var indexes = new List<int>();
            for (int i = 0; i < list.Items.Count; i++) if (list.Items[i].Checked) indexes.Add(i);
            var weights = indexes.Select(i => CpuAffinity.Weight(current.Servers[i].XmxMb)).ToList();
            List<List<int>> plan = CpuAffinity.Plan(current.Cores, weights);
            for (int i = 0; i < planned.Count; i++) { planned[i] = string.Empty; list.Items[i].SubItems[3].Text = string.Empty; }
            for (int k = 0; k < indexes.Count; k++)
            {
                planned[indexes[k]] = CpuAffinity.FormatList(plan[k]);
                list.Items[indexes[k]].SubItems[3].Text = planned[indexes[k]];
            }
            var text = new StringBuilder();
            int reservedCores = CpuAffinity.ReservedCores(current.Cores.Count);
            int usable = current.Cores.Count - reservedCores;
            if (reservedCores > 0)
            {
                string reservedList = CpuAffinity.FormatList(current.Cores.Take(reservedCores).ToList());
                text.AppendLine(HostMode.IsLocal
                    ? AppLanguage.Text("Core(s) " + reservedList + " are kept for Windows and you, so the PC stays usable.", "Le(s) cœur(s) " + reservedList + " sont gardés pour Windows et vous, afin que le PC reste utilisable.")
                    : AppLanguage.Text("Core " + current.Cores[0] + " is left to Ubuntu (SSH, cron, tmux).", "Le cœur " + current.Cores[0] + " est laissé à Ubuntu (SSH, cron, tmux)."));
            }
            if (indexes.Count > usable) text.AppendLine(AppLanguage.Text("There are more servers than free cores: servers share cores, spread as evenly as possible by memory size.", "Il y a plus de serveurs que de cœurs libres : des serveurs partagent un cœur, répartis au mieux selon leur mémoire."));
            long ram = indexes.Sum(i => (long)current.Servers[i].XmxMb);
            if (ram > current.MemTotalMb * 0.9)
                text.AppendLine(AppLanguage.Text("Warning: these servers ask for ", "Attention : ces serveurs demandent ") + CpuAffinity.FormatMemory(ram) + AppLanguage.Text(" of RAM in total, close to or above the ", " de RAM au total, proche ou au-dessus des ") + CpuAffinity.FormatMemory(current.MemTotalMb) + AppLanguage.Text(" of the machine if they run together.", " de la machine s’ils tournent ensemble."));
            text.Append(AppLanguage.Text("Nothing is changed until you click \"Apply\".", "Rien n’est modifié tant que vous ne cliquez pas sur « Appliquer »."));
            info.Text = text.ToString();
            UpdateButtons();
        }

        private void SetManually()
        {
            ListViewItem item = list.SelectedItems[0];
            int index = item.Index;
            string value = Prompt(AppLanguage.Text("Cores for ", "Cœurs pour ") + item.Text, AppLanguage.Text("Enter core numbers, for example 2-3 or 1,4,5. Available: ", "Saisissez des numéros de cœurs, par exemple 2-3 ou 1,4,5. Disponibles : ") + CpuAffinity.FormatList(current.Cores), planned[index].Length > 0 ? planned[index] : item.SubItems[4].Text == AppLanguage.Text("none", "aucun") ? string.Empty : item.SubItems[4].Text);
            if (value == null) return;
            List<int> cores = CpuAffinity.ParseList(value);
            if (cores == null || cores.Count == 0 || cores.Any(c => !current.Cores.Contains(c)))
            {
                MessageBox.Show(this, AppLanguage.Text("Invalid core list. Use numbers among the available cores.", "Liste de cœurs invalide. Utilisez des numéros parmi les cœurs disponibles."), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            planned[index] = CpuAffinity.FormatList(cores);
            item.SubItems[3].Text = planned[index];
            item.Checked = true;
            UpdateButtons();
        }

        private string Prompt(string title, string message, string initial)
        {
            using (var form = new Form { Text = title, ClientSize = new Size(460, 150), FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent, MaximizeBox = false, MinimizeBox = false })
            {
                var label = new Label { Text = message, Left = 12, Top = 12, Width = 436, Height = 50 };
                var box = new TextBox { Left = 12, Top = 70, Width = 436, Text = initial };
                var ok = new Button { Text = "OK", Left = 292, Top = 108, Width = 75, DialogResult = DialogResult.OK };
                var cancel = new Button { Text = AppLanguage.Text("Cancel", "Annuler"), Left = 373, Top = 108, Width = 75, DialogResult = DialogResult.Cancel };
                form.Controls.AddRange(new Control[] { label, box, ok, cancel });
                form.AcceptButton = ok;
                form.CancelButton = cancel;
                UiTheme.Apply(form);
                return form.ShowDialog(this) == DialogResult.OK ? box.Text.Trim() : null;
            }
        }

        private async Task ApplyAsync(bool removeLimits)
        {
            var plan = new List<Tuple<string, string>>();
            for (int i = 0; i < list.Items.Count; i++)
            {
                if (!list.Items[i].Checked) continue;
                if (removeLimits) plan.Add(Tuple.Create(current.Servers[i].Name, "-"));
                else if (planned[i].Length > 0) plan.Add(Tuple.Create(current.Servers[i].Name, planned[i]));
            }
            if (plan.Count == 0) return;
            string question = removeLimits
                ? AppLanguage.Text("Remove the core limit of " + plan.Count + " server(s)?", "Retirer la limite de cœurs de " + plan.Count + " serveur(s) ?")
                : AppLanguage.Text("Apply this distribution to " + plan.Count + " server(s)? It will be used at each start.", "Appliquer cette répartition à " + plan.Count + " serveur(s) ? Elle sera utilisée à chaque démarrage.");
            if (MessageBox.Show(this, question, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            SetBusy(true);
            string message;
            bool live = applyLive.Checked;
            try
            {
                CpuAffinity.ApplyResult result = await Task.Run(() => affinity.Apply(plan, live));
                message = AppLanguage.Text("Saved for ", "Enregistré pour ") + result.Saved.ToString(CultureInfo.InvariantCulture) + AppLanguage.Text(" server(s)", " serveur(s)")
                    + (live ? AppLanguage.Text("; applied live to ", " ; appliqué en direct à ") + result.Live.ToString(CultureInfo.InvariantCulture) + AppLanguage.Text(" running process(es).", " processus en cours.") : ".")
                    + (result.Errors.Count == 0 ? "" : Environment.NewLine + AppLanguage.Text("Not applied: ", "Non appliqué : ") + string.Join(", ", result.Errors));
            }
            catch (Exception ex) { message = AppLanguage.Text("Could not apply: ", "Impossible d’appliquer : ") + ex.Message; }
            finally { SetBusy(false); }
            await LoadAsync();
            info.Text = message;
        }
    }

    internal sealed class CpuAffinity
    {
        private const int MaxCoresPerServer = 6;

        internal sealed class ServerInfo
        {
            internal string Name;
            internal bool Running;
            internal int XmxMb;
            internal string Saved = string.Empty;
            internal string Live = string.Empty;
        }

        internal sealed class Machine
        {
            internal List<int> Cores = new List<int>();
            // Le maximum DimThread distant reste le nombre total de c\u0153urs ; en local, les c\u0153urs gard\u00e9s pour Windows sont exclus.
            internal int UsableCount { get { return HostMode.IsLocal ? Cores.Count - ReservedCores(Cores.Count) : Cores.Count; } }
            internal string Model = string.Empty;
            internal long MemTotalMb, MemAvailableMb;
            internal bool HasTaskset;
            internal List<ServerInfo> Servers = new List<ServerInfo>();
        }

        internal sealed class ApplyResult
        {
            internal int Saved, Live;
            internal List<string> Errors = new List<string>();
        }

        private static string Quote(string value) => "'" + value.Replace("'", "'\\''") + "'";

        private static string Script()
        {
            using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("ServerHome.CpuAffinity.sh"))
            {
                if (stream == null) throw new InvalidOperationException(AppLanguage.Text("The core distribution script is missing from the application.", "Le script de répartition des cœurs est absent de l’application."));
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                    return reader.ReadToEnd().Replace("\r\n", "\n");
            }
        }

        private static string Execute(string arguments, TimeSpan timeout)
        {
            string encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(Script()));
            var info = new ConnectionInfo(Form_connection.IP, Form_connection.Nom_serveur,
                new PasswordAuthenticationMethod(Form_connection.Nom_serveur, Form_connection.MotDePasseGlobal)) { Timeout = TimeSpan.FromSeconds(10) };
            using (var ssh = new SshClient(info))
            {
                ssh.Connect();
                using (var command = ssh.CreateCommand("printf %s " + Quote(encoded) + " | base64 -d | /bin/bash -s -- " + arguments))
                {
                    command.CommandTimeout = timeout;
                    string result = command.Execute();
                    if (command.ExitStatus != 0)
                        throw new IOException(string.IsNullOrWhiteSpace(command.Error) ? AppLanguage.Text("Remote operation failed (exit ", "Échec de l’opération distante (code de sortie ") + command.ExitStatus + ")." : command.Error.Trim());
                    return result;
                }
            }
        }

        private static string Decode(string value)
        {
            try { return Encoding.UTF8.GetString(Convert.FromBase64String(value)); }
            catch (FormatException) { return null; }
        }

        internal Machine Scan()
        {
            var machine = new Machine();
            foreach (string line in Execute("scan", TimeSpan.FromSeconds(30)).Replace("\r", "").Split('\n'))
            {
                string[] parts = line.Split(' ');
                switch (parts[0])
                {
                    case "CPUS":
                        List<int> cores = parts.Length == 2 ? ParseList(parts[1]) : null;
                        if (cores == null || cores.Count == 0) throw new InvalidDataException(AppLanguage.Text("Could not detect the processor cores.", "Impossible de détecter les cœurs du processeur."));
                        machine.Cores = cores;
                        break;
                    case "MODEL":
                        machine.Model = parts.Length == 2 ? (Decode(parts[1]) ?? string.Empty).Trim() : string.Empty;
                        break;
                    case "MEM":
                        long total, available;
                        if (parts.Length == 3 && long.TryParse(parts[1], out total) && long.TryParse(parts[2], out available)) { machine.MemTotalMb = total; machine.MemAvailableMb = available; }
                        break;
                    case "TASKSET":
                        machine.HasTaskset = parts.Length == 2 && parts[1] == "1";
                        break;
                    case "SRV":
                        int xmx;
                        string name = parts.Length == 6 ? Decode(parts[1]) : null;
                        if (name == null || !int.TryParse(parts[3], out xmx) || (parts[2] != "0" && parts[2] != "1")) break;
                        machine.Servers.Add(new ServerInfo { Name = name, Running = parts[2] == "1", XmxMb = xmx, Saved = parts[4] == "-" ? string.Empty : parts[4], Live = parts[5] == "-" ? string.Empty : parts[5] });
                        break;
                }
            }
            if (machine.Cores.Count == 0) throw new InvalidDataException(AppLanguage.Text("Invalid machine response.", "Réponse de la machine invalide."));
            machine.Servers = machine.Servers.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList();
            return machine;
        }

        // Une ligne par serveur : nom en base64 puis liste de cœurs (ou "-" pour retirer la limite).
        internal ApplyResult Apply(IList<Tuple<string, string>> plan, bool live)
        {
            string text = string.Join("\n", plan.Select(p => Convert.ToBase64String(Encoding.UTF8.GetBytes(p.Item1)) + " " + p.Item2)) + "\n";
            string output = Execute("apply " + (live ? "1" : "0") + " " + Quote(Convert.ToBase64String(Encoding.UTF8.GetBytes(text))), TimeSpan.FromSeconds(60));
            var result = new ApplyResult();
            foreach (string line in output.Replace("\r", "").Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string[] parts = line.Split(' ');
                string name = parts.Length >= 2 ? Decode(parts[1]) ?? parts[1] : line;
                int applied;
                if (parts[0] == "OK" && parts.Length == 3 && int.TryParse(parts[2], out applied)) { result.Saved++; result.Live += applied; }
                else result.Errors.Add(name + (parts.Length >= 3 ? " (" + parts[2] + ")" : ""));
            }
            if (result.Saved + result.Errors.Count != plan.Count) throw new InvalidDataException(AppLanguage.Text("Unexpected response while applying.", "Réponse inattendue à l’application."));
            return result;
        }

        internal static string FormatMemory(long megabytes)
        {
            return megabytes >= 1024 ? (megabytes / 1024.0).ToString("0.#", CultureInfo.CurrentCulture) + " " + AppLanguage.Text("GB", "Go") : megabytes.ToString(CultureInfo.CurrentCulture) + " " + AppLanguage.Text("MB", "Mo");
        }

        // Les serveurs plus gourmands en mémoire (mods, grands mondes) pèsent plus ; inconnu = 2 Go.
        internal static double Weight(int xmxMb)
        {
            return xmxMb <= 0 ? 2 : Math.Max(1, xmxMb / 1024.0);
        }

        internal static List<int> ParseList(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            var cores = new SortedSet<int>();
            foreach (string part in text.Trim().Split(','))
            {
                Match match = Regex.Match(part.Trim(), @"\A(?<a>\d{1,4})(?:-(?<b>\d{1,4}))?\z");
                if (!match.Success) return null;
                int first = int.Parse(match.Groups["a"].Value, CultureInfo.InvariantCulture);
                int last = match.Groups["b"].Success ? int.Parse(match.Groups["b"].Value, CultureInfo.InvariantCulture) : first;
                if (last < first) return null;
                for (int core = first; core <= last; core++) cores.Add(core);
            }
            return cores.ToList();
        }

        internal static string FormatList(IList<int> cores)
        {
            var parts = new List<string>();
            var sorted = cores.Distinct().OrderBy(c => c).ToList();
            for (int i = 0; i < sorted.Count; )
            {
                int end = i;
                while (end + 1 < sorted.Count && sorted[end + 1] == sorted[end] + 1) end++;
                parts.Add(end > i ? sorted[i].ToString(CultureInfo.InvariantCulture) + "-" + sorted[end].ToString(CultureInfo.InvariantCulture) : sorted[i].ToString(CultureInfo.InvariantCulture));
                i = end + 1;
            }
            return string.Join(",", parts);
        }

        // Cœurs gardés pour le système : 3 sous Windows (PC de l'utilisateur, au moins 1 cœur reste aux serveurs), 1 sous Ubuntu dès 4 cœurs.
        internal static int ReservedCores(int total)
        {
            if (HostMode.IsLocal) return Math.Min(3, Math.Max(0, total - 1));
            return total >= 4 ? 1 : 0;
        }

        // Retourne, pour chaque serveur (même ordre que weights), ses cœurs.
        // Moins de serveurs que de cœurs libres : chacun a ses propres cœurs, les cœurs en plus vont aux plus lourds.
        // Plus de serveurs que de cœurs : un cœur chacun, en remplissant toujours le cœur le moins chargé pour ne rien accumuler sur le même.
        internal static List<List<int>> Plan(IList<int> allCores, IList<double> weights)
        {
            int servers = weights.Count;
            var result = new List<List<int>>();
            for (int i = 0; i < servers; i++) result.Add(new List<int>());
            if (servers == 0 || allCores.Count == 0) return result;
            int reserved = ReservedCores(allCores.Count);
            List<int> usable = allCores.Skip(reserved).ToList();
            if (servers <= usable.Count)
            {
                int[] counts = Enumerable.Repeat(1, servers).ToArray();
                for (int spare = usable.Count - servers; spare > 0; spare--)
                {
                    int best = -1;
                    double bestScore = 0;
                    for (int i = 0; i < servers; i++)
                    {
                        if (counts[i] >= MaxCoresPerServer) continue;
                        double score = weights[i] / counts[i];
                        if (best < 0 || score > bestScore) { best = i; bestScore = score; }
                    }
                    if (best < 0) break;
                    counts[best]++;
                }
                int next = 0;
                for (int i = 0; i < servers; i++)
                    for (int k = 0; k < counts[i]; k++) result[i].Add(usable[next++]);
            }
            else
            {
                var load = new double[usable.Count];
                foreach (int i in Enumerable.Range(0, servers).OrderByDescending(s => weights[s]).ThenBy(s => s))
                {
                    int core = 0;
                    for (int c = 1; c < load.Length; c++) if (load[c] < load[core]) core = c;
                    load[core] += weights[i];
                    result[i].Add(usable[core]);
                }
            }
            return result;
        }
    }
}
