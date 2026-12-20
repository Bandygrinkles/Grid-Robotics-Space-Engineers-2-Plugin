using System;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics.Data;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// GK's docked parts are one body with the part they are on, as the game holds a connected connector. The ship's crane,
/// drill and legs each hang from the hull by a docked module (a 2-block one under the crane); on a fixed joint of the
/// physics the hull's whole weight, and what hangs below, was the physics' to work out every step, it gave, and the parts
/// were thrown. GkDockWeld makes the two grids one shared motion while both are on the physics: nothing left between them
/// to give. A speed the mod gives either is an impulse on that body, so gravity, drags and damping still work.
///
/// Held joints keep their own limits set to the angle they have (GkHolds): as the game's own lock too for a day, held
/// groups and limbs could no longer be dragged, so that was taken back.
///
/// Two of the game's own crashes stay out of reach (see se2-shared-motion): a grid in a shared motion never goes on or off the
/// physics (GkSimOn, GkSimOff wait a tick for its lock to be let go), and a lock is never made and let go in one tick.
/// </summary>
public static partial class GridNpc
{
    sealed partial class GkCopy
    {
        public long[] WeldAt;          // each part: the frame its lock (a docked part's shared motion; a design's lock let go) was last changed
        public bool[] DesignLocked;    // joints locked in the design itself: let go as it is made ready; their parts ride as docked ones (GkFixed)
        public int[] LeaveWait; public bool LeaveTold;   // ticks running a part has waited to come off the physics
        public Keen.VRage.Physics.IPhysics Phys;                                   // the server's physics (the docked parts' joints)
        public Keen.VRage.Physics.Constraints.IPhysicsConstraint[] DockWeld;      // each docked part: its shared motion with its part (both on the physics), in place of its fixed joint
        public readonly System.Collections.Generic.HashSet<Entity> Leaving = new();   // parts waiting a tick to come off the physics (their locks let go): no gravity meanwhile
    }

    /// <summary>The block of joint i that locks (a hinge's or rotor's base, a piston's base).</summary>
    static (HingeComponent H, PistonComponent P) GkLockBlock(MechanicalBlockComponent j)
    {
        if (j == null) return (null, null);
        if (j is HingeComponent h) return (h, null);
        if (j is PistonComponent p) return (null, p);
        try
        {
            var o = j.GetConnectedComponent();
            if (o is HingeComponent h2) return (h2, null);
            if (o is PistonComponent p2) return (null, p2);
        }
        catch { }
        return (null, null);
    }

    /// <summary>Every shared motion at part i let go (its own as a docked part, its docked parts'): before it goes on or off the
    /// physics.</summary>
    static void GkUnweldAround(GkCopy c, int i)
    {
        if (GkDockWelded(c, i)) GkDockWeld(c, i, false);
        for (int k = 1; k < c.Grids.Length && k < c.EditorParts.Length; k++)
            if (c.EditorParts[k].Parent == i && GkDockWelded(c, k)) GkDockWeld(c, k, false);
    }

    static bool GkDockWelded(GkCopy c, int i) => c.DockWeld != null && i >= 0 && i < c.DockWeld.Length && c.DockWeld[i] != null;

