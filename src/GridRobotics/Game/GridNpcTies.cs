using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Physics;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// What ties a body to something else in the game's physics: a landing gear locked, a connector connected. Either joins
/// the two grids in one shared motion (the game's MultiEntitySharedMotionSessionComponent: each grid in it carries a
/// SharedMotionData).
///
/// Two crashes came from here, both an access violation in HkWorld.SetMotionMassProperties, both in the physics step
/// after a parked mech's grids were taken off the physics:
/// - a grid's motion type (on the physics, off it: IsSimulated) was changed while the grid was in a shared motion. Each
///   step the game changes motion types first and takes grids out of shared motions after, so a lock let go and a grid
///   taken off the physics in the same tick does that;
/// - a landing gear was locked and unlocked in the same tick. Each step the game takes shared-motion links off first and
///   puts new ones on after: the unlock found no link yet and did nothing, the lock's link was then made and stayed for
///   good, with no lock behind it. The mech's grids left the physics a moment later, still in that shared motion.
///
/// The rules here, checked against the physics itself (not by waiting):
/// - a grid goes on or off the physics only while it is in no shared motion (InGroup). A lock asked in the same tick is
///   fine: its link is made after the motion types are changed;
/// - a lock or connection is let go only once it has reached the physics (two ticks old, its grid in a shared motion).
/// A body that rides (parked on a ship, docked) lets go of what holds it first and stays riding, inert, until then.
/// </summary>
public static partial class GridNpc
{
    const double TieWait = 0.3;   // s (only where the physics can't be asked: SharedKnown false)

    sealed partial class Body
    {
        public int TiesCount = -1;             // how many ties it has now (-1: not looked at yet)
        public double TiesChangedAt = -100;    // when that last changed, or one was asked to lock or let go
        public double TiesAskedAt = -100;      // when its ties were last asked to let go
        public bool RideStopWanted;            // it is to walk again once nothing of it shares a motion
        public double RideStopAskedAt = -100; public string RideStopNotice; public bool RideStopTold;
        public double LockHoldOff = -100;      // nothing of it locks or docks before then (a warp is coming)
        public bool ExitWanted;                // landed: off the physics once nothing of it shares a motion
        public bool GroupWaitLogged;
    }

    static bool Connected(ConnectorComponent c) { try { return c != null && c.IsConnected; } catch { return false; } }

    // ---------- the physics' own word ----------
    static Func<DEntityContext, bool> _hasShared;          // the game's own tag read fast (a compiled call)
    static System.Reflection.MethodInfo _hasSharedSlow;    // ... or by reflection, if the fast one can't be made
    static bool _sharedProbed, _sharedTried;

    /// <summary>Can the physics be asked whether a grid shares a motion? (The game's own tag for it isn't public: found
    /// by name once. Not found, after an update: the waits by time stand in.)</summary>
    static bool SharedKnown
    {
        get
        {
            if (_sharedProbed) return _hasShared != null || _hasSharedSlow != null;
            _sharedProbed = true;
            try
            {
                var tag = typeof(IPhysics).Assembly.GetType("Keen.VRage.Physics.Havok.MotionSharing.SharedMotionData");
                var has = typeof(DEntityContext).GetMethods().FirstOrDefault(m => m.Name == "Has" && m.IsGenericMethodDefinition && m.GetParameters().Length == 0);
                if (tag != null && has != null)
                {
                    _hasSharedSlow = has.MakeGenericMethod(tag);
                    try
                    {
                        var ctx = Expression.Parameter(typeof(DEntityContext), "c");
                        _hasShared = Expression.Lambda<Func<DEntityContext, bool>>(Expression.Call(ctx, _hasSharedSlow), ctx).Compile();
                    }
                    catch (Exception e) { _hasShared = null; ModLog.Error("grid npcs: the shared-motion tag's fast reader (read by reflection instead)", e); }
                }
                ModLog.Write(_hasSharedSlow != null
                    ? "grid npcs: a grid's shared motion (a locked landing gear, a connected connector) is read from the game's physics: its grids go on and off the physics only while none of them is in one"
                    : "grid npcs: the game's shared-motion tag wasn't found (an update?): a body's locks are given a moment by the clock instead");
            }
            catch (Exception e) { _hasShared = null; _hasSharedSlow = null; ModLog.Error("grid npcs: finding the game's shared-motion tag", e); }
            return _hasShared != null || _hasSharedSlow != null;
        }
    }

