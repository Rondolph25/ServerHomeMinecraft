using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using Renci.SshNet;

namespace ProjetInfo
{
    internal enum ProfileRole { Admin, Moderator }

    // Actions réservées aux administrateurs. Le modérateur garde console, démarrage/arrêt, joueurs, bans/kicks et inventaires.
    internal enum ProfilePermission { ManageProfiles, ManageServers, ServerSettings, InstallSoftware, Backups, DownloadWorld }

    [DataContract]
    internal sealed class ServerProfile
    {
        [DataMember(Name = "name")] public string Name { get; set; }
        [DataMember(Name = "role")] public string RoleText { get; set; }
        [DataMember(Name = "iterations")] public int Iterations { get; set; }
        [DataMember(Name = "salt")] public string Salt { get; set; }
        [DataMember(Name = "hash")] public string Hash { get; set; }

        // Tout rôle inconnu est traité comme « modérateur » : le moins de droits par défaut.
        internal ProfileRole Role
        {
            get { return string.Equals(RoleText, "admin", StringComparison.OrdinalIgnoreCase) ? ProfileRole.Admin : ProfileRole.Moderator; }
            set { RoleText = value == ProfileRole.Admin ? "admin" : "moderator"; }
        }

        public override string ToString() { return Name + " — " + RoleLabel(Role); }

        internal static string RoleLabel(ProfileRole role)
        {
            return role == ProfileRole.Admin ? AppLanguage.Text("Admin", "Administrateur") : AppLanguage.Text("Moderator", "Modérateur");
        }
    }

    [DataContract]
    internal sealed class ProfileFile
    {
        internal const int MaxProfiles = 50;
        internal const int MinPasswordLength = 6;
        internal const int MaxPasswordLength = 128;
        internal const int DefaultIterations = 100000;
        private const int MinIterations = 10000;
        private const int MaxIterations = 1000000;
        private static readonly Regex NamePattern = new Regex(@"^[\p{L}\p{N}][\p{L}\p{N}._ -]{0,31}$", RegexOptions.CultureInvariant);

        [DataMember(Name = "version")] public int Version { get; set; }
        [DataMember(Name = "profiles")] public List<ServerProfile> Profiles { get; set; }

        public ProfileFile() { Version = 1; Profiles = new List<ServerProfile>(); }

        [OnDeserializing]
        private void Defaults(StreamingContext context) { Version = 1; Profiles = new List<ServerProfile>(); }

        [OnDeserialized]
        private void Normalize(StreamingContext context)
        {
            if (Profiles == null) Profiles = new List<ServerProfile>();
            Profiles.RemoveAll(p => p == null);
        }

        internal int AdminCount { get { return Profiles.Count(p => p.Role == ProfileRole.Admin); } }

