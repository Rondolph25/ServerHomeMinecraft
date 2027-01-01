using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Renci.SshNet.Common;

namespace ProjetInfo
{
    internal sealed class PdNode
    {
        internal readonly byte Type;
        internal object Value;
        internal PdNode(byte type, object value) { Type = type; Value = value; }
    }

    internal sealed class PdList
    {
        internal byte ElementType;
        internal readonly List<PdNode> Items = new List<PdNode>();
    }

    internal sealed class PdCompound
    {
        internal string RootName = "";
        internal readonly List<KeyValuePair<string, PdNode>> Entries = new List<KeyValuePair<string, PdNode>>();

        internal PdNode Get(string name)
        {
            foreach (var entry in Entries) if (string.Equals(entry.Key, name, StringComparison.Ordinal)) return entry.Value;
            return null;
        }

        internal void Set(string name, PdNode node)
        {
            for (int i = 0; i < Entries.Count; i++)
                if (string.Equals(Entries[i].Key, name, StringComparison.Ordinal)) { Entries[i] = new KeyValuePair<string, PdNode>(name, node); return; }
            Entries.Add(new KeyValuePair<string, PdNode>(name, node));
        }
    }

    // Lecture/écriture NBT « aller-retour » : les types, l'ordre et les tableaux bruts sont conservés pour ne rien altérer de ce qu'on ne modifie pas.
    internal static class PdCodec
    {
        private const int MaxBytes = 16 * 1024 * 1024;
        private const int MaxNodes = 500000;

        internal static PdCompound Parse(byte[] compressed)
        {
            byte[] plain;
            using (var source = new MemoryStream(compressed, false))
            using (var gzip = new GZipStream(source, CompressionMode.Decompress))
            using (var output = new MemoryStream())
            {
                var buffer = new byte[8192];
                int read;
                while ((read = gzip.Read(buffer, 0, buffer.Length)) != 0)
                {
                    if (output.Length + read > MaxBytes) throw new InvalidDataException("NBT exceeds the decompressed size limit.");
                    output.Write(buffer, 0, read);
                }
                plain = output.ToArray();
            }
            var reader = new Reader(plain);
            return reader.ReadRoot();
        }

        internal static byte[] Serialize(PdCompound root)
        {
            using (var plain = new MemoryStream())
            {
                plain.WriteByte(10);
                WriteString(plain, root.RootName ?? "");
                WritePayload(plain, 10, root, 0);
                using (var result = new MemoryStream())
                {
                    using (var gzip = new GZipStream(result, CompressionMode.Compress, true))
                        gzip.Write(plain.GetBuffer(), 0, (int)plain.Length);
                    return result.ToArray();
                }
            }
        }

        private static void WriteShort(Stream s, int v) { s.WriteByte((byte)(v >> 8)); s.WriteByte((byte)v); }
        private static void WriteInt(Stream s, int v) { s.WriteByte((byte)(v >> 24)); s.WriteByte((byte)(v >> 16)); s.WriteByte((byte)(v >> 8)); s.WriteByte((byte)v); }

        private static void WriteString(Stream s, string value)
        {
            var bytes = new List<byte>(value.Length);
            foreach (char c in value)
            {
                if (c >= 1 && c <= 0x7F) bytes.Add((byte)c);
                else if (c <= 0x7FF) { bytes.Add((byte)(0xC0 | (c >> 6))); bytes.Add((byte)(0x80 | (c & 0x3F))); }
                else { bytes.Add((byte)(0xE0 | (c >> 12))); bytes.Add((byte)(0x80 | ((c >> 6) & 0x3F))); bytes.Add((byte)(0x80 | (c & 0x3F))); }
            }
            if (bytes.Count > ushort.MaxValue) throw new InvalidDataException("NBT string too long.");
            WriteShort(s, bytes.Count);
            s.Write(bytes.ToArray(), 0, bytes.Count);
        }

