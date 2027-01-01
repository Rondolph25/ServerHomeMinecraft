using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ProjetInfo
{
    // Réglages globaux des alertes (fichier Settings\alerts.json). L'adresse du webhook est protégée par le compte Windows (DPAPI).
    [DataContract]
    internal sealed class AlertSettings
    {
        [DataMember] internal bool Enabled;
        [DataMember] internal string ProtectedUrl;
        [DataMember] internal bool OnStart;
        [DataMember] internal bool OnStop;
        [DataMember] internal bool OnCrash;
        [DataMember] internal bool OnMemory;
        [DataMember] internal bool OnCheat;
        [DataMember] internal bool OnBackup;
        [DataMember] internal int MemoryPercent;
        [DataMember] internal int CooldownMinutes;

        internal AlertSettings() { SetDefaults(); }

        [OnDeserializing]
        private void OnDeserializing(StreamingContext context) { SetDefaults(); }

        private void SetDefaults()
        {
            OnStart = true; OnCrash = true; OnMemory = true; OnCheat = true; OnBackup = true;
            MemoryPercent = 90; CooldownMinutes = 10;
        }

        internal string Url
        {
            get
            {
                if (string.IsNullOrEmpty(ProtectedUrl)) return "";
                try { return Encoding.UTF8.GetString(Form_connection.UnprotectForCurrentUser(Convert.FromBase64String(ProtectedUrl))); }
                catch (Exception ex) when (ex is FormatException || ex is CryptographicException) { return ""; }
            }
            set
            {
                ProtectedUrl = string.IsNullOrWhiteSpace(value) ? "" : Convert.ToBase64String(Form_connection.ProtectForCurrentUser(Encoding.UTF8.GetBytes(value.Trim())));
            }
        }

        internal void Clamp()
        {
            MemoryPercent = Math.Max(50, Math.Min(99, MemoryPercent));
            CooldownMinutes = Math.Max(1, Math.Min(1440, CooldownMinutes));
        }
    }

    internal sealed class AlertEvent
    {
        internal string Server = "";
        internal string Type = "";     // start, stop, crash, memory, cheat, backup, test
        internal string Level = "info"; // info, warning, critical
        internal string Message = "";
        internal DateTime TimeUtc = DateTime.UtcNow;
    }

    // Construit le message : format Discord pour un webhook Discord, JSON générique pour tout autre récepteur (futur bot).
    internal static class AlertPayload
    {
        internal const int MaxMessage = 1800;

        internal static bool IsDiscord(string url)
        {
            Uri uri;
            if (!Uri.TryCreate(url ?? "", UriKind.Absolute, out uri)) return false;
            string host = uri.Host.ToLowerInvariant();
            return uri.Scheme == Uri.UriSchemeHttps && (host == "discord.com" || host == "discordapp.com" || host.EndsWith(".discord.com", StringComparison.Ordinal))
                && uri.AbsolutePath.StartsWith("/api/webhooks/", StringComparison.Ordinal);
        }

        internal static bool IsSlack(string url)
        {
            Uri uri;
            if (!Uri.TryCreate(url ?? "", UriKind.Absolute, out uri)) return false;
            return uri.Scheme == Uri.UriSchemeHttps && uri.Host.ToLowerInvariant() == "hooks.slack.com" && uri.AbsolutePath.StartsWith("/services/", StringComparison.Ordinal);
        }

        // Adresse de la forme https://api.telegram.org/bot<jeton>/sendMessage?chat_id=<identifiant>
        internal static bool IsTelegram(string url)
        {
            string chat;
            return TelegramChatId(url, out chat);
        }

        internal static bool TelegramChatId(string url, out string chatId)
        {
            chatId = null;
            Uri uri;
            if (!Uri.TryCreate((url ?? "").Trim(), UriKind.Absolute, out uri)) return false;
            if (uri.Scheme != Uri.UriSchemeHttps || uri.Host.ToLowerInvariant() != "api.telegram.org") return false;
            if (!uri.AbsolutePath.StartsWith("/bot", StringComparison.Ordinal) || !uri.AbsolutePath.EndsWith("/sendMessage", StringComparison.Ordinal)) return false;
            foreach (string part in uri.Query.TrimStart('?').Split('&'))
            {
                int eq = part.IndexOf('=');
                if (eq > 0 && part.Substring(0, eq) == "chat_id")
                {
                    string value = Uri.UnescapeDataString(part.Substring(eq + 1));
                    if (value.Length > 0 && value.Length <= 64) { chatId = value; return true; }
                }
            }
            return false;
        }

        internal static bool IsValidUrl(string url)
        {
            Uri uri;
            return Uri.TryCreate((url ?? "").Trim(), UriKind.Absolute, out uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp) && uri.Host.Length > 0 && string.IsNullOrEmpty(uri.UserInfo);
        }

        internal static string Escape(string value)
        {
            var sb = new StringBuilder();
            foreach (char c in value ?? "")
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.ToString();
        }

        private static string Limit(string text)
        {
            text = text ?? "";
            return text.Length <= MaxMessage ? text : text.Substring(0, MaxMessage) + "…";
        }

        internal static string Build(string url, AlertEvent e)
        {
            string message = Limit(e.Message);
            string time = e.TimeUtc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
            if (IsDiscord(url))
            {
                int color = e.Level == "critical" ? 15158332 : e.Level == "warning" ? 16098851 : 3066993;
                string title = Title(e);
                return "{\"username\":\"ServerHome\",\"embeds\":[{\"title\":\"" + Escape(title) + "\",\"description\":\"" + Escape(message) + "\",\"color\":" + color.ToString(CultureInfo.InvariantCulture) + ",\"timestamp\":\"" + time + "\"}]}";
            }
            if (IsSlack(url))
                return "{\"text\":\"" + Escape(Title(e) + "\n" + message) + "\"}";
            string chat;
            if (TelegramChatId(url, out chat))
                return "{\"chat_id\":\"" + Escape(chat) + "\",\"text\":\"" + Escape(Title(e) + "\n" + message) + "\"}";
            return "{\"server\":\"" + Escape(e.Server) + "\",\"level\":\"" + Escape(e.Level) + "\",\"type\":\"" + Escape(e.Type) + "\",\"message\":\"" + Escape(message) + "\",\"time\":\"" + time + "\"}";
        }

        private static string Title(AlertEvent e)
        {
            string icon = e.Level == "critical" ? "🔴" : e.Level == "warning" ? "🟠" : "🟢";
            return icon + " " + (string.IsNullOrEmpty(e.Server) ? "ServerHome" : e.Server) + " — " + e.Type;
        }
    }

    internal static class AlertCenter
    {
        private static readonly object gate = new object();
        private static readonly Dictionary<string, DateTime> lastSent = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private static AlertSettings current;
        private static HttpClient http;
        private static int pending;
        internal static Func<DateTime> Clock = () => DateTime.UtcNow;

        internal static string SettingsPathOverride = null; // modifié par les tests
        internal static string SettingsPath { get { return SettingsPathOverride ?? Path.Combine(AppDataPaths.Settings, "alerts.json"); } }

        internal static AlertSettings Current
        {
            get
            {
                lock (gate)
                {
                    if (current == null) current = Load();
                    return current;
                }
            }
            set { lock (gate) current = value; }
        }

        internal static AlertSettings Load()
        {
            try
            {
                if (!File.Exists(SettingsPath)) return new AlertSettings();
                using (var stream = File.OpenRead(SettingsPath))
                {
                    var settings = (AlertSettings)new DataContractJsonSerializer(typeof(AlertSettings)).ReadObject(stream);
                    settings.Clamp();
                    return settings;
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is SerializationException)
            {
                Form_connection.LogToFile("Alert settings could not be read: " + ex.Message);
                return new AlertSettings();
            }
        }

        internal static void Save(AlertSettings settings)
        {
            settings.Clamp();
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath));
            string temp = SettingsPath + ".tmp";
            using (var stream = File.Create(temp)) new DataContractJsonSerializer(typeof(AlertSettings)).WriteObject(stream, settings);
            if (File.Exists(SettingsPath)) File.Delete(SettingsPath);
            File.Move(temp, SettingsPath);
            Current = settings;
        }

        internal static bool Wants(AlertSettings s, string type)
        {
            switch (type)
            {
                case "start": return s.OnStart;
                case "stop": return s.OnStop;
                case "crash": return s.OnCrash;
                case "memory": return s.OnMemory;
                case "cheat": return s.OnCheat;
                case "backup": case "restore": return s.OnBackup;
                case "test": return true;
                default: return false;
            }
        }

        // Anti-spam : une même alerte (type + clé) n'est renvoyée qu'après le délai de répit.
        internal static bool CooldownPassed(string key, TimeSpan cooldown, DateTime now)
        {
            lock (gate)
            {
                DateTime last;
                if (lastSent.TryGetValue(key, out last) && now - last < cooldown) return false;
                lastSent[key] = now;
                if (lastSent.Count > 500)
                    foreach (string old in new List<string>(lastSent.Keys)) if (now - lastSent[old] > TimeSpan.FromDays(1)) lastSent.Remove(old);
                return true;
            }
        }

        internal static void ResetCooldowns() { lock (gate) lastSent.Clear(); }

        internal static TimeSpan CooldownFor(AlertSettings s, string type)
        {
            switch (type)
            {
                case "start": case "stop": case "crash": case "backup": case "restore": return TimeSpan.FromMinutes(1);
                case "memory": return TimeSpan.FromMinutes(Math.Max(15, s.CooldownMinutes));
                case "test": return TimeSpan.Zero;
                default: return TimeSpan.FromMinutes(s.CooldownMinutes);
            }
        }

        // Point d'entrée : ne bloque jamais l'appelant et n'échoue jamais.
        internal static void Notify(string server, string type, string level, string message, string key)
        {
            try
            {
                AlertSettings s = Current;
                if (!s.Enabled || !Wants(s, type)) return;
                string url = s.Url;
                if (!AlertPayload.IsValidUrl(url)) return;
                if (!CooldownPassed(type + "|" + server + "|" + (key ?? ""), CooldownFor(s, type), Clock())) return;
                if (Interlocked.Increment(ref pending) > 20) { Interlocked.Decrement(ref pending); return; }
                var e = new AlertEvent { Server = server ?? "", Type = type, Level = level, Message = message ?? "", TimeUtc = Clock() };
                Task.Run(() =>
                {
                    try
                    {
                        var result = Send(url, e);
                        if (!result.Item1) Form_connection.LogToFile("Alert not delivered (" + type + "): " + result.Item2);
                    }
                    catch (Exception ex) { Form_connection.LogToFile("Alert failed (" + type + "): " + ex.Message); }
                    finally { Interlocked.Decrement(ref pending); }
                });
            }
            catch (Exception ex) { Form_connection.LogToFile("Alert error: " + ex.Message); }
        }

        private static HttpClient Client()
        {
            lock (gate)
            {
                if (http == null)
                {
                    ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                    http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
                    http.DefaultRequestHeaders.UserAgent.ParseAdd("ServerHome-Alerts/1.0");
                }
                return http;
            }
        }

        // Envoi synchrone (bouton « Test », tests). Le message d'erreur ne contient jamais l'adresse du webhook.
        internal static Tuple<bool, string> Send(string url, AlertEvent e)
        {
            if (!AlertPayload.IsValidUrl(url)) return Tuple.Create(false, AppLanguage.Text("Invalid address (http:// or https:// expected).", "Adresse invalide (http:// ou https:// attendu)."));
            string body = AlertPayload.Build(url, e);
            try
            {
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    using (var content = new StringContent(body, new UTF8Encoding(false), "application/json"))
                    using (var response = Client().PostAsync(url.Trim(), content).GetAwaiter().GetResult())
                    {
                        if ((int)response.StatusCode == 429 && attempt == 0)
                        {
                            double wait = 2;
                            if (response.Headers.RetryAfter != null && response.Headers.RetryAfter.Delta.HasValue) wait = Math.Min(5, Math.Max(1, response.Headers.RetryAfter.Delta.Value.TotalSeconds));
                            Thread.Sleep(TimeSpan.FromSeconds(wait));
                            continue;
                        }
                        if (response.IsSuccessStatusCode) return Tuple.Create(true, "HTTP " + (int)response.StatusCode);
                        return Tuple.Create(false, "HTTP " + (int)response.StatusCode);
                    }
                }
                return Tuple.Create(false, "HTTP 429");
            }
            catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException || ex is OperationCanceledException || ex is AggregateException || ex is WebException)
            {
                return Tuple.Create(false, AppLanguage.Text("Could not reach the receiver.", "Récepteur injoignable."));
            }
        }
    }

    // Suit l'état d'un serveur et décide quand alerter. Aucune lecture réseau ici : le propriétaire classe les arrêts.
    internal sealed class AlertWatcher
    {
        internal enum Transition { None, Started, Stopped }
        private readonly string server;
        private string previous;
        private bool memoryHigh;

        internal AlertWatcher(string server) { this.server = server; }

        private static bool Running(string state) { return state == "MANAGED" || state == "EXTERNAL"; }

        internal Transition OnState(string state)
        {
            if (state == "UNKNOWN" || state == null) return Transition.None;
            string was = previous;
            previous = state;
            if (was == null) return Transition.None;
            if (!Running(was) && Running(state)) return Transition.Started;
            if (Running(was) && state == "STOPPED") return Transition.Stopped;
            return Transition.None;
        }

        internal void Started()
        {
            AlertCenter.Notify(server, "start", "info", AppLanguage.Text("The server is online.", "Le serveur est en ligne."), null);
        }

        internal void Stopped(CrashAnalyzer.StopKind kind, CrashDiagnosis diagnosis, bool userAction)
        {
            if (kind == CrashAnalyzer.StopKind.Crash && !(userAction && diagnosis != null && !diagnosis.Found))
            {
                string text = AppLanguage.Text("The server stopped unexpectedly (crash).", "Le serveur s’est arrêté de façon inattendue (plantage).");
                if (diagnosis != null && diagnosis.Found) text += "\n" + CrashAnalyzer.ReportLine(diagnosis) + "\n" + diagnosis.Advice;
                AlertCenter.Notify(server, "crash", "critical", text, null);
            }
            else if (kind == CrashAnalyzer.StopKind.Clean)
                AlertCenter.Notify(server, "stop", "info", AppLanguage.Text("The server was stopped.", "Le serveur a été arrêté."), null);
        }

        internal void OnMemory(long usedKiB, long totalKiB)
        {
            if (totalKiB <= 0) return;
            int percent = (int)(usedKiB * 100 / totalKiB);
            int limit = AlertCenter.Current.MemoryPercent;
            if (percent >= limit)
            {
                memoryHigh = true;
                AlertCenter.Notify(server, "memory", "warning", AppLanguage.Text("Machine memory at ", "Mémoire de la machine à ") + percent.ToString(CultureInfo.InvariantCulture) + " % (" + (usedKiB / 1024).ToString(CultureInfo.InvariantCulture) + " / " + (totalKiB / 1024).ToString(CultureInfo.InvariantCulture) + " MB).", null);
            }
            else if (percent < limit - 5) memoryHigh = false;
        }

        internal bool MemoryHigh { get { return memoryHigh; } }
    }
}