    /// <summary>Is a grid in a shared motion now, as the physics has it (a lock or connection that has reached it)?
    /// (A reader that fails is dropped: the slow one, then the waits by time; that once it answers yes: nothing is
    /// changed on a guess.)</summary>
    static bool InGroup(Entity g)
    {
        if (g == null || !SharedKnown) return false;
        // a grid that is gone shares nothing (asked about an arm whose grid had just been destroyed, the read threw
        // inside the game, and both readers were dropped for the rest of the session over it)
        try { if (!Live(g)) return false; } catch { return false; }
        if (_hasShared != null)
        {
            try { bool r = _hasShared(g.Data); _sharedTried = true; _sharedFails = 0; return r; }
            catch (Exception e)
            {
                if (!SafeLive(g)) return false;
                if (++_sharedFails < 5) return true;   // (asked again next time: nothing is changed on a guess)
                _hasShared = null; _sharedFails = 0; ModLog.Error("grid npcs: reading a grid's shared motion (the fast reader, five times running; read by reflection from here on)", e);
            }
        }
        if (_hasSharedSlow != null)
        {
            try { bool r = (bool)_hasSharedSlow.Invoke(g.Data, null); _sharedTried = true; _sharedFails = 0; return r; }
            catch (Exception e)
            {
                if (!SafeLive(g)) return false;
                if (++_sharedFails < 5) return true;
                _hasSharedSlow = null; ModLog.Error("grid npcs: reading a grid's shared motion (five times running; by the clock from here on)", e);
            }
        }
        return true;
    }
    static int _sharedFails;
    static bool SafeLive(Entity g) { try { return Live(g); } catch { return false; } }

    /// <summary>None of its grids in a shared motion.</summary>
    static bool BodyGroupFree(Body b)
    {
        if (b.Grids == null) return true;
        for (int i = 0; i < b.Grids.Length; i++)
            if (!(b.Detached != null && b.Detached[i]) && Live(b.Grids[i]) && InGroup(b.Grids[i])) return false;
        return true;
    }

    /// <summary>May its grids go on or off the physics now? None of them in a shared motion (where the physics can't be
    /// asked: nothing of it tied, and none of its ties changed for a moment).</summary>
    static bool MayChangeMotion(Body b, double now) =>
        SharedKnown ? BodyGroupFree(b) : b.TiesCount >= 0 && now - b.TiesChangedAt >= TieWait && !BodyTied(b);

    /// <summary>Has a lock or connection, first seen at a frame, reached the physics (so letting it go takes its link off)?</summary>
    static bool TieSettled(long seen, Entity block)
    {
        if (seen < 0 || _frame - seen < 2) return false;
        if (!SharedKnown || _frame - seen > 60) return true;   // (never held for good by a tag that isn't there)
        return InGroup(GearTop(block));
    }

    // ---------- what ties it ----------
    /// <summary>Is anything of the body tied to something else now?</summary>
    static bool BodyTied(Body b)
    {
        foreach (var f in b.FootGears) if (Live(f.Block) && Locked(f.Comp)) return true;
        foreach (var g in b.HandGears) if (Live(g.Block) && Locked(g.Comp)) return true;
        foreach (var c in b.Connectors) if (Live(c.Block) && Connected(c.Comp)) return true;
        return false;
    }

