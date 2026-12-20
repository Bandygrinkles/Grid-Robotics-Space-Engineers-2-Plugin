using System;
using System.Collections.Generic;
using System.Linq;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.Movement;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>A connector on a mech or robot.</summary>
sealed class BodyConnector
{
    public Entity Block; public ConnectorComponent Comp; public int Part;
    public MechanicalBlockCounterpartAlignmentComponent Align;      // the game's own pull onto a connector in reach
    public MechanicalBlockCounterpartDetectionComponent Detect;     // ... and what it sees in reach
    public double AskedAt = -100;
    public long ConnectedSeen = -1;                                 // the frame it was first seen connected (-1: not): GridNpcTies.cs
}

/// <summary>
/// Connectors on a mech or robot. The game's own connector is used: its reach (3 m, facing the other within 45 degrees)
/// and its connection, which joins the two grids in one motion and their conveyors in one network. (Its own alignment, a
/// motor that pulls two grids on the physics together, isn't: the body is slid there by the mod, then connected.)
/// - Parked (P, the pad's Stay, or standing by with no Mecha Brain) with one of its connectors in reach of a free
///   connector of the player's, and no foot's landing gear holding it, it docks: it is slid until the two meet, they
///   connect, and on a ship its grids go onto the physics in the same tick (RideStart: its joints held). It rides along,
///   inert, until it is unparked: then it disconnects first, and walks again once none of its grids is in a shared
///   motion (GridNpcTies.cs). Docked to a station it stands where it connected.
/// - Gathering, back at its drop-off with a free connector of the player's nearby: it walks to where its own connector
///   meets that one, turns to face it, docks, and what it mined goes through the connection into that grid's
///   containers; then it undocks and goes out again. With none it can reach, it unloads as before (containers within
///   15 m of its drop-off).
/// The player's own mechs only: a hostile one docks with nothing. A connector is never a joint of the body (Analyze
/// leaves them out: a docked mech switched on would have taken the ship it is docked to for one of its limbs).
/// </summary>
public static partial class GridNpc
{
    static bool DockOn => Tuning.B("grid_npc_connectors", true);
    static readonly AlignmentLimits DockReach = AlignmentLimits.From(new AlignmentLimitsArgs
        { MaxDistance = 3, MaxForwardAngle = 45, DetectOppositeFacing = true, MustFaceEachOther = true, MaxFacingEachOtherPenetration = 0.25 });
    static bool _dockErrLogged, _dockSteerLogged;

    enum DockStep { None, Walk, Line, Docked }

    sealed partial class Body
    {
        public List<BodyConnector> Connectors = new();
        public double DockWantedAt = -100;                       // when its job last asked for it to dock (its drop-off)
        public bool Docking, DockedLogged;                       // on the physics, being pulled in; connected (told once)
        public double DockSince = -100, DockGaveUpAt = -100;
        public List<ConnectorComponent> DockCands; public double DockCandsAt = -100;   // free connectors of the player's about it
        // lining up at its drop-off: the place its feet must stand and the way it must face for its connector to meet the other
        public bool DockSpotOk; public Vector3D DockSpotPos; public Vector3 DockSpotFace = Vector3.Forward; public double DockSpotAt = -100;
        public double DropDockSince = -100, DropDockOffUntil = -100;
        // docking now: its connector, the one it slides onto, when it last stepped; docked to a station: where it is held
        public BodyConnector DockUse; public ConnectorComponent DockOther; public double DockSlideAt = -100; public WorldTransform? DockHold; public bool DockRedoLogged;
        public bool DockSteering; public Vector3D? DockSteerSpot; public Vector3 DockSteerFace = Vector3.Forward; public double DockSteerAt = -100;
    }

