using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using HarmonyLib;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Production.ItemConverters;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.GridGraphs;
using Keen.Game2.Simulation.WorldObjects.Shared.Visuals.Lights;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.GameSystems.Gravity;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Game.GameSystems.Queries;
using Keen.VRage.DCS.Components;
using Keen.VRage.Physics.Data;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Localization;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Memory;
using Keen.VRage.Library.Utils;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Queries;
using Keen.VRage.Physics.Colliders;
using Keen.VRage.DCS.Accessors;
using GridRobotics.Core;
using GridRobotics.Sheets;

namespace GridRobotics.Game;

/// <summary>
/// Grid Warp, renamed from Ship Warp: the block is the Grid Warper, its beacons Grid Warp Beacon N (their ids unchanged, so
/// worlds keep them; a block still named "Ship Warper N" keeps its number and takes the new name). On a powered-on grid
/// mech the mech stands up where the beacon lies (WarpMech, GridNpc.WarpBody). Ship Warp. Every Ship Warper block in the
/// world (tools/shipwarper: a 0.5 m block, the game's Interior Light underneath) is numbered: one named "Ship Warper N" (1
/// to Max) keeps its number; any other gets the lowest number free and that name. The Gearforge lists the Ship Warp N
/// beacon (OrbitalItems: orbitals sheet rows ship_warp_N, their group the number) only while Ship Warper N exists: the
/// beacons' recipe list (its ItemRecipesDefinition, read by the game each time) is set to the recipes in use, and set back
/// whole when the world closes. Its beacon thrown and come to rest, the grid Ship Warper N is on and every grid joined to
/// it (rotors, hinges, connectors: the game's own grid graphs) warp in above the beacon: turned so the Ship Warper's top
/// faces up (the gravity's up there), its lowest block a few metres over the highest ground or grid found under it. Like
/// the other calls it goes through the Orbital Relays: the ship must be one a chain of the player's relays reaches, or
/// anywhere inside the broadcast range of a relay in that chain (OrbitalRelay.Covers), with no relay of its own; and the
/// Ship Warper must be working. The Grid Warp Remote: the beacons are no longer made (the content lists none; ones held
/// still work), the remote (WarpRemote.cs) picks from Picks, the player's grids with a Grid Warper, and warps one where its
/// holder looks (WarpGrid).
/// </summary>
public static class ShipWarp
{
    /// <summary>The Ship Warper's block (tools/shipwarper/make_ship_warper.py: stable_id("ship-warper:Powerable")).</summary>
    internal static readonly Guid Block = new("f2911cc5-c659-2917-76da-0d2ad6351868");
    public const int Max = 20;
    const string Prefix = "Grid Warper";
    const float Clearance = 3f;     // m between the ship's lowest block and the ground under it
    const float BlockMargin = 1.5f; // m a block reaches past its middle (the ship's extent is its blocks' middles)
    static readonly Regex Named = new(@"^\s*(?:grid|ship)\s*warper\s*#?\s*(\d{1,2})\s*$", RegexOptions.IgnoreCase);   // (its old name too)

    // (server thread) the Ship Warpers by number; which exist and which are on a ship the relays reach (bit n: number n)
    static readonly Dictionary<int, Entity> Warpers = new();
    static volatile int _exists, _reached;
    static int _tick, _loggedFor = -1;
    static string _picksLogged;
    static readonly ConcurrentQueue<(OrbitalsRow S, Vector3D At)> Requests = new();

    /// <summary>A grid the Grid Warp Remote can pick: one of the player's with a Grid Warper on it.</summary>
    internal sealed class Pick
    {
        public Entity Warper, Grid;
        public string Name;   // (its grid's)
        public string Why;    // why it can't be warped now (short, as a HUD line quotes it), or null: it can
    }

    /// <summary>The player's grids with a Grid Warper, by name (built on the server every second; read on the client).</summary>
    internal static volatile Pick[] Picks = Array.Empty<Pick>();

    public static bool Exists(int n) => n >= 1 && n <= Max && (_exists & (1 << n)) != 0;
    public static bool Reached(int n) => n >= 1 && n <= Max && (_reached & (1 << n)) != 0;
    internal static bool IsWarper(Entity b) => b?.TryGet<CubeBlockComponent>()?.Definition?.Guid == Block;

    /// <summary>Why Ship Warp n can't be called now, or null.</summary>
    public static string WhyNot(int n)
    {
        if (!Exists(n)) return $"No Grid Warper {n} in the world";
        if (OrbitalRelay.Required && !Reached(n)) return $"Grid Warper {n}'s grid is out of your relays' range";
        return null;
    }

    /// <summary>Client: its beacon came to rest; the server warps the ship in.</summary>
    public static void Request(OrbitalsRow s, Vector3D at)
    {
        Requests.Enqueue((s, at));
        ModLog.Write($"grid warp called: {s.Name} at {at}");
    }