    /// <summary>
    /// A docked part (a connector's, in the design) held on its part as the game holds a connected connector: one body of
    /// the physics with it (a shared motion) while both are on the physics, else on its fixed joint (the ship's crane,
    /// drill and legs each hang from the hull by a docked module; on a fixed joint the hull's whole weight on its legs, and
    /// the drill's 1,900 blocks below it, were the physics' to work out every step, and it gave). False: not now (changed
    /// already this tick, or one of the two is off the physics).
    /// </summary>
    static bool GkDockWeld(GkCopy c, int i, bool on)
    {
        if (c.Phys == null || c.DockFix == null || i <= 0 || i >= c.DockFix.Length || c.Start == null) return false;
        c.DockWeld ??= new Keen.VRage.Physics.Constraints.IPhysicsConstraint[c.Grids.Length];
        if ((c.DockWeld[i] != null) == on) return true;
        if (c.WeldAt == null || c.WeldAt.Length != c.Grids.Length) c.WeldAt = new long[c.Grids.Length];
        if (c.WeldAt[i] == _frame) return false;   // (made and let go in one tick: the game keeps the link for good)
        int par = i < c.EditorParts.Length ? c.EditorParts[i].Parent : -1;
        var gi = c.Grids[i]; var gp = par >= 0 && par < c.Grids.Length ? c.Grids[par] : null;
        if (gi == null || gp == null || !Live(gi) || !Live(gp) || i >= c.Start.Length || par >= c.Start.Length) return false;
        if (on && (!gi.Data.Has<IsSimulated>() || !gp.Data.Has<IsSimulated>())) return false;
        // (on a joint locked in its design: its own hinge or piston is still there, beside its fixed joint, so never a shared
        // motion with it: the two grids one body with a joint between them is no state the game ever makes)
        if (on && c.DesignLocked != null && i < c.DesignLocked.Length && c.DesignLocked[i]) return false;
        try
        {
            var at = RigRel(c.Start[i] * Matrix.Invert(c.Start[par]));   // (where it sits on its part: GkDocksFix's)
            if (on)
            {
                if (c.DockFix[i] != null) { c.Phys.DestroyConstraint(c.DockFix[i]); c.DockFix[i] = null; }
                c.DockWeld[i] = c.Phys.AllocateConstraint(gi.DEntity, gp.DEntity, new Keen.VRage.Physics.Constraints.Arguments.SharedMotionConstraintArgs { PivotA = RelativeTransform.Identity, PivotB = at });
            }
            else
            {
                c.Phys.DestroyConstraint(c.DockWeld[i]); c.DockWeld[i] = null;
                c.DockFix[i] = c.Phys.AllocateConstraint(gi.DEntity, gp.DEntity, new Keen.VRage.Physics.Constraints.Arguments.FixedConstraintArgs { PivotA = RelativeTransform.Identity, PivotB = at });
            }
        }
        catch (Exception e) { if (!_gkErrLogged) { _gkErrLogged = true; ModLog.Error("rig editor (GK): a docked part's lock", e); } return false; }
        c.WeldAt[i] = _frame;
        return true;
    }

    /// <summary>Part i put on the physics, unless it is in a shared motion now (then its locks are let go and it goes on
    /// next tick: the game's own crash, a grid's motion changed while it shares one). True: it is on the physics.</summary>
    static bool GkSimOn(GkCopy c, int i)
    {
        var g = i >= 0 && i < c.Grids.Length ? c.Grids[i] : null;
        if (g == null || !Live(g)) return false;
        if (g.Data.Has<IsSimulated>()) return true;
        if (InGroup(g)) { GkUnweldAround(c, i); return false; }
        GkClashGhost(c, i);   // (set into another part of the copy: it passes through the copy until it is clear, GridNpcGkClash.cs)
        g.Data.Set(default(IsSimulated));
        return true;
    }

