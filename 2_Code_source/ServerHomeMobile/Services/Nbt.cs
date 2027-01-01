using System.IO.Compression;
using System.Text;

namespace ServerHomeMobile.Services;

// Lecteur NBT minimal (format Java, gzip) pour les fiches joueur.
public static class Nbt
{
    public static Dictionary<string, object> ReadGzipCompound(byte[] data)
    {
        using var gz = new GZipStream(new MemoryStream(data), CompressionMode.Decompress);
        using var buffer = new MemoryStream();
        gz.CopyTo(buffer);
        var reader = new Reader(buffer.ToArray());
        byte type = reader.Byte();
        if (type != 10) throw new InvalidDataException("Fichier NBT invalide.");
        reader.String();
        return (Dictionary<string, object>)reader.Payload(10, 0);
    }

    private sealed class Reader
    {
        private readonly byte[] data;
        private int pos;
        public Reader(byte[] data) { this.data = data; }

        private void Need(int count) { if (count < 0 || pos + count > data.Length) throw new InvalidDataException("NBT tronqué."); }

        public byte Byte() { Need(1); return data[pos++]; }

        public short Short() { Need(2); short v = (short)((data[pos] << 8) | data[pos + 1]); pos += 2; return v; }

        public int Int() { Need(4); int v = (data[pos] << 24) | (data[pos + 1] << 16) | (data[pos + 2] << 8) | data[pos + 3]; pos += 4; return v; }

        public long Long() { long hi = (uint)Int(); long lo = (uint)Int(); return (hi << 32) | lo; }

        public string String() { int len = (ushort)Short(); Need(len); string s = Encoding.UTF8.GetString(data, pos, len); pos += len; return s; }

        public object Payload(byte type, int depth)
        {
            if (depth > 64) throw new InvalidDataException("NBT trop profond.");
            switch (type)
            {
                case 1: return (long)(sbyte)Byte();
                case 2: return (long)Short();
                case 3: return (long)Int();
                case 4: return Long();
                case 5: return (double)BitConverter.Int32BitsToSingle(Int());
                case 6: return BitConverter.Int64BitsToDouble(Long());
                case 7: { int n = Int(); Need(n); pos += n; return n; }
                case 8: return String();
                case 9:
                {
                    byte inner = Byte(); int n = Int();
                    if (n < 0 || n > 1_000_000) throw new InvalidDataException("Liste NBT invalide.");
                    var list = new List<object>();
                    for (int i = 0; i < n; i++) list.Add(Payload(inner, depth + 1));
                    return list;
                }
                case 10:
                {
                    var map = new Dictionary<string, object>();
                    while (true)
                    {
                        byte t = Byte();
                        if (t == 0) break;
                        string name = String();
                        map[name] = Payload(t, depth + 1);
                    }
                    return map;
                }
                case 11: { int n = Int(); Need(n * 4); pos += n * 4; return n; }
                case 12: { int n = Int(); Need(n * 8); pos += n * 8; return n; }
                default: throw new InvalidDataException("Type NBT inconnu : " + type);
            }
        }
    }
}

public sealed record InventoryItem(int Slot, string Id, long Count);

public sealed class PlayerSheet
{
    public string Name { get; set; } = "";
    public string Uuid { get; set; } = "";
    public double? Health { get; set; }
    public long? Food { get; set; }
    public long? XpLevel { get; set; }
    public long? GameMode { get; set; }
    public string? Dimension { get; set; }
    public string? Position { get; set; }
    public List<InventoryItem> Inventory { get; } = new List<InventoryItem>();
    public List<InventoryItem> EnderChest { get; } = new List<InventoryItem>();

    public static PlayerSheet Parse(string name, string uuid, Dictionary<string, object> root)
    {
        var sheet = new PlayerSheet { Name = name, Uuid = uuid };
        sheet.Health = Number(root, "Health");
        sheet.Food = (long?)Number(root, "foodLevel");
        sheet.XpLevel = (long?)Number(root, "XpLevel");
        sheet.GameMode = (long?)Number(root, "playerGameType");
        sheet.Dimension = root.TryGetValue("Dimension", out object? d) ? d as string : null;
        if (root.TryGetValue("Pos", out object? p) && p is List<object> pos && pos.Count == 3)
            sheet.Position = string.Join(" ", pos.Select(v => Convert.ToDouble(v, System.Globalization.CultureInfo.InvariantCulture).ToString("0", System.Globalization.CultureInfo.InvariantCulture)));
        Fill(sheet.Inventory, root, "Inventory");
        Fill(sheet.EnderChest, root, "EnderItems");
        return sheet;
    }

    private static double? Number(Dictionary<string, object> map, string key)
        => map.TryGetValue(key, out object? v) && v is not (string or List<object> or Dictionary<string, object>) ? Convert.ToDouble(v, System.Globalization.CultureInfo.InvariantCulture) : null;

    private static void Fill(List<InventoryItem> target, Dictionary<string, object> root, string key)
    {
        if (!root.TryGetValue(key, out object? value) || value is not List<object> items) return;
        foreach (object o in items)
        {
            if (o is not Dictionary<string, object> item) continue;
            string id = item.TryGetValue("id", out object? i) ? i as string ?? "" : "";
            long count = (long?)(Number(item, "count") ?? Number(item, "Count")) ?? 1;
            int slot = (int)(Number(item, "Slot") ?? 0);
            if (id.Length > 0) target.Add(new InventoryItem(slot, id, count));
        }
    }

    public static string SlotName(int slot) => slot switch
    {
        >= 0 and <= 8 => "Barre " + (slot + 1),
        >= 9 and <= 35 => "Sac " + (slot - 8),
        100 => "Bottes",
        101 => "Jambières",
        102 => "Plastron",
        103 => "Casque",
        -106 => "Main secondaire",
        _ => "Case " + slot
    };

    public static string PrettyId(string id)
    {
        string s = id.StartsWith("minecraft:", StringComparison.Ordinal) ? id.Substring(10) : id;
        return string.Join(" ", s.Split('_').Select(w => w.Length == 0 ? w : char.ToUpperInvariant(w[0]) + w.Substring(1)));
    }
}