    /// <summary>Is it held to what it stands on or is docked to: a foot's landing gear locked, a connector connected?</summary>
    static bool HeldDown(Body b)
    {
        foreach (var f in b.FootGears) if (Live(f.Block) && Locked(f.Comp)) return true;
        foreach (var c in b.Connectors) if (Live(c.Block) && Connected(c.Comp)) return true;
        return false;
    }

    static int TieCount(Body b)
    {
        int n = 0;
        foreach (var f in b.FootGears) if (Live(f.Block) && Locked(f.Comp)) n++;
        foreach (var g in b.HandGears) if (Live(g.Block) && Locked(g.Comp)) n++;
        foreach (var c in b.Connectors) if (Live(c.Block) && Connected(c.Comp)) n++;
        return n;
    }

    /// <summary>A foot's landing gear asked to let go, once its lock has reached the physics (four times a second at most).</summary>
    static bool AskFootUnlock(Body b, FootGear f, double now)
    {
        if (!Live(f.Block) || !Locked(f.Comp) || !TieSettled(f.LockedSeen, f.Block) || now - f.AskedAt < 0.25) return false;
        f.AskedAt = now; b.TiesChangedAt = now;
        OwnGear(f.Comp, false);
        return true;
    }

    /// <summary>What holds it down (its feet, its connectors) asked to let go, each once it has reached the physics.</summary>
    static void LetGoDown(Body b, double now)
    {
        foreach (var f in b.FootGears) AskFootUnlock(b, f, now);
        foreach (var c in b.Connectors)
            if (Live(c.Block) && Connected(c.Comp) && TieSettled(c.ConnectedSeen, c.Block) && now - c.AskedAt >= 0.25) { Undock(c, now); b.TiesChangedAt = now; }
    }

    /// <summary>Everything that ties it asked to let go: what holds it down, and its hands.</summary>
    static void BodyLetGo(Body b, double now)
    {
        foreach (var g in b.HandGears.ToList())
            if (Live(g.Block) && Locked(g.Comp) && TieSettled(g.LockedSeen, g.Block)) { ReleaseHand(b, g, now, null); b.TiesChangedAt = now; }
        LetGoDown(b, now);
    }

    /// <summary>
    /// Each body tick, before its landing gears and connectors act: its ties seen (when each was first there, how many),
    /// and what waits on them: a ride that was to end ends, a landed body leaves the physics, once nothing of it shares a
    /// motion.
    /// </summary>
    static void TiesTick(Body b, double now)
    {
        foreach (var f in b.FootGears) { bool on = Live(f.Block) && Locked(f.Comp); if (!on) f.LockedSeen = -1; else if (f.LockedSeen < 0) f.LockedSeen = _frame; }
        foreach (var g in b.HandGears) { bool on = Live(g.Block) && Locked(g.Comp); if (!on) g.LockedSeen = -1; else if (g.LockedSeen < 0) g.LockedSeen = _frame; }
        foreach (var c in b.Connectors) { bool on = Live(c.Block) && Connected(c.Comp); if (!on) c.ConnectedSeen = -1; else if (c.ConnectedSeen < 0) c.ConnectedSeen = _frame; }
        int n = TieCount(b);
        if (n != b.TiesCount) { b.TiesCount = n; b.TiesChangedAt = now; }
        // rooted (a foot locked onto the ground): moved by the mod again only once that lock is off the physics too
        if (b.Rooted && (b.Riding || (!HeldDown(b) && BodyGroupFree(b) && now - b.TiesChangedAt > 0.1))) b.Rooted = false;
        if (b.ExitWanted)
        {
            if (!b.OnPhysics) b.ExitWanted = false;
            else if (MayChangeMotion(b, now)) ExitPhysics(b, kinematic: true);
            else BodyLetGo(b, now);
        }
        if (!b.RideStopWanted) return;
        if (!b.Riding) { b.RideStopWanted = false; return; }
        if (MayChangeMotion(b, now) && !HeldDown(b)) { RideStop(b, kinematic: true); return; }
        BodyLetGo(b, now);
        if (!b.RideStopTold && now - b.RideStopAskedAt > 4)
        {
            b.RideStopTold = true;
            Notices.Enqueue($"'{Hud.Name(b.Design.Name, 14)}' can't step off: a lock won't let go (no power?)");
            ModLog.Write($"grid npcs: a riding '{b.Design.Name}' is to walk again but something still ties it after 4 s (a landing gear or connector that won't let go: unpowered or broken; {b.Grids.Count(g => Live(g) && InGroup(g))} of its grid(s) in a shared motion): it stays on the physics, inert, until it does");
        }
    }