        private static void WritePayload(Stream s, byte type, object value, int depth)
        {
            if (depth > 64) throw new InvalidDataException("NBT complexity limit exceeded.");
            switch (type)
            {
                case 1: s.WriteByte(unchecked((byte)(sbyte)value)); break;
                case 2: WriteShort(s, (short)value); break;
                case 3: WriteInt(s, (int)value); break;
                case 4: { long v = (long)value; WriteInt(s, (int)(v >> 32)); WriteInt(s, (int)v); break; }
                case 5: case 6: { byte[] raw = (byte[])value; s.Write(raw, 0, raw.Length); break; }
                case 7: { byte[] raw = (byte[])value; WriteInt(s, raw.Length); s.Write(raw, 0, raw.Length); break; }
                case 8: WriteString(s, (string)value); break;
                case 9:
                    {
                        var list = (PdList)value;
                        s.WriteByte(list.ElementType);
                        WriteInt(s, list.Items.Count);
                        foreach (PdNode item in list.Items)
                        {
                            if (item.Type != list.ElementType) throw new InvalidDataException("NBT list contains mixed types.");
                            WritePayload(s, item.Type, item.Value, depth + 1);
                        }
                        break;
                    }
                case 10:
                    foreach (var entry in ((PdCompound)value).Entries)
                    {
                        s.WriteByte(entry.Value.Type);
                        WriteString(s, entry.Key);
                        WritePayload(s, entry.Value.Type, entry.Value.Value, depth + 1);
                    }
                    s.WriteByte(0);
                    break;
                case 11: { byte[] raw = (byte[])value; WriteInt(s, raw.Length / 4); s.Write(raw, 0, raw.Length); break; }
                case 12: { byte[] raw = (byte[])value; WriteInt(s, raw.Length / 8); s.Write(raw, 0, raw.Length); break; }
                default: throw new InvalidDataException("Unknown NBT tag.");
            }
        }

        private sealed class Reader
        {
            private readonly byte[] data;
            private int position, nodes;
            internal Reader(byte[] data) { this.data = data; }

            private byte Byte() { if (position >= data.Length) throw new InvalidDataException("Truncated NBT."); return data[position++]; }
            private byte[] Bytes(int length)
            {
                if (length < 0 || length > data.Length - position) throw new InvalidDataException("Invalid NBT length.");
                var result = new byte[length];
                Buffer.BlockCopy(data, position, result, 0, length);
                position += length;
                return result;
            }
            private short Short() { int high = Byte(); int low = Byte(); return unchecked((short)((high << 8) | low)); }
            private int Int() { uint a = Byte(), b = Byte(), c = Byte(), d = Byte(); return unchecked((int)((a << 24) | (b << 16) | (c << 8) | d)); }
            private long Long() { long high = (uint)Int(); long low = (uint)Int(); return (high << 32) | low; }
            private string String()
            {
                byte[] bytes = Bytes((ushort)Short());
                var result = new StringBuilder(bytes.Length);
                for (int i = 0; i < bytes.Length; i++)
                {
                    int b = bytes[i];
                    if (b < 0x80) result.Append((char)b);
                    else if ((b & 0xE0) == 0xC0 && i + 1 < bytes.Length) { result.Append((char)(((b & 0x1F) << 6) | (bytes[i + 1] & 0x3F))); i += 1; }
                    else if ((b & 0xF0) == 0xE0 && i + 2 < bytes.Length) { result.Append((char)(((b & 0x0F) << 12) | ((bytes[i + 1] & 0x3F) << 6) | (bytes[i + 2] & 0x3F))); i += 2; }
                    else throw new InvalidDataException("Invalid NBT string.");
                }
                return result.ToString();
            }

            internal PdCompound ReadRoot()
            {
                if (Byte() != 10) throw new InvalidDataException("NBT root must be a compound.");
                string name = String();
                var root = (PdCompound)Payload(10, 0);
                root.RootName = name;
                if (position != data.Length) throw new InvalidDataException("Trailing NBT data.");
                return root;
            }