        internal ServerProfile Find(string name)
        {
            if (name == null) return null;
            return Profiles.FirstOrDefault(p => string.Equals(p.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        internal static string ValidateName(string name)
        {
            if (string.IsNullOrWhiteSpace(name) || !NamePattern.IsMatch(name.Trim()))
                return AppLanguage.Text("The name must have 1 to 32 characters (letters, digits, space, . _ -) and start with a letter or digit.", "Le nom doit comporter 1 à 32 caractères (lettres, chiffres, espace, . _ -) et commencer par une lettre ou un chiffre.");
            return null;
        }

        internal static string ValidatePassword(string password)
        {
            if (password == null || password.Length < MinPasswordLength || password.Length > MaxPasswordLength)
                return AppLanguage.Text("The password must have between " + MinPasswordLength + " and " + MaxPasswordLength + " characters.", "Le mot de passe doit comporter entre " + MinPasswordLength + " et " + MaxPasswordLength + " caractères.");
            return null;
        }

        private static byte[] Derive(string password, byte[] salt, int iterations)
        {
            using (var kdf = new Rfc2898DeriveBytes(password, salt, iterations, HashAlgorithmName.SHA256))
                return kdf.GetBytes(32);
        }

        private static bool FixedTimeEquals(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            int difference = 0;
            for (int i = 0; i < a.Length; i++) difference |= a[i] ^ b[i];
            return difference == 0;
        }

        private static void SetSecret(ServerProfile profile, string password)
        {
            string error = ValidatePassword(password);
            if (error != null) throw new ArgumentException(error);
            byte[] salt = new byte[16];
            using (var random = RandomNumberGenerator.Create()) random.GetBytes(salt);
            profile.Iterations = DefaultIterations;
            profile.Salt = Convert.ToBase64String(salt);
            profile.Hash = Convert.ToBase64String(Derive(password, salt, DefaultIterations));
        }

        internal ServerProfile Add(string name, ProfileRole role, string password)
        {
            string error = ValidateName(name);
            if (error != null) throw new ArgumentException(error);
            if (Find(name) != null) throw new ArgumentException(AppLanguage.Text("A profile with this name already exists.", "Un profil portant ce nom existe déjà."));
            if (Profiles.Count >= MaxProfiles) throw new InvalidOperationException(AppLanguage.Text("Too many profiles.", "Trop de profils."));
            var profile = new ServerProfile { Name = name.Trim(), Role = role };
            SetSecret(profile, password);
            Profiles.Add(profile);
            return profile;
        }

        private ServerProfile Require(string name)
        {
            ServerProfile profile = Find(name);
            if (profile == null) throw new InvalidOperationException(AppLanguage.Text("This profile no longer exists.", "Ce profil n’existe plus."));
            return profile;
        }

        internal void SetPassword(string name, string password)
        {
            SetSecret(Require(name), password);
        }

        internal void SetRole(string name, ProfileRole role)
        {
            ServerProfile profile = Require(name);
            if (profile.Role == ProfileRole.Admin && role != ProfileRole.Admin && AdminCount <= 1)
                throw new InvalidOperationException(AppLanguage.Text("At least one administrator is required.", "Au moins un administrateur est nécessaire."));
            profile.Role = role;
        }

        internal void Remove(string name)
        {
            ServerProfile profile = Require(name);
            if (profile.Role == ProfileRole.Admin && AdminCount <= 1)
                throw new InvalidOperationException(AppLanguage.Text("At least one administrator is required.", "Au moins un administrateur est nécessaire."));
            Profiles.Remove(profile);
        }

        // Retourne le profil si le mot de passe est bon, sinon null ; un nom inconnu coûte le même temps de calcul.
        internal ServerProfile Authenticate(string name, string password)
        {
            ServerProfile profile = Find(name);
            byte[] salt = null, expected = null;
            int iterations = DefaultIterations;
            if (profile != null)
            {
                try
                {
                    salt = Convert.FromBase64String(profile.Salt ?? string.Empty);
                    expected = Convert.FromBase64String(profile.Hash ?? string.Empty);
                    iterations = profile.Iterations;
                }
                catch (FormatException) { profile = null; }
                if (iterations < MinIterations || iterations > MaxIterations || salt == null || salt.Length < 8) profile = null;
            }
            if (profile == null) { Derive(password ?? string.Empty, new byte[16], DefaultIterations); return null; }
            return FixedTimeEquals(Derive(password ?? string.Empty, salt, iterations), expected) ? profile : null;
        }
    }

    // Les profils sont sur Ubuntu (partagés entre les PC), dans le dossier de données de ServerHome, en mode 600.
    internal static class ProfileStore
    {
        private const int MaxSize = 262144;

        internal static string FilePath { get { return ServerRegistry.DataDirectory + "/profiles.json"; } }

        // Fichier absent = aucun profil. Fichier illisible = erreur : on ne doit jamais ouvrir l’accès en cas de doute.
        internal static ProfileFile Load(SftpClient sftp)
        {
            if (!sftp.Exists(FilePath)) return new ProfileFile();
            if (sftp.GetAttributes(FilePath).Size > MaxSize)
                throw new InvalidDataException(AppLanguage.Text("The profiles file is too large.", "Le fichier des profils est trop volumineux."));
            using (var contents = new MemoryStream())
            {
                sftp.DownloadFile(FilePath, contents);
                contents.Position = 0;
                try
                {
                    var file = (ProfileFile)new DataContractJsonSerializer(typeof(ProfileFile)).ReadObject(contents);
                    if (file == null) throw new InvalidDataException("empty");
                    return file;
                }
                catch (Exception ex)
                {
                    throw new InvalidDataException(AppLanguage.Text("The profiles file is unreadable. To reset the profiles, delete ", "Le fichier des profils est illisible. Pour réinitialiser les profils, supprimez ") + FilePath + AppLanguage.Text(" over SSH.", " en SSH."), ex);
                }
            }
        }

        internal static ProfileFile Load()
        {
            using (var lease = SshHub.Sftp(15)) return Load(lease.Client);
        }

        internal static void Save(SftpClient sftp, ProfileFile file)
        {
            byte[] contents;
            using (var stream = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(ProfileFile)).WriteObject(stream, file);
                contents = stream.ToArray();
            }
            ServerRegistry.EnsureDirectory(sftp, ServerRegistry.DataDirectory);
            string temporaryPath = FilePath + ".tmp";
            using (var input = new MemoryStream(contents))
                sftp.UploadFile(input, temporaryPath, true);
            try { sftp.ChangePermissions(temporaryPath, 600); }
            catch (Exception ex) { Form_connection.LogToFile("Could not restrict the profiles file permissions: " + ex.Message); }
            sftp.RenameFile(temporaryPath, FilePath, true);
        }
    }

    // Profil connecté dans cette instance. Aucun profil actif = accès complet (aucun profil défini, ou mode local sur ce PC).
    internal static class ProfileSession
    {
        internal static ServerProfile Current { get; private set; }

        internal static void Reset() { Current = null; }

        internal static void SignIn(ServerProfile profile) { Current = profile; }

        internal static bool Allows(ProfileRole role, ProfilePermission permission)
        {
            return role == ProfileRole.Admin;
        }

        internal static bool Can(ProfilePermission permission)
        {
            if (HostMode.IsLocal || Current == null) return true;
            return Allows(Current.Role, permission);
        }

        // Désactive un contrôle pour un profil sans le droit ; il reste désactivé même si le code le réactive.
        internal static void Restrict(Control control, ProfilePermission permission)
        {
            if (control == null || Can(permission)) return;
            control.Enabled = false;
            control.EnabledChanged += (sender, e) => { if (control.Enabled) control.Enabled = false; };
        }

        internal static bool Require(IWin32Window owner, ProfilePermission permission)
        {
            if (Can(permission)) return true;
            MessageBox.Show(owner,
                AppLanguage.Text("This action requires the Administrator role. Signed in as: ", "Cette action nécessite le rôle Administrateur. Connecté en tant que : ") + Current.Name + " (" + ServerProfile.RoleLabel(Current.Role) + ").",
                AppLanguage.Text("Restricted action", "Action réservée"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        internal static string Describe()
        {
            return HostMode.IsLocal || Current == null ? null : Current.Name + " — " + ServerProfile.RoleLabel(Current.Role);
        }

        // À appeler après la connexion SSH : demande le profil si le serveur en définit, sinon accès complet.
        internal static async Task<bool> AuthenticateAsync(IWin32Window owner)
        {
            Reset();
            if (HostMode.IsLocal) return true;
            ProfileFile file;
            try { file = await Task.Run(() => ProfileStore.Load()); }
            catch (Exception ex)
            {
                MessageBox.Show(owner, AppLanguage.Text("The profiles could not be read, so access is refused: ", "Les profils n’ont pas pu être lus, l’accès est donc refusé : ") + ex.Message, AppLanguage.Text("Profiles", "Profils"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
            if (file.Profiles.Count == 0) return true;
            using (var dialog = new ProfileLoginDialog { Verifier = file.Authenticate })
            {
                if (dialog.ShowDialog(owner) != DialogResult.OK || dialog.Result == null) return false;
                SignIn(dialog.Result);
                return true;
            }
        }
    }
}