    /// <summary>A body's connectors (found with its guns and gears).</summary>
    static void MakeConnectors(Body b, List<(Entity Block, ConnectorComponent Comp, int Part)> found)
    {
        b.Connectors.Clear();
        foreach (var (blk, comp, i) in found)
        {
            var c = new BodyConnector { Block = blk, Comp = comp, Part = i };
            try { c.Align = Find<MechanicalBlockCounterpartAlignmentComponent>(blk); } catch { }
            try { c.Detect = Find<MechanicalBlockCounterpartDetectionComponent>(blk); } catch { }
            b.Connectors.Add(c);
        }
        if (b.Connectors.Count > 0)
            ModLog.Write($"grid npcs: '{b.Design.Name}' has {b.Connectors.Count} connector(s) ({string.Join(", ", b.Connectors.Select(c => Role(b.Parts[c.Part])).Distinct())}){(b.Ally ? ": parked in reach of a free connector of yours it docks and rides along; gathering, it docks at its drop-off to unload" : " (a hostile one: it docks with nothing)")}");
    }

    /// <summary>A part fell off: its connectors go with it.</summary>
    static void DropConnectors(Body b, int part) => b.Connectors.RemoveAll(c => c.Part == part);

    /// <summary>A connector asked to let go (the game's own way; switched off, it is disconnected all the same).</summary>
    static void Undock(BodyConnector c, double now)
    {
        c.AskedAt = now;
        try { c.Align?.RequestStopAligning(); } catch { }
        try
        {
            if (!c.Comp.IsConnected) return;
            c.Comp.RequestDisconnect();
            var other = c.Comp.ConnectedEntity;
            if (c.Comp.IsConnected && other != null) c.Comp.TryDisconnect(other);
        }
        catch (Exception e) { if (!_dockErrLogged) { _dockErrLogged = true; ModLog.Error("grid npc: disconnecting a connector", e); } }
    }

    /// <summary>Does the body want to dock (or stay docked) now?</summary>
    static bool DockWant(Body b, double now) =>
        // (parked by its pilot's P at its controls, as its feet are: nothing else docks it by itself, a Mecha Brain's
        // drop-off aside.)
        DockOn && b.Ally && b.Connectors.Count > 0 && ((b.Parked && b.FeetPark) || now - b.DockWantedAt < 2.0)
        && !b.Flying && !b.Legless && !b.RideStopWanted && now >= b.LockHoldOff;

    /// <summary>Is a connector holding it (connected), or is it being pulled in to one?</summary>
    static bool DockHolds(Body b) => b.Docking || b.Connectors.Any(c => Live(c.Block) && Connected(c.Comp));

    /// <summary>The free connectors of the player's about a body (looked for every 5 s while it wants one).</summary>
    static List<ConnectorComponent> NearConnectors(Session server, Body b, double now)
    {
        if (b.DockCands != null && now - b.DockCandsAt < 5.0) return b.DockCands;
        var list = new List<ConnectorComponent>();
        b.DockCands = list; b.DockCandsAt = now;
        try
        {
            var here = b.LastAt.Position;
            foreach (var gr in server.GetEntitiesOfType<CubeGridComponent>().ToList())
            {
                if (!Live(gr) || BodyGrids.Contains(gr) || GkGrids.Contains(gr)) continue;
                if ((gr.Data.GetWorldTransform().Position - here).LengthSquared() > 700.0 * 700.0 || !FriendlyGrid(server, b, gr)) continue;
                foreach (var blk in BlocksOf(gr))
                {
                    if ((blk.Data.GetWorldTransform().Position - here).LengthSquared() > 90.0 * 90.0) continue;
                    var con = Find<ConnectorComponent>(blk);
                    if (con != null) list.Add(con);
                }
            }
        }
        catch (Exception e) { if (!_dockErrLogged) { _dockErrLogged = true; ModLog.Error("grid npc: looking for connectors to dock with", e); } }
        return list;
    }

    static bool CounterpartOk(Body b, BodyConnector mine, ConnectorComponent other)
    {
        try
        {
            if (other == null || other == mine.Comp || other.Entity == null || !Live(other.Entity) || other.IsConnected) return false;
            var root = other.RootEntity;
            if (root == null || !Live(root) || BodyGrids.Contains(root)) return false;
            return mine.Comp.IsAllowedCounterpart(other);
        }
        catch { return false; }
    }