    /// <summary>Part i taken off the physics (at rest first), unless it is in a shared motion now (then its locks are let go
    /// and it comes off next tick). True: it is off the physics.</summary>
    static bool GkSimOff(GkCopy c, int i)
    {
        var g = i >= 0 && i < c.Grids.Length ? c.Grids[i] : null;
        if (g == null || !Live(g)) return false;
        if (!g.Data.Has<IsSimulated>()) return true;
        if (g.Data.TryGet<RigidBodyData>(out var rb)) { rb.LinearVelocity = Vector3.Zero; rb.AngularVelocity = Vector3.Zero; g.Data.Set(rb); }   // (at rest before it leaves the physics)
        if (InGroup(g) || GkWeldedNow(c, i))
        {
            GkUnweldAround(c, i); c.Leaving.Add(g);
            if (c.LeaveWait == null || c.LeaveWait.Length != c.Grids.Length) c.LeaveWait = new int[c.Grids.Length];
            if (++c.LeaveWait[i] == 120 && !c.LeaveTold)
            {
                c.LeaveTold = true;
                ModLog.Write($"rig editor (GK): '{c.Name}''s {(i < c.EditorParts.Length ? Role(c.EditorParts[i]) : $"part {i}")} has waited 2 s to come off the physics: it is held in a shared motion of the game's the editor didn't make (a lock or connection of its own), so it stays on the physics");
            }
            return false;
        }
        if (c.LeaveWait != null && i < c.LeaveWait.Length) c.LeaveWait[i] = 0;
        g.Data.TryRemove<IsSimulated>();
        return true;
    }

    /// <summary>Is part i in a shared motion the editor made (it or a part docked on it), or was one made or let go this tick
    /// (its link changes after this step's changes of motion: the part waits a tick)?</summary>
    static bool GkWeldedNow(GkCopy c, int i)
    {
        if (c.Grids == null || c.EditorParts == null) return false;
        bool At(int k) => k > 0 && k < c.Grids.Length && (GkDockWelded(c, k) || (c.WeldAt != null && k < c.WeldAt.Length && c.WeldAt[k] == _frame));
        if (At(i)) return true;
        for (int k = 1; k < c.Grids.Length && k < c.EditorParts.Length; k++) if (c.EditorParts[k].Parent == i && At(k)) return true;
        return false;
    }

    /// <summary>As the copy is made ready, before its docked parts' joints are made: joints locked in the design are let go (no
    /// grid of it is in a shared motion it didn't make when it goes on or off the physics), and their parts ride with theirs as
    /// a docked part does (GkFixed): set where they sit on it, on its fixed joint (never a shared motion: their own hinge or
    /// piston is still there, GkDockWeld). A locked joint doesn't turn in the game either.</summary>
    static void GkWeldReady(GkCopy c)
    {
        int n = c.Grids.Length;
        if (c.DesignLocked == null || c.DesignLocked.Length != n) c.DesignLocked = new bool[n];   // (kept if read before: a joint let go here reads unlocked after)
        if (c.WeldAt == null || c.WeldAt.Length != n) c.WeldAt = new long[n];
        int locked = 0;
        for (int i = 1; i < n && c.Joints != null && i < c.Joints.Length; i++)
        {
            var (h, p) = GkLockBlock(c.Joints[i]);
            try
            {
                if ((h != null && h.Locked) || (p != null && p.Locked))
                {
                    c.DesignLocked[i] = true; locked++;
                    if (h != null) h.SetLocked(false); else p.SetLocked(false);
                    c.WeldAt[i] = _frame;
                    // (its limits read again off its own hinge or piston, made just now: locked, it had none to read)
                    var pc = ConstraintOf(c.Joints[i]);
                    if (c.Limits != null && i < c.Limits.Length && pc != null)
                    {
                        if (pc.TryGet<Keen.VRage.Physics.Constraints.Data.IHingeConstraint>(out var hc)) { c.Limits[i] = (hc.MinAngularLimit, hc.MaxAngularLimit); if (hc.MotorEnabled) hc.MotorEnabled = false; }
                        else if (pc.TryGet<Keen.VRage.Physics.Constraints.Data.IPrismaticConstraint>(out var pr)) { c.Limits[i] = (pr.MinLinearLimit, pr.MaxLinearLimit); if (pr.MotorEnabled) pr.MotorEnabled = false; }
                    }
                }
            }
            catch { }
        }
        if (locked > 0) ModLog.Write($"rig editor (GK): {locked} joint(s) of '{c.Name}' are locked in its design: their parts ride with the parts they are on, as docked parts do (on a fixed joint)");
    }
}
