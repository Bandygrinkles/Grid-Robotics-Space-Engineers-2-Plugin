using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics.Data;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// Ctrl while the Gravity Wave Gun holds a grid. One of the held grid's connectors and a free connector near it are
/// paired: the one the game shows ready for it, else the nearest within 6 m facing it (same size, built, switched on). The
/// gun lets go; the held grid is turned and moved until its connector faces the other a little in front of it, then slid
/// on, and the game's own connection is made. A connector needs no power to connect, only to be built and switched on: a
/// powered-down grid connects (its chosen connector is switched on if it was off). Gives up after 12 s (something in the
/// way). Server and client in one process, as the gun itself.
/// </summary>
static class GunDock
{
    const float Reach = 6f;               // m: how far apart two connectors may be to pair
    const float MaxAngle = 1.22f;         // rad (70 deg): how far from facing each other
    const float Standoff = 0.6f;          // m: lined up this far in front of the other first, then slid on
    const float MoveSpeed = 3f, TurnSpeed = 1.5f, Gain = 3f;

    static readonly ConcurrentQueue<(int Hold, Vector3D From, Vector3 Dir)> Asks = new();   // client -> server: Ctrl pressed (the gun's hold id, -1 none; where the player looks from and along)
    static bool _ctrlWas;

    sealed class Job
    {
        public Entity Grid; public ConnectorComponent Mine, Other; public string Name;
        public List<Entity> Grids;   // every grid jointed to it (the whole held assembly: moved as one, as the gun moved it)
        public double StartAt; public bool Close; public double ToldAt;
    }
    static Job _job;
    static int _hintedHold = -1;
    static long _tick;
    static bool _errLogged, _hookFailed;
    static readonly Dictionary<Entity, (double At, List<ConnectorComponent> List)> GridConnectors = new();

    // ---------- client ----------
    /// <summary>Client frame: Ctrl pressed (the game's window in front, no terminal up) while the gun holds a grid.</summary>
    public static void ClientTick()
    {
        if (!ScriptsThere) return;
        bool down = GridNpc.RigKeyDown(0x11);
        bool pressed = down && !_ctrlWas;
        _ctrlWas = down;
        if (!pressed || RigUi.TerminalOpen || World.PlayerSeated) return;
        try { Ask(); } catch (Exception e) { if (!_errLogged) { _errLogged = true; ModLog.Error("gun dock: reading the hold", e); } }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]   // (the gun's assembly is touched only with its feature on)
    static void Ask()
    {
        // (the gun in hand, holding a grid: connect it; holding nothing, looking at a connected connector: disconnect it)
        if (!GridRobotics.Gravity.GravityLink.ClientGunInHand || !World.HasCamera) return;
        Asks.Enqueue((GridRobotics.Gravity.GravityLink.Holding ? GridRobotics.Gravity.GravityLink.HoldId : -1, World.CameraPos, World.CameraForward));
    }

    // ---------- server ----------
    /// <summary>Server tick: Ctrl's asks, the grid being connected, and a hint once a hold has a connector in reach.</summary>
    public static void ServerTick(Session server)
    {
        if (!ScriptsThere) return;
        _tick++;
        try
        {
            while (Asks.TryDequeue(out var ask)) { if (ask.Hold >= 0) Start(server); else LookDisconnect(server, ask.From, ask.Dir); }
            if (_job != null) Step(server);
            else if (_tick % 30 == 0) Hint(server);
        }
        catch (Exception e)
        {
            _job = null;
            if (!_errLogged) { _errLogged = true; ModLog.Error("gun dock", e); }
        }
    }

    public static void Clear() { _job = null; _hintedHold = -1; _heldConsHold = -1; _heldCons = null; GridConnectors.Clear(); while (Asks.TryDequeue(out _)) { } }

    /// <summary>The Gravity Wave Gun's scripts are loaded (its feature can be on without them: then the gun isn't there,
    /// and its types are never touched).</summary>
    static bool ScriptsThere => _scripts ??= ScriptMods.Has("GridRobotics.Gravity");
    static bool? _scripts;

