using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace ProjetInfo
{
    internal sealed class PlayerInventoryItem
    {
        internal string Group;
        internal string Slot;
        internal string Id;
        internal string Quantity;
        internal string Details;
        internal string Container;
        internal int SlotNumber = int.MinValue;
    }

    internal sealed class PlayerDataDetails
    {
        internal string Summary;
        internal readonly List<PlayerInventoryItem> Items = new List<PlayerInventoryItem>();
        internal readonly List<string> Warnings = new List<string>();
    }

    internal static class PlayerDataReader
    {
        private const int MaxBytes = 16 * 1024 * 1024;
        private const int MaxNodes = 250000;
        private const int MaxDisplayedItems = 1024;

        internal static PlayerDataDetails Read(byte[] compressed)
        {
            using (var source = new MemoryStream(compressed, false))
            using (var gzip = new GZipStream(source, CompressionMode.Decompress))
            using (var plain = new MemoryStream())
            {
                var buffer = new byte[8192];
                int read;
                while ((read = gzip.Read(buffer, 0, buffer.Length)) != 0)
                {
                    if (plain.Length + read > MaxBytes) throw new InvalidDataException("NBT exceeds the decompressed size limit.");
                    plain.Write(buffer, 0, read);
                }
                plain.Position = 0;
                var reader = new NbtReader(plain);
                var root = reader.ReadRoot();
                var text = new StringBuilder();
                text.AppendLine(AppLanguage.Text("Last saved player data (may be outdated while online):", "Dernières données enregistrées (possiblement anciennes si le joueur est connecté) :"));
                object value;
                if (root.TryGetValue("Dimension", out value))
                {
                    string dimension = value as string;
                    if (dimension == null && value is int)
                    {
                        int legacy = (int)value;
                        dimension = legacy == 0 ? "minecraft:overworld" : legacy == -1 ? "minecraft:the_nether" : legacy == 1 ? "minecraft:the_end" : legacy.ToString(CultureInfo.InvariantCulture);
                    }
                    string label = dimension == "minecraft:overworld" ? AppLanguage.Text("Overworld", "Monde normal") : dimension == "minecraft:the_nether" ? "Nether" : dimension == "minecraft:the_end" ? "End" : null;
                    text.AppendLine(AppLanguage.Text("Dimension: ", "Dimension : ") + (label == null ? dimension ?? AppLanguage.Text("unsupported format", "format non pris en charge") : label + " (" + dimension + ")"));
                }
                else text.AppendLine(AppLanguage.Text("Dimension: not saved", "Dimension : non enregistrée"));
                if (root.TryGetValue("Pos", out value) && value is List<object> pos && pos.Count == 3 && pos.TrueForAll(v => v is double && !double.IsNaN((double)v) && !double.IsInfinity((double)v)))
                    text.AppendLine(string.Format(CultureInfo.CurrentCulture, "X : {0:0.##}   Y : {1:0.##}   Z : {2:0.##}", pos[0], pos[1], pos[2]));
                else text.AppendLine(AppLanguage.Text("Position: not available or unsupported", "Position : indisponible ou format non pris en charge"));
                var result = new PlayerDataDetails { Summary = text.ToString() };
                ReadInventory(result, root, "Inventory", AppLanguage.Text("Inventory", "Inventaire"));
                ReadInventory(result, root, "EnderItems", AppLanguage.Text("Ender chest", "Coffre de l’Ender"));
                return result;
            }
        }

        private static void ReadInventory(PlayerDataDetails result, Dictionary<string, object> root, string key, string title)
        {
            object value;
            if (!root.TryGetValue(key, out value)) { result.Warnings.Add(title + " : " + AppLanguage.Text("not saved", "non enregistré")); return; }
            var items = value as List<object>;
            if (items == null) { result.Warnings.Add(title + " : " + AppLanguage.Text("unsupported format", "format non pris en charge")); return; }
            if (items.Count == 0) { result.Warnings.Add(title + " : " + AppLanguage.Text("empty", "vide")); return; }
            int shown = 0;
            foreach (object entry in items)
            {
                if (shown++ >= MaxDisplayedItems)
                {
                    result.Warnings.Add(title + " : " + AppLanguage.Text("additional items omitted (display limit).", "objets supplémentaires omis (limite d’affichage)."));
                    break;
                }
                var item = entry as Dictionary<string, object>;
                object id, count, slot;
                if (item == null || !item.TryGetValue("id", out id) || !(id is string || id is short || id is int))
                {
                    result.Warnings.Add(title + " : " + AppLanguage.Text("unrecognized item entry.", "objet au format non reconnu."));
                    continue;
                }
                bool hasCount = item.TryGetValue("count", out count) || item.TryGetValue("Count", out count);
                string quantity = hasCount && (count is sbyte || count is short || count is int) ? Convert.ToString(count, CultureInfo.InvariantCulture) : "?";
                bool hasSlot = item.TryGetValue("Slot", out slot) && (slot is sbyte || slot is short || slot is int);
                int slotNumber = hasSlot ? Convert.ToInt32(slot, CultureInfo.InvariantCulture) : int.MinValue;
                string place = hasSlot ? SlotName(slotNumber, key == "Inventory") : AppLanguage.Text("Unknown slot", "Emplacement inconnu");
                string group = key == "EnderItems" ? title : slotNumber >= 0 && slotNumber <= 8 ? AppLanguage.Text("Hotbar", "Barre rapide")
                    : slotNumber >= 9 && slotNumber <= 35 ? AppLanguage.Text("Inventory", "Inventaire")
                    : slotNumber >= 100 && slotNumber <= 103 ? AppLanguage.Text("Armor", "Armure")
                    : slotNumber == -106 || slotNumber == 150 ? AppLanguage.Text("Off hand", "Main secondaire")
                    : AppLanguage.Text("Other slots", "Autres emplacements");
                var details = new StringBuilder();
                int budget = 1500;
                foreach (var field in item)
                {
                    if (field.Key == "id" || field.Key == "Slot" || field.Key == "count" || field.Key == "Count") continue;
                    AppendField(details, field.Key, field.Value, 0, ref budget);
                    if (budget <= 0) break;
                }
                if (budget <= 0) details.AppendLine(AppLanguage.Text("Additional data omitted (display limit).", "Données supplémentaires omises (limite d’affichage)."));
                result.Items.Add(new PlayerInventoryItem { Group = group, Slot = place, Id = DisplayValue(id), Quantity = quantity, Details = details.ToString(), Container = key, SlotNumber = slotNumber });
            }
        }

        private static string DisplayValue(object value)
        {
            string raw = Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
            var result = new StringBuilder();
            foreach (char character in raw)
            {
                if (result.Length >= 300) { result.Append("…"); break; }
                result.Append(char.IsControl(character) ? ' ' : character);
            }
            return result.ToString();
        }

        private static void AppendField(StringBuilder text, string name, object value, int depth, ref int budget)
        {
            if (budget <= 0) return;
            budget--;
            string prefix = new string(' ', depth * 2) + DisplayValue(name) + " : ";
            if (depth >= 12)
            {
                text.AppendLine(prefix + AppLanguage.Text("[nested data omitted]", "[données imbriquées omises]"));
                return;
            }
            if (value is Dictionary<string, object> compound)
            {
                text.AppendLine(prefix + (compound.Count == 0 ? "{}" : ""));
                foreach (var child in compound)
                {
                    AppendField(text, child.Key, child.Value, depth + 1, ref budget);
                    if (budget <= 0) break;
                }
            }
            else if (value is List<object> list)
            {
                text.AppendLine(prefix + "[" + list.Count.ToString(CultureInfo.InvariantCulture) + "]");
                for (int i = 0; i < list.Count && budget > 0; i++)
                    AppendField(text, "#" + (i + 1).ToString(CultureInfo.InvariantCulture), list[i], depth + 1, ref budget);
            }
            else if (value is byte[] bytes)
                text.AppendLine(prefix + AppLanguage.Text("[binary data, ", "[données binaires, ") + bytes.Length.ToString(CultureInfo.InvariantCulture) + AppLanguage.Text(" bytes]", " octets]"));
            else text.AppendLine(prefix + DisplayValue(value));
        }

        private static string SlotName(int slot, bool inventory)
        {
            if (inventory)
            {
                if (slot >= 0 && slot <= 8) return AppLanguage.Text("Hotbar ", "Barre rapide ") + (slot + 1).ToString(CultureInfo.InvariantCulture);
                if (slot == 100) return AppLanguage.Text("Boots", "Bottes");
                if (slot == 101) return AppLanguage.Text("Leggings", "Jambières");
                if (slot == 102) return AppLanguage.Text("Chestplate", "Plastron");
                if (slot == 103) return AppLanguage.Text("Helmet", "Casque");
                if (slot == -106 || slot == 150) return AppLanguage.Text("Off hand", "Main secondaire");
            }
            return "Slot " + slot.ToString(CultureInfo.InvariantCulture);
        }

        private sealed class NbtReader
        {
            private readonly BinaryReader reader;
            private int nodes;
            internal NbtReader(Stream stream) { reader = new BinaryReader(stream, Encoding.UTF8, true); }
            private byte Byte() { return reader.ReadByte(); }
            private byte[] Bytes(int length)
            {
                if (length < 0 || length > MaxBytes || length > reader.BaseStream.Length - reader.BaseStream.Position) throw new InvalidDataException("Invalid NBT length.");
                byte[] result = reader.ReadBytes(length);
                if (result.Length != length) throw new EndOfStreamException();
                return result;
            }
            private short Short() { var b = Bytes(2); return unchecked((short)((b[0] << 8) | b[1])); }
            private int Int() { var b = Bytes(4); return unchecked((int)(((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3])); }
            private long Long() { var b = Bytes(8); if (BitConverter.IsLittleEndian) Array.Reverse(b); return BitConverter.ToInt64(b, 0); }
            private string String()
            {
                int length = (ushort)Short();
                byte[] bytes = Bytes(length);
                var result = new StringBuilder(length);
                for (int i = 0; i < bytes.Length; i++)
                {
                    int b = bytes[i];
                    if (b >= 1 && b <= 127) result.Append((char)b);
                    else if ((b & 0xe0) == 0xc0 && i + 1 < bytes.Length && (bytes[i + 1] & 0xc0) == 0x80)
                    {
                        int c = ((b & 31) << 6) | (bytes[++i] & 63);
                        if (c != 0 && c < 128) throw new InvalidDataException("Invalid NBT string.");
                        result.Append((char)c);
                    }
                    else if ((b & 0xf0) == 0xe0 && i + 2 < bytes.Length && (bytes[i + 1] & 0xc0) == 0x80 && (bytes[i + 2] & 0xc0) == 0x80)
                    {
                        int c = ((b & 15) << 12) | ((bytes[i + 1] & 63) << 6) | (bytes[i + 2] & 63);
                        if (c < 2048) throw new InvalidDataException("Invalid NBT string.");
                        result.Append((char)c); i += 2;
                    }
                    else throw new InvalidDataException("Invalid NBT string.");
                }
                return result.ToString();
            }
            internal Dictionary<string, object> ReadRoot()
            {
                if (Byte() != 10) throw new InvalidDataException("NBT root must be a compound.");
                String();
                var root = (Dictionary<string, object>)Payload(10, 0);
                if (reader.BaseStream.Position != reader.BaseStream.Length) throw new InvalidDataException("Trailing NBT data.");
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
                    case 5: { byte[] b = Bytes(4); if (BitConverter.IsLittleEndian) Array.Reverse(b); return BitConverter.ToSingle(b, 0); }
                    case 6: { byte[] b = Bytes(8); if (BitConverter.IsLittleEndian) Array.Reverse(b); return BitConverter.ToDouble(b, 0); }
                    case 7: return Bytes(Int());
                    case 8: return String();
                    case 9:
                        byte elementType = Byte(); int length = Int();
                        if (length < 0 || length > MaxNodes - nodes || elementType > 12 || (elementType == 0 && length != 0)) throw new InvalidDataException("Invalid NBT list.");
                        var list = new List<object>(length);
                        for (int i = 0; i < length; i++) list.Add(Payload(elementType, depth + 1));
                        return list;
                    case 10:
                        var compound = new Dictionary<string, object>(StringComparer.Ordinal);
                        while (true)
                        {
                            byte child = Byte(); if (child == 0) break;
                            if (child > 12) throw new InvalidDataException("Unknown NBT tag.");
                            string name = String();
                            if (compound.ContainsKey(name)) throw new InvalidDataException("Duplicate NBT tag.");
                            compound.Add(name, Payload(child, depth + 1));
                        }
                        return compound;
                    case 11: { int length11 = Int(); if (length11 < 0 || length11 > MaxBytes / 4) throw new InvalidDataException("Invalid NBT array."); return Bytes(length11 * 4); }
                    case 12: { int length12 = Int(); if (length12 < 0 || length12 > MaxBytes / 8) throw new InvalidDataException("Invalid NBT array."); return Bytes(length12 * 8); }
                    default: throw new InvalidDataException("Unknown NBT tag.");
                }
            }
        }
    }
}
