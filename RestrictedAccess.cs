using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Renci.SshNet;

namespace ProjetInfo
{
    internal sealed class CtlResult
    {
        internal string Output = string.Empty;
        internal string Error = string.Empty;
        internal int Exit;
    }

    internal sealed class SetupResult
    {
        internal string Output = string.Empty;
        internal string Notes = string.Empty;
    }

    // Comptes Linux restreints : console + démarrage/arrêt uniquement, via un shell de connexion dédié et un script sudo.
    // Les noms de serveur et les commandes transitent en hexadécimal pour qu'aucun shell ne les interprète jamais.
    internal static class RestrictedAccess
    {
        internal const string Marker = "SERVERHOME_CTL";
        private static readonly Regex AccountPattern = new Regex("^[a-z][a-z0-9_-]{2,30}$", RegexOptions.CultureInvariant);
        private static readonly Regex OwnerPattern = new Regex("^[a-z_][a-z0-9_-]*$", RegexOptions.CultureInvariant);
        private static readonly Regex HexPattern = new Regex("^([0-9a-fA-F]{2})+$", RegexOptions.CultureInvariant);

        internal static string Hex(string text)
        {
            var builder = new StringBuilder();
            foreach (byte b in Encoding.UTF8.GetBytes(text ?? string.Empty)) builder.Append(b.ToString("x2"));
            return builder.ToString();
        }

        internal static string FromHex(string hex)
        {
            if (hex == null || !HexPattern.IsMatch(hex)) throw new FormatException("Invalid hexadecimal text.");
            var bytes = new byte[hex.Length / 2];
            for (int i = 0; i < bytes.Length; i++) bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            return Encoding.UTF8.GetString(bytes);
        }

        internal static string Quote(string value) { return "'" + value.Replace("'", "'\\''") + "'"; }

        internal static string ValidateAccountName(string name, string owner)
        {
            if (name == null || !AccountPattern.IsMatch(name))
                return AppLanguage.Text("The account name must have 3 to 31 characters: lowercase letters, digits, - and _, starting with a letter.", "Le nom du compte doit faire 3 à 31 caractères : lettres minuscules, chiffres, - et _, en commençant par une lettre.");
            if (string.Equals(name, owner, StringComparison.Ordinal))
                return AppLanguage.Text("The restricted account must differ from your own account.", "Le compte restreint doit être différent de votre propre compte.");
            return null;
        }

        internal static string ValidatePassword(string password)
        {
            if (string.IsNullOrEmpty(password) || password.Length < 8 || password.Length > 128)
                return AppLanguage.Text("The password must have 8 to 128 characters.", "Le mot de passe doit faire 8 à 128 caractères.");
            foreach (char c in password)
                if (char.IsControl(c)) return AppLanguage.Text("The password cannot contain control characters.", "Le mot de passe ne peut pas contenir de caractères de contrôle.");
            return null;
        }

        internal static string Script(string name)
        {
            using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("ServerHome." + name + ".sh"))
            {
                if (stream == null) throw new InvalidOperationException(AppLanguage.Text("A restricted-account script is missing from the application: ", "Un script de compte restreint est absent de l’application : ") + name);
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                    return reader.ReadToEnd().Replace("\r\n", "\n");
            }
        }

        // ---- Côté compte restreint (console) ----

        private static CtlResult Ctl(string arguments, bool idempotent)
        {
            return SshHub.Command(ssh =>
            {
                using (var command = ssh.CreateCommand("serverhome-ctl " + arguments))
                {
                    command.CommandTimeout = TimeSpan.FromSeconds(30);
                    string output = command.Execute();
                    return new CtlResult { Output = output ?? string.Empty, Error = command.Error ?? string.Empty, Exit = command.ExitStatus ?? -1 };
                }
            }, idempotent);
        }

        private static string Checked(CtlResult result)
        {
            if (result.Exit != 0)
                throw new IOException(AppLanguage.Text("Remote operation failed: ", "Échec de l’opération distante : ") + (string.IsNullOrWhiteSpace(result.Error) ? AppLanguage.Text("exit code ", "code de sortie ") + result.Exit : result.Error.Trim()));
            return result.Output;
        }

        // Toute erreur = compte normal : la connexion SSH habituelle prend alors le relais.
        internal static bool DetectRestricted()
        {
            try
            {
                CtlResult result = Ctl("ping", true);
                return result.Exit == 0 && result.Output.StartsWith(Marker, StringComparison.Ordinal);
            }
            catch { return false; }
        }

        internal static List<string> ListServers()
        {
            var names = new List<string>();
            foreach (string line in Checked(Ctl("list", true)).Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string token = line.Trim();
                if (token.Length == 0) continue;
                try { names.Add(FromHex(token)); } catch (FormatException) { }
            }
            names.Sort(StringComparer.OrdinalIgnoreCase);
            return names;
        }

        internal static string Status(string server) { return Checked(Ctl("status " + Hex(server), true)).Trim(); }
        internal static string Start(string server) { return Checked(Ctl("start " + Hex(server), false)).Trim(); }
        internal static string Stop(string server) { return Checked(Ctl("stop " + Hex(server), false)).Trim(); }

        internal static string Send(string server, string command)
        {
            if (string.IsNullOrWhiteSpace(command)) throw new ArgumentException(AppLanguage.Text("Enter a command.", "Saisissez une commande."));
            return Checked(Ctl("send " + Hex(server) + " " + Hex(command.Trim()), false)).Trim();
        }

