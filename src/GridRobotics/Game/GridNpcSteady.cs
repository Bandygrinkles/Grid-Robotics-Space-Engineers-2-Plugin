using System;
using System.Collections.Generic;
using System.Linq;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics.Data;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// A body switched off on the move, then switched back. Its pieces kept the 120 m/s they flew at. Switched on, they
/// were taken off the physics still carrying that speed, and the blueprint its new body is made from was taken with it:
/// the new body was spawned moving, the old one (kept for its pilot) went on moving once nothing placed it any more,
/// the new body's power was read as lost a third of a second after it stood, and its pilot's move from the old seat to
/// the new one ran into all of that.
///
/// So the speed is taken away where it comes from, not caught afterwards: a body's grids are brought to rest before
/// they are stood up and saved (StillGrid), a body is never spawned with a speed of its blueprint's (SpawnBody), an old
/// body kept for its pilot is held in its place every tick until it goes (HeldAt), power counts as lost only once it
/// has stayed lost a moment, and the old body goes a moment after its pilot is out of it, all of it together.
/// </summary>
public static partial class GridNpc
{
    sealed partial class Body
    {
        public double PowerLostAt = -1, SupplyLostAt = -1;   // since when its switch has been off / its batteries not working (-1: they are fine)
    }

    /// <summary>An old body's grids kept for its pilot, each where it is held (simulation thread).</summary>
    static readonly Dictionary<Entity, WorldTransform> HeldAt = new();
    static bool _stillLogged;

    /// <summary>A grid brought to rest: no speed, no spin.</summary>
    static void StillGrid(Entity g)
    {
        try
        {
            if (!Live(g) || !g.Data.TryGet<RigidBodyData>(out var rb)) return;
            if (rb.LinearVelocity.LengthSquared() < 1e-6f && rb.AngularVelocity.LengthSquared() < 1e-6f) return;
            if (!_stillLogged) { _stillLogged = true; ModLog.Write($"grid npcs: a body's grid still moved {rb.LinearVelocity.Length():0.0} m/s as it was taken to be stood up: brought to rest first (its speed would go into its blueprint and its new body)"); }
            rb.LinearVelocity = Vector3.Zero; rb.AngularVelocity = Vector3.Zero;
            g.Data.Set(rb);
        }
        catch (NullReferenceException) { }   // (destroyed in this very frame)
    }

    static bool _wreckOffErr;

    /// <summary>
    /// A destroyed mech's remains do nothing of their own: every thruster (and gyroscope) on its grids is switched off, and
    /// its grids brought to rest when asked. A wreck torso kept its thrusters and their dampeners: at every load it rose
    /// off the hangar floor and burned the ship round it until it was cleared (the 'FlightDemo' made a powered-down grid at
    /// 08:44 with its grid switch left on). gridOff: the grid's own switch off too (a powered-down grid). Its landing gears
    /// are left as they are (a wreck's foot locks by itself: WreckFeet). Returns how many blocks were switched off.
    /// </summary>
    static int WreckOff(IEnumerable<Entity> grids, bool gyros = true, bool gridOff = false, bool still = false, bool remember = false)
    {
        int n = 0;
        foreach (var g in grids)
        {
            if (g == null || !Live(g)) continue;
            List<Entity> blocks;
            try { blocks = BlocksOf(g); } catch { continue; }
            foreach (var blk in blocks)
            {
                try
                {
                    // (one the game is taking away already, shot off a moment ago: its power hook is gone, and switching it
                    // threw in the game's own code)
                    if (!Alive(_simServer, blk)) continue;
                    bool thruster = Find<Keen.Game2.Simulation.WorldObjects.CubeBlocks.Movement.ThrusterComponent>(blk) != null;
                    if (!thruster && !(gyros && Find<Keen.Game2.Simulation.WorldObjects.CubeBlocks.Movement.GyroscopeComponent>(blk) != null)) continue;
                    var pb = Find<Keen.Game2.Simulation.WorldObjects.CubeBlocks.PowerableBlockComponent>(blk);
                    if (pb == null || !pb.Enabled) continue;
                    pb.Enabled = false; n++;
                    if (gridOff || remember) WreckOffBlocks.Add(blk);   // (a powered-down grid's: on again when its grid is switched on, SwitchNoted)
                }
                catch (Exception e) { if (!_wreckOffErr) { _wreckOffErr = true; ModLog.Error("grid npcs: a wreck's thruster switched off", e); } }
            }
            try
            {
                if (gridOff) { var cg = g.TryGet<Keen.Game2.Simulation.WorldObjects.CubeGrids.CubeGridComponent>(); if (cg != null && cg.GridIsTurnedOn) cg.SetGridPower(false); }
                if (still && g.Data.TryGet<RigidBodyData>(out var rb) && (rb.LinearVelocity != Vector3.Zero || rb.AngularVelocity != Vector3.Zero))
                { rb.LinearVelocity = Vector3.Zero; rb.AngularVelocity = Vector3.Zero; g.Data.Set(rb); }
            }
            catch (Exception e) { if (!_wreckOffErr) { _wreckOffErr = true; ModLog.Error("grid npcs: a wreck's grid switched off", e); } }
        }
        return n;
    }
    static readonly HashSet<Entity> WreckOffBlocks = new();   // simulation thread: thrusters and gyroscopes switched off with a powered-down grid