    /// <summary>A free connector of the player's within the game's own reach of one of the body's (3 m, each facing the
    /// other within 45 degrees): what the game's own detection sees (awake once it is on the physics), else looked for here.</summary>
    static ConnectorComponent CounterpartOf(Session server, Body b, BodyConnector mine, double now)
    {
        try
        {
            if (mine.Detect?.TryGetCounterpart() is ConnectorComponent seen && CounterpartOk(b, mine, seen) && FriendlyGrid(server, b, seen.RootEntity)) return seen;
        }
        catch { }
        try
        {
            var pm = mine.Comp.WorldSpacePivotTransform;
            foreach (var other in NearConnectors(server, b, now))
            {
                if (!CounterpartOk(b, mine, other)) continue;
                var po = other.WorldSpacePivotTransform;
                if (DockReach.AreWithinLimits(in pm, in po)) return other;
            }
        }
        catch (Exception e) { if (!_dockErrLogged) { _dockErrLogged = true; ModLog.Error("grid npc: a connector's reach", e); } }
        return null;
    }

    /// <summary>
    /// Wanting to dock with a free connector in reach, the body is slid (moved by the mod, as when it walks) until its
    /// connector meets the other within the game's own limits; then the two are connected and, on a loose grid, its grids
    /// go onto the physics in the same tick (riding: RideStart), as a foot's lock does it. Not wanting to: it
    /// disconnects, and its ride ends once none of its grids is in a shared motion (GridNpcTies.cs). The look for a
    /// counterpart every 10 ticks, the slide each tick. (first it went onto the physics with nothing holding it, to be
    /// pulled in by the game's own alignment: a body put on the physics so on a ship's floor was thrown about before
    /// anything held it. And a foot's lock comes first: locked, its connector isn't pulled anywhere.)
    /// </summary>
    static void ConnectorTick(Session server, Body b, double now)
    {
        if (b.Connectors.Count == 0) return;
        bool look = _frame % 10 == 5;
        if (!look && !b.Docking && !b.DockHold.HasValue) return;
        var mine = b.Connectors.Where(c => Live(c.Block) && !b.Detached[c.Part]).ToList();
        if (mine.Count == 0) { b.Docking = false; b.DockHold = null; return; }
        string name = $"'{Hud.Name(b.Design.Name, 14)}'";
        var joined = mine.FirstOrDefault(c => Connected(c.Comp));
        if (!DockWant(b, now))
        {
            b.Docking = false; b.DockUse = null; b.DockOther = null; b.DockHold = null;
            if (!look) return;
            foreach (var c in mine)
                if (Connected(c.Comp) && TieSettled(c.ConnectedSeen, c.Block) && now - c.AskedAt > 0.25) { Undock(c, now); b.TiesChangedAt = now; }
            if (joined != null && b.DockedLogged) { b.DockedLogged = false; Notices.Enqueue($"{name} undocks"); ModLog.Write($"grid npcs: a '{b.Design.Name}' disconnects its connector (it walks again once none of its grids is in a shared motion)"); }
            bool feetHold = b.FootGears.Any(f => Live(f.Block) && Locked(f.Comp)) && (b.FeetPark || b.ShipHold) && b.Parked && !b.Flying && !b.Legless;
            if (b.Riding && !feetHold) RideStop(b, kinematic: true);   // (once nothing of it shares a motion: GridNpcTies.cs)
            return;
        }
        if (joined != null)
        {
            b.Docking = false;
            Entity root = null;
            try { root = joined.Comp.GetConnectedRoot(); } catch { }
            bool loose = LooseGrid(root);
            if (loose && !b.Riding)
            {
                // connected to a ship while the mod still moves it (a save, its own Connect pressed): the connector the mod
                // moves would hold the ship still. Disconnected; it docks again, onto the physics in the same tick
                if (look && TieSettled(joined.ConnectedSeen, joined.Block) && now - joined.AskedAt > 0.25)
                {
                    Undock(joined, now); b.TiesChangedAt = now;
                    if (!b.DockRedoLogged) { b.DockRedoLogged = true; ModLog.Write($"grid npcs: a '{b.Design.Name}''s connector was connected to a ship while the mod still moved it: disconnected, to dock again as its grids go onto the physics"); }
                }
                return;
            }
            // docked to a station (not riding): held exactly where it connected
            if (!loose && !b.Riding && b.DockHold.HasValue) CarryNpc(b, b.DockHold.Value);
            if (!b.DockedLogged)
            {
                b.DockedLogged = true;
                string onto = "?";
                try { onto = root?.TryGet<CubeGridComponent>()?.DisplayName.ToString() ?? "?"; } catch { }
                Notices.Enqueue(b.Riding ? $"{name} docks: it rides along" : $"{name} docks");
                ModLog.Write($"grid npcs: a '{b.Design.Name}' is docked by its connector to '{onto}' (the game's own connection: their conveyors are joined; {(b.Riding ? "it rides along on the physics, inert" : "it stands where it connected")}, until it is unparked)");
            }
            if (b.Riding && look && _frame % 30 == 5) HoldJoints(b);
            return;
        }
        b.DockHold = null;
        // its feet park it (a foot's landing gear locked: it stands or rides by that): its connector isn't pulled anywhere
        if (b.Riding || b.FootGears.Any(f => Live(f.Block) && Locked(f.Comp))) { b.Docking = false; return; }
        if (look)
        {
            // a free connector of the player's in reach of one of its own
            b.DockUse = null; b.DockOther = null;
            foreach (var c in mine)
            {
                var o = CounterpartOf(server, b, c, now);
                if (o != null) { b.DockUse = c; b.DockOther = o; break; }
            }
            if (b.DockUse == null) { b.Docking = false; return; }
            if (!b.Docking)
            {
                if (now - b.DockGaveUpAt < 10) return;
                b.Docking = true; b.DockSince = now; b.DockSlideAt = now;
                ModLog.Write($"grid npcs: a '{b.Design.Name}' slides its connector onto a free one of the player's in reach ({(float)(b.DockUse.Comp.WorldSpacePivotTransform.Position - b.DockOther.WorldSpacePivotTransform.Position).Length():0.0} m off)");
            }
        }
        if (!b.Docking || b.DockUse == null || b.DockOther == null) return;
        var use = b.DockUse; var other = b.DockOther;
        bool gone = true;
        try { gone = !Live(use.Block) || other.Entity == null || !Live(other.Entity) || other.IsConnected; } catch { }
        if (gone) { b.Docking = false; return; }
        if (now - b.DockSince > 12) { DockGiveUp(b, mine, now, name, false, "its connector didn't meet the other in 12 s"); return; }
        bool met = false;
        try { met = use.Comp.CanConnectTo(other) && use.Comp.IsAlignedWellEnoughToConnectWith(other); } catch { }
        if (!met) { DockSlide(b, use, other, now); return; }
        // met: connected, and on a loose grid onto the physics in the same tick (none of its grids in a shared motion)
        if (!MayChangeMotion(b, now) || server.TryGet<IPhysics>() == null || b.Detached[0] || !Live(b.Grids[0])) return;
        Entity onto2 = null;
        try { onto2 = other.RootEntity; } catch { }
        if (onto2 == null || !Live(onto2)) { b.Docking = false; return; }
        use.AskedAt = now; b.TiesChangedAt = now;
        try { use.Comp.TryConnect(other); }
        catch (Exception e) { if (!_dockErrLogged) { _dockErrLogged = true; ModLog.Error("grid npc: connecting a connector", e); } }
        if (!Connected(use.Comp)) return;   // (tried again from its next tick, until it gives up)
        b.Docking = false;
        if (LooseGrid(onto2)) RideStart(server, b, onto2);
        else b.DockHold = b.Npc.Data.GetWorldTransform();
    }

