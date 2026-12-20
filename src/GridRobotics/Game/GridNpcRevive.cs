using System;
using System.Collections.Generic;
using System.Linq;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Pilotable;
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
/// Mechs and robots saved with the world come back as they were. Their grids load as a frozen body: no NPC drives them any
/// more. From the first look at the world they are held where they stand (off the physics: nothing of them falls), and
/// once the ground under one is there (a ray from over it down finds it; or, with the player close by and nothing found in
/// 30 s, it was saved in the air) it is put back together where it stands exactly as one switched back on after a load is
/// (WakeUp): stood as its joints say on the ground under it, its grids flying together with the reassembly's lightning and
/// sparks, then an NPC again, the player's, with its own animations and program (their tags are kept in its main grid's
/// name, "... [rig 2] [job 1] (body)"). A hostile one (its owner the player's enemy: an NPC Spawner's) is removed as
/// before; one with no legs and no gun left is handed back as a powered-down grid. A body powered down and saved so ("...
/// (powered down)") is held the same way, and once the ground under it is there it is given back to the physics as the
/// powered-down grid it is: pulled about in the save (its joints apart, their axes turned off each other: a save from
/// before bodies were saved standing as built), its grids are first set back on their joints, standing as its joints say.
/// Given to the physics as it came back, the game's joints flung such a body apart in their first steps (the log, at an
/// older save: joints 312 m apart seven seconds in, then 1953 m). One in a shared motion (docked, a gear locked) is left
/// to the physics as it is.
/// </summary>
public static partial class GridNpc
{
    sealed class Revival
    {
        public Entity Main; public List<Entity> Grids; public string Name; public int RigTag, JobTag; public double Since; public bool WaitLogged;
        public bool PoweredDown;   // saved powered down: held, set back on its joints, then a powered-down grid again (no NPC)
    }

    const string WreckSuffix = " (wreck)";   // a destroyed body's main grid: a plain grid from then on

    /// <summary>
    /// A body saved with the world that is a wreck: no leg, no arm and no head left on it. Named a wreck and given back to
    /// the physics as it lies. True: done.
    /// </summary>
    static bool WreckLeft(Session server, Revival r)
    {
        Design d; List<MechanicalBlockComponent> joints;
        try { (d, _) = Analyze(server, r.Main, r.Name, out joints, quiet: true); } catch { return false; }
        if (d.Parts.Any(p => p.Limb is "leg" or "arm" or "head")) return false;
        // (a design with no limbs by design, a tower or a wheeled robot, has a gun or a seat: not a wreck; a bare piece has neither)
        foreach (var g in r.Grids)
            if (Live(g))
                foreach (var b in BlocksOf(g))
                    if (Find<ProjectileWeaponBaseComponent>(b) != null || Find<SeatComponent>(b) != null || Find<CockpitComponent>(b) != null) return false;
        string tags = (r.RigTag > 0 ? $" [rig {r.RigTag}]" : "") + (r.JobTag > 0 ? $" [job {r.JobTag}]" : "");
        try { r.Main.TryGet<CubeGridComponent>().DisplayName = new Keen.VRage.Library.Localization.LocalizableText(r.Name + tags + WreckSuffix); } catch { }
        WreckOff(r.Grids, still: true);   // (its thrusters and gyroscopes off, at rest: it does nothing of its own, GridNpcSteady.cs)
        foreach (var g in r.Grids) try { if (Live(g)) SimulateAgain(g); } catch { }
        WreckClearLater(r.Grids, joints, r.Name);
        ModLog.Write($"grid npcs: a '{r.Name}' saved with the world has no leg, arm or head left ({r.Grids.Count} grid(s)): a wreck, never put back together, cleared in {WreckLieSeconds:0} s");
        return true;
    }

    /// <summary>How long a destroyed grid NPC lies before its grids are removed.</summary>
    const double WreckLieSeconds = 8.0;

    /// <summary>A wreck's grids and joints, to be cleared at a frame (its pieces removed one by one, as a body's are).</summary>
    sealed class WreckClear { public List<Entity> Grids; public List<MechanicalBlockComponent> Joints; public long Due; public string Name; }
    static readonly List<WreckClear> WreckClears = new();   // simulation thread

    static void WreckClearLater(List<Entity> grids, List<MechanicalBlockComponent> joints, string name)
    {
        if (grids == null || grids.Count == 0) return;
        WreckClears.Add(new WreckClear { Grids = new List<Entity>(grids), Joints = joints ?? new(), Due = _frame + (long)(WreckLieSeconds * 60), Name = name ?? "Grid NPC" });
    }