    // ---------- the gun's hold (its own fields, read by reflection: they are its private state) ----------
    static FieldInfo _heldF, _gridF, _groupF;
    static MethodInfo _letGoM;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool Hook()
    {
        if (_heldF != null) return true;
        if (_hookFailed) return false;
        var gun = typeof(GridRobotics.Gravity.GravityGun);
        _heldF = HarmonyLib.AccessTools.Field(gun, "_held");
        var held = HarmonyLib.AccessTools.Inner(gun, "Held");
        _gridF = held != null ? HarmonyLib.AccessTools.Field(held, "Grid") : null;
        _groupF = held != null ? HarmonyLib.AccessTools.Field(held, "Group") : null;
        _letGoM = HarmonyLib.AccessTools.Method(gun, "LetGo", new[] { typeof(string) });
        if (_heldF == null || _gridF == null || _groupF == null || _letGoM == null)
        {
            _hookFailed = true; _heldF = null;
            ModLog.Write("gun dock: the Gravity Wave Gun's hold wasn't found (its scripts changed?): Ctrl doesn't connect what it holds");
            return false;
        }
        ModLog.Write("gun dock: Ctrl while the Gravity Wave Gun holds a grid connects it by a connector near one of the held grid's");
        return true;
    }

    /// <summary>What the gun holds now: its grid and the grids jointed to it (the grid first), or null.</summary>
    static List<Entity> Held()
    {
        if (!Hook()) return null;
        var h = _heldF.GetValue(null);
        if (h == null) return null;
        var grid = _gridF.GetValue(h) as Entity;
        if (grid == null) return null;
        var group = new List<Entity> { grid };
        if (_groupF.GetValue(h) is List<Entity> g) foreach (var e in g) if (e != null && !group.Contains(e)) group.Add(e);
        return group;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void LetGo(string why) => _letGoM?.Invoke(null, new object[] { why });

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int HoldNow() => GridRobotics.Gravity.GravityLink.HoldId;

    // ---------- pairing ----------
    static void Start(Session server)
    {
        var group = Held();
        if (group == null) return;
        var pair = Pair(server, group, out string why);
        string name = Name(group[0]);
        if (pair == null)
        {
            Hud.Post($"'{Hud.Name(name, 16)}': {why}", Hud.Kind.Warning);
            ModLog.Write($"gun dock: Ctrl with '{name}' held: {why}");
            return;
        }
        var (mine, other) = pair.Value;
        // a powered-down grid connects (a connector needs no power, only to be switched on): its connector is switched
        // on if it was off
        try
        {
            var pw = Find<PowerableBlockComponent>(mine.Entity);
            if (pw != null && !pw.Enabled) { pw.Enabled = true; ModLog.Write($"gun dock: '{name}''s connector was switched off: switched on to connect"); }
        }
        catch { }
        LetGo("connecting it by its connector (Ctrl)");
        _job = new Job { Grid = mine.RootEntity, Mine = mine, Other = other, Name = name, StartAt = Now, Grids = group.Where(Live).ToList() };
        if (!_job.Grids.Contains(_job.Grid)) _job.Grids.Insert(0, _job.Grid);
        Hud.Post($"Connecting '{Hud.Name(name, 16)}'", Hud.Kind.Info);
        ModLog.Write($"gun dock: '{name}' let go by the gun to connect its connector to one on '{Name(other.RootEntity)}' ({(mine.WorldSpacePivotTransform.Position - other.WorldSpacePivotTransform.Position).Length():0.0} m apart): turned and moved until they face, then slid on");
    }

    /// <summary>While the gun holds a grid: told once a hold that one of its connectors has another in reach (only what the
    /// game's own connectors see, the one it shows ready: no look round the world, which Ctrl alone does).</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Hint(Session server)
    {
        if (!Hook() || !GridRobotics.Gravity.GravityLink.Holding) return;
        int id = GridRobotics.Gravity.GravityLink.HoldId;
        if (id == _hintedHold) return;
        var group = Held();
        if (group == null) return;
        var set = new HashSet<Entity>(group);
        foreach (var m in HeldConnectors(group, id))
        {
            try
            {
                if (Find<MechanicalBlockCounterpartDetectionComponent>(m.Entity)?.TryGetCounterpart() is ConnectorComponent seen && !set.Contains(seen.RootEntity) && OtherOk(m, seen))
                {
                    _hintedHold = id;
                    Hud.Post("Ctrl: connect it to the connector by it", Hud.Kind.Info);
                    return;
                }
            }
            catch { }
        }
    }

    /// <summary>The held grids' free connectors (read once a hold: a held ship can be thousands of blocks).</summary>
    static List<ConnectorComponent> HeldConnectors(List<Entity> group, int hold)
    {
        if (_heldCons != null && _heldConsHold == hold) return _heldCons.Where(c => c?.Entity != null && Live(c.Entity) && !c.IsConnected).ToList();
        var mine = new List<ConnectorComponent>();
        foreach (var g in group)
        {
            if (!Live(g)) continue;
            foreach (var blk in BlocksOf(g))
            {
                var c = Find<ConnectorComponent>(blk);
                if (c != null && Built(blk)) mine.Add(c);
            }
        }
        _heldCons = mine; _heldConsHold = hold;
        return mine.Where(c => !c.IsConnected).ToList();
    }
    static List<ConnectorComponent> _heldCons; static int _heldConsHold = -1;

    /// <summary>One of the held grids' free connectors and a free connector outside them near it: the game's own ready
    /// one first, else the nearest within Reach, facing each other within MaxAngle, of the same size.</summary>
    static (ConnectorComponent Mine, ConnectorComponent Other)? Pair(Session server, List<Entity> group, out string why)
    {
        why = null;
        var set = new HashSet<Entity>(group);
        var mine = HeldConnectors(group, HoldNow());
        if (mine.Count == 0) { why = "it has no free connector"; return null; }
        // the game's own: the one it shows ready for it
        foreach (var m in mine)
        {
            try
            {
                if (Find<MechanicalBlockCounterpartDetectionComponent>(m.Entity)?.TryGetCounterpart() is ConnectorComponent seen &&
                    !set.Contains(seen.RootEntity) && OtherOk(m, seen)) return (m, seen);
            }
            catch { }
        }
        // else the nearest facing it
        var here = group[0].Data.GetWorldTransform().Position;
        (ConnectorComponent, ConnectorComponent)? best = null;
        float bestScore = float.MaxValue;
        foreach (var o in Near(server, here, set))
        {
            if (!OtherOk(null, o)) continue;
            var po = o.WorldSpacePivotTransform;
            var fo = Fwd(po);
            foreach (var m in mine)
            {
                if (!m.IsAllowedCounterpart(o)) continue;
                var pm = m.WorldSpacePivotTransform;
                var gap = (Vector3)(po.Position - pm.Position);
                float d = gap.Length();
                if (d > Reach) continue;
                var fm = Fwd(pm);
                float ang = MathF.Acos(Math.Clamp(Vector3.Dot(fm, -fo), -1f, 1f));
                if (ang > MaxAngle) continue;
                if (d > 0.3f && (Vector3.Dot(fm, gap) < -0.5f * d || Vector3.Dot(fo, -gap) < -0.5f * d)) continue;   // (behind it)
                float score = d + 2f * ang;
                if (score < bestScore) { bestScore = score; best = (m, o); }
            }
        }
        if (best == null) why = $"no free connector of the same size within {Reach:0} m facing one of its own";
        return best;
    }

    static bool OtherOk(ConnectorComponent mine, ConnectorComponent o)
    {
        try
        {
            if (o == null || o.Entity == null || !Live(o.Entity) || o.IsConnected || !Built(o.Entity)) return false;
            var pw = Find<PowerableBlockComponent>(o.Entity);
            if (pw != null && !pw.Enabled) return false;
            return mine == null || mine.IsAllowedCounterpart(o);
        }
        catch { return false; }
    }

    /// <summary>The connectors on grids near a place, not of the held ones (each grid's list kept 5 s).</summary>
    static IEnumerable<ConnectorComponent> Near(Session server, Vector3D here, HashSet<Entity> skip)
    {
        var list = new List<ConnectorComponent>();
        foreach (var gr in server.GetEntitiesOfType<CubeGridComponent>().ToList())
        {
            if (skip.Contains(gr) || !Live(gr)) continue;
            if ((gr.Data.GetWorldTransform().Position - here).LengthSquared() > 600.0 * 600.0) continue;
            if (!GridConnectors.TryGetValue(gr, out var known) || Now - known.At > 30.0)
            {
                var cons = new List<ConnectorComponent>();
                foreach (var blk in BlocksOf(gr)) { var c = Find<ConnectorComponent>(blk); if (c != null) cons.Add(c); }
                GridConnectors[gr] = known = (Now, cons);
            }
            foreach (var c in known.List)
                if (c?.Entity != null && Live(c.Entity) && (c.Entity.Data.GetWorldTransform().Position - here).LengthSquared() < 120.0 * 120.0) list.Add(c);
        }
        if (GridConnectors.Count > 200) foreach (var k in GridConnectors.Where(kv => !Live(kv.Key)).Select(kv => kv.Key).ToList()) GridConnectors.Remove(k);
        return list;
    }

    // ---------- Ctrl looking at a connected connector: disconnected ----------
    /// <summary>Ctrl with the gun in hand and nothing held: the connector the player looks at (within 15 m), if it is
    /// connected, is disconnected. The game's own Disconnect wants the block powered.</summary>
    static void LookDisconnect(Session server, Vector3D from, Vector3 dir)
    {
        try
        {
            var physics = server.TryGet<Keen.VRage.Physics.IPhysics>();
            if (physics == null || dir.LengthSquared() < 1e-6f) return;
            dir = Vector3.Normalize(dir);
            using var hits = default(Keen.VRage.Library.Memory.Buffer<Keen.VRage.Physics.Queries.SweepQueryHit, Keen.VRage.Library.Memory.Inline1<Keen.VRage.Physics.Queries.SweepQueryHit>>);
            var args = new Keen.VRage.Core.Game.GameSystems.Queries.RayCastArgs { Position = from, Direction = dir * 15f };
            physics.CastRay(hits, in args, Keen.VRage.Physics.CollisionPreset.Closest);
            if (hits.Count == 0) return;
            Entity e = null;
            try { e = Entity.TryGetFromDataEntity(new Keen.VRage.DCS.Accessors.DEntityContext(server.Scene, hits[0].Body)); } catch { }
            var grid = e?.GetTopLevelParent() ?? e;
            if (grid == null || !Live(grid)) return;
            // the connected connector of that grid nearest the hit
            ConnectorComponent best = null; double bestD = 2.5 * 2.5;
            foreach (var blk in BlocksOf(grid))
            {
                var c = Find<ConnectorComponent>(blk);
                if (c == null || !c.IsConnected) continue;
                double d = (blk.Data.GetWorldTransform().Position - hits[0].Position).LengthSquared();
                if (d < bestD) { bestD = d; best = c; }
            }
            if (best == null) return;
            var other = best.ConnectedEntity;
            bool ok = other != null && best.TryDisconnect(other);
            if (!ok) { try { best.RequestDisconnect(); ok = !best.IsConnected; } catch { } }
            string name = Name(grid);
            Hud.Post(ok ? $"'{Hud.Name(name, 16)}' disconnected" : $"'{Hud.Name(name, 16)}': its connector wouldn't let go", ok ? Hud.Kind.Done : Hud.Kind.Warning);
            ModLog.Write($"gun dock: Ctrl looking at '{name}''s connected connector: {(ok ? "disconnected" : "it wouldn't let go")}");
        }
        catch (Exception e) { if (!_errLogged) { _errLogged = true; ModLog.Error("gun dock: disconnecting the connector looked at", e); } }
    }

    // ---------- lining up and connecting ----------
    static void Step(Session server)
    {
        var j = _job;
        double now = Now;
        if (!Live(j.Grid) || j.Mine?.Entity == null || !Live(j.Mine.Entity) || j.Other?.Entity == null || !Live(j.Other.Entity)) { End(j, "a connector or its grid is gone", false); return; }
        // taken by the gun again: it is the gun's
        var held = Held();
        if (held != null && held.Contains(j.Grid)) { _job = null; ModLog.Write($"gun dock: '{j.Name}' taken by the gun again: not connected"); return; }
        if (j.Mine.IsConnected) { End(j, null, true); return; }
        if (j.Other.IsConnected) { End(j, "the other connector is taken", false); return; }
        if (j.Mine.CanConnectTo(j.Other) && j.Mine.IsAlignedWellEnoughToConnectWith(j.Other))
        {
            j.Mine.TryConnect(j.Other);
            if (j.Mine.IsConnected) { End(j, null, true); return; }
        }
        if (now - j.StartAt > 25) { End(j, "it couldn't be lined up (something in the way?)", false); return; }
        Drive(j);
    }

    /// <summary>The held grid's velocities this tick: toward where its connector faces the other's (Standoff in front of
    /// it, then on it), and turned so they face; as the other's grid moves, it is kept up with.</summary>
    static void Drive(Job j)
    {
        var g = j.Grid;
        var gw = g.Data.GetWorldTransform();
        var pm = j.Mine.WorldSpacePivotTransform;
        var po = j.Other.WorldSpacePivotTransform;
        var fm = Fwd(pm); var fo = Fwd(po);
        var turn = FromTo(fm, -fo);
        var rotT = Quaternion.Normalize(turn * gw.Orientation);
        var pivotOff = Vector3.Transform((Vector3)(pm.Position - gw.Position), turn);
        float faceOff = MathF.Acos(Math.Clamp(Vector3.Dot(fm, -fo), -1f, 1f));
        // in front of it first, slid straight on once lined up there (so it never comes in from the side)
        var lineUp = po.Position + (Vector3D)(fo * Standoff);
        if (!j.Close && (pm.Position - lineUp).Length() < 0.15 && faceOff < 0.07f) { j.Close = true; ModLog.Write($"gun dock: '{j.Name}' lined up in front of the other connector: slid on"); }
        var pivotT = j.Close ? po.Position : lineUp;
        var originT = pivotT - (Vector3D)pivotOff;
        var com = g.Data.TryGet<RigidBodyMassProperties>(out var mp) ? mp.CenterOfMass : Vector3.Zero;
        var comNow = gw.Position + (Vector3D)Vector3.Transform(com, gw.Orientation);
        var comT = originT + (Vector3D)Vector3.Transform(com, rotT);
        var v = (Vector3)(comT - comNow) * Gain;
        float speed = v.Length(), most = j.Close ? 1.0f : MoveSpeed;
        if (speed > most) v *= most / speed;
        var d = Quaternion.Normalize(rotT * Quaternion.Conjugate(gw.Orientation));
        if (d.W < 0f) d = new Quaternion(-d.X, -d.Y, -d.Z, -d.W);
        var axis = new Vector3(d.X, d.Y, d.Z);
        float s = axis.Length();
        var w = s > 1e-6f ? axis / s * (2f * MathF.Atan2(s, d.W) * Gain) : Vector3.Zero;
        float spin = w.Length();
        if (spin > TurnSpeed) w *= TurnSpeed / spin;
        // the other's grid moving (a ship): kept up with
        try
        {
            var root = j.Other.RootEntity;
            if (root != null && root.Data.TryGet<RigidBodyData>(out var orb))
            {
                var ow = root.Data.GetWorldTransform();
                var ocom = root.Data.TryGet<RigidBodyMassProperties>(out var omp) ? ow.Position + (Vector3D)Vector3.Transform(omp.CenterOfMass, ow.Orientation) : ow.Position;
                v += orb.LinearVelocity + Vector3.Cross(orb.AngularVelocity, (Vector3)(comNow - ocom));
                w += orb.AngularVelocity;
            }
        }
        catch { }
        // the whole assembly moved as one (the connector was on a powered-down mech's head, hinged to 14 other grids lying
        // on the deck; the head alone, driven, dragged at them through its hinges and never got there)
        foreach (var gi in j.Grids ?? new List<Entity> { g })
        {
            try
            {
                if (!Live(gi) || !gi.Data.TryGet<RigidBodyData>(out var rb)) continue;
                var giw = gi.Data.GetWorldTransform();
                var gcom = gi.Data.TryGet<RigidBodyMassProperties>(out var gm) ? giw.Position + (Vector3D)Vector3.Transform(gm.CenterOfMass, giw.Orientation) : giw.Position;
                rb.LinearVelocity = v + Vector3.Cross(w, (Vector3)(gcom - comNow));
                rb.AngularVelocity = w;
                gi.Data.Set(rb);
            }
            catch { }
        }
    }

    static void End(Job j, string why, bool ok)
    {
        _job = null;
        if (ok)
        {
            Hud.Post($"'{Hud.Name(j.Name, 16)}' connected", Hud.Kind.Done);
            ModLog.Write($"gun dock: '{j.Name}' connected to '{Name(j.Other?.RootEntity)}' ({Now - j.StartAt:0.0} s after Ctrl)");
            return;
        }
        // (it stops where it is: not left drifting on what it was being moved with)
        foreach (var gi in j.Grids ?? new List<Entity> { j.Grid })
            try { if (Live(gi) && gi.Data.TryGet<RigidBodyData>(out var rb)) { rb.LinearVelocity = Vector3.Zero; rb.AngularVelocity = Vector3.Zero; gi.Data.Set(rb); } } catch { }
        Hud.Post($"'{Hud.Name(j.Name, 16)}' not connected: {why}", Hud.Kind.Warning);
        ModLog.Write($"gun dock: '{j.Name}' not connected: {why}");
    }

    // ---------- small helpers ----------
    static double Now => System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;

    static Vector3 Fwd(WorldTransform t) => Vector3.Normalize(Vector3.Transform(Vector3.Forward, t.Orientation));

    /// <summary>The shortest turn taking direction a to b.</summary>
    static Quaternion FromTo(Vector3 a, Vector3 b)
    {
        a = Vector3.Normalize(a); b = Vector3.Normalize(b);
        float c = Math.Clamp(Vector3.Dot(a, b), -1f, 1f);
        if (c > 0.99999f) return Quaternion.Identity;
        var axis = Vector3.Cross(a, b);
        if (axis.LengthSquared() < 1e-8f) axis = MathF.Abs(a.X) < 0.9f ? Vector3.Cross(a, Vector3.Right) : Vector3.Cross(a, Vector3.Up);
        return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.Acos(c));
    }

    static string Name(Entity grid)
    {
        try { return grid?.TryGet<CubeGridComponent>()?.DisplayName.ToString() ?? "a grid"; } catch { return "a grid"; }
    }

    static bool Built(Entity blk)
    {
        try { return Find<FunctionalBlockComponent>(blk)?.Functional ?? true; } catch { return true; }
    }

    static List<Entity> BlocksOf(Entity grid) =>
        grid.TryGet<HierarchyComponent>()?.Children?.Where(c => c.TryGet<CubeBlockComponent>() != null).ToList() ?? new List<Entity>();

    static T Find<T>(Entity e) where T : Component
    {
        if (e == null || e.Components.IsDefault) return null;
        foreach (var c in e.Components) if (c is T t) return t;
        return null;
    }

    static bool Live(Entity e)
    {
        try
        {
            if (e == null) return false;
            var scene = e.Scene;
            return scene != null && Keen.VRage.DCS.Signals.EntityInternalSignalsApi.Constructed(e) && scene.IsEntityAlive(e.DEntity);
        }
        catch { return false; }
    }
}