    /// <summary>
    /// A step of the slide: the body turned about its own up until its connector's front is opposite the other's, and
    /// moved until the two pivots meet (0.7 rad/s, 1.5 m/s at most), its NPC carried there (the body is posed on it).
    /// </summary>
    static void DockSlide(Body b, BodyConnector use, ConnectorComponent other, double now)
    {
        float dt = (float)Math.Clamp(now - b.DockSlideAt, 1.0 / 240, 0.05);
        b.DockSlideAt = now;
        try
        {
            var pm = use.Comp.WorldSpacePivotTransform;
            var po = other.WorldSpacePivotTransform;
            var npc = b.Npc.Data.GetWorldTransform();
            var up = Vector3.Transform(Vector3.Up, npc.Orientation);
            var front = Vector3.Transform(Vector3.Forward, pm.Orientation);
            var want = -Vector3.Transform(Vector3.Forward, po.Orientation);
            front -= up * Vector3.Dot(front, up); want -= up * Vector3.Dot(want, up);
            float yaw = 0f;
            if (front.LengthSquared() > 1e-4f && want.LengthSquared() > 1e-4f)
            {
                front = Vector3.Normalize(front); want = Vector3.Normalize(want);
                yaw = MathF.Atan2(Vector3.Dot(up, Vector3.Cross(front, want)), Vector3.Dot(front, want));
            }
            yaw = Math.Clamp(yaw, -0.7f * dt, 0.7f * dt);
            var turn = Quaternion.CreateFromAxisAngle(up, yaw);
            // (turned about its NPC's feet: its connector's pivot goes round with it; then moved toward the other's)
            var pivot = npc.Position + (Vector3D)Vector3.Transform((Vector3)(pm.Position - npc.Position), turn);
            var gap = (Vector3)(po.Position - pivot);
            float len = gap.Length(), step = 1.5f * dt;
            if (len > step) gap *= step / len;
            CarryNpc(b, new WorldTransform(npc.Position + (Vector3D)gap, Quaternion.Normalize(turn * npc.Orientation)));
        }
        catch (Exception e) { if (!_dockErrLogged) { _dockErrLogged = true; ModLog.Error("grid npc: sliding onto a connector", e); } }
    }

