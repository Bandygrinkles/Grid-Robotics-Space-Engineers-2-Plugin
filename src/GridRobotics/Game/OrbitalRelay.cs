using System;
using System.Collections.Generic;
using System.Linq;
using Keen.Game2.Simulation.GameSystems.Antennas;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Weapons;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.Weapons;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// The orbital calls go through an Orbital Relay: any antenna block of the player's own (the game's or a mod's), named
/// "Orbital Relay" (or a name starting so: "Orbital Relay 2"), switched on, powered and not wrecked, with the player inside
/// its broadcast range: the range the game itself gives that antenna (its definition's MaxBroadcastRange, so a mod that
/// changes antenna ranges changes the relay's too). Without one in range no beacon item can be thrown (OrbitalItems: the
/// item is kept and the game's HUD says why). Checked twice a second on the server. The HUD says when a relay comes into
/// range (with what its ship has) and when it is lost (and why). Relays pass calls on to each other: two relays are linked
/// when either one's range reaches the other, and a call goes from the relays the player is in range of through any chain
/// of linked relays to every relay's ship it reaches. The relays' ships answer: the turrets in a ship's block groups named
/// "Salvo Group 1", "2" and "3" (and their subgroups) the salvos (OrbitalGuns; of the ships reached, the one with the most
/// turrets in its Salvo Groups), a working Teleporter the Teleport Call (Teleporter; the nearest ship with one), a working
/// Turret Teleporter with a turret on it the Turret Warp (TurretWarp; every such pad on the ships reached). A salvo reaches
/// as far as the relays do: a ship's own relay's range, or, reached through a chain, as far as the relay the player is at
/// reaches. tuning.ini: orbital_relay=off lifts the need (for testing; the salvos are then plain game explosions).
/// </summary>
public static class OrbitalRelay
{
    public const string Name = "Orbital Relay";

    /// <summary>Salvo Groups 1 to this.</summary>
    public const int GroupCount = 3;

    static volatile bool _inRange;
    static volatile string _why = NoRelay;
    static volatile bool _checked;
    static readonly int[] _counts = new int[GroupCount];
    static volatile int _turrets, _teleporters, _turretPads, _hops;
    static volatile float _rangeM;
    static volatile string _ship = "", _via = "", _padProblem;
    static double _shipKm;
    static int _tick;
    static bool? _logged;
    static string _loggedShip, _loggedPads;
    static bool? _announced;   // what the HUD last said: in range or not (null: nothing yet this world)
    static int _changedFor;    // checks in a row that disagree with it

    /// <summary>Do the calls need a relay (tuning.ini orbital_relay, on unless set off)?</summary>
    public static bool Required => Tuning.B("orbital_relay", true);

    /// <summary>Can the player call now: a working relay of theirs in range (or none needed)?</summary>
    public static bool InRange => !Required || _inRange;

    /// <summary>Why not (or, in range, how far from it): short, as the HUD quotes it.</summary>
    public static string Why => _checked ? _why : "looking for one";

    /// <summary>The reason when no large antenna has the name.</summary>
    public const string NoRelay = "no antenna named Orbital Relay";

    /// <summary>Turrets in Salvo Group n (1-3), or in any of them (0); 0 out of range.</summary>
    public static int Turrets(int group) => !_inRange ? 0 : group <= 0 ? _turrets : group <= GroupCount ? Count(group - 1) : 0;

    static int Count(int i) => System.Threading.Volatile.Read(ref _counts[i]);

    /// <summary>How far a salvo's rounds may go from the salvo ship's turrets (m).</summary>
    public static float RangeM => _rangeM;

    /// <summary>The salvo ship (the relay's grid with the most Salvo Group turrets) by name, how far it is from the player,
    /// and the relays the call went through to reach it (0: the player is in its own relay's range).</summary>
    public static string Ship => _ship;
    public static double ShipKm => _shipKm;
    public static int Hops => _hops;

    /// <summary>Working Teleporters on the nearest ship reached that has one (0 out of range).</summary>
    public static int Teleporters => _inRange ? _teleporters : 0;

    /// <summary>Working Turret Teleporters with a turret on them, on every ship reached (0 out of range).</summary>
    public static int TurretPads => _inRange ? _turretPads : 0;

    /// <summary>Why no Turret Teleporter is ready (a short HUD notice), or null: none there at all, or one is ready.</summary>
    public static string PadProblem => _inRange ? _padProblem : null;

