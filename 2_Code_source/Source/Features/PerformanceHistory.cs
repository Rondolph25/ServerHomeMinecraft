using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;

namespace ProjetInfo
{
    internal sealed class PerformanceSample
    {
        internal DateTime TimeUtc;
        internal int Cpu;      // % moyen des coeurs de la machine
        internal int Memory;   // % de memoire utilisee de la machine
        internal int Players;  // joueurs connectes
        internal bool Running; // serveur Minecraft en marche
    }

    // Historique local des performances, releve toutes les minutes tant que la page du serveur est ouverte.
    // Un fichier CSV par serveur dans ServerHomeData\History, conserve 30 jours.
    internal static class PerformanceHistory
    {
        internal const int KeepDays = 30;
        internal static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);
        internal static string FolderOverride = null; // modifié par les tests
        internal static string Folder { get { return FolderOverride ?? Path.Combine(AppDataPaths.Root, "History"); } }

        internal static string PathFor(string identity)
        {
            using (var sha = SHA256.Create())
            {
                string hash = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(identity ?? ""))).Replace("-", "").ToLowerInvariant().Substring(0, 24);
                return Path.Combine(Folder, "perf-" + hash + ".csv");
            }
        }

        internal static string Format(PerformanceSample s)
        {
            return s.TimeUtc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture) + "," + s.Cpu.ToString(CultureInfo.InvariantCulture) + "," + s.Memory.ToString(CultureInfo.InvariantCulture) + "," + s.Players.ToString(CultureInfo.InvariantCulture) + "," + (s.Running ? "1" : "0");
        }

        internal static PerformanceSample Parse(string line)
        {
            string[] f = (line ?? "").Trim().Split(',');
            DateTime time; int cpu, memory, players;
            if (f.Length != 5 || !DateTime.TryParseExact(f[0], "yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out time)
                || !int.TryParse(f[1], NumberStyles.None, CultureInfo.InvariantCulture, out cpu) || !int.TryParse(f[2], NumberStyles.None, CultureInfo.InvariantCulture, out memory)
                || !int.TryParse(f[3], NumberStyles.None, CultureInfo.InvariantCulture, out players) || (f[4] != "0" && f[4] != "1")) return null;
            if (cpu > 100 || memory > 100 || players > 100000) return null;
            return new PerformanceSample { TimeUtc = time, Cpu = cpu, Memory = memory, Players = players, Running = f[4] == "1" };
        }

        internal static void Append(string identity, PerformanceSample sample)
        {
            sample.Cpu = Math.Max(0, Math.Min(100, sample.Cpu));
            sample.Memory = Math.Max(0, Math.Min(100, sample.Memory));
            sample.Players = Math.Max(0, sample.Players);
            string path = PathFor(identity);
            Directory.CreateDirectory(Folder);
            File.AppendAllText(path, Format(sample) + "\n", new UTF8Encoding(false));
            // Purge de temps en temps : au-dela de 400 Ko on ne garde que les 30 derniers jours.
            if (new FileInfo(path).Length > 400 * 1024) Prune(path, sample.TimeUtc);
        }

        internal static void Prune(string path, DateTime nowUtc)
        {
            DateTime limit = nowUtc.AddDays(-KeepDays);
            var kept = File.ReadAllLines(path).Select(Parse).Where(s => s != null && s.TimeUtc >= limit).Select(Format).ToList();
            string temp = path + ".tmp";
            File.WriteAllText(temp, string.Join("\n", kept) + (kept.Count > 0 ? "\n" : ""), new UTF8Encoding(false));
            if (File.Exists(path)) File.Delete(path);
            File.Move(temp, path);
        }

        internal static List<PerformanceSample> Load(string identity, TimeSpan span, DateTime nowUtc)
        {
            string path = PathFor(identity);
            var list = new List<PerformanceSample>();
            if (!File.Exists(path)) return list;
            DateTime from = nowUtc - span;
            foreach (string line in File.ReadAllLines(path))
            {
                var s = Parse(line);
                if (s != null && s.TimeUtc >= from && s.TimeUtc <= nowUtc.AddMinutes(5)) list.Add(s);
            }
            list.Sort((a, b) => a.TimeUtc.CompareTo(b.TimeUtc));
            return list;
        }

        // Regroupe en au plus "buckets" points en faisant la moyenne, pour garder un graphique lisible sur 30 jours.
        internal static List<PerformanceSample> Downsample(IList<PerformanceSample> samples, int buckets)
        {
            if (buckets < 1) buckets = 1;
            if (samples.Count <= buckets) return samples.ToList();
            var result = new List<PerformanceSample>();
            double size = (double)samples.Count / buckets;
            for (int i = 0; i < buckets; i++)
            {
                int start = (int)Math.Floor(i * size), end = Math.Min(samples.Count, (int)Math.Floor((i + 1) * size));
                if (end <= start) continue;
                var group = samples.Skip(start).Take(end - start).ToList();
                result.Add(new PerformanceSample
                {
                    TimeUtc = group[group.Count / 2].TimeUtc,
                    Cpu = (int)Math.Round(group.Average(s => (double)s.Cpu)),
                    Memory = (int)Math.Round(group.Average(s => (double)s.Memory)),
                    Players = group.Max(s => s.Players),
                    Running = group.Any(s => s.Running)
                });
            }
            return result;
        }

        internal static string Summary(IList<PerformanceSample> samples)
        {
            if (samples.Count == 0) return AppLanguage.Text("No measurement for this period. Measurements are taken every minute while this server page is open in ServerHome.", "Aucune mesure sur cette période. Les mesures sont prises chaque minute tant que la page de ce serveur est ouverte dans ServerHome.");
            var running = samples.Where(s => s.Running).ToList();
            string text = AppLanguage.Text("Measurements: ", "Mesures : ") + samples.Count.ToString(CultureInfo.InvariantCulture)
                + AppLanguage.Text(". CPU average ", ". CPU moyen ") + Math.Round(samples.Average(s => (double)s.Cpu)).ToString(CultureInfo.InvariantCulture) + " % (max " + samples.Max(s => s.Cpu).ToString(CultureInfo.InvariantCulture) + " %)"
                + AppLanguage.Text(", memory average ", ", mémoire moyenne ") + Math.Round(samples.Average(s => (double)s.Memory)).ToString(CultureInfo.InvariantCulture) + " % (max " + samples.Max(s => s.Memory).ToString(CultureInfo.InvariantCulture) + " %)"
                + AppLanguage.Text(". Peak players: ", ". Pic de joueurs : ") + samples.Max(s => s.Players).ToString(CultureInfo.InvariantCulture)
                + AppLanguage.Text(". Server running ", ". Serveur en marche ") + Math.Round(100.0 * running.Count / samples.Count).ToString(CultureInfo.InvariantCulture) + " % " + AppLanguage.Text("of the measured time.", "du temps mesuré.");
            return text;
        }
    }

    internal sealed class PerformanceChart : Control
    {
        private List<PerformanceSample> samples = new List<PerformanceSample>();
        private DateTime fromUtc, toUtc;

        internal PerformanceChart()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
            BackColor = Color.White;
            Size = new Size(580, 260);
        }

        internal void SetData(IList<PerformanceSample> data, DateTime from, DateTime to)
        {
            samples = data.ToList();
            fromUtc = from; toUtc = to;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(Color.White);
            var plot = new Rectangle(38, 10, Math.Max(10, Width - 50), Math.Max(10, Height - 52));
            using (var grid = new Pen(Color.Gainsboro))
            using (var text = new SolidBrush(Color.DimGray))
            {
                for (int percent = 0; percent <= 100; percent += 25)
                {
                    int y = plot.Bottom - plot.Height * percent / 100;
                    g.DrawLine(grid, plot.Left, y, plot.Right, y);
                    g.DrawString(percent.ToString(CultureInfo.InvariantCulture) + "%", Font, text, 2, y - 7);
                }
                if (toUtc > fromUtc)
                {
                    g.DrawString(fromUtc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture), Font, text, plot.Left, plot.Bottom + 4);
                    string end = toUtc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
                    g.DrawString(end, Font, text, plot.Right - g.MeasureString(end, Font).Width, plot.Bottom + 4);
                }
                g.DrawRectangle(Pens.Silver, plot);
                if (samples.Count > 0 && toUtc > fromUtc)
                {
                    Draw(g, plot, s => s.Memory, Color.SteelBlue);
                    Draw(g, plot, s => s.Cpu, Color.OrangeRed);
                }
                float legendY = plot.Bottom + 24;
                using (var cpu = new SolidBrush(Color.OrangeRed)) using (var mem = new SolidBrush(Color.SteelBlue))
                {
                    g.FillRectangle(cpu, plot.Left, legendY + 3, 10, 10);
                    g.DrawString(AppLanguage.Text("CPU (average of the cores)", "CPU (moyenne des cœurs)"), Font, text, plot.Left + 14, legendY);
                    g.FillRectangle(mem, plot.Left + 200, legendY + 3, 10, 10);
                    g.DrawString(AppLanguage.Text("Memory", "Mémoire"), Font, text, plot.Left + 214, legendY);
                }
            }
        }

        private void Draw(Graphics g, Rectangle plot, Func<PerformanceSample, int> value, Color color)
        {
            double span = (toUtc - fromUtc).TotalSeconds;
            var points = new List<PointF>();
            foreach (var s in samples)
            {
                float x = plot.Left + (float)((s.TimeUtc - fromUtc).TotalSeconds / span * plot.Width);
                float y = plot.Bottom - plot.Height * Math.Max(0, Math.Min(100, value(s))) / 100f;
                points.Add(new PointF(Math.Max(plot.Left, Math.Min(plot.Right, x)), y));
            }
            using (var pen = new Pen(color, 2f))
            {
                if (points.Count == 1) { using (var dot = new SolidBrush(color)) g.FillEllipse(dot, points[0].X - 2, points[0].Y - 2, 4, 4); }
                else if (points.Count > 1) g.DrawLines(pen, points.ToArray());
            }
        }
    }

    internal sealed class PerformanceHistoryDialog : Form
    {
        private readonly string identity;
        private readonly ComboBox range = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 160 };
        private readonly PerformanceChart chart = new PerformanceChart();
        private readonly Label summary = new Label { AutoSize = true, MaximumSize = new Size(580, 0) };
        private static readonly TimeSpan[] Spans = { TimeSpan.FromHours(1), TimeSpan.FromHours(6), TimeSpan.FromHours(24), TimeSpan.FromDays(7), TimeSpan.FromDays(30) };

        internal PerformanceHistoryDialog(string identity, string serverName)
        {
            this.identity = identity ?? "";
            Text = AppLanguage.Text("Performance history", "Historique des performances") + (string.IsNullOrEmpty(serverName) ? "" : " - " + serverName);
            ClientSize = new Size(620, 470);
            var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(16), AutoScroll = true };
            panel.Controls.Add(new Label
            {
                Text = AppLanguage.Text("CPU and memory of the server machine, measured every minute while this server page is open in ServerHome, and kept for 30 days on this PC.", "CPU et mémoire de la machine du serveur, mesurés chaque minute tant que la page de ce serveur est ouverte dans ServerHome, et conservés 30 jours sur ce PC."),
                AutoSize = true, MaximumSize = new Size(580, 0)
            });
            range.Items.AddRange(new object[] { AppLanguage.Text("Last hour", "Dernière heure"), AppLanguage.Text("Last 6 hours", "6 dernières heures"), AppLanguage.Text("Last 24 hours", "24 dernières heures"), AppLanguage.Text("Last 7 days", "7 derniers jours"), AppLanguage.Text("Last 30 days", "30 derniers jours") });
            range.SelectedIndex = 2;
            panel.Controls.Add(range);
            panel.Controls.Add(chart);
            panel.Controls.Add(summary);
            Controls.Add(panel);
            range.SelectedIndexChanged += (sender, e) => Reload();
            Shown += (sender, e) => Reload();
            UiTheme.Apply(this);
        }

        private void Reload()
        {
            try
            {
                DateTime now = DateTime.UtcNow;
                TimeSpan span = Spans[Math.Max(0, range.SelectedIndex)];
                var data = PerformanceHistory.Load(identity, span, now);
                chart.SetData(PerformanceHistory.Downsample(data, 300), now - span, now);
                summary.Text = PerformanceHistory.Summary(data);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                summary.Text = AppLanguage.Text("Could not read the history: ", "Impossible de lire l’historique : ") + ex.Message;
            }
        }
    }
}
