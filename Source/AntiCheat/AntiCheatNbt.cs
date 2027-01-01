using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace ProjetInfo
{
    internal enum NbtType : byte { End, Byte, Short, Int, Long, Float, Double, ByteArray, String, List, Compound, IntArray, LongArray }

    // Noeud d’un fichier NBT (playerdata). Seules les valeurs utiles à l’analyse sont conservées ; les tableaux sont ignorés.
    internal sealed class NbtNode
    {
        internal NbtType Type;
        internal long Number;
        internal double Real;
        internal string Text;
        internal Dictionary<string, NbtNode> Fields;
        internal List<NbtNode> Items;

        internal NbtNode Get(string key)
        {
            NbtNode value;
            return Fields != null && Fields.TryGetValue(key, out value) ? value : null;
        }

        internal bool Has(string key) { return Get(key) != null; }

        internal long Int(string key, long fallback = 0)
        {
            NbtNode node = Get(key);
            return node != null && node.Type >= NbtType.Byte && node.Type <= NbtType.Long ? node.Number : fallback;
        }

        // Valeur numérique quelconque (entier, flottant ou double) ; NaN si la clé est absente ou n’est pas un nombre.
        internal double Num(string key)
        {
            NbtNode node = Get(key);
            if (node == null) return double.NaN;
            if (node.Type == NbtType.Float || node.Type == NbtType.Double) return node.Real;
            return node.Type >= NbtType.Byte && node.Type <= NbtType.Long ? node.Number : double.NaN;
        }

        internal string Str(string key)
        {
            NbtNode node = Get(key);
            return node != null && node.Type == NbtType.String ? node.Text : null;
        }

        internal List<NbtNode> List(string key)
        {
            NbtNode node = Get(key);
            return node != null && node.Type == NbtType.List ? node.Items : null;
        }
    }

    // Lecteur NBT borné (gzip, profondeur, taille et nombre de noeuds limités) : un fichier corrompu ou piégé lève InvalidDataException.
    internal static class AntiCheatNbt
    {
        private const int MaxDepth = 24, MaxNodes = 400000;
        private const long MaxDecompressed = 8L * 1024 * 1024;

        internal static NbtNode ReadGzip(byte[] compressed)
        {
            byte[] raw;
            try
            {
                using (var input = new MemoryStream(compressed, false))
                using (var gzip = new GZipStream(input, CompressionMode.Decompress))
                using (var output = new MemoryStream())
                {
                    byte[] buffer = new byte[16384]; int count;
                    while ((count = gzip.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        if (output.Length + count > MaxDecompressed) throw new InvalidDataException("NBT file exceeds the inspection limit.");
                        output.Write(buffer, 0, count);
                    }
                    raw = output.ToArray();
                }
            }
            catch (InvalidDataException) { throw; }
            catch (IOException ex) { throw new InvalidDataException("Unreadable NBT file: " + ex.Message, ex); }
            return new Parser(raw).Root();
        }

        private sealed class Parser
        {
            private readonly byte[] data;
            private int position, nodes;

            internal Parser(byte[] data) { this.data = data; }

            private void Need(long count)
            {
                if (count < 0 || position + count > data.Length) throw new InvalidDataException("Truncated NBT data.");
            }

            private byte Byte() { Need(1); return data[position++]; }
            private short Short() { Need(2); short value = (short)((data[position] << 8) | data[position + 1]); position += 2; return value; }
            private int Int() { Need(4); int value = (data[position] << 24) | (data[position + 1] << 16) | (data[position + 2] << 8) | data[position + 3]; position += 4; return value; }
            private long Long() { long high = (uint)Int(), low = (uint)Int(); return (high << 32) | low; }

            private string String()
            {
                int length = (ushort)Short();
                Need(length);
                string value = Encoding.UTF8.GetString(data, position, length);
                position += length;
                return value;
            }

            internal NbtNode Root()
            {
                if ((NbtType)Byte() != NbtType.Compound) throw new InvalidDataException("NBT root is not a compound.");
                String();
                return Payload(NbtType.Compound, 0);
            }

            private NbtNode Payload(NbtType type, int depth)
            {
                if (depth > MaxDepth || ++nodes > MaxNodes) throw new InvalidDataException("NBT structure is too large.");
                var node = new NbtNode { Type = type };
                switch (type)
                {
                    case NbtType.Byte: node.Number = (sbyte)Byte(); break;
                    case NbtType.Short: node.Number = Short(); break;
                    case NbtType.Int: node.Number = Int(); break;
                    case NbtType.Long: node.Number = Long(); break;
                    case NbtType.Float: node.Real = BitConverter.ToSingle(BitConverter.GetBytes(Int()), 0); break;
                    case NbtType.Double: node.Real = BitConverter.Int64BitsToDouble(Long()); break;
                    case NbtType.ByteArray: Skip(Int(), 1); break;
                    case NbtType.IntArray: Skip(Int(), 4); break;
                    case NbtType.LongArray: Skip(Int(), 8); break;
                    case NbtType.String: node.Text = String(); break;
                    case NbtType.List:
                        {
                            var itemType = (NbtType)Byte();
                            int length = Int();
                            if (length < 0 || length > MaxNodes || (itemType == NbtType.End && length > 0) || itemType > NbtType.LongArray) throw new InvalidDataException("Invalid NBT list.");
                            node.Items = new List<NbtNode>(Math.Min(length, 1024));
                            for (int i = 0; i < length; i++) node.Items.Add(Payload(itemType, depth + 1));
                            break;
                        }
                    case NbtType.Compound:
                        node.Fields = new Dictionary<string, NbtNode>();
                        while (true)
                        {
                            var childType = (NbtType)Byte();
                            if (childType == NbtType.End) break;
                            if (childType > NbtType.LongArray) throw new InvalidDataException("Invalid NBT tag.");
                            string name = String();
                            node.Fields[name] = Payload(childType, depth + 1);
                        }
                        break;
                    default: throw new InvalidDataException("Invalid NBT tag.");
                }
                return node;
            }

            private void Skip(int length, int size)
            {
                if (length < 0) throw new InvalidDataException("Invalid NBT array.");
                long bytes = (long)length * size;
                Need(bytes);
                position += (int)bytes;
            }
        }
    }
}
