using System;
using System.Collections.Generic;
using System.Linq;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.Utils;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Definitions;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.ObjectBuilders;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Physics.Data;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// The rig editor's GK mode on the game's own physics.
///
/// While GK is on, the mech (or robot, saved design or regular grid) the editor shows is built for real on the editor's
/// stage: its blueprint (as it stands now, or its saved design's) spawned as grids, as a paste is, and set in the pose the
/// editor has. Under it a real floor (a static grid of the game's heavy armor cubes, its top where the editor's ground
/// is). The game's physics then has it: each grid its own mass, its hinges and rotors the game's own joints. What the
/// mod adds: gravity (the stage is in open space, where there is none: the speed gravity would give is added each tick,
/// 0 to 1 g), the holds (a joint held: its hinge's physics limits both set to the angle it has; free: its limits its own,
/// its motor off, so it swings; the whole mech held: its torso grid off the physics, where it is), the drag (the point
/// taken hold of is given the speed that brings it to the mouse; let go, it keeps what it has: thrown), and no damage
/// (the game's own protection for a car on its wheels, at a speed nothing reaches, against grids too). Its grids are
/// switched off (no thruster, gyroscope or turret acts), pinned against the game's trash removal, named so the mech
/// side never takes them, and removed when GK is left, the editor closes or the world loads with any left over.
/// Each part's place is told to the editor thirty times a second (RigLink.Gk): its picture, and what Record keys.
/// </summary>
public static partial class GridNpc
{
    /// <summary>The real copy as the editor sees it (immutable once published).</summary>
    public sealed class GkView
    {
        public int Id, Version; public Matrix[] Pose; public bool[] Has; public bool Ready, Over; public string Why;
        public Vector3 Offset;   // where its clip is played, from the stage's middle (dragged while it played)
        public float[] Signs;    // its pistons' way out as set right on the copy (0: as the editor has it): GkSignsOnto
    }

    sealed partial class GkCopy
    {
        public int Id; public string Name = ""; public bool Machine;
        public Entity[] Spawned; public Entity Main, Floor; public WorldTransform FloorAt; public long SpawnFrame;
        public bool FloorOff;                                         // the editor's Floor toggle off: the floor and its blocks moved far below, out of the way
        public float FloorY;                                          // the floor's top in the editor's space: 0 (a mech's ground), or just under a regular grid's lowest point
        public bool RePosed;                                          // set in its start pose again once its connectors' shared motion is gone
        public PartRec[] EditorParts; public Entity[] Grids; public MechanicalBlockComponent[] Joints;
        public List<(Entity G, Entity On, Matrix Rel)> Unmapped;   // the copy's grids no part took: held on the grid each hangs from, as built
        public int Stretched;                                         // times a part was found pulled off its joint and set back
        public float[] PivotGap;                                      // each joint's halves' pivots apart as built (a rotor's or hinge's displacement)
        public bool FitTold;
        public bool AutoReset = true, RebuildAsk;                     // the editor's Auto reset toggle; Start over with a joint torn: built again
        public float[] SlideSigns;                                    // a piston's way out set right when the copy was made ready (0: as the editor had it)
        public (float Min, float Max)[] Limits; public bool[] HeldNow;
        public int[] LockWait;   // a held part riding on its joint: ticks before its joint is locked (again: turned while held)
        public bool[] Lockable; public int LockableAt = -1;   // its joint a hinge's or a piston's the holds can lock (read again every two seconds)
        public bool PoweredOn;                          // switched on, once it stood posed (GkPowerOn)
        public int PoweredTick = -1;                    // the tick it was switched on (its blocks counted 2 s later, GkPowerCheck)
        public WorldTransform Stage; public Matrix[] Start; public Matrix[] Pose; public float Height = 2f;
        public bool Ready, BodyHeldNow = true;
        public bool[] Held; public bool BodyHeld = true; public float G = 1f;
        public int DragPart = -1; public Vector3 DragLocal, DragTarget;
        public Vector3 DragTurn;   // a turn still to make on the held part (its axis times its angle, the stage's frame): R + the mouse, GkTurn
        // Frozen parts: off the physics and kept exactly where they are, never dragged; how fast what moves is slowed
        // (a second); the fastest a drag may bring its part (the editor's drag speed)
        public bool[] Frozen; public WorldTransform?[] FrozenAt; public float Damp; public float DragMax = 40f;
        public float DragStrength = 1f;   // the editor's Drag strength: how hard a dragged part is brought to the mouse (GkDrag; 1: as before)
        public double CarryRelease = -1; public int CarryStill;   // a drag let go: held parts riding on free ones ride on till they are at rest (GkCarryRest)
        public bool[] CarryKeep;   // ... the parts that moved with that drag (GkCarrySet as it was let go)
        public double PingAt, LastT = -1; public int Tick;
        public float[] Reach;   // each part's reach from its middle (its box's half diagonal): GkDragPace
        public bool NoLimit;    // the editor's Speed limit is off (its own toggle; not the Constraints)
    }

    const string GkSuffix = " (GK copy)";
    /// <summary>The game's 2.5 m heavy armor cube (Armors/Cube/250/Heavy/ArmorHeavyCube_Server): the floor's block.</summary>
    static readonly Guid GkFloorBlock = new("d4915136-8884-4cf8-9480-f5c98a76c8cf");
    static GkCopy _gkc;
    static int _gkVersion;
    static bool _gkErrLogged, _gkMoveLogged, _gkFloorLogged;
    internal static readonly HashSet<Entity> GkGrids = new();   // simulation thread: every grid of a real copy and its floor

    static void GkTell(GkCopy c, string why = null, bool over = false) =>
        RigLink.Gk = new GkView { Id = c.Id, Version = ++_gkVersion, Pose = c.Pose, Has = c.Grids?.Select(g => g != null && Live(g)).ToArray(), Ready = c.Ready, Why = why, Over = over, Offset = c.PlayOffset, Signs = c.SlideSigns };

    /// <summary>The player's character on the server, for the plugin's other parts (the shot camera, the Grid Remote).</summary>
    internal static Entity PlayerCharacter(Session server) => GkPlayer(server);

    /// <summary>The player's character on the server (the one character no NPC is), or null.</summary>
    static Entity GkPlayer(Session server)
    {
        var ids = server.TryGet<Keen.Game2.Simulation.GameSystems.Ownership.INPCIdentityProvider>();
        foreach (var e in server.GetEntitiesOfType<Keen.Game2.Simulation.WorldObjects.Characters.CharacterLifeComponent>())
            if (Live(e) && !(ids != null && ids.IsNPC(e))) return e;
        return null;
    }

