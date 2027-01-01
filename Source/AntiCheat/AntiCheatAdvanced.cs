using System;
using System.Collections.Generic;
using System.Linq;

namespace ProjetInfo
{
    internal sealed class AntiCheatAdvancedEvent
    {
        internal DateTime Time;
        internal string Uuid, Name, Kind, Detail;
        internal static string Label(string kind)
        {
            switch (kind)
            {
                case "fly": return AppLanguage.Text("Possible flight (hovering)", "Vol possible (sur-place en l’air)");
                case "reach": return AppLanguage.Text("Possible excessive reach", "Portée d’attaque excessive possible");
                case "reach-extreme": return AppLanguage.Text("Extreme attack reach, beyond any legitimate lag", "Portée d’attaque extrême, au-delà de tout lag légitime");
                case "angle": return AppLanguage.Text("Hits outside the field of view (possible kill-aura)", "Coups hors du champ de vision (kill-aura possible)");
                case "speedlock": return AppLanguage.Text("Constant high speed (possible speed hack)", "Vitesse élevée constante (speed hack possible)");
                case "peer": return AppLanguage.Text("Speed far above the other players", "Vitesse très supérieure aux autres joueurs");
                default: return AppLanguage.Text("Very regular hit rhythm (possible auto-click)", "Rythme de coups très régulier (auto-clic possible)");
            }
        }
    }

    // Indicateurs avancés calculés à partir des champs optionnels du collecteur ; revue manuelle uniquement, jamais de sanction.
    internal sealed class AntiCheatAdvanced
    {
        internal const int FlyTicks = 30, FlyIntervals = 3;
        internal const double ReachLimit = 4.0, ReachExtreme = 5.0;
        internal const int ReachCount = 3, ReachExtremeCount = 2, AngleCount = 3, Window = 10;
        internal const int ClickWindow = 6, ClickMinGaps = 12, ClickMaxMeanTicks = 16;
        internal const double ClickMaxStd = 0.75;
        internal const int SpeedLockSamples = 8, PeerSamples = 6, PeerMinPlayers = 5;
        internal const double SpeedLockMin = 8.0, SpeedLockMaxCv = 0.04, PeerMinSpeed = 7.0, PeerFactor = 1.8, PeerMinZ = 6.0;
        private const int MaxEvents = 200;
        private static readonly TimeSpan Cooldown = TimeSpan.FromSeconds(60);

        private sealed class Track
        {
            internal long Sequence;
            internal int FlyStreak;
            internal readonly List<double> Speeds = new List<double>();
            internal readonly List<AntiCheatSample> Recent = new List<AntiCheatSample>();
            internal readonly Dictionary<string, DateTime> LastEvent = new Dictionary<string, DateTime>();
        }
        private readonly Dictionary<string, Track> tracks = new Dictionary<string, Track>(StringComparer.OrdinalIgnoreCase);
        private string session;
        internal readonly List<AntiCheatAdvancedEvent> Events = new List<AntiCheatAdvancedEvent>();
        internal bool Supported { get; private set; }

        internal void Reset() { tracks.Clear(); session = null; Supported = false; }
        internal bool HasEvents(string uuid) { return Events.Any(e => string.Equals(e.Uuid, uuid, StringComparison.OrdinalIgnoreCase)); }
        internal void Clear() { Events.Clear(); }

        internal bool Accept(AntiCheatSnapshot snapshot)
        {
            if (session != snapshot.Session) { tracks.Clear(); session = snapshot.Session; }
            Supported = snapshot.Players.Any(p => p.AdvancedAvailable);
            var online = new HashSet<string>(snapshot.Players.Select(p => p.Uuid), StringComparer.OrdinalIgnoreCase);
            foreach (string uuid in tracks.Keys.Where(id => !online.Contains(id)).ToArray()) tracks.Remove(uuid);
            bool changed = false;
            foreach (var sample in snapshot.Players)
            {
                Track track;
                if (!tracks.TryGetValue(sample.Uuid, out track)) { track = new Track(); tracks.Add(sample.Uuid, track); }
                if (sample.Sequence <= track.Sequence) continue;
                if (sample.Sequence != track.Sequence + 1) { track.Recent.Clear(); track.FlyStreak = 0; track.Speeds.Clear(); }
                track.Sequence = sample.Sequence;
                double tps = sample.Ticks / sample.Seconds;
                if (sample.Exempt || tps < 18 || tps > 22) { track.Recent.Clear(); track.FlyStreak = 0; track.Speeds.Clear(); continue; }
                DateTime time = AntiCheatSnapshot.Timestamp(sample.CapturedUtc);
                if (sample.MovementAvailable)
                {
                    track.Speeds.Add(sample.HorizontalSpeed);
                    if (track.Speeds.Count > SpeedLockSamples) track.Speeds.RemoveAt(0);
                    string locked = SpeedLock(track);
                    if (locked != null) changed |= Raise(track, sample, time, "speedlock", locked);
                }
                else track.Speeds.Clear();
                if (!sample.AdvancedAvailable) { track.Recent.Clear(); track.FlyStreak = 0; continue; }
                track.FlyStreak = sample.HoverTicks >= FlyTicks ? track.FlyStreak + 1 : 0;
                track.Recent.Add(sample);
                if (track.Recent.Count > Window) track.Recent.RemoveAt(0);
                if (track.FlyStreak >= FlyIntervals)
                    changed |= Raise(track, sample, time, "fly", sample.HoverTicks + " ticks x" + track.FlyStreak);
                int far = track.Recent.Count(s => s.MaxReach > ReachLimit);
                int extreme = track.Recent.Count(s => s.MaxReach > ReachExtreme);
                if (extreme >= ReachExtremeCount)
                    changed |= Raise(track, sample, time, "reach-extreme", "max " + track.Recent.Max(s => s.MaxReach).ToString("0.0#") + " > " + ReachExtreme.ToString("0.0") + " (" + extreme + "/" + track.Recent.Count + ")");
                else if (far >= ReachCount)
                    changed |= Raise(track, sample, time, "reach", "max " + track.Recent.Max(s => s.MaxReach).ToString("0.0#") + " > " + ReachLimit.ToString("0.0") + " (" + far + "/" + track.Recent.Count + ")");
                long off = track.Recent.Sum(s => s.OffAxisHits);
                if (off >= AngleCount) changed |= Raise(track, sample, time, "angle", off + " / " + track.Recent.Count);
                string click = ClickRhythm(track);
                if (click != null) changed |= Raise(track, sample, time, "click", click);
            }
            return changed | PeerPass(snapshot);
        }

