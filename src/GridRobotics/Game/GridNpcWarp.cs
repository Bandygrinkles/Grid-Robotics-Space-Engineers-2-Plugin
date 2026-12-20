using System;
using System.Collections.Generic;
using System.Linq;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics.Data;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// Grid Warp for grid mechs. A Grid Warper on a powered-on body warps the whole mech (ShipWarp.WarpMech): its NPC is put on
/// its feet where the beacon lies, upright there and facing as it faced, and its grids go with it in their pose. Its flight
/// ends, and where it was walking to is forgotten. A powered-down one warps as a ship does; its standing place goes with
/// it, so it stands up there when switched back on.
/// </summary>
public static partial class GridNpc
{
    /// <summary>Server: the NPC of the powered-on body this grid is one of, or null.</summary>
    internal static Entity LiveBodyNpc(Entity grid)
    {
        if (grid == null || !BodyGrids.Contains(grid)) return null;
        return Bodies.FirstOrDefault(x => !x.Released && x.Grids != null && Array.IndexOf(x.Grids, grid) >= 0)?.Npc;
    }

    /// <summary>Server: the grids of the bodies riding on any of these grids (parked on a ship, their feet locked or
    /// docked): a ship warped takes them with it, in their places on it (else its locked foot goes with the ship and
    /// the rest of the body is left behind on its joints).</summary>
    internal static List<Entity> RidersOf(ICollection<Entity> grids)
    {
        var all = new List<Entity>();
        foreach (var b in Bodies)
        {
            if (b.Released || !b.Riding || b.Grids == null || b.RideOn == null || !grids.Contains(b.RideOn)) continue;
            for (int i = 0; i < b.Grids.Length; i++)
                if (!b.Detached[i] && Live(b.Grids[i])) all.Add(b.Grids[i]);
        }
        return all;
    }

