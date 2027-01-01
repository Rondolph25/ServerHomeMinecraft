using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace ProjetInfo
{
    internal enum ListenState { Unknown, None, LoopbackOnly, Open }

    internal sealed class PublicAccessReport
    {
        internal int Port = PublicAccess.DefaultPort;
        internal ListenState Listening = ListenState.Unknown;
        internal string PublicIp, LocalIp;
        internal bool? Reachable;
        internal bool UfwActive;
        internal int? BedrockPort;
        internal ListenState BedrockListening = ListenState.Unknown;
    }

    // Assistant « Accès public » : analyse en lecture seule (rien n'est modifié sur le serveur ni dans le DNS) et
    // prépare l'adresse à partager, les enregistrements DNS et les commandes de pare-feu à lancer soi-même.
    internal static class PublicAccess
    {
        internal const int DefaultPort = 25565;
        private const string IpService = "https://api.ipify.org";

        // ---- Analyse pure (testable sans connexion) ----

        // Comme java.util.Properties : la dernière occurrence gagne ; absent ou vide = 25565.
        internal static int ParseServerPort(string properties)
        {
            string value = null;
            foreach (Match match in Regex.Matches(properties ?? string.Empty, @"(?m)^[ \t]*server-port[ \t]*[=:]?[ \t]*(?<v>[^\r\n]*)", RegexOptions.CultureInvariant))
                value = match.Groups["v"].Value.Trim();
            if (string.IsNullOrEmpty(value)) return DefaultPort;
            int port;
            if (!Regex.IsMatch(value, @"^\d{1,5}$") || !int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out port) || port < 1 || port > 65535)
                throw new InvalidDataException(AppLanguage.Text("The server-port value in server.properties is not a valid port: ", "La valeur de server-port dans server.properties n’est pas un port valide : ") + value);
            return port;
        }

        // Lit la sortie de « ss -ltnH » (ou « -lunH ») : colonnes État, Recv-Q, Send-Q, Adresse locale:port.
        internal static ListenState ParseListening(string ssOutput, int port)
        {
            bool loopback = false, open = false;
            foreach (string line in (ssOutput ?? string.Empty).Split('\n'))
            {
                string[] columns = line.Trim().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (columns.Length < 4) continue;
                Match local = Regex.Match(columns[3], @"^(?<h>.+):(?<p>\d{1,5})$");
                if (!local.Success || local.Groups["p"].Value.TrimStart('0') != port.ToString(CultureInfo.InvariantCulture)) continue;
                if (Regex.IsMatch(local.Groups["h"].Value, @"^(127\.|\[?::1\]?(%.*)?$|\[?::ffff:127\.)", RegexOptions.IgnoreCase)) loopback = true;
                else open = true;
            }
            return open ? ListenState.Open : loopback ? ListenState.LoopbackOnly : ListenState.None;
        }

        internal static string ParsePublicIp(string text)
        {
            string value = (text ?? string.Empty).Trim();
            IPAddress address;
            if (value.Length == 0 || value.Length > 45 || Regex.IsMatch(value, @"\s|%") || !IPAddress.TryParse(value, out address)) return null;
            // TryParse accepte « 1.2.3 » ou « 01.02.03.04 » : on exige quatre octets décimaux stricts.
            if (value.IndexOf(':') < 0 && !Regex.IsMatch(value, @"^(?:(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)\.){3}(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)$")) return null;
            if (address.AddressFamily != AddressFamily.InterNetwork && address.AddressFamily != AddressFamily.InterNetworkV6) return null;
            return address.ToString();
        }

        // Adresse source choisie par le serveur pour sortir sur Internet (« ip route get »).
        internal static string ParseRouteSource(string output)
        {
            Match match = Regex.Match(output ?? string.Empty, @"\bsrc\s+(?<ip>\d{1,3}(?:\.\d{1,3}){3})\b");
            return match.Success ? ParsePublicIp(match.Groups["ip"].Value) : null;
        }

        internal static string ValidateDomain(string domain)
        {
            string value = (domain ?? string.Empty).Trim().TrimEnd('.').ToLowerInvariant();
            if (value.Length == 0) return AppLanguage.Text("Enter the name players will type, for example mc.example.com.", "Saisissez le nom que les joueurs taperont, par exemple mc.exemple.fr.");
            string[] labels = value.Split('.');
            if (value.Length > 253 || labels.Length < 2 || Regex.IsMatch(labels[labels.Length - 1], @"^\d+$"))
                return AppLanguage.Text("This is not a valid domain name (an IP address cannot be used here).", "Ce n’est pas un nom de domaine valide (une adresse IP ne convient pas ici).");
            foreach (string label in labels)
                if (!Regex.IsMatch(label, @"^[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?$"))
                    return AppLanguage.Text("Invalid domain name: use letters, digits and hyphens only (no spaces or accents).", "Nom de domaine invalide : lettres, chiffres et tirets uniquement (ni espace ni accent).");
            return null;
        }

        internal static string NormalizeDomain(string domain) { return (domain ?? string.Empty).Trim().TrimEnd('.').ToLowerInvariant(); }

        internal static string ShareAddress(string host, int port)
        {
            if (port == DefaultPort) return host;
            return (host.IndexOf(':') >= 0 ? "[" + host + "]" : host) + ":" + port.ToString(CultureInfo.InvariantCulture);
        }

        internal static string DnsRecords(string domain, string ip, int port)
        {
            string error = ValidateDomain(domain);
            if (error != null) throw new ArgumentException(error, nameof(domain));
            if (ParsePublicIp(ip) == null) throw new ArgumentException(AppLanguage.Text("The public IP address is unknown.", "L’adresse IP publique est inconnue."), nameof(ip));
            string name = NormalizeDomain(domain);
            bool v6 = ip.IndexOf(':') >= 0;
            var text = new StringBuilder();
            text.AppendLine((v6 ? "AAAA" : "A") + "    " + name + "    " + ip);
            if (port != DefaultPort)
                text.AppendLine("SRV    _minecraft._tcp." + name + "    0 5 " + port.ToString(CultureInfo.InvariantCulture) + " " + name + ".");
            return text.ToString().TrimEnd();
        }

        internal static string FirewallCommands(int port, int? bedrockPort)
        {
            string text = "sudo ufw allow " + port.ToString(CultureInfo.InvariantCulture) + "/tcp";
            if (bedrockPort.HasValue) text += "\nsudo ufw allow " + bedrockPort.Value.ToString(CultureInfo.InvariantCulture) + "/udp";
            return text;
        }

        internal static string BuildReport(PublicAccessReport r, string domain)
        {
            var text = new StringBuilder();
            string yes = AppLanguage.Text("yes", "oui"), no = AppLanguage.Text("no", "non"), unknown = AppLanguage.Text("unknown", "inconnu");
            text.AppendLine(AppLanguage.Text("Java port (TCP): ", "Port Java (TCP) : ") + r.Port);
            text.AppendLine(AppLanguage.Text("Server listening: ", "Serveur à l’écoute : ") + Describe(r.Listening));
            text.AppendLine(AppLanguage.Text("Public IP: ", "IP publique : ") + (r.PublicIp ?? AppLanguage.Text("not detected", "non détectée")));
            text.AppendLine(AppLanguage.Text("Reachable from this PC: ", "Joignable depuis ce PC : ") + (r.Reachable == null ? unknown : r.Reachable.Value ? yes : no));
            text.AppendLine(AppLanguage.Text("Firewall ufw active: ", "Pare-feu ufw actif : ") + (r.UfwActive ? yes : no));
            if (r.BedrockPort.HasValue)
                text.AppendLine(AppLanguage.Text("Bedrock (Geyser) UDP port: ", "Port Bedrock (Geyser) UDP : ") + r.BedrockPort.Value + " - " + Describe(r.BedrockListening));
            text.AppendLine();
            foreach (string warning in Warnings(r)) text.AppendLine("! " + warning);
            string host = string.IsNullOrWhiteSpace(domain) ? r.PublicIp : ValidateDomain(domain) == null ? NormalizeDomain(domain) : r.PublicIp;
            if (host != null)
                text.AppendLine(AppLanguage.Text("Address to share: ", "Adresse à partager : ") + ShareAddress(host, r.Port));
            return text.ToString().TrimEnd();
        }

        private static string Describe(ListenState state)
        {
            switch (state)
            {
                case ListenState.Open: return AppLanguage.Text("yes", "oui");
                case ListenState.LoopbackOnly: return AppLanguage.Text("this machine only (127.0.0.1)", "cette machine seulement (127.0.0.1)");
                case ListenState.None: return AppLanguage.Text("no (server stopped?)", "non (serveur arrêté ?)");
                default: return AppLanguage.Text("unknown", "inconnu");
            }
        }

        internal static System.Collections.Generic.List<string> Warnings(PublicAccessReport r)
        {
            var list = new System.Collections.Generic.List<string>();
            if (r.Listening == ListenState.LoopbackOnly)
                list.Add(AppLanguage.Text("The server only listens on 127.0.0.1: check that server-ip is empty in server.properties.", "Le serveur n’écoute que sur 127.0.0.1 : vérifiez que server-ip est vide dans server.properties."));
            if (r.PublicIp == null)
                list.Add(AppLanguage.Text("The public IP could not be detected (no curl/wget on the server, or no Internet access).", "L’IP publique n’a pas pu être détectée (ni curl ni wget sur le serveur, ou pas d’accès à Internet)."));
            if (r.LocalIp != null && r.PublicIp != null && r.LocalIp != r.PublicIp)
                list.Add(AppLanguage.Text("The server is behind a router (its own address is " + r.LocalIp + "): forward the port on the router. If your provider shares one public IP between customers (CGNAT), port forwarding is impossible.", "Le serveur est derrière une box (son adresse propre est " + r.LocalIp + ") : redirigez le port sur la box. Si votre opérateur partage une IP publique entre clients (CGNAT), la redirection est impossible."));
            if (r.Reachable == false && r.Listening == ListenState.Open)
                list.Add(AppLanguage.Text("The server listens but is not reachable from this PC: firewall (ufw or provider), router, or you are testing from the same local network.", "Le serveur écoute mais n’est pas joignable depuis ce PC : pare-feu (ufw ou hébergeur), box, ou test fait depuis le même réseau local."));
            if (r.UfwActive)
                list.Add(AppLanguage.Text("ufw is active: the port must be allowed (commands below).", "ufw est actif : le port doit être autorisé (commandes ci-dessous)."));
            return list;
        }

        // ---- Accès réseau et serveur ----

        internal sealed class CommandResult { internal string Output; internal int Exit; }

        private static CommandResult Run(string commandLine)
        {
            return SshHub.Command(ssh =>
            {
                using (var command = ssh.CreateCommand(commandLine))
                {
                    command.CommandTimeout = TimeSpan.FromSeconds(20);
                    string output = command.Execute();
                    return new CommandResult { Output = output ?? string.Empty, Exit = command.ExitStatus ?? -1 };
                }
            }, true);
        }

        private static ListenState Listen(string flags, int port)
        {
            CommandResult result = Run("ss " + flags + " 2>/dev/null");
            return result.Exit != 0 ? ListenState.Unknown : ParseListening(result.Output, port);
        }

        // Lecture seule : rien n'est écrit sur le serveur.
        internal static PublicAccessReport Inspect(string directory)
        {
            if (HostMode.IsLocal)
                throw new InvalidOperationException(AppLanguage.Text("Public access help is only available when connected to an Ubuntu server.", "L’aide à l’accès public n’est disponible que connecté à un serveur Ubuntu."));
            var report = new PublicAccessReport();
            report.Port = ParseServerPort(ServerCommandTransport.DecodeProperties(ServerCommandTransport.ReadPropertiesBytes(directory)));
            report.Listening = Listen("-ltnH", report.Port);
            report.PublicIp = ParsePublicIp(Run("curl -fsS --max-time 8 " + IpService + " 2>/dev/null || wget -qO- -T 8 " + IpService + " 2>/dev/null").Output);
            if (report.PublicIp == null) report.PublicIp = ParsePublicIp(Form_connection.IP);
            report.LocalIp = ParseRouteSource(Run("ip -4 route get 1.1.1.1 2>/dev/null").Output);
            report.UfwActive = Run("systemctl is-active ufw 2>/dev/null").Output.Trim() == "active";
            try
            {
                BedrockState bedrock = BedrockCrossplay.Inspect(directory);
                if (bedrock.Geyser)
                {
                    report.BedrockPort = bedrock.Port;
                    report.BedrockListening = Listen("-lunH", bedrock.Port);
                }
            }
            catch (Exception ex) when (ex is IOException || ex is Renci.SshNet.Common.SshException || ex is InvalidDataException)
            {
                Form_connection.LogToFile("Public access: Bedrock state not read: " + ex.Message);
            }
            return report;
        }

        // Simple connexion TCP depuis ce PC vers IP:port (le UDP de Bedrock ne peut pas être testé ainsi).
        internal static async Task<bool?> CheckReachableAsync(string ip, int port, int timeoutMilliseconds)
        {
            if (ParsePublicIp(ip) == null) return null;
            using (var client = new TcpClient(IPAddress.Parse(ip).AddressFamily))
            {
                try
                {
                    Task connect = client.ConnectAsync(ip, port);
                    var observed = connect.ContinueWith(t => { var ignored = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
                    if (await Task.WhenAny(connect, Task.Delay(timeoutMilliseconds)) != connect) return false;
                    await connect;
                    return true;
                }
                catch (SocketException) { return false; }
            }
        }
    }
}
