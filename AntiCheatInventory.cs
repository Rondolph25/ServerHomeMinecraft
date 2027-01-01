using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Renci.SshNet;

namespace ProjetInfo
{
    internal sealed class AntiCheatItem
    {
        internal string Id, Where;
        internal long Count;
        internal bool CustomStack, Unbreakable;
        internal string Extreme;
        internal readonly List<KeyValuePair<string, long>> Enchants = new List<KeyValuePair<string, long>>();
    }

    // Photo de la richesse d’un joueur à un instant donné (objets de valeur détenus + compteurs « ramassé / fabriqué » des statistiques).
    internal sealed class AntiCheatInventorySnapshot
    {
        internal string Uuid, Name;
        internal long Time, Mtime;
        internal Dictionary<string, long> Held = new Dictionary<string, long>(), Sources = new Dictionary<string, long>();
    }

    // Inspection des fichiers playerdata (inventaire + coffre de l’Ender, shulkers et sacs compris) : objets impossibles en survie, piles ou enchantements hors limites,
    // et gains d’objets rares que ni le ramassage ni la fabrication n’expliquent (signature typique d’une duplication).
    internal static class AntiCheatInventory
    {
        private const int MaxPlayers = 400;
        private const long MaxDataBytes = 2L * 1024 * 1024, MaxSnapshotBytes = 4L * 1024 * 1024;
        private static readonly TimeSpan Retention = TimeSpan.FromDays(60);
        private static readonly Regex PlayerName = new Regex(@"\A[A-Za-z0-9_]{1,16}\z", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex Uuid = new Regex(@"\A[0-9a-fA-F\-]{32,36}\z", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        // Gain minimum non expliqué (au-delà de ce qui a été ramassé ou fabriqué entre deux photos) pour signaler un objet rare.
        private static readonly Dictionary<string, long> GainLimits = new Dictionary<string, long>
        {
            { "diamond", 128 }, { "diamond_block", 32 }, { "netherite_ingot", 16 }, { "netherite_scrap", 32 }, { "netherite_block", 4 },
            { "ancient_debris", 32 }, { "emerald", 256 }, { "emerald_block", 32 }, { "totem_of_undying", 8 }, { "elytra", 4 },
            { "enchanted_golden_apple", 8 }, { "nether_star", 4 }, { "beacon", 4 }, { "shulker_box", 12 }, { "tnt", 512 }, { "trident", 4 }, { "heart_of_the_sea", 4 }
        };

        private static readonly HashSet<string> Illegal = new HashSet<string>
        {
            "bedrock", "barrier", "command_block", "chain_command_block", "repeating_command_block", "command_block_minecart", "structure_block", "structure_void",
            "jigsaw", "debug_stick", "light", "end_portal_frame", "reinforced_deepslate", "knowledge_book", "petrified_oak_slab", "spawner", "trial_spawner", "end_gateway", "budding_amethyst"
        };

        private static readonly Dictionary<string, int> MaxLevels = new Dictionary<string, int>
        {
            { "sharpness", 5 }, { "smite", 5 }, { "bane_of_arthropods", 5 }, { "protection", 4 }, { "fire_protection", 4 }, { "blast_protection", 4 },
            { "projectile_protection", 4 }, { "feather_falling", 4 }, { "respiration", 3 }, { "aqua_affinity", 1 }, { "thorns", 3 }, { "depth_strider", 3 },
            { "frost_walker", 2 }, { "soul_speed", 3 }, { "swift_sneak", 3 }, { "efficiency", 5 }, { "unbreaking", 3 }, { "fortune", 3 }, { "looting", 3 },
            { "silk_touch", 1 }, { "power", 5 }, { "punch", 2 }, { "flame", 1 }, { "infinity", 1 }, { "luck_of_the_sea", 3 }, { "lure", 3 }, { "loyalty", 3 },
            { "riptide", 3 }, { "channeling", 1 }, { "impaling", 5 }, { "mending", 1 }, { "knockback", 2 }, { "fire_aspect", 2 }, { "sweeping", 3 },
            { "sweeping_edge", 3 }, { "multishot", 1 }, { "piercing", 4 }, { "quick_charge", 3 }, { "density", 5 }, { "breach", 4 }, { "wind_burst", 3 },
            { "binding_curse", 1 }, { "vanishing_curse", 1 }
        };

        private const double ModifierLimit = 500, PositionLimit = 30000000;
        private const long ExperienceLimit = 20000;
        private const long EffectLevelLimit = 5, EffectTicksLimit = 72000;
        private static readonly Dictionary<long, string> LegacyEnchants = new Dictionary<long, string>
        {
            { 0, "protection" }, { 1, "fire_protection" }, { 2, "feather_falling" }, { 3, "blast_protection" }, { 4, "projectile_protection" }, { 5, "respiration" },
            { 6, "aqua_affinity" }, { 7, "thorns" }, { 8, "depth_strider" }, { 9, "frost_walker" }, { 10, "binding_curse" }, { 16, "sharpness" }, { 17, "smite" },
            { 18, "bane_of_arthropods" }, { 19, "knockback" }, { 20, "fire_aspect" }, { 21, "looting" }, { 22, "sweeping" }, { 32, "efficiency" }, { 33, "silk_touch" },
            { 34, "unbreaking" }, { 35, "fortune" }, { 48, "power" }, { 49, "punch" }, { 50, "flame" }, { 51, "infinity" }, { 61, "luck_of_the_sea" }, { 62, "lure" },
            { 70, "mending" }, { 71, "vanishing_curse" }
        };

        private static readonly string[] OneSuffixes = { "_sword", "_pickaxe", "_axe", "_shovel", "_hoe", "_helmet", "_chestplate", "_leggings", "_boots", "shulker_box", "_bed", "_boat", "_raft", "_minecart", "_horse_armor" };
        private static readonly HashSet<string> OneExact = new HashSet<string>
        {
            "totem_of_undying", "elytra", "bow", "crossbow", "trident", "shield", "fishing_rod", "shears", "flint_and_steel", "potion", "splash_potion", "lingering_potion",
            "enchanted_book", "saddle", "mace", "carrot_on_a_stick", "warped_fungus_on_a_stick", "cake", "minecart", "writable_book", "brush", "spyglass", "bundle", "goat_horn",
            "mushroom_stew", "rabbit_stew", "beetroot_soup", "suspicious_stew"
        };
        private static readonly HashSet<string> SixteenExact = new HashSet<string> { "ender_pearl", "snowball", "egg", "bucket", "honey_bottle", "armor_stand", "written_book" };

        internal static string Short(string id)
        {
            return id != null && id.StartsWith("minecraft:", StringComparison.Ordinal) ? id.Substring(10) : id ?? "";
        }

        internal static int MaxStack(string id)
        {
            id = Short(id);
            if (id == "bucket") return 16;
            if (id.EndsWith("_bucket", StringComparison.Ordinal) || OneExact.Contains(id) || id.Contains("music_disc_")) return 1;
            if (OneSuffixes.Any(s => id.EndsWith(s, StringComparison.Ordinal))) return 1;
            if (SixteenExact.Contains(id) || id.EndsWith("_sign", StringComparison.Ordinal) || id.EndsWith("_banner", StringComparison.Ordinal)) return 16;
            return 64;
        }

        internal static bool IsIllegal(string id)
        {
            id = Short(id);
            return Illegal.Contains(id) || id.EndsWith("_spawn_egg", StringComparison.Ordinal);
        }

        internal static string ValuableKey(string id)
        {
            id = Short(id);
            if (id.EndsWith("shulker_box", StringComparison.Ordinal)) return "shulker_box";
            return GainLimits.ContainsKey(id) ? id : null;
        }

        internal static List<AntiCheatItem> Items(NbtNode root)
        {
            var result = new List<AntiCheatItem>();
            Collect(root.List("Inventory"), "inventory", result, 0);
            Collect(root.List("EnderItems"), "ender chest", result, 0);
            return result;
        }

        private static void Collect(List<NbtNode> nodes, string where, List<AntiCheatItem> output, int depth)
        {
            if (nodes == null || depth > 3) return;
            foreach (NbtNode node in nodes)
            {
                if (node == null || node.Fields == null) continue;
                NbtNode wrapped = node.Get("item"); // 1.20.5+ : conteneurs {slot, item}
                ReadItem(wrapped != null && wrapped.Fields != null ? wrapped : node, where, output, depth);
            }
        }

        private static void ReadItem(NbtNode node, string where, List<AntiCheatItem> output, int depth)
        {
            string id = node.Str("id");
            if (string.IsNullOrEmpty(id) || output.Count > 20000) return;
            NbtNode countNode = node.Get("count") ?? node.Get("Count");
            long count = countNode != null && countNode.Type >= NbtType.Byte && countNode.Type <= NbtType.Long ? countNode.Number : 1;
            if (countNode != null && countNode.Type == NbtType.Byte && count < 0) count += 256;
            if (count <= 0) return;
            var item = new AntiCheatItem { Id = id, Count = count, Where = where };
            NbtNode tag = node.Get("tag"), components = node.Get("components");
            if (tag != null && tag.Fields != null)
            {
                ReadEnchants(tag.Get("Enchantments"), item.Enchants);
                ReadEnchants(tag.Get("ench"), item.Enchants);
                ReadEnchants(tag.Get("StoredEnchantments"), item.Enchants);
                if (tag.Int("Unbreakable") > 0) item.Unbreakable = true;
                CheckModifiers(tag.List("AttributeModifiers"), "AttributeName", "Amount", item);
                CheckEffects(tag.List("CustomPotionEffects") ?? tag.List("custom_potion_effects"), item);
                NbtNode fireworks = tag.Get("Fireworks");
                if (fireworks != null && fireworks.Int("Flight") >= 4 && item.Extreme == null) item.Extreme = AppLanguage.Text("firework flight ", "vol de feu d’artifice ") + fireworks.Int("Flight");
                NbtNode entity = tag.Get("BlockEntityTag");
                if (entity != null) Collect(entity.List("Items"), "container", output, depth + 1);
                Collect(tag.List("Items"), "container", output, depth + 1);
            }
            if (components != null && components.Fields != null)
            {
                ReadEnchants(components.Get("minecraft:enchantments"), item.Enchants);
                ReadEnchants(components.Get("minecraft:stored_enchantments"), item.Enchants);
                item.CustomStack = components.Has("minecraft:max_stack_size");
                if (components.Has("minecraft:unbreakable")) item.Unbreakable = true;
                NbtNode modifiers = components.Get("minecraft:attribute_modifiers");
                if (modifiers != null) CheckModifiers(modifiers.Type == NbtType.List ? modifiers.Items : modifiers.List("modifiers"), "type", "amount", item);
                NbtNode potion = components.Get("minecraft:potion_contents");
                if (potion != null) CheckEffects(potion.List("custom_effects"), item);
                NbtNode flight = components.Get("minecraft:fireworks");
                if (flight != null && flight.Int("flight_duration") >= 4 && item.Extreme == null) item.Extreme = AppLanguage.Text("firework flight ", "vol de feu d’artifice ") + flight.Int("flight_duration");
                Collect(components.List("minecraft:container"), "container", output, depth + 1);
                Collect(components.List("minecraft:bundle_contents"), "container", output, depth + 1);
            }
            output.Add(item);
        }

        // Modificateurs d’attributs absurdes (dégâts, vie, vitesse...) : aucun objet de survie n’en porte de pareils.
        private static void CheckModifiers(List<NbtNode> modifiers, string nameKey, string amountKey, AntiCheatItem item)
        {
            if (modifiers == null || item.Extreme != null) return;
            foreach (NbtNode modifier in modifiers)
            {
                if (modifier == null || modifier.Fields == null || !modifier.Has(amountKey)) continue;
                double amount = modifier.Num(amountKey);
                if (double.IsNaN(amount) || double.IsInfinity(amount) || Math.Abs(amount) >= ModifierLimit)
                {
                    item.Extreme = AppLanguage.Text("attribute modifier ", "modificateur d’attribut ") + (modifier.Str(nameKey) ?? "?") + " " + amount.ToString("0.##", CultureInfo.InvariantCulture);
                    return;
                }
            }
        }

        // Effets de potion personnalisés : le niveau et la durée dépassent ce que le brassage permet.
        private static void CheckEffects(List<NbtNode> effects, AntiCheatItem item)
        {
            if (effects == null || item.Extreme != null) return;
            foreach (NbtNode effect in effects)
            {
                if (effect == null || effect.Fields == null) continue;
                long amplifier = effect.Has("Amplifier") ? effect.Int("Amplifier") : effect.Int("amplifier"), duration = effect.Has("Duration") ? effect.Int("Duration") : effect.Int("duration");
                if (amplifier >= EffectLevelLimit || duration >= EffectTicksLimit)
                {
                    item.Extreme = AppLanguage.Text("potion effect level ", "effet de potion niveau ") + (amplifier + 1) + " / " + duration / 20 + " s";
                    return;
                }
            }
        }

        private static void ReadEnchants(NbtNode node, List<KeyValuePair<string, long>> output)
        {
            if (node == null) return;
            if (node.Type == NbtType.List && node.Items != null)
            {
                foreach (NbtNode entry in node.Items)
                {
                    string id = entry.Str("id");
                    if (id == null)
                    {
                        // Avant 1.13 : identifiant numérique.
                        string legacy;
                        if (entry.Has("id") && LegacyEnchants.TryGetValue(entry.Int("id"), out legacy)) id = legacy;
                    }
                    if (id != null) output.Add(new KeyValuePair<string, long>(id, entry.Int("lvl")));
                }
            }
            else if (node.Type == NbtType.Compound)
            {
                NbtNode levels = node.Get("levels") ?? node;
                foreach (var pair in levels.Fields)
                    if (pair.Key != "show_in_tooltip" && pair.Value.Type >= NbtType.Byte && pair.Value.Type <= NbtType.Long) output.Add(new KeyValuePair<string, long>(pair.Key, pair.Value.Number));
            }
        }

        private static AntiCheatSignal Signal(string name, string uuid, string key, string label)
        {
            var signal = AntiCheatAnalysis.Finding(name, key, label);
            signal.Uuid = uuid;
            return signal;
        }

        // Règles sans historique : valables dès la première lecture d’un fichier playerdata.
        internal static List<AntiCheatSignal> Inspect(string name, string uuid, List<AntiCheatItem> items)
        {
            var result = new List<AntiCheatSignal>();
            var seen = new HashSet<string>();
            foreach (AntiCheatItem item in items)
            {
                if (result.Count >= 6) break;
                string id = Short(item.Id);
                // Les objets de mods ont leurs propres limites de pile et leurs propres niveaux d’enchantement : les règles vanilla ne s’y appliquent pas.
                if (item.Id != null && item.Id.Contains(":") && !item.Id.StartsWith("minecraft:", StringComparison.Ordinal)) continue;
                if (IsIllegal(id) && seen.Add("illegal|" + id))
                    result.Add(Signal(name, uuid, "item-illegal", AppLanguage.Text("Item that cannot exist in survival: ", "Objet impossible à obtenir en survie : ") + id + " x" + item.Count + " (" + item.Where + ")"));
                int limit = MaxStack(id);
                if (!item.CustomStack && item.Count > limit && seen.Add("stack|" + id))
                    result.Add(Signal(name, uuid, "item-overstack", AppLanguage.Text("Stack above the vanilla limit: ", "Pile au-dessus de la limite vanilla : ") + id + " x" + item.Count + " (max " + limit + ", " + item.Where + ")"));
                foreach (var enchant in item.Enchants)
                {
                    string kind = Short(enchant.Key);
                    int max;
                    if (!enchant.Key.StartsWith("minecraft:", StringComparison.Ordinal) && enchant.Key.Contains(":")) continue;
                    if (MaxLevels.TryGetValue(kind, out max) && enchant.Value > max && seen.Add("ench|" + id + "|" + kind))
                        result.Add(Signal(name, uuid, "item-enchant", AppLanguage.Text("Enchantment above the vanilla maximum: ", "Enchantement au-dessus du maximum vanilla : ") + kind + " " + enchant.Value + " (max " + max + ") " + id));
                }
                if (item.Extreme != null && seen.Add("extreme|" + id))
                    result.Add(Signal(name, uuid, "item-extreme", AppLanguage.Text("Impossible item data: ", "Données d’objet impossibles : ") + id + " (" + item.Extreme + ", " + item.Where + ")"));
                if (item.Unbreakable && seen.Add("unbreakable|" + id))
                    result.Add(Signal(name, uuid, "item-nbt", AppLanguage.Text("Unbreakable item (only obtainable with commands or a plugin): ", "Objet incassable (seulement avec des commandes ou un plugin) : ") + id + " (" + item.Where + ")"));
            }
            long eggs = items.Where(i => Short(i.Id) == "dragon_egg").Sum(i => i.Count);
            if (eggs >= 2) result.Add(Signal(name, uuid, "dupe-unique", AppLanguage.Text("Several dragon eggs held (", "Plusieurs oeufs de dragon détenus (") + eggs + ")"));
            return result;
        }

        // Données de joueur que le jeu normal ne peut pas produire : position hors du monde jouable (plafond de la bordure : 30 millions) ou niveau d’expérience absurde.
        internal static List<AntiCheatSignal> PlayerData(string name, string uuid, NbtNode data)
        {
            var result = new List<AntiCheatSignal>();
            List<NbtNode> position = data.List("Pos");
            if (position != null && position.Count >= 3)
                for (int i = 0; i < 3; i++)
                {
                    NbtNode axis = position[i];
                    if (axis == null || (axis.Type != NbtType.Double && axis.Type != NbtType.Float)) continue;
                    if (double.IsNaN(axis.Real) || double.IsInfinity(axis.Real) || Math.Abs(axis.Real) > PositionLimit)
                    {
                        result.Add(Signal(name, uuid, "player-data", AppLanguage.Text("Saved position outside the playable world (", "Position enregistrée hors du monde jouable (") + "XYZ"[i] + " = " + axis.Real.ToString("0", CultureInfo.InvariantCulture) + ")"));
                        break;
                    }
                }
            if (data.Int("XpLevel") >= ExperienceLimit)
                result.Add(Signal(name, uuid, "player-data", AppLanguage.Text("Absurd experience level (", "Niveau d’expérience absurde (") + data.Int("XpLevel") + ")"));
            return result;
        }

        internal static Dictionary<string, long> Held(List<AntiCheatItem> items)
        {
            var held = new Dictionary<string, long>();
            foreach (AntiCheatItem item in items)
            {
                string key = ValuableKey(item.Id);
                if (key == null) continue;
                long value; held.TryGetValue(key, out value); held[key] = value + item.Count;
            }
            return held;
        }

        internal static Dictionary<string, long> Sources(Dictionary<string, Dictionary<string, long>> stats)
        {
            var sources = new Dictionary<string, long>();
            foreach (string category in new[] { "minecraft:picked_up", "minecraft:crafted" })
            {
                Dictionary<string, long> values;
                if (stats == null || !stats.TryGetValue(category, out values)) continue;
                foreach (var pair in values)
                {
                    string key = ValuableKey(pair.Key);
                    if (key == null || pair.Value <= 0) continue;
                    long current; sources.TryGetValue(key, out current); sources[key] = current + pair.Value;
                }
            }
            return sources;
        }

        // Compare deux photos : un gain d’objets rares non expliqué par les compteurs ramassé/fabriqué peut être une duplication (ou un retrait de coffre, d’où un poids modéré).
        internal static List<AntiCheatSignal> Gains(AntiCheatInventorySnapshot previous, AntiCheatInventorySnapshot current)
        {
            var result = new List<AntiCheatSignal>();
            foreach (var pair in current.Held)
            {
                long limit, before, now = pair.Value;
                if (!GainLimits.TryGetValue(pair.Key, out limit)) continue;
                previous.Held.TryGetValue(pair.Key, out before);
                long sourceBefore, sourceNow;
                previous.Sources.TryGetValue(pair.Key, out sourceBefore);
                current.Sources.TryGetValue(pair.Key, out sourceNow);
                long unexplained = (now - before) - Math.Max(0, sourceNow - sourceBefore);
                if (unexplained >= limit)
                    result.Add(Signal(current.Name, current.Uuid, "dupe-gain", AppLanguage.Text("Unexplained gain of ", "Gain non expliqué de ") + unexplained + " " + pair.Key
                        + AppLanguage.Text(" since the last check (not picked up or crafted; a chest withdrawal looks the same)", " depuis le dernier contrôle (ni ramassés ni fabriqués ; un retrait de coffre y ressemble)")));
            }
            return result;
        }

        private static string Serialize(IEnumerable<AntiCheatInventorySnapshot> snapshots)
        {
            var text = new StringBuilder();
            foreach (var s in snapshots)
            {
                var keys = new HashSet<string>(s.Held.Keys); keys.UnionWith(s.Sources.Keys);
                text.Append(s.Uuid).Append('\t').Append(s.Name).Append('\t').Append(s.Time.ToString(CultureInfo.InvariantCulture)).Append('\t').Append(s.Mtime.ToString(CultureInfo.InvariantCulture)).Append('\t');
                text.Append(string.Join(";", keys.OrderBy(k => k, StringComparer.Ordinal).Select(k =>
                {
                    long held, source; s.Held.TryGetValue(k, out held); s.Sources.TryGetValue(k, out source);
                    return k + "=" + held.ToString(CultureInfo.InvariantCulture) + "/" + source.ToString(CultureInfo.InvariantCulture);
                }))).Append('\n');
            }
            return text.ToString();
        }

        internal static Dictionary<string, AntiCheatInventorySnapshot> Parse(string text, DateTime now)
        {
            var result = new Dictionary<string, AntiCheatInventorySnapshot>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in text.Split('\n'))
            {
                string[] parts = raw.TrimEnd('\r').Split('\t');
                long time, mtime;
                if (parts.Length != 5 || !Uuid.IsMatch(parts[0]) || !PlayerName.IsMatch(parts[1])
                    || !long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out time) || !long.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out mtime)) continue;
                if (now - FromUnix(time) > Retention) continue;
                var snapshot = new AntiCheatInventorySnapshot { Uuid = parts[0], Name = parts[1], Time = time, Mtime = mtime };
                foreach (string entry in parts[4].Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    int eq = entry.IndexOf('='), slash = entry.IndexOf('/');
                    long held, source;
                    if (eq <= 0 || slash < eq || !long.TryParse(entry.Substring(eq + 1, slash - eq - 1), NumberStyles.None, CultureInfo.InvariantCulture, out held)
                        || !long.TryParse(entry.Substring(slash + 1), NumberStyles.None, CultureInfo.InvariantCulture, out source)) continue;
                    string key = entry.Substring(0, eq);
                    if (!GainLimits.ContainsKey(key)) continue;
                    snapshot.Held[key] = held; snapshot.Sources[key] = source;
                }
                result[snapshot.Uuid] = snapshot;
            }
            return result;
        }

