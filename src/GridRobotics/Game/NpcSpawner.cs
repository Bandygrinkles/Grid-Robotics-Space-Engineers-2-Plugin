using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Toolbar;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Localization;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Multiplayer.SecureIds;
using GridRobotics.Core;
using GridRobotics.Sheets;

namespace GridRobotics.Game;

/// <summary>
/// The NPC Spawner block (Mod SDK content, tools/spawner/make_spawner_mod.py): the game's own Timer Block under another
/// name, in the build menu's Automation category beside the Timer. Each time its timer fires (its countdown runs out, or
/// it is triggered), NPCs stand up on top of it. Which ones: its name (control panel), e.g.
///   NPC Spawner                         one hostile Rifleman
///   NPC Spawner: 2x Rifleman, Sentry Bot  all of those, each time
///   NPC Spawner: Rifleman | Sentry Bot  one of those at random, each time
///   NPC Spawner: ally 2x Rifleman       allies (they follow and fight for the player) instead of hostiles
///   NPC Spawner: Rifleman, weapon: Tesla Gun   carrying that hand weapon (any the game or a mod adds: HandWeapons,
///                                       npc weapons.txt); "weapon: A / B" one of those each, "weapon: random" any
/// Types: the mod's humanoids by name or id (Rifleman, Grid NPC), or a grid NPC by its design name (Sentry
/// Bot). Hostile grid NPCs keep under a cap (grid_npc_cap, 2 by default).
/// </summary>
public static class NpcSpawner
{
    /// <summary>The spawner's block definition (its PowerableBlockDefinition) and block kind: make_spawner_mod.py's ids.</summary>
    internal static readonly Guid BlockDef = new("c51f46ae-e689-9918-d283-35578739b27a");
    internal static readonly Guid Kind = new("574a3f4d-eef0-7126-c0a3-23c4727ebdc9");
    const int MaxPerFiring = 12;

    static bool _timerLogged;
    static readonly HashSet<string> UnknownLogged = new(StringComparer.OrdinalIgnoreCase);
    static readonly Random Rng = new();