            private object Payload(byte type, int depth)
            {
                if (++nodes > MaxNodes || depth > 64) throw new InvalidDataException("NBT complexity limit exceeded.");
                switch (type)
                {
                    case 1: return unchecked((sbyte)Byte());
                    case 2: return Short();
                    case 3: return Int();
                    case 4: return Long();
                    case 5: return Bytes(4);
                    case 6: return Bytes(8);
                    case 7: return Bytes(Int());
                    case 8: return String();
                    case 9:
                        {
                            byte elementType = Byte();
                            int length = Int();
                            if (length < 0 || length > MaxNodes - nodes || elementType > 12 || (elementType == 0 && length != 0)) throw new InvalidDataException("Invalid NBT list.");
                            var list = new PdList { ElementType = elementType };
                            for (int i = 0; i < length; i++) list.Items.Add(new PdNode(elementType, Payload(elementType, depth + 1)));
                            return list;
                        }
                    case 10:
                        {
                            var compound = new PdCompound();
                            while (true)
                            {
                                byte child = Byte();
                                if (child == 0) break;
                                if (child > 12) throw new InvalidDataException("Unknown NBT tag.");
                                string name = String();
                                if (compound.Get(name) != null) throw new InvalidDataException("Duplicate NBT tag.");
                                compound.Entries.Add(new KeyValuePair<string, PdNode>(name, new PdNode(child, Payload(child, depth + 1))));
                            }
                            return compound;
                        }
                    case 11: { int n = Int(); if (n < 0 || n > MaxBytes / 4) throw new InvalidDataException("Invalid NBT array."); return Bytes(n * 4); }
                    case 12: { int n = Int(); if (n < 0 || n > MaxBytes / 8) throw new InvalidDataException("Invalid NBT array."); return Bytes(n * 8); }
                    default: throw new InvalidDataException("Unknown NBT tag.");
                }
            }
        }
    }

    internal enum InventoryEditKind { RemoveItem, AddItem, ClearAll }

    // Modification de l'inventaire d'un joueur : par commandes (joueur connecté) ou directement dans playerdata/<uuid>.dat (joueur hors ligne, avec sauvegarde).
    internal static class InventoryEditor
    {
        internal const int MaxOnlineCount = 6400;
        internal const int MaxOfflineCount = 64;
        private const int MaxPlayerDataBytes = 8 * 1024 * 1024;
        private const int KeptBackups = 5;
        private const int FlatteningDataVersion = 1519;
        private const int ComponentsDataVersion = 3837;

        private static readonly Regex NamePattern = new Regex(@"^[A-Za-z0-9_]{1,16}$");
        private static readonly Regex ItemPattern = new Regex(@"^(?:[A-Za-z0-9_.\-]+:[A-Za-z0-9_.\-/]+|[0-9]{1,5})$");

        internal static bool IsValidPlayerName(string name) { return name != null && NamePattern.IsMatch(name); }

        // Renvoie null si l'identifiant est invalide ; « diamond » devient « minecraft:diamond ».
        internal static string NormalizeItemId(string raw)
        {
            if (raw == null) return null;
            string id = raw.Trim();
            if (id.Length == 0 || id.Length > 120 || id.Contains("..")) return null;
            if (id.IndexOf(':') < 0 && !id.All(char.IsDigit)) id = "minecraft:" + id;
            return ItemPattern.IsMatch(id) ? id : null;
        }

        internal static string ClearAllCommand(string player)
        {
            Require(IsValidPlayerName(player), "player");
            return "clear " + player;
        }

        internal static string ClearItemCommand(string player, string itemId)
        {
            Require(IsValidPlayerName(player), "player");
            Require(NormalizeItemId(itemId) == itemId, "item");
            return "clear " + player + " " + itemId;
        }

