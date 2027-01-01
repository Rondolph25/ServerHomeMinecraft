using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace ServerHomeMobile.Services;

public enum ListenState { Unknown, None, LoopbackOnly, Open }

public sealed class PublicAccessReport
{
    public int Port = PublicAccess.DefaultPort;
    public ListenState Listening = ListenState.Unknown;
    public string? PublicIp, LocalIp;
    public bool? Reachable;
    public bool UfwActive;
    public int? BedrockPort;
    public ListenState BedrockListening = ListenState.Unknown;
}

// Assistant « Accès public » : analyse en lecture seule (rien n'est modifié sur le serveur ni dans le DNS).
public static class PublicAccess
{
    public const int DefaultPort = 25565;
    private const string IpService = "https://api.ipify.org";

    // Comme java.util.Properties : la dernière occurrence gagne ; absent ou vide = 25565.
    public static int ParseServerPort(string? properties)
    {
        string? value = null;
        foreach (Match match in Regex.Matches(properties ?? "", @"(?m)^[ \t]*server-port[ \t]*[=:]?[ \t]*(?<v>[^\r\n]*)", RegexOptions.CultureInvariant))
            value = match.Groups["v"].Value.Trim();
        if (string.IsNullOrEmpty(value)) return DefaultPort;
        if (!Regex.IsMatch(value, @"^\d{1,5}$") || !int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int port) || port < 1 || port > 65535)
            throw new InvalidDataException("La valeur de server-port dans server.properties n'est pas un port valide : " + value);
        return port;
    }

    // Lit la sortie de « ss -ltnH » (ou « -lunH ») : colonnes État, Recv-Q, Send-Q, Adresse locale:port.
    public static ListenState ParseListening(string? ssOutput, int port)
    {
        bool loopback = false, open = false;
        foreach (string line in (ssOutput ?? "").Split('\n'))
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

    public static string? ParsePublicIp(string? text)
    {
        string value = (text ?? "").Trim();
        if (value.Length == 0 || value.Length > 45 || Regex.IsMatch(value, @"\s|%") || !IPAddress.TryParse(value, out IPAddress? address)) return null;
        // TryParse accepte « 1.2.3 » ou « 01.02.03.04 » : on exige quatre octets décimaux stricts.
        if (value.IndexOf(':') < 0 && !Regex.IsMatch(value, @"^(?:(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)\.){3}(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)$")) return null;
        if (address.AddressFamily != AddressFamily.InterNetwork && address.AddressFamily != AddressFamily.InterNetworkV6) return null;
        return address.ToString();
    }

    // Adresse source choisie par le serveur pour sortir sur Internet (« ip route get »).
    public static string? ParseRouteSource(string? output)
    {
        Match match = Regex.Match(output ?? "", @"\bsrc\s+(?<ip>\d{1,3}(?:\.\d{1,3}){3})\b");
        return match.Success ? ParsePublicIp(match.Groups["ip"].Value) : null;
    }

    public static string ShareAddress(string host, int port)
    {
        if (port == DefaultPort) return host;
        return (host.Contains(':') ? "[" + host + "]" : host) + ":" + port.ToString(CultureInfo.InvariantCulture);
    }

    public static string FirewallCommands(int port, int? bedrockPort)
    {
        string text = "sudo ufw allow " + port.ToString(CultureInfo.InvariantCulture) + "/tcp";
        if (bedrockPort.HasValue) text += "\nsudo ufw allow " + bedrockPort.Value.ToString(CultureInfo.InvariantCulture) + "/udp";
        return text;
    }

    private static string Describe(ListenState state) => state switch
    {
        ListenState.Open => "oui",
        ListenState.LoopbackOnly => "cette machine seulement (127.0.0.1)",
        ListenState.None => "non (serveur arrêté ?)",
        _ => "inconnu"
    };

    public static List<string> Warnings(PublicAccessReport r)
    {
        var list = new List<string>();
        if (r.Listening == ListenState.LoopbackOnly)
            list.Add("Le serveur n'écoute que sur 127.0.0.1 : vérifiez que server-ip est vide dans server.properties.");
        if (r.PublicIp == null)
            list.Add("L'IP publique n'a pas pu être détectée (ni curl ni wget sur le serveur, ou pas d'accès à Internet).");
        if (r.LocalIp != null && r.PublicIp != null && r.LocalIp != r.PublicIp)
            list.Add("Le serveur est derrière une box (son adresse propre est " + r.LocalIp + ") : redirigez le port sur la box. Si votre opérateur partage une IP publique entre clients (CGNAT), la redirection est impossible.");
        if (r.Reachable == false && r.Listening == ListenState.Open)
            list.Add("Le serveur écoute mais n'est pas joignable depuis ce téléphone : pare-feu (ufw ou hébergeur), box, ou test fait depuis le même réseau local.");
        if (r.UfwActive)
            list.Add("ufw est actif : le port doit être autorisé (commandes ci-dessous).");
        return list;
    }

    public static string BuildReport(PublicAccessReport r)
    {
        var text = new StringBuilder();
        text.AppendLine("Port Java (TCP) : " + r.Port);
        text.AppendLine("Serveur à l'écoute : " + Describe(r.Listening));
        text.AppendLine("IP publique : " + (r.PublicIp ?? "non détectée"));
        text.AppendLine("Joignable depuis ce téléphone : " + (r.Reachable == null ? "inconnu" : r.Reachable.Value ? "oui" : "non"));
        text.AppendLine("Pare-feu ufw actif : " + (r.UfwActive ? "oui" : "non"));
        if (r.BedrockPort.HasValue)
            text.AppendLine("Port Bedrock (Geyser) UDP : " + r.BedrockPort.Value + " - " + Describe(r.BedrockListening));
        text.AppendLine();
        foreach (string warning in Warnings(r)) text.AppendLine("! " + warning);
        if (r.PublicIp != null) text.AppendLine("Adresse à partager : " + ShareAddress(r.PublicIp, r.Port));
        return text.ToString().TrimEnd();
    }

    private static ListenState Listen(Remote remote, string flags, int port)
    {
        var result = remote.RunFull("ss " + flags + " 2>/dev/null", throwOnError: false);
        return result.ExitCode != 0 ? ListenState.Unknown : ParseListening(result.Output, port);
    }

    // Lecture seule : rien n'est écrit sur le serveur.
    public static PublicAccessReport Inspect(Remote remote, string directory)
    {
        var report = new PublicAccessReport();
        string properties = remote.Exists(directory + "/server.properties") ? remote.ReadText(directory + "/server.properties") : "";
        report.Port = ParseServerPort(properties);
        report.Listening = Listen(remote, "-ltnH", report.Port);
        report.PublicIp = ParsePublicIp(remote.RunFull("curl -fsS --max-time 8 " + IpService + " 2>/dev/null || wget -qO- -T 8 " + IpService + " 2>/dev/null", TimeSpan.FromSeconds(20), throwOnError: false).Output)
            ?? ParsePublicIp(remote.Host);
        report.LocalIp = ParseRouteSource(remote.RunFull("ip -4 route get 1.1.1.1 2>/dev/null", throwOnError: false).Output);
        report.UfwActive = remote.RunFull("systemctl is-active ufw 2>/dev/null", throwOnError: false).Output.Trim() == "active";
        BedrockState bedrock = Bedrock.Inspect(remote, directory);
        if (bedrock.Geyser)
        {
            report.BedrockPort = bedrock.Port;
            report.BedrockListening = Listen(remote, "-lunH", bedrock.Port);
        }
        return report;
    }

    // Simple connexion TCP depuis le téléphone vers IP:port (le UDP de Bedrock ne peut pas être testé ainsi).
    public static async Task<bool?> CheckReachableAsync(string? ip, int port, int timeoutMilliseconds)
    {
        if (ip == null || ParsePublicIp(ip) == null) return null;
        using var client = new TcpClient(IPAddress.Parse(ip).AddressFamily);
        try
        {
            Task connect = client.ConnectAsync(ip, port);
            _ = connect.ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
            if (await Task.WhenAny(connect, Task.Delay(timeoutMilliseconds)) != connect) return false;
            await connect;
            return true;
        }
        catch (SocketException) { return false; }
    }
}