    static void DockGiveUp(Body b, List<BodyConnector> mine, double now, string name, bool feetLocked, string why)
    {
        foreach (var c in mine) try { c.Align?.RequestStopAligning(); } catch { }
        b.Docking = false; b.DockGaveUpAt = now; b.DropDockOffUntil = now + 120;
        Notices.Enqueue($"{name} couldn't dock");
        ModLog.Write($"grid npcs: a '{b.Design.Name}' couldn't dock ({why}){(feetLocked ? "; its feet hold it where it is" : ": it walks again")}");
        if (b.Riding && !feetLocked) RideStop(b, kinematic: true);
    }

    // ================= at its drop-off: lined up with a connector of the player's, docked, unloaded =================
    /// <summary>
    /// Where the body must stand, and which way it must face, for one of its connectors to meet a free connector of the
    /// player's within 40 m of a place: the pair whose meeting needs the shortest walk. The body turns about its own up
    /// only, and stays on the ground it stands on: a pair that would need it more than 2 m higher or lower, or a
    /// connector facing up or down, is left out.
    /// </summary>
    static bool FindDockSpot(Session server, Body b, Vector3D near, double now, out Vector3D spot, out Vector3 face)
    {
        spot = default; face = Vector3.Forward;
        try
        {
            var at = b.LastAt;
            var up = Vector3.Transform(Vector3.Up, at.Orientation);
            var ahead = Vector3.Transform(Vector3.Forward, at.Orientation);
            double best = double.MaxValue;
            foreach (var mine in b.Connectors)
            {
                if (!Live(mine.Block) || b.Detached[mine.Part] || Connected(mine.Comp)) continue;
                var pm = mine.Comp.WorldSpacePivotTransform;
                var fm = pm.Orientation.GetForward();
                var fmFlat = fm - up * Vector3.Dot(fm, up);
                if (fmFlat.Length() < 0.5f) continue;
                foreach (var other in NearConnectors(server, b, now))
                {
                    if (!CounterpartOk(b, mine, other)) continue;
                    var po = other.WorldSpacePivotTransform;
                    if ((po.Position - near).LengthSquared() > 40.0 * 40.0) continue;
                    var fo = po.Orientation.GetForward();
                    var foFlat = fo - up * Vector3.Dot(fo, up);
                    if (foFlat.Length() < 0.5f || MathF.Abs(Vector3.Dot(fm, up) + Vector3.Dot(fo, up)) > 0.6f) continue;
                    var from = Vector3.Normalize(fmFlat); var to = -Vector3.Normalize(foFlat);
                    float yaw = MathF.Atan2(Vector3.Dot(up, Vector3.Cross(from, to)), Vector3.Dot(from, to));
                    var turn = Quaternion.CreateFromAxisAngle(up, yaw);
                    var rel = Vector3.Transform((Vector3)(pm.Position - at.Position), turn);
                    var want = po.Position + (Vector3D)(fo * 0.5f) - (Vector3D)rel;   // (its connector half a metre off the other's face: the game pulls it in from there)
                    float dh = Vector3.Dot((Vector3)(want - at.Position), up);
                    if (MathF.Abs(dh) > 1.0f) continue;   // (its connector must be about as high as the other: the game pulls it in sideways, it does not lift it)
                    want -= (Vector3D)(up * dh);
                    double score = (want - at.Position).Length() + MathF.Abs(dh) * 4.0;
                    if (score >= best) continue;
                    best = score; spot = want;
                    var f = Vector3.Transform(ahead, turn); f -= up * Vector3.Dot(f, up);
                    face = f.LengthSquared() > 1e-6f ? Vector3.Normalize(f) : ahead;
                }
            }
            return best < double.MaxValue;
        }
        catch (Exception e) { if (!_dockErrLogged) { _dockErrLogged = true; ModLog.Error("grid npc: where to stand to dock", e); } return false; }
    }

