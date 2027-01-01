using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Sftp;

namespace ProjetInfo
{
    // Mode d'hébergement : « distant » (SSH vers Ubuntu) ou « local » (ce PC Windows).
    // Les formulaires existants parlent toujours à des chemins Linux (/home/<user>/VosServeurs/...) : en mode local
    // les façades SftpClient/SshClient ci-dessous traduisent ces chemins vers le disque Windows.
    internal static class HostMode
    {
        internal const string User = "local";
        internal static bool IsLocal { get; private set; }
        internal static string Home { get { return "/home/" + User; } }
        internal static string HostRoot { get { return Path.Combine(AppDataPaths.Root, "Host"); } }

        internal static void EnterLocal()
        {
            IsLocal = true;
            LocalShell.ResetCwd();
            Form_connection.IP = "localhost";
            Form_connection.Nom_serveur = User;
            Form_connection.MotDePasseGlobal = "local";
            Directory.CreateDirectory(LocalPaths.Servers);
            Directory.CreateDirectory(Path.Combine(HostRoot, "Home"));
            LocalScheduler.Ensure();
        }

        internal static void LeaveLocal()
        {
            IsLocal = false;
            Form_connection.IP = null;
            Form_connection.Nom_serveur = null;
            Form_connection.MotDePasseGlobal = null;
        }

        private static string Normalize(string path)
        {
            string p = (path ?? string.Empty).Replace('\\', '/');
            if (!p.StartsWith("/", StringComparison.Ordinal)) p = Home + "/" + p;
            var parts = new List<string>();
            foreach (string part in p.Split('/'))
            {
                if (part.Length == 0 || part == ".") continue;
                if (part == "..") { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); continue; }
                parts.Add(part);
            }
            return "/" + string.Join("/", parts);
        }

        private static string Join(string root, string rest)
        {
            if (rest.Length == 0) return root;
            return Path.Combine(root, rest.Replace('/', Path.DirectorySeparatorChar));
        }

        // Chemin Linux virtuel -> chemin Windows réel.
        internal static string ToWindows(string remotePath)
        {
            string p = Normalize(remotePath);
            string servers = Home + "/VosServeurs";
            if (p == servers || p.StartsWith(servers + "/", StringComparison.Ordinal))
                return Join(LocalPaths.Servers, p.Substring(servers.Length).TrimStart('/'));
            if (p == Home || p.StartsWith(Home + "/", StringComparison.Ordinal))
                return Join(Path.Combine(HostRoot, "Home"), p.Substring(Home.Length).TrimStart('/'));
            if (p == "/tmp" || p.StartsWith("/tmp/", StringComparison.Ordinal))
                return Join(Path.Combine(HostRoot, "Tmp"), p.Substring(4).TrimStart('/'));
            return Join(Path.Combine(HostRoot, "Root"), p.TrimStart('/'));
        }

        // Chemin Windows réel -> chemin Linux virtuel (utile pour faire parler les formulaires).
        internal static string ToRemote(string windowsPath)
        {
            string full = Path.GetFullPath(windowsPath).TrimEnd('\\');
            string servers = Path.GetFullPath(LocalPaths.Servers).TrimEnd('\\');
            if (string.Equals(full, servers, StringComparison.OrdinalIgnoreCase)) return Home + "/VosServeurs";
            if (full.StartsWith(servers + "\\", StringComparison.OrdinalIgnoreCase))
                return Home + "/VosServeurs/" + full.Substring(servers.Length + 1).Replace('\\', '/');
            string home = Path.GetFullPath(Path.Combine(HostRoot, "Home")).TrimEnd('\\');
            if (string.Equals(full, home, StringComparison.OrdinalIgnoreCase)) return Home;
            if (full.StartsWith(home + "\\", StringComparison.OrdinalIgnoreCase))
                return Home + "/" + full.Substring(home.Length + 1).Replace('\\', '/');
            return full.Replace('\\', '/');
        }