    /// <summary>Server thread only: the salvo ship and the turrets in its Salvo Groups (index 0: group 1), the Teleporters of
    /// the teleport ship, the ready Turret Teleporters of every ship reached, as last seen.</summary>
    internal static Entity Grid;
    internal static readonly List<Entity>[] Groups = Enumerable.Range(0, GroupCount).Select(_ => new List<Entity>()).ToArray();
    internal static readonly List<Entity> TeleporterBlocks = new();

    /// <summary>A working Teleporter the relay network reaches: its block, its name (the block's own, as its control panel
    /// names it), its ship's, and how far it is from the player (m).</summary>
    internal sealed record TeleporterPick(Entity Block, string Name, string Ship, double Distance);

    /// <summary>Every working Teleporter on every ship the player's relay chain reaches, nearest first (the Teleport Pad's
    /// list; the Teleport Beacon takes the nearest). Written by the server thread, read by the client's.</summary>
    internal static volatile TeleporterPick[] TeleporterPicks = Array.Empty<TeleporterPick>();
    internal static readonly List<(Entity Pad, Entity Turret)> TurretPadBlocks = new();

    /// <summary>Server thread only: every ship (grid) a relay chain of the player's reaches, as last seen (ShipWarp).</summary>
    internal static readonly HashSet<Entity> ReachedShips = new();

    /// <summary>Server thread only: every relay a chain of the player's reaches, where it is and how far it broadcasts (m),
    /// as last seen: the space the relay network covers.</summary>
    internal static readonly List<(Vector3D At, float Range)> ReachedCover = new();

    /// <summary>Server thread: is this point inside the broadcast range of a relay the player's chain reaches?</summary>
    internal static bool Covers(Vector3D p)
    {
        foreach (var (at, range) in ReachedCover)
            if ((p - at).LengthSquared() <= (double)range * range) return true;
        return false;
    }

    /// <summary>Server thread: the turrets of Salvo Group n (1-3), or of every group (0), each once.</summary>
    internal static List<Entity> GroupBlocks(int group) =>
        group >= 1 && group <= GroupCount ? Groups[group - 1].ToList() : Groups.SelectMany(g => g).Distinct().ToList();

    public static void Clear()
    {
        _inRange = false; _checked = false; _logged = null; _loggedShip = null; _loggedPads = null; _why = NoRelay;
        _announced = null; _changedFor = 0;
        Array.Clear(_counts); _turrets = 0; _teleporters = 0; _turretPads = 0; _hops = 0; _rangeM = 0; _ship = ""; _via = ""; _shipKm = 0;
        _padProblem = null; Grid = null;
        foreach (var g in Groups) g.Clear();
        TeleporterBlocks.Clear(); TurretPadBlocks.Clear(); ReachedShips.Clear(); ReachedCover.Clear();
        TeleporterPicks = Array.Empty<TeleporterPick>();
    }

    /// <summary>Server thread, every tick: twice a second, is there one in range of the player, and what is on its grid?</summary>
    public static void ServerTick(Session server)
    {
        if (++_tick % 30 != 0 || !Required) return;
        bool ok;
        string why;
        try { ok = Look(server, out why); }
        catch (Exception e) { ModLog.Error("orbital relay", e); return; }
        _inRange = ok; _why = why; _checked = true;
        if (_logged != ok) { _logged = ok; ModLog.Write($"orbital relay: {(ok ? "in range" : "none in range")} ({why})"); }
        var ship = ok ? $"{_ship}{(_hops > 0 ? $" (through {_hops} other relay(s): {_via})" : "")}: Salvo Groups {Count(0)} / {Count(1)} / {Count(2)} turret(s), " +
                        $"reach {_rangeM / 1000:0.#} km; {_teleporters} Teleporter(s), {_turretPads} turret(s) ready to warp" : null;
        if (ship != null && ship != _loggedShip) { _loggedShip = ship; ModLog.Write($"orbital relay: its ship '{ship}'"); }
        if (why != "no player yet") Announce(ok, why);
    }

