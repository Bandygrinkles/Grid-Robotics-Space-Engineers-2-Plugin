using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.Weapons;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.GameSystems.Queries;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Memory;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Data;
using Keen.VRage.Physics.Queries;
using GridRobotics.Core;
using TFreight = GridRobotics.Gravity.TractorFreight;

namespace GridRobotics.Game;

/// <summary>
/// Freight: a Ship Gravity Wave Gun (Gravity Waves' 2 m ship tool) on a mech's arm.
/// - Haul Freight (the Mech Command Pad, looking at a loose grid): the nearest free mech of yours with one walks up to it,
///   its gun takes it (within FreightTakeNear) and holds it over the mech's head; the mech follows you with it.
/// - Drop Freight (looking where it goes): the nearest mech holding freight walks there (to DropStandoff, so it misses the mech), brings
///   it over the spot, lowers it until it rests and lets go.
/// The gun's own script holds it (TractorFreight, written into the plugin's Gravity Waves copy by tools/gravity_patches.py):
/// the plugin says where each tick, its beam passing through the mech's own body. An ordered take fires no round. A
/// pilot can still fire the gun from the hotbar (a press lets go: the errand ends).
/// </summary>
public static partial class GridNpc
{
    enum FreightPhase { None, Taking, Holding, Going, Dropping }

    sealed partial class Body
    {
        public List<(Entity Block, int Part)> GravityGuns = new();   // its Ship Gravity Wave Guns (on its arms)
        public FreightPhase Freight;
        public Entity FreightGrid, FreightGun; public int FreightGunPart = -1; public string FreightName;
        public Vector3D FreightDropAt, FreightCentre; public float FreightRadius, FreightLower;
        public Vector3 FreightLocal;   // where its gun holds it now (the NPC's frame), eased toward where it wants it
        public double FreightAt, FreightTakeAt = -100, FreightSeenAt, FreightRestSince = -1;
        public long FreightTakeMs;
        public List<Entity> FreightPasses; public long FreightPassesFrame = -1000;
    }

    static float FreightTakeNear => Tuning.F("freight_take_near", 30f);   // m from its gun: it takes the grid
    static float FreightDropNear => Tuning.F("freight_drop_near", 15f);   // m (level) from the spot: it sets it down
    static float FreightEase => Tuning.F("freight_ease", 6f);             // m/s: how fast what it holds moves about the mech
    static bool _freightErrLogged;

    /// <summary>The gun script's clock (GravityLink.Now's: milliseconds).</summary>
    static long FreightMs => System.Diagnostics.Stopwatch.GetTimestamp() * 1000 / System.Diagnostics.Stopwatch.Frequency;

    /// <summary>Is this block a Ship Gravity Wave Gun (Gravity Waves on)?</summary>
    static bool IsGravityGun(Entity blk)
    {
        if (blk == null || !Features.On(Features.GravityWaves)) return false;
        try { return ShipGun(blk); } catch { return false; }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]   // (the gun's assembly is touched only with its feature on)
    static bool ShipGun(Entity blk) => TFreight.IsShipGun(blk);

    /// <summary>The gravity guns on its arms: each rides on the arm it is on (a gun or tool arm), or makes an arm of its own.</summary>
    static void MakeFreightArms(Body b, List<(Entity Block, int Part)> found)
    {
        foreach (var (blk, i) in found)
        {
            b.GravityGuns.Add((blk, i));
            int sh = ShoulderOf(b, i);
            var arm = b.GunArms.FirstOrDefault(a => a.Shoulder == sh) ?? b.ToolArms.FirstOrDefault(a => a.Shoulder == sh);
            if (arm == null)
            {
                var bw = blk.Data.GetWorldTransform();
                var w = blk.TryGet<ProjectileWeaponBaseComponent>();
                var way = w != null ? (w.GetProjectileTransform() * bw).Orientation : bw.Orientation;
                arm = ArmFor(b, b.ToolArms, i, blk, b.Grids[i], Vector3.Transform(Vector3.Forward, way));
            }
            if (arm.Gravity == null) { arm.Gravity = blk; arm.GravityPart = i; }
        }
        if (found.Count > 0)
            ModLog.Write($"grid npcs: '{b.Design.Name}' has {found.Count} gravity gun(s) on its arms ({string.Join(", ", b.GunArms.Concat(b.ToolArms).Where(a => a.Gravity != null).Select(a => a.Name))}): the Mech Command Pad's Haul / Drop Freight use them");
    }