        // Une vitesse élevée presque parfaitement constante sur 16 s : un vrai déplacement varie (virages, arrêts, sauts).
        private static string SpeedLock(Track track)
        {
            if (track.Speeds.Count < SpeedLockSamples || track.Speeds.Min() < SpeedLockMin) return null;
            double mean = track.Speeds.Average();
            double std = Math.Sqrt(track.Speeds.Sum(v => (v - mean) * (v - mean)) / track.Speeds.Count);
            if (std / mean >= SpeedLockMaxCv) return null;
            return mean.ToString("0.0") + AppLanguage.Text(" blocks/s for ", " blocs/s pendant ") + track.Speeds.Count * 2 + AppLanguage.Text(" s, variation ", " s, variation ") + (std / mean * 100).ToString("0.0") + " %";
        }

        private static double Median(List<double> values)
        {
            var sorted = values.OrderBy(v => v).ToList();
            int middle = sorted.Count / 2;
            return sorted.Count % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
        }

        // Compare chaque joueur aux autres joueurs en ligne au même moment (médiane et écart absolu médian, robustes aux valeurs extrêmes).
        private bool PeerPass(AntiCheatSnapshot snapshot)
        {
            var peers = new List<KeyValuePair<AntiCheatSample, double>>();
            foreach (var sample in snapshot.Players)
            {
                Track track;
                if (!tracks.TryGetValue(sample.Uuid, out track) || track.Sequence != sample.Sequence || track.Speeds.Count < PeerSamples) continue;
                peers.Add(new KeyValuePair<AntiCheatSample, double>(sample, track.Speeds.Skip(track.Speeds.Count - PeerSamples).Average()));
            }
            if (peers.Count < PeerMinPlayers) return false;
            var means = peers.Select(p => p.Value).ToList();
            double median = Median(means);
            double mad = Median(means.Select(v => Math.Abs(v - median)).ToList());
            double scale = Math.Max(Math.Max(1.4826 * mad, 0.15 * median), 0.5);
            bool changed = false;
            foreach (var peer in peers)
            {
                double z = (peer.Value - median) / scale;
                if (peer.Value < PeerMinSpeed || peer.Value < PeerFactor * median || z < PeerMinZ) continue;
                changed |= Raise(tracks[peer.Key.Uuid], peer.Key, AntiCheatSnapshot.Timestamp(peer.Key.CapturedUtc), "peer",
                    peer.Value.ToString("0.0") + AppLanguage.Text(" blocks/s vs median ", " blocs/s contre une médiane de ") + median.ToString("0.0") + AppLanguage.Text(" among ", " parmi ") + peers.Count + AppLanguage.Text(" players", " joueurs"));
            }
            return changed;
        }

        private static string ClickRhythm(Track track)
        {
            var window = track.Recent.Skip(Math.Max(0, track.Recent.Count - ClickWindow)).Where(s => s.HitGapCount > 0).ToList();
            long gaps = window.Sum(s => s.HitGapCount);
            if (gaps < ClickMinGaps) return null;
            double mean = window.Sum(s => s.HitGapCount * s.HitGapMean) / gaps;
            double variance = window.Sum(s => s.HitGapCount * (s.HitGapStd * s.HitGapStd + s.HitGapMean * s.HitGapMean)) / gaps - mean * mean;
            double std = Math.Sqrt(Math.Max(0, variance));
            if (std >= ClickMaxStd || mean > ClickMaxMeanTicks) return null;
            return AppLanguage.Text("deviation ", "écart-type ") + std.ToString("0.00") + AppLanguage.Text(" ticks, mean ", " ticks, moyenne ") + mean.ToString("0.0") + " ticks, " + gaps + AppLanguage.Text(" gaps", " intervalles");
        }

        private bool Raise(Track track, AntiCheatSample sample, DateTime time, string kind, string detail)
        {
            DateTime last;
            if (track.LastEvent.TryGetValue(kind, out last) && time - last < Cooldown) return false;
            track.LastEvent[kind] = time;
            if (Events.Count >= MaxEvents) Events.RemoveAt(0);
            Events.Add(new AntiCheatAdvancedEvent { Time = time, Uuid = sample.Uuid, Name = sample.Name, Kind = kind, Detail = detail });
            Pending.Add(Events[Events.Count - 1]);
            return true;
        }

        // Événements nouveaux depuis le dernier appel, pour le journal persistant.
        internal readonly List<AntiCheatAdvancedEvent> Pending = new List<AntiCheatAdvancedEvent>();
        internal List<AntiCheatAdvancedEvent> TakePending() { var items = Pending.ToList(); Pending.Clear(); return items; }
    }
}
