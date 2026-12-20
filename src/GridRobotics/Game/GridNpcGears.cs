using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Keen.Game2.Simulation.GameSystems.EntityDetection;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Data;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>Where a hand landing gear is: down at its side, held out to the reticle, locked onto something.</summary>
enum GearState { Down, Reaching, Locked }

/// <summary>A landing gear on a mech's arm.</summary>
sealed class HandGear
{
    public Entity Block; public MagneticBlockComponent Comp; public int Part; public string Arm;
    public GearState State;
    public Entity Target; public bool Carry;               // what it locked onto; carried in the hand (else it anchors the mech)
    public Vector3 RelPos; public Quaternion RelRot = Quaternion.Identity;   // the carried grid in the hand's grid's frame
    public double AskedAt = -100, UnlockedAt = -100;
    public long LockedSeen = -1;                          // the frame it was first seen locked (-1: not locked): GridNpcTies.cs
}

/// <summary>A landing gear on a mech's leg.</summary>
sealed class FootGear { public Entity Block; public MagneticBlockComponent Comp; public int Part; public double AskedAt = -100; public long LockedSeen = -1; }

/// <summary>
/// Landing gears on a mech. Their answers:
/// - a hand gear's hotbar slot (its Lock or Unlock): the first press holds that arm out to the reticle, the next locks it
///   onto what it touches, the one after unlocks it and lowers the arm. Locked onto a loose grid no heavier than the mech
///   (grid_npc_hand_carry x its mass) it carries it in the hand; onto a station, the ground or anything heavier it holds on
///   there: the mech stands still (Anchored) until it lets go;
/// - parked (P, the cockpit's parking key, the pad's Stay) one of its feet locks onto what it stands on (one landing gear
///   at a time). On a ship (a loose grid) it rides along, inert: its grids go to the game's physics as a powered-down
///   body's do (its joints held at the angles they have: the physics' own limits, never the blocks' settings), its feet's
///   locks hold it to the ship, its NPC is carried inside it, and it holds fire. Unparked, its feet unlock and it walks
///   again. A foot gear's own Lock/Unlock parks and unparks it too.
/// The game's own lock is used (MagneticBlockComponent.RequestLock/RequestUnlock: power, the lock's reach and its fixed
/// joint as on any grid); its presses are read from its signals. Body gears don't auto-lock (switched off when the body
/// is made): the mod locks them. Never onto the mech's own body.
/// </summary>
public static partial class GridNpc
{
    sealed partial class Body
    {
        public List<HandGear> HandGears = new(); public List<FootGear> FootGears = new();
        public List<(Entity Gear, bool Lock)> GearPressed = new();
        public bool Riding, Anchored, FeetLockedLogged, RelockLogged; public Entity RideOn; public double RideAt = -100, RideTriedAt = -100, LockFailToldAt = -100;
        public Vector3 RidePos; public Quaternion RideRot = Quaternion.Identity;   // its NPC in its torso grid's frame
        public readonly Dictionary<MechanicalBlockComponent, (float Min, float Max)> HeldJoints = new();
        public readonly Dictionary<MechanicalBlockComponent, float> HeldAt = new();   // the angle each is held at (as it was when the ride began)
        public bool FeetPark;                                 // parked by its pilot's P at its controls: one of its feet locks
        public bool Rooted;                                   // a foot locked onto the ground or a station: its grids aren't moved
        public bool ShipHold;                                 // standing on a ship that moves: one foot holds it and it rides, until the ship has been still (ShipHoldTick)
        public Entity ShipOn;                                 // ... the ship it holds on to (kept while its foot locks: the gear may not see it every look)
        public double ShipStillSince = -100, ShipHoldAt = -100;
        public Entity ShipSeen; public WorldTransform ShipSeenAt; public double ShipSeenTime = -100;   // the ship under it as last looked at (ShipMoves)
        public (Vector3 Pos, Quaternion Rot)[] RideRel;       // riding: each grid in the frame of the ship it rides
    }

    static float HandCarry => Tuning.F("grid_npc_hand_carry", 1f);   // x its own mass: the most a hand gear carries
    static readonly ConcurrentQueue<(Entity Gear, bool Lock)> GearPresses = new();     // (any thread) a gear's Lock/Unlock asked
    static readonly ConcurrentDictionary<Entity, (int N, long Frame)> OwnGearCalls = new();   // the mod's own asks (not presses)
    static readonly Dictionary<Entity, Body> GearOwners = new();
    static readonly MagneticBlockComponent.RequestLockSignal.ExternalApi GearLockAsked = e => GearAsked(e, true);
    static readonly MagneticBlockComponent.RequestUnlockSignal.ExternalApi GearUnlockAsked = e => GearAsked(e, false);
    static bool _gearErrLogged, _jointHoldLogged;

    // ---------- frames ----------
    /// <summary>A transform in another's frame (its place and turn as seen from it).</summary>
    static (Vector3 Pos, Quaternion Rot) InFrame(WorldTransform frame, WorldTransform w)
    {
        var inv = Quaternion.Inverse(frame.Orientation);
        return (Vector3.Transform((Vector3)(w.Position - frame.Position), inv), Quaternion.Normalize(inv * w.Orientation));
    }

    /// <summary>A transform in a frame back in the world.</summary>
    static WorldTransform OutOfFrame(WorldTransform frame, Vector3 pos, Quaternion rot) =>
        new(frame.Position + (Vector3D)Vector3.Transform(pos, frame.Orientation), Quaternion.Normalize(frame.Orientation * rot));

    /// <summary>The top-level entity of what a gear is on or ready for (a grid; the ground's own).</summary> <summary>What
    /// a mech's foot may lock onto: a grid (not its own body) or the ground, nothing loose that isn't a grid (a foot locked
    /// onto anything at all, a thrown beacon or a floating item too, which is soon gone).</summary>
    static bool FootHold(Entity top) =>
        top != null && Live(top) && !BodyGrids.Contains(top) && top.TryGet<CharacterLifeComponent>() == null &&
        (top.TryGet<CubeGridComponent>() != null || !top.Data.Has<DynamicTag>());