    /// <summary>The game's HUD: a relay come into range (and, under it, what its ship has), or lost (and why). Not at a
    /// world's first look (only changes after it), and only once a change has held for two checks (a second): a relay
    /// flickering on its power doesn't fill the screen. (Each notice short: one line.)</summary>
    static void Announce(bool ok, string why)
    {
        if (_announced == null) { _announced = ok; return; }
        if (_announced == ok) { _changedFor = 0; return; }
        if (++_changedFor < 2) return;
        _announced = ok; _changedFor = 0;
        if (ok)
        {
            var has = new List<string>();
            if (_turrets > 0) has.Add($"Salvo Groups {Count(0)}/{Count(1)}/{Count(2)}");
            if (_teleporters > 0) has.Add(_teleporters == 1 ? "a Teleporter" : $"{_teleporters} Teleporters");
            if (_turretPads > 0) has.Add(_turretPads == 1 ? "a turret to warp" : $"{_turretPads} turrets to warp");
            Hud.Post(_hops > 0 ? $"Orbital Relay: '{Hud.Name(_ship, 14)}' via {_hops} relay(s)" : $"Orbital Relay in range: '{Hud.Name(_ship, 16)}'", Hud.Kind.Relay);
            Hud.Post(has.Count == 0 ? "No Salvo Groups, Teleporters or turrets to warp" : string.Join(", ", has), Hud.Kind.Relay);
        }
        else Hud.Post(why == NoRelay ? "Orbital Relay lost: antenna gone or renamed" : $"Orbital Relay lost: {why}", Hud.Kind.RelayLost);
    }

    /// <summary>A working relay of the player's: where it is, how far it reaches, its ship.</summary>
    sealed class Relay
    {
        public Entity Block, Grid;
        public Vector3D At;
        public float Range;
        public string Ship;
        public int From = -1;   // (the relay it was reached through: -1, the player is in its range)
        public int Hops;
    }