    /// <summary>Where an arm whose gravity gun is on the freight points: at what it takes or holds (null: it isn't).</summary>
    static Vector3D? FreightAim(Body b, GunArm arm)
    {
        if (b.Freight == FreightPhase.None || arm.Gravity == null || arm.Gravity != b.FreightGun) return null;
        if (b.Freight != FreightPhase.Taking) return b.FreightCentre;
        return Live(b.FreightGrid) ? b.FreightGrid.Data.GetWorldTransform().Position : (Vector3D?)null;
    }

    /// <summary>Where it carries freight (the NPC's frame): over its head, a little ahead (clear of the player it follows,
    /// whom it faces, and of the ground).</summary>
    static Vector3 CarryLocal(Body b, float radius) =>
        Vector3.Up * (b.Design.Height + radius + 1f) + Vector3.Forward * (radius * 0.3f + 1f);

    /// <summary>How far from the drop spot it stands (level): far enough that what it sets down misses it.</summary>
    static float DropStandoff(Body b) => MathF.Max(FreightDropNear * 0.6f, b.FreightRadius + b.Design.Height * 0.4f + 3f);

    /// <summary>Each tick, a body with a gravity gun on a freight errand.</summary>
    static void FreightTick(Body b, WorldTransform at, double now, double dt)
    {
        if (b.Freight == FreightPhase.None) return;
        if (!Features.On(Features.GravityWaves)) { EndFreight(b, null, false); return; }
        string name = $"'{Hud.Name(b.Design.Name, 14)}'";
        if (!Live(b.FreightGun) || (b.FreightGunPart >= 0 && b.Detached[b.FreightGunPart])) { EndFreight(b, $"{name} lost its gravity gun", false); return; }
        if (b.Mindless) { EndFreight(b, $"{name} lost its Mecha Brain: freight dropped", true); return; }   // (an errand needs its mind)
        if (b.FreightPasses == null || _frame - b.FreightPassesFrame > 30)
        {
            b.FreightPassesFrame = _frame;
            var passes = new List<Entity>();   // (a new list: the gun's script reads the one it was given)
            for (int i = 0; i < b.Grids.Length; i++) if (!b.Detached[i] && b.Grids[i] != null) passes.Add(b.Grids[i]);
            b.FreightPasses = passes;
        }
        FreightOrders(b, at, now, (float)dt, name);
    }