    // ---- its batteries go with its switch ----
    /// <summary>Grids of powered-down bodies seen switched off (simulation thread): all switched on again, their batteries
    /// come on with them.</summary>
    static readonly HashSet<Entity> SwitchedOffSeen = new();
    static bool _batsOffLogged, _batsOnLogged;

    /// <summary>
    /// Switched off by its player (its cockpit's power, or any grid of it switched off), a body's batteries are switched
    /// off with it. A grid shot off or gone is never read as switched off (PowerOn), so a cockpit blown away leaves them as
    /// they are.
    /// </summary>
    static void BatteriesOff(Body b)
    {
        int n = 0;
        foreach (var blk in b.Batteries)
        {
            if (!Live(blk)) continue;
            var pb = Find<Keen.Game2.Simulation.WorldObjects.CubeBlocks.PowerableBlockComponent>(blk);
            if (pb != null && pb.Enabled) try { pb.Enabled = false; n++; } catch { }
        }
        foreach (var g in b.Grids) if (Live(g)) SwitchedOffSeen.Add(g);
        if (n > 0 && !_batsOffLogged) { _batsOffLogged = true; ModLog.Write($"grid npcs: a '{b.Design.Name}' switched off by its player: its {n} batter{(n == 1 ? "y" : "ies")} switched off with it (on again when it is switched back on)"); }
    }

    /// <summary>
    /// A powered-down body looked at to be woken: is every grid of it switched on? A grid of it switched off is noted;
    /// all of them on again after that, its batteries that are off come on with them (switched off from its cockpit, it is
    /// switched on from there too). Its batteries switched off by hand while its grids stayed on are left as they are.
    /// </summary>
    static bool SwitchNoted(List<Entity> asm, List<Entity> bats, string name)
    {
        bool on = true;
        foreach (var g in asm)
        {
            if (!Live(g)) continue;
            var cg = g.TryGet<Keen.Game2.Simulation.WorldObjects.CubeGrids.CubeGridComponent>();
            if (cg != null && !cg.GridIsTurnedOn) { on = false; SwitchedOffSeen.Add(g); }
        }
        if (!on) return false;
        // (its thrusters and gyroscopes switched off with it as a powered-down grid come on with it: WreckOff. Whether or not
        // a grid of it was ever seen switched off: a body saved powered down with its switch left on had them switched off
        // at the load all the same)
        int back = 0;
        if (WreckOffBlocks.Count > 0)
            foreach (var blk in WreckOffBlocks.ToList())
            {
                try
                {
                    if (!Live(blk)) { WreckOffBlocks.Remove(blk); continue; }
                    if (!asm.Contains(GridOf(blk))) continue;
                    var pb = Find<Keen.Game2.Simulation.WorldObjects.CubeBlocks.PowerableBlockComponent>(blk);
                    if (pb != null && !pb.Enabled) { pb.Enabled = true; back++; }
                    WreckOffBlocks.Remove(blk);
                }
                catch { WreckOffBlocks.Remove(blk); }
            }
        if (back > 0) ModLog.Write($"grid npcs: a powered-down '{name}' switched back on: its {back} thruster(s) and gyroscope(s) switched off with it are on again");
        if (!asm.Any(SwitchedOffSeen.Contains)) return true;
        int n = 0;
        foreach (var blk in bats)
        {
            if (!Live(blk)) continue;
            var pb = Find<Keen.Game2.Simulation.WorldObjects.CubeBlocks.PowerableBlockComponent>(blk);
            if (pb != null && !pb.Enabled) try { pb.Enabled = true; n++; } catch { }
        }
        foreach (var g in asm) SwitchedOffSeen.Remove(g);
        if (n > 0 && !_batsOnLogged) { _batsOnLogged = true; ModLog.Write($"grid npcs: a powered-down '{name}' switched back on: its {n} batter{(n == 1 ? "y" : "ies")} switched on with it"); }
        return true;
    }

    /// <summary>Server, every tick: the old bodies kept for their pilots stay exactly where they were kept.</summary>
    static void HoldKept()
    {
        if (HeldAt.Count == 0) return;
        List<Entity> gone = null;
        foreach (var (g, w) in HeldAt)
        {
            if (!Live(g) || !SeatHeld.Contains(g)) { (gone ??= new()).Add(g); continue; }
            try { g.Data.SetWorldTransform(w); } catch { }
        }
        if (gone != null) foreach (var g in gone) HeldAt.Remove(g);
    }
}