    /// <summary>
    /// Gathering, back at its drop-off (GatherErrand): what its connectors make of it. None: the plain drop-off (no
    /// connector, none of the player's nearby, or it gave up). Walk: on to `goal`, where it will line up. Line: standing,
    /// being lined up, pulled in. Docked: connected, to be unloaded through it.
    /// </summary>
    static DockStep DropDockStep(Session server, Body b, Vector3D pos, Vector3D dropAt, double now, out Vector3D goal)
    {
        goal = pos;
        if (!DockOn || !b.Ally || b.Connectors.Count == 0) return DockStep.None;
        if (b.Connectors.Any(c => Live(c.Block) && !b.Detached[c.Part] && Connected(c.Comp))) { b.DockWantedAt = now; return DockStep.Docked; }
        if (now < b.DropDockOffUntil || (pos - dropAt).Length() > 80) return DockStep.None;
        if (b.Riding) { b.DockWantedAt = now; return DockStep.Line; }   // (pulled in by the game's alignment)
        if (now - b.DockSpotAt > 1.0) { b.DockSpotAt = now; b.DockSpotOk = FindDockSpot(server, b, dropAt, now, out b.DockSpotPos, out b.DockSpotFace); }
        if (!b.DockSpotOk) return DockStep.None;
        if (b.DropDockSince < 0)
        {
            b.DropDockSince = now;
            ModLog.Write($"grid npcs: a '{b.Design.Name}' (gather) has a connector and a free one of yours is by its drop-off: it lines up with it ({(b.DockSpotPos - pos).Length():0.0} m to where its connector meets it) to unload through it");
        }
        if (now - b.DropDockSince > 75)
        {
            b.DropDockOffUntil = now + 120; b.DropDockSince = -1;
            ModLog.Write($"grid npcs: a '{b.Design.Name}' (gather) couldn't get its connector to yours in 75 s: it unloads into the containers by its drop-off instead");
            return DockStep.None;
        }
        if (Level(b, pos, b.DockSpotPos) > 6) { goal = b.DockSpotPos; return DockStep.Walk; }   // (its own path brings it near)
        // near: steered straight onto the place and turned to face; it docks once its connector is in the game's reach
        DockSteerTo(b, b.DockSpotPos, b.DockSpotFace, now);
        b.DockWantedAt = now;
        return DockStep.Line;
    }

    /// <summary>Its drop-off is done with (unloaded, or given up): it undocks, and lines up anew next time.</summary>
    static void DropDockEnd(Body b)
    {
        b.DockWantedAt = -100; b.DropDockSince = -1; b.DockSpotOk = false;
    }