    // ---------- grids that aren't a body's (yet, or any more) ----------
    /// <summary>
    /// An assembly about to be taken off the physics (a paste flying together, a powered-down body switched on): its
    /// landing gears and its connectors to anything outside it are asked to let go (each once its grid is in the shared
    /// motion: a lock made this very tick is left for the next look). True while any of its grids is tied or still in a
    /// shared motion: the caller waits for its next look.
    /// </summary>
    static bool AssemblyTied(IReadOnlyCollection<Entity> grids, string what)
    {
        int tied = 0, asked = 0, shared = 0;
        var set = grids as HashSet<Entity> ?? new HashSet<Entity>(grids);
        foreach (var g in grids)
        {
            if (!Live(g)) continue;
            bool inGroup = InGroup(g);
            if (inGroup) shared++;
            foreach (var blk in BlocksOf(g))
            {
                try
                {
                    var mag = Find<MagneticBlockComponent>(blk);
                    if (mag != null)
                    {
                        if (mag.AutoLock) mag.AutoLock = false;   // (else it locks again at once)
                        if (mag.IsLocked) { tied++; if (inGroup || !SharedKnown) { mag.RequestUnlock(); asked++; } }
                    }
                    var con = Find<ConnectorComponent>(blk);
                    if (con != null && con.IsConnected)
                    {
                        Entity other = null;
                        try { other = con.GetConnectedRoot(); } catch { }
                        if (other != null && set.Contains(other)) continue;   // (two of its own grids: left)
                        tied++;
                        if (inGroup || !SharedKnown) { con.RequestDisconnect(); asked++; }
                    }
                }
                catch (Exception e) { if (!_tieErrLogged) { _tieErrLogged = true; ModLog.Error("grid npcs: letting go of an assembly's locks", e); } }
            }
        }
        if ((tied > 0 || shared > 0) && _frame - _tiedSaidFrame > 600)   // (told every 10 s at most while it waits)
        {
            _tiedSaidFrame = _frame;
            ModLog.Write($"grid npcs: {what}: {tied} landing gear(s) or connector(s) hold it to something ({asked} asked to let go; {shared} of its grid(s) in a shared motion): it is taken up once none is (never off the physics while one is)");
        }
        return tied > 0 || shared > 0;
    }
    static bool _tieErrLogged;
    static long _tiedSaidFrame = -100000;

    // ---------- a wreck's foot ----------
    /// <summary>
    /// A body that is destroyed (down: a wreck, left to the physics) has one of its feet's landing gears lock onto what it
    /// lies on, by itself: the only time a foot locks with no pilot's P. A powered-down body's gears are left as they are.
    /// One gear only (one at a time). Tuning grid_npc_wreck_foot_lock (default on).
    /// </summary>
    static void WreckFeet(Body b)
    {
        if (!Tuning.B("grid_npc_wreck_foot_lock", true) || b.FootGears.Count == 0) return;
        var feet = b.FootGears.Where(f => Live(f.Block)).ToList();
        if (feet.Count == 0 || feet.Any(f => Locked(f.Comp))) return;   // (one holds it already)
        var pick = feet.FirstOrDefault(f => { try { return FootHold(GearTop(f.Comp.ReadyToLockEntity)); } catch { return false; } }) ?? feet[0];
        WreckLocks.Add((pick.Comp, _frame));
    }
    static readonly List<(MagneticBlockComponent Gear, long Frame)> WreckLocks = new();
    static bool _wreckLockLogged;

