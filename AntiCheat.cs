using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using Renci.SshNet;

namespace ProjetInfo
{
    [DataContract]
    internal sealed class AntiCheatSample
    {
        [DataMember(Name = "uuid", IsRequired = true)] public string Uuid { get; set; }
        [DataMember(Name = "name", IsRequired = true)] public string Name { get; set; }
        [DataMember(Name = "capturedUtc", IsRequired = true)] public string CapturedUtc { get; set; }
        [DataMember(Name = "sequence", IsRequired = true)] public long Sequence { get; set; }
        [DataMember(Name = "seconds", IsRequired = true)] public double Seconds { get; set; }
        [DataMember(Name = "ticks", IsRequired = true)] public long Ticks { get; set; }
        [DataMember(Name = "horizontalSpeed", IsRequired = true)] public double HorizontalSpeed { get; set; }
        [DataMember(Name = "elytraSpeed", IsRequired = true)] public double ElytraSpeed { get; set; }
        [DataMember(Name = "hitsPerSecond", IsRequired = true)] public double HitsPerSecond { get; set; }
        [DataMember(Name = "movementAvailable", IsRequired = true)] public bool MovementAvailable { get; set; }
        [DataMember(Name = "combatAvailable", IsRequired = true)] public bool CombatAvailable { get; set; }
        [DataMember(Name = "elytraAvailable", IsRequired = true)] public bool ElytraAvailable { get; set; }
        [DataMember(Name = "exempt", IsRequired = true)] public bool Exempt { get; set; }
        [DataMember(Name = "context", IsRequired = true)] public string Context { get; set; }
        // Champs facultatifs des collecteurs récents : absents = collecteur sans données avancées.
        [DataMember(Name = "advancedAvailable")] public bool AdvancedAvailable { get; set; }
        [DataMember(Name = "hoverTicks")] public long HoverTicks { get; set; }
        [DataMember(Name = "maxReach")] public double MaxReach { get; set; }
        [DataMember(Name = "offAxisHits")] public long OffAxisHits { get; set; }
        [DataMember(Name = "hitGapCount")] public long HitGapCount { get; set; }
        [DataMember(Name = "hitGapMean")] public double HitGapMean { get; set; }
        [DataMember(Name = "hitGapStd")] public double HitGapStd { get; set; }
    }

    [DataContract]
    internal sealed class AntiCheatSnapshot
    {
        [DataMember(Name = "schema", IsRequired = true)] public int Schema;
        [DataMember(Name = "source", IsRequired = true)] public string Source;
        [DataMember(Name = "generatedUtc", IsRequired = true)] public string GeneratedUtc;
        [DataMember(Name = "session", IsRequired = true)] public string Session;
        [DataMember(Name = "players", IsRequired = true)] public List<AntiCheatSample> Players;

        internal static DateTime Timestamp(string value)
        {
            DateTime result;
            if (value == null || !value.EndsWith("Z", StringComparison.Ordinal) || !DateTime.TryParse(value, CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out result))
                throw new InvalidDataException(AppLanguage.Text("Invalid collector timestamp.", "Horodatage du collecteur invalide."));
            return result;
        }

        private static bool Metric(double value) { return !double.IsNaN(value) && !double.IsInfinity(value) && value >= 0 && value <= 1000000; }