    /// <summary>Each tick: wrecks whose time has come are let go of (joints, gears, connectors) and their grids removed one
    /// by one (RemoveDying).</summary>
    static void ClearWrecks(Session server)
    {
        for (int i = WreckClears.Count - 1; i >= 0; i--)
        {
            var w = WreckClears[i];
            if (w.Due > _frame) continue;
            WreckClears.RemoveAt(i);
            int freed = 0, left = 0;
            foreach (var j in w.Joints)
                try { if (j != null && Alive(server, j.Entity) && j.IsConnected && Alive(server, j.ConnectedEntity) && j.TryDisconnect(j.ConnectedEntity)) freed++; } catch { }
            long due = _frame + 30;
            for (int k = w.Grids.Count - 1; k >= 0; k--)
            {
                var g = w.Grids[k];
                if (!Live(g)) continue;
                try { LetGoGrid(g); } catch { }
                DyingAdd(g, due); due += 12; left++;
            }
            ModLog.Write($"grid npcs: clearing a '{w.Name}' wreck saved with the world: {freed} joint(s) let go, {left} grid(s) to remove one by one");
        }
    }

    /// <summary>A grid's name as a destroyed body's main grid has it.</summary>
    static bool WreckName(Entity main) => (main?.TryGet<CubeGridComponent>()?.DisplayName.ToString() ?? "").EndsWith(WreckSuffix, StringComparison.Ordinal);

    /// <summary>A grid's name as a body saved with the world has it: one that walked ("... (body)"), or one powered down.</summary>
    static bool SavedBodyName(string name) => name.EndsWith(" (body)", StringComparison.Ordinal) || name.EndsWith(PoweredDownSuffix, StringComparison.Ordinal);
    static bool SavedBodyName(Entity main) => SavedBodyName(main?.TryGet<CubeGridComponent>()?.DisplayName.ToString() ?? "");
    static readonly HashSet<Entity> _earlySkip = new();   // powered-down bodies in a shared motion at the load: left to the physics
    static readonly List<Revival> Revivals = new();   // simulation thread
    static int _heldSaved;

    // ---- at a load, a body saved with the world is held before the game's physics moves it ----
    static readonly HashSet<Entity> _earlyHeld = new();      // simulation thread: grids held this way
    static readonly List<Entity> _earlyMains = new();        // ... and the bodies' main grids, looked at again for grids loaded later
    static int _earlyTicks;
    static bool _earlyLogged;

