using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Utils;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// Every hand-held gun a character can carry, the game's and any mod's (they chose to pick it in the spawner's name).
/// Found in the game's own tables (ToolsConfiguration): a tool prefab whose item is a gun's. Written to npc weapons.txt
/// in the mod's data folder for players to look the names up.
/// </summary>
static class HandWeapons
{
    static List<(Guid Prefab, string Name)> _all;
    static readonly object Gate = new();

    /// <summary>The hand guns (server prefab, name as the game shows it), found once a world is loaded.</summary>
    internal static IReadOnlyList<(Guid Prefab, string Name)> All
    {
        get
        {
            lock (Gate)
            {
                if (_all == null || _all.Count == 0) _all = Find();
                return _all;
            }
        }
    }

    internal static string NameOf(Guid prefab) => All.FirstOrDefault(w => w.Prefab == prefab).Name ?? prefab.ToString();

    static List<(Guid, string)> Find()
    {
        var list = new List<(Guid, string)>();
        try
        {
            var tools = Singleton<DefinitionManager>.Instance.GetConfiguration<ToolsConfiguration>();
            if (tools == null) return list;
            var gunItems = new HashSet<object>();
            foreach (var kv in tools.GunItems) if (kv.Value != null) gunItems.Add(kv.Value);
            foreach (var kv in tools.ItemPrefabs)
            {
                if (kv.Key == null || kv.Value == null || !gunItems.Contains(kv.Value)) continue;
                string name = null;
                try { name = kv.Value.DisplayName.EvaluateText(); } catch { }
                if (string.IsNullOrWhiteSpace(name)) name = kv.Value.ToString();
                if (name.IndexOf("debug", StringComparison.OrdinalIgnoreCase) >= 0) continue;   // (the game's test guns)
                if (list.Any(w => w.Item1 == kv.Key.Guid)) continue;
                list.Add((kv.Key.Guid, name.Trim()));
            }
            list.Sort((a, b) => string.Compare(a.Item2, b.Item2, StringComparison.OrdinalIgnoreCase));
            ModLog.Write($"npc spawner: {list.Count} hand weapon(s) NPCs can be given: {string.Join(", ", list.Select(w => w.Item2))}");
            WriteList(list);
        }
        catch (Exception e) { ModLog.Error("npc spawner: listing the hand weapons", e); }
        return list;
    }

    /// <summary>npc weapons.txt: the names a spawner's "weapon:" takes.</summary>
    static void WriteList(List<(Guid, string)> list)
    {
        try
        {
            Directory.CreateDirectory(ModLog.DataDir);
            var lines = new List<string>
            {
                "Weapons for the NPC Spawner (Grid Robotics). Put one in the spawner's name:",
                "  NPC Spawner: 2x Rifleman, weapon: <name>      every NPC it spawns carries that",
                "  NPC Spawner: Rifleman, weapon: <name> / <name>  one of those, for each NPC",
                "  NPC Spawner: Rifleman, weapon: random          any of these, for each NPC",
                "Part of a name is enough (\"weapon: tesla\"). Grid NPCs keep their own guns.",
                "",
            };
            lines.AddRange(list.Select(w => "  " + w.Item2));
            File.WriteAllLines(Path.Combine(ModLog.DataDir, "npc weapons.txt"), lines);
        }
        catch { }
    }

    static string Key(string s) => Regex.Replace(s ?? "", @"[^a-z0-9]", "", RegexOptions.IgnoreCase).ToLowerInvariant();

    /// <summary>
    /// The guns a "weapon:" asks for: names split by / (one of them for each NPC), each matched whole first, else as part
    /// of a name; "random" (or "any"): every one. Empty: none matched (unknown names in unknown).
    /// </summary>
    internal static List<(Guid Prefab, string Name)> Match(string text, List<string> unknown)
    {
        var picks = new List<(Guid, string)>();
        var all = All;
        foreach (var raw in (text ?? "").Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var k = Key(raw);
            if (k.Length == 0) continue;
            if (k is "random" or "any" or "all") { picks.AddRange(all); continue; }
            var hit = all.Where(w => Key(w.Name) == k).ToList();
            if (hit.Count == 0) hit = all.Where(w => Key(w.Name).Contains(k)).ToList();
            if (hit.Count == 0) { unknown.Add(raw.Trim()); continue; }
            picks.Add(hit[0]);
        }
        return picks.Distinct().ToList();
    }

    /// <summary>A world closed: found again with the next one's definitions (mods may differ).</summary>
    internal static void Forget() { lock (Gate) _all = null; }
}