    static bool Look(Session server, out string why)
    {
        why = NoRelay;
        ReachedShips.Clear();
        ReachedCover.Clear();
        if (!World.HasPlayer) { why = "no player yet"; return false; }
        var pos = World.PlayerPos;
        IdentityId? me = null;
        try { me = server.TryGet<IPlayerIdentityProvider>()?.LocalIdentity; } catch { }
        int closest = 0;   // how near a relay came to counting: the reason given is the nearest miss
        var relays = new List<Relay>();
        foreach (var e in server.GetEntitiesOfType<AntennaComponent>())
        {
            try
            {
                var cube = e.TryGet<CubeBlockComponent>();
                if (cube == null) continue;
                if (GridNpc.IsEditorGrid(cube.Grid?.Entity)) continue;   // (GK's copy on the editor's stage)
                var fb = Find<FunctionalBlockComponent>(e);
                var name = fb?.DisplayName.RawText?.Trim() ?? "";
                if (!name.StartsWith(Name, StringComparison.OrdinalIgnoreCase)) continue;
                var owner = Find<OwnershipComponent>(e)?.Owner;
                if (me.HasValue && owner.HasValue && !owner.Value.Equals(me.Value))
                {
                    if (closest < 1) { closest = 1; why = "it isn't yours"; }
                    continue;
                }
                if (!Working(e))
                {
                    if (closest < 2) { closest = 2; why = "off, unpowered or damaged"; }
                    continue;
                }
                // (the antenna's own range, as the game uses it for its markers and connections)
                float range = Find<AntennaComponent>(e)?.Definition?.MaxBroadcastRange ?? 0f;
                var grid = cube.Grid?.Entity;
                relays.Add(new Relay { Block = e, Grid = grid, At = e.Data.GetWorldTransform().Position, Range = range,
                                       Ship = grid?.TryGet<CubeGridComponent>()?.DisplayName.ToString() ?? "its grid" });
            }
            catch { }
        }
        // the relays the player is in range of, then every relay linked to one already reached (either one's range reaching
        // the other), nearest hops first
        var queue = new Queue<int>();
        double nearestMiss = double.MaxValue;
        for (int i = 0; i < relays.Count; i++)
        {
            double d = (relays[i].At - pos).Length();
            if (d <= relays[i].Range) { relays[i].From = i; relays[i].Hops = 0; queue.Enqueue(i); }
            else if (d - relays[i].Range < nearestMiss)
            {
                nearestMiss = d - relays[i].Range;
                if (closest <= 3) { closest = 3; why = $"{d / 1000:0.0} km away (range {relays[i].Range / 1000:0.#} km)"; }
            }
        }
        if (queue.Count == 0) return false;
        var reached = new List<int>();
        while (queue.Count > 0)
        {
            int i = queue.Dequeue();
            reached.Add(i);
            for (int j = 0; j < relays.Count; j++)
            {
                if (relays[j].From >= 0) continue;
                double d = (relays[j].At - relays[i].At).Length();
                if (d <= Math.Max(relays[i].Range, relays[j].Range)) { relays[j].From = i; relays[j].Hops = relays[i].Hops + 1; queue.Enqueue(j); }
            }
        }
        // the ships reached (a ship once, through its nearest relay): what each has
        Relay salvo = null, teleport = null;
        List<Entity>[] salvoGroups = null;
        int salvoCount = -1;
        var teleporters = new List<Entity>();
        var allTps = new List<TeleporterPick>();   // (every ship's: the Teleport Pad lists them all)
        var pads = new List<(Entity, Entity)>();
        var padNotes = new List<(string Short, string Long)>();
        var seen = new HashSet<Entity>();
        foreach (var r in reached.Select(i => relays[i]))
        {
            if (r.Grid == null || !seen.Add(r.Grid)) continue;
            var groups = SalvoGroupsOf(r.Grid);
            int count = groups.SelectMany(g => g).Distinct().Count();
            if (salvo == null || count > salvoCount) { salvo = r; salvoGroups = groups; salvoCount = count; }
            var tps = new List<Entity>();
            foreach (var b in r.Grid.TryGet<HierarchyComponent>()?.Children ?? Enumerable.Empty<Entity>())
            {
                try
                {
                    if (Teleporter.IsTeleporter(b) && Working(b))
                    {
                        tps.Add(b);
                        var nm = Find<FunctionalBlockComponent>(b)?.DisplayName.ToString();
                        allTps.Add(new TeleporterPick(b, string.IsNullOrWhiteSpace(nm) ? "Teleporter" : nm.Trim(), r.Ship,
                                                      (b.Data.GetWorldTransform().Position - pos).Length()));
                    }
                    else if (TurretWarp.IsPad(b))
                    {
                        var off = WhyNotWorking(b);
                        var turret = off == null ? TurretWarp.TurretOn(b) : null;
                        if (turret != null) pads.Add((b, turret));
                        else if (off != null) padNotes.Add(($"Turret Teleporter {off}", $"a Turret Teleporter on '{r.Ship}' is {off}"));
                        else padNotes.Add(("No turret on the Turret Teleporter",
                                           $"a Turret Teleporter on '{r.Ship}' has no turret on it (what stands on it: {TurretWarp.WhatIsOn(b)})"));
                    }
                }
                catch { }
            }
            if (tps.Count > 0 && teleport == null) { teleport = r; teleporters = tps; }   // (reached nearest hops first: the nearest)
        }
        ReachedShips.UnionWith(seen);
        ReachedCover.AddRange(reached.Select(i => (relays[i].At, relays[i].Range)));
        var path = new List<string>();
        for (var r = salvo; r != null && r.Hops > 0; r = relays[r.From]) path.Add(relays[r.From].Ship);
        var seed = salvo;
        while (seed.Hops > 0) seed = relays[seed.From];
        double toPlayer = (salvo.At - pos).Length();
        why = salvo.Hops == 0 ? $"{toPlayer / 1000:0.0} km from it, its range {salvo.Range / 1000:0.#} km"
                              : $"through {salvo.Hops} other relay(s), its ship {toPlayer / 1000:0.0} km away";
        Grid = salvo.Grid;
        for (int i = 0; i < GroupCount; i++)
        {
            Groups[i].Clear();
            Groups[i].AddRange(salvoGroups[i]);
            System.Threading.Volatile.Write(ref _counts[i], salvoGroups[i].Count);
        }
        _turrets = salvoCount;
        // (a salvo's reach: its ship's own relay's range; through a chain, as far as the relay the player is at reaches from it)
        _rangeM = salvo.Hops == 0 ? salvo.Range : (float)((salvo.At - seed.At).Length() + seed.Range);
        _ship = salvo.Ship;
        _shipKm = toPlayer / 1000;
        _hops = salvo.Hops;
        _via = string.Join(", ", path.Select(s => $"'{s}'"));
        // every Teleporter the network reaches, nearest first: the beacon's teleport takes the nearest, the pad's the one
        // picked
        allTps.Sort((a, c) => a.Distance.CompareTo(c.Distance));
        TeleporterBlocks.Clear();
        TeleporterBlocks.AddRange(allTps.Select(t => t.Block));
        TeleporterPicks = allTps.ToArray();
        _teleporters = allTps.Count;
        TurretPadBlocks.Clear();
        TurretPadBlocks.AddRange(pads);
        _turretPads = pads.Count;
        // its Turret Teleporters that aren't ready, and why (logged when that changes; the first for the HUD)
        _padProblem = pads.Count == 0 && padNotes.Count > 0 ? padNotes[0].Short : null;
        var padText = padNotes.Count == 0 ? null : string.Join("; ", padNotes.Select(n => n.Long));
        if (padText != _loggedPads)
        {
            _loggedPads = padText;
            if (padText != null) ModLog.Write($"orbital relay: {padText}");
        }
        return true;
    }