    /// <summary>
    /// Server, every tick of the first 20 s of a world: each body saved with it, with every grid joined to it, is taken off
    /// the physics the moment it is there. Its parts were posed by the mod as it walked, through each other where its
    /// joints let them, its own collision group gone with the save: given to the game's physics at the load they were
    /// thrown apart in its first steps (the log: joints 4.6 m apart and turned 73 deg by the first look, half a second in),
    /// and it was put back together from that, and saved so, and worse again the next time.
    /// </summary>
    static void HoldSavedEarly(Session server)
    {
        if (_earlyTicks > 1200) return;
        bool again = _earlyTicks % 30 == 0;   // (twice a second: a body's grids loaded after its main grid are found too)
        _earlyTicks++;
        foreach (var main in server.GetEntitiesOfType<CubeGridComponent>())
        {
            if (!Live(main) || BodyGrids.Contains(main) || _earlyMains.Contains(main)) continue;
            // a wreck saved as one ("... (wreck)"): never held, but the moment it is there it is brought to rest and its
            // thrusters and gyroscopes switched off (the 'FlightDemo (wreck)' came back at every load as it was saved,
            // flying, and burst against the hangar wall in the first second, before any of the mod's later passes)
            if (WreckName(main))
            {
                if (_earlyWrecks.Add(main))
                {
                    int off = WreckOff(JoinedGrids(server, main, 40.0), still: true);
                    ModLog.Write($"grid npcs: a wreck saved with the world ('{main.TryGet<CubeGridComponent>()?.DisplayName}') is brought to rest the moment it is there ({_earlyTicks} tick(s) into the world){(off > 0 ? $", {off} thruster(s) and gyroscope(s) switched off" : "")}: it lies as the physics has it until it is cleared");
                }
                continue;
            }
            if (!SavedBodyName(main)) continue;
            // (a powered-down body first seen after the leftovers pass (5 s in) was powered down in this session, or warped: not a saved one)
            if (_scansThisWorld >= 10 && !(main.TryGet<CubeGridComponent>()?.DisplayName.ToString() ?? "").EndsWith(" (body)", StringComparison.Ordinal)) continue;
            _earlyMains.Add(main);
            again = true;
        }
        if (!again) return;
        // (a wreck's pieces join it on their joints a moment after the load: at rest and switched off as they come)
        foreach (var main in _earlyWrecks)
            if (Live(main) && !Revived.Contains(main)) WreckOff(JoinedGrids(server, main, 40.0), still: true);
        int stilledNow = 0, offNow = 0; float fastest = 0f; string fastName = null;
        foreach (var main in _earlyMains)
        {
            if (!Live(main) || BodyGrids.Contains(main) || _earlySkip.Contains(main)) continue;
            // (given back to the physics since (revived), or anything else it was made into: the physics has it again)
            if (!SavedBodyName(main) || Revived.Contains(main)) continue;
            int n = 0;
            var joined = JoinedGrids(server, main, 40.0);
            // (a limb whose joint the load left unjoined, lying in its place: joined again before anything is held)
            if (RejoinLoose(server, main, joined) > 0) joined = JoinedGrids(server, main, 40.0);
            // (a powered-down body docked or locked to something: never taken off the physics, which would ask its
            // connector or gear to let go)
            if (joined.Any(InGroup)) { _earlySkip.Add(main); continue; }
            // a body saved powered down (a powered-down mech, or a destroyed one's remains named so): its thrusters and
            // gyroscopes off from the first look, remembered, so they come on again with its grid's switch (SwitchNoted).
            // Left on, with their dampeners, they fired against gravity all the while it was held (the hangar deck under
            // the 'FlightDemo' remains burned from the sixth second, before the leftovers pass switched them off at the
            // twelfth)
            if ((main.TryGet<CubeGridComponent>()?.DisplayName.ToString() ?? "").EndsWith(PoweredDownSuffix, StringComparison.Ordinal))
                offNow += WreckOff(joined, remember: true);
            foreach (var g in joined)
            {
                if (BodyGrids.Contains(g) || !Live(g)) continue;
                _earlyHeld.Add(g);
                if (!g.Data.Has<IsSimulated>()) continue;
                if (OffPhysics(g)) n++;
                // (held on the ghost layer: off the physics it has endless mass, and resting a little into the deck of the
                // ship it was saved in it would shove the ship out from under it, up to a metre a second more each step,
                // until it was let go; back on its own layer as it is given back, SimulateAgain)
                ToLayer(server, g, GhostLayer);
            }
            if (n > 0 && !_earlyLogged)
            {
                _earlyLogged = true;
                ModLog.Write($"grid npcs: a body saved with the world ('{main.TryGet<CubeGridComponent>()?.DisplayName}') held still the moment it was there ({n} grid(s), {_earlyTicks} tick(s) into the world), before the game's physics could move it, on the ghost layer (it shoves nothing)");
            }
        }
        if (offNow > 0 && !_earlyOffLogged) { _earlyOffLogged = true; ModLog.Write($"grid npcs: {offNow} thruster(s) and gyroscope(s) on bodies saved powered down switched off at the load ({_earlyTicks} tick(s) in): on again with their grids' switches"); }
        // pieces saved flying near a saved body (a wreck's pieces thrown by an earlier load's burst and saved as they flew:
        // a grid came back at 143 m/s at every load of the same save): brought to rest; what else moves near one is logged,
        // so the log says what went where. The first five seconds only
        if (_earlyTicks <= 300 && (_earlyMains.Count > 0 || _earlyWrecks.Count > 0))
        {
            var centres = new List<Vector3D>();
            foreach (var m in _earlyMains.Concat(_earlyWrecks)) if (Live(m)) centres.Add(m.Data.GetWorldTransform().Position);
            foreach (var g in server.GetEntitiesOfType<CubeGridComponent>())
            {
                try
                {
                    if (!Live(g) || BodyGrids.Contains(g) || !g.Data.TryGet<Keen.VRage.Physics.Data.RigidBodyData>(out var rb)) continue;
                    float v = rb.LinearVelocity.Length();
                    if (!(v > 1f) || !float.IsFinite(v)) continue;
                    var at = g.Data.GetWorldTransform().Position;
                    bool near = false;
                    foreach (var cpos in centres) if ((cpos - at).LengthSquared() < 60.0 * 60.0) { near = true; break; }
                    if (!near) continue;
                    var blist = BlocksOf(g);
                    int blocks = blist.Count;
                    string nm = g.TryGet<CubeGridComponent>()?.DisplayName.ToString() ?? "a grid";
                    bool seated = false;   // (a small ship with a seat, a drone of the player's: never stopped, only logged)
                    foreach (var blk in blist) if (Find<SeatComponent>(blk) != null || Find<CockpitComponent>(blk) != null) { seated = true; break; }
                    if (blocks <= 100 && v > 2f && !seated && !GkGrids.Contains(g) && !Assembling.Contains(g))
                    {
                        rb.LinearVelocity = Vector3.Zero; rb.AngularVelocity = Vector3.Zero; g.Data.Set(rb);
                        stilledNow++;
                        if (v > fastest) { fastest = v; fastName = $"'{nm}' ({blocks} blocks)"; }
                    }
                    else if (_earlyMoveLogs < 6) { _earlyMoveLogs++; ModLog.Write($"grid npcs: a grid near a body saved with the world is moving {_earlyTicks} tick(s) into the load: '{nm}' ({blocks} blocks) at {v:0.0} m/s"); }
                }
                catch { }
            }
            if (stilledNow > 0) ModLog.Write($"grid npcs: {stilledNow} small grid(s) near a body saved with the world were moving {_earlyTicks} tick(s) into the load (the fastest {fastName} at {fastest:0.0} m/s: saved as they flew): brought to rest");
        }
    }
    static readonly HashSet<Entity> _earlyWrecks = new();   // simulation thread: wrecks saved as such, at rest and switched off from the first look
    static bool _earlyOffLogged; static int _earlyMoveLogs;