        // Renvoie null si aucune session n'existe.
        internal static string Capture(string server)
        {
            string output = Checked(Ctl("capture " + Hex(server), true));
            if (output.StartsWith("CAPTURED", StringComparison.Ordinal))
            {
                string body = output.Substring("CAPTURED".Length);
                return body.StartsWith("\n", StringComparison.Ordinal) ? body.Substring(1) : body;
            }
            return null;
        }

        // ---- Côté administrateur (compte normal avec sudo) ----

        private static void Upload(SftpClient sftp, string path, string text)
        {
            using (var input = new MemoryStream(new UTF8Encoding(false).GetBytes(text)))
                sftp.UploadFile(input, path, true);
        }

        internal static SetupResult RunSetup(string action, string account, string password)
        {
            if (HostMode.IsLocal)
                throw new InvalidOperationException(AppLanguage.Text("Restricted Linux accounts are only available when connected to an Ubuntu server.", "Les comptes Linux restreints ne sont disponibles que connecté à un serveur Ubuntu."));
            string owner = Form_connection.Nom_serveur;
            string sshPassword = Form_connection.MotDePasseGlobal;
            if (owner == null || !OwnerPattern.IsMatch(owner))
                throw new InvalidOperationException(AppLanguage.Text("This SSH account name is not supported.", "Le nom de ce compte SSH n’est pas pris en charge."));
            if (string.IsNullOrEmpty(sshPassword) || sshPassword.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0)
                throw new InvalidOperationException(AppLanguage.Text("The SSH password cannot be used for sudo.", "Le mot de passe SSH ne peut pas être utilisé pour sudo."));
            if (action != "list" && action != "create" && action != "password" && action != "delete")
                throw new ArgumentException("action");
            bool needsAccount = action != "list";
            if (needsAccount)
            {
                string error = ValidateAccountName(account, owner);
                if (error != null) throw new ArgumentException(error);
            }
            bool needsPassword = action == "create" || action == "password";
            if (needsPassword)
            {
                string error = ValidatePassword(password);
                if (error != null) throw new ArgumentException(error);
            }

            string staging = "/home/" + owner + "/.serverhome-setup-" + Guid.NewGuid().ToString("N");
            var uploaded = new List<string>();
            try
            {
                using (var lease = SshHub.Sftp(30))
                {
                    SftpClient sftp = lease.Client;
                    sftp.CreateDirectory(staging);
                    sftp.ChangePermissions(staging, 700);
                    Upload(sftp, staging + "/setup.sh", Script("RestrictedSetup")); uploaded.Add("setup.sh");
                    if (action == "create")
                    {
                        Upload(sftp, staging + "/ctl.sh", Script("RestrictedCtl")); uploaded.Add("ctl.sh");
                        Upload(sftp, staging + "/shell.sh", Script("RestrictedShell")); uploaded.Add("shell.sh");
                    }
                    if (needsPassword)
                    {
                        Upload(sftp, staging + "/password", account + ":" + password + "\n"); uploaded.Add("password");
                        sftp.ChangePermissions(staging + "/password", 600);
                    }
                }

                string commandLine = "sudo -S -k -p '' /bin/bash " + Quote(staging + "/setup.sh") + " " + action + " " + Quote(owner) + " " + Quote(needsAccount ? account : "-") + " " + Quote(staging);
                return SshHub.Command(ssh =>
                {
                    using (var command = ssh.CreateCommand(commandLine))
                    {
                        command.CommandTimeout = TimeSpan.FromMinutes(2);
                        Task execution = command.ExecuteAsync(System.Threading.CancellationToken.None);
                        using (var input = command.CreateInputStream())
                        {
                            byte[] bytes = Encoding.UTF8.GetBytes(sshPassword + "\n");
                            try { input.Write(bytes, 0, bytes.Length); input.Flush(); }
                            finally { Array.Clear(bytes, 0, bytes.Length); }
                        }
                        execution.GetAwaiter().GetResult();
                        string output;
                        using (var reader = new StreamReader(command.OutputStream, Encoding.UTF8))
                            output = reader.ReadToEnd();
                        string errors = command.Error ?? string.Empty;
                        if (command.ExitStatus != 0)
                            throw new IOException(string.IsNullOrWhiteSpace(errors) ? AppLanguage.Text("exit code ", "code de sortie ") + command.ExitStatus : errors.Trim());
                        return new SetupResult { Output = output, Notes = errors.Trim() };
                    }
                }, false);
            }
            finally
            {
                try
                {
                    using (var lease = SshHub.Sftp(15))
                    {
                        foreach (string file in uploaded)
                            try { if (lease.Client.Exists(staging + "/" + file)) lease.Client.DeleteFile(staging + "/" + file); } catch { }
                        try { if (lease.Client.Exists(staging)) lease.Client.DeleteDirectory(staging); } catch { }
                    }
                }
                catch (Exception ex) { Form_connection.LogToFile("Could not clean up the restricted account staging folder: " + ex.Message); }
            }
        }

        internal static List<string> ListAccounts()
        {
            var accounts = new List<string>();
            foreach (string line in RunSetup("list", null, null).Output.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string name = line.Trim();
                if (AccountPattern.IsMatch(name)) accounts.Add(name);
            }
            accounts.Sort(StringComparer.Ordinal);
            return accounts;
        }
    }
}