    // ================= numbering, which exist, the Gearforge's list (server, every second) =================
    public static void ServerTick(Session server)
    {
        if (++_tick % 60 != 0) return;
        var found = new List<(Entity E, FunctionalBlockComponent F, int N)>();
        foreach (var e in server.GetEntitiesOfType<LightComponent>())
        {
            try
            {
                if (!IsWarper(e)) continue;
                if (GridNpc.IsEditorGrid(e.TryGet<CubeBlockComponent>()?.Grid?.Entity)) continue;   // (GK's copy on the editor's stage)
                var fb = e.TryGet<FunctionalBlockComponent>();
                var m = Named.Match(fb?.DisplayName.RawText ?? "");
                found.Add((e, fb, m.Success ? int.Parse(m.Groups[1].Value) : 0));
            }
            catch { }
        }
        // (a number kept by the first Ship Warper named with it; the others the lowest numbers free)
        var taken = new Dictionary<int, Entity>();
        var unnumbered = new List<(Entity E, FunctionalBlockComponent F)>();
        foreach (var w in found)
        {
            if (w.N >= 1 && w.N <= Max && !taken.ContainsKey(w.N))
            {
                taken[w.N] = w.E;
                // (one still named Ship Warper N: Grid Warper N now, its number kept)
                try { if (w.F != null && !w.F.DisplayName.RawText.TrimStart().StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) w.F.DisplayName = new LocalizableText($"{Prefix} {w.N}"); }
                catch { }
            }
            else unnumbered.Add((w.E, w.F));
        }
        foreach (var (e, fb) in unnumbered)
        {
            int n = Enumerable.Range(1, Max).FirstOrDefault(k => !taken.ContainsKey(k));
            try
            {
                if (n == 0)
                {
                    if (fb != null && !fb.DisplayName.RawText.Contains("none free")) fb.DisplayName = new LocalizableText($"{Prefix} (none free: {Max} in use)");
                    continue;
                }
                taken[n] = e;
                if (fb != null) fb.DisplayName = new LocalizableText($"{Prefix} {n}");
                ModLog.Write($"grid warp: a Grid Warper numbered {n}");
            }
            catch (Exception ex) { ModLog.Error("grid warp: numbering", ex); }
        }
        Warpers.Clear();
        int exists = 0, reached = 0;
        foreach (var (n, e) in taken)
        {
            Warpers[n] = e;
            exists |= 1 << n;
            try
            {
                if (OrbitalRelay.Working(e) && (!OrbitalRelay.Required || OrbitalRelay.Covers(e.Data.GetWorldTransform().Position)
                                                || Assembly(e.TryGet<CubeBlockComponent>()?.Grid?.Entity).Any(OrbitalRelay.ReachedShips.Contains)))
                    reached |= 1 << n;
            }
            catch { }
        }
        _exists = exists;
        _reached = reached;
        if (exists != _loggedFor)
        {
            _loggedFor = exists;
            ModLog.Write($"grid warp: Grid Warper(s) {(exists == 0 ? "none" : string.Join(", ", Enumerable.Range(1, Max).Where(k => (exists & (1 << k)) != 0)))}");
        }

        // the remote's list: the grids the player's Grid Warpers are on (any number of them, numbered or not), each once
        // (through a working Grid Warper when it has more than one), by name
        IdentityId? me = null;
        try { me = server.TryGet<IPlayerIdentityProvider>()?.LocalIdentity; } catch { }
        var picks = new Dictionary<Entity, Pick>();
        foreach (var w in found)
        {
            try
            {
                var owner = OrbitalRelay.Find<OwnershipComponent>(w.E)?.Owner;
                if (me.HasValue && owner.HasValue && !owner.Value.Equals(me.Value)) continue;   // (another player's)
                var grid = w.E.TryGet<CubeBlockComponent>()?.Grid?.Entity;
                if (grid == null) continue;
                var why = WhyNotWarp(w.E, grid);
                if (picks.TryGetValue(grid, out var had) && (had.Why == null || why != null)) continue;
                picks[grid] = new Pick { Warper = w.E, Grid = grid, Why = why,
                                         Name = grid.TryGet<CubeGridComponent>()?.DisplayName.ToString() is { Length: > 0 } n ? n : "a grid" };
            }
            catch { }
        }
        var list = picks.Values.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        Picks = list;
        var said = string.Join("; ", list.Select(p => $"'{p.Name}' {p.Why ?? "ready"}"));
        if (said != _picksLogged)
        {
            _picksLogged = said;
            ModLog.Write($"grid warp: the remote's list: {(list.Length == 0 ? "no grids of the player's with a Grid Warper" : said)}");
        }
    }

    /// <summary>Why the grid a Grid Warper is on can't be warped now (short: a HUD line quotes it after the grid's name), or
    /// null: its Grid Warper works and the player's relays reach it (or none are needed).</summary>
    internal static string WhyNotWarp(Entity warper, Entity grid)
    {
        if (OrbitalRelay.WhyNotWorking(warper) is string off) return off == "not finished or damaged" ? "warper damaged" : $"warper {off}";
        if (OrbitalRelay.Required && !OrbitalRelay.Covers(warper.Data.GetWorldTransform().Position) &&
            !Assembly(grid).Any(OrbitalRelay.ReachedShips.Contains))
            return "out of relay range";
        if (GridNpc.IsAssembling(grid)) return "reassembling";
        return null;
    }

    // ================= the warp (server, in the session's update: where the game lets grids be moved) =================
    public static void ServerUpdate(Session server)
    {
        if (Pending.Count > 0) try { PortalTick(server); } catch (Exception e) { ModLog.Error("grid warp: its portals", e); }
        while (Requests.TryDequeue(out var r))
        {
            try { Warp(server, r.S, r.At); }
            catch (Exception e) { ModLog.Error("grid warp", e); Hud.Post($"{r.S.Name}: the warp failed", Hud.Kind.Error); }
        }
    }

    static void Warp(Session server, OrbitalsRow s, Vector3D beacon)
    {
        int n = s.Group;
        var why = WhyNot(n);
        if (why == null && (!Warpers.TryGetValue(n, out var w) || w.Scene == null)) why = $"No Grid Warper {n} in the world";
        if (why != null) { Hud.Post($"{s.Name}: {why}", Hud.Kind.Warning); ModLog.Write($"grid warp: {s.Name} refused: {why}"); return; }
        var warper = Warpers[n];
        if (OrbitalRelay.WhyNotWorking(warper) is string off) { Hud.Post($"{s.Name}: Grid Warper {n} is {off}", Hud.Kind.Warning); return; }
        WarpGrid(server, warper, s.Name, beacon);
    }

    /// <summary>
    /// The grid a Grid Warper is on, and every grid joined to it (connected, locked on) with the mechs riding on it, warped
    /// in above `beacon` (a thrown beacon's place, or where the Grid Warp Remote's holder looked); a powered-on grid mech
    /// stood there. `label` names the call on the HUD. It goes as one: a portal opens over it and it rises into it on the
    /// physics (its collision kept), is moved across once with what is on it, and comes slowly down out of a portal over
    /// its place there (PortalTick). False: it didn't go (the HUD says why).
    /// </summary>
    internal static bool WarpGrid(Session server, Entity warper, string label, Vector3D beacon)
    {
        var grid = warper.TryGet<CubeBlockComponent>()?.Grid?.Entity;
        if (grid == null) return false;
        // on a grid mech: flying together after being switched back on, not yet; powered on, the whole mech stands up at the
        // beacon (its NPC with its body: not its grids alone, which it would pull back to itself)
        if (GridNpc.IsAssembling(grid)) { Hud.Post($"{label}: its mech is reassembling", Hud.Kind.Warning); return false; }
        if (GridNpc.LiveBodyNpc(grid) is Entity npc) return WarpMech(server, label, npc, beacon);
        var grids = Assembly(grid).ToList();
        // (the mechs riding on it go with it, holding on by their own ride: GridNpc's RideTrack. Never driven by the warp)
        var riders = GridNpc.RidersOf(grids.ToHashSet());
        grids.RemoveAll(riders.Contains);
        if (grids.Count == 0) return false;
        if (Pending.Any(w => w.Grids.Any(grids.Contains) || w.Riders.Any(grids.Contains))) { Hud.Post($"{label}: it is warping already", Hud.Kind.Warning); return false; }
        var shipName = grid.TryGet<CubeGridComponent>()?.DisplayName.ToString() ?? "its ship";
        var all = grids.Concat(riders).ToList();
        var stand = all.ToDictionary(g => g, g => g.Data.GetWorldTransform());
        var pw = new PortalWarp { Warper = warper, Main = grids.Contains(grid) ? grid : grids[0], Label = label, Ship = shipName, Beacon = beacon,
                                  Start = Clock.Elapsed.TotalSeconds, Grids = grids, Riders = riders, Stand = stand };
        // (a station, or a grid the game keeps off the physics: nothing moves it but the jump, made once its portal is open)
        pw.Static = grids.Any(g => !g.Data.Has<DynamicTag>() || !g.Data.Has<IsSimulated>());
        var upIn = UpAt(server, stand[pw.Main].Position);
        var ext = Extent(all, g => stand[g], upIn);
        pw.UpIn = upIn; pw.SideIn = ext.Side; pw.RIn = ext.R;
        pw.DIn = pw.Static ? 0f : ext.Half + PortalGap;
        pw.DiscIn = ext.Middle + (Vector3D)(upIn * (ext.Half + PortalGap));
        pw.Accel = SafeAccel(server, stand[pw.Main].Position);
        pw.TIn = pw.Static ? 0f : EaseTime(pw.DIn, Math.Clamp(2.5f + pw.DIn * 0.12f, 3f, 9f), pw.Accel);
        pw.Token = LoadGround(server, beacon, ext.Span);
        if (!pw.Static) LetGo(pw);
        Pending.Add(pw);
        // (the player's mechs and robots standing on it hold on by a foot till the warp is over: GridNpcDeck.cs)
        GridNpc.HoldForWarp(grids);
        ModLog.Write($"grid warp: {label}: '{shipName}' ({grids.Count} grid(s){(riders.Count > 0 ? $", {riders.Count} grid(s) of mechs riding on it" : "")}, {ext.Span:0} m across) " +
                     $"is drawn up into a portal over it as one ({(pw.Static ? "a station: moved once its portal is open" : $"{pw.DIn:0.0} m up over {pw.TIn:0.0} s, on the physics")}; " +
                     $"radius {pw.RIn:0} m; {pw.Gears.Count} landing gear(s) let go or kept from locking meanwhile)");
        Hud.Post($"{label}: '{Hud.Name(shipName, 18)}' warping", Hud.Kind.Info);
        return true;
    }

    // ---- the portal warp of a grid (not a mech's body: GridNpcPortal.cs) ----
    const double PortalOpenIn = 1.2, RiseFrom = 0.4, PortalOpenOut = 1.0, PortalShutIn = 0.8, PortalShutOut = 1.2, RestHold = 0.3;
    const double GroundWait = 10.0;   // s at most it waits in the portal for its place there (the ground loaded); then back down
    const double PlaceEvery = 0.5;    // s between looks for its place there
    const float PortalGap = 1.5f;     // m between its top and the portal over it as it starts
    const float PullRate = 4f, MaxFix = 6f, TurnRate = 3f, MaxTurn = 0.6f;   // its drive on the physics: 1/s, m/s, 1/s, rad/s
    const float AboardMargin = 2.5f;  // m round its grids' boxes: what is in there goes with it
    sealed class PortalWarp
    {
        public Entity Warper, Main; public List<Entity> Grids, Riders; public string Label, Ship; public Vector3D Beacon;
        public Dictionary<Entity, WorldTransform> Stand;   // where each grid (the riders' too) stood as it began
        public bool Static;                                 // nothing moves it but the jump
        public Vector3 UpIn, SideIn; public Vector3D DiscIn; public float RIn, DIn, TIn;       // the portal over it; how far, how long it rises
        public Vector3 UpOut, SideOut; public Vector3D DiscOut; public float ROut, DOut, TOut; // the portal over its place there; how far, how long it comes down
        public Dictionary<Entity, WorldTransform> Land;     // each grid's place there, at rest (null: not found yet)
        public Func<WorldTransform, WorldTransform> LandOf; // a place where it stands now taken there
        public double Start, PlaceTry = -100, OpenOutAt = -1, JumpAt = -1, RestAt = -1;
        public float Accel;                                 // m/s^2 at most it speeds up or slows (well under gravity: what is on it stays on it)
        public bool Jumped, Back; public string Waiting, PlaceNote;
        public readonly List<(MagneticBlockComponent Gear, bool AutoLock)> Gears = new();
        public DEntity? Token;
        public readonly object OutKey = new(), InKey = new();
        public BoundingBoxI[] Box;
    }
    static readonly List<PortalWarp> Pending = new();

    /// <summary>Server: is this grid being warped (rising, in the portal, coming down)?</summary>
    internal static bool Warping(Entity grid) => grid != null && Pending.Exists(w => w.Grids.Contains(grid) || w.Riders.Contains(grid));
    static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();

    /// <summary>A portal as the client draws it (WarpPortalFx), with the auras of the grids going through it.</summary>
    internal sealed class PortalView
    {
        public bool Show, Suck, Done; public Vector3D At; public Vector3 N, Up; public float R, Open;
        public Vector3D[] Points; public float[] Aura, Size; public BoundingBoxI[] Box; public WorldTransform[] Wt;
    }
    internal static readonly ConcurrentDictionary<object, PortalView> Portals = new();

    static float Ease(double u) { float x = (float)Math.Clamp(u, 0, 1); return x * x * (3f - 2f * x); }

    /// <summary>
    /// The ground's collision where a ship comes out, built now. The game builds the ground's (and asteroids') colliders
    /// only near things, so far off the rays down found nothing there and a cliff in that unbuilt patch didn't count: the
    /// ship came out in it. As the game's own free-space search does
    /// (UnobstructedSpaceSearchSessionComponent.TryProbeLargeScaleFreeSpace), a bare entity with a box (DynamicTag +
    /// BoundingBoxData) is put there to have it loaded, and closed once the ship is through.
    /// </summary>
    static DEntity? LoadGround(Session server, Vector3D at, float span)
    {
        try
        {
            float h = span * 0.5f + 60f;
            return server.Scene.AddEntity(default(DynamicTag), new BoundingBoxData { BoundingBox = new BoundingBox(new Vector3(-h), new Vector3(h)) }, new WorldTransform(at));
        }
        catch (Exception e) { ModLog.Error("grid warp: loading the ground where it comes out", e); return null; }
    }

    static void DropToken(Session server, PortalWarp pw)
    {
        if (pw.Token is not DEntity t) return;
        pw.Token = null;
        try { server.MarkEntityForClose(t); } catch (Exception e) { ModLog.Error("grid warp: closing its ground loader", e); }
    }

    /// <summary>Its landing gears locked to something not going with it (the ground, a grid left behind) let go, and none
    /// of them locks on by itself while it goes (their Auto Lock back as it was once it is out).</summary>
    static void LetGo(PortalWarp pw)
    {
        var mine = new HashSet<Entity>(pw.Grids.Concat(pw.Riders));
        foreach (var g in pw.Grids)
            foreach (var b in g.TryGet<HierarchyComponent>()?.Children ?? Enumerable.Empty<Entity>())
            {
                if (b == null || b.Components.IsDefault) continue;
                MagneticBlockComponent mag = null;
                foreach (var c in b.Components) if (c is MagneticBlockComponent m) { mag = m; break; }
                if (mag == null) continue;
                try
                {
                    bool locked = mag.IsLocked, auto = mag.AutoLock;
                    var on = locked ? mag.LockedEntity : null;
                    var top = on == null ? null : on.TryGet<CubeGridComponent>() != null ? on : on.TryGet<CubeBlockComponent>()?.Grid?.Entity;
                    bool outside = locked && (top == null || !mine.Contains(top));
                    if (!outside && !auto) continue;
                    pw.Gears.Add((mag, auto));
                    if (auto) mag.AutoLock = false;   // (first: never let go and locked again in one step)
                    if (outside) mag.RequestUnlock();
                }
                catch (Exception e) { ModLog.Error("grid warp: a landing gear letting go", e); }
            }
    }

    static void GearsBack(PortalWarp pw)
    {
        foreach (var (mag, auto) in pw.Gears)
            if (auto) try { mag.AutoLock = true; } catch { }
        pw.Gears.Clear();
    }

    /// <summary>Each server update: the grids going through a portal, each warp's step; done ones dropped.</summary>
    static void PortalTick(Session server)
    {
        double now = Clock.Elapsed.TotalSeconds;
        for (int k = Pending.Count - 1; k >= 0; k--)
        {
            var pw = Pending[k];
            bool done;
            try { done = Step(server, pw, now); }
            catch (Exception e) { ModLog.Error("grid warp: a grid through its portal", e); done = true; }
            if (!done) continue;
            Pending.RemoveAt(k);
            DropToken(server, pw);
            GearsBack(pw);
            Portals[pw.OutKey] = new PortalView { Done = true }; Portals[pw.InKey] = new PortalView { Done = true };
        }
    }

    static float Sq(float x) => x * x;
    static WorldTransform Shift(WorldTransform w, Vector3 d) => new(w.Position + (Vector3D)d, w.Orientation);
    static float TimeOut(float d, float accel) => EaseTime(d, Math.Clamp(4f + d * 0.25f, 5f, 14f), accel);

    /// <summary>
    /// Its rise and its way down both start and end at rest, eased (it rose faster and faster and was sent down at once at
    /// the jump; people and robots on it kept going up at 7 m/s, into the decks over them). Never sped up or slowed more
    /// than `accel`: what stands on it stays on it.
    /// </summary>
    static float EaseTime(float d, float wanted, float accel) => MathF.Max(wanted, MathF.Sqrt(6f * MathF.Max(d, 0f) / MathF.Max(accel, 0.1f)));
    static float Smooth(float u) => u * u * (3f - 2f * u);
    static float SmoothRate(float u) => 6f * u * (1f - u);

    /// <summary>The most it may speed up or slow: 40 % of the gravity where it is (at least 0.5 m/s^2), 1.5 m/s^2 in space.</summary>
    static float SafeAccel(Session server, Vector3D pos)
    {
        float g = 0f;
        try { g = server.TryGet<IGravitySystem>()?.GetGravityAtPoint(default, pos).GravitySum.Length() ?? 0f; } catch { }
        return g > 0.05f ? MathF.Max(0.4f * g, 0.5f) : 1.5f;
    }

    /// <summary>
    /// A warp's step; true once it is done. Up to its jump it rises into the portal over it (sped up as it goes: drawn in),
    /// its place there looked for meanwhile (the ground there loading); once its middle is in the portal's face and that
    /// place is found it jumps there (Jump) and comes slowly down out of a portal over it (slowed as it comes: let out),
    /// then is let go. No place in GroundWait: it comes back down where it was.
    /// </summary>
    static bool Step(Session server, PortalWarp pw, double now)
    {
        double t = now - pw.Start;
        if (!pw.Grids.Any(g => g.Scene != null)) { ModLog.Write($"grid warp: {pw.Label}: '{pw.Ship}' was gone before it was through"); return true; }
        if (!pw.Jumped && !pw.Back)
        {
            if (pw.Land == null && now - pw.PlaceTry >= PlaceEvery)
            {
                pw.PlaceTry = now;
                string why = pw.Warper.Scene == null ? "its Grid Warper is gone" : FindPlace(server, pw);
                if (why != null && pw.Waiting != why) { pw.Waiting = why; ModLog.Write($"grid warp: {pw.Label}: '{pw.Ship}' waits: {why}"); }
            }
            double riseEnd = RiseFrom + pw.TIn, jumpAt = Math.Max(riseEnd, PortalOpenIn);
            if (!pw.Static)
            {
                float u = Math.Clamp((float)((t - RiseFrom) / pw.TIn), 0f, 1f);
                float v = pw.DIn * SmoothRate(u) / pw.TIn;
                float s = pw.DIn * Smooth(u);
                Drive(pw, g => Shift(pw.Stand[g], pw.UpIn * s), pw.UpIn * v);
            }
            if (pw.Land != null && pw.OpenOutAt < 0 && t >= jumpAt - PortalOpenOut) pw.OpenOutAt = now;
            if (t >= jumpAt)
            {
                if (pw.Land != null && pw.OpenOutAt >= 0 && now - pw.OpenOutAt >= PortalOpenOut * 0.8) Jump(server, pw, now);
                else if (t >= jumpAt + GroundWait || pw.Warper.Scene == null)
                {
                    // (no place there: back down out of the portal it went into, where it stood)
                    string why = pw.Waiting ?? "its Grid Warper is gone";
                    pw.Back = true; pw.JumpAt = now; pw.OpenOutAt = -1;
                    pw.Land = pw.Stand; pw.UpOut = pw.UpIn; pw.SideOut = pw.SideIn; pw.DiscOut = pw.DiscIn; pw.ROut = pw.RIn; pw.DOut = pw.DIn;
                    pw.TOut = pw.Static ? 0.1f : TimeOut(pw.DOut, pw.Accel);
                    ModLog.Write($"grid warp: {pw.Label}: '{pw.Ship}' not warped: {why} after {GroundWait:0} s: it comes back down where it was");
                    Hud.Post($"{pw.Label}: '{Hud.Name(pw.Ship, 18)}' not warped: {why}", Hud.Kind.Warning);
                }
            }
        }
        else
        {
            float u = pw.Static ? 1f : Math.Clamp((float)((now - pw.JumpAt) / pw.TOut), 0f, 1f);
            if (pw.RestAt < 0 && u >= 1f) pw.RestAt = now;
            if (!pw.Static && (pw.RestAt < 0 || now - pw.RestAt < RestHold))
            {
                float s = pw.DOut * (1f - Smooth(u)), v = -pw.DOut * SmoothRate(u) / pw.TOut;
                Drive(pw, g => Shift(pw.Land[g], pw.UpOut * s), pw.UpOut * v);
            }
        }
        Show(pw, now, t);
        if (pw.RestAt < 0 || now - pw.RestAt < Math.Max(RestHold, PortalShutOut)) return false;
        ModLog.Write($"grid warp: {pw.Label}: '{pw.Ship}' is {(pw.Back ? "back where it was" : "out")} and let go ({now - pw.Start:0.0} s in all)");
        return true;
    }

    /// <summary>
    /// Its grids (not the riding mechs') driven toward where `want` puts each, on the physics: each grid's speed set to the
    /// way's own (`vel`) plus what brings it back to its place, its turn to what holds it as it stood. Its collision stays
    /// (it carries and pushes what it meets), and joined grids share their pushes (the game's shared motion).
    /// </summary>
    static void Drive(PortalWarp pw, Func<Entity, WorldTransform> want, Vector3 vel)
    {
        foreach (var g in pw.Grids)
        {
            if (g.Scene == null) continue;
            var d = g.Data;
            if (!d.TryGet<RigidBodyData>(out var rb)) continue;
            var cur = d.GetWorldTransform();
            var w = want(g);
            var fix = (Vector3)(w.Position - cur.Position) * PullRate;
            float f = fix.Length();
            if (f > MaxFix) fix *= MaxFix / f;
            var turn = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Inverse(cur.Orientation), w.Orientation));
            if (turn.W < 0) turn = Quaternion.Negate(turn);
            float half = MathF.Acos(Math.Clamp(turn.W, -1f, 1f)), sin = MathF.Sin(half);
            var spin = Vector3.Zero;
            if (sin > 1e-5f) spin = new Vector3(turn.X, turn.Y, turn.Z) / sin * MathF.Min(2f * half * TurnRate, MaxTurn);
            rb.LinearVelocity = vel + fix;
            rb.AngularVelocity = spin;
            d.Set(rb);
        }
    }

    /// <summary>
    /// Its place there (the ground there loaded, its boxes clear, raised until they are): null when found (Land, the portal
    /// over it), else why not yet. Measured where it stood (Stand), as it rises meanwhile.
    /// </summary>
    const float MaxRaise = 120f;
    static string FindPlace(Session server, PortalWarp pw)
    {
        var all = pw.Grids.Concat(pw.Riders).Where(g => g.Scene != null).ToList();
        var place = Place(server, pw.Warper, all, pw.Beacon, pw.Stand);
        if (place == null) return "its Grid Warper is gone";
        var p = place.Value;
        if (p.Gravity && p.Hits < p.Rays) return $"the ground there isn't loaded ({p.Rays - p.Hits} of {p.Rays} rays found nothing)";
        var mine = new HashSet<Entity>(all);
        float raise = 0f;
        string blocked = null;
        for (; raise <= MaxRaise; raise += 2f)
        {
            var at = p.At + (Vector3D)(p.Up * raise);
            blocked = Blocked(server, all, mine, g => MoveOf(pw.Stand[g], p, at));
            if (blocked == null) break;
        }
        if (blocked != null) return $"no clear place over the ground there ({blocked} {MaxRaise:0} m up)";
        var to = p.At + (Vector3D)(p.Up * raise);
        pw.LandOf = w => MoveOf(w, p, to);
        pw.Land = all.ToDictionary(g => g, g => MoveOf(pw.Stand[g], p, to));
        var ext = Extent(all, g => pw.Land[g], p.Up);
        pw.UpOut = p.Up; pw.SideOut = ext.Side; pw.ROut = ext.R;
        pw.DOut = pw.Static ? 0f : ext.Half + PortalGap;
        pw.DiscOut = ext.Middle + (Vector3D)(p.Up * (ext.Half + PortalGap));
        pw.TOut = pw.Static ? 0.1f : TimeOut(pw.DOut, MathF.Min(pw.Accel, SafeAccel(server, pw.DiscOut)));
        pw.PlaceNote = $"its lowest block {Clearance + raise:0} m over the highest ground or grid under it ({p.Note}{(raise > 0 ? $"; raised {raise:0} m more to clear what its boxes met" : "")})";
        return null;
    }

    /// <summary>
    /// The one move, made with it at rest at the top of its rise: every grid of it, the mechs and robots on it (whole: GridNpc
    /// .CarryBodiesWith, looked for now, not as it began) and what is aboard, taken from where they are now to the portal
    /// over its place there, as one (the same turn and shift for all), all at rest. Powered-down mechs among them stand up
    /// there when switched back on.
    /// </summary>
    static void Jump(Session server, PortalWarp pw, double now)
    {
        pw.Jumped = true; pw.JumpAt = now;
        var main = pw.Main.Scene != null ? pw.Main : pw.Grids.First(g => g.Scene != null);
        var cur = main.Data.GetWorldTransform();
        var tgt = Shift(pw.Land[main], pw.UpOut * pw.DOut);
        var turn = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Inverse(cur.Orientation), tgt.Orientation));
        WorldTransform Move(WorldTransform w) =>
            new(tgt.Position + (Vector3D)Vector3.Transform((Vector3)(w.Position - cur.Position), turn), Quaternion.Normalize(Quaternion.Concatenate(w.Orientation, turn)));
        var moving = pw.Grids.Where(g => g.Scene != null).ToList();
        // (all gathered before anything moves)
        var (aboard, on) = Aboard(server, moving);
        var sleepers = moving.Concat(aboard).Where(g => GridNpc.SleeperAt(g).HasValue).Select(g => (g, pw.LandOf(GridNpc.SleeperAt(g).Value))).ToList();
        float speed = main.Data.TryGet<RigidBodyData>(out var mrb) ? mrb.LinearVelocity.Length() : 0f;   // (near 0: it came to rest)
        int bodies = GridNpc.CarryBodiesWith(new HashSet<Entity>(moving), on, Move);
        foreach (var e in moving.Concat(aboard))
        {
            var w = Move(e.Data.GetWorldTransform());
            e.Data.Teleport(in w);
            if (e.Data.TryGet<RigidBodyData>(out var rb)) { rb.LinearVelocity = Vector3.Zero; rb.AngularVelocity = Vector3.Zero; e.Data.Set(rb); }
        }
        // a powered-down grid mech among them: where it stands up when switched back on goes with it (on the ground under
        // where that comes, upright there), else it would stand up back where it was powered down
        var mine = new HashSet<Entity>(moving.Concat(aboard));
        foreach (var (g, moved) in sleepers)
        {
            var spot = Footing(server, moved.Position + (Vector3D)(pw.UpOut * 2f), pw.UpOut, mine, 80f, pw.Beacon) ?? moved.Position;
            GridNpc.SetSleeperAt(g, World.Stand(spot, Vector3.Transform(Vector3.Forward, moved.Orientation), pw.UpOut));
        }
        ModLog.Write($"grid warp: {pw.Label}: '{pw.Ship}' ({moving.Count} grid(s), {bodies} mech(s) or robot(s), {aboard.Count} other thing(s) aboard) moved once at rest ({speed:0.0} m/s), {(tgt.Position - cur.Position).Length():0} m, " +
                     $"into the portal over its place; it comes down {pw.DOut:0.0} m out of it over {pw.TOut:0.0} s (at most {pw.Accel:0.0} m/s^2); {pw.PlaceNote}" +
                     $"{(pw.Waiting != null ? $"; it waited {now - pw.Start:0.0} s in all for its place" : "")}");
        Hud.Post($"{pw.Label}: '{Hud.Name(pw.Ship, 18)}' warping in", Hud.Kind.Done);
    }

    /// <summary>What is on it or in it and not joined to it: people standing (seated ones go with their seats; mechs' and
    /// robots' NPCs go with their bodies), loose items, and loose grids (not a mech's or robot's), each with what is joined
    /// to it, whose middle is inside one of its grids' boxes (AboardMargin bigger); and that test, for the bodies. They go
    /// with it.</summary>
    static (List<Entity> List, Func<Vector3D, bool> On) Aboard(Session server, List<Entity> moving)
    {
        var boxes = moving.Select(g => (W: g.Data.GetWorldTransform(), B: CubeGridCoords.GridToLocal(GridBox(g)))).ToList();
        bool On(Vector3D p)
        {
            foreach (var (w, b) in boxes)
            {
                var l = Vector3.Transform((Vector3)(p - w.Position), Quaternion.Inverse(w.Orientation)) - b.Center;
                var h = b.HalfExtents + new Vector3(AboardMargin);
                if (Math.Abs(l.X) <= h.X && Math.Abs(l.Y) <= h.Y && Math.Abs(l.Z) <= h.Z) return true;
            }
            return false;
        }
        bool Loose(Entity e) { var top = e.GetTopLevelParent(); return top == null || top == e; }
        var list = new List<Entity>();
        foreach (var e in server.GetEntitiesOfType<Keen.Game2.Simulation.WorldObjects.Characters.CharacterLifeComponent>().ToList())
            if (e?.Scene != null && Loose(e) && !GridNpc.IsBodyNpc(e) && On(e.Data.GetWorldTransform().Position)) list.Add(e);
        foreach (var e in server.GetEntitiesOfType<Keen.Game2.Simulation.WorldObjects.FloatingObjects.FloatingObjectComponent>().ToList())
            if (e?.Scene != null && Loose(e) && On(e.Data.GetWorldTransform().Position)) list.Add(e);
        var seen = new HashSet<Entity>(moving);
        foreach (var g in server.GetEntitiesOfType<CubeGridComponent>().ToList())
        {
            if (g?.Scene == null || seen.Contains(g)) continue;
            var w = g.Data.GetWorldTransform();
            var c = w.Position + (Vector3D)Vector3.Transform(CubeGridCoords.GridToLocal(GridBox(g)).Center, w.Orientation);
            if (!On(c)) continue;
            var group = Assembly(g).ToList();
            bool ok = group.All(x => !seen.Contains(x) && GridNpc.LiveBodyNpc(x) == null && x.Data.Has<DynamicTag>() && x.Data.Has<IsSimulated>());
            foreach (var x in group) seen.Add(x);
            if (ok) list.AddRange(group);
        }
        return (list, On);
    }

    /// <summary>The portals and the grids' auras as the client draws them: the one over it opening as it is drawn up, shut
    /// once it is through; the one over its place opening before it jumps, shut once it is out.</summary>
    static void Show(PortalWarp pw, double now, double t)
    {
        pw.Box ??= pw.Grids.Select(GridBox).ToArray();
        bool through = pw.Jumped || pw.Back;
        double riseEnd = Math.Max(RiseFrom + pw.TIn, PortalOpenIn);
        float aura = !through ? Ease((t - 0.3) / Math.Max(0.5, riseEnd - 0.3)) : 1f - Ease((now - pw.JumpAt) / Math.Max(1.0, pw.TOut));
        var wt = pw.Grids.Select(g => g.Scene != null ? g.Data.GetWorldTransform() : default).ToArray();
        var pts = wt.Select(w => w.Position).ToArray();
        var auras = pw.Grids.Select(g => g.Scene != null ? aura : 0f).ToArray();
        var size = pw.Box.Select(b => MathF.Max(1f, (b.Max - b.Min).Length() * 0.25f)).ToArray();
        double shut = pw.RestAt >= 0 ? now - pw.RestAt : -1;
        // the portal over where it stood (it comes back out of that one if it found no place)
        float inOpen = !through ? Ease(t / PortalOpenIn) : pw.Back ? (shut < 0 ? 1f : 1f - Ease(shut / PortalShutOut)) : 1f - Ease((now - pw.JumpAt) / PortalShutIn);
        bool inShow = !through || (pw.Back ? shut < PortalShutOut : now - pw.JumpAt < PortalShutIn);
        Portals[pw.OutKey] = new PortalView { Show = inShow, Suck = !pw.Back, At = pw.DiscIn, N = -pw.UpIn, Up = pw.SideIn, R = pw.RIn, Open = inOpen,
                                              Points = !pw.Jumped ? pts : null, Aura = auras, Size = size, Box = pw.Box, Wt = wt };
        // the portal over its place there
        bool outShow = pw.Jumped ? shut < PortalShutOut : pw.OpenOutAt >= 0 && !pw.Back;
        float outOpen = pw.Jumped ? (shut < 0 ? 1f : 1f - Ease(shut / PortalShutOut)) : pw.OpenOutAt >= 0 ? Ease((now - pw.OpenOutAt) / PortalOpenOut) : 0f;
        Portals[pw.InKey] = new PortalView { Show = outShow, Suck = false, At = pw.DiscOut, N = -pw.UpOut, Up = pw.SideOut, R = pw.ROut, Open = outOpen,
                                             Points = pw.Jumped ? pts : null, Aura = auras, Size = size, Box = pw.Box, Wt = wt };
    }

    /// <summary>A point on a grid, from where the grid is now (`now`) to where it stood (`was`).</summary>
    static Vector3D Remap(WorldTransform now, WorldTransform was, Vector3D w) =>
        was.Position + (Vector3D)Vector3.Transform(Vector3.Transform((Vector3)(w - now.Position), Quaternion.Inverse(now.Orientation)), was.Orientation);

    /// <summary>A grid's blocks' box in its own cells (the aura drawn round it).</summary>
    static BoundingBoxI GridBox(Entity g)
    {
        var mn = new Vector3I(int.MaxValue); var mx = new Vector3I(int.MinValue); bool any = false;
        try
        {
            foreach (var b in g.TryGet<HierarchyComponent>()?.Children ?? Enumerable.Empty<Entity>())
            {
                var cube = b?.TryGet<CubeBlockComponent>();
                if (cube == null) continue;
                mn = Vector3I.Min(mn, cube.AABB.Min); mx = Vector3I.Max(mx, cube.AABB.Max); any = true;
            }
        }
        catch { }
        return any ? new BoundingBoxI(mn, mx) : new BoundingBoxI(Vector3I.Zero, Vector3I.One);
    }

    /// <summary>The grids' blocks' reach where `at` puts each grid, along `up` and across it: their middle (half way up,
    /// the middle across), half their height, the radius of a portal over them, their span, a way across.</summary>
    static (Vector3D Middle, float Half, float R, float Span, Vector3 Side) Extent(List<Entity> grids, Func<Entity, WorldTransform> at, Vector3 up)
    {
        var e1 = Vector3.Normalize(Vector3.Cross(up, Math.Abs(up.X) < 0.9f ? Vector3.Right : Vector3.Forward));
        var e2 = Vector3.Cross(up, e1);
        Vector3D? origin = null;
        float lo = float.MaxValue, hi = float.MinValue, a1 = float.MaxValue, b1 = float.MinValue, a2 = float.MaxValue, b2 = float.MinValue;
        foreach (var g in grids)
        {
            if (g.Scene == null) continue;
            var w = at(g);
            origin ??= w.Position;
            foreach (var b in g.TryGet<HierarchyComponent>()?.Children ?? Enumerable.Empty<Entity>())
            {
                var cube = b?.TryGet<CubeBlockComponent>();
                if (cube == null) continue;
                BoundingBox bb;
                try { bb = CubeGridCoords.GridToLocal(cube.AABB); } catch { continue; }
                for (int k = 0; k < 8; k++)
                {
                    var corner = new Vector3((k & 1) != 0 ? bb.Max.X : bb.Min.X, (k & 2) != 0 ? bb.Max.Y : bb.Min.Y, (k & 4) != 0 ? bb.Max.Z : bb.Min.Z);
                    var d = (Vector3)(w.Position + (Vector3D)Vector3.Transform(corner, w.Orientation) - origin.Value);
                    float z = Vector3.Dot(d, up), x = Vector3.Dot(d, e1), y = Vector3.Dot(d, e2);
                    lo = Math.Min(lo, z); hi = Math.Max(hi, z); a1 = Math.Min(a1, x); b1 = Math.Max(b1, x); a2 = Math.Min(a2, y); b2 = Math.Max(b2, y);
                }
            }
        }
        if (origin == null || lo > hi) return (origin ?? Vector3D.Zero, 1f, 2.4f, 1f, e1);
        var mid = origin.Value + (Vector3D)(up * ((lo + hi) * 0.5f) + e1 * ((a1 + b1) * 0.5f) + e2 * ((a2 + b2) * 0.5f));
        float w1 = b1 - a1, w2 = b2 - a2;
        return (mid, (hi - lo) * 0.5f, Math.Clamp(0.55f * MathF.Sqrt(w1 * w1 + w2 * w2) + 1f, 2.4f, 160f), MathF.Max(w1, w2), e1);
    }

    static WorldTransform MoveOf(WorldTransform t, (Vector3D At, Vector3D Pivot, Quaternion Turn, Vector3 Up, Vector3 E1, Vector3D Centre, float R, float Span, int Rays, int Hits, bool Gravity, string Note) p, Vector3D at) =>
        new(at + (Vector3D)Vector3.Transform((Vector3)(t.Position - p.Pivot), p.Turn), Quaternion.Normalize(Quaternion.Concatenate(t.Orientation, p.Turn)));

    /// <summary>What the grids' boxes (each grid's blocks' box, half a metre bigger) would meet where `place` puts them: the
    /// ground or a grid not theirs ("the ground", "a grid"), or null: clear. Characters and loose items don't count.</summary>
    static string Blocked(Session server, List<Entity> grids, HashSet<Entity> mine, Func<Entity, WorldTransform> place)
    {
        var physics = server.TryGet<IPhysics>();
        if (physics == null) return null;
        foreach (var g in grids)
        {
            if (g.Scene == null) continue;
            var box = CubeGridCoords.GridToLocal(GridBox(g));
            var half = box.HalfExtents + new Vector3(0.5f);
            using IBoxCollider collider = physics.Colliders.AllocateBox(new BoxColliderArgs(box.Center, half));
            using Buffer<NearestQueryHit> hits = default;
            Buffer<DEntity> ignored = default;
            foreach (var m in mine) if (m.Scene != null) ignored.Add(m.DEntity);
            using var args = new ColliderQueryArgs { Collider = collider, Transform = place(g), MaxDistance = 0f, IgnoredEntities = ignored };
            physics.QueryCollider(hits, in args, default(CollisionPreset));
            for (int i = 0; i < hits.Count; i++)
            {
                var e = Entity.TryGetFromDataEntity(new Keen.VRage.DCS.Accessors.DEntityContext(server.Scene, hits[i].Body));
                var top = e?.GetTopLevelParent() ?? e;
                if (top != null && mine.Contains(top)) continue;
                if (e?.TryGet<Keen.Game2.Simulation.WorldObjects.FloatingObjects.FloatingObjectComponent>() != null ||
                    top?.TryGet<Keen.Game2.Simulation.WorldObjects.FloatingObjects.FloatingObjectComponent>() != null) continue;   // (loose items)
                if (top?.TryGet<Keen.Game2.Simulation.WorldObjects.Characters.Damage.CharacterHitReceiverComponent>() != null) continue;   // (people)
                if (top != null && BeaconBlock.IsBeacon(top)) continue;
                return top?.TryGet<CubeGridComponent>() != null ? "a grid" : "the ground";
            }
        }
        return null;
    }

    /// <summary>
    /// Where a ship comes out above `beacon`: turned so its Grid Warper's top faces up there (about the Grid Warper:
    /// Pivot), its lowest block Clearance over the highest ground or grid (not its own) anywhere under it. Its size is its
    /// blocks' own boxes (each block's cells: a big block reaches well past its middle), and the ground is felt by a ray
    /// down every few metres across all of it, from high enough over the tallest hill there. Before, nine rays across it
    /// missed the dunes between them, and the lowest of their grounds was kept, not the highest. Rays/Hits: how many found
    /// the ground (in gravity every one should, once the ground there is loaded). Null: its Grid Warper isn't there.
    /// </summary>
    static (Vector3D At, Vector3D Pivot, Quaternion Turn, Vector3 Up, Vector3 E1, Vector3D Centre, float R, float Span, int Rays, int Hits, bool Gravity, string Note)? Place(Session server, Entity warper, List<Entity> grids, Vector3D beacon,
        Dictionary<Entity, WorldTransform> stand = null)
    {
        if (warper?.Scene == null) return null;
        var up = UpAt(server, beacon, out bool gravity);
        var wt = warper.Data.GetWorldTransform();
        // (its grids in a portal: measured where they stood before, each point moved with its grid from where it is now)
        var wg = warper.TryGet<CubeBlockComponent>()?.Grid?.Entity;
        if (stand != null && wg != null && stand.TryGetValue(wg, out var ws)) { var now0 = wg.Data.GetWorldTransform(); wt = new WorldTransform(Remap(now0, ws, wt.Position), Quaternion.Concatenate(Quaternion.Concatenate(wt.Orientation, Quaternion.Inverse(now0.Orientation)), ws.Orientation)); }
        var turn = FromTo(Vector3.Normalize(Vector3.Transform(Vector3.Up, wt.Orientation)), up);
        var pivot = wt.Position;
        var e1 = Vector3.Normalize(Vector3.Cross(up, Math.Abs(up.X) < 0.9f ? Vector3.Right : Vector3.Forward));
        var e2 = Vector3.Cross(up, e1);
        float low = float.MaxValue, high = float.MinValue, a1 = float.MaxValue, b1 = float.MinValue, a2 = float.MaxValue, b2 = float.MinValue;
        var c0 = Vector3D.Zero; int nc = 0;
        foreach (var g in grids)
        {
            if (g.Scene == null) continue;
            var gNow = g.Data.GetWorldTransform();
            var gw = stand != null && stand.TryGetValue(g, out var gs) ? gs : gNow;
            foreach (var b in g.TryGet<HierarchyComponent>()?.Children ?? Enumerable.Empty<Entity>())
            {
                var cube = b?.TryGet<CubeBlockComponent>();
                if (cube == null) continue;
                Vector3 lo, hi;
                try { var bb = CubeGridCoords.GridToLocal(cube.AABB); lo = bb.Min; hi = bb.Max; }
                catch
                {
                    var m = Vector3.Transform((Vector3)(b.Data.GetWorldTransform().Position - gNow.Position), Quaternion.Inverse(gNow.Orientation));
                    lo = m - new Vector3(BlockMargin); hi = m + new Vector3(BlockMargin);
                }
                for (int k = 0; k < 8; k++)
                {
                    var corner = new Vector3((k & 1) != 0 ? hi.X : lo.X, (k & 2) != 0 ? hi.Y : lo.Y, (k & 4) != 0 ? hi.Z : lo.Z);
                    var w = gw.Position + (Vector3D)Vector3.Transform(corner, gw.Orientation);
                    var d = Vector3.Transform((Vector3)(w - pivot), turn);
                    float z = Vector3.Dot(d, up), x = Vector3.Dot(d, e1), y = Vector3.Dot(d, e2);
                    low = Math.Min(low, z); high = Math.Max(high, z);
                    a1 = Math.Min(a1, x); b1 = Math.Max(b1, x); a2 = Math.Min(a2, y); b2 = Math.Max(b2, y);
                }
                c0 += Remap(gNow, gw, b.Data.GetWorldTransform().Position); nc++;
            }
        }
        if (nc == 0) { low = high = a1 = b1 = a2 = b2 = 0; c0 = pivot; nc = 1; }
        var centre = c0 / nc;
        float span = MathF.Max(b1 - a1, b2 - a2);
        // the highest ground (or grid not its own) under where it will stand: a ray down every few metres across it (and a
        // margin round it), from well above the beacon
        var mine = new HashSet<Entity>(grids);
        float step = MathF.Max(2f, span / 18f), from = 600f + span, ground = float.MinValue;
        int rays = 0, hits = 0;
        for (float fx = a1 - 1f; fx <= b1 + 1f + step * 0.5f; fx += step)
            for (float fy = a2 - 1f; fy <= b2 + 1f + step * 0.5f; fy += step)
            {
                var top = beacon + (Vector3D)(e1 * Math.Min(fx, b1 + 1f) + e2 * Math.Min(fy, b2 + 1f) + up * from);
                rays++;
                if (Ground(server, top, up, from * 2f, mine) is float h) { ground = Math.Max(ground, from - h); hits++; }
            }
        bool any = hits > 0;
        if (!any) ground = 0;   // (nothing under it: the beacon's own height)
        var at = beacon + (Vector3D)(up * (ground - low + Clearance));
        float r = Math.Clamp(0.55f * MathF.Sqrt((b1 - a1) * (b1 - a1) + (b2 - a2) * (b2 - a2)), 2.4f, 120f);
        string note = any ? $"the highest ground {ground:0.0} m over the beacon, from {hits} of {rays} ray(s) down across it" : $"no ground found by {rays} ray(s)";
        return (at, pivot, turn, up, e1, centre, r, span, rays, hits, gravity, note);
    }

    /// <summary>A powered-on grid mech warped in: its NPC stood on the ground where the beacon lies (upright there, facing as
    /// it faced), its body with it (GridNpc.WarpBody).</summary>
    static bool WarpMech(Session server, string label, Entity npc, Vector3D beacon)
    {
        var up = UpAt(server, beacon);
        var skip = new HashSet<Entity>(GridNpc.BodyGridsOf(npc)) { npc };
        var feet = Footing(server, beacon + (Vector3D)(up * 1.5f), up, skip, 40f, beacon) ?? beacon;
        var why = GridNpc.WarpBody(server, npc, feet, up, out var name);
        if (why != null)
        {
            Hud.Post($"{label}: '{Hud.Name(name, 18)}' {why}", Hud.Kind.Warning);
            ModLog.Write($"grid warp: {label} refused: the grid mech '{name}' {why}");
            return false;
        }
        ModLog.Write($"grid warp: {label}: the powered-on grid mech '{name}' warped to {feet} (the beacon at {beacon})");
        Hud.Post($"{label}: '{Hud.Name(name, 18)}' warped in", Hud.Kind.Done);
        return true;
    }

    /// <summary>Where a look from `from` along `dir` (unit) first meets the ground or a grid within `reach` (not a character,
    /// a loose item or one of skip's grids), else the point `reach` along it.</summary>
    internal static Vector3D AimPoint(Session server, Vector3D from, Vector3 dir, float reach, HashSet<Entity> skip)
    {
        var physics = server.TryGet<IPhysics>();
        if (physics == null) return from + (Vector3D)(dir * reach);
        using Buffer<SweepQueryHit> buffer = default;
        BufferReference<SweepQueryHit> hits = buffer;
        var args = new RayCastArgs { Position = from, Direction = dir * reach };
        physics.CastRay(hits, in args, default(CollisionPreset));
        Vector3D? best = null;
        double bestD = double.MaxValue;
        for (int i = 0; i < buffer.Count; i++)
        {
            var hit = buffer[i];
            double d = (hit.Position - from).LengthSquared();
            if (d >= bestD) continue;
            var e = Entity.TryGetFromDataEntity(new Keen.VRage.DCS.Accessors.DEntityContext(server.Scene, hit.Body));
            var top = e?.GetTopLevelParent() ?? e;
            if (top != null && skip.Contains(top)) continue;
            if (e?.TryGet<Keen.Game2.Simulation.WorldObjects.FloatingObjects.FloatingObjectComponent>() != null ||
                top?.TryGet<Keen.Game2.Simulation.WorldObjects.FloatingObjects.FloatingObjectComponent>() != null) continue;   // (loose items)
            if (top?.TryGet<Keen.Game2.Simulation.WorldObjects.Characters.Damage.CharacterHitReceiverComponent>() != null) continue;   // (people)
            best = hit.Position;
            bestD = d;
        }
        return best ?? from + (Vector3D)(dir * reach);
    }

    /// <summary>The first walkable surface (the ground, a grid's top) down from `from` within `reach`: not one of skip's
    /// grids, a loose item, a character or the thrown beacon (it goes as the call comes, maybe a step later); or null.</summary>
    static Vector3D? Footing(Session server, Vector3D from, Vector3 up, HashSet<Entity> skip, float reach, Vector3D beacon)
    {
        var physics = server.TryGet<IPhysics>();
        if (physics == null) return null;
        using Buffer<SweepQueryHit> buffer = default;
        BufferReference<SweepQueryHit> hits = buffer;
        var args = new RayCastArgs { Position = from, Direction = -up * reach };
        physics.CastRay(hits, in args, default(CollisionPreset));
        Vector3D? best = null;
        double bestD = double.MaxValue;
        for (int i = 0; i < buffer.Count; i++)
        {
            var hit = buffer[i];
            double d = (hit.Position - from).LengthSquared();
            if (d >= bestD || Vector3.Dot(hit.Normal, up) < 0.35f) continue;   // (walls and undersides aren't ground)
            var e = Entity.TryGetFromDataEntity(new Keen.VRage.DCS.Accessors.DEntityContext(server.Scene, hit.Body));
            var top = e?.GetTopLevelParent() ?? e;
            if (top != null && (skip.Contains(top) || IsThrownBeacon(top, beacon))) continue;
            if (e?.TryGet<Keen.Game2.Simulation.WorldObjects.FloatingObjects.FloatingObjectComponent>() != null ||
                top?.TryGet<Keen.Game2.Simulation.WorldObjects.FloatingObjects.FloatingObjectComponent>() != null) continue;   // (loose items)
            if (top?.TryGet<Keen.Game2.Simulation.WorldObjects.Characters.Damage.CharacterHitReceiverComponent>() != null) continue;
            best = hit.Position;
            bestD = d;
        }
        return best;
    }

    /// <summary>The thrown beacon's own little grid (its one block, where the beacon lay)?</summary>
    static bool IsThrownBeacon(Entity top, Vector3D beacon)
    {
        if (BeaconBlock.IsBeacon(top)) return true;
        if (top.TryGet<CubeGridComponent>() == null || (top.Data.GetWorldTransform().Position - beacon).LengthSquared() > 2.25) return false;
        int blocks = 0;
        foreach (var c in top.TryGet<HierarchyComponent>()?.Children ?? Enumerable.Empty<Entity>())
            if (c?.TryGet<CubeBlockComponent>() != null && ++blocks > 1) return false;
        return blocks == 1;
    }

    /// <summary>A grid and every grid joined to it (the game's grid graphs: rotors, hinges, pistons, connectors).</summary>
    internal static IEnumerable<Entity> Assembly(Entity grid)
    {
        if (grid == null) yield break;
        var seen = new HashSet<Entity> { grid };
        var todo = new Queue<Entity>();
        todo.Enqueue(grid);
        while (todo.Count > 0)
        {
            var g = todo.Dequeue();
            yield return g;
            Dictionary<ConnectionGroupDefinition, GridGraph> graphs = null;
            try { graphs = Graphs(g.TryGet<CubeGridComponent>()?.GridGraphHandler); } catch { }
            if (graphs == null) continue;
            foreach (var graph in graphs.Values)
            {
                IEnumerable<Entity> others;
                try { others = graph.GetEntities(g).ToList(); } catch { continue; }
                foreach (var o in others)
                    if (o != null && seen.Add(o)) todo.Enqueue(o);
            }
        }
    }

    static AccessTools.FieldRef<GridGraphHandler, Dictionary<ConnectionGroupDefinition, GridGraph>> _graphs;
    static Dictionary<ConnectionGroupDefinition, GridGraph> Graphs(GridGraphHandler h) =>
        h == null ? null : (_graphs ??= AccessTools.FieldRefAccess<GridGraphHandler, Dictionary<ConnectionGroupDefinition, GridGraph>>("_graphs"))(h);

    /// <summary>How far down from `from` (along -up) the first ground or grid not in `skip` is, or null within `reach`.</summary>
    static float? Ground(Session server, Vector3D from, Vector3 up, float reach, HashSet<Entity> skip)
    {
        var physics = server.TryGet<IPhysics>();
        if (physics == null) return null;
        using Buffer<SweepQueryHit> buffer = default;
        BufferReference<SweepQueryHit> hits = buffer;
        var args = new RayCastArgs { Position = from, Direction = -up * reach };
        physics.CastRay(hits, in args, default(CollisionPreset));
        float? best = null;
        for (int i = 0; i < buffer.Count; i++)
        {
            var hit = buffer[i];
            var e = Entity.TryGetFromDataEntity(new Keen.VRage.DCS.Accessors.DEntityContext(server.Scene, hit.Body));
            var top = e?.GetTopLevelParent() ?? e;
            if (top != null && skip.Contains(top)) continue;   // (the ship's own grids)
            if (e != null && e.TryGet<Keen.Game2.Simulation.WorldObjects.FloatingObjects.FloatingObjectComponent>() != null) continue;   // (loose items)
            float d = (float)(hit.Position - from).Length();
            if (best == null || d < best) best = d;
        }
        return best;
    }

    static Vector3 UpAt(Session server, Vector3D pos) => UpAt(server, pos, out _);

    static Vector3 UpAt(Session server, Vector3D pos, out bool gravity)
    {
        gravity = false;
        try
        {
            var felt = server.TryGet<IGravitySystem>()?.GetGravityAtPoint(default, pos).GravitySum ?? Vector3.Zero;
            if (felt.LengthSquared() > 1e-4f) { gravity = true; return -Vector3.Normalize(felt); }
        }
        catch { }
        return World.Up;
    }

    /// <summary>The turn taking direction a to direction b (both unit).</summary>
    static Quaternion FromTo(Vector3 a, Vector3 b)
    {
        float dot = Math.Clamp(Vector3.Dot(a, b), -1f, 1f);
        var axis = Vector3.Cross(a, b);
        if (axis.LengthSquared() < 1e-8f)
        {
            if (dot > 0) return Quaternion.Identity;
            axis = Vector3.Cross(a, Math.Abs(a.X) < 0.9f ? Vector3.Right : Vector3.Forward);
        }
        return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.Acos(dot));
    }

    /// <summary>Client frame: the portals grids go through (PortalTick), drawn as a mech's are (WarpPortalFx).</summary>
    internal static void DrawPortals(double now)
    {
        foreach (var kv in Portals)
        {
            var v = kv.Value;
            if (!v.Show) { WarpPortalFx.Hide(kv.Key); if (v.Done) Portals.TryRemove(kv.Key, out _); continue; }
            WarpPortalFx.Frame(kv.Key, true, v.At, v.N, v.Up, v.R, v.Open, v.Suck, now);
            // (the grids' auras on the portal they are at: the other's dropped (all at none))
            if (v.Aura == null) continue;
            if (v.Points != null) WarpPortalFx.Auras(kv.Key, v.Points, v.Aura, v.Size, v.Box, v.Wt);
            else WarpPortalFx.Auras(kv.Key, new Vector3D[v.Aura.Length], new float[v.Aura.Length], null);
        }
    }

    /// <summary>The world closed: everything forgotten.</summary>
    public static void Clear()
    {
        _loggedFor = -1; _exists = 0; _reached = 0; _tick = 0; _picksLogged = null;
        Picks = Array.Empty<Pick>();
        Warpers.Clear();
        while (Requests.TryDequeue(out _)) { }
        Pending.Clear(); Portals.Clear();   // (their ground loaders go with the world)
    }
}