    /// <summary>Simulation thread: a timer block fired; an NPC Spawner spawns its NPCs.</summary>
    internal static void Fired(Entity block)
    {
        if (block == null || block.Scene == null) return;
        var cube = block.TryGet<CubeBlockComponent>();
        if (cube == null) return;
        if (GridNpc.IsEditorGrid(cube.Grid?.Entity)) return;   // (GK's copy on the editor's stage: never spawns)
        Guid def = Guid.Empty;
        try { def = cube.Definition.Guid; } catch { }
        if (def != BlockDef)
        {
            if (!_timerLogged) { _timerLogged = true; ModLog.Write($"npc spawner: a timer block fired (definition {def}): not a spawner"); }
            return;
        }
        string name = "";
        try { name = Find<FunctionalBlockComponent>(block)?.DisplayName.RawText ?? ""; } catch { }
        var (jobs, ally, ships, weapons) = Parse(name);
        // on top of it: its middle, raised (along the way up where it stands) past its own size
        var grid = cube.Grid?.Entity;
        if (grid == null) return;
        var gw = grid.Data.GetWorldTransform();
        var lo = CubeGridCoords.GridToLocal(new Vector3I(cube.AABB.Min.X, cube.AABB.Min.Y, cube.AABB.Min.Z));
        var hi = CubeGridCoords.GridToLocal(new Vector3I(cube.AABB.Max.X, cube.AABB.Max.Y, cube.AABB.Max.Z));
        var cell = CubeGridCoords.GridToLocal(new Vector3I(1, 1, 1)) - CubeGridCoords.GridToLocal(new Vector3I(0, 0, 0));
        var half = new Vector3(MathF.Abs(hi.X - lo.X) + MathF.Abs(cell.X), MathF.Abs(hi.Y - lo.Y) + MathF.Abs(cell.Y), MathF.Abs(hi.Z - lo.Z) + MathF.Abs(cell.Z)) * 0.5f;
        var centre = WorldTransform.Transform((Vector3D)((lo + hi) * 0.5f), in gw);
        var up = World.UpAt(centre, Vector3.Transform(Vector3.Up, gw.Orientation));
        var gx = Vector3.Transform(Vector3.Right, gw.Orientation); var gy = Vector3.Transform(Vector3.Up, gw.Orientation); var gz = Vector3.Transform(Vector3.Backward, gw.Orientation);
        float reach = MathF.Abs(half.X * Vector3.Dot(gx, up)) + MathF.Abs(half.Y * Vector3.Dot(gy, up)) + MathF.Abs(half.Z * Vector3.Dot(gz, up));
        var top = centre + (Vector3D)(up * (reach + 0.05f));
        var fwd = Vector3.Transform(Vector3.Forward, gw.Orientation);
        if (MathF.Abs(Vector3.Dot(fwd, up)) > 0.9f) fwd = gx;
        var side = Vector3.Normalize(Vector3.Cross(fwd, up));

        int n = 0, capped = 0;
        var made = new List<string>();
        // hostile ships from the player's blueprints (HostileShips): on a path past the spawner
        if (Features.On(Features.HostileShips))
            foreach (var (bp, count) in ships)
                for (int i = 0; i < count && n < MaxPerFiring; i++, n++) { HostileShips.Request(bp, centre, up, fwd); made.Add("ship " + bp); }
        if (!Features.On(Features.GridNpcs)) jobs.Clear();
        foreach (var (row, design, count) in jobs)
            for (int i = 0; i < count && n < MaxPerFiring; i++, n++)
            {
                // a few side by side (a little ring round the top, the first in the middle)
                var at = top + (Vector3D)(n == 0 ? Vector3.Zero : (side * MathF.Cos(n * 2.1f) + Vector3.Normalize(Vector3.Cross(up, side)) * MathF.Sin(n * 2.1f)) * (0.8f + 0.25f * n));
                // its weapon: the name's "weapon:" (one of them at random for each NPC), else the type's own; a grid NPC
                // keeps its rifle (its trigger fires its body's guns)
                var gun = weapons.Count > 0 && row.Id != GridNpc.HumanoidId ? weapons[Rng.Next(weapons.Count)] : default;
                if (ally) Humanoids.RequestAlly(row, at, fwd, up, design, gun.Prefab);
                else
                {
                    if (row.Id == GridNpc.HumanoidId && GridNpc.HostileBodies + made.Count(m => m.StartsWith("grid:")) >= GridCap) { capped++; continue; }
                    Humanoids.RequestFree(row, at, fwd, up, design, gun.Prefab);
                }
                made.Add((row.Id == GridNpc.HumanoidId ? "grid:" : "") + (design ?? row.Name) + (gun.Name != null ? $" with {gun.Name}" : ""));
            }
        ModLog.Write($"npc spawner: '{(name.Length > 0 && !name.StartsWith("{") ? name : "NPC Spawner")}' fired: {(made.Count > 0 ? string.Join(", ", made.Select(m => m.Replace("grid:", ""))) : "nothing")}{(ally ? " (allies)" : "")}{(capped > 0 ? $"; {capped} grid NPC(s) held back (cap {GridCap})" : "")} at {top}");
    }

    /// <summary>How many hostile grid NPCs may be up at once (tuning: grid_npc_cap, 2 by default; each is a whole
    /// player-built grid, tens of thousands of PCU, and too many at once trips the game's own PCU cleanup).</summary>
    static int GridCap => Math.Max(0, (int)Tuning.F("grid_npc_cap", Tuning.F("grid_npc_wave_cap", 2)));

    /// <summary>
    /// What a spawner's name asks for: (type, design, count) each; one of them at random when they're separated by |;
    /// allies when the name says ally. Nothing recognised: one Rifleman (the first humanoid).
    /// </summary>
    static (List<(HumanoidsRow row, string design, int count)> jobs, bool ally, List<(string blueprint, int count)> ships, List<(Guid Prefab, string Name)> weapons) Parse(string name)
    {
        var text = name ?? "";
        // the game's own default name is a template ({Loc:NPC Spawner} {BLOCK_SIZE:...}), filled in where it is shown
        text = Regex.Replace(text, @"\{[^}]*\}", " ");
        text = Regex.Replace(text, @"^\s*npc\s*spawner\s*:?", "", RegexOptions.IgnoreCase);
        bool ally = Regex.IsMatch(text, @"\b(ally|allies|friendly|friend)\b", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, @"\b(ally|allies|friendly|friend|hostile|hostiles|enemy|enemies)\b", "", RegexOptions.IgnoreCase);
        // its NPCs' weapon: "weapon: <name>" (or gun:), names split by / for one of them each; taken out before the types
        var weapons = new List<(Guid Prefab, string Name)>();
        var wm = Regex.Match(text, @"\b(?:weapons?|guns?)\s*[:=]\s*([^,;|+]*)", RegexOptions.IgnoreCase);
        if (wm.Success)
        {
            var unknown = new List<string>();
            weapons = HandWeapons.Match(wm.Groups[1].Value, unknown);
            text = text.Remove(wm.Index, wm.Length);
            foreach (var u in unknown)
                if (UnknownLogged.Add("weapon:" + u))
                {
                    ModLog.Write($"npc spawner: no hand weapon '{u}' (known: {string.Join(", ", HandWeapons.All.Select(w => w.Name))}; also in npc weapons.txt)");
                    Hud.Show($"NPC Spawner: no weapon '{u}' (see npc weapons.txt)", Hud.Kind.Warning);
                }
        }
        bool oneOf = text.Contains('|');
        var jobs = new List<(HumanoidsRow, string, int)>();
        var ships = new List<(string, int)>();
        foreach (var raw in text.Split(new[] { ',', ';', '|', '+' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var t = raw.Trim();
            if (t.Length == 0) continue;
            int count = 1;
            var m = Regex.Match(t, @"^(\d+)\s*[x×*]?\s+(.+)$", RegexOptions.IgnoreCase);
            if (!m.Success) m = Regex.Match(t, @"^(\d+)\s*[x×*]\s*(.+)$", RegexOptions.IgnoreCase);
            if (m.Success) { count = int.Parse(m.Groups[1].Value); t = m.Groups[2].Value.Trim(); }
            else
            {
                var m2 = Regex.Match(t, @"^(.+?)\s*[x×*]\s*(\d+)$", RegexOptions.IgnoreCase);
                if (m2.Success) { count = int.Parse(m2.Groups[2].Value); t = m2.Groups[1].Value.Trim(); }
            }
            count = Math.Clamp(count, 1, MaxPerFiring);
            // a ship: "Ship: <blueprint>", or a name that is no NPC type but is one of the player's blueprints
            var shipName = Regex.Replace(t, @"^\s*ship\s*:?\s*", "", RegexOptions.IgnoreCase);
            bool askedShip = shipName.Length != t.Length;
            (HumanoidsRow row, string design) job = askedShip ? (null, null) : Resolve(t);
            if (job.row == null && HostileShips.FindBlueprint(shipName) != null) { ships.Add((shipName, Math.Min(count, 3))); continue; }
            if (job.row == null)
            {
                if (UnknownLogged.Add(t))
                    ModLog.Write($"npc spawner: no NPC type '{t}' (known: {string.Join(", ", Data.Humanoids.Where(h => h.Id != GridNpc.HumanoidId).Select(h => h.Name).Concat(GridNpc.DesignNames))})");
                continue;
            }
            jobs.Add((job.row, job.design, count));
        }
        if (jobs.Count == 0 && ships.Count == 0)
        {
            var first = Data.Humanoids.FirstOrDefault(h => h.Id != GridNpc.HumanoidId);
            if (first != null) jobs.Add((first, null, 1));
        }
        if (oneOf && jobs.Count > 1) { var pick = jobs[Rng.Next(jobs.Count)]; jobs = new() { pick }; }
        if (oneOf && ships.Count > 0 && jobs.Count == 0 && ships.Count > 1) { var pick = ships[Rng.Next(ships.Count)]; ships = new() { pick }; }
        return (jobs, ally, ships, weapons);
    }

    /// <summary>A type by name: a humanoid (its name or id, spaces and case aside), else a grid NPC's design.</summary>
    static (HumanoidsRow row, string design) Resolve(string t)
    {
        string Key(string s) => Regex.Replace(s ?? "", @"[\s_\-]", "").ToLowerInvariant();
        var k = Key(t);
        var row = Data.Humanoids.FirstOrDefault(h => Key(h.Name) == k || Key(h.Id) == k);
        if (row != null) return (row, null);
        var design = GridNpc.DesignNames.FirstOrDefault(d => Key(d) == k);
        if (design != null) return (Data.Humanoids.FirstOrDefault(h => h.Id == GridNpc.HumanoidId), design);
        return (null, null);
    }

    // ---- its menus in the control panel (NpcSpawnerUi.cs) ----

    /// <summary>Simulation thread: what a block picked in a control panel is, and (a spawner) what its name asks for and
    /// what its menus offer (SpawnerLink.View).</summary>
    internal static void Ask(Session server, EntityId id)
    {
        var v = new SpawnerView { Id = id };
        try
        {
            var blk = GridNpc.RelayEntity(server, id);
            var cube = blk?.TryGet<CubeBlockComponent>();
            Guid def = Guid.Empty;
            try { def = cube?.Definition?.Guid ?? Guid.Empty; } catch { }
            if (def != BlockDef) { SpawnerLink.View = v; return; }
            v.Spawner = true;
            v.Name = Find<FunctionalBlockComponent>(blk)?.DisplayName.RawText ?? "";
            var (jobs, ally, ships, weapons) = Parse(v.Name);
            v.Ally = ally;
            var h = jobs.FirstOrDefault(j => j.row.Id != GridNpc.HumanoidId);
            var d = jobs.FirstOrDefault(j => j.row.Id == GridNpc.HumanoidId);
            v.Npc = h.row?.Name ?? ""; v.NpcCount = Math.Max(1, h.count);
            if (d.design != null) { v.Blueprint = d.design; v.BlueprintCount = Math.Max(1, d.count); }
            else if (ships.Count > 0) { v.Blueprint = ships[0].blueprint; v.Ship = true; v.BlueprintCount = Math.Max(1, ships[0].count); }
            v.Weapon = weapons.Count > 0 ? weapons[0].Name : "";
            v.Npcs = Data.Humanoids.Where(x => x.Id != GridNpc.HumanoidId).Select(x => x.Name).ToArray();
            v.Weapons = HandWeapons.All.Select(w => w.Name).ToArray();
            v.Designs = Features.On(Features.GridNpcs) ? GridNpc.DesignNames.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray() : Array.Empty<string>();
            v.Ships = Features.On(Features.HostileShips) ? HostileShips.BlueprintNames().Where(n => !v.Designs.Contains(n, StringComparer.OrdinalIgnoreCase)).ToArray() : Array.Empty<string>();
        }
        catch (Exception e) { ModLog.Error("npc spawner: its menus", e); }
        SpawnerLink.View = v;
    }

    /// <summary>Simulation thread: a pick from its menus written into its name (null: as it was; "": none). ship: the
    /// blueprint is one of the player's blueprints flown as a hostile ship (else a mech or robot design).</summary>
    internal static void Set(Session server, EntityId id, string npc, string weapon, string blueprint, bool ship, bool? ally)
    {
        try
        {
            var blk = GridNpc.RelayEntity(server, id);
            var cube = blk?.TryGet<CubeBlockComponent>();
            if (cube == null || cube.Definition?.Guid != BlockDef) return;
            var fb = Find<FunctionalBlockComponent>(blk);
            if (fb == null) return;
            Ask(server, id);
            var v = SpawnerLink.View;
            if (v == null || !v.Spawner) return;
            string n = npc ?? v.Npc, w = weapon ?? v.Weapon, bp = blueprint ?? v.Blueprint;
            bool sh = blueprint != null ? ship : v.Ship, al = ally ?? v.Ally;
            if (npc != null && npc != v.Npc) w = weapon ?? "";   // (another NPC: its own weapon unless one is picked with it)
            static string Counted(int c, string s) => c > 1 ? $"{c}x {s}" : s;
            var parts = new List<string>();
            if (n.Length > 0) parts.Add(Counted(npc != null && npc != v.Npc ? 1 : v.NpcCount, n));
            if (bp.Length > 0) parts.Add(Counted(blueprint != null && blueprint != v.Blueprint ? 1 : v.BlueprintCount, sh ? "Ship: " + bp : bp));
            if (w.Length > 0 && n.Length > 0) parts.Add("weapon: " + w);
            string to = "NPC Spawner" + (parts.Count > 0 || al ? ": " + (al ? "ally " : "") + string.Join(", ", parts) : "");
            string was = fb.DisplayName.RawText ?? "";
            if (to != was)
            {
                fb.DisplayName = new LocalizableText(to);
                ModLog.Write($"npc spawner: '{was}' is '{to}' now (its menus)");
            }
            Ask(server, id);
        }
        catch (Exception e) { ModLog.Error("npc spawner: setting it from its menus", e); }
    }

    static T Find<T>(Entity e) where T : Component
    {
        if (e == null || e.Components.IsDefault) return null;
        foreach (var c in e.Components) if (c is T t) return t;
        return null;
    }
}

/// <summary>Every timer block that fires (its cycle ends, or it is triggered): an NPC Spawner spawns its NPCs.</summary>
[GridRobotics.Core.Feature(GridRobotics.Core.Features.GridNpcs + "|" + GridRobotics.Core.Features.HostileShips)]
[HarmonyLib.HarmonyPatch(typeof(TimerBlockServerComponent), "OnActivated")]
static class NpcSpawnerTimerPatch
{
    static void Postfix(TimerBlockServerComponent __instance)
    {
        try { NpcSpawner.Fired(__instance.Entity); }
        catch (Exception e) { ModLog.Error("npc spawner", e); }
    }
}

/// <summary>A block picked in a control panel, as the NPC Spawner's menus see it (NpcSpawner.Ask).</summary>
internal sealed class SpawnerView
{
    public EntityId Id; public bool Spawner, Ally, Ship;
    public string Name = "", Npc = "", Weapon = "", Blueprint = "";
    public int NpcCount = 1, BlueprintCount = 1;
    public string[] Npcs = Array.Empty<string>(), Weapons = Array.Empty<string>(), Designs = Array.Empty<string>(), Ships = Array.Empty<string>();
}

internal static class SpawnerLink
{
    internal static volatile SpawnerView View;
}