    /// <summary>
    /// The errand's step: what its gun holds read back (TractorFreight.Holding), then its order written (TractorFreight.
    /// Orders: take, where to keep it, let go). Taking: once its gun is within FreightTakeNear, the grid is taken (tried again
    /// every 1.5 s). Holding/Going: kept over its head (CarryLocal). Dropping: brought over the spot, lowered at 1.5 m/s
    /// until something holds it up, then let go.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]   // (the gun's assembly is touched only with its feature on)
    static void FreightOrders(Body b, WorldTransform at, double now, float dt, string name)
    {
        var gun = b.FreightGun;
        long ms = FreightMs;
        TFreight.Status st;
        bool has;
        lock (TFreight.Gate) has = TFreight.Holding.TryGetValue(gun, out st);
        bool fresh = has && ms - st.At < 1000;
        bool holds = fresh && st.Grid != null && st.Ordered;
        if (holds) { b.FreightCentre = st.Centre; b.FreightRadius = st.Radius; b.FreightSeenAt = now; b.FreightGrid = st.Grid; }
        var up = Vector3.Transform(Vector3.Up, at.Orientation);
        var inv = Quaternion.Inverse(at.Orientation);
        Vector3 Local(Vector3D p) => Vector3.Transform((Vector3)(p - at.Position), inv);
        string cargo = $"'{Hud.Name(b.FreightName ?? "the grid", 14)}'";
        Entity take = null;
        bool letGo = false;
        Vector3? want = null;
        switch (b.Freight)
        {
            case FreightPhase.Taking:
            {
                if (!Live(b.FreightGrid)) { EndFreight(b, $"{name}: the grid to haul is gone", false); return; }
                if (holds)
                {
                    b.Freight = FreightPhase.Holding;
                    b.FreightLocal = Local(st.Centre);   // (from where it was taken, eased to where it carries it)
                    want = CarryLocal(b, b.FreightRadius);
                    Hud.Post($"{name} holds {cargo} in its beam", Hud.Kind.Done);
                    ModLog.Write($"grid npcs: a '{b.Design.Name}' takes '{b.FreightName}' with its gravity gun ({st.Radius:0.0} m round, {(st.Centre - at.Position).Length():0} m off): it carries it over its head");
                    break;
                }
                if (fresh && st.Grid != null) { EndFreight(b, $"{name}'s gravity gun holds something else", false); return; }
                if (fresh && b.FreightTakeMs > 0 && st.At >= b.FreightTakeMs && st.Refused != null)
                {
                    ModLog.Write($"grid npcs: a '{b.Design.Name}''s gravity gun refused '{b.FreightName}': {st.Refused}");
                    int cut = st.Refused.IndexOf("': ", StringComparison.Ordinal);
                    EndFreight(b, $"{name} can't take it: {(cut >= 0 ? st.Refused[(cut + 3)..] : st.Refused)}", false);
                    return;
                }
                if (now - b.FreightAt > 90) { EndFreight(b, $"{name} couldn't get near {cargo}", false); return; }
                var gt = b.FreightGrid.Data.GetWorldTransform();
                var centre = GridRobotics.Gravity.GravityGun.Centre(b.FreightGrid, in gt);
                double near = FreightTakeNear;
                if ((centre - gun.Data.GetWorldTransform().Position).LengthSquared() < near * near && now - b.FreightTakeAt > 1.5)
                {
                    take = b.FreightGrid; b.FreightTakeAt = now; b.FreightTakeMs = ms;
                    b.FreightRadius = GridRobotics.Gravity.GravityGrids.ReachRound(new[] { b.FreightGrid }, centre);
                }
                break;
            }
            default:   // (Holding, Going, Dropping)
            {
                if (!holds)
                {
                    if (fresh || now - b.FreightSeenAt > 3) { EndFreight(b, $"{name} let go of {cargo}", false); return; }
                    break;   // (its gun's script hasn't run this moment)
                }
                if (b.Freight == FreightPhase.Going)
                {
                    var rel = b.FreightDropAt - at.Position;
                    rel -= (Vector3D)up * Vector3D.Dot(rel, (Vector3D)up);
                    double level = rel.Length(), standoff = DropStandoff(b);
                    if (level > standoff - 2.5 && level < Math.Max(FreightDropNear, standoff + 2.5))
                    {
                        b.Freight = FreightPhase.Dropping; b.FreightAt = now; b.FreightLower = b.FreightRadius + 1f; b.FreightRestSince = -1;
                        ModLog.Write($"grid npcs: a '{b.Design.Name}' sets '{b.FreightName}' down ({(b.FreightDropAt - at.Position).Length():0} m from it)");
                    }
                    else if (now - b.FreightAt > 120)
                    {
                        b.Freight = FreightPhase.Holding;
                        Hud.Post($"{name} couldn't get to the drop point", Hud.Kind.Warning);
                        ModLog.Write($"grid npcs: a '{b.Design.Name}' couldn't get within {FreightDropNear:0} m of where '{b.FreightName}' goes in 120 s: it keeps holding it");
                    }
                }
                if (b.Freight != FreightPhase.Dropping) { want = CarryLocal(b, b.FreightRadius); break; }
                // over the spot first (its middle within a quarter of its size of it, level), then down until it rests
                var flat = st.Centre - b.FreightDropAt;
                flat -= (Vector3D)up * Vector3D.Dot(flat, (Vector3D)up);
                var spot = b.FreightDropAt + (Vector3D)(up * b.FreightLower);
                bool over = flat.Length() < Math.Max(1.0, b.FreightRadius * 0.25) && (b.FreightLocal - Local(spot)).Length() < 0.3f;
                // held up by what's under it: well above its place (following it down it lags ~0.6 m): no lower (it isn't
                // pressed into the ground), and let go
                bool pressed = Vector3D.Dot(st.Centre - spot, (Vector3D)up) > 0.9;
                if (over && !pressed) b.FreightLower = MathF.Max(0f, b.FreightLower - 1.5f * dt);
                spot = b.FreightDropAt + (Vector3D)(up * b.FreightLower);
                want = Local(spot);
                bool rests = over && (pressed || b.FreightLower <= 0f);
                if (!rests) b.FreightRestSince = -1;
                else if (b.FreightRestSince < 0) b.FreightRestSince = now;
                if ((b.FreightRestSince >= 0 && now - b.FreightRestSince > 0.4) || now - b.FreightAt > 30) letGo = true;
                break;
            }
        }
        if (want.HasValue)
        {
            var d = want.Value - b.FreightLocal;
            float step = FreightEase * dt;
            b.FreightLocal = d.Length() <= step ? want.Value : b.FreightLocal + Vector3.Normalize(d) * step;
        }
        Vector3D? place = b.Freight != FreightPhase.Taking ? at.Position + (Vector3D)Vector3.Transform(b.FreightLocal, at.Orientation) : null;
        lock (TFreight.Gate)
        {
            if (!TFreight.Orders.TryGetValue(gun, out var o)) TFreight.Orders[gun] = o = new TFreight.Order();
            if (take != null)
            {
                o.Take = take;
                if (TFreight.Holding.TryGetValue(gun, out var was)) { was.Refused = null; TFreight.Holding[gun] = was; }   // (a refusal read after this is this take's)
            }
            if (letGo) o.LetGo = true;
            o.Place = letGo ? null : place;
            o.Passes = b.FreightPasses;
            o.At = ms;
        }
        if (letGo) EndFreight(b, $"{name} set {cargo} down", false, warn: false);
    }

