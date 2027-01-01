using System;
using System.Collections.Generic;
using System.Net.Sockets;
using System.Threading;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace ProjetInfo
{
    // Connexions SSH/SFTP réutilisées : évite une poignée de main SSH complète (plusieurs centaines de ms + CPU serveur) à chaque lecture périodique.
    internal static class SshHub
    {
        private sealed class IdleSftp { public string Key; public SftpClient Client; public DateTime Since; }

        private static readonly object gate = new object();
        private static readonly object connectGate = new object();
        private static readonly SemaphoreSlim channels = new SemaphoreSlim(6, 6);
        private static readonly List<IdleSftp> idle = new List<IdleSftp>();
        private static readonly Timer sweeper;
        private static SshClient shared;
        private static string sharedKey;
        private const int MaxIdlePerKey = 3;
        private static readonly TimeSpan IdleLifetime = TimeSpan.FromSeconds(90);

        static SshHub()
        {
            sweeper = new Timer(_ => Sweep(), null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));
            AppDomain.CurrentDomain.ProcessExit += (s, e) => CloseAll();
        }

        internal static ConnectionInfo CurrentInfo(int timeoutSeconds)
        {
            return new ConnectionInfo(Form_connection.IP, Form_connection.Nom_serveur,
                new PasswordAuthenticationMethod(Form_connection.Nom_serveur, Form_connection.MotDePasseGlobal)) { Timeout = TimeSpan.FromSeconds(timeoutSeconds) };
        }

        private static string KeyOf(ConnectionInfo info)
        {
            return info.Host + ":" + info.Port + ":" + info.Username + ":" + (Form_connection.MotDePasseGlobal ?? string.Empty).GetHashCode();
        }

        private static bool IsTransportFailure(Exception ex)
        {
            return ex is SshConnectionException || ex is SocketException || ex is ObjectDisposedException;
        }

        // Exécute une action sur la connexion SSH partagée (plusieurs commandes en parallèle sur des canaux distincts).
        // « retry » ne doit être vrai que pour les commandes sans effet de bord : une connexion réutilisée morte est alors refaite une fois.
        internal static T Command<T>(Func<SshClient, T> action, bool retry)
        {
            channels.Wait();
            try
            {
                for (int attempt = 0; ; attempt++)
                {
                    bool fresh;
                    SshClient client = Acquire(out fresh);
                    try { return action(client); }
                    catch (Exception ex) when (IsTransportFailure(ex))
                    {
                        Discard(client);
                        if (!retry || fresh || attempt > 0) throw;
                    }
                }
            }
            finally { channels.Release(); }
        }

        // La connexion (réseau, jusqu'à 10 s) se fait sous « connectGate » et non sous « gate » : Discard, Return, Sweep et le
        // réservoir SFTP ne sont ainsi jamais bloqués par une poignée de main lente. Un seul thread se connecte, les autres attendent son résultat.
        private static SshClient Acquire(out bool fresh)
        {
            string key = KeyOf(CurrentInfo(10));
            lock (gate)
            {
                if (shared != null && sharedKey == key && shared.IsConnected)
                {
                    fresh = false;
                    return shared;
                }
            }

            lock (connectGate)
            {
                SshClient stale;
                lock (gate)
                {
                    if (shared != null && sharedKey == key && shared.IsConnected)
                    {
                        fresh = false;
                        return shared;
                    }
                    stale = shared;
                    shared = null;
                }
                if (stale != null) { try { stale.Dispose(); } catch { } }

                var client = new SshClient(CurrentInfo(10)) { KeepAliveInterval = TimeSpan.FromSeconds(30) };
                try { client.Connect(); }
                catch { client.Dispose(); throw; }
                lock (gate)
                {
                    shared = client;
                    sharedKey = key;
                }
                fresh = true;
                return client;
            }
        }

        private static void Discard(SshClient client)
        {
            lock (gate)
            {
                if (ReferenceEquals(shared, client)) shared = null;
            }
            try { client.Dispose(); } catch { }
        }

        // Prête un client SFTP connecté ; Dispose le remet dans le réservoir au lieu de le fermer.
        internal static SftpLease Sftp(ConnectionInfo info, int operationSeconds)
        {
            string key = KeyOf(info);
            var timeout = TimeSpan.FromSeconds(operationSeconds);
            while (true)
            {
                IdleSftp entry = null;
                lock (gate)
                {
                    for (int i = idle.Count - 1; i >= 0; i--)
                    {
                        if (idle[i].Key != key) continue;
                        entry = idle[i];
                        idle.RemoveAt(i);
                        break;
                    }
                }
                if (entry == null) break;
                if (!entry.Client.IsConnected) { DisposeQuietly(entry.Client); continue; }
                entry.Client.OperationTimeout = timeout;
                if (DateTime.UtcNow - entry.Since > TimeSpan.FromSeconds(5))
                {
                    try { entry.Client.Exists("/"); }
                    catch { DisposeQuietly(entry.Client); continue; }
                }
                return new SftpLease(entry.Client, key);
            }

            var client = new SftpClient(info) { OperationTimeout = timeout, KeepAliveInterval = TimeSpan.FromSeconds(30) };
            try { client.Connect(); }
            catch { client.Dispose(); throw; }
            return new SftpLease(client, key);
        }

        internal static SftpLease Sftp(int operationSeconds)
        {
            return Sftp(CurrentInfo(15), operationSeconds);
        }

        internal static void Return(SftpClient client, string key)
        {
            if (!client.IsConnected) { DisposeQuietly(client); return; }
            lock (gate)
            {
                int count = 0;
                foreach (IdleSftp item in idle) if (item.Key == key) count++;
                if (count < MaxIdlePerKey)
                {
                    idle.Add(new IdleSftp { Key = key, Client = client, Since = DateTime.UtcNow });
                    return;
                }
            }
            DisposeQuietly(client);
        }

        private static void Sweep()
        {
            var expired = new List<SftpClient>();
            lock (gate)
            {
                DateTime limit = DateTime.UtcNow - IdleLifetime;
                for (int i = idle.Count - 1; i >= 0; i--)
                {
                    if (idle[i].Since >= limit && idle[i].Client.IsConnected) continue;
                    expired.Add(idle[i].Client);
                    idle.RemoveAt(i);
                }
            }
            foreach (SftpClient client in expired) DisposeQuietly(client);
        }

        internal static void CloseAll()
        {
            var clients = new List<SftpClient>();
            SshClient old;
            lock (gate)
            {
                foreach (IdleSftp item in idle) clients.Add(item.Client);
                idle.Clear();
                old = shared;
                shared = null;
            }
            foreach (SftpClient client in clients) DisposeQuietly(client);
            if (old != null) { try { old.Dispose(); } catch { } }
        }

        private static void DisposeQuietly(SftpClient client)
        {
            try { client.Dispose(); } catch { }
        }
    }

    internal sealed class SftpLease : IDisposable
    {
        private readonly string key;
        private SftpClient client;
        internal SftpLease(SftpClient client, string key) { this.client = client; this.key = key; }
        internal SftpClient Client { get { return client; } }
        // À appeler si l'opération a laissé la session dans un état douteux : le client est alors fermé au lieu d'être réutilisé.
        internal void Invalidate()
        {
            SftpClient current = Interlocked.Exchange(ref client, null);
            if (current != null) { try { current.Dispose(); } catch { } }
        }
        public void Dispose()
        {
            SftpClient current = Interlocked.Exchange(ref client, null);
            if (current != null) SshHub.Return(current, key);
        }
    }
}