    /// <summary>
    /// A body saved with the world whose limb came back loose (the log, at three loads of the same save: 14 of its
    /// design's 15 parts joined from the first tick to the tenth second, so it was judged a destroyed mech's remains): the
    /// game rejoins a joint at a load only from the reference each side saved, and here one was lost, its part left lying
    /// there whole, its joint's two halves where they were saved, together. A free joint of the body's (a hinge, rotor or
    /// piston, or the top of one) and a free one on a grid not of the body, their pivots within 0.75 m of each other and
    /// the game saying the two may join (CanConnectTo: the same kind, both whole), are joined again: by the game's own
    /// TryConnect as they lie, else with the loose grid first set where its joint meets the body's. A limb shot off leaves
    /// its joint's pivot broken (CanConnectTo refuses it) or far away: still a wreck. Returns how many were joined.
    /// </summary>
    static int RejoinLoose(Session server, Entity main, List<Entity> joined, double radius = 40.0)
    {
        int made = 0;
        try
        {
            static bool IsJoint(MechanicalBlockComponent m) => m != null && m is not Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks.ConnectorComponent;
            var mine = new HashSet<Entity>(joined);
            var free = new List<MechanicalBlockComponent>();
            foreach (var g in joined)
                foreach (var b in BlocksOf(g))
                {
                    var m = Find<MechanicalBlockComponent>(b);
                    if (IsJoint(m) && !m.IsConnected) free.Add(m);
                }
            if (free.Count == 0) return 0;
            var at = main.Data.GetWorldTransform().Position;
            foreach (var g in server.GetEntitiesOfType<CubeGridComponent>().ToList())
            {
                if (!Live(g) || mine.Contains(g) || BodyGrids.Contains(g) || (g.Data.GetWorldTransform().Position - at).LengthSquared() > radius * radius) continue;
                foreach (var b in BlocksOf(g))
                {
                    var m = Find<MechanicalBlockComponent>(b);
                    if (!IsJoint(m) || m.IsConnected) continue;
                    var mp = m.WorldSpacePivotTransform.Position;
                    foreach (var f in free)
                    {
                        if (f.IsConnected || (f.WorldSpacePivotTransform.Position - mp).LengthSquared() > 0.75 * 0.75) continue;
                        bool ok = false;
                        try
                        {
                            if (!f.CanConnectTo(m)) continue;
                            ok = f.TryConnect(m) || m.TryConnect(f);
                            if (!ok)
                            {
                                // (turned on its joint since the save, or nudged: set where its joint's half meets the body's)
                                var to = Matrix.Invert(m.GridSpaceUnitPivot) * f.WorldSpacePivotTransform;
                                g.Data.SetWorldTransform(in to);
                                ok = f.TryConnect(m) || m.TryConnect(f);
                            }
                        }
                        catch (Exception e) { if (!_rejoinErrLogged) { _rejoinErrLogged = true; ModLog.Error("grid npcs: joining a saved body's loose limb again", e); } }
                        if (!ok) continue;
                        made++;
                        mine.Add(g);
                        ModLog.Write($"grid npcs: a body saved with the world ('{main.TryGet<CubeGridComponent>()?.DisplayName}') came back with a limb loose ('{g.TryGet<CubeGridComponent>()?.DisplayName}', its joint's halves together but not joined: the game lost the joint's link at the load): joined again");
                        break;
                    }
                    if (mine.Contains(g)) break;
                }
            }
        }
        catch (Exception e) { if (!_rejoinErrLogged) { _rejoinErrLogged = true; ModLog.Error("grid npcs: looking for a saved body's loose limbs", e); } }
        return made;
    }
    static bool _rejoinErrLogged;

