using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace ProjetInfo
{
    // Profil d’activité d’un joueur tiré de son fichier de statistiques (sur toute sa durée de jeu, pas seulement en direct).
    internal sealed class AntiCheatProfile
    {
        internal string Name;
        internal double Hours, GroundSpeed, BlocksPerHour, PlacedPerHour, FlyBlocks, FlyPerJump;
        internal long Blocks, Kills, Deaths, Placed, Jumps;
        internal double KillRatio { get { return (double)Kills / Math.Max(Deaths, 1); } }

        private static long Get(Dictionary<string, long> values, string key)
        {
            long value;
            return values != null && values.TryGetValue(key, out value) && value > 0 ? value : 0;
        }

        // Blocs de construction courants : les outils, la nourriture et les arcs partagent le même compteur « utilisé » et sont donc exclus.
        private static readonly string[] PlaceableExact = { "cobblestone", "dirt", "stone", "netherrack", "cobbled_deepslate", "sand", "red_sand", "gravel", "scaffolding", "glass", "bricks", "stone_bricks", "sandstone", "grass_block", "deepslate", "andesite", "diorite", "granite", "basalt", "blackstone", "planks", "log", "log2", "wool", "hardened_clay", "stained_hardened_clay" };
        private static readonly string[] PlaceableSuffix = { "_planks", "_wool", "_log", "_concrete", "_terracotta" };
        private static bool IsPlaceable(string key)
        {
            if (!key.StartsWith("minecraft:", StringComparison.Ordinal)) return false;
            string id = key.Substring(10);
            return Array.IndexOf(PlaceableExact, id) >= 0 || PlaceableSuffix.Any(s => id.EndsWith(s, StringComparison.Ordinal));
        }

        internal static AntiCheatProfile From(string name, Dictionary<string, long> custom, Dictionary<string, long> mined, Dictionary<string, long> used = null)
        {
            long ticks = Get(custom, "minecraft:play_time");
            if (ticks <= 0) ticks = Get(custom, "minecraft:play_one_minute");
            var profile = new AntiCheatProfile { Name = name, Hours = ticks / 72000.0 };
            // Uniquement les déplacements au sol : vol, élytres, bateaux et montures ont leurs propres compteurs.
            double ground = (Get(custom, "minecraft:walk_one_cm") + Get(custom, "minecraft:sprint_one_cm") + Get(custom, "minecraft:crouch_one_cm")) / 100.0;
            profile.GroundSpeed = ticks > 0 ? ground / (ticks / 20.0) : 0;
            // Distance parcourue en l’air hors élytres rapportée au nombre de sauts : un vol soutenu laisse très peu de sauts pour beaucoup de distance.
            profile.FlyBlocks = Get(custom, "minecraft:fly_one_cm") / 100.0;
            profile.Jumps = Get(custom, "minecraft:jump");
            profile.FlyPerJump = profile.FlyBlocks / Math.Max(profile.Jumps, 1);
            profile.Blocks = mined == null ? 0 : mined.Values.Where(v => v > 0).Sum();
            profile.BlocksPerHour = profile.Hours > 0 ? profile.Blocks / profile.Hours : 0;
            profile.Placed = used == null ? 0 : used.Where(p => p.Value > 0 && IsPlaceable(p.Key)).Sum(p => p.Value);
            profile.PlacedPerHour = profile.Hours > 0 ? profile.Placed / profile.Hours : 0;
            profile.Kills = Get(custom, "minecraft:player_kills");
            profile.Deaths = Get(custom, "minecraft:deaths");
            return profile;
        }
    }

    // Constats « long terme » : un joueur dont la moyenne sur des heures de jeu est physiquement improbable sans triche ni outil.
    internal static class AntiCheatProfiles
    {
        internal const double MinHours = 2, SpeedLimit = 2.5, BlocksLimit = 15000;
        internal const long MinBlocks = 30000, MinKills = 20, MinPlaced = 20000;
        internal const double PlacedLimit = 12000, FlyBlocksLimit = 25000, FlyPerJumpLimit = 30;
        internal const double KillRatioLimit = 10;

        internal static void Append(StringBuilder report, List<AntiCheatProfile> profiles, List<AntiCheatSignal> findings)
        {
            report.AppendLine().AppendLine("== " + AppLanguage.Text("Activity profile (whole play time)", "Profil d’activité (sur tout le temps de jeu)") + " ==");
            var eligible = profiles.Where(p => p.Hours >= MinHours).ToList();
            if (eligible.Count == 0) { report.AppendLine(AppLanguage.Text("Not enough play time recorded.", "Pas assez de temps de jeu enregistré.")); return; }
            var rows = new List<KeyValuePair<int, string>>();
            foreach (var p in eligible)
            {
                var marks = new List<string>();
                if (p.GroundSpeed >= SpeedLimit)
                {
                    marks.Add(AppLanguage.Text("speed", "vitesse"));
                    findings.Add(AntiCheatAnalysis.Finding(p.Name, "stat-speed", AppLanguage.Text("Ground speed average over the whole play time (", "Vitesse moyenne au sol sur tout le temps de jeu (") + p.GroundSpeed.ToString("0.0", CultureInfo.CurrentCulture) + AppLanguage.Text(" blocks/s)", " blocs/s)")));
                }
                if (p.BlocksPerHour >= BlocksLimit && p.Blocks >= MinBlocks)
                {
                    marks.Add("nuker");
                    findings.Add(AntiCheatAnalysis.Finding(p.Name, "stat-nuker", AppLanguage.Text("Blocks mined per hour of play (", "Blocs min\u00e9s par heure de jeu (") + p.BlocksPerHour.ToString("N0", CultureInfo.CurrentCulture) + ")"));
                }
                if (p.Placed >= MinPlaced && p.PlacedPerHour >= PlacedLimit)
                {
                    marks.Add("scaffold");
                    findings.Add(AntiCheatAnalysis.Finding(p.Name, "stat-place", AppLanguage.Text("Blocks placed per hour of play (", "Blocs posés par heure de jeu (") + p.PlacedPerHour.ToString("N0", CultureInfo.CurrentCulture) + ")"));
                }
                if (p.FlyBlocks >= FlyBlocksLimit && p.FlyPerJump >= FlyPerJumpLimit)
                {
                    marks.Add("fly");
                    findings.Add(AntiCheatAnalysis.Finding(p.Name, "stat-fly", AppLanguage.Text("Distance covered in the air per jump (", "Distance parcourue en l’air par saut (") + p.FlyPerJump.ToString("N0", CultureInfo.CurrentCulture) + AppLanguage.Text(" blocks, ", " blocs, ") + p.FlyBlocks.ToString("N0", CultureInfo.CurrentCulture) + AppLanguage.Text(" blocks in total)", " blocs au total)")));
                }
                if (p.Kills >= MinKills && p.KillRatio >= KillRatioLimit)
                {
                    marks.Add("pvp");
                    findings.Add(AntiCheatAnalysis.Finding(p.Name, "stat-pvp", AppLanguage.Text("Player kills vs deaths (", "Kills joueurs contre morts (") + p.Kills + "/" + p.Deaths + ")"));
                }
                rows.Add(new KeyValuePair<int, string>(marks.Count, (marks.Count > 0 ? "(!) " : "    ") + p.Name + " | " + p.Hours.ToString("0.#", CultureInfo.CurrentCulture) + " h | "
                    + p.GroundSpeed.ToString("0.00", CultureInfo.CurrentCulture) + " " + AppLanguage.Text("blocks/s", "blocs/s") + " | "
                    + p.BlocksPerHour.ToString("N0", CultureInfo.CurrentCulture) + AppLanguage.Text(" blocks/h", " blocs/h") + " | " + p.Kills + "/" + p.Deaths + " PvP"
                    + (marks.Count > 0 ? " | " + string.Join(", ", marks) : "")));
            }
            foreach (var row in rows.OrderByDescending(r => r.Key).ThenBy(r => r.Value, StringComparer.OrdinalIgnoreCase).Take(30)) report.AppendLine(row.Value);
            report.AppendLine(AppLanguage.Text(
                "(!) = average ground speed of at least " + SpeedLimit.ToString("0.0", CultureInfo.CurrentCulture) + " blocks/s (sprinting about half of all play time, vehicles and flight excluded), at least " + BlocksLimit.ToString("N0", CultureInfo.CurrentCulture) + " blocks mined per hour, or at least " + MinKills + " player kills with a kills/deaths ratio of " + KillRatioLimit + "+, or " + FlyPerJumpLimit.ToString("0", CultureInfo.CurrentCulture) + "+ blocks covered in the air per jump over " + FlyBlocksLimit.ToString("N0", CultureInfo.CurrentCulture) + " blocks (sustained flight, elytra excluded; jetpacks, wings, creative mode and fly plugins do this legitimately). Only players with " + MinHours + "+ hours are listed. Speed potions, creative building, duels and automation can distort these averages; treat them as a reason to look, not as proof.",
                "(!) = vitesse moyenne au sol d’au moins " + SpeedLimit.ToString("0.0", CultureInfo.CurrentCulture) + " blocs/s (sprint environ la moitié du temps de jeu, véhicules et vol exclus), au moins " + BlocksLimit.ToString("N0", CultureInfo.CurrentCulture) + " blocs minés par heure, ou au moins " + MinKills + " kills de joueurs avec un ratio kills/morts de " + KillRatioLimit + " ou plus, ou " + FlyPerJumpLimit.ToString("0", CultureInfo.CurrentCulture) + " blocs ou plus parcourus en l’air par saut sur " + FlyBlocksLimit.ToString("N0", CultureInfo.CurrentCulture) + " blocs (vol soutenu, élytres exclues ; jetpacks, ailes, créatif et plugins de vol en font autant légitimement). Seuls les joueurs de " + MinHours + " h ou plus sont listés. Potions de vitesse, construction en créatif, duels et automatisation peuvent fausser ces moyennes ; c’est une raison de regarder, pas une preuve."));
        }
    }
}