    /// <summary>A ship's turrets in its block groups named Salvo Group 1-3 (and their subgroups), by group.</summary>
    static List<Entity>[] SalvoGroupsOf(Entity grid)
    {
        var groups = Enumerable.Range(0, GroupCount).Select(_ => new List<Entity>()).ToArray();
        var roots = grid?.TryGet<CubeGridGroupsComponent>()?.RootGroups;
        if (roots != null)
            foreach (GridGroup g in roots) AddGroup(groups, g, 0);
        return groups;
    }

    static void AddGroup(List<Entity>[] into, GridGroup g, int depth)
    {
        if (g == null || depth > 8) return;
        int n = SalvoNumber(g.DisplayName.ToString());
        if (n > 0) AddTurrets(into[n - 1], g, 0);
        foreach (GridGroup sub in SubGroupsOf(g)) AddGroup(into, sub, depth + 1);
    }

    static void AddTurrets(List<Entity> into, GridGroup g, int depth)
    {
        if (depth > 8) return;
        foreach (Entity b in g.Blocks)
            if (b != null && Find<AutoTargetingComponent>(b) != null && Find<ProjectileWeaponComponent>(b) != null && !into.Contains(b))
                into.Add(b);
        foreach (GridGroup sub in SubGroupsOf(g)) AddTurrets(into, sub, depth + 1);
    }

    static IEnumerable<GridGroup> SubGroupsOf(GridGroup g)
    {
        if (g.SubGroups is System.Collections.IEnumerable list)
            foreach (object o in list)
                if (o is GridGroup sg) yield return sg;
    }

    /// <summary>1, 2 or 3 for a group named "Salvo Group 1" ... (spaces and case aside, anything after the number
    /// allowed: "Salvo Group 2 (rails)"); 0 for any other.</summary>
    public static int SalvoNumber(string name)
    {
        string s = string.Join(" ", (name ?? "").ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries));
        const string head = "salvo group";
        if (!s.StartsWith(head)) return 0;
        string rest = s[head.Length..].TrimStart(' ', '#');
        if (rest.Length == 0 || rest[0] < '1' || rest[0] > '0' + GroupCount) return 0;
        if (rest.Length > 1 && char.IsDigit(rest[1])) return 0;
        return rest[0] - '0';
    }

    /// <summary>Why a block isn't working (not finished or damaged, switched off, unpowered), or null: it is.</summary>
    internal static string WhyNotWorking(Entity e)
    {
        var fb = Find<FunctionalBlockComponent>(e);
        var pb = Find<PowerableBlockComponent>(e);
        if (fb != null && !fb.Functional) return "not finished or damaged";
        if (pb != null && !pb.Enabled) return "switched off";
        if (pb != null && !pb.Supplied) return "unpowered";
        if (e.Data.Has<DisabledTag>()) return "not working";
        return null;
    }

    /// <summary>A block that is switched on, powered and not wrecked.</summary>
    internal static bool Working(Entity e)
    {
        var fb = Find<FunctionalBlockComponent>(e);
        var pb = Find<PowerableBlockComponent>(e);
        return !e.Data.Has<DisabledTag>() && (fb == null || fb.Functional) && (pb == null || (pb.Enabled && pb.Supplied));
    }

    internal static T Find<T>(Entity e) where T : Component
    {
        if (e == null || e.Components.IsDefault) return null;
        foreach (var c in e.Components) if (c is T t) return t;
        return null;
    }
}