    /// <summary>Asked each look while it lines up: steered straight (its own AI resting) onto a place, facing a way.</summary>
    static void DockSteerTo(Body b, Vector3D spot, Vector3 face, double now)
    {
        b.DockSteerSpot = spot; b.DockSteerFace = face; b.DockSteerAt = now;
        if (b.DockSteering) return;
        b.DockSteering = true;
        try { Find<Keen.VRage.AI.BehaviorTree.Components.BehaviorTreeComponent>(b.Npc)?.Stop(); } catch { }
        var mv = b.Npc.TryGet<Keen.Game2.Simulation.GameSystems.AI.AIMovementComponent>();
        try { mv?.ClearFacingOverride(); } catch { }
        try { mv?.Stop(); } catch { }
        if (!_dockSteerLogged) { _dockSteerLogged = true; ModLog.Write($"grid npcs: a '{b.Design.Name}' is steered onto the place where its connector meets yours, and turned to face it (its own AI rests meanwhile)"); }
    }

    /// <summary>Each tick while it lines up: toward the place, slower as it comes up to it; near, turned the way its
    /// connector must face. Ends when it is no longer asked for (half a second), or it rides, flies, parks or is piloted.</summary>
    static void DockSteerTick(Body b, double now)
    {
        if (!b.DockSteering) return;
        if (now - b.DockSteerAt > 0.5 || !b.DockSteerSpot.HasValue || b.Piloted || b.Legless || b.Flying || b.Riding || b.Parked || b.Mindless) { EndDockSteer(b); return; }
        var at = b.Npc.Data.GetWorldTransform();
        var up = Vector3.Transform(Vector3.Up, at.Orientation);
        var rel = (Vector3)(b.DockSteerSpot.Value - at.Position); rel -= up * Vector3.Dot(rel, up);
        float d = rel.Length();
        var stick = Vector3.Zero;
        if (d > 0.3f)
        {
            var local = Vector3.Transform(rel / d, Quaternion.Inverse(at.Orientation)); local.Y = 0;
            float big = MathF.Max(MathF.Abs(local.X), MathF.Abs(local.Z));
            float pace = MathF.Min(b.StickMax, b.WalkStick) * Math.Clamp(d / 3f, 0.3f, 1f);
            if (big > 1e-4f) stick = local / big * pace;
        }
        var face = d < 4f || d < 0.1f ? b.DockSteerFace : rel / d;
        float yaw = 0;
        var lf = Vector3.Transform(face, Quaternion.Inverse(at.Orientation));
        if (lf.X * lf.X + lf.Z * lf.Z > 1e-4f)
        {
            float off = MathF.Atan2(lf.X, -lf.Z);   // + to the right (the game's own turn)
            float size = Math.Max(1f, b.Design.Height / 1.8f);
            float perTick = MathF.Max(0.5f, 1.4f / MathF.Sqrt(size)) / 60f;
            if (MathF.Abs(off) > 0.02f) yaw = Math.Clamp(off, -perTick, perTick);
        }
        try { b.Npc.Data.Set(new ControlData { Movement = stick, Rotation = new Vector3(0, yaw, 0) }); } catch { }
    }

    static void EndDockSteer(Body b)
    {
        if (!b.DockSteering) return;
        b.DockSteering = false; b.DockSteerSpot = null;
        try { if (!b.Riding && !b.Flying) b.Npc.Data.Set(new ControlData()); } catch { }
        var mv = b.Npc.TryGet<Keen.Game2.Simulation.GameSystems.AI.AIMovementComponent>();
        try { mv?.ClearFacingOverride(); } catch { }
        try { mv?.Stop(); } catch { }
        if (b.Piloted || b.Held || NoBrain(b)) return;
        var tree = Find<Keen.VRage.AI.BehaviorTree.Components.BehaviorTreeComponent>(b.Npc);
        try { if (tree != null) TreePaused?.SetValue(tree, false); } catch (Exception e) { ModLog.Error("grid npc: waking its AI after lining up to dock", e); }
    }
}