        internal static string GiveCommand(string player, string itemId, int count)
        {
            Require(IsValidPlayerName(player), "player");
            Require(NormalizeItemId(itemId) == itemId, "item");
            Require(count >= 1 && count <= MaxOnlineCount, "count");
            return "give " + player + " " + itemId + " " + count.ToString(CultureInfo.InvariantCulture);
        }

        private static void Require(bool condition, string argument)
        {
            if (!condition) throw new ArgumentException(AppLanguage.Text("Invalid value: ", "Valeur invalide : ") + argument);
        }

        // --- Modification de l'arbre NBT (hors ligne) ---

        private static PdList InventoryList(PdCompound root, bool create)
        {
            PdNode node = root.Get("Inventory");
            if (node == null)
            {
                if (!create) return null;
                var created = new PdList { ElementType = 10 };
                root.Set("Inventory", new PdNode(9, created));
                return created;
            }
            if (node.Type != 9) throw new InvalidDataException(AppLanguage.Text("The saved inventory has an unsupported format.", "L’inventaire enregistré a un format non pris en charge."));
            return (PdList)node.Value;
        }

        private static string IdOf(PdNode item)
        {
            var compound = item.Value as PdCompound;
            PdNode id = compound == null ? null : compound.Get("id");
            if (id == null || !(id.Type == 8 || id.Type == 1 || id.Type == 2 || id.Type == 3)) return null;
            return Convert.ToString(id.Value, CultureInfo.InvariantCulture);
        }

        internal static int ClearInventory(PdCompound root)
        {
            PdList list = InventoryList(root, false);
            if (list == null) return 0;
            int removed = list.Items.Count;
            list.Items.Clear();
            return removed;
        }

        internal static int RemoveItem(PdCompound root, string itemId)
        {
            PdList list = InventoryList(root, false);
            if (list == null) return 0;
            return list.Items.RemoveAll(item => string.Equals(IdOf(item), itemId, StringComparison.Ordinal));
        }

        // Renvoie l'emplacement utilisé. Le format de l'objet dépend de la version du monde (DataVersion).
        internal static int AddItem(PdCompound root, string itemId, int count)
        {
            Require(NormalizeItemId(itemId) == itemId, "item");
            Require(count >= 1 && count <= MaxOfflineCount, "count");
            PdNode version = root.Get("DataVersion");
            if (version == null || version.Type != 3)
                throw new InvalidOperationException(AppLanguage.Text("This world format (before Minecraft 1.9) does not allow adding an item while the player is offline. Ask the player to connect and add it again.", "Ce format de monde (avant Minecraft 1.9) ne permet pas d’ajouter un objet hors ligne. Faites connecter le joueur puis recommencez."));
            int dataVersion = (int)version.Value;
            PdList list = InventoryList(root, true);
            if (list.Items.Count == 0) list.ElementType = 10;
            else if (list.ElementType != 10) throw new InvalidDataException(AppLanguage.Text("The saved inventory has an unsupported format.", "L’inventaire enregistré a un format non pris en charge."));
            var used = new HashSet<int>();
            foreach (PdNode existing in list.Items)
            {
                var compound = existing.Value as PdCompound;
                PdNode slot = compound == null ? null : compound.Get("Slot");
                if (slot != null && (slot.Type == 1 || slot.Type == 2 || slot.Type == 3)) used.Add(Convert.ToInt32(slot.Value, CultureInfo.InvariantCulture));
            }
            int free = -1;
            for (int i = 0; i <= 35 && free < 0; i++) if (!used.Contains(i)) free = i;
            if (free < 0) throw new InvalidOperationException(AppLanguage.Text("The inventory is full; remove an item first.", "L’inventaire est plein ; retirez d’abord un objet."));
            var item = new PdCompound();
            item.Set("Slot", new PdNode(1, (sbyte)free));
            item.Set("id", new PdNode(8, itemId));
            if (dataVersion >= ComponentsDataVersion) item.Set("count", new PdNode(3, count));
            else
            {
                item.Set("Count", new PdNode(1, (sbyte)count));
                if (dataVersion < FlatteningDataVersion) item.Set("Damage", new PdNode(2, (short)0));
            }
            list.Items.Add(new PdNode(10, item));
            return free;
        }