        internal static DateTime FromUnix(long seconds) { return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(seconds); }
        internal static long ToUnix(DateTime time) { return (long)(time.ToUniversalTime() - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds; }

        private static HashSet<string> ReadOps(SftpClient sftp, string root)
        {
            var ops = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string path = root + "/ops.json";
            if (!sftp.Exists(path) || sftp.GetAttributes(path).Size > 1024 * 1024) return ops;
            using (var stream = new MemoryStream())
            {
                sftp.DownloadFile(path, stream);
                foreach (Match match in Regex.Matches(Encoding.UTF8.GetString(stream.ToArray()), "\"uuid\"\\s*:\\s*\"([0-9a-fA-F\\-]{32,36})\"")) ops.Add(match.Groups[1].Value);
            }
            return ops;
        }

        private static byte[] Download(SftpClient sftp, string path, long limit)
        {
            if (!sftp.Exists(path)) return null;
            if (sftp.GetAttributes(path).Size > limit) throw new InvalidDataException("File exceeds the inspection limit: " + path);
            using (var stream = new MemoryStream())
            {
                sftp.DownloadFile(path, stream);
                return stream.ToArray();
            }
        }

        // Lit les playerdata des joueurs donnés (uuid -> nom). force = relit même les fichiers inchangés (analyse manuelle).
        internal static List<AntiCheatSignal> Scan(SftpClient sftp, AntiCheatStore store, string root, string world, Dictionary<string, string> players, bool force, out int inspected)
        {
            var signals = new List<AntiCheatSignal>();
            inspected = 0;
            byte[] previousBytes = store.Read(AntiCheatStore.InventoryFile, MaxSnapshotBytes);
            var snapshots = previousBytes == null ? new Dictionary<string, AntiCheatInventorySnapshot>(StringComparer.OrdinalIgnoreCase)
                : Parse(Encoding.UTF8.GetString(previousBytes), DateTime.UtcNow);
            HashSet<string> ops = ReadOps(sftp, root);
            bool changed = false;
            foreach (var player in players.Take(MaxPlayers))
            {
                string uuid = player.Key, name = player.Value;
                if (!Uuid.IsMatch(uuid) || !PlayerName.IsMatch(name)) continue;
                try
                {
                    string path = root + "/" + world + "/playerdata/" + uuid + ".dat";
                    if (!sftp.Exists(path)) continue;
                    long mtime = ToUnix(sftp.GetAttributes(path).LastWriteTimeUtc);
                    AntiCheatInventorySnapshot previous;
                    snapshots.TryGetValue(uuid, out previous);
                    if (!force && previous != null && previous.Mtime == mtime) continue;
                    byte[] bytes = Download(sftp, path, MaxDataBytes);
                    if (bytes == null) continue;
                    NbtNode data = AntiCheatNbt.ReadGzip(bytes);
                    var items = Items(data);
                    inspected++;
                    var current = new AntiCheatInventorySnapshot { Uuid = uuid, Name = name, Time = ToUnix(DateTime.UtcNow), Mtime = mtime, Held = Held(items) };
                    byte[] statsBytes = Download(sftp, root + "/" + world + "/stats/" + uuid + ".json", 10 * 1024 * 1024);
                    if (statsBytes != null)
                    {
                        try { current.Sources = Sources(AntiCheatAnalysis.ParseStats(new MemoryStream(statsBytes, false)).Stats); }
                        catch (Exception ex) when (ex is InvalidDataException || ex is System.Runtime.Serialization.SerializationException) { current.Sources = previous != null ? previous.Sources : new Dictionary<string, long>(); }
                    }
                    // Les opérateurs et les joueurs en créatif ont le droit de posséder ces objets.
                    bool exempt = ops.Contains(uuid) || data.Int("playerGameType") == 1;
                    if (!exempt)
                    {
                        signals.AddRange(Inspect(name, uuid, items));
                        signals.AddRange(PlayerData(name, uuid, data));
                        if (previous != null && previous.Mtime != mtime) signals.AddRange(Gains(previous, current));
                    }
                    snapshots[uuid] = current;
                    changed = true;
                }
                catch (InvalidDataException ex) { Form_connection.LogToFile("Anti-cheat inventory scan skipped a player file: " + ex.Message); }
            }
            if (changed)
                store.Write(AntiCheatStore.InventoryFile, Encoding.UTF8.GetBytes(Serialize(snapshots.Values.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase))));
            return signals;
        }