    /// <summary>
    /// Server: the live bodies (mechs, robots) on a grid warped as one (ShipWarp.Jump), moved with it by the same `move`,
    /// each whole: all its grids and its NPC. On it: riding on one of `ship`'s grids now (a foot may have locked on after
    /// the warp began), or one of its grids or its NPC where `aboard` says. (a 'Sentry Bot' that locked a foot on during
    /// the rise was left behind; its ride pulled it 314 m through the hull.) Its grids at rest after (it came in at rest).
    /// </summary>
    internal static int CarryBodiesWith(ICollection<Entity> ship, Func<Vector3D, bool> aboard, Func<WorldTransform, WorldTransform> move)
    {
        double now = ServerClock.Elapsed.TotalSeconds;
        int n = 0;
        foreach (var b in Bodies.ToList())
        {
            if (b.Released || b.Grids == null || !Live(b.Npc) || b.Grids.Any(ship.Contains)) continue;
            bool on = b.Riding && b.RideOn != null && ship.Contains(b.RideOn);
            for (int i = 0; i < b.Grids.Length && !on; i++)
                if (!b.Detached[i] && Live(b.Grids[i]) && aboard(b.Grids[i].Data.GetWorldTransform().Position)) on = true;
            if (!on && !aboard(b.Npc.Data.GetWorldTransform().Position)) continue;
            for (int i = 0; i < b.Grids.Length; i++)
            {
                var g = b.Grids[i];
                if (b.Detached[i] || !Live(g)) continue;
                var w = move(g.Data.GetWorldTransform());
                g.Data.Teleport(in w);
                if (g.Data.Has<RigidBodyData>()) g.Data.Set(new RigidBodyData(Vector3.Zero, Vector3.Zero));
                BodyGridSpots[g] = (w.Position, now);
            }
            var was = b.Npc.Data.GetWorldTransform();
            var to = move(was);
            CarryNpc(b, to);
            var turn = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Inverse(was.Orientation), to.Orientation));
            if (b.DownAt is WorldTransform down) b.DownAt = new WorldTransform(move(down).Position, Quaternion.Normalize(Quaternion.Concatenate(down.Orientation, turn)));
            b.LastAt = to;
            b.SamplePos = to.Position; b.SampleT = now; b.Speed = 0;
            b.FlyPos = to.Position; b.FlyVel = Vector3.Zero; b.FlyGoal = null;
            b.PilotDest = to.Position;
            ModLog.Write($"grid npcs: a '{b.Design?.Name}' {(b.Riding ? "riding on" : "aboard")} a grid warped goes with it ({(to.Position - was.Position).Length():0} m)");
            n++;
        }
        return n;
    }

    /// <summary>Server: is this grid flying together into a body just switched back on?</summary>
    internal static bool IsAssembling(Entity grid) => grid != null && Assembling.Contains(grid);

    /// <summary>Server: a powered-on body's grids (its NPC's), none if it isn't one.</summary>
    internal static List<Entity> BodyGridsOf(Entity npc) =>
        Bodies.FirstOrDefault(x => x.Npc == npc)?.Grids?.Where(g => g != null).ToList() ?? new List<Entity>();

    /// <summary>Server: where the powered-down body whose main grid this is stands up when switched back on, or null.</summary>
    internal static WorldTransform? SleeperAt(Entity grid) => grid != null && Sleepers.TryGetValue(grid, out var sl) ? sl.At : null;

    /// <summary>Server: a powered-down body's standing place moved (its grids were warped).</summary>
    internal static void SetSleeperAt(Entity grid, WorldTransform at)
    {
        if (grid == null || !Sleepers.TryGetValue(grid, out var sl)) return;
        sl.At = at;
        sl.MainDown = null; sl.MainAt = Live(grid) ? grid.Data.GetWorldTransform() : null; sl.TrackUntil = ServerClock.Elapsed.TotalSeconds + 5;   // (where it lies after the warp)
        ModLog.Write($"grid npcs: a powered-down '{sl.Name}' was warped: switched back on, it stands up at {at.Position}");
    }

    /// <summary>
    /// Server: a powered-on body warped to stand with its feet at `feet`, upright along `up`, facing as it faced. Its NPC is
    /// carried there and its grids go with it in their pose (the body's step poses them round it anyway; moved now, they
    /// arrive with it). A limb shot off stays where it fell. Null when done; else why not (name: the mech's).
    /// </summary>
    internal static string WarpBody(Session server, Entity npc, Vector3D feet, Vector3 up, out string name, bool portal = true)
    {
        var b = Bodies.FirstOrDefault(x => x.Npc == npc && !x.Released);
        name = b?.Design?.Name ?? "its mech";
        if (b == null || !Live(npc)) return "is gone";
        if (!b.Ready || b.Grids == null) return "is still being set up";
        double now = ServerClock.Elapsed.TotalSeconds;
        // its landing gears let go first (a parked mech warped with a foot still locked to the ground, and a later lock
        // crashed the game in its physics' landing-gear bookkeeping): never teleported while locked to anything (and never
        // taken off the physics in the step they let go: it lets go now, and is warped once it has: asked again a moment
        // later. Nothing of it locks or docks meanwhile)
        if (b.Riding || BodyTied(b) || !MayChangeMotion(b, now))
        {
            b.LockHoldOff = now + 8;
            BodyLetGo(b, now);
            if (b.Riding) RideStop(b, kinematic: true);
            ModLog.Write($"grid npcs: a '{b.Design.Name}' is asked to warp while {(b.Riding ? "it rides on the physics" : "a landing gear or connector ties it")}: it lets go first; warped when asked again a moment later");
            return "is letting go of what holds it. Warp it again in a moment";
        }
        if (b.Flying) Land(server, b, b.FlyPos, now, "warped");
        if (b.OnPhysics) ExitPhysics(b, kinematic: true);   // (moved by the mod again: not sent there by the physics)
        var (gearsLet, gearsHeld) = UnlockGears(b.Grids.Where((g, i) => !b.Detached[i]));
        if (gearsHeld > 0) return $"has {gearsHeld} landing gear(s) that won't let go (unpowered or broken)";
        if (gearsLet > 0) ModLog.Write($"grid npcs: a '{b.Design.Name}' lets go with {gearsLet} landing gear(s) before it warps");
        var was = b.Npc.Data.GetWorldTransform();
        var to = World.Stand(feet, Vector3.Transform(Vector3.Forward, was.Orientation), up);
        // the player's, with no pilot aboard: drawn into a portal here, out of one there (its next step: WarpOutStart,
        // GridNpcPortal.cs). Nothing of it locks or docks meanwhile
        portal = portal && WarpPortalOn && Reassemble && b.Ally;
        if (portal && !b.Piloted && b.Pilot == null)
        {
            b.WarpOutTo = to; b.LockHoldOff = now + 12;
            ModLog.Write($"grid npcs: a '{b.Design.Name}' is to warp {(to.Position - was.Position).Length():0} m: through a portal");
            return null;
        }
        var turn = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Inverse(was.Orientation), to.Orientation));
        int moved = 0;
        for (int i = 0; i < b.Grids.Length; i++)
        {
            var g = b.Grids[i];
            if (b.Detached[i] || !Live(g)) continue;
            var rel = WorldTransform.GetRelativeTransform(g.Data.GetWorldTransform(), was);
            var w = new RelativeTransform((Vector3)rel.Position, rel.Orientation) * to;
            g.Data.Teleport(in w);
            if (g.Data.Has<RigidBodyData>()) g.Data.Set(new RigidBodyData(Vector3.Zero, Vector3.Zero));
            BodyGridSpots[g] = (w.Position, now);
            moved++;
        }
        CarryNpc(b, to);
        // what it kept in the world's frame goes with it
        if (b.DownAt is WorldTransform down) b.DownAt = new WorldTransform(to.Position, Quaternion.Normalize(Quaternion.Concatenate(down.Orientation, turn)));
        b.LastAt = to;
        b.SamplePos = to.Position; b.SampleT = now; b.Speed = 0;
        b.FlyPos = to.Position; b.FlyVel = Vector3.Zero; b.FlyGoal = null;
        b.PilotDest = to.Position;
        if (b.BackingOff) EndBackOff(b, now, "warped", 1.0);
        if (b.ClosingIn) EndCloseIn(b, now, "warped", 1.0);
        b.TargetFrame = -1000;   // (what it fights is chosen again, there)
        var mv = b.Npc.TryGet<Keen.Game2.Simulation.GameSystems.AI.AIMovementComponent>();
        try { mv?.Stop(); } catch { }
        Humanoids.NoteWarped(b.Npc);
        // powered on and the player's: it flies together where it arrived (its next step: WarpInAssemble)
        if (Reassemble && b.Ally) { b.WarpIn = true; b.WarpInPortal = portal; }
        ModLog.Write($"grid npcs: a '{b.Design.Name}' warped {(to.Position - was.Position).Length():0} m ({moved} grid(s)), to stand at {to.Position}");
        return null;
    }

    /// <summary>
    /// A powered-on body just warped: quietly powered down where it arrived and switched straight back on, so its grids fly
    /// together there (from round its standing place) and a fresh body stands up in its pose; a pilot in it stays seated
    /// (as on power-on). False: not done (it carries on as warped).
    /// </summary>
    static bool WarpInAssemble(Session server, Body b, double now)
    {
        var main = b.Main; var name = b.Design.Name;
        if (!Live(main)) return false;
        PowerDown(server, b, now, quiet: true);
        if (!Sleepers.TryGetValue(main, out var sl)) return true;
        sl.At = b.LastAt; sl.MainAt = null; sl.MainDown = null;   // (it stands where the warp put it)
        WakeUp(server, main, name, sl);
        var a = Assemblies.FirstOrDefault(x => x.Main == main);
        bool portal = b.WarpInPortal;
        if (a != null) { if (portal) PortalAssembly(a, reverse: false); else ScatterAssembly(a); }
        ModLog.Write($"grid npcs: a warped-in '{name}' {(a == null ? "stands up where it arrived" : portal ? "comes out of a portal where it arrived" : "flies together where it arrived (its parts scattered round its standing place first)")}");
        return true;
    }

    /// <summary>A warped-in body's parts start scattered round where it will stand (its torso just over it), tumbled, to
    /// fly together from there; a pilot's seat only a little way off, barely turned.</summary>
    static void ScatterAssembly(Assembly a)
    {
        var rnd = new Random(unchecked(Environment.TickCount ^ a.Main.GetHashCode()));
        for (int i = 0; i < a.Grids.Count; i++)
        {
            var centre = CentreOf(a.To[i], a.Local[i]);
            var off = (Vector3)(centre - a.Middle); off -= a.Up * Vector3.Dot(off, a.Up);
            if (off.LengthSquared() < 0.01f) { float ang = (float)(rnd.NextDouble() * 2 * Math.PI); off = a.AxisA * MathF.Cos(ang) + a.AxisB * MathF.Sin(ang); }
            off = Vector3.Normalize(off);
            bool torso = a.Parent[i] < 0, seated = Reseats.Any(r => r.OldGrid == a.Grids[i]);
            float reach = torso ? 0f : a.Size * (seated ? 0.3f : 0.8f + 0.7f * (float)rnd.NextDouble());
            float rise = a.Size * (torso ? 0.25f : seated ? 0.15f : 0.2f + 0.6f * (float)rnd.NextDouble());
            var axis = new Vector3((float)rnd.NextDouble() - 0.5f, (float)rnd.NextDouble() - 0.5f, (float)rnd.NextDouble() - 0.5f);
            axis = axis.LengthSquared() < 1e-4f ? a.Up : Vector3.Normalize(axis);
            float tumble = torso || seated ? 0.3f * (float)rnd.NextDouble() : (float)(rnd.NextDouble() * 2 * Math.PI);
            var q = Quaternion.Normalize(Quaternion.Concatenate(a.To[i].Orientation, Quaternion.CreateFromAxisAngle(axis, tumble)));
            var c = centre + (Vector3D)(off * reach + a.Up * rise);
            a.From[i] = new WorldTransform(c - (Vector3D)Vector3.Transform(a.Local[i], q), q);
            var o2 = (Vector3)(c - a.Middle);
            a.Phase[i] = MathF.Atan2(Vector3.Dot(o2, a.AxisB), Vector3.Dot(o2, a.AxisA));
            if (Live(a.Grids[i])) try { a.Grids[i].Data.SetWorldTransform(a.From[i]); } catch { }
        }
    }
}