    /// <summary>Once its grid is on the physics and in no shared motion: its auto-lock on (the game locks it as it comes to
    /// rest on something), locked at once if it is ready now. A lock made on a grid already on the physics is the game's
    /// own case. Given up after 10 s.</summary>
    static void WreckLockTick()
    {
        for (int i = WreckLocks.Count - 1; i >= 0; i--)
        {
            var (gear, frame) = WreckLocks[i];
            try
            {
                var blk = gear?.Entity;
                if (blk == null || !Live(blk) || _frame - frame > 600) { WreckLocks.RemoveAt(i); continue; }
                var grid = GearTop(blk);
                if (grid == null || !Live(grid)) { WreckLocks.RemoveAt(i); continue; }
                if (!grid.Data.Has<IsSimulated>() || PendingSim.Contains(grid) || InGroup(grid) || _frame - frame < 3) continue;
                WreckLocks.RemoveAt(i);
                gear.AutoLock = true;
                bool now = false;
                try { if (FootHold(GearTop(gear.ReadyToLockEntity))) { gear.RequestLock(); now = gear.IsLocked; } } catch { }
                if (!_wreckLockLogged)
                {
                    _wreckLockLogged = true;
                    ModLog.Write($"grid npcs: a destroyed body's foot landing gear locks by itself (one gear, its auto-lock on{(now ? "; locked onto what it lies on now" : "; it locks as it comes to rest on something")}): its wreck stays where it fell. Nothing else locks a foot without its pilot's P");
                }
            }
            catch (Exception e) { WreckLocks.RemoveAt(i); if (!_tieErrLogged) { _tieErrLogged = true; ModLog.Error("grid npcs: a wreck's foot lock", e); } }
        }
    }

    // ---------- a grid given back to the physics ----------
    static readonly List<Entity> PendingSim = new();   // grids to simulate again once out of their shared motion
    static bool _pendingSimLogged;

    /// <summary>A grid in a shared motion that is to be simulated again (a part shot off, a body gone down while a gear
    /// of it was locked): its gears and connectors let go, the grid simulated once it is out of it (PendingSimTick).</summary>
    static void SimulateLater(Entity g)
    {
        if (!PendingSim.Contains(g)) PendingSim.Add(g);
        LetGoGrid(g);
        if (!_pendingSimLogged) { _pendingSimLogged = true; ModLog.Write("grid npcs: a part that is to fall was held by a locked landing gear or connector (in a shared motion): let go first, given to the physics a tick or two later"); }
    }

    /// <summary>A grid's own landing gears and connectors asked to let go (the grid is in a shared motion: their locks
    /// have reached the physics).</summary>
    static void LetGoGrid(Entity g)
    {
        try
        {
            foreach (var blk in BlocksOf(g))
            {
                var mag = Find<MagneticBlockComponent>(blk);
                if (mag != null) { if (mag.AutoLock) mag.AutoLock = false; if (mag.IsLocked) mag.RequestUnlock(); }
                var con = Find<ConnectorComponent>(blk);
                if (con != null && con.IsConnected) con.RequestDisconnect();
            }
        }
        catch (Exception e) { if (!_tieErrLogged) { _tieErrLogged = true; ModLog.Error("grid npcs: letting go of a grid's locks", e); } }
    }

    /// <summary>Simulation tick: the grids waiting to be simulated again, each once it is out of its shared motion.</summary>
    static void PendingSimTick()
    {
        if (WreckLocks.Count > 0) WreckLockTick();
        if (PendingSim.Count == 0) return;
        for (int i = PendingSim.Count - 1; i >= 0; i--)
        {
            var g = PendingSim[i];
            if (g == null || !Live(g)) { PendingSim.RemoveAt(i); continue; }
            if (InGroup(g)) continue;
            PendingSim.RemoveAt(i);
            SimulateAgain(g);
        }
    }
}