        internal void Validate(DateTime now)
        {
            Guid id;
            if (Schema != 1 || !Guid.TryParseExact(Session, "D", out id) || string.IsNullOrWhiteSpace(Source) || Source.Length > 100 || Source.Any(char.IsControl)
                || Players == null || Players.Count > 2000)
                throw new InvalidDataException(AppLanguage.Text("Invalid or unsupported collector snapshot.", "Mesures du collecteur invalides ou non prises en charge."));
            DateTime generated = Timestamp(GeneratedUtc);
            if (Math.Abs((now - generated).TotalSeconds) > 15)
                throw new InvalidDataException(AppLanguage.Text("Collector data is stale or clocks differ. Check the server and synchronize its clock.", "Données du collecteur anciennes ou horloges différentes. Vérifiez le serveur et synchronisez son horloge."));
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var sample in Players)
            {
                if (sample == null || !Guid.TryParseExact(sample.Uuid, "D", out id) || !ids.Add(sample.Uuid)
                    || !Regex.IsMatch(sample.Name ?? "", @"\A[A-Za-z0-9_]{1,16}\z") || sample.Sequence < 1
                    || !Metric(sample.Seconds) || sample.Seconds < 0.1 || sample.Seconds > 15 || sample.Ticks < 1 || sample.Ticks > 1000
                    || !Metric(sample.HorizontalSpeed) || !Metric(sample.ElytraSpeed) || !Metric(sample.HitsPerSecond)
                    || !Metric(sample.MaxReach) || !Metric(sample.HitGapMean) || !Metric(sample.HitGapStd)
                    || sample.HoverTicks < 0 || sample.HoverTicks > 100000 || sample.OffAxisHits < 0 || sample.OffAxisHits > 100000 || sample.HitGapCount < 0 || sample.HitGapCount > 100000
                    || sample.Context == null || sample.Context.Length > 512 || sample.Context.Any(char.IsControl))
                    throw new InvalidDataException(AppLanguage.Text("Invalid player telemetry.", "Télémétrie du joueur invalide."));
                if (Math.Abs((generated - Timestamp(sample.CapturedUtc)).TotalSeconds) > 5)
                    throw new InvalidDataException(AppLanguage.Text("Player telemetry does not match the snapshot time.", "La télémétrie du joueur ne correspond pas à la date des mesures."));
            }
        }
    }

    [DataContract]
    internal sealed class AntiCheatRules
    {
        [DataMember(IsRequired = true)] public double Movement;
        [DataMember(IsRequired = true)] public double Combat;
        [DataMember(IsRequired = true)] public double Elytra;
        internal void Validate()
        {
            foreach (double value in new[] { Movement, Combat, Elytra })
                if (double.IsNaN(value) || double.IsInfinity(value) || value < 0 || value > 10000)
                    throw new InvalidDataException(AppLanguage.Text("Invalid anti-cheat thresholds.", "Seuils anti-cheat invalides."));
        }
        internal double Limit(int rule) { return rule == 0 ? Movement : rule == 1 ? Combat : Elytra; }
        internal static string Label(int rule)
        {
            return rule == 0 ? AppLanguage.Text("Horizontal speed (blocks/s)", "Vitesse horizontale (blocs/s)")
                : rule == 1 ? AppLanguage.Text("Successful melee hits/s", "Coups de mêlée réussis/s")
                : AppLanguage.Text("Elytra speed (blocks/s)", "Vitesse en élytres (blocs/s)");
        }
        internal static double Value(AntiCheatSample sample, int rule) { return rule == 0 ? sample.HorizontalSpeed : rule == 1 ? sample.HitsPerSecond : sample.ElytraSpeed; }
        internal static bool Available(AntiCheatSample sample, int rule) { return rule == 0 ? sample.MovementAvailable : rule == 1 ? sample.CombatAvailable : sample.ElytraAvailable; }
    }

    [DataContract]
    internal sealed class AntiCheatAlert
    {
        [DataMember(IsRequired = true)] public string Id;
        [DataMember(IsRequired = true)] public string Session;
        [DataMember(IsRequired = true)] public string Source;
        [DataMember(IsRequired = true)] public AntiCheatSample Sample;
        [DataMember(IsRequired = true)] public List<AntiCheatSample> Evidence;
        [DataMember(IsRequired = true)] public int Rule;
        [DataMember(IsRequired = true)] public double Limit;
        [DataMember(IsRequired = true)] public string Decision;
        [DataMember(IsRequired = true)] public string ReviewedUtc;
        [DataMember(IsRequired = true)] public string Note;
    }

    [DataContract]
    internal sealed class AntiCheatState
    {
        [DataMember(IsRequired = true)] public int Schema = 1;
        [DataMember(IsRequired = true)] public AntiCheatRules Rules = new AntiCheatRules();
        [DataMember(IsRequired = true)] public List<AntiCheatAlert> Alerts = new List<AntiCheatAlert>();
    }

    internal sealed class AntiCheatEngine
    {
        private sealed class Streak
        {
            internal long Sequence;
            internal DateTime Time;
            internal readonly List<AntiCheatSample>[] Evidence = { new List<AntiCheatSample>(), new List<AntiCheatSample>(), new List<AntiCheatSample>() };
        }
        private readonly Dictionary<string, Streak> streaks = new Dictionary<string, Streak>(StringComparer.OrdinalIgnoreCase);
        private string session;
        internal AntiCheatState State { get; private set; }
        internal AntiCheatEngine(AntiCheatState state) { State = state; state.Rules.Validate(); }
        internal void Reset() { streaks.Clear(); session = null; }

        internal bool Accept(AntiCheatSnapshot snapshot, DateTime now)
        {
            snapshot.Validate(now);
            if (session != snapshot.Session) { Reset(); session = snapshot.Session; }
            var online = new HashSet<string>(snapshot.Players.Select(p => p.Uuid), StringComparer.OrdinalIgnoreCase);
            foreach (string uuid in streaks.Keys.Where(id => !online.Contains(id)).ToArray()) streaks.Remove(uuid);
            bool changed = false;
            foreach (var sample in snapshot.Players)
            {
                Streak streak;
                if (!streaks.TryGetValue(sample.Uuid, out streak)) { streak = new Streak(); streaks.Add(sample.Uuid, streak); }
                DateTime time = AntiCheatSnapshot.Timestamp(sample.CapturedUtc);
                if (sample.Sequence <= streak.Sequence) continue;
                if (sample.Sequence != streak.Sequence + 1 || time <= streak.Time || (time - streak.Time).TotalSeconds > 6)
                    foreach (var window in streak.Evidence) window.Clear();
                streak.Sequence = sample.Sequence; streak.Time = time;
                double tps = sample.Ticks / sample.Seconds;
                bool usable = !sample.Exempt && tps >= 18 && tps <= 22;
                for (int rule = 0; rule < 3; rule++)
                {
                    double limit = State.Rules.Limit(rule);
                    var window = streak.Evidence[rule];
                    if (!usable || limit == 0 || !AntiCheatRules.Available(sample, rule) || AntiCheatRules.Value(sample, rule) <= limit)
                    { window.Clear(); continue; }
                    if (window.Count == 3) window.RemoveAt(0);
                    window.Add(sample);
                    if (window.Count < 3) continue;
                    var previous = State.Alerts.LastOrDefault(a => a.Rule == rule && string.Equals(a.Sample.Uuid, sample.Uuid, StringComparison.OrdinalIgnoreCase));
                    if (previous != null && (previous.Decision == "pending" || previous.Session == snapshot.Session
                        && (time - AntiCheatSnapshot.Timestamp(previous.Sample.CapturedUtc)).TotalSeconds < 30)) continue;
                    if (State.Alerts.Count >= 500)
                    {
                        var reviewed = State.Alerts.FirstOrDefault(a => a.Decision != "pending");
                        if (reviewed == null) throw new InvalidOperationException(AppLanguage.Text("Review backlog is full (500 alerts). Review existing alerts before continuing.", "La file de revue est pleine (500 alertes). Examinez les alertes existantes avant de continuer."));
                        State.Alerts.Remove(reviewed);
                    }
                    State.Alerts.Add(new AntiCheatAlert { Id = Guid.NewGuid().ToString("D"), Session = snapshot.Session, Source = snapshot.Source,
                        Sample = sample, Evidence = window.ToList(), Rule = rule, Limit = limit, Decision = "pending", ReviewedUtc = "", Note = "" });
                    changed = true;
                }
            }
            return changed;
        }
    }

    internal sealed class AntiCheatEndpoint
    {
        internal readonly string Directory;
        internal readonly string Key;
        private readonly ConnectionInfo connection;
        internal AntiCheatEndpoint(string directory)
        {
            if (string.IsNullOrEmpty(directory) || directory.TrimEnd('/').Length == 0 || !directory.StartsWith("/", StringComparison.Ordinal) || directory.Contains("\\")
                || directory.Any(char.IsControl) || directory.Split('/').Any(p => p == "." || p == "..")) throw new ArgumentException("Invalid remote directory.");
            Directory = directory.TrimEnd('/');
            connection = new ConnectionInfo(Form_connection.IP, Form_connection.Nom_serveur,
                new PasswordAuthenticationMethod(Form_connection.Nom_serveur, Form_connection.MotDePasseGlobal)) { Timeout = TimeSpan.FromSeconds(10) };
            string identity = "ubuntu|" + connection.Host + "|" + connection.Username + "|" + Directory;
            using (var hash = SHA256.Create()) Key = BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(identity))).Replace("-", "").ToLowerInvariant();
        }
        private static byte[] ReadBounded(Stream stream, int limit)
        {
            using (var output = new MemoryStream())
            {
                var buffer = new byte[8192]; int count;
                while ((count = stream.Read(buffer, 0, buffer.Length)) > 0)
                { if (output.Length + count > limit) throw new InvalidDataException(AppLanguage.Text("Collector file is too large.", "Fichier du collecteur trop volumineux.")); output.Write(buffer, 0, count); }
                return output.ToArray();
            }
        }
        internal static T Decode<T>(byte[] bytes)
        {
            using (var stream = new MemoryStream(bytes, false)) return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(stream);
        }
        internal static string MissingCollectorMessage { get { return AppLanguage.Text("Collector not found. Install a compatible collector and restart the server.", "Collecteur introuvable. Installez un collecteur compatible et redémarrez le serveur."); } }
        internal AntiCheatSnapshot Read()
        {
            byte[] bytes;
            using (var lease = SshHub.Sftp(connection, 10))
            {
                var sftp = lease.Client;
                string path = Directory + "/serverhome-anticheat/snapshot.json";
                // An uninstalled collector is an expected unavailable state, not a failed SSH operation.
                if (!sftp.Exists(path)) return null;
                using (var stream = sftp.OpenRead(path)) bytes = ReadBounded(stream, 2 * 1024 * 1024);
            }
            var snapshot = Decode<AntiCheatSnapshot>(bytes);
            if (snapshot == null) throw new InvalidDataException(AppLanguage.Text("Empty collector snapshot.", "Mesures du collecteur vides."));
            return snapshot;
        }
        internal ConnectionInfo Connection { get { return connection; } }
        internal void CheckRemoteIdentity()
        {
            if (connection.Host != Form_connection.IP || connection.Username != Form_connection.Nom_serveur)
                throw new InvalidOperationException(AppLanguage.Text("SSH identity changed. Reopen the server window before installing.", "L’identité SSH a changé. Rouvrez la fenêtre serveur avant l’installation."));
        }
    }

    internal sealed class AntiCheatMonitor : IDisposable
    {
        internal readonly AntiCheatEndpoint Endpoint;
        internal AntiCheatEngine Engine { get; private set; }
        internal AntiCheatSnapshot Snapshot { get; private set; }
        internal string Status { get; private set; }
        internal event EventHandler Changed;
        private readonly Timer timer = new Timer { Interval = 1500 };
        private bool busy, disposed;
        private int failures;
        internal readonly AntiCheatBaseline Baseline;
        internal readonly AntiCheatAdvanced Advanced = new AntiCheatAdvanced();
        internal readonly AntiCheatJournal Journal;
        internal readonly AntiCheatRegister Register;
        internal readonly AntiCheatClearance Clearance;
        private DateTime lastInventoryScan = DateTime.UtcNow.AddMinutes(-4), lastObserve = DateTime.MinValue, lastRegisterFlush = DateTime.UtcNow;
        private bool inventoryBusy;
        internal static readonly int[] AutoChoices = { 0, 3, 5, 10, 15, 30, 60 };
        internal int AutoMinutes { get; private set; } = 10;
        private volatile string autoStatus, notice;
        private DateTime lastAuto = DateTime.MinValue;
        private bool autoBusy;
        private readonly Dictionary<string, int> notified = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        internal bool Recording
        {
            get { return recording; }
            set { bool was = recording; recording = value; if (was && !value) Task.Run(() => Baseline.Flush(true)); }
        }
        private bool recording;
        private string revision;
        private string lastError;
        internal AntiCheatMonitor(AntiCheatEndpoint endpoint)
        {
            Endpoint = endpoint;
            AntiCheatState state = new AntiCheatState();
            using (var store = new AntiCheatStore(endpoint))
            {
                string legacy = Path.Combine(AppDataPaths.Settings, "anticheat-");
                store.ImportLegacy(AntiCheatStore.StateFile, legacy + endpoint.Key + ".json", 2 * 1024 * 1024);
                store.ImportLegacy(AntiCheatStore.JournalFile, legacy + "journal-" + endpoint.Key + ".log", 16L * 1024 * 1024);
                store.ImportLegacy(AntiCheatStore.BaselineFile, legacy + "baseline-" + endpoint.Key + ".csv", 21L * 1024 * 1024);
                byte[] bytes = store.Read(AntiCheatStore.StateFile, 2 * 1024 * 1024);
                if (bytes != null)
                {
                    state = AntiCheatEndpoint.Decode<AntiCheatState>(bytes);
                    ValidateState(state);
                    revision = Fingerprint(bytes);
                }
                Baseline = new AntiCheatBaseline(endpoint, store);
                Journal = new AntiCheatJournal(endpoint, store);
                Register = new AntiCheatRegister(endpoint, store);
                Clearance = new AntiCheatClearance(endpoint, store);
                byte[] auto = store.Read(AntiCheatStore.AutoFile, 256);
                int minutes;
                if (auto != null)
                {
                    string text = Encoding.UTF8.GetString(auto).Trim();
                    if (text.StartsWith("minutes=", StringComparison.Ordinal) && int.TryParse(text.Substring(8).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out minutes)
                        && Array.IndexOf(AutoChoices, minutes) >= 0) AutoMinutes = minutes;
                }
            }
            Engine = new AntiCheatEngine(state);
            Status = AppLanguage.Text("Collector not checked yet.", "Collecteur pas encore vérifié.");
            timer.Tick += async (sender, e) => await PollAsync();
        }
        private static void ValidateState(AntiCheatState state)
        {
            if (state == null || state.Schema != 1 || state.Rules == null || state.Alerts == null || state.Alerts.Count > 500)
                throw new InvalidDataException(AppLanguage.Text("Invalid anti-cheat state.", "Données anti-cheat invalides."));
            state.Rules.Validate();
            var ids = new HashSet<string>();
            foreach (var alert in state.Alerts)
            {
                Guid id;
                if (alert == null || !Guid.TryParseExact(alert.Id, "D", out id) || !ids.Add(alert.Id) || alert.Rule < 0 || alert.Rule > 2
                    || alert.Sample == null || alert.Evidence == null || alert.Evidence.Count != 3 || alert.Note == null || alert.Note.Length > 500 || alert.ReviewedUtc == null
                    || (alert.Decision != "pending" && alert.Decision != "normal" && alert.Decision != "suspect")) throw new InvalidDataException(AppLanguage.Text("Invalid anti-cheat review.", "Revue anti-cheat invalide."));
                DateTime time = AntiCheatSnapshot.Timestamp(alert.Sample.CapturedUtc);
                new AntiCheatSnapshot { Schema = 1, Session = alert.Session, Source = alert.Source, GeneratedUtc = alert.Sample.CapturedUtc,
                    Players = new List<AntiCheatSample> { alert.Sample } }.Validate(time);
                new AntiCheatRules { Movement = alert.Limit }.Validate();
                if (alert.Limit == 0) throw new InvalidDataException(AppLanguage.Text("Invalid anti-cheat evidence threshold.", "Seuil des preuves anti-cheat invalide."));
                long previousSequence = alert.Sample.Sequence - 3;
                DateTime previousTime = DateTime.MinValue;
                foreach (var item in alert.Evidence)
                {
                    if (item == null || !string.Equals(item.Uuid, alert.Sample.Uuid, StringComparison.OrdinalIgnoreCase)
                        || item.Sequence != ++previousSequence || !AntiCheatRules.Available(item, alert.Rule) || item.Exempt
                        || AntiCheatRules.Value(item, alert.Rule) <= alert.Limit || item.Ticks / item.Seconds < 18 || item.Ticks / item.Seconds > 22)
                        throw new InvalidDataException(AppLanguage.Text("Invalid anti-cheat evidence interval.", "Intervalle de preuve anti-cheat invalide."));
                    DateTime captured = AntiCheatSnapshot.Timestamp(item.CapturedUtc);
                    new AntiCheatSnapshot { Schema = 1, Session = alert.Session, Source = alert.Source, GeneratedUtc = item.CapturedUtc,
                        Players = new List<AntiCheatSample> { item } }.Validate(captured);
                    if (captured <= previousTime || previousTime != DateTime.MinValue && (captured - previousTime).TotalSeconds > 6)
                        throw new InvalidDataException(AppLanguage.Text("Invalid anti-cheat evidence sequence.", "Séquence des preuves anti-cheat invalide."));
                    previousTime = captured;
                }
                if (previousTime != time) throw new InvalidDataException(AppLanguage.Text("Anti-cheat evidence does not match the alert.", "Les preuves anti-cheat ne correspondent pas à l’alerte."));
                if (alert.Decision != "pending") AntiCheatSnapshot.Timestamp(alert.ReviewedUtc);
            }
        }
        internal static AntiCheatMonitor Attach(Form owner, AntiCheatEndpoint endpoint, params ListBox[] lists)
        {
            try
            {
                var monitor = new AntiCheatMonitor(endpoint);
                foreach (var list in lists) monitor.BindPlayerList(list);
                monitor.Changed += (sender, e) => { foreach (var list in lists) if (!list.IsDisposed) list.Invalidate(); };
                owner.VisibleChanged += (sender, e) => { if (owner.Visible) monitor.Start(); else monitor.Stop(); };
                owner.FormClosed += (sender, e) => monitor.Dispose();
                return monitor;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is SerializationException || ex is InvalidDataException)
            {
                Form_connection.LogToFile("Anti-cheat initialization failed: " + ex.Message);
                MessageBox.Show(owner, AppLanguage.Text("Anti-cheat could not be opened. Existing review data was not overwritten: ", "Impossible d’ouvrir l’anti-cheat. Les données de revue existantes n’ont pas été écrasées : ") + ex.Message,
                    "Anti-cheat", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return null;
            }
        }
        internal void Start() { if (!disposed) timer.Start(); }
        internal void Stop() { if (!disposed) timer.Stop(); }
        internal async Task PollAsync()
        {
            if (busy || disposed) return;
            busy = true;
            try
            {
                // SSH occupé ou serveur en cours de mise à jour : l'échec est géré dans la tâche, sans exception non gérée.
                var read = await Task.Run(() =>
                {
                    try { return Tuple.Create(Endpoint.Read(), (Exception)null); }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is SerializationException
                        || ex is Renci.SshNet.Common.SshException || ex is System.Net.Sockets.SocketException || ex is InvalidOperationException)
                    { return Tuple.Create((AntiCheatSnapshot)null, ex); }
                });
                if (disposed) return;
                if (read.Item2 != null)
                {
                    failures++;
                    SetUnavailable(read.Item2.Message);
                    return;
                }
                failures = 0;
                var snapshot = read.Item1;
                if (snapshot == null)
                {
                    SetUnavailable(AntiCheatEndpoint.MissingCollectorMessage);
                    return;
                }
                var previousAlerts = Engine.State.Alerts.ToList();
                try { if (Engine.Accept(snapshot, DateTime.UtcNow)) Save(); }
                catch { Engine.State.Alerts = previousAlerts; throw; }
                Snapshot = snapshot;
                Advanced.Accept(snapshot);
                Journal.Append(Advanced.TakePending());
                ObserveRegister();
                ScheduleInventoryScan(snapshot);
                ScheduleAutoCheck(snapshot);
                if (Recording)
                {
                    if (!Baseline.Append(snapshot))
                    { Recording = false; Form_connection.LogToFile("Anti-cheat calibration recording stopped: size limit reached."); }
                    else if (!await Task.Run(() => Baseline.Flush(false)))
                    { Recording = false; Form_connection.LogToFile("Anti-cheat calibration recording stopped: the server storage is unavailable."); }
                }
                Status = snapshot.Source + " | " + AppLanguage.Text("Live measurements; review only, no automatic sanctions.", "Mesures en direct ; revue uniquement, aucune sanction automatique.");
                if (Engine.State.Rules.Movement == 0 && Engine.State.Rules.Combat == 0 && Engine.State.Rules.Elytra == 0)
                    Status += " " + AppLanguage.Text("Detection disabled: configure thresholds first.", "Détection désactivée : configurez d’abord les seuils.");
                if (autoStatus != null) Status += " | " + autoStatus;
                if (notice != null) Status += " | " + notice;
                lastError = null;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is SerializationException
                || ex is Renci.SshNet.Common.SshException || ex is System.Net.Sockets.SocketException || ex is InvalidOperationException)
            {
                if (disposed) return;
                failures++;
                SetUnavailable(ex.Message);
            }
            finally
            {
                busy = false;
                // Après des échecs consécutifs, on espace les tentatives (jusqu'à 15 s) pour ne pas saturer le SSH pendant une mise à jour.
                if (!disposed) timer.Interval = failures == 0 ? 1500 : Math.Min(15000, 1500 * (1 << Math.Min(failures, 4)));
                if (!disposed) Changed?.Invoke(this, EventArgs.Empty);
            }
        }
        private void SetUnavailable(string message)
        {
            Snapshot = null; Engine.Reset(); Advanced.Reset();
            Status = AppLanguage.Text("Anti-cheat unavailable: ", "Anti-cheat indisponible : ") + message;
            if (lastError != message) Form_connection.LogToFile("Anti-cheat: " + message);
            lastError = message;
        }
        private static string Fingerprint(byte[] bytes)
        { using (var sha = SHA256.Create()) return Convert.ToBase64String(sha.ComputeHash(bytes)); }
        private void Save()
        {
            using (var mutex = new System.Threading.Mutex(false, @"Local\ServerHome.AntiCheat." + Endpoint.Key))
            {
                bool held = false;
                try
                {
                    try { held = mutex.WaitOne(TimeSpan.FromSeconds(2)); }
                    catch (System.Threading.AbandonedMutexException) { held = true; }
                    if (!held) throw new IOException(AppLanguage.Text("Anti-cheat review storage is busy.", "Le stockage de revue anti-cheat est occupé."));
                    byte[] bytes;
                    using (var stream = new MemoryStream())
                    {
                        new DataContractJsonSerializer(typeof(AntiCheatState)).WriteObject(stream, Engine.State);
                        if (stream.Length > 2 * 1024 * 1024) throw new InvalidDataException(AppLanguage.Text("Anti-cheat state exceeds its size limit.", "Les données anti-cheat dépassent leur limite de taille."));
                        bytes = stream.ToArray();
                    }
                    using (var store = new AntiCheatStore(Endpoint))
                    {
                        byte[] current = store.Read(AntiCheatStore.StateFile, 2 * 1024 * 1024);
                        string actual = current != null ? Fingerprint(current) : null;
                        if (actual != revision) throw new IOException(AppLanguage.Text("Review data changed in another window. Reopen this server window before saving.", "Les données de revue ont changé dans une autre fenêtre. Rouvrez cette fenêtre serveur avant d’enregistrer."));
                        store.Write(AntiCheatStore.StateFile, bytes);
                    }
                    revision = Fingerprint(bytes);
                }
                finally { if (held) mutex.ReleaseMutex(); }
            }
        }
        internal void Configure(AntiCheatRules rules)
        {
            rules.Validate(); var old = Engine.State.Rules; Engine.State.Rules = rules;
            try { Save(); } catch { Engine.State.Rules = old; throw; }
            Engine.Reset(); Changed?.Invoke(this, EventArgs.Empty);
        }
        internal void Review(AntiCheatAlert alert, string decision, string note)
        {
            if (!Engine.State.Alerts.Contains(alert) || (decision != "normal" && decision != "suspect") || note == null || note.Length > 500)
                throw new ArgumentException(AppLanguage.Text("Invalid review.", "Revue invalide."));
            string old = alert.Decision, oldTime = alert.ReviewedUtc, oldNote = alert.Note;
            alert.Decision = decision; alert.ReviewedUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture); alert.Note = note;
            try { Save(); } catch { alert.Decision = old; alert.ReviewedUtc = oldTime; alert.Note = oldNote; throw; }
            Changed?.Invoke(this, EventArgs.Empty);
        }
        private readonly Dictionary<string, string> knownPlayers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        internal void SetKnownPlayers(Dictionary<string, string> players)
        { knownPlayers.Clear(); foreach (var pair in players) knownPlayers.Add(pair.Key, pair.Value); }
        private string ResolveUuid(string name)
        {
            var live = Snapshot?.Players.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            if (live != null) return live.Uuid;
            string uuid; return knownPlayers.TryGetValue(name, out uuid) ? uuid : null;
        }
        internal bool Flagged(string name)
        {
            string uuid = ResolveUuid(name);
            var verdict = Clearance.Get(name);
            if (verdict != null && verdict.Cheater) return true;
            if (uuid == null) return false;
            DateTime? cutoff = Clearance.Cutoff(name);
            if (cutoff != null)
                return Advanced.Events.Any(e => string.Equals(e.Uuid, uuid, StringComparison.OrdinalIgnoreCase) && e.Time > cutoff.Value)
                    || Journal.Entries.Any(e => string.Equals(e.Uuid, uuid, StringComparison.OrdinalIgnoreCase) && e.Time > cutoff.Value && DateTime.UtcNow - e.Time <= TimeSpan.FromHours(24))
                    || Engine.State.Alerts.Any(a => a.Decision != "normal" && string.Equals(a.Sample.Uuid, uuid, StringComparison.OrdinalIgnoreCase) && AntiCheatSnapshot.Timestamp(a.Sample.CapturedUtc) > cutoff.Value);
            return Engine.State.Alerts.Any(a => a.Decision != "normal" && string.Equals(a.Sample.Uuid, uuid, StringComparison.OrdinalIgnoreCase)) || Advanced.HasEvents(uuid) || Journal.HasRecent(uuid, TimeSpan.FromHours(24));
        }
        internal void ClearPlayer(string name, string note, bool cheater = false)
        {
            Clearance.Clear(name, note, cheater);
            if (cheater) notified[name] = AntiCheatFusion.MaxTier; else notified.Remove(name);
            Changed?.Invoke(this, EventArgs.Empty);
        }
        internal void UnclearPlayer(string name)
        {
            Clearance.Remove(name); notified.Remove(name);
            Changed?.Invoke(this, EventArgs.Empty);
        }
        internal string Dossier(string name)
        {
            Func<string, bool> same = n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase);
            string server = Endpoint.Directory.TrimEnd('/'); server = server.Substring(server.LastIndexOf('/') + 1);
            var events = Journal.Entries.Concat(Advanced.Events).Where(e => same(e.Name)).GroupBy(e => e.Time.Ticks + "|" + e.Kind).Select(g => g.First());
            return AntiCheatDossier.Build(server, name, Suspicions().FirstOrDefault(s => same(s.Name)), Register.Suspects().FirstOrDefault(s => same(s.Name)), Clearance.Get(name),
                Register.Signals().Where(s => same(s.Name)), events, Engine.State.Alerts.Where(a => same(a.Sample.Name)).Reverse());
        }
        internal void SetAutoMinutes(int minutes)
        {
            if (Array.IndexOf(AutoChoices, minutes) < 0) throw new ArgumentException(AppLanguage.Text("Invalid interval.", "Intervalle invalide."));
            using (var store = new AntiCheatStore(Endpoint)) store.Write(AntiCheatStore.AutoFile, Encoding.UTF8.GetBytes("minutes=" + minutes.ToString(CultureInfo.InvariantCulture) + "\n"));
            AutoMinutes = minutes; lastAuto = DateTime.MinValue; autoStatus = null;
            Changed?.Invoke(this, EventArgs.Empty);
        }
        // Contrôle automatique périodique tant que le serveur est en ligne (collecteur qui répond) : logs récents, statistiques, comptes liés.
        private void ScheduleAutoCheck(AntiCheatSnapshot snapshot)
        {
            if (AutoMinutes == 0 || autoBusy || disposed || snapshot == null || DateTime.UtcNow - lastAuto < TimeSpan.FromMinutes(AutoMinutes)) return;
            lastAuto = DateTime.UtcNow; autoBusy = true;
            Task.Run(() =>
            {
                try
                {
                    Endpoint.CheckRemoteIdentity();
                    var findings = new List<AntiCheatSignal>();
                    AntiCheatAnalysis.Run(Endpoint, findings, true);
                    Register.Add(findings);
                    Register.Flush(false);
                    autoStatus = AppLanguage.Text("Auto check ", "Contrôle auto ") + DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture) + " (" + findings.Count + ")";
                }
                catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException || ex is InvalidOperationException
                    || ex is SerializationException || ex is Renci.SshNet.Common.SshException || ex is System.Net.Sockets.SocketException)
                {
                    Form_connection.LogToFile("Anti-cheat automatic check failed: " + ex.Message);
                    autoStatus = AppLanguage.Text("Auto check failed", "Contrôle auto en échec");
                }
                finally { autoBusy = false; }
            });
        }
        private void ObserveRegister()
        {
            DateTime now = DateTime.UtcNow;
            if (now - lastObserve < TimeSpan.FromSeconds(20)) return;
            lastObserve = now;
            var current = Suspicions(false);
            Register.Observe(current, now);
            foreach (var s in current)
            {
                int known;
                if (s.Tier < 2 || (notified.TryGetValue(s.Name, out known) && known >= s.Tier)) continue;
                notified[s.Name] = s.Tier;
                string cheats = s.Cheats.Count > 0 ? " (" + string.Join(", ", s.Cheats) + ")" : "";
                notice = s.TierLabel + " : " + s.Name + cheats + " " + DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture);
                Form_connection.LogToFile("Anti-cheat: " + notice);
                AlertCenter.Notify(Endpoint.Directory.TrimEnd('/').Substring(Endpoint.Directory.TrimEnd('/').LastIndexOf('/') + 1), "cheat", "warning", notice, s.Name);
            }
            if (now - lastRegisterFlush < TimeSpan.FromMinutes(2)) return;
            lastRegisterFlush = now;
            Task.Run(() => Register.Flush(false));
        }
        // Relit les fichiers playerdata des joueurs en ligne (au plus toutes les 5 minutes) : objets impossibles, piles et enchantements hors limites, gains non expliqués.
        private void ScheduleInventoryScan(AntiCheatSnapshot snapshot)
        {
            if (AutoMinutes == 0 || inventoryBusy || disposed || DateTime.UtcNow - lastInventoryScan < TimeSpan.FromMinutes(Math.Min(5, AutoMinutes))) return;
            var players = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in snapshot.Players)
                if (!string.IsNullOrEmpty(p.Uuid) && !string.IsNullOrEmpty(p.Name) && !players.ContainsKey(p.Uuid)) players[p.Uuid] = p.Name;
            if (players.Count == 0) return;
            lastInventoryScan = DateTime.UtcNow; inventoryBusy = true;
            Task.Run(() =>
            {
                try
                {
                    using (var sftp = new SftpClient(Endpoint.Connection) { OperationTimeout = TimeSpan.FromSeconds(15) })
                    using (var store = new AntiCheatStore(Endpoint))
                    {
                        sftp.Connect();
                        string world = PlayerInformationDialog.ReadWorldName(sftp, Endpoint.Directory);
                        int inspected;
                        var signals = AntiCheatInventory.Scan(sftp, store, Endpoint.Directory, world, players, false, out inspected);
                        if (signals.Count > 0) Register.Add(signals);
                    }
                    Register.Flush(false);
                }
                catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is Renci.SshNet.Common.SshException || ex is System.Net.Sockets.SocketException || ex is InvalidOperationException)
                { Form_connection.LogToFile("Anti-cheat inventory scan failed: " + ex.Message); }
                finally { inventoryBusy = false; }
            });
        }
        // withVerdicts = false : niveau calculé seul, pour que le verdict manuel ne soit pas enregistré comme un pic dans l’historique.
        internal List<AntiCheatSuspicion> Suspicions(bool withVerdicts = true)
        {
            var signals = Register.Signals();
            foreach (var alert in Engine.State.Alerts.Where(a => a.Decision != "normal"))
            {
                bool suspect = alert.Decision == "suspect";
                signals.Add(new AntiCheatSignal
                {
                    Name = alert.Sample.Name, Uuid = alert.Sample.Uuid, Key = "alert-" + alert.Rule, Label = AntiCheatRules.Label(alert.Rule),
                    Category = alert.Rule == 1 ? "combat" : "movement", Weight = suspect ? 5 : 3,
                    Time = AntiCheatSnapshot.Timestamp(alert.Sample.CapturedUtc), HalfLifeMinutes = suspect ? 0 : 360
                });
            }
            foreach (var item in Advanced.Events)
                signals.Add(new AntiCheatSignal
                {
                    Name = item.Name, Uuid = item.Uuid, Key = item.Kind, Label = AntiCheatAdvancedEvent.Label(item.Kind),
                    Category = AntiCheatFusion.Category(item.Kind), Weight = AntiCheatFusion.Weight(item.Kind), Time = item.Time, HalfLifeMinutes = 15
                });
            signals.AddRange(Journal.Repeats(DateTime.UtcNow));
            signals.AddRange(Register.Repeats(DateTime.UtcNow));
            foreach (var signal in signals.Where(s => string.IsNullOrEmpty(s.Uuid) && s.Name != null))
            { string uuid = ResolveUuid(signal.Name); if (uuid != null) signal.Uuid = uuid; }
            // Joueur innocenté : on ignore ce qui précède, la récidive et les constats cumulés sur tout le temps de jeu.
            signals.RemoveAll(s =>
            {
                DateTime? cutoff = Clearance.Cutoff(s.Name);
                return cutoff != null && (s.Time <= cutoff.Value || AntiCheatRegister.IsCumulative(s.Key) || (s.Key != null && s.Key.StartsWith("recidive:", StringComparison.Ordinal)));
            });
            var result = AntiCheatFusion.Compute(signals, DateTime.UtcNow);
            foreach (var verdict in withVerdicts ? Clearance.All().Where(e => e.Cheater) : Enumerable.Empty<AntiCheatClearance.Entry>())
            {
                var item = result.FirstOrDefault(s => string.Equals(s.Name, verdict.Name, StringComparison.OrdinalIgnoreCase));
                if (item == null) { item = new AntiCheatSuspicion { Name = verdict.Name, Uuid = ResolveUuid(verdict.Name) }; result.Add(item); }
                item.Tier = AntiCheatFusion.MaxTier; item.Score = Math.Max(item.Score, AntiCheatFusion.CheaterScore);
                item.Reasons.Insert(0, AppLanguage.Text("Confirmed cheater by the administrator on ", "Tricheur confirmé par l’administrateur le ") + verdict.Time.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + (string.IsNullOrEmpty(verdict.Note) ? "" : " (" + verdict.Note + ")"));
            }
            return result.OrderByDescending(s => s.Score).ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }
        internal void BindPlayerList(ListBox list)
        {
            list.DrawMode = DrawMode.OwnerDrawFixed;
            list.Cursor = Cursors.Hand;
            list.ItemHeight = Math.Max(list.ItemHeight, TextRenderer.MeasureText("Ag", list.Font).Height + 2);
            list.FontChanged += (sender, e) => list.ItemHeight = TextRenderer.MeasureText("Ag", list.Font).Height + 2;
            list.DrawItem += (sender, e) =>
            {
                e.DrawBackground(); if (e.Index < 0) return;
                string value = Convert.ToString(list.Items[e.Index], CultureInfo.CurrentCulture);
                string name = value.Split(' ')[0];
                bool flagged = Flagged(name);
                if (flagged && (e.State & DrawItemState.Selected) != 0) e.Graphics.FillRectangle(Brushes.MistyRose, e.Bounds);
                TextRenderer.DrawText(e.Graphics, value, e.Font, e.Bounds, flagged ? Color.Firebrick : e.ForeColor, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
                e.DrawFocusRectangle();
            };
            list.MouseClick += (sender, e) =>
            {
                int index = list.IndexFromPoint(e.Location); if (index < 0) return;
                string name = Convert.ToString(list.Items[index], CultureInfo.CurrentCulture).Split(' ')[0];
                string uuid = ResolveUuid(name);
                if (uuid == null) { MessageBox.Show(list.FindForm(), AppLanguage.Text("Player UUID is unavailable. Refresh player data first.", "L’UUID du joueur est indisponible. Actualisez d’abord les données joueurs."), "Anti-cheat"); return; }
                using (var dialog = new AntiCheatDialog(this, uuid)) dialog.ShowDialog(list.FindForm());
            };
        }
        public void Dispose() { disposed = true; timer.Dispose(); Baseline.Flush(true); Register.Flush(false); }
    }

    internal sealed class AntiCheatDialog : Form
    {
        private readonly AntiCheatMonitor monitor;
        private readonly DataGridView grid = new DataGridView { Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, SelectionMode = DataGridViewSelectionMode.FullRowSelect, MultiSelect = false, RowHeadersVisible = false };
        private readonly RichTextBox evidence = new RichTextBox { Dock = DockStyle.Fill, ReadOnly = true, DetectUrls = false };
        private readonly DataGridView advancedGrid = new DataGridView { Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, SelectionMode = DataGridViewSelectionMode.FullRowSelect, MultiSelect = false, RowHeadersVisible = false };
        private readonly Label advancedInfo = new Label { AutoSize = true, MaximumSize = new Size(980, 0), Padding = new Padding(8) };
        private readonly DataGridView suspicionGrid = new DataGridView { Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, SelectionMode = DataGridViewSelectionMode.FullRowSelect, MultiSelect = false, RowHeadersVisible = false };
        private readonly Label suspicionInfo = new Label { AutoSize = true, MaximumSize = new Size(980, 0), Padding = new Padding(8) };
        private readonly DataGridView registerGrid = new DataGridView { Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, SelectionMode = DataGridViewSelectionMode.FullRowSelect, MultiSelect = false, RowHeadersVisible = false };
        private readonly Label registerInfo = new Label { AutoSize = true, MaximumSize = new Size(980, 0), Padding = new Padding(8) };
        private readonly Label status = new Label { Dock = DockStyle.Top, Height = 56, Padding = new Padding(8) };
        private readonly TextBox note = new TextBox { Width = 300, MaxLength = 500, AccessibleName = AppLanguage.Text("Review note", "Note de revue") };
        private readonly Dictionary<string, string> draftNotes = new Dictionary<string, string>();
        private string noteAlertId;
        private readonly string player;
        private bool updating;
        private bool installing;
        private readonly Dictionary<string, string> shown = new Dictionary<string, string>();
        // Vrai si le contenu affiché est identique : évite de reconstruire (et de faire bouger) l’interface à chaque cycle.
        private bool Unchanged(string slot, string key)
        {
            string old;
            if (shown.TryGetValue(slot, out old) && old == key) return true;
            shown[slot] = key;
            return false;
        }
        private static void SetText(Control control, string text) { if (control.Text != text) control.Text = text; }
        private static void FitInfo(Control host, Label label)
        {
            int width = Math.Max(300, host.ClientSize.Width - 24);
            if (label.MaximumSize.Width != width) label.MaximumSize = new Size(width, 0);
        }
        private static void RestoreScroll(DataGridView source, int top)
        {
            if (top < 0 || top >= source.Rows.Count) return;
            try { source.FirstDisplayedScrollingRowIndex = top; } catch (InvalidOperationException) { }
        }
        private static void Buffer(DataGridView source)
        {
            typeof(DataGridView).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).SetValue(source, true, null);
        }
        internal AntiCheatDialog(AntiCheatMonitor monitor, string player = null)
        {
            this.monitor = monitor; this.player = player;
            Text = AppLanguage.Text("Anti-cheat / manual review", "Anti-cheat / revue manuelle");
            ClientSize = new Size(1040, 740); MinimumSize = new Size(850, 650); StartPosition = FormStartPosition.CenterParent;
            grid.Columns.Add(new DataGridViewLinkColumn { Name = "Player", HeaderText = AppLanguage.Text("Player", "Joueur"), TrackVisitedState = false });
            grid.Columns.Add("Rule", AppLanguage.Text("Measurement / alert", "Mesure / alerte"));
            grid.Columns.Add("Time", AppLanguage.Text("Captured (UTC)", "Mesuré (UTC)"));
            grid.Columns.Add("Decision", AppLanguage.Text("Review", "Revue"));
            grid.SelectionChanged += (sender, e) => { if (!updating) ShowEvidence(); };
            grid.CellContentClick += (sender, e) => { if (e.RowIndex >= 0 && e.ColumnIndex == 0) ShowEvidence(); };
            var tabs = new TabControl { Dock = DockStyle.Fill };
            var reviews = new TabPage(AppLanguage.Text("Players and evidence", "Joueurs et indices"));
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 55)); layout.RowStyles.Add(new RowStyle(SizeType.Percent, 45));
            layout.Controls.Add(grid, 0, 0); layout.Controls.Add(evidence, 0, 1); reviews.Controls.Add(layout);
            var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 80, Padding = new Padding(8), AutoScroll = true };
            AddAction(actions, AppLanguage.Text("Normal (manual)", "Normal (manuel)"), () => Review("normal"));
            AddAction(actions, AppLanguage.Text("Suspicious (manual)", "Suspect (manuel)"), () => Review("suspect"));
            actions.Controls.Add(new Label { Text = AppLanguage.Text("Review note:", "Note de revue :"), AutoSize = true });
            actions.Controls.Add(note);
            note.TextChanged += (sender, e) => { if (noteAlertId != null) draftNotes[noteAlertId] = note.Text; };
            AddAction(actions, AppLanguage.Text("Saved player statistics", "Statistiques enregistrées"), OpenStatistics);
            AddAction(actions, AppLanguage.Text("Analyze logs and statistics...", "Analyser logs et statistiques..."), async () => await AnalyzeAsync());
            reviews.Controls.Add(actions);
            tabs.TabPages.Add(reviews);
            tabs.TabPages.Add(BuildAdvancedTab());
            tabs.TabPages.Add(BuildSuspicionTab());
            tabs.TabPages.Add(BuildRegisterTab());
            var settings = new TabPage(AppLanguage.Text("Configuration and collector", "Configuration et collecteur"));
            var options = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(12) };
            options.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(920, 0), Text = AppLanguage.Text(
                "Indicators are not proof. No automatic ban, kick or command. Calibrate thresholds on YOUR server: movement mechanics, mods, equipment and effects differ. 0 disables a rule. Three consecutive fresh intervals above the threshold are required; lag and exempt contexts are excluded. Hits are successful melee damage events, NOT clicks or packet attack speed. Elytra boost and modded flight may be legitimate. Monitoring runs only while this server window is open.",
                "Les indices ne sont pas des preuves. Aucun ban, kick ou commande automatique. Calibrez les seuils sur VOTRE serveur : mouvements, mods, équipement et effets diffèrent. 0 désactive une règle. Trois intervalles récents consécutifs au-dessus du seuil sont requis ; lag et contextes exemptés sont exclus. Les coups sont des dégâts de mêlée réussis, PAS des clics ni la vitesse des paquets d’attaque. Boosts en élytres et vols moddés peuvent être légitimes. La surveillance fonctionne uniquement lorsque cette fenêtre serveur est ouverte.") });
            var inputs = new List<NumericUpDown>();
            AddAutoCheck(options);
            for (int rule = 0; rule < 3; rule++)
            {
                options.Controls.Add(new Label { Text = AntiCheatRules.Label(rule), AutoSize = true });
                var input = new NumericUpDown { Minimum = 0, Maximum = 10000, DecimalPlaces = 2, Width = 180, Value = (decimal)monitor.Engine.State.Rules.Limit(rule) };
                inputs.Add(input); options.Controls.Add(input);
            }
            AddAction(options, AppLanguage.Text("Save thresholds", "Enregistrer les seuils"), () => Guard(() => monitor.Configure(new AntiCheatRules
                { Movement = (double)inputs[0].Value, Combat = (double)inputs[1].Value, Elytra = (double)inputs[2].Value })));
            AddCalibration(options, inputs);
            options.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(920, 0), Text = AppLanguage.Text(
                "Collector: Paper/Spigot/Purpur plugin or Fabric/Forge/NeoForge server mod, only for exact Minecraft versions declared by the bundled jars. Java and Fabric API requirements depend on the selected build. Vanilla needs a compatible platform first. Stop the server, back it up, install the matching jar and restart. No client mod required. Names, UUIDs and measurements stay in the server folder and local review file; no upload. Review history retains up to 500 alerts; oldest reviewed alerts are removed when full.",
                "Collecteur : plugin Paper/Spigot/Purpur ou mod serveur Fabric/Forge/NeoForge, uniquement pour les versions Minecraft exactes déclarées par les jars fournis. Les exigences Java et Fabric API dépendent du build choisi. Vanilla nécessite d’abord une plateforme compatible. Arrêtez le serveur, sauvegardez-le, installez le jar adapté puis redémarrez. Aucun mod client requis. Noms, UUID et mesures restent dans le dossier serveur et le fichier local de revue ; aucun envoi en ligne. L’historique conserve jusqu’à 500 alertes ; les plus anciennes déjà examinées sont retirées si nécessaire.") });
            AddAction(options, AppLanguage.Text("Available collector versions", "Versions des collecteurs disponibles"), () => Guard(() => MessageBox.Show(this,
                AntiCheatInstallation.DescribeBundledCollectors(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "AntiCheatCollectors")), Text, MessageBoxButtons.OK, MessageBoxIcon.Information)));
            AddAction(options, AppLanguage.Text("Install matching collector automatically...", "Installer automatiquement le collecteur adapté..."), async () => await InstallAsync()).Tag = UiTheme.InstallationAction;
            AddAction(options, AppLanguage.Text("Verify collector version and update...", "Vérifier la version du collecteur et mettre à jour..."), async () => await VerifyAsync()).Tag = UiTheme.InstallationAction;
            AddAction(options, AppLanguage.Text("Choose a custom collector...", "Choisir un collecteur personnalisé..."), async () => await InstallAsync(true)).Tag = UiTheme.InstallationAction;
            AddAction(options, AppLanguage.Text("Custom collector example", "Exemple de collecteur personnalisé"), () => MessageBox.Show(this, AppLanguage.Text(
                "Example: on Paper 1.21.1, edit and rebuild the supplied Paper collector sources with Java 21. Name your jar serverhome-anticheat-paper-custom.jar, back up and stop the server, then choose it using the custom collector button. Keep schema=1, loader=paper and minecraft=1.21.1 in its metadata, the required snapshot fields, true measurements and no automatic sanctions. Changing its filename alone does not make it compatible. Test on a separate server first. If a collector already exists, it is removed and replaced automatically while the server is stopped; review history is retained. Forge also requires qualified production mappings. To change detection sensitivity only, use the thresholds above: no jar changes needed.",
                "Exemple : sur Paper 1.21.1, modifiez et recompilez les sources du collecteur Paper fourni avec Java 21. Nommez le jar serverhome-anticheat-paper-custom.jar, sauvegardez et arrêtez le serveur, puis sélectionnez-le via le bouton personnalisé. Conservez schema=1, loader=paper et minecraft=1.21.1 dans les métadonnées, les champs obligatoires du snapshot, des mesures réelles et aucune sanction automatique. Changer son nom ne le rend pas compatible. Testez d’abord sur un serveur séparé. Si un collecteur existe, il est retiré et remplacé automatiquement à l’arrêt ; les revues sont conservées. Forge nécessite aussi des mappings de production qualifiés. Pour changer seulement la sensibilité, utilisez les seuils ci-dessus : aucun jar à modifier."), Text, MessageBoxButtons.OK, MessageBoxIcon.Information));
            options.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(920, 0), Text = AppLanguage.Text(
                "Optional: GrimAC supplies independent anti-cheat checks; CoreProtect records actions for investigation. They do not replace this collector; Grim's console alerts are read by the log analysis as an extra weighted signal. Without them, this manual review remains available. Without the collector, no live verdict is possible. Review Grim's own configured commands and setbacks before enabling it.",
                "Optionnel : GrimAC effectue ses propres contrôles anti-cheat ; CoreProtect enregistre les actions pour les enquêtes. Ils ne remplacent pas ce collecteur ; les alertes console de Grim sont lues par l’analyse des logs comme un signal supplémentaire pondéré. Sans eux, cette revue manuelle reste disponible. Sans collecteur, aucun verdict en direct n’est possible. Vérifiez commandes et corrections de position de Grim avant activation.") });
            foreach (string extension in new[] { "CoreProtect", "GrimAC" })
            {
                string selected = extension;
                AddAction(options, selected + AppLanguage.Text(" / setup...", " / configuration..."), () => Guard(() =>
                {
                    monitor.Endpoint.CheckRemoteIdentity();
                    using (var dialog = new CommandDashboard(monitor.Endpoint.Key, monitor.Endpoint.Directory, selected)) dialog.ShowDialog(this);
                }));
            }
            settings.Controls.Add(options); tabs.TabPages.Add(settings);
            foreach (TabPage page in tabs.TabPages) { page.UseVisualStyleBackColor = false; page.BackColor = Color.FromArgb(23, 29, 40); }
            foreach (var source in new[] { grid, advancedGrid, suspicionGrid, registerGrid }) { source.BackgroundColor = Color.FromArgb(34, 43, 58); Buffer(source); }
            Controls.Add(tabs); Controls.Add(status);
            monitor.Changed += OnChanged;
            Shown += async (sender, e) => { RefreshRows(); await monitor.PollAsync(); };
            FormClosed += (sender, e) => monitor.Changed -= OnChanged;
            FormClosing += (sender, e) => { if (installing && e.CloseReason == CloseReason.UserClosing) e.Cancel = true; };
            UiTheme.Apply(this);
        }
        private void AddAutoCheck(Control options)
        {
            options.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(920, 0), Text = AppLanguage.Text(
                "Automatic check: while the server answers (collector online) and this window is open, recent logs, statistics and linked accounts are re-analyzed at this interval, and player inventories are re-read every 5 minutes at most. New suspects appear in the status bar and in the Suspicion and Suspect register tabs. Read-only, no sanction.",
                "Contrôle automatique : tant que le serveur répond (collecteur en ligne) et que cette fenêtre est ouverte, les logs récents, les statistiques et les comptes liés sont réanalysés à cet intervalle, et les inventaires des joueurs relus toutes les 5 minutes au plus. Les nouveaux suspects apparaissent dans la barre d’état et dans les onglets Suspicion et Registre des suspects. Lecture seule, aucune sanction.") });
            var interval = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 180 };
            foreach (int minutes in AntiCheatMonitor.AutoChoices)
                interval.Items.Add(minutes == 0 ? AppLanguage.Text("Off", "Désactivé") : AppLanguage.Text("Every ", "Toutes les ") + minutes + " min");
            interval.SelectedIndex = Math.Max(0, Array.IndexOf(AntiCheatMonitor.AutoChoices, monitor.AutoMinutes));
            bool syncing = false;
            interval.SelectedIndexChanged += (sender, e) =>
            {
                if (syncing) return;
                Guard(() => monitor.SetAutoMinutes(AntiCheatMonitor.AutoChoices[interval.SelectedIndex]));
                syncing = true; interval.SelectedIndex = Math.Max(0, Array.IndexOf(AntiCheatMonitor.AutoChoices, monitor.AutoMinutes)); syncing = false;
            };
            options.Controls.Add(interval);
        }
        private void AddCalibration(Control options, List<NumericUpDown> inputs)
        {
            options.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(920, 0), Text = AppLanguage.Text(
                "Calibration: record live measurements of players you trust (stored in this server's anti-cheat folder on Ubuntu, uploaded every minute and when recording stops), then compute thresholds from their normal behavior. Reviewed-suspicious or pending players and the names listed below are excluded. Nothing is saved until you click Save thresholds.",
                "Calibrage : enregistrez les mesures en direct de joueurs de confiance (stockées dans le dossier anti-cheat de ce serveur sur Ubuntu, envoyées chaque minute et à l’arrêt de l’enregistrement), puis calculez des seuils d’après leur comportement normal. Les joueurs suspects ou à examiner et les noms indiqués ci-dessous sont exclus. Rien n’est enregistré tant que vous ne cliquez pas sur Enregistrer les seuils.") });
            var record = new CheckBox { AutoSize = true, Text = AppLanguage.Text("Record measurements for calibration", "Enregistrer les mesures pour le calibrage"), Checked = monitor.Recording };
            record.CheckedChanged += (sender, e) => monitor.Recording = record.Checked;
            options.Controls.Add(record);
            options.Controls.Add(new Label { Text = AppLanguage.Text("Players to exclude (cheaters or unsure, comma-separated):", "Joueurs à exclure (tricheurs ou incertains, séparés par des virgules) :"), AutoSize = true });
            var excluded = new TextBox { Width = 400 };
            options.Controls.Add(excluded);
            AddAction(options, AppLanguage.Text("Compute thresholds from recording", "Calculer les seuils depuis l’enregistrement"), () => Guard(() =>
            {
                var uuids = new HashSet<string>(monitor.Engine.State.Alerts.Where(a => a.Decision != "normal").Select(a => a.Sample.Uuid), StringComparer.OrdinalIgnoreCase);
                var names = new HashSet<string>(excluded.Text.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries).Select(n => n.Trim()), StringComparer.OrdinalIgnoreCase);
                int players;
                var stats = monitor.Baseline.Analyze(uuids, names, out players);
                var report = new StringBuilder();
                report.AppendLine(AppLanguage.Text("Players included: ", "Joueurs inclus : ") + players);
                for (int rule = 0; rule < 3; rule++)
                {
                    var s = stats[rule];
                    report.AppendLine().AppendLine(AntiCheatRules.Label(rule));
                    report.AppendLine(s.Count == 0 ? AppLanguage.Text("No data.", "Aucune donnée.")
                        : AppLanguage.Text("Samples", "Échantillons") + ": " + s.Count + " | median " + s.P50.ToString("0.##", CultureInfo.CurrentCulture)
                            + " | p99 " + s.P99.ToString("0.##", CultureInfo.CurrentCulture) + " | p99.9 " + s.P999.ToString("0.##", CultureInfo.CurrentCulture)
                            + " | max " + s.Max.ToString("0.##", CultureInfo.CurrentCulture));
                    if (s.Enough) { inputs[rule].Value = Math.Min(inputs[rule].Maximum, (decimal)s.Suggested); report.AppendLine(AppLanguage.Text("Suggested threshold: ", "Seuil suggéré : ") + s.Suggested.ToString("0.##", CultureInfo.CurrentCulture)); }
                    else report.AppendLine(AppLanguage.Text("Not enough data (300 samples minimum): threshold unchanged.", "Données insuffisantes (300 échantillons minimum) : seuil inchangé."));
                }
                report.AppendLine().Append(AppLanguage.Text("Suggestions are filled in above but not saved. Click Save thresholds to apply them.", "Les suggestions sont saisies ci-dessus mais pas enregistrées. Cliquez sur Enregistrer les seuils pour les appliquer."));
                MessageBox.Show(this, report.ToString(), Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }));
            AddAction(options, AppLanguage.Text("Delete recording", "Supprimer l’enregistrement"), () => Guard(() =>
            {
                if (MessageBox.Show(this, AppLanguage.Text("Delete the recorded calibration measurements?", "Supprimer les mesures de calibrage enregistrées ?"), Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                    monitor.Baseline.Clear();
            }));
        }
        private static Button AddAction(Control panel, string text, Action action)
        { var button = new Button { Text = text, AutoSize = true, MinimumSize = new Size(0, 36) }; button.Click += (sender, e) => action(); panel.Controls.Add(button); return button; }
        private void OnChanged(object sender, EventArgs e) { if (!IsDisposed) RefreshRows(); }
        private void RefreshRows()
        {
            SetText(status, monitor.Status);
            var alerts = monitor.Engine.State.Alerts.AsEnumerable().Reverse().Where(a => player == null || string.Equals(a.Sample.Uuid, player, StringComparison.OrdinalIgnoreCase)).ToList();
            var live = monitor.Snapshot == null ? new List<AntiCheatSample>() : monitor.Snapshot.Players.Where(p => player == null || string.Equals(p.Uuid, player, StringComparison.OrdinalIgnoreCase)).ToList();
            var rowsKey = new StringBuilder();
            foreach (var a in alerts) rowsKey.Append(a.Id).Append('|').Append(a.Decision).Append('|').Append(a.Note).Append('|').Append(a.ReviewedUtc).Append('\n');
            foreach (var s in live) rowsKey.Append(s.Uuid).Append('|').Append(s.CapturedUtc).Append('|').Append(s.Exempt).Append('\n');
            if (Unchanged("rows", rowsKey.ToString())) { RefreshAdvanced(); RefreshSuspicion(); ShowEvidence(); return; }
            updating = true;
            object selected = grid.CurrentRow?.Tag;
            string selectedId = (selected as AntiCheatAlert)?.Id ?? (selected as AntiCheatSample)?.Uuid;
            int top = grid.FirstDisplayedScrollingRowIndex;
            grid.Rows.Clear();
            foreach (var alert in alerts)
            {
                string decision = alert.Decision == "pending" ? AppLanguage.Text("To review", "À examiner") : alert.Decision == "normal" ? AppLanguage.Text("Normal (manual)", "Normal (manuel)") : AppLanguage.Text("Suspicious (manual)", "Suspect (manuel)");
                int index = grid.Rows.Add(alert.Sample.Name, AntiCheatRules.Label(alert.Rule), alert.Sample.CapturedUtc, decision);
                grid.Rows[index].Tag = alert;
                if (alert.Decision != "normal") { grid.Rows[index].DefaultCellStyle.ForeColor = Color.Firebrick; ((DataGridViewLinkCell)grid.Rows[index].Cells[0]).LinkColor = Color.Firebrick; }
                if (alert.Id == selectedId) grid.CurrentCell = grid.Rows[index].Cells[0];
            }
            foreach (var sample in live)
                {
                    int index = grid.Rows.Add(sample.Name, AppLanguage.Text("Live measurements", "Mesures en direct"), sample.CapturedUtc,
                        sample.Exempt ? AppLanguage.Text("Context excluded", "Contexte exclu") : AppLanguage.Text("Not a verdict", "Pas un verdict"));
                    grid.Rows[index].Tag = sample;
                    if (sample.Uuid == selectedId) grid.CurrentCell = grid.Rows[index].Cells[0];
                }
            RestoreScroll(grid, top);
            updating = false; RefreshAdvanced(); RefreshSuspicion(); ShowEvidence();
        }
        private TabPage BuildRegisterTab()
        {
            var page = new TabPage(AppLanguage.Text("Suspect register", "Registre des suspects"));
            registerGrid.Columns.Add("Player", AppLanguage.Text("Player", "Joueur"));
            registerGrid.Columns.Add("Status", AppLanguage.Text("Status", "Statut"));
            registerGrid.Columns.Add("Peak", AppLanguage.Text("Highest level", "Niveau le plus haut"));
            registerGrid.Columns.Add("Cheats", AppLanguage.Text("Suspected cheat", "Triche suspectée"));
            registerGrid.Columns.Add("First", AppLanguage.Text("First seen (UTC)", "Premier signalement (UTC)"));
            registerGrid.Columns.Add("Last", AppLanguage.Text("Last seen (UTC)", "Dernier signalement (UTC)"));
            registerGrid.Columns.Add("Reasons", AppLanguage.Text("Reasons at the peak", "Raisons au plus haut"));
            int[] weights = { 11, 12, 13, 14, 12, 12, 26 };
            for (int i = 0; i < weights.Length; i++) registerGrid.Columns[i].FillWeight = weights[i];
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize)); layout.RowStyles.Add(new RowStyle(SizeType.AutoSize)); layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.Controls.Add(registerInfo, 0, 0); layout.Controls.Add(BuildPlayerActions(registerGrid), 0, 1); layout.Controls.Add(registerGrid, 0, 2);
                        layout.SizeChanged += (sender, e) => FitInfo(layout, registerInfo);
            page.Controls.Add(layout);
            return page;
        }
        private Control BuildPlayerActions(DataGridView source)
        {
            var bar = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Padding = new Padding(4) };
            AddAction(bar, AppLanguage.Text("Player file...", "Dossier du joueur..."), () => { string name = SelectedPlayer(source); if (name != null) Guard(() => { using (var dialog = new AntiCheatReportDialog(monitor.Dossier(name), AppLanguage.Text("Player file: ", "Dossier du joueur : ") + name)) dialog.ShowDialog(this); }); });
            AddAction(bar, AppLanguage.Text("Mark as safe...", "Marquer comme sûr..."), () =>
            {
                string name = SelectedPlayer(source); if (name == null) return;
                string reason = PromptNote(AppLanguage.Text("Mark " + name + " as safe", "Marquer " + name + " comme sûr"), AppLanguage.Text(
                    "Past signals, repeats and statistics-based findings for this player will be ignored; only new live indicators count again. Optional note (why):",
                    "Les signaux passés, la récidive et les constats basés sur les statistiques de ce joueur seront ignorés ; seuls les nouveaux indicateurs en direct comptent à nouveau. Note facultative (pourquoi) :"));
                if (reason != null) Guard(() => monitor.ClearPlayer(name, reason));
            });
            AddAction(bar, AppLanguage.Text("Confirm cheater...", "Confirmer tricheur..."), () =>
            {
                string name = SelectedPlayer(source); if (name == null) return;
                string reason = PromptNote(AppLanguage.Text("Confirm " + name + " as a cheater", "Confirmer " + name + " comme tricheur"), AppLanguage.Text(
                    "Your verdict: the player is shown as Cheater regardless of the score, until you remove it. Nothing is sanctioned automatically. Optional note (evidence):",
                    "Votre verdict : le joueur apparaît comme Tricheur quel que soit le score, jusqu’à ce que vous le retiriez. Aucune sanction automatique. Note facultative (preuve) :"));
                if (reason != null) Guard(() => monitor.ClearPlayer(name, reason, true));
            });
            AddAction(bar, AppLanguage.Text("Remove verdict", "Retirer le verdict"), () => { string name = SelectedPlayer(source); if (name != null) Guard(() => monitor.UnclearPlayer(name)); });
            return bar;
        }
        private static Color TierColor(int tier, Color normal)
        { return tier >= 4 ? Color.Maroon : tier == 3 ? Color.Firebrick : tier == 2 ? Color.DarkOrange : tier == 1 ? Color.Goldenrod : normal; }
        private static string VerdictText(AntiCheatClearance.Entry entry)
        {
            return entry.Cheater ? AppLanguage.Text("Cheater confirmed ", "Tricheur confirmé le ") + entry.Time.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                : AppLanguage.Text("Safe since ", "Sûr depuis ") + entry.Time.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
        private string SelectedPlayer(DataGridView source)
        {
            string name = source.CurrentRow?.Cells[0].Value as string;
            if (name == null) MessageBox.Show(this, AppLanguage.Text("Select a player first.", "Sélectionnez d’abord un joueur."), Text);
            return name;
        }
        private string PromptNote(string caption, string prompt)
        {
            using (var form = new Form { Text = caption, ClientSize = new Size(500, 150), StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false })
            {
                var label = new Label { Text = prompt, Left = 12, Top = 10, Width = 476, Height = 52 };
                var box = new TextBox { Left = 12, Top = 68, Width = 476, MaxLength = 120 };
                var ok = new Button { Text = "OK", Left = 312, Top = 108, Width = 84, DialogResult = DialogResult.OK };
                var cancel = new Button { Text = AppLanguage.Text("Cancel", "Annuler"), Left = 404, Top = 108, Width = 84, DialogResult = DialogResult.Cancel };
                form.Controls.AddRange(new Control[] { label, box, ok, cancel });
                form.AcceptButton = ok; form.CancelButton = cancel;
                UiTheme.Apply(form);
                return form.ShowDialog(this) == DialogResult.OK ? box.Text : null;
            }
        }
        private static void Reselect(DataGridView grid, string name)
        {
            if (name == null) return;
            foreach (DataGridViewRow row in grid.Rows)
                if (string.Equals(row.Cells[0].Value as string, name, StringComparison.OrdinalIgnoreCase)) { grid.CurrentCell = row.Cells[0]; return; }
        }
        private void RefreshRegister()
        {
            string info = AppLanguage.Text(
                "Every player who reached a suspicion level, kept for 90 days in this server's anti-cheat folder on Ubuntu (suspects.log), with the highest level reached. Analysis findings are kept 30 days (signals.log). A review order only, never a verdict.",
                "Chaque joueur ayant atteint un niveau de suspicion, conservé 90 jours dans le dossier anti-cheat de ce serveur sur Ubuntu (suspects.log), avec le niveau le plus haut atteint. Les constats d’analyse sont gardés 30 jours (signals.log). Un ordre de revue, jamais un verdict.");
            string keep = registerGrid.CurrentRow?.Cells[0].Value as string;
            var rows = new List<KeyValuePair<object[], Color>>();
            var suspects = monitor.Register.Suspects();
            foreach (var item in suspects)
            {
                var cleared = monitor.Clearance.Get(item.Name);
                rows.Add(new KeyValuePair<object[], Color>(new object[] { item.Name, cleared != null ? VerdictText(cleared) : "", AntiCheatFusion.TierName(item.Tier) + " (" + item.Peak.ToString("0.0", CultureInfo.CurrentCulture) + ")", item.Cheats, item.First.ToString("u", CultureInfo.InvariantCulture), item.Last.ToString("u", CultureInfo.InvariantCulture), item.Reasons },
                    cleared != null && !cleared.Cheater ? Color.Gray : TierColor(item.Tier, registerGrid.ForeColor)));
            }
            foreach (var cleared in monitor.Clearance.All().Where(c => !suspects.Any(s => string.Equals(s.Name, c.Name, StringComparison.OrdinalIgnoreCase))))
                rows.Add(new KeyValuePair<object[], Color>(new object[] { cleared.Name, VerdictText(cleared), cleared.Cheater ? AntiCheatFusion.TierName(AntiCheatFusion.MaxTier) : "", "", "", "", cleared.Note }, cleared.Cheater ? Color.Maroon : Color.Gray));
            if (Unchanged("register", info + "\n" + string.Join("\n", rows.Select(r => string.Join("|", r.Key) + "|" + r.Value.ToArgb())))) return;
            SetText(registerInfo, info);
            int top = registerGrid.FirstDisplayedScrollingRowIndex;
            registerGrid.Rows.Clear();
            foreach (var row in rows)
            {
                int index = registerGrid.Rows.Add(row.Key);
                registerGrid.Rows[index].DefaultCellStyle.ForeColor = row.Value;
            }
            Reselect(registerGrid, keep);
            RestoreScroll(registerGrid, top);
        }
        private TabPage BuildSuspicionTab()
        {
            var page = new TabPage(AppLanguage.Text("Suspicion", "Suspicion"));
            suspicionGrid.Columns.Add("Player", AppLanguage.Text("Player", "Joueur"));
            suspicionGrid.Columns.Add("Score", AppLanguage.Text("Score", "Score"));
            suspicionGrid.Columns.Add("Level", AppLanguage.Text("Level", "Niveau"));
            suspicionGrid.Columns.Add("Suspected", AppLanguage.Text("Suspected cheat", "Triche suspectée"));
            suspicionGrid.Columns.Add("Reasons", AppLanguage.Text("Reasons", "Raisons"));
            suspicionGrid.Columns[0].FillWeight = 12; suspicionGrid.Columns[1].FillWeight = 7; suspicionGrid.Columns[2].FillWeight = 12; suspicionGrid.Columns[3].FillWeight = 20; suspicionGrid.Columns[4].FillWeight = 49;
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize)); layout.RowStyles.Add(new RowStyle(SizeType.AutoSize)); layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.Controls.Add(suspicionInfo, 0, 0); layout.Controls.Add(BuildPlayerActions(suspicionGrid), 0, 1); layout.Controls.Add(suspicionGrid, 0, 2);
                        layout.SizeChanged += (sender, e) => FitInfo(layout, suspicionInfo);
            page.Controls.Add(layout);
            return page;
        }
        private void RefreshSuspicion()
        {
            string info = AppLanguage.Text(
                "Ranks every online or analysed player by combining all signals: alerts, live indicators (fly, reach, angle, auto-click, constant speed, speed far above the others), log findings and the ore ratio from \"Analyze logs and statistics\". One isolated hint weighs little; several families (movement, combat, world) reinforce each other. Live indicators fade after about 15 minutes. Levels: Safe (nothing), Watch, Suspicious, Very suspicious, Cheater (score 12+, at least two families, and a proof such as an illegal item or a repeat offence, or four converging hints). Only you can confirm a cheater with the button below; nothing is ever sanctioned automatically.",
                "Classe chaque joueur en ligne ou analysé en croisant tous les signaux : alertes, indicateurs en direct (vol, portée, angle, auto-clic, vitesse constante, vitesse très supérieure aux autres), constats des logs et ratio de minerais de « Analyser logs et statistiques ». Un indice isolé pèse peu ; plusieurs familles (mouvement, combat, monde) se renforcent. Les indicateurs en direct s’estompent après environ 15 minutes. Niveaux : Sûr (rien), À surveiller, Suspect, Très suspect, Tricheur (score 12+, au moins deux familles, et une preuve comme un objet illégal ou une récidive, ou quatre indices convergents). Seul vous pouvez confirmer un tricheur avec le bouton ci-dessous ; aucune sanction n’est jamais automatique.");
            string keep = suspicionGrid.CurrentRow?.Cells[0].Value as string;
            var ranked = monitor.Suspicions().Where(s => s.Tier > 0).ToList();
            if (ranked.Count == 0)
                info += Environment.NewLine + AppLanguage.Text("No player reaches the watch level right now.", "Aucun joueur n’atteint le niveau de surveillance pour le moment.");
            else
                info += Environment.NewLine + string.Join(" · ", new[] { 4, 3, 2, 1 }.Select(t => AntiCheatFusion.TierName(t) + " : " + ranked.Count(s => s.Tier == t)));
            var key = new StringBuilder(info);
            foreach (var item in ranked)
                key.Append('\n').Append(item.Uuid).Append('|').Append(item.Name).Append('|').Append(item.Score.ToString("0.0", CultureInfo.CurrentCulture)).Append('|').Append(item.Tier).Append('|').Append(item.TierLabel).Append('|').Append(string.Join(", ", item.Cheats)).Append('|').Append(string.Join(" | ", item.Reasons));
            if (!Unchanged("suspicion", key.ToString()))
            {
                SetText(suspicionInfo, info);
                int top = suspicionGrid.FirstDisplayedScrollingRowIndex;
                suspicionGrid.Rows.Clear();
                foreach (var item in ranked)
                {
                    int index = suspicionGrid.Rows.Add(item.Name, item.Score.ToString("0.0", CultureInfo.CurrentCulture), item.TierLabel, string.Join(", ", item.Cheats), string.Join(" | ", item.Reasons));
                    var row = suspicionGrid.Rows[index];
                    row.DefaultCellStyle.ForeColor = TierColor(item.Tier, suspicionGrid.ForeColor);
                    if (item.Tier >= 4) row.DefaultCellStyle.BackColor = Color.MistyRose;
                    if (player != null && string.Equals(item.Uuid, player, StringComparison.OrdinalIgnoreCase)) row.DefaultCellStyle.BackColor = Color.LemonChiffon;
                }
                Reselect(suspicionGrid, keep);
                RestoreScroll(suspicionGrid, top);
            }
            RefreshRegister();
        }
        private TabPage BuildAdvancedTab()
        {
            var page = new TabPage(AppLanguage.Text("Advanced indicators", "Indicateurs avancés"));
            advancedGrid.Columns.Add("Time", AppLanguage.Text("Captured (UTC)", "Mesuré (UTC)"));
            advancedGrid.Columns.Add("Player", AppLanguage.Text("Player", "Joueur"));
            advancedGrid.Columns.Add("Indicator", AppLanguage.Text("Indicator", "Indicateur"));
            advancedGrid.Columns.Add("Detail", AppLanguage.Text("Detail", "Détail"));
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize)); layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.Controls.Add(advancedInfo, 0, 0); layout.Controls.Add(advancedGrid, 0, 1);
                        layout.SizeChanged += (sender, e) => FitInfo(layout, advancedInfo);
            page.Controls.Add(layout);
            return page;
        }
        private void RefreshAdvanced()
        {
            string info = AppLanguage.Text(
                "Indicators computed in this window from the collector's optional fields; review only, never a verdict or a sanction, kept in a local journal for 30 days (the same indicator on several days raises the suspicion score). Flight: airborne without falling for " + AntiCheatAdvanced.FlyTicks + "+ ticks in " + AntiCheatAdvanced.FlyIntervals + " consecutive intervals. Reach: more than " + AntiCheatAdvanced.ReachLimit.ToString("0.0", CultureInfo.CurrentCulture) + " blocks to the hitbox in " + AntiCheatAdvanced.ReachCount + " of the last " + AntiCheatAdvanced.Window + " intervals (lag inflates it). Angle: " + AntiCheatAdvanced.AngleCount + "+ hits more than 90° away from the view direction. Auto-click: hit gaps almost identical over " + AntiCheatAdvanced.ClickMinGaps + "+ hits; successful hits are not clicks, so treat this as weak evidence. Ladders, vines, water, elytra, slow falling, vehicles and mods can still cause false positives.",
                "Indicateurs calculés dans cette fenêtre à partir des champs facultatifs du collecteur ; revue uniquement, jamais un verdict ni une sanction, conservés 30 jours dans un journal local (le même indicateur sur plusieurs jours augmente le score de suspicion). Vol : en l’air sans tomber pendant " + AntiCheatAdvanced.FlyTicks + " ticks ou plus sur " + AntiCheatAdvanced.FlyIntervals + " intervalles consécutifs. Portée : plus de " + AntiCheatAdvanced.ReachLimit.ToString("0.0", CultureInfo.CurrentCulture) + " blocs jusqu’à la hitbox sur " + AntiCheatAdvanced.ReachCount + " des " + AntiCheatAdvanced.Window + " derniers intervalles (le lag la gonfle). Angle : " + AntiCheatAdvanced.AngleCount + " coups ou plus à plus de 90° de la direction du regard. Auto-clic : écarts entre coups presque identiques sur " + AntiCheatAdvanced.ClickMinGaps + " coups ou plus ; les coups réussis ne sont pas des clics, c’est donc un indice faible. Échelles, lianes, eau, élytres, chute lente, véhicules et mods peuvent tout de même provoquer des faux positifs.");
            if (monitor.Snapshot != null && !monitor.Advanced.Supported)
                info += Environment.NewLine + AppLanguage.Text("The installed collector does not supply these fields. Reinstall the matching collector (Paper builds are updated; other loaders are not yet).", "Le collecteur installé ne fournit pas ces champs. Réinstallez le collecteur adapté (les builds Paper sont à jour ; les autres chargeurs pas encore).");
            var entries = monitor.Journal.Entries.AsEnumerable().Reverse().Take(500).Where(e => player == null || string.Equals(e.Uuid, player, StringComparison.OrdinalIgnoreCase)).ToList();
            var key = new StringBuilder(info);
            foreach (var item in entries) key.Append('\n').Append(item.Time.Ticks).Append('|').Append(item.Name).Append('|').Append(item.Kind).Append('|').Append(item.Detail);
            if (Unchanged("advanced", key.ToString())) return;
            SetText(advancedInfo, info);
            int top = advancedGrid.FirstDisplayedScrollingRowIndex;
            advancedGrid.Rows.Clear();
            foreach (var item in entries)
                advancedGrid.Rows.Add(item.Time.ToString("u", CultureInfo.InvariantCulture), item.Name, AntiCheatAdvancedEvent.Label(item.Kind), item.Detail);
            RestoreScroll(advancedGrid, top);
        }
        private void ShowEvidence()
        {
            var alert = grid.CurrentRow?.Tag as AntiCheatAlert;
            var sample = alert?.Sample ?? grid.CurrentRow?.Tag as AntiCheatSample;
            if (noteAlertId != alert?.Id)
            {
                noteAlertId = alert?.Id;
                string draft;
                note.Text = alert == null ? "" : draftNotes.TryGetValue(alert.Id, out draft) ? draft : alert.Note;
            }
            note.Enabled = alert != null;
            if (Unchanged("evidence", alert?.Id + "|" + alert?.Decision + "|" + alert?.Note + "|" + alert?.ReviewedUtc + "|" + sample?.Uuid + "|" + sample?.CapturedUtc + "|" + sample?.Exempt)) return;
            evidence.Clear();
            if (sample == null) { evidence.Text = AppLanguage.Text("No measurements. Check the collector and server version.", "Aucune mesure. Vérifiez le collecteur et la version du serveur."); return; }
            evidence.AppendText(sample.Name + " | UUID: " + sample.Uuid + Environment.NewLine + sample.CapturedUtc + Environment.NewLine);
            for (int rule = 0; rule < 3; rule++)
            {
                evidence.SelectionColor = alert != null && alert.Rule == rule ? Color.Firebrick : evidence.ForeColor;
                evidence.SelectionBackColor = alert != null && alert.Rule == rule ? Color.MistyRose : evidence.BackColor;
                evidence.AppendText(AntiCheatRules.Label(rule) + ": " + (AntiCheatRules.Available(sample, rule)
                    ? AntiCheatRules.Value(sample, rule).ToString("0.##", CultureInfo.CurrentCulture) : AppLanguage.Text("Unavailable", "Indisponible"))
                    + (alert != null && alert.Rule == rule ? " > " + alert.Limit.ToString("0.##", CultureInfo.CurrentCulture) : "") + Environment.NewLine);
            }
            evidence.SelectionColor = evidence.ForeColor;
            evidence.SelectionBackColor = evidence.BackColor;
            evidence.AppendText("TPS: " + (sample.Ticks / sample.Seconds).ToString("0.##", CultureInfo.CurrentCulture) + " | " + sample.Seconds.ToString("0.##", CultureInfo.CurrentCulture) + " s" + Environment.NewLine
                + AppLanguage.Text("Context: ", "Contexte : ") + sample.Context + Environment.NewLine
                + (sample.Exempt ? AppLanguage.Text("Excluded from detection.", "Exclu de la détection.") : "") + Environment.NewLine);
            if (alert != null)
            {
                evidence.AppendText(AppLanguage.Text("Three consecutive measured intervals:", "Trois intervalles mesurés consécutifs :") + Environment.NewLine);
                foreach (var item in alert.Evidence)
                    evidence.AppendText(item.CapturedUtc + " | " + AntiCheatRules.Value(item, alert.Rule).ToString("0.##", CultureInfo.CurrentCulture)
                        + " | TPS: " + (item.Ticks / item.Seconds).ToString("0.##", CultureInfo.CurrentCulture) + " | " + item.Context + Environment.NewLine);
                evidence.AppendText(AppLanguage.Text("Collector: ", "Collecteur : ") + alert.Source + Environment.NewLine + alert.Decision + " | " + alert.ReviewedUtc + Environment.NewLine + alert.Note);
            }
        }
        private void Guard(Action action)
        {
            try { action(); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is SerializationException || ex is InvalidOperationException)
            { Form_connection.LogToFile("Anti-cheat action failed: " + ex.Message); MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error); }
        }
        private void Review(string decision)
        {
            var alert = grid.CurrentRow?.Tag as AntiCheatAlert;
            if (alert == null) { MessageBox.Show(this, AppLanguage.Text("Select an alert to review, not a live measurement.", "Sélectionnez une alerte à examiner, pas une mesure en direct."), Text); return; }
            Guard(() => monitor.Review(alert, decision, note.Text));
        }
        private bool analyzing;
        private async Task AnalyzeAsync()
        {
            if (analyzing) return;
            analyzing = true;
            try
            {
                monitor.Endpoint.CheckRemoteIdentity();
                status.Text = AppLanguage.Text("Analyzing server logs and statistics (read-only)...", "Analyse des logs et statistiques du serveur (lecture seule)...");
                var findings = new List<AntiCheatSignal>();
                string report = await Task.Run(() => AntiCheatAnalysis.Run(monitor.Endpoint, findings));
                if (IsDisposed) return;
                monitor.Register.Add(findings);
                await Task.Run(() => monitor.Register.Flush(false));
                RefreshSuspicion();
                status.Text = monitor.Status;
                using (var dialog = new AntiCheatReportDialog(report)) dialog.ShowDialog(this);
            }
            catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException || ex is InvalidOperationException
                || ex is SerializationException || ex is Renci.SshNet.Common.SshException || ex is System.Net.Sockets.SocketException)
            {
                Form_connection.LogToFile("Anti-cheat analysis failed: " + ex.Message);
                if (!IsDisposed) { status.Text = monitor.Status; MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error); }
            }
            finally { analyzing = false; }
        }
        private void OpenStatistics()
        {
            var alert = grid.CurrentRow?.Tag as AntiCheatAlert;
            var sample = alert?.Sample ?? grid.CurrentRow?.Tag as AntiCheatSample;
            string uuid = sample?.Uuid ?? player;
            if (uuid == null) { MessageBox.Show(this, AppLanguage.Text("Select a player first.", "Sélectionnez d’abord un joueur."), Text); return; }
            Guard(() => { monitor.Endpoint.CheckRemoteIdentity(); using (var dialog = new PlayerInformationDialog(monitor.Endpoint.Directory, uuid)) dialog.ShowDialog(this); });
        }
        private async Task VerifyAsync()
        {
            if (installing) return;
            installing = true; Enabled = false;
            try
            {
                status.Text = AppLanguage.Text("Verifying the installed collector...", "Vérification du collecteur installé...");
                string report = await Task.Run(() => AntiCheatInstallation.VerifyInstalledCollector(monitor.Endpoint));
                if (IsDisposed) return;
                status.Text = monitor.Status;
                MessageBox.Show(this, report, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is InvalidDataException || ex is ArgumentException
                || ex is Renci.SshNet.Common.SshException || ex is System.Net.Sockets.SocketException)
            {
                Form_connection.LogToFile("Anti-cheat collector verification failed: " + ex.Message);
                if (!IsDisposed) { status.Text = monitor.Status; MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error); }
            }
            finally { installing = false; if (!IsDisposed) Enabled = true; }
        }
        private async Task InstallAsync(bool custom = false)
        {
            if (installing) return;
            using (var picker = new OpenFileDialog { Filter = "ServerHome collector (*.jar)|*.jar", CheckFileExists = true,
                InitialDirectory = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "AntiCheatCollectors") })
            {
                if (custom && picker.ShowDialog(this) != DialogResult.OK) return;
                string confirmation = custom
                    ? AppLanguage.Text("Install this custom collector after backing up and stopping the server? Verify its source and test it separately first. Exact Minecraft version compatibility and matching loader metadata are required. Names, UUIDs and gameplay measurements are collected locally. Custom code must not add automatic sanctions.", "Installer ce collecteur personnalisé après sauvegarde et arrêt du serveur ? Vérifiez ses sources et testez-le séparément. La compatibilité avec la version Minecraft exacte et les métadonnées du chargeur adapté sont obligatoires. Noms, UUID et mesures sont collectés localement. Le code personnalisé ne doit pas ajouter de sanctions automatiques.")
                    : AppLanguage.Text("After backing up and stopping the server, automatically select and install its matching bundled collector? Only verified bundled builds matching the exact server version are selected; no Internet download or file selection needed. This collects player names, UUIDs and gameplay measurements locally; it never sanctions players.", "Après sauvegarde et arrêt du serveur, sélectionner et installer automatiquement le collecteur fourni adapté ? Seuls les builds fournis vérifiés correspondant à la version exacte du serveur sont sélectionnés ; aucun téléchargement Internet ni fichier à choisir. Il collecte localement noms, UUID et mesures de jeu ; il ne sanctionne jamais les joueurs.");
                if (MessageBox.Show(this, confirmation, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
                installing = true; Enabled = false;
                try
                {
                    string error = await Task.Run(() =>
                    {
                        if (!custom) return AntiCheatInstallation.InstallBundled(monitor.Endpoint);
                        AntiCheatInstallation.Install(monitor.Endpoint, picker.FileName);
                        return null;
                    });
                    if (error != null)
                    {
                        Form_connection.LogToFile("Anti-cheat installation refused: " + error);
                        if (!IsDisposed)
                        {
                            status.Text = error;
                            MessageBox.Show(this, error, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        }
                        return;
                    }
                    if (!IsDisposed) MessageBox.Show(this, AppLanguage.Text("Collector installed. Restart the server, then check live measurements. Installation alone does not confirm that it loaded.", "Collecteur installé. Redémarrez le serveur puis vérifiez les mesures en direct. L’installation seule ne confirme pas son chargement."), Text);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is ArgumentException || ex is Renci.SshNet.Common.SshException)
                { Form_connection.LogToFile("Anti-cheat installation failed: " + ex.Message); if (!IsDisposed) MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error); }
                finally { installing = false; if (!IsDisposed) Enabled = true; }
            }
        }
    }
}