    /// <summary>For the log: the grids lying within 12 m of a body's blocks that aren't of it (a part it lost, if it lies there).</summary>
    static string NearbyGridsNote(Session server, List<Entity> grids)
    {
        try
        {
            var mine = new HashSet<Entity>(grids);
            var pts = new List<Vector3D>();
            foreach (var g in grids) foreach (var b in BlocksOf(g)) pts.Add(b.Data.GetWorldTransform().Position);
            if (pts.Count == 0) return "no blocks read";
            var near = new List<string>();
            foreach (var g in server.GetEntitiesOfType<CubeGridComponent>())
            {
                if (!Live(g) || mine.Contains(g)) continue;
                var blocks = BlocksOf(g);
                double best = double.MaxValue;
                foreach (var b in blocks.Take(64))
                {
                    var p = b.Data.GetWorldTransform().Position;
                    foreach (var q in pts) best = Math.Min(best, (p - q).LengthSquared());
                }
                if (best < 144.0) near.Add($"'{g.TryGet<CubeGridComponent>()?.DisplayName}' ({blocks.Count} block(s), {Math.Sqrt(best):0.0} m off{(g.Data.Has<IsSimulated>() ? "" : ", off the physics")})");
            }
            return near.Count == 0 ? "no other grid within 12 m of it" : "grids within 12 m not of it: " + string.Join(", ", near.Take(6));
        }
        catch (Exception e) { return "nearby grids couldn't be read (" + e.GetType().Name + ")"; }
    }