        // Sauvegarde le fichier du joueur (5 dernières copies conservées), applique la modification et vérifie que le résultat se relit.
        internal static string EditOffline(SftpClient sftp, string serverDirectory, string uuid, Func<PdCompound, string> edit)
        {
            Guid id;
            if (!Guid.TryParse(uuid, out id)) throw new ArgumentException(AppLanguage.Text("Invalid player identifier.", "Identifiant de joueur invalide."));
            string root = serverDirectory.TrimEnd('/');
            string world = PlayerInformationDialog.ReadWorldName(sftp, root);
            if (string.IsNullOrWhiteSpace(world) || world.Contains("..") || world.StartsWith("/", StringComparison.Ordinal) || world.IndexOfAny(new[] { ':', '\\' }) >= 0)
                throw new InvalidDataException(AppLanguage.Text("The world name is not supported.", "Le nom du monde n’est pas pris en charge."));
            string directory = root + "/" + world + "/playerdata";
            string fileName = id.ToString("D") + ".dat";
            string path = directory + "/" + fileName;
            if (!sftp.Exists(path)) throw new FileNotFoundException(AppLanguage.Text("This player has no saved data file yet.", "Ce joueur n’a pas encore de fichier de données."));
            if (sftp.GetAttributes(path).Size > MaxPlayerDataBytes) throw new InvalidDataException(AppLanguage.Text("The player data file is too large.", "Le fichier de données du joueur est trop volumineux."));
            byte[] original = sftp.ReadAllBytes(path);
            PdCompound tree = PdCodec.Parse(original);
            string message = edit(tree);
            byte[] updated = PdCodec.Serialize(tree);
            PdCodec.Parse(updated);
            sftp.WriteAllBytes(path + ".bak-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture), original);
            sftp.WriteAllBytes(path, updated);
            try
            {
                string prefix = fileName + ".bak-";
                foreach (string old in sftp.ListDirectory(directory).Select(f => f.Name).Where(n => n.StartsWith(prefix, StringComparison.Ordinal)).OrderByDescending(n => n, StringComparer.Ordinal).Skip(KeptBackups).ToList())
                    sftp.DeleteFile(directory + "/" + old);
            }
            catch (Exception ex) when (ex is IOException || ex is SshException) { Form_connection.LogToFile("Player data backup pruning failed: " + ex.Message); }
            return message;
        }

        // --- Envoi en ligne (joueur connecté) ---

        // « save-all » force l'écriture de playerdata/<uuid>.dat pour que la fiche affiche l'inventaire modifié.
        internal static string SendOnline(string directory, params string[] commands)
        {
            commands = commands.Concat(new[] { "save-all" }).ToArray();
            var session = new RemoteServerSession(directory);
            string state = session.Status();
            var response = new StringBuilder();
            if (state == "MANAGED")
            {
                foreach (string command in commands)
                {
                    string result = session.Send(command);
                    if (result != "SENT") throw new InvalidOperationException(AppLanguage.Text("The server console did not accept the command. Check that the server is running.", "La console du serveur n’a pas accepté la commande. Vérifiez que le serveur est démarré."));
                }
                return AppLanguage.Text("Command sent to the server console.", "Commande envoyée à la console du serveur.");
            }
            if (state == "EXTERNAL")
            {
                var settings = ServerCommandTransport.ReadRconSettings(directory);
                if (!settings.Item3 || string.IsNullOrEmpty(settings.Item2))
                    throw new InvalidOperationException(AppLanguage.Text("This server was started outside ServerHome: enable RCON in the advanced options and restart it, or start it from ServerHome.", "Ce serveur a été démarré hors de ServerHome : activez RCON dans les options avancées puis redémarrez-le, ou démarrez-le depuis ServerHome."));
                foreach (string command in commands)
                {
                    var result = ServerCommandTransport.SendRemote(settings.Item1, settings.Item2, command);
                    if (!result.Item1) throw new InvalidOperationException(result.Item2);
                    if (!string.IsNullOrWhiteSpace(result.Item2)) response.AppendLine(result.Item2.Trim());
                }
                return response.Length == 0 ? AppLanguage.Text("Command sent through RCON.", "Commande envoyée par RCON.") : response.ToString().Trim();
            }
            throw new InvalidOperationException(AppLanguage.Text("The server is not running.", "Le serveur n’est pas démarré."));
        }

        // Petite fenêtre de saisie (objet + quantité) ; ce n'est pas un type Form nommé, elle n'apparaît donc pas dans l'inventaire des fenêtres.
        internal static bool AskItem(IWin32Window owner, string player, IEnumerable<string> suggestions, int maxCount, out string itemId, out int count)
        {
            itemId = null; count = 1;
            using (var form = new Form())
            {
                form.Text = AppLanguage.Text("Add an item to ", "Ajouter un objet à ") + player;
                form.FormBorderStyle = FormBorderStyle.FixedDialog;
                form.MaximizeBox = false; form.MinimizeBox = false; form.ShowInTaskbar = false;
                form.ClientSize = new Size(460, 190);
                form.StartPosition = FormStartPosition.CenterParent;
                var idLabel = new Label { Left = 16, Top = 16, Width = 420, Text = AppLanguage.Text("Item identifier (e.g. minecraft:diamond, or a mod item such as create:cogwheel):", "Identifiant de l’objet (ex. minecraft:diamond, ou un objet de mod comme create:cogwheel) :") };
                var idBox = new TextBox { Left = 16, Top = 58, Width = 420, AutoCompleteMode = AutoCompleteMode.SuggestAppend, AutoCompleteSource = AutoCompleteSource.CustomSource };
                var source = new AutoCompleteStringCollection();
                foreach (string s in suggestions.Where(s => !string.IsNullOrEmpty(s)).Distinct().Take(500)) source.Add(s);
                idBox.AutoCompleteCustomSource = source;
                var countLabel = new Label { Left = 16, Top = 96, Width = 200, Text = AppLanguage.Text("Quantity (1–", "Quantité (1–") + maxCount + ") :" };
                var countBox = new NumericUpDown { Left = 220, Top = 92, Width = 90, Minimum = 1, Maximum = maxCount, Value = 1 };
                var ok = new Button { Left = 236, Top = 140, Width = 100, Height = 32, Text = "OK", DialogResult = DialogResult.OK };
                var cancel = new Button { Left = 346, Top = 140, Width = 90, Height = 32, Text = AppLanguage.Text("Cancel", "Annuler"), DialogResult = DialogResult.Cancel };
                form.Controls.AddRange(new Control[] { idLabel, idBox, countLabel, countBox, ok, cancel });
                form.AcceptButton = ok; form.CancelButton = cancel;
                string chosen = null;
                ok.Click += (sender, e) =>
                {
                    chosen = NormalizeItemId(idBox.Text);
                    if (chosen == null)
                    {
                        MessageBox.Show(form, AppLanguage.Text("Enter a valid identifier such as minecraft:diamond (letters, digits, _ . - and a single namespace).", "Saisissez un identifiant valide comme minecraft:diamond (lettres, chiffres, _ . - et un seul préfixe)."), form.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        form.DialogResult = DialogResult.None;
                    }
                };
                UiTheme.Apply(form);
                if (form.ShowDialog(owner) != DialogResult.OK || chosen == null) return false;
                itemId = chosen; count = (int)countBox.Value;
                return true;
            }
        }
    }
}