    /// <summary>The errand ends (hud: told on the HUD; letGo: its gun lets go of what it holds).</summary>
    static void EndFreight(Body b, string hud, bool letGo, bool warn = true)
    {
        if (letGo && Live(b.FreightGun) && Features.On(Features.GravityWaves))
            try { FreightLetGo(b.FreightGun); } catch { }
        ModLog.Write($"grid npcs: a '{b.Design.Name}''s freight errand ends ({b.Freight}): {hud ?? "Gravity Waves is off"}");
        if (hud != null) Hud.Post(hud, warn ? Hud.Kind.Warning : Hud.Kind.Done);
        b.Freight = FreightPhase.None; b.FreightGrid = null; b.FreightGun = null; b.FreightGunPart = -1; b.FreightName = null; b.FreightRestSince = -1;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void FreightLetGo(Entity gun)
    {
        lock (TFreight.Gate)
            if (TFreight.Orders.TryGetValue(gun, out var o)) { o.LetGo = true; o.Place = null; o.At = FreightMs; }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool GunHolds(Entity gun)
    {
        lock (TFreight.Gate) return TFreight.Holding.TryGetValue(gun, out var st) && st.Grid != null && FreightMs - st.At < 1000;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool FreightLoose(Entity grid) => TFreight.Loose(grid);

    /// <summary>Server, every quarter second (Humanoids.LeadAllies): where a mech on a freight errand walks (goal), or
    /// whether it stands still (stand). False: no errand that moves it (it is led as usual, carrying what it holds).</summary>
    internal static bool FreightWalk(Entity npc, Vector3D pos, out Vector3D goal, out bool stand)
    {
        goal = pos; stand = false;
        var b = Bodies.FirstOrDefault(x => x.Npc == npc);
        if (b == null || b.Freight == FreightPhase.None || b.Freight == FreightPhase.Holding) return false;
        Vector3D to; double d; float near;
        switch (b.Freight)
        {
            case FreightPhase.Taking:
                if (!Live(b.FreightGrid)) return false;
                to = b.FreightGrid.Data.GetWorldTransform().Position - pos;
                near = FreightTakeNear * 0.6f;
                break;
            case FreightPhase.Going:
            {
                // to its standoff from the spot (DropStandoff): nearer, it backs away from it first
                to = b.FreightDropAt - pos;
                d = to.Length();
                float off = DropStandoff(b);
                if (Math.Abs(d - off) < 1.5 || d < 0.1) { stand = true; return true; }
                goal = pos + to * ((d - off) / d);
                return true;
            }
            default:
                stand = true;   // (Dropping: it stands while it sets it down)
                return true;
        }
        d = to.Length();
        if (d < near) { stand = true; return true; }
        goal = pos + to * ((d - near * 0.8) / d);
        return true;
    }

    /// <summary>Server: what a ray (from, along dir: its length the reach) meets, nearest first: where, and the top-level
    /// entity there (null: none found, the ground say).</summary>
    static List<(Vector3D Pos, Entity Top)> RayHits(Session server, Vector3D from, Vector3 dir)
    {
        var found = new List<(double D, Vector3D P, Entity E)>();
        var physics = server.TryGet<IPhysics>();
        if (physics == null) return new();
        using Buffer<SweepQueryHit> buffer = default;
        BufferReference<SweepQueryHit> hits = buffer;
        var args = new RayCastArgs { Position = from, Direction = dir };
        physics.CastRay(hits, in args, default(CollisionPreset));
        for (int i = 0; i < buffer.Count; i++)
        {
            Entity e = null;
            try { e = Entity.TryGetFromDataEntity(new DEntityContext(server.Scene, buffer[i].Body)); } catch { }
            found.Add(((buffer[i].Position - from).LengthSquared(), buffer[i].Position, e?.GetTopLevelParent() ?? e));
        }
        return found.OrderBy(x => x.D).Select(x => (x.P, x.E)).ToList();
    }

    /// <summary>
    /// Server, the pad's Haul Freight (looking along dir from from): the loose grid looked at (within 3 x reach) goes to
    /// the nearest free mech of the player's (mine) with a gravity gun, within reach of them. The HUD's answer; npc: the
    /// mech sent (null: none).
    /// </summary>
    internal static string OrderHaul(Session server, Vector3D from, Vector3 dir, float reach, HashSet<Entity> mine, out Entity npc)
    {
        npc = null;
        if (!Features.On(Features.GravityWaves)) return "Freight needs Gravity Waves on (features.ini)";
        float look = reach * 3f;
        Entity grid = null; bool other = false;
        foreach (var (_, top) in RayHits(server, from, dir * look))
        {
            if (top != null && (top.TryGet<CharacterLifeComponent>() != null || BodyGrids.Contains(top))) continue;   // (people, mechs)
            if (top != null && top.TryGet<CubeGridComponent>() != null) grid = top;
            else other = true;
            break;
        }
        if (grid == null) return other ? "Look at a loose grid to haul" : $"No grid within {look:0} m where you look";
        string gname = grid.TryGet<CubeGridComponent>()?.DisplayName.ToString() ?? "the grid";
        try { if (!FreightLoose(grid)) return $"'{Hud.Name(gname, 14)}' is a station: it can't be hauled"; } catch { }
        var holder = Bodies.FirstOrDefault(x => x.Freight != FreightPhase.None && x.FreightGrid == grid);
        if (holder != null) return $"'{Hud.Name(holder.Design.Name, 14)}' is hauling it already";
        var gp = grid.Data.GetWorldTransform().Position;
        Body best = null; (Entity Block, int Part) bestGun = default;
        double bd = double.MaxValue; int armed = 0, brainless = 0;
        foreach (var b in Bodies)
        {
            if (!b.Ready || b.Released || !b.Ally || !mine.Contains(b.Npc) || b.Legless || b.Piloted || b.GravityGuns.Count == 0) continue;
            Vector3D pos;
            try { pos = b.Npc.Data.GetWorldTransform().Position; } catch { continue; }
            if ((pos - from).LengthSquared() > reach * (double)reach) continue;
            var g = b.GravityGuns.FirstOrDefault(x => Live(x.Block) && !b.Detached[x.Part]);
            if (g.Block == null) continue;
            if (NoBrain(b)) { brainless++; continue; }   // (no Mecha Brain: it takes no errands)
            armed++;
            if (b.Freight != FreightPhase.None || GunHolds(g.Block)) continue;
            double d = (pos - gp).LengthSquared();
            if (d < bd) { bd = d; best = b; bestGun = g; }
        }
        if (best == null) return armed > 0 ? "Your gravity gun mechs are all busy" : brainless > 0 ? "Your gravity gun mechs have no Mecha Brain" : $"No mech with a gravity gun within {reach:0} m";
        double now = ServerClock.Elapsed.TotalSeconds;
        best.Freight = FreightPhase.Taking; best.FreightGrid = grid; best.FreightName = gname;
        best.FreightGun = bestGun.Block; best.FreightGunPart = bestGun.Part;
        best.FreightAt = best.FreightSeenAt = now; best.FreightTakeAt = -100; best.FreightTakeMs = 0;
        npc = best.Npc;
        ModLog.Write($"grid npcs: a '{best.Design.Name}' is sent to haul '{gname}' ({Math.Sqrt(bd):0} m from it; its gravity gun takes it within {FreightTakeNear:0} m)");
        return $"'{Hud.Name(best.Design.Name, 14)}': hauling '{Hud.Name(gname, 14)}'";
    }

    /// <summary>
    /// Server, the pad's Drop Freight (looking along dir from from): where the look meets something (not a person, a mech
    /// or freight; within 3 x reach), the nearest mech of the player's holding freight, within reach of them, takes it and
    /// sets it down. The HUD's answer; npc: the mech sent (null: none).
    /// </summary>
    internal static string OrderDrop(Session server, Vector3D from, Vector3 dir, float reach, HashSet<Entity> mine, out Entity npc)
    {
        npc = null;
        var carried = new HashSet<Entity>(Bodies.Where(x => x.Freight != FreightPhase.None && x.FreightGrid != null).Select(x => x.FreightGrid));
        float look = reach * 3f;
        Vector3D? spot = null;
        foreach (var (p, top) in RayHits(server, from, dir * look))
        {
            if (top != null && (top.TryGet<CharacterLifeComponent>() != null || BodyGrids.Contains(top) || carried.Contains(top))) continue;
            spot = p;
            break;
        }
        if (!spot.HasValue) return $"Look at where it goes (within {look:0} m)";
        Body best = null; double bd = double.MaxValue; bool taking = false;
        foreach (var b in Bodies)
        {
            if (!b.Ready || b.Released || !b.Ally || !mine.Contains(b.Npc) || b.Freight == FreightPhase.None) continue;
            Vector3D pos;
            try { pos = b.Npc.Data.GetWorldTransform().Position; } catch { continue; }
            double d = (pos - from).LengthSquared();
            if (d > reach * (double)reach) continue;
            if (b.Freight == FreightPhase.Taking) { taking = true; continue; }
            if (d < bd) { bd = d; best = b; }
        }
        if (best == null) return taking ? "Your mech hasn't got its freight yet" : $"No mech holding freight within {reach:0} m";
        best.Freight = FreightPhase.Going; best.FreightDropAt = spot.Value; best.FreightAt = ServerClock.Elapsed.TotalSeconds;
        npc = best.Npc;
        ModLog.Write($"grid npcs: a '{best.Design.Name}' is sent to set '{best.FreightName}' down {(spot.Value - best.Npc.Data.GetWorldTransform().Position).Length():0} m from it");
        return $"'{Hud.Name(best.Design.Name, 14)}': dropping '{Hud.Name(best.FreightName ?? "it", 14)}' there";
    }
}