    /// <summary>For the log: a body's free joints and the nearest free joint off it (what a part short at a load left).</summary>
    static string FreeJointNote(Session server, List<Entity> grids)
    {
        try
        {
            var mine = new HashSet<Entity>(grids);
            var free = new List<(MechanicalBlockComponent M, string Grid)>();
            foreach (var g in grids)
                foreach (var b in BlocksOf(g))
                    if (Find<MechanicalBlockComponent>(b) is { } m && m is not Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks.ConnectorComponent && !m.IsConnected)
                        free.Add((m, g.TryGet<CubeGridComponent>()?.DisplayName.ToString() ?? "?"));
            if (free.Count == 0) return "no free joint on it";
            double best = double.MaxValue; string bestName = null; bool fits = false;
            foreach (var g in server.GetEntitiesOfType<CubeGridComponent>())
            {
                if (!Live(g) || mine.Contains(g)) continue;
                foreach (var b in BlocksOf(g))
                {
                    if (Find<MechanicalBlockComponent>(b) is not { } o || o.IsConnected || o is Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks.ConnectorComponent) continue;
                    var op = o.WorldSpacePivotTransform.Position;
                    foreach (var (m, _) in free)
                    {
                        double d = (m.WorldSpacePivotTransform.Position - op).Length();
                        if (d < best) { best = d; bestName = g.TryGet<CubeGridComponent>()?.DisplayName.ToString(); try { fits = m.CanConnectTo(o); } catch { fits = false; } }
                    }
                }
            }
            return $"{free.Count} free joint(s) on it (on {string.Join(", ", free.Select(x => $"'{x.Grid}'").Distinct())}); " +
                   (bestName == null ? "no free joint off it anywhere" : $"the nearest free joint off it {best:0.00} m away, on '{bestName}' ({(fits ? "the game would join them" : "the game won't join them")})");
        }
        catch (Exception e) { return "its joints couldn't be read (" + e.GetType().Name + ")"; }
    }

    /// <summary>A grid and every grid joined to it by hinges, rotors or pistons (either way round), among the grids near it.</summary>
    static List<Entity> JoinedGrids(Session server, Entity main, double radius)
    {
        var at = main.Data.GetWorldTransform().Position;
        var links = new List<(Entity A, Entity B)>();
        foreach (var g in server.GetEntitiesOfType<CubeGridComponent>())
        {
            if (!Live(g) || (g.Data.GetWorldTransform().Position - at).LengthSquared() > radius * radius) continue;
            foreach (var b in BlocksOf(g))
            {
                var mech = Find<Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks.MechanicalBlockComponent>(b);
                if (mech == null || !mech.IsConnected) continue;
                var top = GridOf(mech.ConnectedEntity);
                if (top != null && top != g) links.Add((g, top));
            }
        }
        var set = new List<Entity> { main }; var seen = new HashSet<Entity> { main };
        for (bool grew = true; grew;)
        {
            grew = false;
            foreach (var (a, b) in links)
            {
                if (seen.Contains(a) && seen.Add(b)) { set.Add(b); grew = true; }
                else if (seen.Contains(b) && seen.Add(a)) { set.Add(a); grew = true; }
            }
        }
        return set;
    }

    /// <summary>
    /// A body saved with the world that came back pulled about (a joint's halves apart, or its axes turned off each other)
    /// or with no standing angles kept on its hinges (one made before they were kept): its saved design of that name, when
    /// it is the same assembly (each part found by the joint it hangs on), stands it instead, so it is put back together as
    /// it was made, never as its grids lay. Null: it stands as its joints say. Its parts are given that design's places.
    /// </summary>
    static Design SavedRescue(Design d0, string name, out string why)
    {
        why = null;
        int noAngle = d0.Parts.Count(p => p.Parent >= 0 && p.StandAngle == null && p.PivotOwn.HasValue && p.PivotParent.HasValue);
        bool pulled = d0.ShutGap > 0.25f || d0.ShutTurn > 10f * MathF.PI / 180f;
        if (noAngle == 0 && !pulled) return null;
        why = pulled ? $"its joints were up to {d0.ShutGap:0.00} m apart and {d0.ShutTurn * 180 / MathF.PI:0} deg off" : $"{noAngle} of its joints kept no standing angle";
        if (!Designs.TryGetValue(name, out var clean) || clean?.Parts == null || clean.Bundle == null) { why += "; no saved design of that name to stand it"; return null; }
        try { clean.Bundle.Read(); } catch { why += "; its saved design can't be read"; return null; }
        // (taken on trial: the design's places must fit the body's own joints as they are built, else it is left as it was)
        var keep = d0.Parts.Select(p => (p.RestP, p.RestQ, p.Pivot, p.Axis, p.Limb, p.Side, p.Depth, p.LegNo, p.RigRole)).ToList();
        float h0 = d0.Height, g0 = d0.ShutGap, t0 = d0.ShutTurn;
        void Undo()
        {
            for (int i = 0; i < keep.Count; i++)
            {
                var p = d0.Parts[i]; var k = keep[i];
                p.RestP = k.RestP; p.RestQ = k.RestQ; p.Pivot = k.Pivot; p.Axis = k.Axis; p.Limb = k.Limb; p.Side = k.Side; p.Depth = k.Depth; p.LegNo = k.LegNo; p.RigRole = k.RigRole;
            }
            d0.Height = h0; d0.ShutGap = g0; d0.ShutTurn = t0;
        }
        if (!TakePose(d0, clean, out string not)) { Undo(); why += $"; its saved design isn't the same assembly ({not})"; return null; }
        var (gap, turn) = JointMisfit(d0);
        if (gap > 0.15f || turn > 10f * MathF.PI / 180f)
        {
            Undo();
            why += $"; its saved design doesn't fit its joints as they are built ({gap:0.00} m apart, {turn * 180 / MathF.PI:0} deg off)";
            return null;
        }
        return clean;
    }

    static readonly HashSet<Entity> Revived = new();   // simulation thread: bodies saved with the world given back since
    // bodies saved with the world a limb short at the first look (scan 10), held and looked at again at scan 20, and their grids
    static readonly HashSet<Entity> _deferred = new(), _deferredGrids = new();   // simulation thread

    /// <summary>The leftovers pass done (5 s in): a grid held early that no revival covers (a body powered down in this
    /// session's first seconds, one docked after all) is the physics' again.</summary>
    /// <summary>A world closed: the load's bookkeeping starts afresh with the next.</summary>
    static void EarlyClear() { _earlyWrecks.Clear(); _earlyOffLogged = false; _earlyMoveLogs = 0; }

    static void ReleaseEarlyHeld()
    {
        int loose = 0;
        foreach (var g in _earlyHeld)
        {
            if (!Live(g) || BodyGrids.Contains(g) || Assembling.Contains(g) || g.Data.Has<IsSimulated>()) continue;
            if (_deferredGrids.Contains(g) || Revivals.Any(r => r.Grids.Contains(g)) || Dying.Any(d => d.Item1 == g)) continue;
            StillGrid(g);   // (at rest as it is given back: speed piled into it while it was held goes nowhere)
            SimulateAgain(g); loose++;
        }
        if (loose > 0) ModLog.Write($"grid npcs: {loose} grid(s) held at the load that no saved body covers are given back to the physics");
    }

    /// <summary>The first looks at a world (scans 1 and 5): every body saved with it is held still where it stands.</summary>
    static void HoldSavedBodies(Session server, List<Entity> grids)
    {
        int n = 0;
        foreach (var main in grids)
        {
            if (!Live(main) || BodyGrids.Contains(main) || !SavedBodyName(main) || Revived.Contains(main) || _earlySkip.Contains(main)) continue;
            List<Entity> order;
            try { (_, order) = Analyze(server, main, "saved body", out _, quiet: true); } catch { continue; }
            if (order.Any(InGroup)) { _earlySkip.Add(main); continue; }
            foreach (var g in order)
            {
                if (!Live(g) || BodyGrids.Contains(g) || !g.Data.Has<IsSimulated>()) continue;
                if (OffPhysics(g)) n++;
            }
        }
        if (n > 0) { _heldSaved += n; ModLog.Write($"grid npcs: {n} grid(s) of bodies saved with this world held still where they stand (nothing of them falls before the ground under them is there)"); }
    }

    /// <summary>Is a body saved with the world the player's enemy's (an NPC Spawner's)? No player found: taken as one.</summary>
    static bool SavedHostile(Session server, Entity main)
    {
        try
        {
            var spawner = server.TryGet<Keen.Game2.Simulation.GameSystems.AI.NPC.NPCSpawnerSessionComponent>();
            var player = GkPlayer(server);
            if (spawner == null || player == null) return true;
            return spawner.GetRelationship(main, player) == Keen.VRage.AI.Perception.Relationship.Hostile;
        }
        catch { return true; }
    }

    /// <summary>Each look at the world from the tenth: each body held, once the ground under it is there, put back together.</summary>
    static void ReviveSaved(Session server)
    {
        if (Revivals.Count == 0) return;
        double now = ServerClock.Elapsed.TotalSeconds;
        var player = GkPlayer(server);
        for (int k = Revivals.Count - 1; k >= 0; k--)
        {
            var r = Revivals[k];
            if (!Live(r.Main)) { Revivals.RemoveAt(k); continue; }
            // (a powered-down one switched on and woken meanwhile, or docked: no longer this pass's)
            if (r.PoweredDown && r.Grids.Any(g => Assembling.Contains(g) || BodyGrids.Contains(g) || InGroup(g)))
            {
                Revivals.RemoveAt(k); Revived.Add(r.Main);
                foreach (var g in r.Grids) if (Live(g) && !Assembling.Contains(g) && !BodyGrids.Contains(g)) SimulateAgain(g);
                continue;
            }
            foreach (var g in r.Grids) OffPhysics(g);   // (still held; one in a shared motion once it is out of it)
            var at = r.Main.Data.GetWorldTransform().Position;
            var gv = GravityField.At(server, at);
            bool ready = true;
            if (gv.LengthSquared() > 0.25f)
            {
                var up = -Vector3.Normalize(gv);
                double low = double.MaxValue, high = double.MinValue;
                foreach (var g in r.Grids)
                    if (Live(g))
                        foreach (var blk in BlocksOf(g))
                        {
                            double h = Vector3D.Dot(blk.Data.GetWorldTransform().Position - at, (Vector3D)up);
                            low = Math.Min(low, h); high = Math.Max(high, h);
                        }
                if (low == double.MaxValue) { low = 0; high = 0; }
                var ground = GroundFrom(server, at + (Vector3D)up * (high + 2.0), up, (float)(high - low + 152.0), r.Grids);
                bool near = player != null && (player.Data.GetWorldTransform().Position - at).LengthSquared() < 400.0 * 400.0;
                ready = ground.HasValue || (near && now - r.Since > 30.0);
                if (!ready && !r.WaitLogged && now - r.Since > 3.0)
                {
                    r.WaitLogged = true;
                    ModLog.Write($"grid npcs: a '{r.Name}' saved with the world waits, held where it stands, for the ground under it to load");
                }
            }
            if (!ready) continue;
            Revivals.RemoveAt(k);
            Revived.Add(r.Main);
            try
            {
                if (r.PoweredDown) { SettleSaved(server, r); continue; }
                if (WreckLeft(server, r)) continue;
                if (Helpless(server, r.Main, r.Name)) { SavedToGrid(server, r, player); continue; }
                ModLog.Write($"grid npcs: a '{r.Name}' saved with the world is put back together where it stands (the ground under it is there): its assembly plays again, then it is an NPC again");
                WakeUp(server, r.Main, r.Name, null, r.RigTag, r.JobTag);
            }
            catch (Exception e)
            {
                ModLog.Error("grid npc: putting a body saved with the world back together", e);
                foreach (var g in r.Grids) try { if (Live(g)) SimulateAgain(g); } catch { }
            }
        }
    }

    /// <summary>
    /// A body held at a load given back to the physics where it stands: pulled about in the save (its joints apart or
    /// turned off their axes), its grids are first set back on their joints, standing as its joints say, upright on the
    /// ground under it (as a paste stands), so the game's joints have nothing to wrench straight. Then every grid of it
    /// is simulated again.
    /// </summary>
    static void SettleSaved(Session server, Revival r)
    {
        var grids = r.Grids.Where(Live).ToList();
        if (grids.Count == 0) return;
        try
        {
            if (grids.Any(InGroup))
            {
                ModLog.Write($"grid npcs: a powered-down '{r.Name}' saved with the world is docked or locked to something: left to the physics as it is");
                foreach (var g in grids) SimulateAgain(g);
                return;
            }
            var (d0, order) = Analyze(server, r.Main, r.Name, out _, quiet: true);
            bool pulled = d0.ShutGap > 0.2f || d0.ShutTurn > 6f * MathF.PI / 180f;
            if (pulled && order.Count > 1 && d0.Parts.Count == order.Count)
            {
                var at = PastedStand(server, r.Main, d0, order);
                var rest0 = Transforms(d0.Parts.Select(Rest).ToArray());
                int moved = 0;
                for (int i = 0; i < order.Count && i < rest0.Length; i++)
                {
                    if (!Live(order[i])) continue;
                    OffPhysics(order[i]);
                    order[i].Data.SetWorldTransform(rest0[i] * at);
                    moved++;
                }
                ModLog.Write($"grid npcs: a powered-down '{r.Name}' saved with the world came back pulled about (its joints up to {d0.ShutGap:0.00} m apart and {d0.ShutTurn * 180 / MathF.PI:0} deg off their axes): its {moved} grid(s) set back on their joints, standing as its joints say, before the physics has it");
            }
            else ModLog.Write($"grid npcs: a powered-down '{r.Name}' saved with the world ({order.Count} grid(s)) is given back to the physics where it lies (its joints as saved{(order.Count > 1 ? $": up to {d0.ShutGap:0.00} m apart" : "")})");
            foreach (var g in order) { StillGrid(g); SimulateAgain(g); }   // (at rest as it is given back)
            foreach (var g in grids) if (!order.Contains(g)) { StillGrid(g); SimulateAgain(g); }
        }
        catch (Exception e)
        {
            ModLog.Error($"grid npc: giving a powered-down '{r.Name}' saved with the world back to the physics", e);
            foreach (var g in grids) try { SimulateAgain(g); } catch { }
        }
    }

    /// <summary>A saved body that can't be an NPC (no legs, no gun): handed back as a powered-down grid, the player's
    /// (set back on its joints first, as a powered-down one is: SettleSaved).</summary>
    static void SavedToGrid(Session server, Revival r, Entity player)
    {
        var owner = PlayerIdentity(server, player);
        SettleSaved(server, r);
        // powered down for real: its grids' switches off, its thrusters and gyroscopes too (named powered down but left on,
        // a torso with thrusters rose off the floor and burned the ship round it at every load since: GridNpcSteady.cs)
        int off = WreckOff(r.Grids, gridOff: true, still: true);
        foreach (var g in r.Grids)
        {
            if (!Live(g)) continue;
            if (!owner.HasValue) continue;
            try { var o = Find<OwnershipComponent>(g); if (o != null) o.Owner = owner.Value; } catch { }
            foreach (var blk in BlocksOf(g)) try { var o = Find<OwnershipComponent>(blk); if (o != null) o.Owner = owner.Value; } catch { }
        }
        string tags = (r.RigTag > 0 ? $" [rig {r.RigTag}]" : "") + (r.JobTag > 0 ? $" [job {r.JobTag}]" : "");
        try { r.Main.TryGet<CubeGridComponent>().DisplayName = new Keen.VRage.Library.Localization.LocalizableText(r.Name + tags + PoweredDownSuffix); } catch { }
        ModLog.Write($"grid npcs: a '{r.Name}' saved with the world has no legs and no gun on an arm: it is a powered-down grid now, the player's (build on it, then power it back on){(off > 0 ? $"; {off} thruster(s) and gyroscope(s) switched off" : "")}");
    }

    /// <summary>A body's main grid named with its own animations' and program's tags, so a body saved with the world comes
    /// back with them (each few seconds: they change while it walks).</summary>
    static void KeepBodyName(Body b)
    {
        if (!Live(b.Main)) return;
        var cg = b.Main.TryGet<CubeGridComponent>();
        if (cg == null) return;
        string want = RigNameOf(b) + JobSuffix(b) + " (body)";
        if (cg.DisplayName.ToString() != want) cg.DisplayName = new Keen.VRage.Library.Localization.LocalizableText(want);
    }
}