        internal static void Append(StringBuilder report, SftpClient sftp, AntiCheatStore store, string root, string world, Dictionary<string, string> names, List<AntiCheatSignal> findings)
        {
            report.AppendLine().AppendLine("== " + AppLanguage.Text("Inventories (impossible items, duplication)", "Inventaires (objets impossibles, duplication)") + " ==");
            if (names.Count == 0) { report.AppendLine(AppLanguage.Text("No player list available.", "Aucune liste de joueurs disponible.")); return; }
            int inspected;
            List<AntiCheatSignal> signals = Scan(sftp, store, root, world, names, true, out inspected);
            findings.AddRange(signals);
            report.AppendLine(AppLanguage.Text("Player files inspected: ", "Fichiers joueurs inspectés : ") + inspected);
            foreach (var signal in signals.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase)) report.AppendLine("(!) " + signal.Name + " | " + signal.Label);
            if (signals.Count == 0) report.AppendLine(AppLanguage.Text("Nothing abnormal found.", "Rien d’anormal trouvé."));
            report.AppendLine(AppLanguage.Text(
                "Operators and creative players are skipped. Gains are compared with the previous check stored on the server (the first run only records a reference, so a duplication can only be seen from the second check). Plugins that create spawners, custom enchantments or oversized stacks cause false positives; chest withdrawals can look like gains. Review with CoreProtect or the player's containers before any decision.",
                "Les opérateurs et les joueurs en créatif sont ignorés. Les gains sont comparés au contrôle précédent conservé sur le serveur (la première analyse enregistre seulement une référence : une duplication n’est visible qu’à partir du second contrôle). Les plugins qui créent des spawners, des enchantements personnalisés ou des piles géantes provoquent des faux positifs ; un retrait de coffre ressemble à un gain. Vérifiez avec CoreProtect ou les conteneurs du joueur avant toute décision."));
        }
    }
}