        internal static string ServerDirectory(string serverName)
        {
            return Home + "/VosServeurs/" + serverName;
        }
    }

    internal sealed class LocalSftpFile : ISftpFile
    {
        private readonly FileSystemInfo info;
        private readonly string fullName;
        private readonly string name;

        internal LocalSftpFile(string fullName, string name, FileSystemInfo info)
        {
            this.fullName = fullName;
            this.name = name;
            this.info = info;
        }

        private bool IsLink { get { return (info.Attributes & FileAttributes.ReparsePoint) != 0; } }
        private bool IsDir { get { return info is DirectoryInfo && !IsLink; } }

        internal static SftpFileAttributes BuildAttributes(FileSystemInfo info)
        {
            bool link = (info.Attributes & FileAttributes.ReparsePoint) != 0;
            bool dir = info is DirectoryInfo;
            uint type = link ? 0xA000u : dir ? 0x4000u : 0x8000u;
            uint mode = type | (dir ? 0x1EDu : 0x1A4u);
            long size = info is FileInfo ? ((FileInfo)info).Length : 4096;
            // Le constructeur de SftpFileAttributes est interne à SSH.NET.
            return (SftpFileAttributes)Activator.CreateInstance(typeof(SftpFileAttributes),
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public,
                null, new object[] { info.LastAccessTimeUtc, info.LastWriteTimeUtc, size, 0, 0, mode, new Dictionary<string, string>() }, null);
        }

        public SftpFileAttributes Attributes { get { return BuildAttributes(info); } }
        public string FullName { get { return fullName; } }
        public string Name { get { return name; } }
        public DateTime LastAccessTime { get { return info.LastAccessTime; } set { } }
        public DateTime LastWriteTime { get { return info.LastWriteTime; } set { } }
        public DateTime LastAccessTimeUtc { get { return info.LastAccessTimeUtc; } set { } }
        public DateTime LastWriteTimeUtc { get { return info.LastWriteTimeUtc; } set { } }
        public long Length { get { return info is FileInfo ? ((FileInfo)info).Length : 4096; } }
        public int UserId { get { return 0; } set { } }
        public int GroupId { get { return 0; } set { } }
        public bool IsSocket { get { return false; } }
        public bool IsSymbolicLink { get { return IsLink; } }
        public bool IsRegularFile { get { return info is FileInfo && !IsLink; } }
        public bool IsBlockDevice { get { return false; } }
        public bool IsDirectory { get { return IsDir; } }
        public bool IsCharacterDevice { get { return false; } }
        public bool IsNamedPipe { get { return false; } }
        public bool OwnerCanRead { get { return true; } set { } }
        public bool OwnerCanWrite { get { return true; } set { } }
        public bool OwnerCanExecute { get { return true; } set { } }
        public bool GroupCanRead { get { return true; } set { } }
        public bool GroupCanWrite { get { return false; } set { } }
        public bool GroupCanExecute { get { return true; } set { } }
        public bool OthersCanRead { get { return true; } set { } }
        public bool OthersCanWrite { get { return false; } set { } }
        public bool OthersCanExecute { get { return true; } set { } }
        public void SetPermissions(short mode) { }
        public void Delete() { if (info is DirectoryInfo) ((DirectoryInfo)info).Delete(false); else info.Delete(); }
        public Task DeleteAsync(CancellationToken cancellationToken) { Delete(); return Task.FromResult(0); }
        public void MoveTo(string destination)
        {
            string target = HostMode.ToWindows(destination);
            if (info is DirectoryInfo) ((DirectoryInfo)info).MoveTo(target); else ((FileInfo)info).MoveTo(target);
        }
        public void UpdateStatus() { info.Refresh(); }
    }

    // Même API que Renci.SshNet.SftpClient (seule la partie utilisée par l'application) ; masque volontairement le type de SSH.NET.
    internal sealed class SftpClient : IDisposable
    {
        private readonly Renci.SshNet.SftpClient remote;
        private bool localConnected;
        private TimeSpan localOperationTimeout = TimeSpan.FromSeconds(30);
        private TimeSpan localKeepAlive;
        private uint localBufferSize = 32768;

        private readonly ConnectionInfo connectionInfo;

        internal SftpClient(ConnectionInfo info)
        {
            connectionInfo = info;
            if (!HostMode.IsLocal) remote = new Renci.SshNet.SftpClient(info);
        }

        internal SftpClient(string host, string user, string password)
            : this(new ConnectionInfo(host, user, new PasswordAuthenticationMethod(user, password)))
        {
        }

        public ConnectionInfo ConnectionInfo { get { return connectionInfo; } }

        private bool Local { get { return remote == null; } }

        public bool IsConnected { get { return Local ? localConnected : remote.IsConnected; } }
        public TimeSpan OperationTimeout { get { return Local ? localOperationTimeout : remote.OperationTimeout; } set { if (Local) localOperationTimeout = value; else remote.OperationTimeout = value; } }
        public TimeSpan KeepAliveInterval { get { return Local ? localKeepAlive : remote.KeepAliveInterval; } set { if (Local) localKeepAlive = value; else remote.KeepAliveInterval = value; } }
        public uint BufferSize { get { return Local ? localBufferSize : remote.BufferSize; } set { if (Local) localBufferSize = value; else remote.BufferSize = value; } }

        public void Connect() { if (Local) localConnected = true; else remote.Connect(); }
        public void Disconnect() { if (Local) localConnected = false; else remote.Disconnect(); }
        public void Dispose() { if (!Local) remote.Dispose(); localConnected = false; }

        private static string Win(string path) { return HostMode.ToWindows(path); }

        private static FileSystemInfo Find(string windowsPath)
        {
            if (Directory.Exists(windowsPath)) return new DirectoryInfo(windowsPath);
            if (File.Exists(windowsPath)) return new FileInfo(windowsPath);
            return null;
        }

        private static FileSystemInfo Require(string remotePath)
        {
            FileSystemInfo info = Find(Win(remotePath));
            if (info == null) throw new SftpPathNotFoundException("No such file: " + remotePath);
            return info;
        }

        private static string Leaf(string remotePath)
        {
            string trimmed = (remotePath ?? string.Empty).TrimEnd('/');
            int slash = trimmed.LastIndexOf('/');
            return slash >= 0 ? trimmed.Substring(slash + 1) : trimmed;
        }

        public bool Exists(string path)
        {
            if (!Local) return remote.Exists(path);
            string win = Win(path);
            return File.Exists(win) || Directory.Exists(win);
        }

        public SftpFileAttributes GetAttributes(string path)
        {
            if (!Local) return remote.GetAttributes(path);
            return LocalSftpFile.BuildAttributes(Require(path));
        }

        public ISftpFile Get(string path)
        {
            if (!Local) return remote.Get(path);
            FileSystemInfo info = Require(path);
            return new LocalSftpFile(path, Leaf(path), info);
        }

        public IEnumerable<ISftpFile> ListDirectory(string path, Action<int> listCallback = null)
        {
            if (!Local) return remote.ListDirectory(path, listCallback);
            string win = Win(path);
            if (!Directory.Exists(win)) throw new SftpPathNotFoundException("No such directory: " + path);
            string baseRemote = path.TrimEnd('/');
            var result = new List<ISftpFile>();
            var self = new DirectoryInfo(win);
            result.Add(new LocalSftpFile(baseRemote + "/.", ".", self));
            result.Add(new LocalSftpFile(baseRemote + "/..", "..", self));
            foreach (FileSystemInfo entry in self.EnumerateFileSystemInfos())
                result.Add(new LocalSftpFile(baseRemote + "/" + entry.Name, entry.Name, entry));
            if (listCallback != null) listCallback(result.Count);
            return result;
        }

        public void UploadFile(Stream input, string path) { UploadFile(input, path, true, null); }
        public void UploadFile(Stream input, string path, bool canOverride) { UploadFile(input, path, canOverride, null); }
        public void UploadFile(Stream input, string path, Action<ulong> uploadCallback) { UploadFile(input, path, true, uploadCallback); }
        public void UploadFile(Stream input, string path, bool canOverride, Action<ulong> uploadCallback)
        {
            if (!Local) { remote.UploadFile(input, path, canOverride, uploadCallback); return; }
            string win = Win(path);
            string parent = Path.GetDirectoryName(win);
            if (!Directory.Exists(parent)) throw new SftpPathNotFoundException("No such directory: " + path);
            if (!canOverride && (File.Exists(win) || Directory.Exists(win))) throw new SshException("Failure: file already exists: " + path);
            using (var output = new FileStream(win, FileMode.Create, FileAccess.Write, FileShare.Read))
                Copy(input, output, uploadCallback);
        }

        public void DownloadFile(string path, Stream output) { DownloadFile(path, output, null); }
        public void DownloadFile(string path, Stream output, Action<ulong> downloadCallback)
        {
            if (!Local) { remote.DownloadFile(path, output, downloadCallback); return; }
            string win = Win(path);
            if (!File.Exists(win)) throw new SftpPathNotFoundException("No such file: " + path);
            using (var input = new FileStream(win, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                Copy(input, output, downloadCallback);
        }

        private static void Copy(Stream input, Stream output, Action<ulong> callback)
        {
            var buffer = new byte[81920];
            ulong total = 0;
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                output.Write(buffer, 0, read);
                total += (ulong)read;
                if (callback != null) callback(total);
            }
            output.Flush();
        }

        public Stream OpenRead(string path)
        {
            if (!Local) return remote.OpenRead(path);
            string win = Win(path);
            if (!File.Exists(win)) throw new SftpPathNotFoundException("No such file: " + path);
            return new FileStream(win, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }

        public Stream OpenWrite(string path)
        {
            if (!Local) return remote.OpenWrite(path);
            return Open(path, FileMode.OpenOrCreate, FileAccess.Write);
        }

        public Stream Create(string path)
        {
            if (!Local) return remote.Create(path);
            return Open(path, FileMode.Create, FileAccess.ReadWrite);
        }

        public Stream Open(string path, FileMode mode) { return Open(path, mode, mode == FileMode.Append ? FileAccess.Write : FileAccess.ReadWrite); }
        public Stream Open(string path, FileMode mode, FileAccess access)
        {
            if (!Local) return remote.Open(path, mode, access);
            string win = Win(path);
            string parent = Path.GetDirectoryName(win);
            if (!Directory.Exists(parent)) throw new SftpPathNotFoundException("No such directory: " + path);
            if (mode == FileMode.Open && !File.Exists(win)) throw new SftpPathNotFoundException("No such file: " + path);
            return new FileStream(win, mode, access, FileShare.ReadWrite | FileShare.Delete);
        }

        public void DeleteFile(string path)
        {
            if (!Local) { remote.DeleteFile(path); return; }
            string win = Win(path);
            if (!File.Exists(win)) throw new SftpPathNotFoundException("No such file: " + path);
            File.SetAttributes(win, FileAttributes.Normal);
            File.Delete(win);
        }

        public void DeleteDirectory(string path)
        {
            if (!Local) { remote.DeleteDirectory(path); return; }
            string win = Win(path);
            if (!Directory.Exists(win)) throw new SftpPathNotFoundException("No such directory: " + path);
            Directory.Delete(win, false);
        }

        public void Delete(string path)
        {
            if (!Local) { remote.Delete(path); return; }
            string win = Win(path);
            if (Directory.Exists(win)) Directory.Delete(win, false);
            else DeleteFile(path);
        }

        public void CreateDirectory(string path)
        {
            if (!Local) { remote.CreateDirectory(path); return; }
            string win = Win(path);
            if (File.Exists(win) || Directory.Exists(win)) throw new SshException("Failure: already exists: " + path);
            string parent = Path.GetDirectoryName(win);
            if (!Directory.Exists(parent)) throw new SftpPathNotFoundException("No such directory: " + path);
            Directory.CreateDirectory(win);
        }

        public void RenameFile(string oldPath, string newPath) { RenameFile(oldPath, newPath, false); }
        public void RenameFile(string oldPath, string newPath, bool isPosix)
        {
            if (!Local) { remote.RenameFile(oldPath, newPath, isPosix); return; }
            string from = Win(oldPath);
            string to = Win(newPath);
            if (Directory.Exists(from))
            {
                if (File.Exists(to) || Directory.Exists(to)) throw new SshException("Failure: destination exists: " + newPath);
                Directory.Move(from, to);
                return;
            }
            if (!File.Exists(from)) throw new SftpPathNotFoundException("No such file: " + oldPath);
            if (Directory.Exists(to) || (File.Exists(to) && !isPosix)) throw new SshException("Failure: destination exists: " + newPath);
            if (File.Exists(to)) File.Delete(to);
            File.Move(from, to);
        }

        public void ChangePermissions(string path, short mode)
        {
            if (!Local) { remote.ChangePermissions(path, mode); return; }
            Require(path);
        }

        public DateTime GetLastWriteTime(string path) { return Local ? Require(path).LastWriteTime : remote.GetLastWriteTime(path); }
        public DateTime GetLastWriteTimeUtc(string path) { return Local ? Require(path).LastWriteTimeUtc : remote.GetLastWriteTimeUtc(path); }

        public string ReadAllText(string path) { return Local ? File.ReadAllText(RequireFile(path), new UTF8Encoding(false)) : remote.ReadAllText(path); }
        public string ReadAllText(string path, Encoding encoding) { return Local ? File.ReadAllText(RequireFile(path), encoding) : remote.ReadAllText(path, encoding); }
        public string[] ReadAllLines(string path) { return Local ? File.ReadAllLines(RequireFile(path)) : remote.ReadAllLines(path); }
        public byte[] ReadAllBytes(string path) { return Local ? File.ReadAllBytes(RequireFile(path)) : remote.ReadAllBytes(path); }
        public void WriteAllText(string path, string contents) { if (Local) File.WriteAllText(WritableFile(path), contents, new UTF8Encoding(false)); else remote.WriteAllText(path, contents); }
        public void WriteAllText(string path, string contents, Encoding encoding) { if (Local) File.WriteAllText(WritableFile(path), contents, encoding); else remote.WriteAllText(path, contents, encoding); }
        public void WriteAllBytes(string path, byte[] bytes) { if (Local) File.WriteAllBytes(WritableFile(path), bytes); else remote.WriteAllBytes(path, bytes); }
        public void WriteAllLines(string path, IEnumerable<string> contents) { if (Local) File.WriteAllLines(WritableFile(path), contents, new UTF8Encoding(false)); else remote.WriteAllLines(path, contents); }
        public void AppendAllText(string path, string contents) { if (Local) File.AppendAllText(WritableFile(path), contents, new UTF8Encoding(false)); else remote.AppendAllText(path, contents); }

        private string RequireFile(string path)
        {
            string win = Win(path);
            if (!File.Exists(win)) throw new SftpPathNotFoundException("No such file: " + path);
            return win;
        }

        private string WritableFile(string path)
        {
            string win = Win(path);
            if (!Directory.Exists(Path.GetDirectoryName(win))) throw new SftpPathNotFoundException("No such directory: " + path);
            return win;
        }
    }

    // Même API que Renci.SshNet.SshClient pour les commandes ; en mode local, les commandes sont exécutées par LocalShell.
    internal sealed class SshClient : IDisposable
    {
        private readonly Renci.SshNet.SshClient remote;
        private bool localConnected;
        private TimeSpan localKeepAlive;

        internal SshClient(ConnectionInfo info)
        {
            if (!HostMode.IsLocal) remote = new Renci.SshNet.SshClient(info);
        }

        internal SshClient(string host, string user, string password)
            : this(new ConnectionInfo(host, user, new PasswordAuthenticationMethod(user, password)))
        {
        }

        private bool Local { get { return remote == null; } }
        public bool IsConnected { get { return Local ? localConnected : remote.IsConnected; } }
        public TimeSpan KeepAliveInterval { get { return Local ? localKeepAlive : remote.KeepAliveInterval; } set { if (Local) localKeepAlive = value; else remote.KeepAliveInterval = value; } }
        public void Connect() { if (Local) localConnected = true; else remote.Connect(); }
        public void Disconnect() { if (Local) localConnected = false; else remote.Disconnect(); }
        public void Dispose() { if (!Local) remote.Dispose(); localConnected = false; }

        public void AddForwardedPort(ForwardedPort port)
        {
            if (Local) throw new NotSupportedException("Port forwarding is not needed in local Windows mode.");
            remote.AddForwardedPort(port);
        }

        public void RemoveForwardedPort(ForwardedPort port)
        {
            if (!Local) remote.RemoveForwardedPort(port);
        }

        public SshCommand CreateCommand(string commandText)
        {
            return Local ? new SshCommand(commandText) : new SshCommand(remote.CreateCommand(commandText));
        }

        public SshCommand RunCommand(string commandText)
        {
            SshCommand command = CreateCommand(commandText);
            command.Execute();
            return command;
        }
    }

    internal sealed class SshCommand : IDisposable
    {
        private readonly Renci.SshNet.SshCommand remote;
        private readonly string text;
        private string localResult = string.Empty;
        private string localError = string.Empty;
        private int? localExit;
        private TimeSpan localTimeout = TimeSpan.FromSeconds(30);

        internal SshCommand(Renci.SshNet.SshCommand remote) { this.remote = remote; }
        internal SshCommand(string text) { this.text = text; }

        private bool Local { get { return remote == null; } }

        public TimeSpan CommandTimeout { get { return Local ? localTimeout : remote.CommandTimeout; } set { if (Local) localTimeout = value; else remote.CommandTimeout = value; } }
        public string Result { get { return Local ? localResult : remote.Result; } }
        public string Error { get { return Local ? localError : remote.Error; } }
        public int? ExitStatus { get { return Local ? localExit : remote.ExitStatus; } }

        public string Execute()
        {
            if (!Local) return remote.Execute();
            LocalShellResult result = LocalShell.Run(text, localTimeout);
            localResult = result.Output;
            localError = result.Error;
            localExit = result.ExitCode;
            return localResult;
        }

        public Task ExecuteAsync(CancellationToken cancellationToken)
        {
            if (!Local) return remote.ExecuteAsync(cancellationToken);
            return Task.Run(() => Execute(), cancellationToken);
        }

        public Stream CreateInputStream()
        {
            if (!Local) return remote.CreateInputStream();
            throw new NotSupportedException("Interactive input is not available in local Windows mode.");
        }

        public Stream OutputStream
        {
            get
            {
                if (!Local) return remote.OutputStream;
                throw new NotSupportedException("Streaming output is not available in local Windows mode.");
            }
        }

        public Stream ExtendedOutputStream
        {
            get
            {
                if (!Local) return remote.ExtendedOutputStream;
                throw new NotSupportedException("Streaming output is not available in local Windows mode.");
            }
        }

        public void Dispose() { if (!Local) remote.Dispose(); }
    }
}