    static Entity GearTop(Entity e)
    {
        if (e == null) return null;
        try { return GridOf(e)?.GetTopLevelParent() ?? e.GetTopLevelParent() ?? e; } catch { return e; }
    }

    /// <summary>A grid the physics moves (not a station, not the ground)?</summary>
    static bool LooseGrid(Entity grid)
    {
        if (grid?.TryGet<CubeGridComponent>() == null || grid.Scene == null || !grid.Data.Has<DynamicTag>()) return false;
        var ph = grid.TryGet<GridPhysicsComponent>();
        return ph == null || ph.GridMotionType == BodyArgs.Motion.Dynamic;
    }

    static float MassOf(Entity grid) =>
        grid != null && grid.Data.TryGet<RigidBodyMassProperties>(out var mp) && mp.InvMass > 1e-9f ? 1f / mp.InvMass : float.PositiveInfinity;

    static bool Locked(MagneticBlockComponent c) { try { return c.IsLocked; } catch { return false; } }

    // ---------- the gears found, their presses ----------
    /// <summary>A body's landing gears (made with its arms): on a leg a foot, on an arm a hand (riding on that arm's gun
    /// or tools, else an arm of its own, pointing its lock's face ahead).</summary>
    static void MakeGears(Body b, List<(Entity Block, MagneticBlockComponent Comp, int Part)> found)
    {
        int autoOff = 0;
        foreach (var (blk, comp, i) in found)
        {
            string limb = b.Parts[i].Limb;
            if (limb != "leg" && limb != "arm") continue;
            try { if (comp.AutoLock) { comp.AutoLock = false; autoOff++; } } catch { }
            try
            {
                MagneticBlockComponent.RequestLockSignal.Subscribe(blk, GearLockAsked);
                MagneticBlockComponent.RequestUnlockSignal.Subscribe(blk, GearUnlockAsked);
            }
            catch (Exception e) { if (!_gearErrLogged) { _gearErrLogged = true; ModLog.Error("grid npc: listening to a landing gear's presses", e); } }
            GearOwners[blk] = b;
            if (limb == "leg") { b.FootGears.Add(new FootGear { Block = blk, Comp = comp, Part = i }); continue; }
            var g = new HandGear { Block = blk, Comp = comp, Part = i };
            int sh = ShoulderOf(b, i);
            var arm = b.GunArms.FirstOrDefault(a => a.Shoulder == sh) ?? b.ToolArms.FirstOrDefault(a => a.Shoulder == sh);
            if (arm == null)
            {
                var bw = blk.Data.GetWorldTransform();
                var dir = Vector3.Transform(Vector3.Forward, bw.Orientation);
                try
                {
                    var face = Find<ShapeEntityDetectorComponent>(blk);   // (its lock's reach: the face it locks with)
                    if (face != null)
                    {
                        var to = (Vector3)(face.GetTransform().Position - bw.Position);
                        if (to.LengthSquared() > 0.01f && to.LengthSquared() < 100f) dir = Vector3.Normalize(to);
                    }
                }
                catch { }
                arm = ArmFor(b, b.ToolArms, i, blk, b.Grids[i], dir);
            }
            g.Arm = arm.Name;
            arm.Gears.Add(g);
            b.HandGears.Add(g);
        }
        if (b.HandGears.Count + b.FootGears.Count > 0)
            ModLog.Write($"grid npcs: '{b.Design.Name}' has landing gears: {b.HandGears.Count} on its hands ({string.Join(", ", b.HandGears.Select(g => g.Arm).Distinct())}), {b.FootGears.Count} on its feet" +
                         $"{(autoOff > 0 ? $" ({autoOff} had auto-lock: off, the mod locks them)" : "")}; a hand's hotbar slot holds it out, locks, lets go; parked by its pilot (P at its controls), one foot locks");
    }

    /// <summary>A gear's Lock or Unlock was asked (its signal, any thread): a press, unless it was the mod's own.</summary>
    static void GearAsked(Entity e, bool lockIt)
    {
        if (e == null) return;
        if (OwnGearCalls.TryGetValue(e, out var own) && own.N > 0 && _frame - own.Frame <= 10)
        {
            OwnGearCalls[e] = (own.N - 1, own.Frame);
            return;
        }
        GearPresses.Enqueue((e, lockIt));
    }

    /// <summary>The mod's own lock or unlock (not a press).</summary>
    static void OwnGear(MagneticBlockComponent c, bool lockIt)
    {
        var e = c?.Entity;
        if (e == null || !Live(e)) return;
        OwnGearCalls.AddOrUpdate(e, (1, _frame), (_, v) => (_frame - v.Frame <= 10 ? v.N + 1 : 1, _frame));
        if (GearOwners.TryGetValue(e, out var owner)) owner.TiesChangedAt = ServerClock.Elapsed.TotalSeconds;   // (GridNpcTies.cs)
        try { if (lockIt) c.RequestLock(); else c.RequestUnlock(); }
        catch (Exception ex) { if (!_gearErrLogged) { _gearErrLogged = true; ModLog.Error("grid npc: locking a landing gear", ex); } }
    }

    /// <summary>Simulation tick, before the bodies: the presses since the last one, to their bodies.</summary>
    static void ReadGearPresses()
    {
        while (GearPresses.TryDequeue(out var p))
            if (GearOwners.TryGetValue(p.Gear, out var b)) b.GearPressed.Add(p);
    }

