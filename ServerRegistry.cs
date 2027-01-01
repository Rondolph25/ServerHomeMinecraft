using System;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using Renci.SshNet;

namespace ProjetInfo
{
    // Enregistrement du type de serveur (vanilla, modpack, plugins) créé à l'installation.
    [DataContract]
    internal sealed class ServerTypeRecord
    {
        [DataMember(Name = "schema")]
        public int Schema { get; set; } = 1;
        [DataMember(Name = "serverName")]
        public string ServerName { get; set; }
        [DataMember(Name = "type")]
        public string Type { get; set; }
        [DataMember(Name = "minecraftVersion", EmitDefaultValue = false)]
        public string MinecraftVersion { get; set; }
        [DataMember(Name = "updatedUtc")]
        public string UpdatedUtc { get; set; }
        [DataMember(Name = "modpack", EmitDefaultValue = false)]
        public InstalledModpackMetadata Modpack { get; set; }
    }

    // Registre stocké sur Ubuntu dans /home/<utilisateur>/ServerHomeData/servers, hors des dossiers de serveurs :
    // il n'est donc jamais écrasé ni supprimé par une installation ou une mise à jour du serveur.
    internal static class ServerRegistry
    {
        public const string TypeVanilla = "vanilla";
        public const string TypeModpack = "modpack";
        public const string TypePlugins = "plugins";

        private const int MaxRecordSize = 65536;

        internal static string DataDirectory
        {
            get { return "/home/" + Form_connection.Nom_serveur + "/ServerHomeData"; }
        }

        internal static string ServersDirectory
        {
            get { return DataDirectory + "/servers"; }
        }

        internal static string RecordPath(string serverName)
        {
            return ServersDirectory + "/" + EncodeName(serverName) + ".json";
        }

        // Nom de fichier ou de dossier sûr pour un nom de serveur : caractères non alphanumériques encodés, hash si trop long.
        internal static string EncodeName(string serverName)
        {
            if (string.IsNullOrWhiteSpace(serverName))
                throw new ArgumentException("The server name is empty.", nameof(serverName));

            var encoded = new StringBuilder();
            foreach (byte value in Encoding.UTF8.GetBytes(serverName))
            {
                char character = (char)value;
                if ((character >= 'a' && character <= 'z') || (character >= 'A' && character <= 'Z')
                    || (character >= '0' && character <= '9') || character == '-' || character == '_')
                    encoded.Append(character);
                else
                    encoded.Append('%').Append(value.ToString("X2"));
            }

            string fileName = encoded.ToString();
            if (fileName.Length > 180)
            {
                using (var sha = SHA256.Create())
                    fileName = "h-" + BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(serverName))).Replace("-", string.Empty);
            }
            return fileName;
        }

        private static ConnectionInfo CreateConnectionInfo()
        {
            return new ConnectionInfo(Form_connection.IP, Form_connection.Nom_serveur,
                new PasswordAuthenticationMethod(Form_connection.Nom_serveur, Form_connection.MotDePasseGlobal))
            { Timeout = TimeSpan.FromSeconds(15) };
        }

        public static ServerTypeRecord Read(string serverName)
        {
            using (var sftp = new SftpClient(CreateConnectionInfo()))
            {
                sftp.Connect();
                return Read(sftp, serverName);
            }
        }

        // Retourne null si aucun enregistrement n'existe (serveur installé avant cette fonctionnalité ou à la main).
        public static ServerTypeRecord Read(SftpClient sftp, string serverName)
        {
            string path = RecordPath(serverName);
            if (!sftp.Exists(path))
                return null;
            if (sftp.GetAttributes(path).Size > MaxRecordSize)
                return null;
            using (var contents = new MemoryStream())
            {
                sftp.DownloadFile(path, contents);
                contents.Position = 0;
                try
                {
                    var record = (ServerTypeRecord)new DataContractJsonSerializer(typeof(ServerTypeRecord)).ReadObject(contents);
                    return record == null || string.IsNullOrWhiteSpace(record.Type) ? null : record;
                }
                catch (SerializationException)
                {
                    return null;
                }
            }
        }

        public static void Write(string serverName, ServerTypeRecord record)
        {
            using (var sftp = new SftpClient(CreateConnectionInfo()))
            {
                sftp.Connect();
                Write(sftp, serverName, record);
            }
        }

        public static void Write(SftpClient sftp, string serverName, ServerTypeRecord record)
        {
            record.ServerName = serverName;
            record.UpdatedUtc = DateTime.UtcNow.ToString("o", System.Globalization.CultureInfo.InvariantCulture);

            byte[] contents;
            using (var stream = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(ServerTypeRecord)).WriteObject(stream, record);
                contents = stream.ToArray();
            }

            EnsureDirectory(sftp, DataDirectory);
            EnsureDirectory(sftp, ServersDirectory);
            string path = RecordPath(serverName);
            string temporaryPath = path + ".tmp";
            using (var input = new MemoryStream(contents))
                sftp.UploadFile(input, temporaryPath, true);
            try
            {
                sftp.ChangePermissions(temporaryPath, 600); // 0600
            }
            catch (Exception ex)
            {
                Form_connection.LogToFile("Could not restrict server registry file permissions: " + ex.Message);
            }
            sftp.RenameFile(temporaryPath, path, true);
        }

        public static void Delete(string serverName)
        {
            using (var sftp = new SftpClient(CreateConnectionInfo()))
            {
                sftp.Connect();
                string path = RecordPath(serverName);
                if (sftp.Exists(path))
                    sftp.DeleteFile(path);
            }
        }

        internal static void EnsureDirectory(SftpClient sftp, string directory)
        {
            if (sftp.Exists(directory))
                return;
            sftp.CreateDirectory(directory);
            try
            {
                sftp.ChangePermissions(directory, 700); // 0700
            }
            catch (Exception ex)
            {
                Form_connection.LogToFile("Could not restrict server registry directory permissions: " + ex.Message);
            }
        }
    }
}
