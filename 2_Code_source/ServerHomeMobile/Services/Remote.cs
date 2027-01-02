using System.Security.Cryptography;
using System.Text;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace ServerHomeMobile.Services;

public static class Sh
{
    public static string Q(string value) => "'" + value.Replace("'", "'\\''") + "'";

    public static string Sha256Hex(string value)
    {
        using var hash = SHA256.Create();
        return Convert.ToHexString(hash.ComputeHash(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
    }
}

public sealed class RemoteException : Exception
{
    public RemoteException(string message) : base(message) { }
}

// Connexion SSH unique de l'application. Le mot de passe reste uniquement en mémoire.
public sealed class Remote
{
    public static Remote? Current { get; private set; }

    public string Host { get; }
    public int Port { get; }
    public string User { get; }
    public string Home { get; private set; } = "";
    public string ServersRoot => Home + "/VosServeurs";

    private readonly string password;
    private SshClient? ssh;
    private SftpClient? sftp;
    private readonly object gate = new object();

    private Remote(string host, int port, string user, string password)
    {
        Host = host; Port = port; User = user; this.password = password;
    }

    public static async Task<Remote> ConnectAsync(string host, int port, string user, string password)
    {
        var remote = new Remote(host, port, user, password);
        await Task.Run(() => remote.Open());
        Current = remote;
        return remote;
    }

    public static void Disconnect()
    {
        Remote? remote = Current;
        Current = null;
        remote?.Close();
    }

    private ConnectionInfo BuildInfo() => new ConnectionInfo(Host, Port, User, new PasswordAuthenticationMethod(User, password)) { Timeout = TimeSpan.FromSeconds(15) };

    // Confiance à la première connexion, puis refus si l'empreinte de l'hôte change.
    private void CheckHostKey(object? sender, HostKeyEventArgs e)
    {
        string key = "hostkey:" + Host + ":" + Port;
        string fingerprint = e.HostKeyName + " " + e.FingerPrintSHA256;
        string known = Preferences.Default.Get(key, "");
        if (known.Length == 0) { Preferences.Default.Set(key, fingerprint); e.CanTrust = true; }
        else e.CanTrust = known == fingerprint;
    }

    private void Open()
    {
        Close();
        var client = new SshClient(BuildInfo()) { KeepAliveInterval = TimeSpan.FromSeconds(30) };
        client.HostKeyReceived += CheckHostKey;
        try
        {
            client.Connect();
        }
        catch (SshConnectionException ex) when (ex.Message.Contains("host key", StringComparison.OrdinalIgnoreCase))
        {
            client.Dispose();
            throw new RemoteException("L'empreinte du serveur a changé : connexion refusée par sécurité.");
        }
        catch
        {
            client.Dispose();
            throw;
        }
        ssh = client;
        Home = Run("printf %s \"$HOME\"", TimeSpan.FromSeconds(10)).Trim();
        if (Home.Length == 0) throw new RemoteException("Impossible de déterminer le dossier personnel distant.");
    }

    private void Close()
    {
        lock (gate)
        {
            try { sftp?.Dispose(); } catch { }
            try { ssh?.Dispose(); } catch { }
            sftp = null; ssh = null;
        }
    }

    private SshClient Client()
    {
        lock (gate)
        {
            if (ssh == null || !ssh.IsConnected) Open();
            return ssh!;
        }
    }

    public string Run(string script, TimeSpan? timeout = null, string? stdin = null, bool throwOnError = true)
    {
        return RunFull(script, timeout, stdin, throwOnError).Output;
    }

    public (string Output, string Error, int ExitCode) RunFull(string script, TimeSpan? timeout = null, string? stdin = null, bool throwOnError = true)
    {
        using var command = Client().CreateCommand(script);
        command.CommandTimeout = timeout ?? TimeSpan.FromSeconds(30);
        string output;
        if (stdin == null) output = command.Execute();
        else
        {
            Task execution = command.ExecuteAsync(CancellationToken.None);
            using (var input = command.CreateInputStream())
            {
                byte[] bytes = Encoding.UTF8.GetBytes(stdin);
                input.Write(bytes, 0, bytes.Length);
                input.Flush();
            }
            execution.GetAwaiter().GetResult();
            output = command.Result;
        }
        int code = command.ExitStatus ?? -1;
        if (throwOnError && code != 0)
            throw new RemoteException(string.IsNullOrWhiteSpace(command.Error) ? "Échec de l'opération distante (code " + code + ")." : command.Error.Trim());
        return (output, command.Error, code);
    }

    // Commande avec sudo : le mot de passe SSH est transmis par l'entrée standard, jamais dans la ligne de commande.
    public string RunSudo(string script, TimeSpan? timeout = null)
    {
        if (password.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0) throw new RemoteException("Le mot de passe ne peut pas être utilisé avec sudo.");
        return Run("sudo -S -k -p '' /bin/sh -c " + Sh.Q(script), timeout ?? TimeSpan.FromMinutes(10), password + "\n");
    }

    // Exécute une commande longue en transmettant chaque ligne de sortie ; le mot de passe SSH (pour sudo) est envoyé par l'entrée standard si demandé.
    public (int ExitCode, string Error) RunStreaming(string script, TimeSpan timeout, bool sendPassword, Action<string> onLine)
    {
        if (sendPassword && password.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0) throw new RemoteException("Le mot de passe ne peut pas être utilisé avec sudo.");
        using var command = Client().CreateCommand(script);
        command.CommandTimeout = timeout;
        Task execution = command.ExecuteAsync(CancellationToken.None);
        if (sendPassword)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(password + "\n");
            try
            {
                using var input = command.CreateInputStream();
                input.Write(bytes, 0, bytes.Length);
                input.Flush();
            }
            finally { Array.Clear(bytes, 0, bytes.Length); }
        }
        using (var reader = new StreamReader(command.OutputStream))
        {
            string? line;
            while ((line = reader.ReadLine()) != null) onLine(line);
        }
        execution.GetAwaiter().GetResult();
        return (command.ExitStatus ?? -1, command.Error ?? "");
    }

    private SftpClient Files()
    {
        lock (gate)
        {
            if (sftp == null || !sftp.IsConnected)
            {
                try { sftp?.Dispose(); } catch { }
                var client = new SftpClient(BuildInfo());
                client.HostKeyReceived += CheckHostKey;
                client.Connect();
                sftp = client;
            }
            return sftp;
        }
    }

    public bool Exists(string path) { lock (gate) return Files().Exists(path); }

    public byte[] ReadBytes(string path, long maxSize = 8 * 1024 * 1024)
    {
        lock (gate)
        {
            var client = Files();
            if (client.GetAttributes(path).Size > maxSize) throw new RemoteException("Fichier trop volumineux.");
            using var stream = new MemoryStream();
            client.DownloadFile(path, stream);
            return stream.ToArray();
        }
    }

    public string ReadText(string path)
    {
        lock (gate) return Files().ReadAllText(path, new UTF8Encoding(false));
    }

    public void WriteText(string path, string text)
    {
        lock (gate) Files().WriteAllText(path, text, new UTF8Encoding(false));
    }
}