    // ---------- each tick ----------
    /// <summary>Each body tick (before its place is read): presses, its hands' locks, its feet (parked: locked, riding).</summary>
    static void GearTick(Session server, Body b, double now)
    {
        string name = $"'{Hud.Name(b.Design.Name, 14)}'";
        foreach (var (e, lockIt) in b.GearPressed)
        {
            var hg = b.HandGears.FirstOrDefault(x => x.Block == e);
            if (hg != null) { HandPress(b, hg, now, name); continue; }
            // a foot gear's own Lock (Unlock) parks (unparks) it: its feet lock as it parks
            if (b.Ally && b.FootGears.Any(x => x.Block == e) && lockIt != b.StayWanted) PressPark(b.Npc, feet: true);
        }
        b.GearPressed.Clear();
        foreach (var g in b.HandGears) HandKeep(b, g, now, name);
        b.Anchored = b.HandGears.Any(g => g.State == GearState.Locked && g.Target != null && !g.Carry);
        if (b.FootGears.Count > 0) Feet(server, b, now, name);
    }

    /// <summary>A hand gear's press: out to the reticle, locked onto what it touches, let go.</summary>
    static void HandPress(Body b, HandGear g, double now, string name)
    {
        switch (g.State)
        {
            case GearState.Down:
                g.State = GearState.Reaching;
                Notices.Enqueue($"{name} reaches out its {g.Arm}. Press again to lock");
                ModLog.Write($"grid npcs: a '{b.Design.Name}' holds its {g.Arm}'s landing gear out (its hotbar slot pressed)");
                break;
            case GearState.Reaching:
                Entity ready = null;
                try { ready = g.Comp.ReadyToLockEntity; } catch { }
                var top = GearTop(ready);
                if (top == null) { Notices.Enqueue($"{name}'s hand touches nothing to lock onto"); break; }
                if (BodyGrids.Contains(top)) { Notices.Enqueue($"{name}'s hand is on a mech's body"); break; }
                g.State = GearState.Locked; g.AskedAt = now; g.Target = null;
                if (!Locked(g.Comp)) OwnGear(g.Comp, true);
                break;
            default:
                ReleaseHand(b, g, now, $"{name} lets go");
                break;
        }
    }