    // ================= the editor's commands (simulation thread) =================
    /// <summary>GK begins for what the editor shows: it is built for real where the stage is (stage: the editor's own
    /// space in the world), to be set in the pose given.</summary>
    internal static void GkStart(Session server, int id, WorldTransform stage, Matrix[] pose, bool rebuild = false)
    {
        GkStop(server, null, quiet: rebuild);   // (built again after a torn joint: the editor isn't told the old copy is over, or it would start another)
        if (!rebuild) { _gkRebuildId = id; _gkRebuilds = 0; }
        void Fail(string why)
        {
            RigLink.Gk = new GkView { Id = id, Version = ++_gkVersion, Why = why, Over = true };
            ModLog.Write($"rig editor (GK): no real copy: {why}");
        }
        try
        {
            var body = id > 0 ? Bodies.FirstOrDefault(b => b.RigId == id && b.Ready && !b.Released) : null;
            var machine = id > 0 && body == null ? Machines.FirstOrDefault(x => x.Id == id) : null;
            var saved = id < 0 ? Designs.Values.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ElementAtOrDefault(-id - 1) : null;
            EntityBundle bundle; string name; PartRec[] parts; string mainName = null; float height; long readMs = -1; string readHow = "read";
            if (body != null || machine != null)
            {
                var main = body != null ? body.Main : machine.Main;
                if (!Live(main)) { Fail("Its main grid is gone."); return; }
                var res = GridSerializationExtensions.SerializeGridToBundle(main.TryGet<CubeGridComponent>(), null, server);
                if (!res.HasValue) { Fail("It couldn't be written as a blueprint."); return; }
                bundle = res.Value.Item1;
                name = body != null ? body.Design.Name : machine.Name;
                parts = body != null ? body.Parts : machine.Parts;
                height = body != null ? body.Design.Height : machine.Height;
                mainName = main.TryGet<CubeGridComponent>()?.DisplayName.ToString();
            }
            else if (saved != null)
            {
                if (saved.Bundle == null) { Fail("This design has no blueprint kept with it (an older one)."); return; }
                var readClock = System.Diagnostics.Stopwatch.StartNew();
                // (built from a copy of the one kept on this thread as its hologram read it, GridNpcRig.cs: read again, a
                // 27,157-block blueprint took 4.2 s)
                var spare = GkSpareOf(saved);
                if (spare == null) bundle = saved.Bundle.Read();   // (none kept: read, as before)
                else { bundle = spare.CloneBundle(); readHow = "copied from the one kept as its hologram read it"; }
                name = saved.Name; parts = saved.Parts.ToArray(); height = saved.Height;
                readMs = readClock.ElapsedMilliseconds;
            }
            else { Fail("It is gone."); return; }
            var spawner = server.TryGet<IEntitySpawner>();
            var roots = bundle.RootBuilders;
            if (spawner == null || roots.Length == 0) { Fail("Its blueprint is empty."); return; }
            if (pose == null || pose.Length != parts.Length) { Fail("Its pose doesn't fit its parts."); return; }
            // (a live grid's blueprint holds what it is locked or docked to; a saved design's may hold a grid none of its parts is
            // (one that never joined when it was read): built with it and removed once the copy is ready, GkMakeReady)
            if (roots.Length > parts.Length && saved == null) { Fail("It is joined to another grid (a landing gear locked on, a connector): let go of it first."); return; }
            int cap = RigMaxBlocks;
            int blocks = 0;
            for (int i = 0; i < roots.Length; i++) blocks += roots[i].TryGetOB<HierarchyComponent, HierarchyComponentObjectBuilder>()?.Children?.Count ?? 0;
            if (blocks > cap) { Fail($"{blocks} blocks: too many to build for it (over {cap})."); return; }
            // its landing gears let go (a lock kept in the blueprint would hold a foot where it was)
            foreach (var ob in bundle.Builders)
                if (ob != null && ob.Has<MagneticBlockComponent>())
                {
                    var mob = ob.OB<MagneticBlockComponent, MagneticBlockObjectBuilder>();
                    mob.LockedEntity = null; mob.ReadyToLockEntity = null;
                }
            // nothing of the start under the floor (a pose keyed below the ground): lifted clear of it
            var start = (Matrix[])pose.Clone();
            float low = float.MaxValue;
            for (int i = 0; i < parts.Length; i++)
            {
                var (bc, bh) = BoundOf(PartBoxes(parts[i]));
                for (int k = 0; k < 8; k++)
                    low = MathF.Min(low, Vector3.Transform(bc + new Vector3((k & 1) == 0 ? -bh.X : bh.X, (k & 2) == 0 ? -bh.Y : bh.Y, (k & 4) == 0 ? -bh.Z : bh.Z), start[i]).Y);
            }
            // (a regular grid stays where the editor has it: its floor goes just under its lowest point instead)
            float floorY = machine != null && low > -1e6f && low < 1e6f ? low - 0.06f : 0f;
            if (machine == null && low < 0.06f && low > -1e6f)
                for (int i = 0; i < start.Length; i++) start[i] *= Matrix.CreateTranslation(0, 0.06f - low, 0);
            // placed as built, its main grid where the editor has its torso; set in the editor's pose once its joints are joined
            var baseWT = roots[0].GetWorldTransform();
            var hold = RigRel(start[0]) * stage;
            for (int i = 0; i < roots.Length; i++)
            {
                var r = WorldTransform.GetRelativeTransform(roots[i].GetWorldTransform(), baseWT);
                roots[i].GetWorldTransform() = new RelativeTransform((Vector3)r.Position, r.Orientation) * hold;
                var gb = new GridBuilder(server, roots[i]);
                gb.SetMotionType(BodyArgs.Motion.Dynamic);
                gb.SetDampeners(false);
            }
            GkPreventEncounters(server, stage.Position, true);   // (before anything of it is there)
            var spawnClock = System.Diagnostics.Stopwatch.StartNew();
            var ents = spawner.SpawnBundle(bundle);
            long spawnMs = spawnClock.ElapsedMilliseconds;
            TickWatch.Note($"GK copy '{name}' spawned ({blocks} block(s); its blueprint {(readMs >= 0 ? $"{readHow} in {readMs} ms" : "read in the world")}, the game's spawn call {spawnMs} ms)");
            var grids = ents.Where(e => e.TryGet<CubeGridComponent>() != null).ToArray();
            if (grids.Length == 0) { GkPreventEncounters(server, default, false); Fail("Nothing was built from its blueprint."); return; }
            string Named(Entity g) => g.TryGet<CubeGridComponent>()?.DisplayName.ToString() ?? "";
            // (a saved design's: the grid of its own main part, by its name (the nearest in blocks), else as a blueprint is
            // read (its grid with a seat), never just the biggest. A base's design had its main part on its cockpit's grid;
            // the copy took its biggest grid for it, that part's pose was put on that grid, the base stood upside down in
            // the floor, and 23 of its 24 parts were never found)
            int want0 = parts.Length > 0 ? parts[0].Blocks.Count + (parts[0].Armor?.Count ?? 0) : 0;
            var mainCopy = grids.FirstOrDefault(g => mainName != null && Named(g) == mainName)
                ?? (saved != null && parts.Length > 0 && !string.IsNullOrWhiteSpace(parts[0].Grid) ? grids.Where(g => Named(g) == parts[0].Grid).OrderBy(g => Math.Abs(BlocksOf(g).Count - want0)).FirstOrDefault() : null)
                ?? grids.FirstOrDefault(g => { var nm = Named(g); return nm.TrimStart().StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) || nm.EndsWith(PoweredDownSuffix, StringComparison.Ordinal) || nm.EndsWith(" (body)", StringComparison.Ordinal); })
                ?? (saved != null ? grids.FirstOrDefault(g => BlocksOf(g).Any(b => Find<Keen.Game2.Simulation.WorldObjects.CubeBlocks.Pilotable.SeatComponent>(b) != null)) : null)
                ?? grids.OrderByDescending(g => BlocksOf(g).Count).First();
            // (never taken for a mech to make, a body or a powered-down one; switched off while it is built and posed, then on:
            // GkPowerOn)
            try { mainCopy.TryGet<CubeGridComponent>().DisplayName = new Keen.VRage.Library.Localization.LocalizableText(name + GkSuffix); } catch { }
            foreach (var g in grids)
            {
                GkGrids.Add(g);
                g.Data.TryRemove<IsSimulated>();   // (held still until its joints are joined and it is posed)
                try { var cg = g.TryGet<CubeGridComponent>(); if (cg != null && cg.GridIsTurnedOn) cg.SetGridPower(false); } catch { }
            }
            Pin(server, grids);
            _gkc = new GkCopy
            {
                Id = id, Name = name, Machine = machine != null, Spawned = grids, Main = mainCopy, SpawnFrame = _frame, EditorParts = parts,
                Stage = stage, Start = start, Pose = (Matrix[])start.Clone(), Height = MathF.Max(2f, height), PingAt = ServerClock.Elapsed.TotalSeconds, FloorY = floorY,
            };
            GkTell(_gkc);
            ModLog.Write($"rig editor (GK): '{name}' is built for real on the editor's stage ({grids.Length} grid(s), {blocks} block(s), {(stage.Position - (World.HasCamera ? World.CameraPos : stage.Position)).Length() / 1000:0} km from the view the game has): the game's own physics has it; removed again when GK is left");
        }
        catch (Exception e) { GkPreventEncounters(server, default, false); ModLog.Error("rig editor (GK): building it for real", e); Fail("It couldn't be built (see the log)."); }
    }

    /// <summary>The holds and the gravity as the editor has them now (and: the editor still shows it).</summary>
    internal static void GkSet(int id, bool[] held, bool bodyHeld, float g)
    {
        var c = _gkc;
        if (c == null || c.Id != id) return;
        c.Held = held; c.BodyHeld = bodyHeld; c.G = Math.Clamp(g, 0f, 1f);
        c.PingAt = ServerClock.Elapsed.TotalSeconds;
    }

    /// <summary>The world's speed limits for a grid (m/s, rad/s): the game's own (its velocity limit provider).</summary>
    static (float Linear, float Angular) GkLimits(Session server)
    {
        float v = 100f, w = 10f;
        try
        {
            var lim = server.TryGet<Keen.Game2.Simulation.GameSystems.Movement.IVelocityLimitProvider>();
            if (lim != null)
            {
                if (lim.LinearVelocityLimit > 1f && lim.LinearVelocityLimit < 1e5f) v = lim.LinearVelocityLimit;
                if (lim.AngularVelocityLimit > 0.1f && lim.AngularVelocityLimit < 1e4f) w = lim.AngularVelocityLimit;
            }
        }
        catch { }
        if (!_gkLimitLogged) { _gkLimitLogged = true; ModLog.Write($"rig editor (GK): its copy moves no faster than the world allows a grid ({v:0} m/s, {w:0.#} rad/s); with the editor's Speed limit off, no limit"); }
        return (v, w);
    }
    static bool _gkLimitLogged;

    /// <summary>The editor's further settings: its frozen parts, its dampener, its drag speed, its Speed limit off, Swim.</summary>
    internal static void GkMore(int id, bool[] frozen, float damp, float dragMax, bool noLimit = false, bool loop = false, float loopTime = 5f, bool swim = false, bool autoReset = true, bool floorOn = true, float strength = 1f)
    {
        var c = _gkc;
        if (c == null || c.Id != id) return;
        c.DragStrength = float.IsFinite(strength) ? Math.Clamp(strength, 0.1f, 10f) : 1f;
        c.NoLimit = noLimit;
        if (c.FloorOff == floorOn) GkFloorShow(c, floorOn);   // (the editor's Floor toggle)
        if (c.AutoReset != autoReset) { c.AutoReset = autoReset; ModLog.Write($"rig editor (GK): Auto reset {(autoReset ? "on: the copy is set back where it began when a part is pulled off its joint, a joint tears, or it goes under the floor or far off" : "off: the copy is never set back by itself (Start over does)")}"); }
        if (c.Swim != swim) { c.Swim = swim; c.SwimInit = false; if (!swim) ModLog.Write($"rig editor (GK): Swim off: '{c.Name}''s parts are the physics' again where they are"); }   // (GridNpcGkSwim.cs)
        c.LoopTime = Math.Clamp(loopTime, 0.5f, 30f);
        if (c.LoopOn && !loop) { c.Throw = null; c.LoopNext = -1; c.ThrowPending = 0; }   // (Loop Throw off: the throw plays out once)
        c.LoopOn = loop;
        c.Frozen = frozen; c.Damp = Math.Clamp(damp, 0f, 4f); c.DragMax = Math.Clamp(dragMax, 0.01f, 40f);   // (Damp: the game's dampeners' strength, GridNpcGkAir.cs)
    }

    static bool GkFrozen(GkCopy c, int i) => c.Frozen != null && i >= 0 && i < c.Frozen.Length && c.Frozen[i];

    /// <summary>Is part i a docked part (no joint of its own: it rides with the part it is on)?</summary>
    static bool GkFixed(GkCopy c, int i) => c.EditorParts != null && i > 0 && i < c.EditorParts.Length && (c.EditorParts[i].Fixed || (c.DesignLocked != null && i < c.DesignLocked.Length && c.DesignLocked[i]));   // (docked, or on a joint locked in its design: GkWeldReady, GridNpcGkWeld.cs)

    /// <summary>Does part k fly with a held group (in it, or docked on a part that is)?</summary>
    static bool GkFliesWith(GkCopy c, int k)
    {
        for (int guard = 0; k >= 0 && k < c.EditorParts.Length && guard < 64; guard++)
        {
            if (c.Flying != null && c.Flying.Contains(k)) return true;
            if (!GkFixed(c, k)) return false;
            k = c.EditorParts[k].Parent;
        }
        return false;
    }

    /// <summary>Are two places the same (to a tenth of a millimetre and a hair of a turn)?</summary>
    static bool GkSameAt(in WorldTransform a, in WorldTransform b) =>
        (a.Position - b.Position).LengthSquared() < 1e-8 && MathF.Abs(Quaternion.Dot(a.Orientation, b.Orientation)) > 1f - 1e-7f;

    /// <summary>Where a piston is along its travel now, as its own block reads it (and its constraint's limits are set):
    /// its top's pivot in its base's pivot's frame, along the axis. NaN: not a piston, or not joined.</summary>
    static float GkSlideNow(MechanicalBlockComponent j)
    {
        try
        {
            var p = PistonOf(j);
            var other = p?.GetConnectedComponent();
            if (p == null || other == null) return float.NaN;
            return (float)WorldTransform.TransformInv(other.WorldSpacePivotTransform.Position, p.WorldSpacePivotTransform).Z;
        }
        catch { return float.NaN; }
    }

    /// <summary>
    /// A part pulled off its joint while its joint still holds on: a piston's more than a metre off its line or past its
    /// travel, a hinge's or rotor's halves' pivots more than 2 m further apart than as built. The worst such one.
    /// </summary>
    static bool GkJointStretched(GkCopy c, out string what, out float by)
    {
        GkWorstFit(c, out _, out _, out var over);
        what = over.What; by = over.By;
        return what != null;
    }

    /// <summary>The copy's joints against what they allow (pistons: past their travel or off their line; hinges and rotors:
    /// their halves' pivots apart more than as built): the furthest off of all, and the furthest of those past what counts
    /// as pulled off (a piston's 1 m, a hinge's 2 m). Frozen and docked parts are left out.</summary>
    static void GkWorstFit(GkCopy c, out string what, out float by, out (string What, float By) over)
    {
        what = null; by = 0f; over = (null, 0f);
        if (c.Grids == null || c.Joints == null) return;
        for (int i = 1; i < c.Grids.Length && i < c.Joints.Length; i++)
        {
            var j = c.Joints[i];
            if (j == null || c.Grids[i] == null || !Live(c.Grids[i]) || GkFixed(c, i) || GkFrozen(c, i)) continue;
            int par = i < c.EditorParts.Length ? c.EditorParts[i].Parent : -1;
            if (par >= 0 && GkFrozen(c, par)) continue;
            try
            {
                if (!Live(j.Entity) || !j.IsConnected) continue;   // (torn outright: GkJointTorn)
                float off, limit;
                var p = PistonOf(j);
                if (p != null)
                {
                    var other = p.GetConnectedComponent();
                    if (other == null) continue;
                    var local = (Vector3)WorldTransform.TransformInv(other.WorldSpacePivotTransform.Position, p.WorldSpacePivotTransform);
                    float perp = MathF.Sqrt(local.X * local.X + local.Y * local.Y);
                    off = MathF.Max(perp, MathF.Max(MathF.Max(0f, p.LocalDistanceMin - local.Z), local.Z - p.LocalDistanceMax));
                    limit = 1f;
                }
                else
                {
                    var other = j.GetConnectedComponent();
                    if (other == null || c.PivotGap == null || i >= c.PivotGap.Length || !float.IsFinite(c.PivotGap[i])) continue;
                    off = MathF.Abs((float)(other.WorldSpacePivotTransform.Position - j.WorldSpacePivotTransform.Position).Length() - c.PivotGap[i]);
                    limit = 2f;
                }
                string name = i < c.EditorParts.Length ? Role(c.EditorParts[i]) + (string.IsNullOrWhiteSpace(c.EditorParts[i].Grid) ? "" : $" ({c.EditorParts[i].Grid})") : $"part {i}";
                if (off > by) { by = off; what = name; }
                if (off > limit && off > over.By) over = (name, off);
            }
            catch { }
        }
    }

    // ---- no encounters round the stage while a copy stands there ----
    static int _gkPreventLeaf = -1; static object _gkPreventGen;
    static System.Reflection.MethodInfo _gkPreventAdd, _gkPreventRemove;

    /// <summary>
    /// The game's procedural encounters are spawned round any dynamic grid in a sector new to them: the copy, put on a
    /// stage thousands of kilometres out in a new place each time, had stations and wrecks of thousands of blocks spawned
    /// round it (an 'Asteroid Base' of 3,252 blocks, shipwrecks) and despawned again as it went (stutters adding the ship).
    /// A spawn prevention area of the game's own, 12 km across, over the stage while a copy stands there.
    /// </summary>
    static void GkPreventEncounters(Session server, Vector3D at, bool on)
    {
        try
        {
            if (_gkPreventLeaf >= 0 && _gkPreventGen != null)
            {
                _gkPreventRemove ??= HarmonyLib.AccessTools.Method(typeof(Keen.VRage.Core.Game.GameSystems.ProceduralGeneration.ProceduralGeneratorSessionComponent), "RemoveLocalSpawnPreventionShape");
                _gkPreventRemove?.Invoke(_gkPreventGen, new object[] { _gkPreventLeaf });
            }
            _gkPreventLeaf = -1; _gkPreventGen = null;
            if (!on || server == null) return;
            var gen = server.TryGet<Keen.VRage.Game.ProceduralGeneration.ProceduralGeneratorServerSessionComponent>();
            if (gen == null) return;
            _gkPreventAdd ??= HarmonyLib.AccessTools.Method(typeof(Keen.VRage.Core.Game.GameSystems.ProceduralGeneration.ProceduralGeneratorSessionComponent), "RegisterLocalSpawnPreventionShape");
            if (_gkPreventAdd == null) return;
            var box = new Keen.VRage.Library.Mathematics.BoundingBoxD(at - new Vector3D(20000), at + new Vector3D(20000));   // (20 km each way: with the Background off the sky shows, and an asteroid or wreck a few km out with it)
            var area = new Keen.VRage.Core.Game.GameSystems.ProceduralGeneration.SpawnPrevention.SpawnPreventionAreaBox(in box);
            if (_gkPreventAdd.Invoke(gen, new object[] { area }) is int leaf && leaf >= 0)
            {
                _gkPreventLeaf = leaf; _gkPreventGen = gen;
                if (!_gkPreventLogged) { _gkPreventLogged = true; ModLog.Write("rig editor (GK): no encounters or asteroids are spawned within 20 km of the stage while a real copy stands there (a spawn prevention area of the game's own)"); }
            }
        }
        catch (Exception e) { if (!_gkPreventErr) { _gkPreventErr = true; ModLog.Error("rig editor (GK): keeping encounters off the stage", e); } }
    }
    static bool _gkPreventLogged, _gkPreventErr;

    /// <summary>The GK copy as a long server tick's log line tells it (TickWatch): what of it is on the physics.</summary>
    internal static string GkState()
    {
        var c = _gkc;
        if (c == null || c.Grids == null) return null;
        int on = 0; foreach (var g in c.Grids) if (g != null && Live(g) && g.Data.Has<IsSimulated>()) on++;
        return $"GK '{c.Name}': {on} of {c.Grids.Length} grid(s) on the physics, {(c.Flying?.Count ?? 0)} flying as one{(c.DragPart >= 0 ? $", part {c.DragPart} dragged" : "")}{(c.Swim ? ", Swim" : "")}";
    }

    /// <summary>
    /// A docked part, each tick: off the physics, put where it was built on the part it is on, as that part lies now
    /// (dragged, thrown, turned on a joint or pinned: it goes with it). Its own lock or connector was let go as the copy
    /// was built (GkMakeReady), so nothing else holds it there.
    /// </summary>
    static void GkFollowParent(GkCopy c, int i, Entity g)
    {
        int par = c.EditorParts[i].Parent;
        var gp = par >= 0 && par < c.Grids.Length ? c.Grids[par] : null;
        if (gp == null || !Live(gp) || c.Start == null || i >= c.Start.Length || par >= c.Start.Length) return;
        try
        {
            if (g.Data.Has<IsSimulated>() && !GkSimOff(c, i)) return;
            var at = RigRel(c.Start[i] * Matrix.Invert(c.Start[par]) * GkPoseOf(c, gp)) * c.Stage;
            if (!GkOk(in at)) return;
            GkKinTo(c, i, in at);
            // (moving as its parent moves: a body off the physics jumped there with no speed of its own, and the joints of
            // what hangs from it, a drill's four pistons, were yanked each step)
            try
            {
                Vector3 lin = Vector3.Zero, ang = Vector3.Zero;
                if (gp.Data.Has<IsSimulated>() && gp.Data.TryGet<RigidBodyData>(out var prb))
                {
                    var pw = gp.Data.GetWorldTransform(); var com = pw.Position;
                    if (gp.Data.TryGet<RigidBodyMassProperties>(out var pm)) com += (Vector3D)Vector3.Transform(pm.CenterOfMass, pw.Orientation);
                    var own = at.Position;
                    if (g.Data.TryGet<RigidBodyMassProperties>(out var om)) own += (Vector3D)Vector3.Transform(om.CenterOfMass, at.Orientation);
                    ang = prb.AngularVelocity; lin = prb.LinearVelocity + Vector3.Cross(ang, (Vector3)(own - com));
                }
                if (g.Data.TryGet<RigidBodyData>(out var orb) && (orb.LinearVelocity != lin || orb.AngularVelocity != ang)) { orb.LinearVelocity = lin; orb.AngularVelocity = ang; g.Data.Set(orb); }
            }
            catch { }
            if (c.PinnedAt != null && i < c.PinnedAt.Length) c.PinnedAt[i] = at;
            if (c.FrozenAt != null && i < c.FrozenAt.Length) c.FrozenAt[i] = null;
        }
        catch (Exception e) { if (!_gkErrLogged) { _gkErrLogged = true; ModLog.Error("rig editor (GK): a docked part kept on its part", e); } }
    }

    /// <summary>
    /// What the game's physics is not left alone with: each grid on the physics is slowed a little every tick (more with
    /// the dampener), and one whose lowest corner is under the floor's top loses its speed downward, is lifted back out,
    /// and is rubbed to a stop along it, as a thing dropped on a solid floor is.
    /// </summary>
    static void GkDampFloor(GkCopy c, Vector3 up, float dt)
    {
        // (a little drag always, as before; the Dampener slider is the game's dampeners now, GkDampeners, and slows spin here too)
        float keepL = MathF.Exp(-0.12f * dt), keepA = MathF.Exp(-(0.35f + c.Damp) * dt);
        // (a set of parts joined by their joints at a time, all of it alike: its middle's speed slowed as before, the rest
        // of its motion as a part's spin was. Slowed part by part, a part's spin was slowed apart from the speed its joint
        // gave it, and its joint pulled it back each tick: GridNpcGkCalm.cs) (a set's own motion beside its middle, or
        // beside what it hangs from, slowed at the rate between the two: a part's speed and its spin were slowed at their
        // two rates before, and its joint ended between them)
        float keepR = MathF.Exp(-(0.235f + c.Damp) * dt);
        foreach (var s in GkAssemblies(c))
        {
            if (s.Mixed) continue;
            if (s.Parts.Count == 1 && !s.Anchored) GkDampOne(c, s.Parts[0], keepL, keepA);   // (a part alone: as before)
            else GkSetScale(c, s, keepL, keepR, s.Anchored ? Vector3.Zero : GkSetV(c, s));
            // (the floor's touch: its own blocks against it, only speed into it taken away: GridNpcGkFloor.cs)
            if (GkFloorOn(c)) GkFloorCatch(c, s, up);
            // (at rest: all of it still at once, never one part of it alone)
            if (c.DragPart < 0 && GkSetFit(c, s, 0.01f, 0.01f) >= 1f) GkSetScale(c, s, 0f, 0f, Vector3.Zero);
        }
    }

    /// <summary>A part taken hold of at a point (the editor's space), to be brought where the mouse goes.</summary>
    internal static void GkGrab(int id, int part, Vector3 at)
    {
        var c = _gkc;
        if (c == null || c.Id != id || !c.Ready || part < 0 || part >= c.Grids.Length || !Live(c.Grids[part]) || GkFrozen(c, part)) return;
        // (a docked part, or one on a joint locked in its design, is taken hold of by the part it is on: it goes with it.
        // It was refused)
        for (int guard = 0; guard < 64 && GkFixed(c, part); guard++) part = c.EditorParts[part].Parent;
        if (part < 0 || part >= c.Grids.Length || !Live(c.Grids[part]) || GkFrozen(c, part)) { GkTell(c, "The part it is docked on is frozen: thaw that one to move it."); return; }
        var wt = c.Grids[part].Data.GetWorldTransform();
        var world = (new RelativeTransform(at, Quaternion.Identity) * c.Stage).Position;
        c.DragLocal = Vector3.Transform((Vector3)(world - wt.Position), Quaternion.Inverse(wt.Orientation));
        c.DragTurn = Vector3.Zero;
        c.DragTarget = at; c.DragPart = part;
        // (a clip playing: its torso taken hold of, held or free, moves where the clip is played, the clip playing on
        // there: GridNpcGkSpin.cs. Its limbs' handles pose their joints into the clip instead: the editor's own drag)
        c.KinVel = Vector3.Zero; c.KinSpin = 0f;   // (a drag off the physics starts from rest: GkKinStep)
        if (c.PlayPose != null && (part == 0 || GkIsHeld(c, part)))   // (a regular grid's main grid too, as a torso)
        {
            c.PlayDrag = true; c.PlayDragFrom = at; c.PlayOffsetFrom = c.PlayOffset; c.PlayVel = Vector3.Zero;
            return;
        }
        if (c.Swim) { c.LeadPart = -1; return; }   // (Swim: the part dragged leads and the rest trail, placed by the mod: GridNpcGkSwim.cs)
        GkStartFlight(c, part);   // (a held part: it and the held parts joined to it move as one on the physics)
        c.LeadPart = GkCanLead(c, part) ? part : -1; c.LeadVel = Vector3.Zero;
        if (c.LeadPart >= 0 && !_gkLeadLogged) { _gkLeadLogged = true; ModLog.Write($"rig editor (GK): a part of '{c.Name}' taken hold of with nothing held or frozen: it leads (off the physics while it is dragged, moved where the mouse goes), the rest follows on its joints on the physics; let go, it is thrown with the speed it had"); }
    }
    static bool _gkLeadLogged;

    /// <summary>May a part lead the rest when it is dragged: a mech's or robot's, free, with nothing of it held or frozen
    /// (anything held anchors it: the limb dragged swings on its joints from there, as before) and no clip playing (its
    /// clip has its torso then).</summary>
    static bool GkCanLead(GkCopy c, int part)
    {
        if (c.Machine || c.PlayPose != null || c.Grids == null || part < 0 || part >= c.Grids.Length) return false;
        for (int k = 0; k < c.Grids.Length; k++)
        {
            var g = c.Grids[k];
            if (g == null || !Live(g)) continue;
            if (GkIsHeld(c, k) || GkFrozen(c, k)) return false;
        }
        return true;
    }

    internal static void GkTarget(int id, Vector3 at) { var c = _gkc; if (c != null && c.Id == id && c.DragPart >= 0) c.DragTarget = at; }

    /// <summary>R + the mouse in the editor: a turn to make on the held part (GkDrag makes it over a few ticks).</summary>
    internal static void GkTurn(int id, Vector3 turn)
    {
        var c = _gkc;
        if (c == null || c.Id != id || c.DragPart < 0 || !float.IsFinite(turn.X) || !float.IsFinite(turn.Y) || !float.IsFinite(turn.Z)) return;
        c.DragTurn += turn;
        if (c.DragTurn.Length() > MathF.PI) c.DragTurn = Vector3.Normalize(c.DragTurn) * MathF.PI;   // (never more than half a turn owed)
    }

    /// <summary>The share of the turn owed that this tick makes: its axis (the world's frame) and angle, and the turn as
    /// a matrix in the world's frame and in the stage's. False: none owed.</summary>
    static bool GkTurnStep(GkCopy c, out Vector3 axisWorld, out float angle, out Matrix rotWorld, out Matrix rotStage)
    {
        axisWorld = Vector3.Up; angle = 0f; rotWorld = rotStage = Matrix.Identity;
        if (c.DragTurn.LengthSquared() < 1e-10f) { c.DragTurn = Vector3.Zero; return false; }
        var tw = c.DragTurn * 0.35f; c.DragTurn -= tw;
        angle = tw.Length();
        if (angle < 1e-6f) return false;
        var axisStage = tw / angle;
        axisWorld = Vector3.Normalize(Vector3.Transform(axisStage, c.Stage.Orientation));
        rotWorld = Matrix.CreateFromAxisAngle(axisWorld, angle);
        rotStage = Matrix.CreateFromAxisAngle(axisStage, angle);
        return true;
    }

    /// <summary>The lowest corner (stage Y, over the floor) the parts would have turned about a pivot (stage frame) by a
    /// turn (stage frame), from the pose last read.</summary>
    static float GkLowTurned(GkCopy c, List<int> parts, Vector3 pivot, Matrix rot)
    {
        float low = float.MaxValue;
        var pose = c.Pose ?? c.Start;
        foreach (int i in parts)
        {
            if (i < 0 || i >= c.EditorParts.Length || i >= pose.Length) continue;
            var (bc, bh) = BoundOf(PartBoxes(c.EditorParts[i]));
            for (int k = 0; k < 8; k++)
            {
                var corner = Vector3.Transform(bc + new Vector3((k & 1) == 0 ? -bh.X : bh.X, (k & 2) == 0 ? -bh.Y : bh.Y, (k & 4) == 0 ? -bh.Z : bh.Z), pose[i]);
                low = MathF.Min(low, (pivot + Vector3.Transform(corner - pivot, rot)).Y);
            }
        }
        return low;
    }

    /// <summary>Let go: what moved keeps its speed.</summary>
    internal static void GkRelease(int id)
    {
        var c = _gkc;
        if (c == null || c.Id != id) return;
        var keep = GkCarrySet(c);   // (what moved with it: its riders ride on till they are at rest, GkCarryRest)
        int part = c.DragPart; c.DragPart = -1; c.DragTurn = Vector3.Zero;
        c.CarryKeep = keep; c.CarryRelease = keep != null ? ServerClock.Elapsed.TotalSeconds : -1; c.CarryStill = 0;
        // (a part that led: on the physics again from the next tick, with the speed it was moved at, no faster than its drag speed)
        if (c.LeadPart >= 0)
        {
            int lead = c.LeadPart; c.LeadPart = -1;
            var lg = lead < c.Grids.Length ? c.Grids[lead] : null;
            try
            {
                if (lg != null && Live(lg) && lg.Data.TryGet<RigidBodyData>(out var lrb))
                {
                    var lv = c.LeadVel; float cap = Math.Clamp(c.DragMax, 0.01f, 40f), ls = lv.Length();
                    if (!float.IsFinite(ls)) lv = Vector3.Zero; else if (ls > cap) lv *= cap / ls;
                    lrb.LinearVelocity = lv; lrb.AngularVelocity = Vector3.Zero;
                    lg.Data.Set(lrb);
                }
            }
            catch { }
        }
        if (c.PlayDrag)
        {
            // (held: left where it was put, playing on; the whole mech free: it keeps the speed it was let go with, no
            // faster than its drag speed, and falls to the floor)
            c.PlayDrag = false;
            if (GkIsHeld(c, 0)) c.PlayVel = Vector3.Zero;
            else { float cap = Math.Clamp(c.DragMax, 0.01f, 40f), sp = c.PlayVel.Length(); if (sp > cap) c.PlayVel *= cap / sp; }
            return;
        }
        double now = ServerClock.Elapsed.TotalSeconds;
        if (c.Flying != null && part >= 0 && c.Flying.Contains(part))
        {
            // (held parts let go gently, not moving: held where they are now; thrown: they fly, land and are held again
            // where they come to rest.)
            float speed = 0f;
            var g = part < c.Grids.Length ? c.Grids[part] : null;
            if (g != null && Live(g) && g.Data.TryGet<RigidBodyData>(out var rb)) speed = rb.LinearVelocity.Length();
            if (speed < 1.5f || c.FlightSettle > 0) GkRepin(c);
            else { c.ReleasedAt = now; c.RestTicks = 0; }
        }
        if (c.LoopOn) GkThrowTake(c, now);   // (Loop Throw: this throw is what plays again: GridNpcGkLoop.cs)
    }

    /// <summary>Started over: set in a pose again, at rest, its holds as the editor has them.</summary>
    internal static void GkRepose(int id, Matrix[] pose, bool home = false)
    {
        var c = _gkc;
        if (c == null || c.Id != id || !c.Ready || pose == null || pose.Length != c.Start.Length) return;
        // (where it was dragged to while its clip played it stays, another time picked; Start over: back in the middle)
        if (home) c.PlayOffset = Vector3.Zero;
        var at = Matrix.CreateTranslation(c.PlayOffset);
        // (another time picked: its torso stays just where it lies, and its joints take the clip's pose there.)
        if (!home && c.Grids != null && c.Grids.Length > 0 && c.Grids[0] != null && Live(c.Grids[0]))
        {
            try
            {
                var lies = GkPoseOf(c, c.Grids[0]);
                var keep = Matrix.Invert(pose[0]) * lies;
                if (float.IsFinite(keep.M11 + keep.M22 + keep.M33 + keep.M41 + keep.M42 + keep.M43))
                {
                    at = keep; c.PlayOffset = lies.Translation - pose[0].Translation;
                    if (!_gkKeyStayLogged) { _gkKeyStayLogged = true; ModLog.Write($"rig editor (GK): another time picked in '{c.Name}''s clip: the copy's torso stays where it lies, its joints set as the clip has them there (Start over sets it in the stage's middle)"); }
                }
            }
            catch { }
        }
        c.Start = pose.Select(m => m * at).ToArray();
        GkPose(c);
        if (home && GkJointTorn(c, out _)) c.RebuildAsk = true;   // (a joint torn: built again as it began, Auto reset on or off: GkTick)
    }

    static int _gkRebuildId, _gkRebuilds;
    static bool _gkKeyStayLogged;

    /// <summary>A part of the copy no longer on its joint (the joint it was found by is gone or disconnected): which.</summary>
    static bool GkJointTorn(GkCopy c, out string what)
    {
        what = null;
        if (c.Grids == null || c.Joints == null) return false;
        for (int i = 1; i < c.Grids.Length && i < c.Joints.Length; i++)
        {
            var j = c.Joints[i];
            if (j == null || c.Grids[i] == null || !Live(c.Grids[i])) continue;
            try { if (!Live(j.Entity) || !j.IsConnected) { what = i < c.EditorParts.Length ? Role(c.EditorParts[i]) : $"part {i}"; return true; } }
            catch { }
        }
        return false;
    }

    /// <summary>GK is left (or the editor closed, the world closing): the real copy and its floor are removed.</summary>
    internal static void GkStop(Session server, string why, bool quiet = false, string tellEditor = null)
    {
        var c = _gkc;
        if (c == null) return;
        _gkc = null;
        GkUnplaceAll(c);
        GkDocksFree(server, c);   // (the docked parts' fixed joints: GridNpcGkDrive.cs)
        try
        {
            if (!quiet) RigLink.Gk = new GkView { Id = c.Id, Version = ++_gkVersion, Over = true, Why = tellEditor };   // (told why: the editor goes back to FK)
            var all = c.Spawned.Where(Live).ToList();
            if (Live(c.Floor)) all.Add(c.Floor);
            all.AddRange(GkBlockGridsOf(c)); c.BlockGrids.Clear(); RigLink.GkBlocks = null;   // (its blocks too: the scene's list is kept)
            // off the physics at once, at rest, meeting nothing (the ghost layer), where they are; then let go at their
            // joints and removed one by one, as a wreck is cleared. (Moved 3 km out of the stage first: a grid of 23,000
            // blocks moved costs the game seconds, and in a sector new to them encounters were spawned round them)
            foreach (var g in all)
            {
                try
                {
                    if (g.Data.TryGet<RigidBodyData>(out var rb0)) { rb0.LinearVelocity = Vector3.Zero; rb0.AngularVelocity = Vector3.Zero; g.Data.Set(rb0); }
                    // (one in a shared motion (a docked part's lock, GkDockWeld) stays on the physics, at rest, till it is removed:
                    // taken off it so, the game crashes)
                    int gi = c.Grids != null ? Array.IndexOf(c.Grids, g) : -1;
                    if (!InGroup(g) && !(gi >= 0 && GkWeldedNow(c, gi))) g.Data.TryRemove<IsSimulated>();
                    ToGhostLayer(server, g);
                }
                catch { }
            }
            int blocksAll = 0; foreach (var g in all) try { blocksAll += g.TryGet<HierarchyComponent>()?.Children?.Count ?? 0; } catch { }
            TickWatch.Note($"GK copy '{c.Name}' to be removed ({all.Count} grid(s), {blocksAll} block(s))");
            int freed = 0;
            for (int ji = 0; ji < (c.Joints?.Length ?? 0); ji++)
            {
                var j = c.Joints[ji];
                // (a lock made or let go this very tick is left to go with its grids: changed twice in one tick, the game keeps
                // the link for good. GridNpcGkWeld.cs)
                if (c.WeldAt != null && ji < c.WeldAt.Length && c.WeldAt[ji] == _frame) continue;
                try { if (j != null && Alive(server, j.Entity) && j.IsConnected && Alive(server, j.ConnectedEntity) && j.TryDisconnect(j.ConnectedEntity)) freed++; }
                catch { }
            }
            long due = _frame + 30;
            for (int i = all.Count - 1; i >= 0; i--) { Dying.Add((all[i], due)); due += 4; }
            ModLog.Write($"rig editor (GK): '{c.Name}''s real copy is removed{(why != null ? $" ({why})" : "")}: {freed} joint(s) let go, {all.Count} grid(s) to remove");
            GkPreventEncounters(server, default, false);
        }
        catch (Exception e) { ModLog.Error("rig editor (GK): removing the real copy", e); }
    }

    /// <summary>The world closed: the game removed everything.</summary>
    static void GkForget() { _gkPreventLeaf = -1; _gkPreventGen = null; _gkc = null; GkGrids.Clear(); RigLink.Gk = null; GkBlockList.Clear(); GkBlocksAside.Clear(); RigLink.GkBlocks = null; }

    // ================= each tick =================
    /// <summary>Server, each tick: the copy made ready (its joints joined, each grid told which of the editor's parts it
    /// is, posed, the floor put under it), then its holds, gravity and drag, and its parts' places told to the editor.</summary>
    static void GkTick(Session server)
    {
        GkTickRun(server);
        // (its parts off the physics set where they are kept, each with this tick's nudge: GkKinHold, GridNpcGkCalm.cs)
        var c = _gkc;
        if (c != null && c.Ready && c.KinWant != null)
        {
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            try { GkKinHold(c); }
            catch (Exception e) { if (!_gkKinErr) { _gkKinErr = true; ModLog.Error("rig editor (GK): keeping its parts off the physics where they are", e); } }
            // (its cost, told: each part off the physics is set every tick, a big hull too)
            double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            if (ms > 2.0) TickWatch.Note($"GK: its parts off the physics kept in place, {ms:0.0} ms");
            if (ms > 5.0 && !c.KinSlowTold) { c.KinSlowTold = true; ModLog.Write($"rig editor (GK): keeping '{c.Name}''s parts off the physics in place took {ms:0.0} ms this tick (each is set once a tick)"); }
        }
    }
    static bool _gkKinErr;

    static void GkTickRun(Session server)
    {
        var c = _gkc;
        if (c == null) { if (GkGrids.Count > 0 && _frame % 300 == 0) GkGrids.RemoveWhere(g => !Live(g)); return; }
        try
        {
            double now = ServerClock.Elapsed.TotalSeconds;
            if (now - c.PingAt > 3.0) { GkStop(server, "the editor no longer shows it"); return; }
            if (!Live(c.Main)) { GkStop(server, "its main grid is gone"); return; }
            if (!c.Ready) { GkMakeReady(server, c); return; }
            GkKinBegin(c);   // (where its parts are as the tick begins: those off the physics are kept where the mod has them, GkKinHold)
            if (c.PlaceTo != null && GkPlacing(c)) return;   // (a pose being set: every part off the physics until all are there, GridNpcGkCalm.cs)
            GkPhantomCheck(c, now);   // (a part the physics' own step sped up, told to the log)
            GkTickStart(c);           // (where each part is as this tick begins: how what the mod moves will move)
            c.Tick++;
            // (its connectors were let go as it was made ready, but a connected pair shares one motion of the physics until
            // the physics has stepped: a grid set in place meanwhile dragged its partner, and what hangs from both, with
            // it. A ship's copy began with a crane's piston 48 m off its joint (its docked head on a connector), set right
            // only by the first set-back. Set in its start pose once more when they are apart)
            if (!c.RePosed && c.Tick >= 3) { c.RePosed = true; GkPose(c); return; }
            if (c.RebuildAsk)
            {
                c.RebuildAsk = false;
                ModLog.Write($"rig editor (GK): '{c.Name}' started over with a joint torn: built again, set as it began");
                int rid = c.Id; var rstage = c.Stage; var rpose = (Matrix[])c.Start.Clone();
                GkStart(server, rid, rstage, rpose, rebuild: true);
                return;
            }
            // a joint torn by the physics (its part is loose: the copy can't be posed or animated on): built again, set as
            // it began, three times at most
            if (c.Tick == 600 && _gkRebuildId == c.Id) _gkRebuilds = 0;   // (ten seconds whole: a later tear starts the count afresh)
            if (c.Tick > 40 && c.Tick % 20 == 0 && c.AutoReset && GkJointTorn(c, out string torn))   // (Auto reset off: left as it is, Start over builds it again)
            {
                if (_gkRebuildId != c.Id) { _gkRebuildId = c.Id; _gkRebuilds = 0; }
                if (++_gkRebuilds > 3) { GkStop(server, $"its {torn} keeps coming off its joint", tellEditor: $"Its {torn} keeps coming off its joint on the physics: the copy can't hold together. Back to FK."); return; }
                ModLog.Write($"rig editor (GK): '{c.Name}''s {torn} came off its joint (the physics tore it): the copy is built again, set as it began ({_gkRebuilds} of 3)");
                int id = c.Id; var stage = c.Stage; var pose = (Matrix[])c.Start.Clone();
                GkStart(server, id, stage, pose, rebuild: true);
                return;
            }
            // (half a second in, how well the copy fits its own joints: logged once)
            if (c.Tick == 30 && !c.FitTold)
            {
                c.FitTold = true;
                GkWorstFit(c, out string worstPart, out float worst, out _);
                ModLog.Write($"rig editor (GK): '{c.Name}' posed: its joints are {(worstPart == null || worst < 0.05f ? "all as its pistons, hinges and rotors allow" : $"within {worst:0.00} m of what they allow (the most off: {worstPart})")}{GkMovedMost(c)}");
            }
            // a part the physics pulled off its joint while the joint still holds (a hinge's halves apart, a piston past
            // its travel or off its line): set back as it began at once, never left disjointed to be dragged on so (a
            // piston's top 74.8 m from where its 15 m travel ends, and the copy could no longer be posed)
            if (c.Tick > 40 && c.Tick % 20 == 10 && c.AutoReset && c.DragPart < 0 && c.Stretched < 3 && GkJointStretched(c, out string pulled, out float by))
            {
                c.Stretched++;
                if (c.Stretched == 3) ModLog.Write($"rig editor (GK): '{c.Name}' was set back three times for a part pulled off its joint: not again for this copy (Start over sets it back by hand)");
                ModLog.Write($"rig editor (GK): '{c.Name}''s {pulled} was pulled {by:0.0} m off its joint by the physics: set back where it began ({c.Stretched})");
                GkPose(c);
                GkTell(c, $"Its {pulled} was pulled off its joint: set back where it began.");
                return;
            }
            float dt = c.LastT < 0 ? 1f / 60f : (float)Math.Clamp(now - c.LastT, 0.0, 0.05);
            c.LastT = now;
            GkFloorKeep(c);
            // just posed: a few ticks on the physics at rest first (a hinge tells its angle only once the physics has
            // worked it: read before that, a hold was put on at the angle it was built with, and the pose was lost)
            bool settle = c.Tick <= 8;
            if (!settle && !c.PoweredOn && c.Tick >= 12) GkPowerOn(c);   // (its lights and blocks on, as in the game)
            if (c.PoweredTick >= 0 && c.Tick == c.PoweredTick + 120) GkPowerCheck(c);
            GkHolds(c, settle);
            if (!settle) { GkPlayTick(c, now, dt); GkSpinTick(c, dt); }   // (a clip playing; joints turned by their velocity or the angle bar: GridNpcGkSpin.cs)
            GkFlightRest(c, now);   // (a thrown group at rest: pinned again where it lies, GridNpcGkFloor.cs)
            GkCarryRest(c, now);    // (held parts that rode along after a drag, at rest: pinned again where they are)
            GkLoopTick(c, now);     // (Loop Throw: the throw starts over when its time is up: GridNpcGkLoop.cs)
            var up = Vector3.Transform(Vector3.Up, c.Stage.Orientation);
            if (settle)
            {
                foreach (var g in c.Spawned)
                {
                    if (!Live(g) || !g.Data.Has<IsSimulated>() || !g.Data.TryGet<RigidBodyData>(out var rb)) continue;
                    rb.LinearVelocity = Vector3.Zero; rb.AngularVelocity = Vector3.Zero;
                    g.Data.Set(rb);
                }
            }
            // gravity: the speed it gives in a tick, on every grid the physics has
            else if (c.G > 0f && dt > 0f)
            {
                var fall = up * (-9.81f * c.G * dt);
                foreach (var g in c.Spawned)
                {
                    if (!Live(g) || !g.Data.Has<IsSimulated>() || !g.Data.TryGet<RigidBodyData>(out var rb)) continue;
                    if (c.Leaving != null && c.Leaving.Contains(g)) continue;   // (coming off the physics a tick late, its lock let go: still meanwhile)
                    rb.LinearVelocity += fall;
                    g.Data.Set(rb);
                }
            }
            if (!settle) { GkWind(server, c, dt, now); GkDrag(c); GkDampeners(c, dt); GkSwimTimed(c, dt); GkDampFloor(c, up, dt); GkDragPace(c); }
            GkClashTick(c);   // (a part set into another, passing through the copy meanwhile: back among them once it is clear)   // (the game's wind and dampeners: GridNpcGkAir.cs; Swim: GridNpcGkSwim.cs)
            // never faster than the world allows a grid (the game's own limits); off, no limit (the floor stops whatever
            // reaches it at any speed: GkFloorContacts) (a set of parts joined by their joints slowed all alike:
            // GkSpeedCap, GridNpcGkCalm.cs)
            if (!c.NoLimit)
            {
                var (vmax, wmax) = GkLimits(server);
                GkSpeedCap(c, vmax, wmax);
            }
            GkOutNote(c);   // (its speeds as the mod leaves them: what the physics' step does from here is its own)
            // told to the editor (every other tick): each part where it lies, in the editor's own space
            if ((c.Tick & 1) == 0)
            {
                var pose = new Matrix[c.Grids.Length];
                bool lost = false; string lostWhy = null;
                for (int i = 0; i < pose.Length; i++)
                {
                    var g = c.Grids[i];
                    if (g == null || !Live(g)) { pose[i] = c.Pose != null && i < c.Pose.Length ? c.Pose[i] : c.Start[i]; continue; }
                    var r = WorldTransform.GetRelativeTransform(g.Data.GetWorldTransform(), c.Stage);
                    pose[i] = Matrix.CreateFromQuaternion(r.Orientation) * Matrix.CreateTranslation((Vector3)r.Position);
                    var p = pose[i].Translation;
                    if ((p.Y < c.FloorY - 3f && !c.Swim && GkFloorOn(c)) || (c.Floor != null && c.FloorOff && p.Y < c.FloorY - (c.Height * 30f + 200f)) || p.X * p.X + p.Z * p.Z > (c.Height * 6f + 40f) * (c.Height * 6f + 40f) || p.Y > c.Height * 30f + 200f)   // (Swim: a trailing part under the floor is no reason to start over; no floor (a regular grid's): nothing to be under)
                    {
                        lost = true;
                        lostWhy ??= $"its {(i < c.EditorParts.Length ? Role(c.EditorParts[i]) : $"part {i}")} {(p.Y < c.FloorY - 3f ? (GkFloorOn(c) ? $"{c.FloorY - p.Y:0.0} m under the floor's top" : $"{c.FloorY - p.Y:0} m down (the floor is off)") : p.Y > c.Height * 30f + 200f ? $"{p.Y:0} m up" : $"{MathF.Sqrt(p.X * p.X + p.Z * p.Z):0} m out")}";
                    }
                }
                c.Pose = pose;
                // (never further than 15 km from the stage, Auto reset or not: past the 20 km the game is kept from spawning
                // anything in, a grid of the copy would have encounters and asteroids spawned round it: GkPreventEncounters)
                for (int i = 0; i < pose.Length; i++)
                {
                    if (c.Grids[i] == null || !Live(c.Grids[i]) || pose[i].Translation.LengthSquared() < 15000f * 15000f) continue;
                    ModLog.Write($"rig editor (GK): '{c.Name}' went {pose[i].Translation.Length() / 1000f:0.0} km from the stage: set back where it began (the game spawns nothing within 20 km of it)");
                    if (c.LoopOn && c.Throw != null) { GkLoopReset(c, ServerClock.Elapsed.TotalSeconds); return; }
                    c.PlayOffset = Vector3.Zero; c.PlayVel = Vector3.Zero;
                    GkPose(c);
                    GkTell(c, "It went too far from the stage: set back where it began.");
                    return;
                }
                if (lost && c.AutoReset)   // (Auto reset off: a throw plays out wherever it goes; Start over brings it back)
                {
                    // off the floor, or far gone: set back as it began (Loop Throw: the throw starts over)
                    if (!c.LostLogged) { c.LostLogged = true; ModLog.Write($"rig editor (GK): set back where it began: {lostWhy}"); }
                    if (c.LoopOn && c.Throw != null) { GkLoopReset(c, ServerClock.Elapsed.TotalSeconds); GkTell(c, "It left the floor: the throw starts over from where it was let go."); return; }
                    c.PlayOffset = Vector3.Zero;
                    GkPose(c);
                    GkTell(c, "It left the floor (or went under it): set back where it began.");
                    return;
                }
                if (!_gkMoveLogged && c.Tick > 120)
                {
                    _gkMoveLogged = true;
                    float moved = 0;
                    var set = c.StartPlaced != null && c.StartPlaced.Length == pose.Length ? c.StartPlaced : c.Start;
                    for (int i = 0; i < pose.Length; i++) moved = MathF.Max(moved, (pose[i].Translation - set[i].Translation).Length());
                    ModLog.Write($"rig editor (GK): two seconds in, its parts have moved up to {moved:0.00} m from where they were set{GkMovedMost(c)} ({c.Grids.Count(g => g != null && Live(g) && g.Data.Has<IsSimulated>())} grid(s) on the physics, gravity {c.G:0.0} g, {(c.BodyHeld ? "the whole mech held" : "the whole mech free")}, {(c.Held == null ? c.Grids.Length - 1 : c.Held.Skip(1).Count(h => h))} other part(s) held where they are)");
                }
                GkTell(c);
            }
        }
        catch (Exception e)
        {
            if (!_gkErrLogged) { _gkErrLogged = true; ModLog.Error("rig editor (GK): its real copy", e); }
            GkStop(server, "it failed (see the log)");
        }
    }

    /// <summary>Once its joints are joined: which grid is which of the editor's parts (by the joint each hangs on: the
    /// pivot's place on the grid it hangs from; a saved design's parts, which keep none, by their order and blocks),
    /// each set where the editor has it, the floor put under it, nothing able to break.</summary>
    static void GkMakeReady(Session server, GkCopy c)
    {
        foreach (var g in c.Spawned)
            try { if (Live(g) && g.Data.Has<IsSimulated>() && !InGroup(g)) g.Data.TryRemove<IsSimulated>(); } catch { }   // (never while in a shared motion: the game's own crash)
        if (_frame - c.SpawnFrame < 10) return;
        if ((_frame - c.SpawnFrame) % 10 != 0 && _frame - c.SpawnFrame < 180) return;   // (every tenth frame while its joints join: Analyze walks every block)
        var (d, order) = Analyze(server, c.Main, "GK copy", out var joints, quiet: true, raw: true, also: c.Spawned);
        // (its joints are still joining: waited for up to 3 s, or until every jointed part of the editor's is on; a grid of
        // the blueprint no joint reaches comes in as a fixed part, docked to the one it is on or nearest)
        int wantJoints = c.EditorParts.Count(p => p.Parent >= 0 && !p.Fixed), haveJoints = d.Parts.Count(p => p.Parent >= 0 && !p.Fixed);
        if ((order.Count < Math.Min(c.Spawned.Length, c.EditorParts.Length) || haveJoints < wantJoints) && _frame - c.SpawnFrame < 180) return;
        int n = c.EditorParts.Length;
        c.Grids = new Entity[n]; c.Joints = new MechanicalBlockComponent[n]; c.Limits = new (float, float)[n]; c.HeldNow = new bool[n];
        var map = Enumerable.Repeat(-1, n).ToArray(); var taken = new bool[d.Parts.Count];
        if (d.Parts.Count > 0) { map[0] = 0; taken[0] = true; }
        // each part finds its grid by its joint's pivot on the part it hangs from, in that part's own grid space (a saved
        // design keeps no pivots on disk: worked out from where it has its joint and its parent, as TakePose matches saved
        // bodies), then by its grid's name, its blocks and what hangs from it.
        var epRest = c.EditorParts.Select(q => q.RestP != null && q.RestQ != null ? Rest(q) : (Matrix?)null).ToArray();
        Vector3? EpPivotIn(int i)
        {
            var q = c.EditorParts[i];
            if (q.PivotParent.HasValue) return q.PivotParent.Value.Translation;
            if (q.Pivot == null || q.Parent < 0 || q.Parent >= n || epRest[q.Parent] == null) return null;
            return Vector3.Transform(Vec(q.Pivot), Matrix.Invert(epRest[q.Parent].Value));
        }
        static int KidsOf(IList<PartRec> ps, int k) { int cnt = 0; foreach (var x in ps) if (x.Parent == k) cnt++; return cnt; }
        float worst = 0f; int byPivot = 0;
        for (int i = 1; i < n; i++)
        {
            var ep = c.EditorParts[i];
            if (ep.Parent < 0 || ep.Parent >= i || map[ep.Parent] < 0) continue;
            var pa = EpPivotIn(i);
            int best = -1; float bd = float.MaxValue; bool bestByPivot = false;
            for (int j = 1; j < d.Parts.Count; j++)
            {
                var cp = d.Parts[j];
                if (taken[j] || cp.Parent != map[ep.Parent] || cp.Fixed != ep.Fixed) continue;   // (a docked part takes a docked grid, a jointed one a jointed grid)
                float score; bool pivots = false;
                if (pa.HasValue && cp.PivotParent.HasValue)
                {
                    // (on its joint's axis line, and near the same point on it: a design's pivot may lie anywhere along it)
                    var qu = Vector3.Normalize(Vector3.TransformNormal(Vector3.Forward, cp.PivotParent.Value));
                    var dv = pa.Value - cp.PivotParent.Value.Translation;
                    float along = Vector3.Dot(dv, qu);
                    score = (dv - qu * along).Length() + 0.25f * MathF.Abs(along);
                    pivots = true;
                }
                else score = j == i ? 0f : 0.5f;
                if (!string.Equals(ep.Grid, cp.Grid, StringComparison.Ordinal)) score += 0.3f;
                if (ep.Blocks.Count != cp.Blocks.Count || (ep.Armor?.Count ?? 0) != (cp.Armor?.Count ?? 0)) score += 0.3f;
                if (KidsOf(c.EditorParts, i) != KidsOf(d.Parts, j)) score += 0.5f;
                if (score < bd) { bd = score; best = j; bestByPivot = pivots; }
            }
            if (best < 0 || bd > 1.5f) continue;
            map[i] = best; taken[best] = true; worst = MathF.Max(worst, bd); if (bestByPivot) byPivot++;
        }
        // (a part still without a grid, with one grid left under its parent: that one)
        for (int i = 1; i < n; i++)
        {
            var ep = c.EditorParts[i];
            if (map[i] >= 0 || ep.Parent < 0 || ep.Parent >= i || map[ep.Parent] < 0) continue;
            int only = -1, count = 0;
            for (int j = 1; j < d.Parts.Count; j++) if (!taken[j] && d.Parts[j].Parent == map[ep.Parent] && d.Parts[j].Fixed == ep.Fixed) { only = j; count++; }
            if (count == 1) { map[i] = only; taken[only] = true; }
        }
        int mapped = 0;
        for (int i = 0; i < n; i++)
        {
            if (map[i] < 0) continue;
            c.Grids[i] = order[map[i]]; c.Joints[i] = map[i] < joints.Count ? joints[map[i]] : null;
            mapped++;
        }
        if (mapped < n || worst > 0.5f) ModLog.Write($"rig editor (GK): {mapped} of {n} part(s) of '{c.Name}' matched to the copy's grids ({byPivot} by their joints' pivots; the worst fit {worst:0.00})");
        // (a grid of the copy that no part took: held where it stands, off the physics, so nothing of the copy lies loose)
        // (held on the grid it hangs from, as it was built on it (GkFollowParent's way), so a drag or a clip moving that grid
        // takes it along and its joint is never stretched)
        c.Unmapped = new List<(Entity, Entity, Matrix)>();
        for (int j = 1; j < order.Count && j < d.Parts.Count; j++)
        {
            var g = order[j];
            if (g == null || !Live(g) || Array.IndexOf(c.Grids, g) >= 0) continue;
            int pj = d.Parts[j].Parent;
            var gp = pj >= 0 && pj < order.Count ? order[pj] : null;
            if (gp == null || !Live(gp)) continue;
            try { if (!InGroup(g)) g.Data.TryRemove<IsSimulated>(); } catch { }
            c.Unmapped.Add((g, gp, GkPoseOf(c, g) * Matrix.Invert(GkPoseOf(c, gp))));
        }
        // a design read before its pistons' way out was kept (SlideOut) or their travel: both read off the copy's own
        // piston blocks and kept with the design from here. A piston the editor had sliding the wrong way (its way worked
        // out from where its part's blocks lie): the copy's start pose set right for it, as the editor will pose it from
        // now on (the same values, the right way), before anything of it goes on the physics
        int travel = 0, turnedRound = 0, filled = 0; var namesTurned = new List<string>();
        SlideDirs(c.EditorParts);
        for (int i = 1; i < n; i++)
        {
            var ep = c.EditorParts[i];
            int par = ep.Parent;
            if (!ep.Slides || c.Joints[i] == null || c.Grids[i] == null || par < 0 || par >= n || c.Grids[par] == null) continue;
            if (ep.SlideOut != null && ep.SlideMin.HasValue) continue;
            try
            {
                bool hadTravel = ep.SlideMin.HasValue;
                var axis = Vector3.Normalize(Vec(ep.JointAxis ?? ep.Axis));
                float oldSign = SlideDirOf(ep);   // (the way the editor posed it: c.Start)
                var probe = new PartRec();
                bool read = SlideOfPiston(c.Joints[i], c.Grids[i], c.Grids[par], probe);
                if (!hadTravel && probe.SlideMin.HasValue) { ep.SlideMin = probe.SlideMin; ep.SlideMax = probe.SlideMax; travel++; }
                if (!read) continue;
                if (ep.SlideOut == null && probe.SlideOut != null)
                {
                    ep.SlideOut = probe.SlideOut; ep.SlideDir = 0f; ep.ParentRec = c.EditorParts[par]; filled++;
                    float newSign = SlideDirOf(ep);
                    if (!c.Machine && newSign != oldSign)
                    {
                        // its value as the editor posed it, the old way; the part and all that hangs from it moved to where the
                        // same value puts it the right way
                        var dOld = axis * oldSign;
                        var restI = Rest(ep); var restP = Rest(c.EditorParts[par]);
                        var dI = Matrix.Invert(restI) * c.Start[i]; var dP = Matrix.Invert(restP) * c.Start[par];
                        var rel = dI * Matrix.Invert(dP);
                        float v = Vector3.Dot(rel.Translation, dOld);
                        var shift = Vector3.TransformNormal(axis * ((newSign - oldSign) * v), dP);
                        if (float.IsFinite(v) && shift.LengthSquared() > 1e-8f)
                        {
                            var under = new bool[n]; under[i] = true;
                            for (int k = i + 1; k < n; k++) { int pk = c.EditorParts[k].Parent; under[k] = pk >= 0 && pk < k && under[pk]; }
                            for (int k = i; k < n; k++) if (under[k]) c.Start[k] = c.Start[k] * Matrix.CreateTranslation(shift);
                        }
                        turnedRound++; namesTurned.Add($"{Role(ep)}{(string.IsNullOrWhiteSpace(ep.Grid) ? "" : $" ({ep.Grid})")} at {v:0.00} m");
                        (c.SlideSigns ??= new float[n])[i] = newSign;   // (told to the editor with the copy: GkTell, GkSignsOnto)
                    }
                }
            }
            catch (Exception e) { if (!_gkErrLogged) { _gkErrLogged = true; ModLog.Error("rig editor (GK): a piston's way out", e); } }
        }
        // (a design read before its hinges' and rotors' own limits were kept with it: read off the copy's blocks now and
        // kept, so with Constraints on its joints go only as far as their blocks do: JointRange.)
        int jfilled = 0;
        for (int i = 1; i < n; i++)
        {
            var ep = c.EditorParts[i];
            if (ep.Slides || ep.JointPivotP != null || map[i] < 0 || map[i] >= d.Parts.Count) continue;
            var cp = d.Parts[map[i]];
            if (cp.JointPivotP == null || cp.JointPivotO == null || cp.JointOnParent == null) continue;
            ep.JointOnParent = cp.JointOnParent; ep.JointPivotP = cp.JointPivotP; ep.JointPivotO = cp.JointPivotO; ep.JointLo = cp.JointLo; ep.JointHi = cp.JointHi;
            jfilled++;
        }
        if (travel > 0 || filled > 0 || jfilled > 0)
        {
            var saved = c.Id < 0 ? Designs.Values.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ElementAtOrDefault(-c.Id - 1) : null;
            bool own = saved != null && saved.Parts.Count == n && ReferenceEquals(saved.Parts[0], c.EditorParts[0]);
            if (own) { try { Save(saved); } catch (Exception e) { ModLog.Error("rig editor (GK): keeping a design's pistons", e); } }   // (once: kept with it from here)
            if (saved != null) RigPartViews.Remove(saved);
            var body = Bodies.FirstOrDefault(b => b.RigId == c.Id);
            if (body != null) RigPartViews.Remove(body);
            if (turnedRound > 0)
                ModLog.Write($"rig editor (GK): {turnedRound} piston(s) of '{c.Name}' slid the wrong way in the editor (worked out from where their blocks lie): set right from the pistons' own blocks{(own ? " and kept with the design" : "")}, the copy put as the editor now poses them: {string.Join("; ", namesTurned)}");
            if (travel > 0) ModLog.Write($"rig editor (GK): {travel} piston(s) of '{c.Name}' keep their travel from the copy's blocks now: their sliders reach it{(own ? " (saved with the design)" : "")}");
            if (jfilled > 0) ModLog.Write($"rig editor (GK): {jfilled} hinge(s) and rotor(s) of '{c.Name}' keep their blocks' own limits now{(own ? " (saved with the design)" : "")}: with Constraints on they turn only as far as their blocks do (the first build's pose may still be past one: Start over takes the limits)");
        }
        // (a grid of the blueprint joined to none of it: taken off the stage and removed)
        int loose = 0;
        var away = (Vector3D)(Vector3.Transform(Vector3.Down, c.Stage.Orientation) * 3000f);
        foreach (var g in c.Spawned)
        {
            if (g == null || !Live(g) || order.Contains(g)) continue;
            try { if (!InGroup(g)) g.Data.TryRemove<IsSimulated>(); ToGhostLayer(server, g); } catch { }   // (inert where it is: GkStop)
            Dying.Add((g, _frame + 2)); loose++;
        }
        if (loose > 0) ModLog.Write($"rig editor (GK): {loose} grid(s) of '{c.Name}''s blueprint joined to none of its parts: removed");
        // nothing breaks: the game's protection for a car on its wheels, against grids too, at a speed nothing reaches
        foreach (var g in c.Spawned) GkSafe(g);
        // nothing of it locks onto the floor or anything else: a landing gear on auto-lock would join its part to the floor
        // in one motion of the physics, and its parts go on and off the physics as they are held and let go (GridNpcTies.cs)
        foreach (var g in c.Spawned)
        {
            if (!Live(g)) continue;
            foreach (var blk in BlocksOf(g))
            {
                try
                {
                    var mag = Find<MagneticBlockComponent>(blk);
                    if (mag != null) { if (mag.AutoLock) mag.AutoLock = false; if (mag.IsLocked) mag.RequestUnlock(); }
                    var con = Find<Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks.ConnectorComponent>(blk);
                    if (con != null && con.IsConnected) { var other = con.ConnectedEntity; if (other != null) con.TryDisconnect(other); }
                }
                catch { }
            }
        }
        GkWeldReady(c);   // (joints locked in the design: let go, and their parts ride with theirs as a docked part does, GridNpcGkWeld.cs)
        // its joints' own limits kept (a hold sets them; let go, they are its own again)
        for (int i = 1; i < n; i++)
        {
            try
            {
                var pc = c.Joints[i] != null ? ConstraintOf(c.Joints[i]) : null;
                if (pc != null && pc.TryGet<Keen.VRage.Physics.Constraints.Data.IHingeConstraint>(out var h)) c.Limits[i] = (h.MinAngularLimit, h.MaxAngularLimit);
                else if (pc != null && pc.TryGet<Keen.VRage.Physics.Constraints.Data.IPrismaticConstraint>(out var pr)) c.Limits[i] = (pr.MinLinearLimit, pr.MaxLinearLimit);   // (a piston: its travel)
                else c.Limits[i] = (float.MinValue, float.MaxValue);
            }
            catch { c.Limits[i] = (float.MinValue, float.MaxValue); }
        }
        try { c.Floor = GkFloor(server, c); } catch (Exception e) { ModLog.Error("rig editor (GK): its floor", e); }   // (a regular grid's too, under its lowest point: FloorY)
        try { if (c.Floor != null) GkBlocksOnFloor(server, c); } catch (Exception e) { ModLog.Error("rig editor (GK): the blocks on its floor", e); }
        if (c.FloorOff && c.Floor != null) GkFloorShow(c, false);   // (the editor's Floor was off before it was made: taken away at once)
        // a docked part hangs on its part by a fixed joint of the physics (GridNpcGkDrive.cs): on the physics while that
        // part is, meeting the floor and the rest as the ship's own parts do. One whose joint couldn't be made is set
        // beside its part each tick as before, on the ghost layer, meeting nothing (a kinematic grid set down a step behind
        // a flying one would shove it) (second test: on the grids' own layer they met the parts round them they touch or
        // overlap as built, which a docked module's connector does in the real ship without harm (it shares its ship's
        // motion there), and pushed them apart: the copy flew about by itself. On the ghost layer they meet none of the
        // copy; the floor and the blocks on it are on a layer both meet: GkFloorLayer)
        int dockFixed = 0, ghosted = 0;
        try { dockFixed = GkDocksFix(server, c); } catch (Exception e) { ModLog.Error("rig editor (GK): its docked parts' fixed joints", e); }
        for (int i = 1; i < n; i++)
            if (GkFixed(c, i) && c.Grids[i] != null && Live(c.Grids[i])) { try { ToGhostLayer(server, c.Grids[i]); ghosted++; } catch { } }
        if (dockFixed > 0) ModLog.Write($"rig editor (GK): {dockFixed} docked part(s) of '{c.Name}' hang on the parts they are docked to by a fixed joint of the physics, on the ghost layer: they meet the floor and its blocks, never the copy itself");
        else if (ghosted > 0) ModLog.Write($"rig editor (GK): {ghosted} docked part(s) of '{c.Name}' ride on the parts they are docked to, meeting nothing on the physics (their fixed joint couldn't be made)");
        try
        {
            var phys = server.TryGet<Keen.VRage.Physics.IPhysics>();
            string L(Entity e) => e != null && phys != null && phys.TryGetEntityLayer(e.DEntity, out var l) ? l.ToString() : "?";
            string M(Entity e) => e?.TryGet<Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss.GridPhysicsComponent>()?.CurrentMotionType.ToString() ?? "?";
            ModLog.Write($"rig editor (GK): to the game's physics its floor is {M(c.Floor)} on the '{L(c.Floor)}' layer, its main grid on '{L(c.Main)}' ({string.Join(", ", c.Grids.Where(g => g != null && Live(g)).Select(L).Distinct())} for its parts)");
        }
        catch { }
        // (how far each turning joint's two pivots are apart as built: a rotor's or hinge's own displacement, never taken for
        // a part pulled off it: GkJointStretched)
        c.PivotGap = new float[n];
        for (int i = 1; i < n; i++)
        {
            c.PivotGap[i] = float.NaN;
            try
            {
                var j = c.Joints[i]; var other = j?.GetConnectedComponent();
                if (j != null && other != null && PistonOf(j) == null) c.PivotGap[i] = (float)(other.WorldSpacePivotTransform.Position - j.WorldSpacePivotTransform.Position).Length();
            }
            catch { }
        }
        // (each joint read off the copy as it is built, before anything moves it: the poses go onto the joints from here,
        // GridNpcGkDrive.cs)
        int jointsRead = 0;
        try { jointsRead = GkJointsRead(c); } catch (Exception e) { c.Geo = null; ModLog.Error("rig editor (GK): reading its joints", e); }
        if (jointsRead > 0) ModLog.Write($"rig editor (GK): {jointsRead} joint(s) of '{c.Name}' read off its blocks: each part is set and moved on its own hinge's turn or piston's slide, inside its block's limits");
        c.Ready = true;
        GkPose(c);
        GkTell(c, mapped < n ? $"{n - mapped} of its parts weren't found on the copy: they stay as they were (their grids held where they stand)." : null);
        ModLog.Write($"rig editor (GK): '{c.Name}''s real copy is ready ({mapped} of {n} part(s) found on its {order.Count} joined grid(s), {_frame - c.SpawnFrame} ticks after it was built{(c.Floor != null ? ", a floor under it" : c.Machine ? ", no floor (a regular grid's main grid stays where it is)" : ", NO floor: it couldn't be made")})");
    }

    /// <summary>Set in its starting pose, at rest and off the physics; its holds are put on again from there.</summary>
    static void GkPose(GkCopy c)
    {
        c.DragPart = -1; c.PlayDrag = false; c.PlayVel = Vector3.Zero; c.LeadPart = -1;
        GkUnplaceAll(c);
        // (each part where its joint puts it at the value the editor's pose has, on its parent as that is set: the start
        // pose never stands off its joints. The editor's picture had the crane's last piston 42 m from where its joint lets
        // it be, and the physics pulled it there. A docked part where it sits on its part. GridNpcGkDrive.cs)
        var placed = GkStartOnJoints(c);
        // (each place kept: the physics moves a part set somewhere over its next step, at no more than the world's speeds,
        // so a big turn ends part way. Pinned where that step left it, the head stood 1.49 m off its hinge and its joint
        // threw it once it was on the physics. Set there again each tick until all are there: GkPlacing)
        var placeTo = new WorldTransform?[c.Grids.Length];
        for (int i = 0; i < c.Grids.Length; i++)
        {
            var g = c.Grids[i];
            if (g == null || !Live(g)) continue;
            try
            {
                // (at rest first, while the physics still has it: taken off it moving, it kept its speed, and "Start over"
                // set it back still flying)
                if (g.Data.TryGet<RigidBodyData>(out var rb0)) { rb0.LinearVelocity = Vector3.Zero; rb0.AngularVelocity = Vector3.Zero; g.Data.Set(rb0); }
                bool off = GkSimOff(c, i);   // (one with a docked part locked to it comes off the physics a tick later: GkPlacing, GridNpcGkWeld.cs)
                var w = RigRel(placed[i]) * c.Stage;
                if (GkOk(in w)) { placeTo[i] = w; if (off) GkKinTo(c, i, in w); }
                else if (off && !GkSameAt(g.Data.GetWorldTransform(), w)) g.Data.SetWorldTransform(in w);
                if (g.Data.TryGet<RigidBodyData>(out var rb)) { rb.LinearVelocity = Vector3.Zero; rb.AngularVelocity = Vector3.Zero; g.Data.Set(rb); }
            }
            catch { }
        }
        // (its joints' holds are taken off: put on again at the angles it has now, next tick)
        for (int i = 1; i < c.Grids.Length; i++)
        {
            if (!c.HeldNow[i]) continue;
            c.HeldNow[i] = false;
            try
            {
                var pc = c.Joints[i] != null ? ConstraintOf(c.Joints[i]) : null;
                if (pc != null && pc.TryGet<Keen.VRage.Physics.Constraints.Data.IHingeConstraint>(out var h)) { h.MinAngularLimit = float.MinValue; h.MaxAngularLimit = c.Limits[i].Max; h.MinAngularLimit = c.Limits[i].Min; }
                else if (pc != null && pc.TryGet<Keen.VRage.Physics.Constraints.Data.IPrismaticConstraint>(out var pr)) { pr.MinLinearLimit = float.MinValue; pr.MaxLinearLimit = c.Limits[i].Max; pr.MinLinearLimit = c.Limits[i].Min; }
            }
            catch { }
        }
        c.BodyHeldNow = true; c.Tick = 0; c.LastT = -1; _gkMoveLogged = false; c.FrozenAt = null; c.SwimInit = false;
        c.Flying = null; c.FlightSettle = 0; c.ReleasedAt = -1; c.RestTicks = 0; c.PinnedAt = null;   // (pinned again where it is set)
        c.CarryRelease = -1; c.CarryStill = 0; c.CarryKeep = null;
        c.Throw = null; c.LoopNext = -1; c.ThrowPending = 0;   // (started over: no throw to play again until the next one)
        c.PlayFrom = null; c.TurnTo?.Clear(); c.TurnGoal?.Clear(); c.TurnGoalAt?.Clear(); c.TurnSeen?.Clear(); c.TurnReach?.Clear();   // (a clip playing goes on from here)
        c.Pose = (Matrix[])placed.Clone();
        c.PlaceTo = placeTo; c.PlaceTicks = 0;   // (nothing on the physics until every part is where it is set: GkPlacing)
        c.KinVel = Vector3.Zero; c.KinSpin = 0f;
        if (c.Machine) GkFloorUnder(c, placed);   // (a regular grid's floor kept under it, whatever pose it is set in)
        c.DriveHad = null;   // (moved by hand: no speed taken from that move, GkMotionOf)
    }

    /// <summary>The holds: the whole mech (its torso on or off the physics), each joint (its hinge held at the angle it
    /// has, or its own limits back; its motor off either way: a free joint swings).</summary>
    static void GkHolds(GkCopy c, bool settle = false)
    {
        bool bodyHeld = c.BodyHeld;   // (a regular grid's main grid too: held or free as a torso is)
        if (c.Unmapped != null)
            foreach (var (ug, uon, urel) in c.Unmapped)
            {
                if (ug == null || !Live(ug) || uon == null || !Live(uon)) continue;
                try
                {
                    if (ug.Data.Has<IsSimulated>() && !InGroup(ug)) ug.Data.TryRemove<IsSimulated>();
                    var at = RigRel(urel * GkPoseOf(c, uon)) * c.Stage;
                    if (GkOk(in at) && !InGroup(ug)) GkKinPut(c, ug, in at);   // (set each tick, a hair to one side: off the physics it would keep its last move's speed, GridNpcGkCalm.cs; never while in a shared motion)
                }
                catch { }
            }
        if (c.LeadPart >= 0 && (c.DragPart != c.LeadPart || !GkCanLead(c, c.LeadPart))) c.LeadPart = -1;   // (let go, or something was held meanwhile)
        if (c.PinnedAt == null || c.PinnedAt.Length != c.Grids.Length) c.PinnedAt = new WorldTransform?[c.Grids.Length];
        bool settling = c.Flying != null && c.FlightSettle > 0;
        var carried = GkCarrySet(c);   // (the parts the player moves now: held parts on free ones among them ride along, the rest hold)
        for (int i = 0; i < c.Grids.Length; i++)
        {
            var g = c.Grids[i];
            if (g == null || !Live(g)) continue;
            if (GkFixed(c, i))
            {
                // (docked: one body with its part while both are on the physics, as a connected connector is (GkDockWeld,
                // GridNpcGkWeld.cs); else kept on its part where it was built on it: GridNpcGkDrive.cs)
                if (GkDockRides(c, i, g)) GkDockWeld(c, i, !c.Swim);
                else GkFollowParent(c, i, g);
                // (on a joint locked in its design: that hinge's or piston's motor kept off, so it never pulls against what
                // holds the part on (the copy switched on turns motors back on))
                if (c.Joints != null && i < c.Joints.Length && c.Joints[i] != null)
                {
                    try
                    {
                        var jc = ConstraintOf(c.Joints[i]);
                        if (jc != null && jc.TryGet<Keen.VRage.Physics.Constraints.Data.IHingeConstraint>(out var jh)) { if (jh.MotorEnabled) jh.MotorEnabled = false; }
                        else if (jc != null && jc.TryGet<Keen.VRage.Physics.Constraints.Data.IPrismaticConstraint>(out var jp) && jp.MotorEnabled) jp.MotorEnabled = false;
                    }
                    catch { }
                }
                continue;
            }
            bool frozen = GkFrozen(c, i);
            // held: pinned where it is, off the physics (the game makes such a grid kinematic: nothing moves it, it stays a
            // solid thing the rest meets and hangs from), as the torso is when the whole mech is held. Grabbed, a held part
            // and the held parts joined to it fly: on the physics as one (GkStartFlight)
            bool held = GkIsHeld(c, i);
            bool flying = held && !frozen && c.Flying != null && c.Flying.Contains(i);
            bool swimDrag = c.Swim && i == c.DragPart;   // (Swim: the part dragged goes where it is taken, held or not)
            // A held part is pinned in the world only where all it hangs from is held so too (the torso held, every joint
            // up to it held) or frozen, or while Swim or a clip places it; one that hangs from a free part (or one that
            // flies) rides: it keeps its joint where it is (locked), on the physics, and goes where that part goes. Only
            // while the player moves the copy (a drag, a throw till it comes to rest, a clip playing: GkCarried); else it
            // is pinned where it is, as "held" says
            bool rides = held && !frozen && !flying && GkLockable(c, i) && !GkAnchored(c, i) && carried != null && i < carried.Length && carried[i];   // (a joint that can't be locked: pinned as before)
            bool physics = !frozen && (!held || flying || rides) && i != c.LeadPart && !c.Swim;   // (the part that leads: off the physics while it is dragged; Swim: every part placed by the mod)
            try
            {
                bool has = g.Data.Has<IsSimulated>();
                // (on and off the physics through GkSimOn and GkSimOff: a part with a docked part locked to it (GkDockWeld) waits
                // a tick for that lock to be let go, never changed in the same one: the game's own crash. GridNpcGkWeld.cs)
                if (physics && !has)
                {
                    if (GkSimOn(c, i) && rides && !c.HeldNow[i]) GkLockWait(c, i, 4);   // (its joint locked once the physics has read its angle afresh)
                }
                else if (!physics && has) GkSimOff(c, i);
                bool kin = !g.Data.Has<IsSimulated>();   // (off the physics now: a pinned or frozen part is set only then)
                // a held part stays exactly where it is pinned: put back there every tick, with no speed (a kinematic grid
                // keeps going at the speed it was last moved at: a held mech went on 25 m/s after a drag until it was 97 m
                // out, over and over)
                if (held && !frozen && !flying && !rides && !swimDrag)
                {
                  if (kin)
                  {
                    c.PinnedAt[i] ??= g.Data.GetWorldTransform();
                    var pin = c.PinnedAt[i].Value;
                    // (kept there by GkKinHold, set once a tick a hair to one side: left alone once there, it went on at
                    // the speed of its last move and was put back, to and fro each tick)
                    GkKinTo(c, i, in pin);
                    if (g.Data.TryGet<RigidBodyData>(out var rp) && (rp.LinearVelocity != Vector3.Zero || rp.AngularVelocity != Vector3.Zero))
                    { rp.LinearVelocity = Vector3.Zero; rp.AngularVelocity = Vector3.Zero; g.Data.Set(rp); }
                  }
                }
                else c.PinnedAt[i] = null;
                // (flying, about to be locked: still, so its joints' angles are read where it is; riding, its joint not locked
                // yet: still meanwhile, as it was put)
                // (one its joint's velocity turns: not stopped, it goes on with what it hangs from)
                bool spun = (c.Spin != null && c.Spin.TryGetValue(i, out float spinRate) && spinRate != 0f) || (c.TurnGoal != null && c.TurnGoal.ContainsKey(i));
                if (flying && settling && g.Data.TryGet<RigidBodyData>(out var rs)) { rs.LinearVelocity = Vector3.Zero; rs.AngularVelocity = Vector3.Zero; g.Data.Set(rs); }
                // (riding, its joint not locked yet: going as what it hangs from goes, still beside it. Stopped dead each
                // tick while its torso fell or was dragged, it was hauled along by its joint)
                else if (rides && GkWaiting(c, i) && !spun && physics) GkWithParent(c, i, g);
                // a frozen part stays exactly where it was frozen, whatever pulls on it
                if (c.FrozenAt == null || c.FrozenAt.Length != c.Grids.Length) c.FrozenAt = new WorldTransform?[c.Grids.Length];
                if (!frozen) c.FrozenAt[i] = null;
                else
                {
                    if (kin)
                    {
                        c.FrozenAt[i] ??= g.Data.GetWorldTransform();
                        var keep = c.FrozenAt[i].Value;
                        GkKinTo(c, i, in keep);
                    }
                }
            }
            catch { }
            if (c.LockWait != null && i < c.LockWait.Length && c.LockWait[i] > 0) c.LockWait[i]--;
            if (i == 0 || c.Joints[i] == null) continue;
            try
            {
                var pc = ConstraintOf(c.Joints[i]);
                if (pc == null) continue;
                // a joint between two held parts that fly together: locked where it is, so they fly as one piece (as a held
                // mech was thrown before); every other joint has its own limits. Its parent docked (it rides on a part that
                // flies): it flies with it
                int par = i < c.EditorParts.Length ? c.EditorParts[i].Parent : -1;
                // (a held part riding on its joint: that joint locked where it is, so it goes with what it hangs from as
                // one piece; turned meanwhile by the angle bar or its velocity: let go once, and locked again where it was
                // put) (a riding part a clip turns: its joint not locked, the clip moves it on it: GkDriveJoints) (its
                // limits set to the angle it has. A day as the game's own lock (shared motion) instead: held groups and
                // limbs could no longer be dragged, so back to this; docked parts keep theirs, GkDockWeld)
                bool lockIt = (flying && !settling && !settle && par >= 0 && GkFliesWith(c, par)) || (rides && !settle && !GkWaiting(c, i) && !GkClipTurns(c, i));
                // (a held part that stops riding keeps its joint locked until it is off the physics: one with a docked part locked
                // to it comes off a tick late, GkSimOff, and would sag on a free joint meanwhile)
                if (!lockIt && c.HeldNow[i] && held && !frozen && !flying && !rides && Live(c.Grids[i]) && c.Grids[i].Data.Has<IsSimulated>()) lockIt = true;

                if (pc.TryGet<Keen.VRage.Physics.Constraints.Data.IPrismaticConstraint>(out var pr))
                {
                    if (pr.MotorEnabled) pr.MotorEnabled = false;   // (limp otherwise: it slides within its travel where it is dragged)
                    if (lockIt && !c.HeldNow[i])
                    {
                        float at = GkSlideNow(c.Joints[i]);
                        if (float.IsFinite(at)) { pr.MaxLinearLimit = float.MaxValue; pr.MinLinearLimit = at; pr.MaxLinearLimit = at; c.HeldNow[i] = true; }
                    }
                    else if (!lockIt && c.HeldNow[i])
                    {
                        pr.MinLinearLimit = float.MinValue; pr.MaxLinearLimit = c.Limits[i].Max; pr.MinLinearLimit = c.Limits[i].Min;
                        c.HeldNow[i] = false;
                    }
                    continue;
                }
                if (!pc.TryGet<Keen.VRage.Physics.Constraints.Data.IHingeConstraint>(out var h)) continue;
                if (h.MotorEnabled) h.MotorEnabled = false;
                if (lockIt && !c.HeldNow[i])
                {
                    float ang = h.CurrentAngle;
                    h.MaxAngularLimit = float.MaxValue; h.MinAngularLimit = ang; h.MaxAngularLimit = ang;
                    c.HeldNow[i] = true;
                }
                else if (!lockIt && c.HeldNow[i])
                {
                    h.MinAngularLimit = float.MinValue; h.MaxAngularLimit = c.Limits[i].Max; h.MinAngularLimit = c.Limits[i].Min;
                    c.HeldNow[i] = false;
                }
            }
            catch (Exception e) { if (!_gkErrLogged) { _gkErrLogged = true; ModLog.Error("rig editor (GK): a joint's hold", e); } }
        }
        if (settling) c.FlightSettle--;
        c.BodyHeldNow = bodyHeld;
    }

    /// <summary>Is a held part pinned in the world, rather than riding on its joint? The torso held; a part every joint up
    /// to the torso of which is held (the torso held too), or whose way up meets a frozen part; every held part while Swim
    /// places them. (While a clip plays too: a clip pinned every held part where its picture had it, a held part on a free
    /// one with it, and the two pulled against each other on their joint.)</summary>
    static bool GkAnchored(GkCopy c, int i)
    {
        if (c.Swim) return true;
        for (int guard = 0; guard < 64; guard++)
        {
            if (i <= 0) return true;
            int par = i < c.EditorParts.Length ? c.EditorParts[i].Parent : -1;
            if (par < 0 || par >= c.Grids.Length || par == i) return true;
            if (GkFrozen(c, par)) return true;
            if (!GkIsHeld(c, par) || (c.Flying != null && c.Flying.Contains(par))) return false;   // (it hangs from a free part, or one that flies: it goes with it)
            i = par;
        }
        return true;
    }

    /// <summary>The parts the player moves now (null: none): a clip playing moves all of it; else what is dragged, a held
    /// group in flight, and the parts of a drag let go whose riders aren't at rest yet (CarryKeep), with everything joined
    /// to them that goes with them: free parts, and held parts that hang from a free one (they ride). A held part every
    /// joint up to the torso of which is held (the torso held) stays where it is, and nothing past it is carried; a frozen
    /// part neither. Held parts hanging from free parts ride along only when they are in it (review: carried for any drag,
    /// a held crane head fell again while a leg was dragged).</summary>
    static bool[] GkCarrySet(GkCopy c)
    {
        int n = c.Grids?.Length ?? 0;
        if (n == 0) return null;
        var set = new bool[n];
        if (c.PlayPose != null) { for (int i = 0; i < n; i++) set[i] = true; return set; }
        var queue = new Queue<int>();
        void Seed(int i) { if (i >= 0 && i < n && !set[i]) { set[i] = true; queue.Enqueue(i); } }
        Seed(c.DragPart);
        if (c.Flying != null) foreach (int i in c.Flying) Seed(i);
        if (c.CarryRelease >= 0 && c.CarryKeep != null) for (int i = 0; i < n && i < c.CarryKeep.Length; i++) if (c.CarryKeep[i]) Seed(i);
        if (queue.Count == 0) return null;
        while (queue.Count > 0)
        {
            int a = queue.Dequeue();
            for (int f = 0; f < n && f < c.EditorParts.Length; f++)
            {
                if (set[f]) continue;
                bool joined = c.EditorParts[f].Parent == a || (a < c.EditorParts.Length && c.EditorParts[a].Parent == f);
                if (!joined || GkFrozen(c, f)) continue;
                if (GkIsHeld(c, f) && GkAnchored(c, f) && !(c.Flying != null && c.Flying.Contains(f))) continue;   // (held where it is: it stays)
                set[f] = true; queue.Enqueue(f);
            }
        }
        return set;
    }

    /// <summary>Each tick: after a drag is let go, the held parts that rode along (on the physics, on free parts) ride on until
    /// they have been still a third of a second (or 10 s have gone), as a thrown held group does (GkFlightRest); then they hold
    /// where they are.</summary>
    static void GkCarryRest(GkCopy c, double now)
    {
        if (c.CarryRelease < 0) return;
        if (c.DragPart >= 0) { c.CarryStill = 0; return; }
        bool any = false, still = true;
        for (int i = 1; i < c.Grids.Length; i++)
        {
            var g = c.Grids[i];
            if (g == null || !Live(g) || !g.Data.Has<IsSimulated>() || !GkIsHeld(c, i) || GkFixed(c, i) || GkFrozen(c, i)) continue;
            if (c.Flying != null && c.Flying.Contains(i)) continue;
            if (c.CarryKeep == null || i >= c.CarryKeep.Length || !c.CarryKeep[i]) continue;   // (only what that drag moved)
            any = true;
            if (g.Data.TryGet<RigidBodyData>(out var rb) && (rb.LinearVelocity.LengthSquared() > 0.15f * 0.15f || rb.AngularVelocity.LengthSquared() > 0.2f * 0.2f)) { still = false; break; }
        }
        c.CarryStill = any && still ? c.CarryStill + 1 : any ? 0 : 20;
        if (c.CarryStill >= 20 || now - c.CarryRelease > 10.0) { c.CarryRelease = -1; c.CarryStill = 0; c.CarryKeep = null; }
    }

    static void GkLockWait(GkCopy c, int i, int ticks)
    {
        if (c.LockWait == null || c.LockWait.Length != c.Grids.Length) c.LockWait = new int[c.Grids.Length];
        if (i >= 0 && i < c.LockWait.Length) c.LockWait[i] = Math.Max(c.LockWait[i], ticks);
    }

    static bool GkWaiting(GkCopy c, int i) => c.LockWait != null && i >= 0 && i < c.LockWait.Length && c.LockWait[i] > 0;

    /// <summary>Can the holds lock part i's joint (a hinge's, a rotor's or a piston's constraint, found)? Read for every
    /// part, again every two seconds.</summary>
    static bool GkLockable(GkCopy c, int i)
    {
        if (c.Lockable == null || c.Lockable.Length != c.Grids.Length || (c.Tick % 120 == 1 && c.LockableAt != c.Tick))
        {
            c.LockableAt = c.Tick;
            var l = new bool[c.Grids.Length];
            for (int k = 1; k < l.Length; k++)
            {
                try
                {
                    var pc = c.Joints[k] == null ? null : ConstraintOf(c.Joints[k]);
                    l[k] = pc != null && (pc.TryGet<Keen.VRage.Physics.Constraints.Data.IHingeConstraint>(out _) || pc.TryGet<Keen.VRage.Physics.Constraints.Data.IPrismaticConstraint>(out _));
                }
                catch { l[k] = false; }
            }
            c.Lockable = l;
        }
        return i > 0 && i < c.Lockable.Length && c.Lockable[i];
    }

    /// <summary>A joint locked by a hold or a flight given its own limits back at once (as GkHolds does when it lets go).</summary>
    static void GkUnlockJoint(GkCopy c, int i)
    {
        if (i <= 0 || i >= c.Grids.Length || c.Joints[i] == null || !c.HeldNow[i]) return;
        try
        {
            var pc = ConstraintOf(c.Joints[i]);
            if (pc == null) return;
            if (pc.TryGet<Keen.VRage.Physics.Constraints.Data.IPrismaticConstraint>(out var pr))
            { pr.MinLinearLimit = float.MinValue; pr.MaxLinearLimit = c.Limits[i].Max; pr.MinLinearLimit = c.Limits[i].Min; c.HeldNow[i] = false; return; }
            if (pc.TryGet<Keen.VRage.Physics.Constraints.Data.IHingeConstraint>(out var h))
            { h.MinAngularLimit = float.MinValue; h.MaxAngularLimit = c.Limits[i].Max; h.MinAngularLimit = c.Limits[i].Min; c.HeldNow[i] = false; }
        }
        catch (Exception e) { if (!_gkErrLogged) { _gkErrLogged = true; ModLog.Error("rig editor (GK): letting a joint go", e); } }
    }

    /// <summary>Is a grid one of GK's (its real copy on the editor's stage, or its floor)? The mod's other parts leave those
    /// alone (simulation thread).</summary>
    internal static bool IsEditorGrid(Entity grid) => grid != null && GkGrids.Contains(grid);

    /// <summary>
    /// The copy switched on once it stands posed: its grids on, so its lights, screens and the rest work as they do in the
    /// game. Its thrusters, gyroscopes, landing gears and connectors are switched off first: they would fly it, turn it, or
    /// lock it to the floor by themselves, against GK's own gravity, drags and throws (the Dampener stands in for its
    /// dampeners: GridNpcGkAir.cs). The floor stays off.
    /// </summary>
    static void GkPowerOn(GkCopy c)
    {
        c.PoweredOn = true;
        int kept = 0, grids = 0;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        foreach (var g in c.Spawned ?? Array.Empty<Entity>())
        {
            if (g == null || !Live(g) || g == c.Floor) continue;
            try
            {
                foreach (var blk in BlocksOf(g))
                {
                    if (!Live(blk)) continue;
                    bool keepOff = Find<Keen.Game2.Simulation.WorldObjects.CubeBlocks.Movement.ThrusterComponent>(blk) != null
                                || Find<Keen.Game2.Simulation.WorldObjects.CubeBlocks.Movement.GyroscopeComponent>(blk) != null
                                || Find<MagneticBlockComponent>(blk) != null || Find<ConnectorComponent>(blk) != null;
                    if (!keepOff) continue;
                    var pb = Find<PowerableBlockComponent>(blk);
                    if (pb != null && pb.Enabled) { pb.Enabled = false; kept++; }
                }
                // (the game's own power switch: it has every block work out again whether it works. The flag alone left
                // them as they were: switched off while it was posed, its batteries stayed off and nothing had power)
                var cg = g.TryGet<CubeGridComponent>();
                if (cg != null && !cg.GridIsTurnedOn) { cg.SetGridPower(true); grids++; }
            }
            catch (Exception e) { if (!_gkErrLogged) { _gkErrLogged = true; ModLog.Error("rig editor (GK): switching its copy on", e); } }
        }
        c.PoweredTick = c.Tick;
        ModLog.Write($"rig editor (GK): '{c.Name}''s copy is switched on ({grids} grid(s), {clock.ElapsedMilliseconds} ms): its lights and blocks work as in the game; {kept} thruster(s), gyroscope(s), landing gear(s) and connector(s) stay off (they would fly it, turn it or lock it to the floor by themselves)");
    }

    /// <summary>Two seconds after it was switched on: how many of its powered blocks work (once, to the log).</summary>
    static void GkPowerCheck(GkCopy c)
    {
        int powered = 0, supplied = 0, working = 0, off = 0;
        try
        {
            foreach (var g in c.Spawned ?? Array.Empty<Entity>())
            {
                if (g == null || !Live(g) || g == c.Floor) continue;
                foreach (var blk in BlocksOf(g))
                {
                    var pb = Live(blk) ? Find<PowerableBlockComponent>(blk) : null;
                    if (pb == null) continue;
                    powered++;
                    if (!pb.Enabled) { off++; continue; }
                    if (pb.Supplied) supplied++;
                    if (pb.Working) working++;
                }
            }
        }
        catch (Exception e) { if (!_gkErrLogged) { _gkErrLogged = true; ModLog.Error("rig editor (GK): counting its copy's working blocks", e); } return; }
        ModLog.Write($"rig editor (GK): '{c.Name}''s copy 2 s after it was switched on: {working} of {powered - off} switched-on powered block(s) work, {supplied} have power ({off} switched off by their own switch or as kept off)");
    }

    /// <summary>The drag: the point taken hold of is given the speed that brings it to the mouse (the rest follows on its
    /// joints); a torso held off the physics is moved there itself.</summary>
    static void GkDrag(GkCopy c)
    {
        if (c.DragPart < 0 || c.FlightSettle > 0) return;   // (a held group just let off its pins: locked first, GkHolds)
        if (c.PlayDrag) { if (c.PlayPose != null) GkPlayDrag(c); return; }
        var g = c.DragPart < c.Grids.Length ? c.Grids[c.DragPart] : null;
        if (g == null || !Live(g) || GkFrozen(c, c.DragPart)) { c.DragPart = -1; return; }
        float fastest = Math.Clamp(c.DragMax, 0.01f, 40f);   // (the editor's drag speed: slow drags, slow throws)
        var wt = g.Data.GetWorldTransform();
        var at = wt.Position + (Vector3D)Vector3.Transform(c.DragLocal, wt.Orientation);
        var target = (new RelativeTransform(c.DragTarget, Quaternion.Identity) * c.Stage).Position;
        var to = (Vector3)(target - at);
        float ks = c.DragStrength;   // (the editor's Drag strength: 1 as before)
        if (!g.Data.Has<IsSimulated>())
        {
            var step = to * MathF.Min(1f, 0.25f * ks);
            float most = MathF.Min(0.5f * ks, fastest / 60f);
            if (step.Length() > most) step = Vector3.Normalize(step) * most;
            // (what hangs from it on the physics is moved by its joints, which carry half a metre a second more each step: the
            // speed it is moved at changes no faster, so they follow, never pulled off. Swim: nothing of it is on the physics)
            if (!c.Swim) step = GkKinStep(c, step, to);
            // (what is held with it goes with it, as one: the held parts joined to it through held parts. Holds on any
            // part: a held part dragged moves where it is put, as the held torso does. Swim: it alone; the rest trail after
            // it on their joints, GridNpcGkSwim.cs)
            var group = c.Swim ? new List<int> { c.DragPart } : GkHeldGroup(c, c.DragPart);
            // (never into the floor: down only as far as their lowest part is over it)
            var up = Vector3.Transform(Vector3.Up, c.Stage.Orientation);
            float down = -Vector3.Dot(step, up);
            if (down > 0f && GkFloorOn(c))
            {
                float room = MathF.Max(0f, GkLowOf(c, group) - c.FloorY - 0.03f);
                if (down > room) step += up * (down - room);
            }
            foreach (int k in group)
            {
                var gk = c.Grids[k];
                if (gk == null || !Live(gk)) continue;
                var wk = gk.Data.GetWorldTransform();
                var moved = new WorldTransform(wk.Position + (Vector3D)step, wk.Orientation);
                GkKinTo(c, k, in moved);
            }
            // (R + the mouse: the group turns about the point it is held by, GkTurn; lifted if a corner would go under the floor)
            if (GkTurnStep(c, out var kAxis, out float kAngle, out var rot, out var rotS))
            {
                // (its turn's speed grows no faster than what hangs from it can follow; the rest of the turn on the next ticks)
                if (!c.Swim)
                {
                    float used = GkKinTurn(c, kAxis, kAngle);
                    if (used < kAngle)
                    {
                        var axisS = Vector3.Normalize(Vector3.Transform(kAxis, Quaternion.Inverse(c.Stage.Orientation)));
                        rot = Matrix.CreateFromAxisAngle(kAxis, used); rotS = Matrix.CreateFromAxisAngle(axisS, used);
                    }
                }
                var pivot = at + (Vector3D)step;
                var lift = Vector3.Zero;
                if (GkFloorOn(c))
                {
                    var pivotS = Vector3.Transform((Vector3)(pivot - c.Stage.Position), Quaternion.Inverse(c.Stage.Orientation));
                    float low = GkLowTurned(c, group, pivotS, rotS);
                    low -= c.FloorY;
                    if (low < 0.03f) lift = up * (0.03f - low);
                }
                foreach (int k in group)
                {
                    var gk = c.Grids[k];
                    if (gk == null || !Live(gk)) continue;
                    var wk = gk.Data.GetWorldTransform();
                    var rel = Vector3.Transform((Vector3)(wk.Position - pivot), rot);
                    var ori = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(Matrix.CreateFromQuaternion(wk.Orientation) * rot));
                    var turned = new WorldTransform(pivot + (Vector3D)(rel + lift), ori);
                    GkKinTo(c, k, in turned);
                }
            }
            else c.KinSpin = 0f;   // (no turn this tick: the next begins from rest)
            if (c.LeadPart == c.DragPart) c.LeadVel += (step * 60f - c.LeadVel) * 0.35f;   // (how fast it leads: let go, it keeps that)
            return;
        }
        if (!g.Data.TryGet<RigidBodyData>(out var rb)) return;
        // (hung from something held still: pulled only the ways its joints let the point held go, so none of the pull is
        // spent against them.)
        var ways = GkFreeWays(c, c.DragPart, at);
        if (ways != null) to = GkOnto(ways, to);
        // (toward the mouse as fast as it can still stop there at the drag's own pace (its speed changes by GkKick x
        // strength a tick), and never more than three quarters of the way there in one tick: it never runs past and back.)
        float dist = to.Length();
        float brake = MathF.Sqrt(2f * GkKick * ks * 60f * dist);
        float speed = MathF.Min(MathF.Min(fastest, 8f * ks * dist), MathF.Min(45f * dist, brake));
        var want = dist > 1e-6f ? to / dist * speed : Vector3.Zero;
        var com = wt.Position;
        if (g.Data.TryGet<RigidBodyMassProperties>(out var mp)) com += (Vector3D)Vector3.Transform(mp.CenterOfMass, wt.Orientation);
        var arm = (Vector3)(at - com);
        var have = rb.LinearVelocity + Vector3.Cross(rb.AngularVelocity, arm);
        // (R + the mouse: it spins to make the turn owed, GkTurn; else its spin dies down)
        Vector3 spin;
        if (GkTurnStep(c, out var spinAxis, out float spinAngle, out _, out _))
        {
            spin = spinAxis * (spinAngle * 60f);
            if (spin.Length() > 6f) spin = Vector3.Normalize(spin) * 6f;
        }
        else spin = rb.AngularVelocity * 0.97f;
        // the change this tick at the point held, and to its spin, given to it and to everything locked to it alike (a held
        // group flying, held parts riding on it, docked parts), so no joint between them is pulled on; what hangs from them
        // by a free joint follows on it, the change kept to what a joint carries in a step (a 2846-block mech, its body
        // hauled through a locked hinge by the one part dragged, was torn apart; a ship dragged by its hull threw its crane
        // and drills about. GkDragGive, GridNpcGkCalm.cs)
        bool flying = c.Flying != null && c.Flying.Count > 1 && c.Flying.Contains(c.DragPart);
        var dv = (want - have) * MathF.Min(1f, 0.6f * ks);
        if (ways != null) dv = GkOnto(ways, dv);
        GkDragGive(c, at, dv, (spin - rb.AngularVelocity) * (flying ? 0.6f : 1f));
    }

    static bool _gkWaysLogged;

    /// <summary>
    /// The ways the point held (world) can go when what its part hangs from is held still: up its joints to the first part
    /// off the physics (held where it is, or frozen), one way for each joint on the way that is free (a hinge's or rotor's
    /// turn about its axis, a piston's slide along it), made square to each other. Null: it can go any way (nothing above it
    /// holds still), or a joint on the way wasn't read off its blocks.
    /// </summary>
    static List<Vector3> GkFreeWays(GkCopy c, int part, Vector3D at)
    {
        if (c.Geo == null || c.EditorParts == null || part <= 0 || part >= c.Grids.Length) return null;
        int i = part;
        // (a held group flying as one: from its top part, its own joints locked)
        if (c.Flying != null && c.Flying.Contains(i))
            for (int guard = 0; guard < 64 && i > 0 && i < c.EditorParts.Length && c.Flying.Contains(c.EditorParts[i].Parent); guard++) i = c.EditorParts[i].Parent;
        var cols = new List<Vector3>();
        var rot = c.Stage.Orientation;
        for (int guard = 0; guard < 64; guard++)
        {
            if (i <= 0 || i >= c.Grids.Length || i >= c.EditorParts.Length) return null;   // (up to the torso, on the physics: free)
            int par = c.EditorParts[i].Parent;
            if (par < 0 || par >= c.Grids.Length || c.Grids[par] == null || !Live(c.Grids[par])) return null;
            bool locked = GkFixed(c, i) || (c.HeldNow != null && i < c.HeldNow.Length && c.HeldNow[i]);
            if (!locked)
            {
                var gj = i < c.Geo.Length ? c.Geo[i] : null;
                if (gj == null) return null;
                var above = GkPoseOf(c, c.Grids[par]);
                var axisW = Vector3.Transform(Vector3.Normalize(Vector3.TransformNormal(gj.Axis, above)), rot);
                if (gj.Piston) cols.Add(axisW);
                else
                {
                    var pivW = c.Stage.Position + (Vector3D)Vector3.Transform(Vector3.Transform(gj.At, above), rot);
                    cols.Add(Vector3.Cross(axisW, (Vector3)(at - pivW)));
                }
            }
            var gp = c.Grids[par];
            if (!gp.Data.Has<IsSimulated>() || GkFrozen(c, par)) break;   // (held still: the chain ends here)
            if (c.Flying != null && c.Flying.Contains(par)) return null;
            i = par;
        }
        // square to each other (Gram-Schmidt), the ways too short to count left out
        var ways = new List<Vector3>();
        foreach (var v0 in cols)
        {
            var v = v0;
            foreach (var u in ways) v -= u * Vector3.Dot(v, u);
            float l = v.Length();
            if (l > 1e-3f && float.IsFinite(l)) ways.Add(v / l);
            if (ways.Count == 3) return null;   // (three ways or more: it can go any way)
        }
        if (ways.Count == 0) return null;   // (nothing lets it move: as before)
        if (!_gkWaysLogged) { _gkWaysLogged = true; ModLog.Write($"rig editor (GK): a part of '{c.Name}' dragged where what it hangs from is held still: pulled only the ways its joints let it go ({ways.Count} way(s) here)"); }
        return ways;
    }

    /// <summary>A move kept to the ways given (square to each other).</summary>
    static Vector3 GkOnto(List<Vector3> ways, Vector3 v)
    {
        var r = Vector3.Zero;
        foreach (var u in ways) r += u * Vector3.Dot(v, u);
        return r;
    }

    /// <summary>
    /// While a part is dragged, no part of the copy moves faster than that part's drag speed: a slow drag is slow motion
    /// for all of it, its free limbs swinging and falling no faster than what is held. Let go, the game's own speeds again.
    /// </summary>
    static void GkDragPace(GkCopy c)
    {
        if (c.DragPart < 0 || c.Grids == null) return;
        float fastest = Math.Clamp(c.DragMax, 0.01f, 40f);
        if (fastest >= 39.9f) return;   // (no limit)
        // (each set of parts joined by their joints slowed all alike, none of its parts nor their corners faster than that,
        // no joint of it pulled on. Slowed part by part: a part slowed apart from what it hung from was pulled back by its
        // joint every tick)
        foreach (var s in GkAssemblies(c))
        {
            if (s.Mixed) { GkCapEach(c, s, fastest, -1f); continue; }   // (hung from parts moving apart: each part by itself, as before)
            float k = GkSetFit(c, s, fastest);
            if (k < 1f) GkSetScale(c, s, k, k, s.Anchored ? Vector3.Zero : GkSetV(c, s));
        }
    }

    /// <summary>A part alone (nothing joined to it on the physics): its speed and spin slowed at their own rates, as always.</summary>
    static void GkDampOne(GkCopy c, int i, float keepL, float keepA)
    {
        var g = c.Grids[i];
        if (!g.Data.TryGet<RigidBodyData>(out var rb)) return;
        rb.LinearVelocity *= keepL; rb.AngularVelocity *= keepA;
        g.Data.Set(rb);
    }

    /// <summary>Its lowest point over the editor's ground, as it lies now.</summary>
    static float GkLow(GkCopy c)
    {
        float low = float.MaxValue;
        var pose = c.Pose ?? c.Start;
        for (int i = 0; i < c.EditorParts.Length && i < pose.Length; i++)
        {
            var (bc, bh) = BoundOf(PartBoxes(c.EditorParts[i]));
            for (int k = 0; k < 8; k++)
                low = MathF.Min(low, Vector3.Transform(bc + new Vector3((k & 1) == 0 ? -bh.X : bh.X, (k & 2) == 0 ? -bh.Y : bh.Y, (k & 4) == 0 ? -bh.Z : bh.Z), pose[i]).Y);
        }
        return low;
    }

    /// <summary>The floor never moves: off the physics (nothing shoves it, whatever lands on it), where it was made.</summary>
    static void GkFloorKeep(GkCopy c)
    {
        var f = c.Floor;
        if (f == null || !Live(f)) return;
        try
        {
            if (f.Data.Has<IsSimulated>()) f.Data.TryRemove<IsSimulated>();
            if (f.Data.TryGet<RigidBodyData>(out var rb) && (rb.LinearVelocity != Vector3.Zero || rb.AngularVelocity != Vector3.Zero))
            { rb.LinearVelocity = Vector3.Zero; rb.AngularVelocity = Vector3.Zero; f.Data.Set(rb); }
            var wt = f.Data.GetWorldTransform(); var home = GkFloorWhere(c);
            if ((wt.Position - home.Position).LengthSquared() > 1e-6 || MathF.Abs(Quaternion.Dot(wt.Orientation, home.Orientation)) < 0.999999f)
            {
                f.Data.SetWorldTransform(in home);
                if (!_gkFloorLogged) { _gkFloorLogged = true; ModLog.Write($"rig editor (GK): the floor had been moved {(wt.Position - home.Position).Length():0.00} m: put back (it is kept where it was made from here)"); }
            }
        }
        catch (Exception e) { if (!_gkErrLogged) { _gkErrLogged = true; ModLog.Error("rig editor (GK): keeping its floor still", e); } }
    }

    /// <summary>A grid of the copy (or its floor) takes no impact damage, from grids either, nor gives any.</summary>
    static void GkSafe(Entity g)
    {
        try
        {
            if (!Live(g)) return;
            var defs = Singleton<DefinitionManager>.Instance;
            var cfg = defs.GetConfiguration<Keen.Game2.Simulation.WorldObjects.CubeGrids.Damage.WheelSafeSpeedConfiguration>();
            if (cfg == null) return;
            var toL = cfg.LayersCarIsInvulnerableTo.Filter; var fromL = cfg.LayersInvulnerableToCar.Filter;
            var lc = defs.GetConfiguration<EntityLayerConfiguration>();
            if (lc != null && GkSafeLayers() is { Length: > 0 } gl)   // (the grids' layers, the floor's (Default) and the docked parts' (Ragdolls))
            {
                toL = Keen.VRage.Core.Game.GameSystems.Queries.EntityLayerFilter.GetWithIncludedLayers(toL, lc, gl);
                fromL = Keen.VRage.Core.Game.GameSystems.Queries.EntityLayerFilter.GetWithIncludedLayers(fromL, lc, gl);
            }
            g.Data.Set(new Keen.VRage.Physics.BreakHandler.AsymmetricDestructionData { SafeVelocity = 100000f, LayersEntityInvulnerableTo = toL, LayersInvulnerableFromEntity = fromL });
        }
        catch (Exception e) { if (!_gkErrLogged) { _gkErrLogged = true; ModLog.Error("rig editor (GK): keeping its copy from breaking", e); } }
    }

    /// <summary>The floor: a static grid of the game's heavy armor cubes, its top where the editor's ground is, wide
    /// enough to be thrown about on (five times its height, and its own footprint and a half: 40 to 160 m, at most 64 x 64
    /// cubes, built in one tick).</summary>
    static Entity GkFloor(Session server, GkCopy c)
    {
        var defs = Singleton<DefinitionManager>.Instance;
        if (!defs.TryGetDefinition<PrefabDefinition>(GkFloorBlock, out var prefab)) { ModLog.Write("rig editor (GK): the game's heavy armor cube wasn't found: no floor"); return null; }
        var box = prefab.Get().Definition<CubeBlockComponent, CubeBlockDefinition>().BoundingBox;
        var size = box.GetSizeIncludingMax();
        if (size.X < 1 || size.Z < 1) return null;
        // (its footprint: a ship 100 m across stood over a 70 m floor)
        float foot = 0f;
        try
        {
            for (int i = 0; i < c.EditorParts.Length && c.Start != null && i < c.Start.Length; i++)
            {
                var (bc, bh) = BoundOf(PartBoxes(c.EditorParts[i]));
                for (int q = 0; q < 8; q++)
                {
                    var w = Vector3.Transform(bc + new Vector3((q & 1) == 0 ? -bh.X : bh.X, (q & 2) == 0 ? -bh.Y : bh.Y, (q & 4) == 0 ? -bh.Z : bh.Z), c.Start[i]);
                    foot = MathF.Max(foot, MathF.Max(MathF.Abs(w.X), MathF.Abs(w.Z)));
                }
            }
        }
        catch { }
        float side = Math.Clamp(MathF.Max(c.Height * 5f, foot * 3f + 10f), 40f, 160f);
        int k = Math.Clamp((int)MathF.Ceiling(side / (size.X * 0.25f)), 4, 64), half = k / 2;
        var floorClock = System.Diagnostics.Stopwatch.StartNew();
        var gb = new GridBuilder(server);
        gb.SetMotionType(BodyArgs.Motion.Static);
        gb.SetDampeners(false);
        gb.SetName(new Keen.VRage.Library.Localization.LocalizableText("Rig editor floor" + GkSuffix));
        try { var owner = server.TryGet<IPlayerIdentityProvider>()?.GetPlayerIdentityIds().FirstOrDefault() ?? default; gb.SetOwner(owner); } catch { }
        for (int x = -half; x < k - half; x++)
            for (int z = -half; z < k - half; z++)
                gb.AddBlock(new Vector3I(x * size.X, 0, z * size.Z), IntegerOrientation.Identity, prefab);
        // (its top at the editor's ground, its middle under the editor's middle)
        float top = 0.25f * (box.Max.Y + 0.5f);
        float cx = 0.25f * ((-half * size.X + box.Min.X) + ((k - half - 1) * size.X + box.Max.X)) * 0.5f;
        float cz = 0.25f * ((-half * size.Z + box.Min.Z) + ((k - half - 1) * size.Z + box.Max.Z)) * 0.5f;
        gb.SetTransform(new RelativeTransform(new Vector3(-cx, -top + c.FloorY, -cz), Quaternion.Identity) * c.Stage);
        GkLattice(c, box.Min, size.X, cx, top - c.FloorY, cz, half, k);   // (its lattice: where blocks go on it, GridNpcGkBlocks.cs)
        var floor = gb.BuildOne();
        if (floor == null) return null;
        ModLog.Write($"rig editor (GK): its floor is {k * size.X * 0.25f:0} m square ({k * k} heavy armor cubes, built in {floorClock.ElapsedMilliseconds} ms; the copy reaches {foot:0} m out from the stage's middle)");
        GkGrids.Add(floor);
        c.FloorAt = floor.Data.GetWorldTransform(); _gkFloorLogged = false;
        floor.Data.TryRemove<IsSimulated>();
        Pin(server, new[] { floor });
        GkFloorLayer(server, floor);   // (met by the copy's grids and its docked parts alike)
        GkSafe(floor);
        try { var cg = floor.TryGet<CubeGridComponent>(); if (cg != null && cg.GridIsTurnedOn) cg.SetGridPower(false); } catch { }
        return floor;
    }

    /// <summary>A world loaded with a real copy or a floor left in it (saved while GK was on): removed.</summary>
    static void GkRemoveLeftovers(Session server, List<Entity> grids)
    {
        try
        {
            var mains = grids.Where(g => !GkGrids.Contains(g) && Live(g) && (g.TryGet<CubeGridComponent>()?.DisplayName.ToString() ?? "").EndsWith(GkSuffix, StringComparison.Ordinal)).ToList();
            if (mains.Count == 0) return;
            var gone = new HashSet<Entity>();
            foreach (var main in mains)
            {
                if (gone.Contains(main)) continue;
                List<Entity> order;
                try { order = Analyze(server, main, "GK copy", out _, quiet: true, raw: true).order; } catch { order = new List<Entity> { main }; }
                foreach (var g in order) if (!BodyGrids.Contains(g)) gone.Add(g);
            }
            long due = _frame + 30;
            foreach (var g in gone) { Dying.Add((g, due)); due += 4; }
            ModLog.Write($"rig editor (GK): {mains.Count} real copy/copies or floor(s) saved with this world removed ({gone.Count} grid(s))");
        }
        catch (Exception e) { ModLog.Error("rig editor (GK): removing copies saved with the world", e); }
    }
}