    /// <summary>A hand gear, each tick: locked only when asked; what it locked onto carried or held on to; a lock lost.</summary>
    static void HandKeep(Body b, HandGear g, double now, string name)
    {
        if (!Live(g.Block) || b.Detached[g.Part]) return;
        bool locked = Locked(g.Comp);
        if (g.State != GearState.Locked)
        {
            // (the game's own lock on a press while it was down or held out: undone, it locks on the next press. Only
            // once that lock has reached the physics: let go in the tick it was made, its link stayed for good, GridNpcTies.cs)
            if (locked && now - g.UnlockedAt > 0.5 && TieSettled(g.LockedSeen, g.Block)) { g.UnlockedAt = now; OwnGear(g.Comp, false); }
            if (g.State == GearState.Reaching && !b.Piloted) { g.State = GearState.Down; }   // (its pilot gone: the arm down)
            return;
        }
        if (locked && g.Target == null) { HandLocked(b, g, now, name); return; }
        // (the game moves a lock onto whatever its reach meets first: locked onto something else now, it is looked at again)
        if (locked && g.Target != null && _frame % 15 == 0)
        {
            Entity on = null;
            try { on = g.Comp.LockedEntity; } catch { }
            var top = GearTop(on);
            if (top != null && top != g.Target) { ForgetCarried(g); g.Target = null; g.Carry = false; HandLocked(b, g, now, name); return; }
        }
        if (!locked && now - g.AskedAt > 1.0)
        {
            bool had = g.Target != null;
            ForgetCarried(g);
            g.Target = null; g.Carry = false;
            g.State = b.Piloted ? GearState.Reaching : GearState.Down;
            Notices.Enqueue(had ? $"{name}'s hand lost its grip" : $"{name}'s hand couldn't lock");
            ModLog.Write($"grid npcs: a '{b.Design.Name}''s {g.Arm} landing gear {(had ? "lost its lock" : "didn't lock (out of reach, or no power)")}");
        }
    }

    /// <summary>A hand gear has locked: what onto (its own body: let go at once), carried or held on to.</summary>
    static void HandLocked(Body b, HandGear g, double now, string name)
    {
        Entity on = null;
        try { on = g.Comp.LockedEntity; } catch { }
        var top = GearTop(on);
        if (top == null) return;
        if (BodyGrids.Contains(top))
        {
            if (!TieSettled(g.LockedSeen, g.Block)) return;   // (let go once its lock has reached the physics: looked at again next tick)
            OwnGear(g.Comp, false); g.State = GearState.Reaching; g.UnlockedAt = now;
            Notices.Enqueue($"{name}'s hand is on a mech's body");
            return;
        }
        g.Target = top;
        float mass = MassOf(top), most = MathF.Max(500f, b.Mass) * HandCarry;
        g.Carry = LooseGrid(top) && mass <= most;
        string what = top.TryGet<CubeGridComponent>()?.DisplayName.ToString() ?? "the ground";
        if (g.Carry)
        {
            var hw = b.Grids[g.Part].Data.GetWorldTransform();
            (g.RelPos, g.RelRot) = InFrame(hw, top.Data.GetWorldTransform());
            Notices.Enqueue($"{name} holds '{Hud.Name(what, 14)}' in its hand");
        }
        else Notices.Enqueue($"{name} holds on: it stays put");
        ModLog.Write($"grid npcs: a '{b.Design.Name}''s {g.Arm} landing gear locks onto '{what}' ({(float.IsInfinity(mass) ? "no mass: a station or the ground" : $"{mass:0} kg")}): " +
                     (g.Carry ? "carried in its hand" : $"it holds on there (more than {most:0} kg, or not loose): it stands still until it lets go"));
    }

    /// <summary>A hand gear unlocked and its arm lowered.</summary>
    static void ReleaseHand(Body b, HandGear g, double now, string say)
    {
        // (a lock not yet in the physics is let go from its own tick, once it is: HandKeep)
        bool settled = TieSettled(g.LockedSeen, g.Block);
        if (Locked(g.Comp) && settled) OwnGear(g.Comp, false);
        ForgetCarried(g);
        g.State = GearState.Down; g.Target = null; g.Carry = false; g.UnlockedAt = settled ? now : now - 1;
        if (say != null) Notices.Enqueue(say);
        ModLog.Write($"grid npcs: a '{b.Design.Name}''s {g.Arm} landing gear lets go");
    }

    /// <summary>Is this arm's hand gear holding on to something it doesn't carry (the arm stays put)?</summary>
    static bool GearHolds(GunArm arm) => arm.Gears.Any(g => g.State == GearState.Locked && g.Target != null && !g.Carry);

    /// <summary>After its grids are placed: what its hands carry goes with them (sent by the next physics step).</summary>
    static void CarryTick(Body b)
    {
        foreach (var g in b.HandGears)
        {
            if (g.State != GearState.Locked || !g.Carry || g.Target == null) continue;
            if (!Live(g.Target) || !Live(b.Grids[g.Part])) continue;
            var w = OutOfFrame(b.Grids[g.Part].Data.GetWorldTransform(), g.RelPos, g.RelRot);
            if (ScriptMods.Has("GridRobotics.Ships")) try { PlaceCarried(g.Target, w); } catch { }
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void PlaceCarried(Entity grid, WorldTransform w)
    {
        var placed = GridRobotics.Ships.ShipMotion.Placed;
        if (!placed.TryGetValue(grid, out var p)) placed[grid] = p = new GridRobotics.Ships.ShipMotion.Place();
        p.Pos = w.Position; p.Rot = w.Orientation; p.Dt = 1f / 60f; p.MaxLinear = 60f; p.MaxAngular = 8f;
        p.At = GridRobotics.Ships.ShipMotion.Now;
    }

    static void ForgetCarried(HandGear g)
    {
        if (g.Carry && g.Target != null) try { ForgetPlace(g.Target); } catch { }
    }

    // ---------- its feet: parked, one locked; on a ship, riding ----------
    /// <summary>
    /// Parked (on the ground, standing): one of its feet's landing gears locks onto what it is ready for. One at a time:
    /// any other that is locked lets go. On a loose grid (a ship) its foot locks and its grids go onto the physics in the
    /// same tick (RideStart): it rides along. Not parked: its foot lets go, and it is off the physics again once none of
    /// its grids is in a shared motion (GridNpcTies.cs). Every 10 ticks.
    /// </summary>
    static void Feet(Session server, Body b, double now, string name)
    {
        if (b.Riding && !b.RideStopWanted && (!Live(b.RideOn) || b.Detached[0] || !Live(b.Grids[0])))
        {
            RideStop(b, kinematic: true, $"{name}: what it stood on is gone");   // (once nothing of it shares a motion: GridNpcTies.cs)
        }
        if (_frame % 10 != 0) return;
        // only parked by its pilot's P at its controls (FeetPark): not standing by with no Mecha Brain, not on the pad's
        // Stay, not after it is assembled. Told to walk again, or about to be warped: nothing locks. The one other time:
        // the ship it stands on moves (ShipHold)
        ShipHoldTick(b, now, name);
        bool want = (b.FeetPark || b.ShipHold) && b.Parked && !b.Flying && !b.Legless && !b.RideStopWanted && now >= b.LockHoldOff;
        var feet = b.FootGears.Where(f => Live(f.Block) && !b.Detached[f.Part]).ToList();
        var locked = feet.Where(f => Locked(f.Comp)).ToList();
        if (!want)
        {
            // its foot lets go first (once its lock has reached the physics); its grids leave the physics only once none of
            // them is in a shared motion (the two crashes of and 12-15: GridNpcTies.cs)
            foreach (var f in locked) AskFootUnlock(b, f, now);
            if (b.Riding && !DockWant(b, now)) RideStop(b, kinematic: true, $"{name} unlocks its foot");   // (docked by a connector that still wants it: it rides on)
            else if (locked.Count > 0 && b.FeetLockedLogged && !b.Riding) Notices.Enqueue($"{name} unlocks its foot");
            if (!b.Riding) b.FeetLockedLogged = false;
            return;
        }
        if (locked.Count == 0 && b.Rooted && BodyGroupFree(b)) b.Rooted = false;   // (its lock was lost: it stands on its own again)
        // one at a time: any locked beyond the first lets go
        for (int k = 1; k < locked.Count; k++) AskFootUnlock(b, locked[k], now);
        if (locked.Count > 0)
        {
            var held = locked[0];
            Entity on = null;
            try { on = GearTop(held.Comp.LockedEntity); } catch { }
            if (!FootHold(on)) { AskFootUnlock(b, held, now); return; }   // (onto its own body, or someone)
            if (LooseGrid(on) && !b.Riding)
            {
                // locked onto a ship while the mod still moves it (its gear's own Lock pressed, a save): the foot the mod
                // moves would hold the ship still. It lets go; then it locks and goes onto the physics in one tick
                if (AskFootUnlock(b, held, now) && !b.RelockLogged)
                {
                    b.RelockLogged = true;
                    ModLog.Write($"grid npcs: a parked '{b.Design.Name}''s foot was locked onto a ship while the mod still moved it: let go, to lock again as its grids go onto the physics (in the same tick)");
                }
                return;
            }
            if (!b.Riding) b.Rooted = true;   // (the ground, a station: its grids aren't moved while its foot holds on)
            if (!b.FeetLockedLogged)
            {
                b.FeetLockedLogged = true;
                Notices.Enqueue(b.Riding ? $"{name} locks a foot: it rides along" : $"{name} locks a foot");
                ModLog.Write($"grid npcs: a parked '{b.Design.Name}' locks one of its {feet.Count} foot landing gear(s) (one at a time){(b.Riding ? $" onto '{b.RideOn?.TryGet<CubeGridComponent>()?.DisplayName}': it rides along on the physics, inert" : "")}");
            }
            if (b.Riding && _frame % 30 == 0) HoldJoints(b);   // (as the game may set a joint's limits again)
            return;
        }
        // none locked. Riding with its lock lost (no power, its gear broken or pulled off) and no connector holding it:
        // it walks again (its grids meet no grid while it rides: left on the physics it would fall through the ship)
        if (b.Riding)
        {
            if (!DockHolds(b) && now - b.RideAt > 0.5)
            {
                ModLog.Write($"grid npcs: a riding '{b.Design.Name}' has no foot locked any more (no power, its gear broken or pulled off): off the physics again");
                RideStop(b, kinematic: true, $"{name}'s foot let go");
            }
            return;
        }
        if (b.Docking) return;   // (its connector docks it: GridNpcConnectors.cs)
        // the first foot ready for something to hold on to (never its own body, nor someone)
        FootGear pick = null; Entity top = null;
        foreach (var f in feet)
        {
            if (now - f.AskedAt < 1.0) continue;
            Entity r = null;
            try { r = f.Comp.ReadyToLockEntity; } catch { }
            var t = GearTop(r);
            if (!FootHold(t)) continue;
            pick = f; top = t; break;
        }
        if (pick == null) return;
        if (!LooseGrid(top))
        {
            // the ground, a station: locked where it stands, and from this tick the mod moves none of its grids (Rooted)
            // until the lock is off the physics again: a grid the physics holds to the ground is never put anywhere
            // (five seconds after a foot locked onto the ground, every joint on its torso let go)
            pick.AskedAt = now; OwnGear(pick.Comp, true);
            if (Locked(pick.Comp)) b.Rooted = true;
            return;
        }
        // a ship: its foot locks and its grids go onto the physics in the same tick. The physics changes how a grid moves
        // first and joins locked grids after, so the lock never meets a grid the mod still moves, and the grids are never
        // on the physics with nothing holding them (locked a moment after, a mech on its ship's hangar floor was thrown
        // about at 30 to 50 m/s before any lock held it)
        if (now - b.RideTriedAt < 3) return;
        if (server.TryGet<IPhysics>() == null || b.Detached[0] || !Live(b.Grids[0])) return;
        if (!MayChangeMotion(b, now))
        {
            // (a hand holding on to something: its grid is in a shared motion; it stays as it is, moved by the mod)
            if (!b.GroupWaitLogged) { b.GroupWaitLogged = true; ModLog.Write($"grid npcs: a parked '{b.Design.Name}' doesn't lock onto the ship under it yet: one of its grids is in a shared motion (a hand's landing gear holding on, a connector)"); }
            return;
        }
        b.RideTriedAt = now; pick.AskedAt = now;
        OwnGear(pick.Comp, true);
        if (!Locked(pick.Comp))
        {
            if (now - b.LockFailToldAt > 30)
            {
                b.LockFailToldAt = now;
                Notices.Enqueue($"{name}'s foot couldn't lock");
                ModLog.Write($"grid npcs: a parked '{b.Design.Name}''s foot landing gear didn't lock onto the ship under it (no power, or switched off): it stays as it is, moved by the mod");
            }
            return;
        }
        RideStart(server, b, top);
    }

    /// <summary>
    /// Held on for a warp (HoldForWarp: the Grid Warp of the grid it stands on): one of its feet locks and it rides along
    /// until the warp is over and the ship has been still two seconds; then it walks again. A ship that merely moves no
    /// longer makes it hold on (it walks on it, GridNpcDeck.cs); its feet lock otherwise only on its pilot's P, the Mech
    /// Command Pad's Park and a wreck's. Every 10 ticks, with Feet. Holding on counts as parked (UpdatePark).
    /// </summary>
    static void ShipHoldTick(Body b, double now, string name)
    {
        if (!b.Ally || b.Flying || b.Legless || b.Released || b.FootGears.Count == 0) { b.ShipHold = false; b.ShipOn = null; return; }
        // (a pilot at its controls has it: their P parks it with its foot; it never holds on by itself under them.)
        if (b.Piloted)
        {
            if (b.ShipHold) ModLog.Write($"grid npcs: a '{b.Design.Name}' lets go of the ship it held on to: its pilot has it");
            b.ShipHold = false; b.ShipOn = null; b.ShipSeen = null;
            return;
        }
        Entity ship = b.Riding && Live(b.RideOn) ? b.RideOn : null;
        if (ship == null)
            foreach (var f in b.FootGears)
            {
                if (!Live(f.Block) || b.Detached[f.Part]) continue;
                Entity r = null;
                try { r = f.Comp.ReadyToLockEntity; } catch { }
                var t = GearTop(r);
                if (FootHold(t) && LooseGrid(t)) { ship = t; break; }
            }
        // (holding on: the ship as it was last seen under it, while its foot's lock is still being made: the gear doesn't
        // report it at every look, and letting go for that would lock and unlock every few ticks)
        if (ship == null && b.ShipHold && Live(b.ShipOn)) ship = b.ShipOn;
        float speed = 0f;
        bool moves = ship != null && ShipMoves(b, ship, now, out speed);
        if (moves) b.ShipStillSince = now;
        // it holds on by itself only while the grid under it is warped (HoldForWarp, from ShipWarp): on a ship that merely
        // moves it walks (GridNpcDeck.cs).
        if (!b.ShipHold) return;
        // its foot hasn't locked in 4 s (no power, its gear not on the deck, the ship in a shared motion it can't join): it
        // stands by itself again
        if (!b.Riding && now - b.ShipHoldAt > 4.0)
        {
            b.ShipHold = false; b.ShipOn = null;
            Notices.Enqueue($"{name}'s foot couldn't hold the ship: it stands by itself");
            ModLog.Write($"grid npcs: a '{b.Design.Name}' couldn't lock a foot onto the ship under it in 4 s (no power, its gear not on the deck, or a shared motion it can't join): it stands by itself again");
            return;
        }
        // (held for a warp: until the warp is over and the ship has been still 2 s)
        if (ship == null || (!moves && !ShipWarp.Warping(ship) && now - b.ShipStillSince > 2.0 && now - b.ShipHoldAt > 2.0))
        {
            b.ShipHold = false; b.ShipOn = null;
            Notices.Enqueue(ship == null ? $"{name} lets go: nothing under it to hold" : $"{name} lets go: the ship is still");
            ModLog.Write($"grid npcs: a '{b.Design.Name}' lets go of the ship it rode ({(ship == null ? "it is gone from under it" : "still for 2 s")}): it walks again");
        }
    }

    /// <summary>
    /// Does the ship under a body move: over half a metre a second, or turning over 0.05 rad/s, as far as it went since it
    /// was last looked at (a sixth of a second before)? Read off where it is, not its physics speed: holding on (one foot
    /// locked: the ship's own motion shared with that foot's grid), the speed it showed kept it "moving" for good, and the
    /// body never let go. False on the first look at a ship.
    /// </summary>
    static bool ShipMoves(Body b, Entity ship, double now, out float speed)
    {
        speed = 0f;
        try
        {
            if (ship == null || !Live(ship)) { b.ShipSeen = null; return false; }
            var wt = ship.Data.GetWorldTransform();
            double dt = now - b.ShipSeenTime;
            bool had = ReferenceEquals(b.ShipSeen, ship) && dt > 0.05 && dt < 1.5;
            var was = b.ShipSeenAt;
            b.ShipSeen = ship; b.ShipSeenAt = wt; b.ShipSeenTime = now;
            if (!had) return false;
            speed = (float)((wt.Position - was.Position).Length() / dt);
            var d = Quaternion.Normalize(wt.Orientation * Quaternion.Conjugate(was.Orientation));
            float turned = 2f * MathF.Acos(Math.Clamp(MathF.Abs(d.W), 0f, 1f));
            float spin = (float)(turned / dt);
            return float.IsFinite(speed) && float.IsFinite(spin) && (speed > 0.5f || spin > 0.05f);
        }
        catch { return false; }
    }

    /// <summary>
    /// Riding: its grids handed to the game's physics (simulated, in its own collision group: its parts never hit each
    /// other nor its NPC), moving as the ship under it does, its joints held at their angles; its NPC kept where it is in
    /// it (its torso's frame). Its grids stay on the layer they walk on (they meet no grid, the ship included): what
    /// holds it to the ship is its foot's lock, or its connector, made in the same tick. The caller has seen that none
    /// of its grids is in a shared motion (MayChangeMotion).
    /// </summary>
    static bool RideStart(Session server, Body b, Entity carrier)
    {
        if (b.Riding || b.Detached[0] || !Live(b.Grids[0])) return false;
        var physics = server.TryGet<IPhysics>();
        if (physics == null) return false;
        if (b.CollisionGroup == 0) b.CollisionGroup = physics.AllocateCollisionSystemGroupId();
        var filter = new GroupCollisionFilterData { SystemGroupId = b.CollisionGroup, SubsystemId = BodySubsystem, SubsystemNotToCollideWith = BodySubsystem };
        (b.RidePos, b.RideRot) = InFrame(b.Grids[0].Data.GetWorldTransform(), b.Npc.Data.GetWorldTransform());
        // its grids start as fast as the ship under them goes (else the lock jolts it)
        Vector3 lin = Vector3.Zero, ang = Vector3.Zero;
        var cw = carrier.Data.GetWorldTransform();
        var com = cw.Position;
        try
        {
            if (carrier.Data.TryGet<RigidBodyData>(out var crb)) { lin = crb.LinearVelocity; ang = crb.AngularVelocity; }
            if (carrier.Data.TryGet<RigidBodyMassProperties>(out var cm)) com = cw.Position + (Vector3D)Vector3.Transform(cm.CenterOfMass, cw.Orientation);
        }
        catch { }
        HoldJoints(b);
        int n = 0;
        b.RideRel = new (Vector3, Quaternion)[b.Grids.Length];
        for (int i = 0; i < b.Grids.Length; i++)
        {
            var g = b.Grids[i];
            if (b.Detached[i] || !Live(g)) continue;
            try
            {
                b.RideRel[i] = InFrame(cw, g.Data.GetWorldTransform());
                if (!(g.Data.TryGet<GroupCollisionFilterData>(out var own) && own.SystemGroupId != b.CollisionGroup)) g.Data.Set(filter);
                var rb = g.Data.TryGet<RigidBodyData>(out var r) ? r : default;
                rb.LinearVelocity = lin + Vector3.Cross(ang, (Vector3)(g.Data.GetWorldTransform().Position - com));
                rb.AngularVelocity = ang;
                g.Data.Set(rb);
                g.Data.Set(default(IsSimulated));
                n++;
            }
            catch (Exception e) { if (!_gearErrLogged) { _gearErrLogged = true; ModLog.Error("grid npc: a grid onto the physics (riding)", e); } }
        }
        try { if (!b.Npc.Data.TryGet<GroupCollisionFilterData>(out _)) b.Npc.Data.Set(filter); } catch { }
        b.Riding = true; b.RideOn = carrier; b.RideAt = ServerClock.Elapsed.TotalSeconds;
        ModLog.Write($"grid npcs: a parked '{b.Design.Name}' on '{carrier.TryGet<CubeGridComponent>()?.DisplayName}' (a loose grid, {lin.Length():0.0} m/s) goes onto the physics with its lock ({n} grid(s), {b.HeldJoints.Count} joint(s) held, on the layer they walk on): it rides along, each grid kept in its place on the ship");
        return true;
    }

    /// <summary>
    /// Riding, each tick: every grid of it that the physics doesn't already move with the ship (the locked foot's, a
    /// connected connector's: they share the ship's motion) is sent to its own place on the ship, where the ship will be
    /// after the next physics step (ShipMotion.Track sets its velocities: as hard as it takes, it meets no grid there).
    /// Now its joints carry nothing: it stays as it stood, however the ship moves.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void RideTrack(Body b)
    {
        var carrier = b.RideOn;
        if (b.RideRel == null || !Live(carrier) || b.Grids == null) return;
        var cw = carrier.Data.GetWorldTransform();
        Vector3 lin = Vector3.Zero, ang = Vector3.Zero;
        var com = cw.Position;
        if (carrier.Data.TryGet<RigidBodyData>(out var crb)) { lin = crb.LinearVelocity; ang = crb.AngularVelocity; }
        if (carrier.Data.TryGet<RigidBodyMassProperties>(out var cm)) com = cw.Position + (Vector3D)Vector3.Transform(cm.CenterOfMass, cw.Orientation);
        // the ship a physics step from now: moved on, turned about its centre of mass
        const float dt = 1f / 60f;
        float spin = ang.Length();
        var turn = spin > 1e-6f ? Quaternion.CreateFromAxisAngle(ang / spin, spin * dt) : Quaternion.Identity;
        var next = new WorldTransform(com + (Vector3D)(lin * dt) + (Vector3D)Vector3.Transform((Vector3)(cw.Position - com), turn),
                                      Quaternion.Normalize(turn * cw.Orientation));
        // what holds it to the ship moves with it already
        _rideHeld.Clear();
        foreach (var f in b.FootGears) if (Live(f.Block) && Locked(f.Comp)) { var t = GearTop(f.Block); if (t != null) _rideHeld.Add(t); }
        foreach (var c in b.Connectors) if (Live(c.Block) && Connected(c.Comp)) { var t = GearTop(c.Block); if (t != null) _rideHeld.Add(t); }
        var placed = GridRobotics.Ships.ShipMotion.Placed;
        long at = GridRobotics.Ships.ShipMotion.Now;
        float fast = lin.Length() + spin * 40f + 30f;
        int sent = 0;
        for (int i = 0; i < b.Grids.Length && i < b.RideRel.Length; i++)
        {
            var g = b.Grids[i];
            if (b.Detached[i] || !Live(g)) continue;
            if (_rideHeld.Contains(g) || InGroup(g)) { placed.TryRemove(g, out _); continue; }
            var w = OutOfFrame(next, b.RideRel[i].Pos, b.RideRel[i].Rot);
            if (!placed.TryGetValue(g, out var p)) placed[g] = p = new GridRobotics.Ships.ShipMotion.Place();
            p.Pos = w.Position; p.Rot = w.Orientation; p.Dt = dt;
            p.MaxLinear = fast; p.MaxAngular = spin + 10f; p.MaxAccel = 0f; p.MaxSpinAccel = 0f;
            p.At = at;
            sent++;
        }
        if (!_rideTrackLogged)
        {
            _rideTrackLogged = true;
            ModLog.Write($"grid npcs: a riding '{b.Design.Name}''s grids are each kept in their place on the ship ({sent} sent there each physics step; {_rideHeld.Count} held by its lock move with the ship as it is): it can't sag or swing on its one locked foot");
        }
    }
    static readonly HashSet<Entity> _rideHeld = new();
    static bool _rideTrackLogged, _rideTrackErr;

    /// <summary>Off the physics again (kinematic: moved by the mod again, as walking; else left to the physics as the
    /// caller has them: a wreck, a powered-down body, on the grid layer again).</summary>
    static void RideStop(Body b, bool kinematic, string notice = null)
    {
        if (!b.Riding) return;
        // back to being moved by the mod: never while one of its grids is in a shared motion (a landing gear locked, a
        // connector connected, or either not yet out of the physics: GridNpcTies.cs). They are asked to let go, and its
        // ride ends from its tick once it is free
        if (kinematic)
        {
            double now = ServerClock.Elapsed.TotalSeconds;
            if (!MayChangeMotion(b, now) || HeldDown(b))
            {
                BodyLetGo(b, now);
                if (!b.RideStopWanted)
                {
                    b.RideStopWanted = true; b.RideStopAskedAt = now; b.RideStopTold = false; b.RideStopNotice = notice;
                    ModLog.Write($"grid npcs: a riding '{b.Design.Name}' is to walk again: its landing gear and connectors let go first, its grids leave the physics once none of them is in a shared motion");
                }
                return;
            }
            notice ??= b.RideStopNotice;
        }
        b.RideStopWanted = false; b.RideStopNotice = null;
        if (notice != null) Notices.Enqueue(notice);
        var rodeOn = b.RideOn;
        b.Riding = false; b.RideOn = null; b.FeetLockedLogged = false; b.Docking = false; b.DockedLogged = false; b.RideRel = null;
        UnholdJoints(b);
        for (int i = 0; i < (b.Grids?.Length ?? 0); i++)
        {
            var g = b.Grids[i];
            try { ForgetPlace(g); } catch { }
            if (!Live(g)) continue;
            try
            {
                if (g.Data.TryGet<GroupCollisionFilterData>(out var f) && f.SystemGroupId == b.CollisionGroup) g.Data.TryRemove<GroupCollisionFilterData>();
                if (!kinematic || b.Detached[i]) { ToOwnLayer(g); continue; }   // (left to the physics: it meets grids again)
                g.Data.TryRemove<IsSimulated>();
                if (g.Data.Has<RigidBodyData>()) g.Data.Set(new RigidBodyData(Vector3.Zero, Vector3.Zero));
            }
            catch (Exception e) { if (!_gearErrLogged) { _gearErrLogged = true; ModLog.Error("grid npc: a grid off the physics (riding)", e); } }
        }
        try { if (Live(b.Npc) && b.Npc.Data.TryGet<GroupCollisionFilterData>(out var nf) && nf.SystemGroupId == b.CollisionGroup) b.Npc.Data.TryRemove<GroupCollisionFilterData>(); } catch { }
        // (on a ship: its NPC left going as the deck under it goes, and the body walks on it as on any deck from this
        // tick, GridNpcDeck.cs. It was left at rest in the world, the deck going 40 m/s struck it, and the body was
        // lost off the ship)
        if (kinematic && LooseGrid(rodeOn)) { b.Deck = rodeOn; b.DeckSeenAt = ServerClock.Elapsed.TotalSeconds; GoWithDeck(b, rodeOn); }
        if (kinematic) WalkLayer(b);   // (walking again: colliding, in its group; or the ragdoll layer)
        ModLog.Write($"grid npcs: a '{b.Design.Name}' stops riding ({(kinematic ? "it walks again" : "its grids left to the physics")})");
    }

    /// <summary>Riding: its place is its torso grid's (the physics moves it), its NPC carried there.</summary>
    static WorldTransform RideFrame(Body b)
    {
        if (b.Detached[0] || !Live(b.Grids[0])) return b.Npc.Data.GetWorldTransform();
        try { RideTrack(b); }
        catch (Exception e) { if (!_rideTrackErr) { _rideTrackErr = true; ModLog.Error("grid npc: keeping a riding body's grids in their places on the ship", e); } }
        var at = OutOfFrame(b.Grids[0].Data.GetWorldTransform(), b.RidePos, b.RideRot);
        // (its NPC going as the ship goes there, not at rest: let go, it stays on the deck)
        CarryNpc(b, at, Live(b.RideOn) ? PointVel(b.RideOn, at.Position) : Vector3.Zero);
        return at;
    }

    /// <summary>Its joints held at the angles they had as its ride began: each hinge's (and rotor's) physics limits set to
    /// it (the block's own settings untouched: nothing saved or sent). Pistons are left as they are. Set again now and
    /// then (the game may set a joint's limits anew): to the same angle, never to where it has given since (held by one
    /// foot, a joint that sagged a little was held there next, and so on down).</summary>
    static void HoldJoints(Body b)
    {
        if (b.Joints == null) return;
        for (int i = 0; i < b.Joints.Length; i++)
        {
            var j = b.Joints[i];
            if (j == null || b.Detached[i]) continue;
            try
            {
                var c = ConstraintOf(j);
                if (c == null || !c.TryGet<Keen.VRage.Physics.Constraints.Data.IHingeConstraint>(out var h)) continue;
                if (!b.HeldJoints.ContainsKey(j)) b.HeldJoints[j] = (h.MinAngularLimit, h.MaxAngularLimit);
                if (!b.HeldAt.TryGetValue(j, out float a)) { a = h.CurrentAngle; b.HeldAt[j] = a; }
                h.MaxAngularLimit = float.MaxValue;
                h.MinAngularLimit = a;
                h.MaxAngularLimit = a;
            }
            catch (Exception e) { if (!_jointHoldLogged) { _jointHoldLogged = true; ModLog.Error("grid npc: holding its joints (riding)", e); } }
        }
    }

    /// <summary>Its joints' limits as they were.</summary>
    static void UnholdJoints(Body b)
    {
        foreach (var (j, lim) in b.HeldJoints)
        {
            try
            {
                var c = j?.Entity != null && Live(j.Entity) ? ConstraintOf(j) : null;
                if (c == null || !c.TryGet<Keen.VRage.Physics.Constraints.Data.IHingeConstraint>(out var h)) continue;
                h.MinAngularLimit = float.MinValue;
                h.MaxAngularLimit = lim.Max;
                h.MinAngularLimit = lim.Min;
            }
            catch (Exception e) { if (!_jointHoldLogged) { _jointHoldLogged = true; ModLog.Error("grid npc: its joints' limits back (riding)", e); } }
        }
        b.HeldJoints.Clear(); b.HeldAt.Clear();
    }

    /// <summary>A part fell off: its gears go with it (a hand's grip let go).</summary>
    static void DropGears(Body b, int part)
    {
        foreach (var g in b.HandGears.Where(g => g.Part == part)) { ForgetCarried(g); GearOwners.Remove(g.Block); }
        foreach (var f in b.FootGears.Where(f => f.Part == part)) GearOwners.Remove(f.Block);
        b.HandGears.RemoveAll(g => g.Part == part);
        b.FootGears.RemoveAll(f => f.Part == part);
        foreach (var arm in b.GunArms.Concat(b.ToolArms)) arm.Gears.RemoveAll(g => g.Part == part);
    }

    /// <summary>The body is no more (removed, powered down, a wreck): its gears left as they are (locked feet keep a
    /// powered-down body on its ship), no longer listened to; riding, its joints' limits back.</summary>
    static void EndGears(Body b)
    {
        if (b.Riding) RideStop(b, kinematic: false);
        foreach (var g in b.HandGears) ForgetCarried(g);
        foreach (var e in b.HandGears.Select(g => g.Block).Concat(b.FootGears.Select(f => f.Block)))
        {
            GearOwners.Remove(e);
            try
            {
                if (!Live(e)) continue;
                MagneticBlockComponent.RequestLockSignal.Unsubscribe(e, GearLockAsked);
                MagneticBlockComponent.RequestUnlockSignal.Unsubscribe(e, GearUnlockAsked);
            }
            catch { }
        }
        b.Anchored = false;
    }
}
