using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Keen.Game2.Client.WorldObjects.CubeBlocks.Render;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Weapons;
using Keen.Game2.Simulation.WorldObjects.Weapons;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Armors;
using Keen.VRage.Game.Armor.Data;
using Keen.VRage.Game.Client.Armor.Components;
using Keen.VRage.Game.Client.Armor.Data;
using Keen.VRage.Game.Client.Armor.Systems;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Models;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Pilotable;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.ObjectBuilders;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Serialization;
using Keen.Game2.Simulation.Utils;
using Keen.VRage.Physics.Data;
using Keen.VRage.Render.Contracts;
using GridRobotics.Core;
using GridRobotics.Sheets;

namespace GridRobotics.Game;

/// <summary>
/// NPCs whose body is a grid the player built. Name a grid "NPC: &lt;name&gt;" in the game's terminal: the mod records it
/// and every subgrid joined to it by hinges and rotors as a design (%APPDATA%\SpaceEngineers2\GridRobotics\npcs\&lt;name&gt;.json), removes
/// it from the world and stands one up in front of you. From then on NPC Spawners bring them (humanoids.gridbot).
///
/// Each one is the game's own NPC (the puppet: the renegade soldier's AI, rifle and health with an invisible body,
/// sdkmod/GridRobotics/Assets/Puppet) with the design's blocks drawn on it by the game's own block renderer. Each subgrid is a
/// limb that turns about its own hinge or rotor axis as the NPC walks: its name says what it is (Head, Left/Right +
/// Arm/Leg/Hand/Foot, in any wording); an unnamed subgrid continues the limb it hangs from (the next segment: forearm,
/// shin). Up and forward come from a cockpit or seat on it, or else from the main grid.
/// </summary>
public static partial class GridNpc
{
    public const string Prefix = "NPC:";
    public const string HumanoidId = "gridbot";

    // ================= designs (saved as JSON) =================
    public sealed class BlockRec
    {
        public Guid Cube, Model; public float[] P, Q; public float[] Hsv; public int[] Min, Max;
        // a cockpit or seat (the pilot's view looks along its front: HeadToFront)
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] public bool Seat;
        // a gun, a tool, a landing gear or magnetic plate: what an arm carries (a chain with one is an arm by its shape;
        // one with only a gun on top is a weapon mount, not a head: AutoRoles)
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] public bool Gear;
    }
    /// <summary>An armour block: armour has no model of its own; the game meshes a grid's armour blocks together.</summary>
    public sealed class ArmorRec { public Guid Def; public int[] Min, Max; public int Fwd, Up; public float[] Hsv; }
    public sealed class PartRec
    {
        public string Grid = "", Limb = "", Side = "";
        // what the player named its joint's block (the hinge or rotor it hangs on, in its grid's control panel): "Left
        // Knee", "Right Arm", "Waist": says what this part is, before its grid's name does (AssignRoles). "": not named
        public string Joint = "";
        // its joint slides (a piston, or any mechanical block that isn't a hinge or rotor: a mod's own too): its value in
        // the animations is how far out it is from how it was built (m), along its joint's axis
        public bool Slides;
        [System.Text.Json.Serialization.JsonIgnore] public float SlideDir;   // +1 / -1: which way along its axis is out (0: not worked out yet)
        // no joint of its own: docked to the part it is on by a connector, locked on to it by a landing gear, or lying in
        // it (a ship's blueprint: a drilling rig in its hangar). It rides with that part as built and is never posed
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] public bool Fixed;
        // a piston's travel from how it was built (m), read from its block: how far in (at most 0) and out (at least 0)
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] public float? SlideMin, SlideMax;
        // the way this part goes as its piston extends, in the grid space of the part it hangs from: the game's own (its
        // piston's position is how far its top's pivot lies along its base's pivot's Z), read off the piston's blocks
        // (worked out from which side of the joint a part's blocks lie, a telescoping drill segment, its blocks reaching 25
        // m back over its base, slid the wrong way: 15 m past its travel on the real copy, which the physics threw apart)
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] public float[] SlideOut;
        [System.Text.Json.Serialization.JsonIgnore] public PartRec ParentRec;   // the part it hangs from (SlideDirs)
        public int Depth, Parent = -1;
        public float[] RestP, RestQ, Pivot, Axis;       // design space (feet at the origin, Y up, -Z forward)
        public List<BlockRec> Blocks = new();
        public List<ArmorRec> Armor = new();
        // a free arm (no weapon): turned at the shoulder to hang down beside the body; its elbow bends about BendAxis
        [System.Text.Json.Serialization.JsonIgnore] public float[] HangAxis, BendAxis;
        [System.Text.Json.Serialization.JsonIgnore] public float HangAngle;
        // a block named "front" on this part (a gyroscope, say): where it is and which way it faces, in the part's grid space
        [System.Text.Json.Serialization.JsonIgnore] public float[] FrontP, FrontDir;
        [System.Text.Json.Serialization.JsonIgnore] public bool FrontGyro;
        // its hinge's or rotor's own axis (design space), kept before StrideAxes makes Axis the walk's swing axis: on the
        // physics (in flight) a joint turns only about this one (PoseOnJoints)
        [System.Text.Json.Serialization.JsonIgnore] public float[] JointAxis;
        // its joint's two halves: the pivot of the half on this part's grid and of the half on its parent's, each in its own
        // grid's space (the game's GridSpaceUnitPivot: shut, the two meet). Full: a hinge or rotor (they meet exactly); else
        // (a piston) only across its axis
        [System.Text.Json.Serialization.JsonIgnore] public Matrix? PivotOwn, PivotParent;
        [System.Text.Json.Serialization.JsonIgnore] public bool PivotFull;
        [System.Text.Json.Serialization.JsonIgnore] public float? StandAngle;   // its joint's standing angle, kept on its hinge (StandAngles)
        // on a robotic Elbow Joint's turntable (its spin): a twist (a hip rotator, a wrist's roll), not a limb's bend. It
        // takes no place in its limb (Depth 0); the part on its hinge is the hip, knee, ankle, shoulder, elbow or wrist
        public bool Twist;
        // an arm's joint as its free swing takes it (ArmJoints): 1 the shoulder (the arm hangs and swings from it), 2 the
        // elbow (it bends), 0 neither; -1: not worked out yet. Not the part's place in its limb (Depth: that names it in
        // the animations, and stays as it was)
        [System.Text.Json.Serialization.JsonIgnore] public int ArmJoint = -1;
        // its leg's number on its side (1-4: "Left Leg2", else front to back; 0: not a leg's): CapLimbs, GridNpcLegs.cs
        [System.Text.Json.Serialization.JsonIgnore] public int LegNo;
        // its name in the animations (RigKeys): its role as a mech's, legs and all, whether the body is designated a mech
        // or a robot. Null (a design saved before): Role
        public string RigRole;
        // its joint's hinge or rotor block: is it on the part this one hangs from (else on this one); the block's own angle
        // as the body was read (the game's: its limits are in it). GridNpcRig.cs: LearnHingeConv, BodyLimits
        [System.Text.Json.Serialization.JsonIgnore] public bool? HingeOnParent;
        [System.Text.Json.Serialization.JsonIgnore] public float? HingeAngle;
        // its hinge's or rotor's own limits (the game's angle, rad; null: it turns right round) and what reads them against
        // the editor's angle: which part its block is on, its two halves' pivots in their grids' space (a matrix, row by
        // row). Kept with a design, so a blueprint's joints keep their range in the editor with Constraints on, as a live
        // body's do (JointRange)
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] public float? JointLo, JointHi;
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] public bool? JointOnParent;
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] public float[] JointPivotP, JointPivotO;
    }
    public sealed class Design
    {
        public string Name = ""; public float Height; public List<PartRec> Parts = new();
        [System.Text.Json.Serialization.JsonIgnore] public int ByTouch;   // parts joined with no joint at this read (docked, locked on, lying in it): Analyze
        /// <summary>
        /// A rebuilt bot's own: where each part it had before sat on the part it hangs from (by its place in the body, see
        /// PartKeys), its joint's pivot and axis there too: set back exactly so (a joint the slump bent or stretched as it
        /// lay powered down leaves no gap). Not saved.
        /// </summary>
        [System.Text.Json.Serialization.JsonIgnore] public Dictionary<string, (Matrix rel, Vector3? pivot, Vector3? axis)> Fix;
        /// <summary>The whole assembly written the way the game writes a blueprint (its grid and snapshot files, kept in
        /// memory and next to the design file): every body is read back from it like a blueprint paste, so each one
        /// gets fresh entities. Null: the NPC is drawn instead.</summary>
        [System.Text.Json.Serialization.JsonIgnore] public BundleStore Bundle;
        /// <summary>A powered-down body's own design, taken as it was stood up again: its new body stands exactly so (its
        /// parts' places aren't worked out a second time from where its grids lay). Not saved.</summary>
        [System.Text.Json.Serialization.JsonIgnore] public bool KeepPose;
        public int GameVersion, GameBuild;   // the game version the bundle was written with
        /// <summary>How far apart its joints' halves were as it was read (the widest gap, the most an axis was off, in
        /// radians), before they were shut (CloseJoints). Not saved.</summary>
        [System.Text.Json.Serialization.JsonIgnore] public float ShutGap, ShutTurn;
        /// <summary>A rebuilt bot's own: the animations of its own it had (GridNpcRig.cs: RigNameOf). 0: its design's. Not saved.</summary>
        [System.Text.Json.Serialization.JsonIgnore] public int RigTag;
        [System.Text.Json.Serialization.JsonIgnore] public int RigKept;   // (and the own ones it had turned off: Body.RigKept)
        /// <summary>A rebuilt bot's own: its program (GridNpcProgram.cs) and the tag it is kept under. Not saved.</summary>
        [System.Text.Json.Serialization.JsonIgnore] public int JobTag;
        [System.Text.Json.Serialization.JsonIgnore] public MechProgram Prog;
    }

    static readonly ConcurrentDictionary<string, Design> Designs = new(StringComparer.OrdinalIgnoreCase);
    static readonly JsonSerializerOptions Json = new() { IncludeFields = true, WriteIndented = true };
    static readonly Random Rng = new();
    static string Dir => Path.Combine(ModLog.DataDir, "npcs");

    public static int DesignCount => Designs.Count;

    /// <summary>The saved designs' names (an NPC Spawner can name one).</summary>
    internal static IEnumerable<string> DesignNames => Designs.Keys.ToList();

    /// <summary>Hostile body NPCs up (or about to be): the NPC Spawners keep them under a cap (any thread).</summary>
    internal static int HostileBodies => _hostileBodies;
    static volatile int _hostileBodies;

    /// <summary>Reads the saved designs (plugin start).</summary>
    public static void Load()
    {
        try
        {
            if (!Directory.Exists(Dir)) return;
            LoadPuppetBind();
            LoadRigs();   // (the player's own animations: GridNpcRig.cs)
            LoadPrograms();   // (the mechs' and robots' programs: GridNpcProgram.cs)
            foreach (var f in Directory.GetFiles(Dir, "*.json"))
            {
                if (Path.GetFileName(f).Equals("puppet_stance.json", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    var d = JsonSerializer.Deserialize<Design>(File.ReadAllText(f), Json);
                    if (d?.Parts?.Count > 0)
                    {
                        // stood as the puppet stands, however it was taken (a design saved slumped or limbs askew)
                        try
                        {
                            CapLimbs(d);
                            // (a robot's legs are walked on: one saved before has them riding along)
                            bool again = SquareToTorso(d, d.Name, quiet: true) || (RigOf(d.Name)?.Kind == "robot" && !d.Parts.Any(p => p.Limb == "leg"));
                            if (again) AssignRoles(d);
                            PuppetStance(d, d.Name, quiet: true, allJoints: true); HeadToFront(d, d.Name, quiet: true); PlaceOnFeet(d);
                        }
                        catch (Exception e) { ModLog.Error($"npc design {d.Name}: its standing pose", e); }
                        SlideDirs(d.Parts);   // (its pistons' way out, kept with it: SlideOut)
                        if (Designs.TryGetValue(d.Name, out var had) && had.Bundle != null) d.Bundle = had.Bundle;
                        else d.Bundle = BundleStore.LoadFrom(BundleDir(d.Name), d.GameVersion, d.GameBuild);
                        Designs[d.Name] = d;
                    }
                }
                catch (Exception e) { ModLog.Error("npc design " + f, e); }
            }
            ModLog.Write($"grid npcs: {Designs.Count} design(s): {string.Join(", ", Designs.Keys)}");
        }
        catch (Exception e) { ModLog.Error("npc designs", e); }
    }

    static string SafeName(string name) => string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
    static string BundleDir(string name) => Path.Combine(Dir, SafeName(name) + ".blueprint");

    static int Count(Design d) => d.Parts.Sum(p => p.Blocks.Count + p.Armor.Count);

    static void DeleteCaptured(Session server, List<Entity> order)
    {
        var spawner = server.TryGet<IEntitySpawner>();
        foreach (var g in order)
        {
            try { if (Alive(server, g)) spawner?.DeleteEntity(g); }
            catch (Exception e) { ModLog.Error("removing a captured grid", e); }
        }
    }

    static void Save(Design d)
    {
        Directory.CreateDirectory(Dir);
        var safe = string.Concat(d.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        File.WriteAllText(Path.Combine(Dir, safe + ".json"), JsonSerializer.Serialize(d, Json));
        Designs[d.Name] = d;
    }

    // ================= capture: simulation thread =================
    static long _tick;
    static int _gridsLogged = -1;
    static readonly HashSet<string> NamesSeen = new();   // simulation thread: grid names already logged
    static readonly ConcurrentQueue<string> Captured = new();   // design names, for the client to announce and show

    static Session _simServer;   // (the session the simulation ticks: read by code with none passed, WreckOff)

    internal static void ServerUpdate(Session server)
    {
        _simServer = server;
        _serverThread = Environment.CurrentManagedThreadId;   // (a save taken on this thread stands bodies as built: GridNpcSavePose.cs)
        TickPuppetsServer();   // every tick: where each puppet NPC is and how fast it walks
        _frame++;
        try { HoldSavedEarly(server); } catch (Exception e) { if (!_earlyErrLogged) { _earlyErrLogged = true; ModLog.Error("grid npcs: holding bodies saved with the world", e); } }   // (the first 20 s of a world: GridNpcRevive.cs)
        try { RelayTick(server); } catch (Exception e) { ModLog.Error("mecha relay", e); }   // (what Mecha Relays detecting give their grids: GridNpcRelay.cs)
        try { TickBodies(server); } catch (Exception e) { ModLog.Error("grid npc bodies", e); }
        try { TickMachines(server); } catch (Exception e) { ModLog.Error("machines", e); }   // (regular grids animated by hand: RigMachines.cs)
        try { TickAssemblies(server); } catch (Exception e) { ModLog.Error("grid npc reassembly", e); }
        try { TickReseats(server); } catch (Exception e) { ModLog.Error("grid npc: keeping its pilot seated", e); }
        if (++_tick % 30 != 0) return;
        try { CountBodiesPcu(); } catch (Exception e) { ModLog.Error("grid npcs: counting the bodies' PCU", e); }
        try
        {
            var grids = server.GetEntitiesOfType<CubeGridComponent>().ToList();
            if (_gridsLogged < 0) { _gridsLogged = grids.Count; ModLog.Write($"grid npcs: scanning {grids.Count} grid(s)"); }
            ++_scansThisWorld;
            // (from the first look: a body saved with the world is held still where it stands, so nothing of it falls before
            // the ground under it is there; then it is put back together there: GridNpcRevive.cs)
            if (_scansThisWorld == 1 || _scansThisWorld == 5) HoldSavedBodies(server, grids);
            if (_scansThisWorld == 10) { RemoveLeftovers(server, grids); ReleaseEarlyHeld(); GkRemoveLeftovers(server, grids); }   // 5 s in: the world's grids and NPCs are all there
            if (_scansThisWorld == 20 && _deferred.Count > 0) { RemoveLeftovers(server, grids, new HashSet<Entity>(_deferred)); _deferred.Clear(); _deferredGrids.Clear(); ReleaseEarlyHeld(); }   // (10 s in: the bodies a limb short at 5 s, looked at again)
            if (_scansThisWorld >= 10) ReviveSaved(server);
            if (_scansThisWorld >= 10 && _scansThisWorld % 20 == 10) RemoveStrayPuppets(server);   // (5 s in, then every 10 s)
            foreach (var grid in grids)
            {
                var cg = grid.TryGet<CubeGridComponent>();
                var raw = cg?.DisplayName.RawText ?? "";
                var name = cg?.DisplayName.ToString() ?? "";
                if (NamesSeen.Add(raw + "|" + name)) ModLog.Write($"grid npcs: grid '{name}' (raw '{raw}', {BlocksOf(grid).Count} blocks)");
                if (name.EndsWith(PoweredDownSuffix, StringComparison.Ordinal))
                {
                    if (Assembling.Contains(grid) || SeatHeld.Contains(grid) || GkGrids.Contains(grid)) continue;   // (switched back on and flying together: GridNpcAssembly.cs; its pilot's cockpit kept)
                    if (_deferredGrids.Contains(grid) || (Revivals.Count > 0 && Revivals.Any(r => r.Grids.Contains(grid)))) continue;   // (saved with the world: held until the ground under it is there, GridNpcRevive.cs)
                    // where it lies once it has slumped (its first seconds powered down, or after a warp): moved from there
                    // later, it stands up where it was moved to (WakeUp)
                    if (Sleepers.TryGetValue(grid, out var track) && ServerClock.Elapsed.TotalSeconds < track.TrackUntil && Live(grid)) track.MainAt = grid.Data.GetWorldTransform();
                    // a body powered down to build on: switched back on (and not just now), it is an NPC again
                    if (cg != null && !cg.GridIsTurnedOn) SwitchedOffSeen.Add(grid);   // (switched on again: its batteries come on with it)
                    if (cg != null && !cg.GridIsTurnedOn && Sleepers.TryGetValue(grid, out var held) && held.Pose != null) ReleaseHold(held);
                    if (cg != null && cg.GridIsTurnedOn && !BodyGrids.Contains(grid) && Live(grid) && _tick % 60 == 0)
                    {
                        Sleepers.TryGetValue(grid, out var sl);
                        if (sl == null || ServerClock.Elapsed.TotalSeconds - sl.Since > 2)
                        {
                            var (_, asm) = Analyze(server, grid, "powered down", out _, quiet: true);
                            // a piece of a body powered down this session that isn't its main grid (it carries the name
                            // too): its main grid wakes it, with its pose (such a piece woke it first, with none)
                            if (sl == null && asm.Any(x => x != grid && Sleepers.ContainsKey(x))) continue;
                            var bats = asm.SelectMany(BlocksOf).Where(IsBattery).ToList();
                            bool needs = sl?.NeedsBattery ?? bats.Count > 0;
                            // (a piece broken off it carries the name too: without the pose kept for it, only an assembly that
                            // still looks like a body, several grids and a cockpit or seat, stands up again)
                            bool body = sl != null || (asm.Count >= 3 && asm.SelectMany(BlocksOf).Any(k => Find<SeatComponent>(k) != null));
                            if (!body)
                            {
                                if (StrayLogged.Add(grid)) ModLog.Write($"grid npcs: '{name}' ({asm.Count} grid(s)) is only a piece of a powered-down body: it stays a grid");
                            }
                            else if (SwitchNoted(asm, bats, name) && (!needs || (bats.Count > 0 && BatteriesWork(bats))) && !Helpless(server, grid, name))
                            {
                                if (AssemblyTied(asm, $"a powered-down '{name}' switched back on")) continue;   // (woken at a later look: GridNpcTies.cs)
                                string plain = name[..^PoweredDownSuffix.Length].Trim();
                                int jobTag = JobTagOf(ref plain);   // (its own program, GridNpcProgram.cs)
                                int rigTag = RigTagOf(ref plain);   // (its own animations, GridNpcRig.cs)
                                WakeUp(server, grid, plain, sl, rigTag, jobTag);
                            }
                            else if (sl?.Pose != null) ReleaseHold(sl);   // held up to stand, but it can't be woken after all
                        }
                    }
                    continue;
                }
                if (!name.TrimStart().StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
                {
                    if (!raw.TrimStart().StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) continue;
                    name = raw;
                }
                var npcName = name.TrimStart()[Prefix.Length..].Trim();
                if (npcName.Length == 0) npcName = "Grid NPC";
                // never a body the mod spawned itself (it is a copy of a captured grid), one flying together (a paste
                // assembling), and one capture per name at a time
                if (BodyGrids.Contains(grid) || Assembling.Contains(grid) || GkGrids.Contains(grid)) continue;   // (nor the rig editor's real copy: GridNpcGk.cs)
                if (LastCapture.TryGetValue(npcName, out var at) && _frame - at < 300) continue;
                LastCapture[npcName] = _frame;
                // switched off (a grid of it powered down, or batteries none of which works): it stays a grid until it is
                // powered (not powered: looked at again each second, so it is taken up as soon as its power comes on)
                if (!PastePowered(server, grid, npcName, out var pasteAsm)) { LastCapture[npcName] = _frame - 240; continue; }
                // (its landing gears and connectors let go of what they hold first: it is taken up at a later look, never
                // off the physics while one of its grids is in a shared motion: GridNpcTies.cs)
                if (AssemblyTied(pasteAsm, $"a pasted '{npcName}'")) { LastCapture[npcName] = _frame - 240; continue; }
                Capture(server, grid, npcName);
            }
        }
        catch (Exception e) { ModLog.Error("grid npc capture", e); }
    }

    sealed class Joint { public Entity BaseGrid, TopGrid; public WorldTransform Pivot; public MechanicalBlockComponent Mech; }

    static Entity GridOf(Entity e)
    {
        if (e == null) return null;
        if (e.TryGet<CubeGridComponent>() != null) return e;
        return e.TryGet<CubeBlockComponent>()?.Grid?.Entity;
    }

    /// <summary>A grid's blocks, for the plugin's other parts (the Grid Remote).</summary>
    internal static List<Entity> GridBlocks(Entity grid) => BlocksOf(grid);

    static List<Entity> BlocksOf(Entity grid) =>
        grid.TryGet<HierarchyComponent>()?.Children?.Where(c => c.TryGet<CubeBlockComponent>() != null).ToList() ?? new List<Entity>();

    static T Find<T>(Entity e) where T : Component
    {
        if (e == null || e.Components.IsDefault) return null;
        foreach (var c in e.Components) if (c is T t) return t;
        return null;
    }

    /// <summary>A grid's blocks as they are now, as a part's records (Analyze's own way; the rig editor's look at a body
    /// whose blocks changed since it was read: GridNpcRig.cs, RigShapeCheck).</summary>
    static void ReadBlocks(Entity g, List<BlockRec> blocks, List<ArmorRec> armors)
    {
        foreach (var b in BlocksOf(g))
        {
            var cube = b.TryGet<CubeBlockComponent>();
            if (cube == null) continue;
            var c = cube.Color;
            var armor = Find<ArmorBlockComponent>(b);
            if (armor != null)
            {
                var o = cube.BlockOrientation;
                armors.Add(new ArmorRec
                {
                    Def = armor.Definition.Guid,
                    Min = new[] { cube.AABB.Min.X, cube.AABB.Min.Y, cube.AABB.Min.Z },
                    Max = new[] { cube.AABB.Max.X, cube.AABB.Max.Y, cube.AABB.Max.Z },
                    Fwd = (int)o.Forward, Up = (int)o.Up,
                    Hsv = c.HasValue ? new[] { c.Value.H, c.Value.S, c.Value.V, c.Value.A } : null,
                });
                continue;
            }
            var model = Find<BlockModelComponent>(b);
            if (model == null) continue;
            var bt = b.Data.Get<RelativeTransform>();
            blocks.Add(new BlockRec
            {
                Cube = cube.Definition.Guid, Model = model.Definition.Guid,
                Min = new[] { cube.AABB.Min.X, cube.AABB.Min.Y, cube.AABB.Min.Z },
                Max = new[] { cube.AABB.Max.X, cube.AABB.Max.Y, cube.AABB.Max.Z },
                P = V(bt.Position), Q = Q(bt.Orientation),
                Hsv = c.HasValue ? new[] { c.Value.H, c.Value.S, c.Value.V, c.Value.A } : null,
                Seat = Find<CockpitComponent>(b) != null || Find<SeatComponent>(b) != null,
                Gear = GearBlock(b),
            });
        }
    }

    static void Capture(Session server, Entity mainGrid, string npcName)
    {
        var (design, order) = Analyze(server, mainGrid, npcName, out var capJoints);
        try { NoteStandAngles(design.Name, WriteStandAngles(design.Parts, design.Parts.Select(Rest).ToArray(), capJoints), "captured"); }
        catch (Exception e) { ModLog.Error("grid npc: keeping its joints' standing angles", e); }
        // the same NPC pasted again (its blueprint): the design already saved stays, pose and all. A fresh paste's hinges
        // are still settling and limbs can be knocked off by whatever it lands in, so recording it again would change the
        // NPC each time. Only a bigger build (one with grids or blocks added) replaces it; to change it otherwise, give it
        // a new name (or delete its files in the npcs folder). A saved design taken while its body was pulled apart (its
        // joints far apart, their axes crossed: the paste the game's physics had thrown about before it was read) keeps
        // that pose in its limbs even with its joints shut: a cleaner paste of it replaces it (its saved design's joints
        // were 3.2 m apart and 79 deg off, this paste's 0.45 m and 13)
        bool rough = false;
        if (Designs.TryGetValue(npcName, out var old) && old.Bundle != null)
        {
            var (gap, turn) = SavedGaps(old, design);
            rough = gap >= 0 && (gap > MathF.Max(0.6f, design.ShutGap + 0.25f) || turn > MathF.Max(25f * MathF.PI / 180f, design.ShutTurn + 10f * MathF.PI / 180f));
            if (rough)
                ModLog.Write($"grid npcs: '{npcName}': its saved design was taken pulled apart (its joints up to {gap:0.00} m apart, {turn * 180 / MathF.PI:0} deg off; " +
                             $"this paste's {design.ShutGap:0.00} m, {design.ShutTurn * 180 / MathF.PI:0} deg): this paste replaces it");
        }
        if (!rough && Designs.TryGetValue(npcName, out var saved) && saved.Bundle != null &&
            design.Parts.Count <= saved.Parts.Count && Count(design) <= Count(saved))
        {
            ModLog.Write($"grid npcs: '{npcName}' pasted again: the saved design stays ({saved.Parts.Count} grid(s), {saved.Height:0.00} m tall)");
            if (!AssembleCaptured(server, mainGrid, npcName, design, order)) { DeleteCaptured(server, order); Captured.Enqueue(npcName); }
            return;
        }
        // the whole assembly as the game saves it in a blueprint (every grid, block, colour, skin and joint): the NPC's
        // body is spawned from it as real grids, so its blocks can be shot and the game draws them, armour and all
        try
        {
            var res = GridSerializationExtensions.SerializeGridToBundle(mainGrid.TryGet<CubeGridComponent>(), null, server);
            if (res.HasValue)
            {
                var (ver, build) = BundleStore.CurrentGameVersion();
                design.GameVersion = ver; design.GameBuild = build;
                design.Bundle = BundleStore.Write(res.Value.Item1, ver, build);
                var check = design.Bundle.Read();   // it must read back
                design.Bundle.SaveTo(BundleDir(design.Name));
                ModLog.Write($"grid npcs: '{npcName}' saved as a blueprint ({check.RootBuilders.Length} grid(s), {design.Bundle.Size / 1024} KB, game version {ver}.{build})");
            }
        }
        catch (Exception e) { design.Bundle = null; ModLog.Error("grid npc bundle (this NPC will be drawn instead)", e); }
        Save(design);

        ModLog.Write($"grid npcs: '{npcName}' captured: {design.Parts.Count} part(s) ({string.Join(", ", design.Parts.Select(p => (p.Grid.Length > 0 ? p.Grid : "?") + "=" + Role(p)))}), {design.Parts.Sum(p => p.Blocks.Count)} blocks + {design.Parts.Sum(p => p.Armor.Count)} armour, {design.Height:0.00} m tall");
        // the design is the NPC now: its grids fly together where they were placed and it stands there (else they leave
        // the world and it stands up in front of the camera)
        if (!AssembleCaptured(server, mainGrid, npcName, design, order)) { DeleteCaptured(server, order); Captured.Enqueue(npcName); }
    }

    /// <summary>
    /// A pasted body (a grid named "NPC: ...", from its blueprint or built) flies together where it was placed, as a
    /// powered-down body does when switched back: its grids are held (moved by the mod, colliding with nothing), its
    /// standing pose is where the paste stands, upright on the ground under it, and they fly into it from where they
    /// were pasted; then the NPC stands there. False: it can't (the caller does as before).
    /// </summary>
    static bool AssembleCaptured(Session server, Entity main, string npcName, Design design, List<Entity> order)
    {
        if (!Reassemble || order.Count == 0 || design.Parts.Count != order.Count || !Live(main)) return false;
        var (gearsLet, _) = UnlockGears(order);
        if (gearsLet > 0) ModLog.Write($"grid npcs: a pasted '{npcName}': {gearsLet} landing gear(s) let go of what they held, so it flies together whole");
        var at = ClearStand(server, PastedStand(server, main, design, order), design, order, npcName);   // (never inside another grid: GridNpcClearStand.cs)
        var rest = Transforms(design.Parts.Select(Rest).ToArray());
        var placed = new Dictionary<Entity, WorldTransform>();
        for (int i = 0; i < order.Count; i++)
        {
            var g = order[i];
            if (!Live(g)) continue;
            placed[g] = g.Data.GetWorldTransform();
            OffPhysics(g, still: false);
            if (GhostBodies) ToGhostLayer(server, g);
            g.Data.SetWorldTransform(rest[i] * at);
        }
        return StartAssembly(server, main, npcName, npcName, at, order, design, placed, "pasted", fresh: true);
    }

    /// <summary>Where a paste stands: its design frame as it was placed (its main grid's place in the design taken out),
    /// upright to the gravity there, its feet on the ground under it (else where they are).</summary>
    static WorldTransform PastedStand(Session server, Entity main, Design design, List<Entity> order)
    {
        int m = Math.Max(0, order.IndexOf(main));
        var w0 = main.Data.GetWorldTransform();
        var qr = Quat(design.Parts[m].RestQ);
        var qa = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Inverse(qr), w0.Orientation));
        var feet = w0.Position - (Vector3D)Vector3.Transform(Vec(design.Parts[m].RestP), qa);
        var gv = GravityField.At(server, feet);
        var up = gv.LengthSquared() > 0.0025f ? -Vector3.Normalize(gv) : Vector3.Transform(Vector3.Up, qa);
        var ground = GroundUnder(server, feet, up, order);
        // its front along the ground (a body lying on its back or front: where its head points)
        var fwd = Vector3.Transform(Vector3.Forward, qa); fwd -= up * Vector3.Dot(fwd, up);
        if (fwd.LengthSquared() < 0.09f) { fwd = Vector3.Transform(Vector3.Up, qa); fwd -= up * Vector3.Dot(fwd, up); }
        return World.Stand(ground ?? feet, fwd.LengthSquared() > 1e-6f ? Vector3.Normalize(fwd) : Vector3.Transform(Vector3.Forward, qa), up);
    }

    /// <summary>The first thing under a point (not the given grids), within 60 m; null: nothing.</summary>
    static Vector3D? GroundUnder(Session server, Vector3D at, Vector3 up, List<Entity> ignore)
    {
        try
        {
            var physics = server.TryGet<Keen.VRage.Physics.IPhysics>();
            if (physics == null) return null;
            using var ignored = default(Keen.VRage.Library.Memory.Buffer<Keen.VRage.DCS.Accessors.DEntity>);
            foreach (var g in ignore) if (Live(g)) ignored.Add(g.DEntity);
            using var hits = default(Keen.VRage.Library.Memory.Buffer<Keen.VRage.Physics.Queries.SweepQueryHit, Keen.VRage.Library.Memory.Inline1<Keen.VRage.Physics.Queries.SweepQueryHit>>);
            var args = new Keen.VRage.Core.Game.GameSystems.Queries.RayCastArgs { Position = at + (Vector3D)(up * 3f), Direction = -up * 63f, IgnoredEntities = ignored };
            physics.CastRay(hits, in args, Keen.VRage.Physics.CollisionPreset.Closest);
            return hits.Count > 0 ? hits[0].Position : (Vector3D?)null;
        }
        catch { return null; }
    }

    /// <summary>
    /// The structure of a grid assembly: every grid joined to the main one by hinges and rotors (parents first), each
    /// one's place, joint pivot and axis in the design frame (feet at the origin, Y up, -Z forward), what limb it is.
    /// </summary>
    static (Design design, List<Entity> order) Analyze(Session server, Entity mainGrid, string npcName) => Analyze(server, mainGrid, npcName, out _);

    static (Design design, List<Entity> order) Analyze(Session server, Entity mainGrid, string npcName, out List<MechanicalBlockComponent> partJoints, bool quiet = false, bool raw = false, ICollection<Entity> also = null)
    {
        // (raw: the grids as they are, in the main grid's own frame, nothing stood, turned or named: a regular grid, RigMachines.cs)
        // (also: grids of the same blueprint, joined as fixed parts when no joint reaches them: below)
        // every hinge/rotor joint between grids, from both sides
        var joints = new List<Joint>();
        var gridsSeen = new HashSet<Entity> { mainGrid };
        var queue = new Queue<Entity>(); queue.Enqueue(mainGrid);
        var allJoints = new List<Joint>();
        var docks = also != null ? new List<(Entity A, Entity B)>() : null;   // (what is docked to what by a connector, locked on by a landing gear)
        var alsoSet = also != null ? new HashSet<Entity>(also) : null;        // (looked for on the blueprint's own grids only)
        foreach (var g in server.GetEntitiesOfType<CubeGridComponent>().ToList())
            foreach (var b in BlocksOf(g))
            {
                var mech = Find<MechanicalBlockComponent>(b);
                if (docks != null && mech == null && alsoSet.Contains(g))
                {
                    try
                    {
                        var mag = Find<MagneticBlockComponent>(b);
                        var lt = mag != null && mag.IsLocked ? GridOf(mag.LockedEntity) : null;
                        if (lt != null && lt != g) docks.Add((g, lt));
                    }
                    catch { }
                }
                if (mech == null || !mech.IsConnected) continue;
                var top = GridOf(mech.ConnectedEntity);
                // (a connector joins two grids too, but it is no joint of a body: a docked mech would take the ship it
                // is docked to, and everything on it, for its limbs. A blueprint's own docked grids: fixed parts, below)
                if (mech is Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks.ConnectorComponent) { if (docks != null && top != null && top != g && alsoSet.Contains(g)) docks.Add((g, top)); continue; }
                if (top == null || top == g) continue;
                allJoints.Add(new Joint { BaseGrid = g, TopGrid = top, Pivot = mech.WorldSpacePivotTransform, Mech = mech });
            }
        // the assembly: grids reachable through joints, parents first
        var parentOf = new Dictionary<Entity, (Entity parent, Joint joint)>();
        List<Entity> rest = null;
        void Walk()
        {
            while (queue.Count > 0)
            {
                var g = queue.Dequeue();
                foreach (var j in allJoints)
                {
                    Entity other = j.BaseGrid == g ? j.TopGrid : j.TopGrid == g ? j.BaseGrid : null;
                    if (other == null || !gridsSeen.Add(other)) continue;
                    parentOf[other] = (g, j);
                    rest?.Remove(other);
                    queue.Enqueue(other);
                }
            }
        }
        Walk();
        // grids of the same blueprint no joint reaches (a drilling rig docked in a ship's hangar by a connector, a crate on
        // a landing gear, anything lying in it): each joined as a fixed part to the grid of the assembly it is docked to or
        // locked on, else the nearest one (their blocks' boxes), and what joints join to it comes with it
        int byTouch = 0;
        if (also != null)
        {
            rest = also.Where(g => g != null && Live(g) && !gridsSeen.Contains(g)).ToList();
            var boxes = new Dictionary<Entity, (Vector3D Lo, Vector3D Hi)>();
            (Vector3D Lo, Vector3D Hi) BoxOf(Entity g)
            {
                if (boxes.TryGetValue(g, out var bx)) return bx;
                var lo = new Vector3D(double.MaxValue); var hi = new Vector3D(double.MinValue);
                foreach (var blk in BlocksOf(g)) { var p = blk.Data.GetWorldTransform().Position; lo = Vector3D.Min(lo, p); hi = Vector3D.Max(hi, p); }
                if (lo.X > hi.X) { lo = hi = g.Data.GetWorldTransform().Position; }
                bx = (lo - new Vector3D(1.25), hi + new Vector3D(1.25));
                boxes[g] = bx;
                return bx;
            }
            static double Gap((Vector3D Lo, Vector3D Hi) a, (Vector3D Lo, Vector3D Hi) b)
            {
                double dx = Math.Max(0, Math.Max(a.Lo.X - b.Hi.X, b.Lo.X - a.Hi.X)), dy = Math.Max(0, Math.Max(a.Lo.Y - b.Hi.Y, b.Lo.Y - a.Hi.Y)), dz = Math.Max(0, Math.Max(a.Lo.Z - b.Hi.Z, b.Lo.Z - a.Hi.Z));
                return Math.Sqrt(dx * dx + dy * dy + dz * dz);
            }
            while (rest.Count > 0)
            {
                Entity pick = null, onto = null; double best = double.MaxValue;
                foreach (var g in rest)
                {
                    foreach (var (a, c) in docks)
                    {
                        Entity partner = a == g ? c : c == g ? a : null;
                        if (partner != null && gridsSeen.Contains(partner)) { pick = g; onto = partner; best = -1; break; }
                    }
                    if (best < 0) break;
                    var bg = BoxOf(g);
                    foreach (var h in gridsSeen)
                    {
                        double d = Gap(bg, BoxOf(h));
                        if (d < best) { best = d; pick = g; onto = h; }
                    }
                }
                if (pick == null) break;
                gridsSeen.Add(pick); parentOf[pick] = (onto, null); rest.Remove(pick); byTouch++;
                queue.Enqueue(pick);
                Walk();
            }
        }
        var order = new List<Entity> { mainGrid };
        order.AddRange(gridsSeen.Where(g => g != mainGrid).OrderBy(g => Depth(g, parentOf)));

        // design frame: a cockpit or seat says where up and forward are, else the main grid
        WorldTransform frame = mainGrid.Data.GetWorldTransform();
        Entity cockpitGrid = null;
        if (!raw) foreach (var g in order)
            foreach (var b in BlocksOf(g))
                if (Find<CockpitComponent>(b) != null || Find<SeatComponent>(b) != null)
                {
                    var wt = b.Data.GetWorldTransform();
                    frame = new WorldTransform(frame.Position, wt.Orientation);
                    cockpitGrid = g;
                    goto framed;
                }
        framed:

        var design = new Design { Name = npcName, ByTouch = byTouch };
        var index = new Dictionary<Entity, int>();
        foreach (var g in order)
        {
            var rel = WorldTransform.GetRelativeTransform(g.Data.GetWorldTransform(), frame);
            var part = new PartRec
            {
                Grid = g.TryGet<CubeGridComponent>()?.DisplayName.ToString() ?? "",
                RestP = V((Vector3)rel.Position), RestQ = Q(rel.Orientation),
            };
            if (parentOf.TryGetValue(g, out var link) && link.joint == null)
            {
                part.Parent = index[link.parent];
                part.Fixed = true;   // (docked to it, locked on to it or lying in it: it rides with the part it is on, no joint of its own)
            }
            else if (link.parent != null)
            {
                part.Parent = index[link.parent];
                var pv = WorldTransform.GetRelativeTransform(link.joint.Pivot, frame);
                var axis = Vector3.Normalize(Vector3.Transform(Vector3.Forward, pv.Orientation));
                var pivot = (Vector3)pv.Position;
                // the pivot the game reports is somewhere on the joint's axis line; the joint itself is where its two
                // blocks meet. Turning about the joint's own axis doesn't care which point of the line it is, but a
                // limb swung any other way must turn about the real joint or it comes apart there
                var mech = link.joint.Mech;
                var top = mech?.ConnectedEntity;
                if (mech?.Entity != null && top != null && Live(mech.Entity) && Live(top))
                {
                    var mid = (mech.Entity.Data.GetWorldTransform().Position + top.Data.GetWorldTransform().Position) * 0.5;
                    var m = (Vector3)WorldTransform.GetRelativeTransform(new WorldTransform(mid, Quaternion.Identity), frame).Position;
                    pivot += axis * Vector3.Dot(m - pivot, axis);
                }
                part.Pivot = V(pivot);
                part.Axis = V(axis);
                try
                {
                    var other = mech?.GetConnectedComponent();
                    if (mech != null && other != null)
                    {
                        bool baseOnParent = link.joint.BaseGrid == link.parent;
                        part.PivotParent = (baseOnParent ? mech : other).GridSpaceUnitPivot;
                        part.PivotOwn = (baseOnParent ? other : mech).GridSpaceUnitPivot;
                        part.PivotFull = mech is Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks.HingeComponent;
                        part.Slides = HingeOf(mech) == null;
                        var hinge = HingeOf(mech);
                        if (hinge != null && hinge.Entity != null)
                        {
                            part.HingeOnParent = GridOf(hinge.Entity) == link.parent;
                            if (hinge.Entity.Data.Has<HingeComponent.HingeData>()) part.HingeAngle = hinge.Entity.Data.GetReadPtr<HingeComponent.HingeData>().CurrentAngle;
                            // (kept with a design: its block's own limits and what reads them, JointRange)
                            part.JointOnParent = part.HingeOnParent;
                            part.JointPivotP = M16(part.PivotParent.Value); part.JointPivotO = M16(part.PivotOwn.Value);
                            float jlo = hinge.LocalMinLimit, jhi = hinge.LocalMaxLimit;
                            if (!(jlo > -1e6f)) jlo = hinge.MinLimit;
                            if (!(jhi < 1e6f)) jhi = hinge.MaxLimit;
                            if (jlo > -1e6f && jhi < 1e6f && jhi >= jlo) { part.JointLo = jlo; part.JointHi = jhi; } else { part.JointLo = null; part.JointHi = null; }
                        }
                    }
                }
                catch { }
                try { part.Twist = mech != null && ((mech.Entity != null && ElbowJoint.IsJoint(mech.Entity)) || (top != null && ElbowJoint.IsJoint(top))); }
                catch { }
                try { part.StandAngle = ReadStandAngle(mech); } catch { }
                try { part.Joint = JointLabel(mech); } catch { }
                // (a piston: its travel from how it is built now, and the way this part goes as it extends, read from its blocks:
                // SlideOfPiston)
                try { SlideOfPiston(mech, g, link.parent, part); } catch { }
            }
            foreach (var b in BlocksOf(g))
            {
                var cube = b.TryGet<CubeBlockComponent>();
                if (cube == null) continue;
                // a block the builder named "front" (a gyroscope, say: it can be named): says where the part's front is
                try
                {
                    var nm = Find<FunctionalBlockComponent>(b)?.DisplayName.RawText?.Trim();
                    if (part.FrontP == null && nm != null && (nm.Equals("front", StringComparison.OrdinalIgnoreCase) || nm.Equals("forward", StringComparison.OrdinalIgnoreCase)))
                    {
                        var ft = b.Data.Get<RelativeTransform>();
                        part.FrontP = V((Vector3)ft.Position);
                        part.FrontDir = V(Vector3.Transform(Vector3.Forward, ft.Orientation));
                        part.FrontGyro = Find<Keen.Game2.Simulation.WorldObjects.CubeBlocks.Movement.GyroscopeComponent>(b) != null;
                    }
                }
                catch { }
                var c = cube.Color;
                var armor = Find<ArmorBlockComponent>(b);
                if (armor != null)
                {
                    var o = cube.BlockOrientation;
                    part.Armor.Add(new ArmorRec
                    {
                        Def = armor.Definition.Guid,
                        Min = new[] { cube.AABB.Min.X, cube.AABB.Min.Y, cube.AABB.Min.Z },
                        Max = new[] { cube.AABB.Max.X, cube.AABB.Max.Y, cube.AABB.Max.Z },
                        Fwd = (int)o.Forward, Up = (int)o.Up,
                        Hsv = c.HasValue ? new[] { c.Value.H, c.Value.S, c.Value.V, c.Value.A } : null,
                    });
                    continue;
                }
                var model = Find<BlockModelComponent>(b);
                if (model == null) continue;
                var bt = b.Data.Get<RelativeTransform>();
                part.Blocks.Add(new BlockRec
                {
                    Cube = cube.Definition.Guid, Model = model.Definition.Guid,
                    Min = new[] { cube.AABB.Min.X, cube.AABB.Min.Y, cube.AABB.Min.Z },
                    Max = new[] { cube.AABB.Max.X, cube.AABB.Max.Y, cube.AABB.Max.Z },
                    P = V(bt.Position), Q = Q(bt.Orientation),
                    Hsv = c.HasValue ? new[] { c.Value.H, c.Value.S, c.Value.V, c.Value.A } : null,
                    Seat = Find<CockpitComponent>(b) != null || Find<SeatComponent>(b) != null,
                Gear = GearBlock(b),
                });
            }
            index[g] = design.Parts.Count;
            design.Parts.Add(part);
        }
        try { LearnHingeConv(design); } catch (Exception e) { ModLog.Error("grid npcs: which way hinges' angles run", e); }   // (its joints as they are: GridNpcRig.cs)
        if (raw)
        {
            partJoints = order.Select(g => parentOf.TryGetValue(g, out var l0) ? l0.joint?.Mech : null).ToList();
            return (design, order);
        }
        FillStandAngles(design);
        CloseJoints(design, quiet);
        AssignRoles(design);
        LogElbows(design);
        // (a cockpit on a part turned on a joint tilted the frame: the body stood square with its torso again)
        if (SquareToTorso(design, npcName, quiet)) AssignRoles(design);
        if (FacesBackward(design, out var why))
        {
            Turn180(design);
            AssignRoles(design);
            if (FacingLogged.Add(npcName)) ModLog.Write($"grid npcs: '{npcName}' faces the other way ({why}): turned round");
            // the cockpit said where its front was, and was wrong about the body: if it is the head, on a joint that turns
            // it about the vertical, the head is turned to face the body's front too (its glass forward, with its feet)
            int ci = cockpitGrid != null ? order.IndexOf(cockpitGrid) : -1;
            if (ci > 0 && design.Parts[ci].Limb == "head" && design.Parts[ci].Axis != null && MathF.Abs(design.Parts[ci].Axis[1]) > 0.8f)
            {
                TurnPart(design, ci, MathF.PI);
                if (FacingLogged.Add(npcName + "|head")) ModLog.Write($"grid npcs: '{npcName}': its head (the cockpit) turned round on its joint to face forward");
            }
        }
        AlignTorso(design, npcName, cockpitGrid != null ? order.IndexOf(cockpitGrid) : -1);
        PuppetStance(design, npcName, quiet);   // (its limbs as the puppet stands, however they lay: GridNpcStance.cs)
        HeadToFront(design, npcName, quiet);    // (its cockpit's head looking straight ahead, however its neck was turned)
        PlaceOnFeet(design);
        SlideDirs(design.Parts);   // (its pistons' way out, from their blocks: SlideOut)
        partJoints = order.Select(g => parentOf.TryGetValue(g, out var l) ? l.joint?.Mech : null).ToList();
        return (design, order);
    }

    static readonly HashSet<string> FacingLogged = new();

    /// <summary>Once a design: its robotic elbows, each as its twist and the bend on its hinge.</summary>
    static void LogElbows(Design d)
    {
        var twists = Enumerable.Range(0, d.Parts.Count).Where(i => d.Parts[i].Twist).ToList();
        if (twists.Count == 0 || !FacingLogged.Add(d.Name + "|elbows")) return;
        string Bend(PartRec q) => q.Limb switch
        {
            "leg" => q.Depth == 1 ? "hip" : q.Depth == 2 ? "knee" : q.Depth == 3 ? "ankle" : $"leg {q.Depth}",
            "arm" => q.Depth == 1 ? "shoulder" : q.Depth == 2 ? "elbow" : "wrist",
            "head" => q.Depth == 1 ? "neck" : $"head {q.Depth}",
            _ => "rides along",
        };
        string What(int i)
        {
            var p = d.Parts[i];
            var kids = d.Parts.Where(q => q.Parent == i).ToList();
            string twist = p.Limb == "leg" ? (kids.Any(q => q.Limb == "leg" && q.Depth == 1) ? "hip rotator" : "leg twist")
                         : p.Limb == "arm" ? (kids.Any(q => q.Limb == "arm" && q.Depth == 1) ? "shoulder rotator" : "arm twist (wrist roll)")
                         : p.Limb == "head" ? "neck turn" : "twist";
            var bend = kids.FirstOrDefault(q => q.Limb.Length > 0);
            return $"{p.Side}{(p.Side.Length > 0 ? " " : "")}{twist}{(bend != null ? $", its hinge the {Bend(bend)}" : "")}";
        }
        ModLog.Write($"grid npcs: '{d.Name}': {twists.Count} robotic elbow(s), each a twist (no place in its limb) and its hinge the next bend: {string.Join("; ", twists.Select(What))}");
    }
    static readonly HashSet<string> WaistLogged = new();
    const float MaxTwist = 0.9f;   // how far a torso turns on its waist to aim (~50 degrees each way)

    /// <summary>
    /// The waist: the torso (the main grid) and a hips grid of its own (joined to it, carrying the legs). lower: the hips
    /// and legs (every part below a child of the torso that carries a leg); boundary: those children; waist: the hips'
    /// joint (null: the legs hang from the torso itself, no waist to turn at).
    /// </summary>
    static (bool[] lower, bool[] boundary, Vector3? waist) Waist(IList<PartRec> parts)
    {
        int n = parts.Count;
        var lower = new bool[n]; var boundary = new bool[n];
        var sides = new string[n];   // the leg sides under each boundary: "both" once it carries a left and a right
        for (int i = 0; i < n; i++)
        {
            if (parts[i].Limb != "leg" || parts[i].Parent < 0) continue;
            int t = i;
            while (parts[t].Parent > 0) t = parts[t].Parent;
            boundary[t] = true;
            sides[t] = sides[t] == null || sides[t] == parts[i].Side ? parts[i].Side : "both";
        }
        for (int i = 0; i < n; i++)
            for (int k = i; k > 0; k = parts[k].Parent)
                if (boundary[k]) { lower[i] = true; break; }
        Vector3? waist = null;
        for (int i = 0; i < n; i++)
            if (boundary[i] && parts[i].Limb != "leg" && (!parts[i].Twist || sides[i] == "both") && parts[i].Pivot != null) { waist = Vec(parts[i].Pivot); break; }   // (a hip rotator, one leg's twist, is no waist)
        return (lower, boundary, waist);
    }

    /// <summary>
    /// A torso built turned on its waist (the joint between it and the hips turned): the legs say where forward is (the
    /// way the NPC walks); the torso is turned on its waist to face that way too. Its front: a block named "front" on it
    /// (a gyroscope: where it sits on the torso, or, in its middle, the way it faces); else its shoulders are lined up over
    /// its hips (the left arm above the left leg). A head on a turning neck holding the cockpit keeps facing forward.
    /// </summary>
    static void AlignTorso(Design d, string npcName, int cockpitPart)
    {
        var (lower, _, waist) = Waist(d.Parts);
        if (waist == null) return;
        Vector3 Flat(Vector3 v) { v.Y = 0; return v.LengthSquared() > 1e-6f ? Vector3.Normalize(v) : Vector3.Zero; }
        float Ang(Vector3 from, Vector3 to) => MathF.Atan2(Vector3.Dot(Vector3.Up, Vector3.Cross(from, to)), Vector3.Dot(from, to));   // + to the left
        Vector3? Pv(string limb, string side)
        {
            // (two or more legs on a side: the middle of their hips)
            var qs = d.Parts.Where(x => x.Limb == limb && x.Side == side && x.Depth == 1 && x.Pivot != null).ToList();
            return qs.Count == 0 ? null : qs.Aggregate(Vector3.Zero, (s, x) => s + Vec(x.Pivot)) / qs.Count;
        }
        // the legs: the way they face is across the line from the right hip to the left (the side of it nearest forward)
        float whole = 0;
        var ll = Pv("leg", "left"); var rl = Pv("leg", "right");
        var hips = ll.HasValue && rl.HasValue ? Flat(ll.Value - rl.Value) : Vector3.Zero;
        if (hips != Vector3.Zero)
        {
            var f = new Vector3(hips.Z, 0, -hips.X);
            if (Vector3.Dot(f, Vector3.Forward) < 0) f = -f;
            whole = Ang(f, Vector3.Forward);
            if (MathF.Abs(whole) > 8f * MathF.PI / 180f)
            {
                Turn(d, null, Vector3.Zero, whole);
                if (FacingLogged.Add(npcName + "|legs")) ModLog.Write($"grid npcs: '{npcName}': its legs face {whole * 180 / MathF.PI:0} deg off its front: turned to walk the way they face");
                waist = Waist(d.Parts).waist;
                ll = Pv("leg", "left"); rl = Pv("leg", "right");
                hips = Flat(ll.Value - rl.Value);
            }
            else whole = 0;
        }
        // the torso's front
        float angle = float.NaN; string how = null;
        var root = d.Parts[0];
        var rm = Rest(root);
        var pts = Points(root).Select(v => Vector3.Transform(v, rm)).ToList();
        var centre = pts.Count > 0 ? pts.Aggregate(Vector3.Zero, (a, v) => a + v) / pts.Count : waist.Value;
        for (int i = 0; i < d.Parts.Count && float.IsNaN(angle); i++)
        {
            var p = d.Parts[i];
            // on the torso itself (the main grid): a "front" on the head or an arm says where that part faces, not the torso
            if (i != 0 || lower[i] || p.FrontP == null) continue;
            var m = Rest(p);
            var off = Vector3.Transform(Vec(p.FrontP), m) - centre; off.Y = 0;
            string what = p.FrontGyro ? "its gyroscope named front" : "its block named front";
            Vector3 fwd;
            if (off.Length() > 0.4f) { fwd = Flat(off); how = $"{what}, where it sits"; }
            else { fwd = Flat(Vector3.TransformNormal(Vec(p.FrontDir), m)); how = $"{what}, the way it faces"; }
            if (fwd != Vector3.Zero) angle = Ang(fwd, Vector3.Forward);
        }
        if (float.IsNaN(angle))
        {
            var la = Pv("arm", "left"); var ra = Pv("arm", "right");
            if (la.HasValue && ra.HasValue && hips != Vector3.Zero)
            {
                var line = la.Value - ra.Value; line.Y = 0;
                if (line.Length() > 0.5f) { angle = Ang(Flat(line), hips); how = "its shoulders lined up over its hips"; }
            }
        }
        if (float.IsNaN(angle) || MathF.Abs(angle) < 8f * MathF.PI / 180f) angle = 0;
        else Turn(d, lower, waist.Value, angle);
        if (angle != 0 && FacingLogged.Add(npcName + "|torso")) ModLog.Write($"grid npcs: '{npcName}': its torso is turned {-angle * 180 / MathF.PI:0} deg on its waist from its legs: turned to face forward with them ({how})");
        // the head holding the cockpit faced forward before (the cockpit says where forward is): it keeps doing so, turned
        // back on its neck when that turns about the vertical
        int hi = cockpitPart > 0 && d.Parts[cockpitPart].Limb == "head" ? cockpitPart : -1;
        while (hi > 0 && d.Parts[hi].Depth > 1) hi = d.Parts[hi].Parent;
        float total = whole + angle;
        if (MathF.Abs(total) > 1e-3f && hi > 0 && !lower[hi] && d.Parts[hi].Axis != null && MathF.Abs(d.Parts[hi].Axis[1]) > 0.8f)
            TurnPart(d, hi, -total * MathF.Sign(d.Parts[hi].Axis[1]));
    }

    /// <summary>Parts turned about the vertical through a point: every part not in skip (null: every part).</summary>
    static void Turn(Design d, bool[] skip, Vector3 at, float angle)
    {
        var t = Matrix.CreateTranslation(-at) * Matrix.CreateRotationY(angle) * Matrix.CreateTranslation(at);
        for (int i = 0; i < d.Parts.Count; i++)
        {
            if (skip != null && skip[i]) continue;
            var p = d.Parts[i];
            var m = Rest(p) * t;
            p.RestP = V(m.Translation);
            p.RestQ = Q(Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(m)));
            if (p.Pivot != null) p.Pivot = V(Vector3.Transform(Vec(p.Pivot), t));   // (a turned part's parent turns too)
            if (p.Axis != null) p.Axis = V(Vector3.Normalize(Vector3.TransformNormal(Vec(p.Axis), t)));
        }
    }
    static int _scansThisWorld;
    static bool _earlyErrLogged;

    /// <summary>
    /// Bodies saved with the world (it was saved while they walked) come back as plain grids named "... (body)", frozen,
    /// with their NPCs standing in them, nothing driving them. When a world loads, the NPC characters standing inside one
    /// are despawned, and the body itself is put back together where it stands. A hostile one (an NPC Spawner's) is let go
    /// of and removed one grid at a time, like a wreck, as before. Only grids named "... (body)" and NPC characters (never
    /// a player) inside them.
    /// </summary>
    static void RemoveLeftovers(Session server, List<Entity> grids, HashSet<Entity> only = null)
    {
        try
        {
            var mains = grids.Where(g => !BodyGrids.Contains(g) && Live(g) && (SavedBodyName(g) || WreckName(g)) && !Revived.Contains(g) && (only == null || only.Contains(g))).ToList();
            if (mains.Count == 0) return;
            var npcs = server.TryGet<Keen.Game2.Simulation.GameSystems.Ownership.INPCIdentityProvider>();
            var spawner = server.TryGet<Keen.Game2.Simulation.GameSystems.AI.NPC.NPCSpawnerSessionComponent>();
            var done = new HashSet<Entity>();
            int bodies = 0, gridCount = 0, chars = 0, kept = 0, down = 0, wrecks = 0, deferred = 0;
            foreach (var main in mains)
            {
                if (done.Contains(main)) continue;
                string mainName = main.TryGet<CubeGridComponent>()?.DisplayName.ToString() ?? "";
                bool poweredDown = mainName.EndsWith(PoweredDownSuffix, StringComparison.Ordinal);
                bool wreckNamed = mainName.EndsWith(WreckSuffix, StringComparison.Ordinal);
                // (a limb the load left unjoined, lying in its place: joined again before it is counted: GridNpcRevive.cs)
                if (!wreckNamed) RejoinLoose(server, main, JoinedGrids(server, main, 40.0));
                var (design, order) = Analyze(server, main, poweredDown ? "powered-down body" : wreckNamed ? "wreck" : "leftover body", out var joints, quiet: poweredDown || wreckNamed);
                order = order.Where(g => !BodyGrids.Contains(g)).ToList();
                foreach (var g in order) done.Add(g);
                // a wreck saved with the world (named so when it fell): cleared 8 s into the world, as a fresh one is
                if (wreckNamed)
                {
                    Revived.Add(main);
                    WreckOff(order, still: true);   // (its thrusters and gyroscopes off, at rest: it does nothing of its own)
                    foreach (var g in order) try { if (Live(g)) SimulateAgain(g); } catch { }
                    WreckClearLater(order, joints, mainName[..^WreckSuffix.Length].Trim());
                    wrecks++;
                    continue;
                }
                string plain = mainName[..^(poweredDown ? PoweredDownSuffix.Length : " (body)".Length)].Trim();
                int jobTag = JobTagOf(ref plain), rigTag = RigTagOf(ref plain);
                if (plain.Length == 0) plain = "Grid NPC";
                // (a seat with a living pilot (the player's, at the save): whatever is left of it is kept)
                bool seated = false;
                foreach (var g in order)
                {
                    foreach (var blk in BlocksOf(g))
                    {
                        Entity who = null;
                        try { who = blk.TryGet<SeatComponent>()?.Pilot; } catch { }
                        if (who != null && (who.TryGet<CharacterLifeComponent>()?.IsAlive ?? false)) { seated = true; break; }
                    }
                    if (seated) break;
                }
                // a body's NPCs (its own puppet, whoever drives it; any other standing in it) are despawned: put back together, it
                // gets a new one; a wreck, none
                if (!poweredDown)
                {
                    var min = new Vector3D(double.MaxValue); var max = new Vector3D(double.MinValue);
                    foreach (var g in order)
                        foreach (var blk in BlocksOf(g))
                        {
                            var pos = blk.Data.GetWorldTransform().Position;
                            min = Vector3D.Min(min, pos); max = Vector3D.Max(max, pos);
                        }
                    min -= new Vector3D(1.5); max += new Vector3D(1.5);
                    foreach (var e in server.GetEntitiesOfType<CharacterLifeComponent>().ToList())
                    {
                        if (Humanoids.IsSoldier(e) || npcs == null || !npcs.IsNPC(e)) continue;
                        var p = e.Data.GetWorldTransform().Position;
                        if (p.X < min.X || p.Y < min.Y || p.Z < min.Z || p.X > max.X || p.Y > max.Y || p.Z > max.Z) continue;
                        try { spawner?.DespawnNPC(new Keen.Game2.Simulation.GameSystems.AI.NPC.NPCSpawnerSessionComponent.SpawnedNPC(e)); chars++; }
                        catch (Exception ex) { ModLog.Error("removing a leftover body's NPC", ex); }
                    }
                }
                // a fragment of its design, saved as a body or powered down (a limb of it missing, or under 70 % of its
                // blocks): a destroyed mech's remains, from before wrecks were named so, or shot apart and saved. Never put
                // back together nor stood up on its joints: left to the physics as it lies, cleared in 8 s (the test for
                // its living puppet at its feet gave the same save both verdicts, and a functional mech was cleared). A
                // hostile one is left as it is (claimable); one with a living pilot in a seat is kept A part short with 70
                // % of its blocks or more is damaged, not destroyed: put back together with what it has
                string fragment = null, shortNote = null; bool later = false; int partsHave = 0, partsWant = 0;
                try
                {
                    if (design != null && !seated && Designs.TryGetValue(plain, out var storedD) && storedD.Parts.Count > 0)
                    {
                        int had = Count(storedD), have = Count(design);
                        float whole = had > 0 ? have / (float)had : 1f;
                        partsHave = design.Parts.Count; partsWant = storedD.Parts.Count;
                        // (a limb short at this first look with its blocks all there: a joint may still be joining (only the joined
                        // ones are followed): looked at again 5 s on; still short then, it is put back together without it)
                        if (whole < 0.7f) fragment = partsHave < partsWant ? $"has {partsHave} of its design's {partsWant} parts and only {whole:P0} of its blocks" : $"has only {whole:P0} of its design's blocks";
                        else if (partsHave < partsWant)
                        {
                            if (only == null) later = true;
                            else shortNote = $"has {partsHave} of its design's {partsWant} parts ({whole:P0} of its blocks; {FreeJointNote(server, order)}; {NearbyGridsNote(server, order)})";
                        }
                    }
                }
                catch { }
                if (shortNote != null) ModLog.Write($"grid npcs: a '{plain}' saved with the world{(poweredDown ? " powered down" : "")} {shortNote}: damaged, not destroyed: put back together with the parts it has");
                if (later && !SavedHostile(server, main))
                {
                    _deferred.Add(main);
                    foreach (var g in order) _deferredGrids.Add(g);
                    deferred++;
                    ModLog.Write($"grid npcs: a '{plain}' saved with the world{(poweredDown ? " powered down" : "")} has {partsHave} of its design's {partsWant} parts joined so far ({order.Count} grid(s); {FreeJointNote(server, order)}): held, looked at again in 5 s");
                    continue;
                }
                if (fragment != null && !SavedHostile(server, main))
                {
                    try { main.TryGet<CubeGridComponent>().DisplayName = new Keen.VRage.Library.Localization.LocalizableText(plain + WreckSuffix); } catch { }
                    // (its thrusters and gyroscopes off, at rest: a torso with live thrusters rose off the floor and burned the ship
                    // round it at every load, GridNpcSteady.cs)
                    int off = WreckOff(order, still: true);
                    foreach (var g in order) try { if (Live(g)) SimulateAgain(g); } catch { }
                    Revived.Add(main);
                    WreckClearLater(order, joints, plain);
                    wrecks++;
                    ModLog.Write($"grid npcs: a '{plain}' saved with the world{(poweredDown ? " powered down" : "")} {fragment} ({order.Count} grid(s); {FreeJointNote(server, order)}): a destroyed mech's remains, a wreck: left to the physics as it lies, cleared in {WreckLieSeconds:0} s, never put back together{(off > 0 ? $"; its {off} thruster(s) and gyroscope(s) switched off" : "")}");
                    continue;
                }
                // (powered down and saved so: held where it lies until the ground under it is there, then a powered-down
                // grid again, set back on its joints first: GridNpcRevive.cs. One docked or locked: left as it is)
                if (poweredDown)
                {
                    if (_earlySkip.Contains(main) || order.Any(InGroup)) { _earlySkip.Add(main); continue; }
                    foreach (var g in order) OffPhysics(g);
                    Revivals.Add(new Revival { Main = main, Grids = order, Name = plain, RigTag = rigTag, JobTag = jobTag, Since = ServerClock.Elapsed.TotalSeconds, PoweredDown = true });
                    down++;
                    continue;
                }
                // (the player's: held where it stands, put back together there once the ground under it is there; its own
                // animations' and program's tags from its main grid's name)
                if (!SavedHostile(server, main))
                {
                    foreach (var g in order) OffPhysics(g);   // (one in a shared motion: at a later pass, GridNpcRevive.cs)
                    Revivals.Add(new Revival { Main = main, Grids = order, Name = plain, RigTag = rigTag, JobTag = jobTag, Since = ServerClock.Elapsed.TotalSeconds });
                    kept++;
                    continue;
                }
                foreach (var j in joints)
                    try { if (j != null && Alive(server, j.Entity) && j.IsConnected && Alive(server, j.ConnectedEntity)) j.TryDisconnect(j.ConnectedEntity); } catch { }
                long due = _frame + 30;
                for (int i = order.Count - 1; i >= 0; i--) { Dying.Add((order[i], due)); due += 12; }
                bodies++; gridCount += order.Count;
            }
            ModLog.Write($"grid npcs: {bodies + kept + down + wrecks} body/bodies saved with this world: {kept} the player's, put back together where they stand once the ground under them is there; {down} powered down, held until then and given back as they are; {wrecks} wreck(s) cleared in {WreckLieSeconds:0} s; {deferred} looked at again in 5 s; {bodies} hostile one(s) removed ({gridCount} grid(s)); {chars} NPC(s) in them despawned");
        }
        catch (Exception e) { ModLog.Error("removing leftover bodies", e); }
    }

    /// <summary>The puppet's own skin component (sdkmod/GridRobotics/Assets/Puppet, PuppetNPCSkinComponent): only puppets
    /// wear it, so it tells a puppet NPC from every other NPC wherever it stands.</summary>
    static readonly Guid PuppetSkin = new("d7f53682-684a-7b4d-d328-cdb7d6849197");
    static HarmonyLib.AccessTools.FieldRef<Keen.Game2.Simulation.WorldObjects.Characters.SkinComponent, Keen.Game2.Simulation.WorldObjects.Characters.SkinComponentDefinition> _skinDefRef;
    static HarmonyLib.AccessTools.FieldRef<Keen.Game2.Simulation.WorldObjects.Characters.SkinComponent, Keen.Game2.Simulation.WorldObjects.Characters.SkinComponentDefinition> SkinDef => _skinDefRef ??= HarmonyLib.AccessTools.FieldRefAccess<Keen.Game2.Simulation.WorldObjects.Characters.SkinComponent, Keen.Game2.Simulation.WorldObjects.Characters.SkinComponentDefinition>("_definition");

    static bool IsPuppet(Entity e)
    {
        try
        {
            var skin = e?.TryGet<Keen.Game2.Simulation.WorldObjects.Characters.SkinComponent>();
            return skin != null && SkinDef(skin)?.Guid == PuppetSkin;
        }
        catch { return false; }
    }

    /// <summary>
    /// Puppet NPCs that no grid NPC of this world wears: the invisible NPC of a body saved with the world (a leftover body
    /// removed at load takes along only the NPCs standing inside its blocks; one that had wandered off, or loaded after,
    /// stayed: its rifle and health bar hanging in the air), or one left without its body. Despawned wherever they stand,
    /// 5 s into the world and every 10 s after. Simulation thread, as grid NPCs are made (a new puppet is registered the
    /// moment it is spawned, so one being set up is never taken).
    /// </summary>
    static void RemoveStrayPuppets(Session server)
    {
        try
        {
            var spawner = server.TryGet<Keen.Game2.Simulation.GameSystems.AI.NPC.NPCSpawnerSessionComponent>();
            int n = 0;
            foreach (var e in server.GetEntitiesOfType<CharacterLifeComponent>().ToList())
            {
                if (PuppetNpcs.ContainsKey(e) || !IsPuppet(e)) continue;
                try { spawner?.DespawnNPC(new Keen.Game2.Simulation.GameSystems.AI.NPC.NPCSpawnerSessionComponent.SpawnedNPC(e)); n++; }
                catch (Exception ex) { ModLog.Error("removing a stray puppet NPC", ex); }
            }
            if (n > 0) ModLog.Write($"grid npcs: {n} puppet NPC(s) no grid NPC wears removed");
        }
        catch (Exception e) { ModLog.Error("removing stray puppet NPCs", e); }
    }

    /// <summary>
    /// Is the design's front (a cockpit's or seat's forward, else the main grid's) really its back? The limbs' names
    /// say so when the ones named left are on its right (left is -X with -Z forward); without names, its feet do: toes
    /// point forward.
    /// </summary>
    static bool FacesBackward(Design d, out string why)
    {
        why = null;
        float lx = 0, rx = 0; int ln = 0, rn = 0;
        foreach (var p in d.Parts)
        {
            if (p.Pivot == null) continue;
            var n = p.Grid.ToLowerInvariant();
            if (n.Contains("left")) { lx += p.Pivot[0]; ln++; }
            else if (n.Contains("right")) { rx += p.Pivot[0]; rn++; }
        }
        if (ln > 0 && rn > 0)
        {
            why = "the limbs named left are on its right";
            return lx / ln > rx / rn;
        }
        // feet: the last part of each leg, from its joint; its blocks reach forward (toes) or back
        float z = 0; int c = 0;
        foreach (var p in d.Parts)
        {
            if (p.Limb != "leg" || p.Pivot == null || d.Parts.Any(q => q.Parent >= 0 && d.Parts[q.Parent] == p && q.Limb == "leg")) continue;
            var m = Rest(p);
            foreach (var pt in Points(p)) { z += Vector3.Transform(pt, m).Z - p.Pivot[2]; c++; }
        }
        if (c == 0) return false;
        why = "its feet point back";
        return z / c > 0.15f;
    }

    /// <summary>A part and everything joined below it, turned about its own joint (its axis, through its pivot).</summary>
    static void TurnPart(Design d, int part, float angle)
    {
        // (a piston's part is never turned on it: a sliding joint can't turn. The stance read at load counts every joint,
        // and turned a ship's hangar-door pistons 43 and 133 deg about their own axes: its real copy (GK) was built twisted
        // against them)
        if (d.Parts[part].Slides) return;
        var pv = Vec(d.Parts[part].Pivot);
        var turn = Matrix.CreateTranslation(-pv) * Matrix.CreateFromAxisAngle(Vector3.Normalize(Vec(d.Parts[part].Axis)), angle) * Matrix.CreateTranslation(pv);
        for (int i = 0; i < d.Parts.Count; i++)
        {
            bool below = false;
            for (int k = i; k >= 0; k = d.Parts[k].Parent) if (k == part) { below = true; break; }
            if (!below) continue;
            var p = d.Parts[i];
            var m = Rest(p) * turn;
            p.RestP = V(m.Translation);
            p.RestQ = Q(Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(m)));
            if (i != part)
            {
                if (p.Pivot != null) p.Pivot = V(Vector3.Transform(Vec(p.Pivot), turn));
                if (p.Axis != null) p.Axis = V(Vector3.Normalize(Vector3.TransformNormal(Vec(p.Axis), turn)));
            }
        }
    }

    /// <summary>The whole design turned half round about the vertical (its front and back swap).</summary>
    static void Turn180(Design d)
    {
        var y = Matrix.CreateRotationY(MathF.PI);
        foreach (var p in d.Parts)
        {
            var m = Rest(p) * y;
            p.RestP = V(m.Translation);
            p.RestQ = Q(Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(m)));
            if (p.Pivot != null) p.Pivot = V(Vector3.Transform(Vec(p.Pivot), y));
            if (p.Axis != null) p.Axis = V(Vector3.Normalize(Vector3.TransformNormal(Vec(p.Axis), y)));
        }
    }

    static int Depth(Entity g, Dictionary<Entity, (Entity parent, Joint joint)> parentOf)
    {
        int d = 0;
        while (parentOf.TryGetValue(g, out var p) && d < 64) { g = p.parent; d++; }
        return d;
    }

    static string Role(PartRec p) => p.Limb.Length == 0 ? (p.Parent < 0 ? "body" : p.Twist ? "twist (rides along)" : "rides along")
        : $"{p.Side}{(p.Side.Length > 0 ? " " : "")}{p.Limb} {(p.Twist ? "twist" : p.Depth.ToString())}";

    /// <summary>
    /// What each part is, from its subgrid's name; unnamed parts continue the limb they hang from. A twist (a robotic
    /// Elbow Joint's turntable) takes no place in its limb: the part on its hinge is the next one (hip, knee, ankle;
    /// shoulder, elbow, wrist), as if it hung straight from the part above the twist. An unnamed twist at a limb's top
    /// (a hip rotator on the torso) belongs to the limb on it.
    /// </summary>
    /// <summary>What the player named a joint's block (either half), if they did (not its block type's own name).</summary>
    static string JointLabel(MechanicalBlockComponent mech)
    {
        static string One(Entity e)
        {
            try
            {
                var f = e != null && e.Scene != null ? Find<FunctionalBlockComponent>(e) : null;
                if (f == null) return "";
                string name = f.DisplayName.ToString()?.Trim() ?? "";
                string type = f.Definition?.LocalizableBlockTypeDisplayName.ToString()?.Trim() ?? "";
                if (name.Length == 0 || name.StartsWith("{Loc:", StringComparison.Ordinal)) return "";
                // (its block type's own name, numbered or not, is no name of the player's: "Elbow Joint (Bend) 2" says nothing)
                if (type.Length > 0 && name.StartsWith(type, StringComparison.OrdinalIgnoreCase) && name[type.Length..].All(ch => !char.IsLetter(ch))) return "";
                return name;
            }
            catch { return ""; }
        }
        if (mech == null) return "";
        string a = One(mech.Entity), b = "";
        try { if (mech.IsConnected) b = One(mech.ConnectedEntity); } catch { }
        return (a + " " + b).Trim();
    }

    /// <summary>What a name says a part is: its limb ("head", "leg", "arm"; "": it doesn't say), its side, and whether it
    /// says the part is no limb at all (a waist, the torso: it rides along whatever it hangs from).</summary>
    static (string limb, string side, bool none) RoleIn(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return ("", "", false);
        // its words: split at anything that isn't a letter, and where a capital starts one ("LeftLeg2": left, leg). Whole
        // words only, plurals too, and a side or a place run on into a limb word ("leftleg", "upperarm", "forearm"). The
        // game's own names for a joint's top half say nothing.
        var spaced = System.Text.RegularExpressions.Regex.Replace(name, "(?<=[a-z])(?=[A-Z])", " ").ToLowerInvariant();
        var words = System.Text.RegularExpressions.Regex.Split(spaced, "[^a-z]+").Where(w => w.Length > 0).ToList();
        for (int k = words.Count - 1; k > 0; k--)
            if (words[k] == "head" && (words[k - 1] == "rotor" || words[k - 1] == "hinge" || words[k - 1] == "piston")) words.RemoveAt(k);
        static string Stem(string w) => w.Length > 3 && w.EndsWith('s') && !w.EndsWith("ss") && w != "hips" ? w[..^1] : w;
        string[] places = { "left", "right", "front", "rear", "back", "upper", "lower", "mid", "middle", "fore", "hind", "top", "bottom", "inner", "outer" };
        bool Key(string w0, string[] keys)
        {
            var w = Stem(w0);
            foreach (var k in keys)
                if (w == k || (w.Length > k.Length && w.EndsWith(k, StringComparison.Ordinal) && Array.IndexOf(places, w[..^k.Length]) >= 0)) return true;
            return false;
        }
        string[] head = { "head", "neck" }, leg = { "leg", "thigh", "shin", "knee", "ankle", "foot", "feet", "hip", "calf", "calve" },
                 arm = { "arm", "shoulder", "elbow", "hand", "wrist", "forearm" };
        bool Has(string[] keys) => words.Any(w => Key(w, keys));
        string limb = Has(head) ? "head" : Has(leg) ? "leg" : Has(arm) ? "arm" : "";
        bool Side(string s) => words.Any(w => w == s || (w.StartsWith(s, StringComparison.Ordinal) && w.Length > s.Length
                                                       && (Key(w[s.Length..], head) || Key(w[s.Length..], leg) || Key(w[s.Length..], arm))));
        string side = Side("left") ? "left" : Side("right") ? "right" : "";
        bool none = limb.Length == 0 && words.Any(w => w is "waist" or "torso" or "body" or "spine" or "chest" or "pelvis" or "hips" or "trunk");
        return (limb, side, none);
    }

    /// <summary>A block an arm carries: a gun (a turret too), a tool, a landing gear or magnetic plate.</summary>
    static bool GearBlock(Entity b)
    {
        try { return Find<ProjectileWeaponBaseComponent>(b) != null || ToolKindOf(b) != null || Find<MagneticBlockComponent>(b) != null; }
        catch { return false; }
    }

    /// <summary>What a part is by its names: its joint's block's first (the player named that one joint), then its grid's.</summary>
    static (string limb, string side, bool none) NamedRole(PartRec p)
    {
        var j = RoleIn(p.Joint); var g = RoleIn(p.Grid);
        if (j.limb.Length > 0 || j.none) return (j.limb, j.side.Length > 0 ? j.side : j.limb == g.limb ? g.side : "", j.none);
        return (g.limb, g.side.Length > 0 ? g.side : j.side, g.none);
    }

    static void AssignRoles(Design d)
    {
        var named = d.Parts.Select(NamedRole).ToArray();
        // What no name says, its shape does
        try { AutoRoles(d, named); } catch (Exception e) { if (AutoLogged.Add("error")) ModLog.Error($"grid npcs: '{d.Name}': working out its limbs from its shape", e); }
        var carry = new int[d.Parts.Count];   // the depth the part below each one counts on from
        for (int i = 0; i < d.Parts.Count; i++)
        {
            var p = d.Parts[i];
            if (UnderFixed(d, i)) { p.Limb = ""; p.Side = ""; p.Depth = 0; carry[i] = 0; continue; }   // (docked, or hanging from a docked part: no limb of the body's, it rides along)
            string limb = named[i].limb, side = named[i].side;
            var parent = p.Parent >= 0 ? d.Parts[p.Parent] : null;
            if (limb.Length == 0 && !named[i].none && parent != null && parent.Limb.Length > 0) { limb = parent.Limb; side = parent.Side; }
            if (side.Length == 0 && parent != null && parent.Limb == limb) side = parent.Side;
            if (limb.Length > 0 && side.Length == 0 && limb != "head" && p.Pivot != null)
                side = p.Pivot[0] < 0 ? "left" : "right";   // no side given: from where it hangs (-X is the left)
            p.Limb = p.Parent < 0 ? "" : limb;
            p.Side = side;
            // (numbered as another leg than the one it hangs from, "Left Leg2" under "Left Leg1": a leg of its own)
            int from = parent != null && parent.Limb == p.Limb && parent.Side == p.Side && !(p.Limb == "leg" && OtherLeg(p, parent)) ? carry[p.Parent] : 0;
            // (a twist, or a sliding joint (a piston) in a limb: it takes no place in it; the walk bends the limb at the
            // hinges above and below it, never at it)
            bool noPlace = p.Twist || p.Slides;
            p.Depth = p.Limb.Length == 0 || noPlace ? 0 : 1 + from;
            carry[i] = p.Limb.Length == 0 ? 0 : noPlace ? from : p.Depth;
        }
        // an unnamed twist at a limb's top: the limb on it (children come after their parents: last first, so a twist on
        // a twist gets it too)
        for (int i = d.Parts.Count - 1; i > 0; i--)
        {
            var p = d.Parts[i];
            if (!p.Twist || p.Limb.Length > 0 || named[i].none) continue;
            var kids = d.Parts.Where(q => q.Parent == i && q.Limb.Length > 0).ToList();
            if (kids.Count == 0 || kids.Any(q => q.Limb != kids[0].Limb || q.Side != kids[0].Side)) continue;
            p.Limb = kids[0].Limb; p.Side = kids[0].Side;
        }
        CapLimbs(d);   // (at most four legs and one arm a side: GridNpcLegs.cs)
        // each part's name in the animations. (A robot's legs are walked on as a mech's)
        foreach (var p in d.Parts) p.RigRole = Role(p);
    }
    static readonly HashSet<string> AutoLogged = new();

    /// <summary>Is part i a docked part, or does it hang (by any joints) from one? Nothing of a docked rig is a limb of the body's.</summary>
    static bool UnderFixed(Design d, int i)
    {
        for (int guard = 0; i >= 0 && i < d.Parts.Count && guard < 64; i = d.Parts[i].Parent, guard++)
            if (d.Parts[i].Fixed) return true;
        return false;
    }

    /// <summary>
    /// Limbs no name gives, found by the body's shape as it stands (design space: Y up, +X its right): of the unnamed
    /// chains hanging from the torso (or from an unnamed piece that carries chains on both its sides, or named limbs: a
    /// pelvis, a shoulder bar, a waist: that one rides along), the head is the one on top over the middle (the cockpit's,
    /// if one has it), the legs are those that reach the ground from below the torso's middle, the arms those off to a
    /// side that don't. Only what the names leave out altogether: a body with named legs gets no more legs from its shape.
    /// </summary>
    static void AutoRoles(Design d, (string limb, string side, bool none)[] named)
    {
        int n = d.Parts.Count;
        if (n < 2 || !Tuning.B("grid_npc_auto_limbs", true)) return;
        for (int i = 0; i < n; i++) if (UnderFixed(d, i)) named[i] = ("", "", true);   // (a docked part, or one hanging from it: never a limb by its shape)
        bool hasHead = named.Any(x => x.limb == "head"), hasLeg = named.Any(x => x.limb == "leg"), hasArm = named.Any(x => x.limb == "arm");
        if (hasHead && hasLeg && hasArm) return;
        // each part's blocks as it stands, and each part's whole chain's (it and all that hangs from it)
        var lo = new float[n]; var hi = new float[n]; var sx = new float[n]; var cnt = new int[n]; var seat = new bool[n]; var gear = new bool[n]; var size = new int[n];
        float ownSumY = 0, ownSumX = 0; int ownN = 0, total = 0; float minX = float.MaxValue, maxX = float.MinValue;
        for (int i = 0; i < n; i++)
        {
            lo[i] = float.MaxValue; hi[i] = float.MinValue;
            var p = d.Parts[i];
            if (p.RestP == null || p.RestQ == null) return;
            var m = Rest(p);
            foreach (var v in Points(p))
            {
                var w = Vector3.Transform(v, m);
                lo[i] = MathF.Min(lo[i], w.Y); hi[i] = MathF.Max(hi[i], w.Y); sx[i] += w.X; cnt[i]++; total++;
                minX = MathF.Min(minX, w.X); maxX = MathF.Max(maxX, w.X);
                if (i == 0) { ownSumY += w.Y; ownSumX += w.X; ownN++; }
            }
            seat[i] = p.Blocks.Any(b => b.Seat);
            gear[i] = p.Blocks.Any(b => b.Gear);
            size[i] = 1;
        }
        if (ownN == 0 || total == 0) return;
        for (int i = n - 1; i > 0; i--)
        {
            int par = d.Parts[i].Parent;
            if (par < 0 || par >= i) continue;
            lo[par] = MathF.Min(lo[par], lo[i]); hi[par] = MathF.Max(hi[par], hi[i]); sx[par] += sx[i]; cnt[par] += cnt[i]; seat[par] |= seat[i];
            gear[par] |= gear[i]; if (par > 0) size[par] += size[i];
        }
        float floor = lo[0], top = hi[0], H = top - floor, W = MathF.Max(0.5f, maxX - minX);
        if (H < 0.5f) return;
        float cy = ownSumY / ownN, x0 = ownSumX / ownN;
        float Cx(int i) => cnt[i] > 0 ? sx[i] / cnt[i] : (d.Parts[i].Pivot?[0] ?? x0);
        // the chains: unnamed parts under the torso or under an unnamed piece that only carries others
        var inLimb = new bool[n]; var tops = new List<int>();
        for (int i = 1; i < n; i++)
        {
            var p = d.Parts[i]; int par = p.Parent;
            if (par < 0 || par >= i) continue;
            if (named[i].limb.Length > 0) { inLimb[i] = true; continue; }
            if (named[i].none) continue;
            if (inLimb[par]) { inLimb[i] = true; continue; }
            var kids = Enumerable.Range(i + 1, n - i - 1).Where(k => d.Parts[k].Parent == i).ToList();
            bool carriesNamed = false;
            for (int k = i + 1; k < n && !carriesNamed; k++)
            {
                if (named[k].limb.Length == 0) continue;
                for (int a = d.Parts[k].Parent, guard = 0; a > 0 && guard < 64; a = d.Parts[a].Parent, guard++) if (a == i) { carriesNamed = true; break; }
            }
            float side = MathF.Max(0.3f, W * 0.08f);
            bool bothSides = kids.Any(k => Cx(k) < x0 - side) && kids.Any(k => Cx(k) > x0 + side);
            if (carriesNamed || bothSides) continue;   // (a pelvis, a shoulder bar, a waist: it rides along, what hangs from it is looked at)
            tops.Add(i); inLimb[i] = true;
        }
        if (tops.Count == 0) return;
        float PivY(int i) => d.Parts[i].Pivot?[1] ?? cy;
        float PivX(int i) => d.Parts[i].Pivot?[0] ?? x0;
        var found = new List<string>();
        void Give(int i, string limb)
        {
            float x = MathF.Abs(PivX(i) - x0) > 0.1f ? PivX(i) : Cx(i);
            named[i] = (limb, limb == "head" ? "" : x < x0 ? "left" : "right", false);
            tops.Remove(i);
        }
        // its head: on top, over the middle; the cockpit's chain if one of them has it
        if (!hasHead)
        {
            float mid = MathF.Max(0.6f, W * 0.15f);
            // (a gun on a rotor on top is a weapon mount, not a head: a six-legged walker's upper gun was taken for its
            // head, and with it the body was stood up on end)
            var heads = tops.Where(i => PivY(i) > cy && MathF.Abs(Cx(i) - x0) <= mid && lo[i] > floor + H * 0.3f && (seat[i] || !gear[i])).ToList();
            int head = heads.Where(i => seat[i]).DefaultIfEmpty(-1).First();
            if (head < 0) head = heads.Where(i => hi[i] >= top - H * 0.1f).OrderByDescending(i => hi[i]).DefaultIfEmpty(-1).First();
            if (head >= 0) { Give(head, "head"); found.Add("a head"); }
        }
        // its legs: they reach the ground from below the torso's middle (none so: the chains hanging lowest from below it).
        // Some legs named: the unnamed ones that reach the ground are legs too
        {
            float near = MathF.Max(0.3f, H * 0.06f);
            var legs = tops.Where(i => lo[i] <= floor + near && PivY(i) < cy + H * 0.05f).ToList();
            if (legs.Count == 0 && !hasLeg) legs = tops.Where(i => PivY(i) < cy && lo[i] < cy - H * 0.15f).ToList();
            foreach (int i in legs) Give(i, "leg");
            if (legs.Count > 0) found.Add($"{legs.Count} leg(s)");
        }
        // its arms: off to a side, the highest one each side (the rest ride along)
        if (!hasArm)
        {
            float off = MathF.Max(0.4f, W * 0.1f);
            int arms = 0;
            foreach (bool left in new[] { true, false })
            {
                // (an arm: two joints or more, or a gun, a tool or a grip at its end; a lone hinged flap, a door or a hatch,
                // rides along)
                var c = tops.Where(i => (left ? Cx(i) < x0 - off : Cx(i) > x0 + off) && lo[i] > floor + MathF.Max(0.3f, H * 0.06f) && (size[i] >= 2 || gear[i])).OrderByDescending(PivY).ToList();
                if (c.Count > 0) { Give(c[0], "arm"); arms++; }
            }
            if (arms > 0) found.Add($"{arms} arm(s)");
        }
        if (found.Count > 0 && AutoLogged.Add($"{d.Name}|{string.Join(",", found)}"))
            ModLog.Write($"grid npcs: '{d.Name}': {string.Join(", ", found)} found by its shape (no name says so: name a part's grid or its joint's block, \"Left Leg\", \"Right Arm\", \"Head\", \"Waist\", to say otherwise)");
    }

    /// <summary>Moves the design so its lowest block stands on the origin, centred over it.</summary>
    static void PlaceOnFeet(Design d)
    {
        float minY = float.MaxValue, maxY = float.MinValue; Vector3 sum = Vector3.Zero; int n = 0;
        foreach (var p in d.Parts)
        {
            var m = Rest(p);
            foreach (var pt in Points(p))
            {
                var w = Vector3.Transform(pt, m);
                minY = Math.Min(minY, w.Y); maxY = Math.Max(maxY, w.Y); sum += w; n++;
            }
        }
        if (n == 0) return;
        var shift = new Vector3(sum.X / n, minY - 0.125f, sum.Z / n);   // block centres sit half a 0.25 m cell above the floor
        foreach (var p in d.Parts)
        {
            p.RestP = V(Vec(p.RestP) - shift);
            if (p.Pivot != null) p.Pivot = V(Vec(p.Pivot) - shift);
        }
        d.Height = maxY - minY + 0.25f;
    }

    // ================= puppets: an NPC wearing a design =================
    sealed class Puppet
    {
        public Design Design; public Entity Npc;
        public readonly object Gate = new();
        public WorldTransform At; public bool Alive = true, Gone; public long Stamp;    // written by the simulation
        public double Speed;    // m/s along the ground, from the simulation's own successive positions
        public Vector3D SamplePos; public double SampleT = -1;
        // client side
        public RootEntity[] Roots; public List<BlockModelRenderer> Renderers;
        public List<ArmorRenderSector> Sectors; public List<ArmorSectorRenderData> SectorData;
        public float[] Sign; public Matrix[] RestM;
        public Vector3D LastPos; public double Phase, Amp, DiedAt = -1, LastT;
        public bool Failed;
    }
    static readonly ConcurrentDictionary<Entity, Puppet> Puppets = new();
    static readonly System.Diagnostics.Stopwatch ServerClock = System.Diagnostics.Stopwatch.StartNew();

    /// <summary>Simulation thread: an NPC of the gridbot type was spawned; it wears a design (named, or one at random).
    /// armed: a hostile one (an NPC Spawner's): its weapons' ammo topped up. The player's (allies) and the
    /// showcase's keep what their blueprint holds: the player's own NPCs need their own ammo.</summary>
    internal static void Attach(Entity npc, string designName = null, bool ally = false, bool armed = false)
    {
        if (npc == null || Designs.IsEmpty) return;
        Design d = null;
        if (designName != null && !Designs.TryGetValue(designName, out d)) OneOffs.TryRemove(designName, out d);   // (a rebuilt bot's own)
        d ??= Designs.Values.ElementAt(Rng.Next(Designs.Count));
        PuppetNpcs[npc] = 0;   // (it never speaks: BodyBarkPatch)
        if (d.Bundle != null)
        {
            var nb = new Body { Design = d, Npc = npc, Ally = ally, Armed = armed && !ally, RigTag = d.RigTag, RigKept = d.RigKept, JobTag = d.JobTag };
            nb.Prog = ally ? ProgramFor(d.Name, d.JobTag, d.Prog) : new MechProgram();   // (its program: its own from before, its tag's, its design's default; a hostile's: as new)
            if (designName != null) foreach (var r in Reseats) if (r.Key == designName && r.Body == null) r.Body = nb;   // (a pilot kept seated: this is their new body)
            BodyQueue.Enqueue(nb);
            ModLog.Write($"grid npcs: a '{d.Name}' NPC is up (real body{(ally ? ", the player's ally" : "")})");
            return;
        }
        Puppets[npc] = new Puppet { Design = d, Npc = npc, At = npc.Data.GetWorldTransform() };
        ModLog.Write($"grid npcs: a '{d.Name}' NPC is up (drawn)");
    }

    static void TickPuppetsServer()
    {
        foreach (var p in Puppets.Values)
        {
            try
            {
                if (p.Npc.Scene == null) { lock (p.Gate) p.Gone = true; continue; }
                var wt = p.Npc.Data.GetWorldTransform();
                bool alive = p.Npc.TryGet<CharacterLifeComponent>()?.IsAlive ?? false;
                double t = ServerClock.Elapsed.TotalSeconds;
                lock (p.Gate)
                {
                    if (p.SampleT < 0) { p.SamplePos = wt.Position; p.SampleT = t; }
                    else if (t - p.SampleT >= 0.1)   // speed over a tenth of a second, so one frame's jitter doesn't count
                    {
                        double v = (wt.Position - p.SamplePos).Length() / (t - p.SampleT);
                        p.Speed = v > 160 ? 0 : v;    // faster than any walk: placed, not walking
                        p.SamplePos = wt.Position; p.SampleT = t;
                    }
                    p.At = wt; p.Alive = alive; p.Stamp++;
                }
            }
            catch (NullReferenceException) { lock (p.Gate) p.Gone = true; }
        }
    }

    // ================= bodies: an NPC whose body is real grids (simulation thread) =================
    sealed partial class Body   // (parked and flying: GridNpcFlight.cs)
    {
        public Design Design; public Entity Npc;
        public Entity[] Grids; public Entity Main; public PartRec[] Parts; public Matrix[] RestM; public float[] Sign;
        public long SpawnFrame; public bool Spawned, Ready, Released; public int InitialBlocks;
        public double DiedAt = -1, LastT = -1, Phase, Amp, Speed, SampleT = -1; public Vector3D SamplePos;
        public MechanicalBlockComponent[] Joints; public bool[] Detached;     // each part's joint to its parent; limbs that fell off
        public int[] BrokenFor;                                              // frames each part's joint has looked broken in a row
        public float InitialHealth, MaxNpcHealth, InitialTorso; public int InitialCount, InitialTorsoCount; public int[] InitPartCount;
        public WorldTransform? DownAt;                                      // where it lay down (legless): it stays as it fell
        public bool ReachLogged;
        public readonly Dictionary<Entity, double> Attackers = new();   // who fired at it lately (a character, a body's NPC, a grid), when
        public double ThreatLoggedAt, TouchLoggedAt;
        public double AcquiredAt, HoldLoggedAt, OnSince, YawT; public float Yaw; public Vector3 Heading; public bool Turning; public Vector3 Look = Vector3.Forward;   // when it saw its target; the body's turn from the NPC's facing; where its head looks
        public Entity Target; public long TargetFrame = -1000;                // what its guns aim at: a character, or a grid
        public Entity TargetBlock;                                            // (a grid: the block aimed at)
        public bool TargetSeen; public double TargetSince, ProgressAt; public float TargetLeft = -1;
        public Vector3 TargetVel; public Vector3D LastAimAt; public double LastAimT; public Entity LastAimTarget;   // how the target moves (smoothed)
        public readonly Dictionary<Entity, double> Ignored = new();          // targets it gave up on (no progress), until when
        // the main gun: a weapon block on an arm, aimed and fired as the NPC aims and fires its own (hidden) rifle
        public ProjectileWeaponBaseComponent Rifle; public Entity RifleEntity;
        public List<GunArm> GunArms = new();   // every arm with a fixed weapon block (gatling, rocket launcher): aimed and fired
        public bool UsedAnim; public AnimFrame SmoothAnim;
        public bool TrailLogged, BoostLogged, NoGyroLogged; public double NoGyroToldAt = -100;
        public bool WarpIn;                    // warped while powered on: flies together where it arrived (its next step)
        public float WalkSpd, RunSpd, GaitW;   // its walk and run speeds (its gaits banded by them); how far its gait is played now
        public AnimFrame StandFrame; public bool StandLegsLogged;   // its NPC standing (for its legs after a landing)
        // the NPC's own gait, one whole cycle of each (walk, run, sprint), played back at the body's own pace
        public readonly Gait[] Gaits = new Gait[3];
        public readonly List<(double t, AnimFrame f)> GaitRec = new(); public double GaitRecStart = -1, LastAnimT = -1; public float LastSwing; public int GaitBand = -1;
        // its NPC's sideways steps (strafing), to its left and right, learned as its walk is
        public readonly Gait[] Strafes = new Gait[2]; public int Side = -1;   // the side it steps to now (0 left, 1 right; -1 not sideways)
        // turning on the spot: its heading's turn rate (+ left, smoothed), the side its feet step round to, the legs' pace
        public Vector3 LastHeading; public float TurnRate; public int TurnSide = -1; public double LegSpeed; public bool TurnStepLogged, PilotSideLogged;
        public readonly List<(double t, AnimFrame f)> StrafeRec = new(); public double StrafeRecStart = -1; public float LastLat, LatMean; public int StrafeRecSide = -1;
        public Vector3 ClearOffset; public Vector3[][] PartPoints;   // the body slid aside so no block is in its NPC's place
        public string EndReason = "?";
        public bool Ally;   // made by the player: fights for them (its gun aims at hostiles only)
        public bool Armed;  // a hostile one, spawned by an NPC Spawner: its weapons' ammo topped up (Attach)
        public bool Legless; public double LeglessAt; public float Drop;   // both legs shot off: it lies where it fell, still shooting
        public bool FastLogged; public double ReadyAt;
        public float TopSpeed = 6f, GroundJog;   // its fastest (Shift) ground speed; its NPC's ground speed multiplier for it (0: the game's)
        // backing away from a target too close for its guns (its own AI rests meanwhile: the mod walks it, facing the
        // target); which way it moves as it faces (backwards: its walk plays backwards; any way but ahead: not learned)
        public bool ThroughLogged;
        public bool BackingOff, Backward, OffAxis; public Entity BackOffFrom; public float BackOffTurn, BackOffCheckD, BackOffFar; public int BackOffTries;
        public double BackOffAt, BackOffNext, BackOffCheckT, BackOffOnT = -1, BackOffLoggedAt = -100, BackOffEndLoggedAt = -100;
        // legless, lying where it fell: settled onto the ground as it is there (tipped along a slope, lowered or raised)
        public double SettleT = -100; public Quaternion SettleWantTilt = Quaternion.Identity, SettleTilt = Quaternion.Identity;
        public float SettleWantDrop, SettleDrop; public Vector3 SettlePivot; public bool SettleLogged;
        // how fast each joint turns (its part against the one it hangs from): its hinge's or rotor's moving sound plays
        public Quaternion[] JointPrev; public float[] JointSpeed; public bool[] JointOn, JointSeen;
        public int HeadPart = -1, TopPart; public Vector3 HeadLocal, TopLocal;
        public bool[] Lower, Boundary; public Vector3? WaistAt;   // its hips and legs; their joint to the torso (its waist)
        public float Twist, TwistVel;                              // how far its torso is turned on its waist (+ to the left), how fast
        public float ClashBias; public double ClashAt = -100; public bool ClashBiasLogged;   // turned further its gun's way: its arm met its torso
        public float LegYaw; public bool LegYawLogged;            // its hips and legs turned toward where it walks (+ to the left)
        // a player at the controls (sitting in its cockpit): they walk it, aim it and fire its guns
        public SeatComponent Seat; public int SeatPart = -1; public Entity Pilot; public bool Piloted;
        public bool ArmsDownLogged;   // piloted: arms whose gun or tool isn't picked hang at its sides
        public bool LimpLogged, LimpWalkLogged;   // those arms swing limp, as free arms (Limp): in flight, walking
        public HashSet<Entity> PilotGuns; public bool PilotNoGunLogged;   // the blocks the pilot's picked hotbar slot works (null: none)
        public Vector3D? PilotAim; public bool PilotFire, PilotMoving, PilotMoveLogged, PilotFireLogged, PilotSpeedLogged; public string PilotLogged; public Vector3D PilotDest; public float StickMax = 0.4f, SprintStick = 0.4f, WalkStick = 0.2f; public bool PilotRunLogged, ReticleHitLogged;
        public long PilotMoveFrame; public Vector3 PilotMoveDir;
        public Vector3D? PilotReticle;   // the reticle's own point: the body turns to face it, as a ship's gyros do (PilotAim: what the guns close in on)
        public Vector3? PilotUp;         // in gyro flight, where the pilot's reticle wants the body's top (Q/E roll it, as a ship's)
        public Vector3D? PilotEye;       // where the pilot looks from (their camera): in gyro flight the body turns along their look, not toward the reticle's point
        public double PhysToggleAt = -100;   // when it last went onto or off the physics near the ground (not again within half a second)
        public int SpawnedCount;
        public int[] Feet; public float FootLift;   // its feet (the last part of each leg); how far it is lifted so none is in the ground
        public Vector3[] TorsoPts; public float TwistReach = 2f;
        public float HeadPitchDown = -0.7f, HeadPitchUp = 0.7f;      // how far its head may tip without going into its torso
        public (Vector3 lo, Vector3 hi)[] TorsoBoxes;   // the torso's blocks as boxes (its grid space): what the arms may not enter
        public float PrevTwist;   // the torso's blocks (its grid space); how far its upper body reaches from the waist   // grids spawned for it (it is set up once they are all joined, or after a while)
        public bool PowerSeenOn, SupplySeenOn, KeepGrids; public WorldTransform LastAt; public List<Entity> Batteries = new();   // its power switch was seen on; powered down (its grids stay); where it last stood
        public Vector3 TorsoLocal;   // the middle of its main grid's blocks (its own grid space): where others aim at it   // where the health bar goes (a point on a grid)
    }

    /// <summary>
    /// An arm that carries weapon blocks (not turrets: those aim by themselves): it turns at its shoulder so its first
    /// weapon's barrel points at the target, and all its weapons fire when the NPC pulls its rifle's trigger.
    /// </summary>
    sealed class GunArm
    {
        public int Shoulder; public HashSet<int> Chain = new(); public Vector3 Barrel0;
        public int Elbow = -1; public HashSet<int> ElbowChain = new();   // its forearm (the part below its shoulder toward its gun) and what hangs from it
        public int[] Joints;   // its joints, from the shoulder (or the hinge piece it hangs from) out to its gun: each turns about its own axis   // barrel direction at rest, design space
        // a gun held across the hand (its barrel well off the arm's own line: a rocket launcher on its side mount, say) isn't
        // aimed by swinging the whole arm (that holds the arm out sideways): the arm hangs, a little bent, and the hand
        // (the gun's own part, Wrist) turns at its joint to aim, the arm swung forward as it aims up
        public bool Across; public float MountDeg;
        public int Wrist = -1;
        // the turn from rest to its ready pose (barrel ahead, the arm natural) at the joint that aims: the shoulder, the
        // elbow (a player at the controls), the wrist (a gun held across the hand)
        public Matrix ShoulderReady = Matrix.Identity, ElbowReady = Matrix.Identity, WristReady = Matrix.Identity;
        // (how far it is from its aim, whether it has one to turn to; kept off it by its own torso since when, and let
        // through it: the torso's touch never keeps a gun off its target for long)
        public float AimOff; public bool WantsAim, Through; public float Blocked, ClearT;
        public List<(ProjectileWeaponBaseComponent Weapon, int Part)> Weapons = new();
        public List<ArmTool> Tools = new();   // its tool blocks (grinders, welders, drills: GridNpcTools.cs)
        public Entity Gravity; public int GravityPart = -1;   // a Ship Gravity Wave Gun on it (freight: GridNpcFreight.cs)
        public List<HandGear> Gears = new();   // its hand landing gears (GridNpcGears.cs)
        public bool Firing;
        public float Speed;   // how fast it is turning (rad/s): it eases in and out
        public string Name;
        public Vector3 Aim = Vector3.Forward, PrevAim = Vector3.Forward;
        public int BarrelPart = -1;   // the part whose block gave Barrel0 (its barrel as posed: a limp arm's aim)
        public bool Limp; public float LimpW;   // swinging as a free arm (nothing to aim at: Limp); 0 aimed .. 1 limp, eased
        public (int part, Vector3 local, float rest)[] Pts;   // its blocks, and how close each comes to the torso at rest
        public int[] TorsoNear;                               // the torso's blocks it may meet (those by its shoulder joint left out)
        public bool TouchDetailLogged;
        public int FdkLead = -1; public HashSet<int> FdkChain; public bool FdkLogged;   // its hand and the rest of it, aimed by its hand (GridNpcFdk.cs)
        public float Reach = 3f;                              // how far its blocks reach from its shoulder
        public Vector3 Bias;   // the turn it has learned to add (axis * angle, the NPC's frame): its barrel's own small offset   // where it points now (the NPC's frame): it turns toward its target at a steady pace
    }

    /// <summary>
    /// How a gun arm is posed this moment (PoseM): Part turns like a turret (from its Ready pose) so the barrel points
    /// along Dir (the NPC's frame); Chain (below the arm's top) holds still unless named here; Hang, a shoulder that hangs
    /// down beside the body, swung forward by Swing (radians, + forward and up); Elbow bent forward by Bend.
    /// </summary>
    sealed class ArmAim
    {
        public int Part; public HashSet<int> Chain; public Vector3 Barrel0, Dir;
        public Matrix Ready = Matrix.Identity;
        public int Hang = -1; public float Swing;
        public int Elbow = -1; public float Bend;
        // forward dynamic kinematics (GridNpcFdk.cs): Part is the arm's hand, turned from how the arm's "aim" clip poses
        // what it carries (BarrelPart: the gun's own part); Of: its arm
        public bool Fdk; public int BarrelPart = -1; public GunArm Of;
    }

    /// <summary>Is this the aim of this arm?</summary>
    static bool AimIs(ArmAim x, GunArm a) => x.Of != null ? ReferenceEquals(x.Of, a) : x.Part == a.Shoulder || x.Part == a.Elbow || x.Part == a.Wrist;

    /// <summary>Where a live body NPC stands and where its head is (world), for the client: the health bar goes there.</summary>
    sealed record BodyView(Vector3D Npc, Vector3D Head);
    static readonly ConcurrentDictionary<Entity, BodyView> Views = new();

    /// <summary>A wreck's grids waiting to be removed, one at a time (each after the one before it is gone).</summary>
    static readonly List<(Entity grid, long due)> Dying = new();
    static readonly HashSet<string> FaultsLogged = new();

    /// <summary>
    /// The invisible NPCs inside live bodies: shots and blasts that reach the small character itself do nothing (the body's
    /// blocks are its hit box); only the damage the mod passes on from the blocks counts (LinkDamage).
    /// </summary>
    static readonly ConcurrentDictionary<Entity, byte> Shielded = new();
    [ThreadStatic] static bool _linkDamage;
    internal static bool BlocksDamage(Entity character) => !_linkDamage && character != null && Shielded.ContainsKey(character);

    static void LinkDamage(Action hit)
    {
        _linkDamage = true;
        try { hit(); } finally { _linkDamage = false; }
    }
    static readonly List<Body> Bodies = new();
    static readonly HashSet<Entity> BodyGrids = new();                 // every grid of a live body (never captured)

    static readonly Dictionary<string, long> LastCapture = new(StringComparer.OrdinalIgnoreCase);
    static readonly Queue<Body> BodyQueue = new();
    static long _frame;
    static bool _parkErrLogged, _flightErrLogged, _brainErrLogged;
    static volatile bool _clearBodies;

    static void TickBodies(Session server)
    {
        if (_clearBodies) { Machines.Clear(); while (MachinePicks.TryDequeue(out _)) { } _machinesT = -1; }   // (the world closed: its machines too, RigMachines.cs)
        if (_clearBodies) { _clearBodies = false; EarlyClear(); PendingSim.Clear(); PasteSeenOff.Clear(); PasteWhy.Clear(); HeldAt.Clear(); _scansThisWorld = 0; Bodies.Clear(); BodyQueue.Clear(); BodyGrids.Clear(); LastCapture.Clear(); RifleTriggers.Clear(); Dying.Clear(); Views.Clear(); Sleepers.Clear(); SeatGrids.Clear(); PilotedSeats.Clear(); PilotInputs.Clear(); GyroMarks.Clear(); Shielded.Clear(); Anims.Clear(); OwnLayers.Clear(); PuppetNpcs.Clear(); BodyGridSpots.Clear(); JointSounds.Clear(); Assemblies.Clear(); Assembling.Clear(); Reseats.Clear(); SeatHeld.Clear(); LateDeletes.Clear(); Pins.Clear(); SwitchedOffSeen.Clear(); Revivals.Clear(); Revived.Clear(); _earlySkip.Clear(); _earlyHeld.Clear(); _deferred.Clear(); _deferredGrids.Clear(); _earlyMains.Clear(); _earlyTicks = 0; _earlyLogged = false; BodiesPcu = 0; ParkedNpcs.Clear(); SeatGridNpcs.Clear(); ParkPresses.Clear(); ParkFeetAsked.Clear(); WreckLocks.Clear(); DyingWaits.Clear(); WreckClears.Clear(); Imports.Clear(); BrainlessNpcs.Clear(); GkForget(); }   // the world closed: the game removed them
        ReadGearPresses();
        try { PendingSimTick(); } catch (Exception e) { ModLog.Error("grid npcs: giving a part back to the physics", e); PendingSim.Clear(); }
        RemoveDying(server);
        ClearWrecks(server);   // (wrecks whose time has come: GridNpcRevive.cs)
        ImportTick(server);    // (game blueprints being read as designs: GridNpcImport.cs)
        RigPublish(server, ServerClock.Elapsed.TotalSeconds);   // (the rig editor's view, while it is open)
        ShareBodiesWithGravityGun();
        try { ApplyParkLooks(server); } catch (Exception e) { ModLog.Error("grid npcs: parking the body looked at", e); }
        try { ApplyThrusterSwitches(); } catch (Exception e) { ModLog.Error("grid npcs: switching a body's thrusters", e); }
        if ((GhostBodies || WalkCollides) && _frame % 5 == 0) FixStrayGhosts(server);
        try { GkTick(server); } catch (Exception e) { ModLog.Error("rig editor (GK): its tick", e); }   // (the rig editor's GK mode: a real copy on the game's physics, GridNpcGk.cs)
        while (BodyQueue.Count > 0)
        {
            var b = BodyQueue.Dequeue();
            try
            {
                if (SpawnBody(server, b)) Bodies.Add(b);
                else ModLog.Write($"grid npcs: '{b.Design.Name}' body could not be spawned");
            }
            catch (Exception e) { ModLog.Error($"grid npc body '{b.Design.Name}'", e); }
        }
        _hostileBodies = Bodies.Count(x => !x.Ally && !x.Released) + BodyQueue.Count(x => !x.Ally);
        for (int i = Bodies.Count - 1; i >= 0; i--)
        {
            var b = Bodies[i];
            bool keep;
            try { keep = DriveBody(server, b); }
            catch (Exception e)
            {
                // a fault in one tick doesn't end the body: it is logged (once per kind) and the body carries on
                if (FaultsLogged.Add(e.GetType().Name + e.StackTrace?.Split('\n').FirstOrDefault())) ModLog.Error("grid npc body tick", e);
                keep = true;
            }
            if (!keep)
            {
                ModLog.Write($"grid npcs: a '{b.Design.Name}' body is {(b.KeepGrids ? "an NPC no more" : "removed")} ({b.EndReason})");
                StopFlying(b);   // (its thrusters' flames out: its grids may be a player's grid now)
                try { EndGears(b); } catch (Exception e) { ModLog.Error("grid npc: its landing gears (ending)", e); }
                try { DropWalkGroup(b); } catch { }   // (its grids an ordinary grid again: they hit each other again)
                if (!b.KeepGrids) DeleteBody(server, b);
                Bodies.RemoveAt(i);
            }
        }
    }

    /// <summary>The design's bundle spawned as real grids above the NPC, kinematic (moved by the mod, not by physics).</summary>
    static bool SpawnBody(Session server, Body b)
    {
        var spawner = server.TryGet<IEntitySpawner>();
        if (spawner == null || b.Npc.Scene == null) return false;
        var bundle = b.Design.Bundle.Read();   // read like a blueprint paste: fresh entities for this body
        // the body is the NPC's from the start (its side in fights, its PCU): every grid and block in the bundle
        var npcOwner = Find<OwnershipComponent>(b.Npc)?.Owner;
        if (npcOwner.HasValue)
            foreach (var ob in bundle.Builders)
                if (ob != null && ob.Has<OwnershipComponent>()) ob.OB<OwnershipComponent, OwnershipObjectBuilder>().Owner = npcOwner.Value;
        // its landing gears start unlocked: a body saved with its feet locked (parked on a deck, then powered down) kept
        // that lock in its blueprint, and the new body's feet locked onto the deck where they were spawned, high above the
        // NPC; posed onto it a moment later, they were held back and it stood up clumped into a ball
        int gearLocks = 0;
        foreach (var ob in bundle.Builders)
            if (ob != null && ob.Has<MagneticBlockComponent>())
            {
                var mob = ob.OB<MagneticBlockComponent, MagneticBlockObjectBuilder>();
                if (mob.LockedEntity != null) gearLocks++;
                mob.LockedEntity = null; mob.ReadyToLockEntity = null;
            }
        if (gearLocks > 0) ModLog.Write($"grid npcs: '{b.Design.Name}''s blueprint had {gearLocks} landing gear(s) locked: its body is spawned with them let go");
        var roots = bundle.RootBuilders;
        if (roots.Length == 0) return false;
        var npcWT = b.Npc.Data.GetWorldTransform();
        var up = Vector3.Transform(Vector3.Up, npcWT.Orientation);
        var baseWT = roots[0].GetWorldTransform();
        // spawned high above the NPC, as captured, out of everyone's way until it is posed on the NPC a moment later
        var hold = new WorldTransform(npcWT.Position + (Vector3D)(up * (b.Design.Height + 6f)), baseWT.Orientation);
        for (int i = 0; i < roots.Length; i++)
        {
            var r = WorldTransform.GetRelativeTransform(roots[i].GetWorldTransform(), baseWT);
            roots[i].GetWorldTransform() = new RelativeTransform((Vector3)r.Position, r.Orientation) * hold;
            var gb = new GridBuilder(server, roots[i]);
            gb.SetMotionType(BodyArgs.Motion.Dynamic);
            // (never with a speed its blueprint was taken at: a body saved on the move was spawned moving)
            gb.SetLinearVelocity(Vector3.Zero); gb.SetAngularVelocity(Vector3.Zero);
        }
        var ents = spawner.SpawnBundle(bundle);
        b.Grids = ents.Where(e => e.TryGet<CubeGridComponent>() != null).ToArray();
        if (b.Grids.Length == 0) return false;
        // its main grid: the one named as a body's main grid is (NPC: ..., or ... (powered down) for a rebuilt bot; a
        // freshly saved blueprint needn't list it first), else the first
        b.Main = b.Grids.FirstOrDefault(g =>
        {
            var n = g.TryGet<CubeGridComponent>()?.DisplayName.ToString() ?? "";
            return n.TrimStart().StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) || n.EndsWith(PoweredDownSuffix, StringComparison.Ordinal) || n.EndsWith(" (body)", StringComparison.Ordinal);
        }) ?? b.Grids[0];
        b.SpawnedCount = b.Grids.Length;
        // a body is not a request to make an NPC: the main grid loses the NPC: prefix (limbs keep their names, which say
        // what they are)
        // (its own animations' and program's tags in it too: a body saved with the world comes back with them, GridNpcRevive.cs)
        try { b.Main.TryGet<CubeGridComponent>().DisplayName = new Keen.VRage.Library.Localization.LocalizableText(RigNameOf(b) + JobSuffix(b) + " (body)"); } catch { }
        foreach (var g in b.Grids) { OffPhysics(g, still: false); BodyGrids.Add(g); }   // kinematic: the mod moves it
        if (GhostBodies) foreach (var g in b.Grids) ToGhostLayer(server, g);
        Pin(server, b.Grids);   // the game's trash removal never takes it (GridNpcTrash.cs)
        b.SpawnFrame = _frame; b.Spawned = true;
        ModLog.Write($"grid npcs: '{b.Design.Name}' body spawned: {b.Grids.Length} grid(s)");
        return true;
    }

    /// <summary>One tick of one body. False when it is finished (NPC gone, or its wreck has lain long enough).</summary>
    static bool DriveBody(Session server, Body b)
    {
        double now = ServerClock.Elapsed.TotalSeconds;
        if (b.Npc.Scene == null) { b.EndReason = "its NPC left the world"; return false; }
        bool alive = b.Npc.TryGet<CharacterLifeComponent>()?.IsAlive ?? false;
        if (!alive)
        {
            // down: the body becomes a real wreck the game's physics drops (its joints go slack), then it is cleared
            if (!b.Released)
            {
                StopFlying(b); Release(b, now);
                // the player's mech destroyed: what is left of it is theirs (as when it powers down), never an NPC's
                if (b.Ally) try { GiveParts(server, b, onlyDetached: false, out _, out _); } catch (Exception e) { ModLog.Error("grid npc: giving a destroyed body's parts to the player", e); }
            }
            if (now - b.DiedAt < WreckLieSeconds) return true;
            b.EndReason = $"its wreck has lain {WreckLieSeconds:0} s"; return false;
        }
        if (!b.Ready)
        {
            // held still while its joints connect: a spawned grid the game made simulated again (as it came into the
            // scene) fell or was pushed by its own thrusters before the body was read, pulling its joints apart
            foreach (var g in b.Grids)
                try { if (g != null && g.Scene != null && g.Data.Has<IsSimulated>() && OffPhysics(g, still: false)) { if (!_resimLogged) { _resimLogged = true; ModLog.Write($"grid npcs: a spawned '{b.Design.Name}' body's grid was simulated again by the game: held still until it is ready"); } } } catch { }
            if (_frame - b.SpawnFrame < 10) return true;   // the spawned grids settle their joints first
            if (!Live(b.Main)) { b.EndReason = "its main grid was gone before it was ready"; return false; }
            if (b.SpawnedCount > 1 && _frame - b.SpawnFrame < 180)
            {
                int joined;
                try { joined = Analyze(server, b.Main, b.Design.Name).order.Count; } catch { joined = 0; }
                if (joined < b.SpawnedCount) return true;   // its joints are still connecting
                if (_frame - b.SpawnFrame > 15) ModLog.Write($"grid npcs: a '{b.Design.Name}' body is joined up ({joined} grid(s), {_frame - b.SpawnFrame} ticks after spawning)");
            }
            if (!MakeReady(server, b)) { b.EndReason = "its main grid was gone before it was ready"; return false; }
        }
        if (b.RobotKind == null) try { RobotKindOf(b); } catch (Exception e) { b.RobotKind = ""; ModLog.Error("grid npc: what carries a robot", e); }   // (no legs: a robot, GridNpcRig.cs)

        // warped while powered on, through a portal: drawn into it here first (GridNpcPortal.cs)
        if (b.WarpOutTo.HasValue)
        {
            try { if (WarpOutStart(server, b, now)) { b.EndReason = "warped: drawn into its portal"; return false; } }
            catch (Exception e) { ModLog.Error("grid npc: a mech drawn into its warp portal", e); }
        }
        // warped in by a Grid Warper while powered on: it flies together where it arrived (GridNpcWarp.cs)
        if (b.WarpIn)
        {
            b.WarpIn = false;
            try { if (WarpInAssemble(server, b, now)) { b.EndReason = "warped in: it flies together where it arrived"; return false; } }
            catch (Exception e) { ModLog.Error("grid npc: a warped mech flying together", e); }
        }

        // its power switched off (the cockpit's power toggle, or the control panel), or its batteries shot off, switched off or
        // run flat: it stops being an NPC and becomes the player's grid, to build on (one of their own, or a hostile one
        // they have taken that way); switched back on, it is an NPC again, theirs (WakeUp). Every frame, before its joints
        // are looked at: a battery switched off powers it down at once (checked every 15 frames, a rebuilt bot's joints all
        // let go in between and its limbs fell, before it powered down)
        // designated a regular grid (the rig editor): powered down for good, its NPC gone, its name plain (no mech's any
        // more: the mech side never looks at it again), and taken as a machine: its joints animated by hand (RigMachines.cs)
        if (b.MakeRegular)
        {
            b.MakeRegular = false;
            try
            {
                string plain = b.Design.Name;
                PowerDown(server, b, now, quiet: true);
                Sleepers.Remove(b.Main);
                try { b.Main.TryGet<CubeGridComponent>().DisplayName = new Keen.VRage.Library.Localization.LocalizableText(plain); } catch { }
                MachinePicks.Enqueue(b.Main);
                Notices.Enqueue($"'{Hud.Name(plain)}' is a regular grid now");
                ModLog.Write($"grid npcs: a '{plain}' is designated a regular grid: powered down for good, named '{plain}', its joints animated by hand from now");
                b.EndReason = "designated a regular grid: its hinges, rotors and pistons are animated by hand now"; return false;
            }
            catch (Exception e) { ModLog.Error("grid npc: making it a regular grid", e); }
        }
        // designated a mech or robot (the rig editor): powered down with its grid left on, so it is woken again in two
        // seconds and stands up as the new one
        if (b.Redesignate)
        {
            b.Redesignate = false;
            try
            {
                PowerDown(server, b, now, quiet: true);
                ModLog.Write($"grid npcs: a '{b.Design.Name}' is powered down to stand up again as a {RigOf(b.Design.Name)?.Kind ?? "mech"} (its grid left on: woken in two seconds)");
                b.EndReason = "designated a mech or robot: powered down to stand up again as one"; return false;
            }
            catch (Exception e) { ModLog.Error("grid npc: designating it", e); }
        }
        {
            bool switchOn = PowerOn(b), supplied = BatteriesWork(b.Batteries);
            if (switchOn) b.PowerSeenOn = true;
            if (supplied) b.SupplySeenOn = true;
            // (lost only once it has stayed lost: its switch a quarter second, its batteries a second and a half. A new
            // body's batteries read as not working for a moment a third of a second after it stood, and it was powered
            // down again in the middle of its pilot's move into it)
            bool offNow = b.PowerSeenOn && !switchOn, dryNow = b.SupplySeenOn && b.Batteries.Count > 0 && !supplied;
            if (!offNow) b.PowerLostAt = -1; else if (b.PowerLostAt < 0) b.PowerLostAt = now;
            if (!dryNow) b.SupplyLostAt = -1; else if (b.SupplyLostAt < 0) b.SupplyLostAt = now;
            if ((offNow && now - b.PowerLostAt >= 0.25) || (dryNow && now - b.SupplyLostAt >= 1.5))
            {
                ModLog.Write($"grid npcs: a '{b.Design.Name}' loses its power ({(!switchOn ? "switched off" : "its batteries are gone, off or empty")})");
                try
                {
                    PowerDown(server, b, now);
                    if (!switchOn) BatteriesOff(b);   // (switched off by its player: its batteries too; GridNpcSteady.cs)
                    b.EndReason = "powered down: its grids are the player's to build on"; return false;
                }
                catch (Exception e) { ModLog.Error("grid npc: powering down", e); b.PowerSeenOn = false; }
            }
        }

        // limbs whose joint was shot off (or whose grid is gone) leave the body: the game's physics drops them. Only a break
        // that lasts (3 frames in a row: not a moment the game is changing a block), and the first ones say why
        for (int i = 1; i < b.Parts.Length; i++)
        {
            if (b.Detached[i]) continue;
            var j = b.Joints[i];
            string why = !Live(b.Grids[i]) ? "its grid is gone" : j == null ? "no joint" : !Live(j.Entity) ? "its joint block is gone" : !j.IsConnected ? "its joint let go" : null;
            if (why == null) { b.BrokenFor[i] = 0; continue; }
            if (++b.BrokenFor[i] < 3) continue;
            if (_breaksLogged < 12)
            {
                _breaksLogged++;
                string power = "?";
                try { power = $"switch {(PowerOn(b) ? "on" : "off")}, batteries {(BatteriesWork(b.Batteries) ? "working" : "not working")}"; } catch { }
                ModLog.Write($"grid npcs: a '{b.Design.Name}''s {Role(b.Parts[i])} comes off: {why} ({j?.GetType().Name ?? "-"}; {power})");
            }
            Detach(b, i);
            if (b.Ally) GiveParts(server, b, onlyDetached: true, out _, out _);   // (the player's mech: what falls off it is theirs to build on)
        }

        // both legs gone: it can't walk any more. It goes down where it stands and stays there; the NPC lives on, so its
        // AI still picks targets and pulls the trigger, and the gun arm still aims and fires
        if (!b.Legless && LegsGone(b)) Cripple(b, now);

        // the body is the hit box: the NPC's health follows the body's block health (limbs that fell off count as lost);
        // a body mostly shot away kills the NPC
        if (_frame % 10 == 0)
        {
            var life = b.Npc.TryGet<CharacterLifeComponent>();
            float frac = Wholeness(b, out float torsoLeft);
            if (life != null && life.IsAlive)
            {
                // the health bar is how much of the body is left, empty when it is down to a fifth (or its torso to a
                // quarter): then it is dead
                // (curved: the first blocks lost already show; every block lost costs more than its share)
                float target = b.MaxNpcHealth * MathF.Pow(Math.Clamp((frac - DeadBelow) / (1 - DeadBelow), 0, 1), 1.7f);
                // a hostile body that can neither walk (its legs gone) nor fire (no gun left on it) is no NPC any more: it
                // is a wreck, handed back to the game's physics like any other. The player's own is never ended for that:
                // it lies where it fell, switched on, until they power it down, build its legs again and power it back
                bool helpless = !b.Ally && b.Legless && !CanFire(b) && !CanFireBody(b) && !CanTool(b) && !HasSwingBlade(b);   // (a gun on its torso, legs or head, or a turret, still fights)
                if (frac <= DeadBelow || torsoLeft <= TorsoDeadBelow || helpless)
                {
                    ModLog.Write($"grid npcs: a '{b.Design.Name}' is {(helpless ? "helpless (no legs, no gun left)" : "wrecked")} ({frac:P0} of the body, {torsoLeft:P0} of its torso left): it goes down");
                    Shielded.TryRemove(b.Npc, out _);   // down for good: nothing to hold back any more
                    LinkDamage(() => life.DoDamage(life.Health + 1f, WeaponDamage(), null, ignoreCreative: true));
                    life.RequestDeath();
                }
                else if (life.Health > target + 0.5f) LinkDamage(() => life.DoDamage(life.Health - target, WeaponDamage(), null, ignoreCreative: true));
            }
        }

        if (b.Ally && b.Seat != null && b.SeatPart >= 0 && !b.Detached[b.SeatPart] && Live(b.Grids[b.SeatPart])) SeatGrids[b.Npc] = b.Grids[b.SeatPart].Data.GetWorldTransform().Position;
        else SeatGrids.TryRemove(b.Npc, out _);
        if (_frame % 10 == 0) try { KeepGroundPace(b); } catch (Exception e) { if (!_paceErrLogged) { _paceErrLogged = true; ModLog.Error("grid npc: its ground pace", e); } }
        if (_frame % 30 == 0) try { SafeFromOwnMotion(b); } catch (Exception e) { if (!_safeErrLogged) { _safeErrLogged = true; ModLog.Error("grid npc: its impact safe speed", e); } }
        if (_frame % 120 == 0) try { KeepBodyName(b); } catch { }   // (its tags in its main grid's name: GridNpcRevive.cs)
        ScriptTick(b, now);   // (what each of its Mecha Brains runs: GridNpcScripts.cs)
        try { UpdateBrain(b, now); } catch (Exception e) { if (!_brainErrLogged) { _brainErrLogged = true; ModLog.Error("grid npc: its Mecha Brain", e); } }   // (none working: it stands by, GridNpcBrain.cs)
        try { UpdatePark(server, b, now); } catch (Exception e) { if (!_parkErrLogged) { _parkErrLogged = true; ModLog.Error("grid npc: parked", e); } }
        try { UpdatePilot(server, b, now); } catch (Exception e) { if (!_pilotErrLogged) { _pilotErrLogged = true; ModLog.Error("grid npc pilot", e); } }
        try { CustomDrive(server, b, now); } catch (Exception e) { if (!_customDriveErrLogged) { _customDriveErrLogged = true; ModLog.Error("grid npc: a custom state moving it", e); } }   // (a custom state acting as a state: GridNpcCustom.cs)
        try { UpdateBackOff(server, b, now); } catch (Exception e) { if (!_backOffErrLogged) { _backOffErrLogged = true; ModLog.Error("grid npc: backing away", e); } }
        try { UpdateCloseIn(server, b, now); } catch (Exception e) { if (!_toolErrLogged) { _toolErrLogged = true; ModLog.Error("grid npc: walking up to its target", e); } }
        try { UpdateFlight(server, b, now); } catch (Exception e) { if (!_flightErrLogged) { _flightErrLogged = true; ModLog.Error("grid npc: flying", e); } }
        // on its feet on a loose grid (a ship, moving or not): its NPC held to that deck (GridNpcDeck.cs)
        try { DeckTick(server, b, now); } catch (Exception e) { if (!_deckErrLogged) { _deckErrLogged = true; ModLog.Error("grid npc: on a deck", e); } }
        // what ties it to anything else (a locked landing gear, a connected connector): noted, and a ride that was to end
        // ends once it is free (GridNpcTies.cs); its connectors dock and undock (GridNpcConnectors.cs)
        try { TiesTick(b, now); } catch (Exception e) { if (!_gearErrLogged) { _gearErrLogged = true; ModLog.Error("grid npc: its locks", e); } }
        try { DockSteerTick(b, now); ConnectorTick(server, b, now); } catch (Exception e) { if (!_dockErrLogged) { _dockErrLogged = true; ModLog.Error("grid npc: its connectors", e); } }
        // its landing gears (GridNpcGears.cs): hands held out, locked, let go; parked, its feet locked (on a ship: riding)
        if (b.HandGears.Count > 0 || b.FootGears.Count > 0)
            try { GearTick(server, b, now); } catch (Exception e) { if (!_gearErrLogged) { _gearErrLogged = true; ModLog.Error("grid npc: its landing gears", e); } }
        // in the air its frame is its flight's (its NPC is carried there each step): the body turns as one about its
        // torso, as its flight turns it
        // riding (parked on a ship, its feet locked: GridNpcGears.cs) its frame is its torso's, as the physics moves it
        // its legs gone: its torso is the game's physics' (it falls and lies as that has it), the rest posed on it (GridNpcFallen.cs)
        if (b.Legless) try { FallenTick(server, b, now); } catch (Exception e) { if (!_fallenErrLogged) { _fallenErrLogged = true; ModLog.Error("grid npc: its torso on the physics (legless)", e); } }
        var at = b.Riding ? RideFrame(b) : b.Flying ? new WorldTransform(b.FlyPos, b.FlyRot) : b.Npc.Data.GetWorldTransform();
        if (b.Fallen) at = FallenFrame(b, at);
        // down on the ground (legless, lowered by the mod: no physics to hand it to) the body stays as it fell: the NPC
        // turning to face a target turns only its head and arms (they aim from where it lies)
        else if (b.Legless) { b.DownAt ??= at; at = new WorldTransform(at.Position, b.DownAt.Value.Orientation); }
        else if (!b.Riding && !b.Anchored && !b.Static && !b.RigHold) at = TurnToTarget(b, at, now);   // (its feet locked, or its hand holding on: it doesn't turn)
        at = LeanAboutTorso(b, at);   // (in flight: leaning into it about its torso)
        at = TiltWithGround(b, at);   // (on its own feet: tilted as the ground under them lies: GridNpcGround.cs)
        at = FlipBodyFrame(b, at);    // (its state's clip turned front to back: GridNpcFlip.cs)
        try { SpeedTick(b, at, now); } catch { }   // (the speed its pilot's HUD shows: GridNpcSpeedHud.cs)
        if (b.Flying || b.Riding) { b.Speed = 0; Sampled(b, at.Position, now); }   // (flying, or carried by a ship, isn't walking: its legs don't stride, nothing is learned from it)
        else if (b.SampleT < 0) Sampled(b, at.Position, now);
        else if (now - b.SampleT >= 0.1)
        {
            // along the ground only: falling or rising isn't walking (and isn't anything pushing it)
            // (on a deck that moves: how far it went on the deck, not with it: GridNpcDeck.cs)
            var moved = (Vector3)(at.Position - SampleCarried(b));
            var upv = Vector3.Transform(Vector3.Up, at.Orientation);
            moved -= upv * Vector3.Dot(moved, upv);
            double v = moved.Length() / (now - b.SampleT);
            if (v > b.TopSpeed * 1.3 + 3 && v < 200 && !b.FastLogged && now - b.ReadyAt > 1.5)   // (not while it settles in after spawning)
            {
                b.FastLogged = true;
                ModLog.Write($"grid npcs: a '{b.Design.Name}' NPC moves {v:0.0} m/s (faster than it walks: is something pushing it?)");
            }
            b.Speed = v > Math.Max(15, b.TopSpeed * 1.5 + 5) ? 0 : v;
            // which way it goes as the body faces: backing away, its walk plays backwards (and isn't learned as its walk)
            float along = v > 0.3 && b.Heading != Vector3.Zero && moved.LengthSquared() > 1e-8f ? Vector3.Dot(Vector3.Normalize(moved), b.Heading) : 1f;
            b.Backward = along < -0.5f; b.OffAxis = along < 0.94f;   // (its gait is learned only walking straight ahead)
            // how its puppet moves in its own frame: that, not the way the body faces, is what its animation is (a plain
            // walk ahead, a plain step aside, or a blend): its cycles are learned from the plain ones (GridNpcGaitLoose.cs)
            try
            {
                var nf = Vector3.Transform(Vector3.Forward, b.Npc.Data.GetWorldTransform().Orientation);
                nf -= upv * Vector3.Dot(nf, upv);
                if (v > 0.5 && nf.LengthSquared() > 1e-6f && moved.LengthSquared() > 1e-8f)
                {
                    nf = Vector3.Normalize(nf);
                    var mvN = Vector3.Normalize(moved);
                    float alongN = Vector3.Dot(mvN, nf), latN = Vector3.Dot(mvN, Vector3.Normalize(Vector3.Cross(nf, upv)));
                    b.AnimAlong = alongN; b.AnimAhead = alongN > 0.94f;
                    b.AnimSide = MathF.Abs(alongN) < 0.3f && MathF.Abs(latN) > 0.9f ? (latN > 0 ? 1 : 0) : -1;
                }
                else { b.AnimAlong = 0f; b.AnimAhead = false; b.AnimSide = -1; }
            }
            catch { b.AnimAhead = false; b.AnimSide = -1; }
            // sideways (strafing): which side it steps to, as the body faces (its right: heading x up)
            float lateral = along < 1f && b.Heading != Vector3.Zero ? Vector3.Dot(Vector3.Normalize(moved), Vector3.Normalize(Vector3.Cross(b.Heading, upv))) : 0f;
            b.Side = MathF.Abs(along) < 0.5f && MathF.Abs(lateral) > 0.6f ? (lateral > 0 ? 1 : 0) : -1;
            Sampled(b, at.Position, now);
        }
        double dt = b.LastT > 0 ? Math.Clamp(now - b.LastT, 0, 0.1) : 0;
        b.LastT = now;
        // (never through the ground: GridNpcFallGuard.cs)
        try { if (FallGuard(server, b, at, now)) return true; }   // (set back on the ground: posed there from its next tick)
        catch (Exception e) { if (!_fallErrLogged) { _fallErrLogged = true; ModLog.Error("grid npc: keeping it out of the ground", e); } }
        // piloted: the side it steps to from the pilot's keys, at once (sampled movement came 0.1 s late and only took
        // nearly straight sideways): more aside than ahead or back is a side-step
        if (b.Piloted && !b.Flying && !b.Legless && now - b.PilotMoveT < 0.3 && b.Heading != Vector3.Zero)
        {
            var upP = Vector3.Transform(Vector3.Up, at.Orientation);
            var mv = b.PilotMove - upP * Vector3.Dot(b.PilotMove, upP);
            if (mv.LengthSquared() > 0.04f)
            {
                mv = Vector3.Normalize(mv);
                float al = Vector3.Dot(mv, b.Heading), la = Vector3.Dot(mv, Vector3.Normalize(Vector3.Cross(b.Heading, upP)));
                b.Side = MathF.Abs(la) > MathF.Abs(al) * 1.2f ? (la > 0 ? 1 : 0) : -1;
                b.Backward = b.Side < 0 && al < -0.3f; b.OffAxis = MathF.Abs(la) > 0.2f || al < 0.94f;
                if (b.Side >= 0 && !b.PilotSideLogged) { b.PilotSideLogged = true; ModLog.Write($"grid npcs: the pilot side-steps a '{b.Design.Name}' (its legs step aside as the keys say)"); }
            }
        }
        // turning on the spot its feet step round: its heading's turn rate paces the legs as walking that fast
        // would, its feet stepping toward the turn
        float turnNow = 0f;
        if (!b.Flying && !b.Legless && dt > 1e-4 && b.LastHeading != Vector3.Zero && b.Heading != Vector3.Zero)
        {
            var upT = Vector3.Transform(Vector3.Up, at.Orientation);
            turnNow = MathF.Atan2(Vector3.Dot(upT, Vector3.Cross(b.LastHeading, b.Heading)), Vector3.Dot(b.LastHeading, b.Heading)) / (float)dt;
            if (MathF.Abs(turnNow) > 6f) turnNow = 0f;   // (set facing at once: a jump, not a turn)
        }
        b.LastHeading = b.Flying || b.Legless ? Vector3.Zero : b.Heading;
        b.TurnRate += (turnNow - b.TurnRate) * MathF.Min(1f, (float)dt * 5f);
        double legSpeed = b.Legless ? 0 : b.Speed;
        b.TurnSide = -1;
        if (!b.Legless && !b.Flying && b.Speed < 0.6)
        {
            float rate = MathF.Abs(b.TurnRate);
            float fade = Math.Clamp((rate - 0.08f) / 0.2f, 0f, 1f);
            if (fade > 0f)
            {
                // its feet go round on a circle about as wide as its hips stand apart (at least a third of their height)
                float hipW = 0f;
                foreach (var lp in b.Parts) if (lp.Limb == "leg" && lp.Depth == 1 && lp.Pivot != null) hipW = MathF.Max(hipW, MathF.Abs(lp.Pivot[0]));
                float radius = MathF.Max(hipW, HipHeight(b.Parts) * 0.33f);
                double pace = fade * Math.Clamp(Math.Max(0.9, rate * radius * 1.5), 0, 1.5);
                if (pace > legSpeed) { legSpeed = pace; b.Backward = false; }
                b.TurnSide = b.TurnRate > 0 ? 0 : 1;
                if (!b.TurnStepLogged && fade >= 1f) { b.TurnStepLogged = true; ModLog.Write($"grid npcs: a '{b.Design.Name}' turns on the spot ({rate * 180 / MathF.PI:0} deg/s): its feet step round ({pace:0.0} m/s pace)"); }
            }
        }
        RigDemoPace(b, ref legSpeed);   // (the rig editor plays a state on it, in place)
        b.LegSpeed = legSpeed;
        // piloted at an angle (ahead or back, and aside), its hips and legs turn toward where it goes and stride along it,
        // as a person's do, its torso and cockpit still on the aim; straight sideways it side-steps, as before
        float legYawTo = 0f;
        if (b.Piloted && !b.Flying && !b.Legless && !b.Riding && b.Side < 0 && b.TurnSide < 0 && legSpeed > 0.5 && now - b.PilotMoveT < 0.3 && b.Heading != Vector3.Zero)
        {
            var upY = Vector3.Transform(Vector3.Up, at.Orientation);
            var mvY = b.PilotMove - upY * Vector3.Dot(b.PilotMove, upY);
            if (mvY.LengthSquared() > 0.04f)
            {
                mvY = Vector3.Normalize(mvY);
                float ang = MathF.Atan2(Vector3.Dot(upY, Vector3.Cross(b.Heading, mvY)), Vector3.Dot(b.Heading, mvY));   // + to the left
                if (b.Backward) ang = ang > 0 ? ang - MathF.PI : ang + MathF.PI;   // (backing away: its back toward where it goes)
                legYawTo = Math.Clamp(ang, -MaxLegYaw, MaxLegYaw);
            }
        }
        {
            float fdt = (float)dt;
            b.LegYaw += Math.Clamp((legYawTo - b.LegYaw) * MathF.Min(1f, fdt * 6f), -2.5f * fdt, 2.5f * fdt);
            if (!b.LegYawLogged && MathF.Abs(b.LegYaw) > 0.3f)
            {
                b.LegYawLogged = true;
                ModLog.Write($"grid npcs: a piloted '{b.Design.Name}' walks at an angle ({b.LegYaw * 180 / MathF.PI:0} deg): its hips and legs turn toward where it goes and stride along it ({(b.WaistAt.HasValue ? "on its waist" : "each leg at its hip")}), its torso still on the aim");
            }
        }
        SwayFlight(b, (float)dt);
        Stride(ref b.Phase, ref b.Amp, legSpeed, dt, b.Parts, b.Design.Height, !b.Legless, b.Backward, b.Legs?.StepCap ?? double.MaxValue);
        // its own gait (two or more legs on a side) stepping aside as it moves sideways, eased in and out
        if (b.Legs != null)
        {
            if (b.Side >= 0) b.Legs.SideDir = b.Side == 1 ? 1f : -1f;
            float sideTo = b.Side >= 0 && !b.Flying && !b.Legless ? 1f : 0f;
            b.Legs.SideW += Math.Clamp(sideTo - b.Legs.SideW, -3f * (float)dt, 3f * (float)dt);
        }
        // going down slowly enough that no block moves faster than grids can safely touch the ground (the top of a tall
        // body tipping over travels furthest)
        double fallTime = Math.Max(0.9, b.Design.Height * 1.5 / SafeSpeed);
        double fall = b.Legless && !b.Fallen ? Math.Clamp((now - b.LeglessAt) / fallTime, 0, 1) : 0;   // (on the physics it falls by itself)
        if (b.Legless && _frame % 30 == 0) b.Npc.TryGet<Keen.Game2.Simulation.GameSystems.AI.AIMovementComponent>()?.Stop();
        // a body NPC walks and runs but never crouches (the game's crouch, made this big, throws a leg up in the air):
        // its AI may ask for it (taking cover); it stands straight back up (BodyCrouchPatch stops most of it before then)
        if (Keen.Game2.Simulation.WorldObjects.Characters.EntityCrouchExtensions.IsCrouched(b.Npc))
            Keen.Game2.Simulation.WorldObjects.Characters.EntityCrouchExtensions.SetCrouched(b.Npc, false);

        // the head and legs move the way the NPC itself is animated by the game (walk, run, look), when the client has its
        // animated skeleton (single player and the host); else the mod's own walk cycle
        var anim = Anims.TryGetValue(b.Npc, out var af) && now - af.T < 0.5 && b.Pose.Blend <= 0f ? af : null;   // (in flight its own pose: FlightTurn)
        // (the puppet's steps kept from before, or learned by another body: its own until it has learned them itself)
        if (b.GaitSeed != _puppetGaitsVersion || !_puppetGaitsLoaded) try { SeedGaits(b); } catch (Exception e) { b.GaitSeed = _puppetGaitsVersion; if (!_gaitStoreErrLogged) { _gaitStoreErrLogged = true; ModLog.Error("grid npc: the puppet's kept steps", e); } }
        if (anim != null && anim.T != b.LastAnimT) { b.LastAnimT = anim.T; RecordGait(b, anim); RecordStrafe(b, anim); RecordLoose(b, anim); }
        SavePuppetGaitsIfDue(now);
        // landed from flight, its legs stand as its NPC last stood, not in the game's hard-landing crouch its NPC plays for
        // its first seconds
        if (anim != null && !b.Legless && !b.Flying)
        {
            double since = now - b.LandedAt;
            if (since >= 0 && since < 4.5) anim = StandLegs(b, anim, since < 3 ? 1f : (float)((4.5 - since) / 1.5));
            else if (since > 6 && b.Speed < 0.3 && MathF.Abs(b.TurnRate) < 0.05f) b.StandFrame = anim;
        }
        // walking or running, the legs move as the NPC's own (recorded) gait does, timed by the body's own stride: a
        // step as long as its legs, so a big body strides slowly (and its feet don't skate); standing, as the NPC stands
        if (anim != null && !b.Legless) anim = PaceGait(b, anim);
        // its legs turned toward where it walks with no straight walk learned yet: the mod's own straight stride, not the
        // NPC's own angled one (a player's character walking at an angle plays a blend whose legs step across)
        if (anim != null && b.GaitW <= 0f && MathF.Abs(b.LegYaw) > 0.1f && b.LegSpeed > 0.5) anim = null;
        // a big body with none of its puppet's cycles to play yet (the first second of its first walk): the mod's own
        // stride, a step as long as its legs, not its puppet's steps as they come: a person's pace, several small quick
        // steps to each of its own
        if (anim != null && b.GaitW <= 0f && b.LegSpeed > 0.5 && b.Side < 0 && !b.Legless && BigStride(b)) anim = null;
        if (anim != null) anim = Smooth(b, anim, dt);
        if (anim != null && !b.UsedAnim) { b.UsedAnim = true; ModLog.Write($"grid npcs: a '{b.Design.Name}' walks with the game's own NPC animations (head and legs)"); }

        RelativeTransform[] pose;
        List<ArmAim> aims = null;
        // what the NPC is shooting at: the character its rifle points to (its AI picks and tracks it); where to hit it:
        // its chest, or, if it is a body NPC too, the middle of its body's torso (its own small character takes no hits
        // and stands between its legs)
        var ray = Vector3.Transform(Vector3.Forward, at.Orientation);
        Vector3D? chest = null;
        if (b.Piloted) chest = b.PilotAim;   // a player at the controls: it aims where they aim
        else if (b.Mindless) { b.Target = null; b.TargetBlock = null; b.TargetSeen = false; b.TargetVel = Vector3.Zero; }   // no Mecha Brain: it picks no targets
        else
        {
            if (!b.Legless || b.GunArms.Count > 0 || b.BodyGuns.Count > 0) Track(server, b, at, now);
            if (b.Target != null) { try { chest = TargetPoint(b); } catch { b.Target = null; b.TargetFrame = -1000; } }   // (a target being removed this moment: another one)
            // how the target moves (smoothed): the guns lead it, aiming where it will be when their rounds get there
            if (chest.HasValue && b.LastAimTarget == b.Target && now - b.LastAimT > 1e-3 && now - b.LastAimT < 0.5)
            {
                var v = (Vector3)((chest.Value - b.LastAimAt) / (now - b.LastAimT));
                if (v.Length() < 40) b.TargetVel += (v - b.TargetVel) * MathF.Min(1f, (float)(now - b.LastAimT) * 6f);
            }
            else b.TargetVel = Vector3.Zero;
            if (chest.HasValue) { b.LastAimAt = chest.Value; b.LastAimT = now; b.LastAimTarget = b.Target; }
            try { HostileFlight(b, at, chest, now); } catch (Exception e) { if (!_flightErrLogged) { _flightErrLogged = true; ModLog.Error("grid npc: flying to its target", e); } }
        }
        Vector3? look = null;
        var lookAt = b.Piloted && b.PilotLook.HasValue ? b.PilotLook : chest;   // (piloted: where its seat sees the reticle, GridNpcFlip.cs)
        if (lookAt.HasValue && b.HeadPart >= 0 && b.Parts[b.HeadPart].Pivot != null)
        {
            var headAt = (new RelativeTransform(Vec(b.Parts[b.HeadPart].Pivot), Quaternion.Identity) * at).Position;
            var to = (Vector3)(lookAt.Value - headAt);
            if (to.LengthSquared() > 1f) look = Vector3.Transform(Vector3.Normalize(to), Quaternion.Inverse(at.Orientation));
            if (look.HasValue) { float lt = LookTurn(b); if (MathF.Abs(lt) > 1e-4f) look = Vector3.Transform(look.Value, Quaternion.CreateFromAxisAngle(Vector3.Up, lt)); }   // (its flips: GridNpcFlip.cs)
        }
        // in flight the torso is the body's centre: its head and waist hold straight on it, so its cockpit (and the
        // pilot's camera) face where the body does and the body turns as one; its gun arms still aim
        if (b.Flying) look = Vector3.Forward;
        // the head turns to look (no snapping), a little ahead of the arms
        if (look.HasValue) { b.Look = TurnToward(b.Look, look.Value, MathF.Min(1, (float)dt * 5f), 2.2f * (float)dt); look = b.Look; }
        else b.Look = Vector3.Forward;
        // no further down or up than the head clears its torso (a cockpit on it, the pilot's camera with it, shoved about)
        if (look.HasValue)
        {
            var l = look.Value;
            float lo = MathF.Sin(b.HeadPitchDown), hi = MathF.Sin(b.HeadPitchUp);
            if (l.Y < lo || l.Y > hi)
            {
                float y = Math.Clamp(l.Y, lo, hi);
                var hz = new Vector3(l.X, 0, l.Z);
                hz = hz.LengthSquared() > 1e-6f ? Vector3.Normalize(hz) : Vector3.Forward;
                look = hz * MathF.Sqrt(MathF.Max(0, 1 - y * y)) + new Vector3(0, y, 0);
            }
        }
        // the torso turns on its waist toward the target (with the head, ahead of the arms): the gun arm reaches it out on
        // its own side, not across the body; slowly, the bigger the body the slower
        {
            float want = 0;
            if (b.WaistAt.HasValue && !b.Legless && chest.HasValue && FightArm(b) != null && !b.Flying)
            {
                var local = Vector3.Transform((Vector3)(chest.Value - at.Position), Quaternion.Inverse(at.Orientation)) - b.WaistAt.Value;
                if (local.X * local.X + local.Z * local.Z > 1f)
                {
                    float a = MathF.Atan2(-local.X, -local.Z);   // + to the left
                    // (its torso follows where its arms point now, they lead it: only with an arm its hand aims, DDK on
                    // that arm and an "aim" clip on it.)
                    if (RigFdkOn(b) && RigArmsLead(b) && RigArmsYaw(b) is float armsYaw) a = armsYaw;
                    float gunSide = b.GunArms.Count > 0 ? MathF.Sign(b.GunArms.Sum(g => MathF.Sign(b.Parts[g.Shoulder].Pivot[0]))) : MathF.Sign(b.Parts[FightArm(b).Shoulder].Pivot[0]);   // + right (a gun's side, else a grinder's or drill's)
                    // the target a little to the gun's side; close by, as far as the gun's shoulder is out from the waist
                    float flat = MathF.Sqrt(local.X * local.X + local.Z * local.Z);
                    float shoulderOut = MathF.Abs(b.Parts[FightArm(b).Shoulder].Pivot[0] - b.WaistAt.Value.X);
                    float toSide = MathF.Max(0.26f, MathF.Atan2(shoulderOut + 0.5f, MathF.Max(1f, flat)));
                    // (its arm kept off its aim by its own torso: turned further its gun's way until the arm is clear: ClashBias)
                    want = Math.Clamp(a + gunSide * (toSide + b.ClashBias), -MaxTwist, MaxTwist);
                }
            }
            // no arms to fight with: its torso's own fixed guns are turned onto the target on its waist
            else if (b.WaistAt.HasValue && !b.Legless && chest.HasValue && !b.Flying && !b.Piloted && FightArm(b) == null && GunsWay(b, at, upper: true) is float gunWay)
            {
                var local = Vector3.Transform((Vector3)(chest.Value - at.Position), Quaternion.Inverse(at.Orientation)) - b.WaistAt.Value;
                if (local.X * local.X + local.Z * local.Z > 1f)
                {
                    float a = MathF.Atan2(-local.X, -local.Z);   // + to the left
                    want = Math.Clamp(a - (gunWay - b.Twist), -MaxTwist, MaxTwist);   // (its guns' way on the torso as it stands square)
                }
            }
            // (forward dynamic kinematics, left to itself: its torso leads into its body's turning, its legs stepping round
            // after it. Not with a pilot aboard: their view would swing ahead of their own turning)
            if (b.WaistAt.HasValue && b.Boundary != null && !b.Legless && !b.Flying && !b.Piloted && RigFdkOn(b) && (!chest.HasValue || RigArmsLead(b)))
                want = Math.Clamp(want + Math.Clamp(b.TurnRate * 0.4f, -0.35f, 0.35f), -MaxTwist, MaxTwist);
            // a spring (no overshoot): it starts turning gently, speeds up, and slows down into place
            float size = Math.Max(1f, b.Design.Height / 1.8f);
            float rate = MathF.Min(MathF.Max(0.7f, 1.8f / MathF.Sqrt(size)), SafeSpeed * 0.8f / MathF.Max(0.5f, b.TwistReach));   // 9 m tall: at most ~0.8 rad/s
            float w = MathF.Max(1.7f, 4.6f / MathF.Sqrt(size));             // 9 m tall: settles in ~1.4 s
            // its Energy Blade's dynamic swing turns the torso with the arm: toward the blade's side on the wind-up, round
            // the other way through the cut (GridNpcMelee.cs SwingTwist), quickly enough to keep up with it. The head still
            // looks where it did (it is turned from the torso), so a pilot's view holds still
            bool swingOn = false;
            float swingTw = b.WaistAt.HasValue && b.Boundary != null && !b.Legless ? SwingTwist(b, now, out swingOn) : 0f;
            if (swingOn)
            {
                want = Math.Clamp(want + swingTw, -MaxTwist, MaxTwist);
                w = MathF.Max(w, 9f); rate = MathF.Max(rate, 3f);
            }
            float fdt = (float)dt;
            b.TwistVel += (w * w * (want - b.Twist) - 2f * w * b.TwistVel) * fdt;
            b.TwistVel = Math.Clamp(b.TwistVel, -rate, rate);
            b.Twist += b.TwistVel * fdt;
        }
        if (!chest.HasValue || b.Piloted) b.ClashBias = 0f;
        var torsoTurn = Quaternion.CreateFromAxisAngle(Vector3.Up, b.Twist);
        bool reacted = b.Piloted || now - b.AcquiredAt > 0.45;   // it has seen the target long enough to raise its gun
        bool steady = b.Piloted || now - b.AcquiredAt > 0.7;     // ... and to open fire
        if (b.GunArms.Count > 0)
        {
            // each gun arm aims from its own muzzle (the rifle is down at the NPC, the guns far above it)
            aims = new();
            // the guns fire on their own: at a target in sight, each arm once it points at it
            // (riding, stored on a ship: inert, it holds fire)
            bool canFire = !b.Riding && !b.Rooted && !b.RigHold && (b.Piloted ? b.PilotFire : chest.HasValue && b.TargetSeen && steady && b.Act.Weapons && !(b.Ally && Humanoids.IsPassive(b.Npc)));   // (held by the rig editor: it holds fire; its program's weapon use off: too)
            bool anyOn = false;
            foreach (var arm in b.GunArms)
            {
                var aimWorld = ray;
                Vector3D? aimAt = chest;   // where its rounds should meet the target: ahead of it, if it moves
                if (chest.HasValue)
                {
                    // from where its rounds leave (the first weapon's muzzle, out at the hand), not from the shoulder:
                    // a line from the shoulder, moved out to the hand, passes above or beside the target
                    var from = (new RelativeTransform(Vec(b.Parts[arm.Shoulder].Pivot), Quaternion.Identity) * at).Position;
                    try
                    {
                        // where the barrel's line passes nearest the shoulder (aimed from the muzzle, out at the hand, the
                        // aim moved with the arm as it turned and chased itself round a target a few metres off: a hostile
                        // mech held fire for a minute, its gun 2.5 m off its target 7 m away). The arm turns about the
                        // shoulder, so that point hardly moves however it swings
                        var w0 = arm.Weapons[0].Weapon;
                        if (LiveChain(w0.Entity))
                        {
                            var mz = w0.GetProjectileTransform() * w0.Entity.Data.GetWorldTransform();
                            var fb = Vector3.Normalize(Vector3.Transform(Vector3.Forward, mz.Orientation));
                            float back = (float)Vector3D.Dot(from - mz.Position, (Vector3D)fb);
                            from = mz.Position + (Vector3D)(fb * MathF.Min(0f, back));   // (never ahead of the muzzle)
                        }
                    }
                    catch { }
                    // led: where the target will be once a round gets there (a rocket flies a while; a gatling's rounds
                    // are there at once) and the arm has turned (a moment)
                    if (!b.Piloted && b.TargetVel.LengthSquared() > 0.04f)
                    {
                        float speed = 0;
                        try { if (arm.Weapons[0].Weapon.LoadedProjectile is Keen.Game2.Simulation.GameSystems.ProjectileSystems.SimulatedProjectileDefinition sp) speed = sp.Velocity; } catch { }
                        float lead = 0.12f + (speed > 1 ? (float)((chest.Value - from).Length() / speed) : 0f);
                        aimAt = chest.Value + (Vector3D)(b.TargetVel * MathF.Min(lead, 1.5f));
                    }
                    var to = (Vector3)(aimAt.Value - from);
                    if (to.LengthSquared() > 1f) aimWorld = Vector3.Normalize(to);
                }
                // the arm turns toward where it should point, part of the way each tick and at most ~90 degrees a second:
                // aiming from the muzzle, which moves with the arm, would otherwise overshoot and swing back and forth
                // (its own side of the torso as the torso is turned now)
                var aimLocal = Vector3.Transform(aimWorld, Quaternion.Inverse(at.Orientation));
                var want = Vector3.Transform(KeepToSide(Vector3.Transform(aimLocal, Quaternion.Inverse(torsoTurn)), b.Parts[arm.Shoulder].Pivot[0]), torsoTurn);
                float sideHeld = MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(aimLocal), Vector3.Normalize(want)), -1f, 1f)) * 180f / MathF.PI;   // (for the log)
                bool lowered = ArmLowered(b, arm);
                if (lowered) want = SideDown(b, arm, torsoTurn);
                Limp(b, arm, lowered, !b.Piloted && (!chest.HasValue || !reacted), dt);
                // its barrel may point a little off where its pose says (the block's own barrel, the arm's joints): once the
                // arm has caught up with its aim, what the barrel is seen to be off by is learned, a little each tick, and
                // aimed against
                if (chest.HasValue && reacted && !lowered)
                {
                    var biased = arm.Bias.LengthSquared() > 1e-8f
                        ? Vector3.Normalize(Vector3.Transform(want, Quaternion.CreateFromAxisAngle(Vector3.Normalize(arm.Bias), MathF.Min(0.3f, arm.Bias.Length()))))
                        : want;
                    try
                    {
                        var w0 = arm.Weapons[0].Weapon;
                        bool caughtUp = Vector3.Dot(Vector3.Normalize(arm.Aim), biased) > MathF.Cos(3f * MathF.PI / 180f);
                        if (caughtUp && LiveChain(w0.Entity) && RigAimSettled(b))   // (not while its "aim" clip is still bringing the arm up)
                        {
                            var f = Vector3.Normalize(Vector3.Transform(Vector3.Forward, (w0.GetProjectileTransform() * w0.Entity.Data.GetWorldTransform()).Orientation));
                            var fLocal = Vector3.Transform(f, Quaternion.Inverse(at.Orientation));
                            arm.Bias += Vector3.Cross(fLocal, want) * MathF.Min(1, (float)dt * 1.5f);   // (axis * sin of the turn still missing)
                            if (arm.Bias.LengthSquared() > 0.09f) arm.Bias = Vector3.Normalize(arm.Bias) * 0.3f;
                        }
                    }
                    catch { }
                    want = biased;
                }
                if (!reacted && chest.HasValue) want = arm.Aim;   // still looking: the gun stays where it is a moment
                if (GearHolds(arm)) want = arm.Aim;   // (its hand gear holds on to something: the arm stays put)
                {
                    // eased: its turning speed builds up and dies away (no sudden starts and stops), faster the smaller it is
                    float size = Math.Max(1f, b.Design.Height / 1.8f);
                    float maxRate = MathF.Max(1.2f, 3.6f / MathF.Sqrt(size)) * (b.Piloted ? 1.5f : 1f);   // 9 m tall: ~1.6 rad/s
                    maxRate = MathF.Min(maxRate, ArmSafeSpeed / MathF.Max(0.5f, arm.Reach));   // (its hand never past the arms' safe speed)
                    float off = MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(arm.Aim), Vector3.Normalize(want)), -1f, 1f));
                    arm.AimOff = off; arm.WantsAim = !lowered && (b.Piloted || (chest.HasValue && reacted));
                    float speedWant = MathF.Min(off * 3.5f, maxRate);
                    arm.Speed += Math.Clamp(speedWant - arm.Speed, -8f * (float)dt, 8f * (float)dt);   // (rad/s each second)
                    arm.Aim = TurnToward(arm.Aim, want, 1f, MathF.Max(0, arm.Speed) * (float)dt);
                }
                // left to its AI, the arm is turned at the shoulder like a turret (its hand held as built); driven by a
                // player, it shoots from the hip: its upper arm hangs down beside the body, a little out, and its forearm
                // (with the gun) is turned at the elbow, like a quick draw. A gun held across the hand (a rocket launcher on
                // its side mount, say), either way: the arm hangs, a little bent, swung forward as it aims up, and the hand
                // turns at its wrist to aim it (swinging the whole arm would hold it out sideways)
                if (arm.LimpW >= 1f) { }   // (nothing to aim at: posed as a free arm, swinging limp)
                else if (RigFdkAim(b, arm) is ArmAim fdk) aims.Add(fdk);   // (DDK on this arm: its "aim" clip poses it, its hand aims it: GridNpcFdk.cs)
                else if (arm.Across && arm.Wrist >= 0)
                {
                    var ta = Vector3.Transform(arm.Aim, Quaternion.Inverse(torsoTurn));
                    float pitch = MathF.Asin(Math.Clamp(ta.Y / MathF.Max(1e-4f, ta.Length()), -1f, 1f));
                    float swing = lowered ? 0f : pitch > 0 ? MathF.Min(1.1f, 0.65f * pitch) : MathF.Max(-0.3f, 0.25f * pitch);
                    aims.Add(new ArmAim { Of = arm, BarrelPart = arm.BarrelPart, Part = arm.Wrist, Chain = arm.Chain, Barrel0 = arm.Barrel0, Dir = arm.Aim, Ready = arm.WristReady,
                                          Hang = arm.Shoulder, Swing = swing, Elbow = arm.Elbow != arm.Wrist ? arm.Elbow : -1, Bend = ArmBend });
                }
                else if (arm.Elbow >= 0 && (b.Piloted || arm.Across))
                {
                    // aimed up, the hanging upper arm swings forward with it (as an arm with a gun across its hand does), so
                    // the forearm isn't folded back up against it (it bent into itself, aimed steeply up)
                    var ta = Vector3.Transform(arm.Aim, Quaternion.Inverse(torsoTurn));
                    float pitch = MathF.Asin(Math.Clamp(ta.Y / MathF.Max(1e-4f, ta.Length()), -1f, 1f));
                    float swing = pitch > 0.35f ? MathF.Min(1.2f, 0.85f * (pitch - 0.35f)) : 0f;
                    aims.Add(new ArmAim { Of = arm, BarrelPart = arm.BarrelPart, Part = arm.Elbow, Chain = arm.ElbowChain, Barrel0 = arm.Barrel0, Dir = arm.Aim, Ready = arm.ElbowReady,
                                          Hang = arm.Shoulder, Swing = swing });
                }
                else aims.Add(new ArmAim { Of = arm, BarrelPart = arm.BarrelPart, Part = arm.Shoulder, Chain = arm.Chain, Barrel0 = arm.Barrel0, Dir = arm.Aim, Ready = arm.ShoulderReady });
                float miss = float.MaxValue;
                bool fire = b.Piloted ? canFire && ArmPicked(b, arm) : canFire && OnTarget(arm, aimAt.Value, out miss);   // (the pilot fires where it points, the guns picked on the hotbar)
                // never into its own body (its legs below, its other arm): the shot held while it is in the way
                bool blocked = false;
                if (fire && !ClearShot(server, b, arm, aimAt)) { fire = false; blocked = true; }
                anyOn |= fire;
                if (blocked && b.Piloted && now - b.HoldLoggedAt > 10)
                {
                    b.HoldLoggedAt = now;
                    ModLog.Write($"grid npcs: a piloted '{b.Design.Name}''s {arm.Name} holds fire: its own body is in its line of fire");
                }
                if (!b.Piloted && !fire && chest.HasValue && b.GunArms.Count > 0 && now - b.HoldLoggedAt > 10 && now - b.AcquiredAt > 3)
                {
                    b.HoldLoggedAt = now;
                    string why = blocked ? $"its own body is in its {arm.Name}'s line of fire" : !b.TargetSeen ? "its target is out of sight" : !steady ? "still taking aim" : (miss > 1e6f ? $"its {arm.Name} points away from its target" : $"its {arm.Name} points {miss:0.0} m off its target");
                    double dist = (chest.Value - at.Position).Length();
                    float behind = MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(arm.Aim), Vector3.Normalize(want)), -1f, 1f)) * 180f / MathF.PI;
                    ModLog.Write($"grid npcs: a '{b.Design.Name}' holds fire: {why} (target {dist:0} m away; it {(b.Speed < 1.2 ? "stands" : $"moves {b.Speed:0.0} m/s")}, body turned {b.Yaw * 180 / MathF.PI:0} deg, torso {b.Twist * 180 / MathF.PI:0} deg{(b.Legless ? ", down" : "")}; its arm {behind:0} deg short of its aim, its aim held {sideHeld:0} deg off the target by its side's reach)");
                }
                if (fire != arm.Firing || (b.Piloted && fire && _frame % 10 == 0))
                {
                    arm.Firing = fire;
                    foreach (var (w, _) in arm.Weapons) try { if (w.Entity?.Scene != null) w.IsShooting = fire; } catch { }
                }
            }
        }
        // its fixed guns off the arms (head, torso, legs) and its turrets (GridNpcBodyGuns.cs); any built on since
        try { RefreshWeapons(b, now); } catch (Exception e) { if (!_bodyGunErrLogged) { _bodyGunErrLogged = true; ModLog.Error("grid npc: weapons built onto it", e); } }
        StockAmmoTick(b, now);   // (a hostile one's guns kept stocked: GridNpcAmmo.cs)
        if (b.BodyGuns.Count > 0)
        {
            try { BodyGunsTick(server, b, at, chest, steady, now); }
            catch (Exception e) { if (!_bodyGunErrLogged) { _bodyGunErrLogged = true; ModLog.Error("grid npc: its fixed guns", e); } }
        }
        if (b.Turrets.Count > 0) try { TurretsTick(b, now); } catch { }
        // freight (a Ship Gravity Wave Gun on an arm, the Mech Command Pad's Haul / Drop Freight: GridNpcFreight.cs)
        if (b.GravityGuns.Count > 0)
        {
            try { FreightTick(b, at, now, dt); }
            catch (Exception e) { if (!_freightErrLogged) { _freightErrLogged = true; ModLog.Error("grid npc: its freight", e); } }
        }
        // its tools (grinders, welders, drills: GridNpcTools.cs): the tool arms' poses after the gun arms'
        if (b.ToolArms.Count > 0 || b.GunArms.Any(a => a.Tools.Count > 0))
        {
            aims ??= new();
            try { ToolArmsTick(server, b, at, chest, torsoTurn, reacted, aims, now, dt); }
            catch (Exception e) { if (!_toolErrLogged) { _toolErrLogged = true; ModLog.Error("grid npc: its tools", e); } }
        }
        // its Energy Blades switched for their swings, or as they ride on a gun's or tools' arm (GridNpcMelee.cs)
        if (b.BladeArms.Count > 0)
            try { MeleeTick(server, b, at, chest, now); }
            catch (Exception e) { if (!_meleeErrLogged) { _meleeErrLogged = true; ModLog.Error("grid npc: its Energy Blades", e); } }
        // a target in sight that none of its guns can get on for 3 s (out of the arms' reach, just off it): set aside a
        // few seconds, another one is chosen. Not one close by (running round it, under its arms): that one it turns to
        // and backs away from until a gun gets on it
        if (!b.Piloted && (b.GunArms.Count > 0 || b.BodyGuns.Count > 0) && b.Target != null && b.TargetSeen && now - b.AcquiredAt > 1.0)
        {
            if ((aims != null && b.GunArms.Any(a => a.Firing)) || b.BodyGuns.Any(g => g.Firing)) b.OnSince = now;
            else if (!b.BackingOff && now - Math.Max(b.OnSince, b.AcquiredAt + 1.0) > 3 && !(chest.HasValue && Near(b, at, chest.Value)))
            {
                b.Ignored[b.Target] = now + 5;
                b.TargetFrame = -1000;   // choose again now
                b.OnSince = now;
            }
        }
        // a target too close for its guns (at its feet, under an arm, behind its own leg) that none of them has got on for
        // a moment: it backs away from it, facing it, until one can (or it is far enough, or can go no further); in sight
        // or not (so close, its own body may hide it)
        if (!b.Piloted && !b.CustomDriving && !b.Legless && !b.BackingOff && !b.ClosingIn && !b.Held && !b.Flying && chest.HasValue && (b.GunArms.Count > 0 || b.BodyGuns.Count > 0) && b.Target != null && !CanTool(b) && !CanBlade(b) &&
            now >= b.BackOffNext && now - Math.Max(b.OnSince, b.AcquiredAt + 1.0) > 0.75 && (CanFire(b) || CanFireBody(b)))
        {
            var upv = Vector3.Transform(Vector3.Up, at.Orientation);
            var away = (Vector3)(at.Position - chest.Value); away -= upv * Vector3.Dot(away, upv);
            float close = MathF.Max(2.5f, b.Design.Height * 0.55f);
            if (away.Length() < close) StartBackOff(server, b, at, away, close, now);
        }
        try { UpdateRig(b, now, dt, look.HasValue, aims != null && aims.Count > 0); } catch (Exception e) { if (!_rigErrLogged) { _rigErrLogged = true; ModLog.Error("grid npc: its rig", e); } }
        var pm = PoseM(b.Parts, b.RestM, b.Sign, b.PosePhase, b.Amp, fall, now, aims, b.Drop, anim, look, b.Twist, b.WaistAt, b.Boundary, b.Pose.Blend > 0f ? b.Pose : null);
        // a gun arm doesn't pass through the torso: posed into it, it is turned back out to its own side (of the torso as it
        // is turned now) a step at a time until it is clear, as if it had met it; if it can't get clear, the torso stops
        // turning toward it this moment
        var posed = b.ToolArms.Count > 0 ? b.GunArms.Concat(b.ToolArms).ToList() : b.GunArms;   // (in aims' order)
        bool clashed = false;
        if (aims != null && b.TorsoBoxes != null && !b.Detached[0])
        {
            for (int pa = 0; pa < posed.Count; pa++)
            {
                var arm = posed[pa];
                if (arm.Pts == null) continue;
                // its own aim (one limp in flight has none: the arms after it aren't paired with the wrong one)
                int a = aims.FindIndex(x => AimIs(x, arm));
                if (a < 0) continue;
                if (!ArmInTorso(b, arm, pm, Matrix.Invert(pm[0])))
                {
                    arm.Blocked = MathF.Max(0f, arm.Blocked - (float)dt * 0.5f);
                    if (arm.Through && (arm.ClearT += (float)dt) > 0.5f) arm.Through = false;
                    continue;
                }
                arm.ClearT = 0f;
                if (arm.WantsAim) clashed = true;
                // turned back out, it stays where it first touched: with its aim on the far side of the touch it never got
                // there. Kept off its aim so for over a second, it goes on through (its own torso: nothing breaks, they
                // don't collide) until it is clear again
                if (!arm.WantsAim) { arm.Blocked = 0f; arm.Through = false; }
                else if (arm.Through) continue;
                else if (arm.AimOff > 0.12f)
                {
                    // (half a second of being stopped, counted across the ticks it gets a little further between: a timer
                    // that started over with each clear tick let it through only after 13 s)
                    arm.Blocked += (float)dt;
                    if (arm.Blocked > 0.5f)
                    {
                        arm.Through = true; arm.Blocked = 0f;
                        if (!b.ThroughLogged) { b.ThroughLogged = true; ModLog.Write($"grid npcs: a '{b.Design.Name}''s {arm.Name} was kept {arm.AimOff * 180f / MathF.PI:0} deg off its aim by its own torso for half a second: it goes on past it to its aim (turned back out again once it is clear)"); }
                        continue;
                    }
                }
                if (now - b.TouchLoggedAt > 10) { b.TouchLoggedAt = now; ModLog.Write($"grid npcs: a '{b.Design.Name}''s {arm.Name} meets its torso: it is turned back out"); }
                // (a blade arm mid-swing: turned out ahead of the torso, not out to its side, where its swing became a
                // wave)
                bool swinging = b.BladeArms.Any(x => x.Arm == arm && x.Phase != 0);
                var twistQ = Quaternion.CreateFromAxisAngle(Vector3.Up, b.Twist);
                var outward = Vector3.Transform(new Vector3(MathF.Sign(b.Parts[arm.Shoulder].Pivot[0]), -0.2f, -0.2f), twistQ);
                var tryAim = arm.PrevAim;
                if (swinging)
                {
                    // (from where the swing has it this moment, turned out ahead of the torso at the same height: from where
                    // it was last held, it stuck there, off its swing, for as long as the swing went near the torso)
                    tryAim = aims[a].Dir;
                    var tl = Vector3.Transform(tryAim, Quaternion.Inverse(twistQ));
                    float flat = MathF.Max(0.3f, MathF.Sqrt(tl.X * tl.X + tl.Z * tl.Z));
                    outward = Vector3.Transform(new Vector3(tl.X * 0.3f, tl.Y, -flat), twistQ);
                }
                outward = Vector3.Normalize(outward);
                bool clear = false;
                for (int k = 0; k < (swinging ? 7 : 5) && !clear; k++)
                {
                    tryAim = TurnToward(tryAim, outward, 1f, k == 0 ? 0f : 0.12f);
                    aims[a].Dir = tryAim;
                    pm = PoseM(b.Parts, b.RestM, b.Sign, b.PosePhase, b.Amp, fall, now, aims, b.Drop, anim, look, b.Twist, b.WaistAt, b.Boundary, b.Pose.Blend > 0f ? b.Pose : null);
                    clear = !ArmInTorso(b, arm, pm, Matrix.Invert(pm[0]));
                }
                if (!clear && !swinging && b.WaistAt.HasValue && MathF.Abs(b.Twist - b.PrevTwist) > 1e-5f)
                {
                    b.Twist = b.PrevTwist; b.TwistVel = 0;
                    pm = PoseM(b.Parts, b.RestM, b.Sign, b.PosePhase, b.Amp, fall, now, aims, b.Drop, anim, look, b.Twist, b.WaistAt, b.Boundary, b.Pose.Blend > 0f ? b.Pose : null);
                }
                arm.Aim = tryAim; arm.Speed = 0;
            }
        }
        // an arm kept off its aim by its own torso: its torso turns further its gun's way (a little at a time) until the arm
        // is clear, and eases back only once it has been clear a while (no swinging back and forth); with its waist turned
        // all it can, the body turns too (TurnToTarget). Not with a pilot: their view is on it
        if (clashed && chest.HasValue && !b.Piloted)
        {
            b.ClashAt = now;
            b.ClashBias = MathF.Min(MaxTwist, b.ClashBias + (float)dt * 0.8f);
            if (!b.ClashBiasLogged) { b.ClashBiasLogged = true; ModLog.Write($"grid npcs: a '{b.Design.Name}''s gun arm met its torso aiming: its torso turns further its gun's way until the arm is clear (at its waist's limit the body turns), and eases back once it has been clear 1.5 s"); }
        }
        else if (now - b.ClashAt > 1.5) b.ClashBias = MathF.Max(0f, b.ClashBias - (float)dt * 0.12f);
        b.PrevTwist = b.Twist;
        foreach (var arm in posed) arm.PrevAim = arm.Aim;
        // an arm between swinging limp and aimed (LimpW between 0 and 1) eases from the one pose to the other (its free arm's
        // pose: PoseM without its aim), so it doesn't snap as its gun is picked or it sees a target, or as it lets go. Fully
        // limp, its aim is kept on its barrel as it swings, so aimed again it turns from there
        if (aims != null)
        {
            List<GunArm> blending = null;
            foreach (var arm in posed)
            {
                if (arm.LimpW > 0f && arm.LimpW < 1f) (blending ??= new()).Add(arm);
                else if (arm.LimpW >= 1f && arm.BarrelPart >= 0 && arm.BarrelPart < pm.Length && !b.Detached[arm.BarrelPart])
                {
                    var d = Vector3.TransformNormal(arm.Barrel0, Matrix.Invert(b.RestM[arm.BarrelPart]) * pm[arm.BarrelPart]);
                    if (d.LengthSquared() > 1e-6f) { arm.Aim = arm.PrevAim = Vector3.Normalize(d); arm.Speed = 0; }
                }
            }
            if (blending != null)
            {
                var freeAims = aims.Where(x => !blending.Any(a => AimIs(x, a))).ToList();
                var free = PoseM(b.Parts, b.RestM, b.Sign, b.PosePhase, b.Amp, fall, now, freeAims, b.Drop, anim, look, b.Twist, b.WaistAt, b.Boundary, b.Pose.Blend > 0f ? b.Pose : null);
                foreach (var arm in blending)
                {
                    float w = arm.LimpW * arm.LimpW * (3f - 2f * arm.LimpW);
                    for (int k = 0; k < pm.Length; k++)
                        if (k == arm.Shoulder || arm.Chain.Contains(k)) pm[k] = BlendPose(pm[k], free[k], w);
                }
            }
        }
        // forward dynamic kinematics: the arms' parts follow their hands, a beat behind them (as they are posed now)
        try { RigFdkStep(b, pm, aims, dt); } catch (Exception e) { if (!_fdkErrLogged) { _fdkErrLogged = true; ModLog.Error("grid npc: its arms following their hands", e); } }
        // how fast its joints turn (a state's clip may wait on one: GridNpcRigRules.cs)
        try { RigJointStep(b, pm, dt); } catch (Exception e) { if (!_ruleErrLogged) { _ruleErrLogged = true; ModLog.Error("grid npc: its joints' speeds", e); } }
        // in flight its hips and legs trail its turning on its waist (its torso, the flight's frame, leads into the turn)
        if (b.WaistAt.HasValue && b.Lower != null && b.Pose.Blend > 0f && MathF.Abs(b.Pose.LowTwist) > 1e-4f)
        {
            var wv = b.WaistAt.Value;
            var tw = Matrix.CreateTranslation(-wv) * Matrix.CreateRotationY(b.Pose.LowTwist * b.Pose.Blend) * Matrix.CreateTranslation(wv);
            for (int i = 0; i < pm.Length && i < b.Lower.Length; i++) if (b.Lower[i]) pm[i] *= tw;
            if (!b.TrailLogged && MathF.Abs(b.Pose.LowTwist) > 0.05f) { b.TrailLogged = true; ModLog.Write($"grid npcs: a flying '{b.Design.Name}''s hips and legs trail its turns on its waist ({b.Pose.LowTwist * 180 / MathF.PI:0} deg now): its torso leads into them"); }
        }
        // walking at an angle: its hips and legs turned toward where it goes (on its waist; with none, each leg at its hip)
        // (many legs with no waist: each turned at its own hip they'd swing into each other; they stride as they face)
        if (MathF.Abs(b.LegYaw) > 1e-4f && !b.Flying && b.Pose.Blend <= 0f && (b.Legs == null || b.WaistAt.HasValue))
            try { TurnLegs(b, pm, b.LegYaw); } catch { }
        // in flight a pose its own joints can take (on the physics they hold it to that: GridNpcFlight.cs)
        if (b.Flying || b.JointBlend > 0f || b.OnPhysics)
            try { PoseOnJoints(b, pm, posed, aims, (float)dt); }
            catch (Exception e) { if (!_jointPoseErrLogged) { _jointPoseErrLogged = true; ModLog.Error("grid npc: its pose on its joints (flying)", e); } }
        KeepClear(b, pm, dt);
        try { GroundFeet(server, b, pm, at, dt); } catch { }
        if (b.Legless && !b.Fallen) try { SettleDown(server, b, pm, at, fall, now, dt); } catch (Exception e) { if (!_settleErrLogged) { _settleErrLogged = true; ModLog.Error("grid npc: lying on the ground", e); } }
        try { JointMotion(b, pm, dt, now); } catch (Exception e) { if (!_jointErrLogged) { _jointErrLogged = true; ModLog.Error("grid npc: its joints' sounds", e); } }
        b.RigLastPm = pm;
        try { RigClashTick(b, pm, now); } catch { }
        pose = Transforms(pm);
        b.LastAt = at;
        for (int i = 0; i < pose.Length; i++)
            if (!b.Detached[i] && Live(b.Grids[i]))
            {
                // riding: the physics carries its grids (its feet locked to the ship), the pose isn't put on them.
                // Rooted (a foot locked onto the ground or a station): none of its grids is moved while the lock holds
                if (b.Riding || b.Rooted) { BodyGridSpots[b.Grids[i]] = (b.Grids[i].Data.GetWorldTransform().Position, now); continue; }
                var w = pose[i] * at;
                // in the air on the physics: sent there (what it meets stops it); else put there
                if (b.OnPhysics)
                {
                    // (legless: its torso is left to the physics, the rest sent to their places on it)
                    if (b.Fallen && i == 0) { FallenKeep(b, w, at); BodyGridSpots[b.Grids[i]] = (b.Grids[i].Data.GetWorldTransform().Position, now); continue; }
                    try { PlaceGrid(b, i, b.Fallen ? FallenAhead(b, w) : w, b.Fallen); }
                    catch (Exception e) { if (!_placeErrLogged) { _placeErrLogged = true; ModLog.Error("grid npc: sending a grid to its place (physics)", e); } b.Grids[i].Data.SetWorldTransform(w); }
                }
                else b.Grids[i].Data.SetWorldTransform(w);
                BodyGridSpots[b.Grids[i]] = (w.Position, now);
            }
        // what its hands' landing gears carry goes with them (GridNpcGears.cs)
        if (b.HandGears.Count > 0) try { CarryTick(b); } catch (Exception e) { if (!_gearErrLogged) { _gearErrLogged = true; ModLog.Error("grid npc: carrying in its hand", e); } }

        // the health bar's place: above the head (or, with the head shot off, above the torso)
        bool head = b.HeadPart >= 0 && !b.Detached[b.HeadPart];
        int hp = head ? b.HeadPart : b.TopPart;
        if (!b.Detached[hp])
        {
            var hw = pose[hp] * at;
            var up = Vector3.Transform(Vector3.Up, at.Orientation);
            var top = WorldTransform.Transform((Vector3D)(head ? b.HeadLocal : b.TopLocal), in hw) + (Vector3D)(up * 0.45f);
            Views[b.Npc] = new BodyView(at.Position, top);
        }
        else Views.TryRemove(b.Npc, out _);
        return true;
    }

    // ---------- the walking body's collision layer ----------
    /// <summary>
    /// (only while a body is spawned and joined up, and while a mech flies together: walking it collides, WalkLayer in
    /// GridNpcFlight.cs; tuning grid_npc_walk_collision off puts walking bodies back on this layer.) A walking body is on
    /// the game's ragdoll collision layer (tuning: grid_npc_ghost_layer, on by default): on it, it doesn't collide with
    /// characters (so it never shoves its own NPC, other NPCs or the player), with other grids (other bodies) or with the
    /// ground (a big body's limbs, swung by the game's animations, would break on it). Shots still hit it: the game's
    /// projectiles test every layer. A wreck or a limb that falls off goes back to its own layer, so it lands on the
    /// ground like any grid.
    /// </summary>
    static bool GhostBodies => Tuning.B("grid_npc_ghost_layer", true);
    static readonly Keen.VRage.Library.Utils.StringId GhostLayer = Keen.VRage.Library.Utils.StringId.Get("Ragdolls");
    static readonly Dictionary<Entity, Keen.VRage.Library.Utils.StringId> OwnLayers = new();
    static bool _layerLogged;

    static void ToGhostLayer(Session server, Entity g)
    {
        var own = ToLayer(server, g, GhostLayer);
        if (own.HasValue && !_layerLogged) { _layerLogged = true; ModLog.Write($"grid npcs: walking bodies are on the '{GhostLayer}' collision layer (from '{own}'): they don't push characters or hit the ground"); }
    }

    /// <summary>
    /// A body grid onto one of the mod's layers (the ghost layer, the walk layer), its own one (Grids, HeavyGrids) kept to
    /// go back to: never one of the mod's (a grid moved from one of them to the other keeps its own). Its own, or null.
    /// </summary>
    static Keen.VRage.Library.Utils.StringId? ToLayer(Session server, Entity g, Keen.VRage.Library.Utils.StringId layer)
    {
        try
        {
            var physics = server.TryGet<Keen.VRage.Physics.IPhysics>();
            if (physics == null || !physics.TryGetEntityLayer(g.DEntity, out var now)) return null;
            if (now != GhostLayer && now != WalkGridLayer) OwnLayers[g] = now;
            else if (!OwnLayers.ContainsKey(g)) OwnLayers[g] = GridLayer;
            if (now != layer) physics.SetEntityLayer(g.DEntity, layer);
            return OwnLayers[g];
        }
        catch (Exception e) { if (!_layerErrLogged) { _layerErrLogged = true; ModLog.Error($"putting a body grid on the '{layer}' layer", e); } return null; }
    }
    static bool _layerErrLogged;

    /// <summary>
    /// A piece the game splits off a walking body (blocks shot out of a limb's middle: a new grid, "Grid_Split") keeps
    /// the ghost layer, which goes through the ground: it would fall to the middle of the planet. Any grid on that layer
    /// that isn't part of a body the mod is moving goes back to the normal grid layer, so it lands like any debris.
    /// </summary>
    static void FixStrayGhosts(Session server)
    {
        try
        {
            var physics = server.TryGet<Keen.VRage.Physics.IPhysics>();
            if (physics == null) return;
            var moved = new HashSet<Entity>();
            foreach (var b in Bodies)
                if (!b.Released && b.Grids != null)
                    for (int i = 0; i < b.Grids.Length; i++)
                        if (b.Detached == null || !b.Detached[i]) moved.Add(b.Grids[i]);
            foreach (var g in server.GetEntitiesOfType<CubeGridComponent>())
            {
                if (moved.Contains(g) || Assembling.Contains(g) || SeatHeld.Contains(g)) continue;   // (a body flying together is held there too; so is a pilot's old seat until they move out of it)
                if (_earlyHeld.Contains(g) || GkGrids.Contains(g)) continue;   // (held at a load, or GK's copy: on the ghost layer on purpose, GridNpcRevive.cs / GridNpcGk.cs)
                if (!physics.TryGetEntityLayer(g.DEntity, out var layer) || (layer != GhostLayer && layer != WalkGridLayer)) continue;
                physics.SetEntityLayer(g.DEntity, OwnLayers.Remove(g, out var own) ? own : GridLayer);
                if (!_strayLogged) { _strayLogged = true; ModLog.Write($"grid npcs: a piece split off a body was on the '{layer}' layer: put back on the grid layer (it lands, not falls through the ground or ships)"); }
            }
        }
        catch (Exception e) { if (!_strayLogged) { _strayLogged = true; ModLog.Error("putting split pieces back on the grid layer", e); } }
    }
    static bool _strayLogged;
    static readonly Keen.VRage.Library.Utils.StringId GridLayer = Keen.VRage.Library.Utils.StringId.Get("Grids");

    static void ToOwnLayer(Entity g)
    {
        try
        {
            if (!OwnLayers.Remove(g, out var own) || !Live(g)) return;
            var server = World.Server;
            server?.TryGet<Keen.VRage.Physics.IPhysics>()?.SetEntityLayer(g.DEntity, own);
        }
        catch (Exception e) { ModLog.Error("putting a body grid back on its layer", e); }
    }

    /// <summary>The game simulates a body grid again (it falls), unless it is already being destroyed.</summary>
    static void SimulateAgain(Entity g)
    {
        if (g == null || g.Scene == null) return;
        try { if (!Live(g)) return; } catch { return; }   // (destroyed already: nothing left to drop)
        try { if (g.Data.Has<IsSimulated>()) { ToOwnLayer(g); return; } } catch { }   // (it is: riding, flying)
        // in a shared motion (a gear of it locked, a connector connected): let go first, given to the physics once it is
        // out of it (its motion type never changed while it is in one: GridNpcTies.cs)
        if (InGroup(g)) { SimulateLater(g); return; }
        ToOwnLayer(g);
        try { if (Keen.VRage.DCS.Signals.EntityInternalSignalsApi.Constructed(g)) g.Data.Set(default(IsSimulated)); }
        catch (NullReferenceException) { }   // destroyed in this very frame (shot to pieces): nothing left to drop
    }

    /// <summary>A grid taken off the physics (the mod moves it from here), unless it is in a shared motion (a landing gear
    /// locked, a connector connected): then those are asked to let go and it is left as it is (false): a later pass of
    /// the caller's takes it. still: brought to rest first.</summary>
    static bool OffPhysics(Entity g, bool still = true)
    {
        if (g == null || !Live(g)) return false;
        if (!g.Data.Has<IsSimulated>()) return true;
        if (InGroup(g)) { LetGoGrid(g); return false; }
        if (still) StillGrid(g);
        g.Data.TryRemove<IsSimulated>();
        return true;
    }

    /// <summary>
    /// A leg (any part of it) lost on a side that has no other: it can't stand on one leg, so it goes down, onto the game's
    /// physics (until then both legs had to go).
    /// </summary>
    static bool LegsGone(Body b)
    {
        if (b.Legs != null) return ManyLegsGone(b);   // (two or more legs on a side: GridNpcLegs.cs)
        var sides = new Dictionary<string, bool>();
        for (int i = 0; i < b.Parts.Length; i++)
        {
            if (b.Parts[i].Limb != "leg") continue;
            var side = b.Parts[i].Side;
            sides[side] = (sides.TryGetValue(side, out var lost) && lost) || b.Detached[i];
        }
        return sides.Count > 0 && sides.Values.Any(v => v);
    }

    /// <summary>Down for good but not dead: it stops walking, falls to the ground (its lowest block still on it) onto its back.</summary>
    static void Cripple(Body b, double now)
    {
        b.Legless = true; b.LeglessAt = now;
        float low = float.MaxValue;
        for (int i = 0; i < b.Parts.Length; i++)
        {
            if (b.Detached[i]) continue;
            foreach (var pt in Points(b.Parts[i])) low = Math.Min(low, Vector3.Transform(pt, b.RestM[i]).Y);
        }
        b.Drop = low < float.MaxValue ? Math.Max(0, low - 0.15f) : 0;
        var mv = b.Npc.TryGet<Keen.Game2.Simulation.GameSystems.AI.AIMovementComponent>();
        if (mv != null) { mv.WalkSpeedMultiplier = 0; mv.RunSpeedMultiplier = 0; mv.Stop(); }
        // its thrusters off: handed to the physics (GridNpcFallen.cs) it falls and lies, never hovers on its dampeners; X at
        // its controls switches them on again (ApplyThrusterSwitches)
        int off = 0;
        try { off = WreckOff(b.Grids ?? Array.Empty<Entity>(), gyros: false); } catch { }
        ModLog.Write($"grid npcs: a '{b.Design.Name}' lost {(b.Legs != null ? "every leg on a side" : "a leg")}: it goes down ({b.Drop:0.0} m to the ground) and keeps fighting{(b.GunArms.Count > 0 ? " with its guns" : " (no gun left)")}{(off > 0 ? $"; its {off} thruster(s) switched off (X at its controls: on again)" : "")}; powered down, its legs built again and powered back on, it reassembles and stands");
        if (b.Ally) Notices.Enqueue($"'{Hud.Name(b.Design.Name)}' fell. Power it down, rebuild its legs, then power it back on");
    }

    /// <summary>
    /// A body moves no faster than grids can safely touch things: the game starts denting grids that hit something at 5
    /// m/s and breaking them at 7, and a big body's limbs move faster still than the NPC carrying it. Its NPC walks and
    /// runs at most SafeSpeed and never sprints (BodySprintPatch).
    /// </summary>
    const float SafeSpeed = 4.5f;
    /// <summary>How fast a gun arm's hand may move (m/s): faster than the body (the arms don't touch the ground), so
    /// they keep up with a target running round the body.</summary>
    const float ArmSafeSpeed = 7f;

    /// <summary>How fast its own motion may meet anything but another grid before it can break (m/s).</summary>
    static float MechSafeSpeed => Math.Clamp(Tuning.F("grid_npc_safe_speed", 100f), 5f, 1000f);
    static bool _safeErrLogged, _safeLogged;

    /// <summary>
    /// Its own motion doesn't break it: each of its grids gets the game's own protection for a car on its wheels
    /// (AsymmetricDestructionData, the car's layer filters from WheelSafeSpeedConfiguration: everything but grids) at
    /// MechSafeSpeed. Meeting the ground, rocks, characters or loose items slower than that, it takes no impact damage (nor
    /// does the ground); another grid hitting it, or it hitting one, does damage as the game has it. A part that fell off
    /// is an ordinary grid again. Checked twice a second (put back if anything takes it off).
    /// </summary>
    static void SafeFromOwnMotion(Body b)
    {
        if (b.Grids == null) return;
        var cfg = Keen.VRage.Library.Utils.Singleton<Keen.VRage.Library.Definitions.DefinitionManager>.Instance
            .GetConfiguration<Keen.Game2.Simulation.WorldObjects.CubeGrids.Damage.WheelSafeSpeedConfiguration>();
        if (cfg == null) return;
        float v = MechSafeSpeed;
        int set = 0;
        // walking (moved by the mod, colliding: WalkLayer) the grids it meets are left out of harm too, both ways; in the
        // air on the physics another grid does damage as the game has it
        var toL = cfg.LayersCarIsInvulnerableTo.Filter;
        var fromL = cfg.LayersInvulnerableToCar.Filter;
        if (!b.OnPhysics && WalkCollides && GridLayerIds() is { Length: > 0 } gl)
        {
            var lc = Keen.VRage.Library.Utils.Singleton<Keen.VRage.Library.Definitions.DefinitionManager>.Instance
                .GetConfiguration<Keen.VRage.Core.Game.Definitions.EntityLayerConfiguration>();
            if (lc != null)
            {
                toL = Keen.VRage.Core.Game.GameSystems.Queries.EntityLayerFilter.GetWithIncludedLayers(toL, lc, gl);
                fromL = Keen.VRage.Core.Game.GameSystems.Queries.EntityLayerFilter.GetWithIncludedLayers(fromL, lc, gl);
            }
        }
        for (int i = 0; i < b.Grids.Length; i++)
        {
            var g = b.Grids[i];
            if (!Live(g)) continue;
            bool has = g.Data.TryGet<Keen.VRage.Physics.BreakHandler.AsymmetricDestructionData>(out var d);
            if (b.Detached != null && i < b.Detached.Length && b.Detached[i])
            {
                if (has && d.SafeVelocity == v) g.Data.TryRemove<Keen.VRage.Physics.BreakHandler.AsymmetricDestructionData>();
                continue;
            }
            if (has && d.SafeVelocity == v && d.LayersEntityInvulnerableTo.LayerMask == toL.LayerMask && d.LayersInvulnerableFromEntity.LayerMask == fromL.LayerMask) continue;
            g.Data.Set(new Keen.VRage.Physics.BreakHandler.AsymmetricDestructionData
            {
                SafeVelocity = v,
                LayersEntityInvulnerableTo = toL,
                LayersInvulnerableFromEntity = fromL,
            });
            set++;
        }
        if (set > 0 && !_safeLogged) { _safeLogged = true; ModLog.Write($"grid npcs: a '{b.Design.Name}''s own motion can't break it under {v:0} m/s ({set} grid(s); the game's car protection: everything but other grids, which still do damage in the air; walking, nor grids, both ways)"); }
    }

    /// <summary>The game's collision layers for grids (their names have "Grid" in them), read once.</summary>
    static Keen.VRage.Library.Utils.StringId[] GridLayerIds()
    {
        if (_gridLayers != null) return _gridLayers;
        var lc = Keen.VRage.Library.Utils.Singleton<Keen.VRage.Library.Definitions.DefinitionManager>.Instance
            .GetConfiguration<Keen.VRage.Core.Game.Definitions.EntityLayerConfiguration>();
        if (lc == null) return Array.Empty<Keen.VRage.Library.Utils.StringId>();
        _gridLayers = lc.Layers.Where(l => l.ToString().Contains("Grid", StringComparison.OrdinalIgnoreCase)).ToArray();
        ModLog.Write($"grid npcs: walking, a body's own motion breaks neither it nor what is on layer(s) {string.Join(", ", _gridLayers.Select(l => l.ToString()))} under its safe speed (of {string.Join(", ", lc.Layers.Select(l => l.ToString()))})");
        return _gridLayers;
    }
    static Keen.VRage.Library.Utils.StringId[] _gridLayers;

    static void LimitSpeed(Body b)
    {
        try
        {
            var mv = b.Npc.TryGet<Keen.Game2.Simulation.GameSystems.AI.AIMovementComponent>();
            if (mv == null) return;
            // its NPC's own walk and run (as its definition has them: its multipliers taken out)
            float walk = mv.WalkSpeed / MathF.Max(1e-3f, mv.WalkSpeedMultiplier), run = mv.RunSpeed / MathF.Max(1e-3f, mv.RunSpeedMultiplier);
            if (run <= 0f || walk <= 0f) return;
            // a bigger body strides further and moves faster, as walkers do (with the square root of its size; its own
            // motion can't break it under 100 m/s: SafeFromOwnMotion). 9 m tall: walks ~6.7 m/s, runs ~13, Shift ~24
            float size = Math.Max(1f, b.Design.Height / 1.8f);
            float pace = MathF.Sqrt(size);
            float walkCap = Math.Min(MechWalkCap, walk * pace), runCap = Math.Min(MechRunCap, run * pace);
            float top = Math.Min(MechRunCap, runCap * 1.8f);   // (driven with Shift held, as a player's character runs)
            // its NPC's full stick made its Shift run: the game's ground speed multiplier on it (its own, players untouched)
            float jog0 = 0.6f;
            try { var cm = b.Npc.TryGet<Keen.Game2.Simulation.WorldObjects.Characters.CharacterMovementComponent>(); if (cm?.Definition != null) jog0 = cm.Definition.JogSpeedMultiplier; } catch { }
            b.TopSpeed = top; b.WalkSpd = walkCap; b.RunSpd = runCap;
            b.GroundJog = jog0 * top / run;
            b.StickMax = Math.Clamp(runCap / top, 0.05f, 1f);
            b.WalkStick = Math.Clamp(walkCap / top, 0.03f, b.StickMax);   // (its walk: backing away)
            b.SprintStick = 1f;
            // its AI's sticks are its speeds over the NPC's own full stick (the game's run): set so they come out as its walk and run
            mv.WalkSpeedMultiplier = 2f * walkCap / top;
            mv.RunSpeedMultiplier = runCap / top;
            KeepGroundPace(b);
            if (!_speedLogged) { _speedLogged = true; ModLog.Write($"grid npcs: a '{b.Design.Name}' walks {walkCap:0.0} m/s, runs {runCap:0.0} and {top:0.0} with Shift ({b.Design.Height:0.0} m tall; the NPC's own {walk:0.0} and {run:0.0}; at most {MechWalkCap:0} walking, {MechRunCap:0} running) and doesn't sprint"); }
        }
        catch (Exception e) { ModLog.Error("limiting a body NPC's speed", e); }
    }
    static bool _speedLogged, _paceErrLogged, _paceLogged;
    static float MechWalkCap => Math.Clamp(Tuning.F("grid_npc_walk_cap", 40f), 1f, 100f);
    static float MechRunCap => Math.Clamp(Tuning.F("grid_npc_run_cap", 100f), 1f, 105f);   // (the game's character physics: at most 110 m/s)

    /// <summary>
    /// Its NPC's ground speed multiplier (the game's GroundModeData on it: what its stick is multiplied by) kept at its
    /// own, so its full stick is its Shift run (LimitSpeed). The game writes it afresh each time its NPC comes onto the
    /// ground; only body NPCs have it changed.
    /// </summary>
    static void KeepGroundPace(Body b)
    {
        if (b.GroundJog <= 0f || !Live(b.Npc)) return;
        if (!b.Npc.Data.TryGet<Keen.Game2.Simulation.WorldObjects.Characters.CharacterMovementComponent.GroundModeData>(out var gm)) return;
        if (MathF.Abs(gm.NonSprintingSpeedMultiplier - b.GroundJog) < 1e-4f) return;
        gm.NonSprintingSpeedMultiplier = b.GroundJog;
        b.Npc.Data.Set(gm);
        if (!_paceLogged) { _paceLogged = true; ModLog.Write($"grid npcs: a '{b.Design.Name}''s NPC moves {b.GroundJog:0.00}x the game's base ground speed at full stick ({b.TopSpeed:0.0} m/s)"); }
    }

    /// <summary>Is this a live body NPC (any thread)?</summary>
    internal static bool IsBodyNpc(Entity npc) => npc != null && Shielded.ContainsKey(npc);

    /// <summary>Server: is this grid part of a live body NPC's body (the mod moves it: nothing else may)?</summary>
    internal static bool IsBodyGrid(Entity grid) => grid != null && BodyGrids.Contains(grid);

    /// <summary>Is this the NPC of a body that lost its legs (it can't go anywhere)?</summary>
    internal static bool IsLegless(Entity npc) => Bodies.Any(b => b.Npc == npc && b.Legless);

    /// <summary>A limb and everything below it leave the body: the game simulates them again, so they fall.</summary>
    static int _breaksLogged;

    static void Detach(Body b, int part)
    {
        int n = 0;
        for (int i = 0; i < b.Parts.Length; i++)
        {
            if (b.Detached[i]) continue;
            bool below = false;
            for (int k = i; k >= 0; k = b.Parts[k].Parent) if (k == part) { below = true; break; }
            if (!below) continue;
            b.Detached[i] = true; n++;
            if (b.OnPhysics) try { ForgetPlace(b.Grids[i]); } catch { }   // (in the air: no longer sent anywhere, it falls)
            SimulateAgain(b.Grids[i]);
            foreach (var arm in b.GunArms)
                for (int w = arm.Weapons.Count - 1; w >= 0; w--)
                    if (arm.Weapons[w].Part == i)
                    {
                        try { if (arm.Weapons[w].Weapon.Entity?.Scene != null) arm.Weapons[w].Weapon.IsShooting = false; } catch { }
                        arm.Weapons.RemoveAt(w);
                    }
            foreach (var arm in b.GunArms.Where(a => a.Weapons.Count == 0 || b.Detached[a.Shoulder])) foreach (var t in arm.Tools) SetTool(b, t, false);
            b.GunArms.RemoveAll(a => a.Weapons.Count == 0 || b.Detached[a.Shoulder]);
            StopBodyGuns(b, i);
            DropGears(b, i);
            DropConnectors(b, i);
            DropBlades(b, i);   // (GridNpcMelee.cs)
            DropTools(b, i);
        }
        ModLog.Write($"grid npcs: a '{b.Design.Name}' lost its {Role(b.Parts[part])} ({n} part(s) fall)");
    }

    /// <summary>The body's block health: every block on the parts still attached.</summary>
    static float BodyHealth(Body b) => BodyHealth(b, out _, out _, out _);

    /// <summary>The block health of every part still attached; how many blocks; the torso's (main grid's) block health.</summary>
    static float BodyHealth(Body b, out int count, out float torso, out int torsoCount)
    {
        float sum = 0; count = 0; torso = 0; torsoCount = 0;
        for (int i = 0; i < b.Parts.Length; i++)
        {
            if (b.Detached != null && b.Detached[i]) continue;
            var g = b.Grids[i];
            if (!Live(g)) continue;
            foreach (var blk in BlocksOf(g))
            {
                var c = blk.TryGet<CubeBlockComponent>();
                if (c == null) continue;
                sum += c.AbsoluteHealth; count++;
                if (i == 0) { torso += c.AbsoluteHealth; torsoCount++; }
            }
        }
        return sum;
    }

    /// <summary>
    /// How whole the body is (0..1), which is the NPC's health: mostly how many of its blocks are left (a block shot
    /// away, or on a limb that fell off, is gone), a little how damaged the rest are. torsoBlocks: blocks left on the
    /// torso (the main grid); with none left the NPC is dead.
    /// </summary>
    static float Wholeness(Body b, out float torsoLeft)
    {
        float hp = BodyHealth(b, out int count, out _, out int torsoBlocks);
        float byCount = b.InitialCount > 0 ? (float)count / b.InitialCount : 1;
        float byHealth = b.InitialHealth > 0 ? hp / b.InitialHealth : byCount;
        torsoLeft = b.InitialTorsoCount > 0 ? (float)torsoBlocks / b.InitialTorsoCount : (torsoBlocks > 0 ? 1 : 0);
        // blocks destroyed on the parts still attached (shot away, not on a limb that fell off) cost extra: each about
        // two and a half times its share
        int destroyed = 0;
        if (b.InitPartCount != null)
            for (int i = 0; i < b.Parts.Length; i++)
            {
                if (b.Detached[i] || !Live(b.Grids[i])) continue;
                destroyed += Math.Max(0, b.InitPartCount[i] - BlocksOf(b.Grids[i]).Count);
            }
        float extra = b.InitialCount > 0 ? (float)destroyed / b.InitialCount : 0;
        // the torso's blocks count extra: the body is built on it
        return Math.Clamp(0.6f * byCount + 0.25f * torsoLeft + 0.15f * Math.Min(byHealth, 1) - extra, 0, 1);
    }

    // it goes down when this little of the body is left, or of its torso (the health bar is empty there)
    /// <summary>
    /// What the arms may not pass through, and how far they reach: the torso's blocks; each gun arm's blocks with how
    /// close each comes to the torso at rest (it may come that close, no closer); how far an arm reaches from its
    /// shoulder and the upper body from the waist (their fastest turn keeps the far end under the safe speed).
    /// </summary>
    static void ArmReach(Body b)
    {
        b.TorsoPts = Points(b.Parts[0]).ToArray();
        b.TorsoBoxes = Boxes(b.Parts[0]).ToArray();
        HeadClearance(b);
        foreach (var arm in b.GunArms.Concat(b.ToolArms))
        {
            var parts = new List<int> { arm.Shoulder }; parts.AddRange(arm.Chain);
            var pv = Vec(b.Parts[arm.Shoulder].Pivot ?? new float[3]);
            float reach = 0.5f;
            foreach (int pi in parts) foreach (var lp in Points(b.Parts[pi])) reach = MathF.Max(reach, Vector3.Distance(Vector3.Transform(lp, b.RestM[pi]), pv));
            // the shoulder joint itself is left out: there the arm turns right beside the torso (as a joint does); what
            // may not go into the torso is the arm beyond it (its forearm, its hand, its gun), every block of it sampled
            // through about every 0.3 m (a long gun is many points, not one)
            float joint = MathF.Max(0.8f, reach * 0.2f);
            var invTorso = Matrix.Invert(b.RestM[0]);
            var pts = new List<(int, Vector3, float)>();
            // with an elbow, its upper arm is left out as well: raised, it turns right beside the torso from the shoulder
            // down, and a block of it reaching a few centimetres into the torso's side stopped the whole arm short of its
            // aim
            var tested = arm.Elbow >= 0 ? new List<int> { arm.Elbow }.Concat(arm.ElbowChain).Distinct().ToList() : parts;
            foreach (int pi in tested)
                foreach (var (lo, hi) in Boxes(b.Parts[pi]))
                    foreach (var lp in Lattice(lo, hi, 0.3f))
                    {
                        var w = Vector3.Transform(lp, b.RestM[pi]);
                        if (Vector3.Distance(w, pv) < joint) continue;
                        if (InBoxes(b.TorsoBoxes, Vector3.Transform(w, invTorso), 0.15f)) continue;   // (touching it as built)
                        pts.Add((pi, lp, 0f));
                    }
            arm.Pts = pts.ToArray(); arm.Reach = reach;
        }
        if (b.WaistAt.HasValue)
        {
            var w = b.WaistAt.Value; float r = 1f;
            for (int i = 0; i < b.Parts.Length; i++)
            {
                if (b.Lower != null && b.Lower[i]) continue;
                foreach (var lp in Points(b.Parts[i])) { var p = Vector3.Transform(lp, b.RestM[i]); r = MathF.Max(r, MathF.Sqrt((p.X - w.X) * (p.X - w.X) + (p.Z - w.Z) * (p.Z - w.Z))); }
            }
            b.TwistReach = r;
        }
        if (b.GunArms.Count > 0) ModLog.Write($"grid npcs: a '{b.Design.Name}''s gun arms reach {string.Join(", ", b.GunArms.Select(a => $"{a.Reach:0.0} m"))} and keep out of its torso ({b.TorsoBoxes.Length} blocks; {string.Join("/", b.GunArms.Select(a => a.Pts.Length))} points on them); they swing at most {ArmSafeSpeed / b.GunArms.Max(a => a.Reach):0.00} rad/s");
    }

    /// <summary>
    /// How far the head (with whatever is on it: a cockpit) can tip down and up before it would go into the torso: its
    /// blocks, sampled about every 0.3 m, turned about the head's own pivot as its pose turns it (the neck joint itself left
    /// out, and anything touching the torso as built), a little clear of every torso block. Tipped further, the head's
    /// blocks met the torso's: the game's physics shoved them apart, and a pilot's camera in a cockpit on the head jolted.
    /// </summary>
    static void HeadClearance(Body b)
    {
        b.HeadPitchDown = -0.7f; b.HeadPitchUp = 0.7f;
        if (b.HeadPart < 0 || b.Parts[b.HeadPart].Pivot == null || b.TorsoBoxes == null || b.TorsoBoxes.Length == 0) return;
        var pv = Vec(b.Parts[b.HeadPart].Pivot);
        var invTorso = Matrix.Invert(b.RestM[0]);
        var pts = new List<Vector3>();
        for (int i = 0; i < b.Parts.Length; i++)
        {
            if (b.Parts[i].Limb != "head") continue;
            foreach (var (lo, hi) in Boxes(b.Parts[i]))
                foreach (var lp in Lattice(lo, hi, 0.3f))
                {
                    var w = Vector3.Transform(lp, b.RestM[i]);
                    if (Vector3.Distance(w, pv) < 0.4f) continue;                                  // (the neck joint)
                    if (InBoxes(b.TorsoBoxes, Vector3.Transform(w, invTorso), 0.15f)) continue;   // (touching it as built)
                    pts.Add(w);
                }
        }
        if (pts.Count == 0) return;
        bool Clear(float pitch)
        {
            var turn = Matrix.CreateTranslation(-pv) * Matrix.CreateRotationX(pitch) * Matrix.CreateTranslation(pv);
            foreach (var w in pts)
                if (InBoxes(b.TorsoBoxes, Vector3.Transform(Vector3.Transform(w, turn), invTorso), 0.08f)) return false;
            return true;
        }
        const float step = 0.035f;   // (2 degrees)
        float down = 0, up = 0;
        while (down > -0.7f && Clear(down - step)) down -= step;
        while (up < 0.7f && Clear(up + step)) up += step;
        b.HeadPitchDown = down; b.HeadPitchUp = up;
        if (down > -0.69f || up < 0.69f)
            ModLog.Write($"grid npcs: a '{b.Design.Name}''s head tips {-down * 180 / MathF.PI:0} deg down and {up * 180 / MathF.PI:0} deg up at most (further, it would go into its torso)");
    }

    /// <summary>A part's blocks (model blocks and armour) as boxes in its own grid space.</summary>
    static IEnumerable<(Vector3 lo, Vector3 hi)> Boxes(PartRec p)
    {
        var half = (CubeGridCoords.GridToLocal(new Vector3I(1, 1, 1)) - CubeGridCoords.GridToLocal(new Vector3I(0, 0, 0))) * 0.5f;
        half = new Vector3(MathF.Abs(half.X), MathF.Abs(half.Y), MathF.Abs(half.Z));
        (Vector3, Vector3) Box(int[] mn, int[] mx)
        {
            var a = CubeGridCoords.GridToLocal(new Vector3I(mn[0], mn[1], mn[2]));
            var c = CubeGridCoords.GridToLocal(new Vector3I(mx[0], mx[1], mx[2]));
            return (Vector3.Min(a, c) - half, Vector3.Max(a, c) + half);
        }
        foreach (var blk in p.Blocks) if (blk.Min != null && blk.Max != null) yield return Box(blk.Min, blk.Max);
        if (p.Armor != null) foreach (var ar in p.Armor) if (ar.Min != null && ar.Max != null) yield return Box(ar.Min, ar.Max);
    }

    /// <summary>Points through a box, about `step` apart (its corners and faces included), at most 5 a side.</summary>
    static IEnumerable<Vector3> Lattice(Vector3 lo, Vector3 hi, float step)
    {
        var size = hi - lo;
        int nx = Math.Clamp((int)MathF.Ceiling(size.X / step), 1, 4), ny = Math.Clamp((int)MathF.Ceiling(size.Y / step), 1, 4), nz = Math.Clamp((int)MathF.Ceiling(size.Z / step), 1, 4);
        for (int i = 0; i <= nx; i++)
            for (int j = 0; j <= ny; j++)
                for (int k = 0; k <= nz; k++)
                    yield return lo + new Vector3(size.X * i / nx, size.Y * j / ny, size.Z * k / nz);
    }

    static bool InBoxes((Vector3 lo, Vector3 hi)[] boxes, Vector3 p, float margin)
    {
        if (boxes == null) return false;
        foreach (var (lo, hi) in boxes)
            if (p.X > lo.X - margin && p.X < hi.X + margin && p.Y > lo.Y - margin && p.Y < hi.Y + margin && p.Z > lo.Z - margin && p.Z < hi.Z + margin)
                return true;
        return false;
    }

    /// <summary>Does this gun arm, posed so, go into the torso (any point of its blocks inside a torso block)?</summary>
    static bool ArmInTorso(Body b, GunArm arm, Matrix[] pm, Matrix invTorso)
    {
        if (arm.Pts == null || b.TorsoBoxes == null) return false;
        foreach (var (pi, lp, _) in arm.Pts)
        {
            if (b.Detached[pi]) continue;
            var t = Vector3.Transform(Vector3.Transform(lp, pm[pi]), invTorso);
            if (!InBoxes(b.TorsoBoxes, t, 0.05f)) continue;
            if (!arm.TouchDetailLogged) { arm.TouchDetailLogged = true; ModLog.Write($"grid npcs: a '{b.Design.Name}''s {arm.Name}: its {Role(b.Parts[pi])} reached into its torso"); }
            return true;
        }
        return false;
    }

    /// <summary>Has the body a gun left to fire: a gun arm still on it with a weapon block still there?</summary>
    static bool CanFire(Body b)
    {
        foreach (var arm in b.GunArms)
        {
            if (b.Detached[arm.Shoulder]) continue;
            foreach (var (w, part) in arm.Weapons)
                if (!b.Detached[part] && w?.Entity != null && Live(w.Entity)) return true;
        }
        return false;
    }

    const float DeadBelow = 0.36f, TorsoDeadBelow = 0.4f;
    const float ArmBend = 0.3f;   // a hanging gun arm's elbow: a little bent forward

    static Keen.Game2.Simulation.GameSystems.ProjectileSystems.DamageSourceDefinition _weaponDamage;
    static Keen.Game2.Simulation.GameSystems.ProjectileSystems.DamageSourceDefinition WeaponDamage()
    {
        if (_weaponDamage == null)
            Keen.VRage.Library.Utils.Singleton<Keen.VRage.Library.Definitions.DefinitionManager>.Instance
                .TryGetDefinition(new Guid("19b07230-a7eb-400d-aa70-1a4eea2428e5"), out _weaponDamage);   // System/DamageSources/WeaponDamageSource
        return _weaponDamage;
    }

    /// <summary>
    /// The body has its own heading in the world, apart from the NPC's facing (its AI turns it this way and that: taking
    /// cover, glancing at targets of its own, idling). Walking, the body faces the way the NPC goes. Standing with a
    /// target, it turns only when the target is well off where its gun arm can comfortably reach (more than 30 degrees),
    /// then on until the target is a little to its gun side. Otherwise it keeps its heading. At most 45 degrees a second
    /// standing, 90 walking.
    /// </summary>
    // ================= lying on the ground (legless) =================
    static bool _settleErrLogged, _jointErrLogged, _jointPoseErrLogged;

    /// <summary>
    /// Legless, lying where it fell: on the ground as it is there (a slope, a dune, a rock), not on a flat floor through its
    /// NPC's feet (on a slope that floor hangs in the air over the downhill side). The ground under its low points is
    /// felt (rays straight down, every half second: it can be blown away under it), the body tipped to lie along it (at
    /// most 35 degrees) and lowered (or raised) until it rests on it; eased, never faster than it may safely touch it.
    /// </summary>
    static void SettleDown(Session server, Body b, Matrix[] pm, WorldTransform at, double fall, double now, double dt)
    {
        if (b.PartPoints == null || fall < 1) return;   // (once it has fallen: measured on the way down, it dips and rises)
        if (now - b.SettleT >= 0.5) { b.SettleT = now; MeasureGround(server, b, pm, at); }
        float fdt = (float)dt, step = SafeSpeed * fdt;
        b.SettleDrop += Math.Clamp(b.SettleWantDrop - b.SettleDrop, -step, step);
        float gap = 2f * MathF.Acos(Math.Clamp(MathF.Abs(Quaternion.Dot(b.SettleTilt, b.SettleWantTilt)), 0f, 1f));
        if (gap > 1e-4f) b.SettleTilt = Quaternion.Normalize(Quaternion.Slerp(b.SettleTilt, b.SettleWantTilt, MathF.Min(1f, 0.6f * fdt / gap)));
        var m = Matrix.CreateTranslation(-b.SettlePivot) * Matrix.CreateFromQuaternion(b.SettleTilt) * Matrix.CreateTranslation(b.SettlePivot) *
                Matrix.CreateTranslation(0, b.SettleDrop, 0);
        for (int i = 0; i < pm.Length; i++) pm[i] *= m;
    }

    /// <summary>
    /// The ground under a body lying down: under the lowest point of each ninth of it (a 3 x 3 grid over it, seen from
    /// above; its torso, head and legs, not its arms: they aim, and may reach down to the ground), the slope through
    /// those, and how far to lower (or raise) it, tipped along that slope, to rest on it.
    /// </summary>
    static void MeasureGround(Session server, Body b, Matrix[] pm, WorldTransform at)
    {
        var physics = server.TryGet<Keen.VRage.Physics.IPhysics>();
        if (physics == null) return;
        var pts = new List<Vector3>();
        float minX = float.MaxValue, maxX = float.MinValue, minZ = float.MaxValue, maxZ = float.MinValue;
        for (int i = 0; i < pm.Length; i++)
        {
            if (b.Detached[i] || b.Parts[i].Limb == "arm") continue;
            foreach (var pt in b.PartPoints[i])
            {
                var q = Vector3.Transform(pt, pm[i]);
                pts.Add(q);
                minX = MathF.Min(minX, q.X); maxX = MathF.Max(maxX, q.X); minZ = MathF.Min(minZ, q.Z); maxZ = MathF.Max(maxZ, q.Z);
            }
        }
        if (pts.Count == 0) return;
        var low = new Vector3?[9];
        float sx = MathF.Max(1e-3f, (maxX - minX) / 3f), sz = MathF.Max(1e-3f, (maxZ - minZ) / 3f);
        foreach (var q in pts)
        {
            int k = Math.Clamp((int)((q.X - minX) / sx), 0, 2) * 3 + Math.Clamp((int)((q.Z - minZ) / sz), 0, 2);
            if (low[k] == null || q.Y < low[k].Value.Y) low[k] = q;
        }
        var up = Vector3.Transform(Vector3.Up, at.Orientation);
        using var ignored = default(Keen.VRage.Library.Memory.Buffer<Keen.VRage.DCS.Accessors.DEntity>);
        foreach (var g in b.Grids) if (Live(g)) ignored.Add(g.DEntity);
        ignored.Add(b.Npc.DEntity);
        var samples = new List<(Vector3 p, float ground)>();
        foreach (var c in low)
        {
            if (c == null) continue;
            var w = WorldTransform.Transform((Vector3D)c.Value, in at);
            using var hits = default(Keen.VRage.Library.Memory.Buffer<Keen.VRage.Physics.Queries.SweepQueryHit, Keen.VRage.Library.Memory.Inline1<Keen.VRage.Physics.Queries.SweepQueryHit>>);
            var args = new Keen.VRage.Core.Game.GameSystems.Queries.RayCastArgs { Position = w + (Vector3D)(up * 4f), Direction = -up * 40f, IgnoredEntities = ignored };
            physics.CastRay(hits, in args, Keen.VRage.Physics.CollisionPreset.Closest);
            if (hits.Count == 0) continue;
            samples.Add((c.Value, (float)Vector3D.Dot(hits[0].Position - at.Position, (Vector3D)up)));
        }
        if (samples.Count == 0) return;
        // the ground's slope under it (a plane through those points), as far as they show one
        var tilt = Quaternion.Identity;
        var pivot = new Vector3(samples.Average(t => t.p.X), samples.Average(t => t.ground), samples.Average(t => t.p.Z));
        if (samples.Count >= 3 && FitSlope(samples, out float sa, out float sc))
        {
            var n = Vector3.Normalize(new Vector3(-sa, 1f, -sc));
            float ang = MathF.Acos(Math.Clamp(n.Y, -1f, 1f));
            if (ang > 0.02f) tilt = Quaternion.CreateFromAxisAngle(Vector3.Normalize(Vector3.Cross(Vector3.Up, n)), MathF.Min(ang, 35f * MathF.PI / 180f));
        }
        // lowered (or raised) until its lowest point, tipped so, rests on the ground under it
        var turn = Matrix.CreateTranslation(-pivot) * Matrix.CreateFromQuaternion(tilt) * Matrix.CreateTranslation(pivot);
        float clear = float.MaxValue;
        foreach (var (q, g) in samples) clear = MathF.Min(clear, Vector3.Transform(q, turn).Y - g);
        b.SettleWantTilt = tilt; b.SettlePivot = pivot;
        b.SettleWantDrop = Math.Clamp(0.05f - clear, -25f, 10f);
        if (!b.SettleLogged && (MathF.Abs(b.SettleWantDrop) > 0.3f || tilt != Quaternion.Identity))
        {
            b.SettleLogged = true;
            float deg = 2f * MathF.Acos(Math.Clamp(tilt.W, -1f, 1f)) * 180f / MathF.PI;
            ModLog.Write($"grid npcs: a legless '{b.Design.Name}' settles on the ground where it lies: {(b.SettleWantDrop < 0 ? $"{-b.SettleWantDrop:0.0} m lower" : $"{b.SettleWantDrop:0.0} m higher")}, tipped {deg:0} deg along the slope ({samples.Count} points of ground felt)");
        }
    }

    /// <summary>The slope of the ground through some points (height = a x + c z + d, least squares); false: no slope to tell.</summary>
    static bool FitSlope(List<(Vector3 p, float ground)> s, out float a, out float c)
    {
        a = c = 0;
        double n = s.Count, mx = 0, mz = 0, my = 0;
        foreach (var (p, g) in s) { mx += p.X; mz += p.Z; my += g; }
        mx /= n; mz /= n; my /= n;
        double xx = 0, zz = 0, xz = 0, xy = 0, zy = 0;
        foreach (var (p, g) in s)
        {
            double dx = p.X - mx, dz = p.Z - mz, dy = g - my;
            xx += dx * dx; zz += dz * dz; xz += dx * dz; xy += dx * dy; zy += dz * dy;
        }
        double det = xx * zz - xz * xz;
        if (det < 1e-3 * Math.Max(1.0, xx * zz)) return false;   // (the points along a line: no slope across it to tell)
        a = (float)((xy * zz - zy * xz) / det);
        c = (float)((zy * xx - xy * xz) / det);
        return float.IsFinite(a) && float.IsFinite(c);
    }

    // ================= the joints' sounds =================
    /// <summary>Each body joint's hinge or rotor (the server's block), where it is and whether it turns (any thread).</summary>
    static readonly ConcurrentDictionary<Entity, (Vector3D Pos, bool On, double T)> JointSounds = new();

    /// <summary>
    /// How fast each of the body's joints turns (its part against the part it hangs from), for the client: a joint that
    /// turns plays its own hinge's or rotor's moving sound, the game's own (eased, so a walk's turnarounds don't cut it:
    /// on above about 9 degrees a second, off below about 3).
    /// </summary>
    static void JointMotion(Body b, Matrix[] pm, double dt, double now)
    {
        int n = b.Parts.Length;
        if (b.JointPrev == null || b.JointPrev.Length != n) { b.JointPrev = new Quaternion[n]; b.JointSpeed = new float[n]; b.JointOn = new bool[n]; b.JointSeen = new bool[n]; }
        if (dt <= 1e-4) return;
        for (int i = 1; i < n; i++)
        {
            var j = b.Joints[i];
            int parent = b.Parts[i].Parent;
            if (parent < 0 || j == null || b.Detached[i] || b.Detached[parent] || !Live(j.Entity))
            {
                if (j?.Entity != null) JointSounds.TryRemove(j.Entity, out _);
                b.JointSeen[i] = false; b.JointOn[i] = false;
                continue;
            }
            var rel = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(pm[i] * Matrix.Invert(pm[parent])));
            if (!b.JointSeen[i]) { b.JointPrev[i] = rel; b.JointSeen[i] = true; continue; }
            float turned = 2f * MathF.Acos(Math.Clamp(MathF.Abs(Quaternion.Dot(rel, b.JointPrev[i])), 0f, 1f));
            b.JointPrev[i] = rel;
            b.JointSpeed[i] += ((float)(turned / dt) - b.JointSpeed[i]) * MathF.Min(1f, (float)dt * 5f);
            b.JointOn[i] = b.JointOn[i] ? b.JointSpeed[i] > 0.05f : b.JointSpeed[i] > 0.15f;
            JointSounds[j.Entity] = (j.Entity.Data.GetWorldTransform().Position, b.JointOn[i], now);
        }
    }

    // client: each joint's block as the client has it (found by where it is), and whether its sound is on
    static readonly Dictionary<Entity, (Keen.Game2.Client.WorldObjects.CubeBlocks.MechanicalBlocks.MechanicalBlockAudioComponent Audio, Keen.VRage.Core.Game.GameSystems.Audio.AudioEvent? Loop, bool On)> JointAudio = new();
    static System.Reflection.FieldInfo _mechAudioDefRef;
    static System.Reflection.FieldInfo MechAudioDef => _mechAudioDefRef ??= HarmonyLib.AccessTools.Field(typeof(Keen.Game2.Client.WorldObjects.CubeBlocks.MechanicalBlocks.MechanicalBlockAudioComponent), "_definition");
    static System.Reflection.FieldInfo _mechAudioSpatialRef;
    static System.Reflection.FieldInfo MechAudioSpatial => _mechAudioSpatialRef ??= HarmonyLib.AccessTools.Field(typeof(Keen.Game2.Client.WorldObjects.CubeBlocks.MechanicalBlocks.MechanicalBlockAudioComponent), "_audioComponent");
    static System.Reflection.MethodInfo _mechAudioStartRef;
    static System.Reflection.MethodInfo MechAudioStart => _mechAudioStartRef ??= HarmonyLib.AccessTools.Method(typeof(Keen.Game2.Client.WorldObjects.CubeBlocks.MechanicalBlocks.MechanicalBlockAudioComponent), "StartMoveAudio");
    static System.Reflection.MethodInfo _mechAudioStopRef;
    static System.Reflection.MethodInfo MechAudioStop => _mechAudioStopRef ??= HarmonyLib.AccessTools.Method(typeof(Keen.Game2.Client.WorldObjects.CubeBlocks.MechanicalBlocks.MechanicalBlockAudioComponent), "StopMoveAudio");
    static long _jointScanFrame = -1000;
    static bool _jointSoundLogged;

    /// <summary>
    /// Client frame: a body's turning joints play their hinge's or rotor's own moving sound (its start, its running loop,
    /// its stop: as when a player turns one), through the block's own sound on the client. The game plays it only for a
    /// joint its motor turns; a body's joints are turned by the mod.
    /// </summary>
    static void PlayJointSounds()
    {
        if (World.Client == null || MechAudioDef == null || MechAudioStart == null || MechAudioStop == null) return;
        double now = ServerClock.Elapsed.TotalSeconds;
        if (JointSounds.IsEmpty && JointAudio.Count == 0) return;
        // each joint's block on the client, by where it is (now and then: new bodies, a block remade)
        if (_clientFrame - _jointScanFrame >= 30 && (_jointScanFrame = _clientFrame) >= 0 && JointSounds.Keys.Any(k => !JointAudio.ContainsKey(k)))
        {
            var blocks = new List<(Keen.Game2.Client.WorldObjects.CubeBlocks.MechanicalBlocks.MechanicalBlockAudioComponent c, Vector3D p)>();
            foreach (var e in World.Client.GetEntitiesOfType<Keen.Game2.Client.WorldObjects.CubeBlocks.MechanicalBlocks.MechanicalBlockAudioComponent>())
            {
                var c = e.TryGet<Keen.Game2.Client.WorldObjects.CubeBlocks.MechanicalBlocks.MechanicalBlockAudioComponent>();
                if (c != null) blocks.Add((c, e.Data.GetWorldTransform().Position));
            }
            foreach (var kv in JointSounds)
            {
                if (JointAudio.ContainsKey(kv.Key) || now - kv.Value.T > 0.5) continue;
                Keen.Game2.Client.WorldObjects.CubeBlocks.MechanicalBlocks.MechanicalBlockAudioComponent best = null; double bd = 0.75 * 0.75;
                foreach (var (c, pos) in blocks) { double d = (pos - kv.Value.Pos).LengthSquared(); if (d < bd) { bd = d; best = c; } }
                if (best == null) continue;
                var def = MechAudioDef.GetValue(best) as Keen.Game2.Client.WorldObjects.CubeBlocks.MechanicalBlocks.MechanicalBlockAudioDefinition;
                JointAudio[kv.Key] = (best, def?.PositiveMoveAudioEvent ?? def?.NegativeMoveAudioEvent, false);
            }
        }
        // each one on as its joint turns, off as it stops (or its body is gone)
        foreach (var key in JointAudio.Keys.ToList())
        {
            var (audio, loop, on) = JointAudio[key];
            bool live = JointSounds.TryGetValue(key, out var js) && now - js.T < 0.5;
            bool want = live && js.On && loop.HasValue;
            if (audio.Entity?.Scene == null) { JointAudio.Remove(key); continue; }
            if (!live && on && loop.HasValue)
            {
                // its body gone, powered down or the joint shot off: the loop is stopped quietly. The game's own stop
                // also plays the joint's end click, attached to the block; a block that is being handed over (its puppet
                // removed the same frame) throws in AttachEntity there, ~175 ms an exception (210 and 486 ms hitches as
                // two mechs powered down)
                try { (MechAudioSpatial?.GetValue(audio) as Keen.VRage.Audio.Components.SpatialAudioComponent)?.Stop(loop.Value, true); }
                catch (NullReferenceException) { }
                JointAudio.Remove(key); JointSounds.TryRemove(key, out _);
                continue;
            }
            if (want != on && loop.HasValue)
            {
                // (a joint block being destroyed, shot off, can still be in the scene with its sound gone: let it go)
                try { (want ? MechAudioStart : MechAudioStop).Invoke(audio, new object[] { loop.Value }); }
                catch (System.Reflection.TargetInvocationException) { JointAudio.Remove(key); JointSounds.TryRemove(key, out _); continue; }
                JointAudio[key] = (audio, loop, want);
                if (want && !_jointSoundLogged) { _jointSoundLogged = true; ModLog.Write("grid npcs: a body's turning joint plays its hinge's own moving sound"); }
            }
            if (!live) { JointAudio.Remove(key); JointSounds.TryRemove(key, out _); }
        }
        // where bodies' grids were last seen, forgotten a while after (bodies gone, limbs shot off)
        if (_clientFrame % 120 == 0) foreach (var kv in BodyGridSpots) if (now - kv.Value.T > 2) BodyGridSpots.TryRemove(kv.Key, out _);
    }

    // ================= what a body's NPC and its landing gears don't play =================
    /// <summary>The NPCs that wear a body (or carry a drawn one): set when the body is attached (any thread).</summary>
    static readonly ConcurrentDictionary<Entity, byte> PuppetNpcs = new();
    /// <summary>Where each grid of a live body is (the server's, any thread): the client knows its own copies by it.</summary>
    static readonly ConcurrentDictionary<Entity, (Vector3D Pos, double T)> BodyGridSpots = new();
    static bool _barkLogged, _gearLogged;

    /// <summary>BodyBarkPatch: is this a body's NPC (its AI's voice lines would come out of a robot)?</summary>
    internal static bool SilenceBark(Entity npc)
    {
        if (npc == null || !(PuppetNpcs.ContainsKey(npc) || Shielded.ContainsKey(npc))) return false;
        if (!_barkLogged) { _barkLogged = true; ModLog.Write("grid npcs: a body NPC's voice line is dropped (they never speak)"); }
        return true;
    }

    /// <summary>
    /// BodyLandingGearPatch (client): is this block on a live body's grid (a landing gear as a foot: its lock clicks as the
    /// foot comes near the ground and leaves it, step after step)?
    /// </summary>
    internal static bool OnBodyGrid(Entity block)
    {
        if (BodyGridSpots.IsEmpty || block == null) return false;
        var grid = block.TryGet<CubeBlockComponent>()?.Grid?.Entity;
        if (grid == null) return false;
        var pos = grid.Data.GetWorldTransform().Position;
        double now = ServerClock.Elapsed.TotalSeconds;
        foreach (var spot in BodyGridSpots.Values)
            if (now - spot.T < 1.0 && (spot.Pos - pos).LengthSquared() < 1.5 * 1.5)
            {
                if (!_gearLogged) { _gearLogged = true; ModLog.Write("grid npcs: a landing gear on a body makes no sound (its lock clicks dropped)"); }
                return true;
            }
        return false;
    }

    // ================= backing away from a target too close for its guns =================
    static bool _backOffErrLogged;

    /// <summary>Is this body NPC backing away from a target too close for its guns (the mod walks it meanwhile)?</summary>
    internal static bool IsBackingOff(Entity npc) => npc != null && Bodies.Any(b => b.Npc == npc && b.BackingOff);

    /// <summary>
    /// Starts backing away from its target: straight away from it if that way is clear (no wall, no drop), else the
    /// nearest clear way round; no way clear, it stays (and looks again a while later). Its own AI rests meanwhile, as it
    /// does for a pilot: the mod walks it.
    /// </summary>
    static void StartBackOff(Session server, Body b, WorldTransform at, Vector3 away, float close, double now)
    {
        float d = away.Length();
        var up = Vector3.Transform(Vector3.Up, at.Orientation);
        var back = -Vector3.Transform(Vector3.Forward, at.Orientation); back -= up * Vector3.Dot(back, up);
        var dir0 = d > 0.1f ? away / d : (back.LengthSquared() > 1e-6f ? Vector3.Normalize(back) : Vector3.Zero);
        if (dir0 == Vector3.Zero) { b.BackOffNext = now + 2; return; }
        float? turn = null;
        foreach (float t in new[] { 0f, 0.6f, -0.6f, 1.2f, -1.2f })
            if (ClearBehind(server, b, at, Vector3.Transform(dir0, Quaternion.CreateFromAxisAngle(up, t)))) { turn = t; break; }
        if (turn == null)
        {
            b.BackOffNext = now + 2;
            if (now - b.BackOffLoggedAt > 10) { b.BackOffLoggedAt = now; ModLog.Write($"grid npcs: a '{b.Design.Name}' can't back away from a target {d:0.0} m off (a wall or a drop behind it)"); }
            return;
        }
        try { Find<Keen.VRage.AI.BehaviorTree.Components.BehaviorTreeComponent>(b.Npc)?.Stop(); } catch { }
        var mv = b.Npc.TryGet<Keen.Game2.Simulation.GameSystems.AI.AIMovementComponent>();
        try { mv?.ClearFacingOverride(); } catch { }
        try { mv?.Stop(); } catch { }
        b.BackingOff = true; b.BackOffFrom = b.Target; b.BackOffTurn = turn.Value; b.BackOffTries = 0;
        b.BackOffAt = b.BackOffCheckT = now; b.BackOffCheckD = d; b.BackOffOnT = -1;
        b.BackOffFar = MathF.Max(close + 3f, b.Design.Height);
        if (now - b.BackOffLoggedAt > 10)
        {
            b.BackOffLoggedAt = now;
            ModLog.Write($"grid npcs: a '{b.Design.Name}' backs away from a target too close for its guns ({d:0.0} m off, under {close:0.0} m){(turn.Value != 0 ? $", {turn.Value * 180 / MathF.PI:0} deg round (the way straight back is blocked)" : "")}, facing it, out to {b.BackOffFar:0} m (its own AI rests meanwhile)");
        }
    }

    /// <summary>
    /// Each tick while it backs away: walked away from the target (the game's stick, as a pilot's keys walk it), turning
    /// to face it. It stops when one of its guns has been on the target a moment, when it is far enough (its own height,
    /// at least), when it gets no further (a wall, a drop, the target following it), after 6 s, or when the target is gone.
    /// </summary>
    static void UpdateBackOff(Session server, Body b, double now)
    {
        if (!b.BackingOff) return;
        if (b.Piloted) { b.BackingOff = false; b.BackOffFrom = null; return; }   // a pilot drives it now (getting out wakes its AI)
        if (b.Legless) { EndBackOff(b, now, "it lost its legs", 0); return; }
        var t = b.BackOffFrom;
        if (t == null || b.Target != t || !Alive(server, t)) { EndBackOff(b, now, "its target is gone or another chosen", 2); return; }
        Vector3D tp;
        try { tp = TargetPoint(b); } catch { EndBackOff(b, now, "its target is gone", 2); return; }
        var at = b.Npc.Data.GetWorldTransform();
        var up = Vector3.Transform(Vector3.Up, at.Orientation);
        var rel = (Vector3)(at.Position - tp); rel -= up * Vector3.Dot(rel, up);
        float d = rel.Length();
        if (d >= b.BackOffFar) { EndBackOff(b, now, "far enough", 2, d); return; }
        if (b.GunArms.Any(a => a.Firing))
        {
            if (b.BackOffOnT < 0) b.BackOffOnT = now;
            else if (now - b.BackOffOnT > 0.4) { EndBackOff(b, now, "its guns are on the target", 2, d); return; }
        }
        else b.BackOffOnT = -1;
        if (now - b.BackOffAt > 6) { EndBackOff(b, now, "it has backed away long enough", 1.5, d); return; }
        var back = -Vector3.Transform(Vector3.Forward, at.Orientation); back -= up * Vector3.Dot(back, up);
        var away = d > 0.1f ? rel / d : (back.LengthSquared() > 1e-6f ? Vector3.Normalize(back) : Vector3.Zero);
        var dir = Vector3.Transform(away, Quaternion.CreateFromAxisAngle(up, b.BackOffTurn));
        if (now - b.BackOffCheckT >= 1.0)
        {
            if (d - b.BackOffCheckD < 0.3f || !ClearBehind(server, b, at, dir))
            {
                // no further this way (a wall, a drop, the target keeping up with it): another way round (a few tries),
                // else it stops a moment and starts again (it used to wait 6 s with its target at its legs)
                float? turn = null;
                foreach (float t2 in new[] { 0f, 0.8f, -0.8f, 1.6f, -1.6f })
                {
                    if (MathF.Abs(t2 - b.BackOffTurn) < 0.1f) continue;
                    if (ClearBehind(server, b, at, Vector3.Transform(away, Quaternion.CreateFromAxisAngle(up, t2)))) { turn = t2; break; }
                }
                if (turn == null || ++b.BackOffTries > 3) { EndBackOff(b, now, "it can't back away any further", 1.5, d); return; }
                b.BackOffTurn = turn.Value;
            }
            b.BackOffCheckT = now; b.BackOffCheckD = d;
        }
        // walked away from it (the game's stick: its larger axis is the speed), a little faster than its walk
        var local = Vector3.Transform(dir, Quaternion.Inverse(at.Orientation)); local.Y = 0;
        float big = MathF.Max(MathF.Abs(local.X), MathF.Abs(local.Z));
        var stick = big > 1e-4f ? local / big * MathF.Min(b.StickMax, b.WalkStick * 1.25f) : Vector3.Zero;
        // turning to face it as it goes (at a big body's pace)
        float yaw = 0;
        var lt = Vector3.Transform((Vector3)(tp - at.Position), Quaternion.Inverse(at.Orientation));
        if (lt.X * lt.X + lt.Z * lt.Z > 0.25f)
        {
            float off = MathF.Atan2(lt.X, -lt.Z);   // + to the right (the game's own turn)
            float size = Math.Max(1f, b.Design.Height / 1.8f);
            float perTick = MathF.Max(0.5f, 1.4f / MathF.Sqrt(size)) / 60f;
            if (MathF.Abs(off) > 0.035f) yaw = Math.Clamp(off, -perTick, perTick);
        }
        b.Npc.Data.Set(new Keen.Game2.Simulation.WorldObjects.Movement.ControlData { Movement = stick, Rotation = new Vector3(0, yaw, 0) });
    }

    /// <summary>It stops backing away: its own AI takes over again (and its guns get a few seconds on the target before
    /// it is set aside for another). wait: how long before it may back away again.</summary>
    static void EndBackOff(Body b, double now, string why, double wait, float d = -1)
    {
        b.BackingOff = false; b.BackOffFrom = null;
        b.BackOffNext = now + wait;
        b.OnSince = now;
        try { b.Npc.Data.Set(new Keen.Game2.Simulation.WorldObjects.Movement.ControlData()); } catch { }
        var mv = b.Npc.TryGet<Keen.Game2.Simulation.GameSystems.AI.AIMovementComponent>();
        try { mv?.ClearFacingOverride(); } catch { }
        try { mv?.Stop(); } catch { }
        var tree = Find<Keen.VRage.AI.BehaviorTree.Components.BehaviorTreeComponent>(b.Npc);
        try { if (tree != null) TreePaused?.SetValue(tree, false); } catch (Exception e) { ModLog.Error("grid npc: waking its AI after backing away", e); }
        if (now - b.BackOffEndLoggedAt > 10)
        {
            b.BackOffEndLoggedAt = now;
            ModLog.Write($"grid npcs: a '{b.Design.Name}' stops backing away: {why}{(d >= 0 ? $" ({d:0.0} m from its target)" : "")}; its own AI takes over again");
        }
    }

    /// <summary>
    /// Can it back away that way: nothing in the way for a few strides (its own body and its target aside) and ground under
    /// where it would step (no drop of more than 2.5 m)?
    /// </summary>
    static bool ClearBehind(Session server, Body b, WorldTransform at, Vector3 dir)
    {
        try
        {
            var physics = server.TryGet<Keen.VRage.Physics.IPhysics>();
            if (physics == null) return true;
            var up = Vector3.Transform(Vector3.Up, at.Orientation);
            float len = 1.5f + b.Design.Height * 0.25f;
            using var ignored = default(Keen.VRage.Library.Memory.Buffer<Keen.VRage.DCS.Accessors.DEntity>);
            foreach (var g in b.Grids) if (Live(g)) ignored.Add(g.DEntity);
            ignored.Add(b.Npc.DEntity);
            if (Live(b.Target)) ignored.Add(b.Target.DEntity);
            using var wall = default(Keen.VRage.Library.Memory.Buffer<Keen.VRage.Physics.Queries.SweepQueryHit, Keen.VRage.Library.Memory.Inline1<Keen.VRage.Physics.Queries.SweepQueryHit>>);
            var across = new Keen.VRage.Core.Game.GameSystems.Queries.RayCastArgs { Position = at.Position + (Vector3D)(up * 1.8f), Direction = dir * len, IgnoredEntities = ignored };
            physics.CastRay(wall, in across, Keen.VRage.Physics.CollisionPreset.Closest);
            if (wall.Count > 0) return false;
            using var ground = default(Keen.VRage.Library.Memory.Buffer<Keen.VRage.Physics.Queries.SweepQueryHit, Keen.VRage.Library.Memory.Inline1<Keen.VRage.Physics.Queries.SweepQueryHit>>);
            var down = new Keen.VRage.Core.Game.GameSystems.Queries.RayCastArgs { Position = at.Position + (Vector3D)(dir * len + up * 2f), Direction = -up * 5f, IgnoredEntities = ignored };
            physics.CastRay(ground, in down, Keen.VRage.Physics.CollisionPreset.Closest);
            if (ground.Count == 0) return false;
            return Vector3D.Dot(ground[0].Position - at.Position, (Vector3D)up) > -2.5;
        }
        catch { return true; }
    }

    // ================= a player at the controls =================
    // Local: the pilot's keys as the cockpit has them (X right, Y up: Space/C, -Z ahead); Rot: that cockpit's orientation;
    // Eye: the camera the reticle is seen from; Up: the reticle's top (where the cockpit's top should be: Q/E roll it)
    sealed record PilotIn(Vector3 Local, Quaternion Rot, Vector3D? Aim, bool Fire, double T, Vector3D? Eye, Vector3? Up = null);

    /// <summary>
    /// The pilot's keys in the world, level: W/S along where the cockpit looks and A/D across it, both laid flat against up
    /// (the cockpit is the head, which tips up and down with the aim: W with the head tipped up was a climb, and lifted the
    /// body off as it walked), Space and C straight up and down.
    /// </summary>
    static Vector3 LevelMove(Vector3 local, Quaternion rot, Vector3 up)
    {
        var fwd = Vector3.Transform(Vector3.Forward, rot);
        var right = Vector3.Transform(Vector3.Right, rot);
        fwd -= up * Vector3.Dot(fwd, up);
        right -= up * Vector3.Dot(right, up);
        if (fwd.LengthSquared() < 1e-4f) fwd = Vector3.Cross(up, right);     // (looking straight up or down)
        if (right.LengthSquared() < 1e-4f) right = Vector3.Cross(fwd, up);
        if (fwd.LengthSquared() < 1e-8f || right.LengthSquared() < 1e-8f) return up * local.Y;
        fwd = Vector3.Normalize(fwd); right = Vector3.Normalize(right);
        return right * local.X + up * local.Y - fwd * local.Z;
    }
    /// <summary>
    /// A cockpit grid's keys (ControlData.Movement) as the cockpit sees them, with the cockpit's own turn in the world. The
    /// game turns the keys into the grid's frame (the cockpit's turn on its grid: ControlReferenceOrientation); laid flat
    /// with the grid's axes they were mixed wherever the cockpit isn't square on its grid.
    /// </summary>
    static (Vector3 Keys, Quaternion Rot) CockpitKeys(Entity grid, Vector3 movement, Quaternion gridRot)
    {
        try
        {
            if (grid.Data.TryGet<Keen.Game2.Simulation.WorldObjects.Movement.ControlReferenceOrientation>(out var r))
            {
                var q = r.Orientation;
                float n = q.LengthSquared();
                if (float.IsFinite(n) && n > 0.5f)
                {
                    q = Quaternion.Normalize(q);
                    return (Vector3.Transform(movement, Quaternion.Inverse(q)), Quaternion.Concatenate(q, gridRot));
                }
            }
        }
        catch { }
        return (movement, gridRot);
    }
    static readonly ConcurrentDictionary<Entity, PilotIn> PilotInputs = new();      // by the server's NPC: what its pilot does (client frame)
    static readonly ConcurrentDictionary<Entity, Vector3D> PilotedSeats = new();    // by the server's NPC: where its piloted cockpit's grid is
    static readonly ConcurrentDictionary<Entity, Vector3D> SeatGrids = new();       // by the server's NPC: where every drivable body's cockpit grid is
    // by the server's NPC: where its gyroscopes point the piloted body (its centre of mass, front and up; Pitches: it turns
    // up and down too, flying on them, else only flat)
    sealed record GyroMark(Vector3D Com, Vector3 Fwd, Vector3 Up, bool Pitches);
    static readonly ConcurrentDictionary<Entity, GyroMark> GyroMarks = new();
    static readonly System.Diagnostics.Stopwatch PilotClock = System.Diagnostics.Stopwatch.StartNew();
    static bool _pilotErrLogged, _clientDiagLogged, _fireErrLogged, _customDriveErrLogged;
    static volatile bool LocalFire, LocalSprint; static double LocalFireT;   // client frame: the local player holds the fire button, Shift

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

    /// <summary>The left mouse button is down, with the game's own window in front (nothing else's clicks count).</summary>
    static bool LeftButtonDown() => KeyDown(0x01);

    /// <summary>A key or button is down (a Windows virtual key), with the game's own window in front.</summary>
    static bool KeyDown(int vk)
    {
        try
        {
            var w = GetForegroundWindow();
            if (w == IntPtr.Zero) return false;
            GetWindowThreadProcessId(w, out uint pid);
            if (pid != (uint)Environment.ProcessId) return false;
            return (GetAsyncKeyState(vk) & 0x8000) != 0;
        }
        catch { return false; }
    }

    /// <summary>
    /// Client frame: the key of the drivable body whose cockpit grid is here (within 2 m), else null.
    /// </summary>
    internal static Entity BodySeatAt(Vector3D gridPos)
    {
        Entity key = null; double best = 2.0 * 2.0;
        foreach (var kv in SeatGrids)
        {
            double d = (kv.Value - gridPos).LengthSquared();
            if (d < best) { best = d; key = kv.Key; }
        }
        return key;
    }

    sealed record SeatMatch(Entity Grid, Entity Key);
    static volatile SeatMatch _seatMatch;   // (client) the cockpit grid last matched to its body

    /// <summary>
    /// Client frame: the body whose cockpit grid this is, else null. Matched by place once (within 2 m), then kept while
    /// the body is there: flying, the client's copy of the grid trails the server's by metres, and the mod's reticle and
    /// the game's took turns frame by frame.
    /// </summary>
    internal static Entity BodySeatOf(Entity grid)
    {
        if (grid == null) return null;
        var pos = grid.Data.GetWorldTransform().Position;
        var m = _seatMatch;
        if (m != null && m.Grid == grid && SeatGrids.TryGetValue(m.Key, out var p) && (p - pos).LengthSquared() < 50.0 * 50.0) return m.Key;
        var key = BodySeatAt(pos);
        if (key != null) _seatMatch = new SeatMatch(grid, key);
        return key;
    }

    /// <summary>
    /// Client frame, from the cockpit's own reticle job (the game's target-based gyro mode), for a body's cockpit: moves
    /// the reticle as the game does for a ship (the mouse moves it about the cockpit's view; it stays put in the world as
    /// the cockpit turns) and passes it, the movement keys and the fire button to the body (the server).
    /// </summary>
    internal static void BodyReticle(Entity key, CubeBlockComponent block, ref Keen.Game2.Simulation.WorldObjects.Movement.MovementInputs inputs)
    {
        var grid = block.Grid;
        if (grid?.Entity == null) return;
        var data = grid.Data.Get<Keen.Game2.Simulation.WorldObjects.Movement.TargetControlData>();
        var bw = block.Entity.Data.GetWorldTransform();
        var inv = Quaternion.Inverse(bw.Orientation);
        // the game keeps the reticle's orientation relative to the cockpit's turn on its grid (TargetOrientation *
        // RelativeCockpitOrientation is where it points); its third-person camera reads it that way too
        var rel = WorldTransform.GetRelativeTransform(bw, grid.Entity.Data.GetWorldTransform()).Orientation;
        var target = data.TargetOrientation * rel;
        // where the reticle is, seen from the cockpit (-Z ahead); behind or far off to the side: straight ahead again
        var dir = Vector3.Transform(Vector3.Forward, target);
        var local = Vector3.Transform(dir, inv);
        if (!(local.Z < -0.2f) || float.IsNaN(local.X)) local = Vector3.Forward;
        var flat = local / MathF.Abs(local.Z);
        // the mouse moves it (as the game's own reticle: across the view)
        var n = Vector3.Normalize(new Vector3(Math.Clamp(flat.X + inputs.Yaw, -2.5f, 2.5f), Math.Clamp(flat.Y - inputs.Pitch, -2.5f, 2.5f), -1f));
        var world = Vector3.Normalize(Vector3.Transform(n, bw.Orientation));
        // its top: flying on its gyroscopes, the reticle keeps its own (as a ship's: the cockpit turning doesn't roll it)
        // and Q/E roll it about where it points, as the game's ships do (0.1 rad a frame at 60 fps, eased in over ~3 s
        // held; only while its top is within 90 deg of the cockpit's); walking, the cockpit's own
        bool rolls = GyroMarks.TryGetValue(key, out var gm0) && gm0.Pitches;
        var cockUp = Vector3.Transform(Vector3.Up, bw.Orientation);
        var up = rolls ? Vector3.Transform(Vector3.Up, target) : cockUp;
        if (MathF.Abs(Vector3.Dot(world, up)) > 0.99f) up = cockUp;
        if (MathF.Abs(Vector3.Dot(world, up)) > 0.99f) up = Vector3.Transform(Vector3.Backward, bw.Orientation);
        var aimRot = Quaternion.CreateFromForwardUp(world, up);
        double tNow = PilotClock.Elapsed.TotalSeconds;
        float rollIn = inputs.RollLeft - inputs.RollRight;
        if (rolls && rollIn != 0f)
        {
            if (_rollSince < 0) _rollSince = tNow;
            float held = (float)(tNow - _rollSince);
            float ramp = Math.Clamp(held * held / (3.25f * 3.25f), 0.15f, 1f);
            float frames = (float)Math.Clamp((tNow - _reticleT) * 60.0, 0.0, 4.0);
            if (Vector3.Dot(Vector3.Transform(Vector3.Up, aimRot), cockUp) >= 0f)
                aimRot = Quaternion.Normalize(aimRot * Quaternion.CreateFromEuler(new Vector3(0f, 0f, 0.1f * ramp * rollIn * frames)));
        }
        else _rollSince = -1;
        _reticleT = tNow;
        data.TargetOrientation = aimRot * Quaternion.Inverse(rel);
        data.RelativeCockpitOrientation = rel;
        float dist = data.TargetingDistanceInM > 5f ? data.TargetingDistanceInM : 300f;
        data.LastDistance = dist;
        data.ControlInputVector = bw.Position + (Vector3D)(world * dist);
        // the gyro mark (the game's dot for where a ship points: its centre of mass, ahead along its front): where the
        // body's gyroscopes point it, so it settles in the reticle once the body faces there, as a ship's does. It was the
        // head's front, which tips and turns to look on its own, so it wandered and never sat in the reticle. Walking, the
        // body turns only flat: the mark takes the reticle's height.
        data.ControlForwardVector = bw.Position + (Vector3D)(Vector3.Transform(Vector3.Forward, bw.Orientation) * dist);
        if (GyroMarks.TryGetValue(key, out var gm))
        {
            var f = gm.Fwd;
            if (!gm.Pitches)
            {
                float rise = Math.Clamp(Vector3.Dot(world, gm.Up), -1f, 1f);
                f = Vector3.Normalize(gm.Fwd * MathF.Sqrt(1f - rise * rise) + gm.Up * rise);
            }
            if (!float.IsNaN(f.X)) data.ControlForwardVector = gm.Com + (Vector3D)(f * dist);
        }
        data.Operable = true;
        grid.Data.Set(data);
        // what the pilot does, for the body
        var move = new Vector3(inputs.Right - inputs.Left, inputs.Up - inputs.Down, inputs.Backward - inputs.Forward);
        bool fire = false;
        try
        {
            var mouse = World.Client?.TryGet<Keen.VRage.Input.IInputManager>()?.Mouse;
            fire = mouse != null && Keen.VRage.Core.Input.MouseInputs.Left.IsActive(mouse);
        }
        catch { }
        PilotInputs[key] = new PilotIn(move, bw.Orientation, data.ControlInputVector, fire, PilotClock.Elapsed.TotalSeconds, World.HasCamera ? World.CameraPos : null,
                                       Vector3.Transform(Vector3.Up, aimRot));
        NoteLocalPilot(key);   // (X in this cockpit switches the body's thrusters; ReadPilot leaves this body to this)
        // how far the pilot's view and the reticle sit off the body's front, every 20 s seated
        if (_viewLogs < 12 && tNow - _viewLoggedAt > 20 && GyroMarks.TryGetValue(key, out var gv))
        {
            _viewLoggedAt = tNow; _viewLogs++;
            var gr = Vector3.Cross(gv.Fwd, gv.Up);
            float Yaw(Vector3 v)
            {
                v -= gv.Up * Vector3.Dot(v, gv.Up);
                return v.LengthSquared() > 1e-6f ? MathF.Atan2(-Vector3.Dot(v, gr), Vector3.Dot(v, gv.Fwd)) * 180f / MathF.PI : 0f;
            }
            float viewYaw = Yaw(Vector3.Transform(Vector3.Forward, bw.Orientation));
            ModLog.Write($"grid npcs: the pilot's view looks {viewYaw:0} deg left of where the body faces; the reticle {Yaw(world) - viewYaw:0} deg left of the view");
        }
    }
    static double _rollSince = -1, _reticleT, _viewLoggedAt = -100;   // (client) Q/E held since; the reticle's last frame; the view's last log
    static int _viewLogs;
    static System.Reflection.PropertyInfo _treePausedRef;
    static System.Reflection.PropertyInfo TreePaused => _treePausedRef ??= HarmonyLib.AccessTools.Property(typeof(Keen.VRage.AI.BehaviorTree.Components.BehaviorTreeComponent), "IsPaused");

    /// <summary>
    /// A body's cockpit in the game's angular gyro mode has no reticle, so the mouse neither aimed nor turned the body:
    /// set to the targeting reticle mode, the game's default, which every body's cockpit is driven by. Its own cockpit
    /// only, never a ship's.
    /// </summary>
    internal static void TargetGyroMode(Entity seat, string name)
    {
        try
        {
            var ck = seat?.TryGet<Keen.Game2.Simulation.WorldObjects.CubeBlocks.CockpitComponent>();
            if (ck == null || ck.TargetBasedGyro) return;
            ck.TargetBasedGyro = true;
            ModLog.Write($"grid npcs: a '{name}''s cockpit was in the angular gyro mode (no reticle: the mouse couldn't aim or turn the body): set to the targeting reticle mode");
        }
        catch (Exception e) { ModLog.Error("grid npc: its cockpit's gyro mode", e); }
    }

    /// <summary>Is a player driving this body NPC (any thread)?</summary>
    internal static bool IsPiloted(Entity npc) => npc != null && PilotedSeats.ContainsKey(npc);

    /// <summary>
    /// A player sitting in an ally body's cockpit drives it: its own AI rests (its behaviour tree paused), it walks the
    /// way they steer (WASD, as the cockpit sees it: W toward where it looks), keeps facing where they aim (the cockpit's
    /// targeting reticle, the game's target-based gyro mode), and its guns fire while they hold the fire button. When
    /// they get out, its AI takes over again.
    /// </summary>
    static void UpdatePilot(Session server, Body b, double now)
    {
        Entity pilot = null;
        if (b.Ally && b.Seat != null && b.SeatPart >= 0 && !b.Detached[b.SeatPart] && b.Seat.Entity?.Scene != null) pilot = b.Seat.Pilot;
        if (pilot != null)
        {
            var ids = server.TryGet<INPCIdentityProvider>();
            if (pilot == b.Npc || (ids != null && ids.IsNPC(pilot))) pilot = null;   // a player only
        }
        var mv = b.Npc.TryGet<Keen.Game2.Simulation.GameSystems.AI.AIMovementComponent>();
        var tree = Find<Keen.VRage.AI.BehaviorTree.Components.BehaviorTreeComponent>(b.Npc);
        if (pilot != null && !b.Piloted)
        {
            b.Piloted = true; b.Pilot = pilot; b.PilotAim = null; b.PilotReticle = null; b.PilotFire = false; b.PilotMoving = false; b.PilotLogged = null;
            PilotInputs.TryRemove(b.Npc, out _);
            try { tree?.Stop(); } catch { }
            try { mv?.Stop(); } catch { }
            b.Target = null; b.TargetBlock = null;
            ModLog.Write($"grid npcs: a player took the controls of a '{b.Design.Name}' (its own AI rests{(tree == null ? ", no behaviour tree found" : "")})");
            TargetGyroMode(b.Seat.Entity, b.Design.Name);   // (the mouse aims it: its cockpit's reticle)
        }
        else if (pilot == null && b.Piloted)
        {
            b.Piloted = false; b.Pilot = null; b.PilotAim = null; b.PilotReticle = null; b.PilotFire = false;
            PilotedSeats.TryRemove(b.Npc, out _); PilotInputs.TryRemove(b.Npc, out _); GyroMarks.TryRemove(b.Npc, out _);
            try { mv?.ClearFacingOverride(); } catch { }
            try { b.Npc.Data.Set(new Keen.Game2.Simulation.WorldObjects.Movement.ControlData()); } catch { }
            try { mv?.Stop(); } catch { }
            // (parked, its AI keeps resting; in the air, it wakes once it has landed)
            if (b.Flying) b.AiStoppedForFlight = true;
            else if (!b.Held && !NoBrain(b)) try { if (tree != null) TreePaused?.SetValue(tree, false); } catch (Exception e) { ModLog.Error("grid npc: waking its AI", e); }
            b.TargetFrame = -1000;
            ModLog.Write($"grid npcs: the player left the controls of a '{b.Design.Name}': {(b.Parked ? "it stays parked" : NoBrain(b) ? (b.Flying ? "it comes down and stands by (no working Mecha Brain)" : "it stands by (no working Mecha Brain)") : b.Flying ? "it comes down, then its own AI takes over again" : "its own AI takes over again")}");
        }
        if (!b.Piloted) return;

        var seatGrid = b.Grids[b.SeatPart];
        var sw = seatGrid.Data.GetWorldTransform();
        PilotedSeats[b.Npc] = sw.Position;
        // what the pilot does: from the client (their own input, fresh), else what the server's copy of the cockpit's grid has
        Vector3 move = Vector3.Zero, keys = Vector3.Zero; Quaternion keysRot = sw.Orientation; Vector3D? aim = null, eye = null; bool fire = false; string from = null;
        Vector3? aimUp = null;
        Vector3 pilotUp = Vector3.Up;
        // (the cockpit passes its keys and reticle on when they change: the latest holds until the next)
        fire = LocalFire && PilotClock.Elapsed.TotalSeconds - LocalFireT < 0.5;   // the fire button: read every client frame
        if (PilotInputs.TryGetValue(b.Npc, out var pin))
        { keys = pin.Local; keysRot = pin.Rot; aim = pin.Aim; eye = pin.Eye; aimUp = pin.Up; from = "the client"; }
        else
        {
            try
            {
                if (seatGrid.Data.TryGet<Keen.Game2.Simulation.WorldObjects.Movement.ControlData>(out var cd)) { (keys, keysRot) = CockpitKeys(seatGrid, cd.Movement, sw.Orientation); from = "the server"; }
                if (seatGrid.Data.TryGet<Keen.Game2.Simulation.WorldObjects.Movement.TargetControlData>(out var tc)) aim = tc.ControlInputVector;
            }
            catch { }
        }
        {
            // up: against the gravity felt here; with none, the body's own up (in the air its turn, else its NPC's)
            var pg = FeltGravity(server, b, sw.Position);
            float pgl = pg.Length();
            var bodyUp = pgl > 0.05f ? -pg / pgl
                       : b.Flying ? Vector3.Transform(Vector3.Up, b.FlyRot) : Vector3.Transform(Vector3.Up, b.Npc.Data.GetWorldTransform().Orientation);
            move = LevelMove(keys, keysRot, bodyUp);
            pilotUp = bodyUp;
            // (its seat on its head, turned round with it: the keys are the body's own, W ahead of the body: GridNpcFlip.cs)
            if (SeatFacesBack(b)) move = TurnedRound(move, bodyUp);
        }
        if (from != null && b.PilotLogged != from) { b.PilotLogged = from; ModLog.Write($"grid npcs: the pilot's controls come from {from} (aim {(aim.HasValue ? "the cockpit's reticle" : "straight ahead: no reticle")})"); }
        // no reticle (the cockpit in its angular gyro mode): it aims straight ahead of the body, at its cockpit's height
        // (never ahead of the cockpit itself: the head turns toward its aim, which would turn the aim away again) in the
        // air: level along the heading it has, from its centre of mass (its NPC is carried tilted with it, and the aim from
        // its cockpit turned it toward a point that rose as it turned: it flew itself round)
        bool levelAim = !aim.HasValue && b.Flying && b.FlyHeading != Vector3.Zero;
        if (levelAim)
        {
            var com = b.FlyPos + (Vector3D)Vector3.Transform(b.ComLocal, b.FlyRot);
            aim = com + (Vector3D)(b.FlyHeading * 200f);
        }
        Vector3D? reticle = aim;
        if (!aim.HasValue)
        {
            var nt = b.Npc.Data.GetWorldTransform();
            var f = Vector3.Transform(Vector3.Forward, nt.Orientation);
            if (MathF.Abs(b.Yaw) > 1e-4f) f = Vector3.Transform(f, Quaternion.CreateFromAxisAngle(Vector3.Transform(Vector3.Up, nt.Orientation), b.Yaw));
            aim = sw.Position + (Vector3D)(f * 200f);
        }
        // the guns close in on what the reticle covers (the first thing under it as the camera sees it, in first person or
        // from behind the body), not on its point far off: from below the cockpit they would pass under anything nearer
        else if (eye.HasValue && !levelAim)
        {
            var hit = ReticleHit(server, b, eye.Value, aim.Value, sw.Position);
            if (hit.HasValue)
            {
                if (!b.ReticleHitLogged) { b.ReticleHitLogged = true; ModLog.Write($"grid npcs: the pilot's guns aim at what the reticle covers ({(hit.Value - sw.Position).Length():0} m from the cockpit)"); }
                aim = hit;
            }
        }
        // the fire button fires the guns the pilot has picked on the cockpit's hotbar, as in any ship: with anything else
        // picked (a tool, a block's action) or nothing, the click is the game's
        b.PilotGuns = PickedBlocks(b);
        if (fire && (b.PilotGuns == null || !b.GunArms.Any(a => ArmPicked(b, a))))
        {
            if (!b.PilotNoGunLogged) { b.PilotNoGunLogged = true; ModLog.Write($"grid npcs: a piloted '{b.Design.Name}''s guns hold fire: none of them is picked on its cockpit's hotbar (the click is the game's)"); }
        }
        // turned round (GridNpcFlip.cs), from the reticle only (aimed straight ahead of the body, it stays ahead): its
        // seat on its head turned round, the body faces away from the view and its head looks at the reticle; its aim
        // turned round, its guns and tools aim the other way
        // (where its head looks: the reticle, turned in the body's frame as its flips need it: LookTurn)
        b.PilotLook = aim; b.PilotHasReticle = reticle.HasValue && !levelAim;
        if (reticle.HasValue && !levelAim)
        {
            if (SeatFacesBack(b)) reticle = TurnedRound(reticle.Value, sw.Position, pilotUp);
            if (b.AimFlipOn) aim = TurnedRound(aim.Value, sw.Position, pilotUp);
        }
        b.PilotAim = aim; b.PilotReticle = reticle ?? aim; b.PilotFire = fire && !b.RigHold;   // (the rig editor holds it: a click grabbing a limb is no trigger pull)
        b.PilotEye = reticle.HasValue && !levelAim && !SeatFacesBack(b) && !b.AimFlipOn ? eye : null;   // (where the pilot looks from: AimTurn)
        // in the air, the body's top where the reticle has the cockpit's (Q/E roll it): the cockpit pointed at the reticle
        // with that top, the body as it carries the cockpit
        b.PilotUp = null;
        if (b.Flying && aimUp.HasValue && reticle.HasValue && Live(b.Seat?.Entity))
        {
            try
            {
                var cw = b.Seat.Entity.Data.GetWorldTransform();
                var dirC = (Vector3)(reticle.Value - cw.Position);
                if (dirC.LengthSquared() > 1f)
                {
                    dirC = Vector3.Normalize(dirC);
                    var u = aimUp.Value - dirC * Vector3.Dot(aimUp.Value, dirC);
                    if (u.LengthSquared() > 0.01f)
                    {
                        var wantC = Quaternion.CreateFromForwardUp(dirC, Vector3.Normalize(u));
                        var onBody = Quaternion.Inverse(b.FlyRot) * cw.Orientation;
                        var bu = Vector3.Transform(Vector3.Up, wantC * Quaternion.Inverse(onBody));
                        if (!float.IsNaN(bu.X)) b.PilotUp = bu;
                    }
                }
            }
            catch { }
        }
        b.PilotMove = move; b.PilotMoveT = now;   // (in flight: WASD and Space/C fly it, GridNpcFlight.cs)
        if (fire && !b.PilotFireLogged) { b.PilotFireLogged = true; ModLog.Write($"grid npcs: the pilot fires a '{b.Design.Name}''s guns"); }
        // walking: the NPC's legs are steered directly, as a player's keys steer their character (the stick the game's
        // own AI gives it: its path following stands still while its behaviour tree rests): the keys move it (W toward
        // where the cockpit looks, the others aside and back) and it turns, at a big body's pace, to face the aim
        var at = b.Npc.Data.GetWorldTransform();
        var up = Vector3.Transform(Vector3.Up, at.Orientation);
        var flat = move - up * Vector3.Dot(move, up);
        var stick = Vector3.Zero;
        b.PilotRun = false;
        if (!b.Legless && !b.Held && !b.Flying && flat.LengthSquared() > 0.04f)
        {
            var local = Vector3.Transform(Vector3.Normalize(flat), Quaternion.Inverse(at.Orientation));
            local.Y = 0;
            float big = MathF.Max(MathF.Abs(local.X), MathF.Abs(local.Z));
            bool run = LocalSprint && PilotClock.Elapsed.TotalSeconds - LocalFireT < 0.5;
            if (run && !b.PilotRunLogged) { b.PilotRunLogged = true; ModLog.Write($"grid npcs: the pilot runs a '{b.Design.Name}' (Shift, stick {b.SprintStick:0.00})"); }
            b.PilotRun = run;   // (its run state; W alone its walk: RigStateOf)
            if (big > 1e-4f) stick = local / big * (run ? b.SprintStick : b.StickMax);   // (the game's stick: its larger axis is the speed)
        }
        float yaw = 0;
        if (!b.Legless && !b.Held && !b.Flying)
        {
            var to = (Vector3)((b.PilotReticle ?? aim.Value) - at.Position);
            var lt = Vector3.Transform(to, Quaternion.Inverse(at.Orientation));
            if (lt.X * lt.X + lt.Z * lt.Z > 1f)
            {
                float off = MathF.Atan2(lt.X, -lt.Z);   // + to the right (the game's own turn)
                float size = Math.Max(1f, b.Design.Height / 1.8f);
                float perTick = MathF.Max(0.5f, 1.4f / MathF.Sqrt(size)) / 60f;   // 9 m tall: ~35 degrees a second
                if (MathF.Abs(off) > 0.035f) yaw = Math.Clamp(off, -perTick, perTick);
            }
        }
        try { b.Npc.Data.Set(new Keen.Game2.Simulation.WorldObjects.Movement.ControlData { Movement = stick, Rotation = new Vector3(0, yaw, 0) }); }
        catch (Exception e) { if (!_pilotErrLogged) { _pilotErrLogged = true; ModLog.Error("grid npc pilot: steering", e); } }
        // where its gyroscopes point it (its front, from its centre of mass), for the cockpit's gyro mark (BodyReticle)
        try
        {
            if (b.Flying)
                GyroMarks[b.Npc] = new GyroMark(b.FlyPos + (Vector3D)Vector3.Transform(b.ComLocal, b.FlyRot), Vector3.Transform(Vector3.Forward, b.FlyRot),
                                                Vector3.Transform(Vector3.Up, b.FlyRot), b.GyroSteer);
            else
            {
                var heading = b.Heading != Vector3.Zero ? b.Heading : Vector3.Transform(Vector3.Forward, at.Orientation);
                var frame = Quaternion.CreateFromForwardUp(heading, up);
                GyroMarks[b.Npc] = new GyroMark(at.Position + (Vector3D)Vector3.Transform(b.ComLocal, frame), heading, up, false);
            }
        }
        catch { }
        bool moving = stick != Vector3.Zero;
        if (moving && !b.PilotMoving) { b.PilotMoveFrame = _frame; if (!b.PilotMoveLogged) { b.PilotMoveLogged = true; ModLog.Write($"grid npcs: the pilot walks a '{b.Design.Name}' (its legs steered directly, stick {b.StickMax:0.00})"); } }
        b.PilotMoving = moving;
        if (moving && _frame - b.PilotMoveFrame == 90 && !b.PilotSpeedLogged && (b.PilotSpeedLogged = true)) ModLog.Write($"grid npcs: the piloted '{b.Design.Name}' moves {b.Speed:0.0} m/s 1.5 s into a walk");
    }

    /// <summary>
    /// The blocks the slot the pilot has picked on the body's cockpit hotbar works (the game equips a tool on the cockpit
    /// for it: BlockToolsComponent.LocalTool, whose targets are those blocks); null: nothing picked, or a slot with no tool.
    /// </summary>
    static HashSet<Entity> PickedBlocks(Body b)
    {
        try
        {
            var tools = b.Seat?.Entity != null ? Find<Keen.Game2.Simulation.WorldObjects.CubeBlocks.Tools.BlockToolsComponent>(b.Seat.Entity) : null;
            var tool = tools?.LocalTool;
            if (tool == null || tool.Scene == null) return null;
            var targets = Find<Keen.Game2.Simulation.WorldObjects.CubeBlocks.Tools.BlockToolTargetsComponent>(tool);
            if (targets == null) return null;
            var set = new HashSet<Entity>();
            targets.EnumerateBlocks(e => { if (e != null) set.Add(e); });
            return set;
        }
        catch (Exception e)
        {
            if (!_pickErrLogged) { _pickErrLogged = true; ModLog.Error("grid npc pilot: the cockpit hotbar's picked slot", e); }
            return null;
        }
    }
    static bool _pickErrLogged;

    /// <summary>Is one of this gun arm's weapons (its block, or a block it sits in) on the pilot's picked hotbar slot?</summary>
    static bool ArmPicked(Body b, GunArm arm)
    {
        var set = b.PilotGuns;
        if (set == null || set.Count == 0) return false;
        foreach (var (w, _) in arm.Weapons)
        {
            var e = w?.Entity;
            // (Live: a block shot off or its grid gone threw in the game's parent lookup every frame, ~165 ms each: the
            // stutter after a piloted SB23 lost a leg in flight)
            for (int k = 0; k < 4 && Live(e); k++, e = e.TryGet<HierarchyComponent>()?.Parent)
                if (set.Contains(e)) return true;
        }
        return false;
    }

    /// <summary>
    /// What the cockpit's reticle covers: the first thing (not the body itself, nor its pilot) on the line from the camera
    /// through the reticle's point, from beside the body on (a camera behind it looks past it: what lies between them
    /// doesn't count). Null: nothing within reach (the reticle's own point holds).
    /// </summary>
    static Vector3D? ReticleHit(Session server, Body b, Vector3D eye, Vector3D through, Vector3D seat)
    {
        try
        {
            var physics = server.TryGet<Keen.VRage.Physics.IPhysics>();
            if (physics == null) return null;
            var d = (Vector3)(through - eye);
            float len = d.Length();
            if (len < 1f) return null;
            d /= len;
            float start = MathF.Max(0f, Vector3.Dot((Vector3)(seat - eye), d) - 2f);
            using var ignored = default(Keen.VRage.Library.Memory.Buffer<Keen.VRage.DCS.Accessors.DEntity>);
            foreach (var g in b.Grids) if (Live(g)) ignored.Add(g.DEntity);
            ignored.Add(b.Npc.DEntity);
            if (Live(b.Pilot)) ignored.Add(b.Pilot.DEntity);
            using var hits = default(Keen.VRage.Library.Memory.Buffer<Keen.VRage.Physics.Queries.SweepQueryHit, Keen.VRage.Library.Memory.Inline1<Keen.VRage.Physics.Queries.SweepQueryHit>>);
            var args = new Keen.VRage.Core.Game.GameSystems.Queries.RayCastArgs { Position = eye + (Vector3D)(d * start), Direction = d * MathF.Max(800f, len * 2f), IgnoredEntities = ignored };
            physics.CastRay(hits, in args, Keen.VRage.Physics.CollisionPreset.Closest);
            return hits.Count > 0 ? hits[0].Position : (Vector3D?)null;
        }
        catch (Exception e)
        {
            if (!_reticleErrLogged) { _reticleErrLogged = true; ModLog.Error("grid npc pilot: what the reticle covers", e); }
            return null;
        }
    }
    static bool _reticleErrLogged;

    /// <summary>
    /// Client frame: what the local player does in a body's cockpit they sit in: the cockpit grid's movement keys (the game
    /// puts them on the grid it controls), its targeting reticle's point, and the fire button.
    /// </summary>
    static void ReadPilot()
    {
        if (PilotedSeats.IsEmpty || World.Client == null) return;
        // the fire button: the game's own input, and Windows' (each on its own: one failing doesn't lose the other)
        bool gameSays = false;
        try
        {
            var mouse = World.Client.TryGet<Keen.VRage.Input.IInputManager>()?.Mouse;
            gameSays = mouse != null && Keen.VRage.Core.Input.MouseInputs.Left.IsActive(mouse);
        }
        catch (Exception e) { if (!_fireErrLogged) { _fireErrLogged = true; ModLog.Write($"grid npcs: the game's mouse input can't be read ({e.GetType().Name}): the fire button is read from Windows"); } }
        LocalFire = gameSays || LeftButtonDown();
        LocalFireT = PilotClock.Elapsed.TotalSeconds;
        // Shift: it runs (as a player's character does)
        bool shift = false;
        try
        {
            var kb = World.Client.TryGet<Keen.VRage.Input.IInputManager>()?.Keyboard;
            shift = kb != null && Keen.VRage.Core.Input.KeyboardInputs.Shift.IsActive(kb);
        }
        catch { }
        LocalSprint = shift || KeyDown(0x10);
        if (!_clientDiagLogged)
        {
            _clientDiagLogged = true;
            int n = 0; double near = double.MaxValue;
            foreach (var g in World.Client.GetEntitiesOfType<CubeGridComponent>())
            {
                if (!g.Data.TryGet<Keen.Game2.Simulation.WorldObjects.Movement.ControlData>(out _)) continue;
                n++;
                foreach (var kv in PilotedSeats) near = Math.Min(near, (kv.Value - g.Data.GetWorldTransform().Position).Length());
            }
            ModLog.Write($"grid npcs: the client sees {n} grid(s) with a pilot's controls{(n > 0 ? $", the nearest {near:0.0} m from the driven body's cockpit" : "")}");
        }
        // each driven body fed from one grid, its cockpit's: the one with the reticle, else the nearest. Every grid near
        // the cockpit fed it before (its shoulders, 1.5 m off, with no aim or keys), taking turns with the cockpit's
        // reticle, so its aim flipped between the reticle and straight ahead. While the cockpit's own reticle job feeds it
        // (BodyReticle), this leaves it alone.
        double tNow = PilotClock.Elapsed.TotalSeconds;
        var feeds = new Dictionary<Entity, (Entity Grid, double D, bool Reticle)>();
        foreach (var g in World.Client.GetEntitiesOfType<CubeGridComponent>())
        {
            if (!g.Data.TryGet<Keen.Game2.Simulation.WorldObjects.Movement.ControlData>(out _)) continue;
            var gp = g.Data.GetWorldTransform().Position;
            bool ret = g.Data.TryGet<Keen.Game2.Simulation.WorldObjects.Movement.TargetControlData>(out _);
            foreach (var kv in PilotedSeats)
            {
                double d = (kv.Value - gp).LengthSquared();
                if (d >= 3.0 * 3.0) continue;
                if (!feeds.TryGetValue(kv.Key, out var cur) || (ret && !cur.Reticle) || (ret == cur.Reticle && d < cur.D)) feeds[kv.Key] = (g, d, ret);
            }
        }
        foreach (var f in feeds)
        {
            var key = f.Key; var g = f.Value.Grid;
            if (key == _localPilotKey && tNow - _localPilotT < 0.25) continue;
            if (!g.Data.TryGet<Keen.Game2.Simulation.WorldObjects.Movement.ControlData>(out var cd)) continue;
            var wt = g.Data.GetWorldTransform();
            Vector3D? aim = g.Data.TryGet<Keen.Game2.Simulation.WorldObjects.Movement.TargetControlData>(out var tc) ? tc.ControlInputVector : null;
            bool fire = false;
            try
            {
                var mouse = World.Client.TryGet<Keen.VRage.Input.IInputManager>()?.Mouse;
                fire = mouse != null && Keen.VRage.Core.Input.MouseInputs.Left.IsActive(mouse);
            }
            catch { }
            var (lk, lr) = CockpitKeys(g, cd.Movement, wt.Orientation);
            PilotInputs[key] = new PilotIn(lk, lr, aim, fire, PilotClock.Elapsed.TotalSeconds, World.HasCamera ? World.CameraPos : null);
        }
    }

    static WorldTransform TurnToTarget(Body b, WorldTransform at, double now)
    {
        double dt = b.YawT > 0 ? Math.Clamp(now - b.YawT, 0, 0.1) : 0;
        b.YawT = now;
        var up = Vector3.Transform(Vector3.Up, at.Orientation);
        Vector3 Flat(Vector3 v) { v -= up * Vector3.Dot(v, up); return v.LengthSquared() > 1e-6f ? Vector3.Normalize(v) : Vector3.Zero; }
        float Angle(Vector3 from, Vector3 to) => MathF.Atan2(Vector3.Dot(up, Vector3.Cross(from, to)), Vector3.Dot(from, to));   // + to the left
        var npcFwd = Flat(Vector3.Transform(Vector3.Forward, at.Orientation));
        if (npcFwd == Vector3.Zero) return at;
        // in flight it faces as its flight turns it, no walking heading trailing behind (that turned at 45 deg/s, and
        // after a pitch or roll faced off to the side and swung back on its own)
        if (b.Flying) { b.Heading = npcFwd; b.Yaw = 0; b.Turning = false; return at; }
        b.Heading = Flat(b.Heading);
        if (b.Heading == Vector3.Zero) b.Heading = npcFwd;
        // by default the body faces as the NPC does (its own AI walks, patrols and turns it); it turns on its own only when
        // standing with a gun target its arms can't reach from there (the target well across the front, or behind)
        Vector3 desired = npcFwd; float rate = b.Speed >= 1.2 ? 1.57f : 0.78f;
        if (!b.Piloted && !b.Held && b.Speed < 1.2 && FightArm(b) != null && b.Target != null && Live(b.Target))
        {
            try
            {
                var dir = Flat((Vector3)(TargetPoint(b) - at.Position));
                if (dir != Vector3.Zero)
                {
                    float side = MathF.Sign(b.Parts[FightArm(b).Shoulder].Pivot[0]);   // the gun arm's side (+ right; a grinder's or drill's with no gun)
                    // where the target is from the NPC's facing, toward the gun side (+): the arm reaches from a little
                    // across the front (-10 degrees) round to well out on its side (+100)
                    float fromNpc = -Angle(npcFwd, dir) * side;
                    // (a torso that turns on its waist reaches further round each way first)
                    float more = b.WaistAt.HasValue ? MaxTwist : 0;
                    // (close by, within a few of its heights, it faces the target more squarely: its arm can't reach far
                    // round a target that near, and its waist twisted all the way only held it off to the side)
                    bool close = (TargetPoint(b) - at.Position).Length() < b.Design.Height * 2.5f;
                    if (close) more *= 0.4f;
                    bool reach = fromNpc > (b.Turning ? 0.1f : -0.17f) - more && fromNpc < (b.Turning ? (close ? 0.9f : 1.4f) : (close ? 1.2f : 1.75f)) + more * 0.5f;
                    // (its arm kept off its aim by its own torso, its waist turned all it can: the body turns to it)
                    if (reach && b.ClashBias >= MaxTwist * 0.85f && now - b.ClashAt < 0.3) reach = false;
                    if (!reach) { desired = Vector3.Transform(dir, Quaternion.CreateFromAxisAngle(up, side * 0.26f)); rate = MathF.Max(rate, 1.2f); }   // the target ~15 degrees to the gun side; round to it at ~70 degrees a second
                    b.Turning = !reach;
                }
            }
            catch { }
        }
        // no arms to fight with, fixed guns on its body (torso, legs, head): standing, it turns so they point at its target
        // (their own way, as they sit on it), its torso's waist taking the first of it
        else if (!b.Piloted && !b.Held && b.Speed < 1.2 && FightArm(b) == null && b.BodyGuns.Count > 0 && b.Target != null && Live(b.Target))
        {
            try
            {
                var dir = Flat((Vector3)(TargetPoint(b) - at.Position));
                var gunWay = GunsWay(b, at, upper: false);
                if (dir != Vector3.Zero && gunWay.HasValue)
                {
                    // where its guns point now, from its facing (+ left); the target from there
                    var guns = Flat(Vector3.Transform(Vector3.Transform(Vector3.Forward, Quaternion.CreateFromAxisAngle(Vector3.Up, gunWay.Value)), at.Orientation));
                    float gOff = Angle(b.Heading, guns), tOff = Angle(guns, dir);
                    float more = b.WaistAt.HasValue && GunsWay(b, at, upper: true).HasValue ? MaxTwist * 0.8f : 0f;
                    bool reach = MathF.Abs(tOff) < (b.Turning ? 0.06f : 0.35f) + more;
                    if (!reach) desired = Vector3.Transform(dir, Quaternion.CreateFromAxisAngle(up, -gOff));
                    b.Turning = !reach;
                }
            }
            catch { }
        }
        else b.Turning = false;
        float off = Angle(b.Heading, desired);
        float step = Math.Clamp(off, -rate * (float)dt, rate * (float)dt);
        if (MathF.Abs(off) > 1e-4f) b.Heading = Flat(Vector3.Transform(b.Heading, Quaternion.CreateFromAxisAngle(up, step)));
        b.Yaw = Angle(npcFwd, b.Heading);
        if (MathF.Abs(b.Yaw) < 1e-4f) return at;
        var m = Matrix.CreateRotationY(b.Yaw) * Matrix.CreateFromQuaternion(at.Orientation);
        return new WorldTransform(at.Position, Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(m)));
    }

    /// <summary>A direction turned toward another: a share of the way (blend), but no more than maxAngle radians.</summary>
    static Vector3 TurnToward(Vector3 from, Vector3 to, float blend, float maxAngle)
    {
        from = from.LengthSquared() > 1e-6f ? Vector3.Normalize(from) : Vector3.Forward;
        to = to.LengthSquared() > 1e-6f ? Vector3.Normalize(to) : from;
        float cos = Math.Clamp(Vector3.Dot(from, to), -1f, 1f), angle = MathF.Acos(cos);
        if (angle < 1e-4f) return to;
        float step = MathF.Min(angle * blend, maxAngle);
        var axis = Vector3.Cross(from, to);
        if (axis.LengthSquared() < 1e-8f) axis = Vector3.Cross(from, Vector3.Up).LengthSquared() > 1e-6f ? Vector3.Cross(from, Vector3.Up) : Vector3.Right;
        return Vector3.Normalize(Vector3.Transform(from, Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), step)));
    }

    /// <summary>Where to hit a character: a body NPC in the middle of its body's torso, anyone else in the chest.</summary>
    static Vector3D AimPoint(Entity target)
    {
        var body = Bodies.FirstOrDefault(x => x.Npc == target && x.Ready && x.Grids != null && x.Grids.Length > 0);
        if (body != null && Live(body.Grids[0]))
        {
            var mw = body.Grids[0].Data.GetWorldTransform();
            return WorldTransform.Transform((Vector3D)body.TorsoLocal, in mw);
        }
        var tt = target.Data.GetWorldTransform();
        return tt.Position + (Vector3D)(Vector3.Transform(Vector3.Up, tt.Orientation) * 1.0f);
    }

    /// <summary>
    /// A gun arm aims only out on its own side of the body (steeply down, not quite straight down; up to about 70 degrees,
    /// not straight up, where it would fold back over itself): a target across the body would swing the arm through the
    /// torso. side: the shoulder's X (+ right, - left).
    /// </summary>
    static Vector3 KeepToSide(Vector3 aim, float side)
    {
        const float across = 0.05f, down = -0.97f, up = 0.94f;
        float sx = MathF.Sign(side);
        if (aim.LengthSquared() < 1e-6f) return Vector3.Forward;
        aim = Vector3.Normalize(aim);
        if (sx != 0 && aim.X * sx < -across) aim.X = -across * sx;
        aim = Vector3.Normalize(aim);
        if (aim.Y < down || aim.Y > up)
        {
            // tipped back within reach, keeping its heading (straight up or down: forward)
            float y = Math.Clamp(aim.Y, down, up);
            var h = new Vector3(aim.X, 0, aim.Z);
            h = h.LengthSquared() > 1e-6f ? Vector3.Normalize(h) : Vector3.Forward;
            aim = h * MathF.Sqrt(1 - y * y) + new Vector3(0, y, 0);
        }
        return aim;
    }

    // ================= targeting: what the guns shoot at =================
    const float CharacterRange = 250f, GridRange = 150f, GridPenalty = 30f;

    /// <summary>
    /// The body's guns choose their own target, the closest enemy they can see: a character hostile to its NPC (the
    /// game's own say: players for the hostiles, the hostiles for the player's allies, the other faction), a body NPC (aimed
    /// at its torso), or a grid of a hostile owner (aimed at its nearest block; a little further down the list than a
    /// character as close). Seen: nothing solid (the ground, a wall) between the gun and it. A new one is chosen when
    /// the target dies or is destroyed, has been out of sight a moment, or has been shot at for a while without losing
    /// anything (then it is left alone for a while: no shooting at the same patch of ground for ever).
    /// </summary>
    static void Track(Session server, Body b, WorldTransform at, double now)
    {
        // passive (the Mech Command Pad's order): no target at all, so it neither aims nor fires nor closes in
        if (b.Ally && Humanoids.IsPassive(b.Npc)) { b.Target = null; b.TargetBlock = null; b.TargetSeen = false; return; }
        var from = GunOrigin(b, at);
        bool valid = b.Target != null && Valid(b.Target, b.TargetBlock);
        if (valid && _frame % 15 == 0)
        {
            bool seen = Sees(server, b, from, b.Target, b.TargetBlock);
            if (seen) b.TargetSince = now;
            b.TargetSeen = seen;
            // making progress? (health or blocks going down while it shoots)
            float left = Remaining(b.Target);
            if (b.TargetLeft < 0 || left < b.TargetLeft - 0.01f) { b.TargetLeft = left; b.ProgressAt = now; }
            // (only grids and body NPCs: their damage always shows in their blocks; a character may not lose health
            // while hit, a player in creative mode say, and is shot at as long as it is in sight)
            bool shows = b.Target.TryGet<CharacterLifeComponent>() == null || Bodies.Any(x => x.Npc == b.Target);
            // (armour shows damage late, often only when a block breaks: a body NPC gets 20 s, a grid 15)
            double patience = b.Target.TryGet<CharacterLifeComponent>() != null ? 20 : 15;
            if (shows && (b.GunArms.Any(a => a.Firing) || b.BodyGuns.Any(g => g.Firing)) && now - b.ProgressAt > patience)
            {
                b.Ignored[b.Target] = now + 12;
                string kind = b.Target.TryGet<CharacterLifeComponent>() == null ? "a grid" : Bodies.Any(x => x.Npc == b.Target) ? "a body NPC" : Humanoids.FactionOf(b.Target) == null ? "a player" : "an NPC";
                ModLog.Write($"grid npcs: a '{b.Design.Name}' gives up on a target it can't hurt ({kind}, {(now - b.TargetSince < 1 ? "in sight" : "out of sight")}); it picks another");
                valid = false;
            }
        }
        // out of sight: something else (not one close by: running round it or under its arms, its own body may hide it)
        if (valid && !b.TargetSeen && now - b.TargetSince > 1.5 && !NearTarget(b, at)) valid = false;
        // who is shooting at it: something firing at it now that it isn't fighting is answered at once
        if (_frame % 15 == 0 && NoteAttackers(server, b, at, now) && valid && !b.Attackers.ContainsKey(b.Target)) valid = false;
        // one close by (running round it, under its arms, beside its legs) is kept, seen or not: the target is chosen among
        // what it can see, and so close its own body, or the deck or ground at its feet, may hide it; dropped for that, it
        // stopped backing away and stood there with the target at its legs
        if (valid && NearTarget(b, at)) { b.TargetFrame = _frame; return; }
        if (valid && _frame - b.TargetFrame < 300) return;                          // kept a while: re-chosen every 5 s at most
        b.TargetFrame = _frame;
        var (t, blk) = Choose(server, b, at, from, now);
        if (t != b.Target) { b.TargetLeft = -1; b.ProgressAt = now; b.TargetSince = now; b.AcquiredAt = now; }
        b.Target = t; b.TargetBlock = blk; b.TargetSeen = t != null;
    }

    /// <summary>A point close by the body: within twice the distance it backs away from a target (a target running round
    /// it, or under its arms).</summary>
    static bool Near(Body b, WorldTransform at, Vector3D p)
    {
        var upv = Vector3.Transform(Vector3.Up, at.Orientation);
        var away = (Vector3)(at.Position - p);
        away -= upv * Vector3.Dot(away, upv);
        return away.Length() < 2 * MathF.Max(2.5f, b.Design.Height * 0.55f);
    }

    static bool NearTarget(Body b, WorldTransform at)
    {
        try { return b.Target != null && Near(b, at, TargetPoint(b)); }
        catch { return false; }
    }

    /// <summary>How far the body's guns reach: the longest range of the rounds they are loaded with (0: not known yet).</summary>
    static float GunReach(Body b)
    {
        float r = 0;
        foreach (var arm in b.GunArms)
            foreach (var (w, _) in arm.Weapons)
                try { var pr = w.LoadedProjectile; if (pr != null && pr.Range > r) r = pr.Range; } catch { }
        if (r > 0 && !b.ReachLogged) { b.ReachLogged = true; ModLog.Write($"grid npcs: a '{b.Design.Name}' fights out to {r:0} m (its guns' own range)"); }
        return r;
    }

    const double AttackerBonus = 300;   // something shooting at it counts as this much closer when it picks a target
    const double AiBonus = 150;         // the NPC's own AI target: this much closer
    const double KeepBonus = 40;        // the target it already has: this much closer (no switching for a hair)

    static bool Attacking(Body b, Entity e, double now) => b.Attackers.TryGetValue(e, out var t) && now - t < 6;

    /// <summary>
    /// Notes who is shooting at the body now: a character whose weapon fires along a line passing close to the body; a
    /// body NPC whose guns fire at it; a weapon block (a turret) firing toward it. True when one is new.
    /// </summary>
    static bool NoteAttackers(Session server, Body b, WorldTransform at, double now)
    {
        bool fresh = false;
        try
        {
            var me = b.Grids != null && b.Grids.Length > 0 && Live(b.Grids[0])
                ? WorldTransform.Transform((Vector3D)b.TorsoLocal, b.Grids[0].Data.GetWorldTransform())
                : at.Position + (Vector3D)(Vector3.Transform(Vector3.Up, at.Orientation) * b.Design.Height * 0.6f);
            float reach = Math.Max(4f, b.Design.Height * 0.6f);   // how close a line of fire must pass to count
            void Note(Entity who) { if (!b.Attackers.ContainsKey(who) || now - b.Attackers[who] > 6) fresh = true; b.Attackers[who] = now; }
            bool Toward(ProjectileWeaponBaseComponent w, Entity on)
            {
                if (w == null || !w.IsShooting || on?.Scene == null) return false;
                var m = w.GetProjectileTransform() * on.Data.GetWorldTransform();
                var f = Vector3.Normalize(Vector3.Transform(Vector3.Forward, m.Orientation));
                var to = (Vector3)(me - m.Position);
                float along = Vector3.Dot(to, f);
                return along > 0 && (to - f * along).Length() < reach + along * 0.03f;
            }
            foreach (var e in server.GetEntitiesOfType<CharacterLifeComponent>())
            {
                if (e == b.Npc) continue;
                var other = Bodies.FirstOrDefault(x => x.Npc == e);
                if (other != null)
                {
                    if (other.Target == b.Npc && (other.GunArms.Any(a => a.Firing) || other.BodyGuns.Any(g => g.Firing))) Note(e);
                    continue;
                }
                var tool = e.TryGet<ToolsComponent>()?.CurrentTool;
                if (Toward(Find<ProjectileWeaponBaseComponent>(tool), tool)) Note(e);
            }
            // weapon blocks (turrets) of enemy grids near it that are firing its way (once a second: it walks their blocks)
            var relations = server.TryGet<Keen.Game2.Simulation.GameSystems.Relations.IRelations>();
            var mine = Find<OwnershipComponent>(b.Npc)?.Owner;
            if (_frame % 60 == 0 && relations != null && mine.HasValue)
            foreach (var gr in server.GetEntitiesOfType<CubeGridComponent>())
            {
                if (BodyGrids.Contains(gr) || GkGrids.Contains(gr)) continue;
                var o = Find<OwnershipComponent>(gr)?.Owner;
                if (!o.HasValue || relations.GetRelationFromOwners(mine.Value, o.Value) != Keen.Game2.Simulation.GameSystems.Relations.RelationState.Hostile) continue;
                if ((gr.Data.GetWorldTransform().Position - me).LengthSquared() > 900.0 * 900.0) continue;
                foreach (var blk in BlocksOf(gr))
                {
                    var w = Find<ProjectileWeaponBaseComponent>(blk);
                    if (w != null && Toward(w, blk)) { Note(gr); break; }
                }
            }
            foreach (var k in b.Attackers.Where(kv => now - kv.Value > 20).Select(kv => kv.Key).ToList()) b.Attackers.Remove(k);
        }
        catch { }
        if (fresh && now - b.ThreatLoggedAt > 10) { b.ThreatLoggedAt = now; ModLog.Write($"grid npcs: a '{b.Design.Name}' is shot at: it answers that first"); }
        return fresh;
    }

    static Vector3D GunOrigin(Body b, WorldTransform at)
    {
        try
        {
            foreach (var arm in b.GunArms)
            {
                var w = arm.Weapons[0].Weapon;
                if (LiveChain(w.Entity)) return (w.GetProjectileTransform() * w.Entity.Data.GetWorldTransform()).Position;
            }
        }
        catch { }
        int hp = b.HeadPart >= 0 ? b.HeadPart : 0;
        var piv = b.Parts[hp].Pivot;
        return (new RelativeTransform(piv != null ? Vec(piv) : Vector3.Up * b.Design.Height * 0.7f, Quaternion.Identity) * at).Position;
    }

    static bool Valid(Entity t, Entity blk)
    {
        try
        {
            if (t == null || !Live(t)) return false;
            var life = t.TryGet<CharacterLifeComponent>();
            if (life != null) return life.IsAlive;
            return blk == null || Live(blk) || BlocksOf(t).Count > 0;
        }
        catch { return false; }
    }

    /// <summary>How much of a target is left: a character's health, a grid's block health (any hit counts, not only a block destroyed).</summary>
    static float Remaining(Entity t)
    {
        try
        {
            // a body NPC: its body's block health (a hit on armour shows there long before its health bar moves)
            var body = Bodies.FirstOrDefault(x => x.Npc == t && x.Ready);
            if (body != null) return BodyHealth(body);
            var life = t.TryGet<CharacterLifeComponent>();
            if (life != null) return life.Health;
            float sum = 0;
            foreach (var blk in BlocksOf(t)) { var c = blk.TryGet<CubeBlockComponent>(); if (c != null) sum += c.AbsoluteHealth; }
            return sum;
        }
        catch { return 0; }
    }

    /// <summary>Where to hit the current target: a character (or body NPC) as AimPoint says, a grid at its chosen block.</summary>
    static Vector3D TargetPoint(Body b)
    {
        if (b.Target.TryGet<CharacterLifeComponent>() != null) return AimPoint(b.Target);
        if (b.TargetBlock != null && Live(b.TargetBlock)) return b.TargetBlock.Data.GetWorldTransform().Position;
        return b.Target.Data.GetWorldTransform().Position;
    }

    static (Entity, Entity) Choose(Session server, Body b, WorldTransform at, Vector3D from, double now)
    {
        foreach (var k in b.Ignored.Where(kv => kv.Value < now).Select(kv => kv.Key).ToList()) b.Ignored.Remove(k);
        var spawner = server.TryGet<Keen.Game2.Simulation.GameSystems.AI.NPC.NPCSpawnerSessionComponent>();
        var relations = server.TryGet<Keen.Game2.Simulation.GameSystems.Relations.IRelations>();
        var mine = Find<OwnershipComponent>(b.Npc)?.Owner;
        var list = new List<(double score, Entity t, Entity blk, Vector3D at)>();
        // the NPC's own AI target (the character its rifle is pointed at): the guns shoot what the NPC itself is facing and
        // moving to fight, so its movement and the guns work together
        Entity aiTarget = null;
        try
        {
            if (b.Rifle != null && LiveChain(b.RifleEntity))
            {
                var muzzle = b.Rifle.GetProjectileTransform() * b.RifleEntity.Data.GetWorldTransform();
                aiTarget = PickTarget(server, b, muzzle.Position, Vector3.Transform(Vector3.Forward, muzzle.Orientation));
            }
        }
        catch { }
        // as far as its guns reach: the range of what they are loaded with (a gatling's rounds, a launcher's rockets),
        // the same as those blocks on any grid
        float reach = GunReach(b);
        float charRange = reach > 0 ? reach : CharacterRange, gridRange = reach > 0 ? reach : GridRange;
        foreach (var e in server.GetEntitiesOfType<CharacterLifeComponent>())
        {
            if (e == b.Npc || b.Ignored.ContainsKey(e)) continue;
            try
            {
                var life = e.TryGet<CharacterLifeComponent>();
                if (life == null || !life.IsAlive) continue;
                if (!Enemy(server, spawner, b, e)) continue;
                var p = AimPoint(e);
                double d = (p - from).Length();
                if (d > charRange) continue;
                list.Add((d - (Attacking(b, e, now) ? AttackerBonus : 0) - (e == aiTarget ? AiBonus : 0) - (e == b.Target ? KeepBonus : 0), e, null, p));
            }
            catch { }
        }
        if (mine.HasValue && relations != null)
            foreach (var g in server.GetEntitiesOfType<CubeGridComponent>())
            {
                if (BodyGrids.Contains(g) || GkGrids.Contains(g) || b.Ignored.ContainsKey(g)) continue;   // bodies: aimed at through their NPC (GK's copy: never)
                try
                {
                    var o = Find<OwnershipComponent>(g)?.Owner;
                    if (!o.HasValue || relations.GetRelationFromOwners(mine.Value, o.Value) != Keen.Game2.Simulation.GameSystems.Relations.RelationState.Hostile) continue;
                    var gp = g.Data.GetWorldTransform().Position;
                    if ((gp - from).LengthSquared() > (gridRange + 50) * (gridRange + 50)) continue;
                    Entity near = null; double nd = double.MaxValue; Vector3D np = gp;
                    foreach (var blk in BlocksOf(g))
                    {
                        var bp = blk.Data.GetWorldTransform().Position;
                        double dd = (bp - from).LengthSquared();
                        if (dd < nd) { nd = dd; near = blk; np = bp; }
                    }
                    if (near == null || Math.Sqrt(nd) > gridRange) continue;
                    list.Add((Math.Sqrt(nd) + GridPenalty - (Attacking(b, g, now) ? AttackerBonus : 0) - (g == b.Target ? KeepBonus : 0), g, near, np));
                }
                catch { }
            }
        // the closest one in sight (a few looks: the closest first)
        int looks = 0;
        foreach (var c in list.OrderBy(x => x.score))
        {
            if (looks++ >= 16) break;
            // a body down on the ground can't turn: only what its arms reach from where it lies (a standing one turns)
            if (b.Legless && !Reachable(b, at, c.at)) continue;
            if (Sees(server, b, from, c.t, c.blk)) return (c.t, c.blk);
        }
        return (null, null);
    }

    static bool _enemyLogged;

    /// <summary>
    /// Is this character one the body fights? The game's own NPC relationship says so, or the sides say so: a hostile body
    /// fights players and the player's allies (their NPCs and mechs), an ally body fights the hostile NPCs and mechs the
    /// mod spawned. Both sides the same way: the game's relationship from a hostile NPC to the ally faction isn't hostile,
    /// so a hostile body only answered once shot at.
    /// </summary>
    static bool Enemy(Session server, Keen.Game2.Simulation.GameSystems.AI.NPC.NPCSpawnerSessionComponent spawner, Body b, Entity e)
    {
        try { if (spawner != null && spawner.GetRelationship(b.Npc, e) == Keen.VRage.AI.Perception.Relationship.Hostile) return true; } catch { }
        string side = Humanoids.FactionOf(e);
        bool friendly;   // the player's side: a player, or an NPC or mech of the player's
        if (side != null) friendly = side == Humanoids.AllyFaction;
        else
        {
            var eb = Bodies.FirstOrDefault(x => x.Npc == e);
            if (eb != null) friendly = eb.Ally;
            else
            {
                bool npc;
                try { npc = server.TryGet<INPCIdentityProvider>()?.IsNPC(e) ?? true; } catch { npc = true; }
                if (npc) return false;   // (another NPC the mod didn't spawn: the game's relationship alone says)
                friendly = true;         // a player
            }
        }
        bool enemy = b.Ally ? !friendly : friendly;
        if (enemy && !_enemyLogged) { _enemyLogged = true; ModLog.Write($"grid npcs: a {(b.Ally ? "player's" : "hostile")} '{b.Design.Name}' targets the other side by side as well as by the game's relationship (hostile bodies fight players and the player's NPCs and mechs first, as allies fight them)"); }
        return enemy;
    }

    /// <summary>Can any of the body's gun arms turn to point there (it isn't behind or across the body, or under it)?</summary>
    static bool Reachable(Body b, WorldTransform at, Vector3D point)
    {
        if (b.GunArms.Count == 0) return true;
        foreach (var arm in b.GunArms)
        {
            var pv = b.Parts[arm.Shoulder].Pivot;
            var shoulder = (new RelativeTransform(Vec(pv), Quaternion.Identity) * at).Position;
            var d = (Vector3)(point - shoulder);
            if (d.LengthSquared() < 1e-4f) continue;
            var local = Vector3.Normalize(Vector3.Transform(d, Quaternion.Inverse(at.Orientation)));
            if (Vector3.Dot(KeepToSide(local, pv[0]), local) > MathF.Cos(2f * MathF.PI / 180f)) return true;   // (well inside its reach)
        }
        return false;
    }

    /// <summary>
    /// Can the gun see the target anywhere: a few points of it (a character's chest, head and middle; a body NPC's
    /// torso; a grid's chosen block and a couple of others), any one in sight will do.
    /// </summary>
    static bool Sees(Session server, Body b, Vector3D from, Entity t, Entity blk)
    {
        try
        {
            var pts = new List<Vector3D>();
            if (t.TryGet<CharacterLifeComponent>() != null)
            {
                pts.Add(AimPoint(t));
                if (!Bodies.Any(x => x.Npc == t))
                {
                    var tt = t.Data.GetWorldTransform();
                    var up = Vector3.Transform(Vector3.Up, tt.Orientation);
                    pts.Add(tt.Position + (Vector3D)(up * 1.6f));
                    pts.Add(tt.Position + (Vector3D)(up * 0.5f));
                }
            }
            else
            {
                if (blk != null && Live(blk)) pts.Add(blk.Data.GetWorldTransform().Position);
                foreach (var k in BlocksOf(t).Take(3)) pts.Add(k.Data.GetWorldTransform().Position);
            }
            foreach (var p in pts) if (Visible(server, b, from, p, t)) return true;
            return pts.Count == 0;
        }
        catch { return true; }
    }

    /// <summary>
    /// Can the gun see it: the first thing a ray from the gun to it meets (its own body aside) is the target itself (or
    /// its body, or its grid), or nothing before it.
    /// </summary>
    static bool Visible(Session server, Body b, Vector3D from, Vector3D to, Entity target)
    {
        try
        {
            var physics = server.TryGet<Keen.VRage.Physics.IPhysics>();
            if (physics == null) return true;
            var dir = (Vector3)(to - from);
            float len = dir.Length();
            if (len < 1f) return true;
            using var ignored = default(Keen.VRage.Library.Memory.Buffer<Keen.VRage.DCS.Accessors.DEntity>);
            foreach (var g in b.Grids ?? Array.Empty<Entity>()) if (Live(g)) ignored.Add(g.DEntity);
            ignored.Add(b.Npc.DEntity);
            using var hits = default(Keen.VRage.Library.Memory.Buffer<Keen.VRage.Physics.Queries.SweepQueryHit, Keen.VRage.Library.Memory.Inline1<Keen.VRage.Physics.Queries.SweepQueryHit>>);
            var args = new Keen.VRage.Core.Game.GameSystems.Queries.RayCastArgs { Position = from, Direction = dir, IgnoredEntities = ignored };
            physics.CastRay(hits, in args, Keen.VRage.Physics.CollisionPreset.Closest);
            if (hits.Count == 0) return true;
            var hit = hits[0];
            if ((hit.Position - from).Length() > len - 1.5) return true;   // nothing before it
            var hb = hit.Body;
            if (hb == target.DEntity) return true;
            var tb = Bodies.FirstOrDefault(x => x.Npc == target);
            if (tb?.Grids != null && tb.Grids.Any(g => g != null && g.DEntity == hb)) return true;
            if (BlocksOf(target).Any(k => k.DEntity == hb)) return true;
            return false;
        }
        catch { return true; }
    }

    /// <summary>
    /// Does the arm's line of fire pass close to the target point: within about half a metre a few metres off (a man is
    /// that wide), widening with the distance to 2.5 m (and 4 % of the distance far off)? miss: how far it passes (m).
    /// </summary>
    static bool OnTarget(GunArm arm, Vector3D target, out float miss)
    {
        miss = float.MaxValue;
        try
        {
            var w = arm.Weapons[0].Weapon;
            if (w.Entity?.Scene == null) return false;
            var muzzle = w.GetProjectileTransform() * w.Entity.Data.GetWorldTransform();
            var f = Vector3.Normalize(Vector3.Transform(Vector3.Forward, muzzle.Orientation));
            var to = (Vector3)(target - muzzle.Position);
            float along = Vector3.Dot(to, f);
            if (along <= 0) return false;                    // behind the barrel
            miss = (to - f * along).Length();
            return miss <= MathF.Max(along * 0.04f, MathF.Min(2.5f, 0.3f + along * 0.08f));
        }
        catch { return false; }
    }

    /// <summary>
    /// Is the gun's line of fire clear of its own body (its legs, its other arm, its torso): the first thing along its
    /// barrel, out to the target (at most 60 m), isn't one of the body's own grids? The gun's own grid aside (the line
    /// starts on it).
    /// </summary>
    static bool ClearShot(Session server, Body b, GunArm arm, Vector3D? target)
    {
        try
        {
            var physics = server.TryGet<Keen.VRage.Physics.IPhysics>();
            var (w, part) = arm.Weapons[0];
            if (physics == null || w.Entity?.Scene == null) return true;
            var muzzle = w.GetProjectileTransform() * w.Entity.Data.GetWorldTransform();
            var f = Vector3.Normalize(Vector3.Transform(Vector3.Forward, muzzle.Orientation));
            float len = target.HasValue ? MathF.Min(60f, (float)(target.Value - muzzle.Position).Length()) : 60f;
            if (len < 0.5f) return true;
            using var ignored = default(Keen.VRage.Library.Memory.Buffer<Keen.VRage.DCS.Accessors.DEntity>);
            ignored.Add(b.Npc.DEntity);
            if (Live(b.Grids[part])) ignored.Add(b.Grids[part].DEntity);
            using var hits = default(Keen.VRage.Library.Memory.Buffer<Keen.VRage.Physics.Queries.SweepQueryHit, Keen.VRage.Library.Memory.Inline1<Keen.VRage.Physics.Queries.SweepQueryHit>>);
            var args = new Keen.VRage.Core.Game.GameSystems.Queries.RayCastArgs { Position = muzzle.Position + (Vector3D)(f * 0.2f), Direction = f * len, IgnoredEntities = ignored };
            physics.CastRay(hits, in args, Keen.VRage.Physics.CollisionPreset.Closest);
            if (hits.Count == 0) return true;
            var hb = hits[0].Body;
            for (int i = 0; i < b.Grids.Length; i++)
                if (!b.Detached[i] && b.Grids[i] != null && b.Grids[i].DEntity == hb) return false;
            return true;
        }
        catch { return true; }
    }

    /// <summary>The living character (not this NPC) closest to the line the NPC's rifle points along, within 25 degrees.</summary>
    static Entity PickTarget(Session server, Body b, Vector3D from, Vector3 ray)
    {
        Entity best = null; float bestCos = MathF.Cos(25f * MathF.PI / 180f);
        foreach (var e in server.GetEntitiesOfType<CharacterLifeComponent>())
        {
            if (e == b.Npc) continue;
            var side = Humanoids.FactionOf(e);
            if (b.Ally ? side == null || side == Humanoids.AllyFaction : side != null && side == Humanoids.FactionOf(b.Npc)) continue;
            var life = e.TryGet<CharacterLifeComponent>();
            if (life == null || !life.IsAlive) continue;
            var d = (Vector3)(e.Data.GetWorldTransform().Position - from);
            float len = d.Length();
            if (len < 1f || len > 400f) continue;
            float cos = Vector3.Dot(d / len, ray);
            if (cos > bestCos) { bestCos = cos; best = e; }
        }
        return best;
    }

    /// <summary>The spawned body's own structure (its joints are live now), and a place for the NPC to stand in it.</summary>
    static bool MakeReady(Session server, Body b)
    {
        if (b.Main.Scene == null) return false;
        var (d, order) = Analyze(server, b.Main, b.Design.Name, out var joints);
        // (a rebuilt body's parts set back as its old body held them: only without the puppet's stance, which stands every
        // body anew; the old torso's turn brought back the old frame's lean)
        if (b.Design.Fix != null && !PuppetStanceOn) { SetPartsBack(d, b.Design.Fix); CloseJoints(d); PlaceOnFeet(d); }
        // switched back on: it stands as it was stood up before it flew together. Its new body's grids are spawned as
        // its old ones lay; worked out again from there, its stance came out another one (7.25 m tall where it had
        // stood 9.25 m), its limbs in each other
        if (b.Design.KeepPose)
        {
            try
            {
                if (TakePose(d, b.Design, out string whyNot)) ModLog.Write($"grid npcs: '{b.Design.Name}' stands as it was stood up when switched back on ({d.Parts.Count} part(s), {d.Height:0.00} m tall)");
                else ModLog.Write($"grid npcs: '{b.Design.Name}' couldn't be stood as it was when switched back on ({whyNot}): its stance is worked out from how its grids lie");
            }
            catch (Exception e) { ModLog.Error($"grid npc body '{b.Design.Name}': standing as it was switched back on", e); }
        }
        b.Parts = d.Parts.ToArray();
        b.Grids = order.ToArray();
        b.Joints = joints.ToArray();
        b.Detached = new bool[b.Parts.Length];
        b.BrokenFor = new int[b.Parts.Length];
        b.RestM = b.Parts.Select(Rest).ToArray();
        b.Sign = b.Parts.Select((p, i) => SwingSign(p, b.RestM[i])).ToArray();
        int turned = StrideAxes(b.Parts, b.RestM, b.Sign);
        // two or more legs on a side: its own gait, its legs kept clear of each other (GridNpcLegs.cs). (It holds where the
        // design is moved: it keeps no places, only turns and lengths.)
        try { b.Legs = MakeLegPlan(b.Parts, b.RestM, b.Sign, b.Design.Name); }
        catch (Exception e) { b.Legs = null; ModLog.Error($"grid npc body '{b.Design.Name}': its legs' gait", e); }
        if (b.Legs != null) LegPlans.AddOrUpdate(b.RestM, b.Legs);
        // where the NPC stands: clear of every block all through the walk. Only where they'd meet: its NPC passes through
        // its own body (its collision group, or the ghost layer), and a body of any shape (low, wide, over its NPC) walks
        // on its NPC from where it is (moved off it, it swung wide round it at every turn)
        if (!WalkCollides && !GhostBodies) FreeColumn(b.Parts, b.RestM, b.Sign);
        b.RestM = b.Parts.Select(Rest).ToArray();
        if (b.Legs != null) LegPlans.AddOrUpdate(b.RestM, b.Legs);
        // every body's hinges carry its standing angles: saved with the world and loaded again, it is put back together
        // standing as it was made, however its grids lay. One spawned from a design taken before they were kept had none (0
        // of 14), was stood as its grids lay, and that pose became its design
        try
        {
            if (b.Parts.Any(p => p.Parent >= 0 && p.StandAngle == null && p.PivotOwn.HasValue && p.PivotParent.HasValue))
                NoteStandAngles(b.Design.Name, WriteStandAngles(b.Parts, b.RestM, b.Joints), "made a body");
        }
        catch (Exception e) { ModLog.Error($"grid npc body '{b.Design.Name}': keeping its standing angles", e); }
        ModLog.Write($"grid npcs: '{b.Design.Name}': {turned} limb joint(s) swing forward and back (hips {HipHeight(b.Parts):0.00} m up)");
        (b.Lower, b.Boundary, b.WaistAt) = Waist(b.Parts);
        if (b.WaistAt.HasValue && WaistLogged.Add(b.Design.Name)) ModLog.Write($"grid npcs: '{b.Design.Name}' turns its torso at its waist ({b.WaistAt.Value.Y:0.00} m up) to aim, up to {MaxTwist * 180 / MathF.PI:0} deg each way");
        (b.HeadPart, b.HeadLocal) = TopPoint(b.Parts, b.RestM, i => b.Parts[i].Limb == "head");
        (b.TopPart, b.TopLocal) = TopPoint(b.Parts, b.RestM, i => i == 0);
        { var pts = Points(b.Parts[0]).ToList(); b.TorsoLocal = pts.Count > 0 ? pts.Aggregate(Vector3.Zero, (acc, v) => acc + v) / pts.Count : Vector3.Zero; }
        if (b.TopPart < 0) b.TopPart = 0;
        b.InitialHealth = BodyHealth(b, out b.InitialCount, out b.InitialTorso, out b.InitialTorsoCount);
        b.InitPartCount = b.Grids.Select(g => Live(g) ? BlocksOf(g).Count : 0).ToArray();
        var life = b.Npc.TryGet<CharacterLifeComponent>();
        b.MaxNpcHealth = life?.Health ?? 100f;
        // its batteries: with every one of them gone, off or empty it has no power (allies power down: PowerOn)
        for (int i = 0; i < b.Grids.Length; i++) foreach (var blk in BlocksOf(b.Grids[i])) if (IsBattery(blk)) b.Batteries.Add(blk);
        SwitchOn(b);
        try { FindThrusters(b); b.ThrustersAt = ServerClock.Elapsed.TotalSeconds; } catch (Exception e) { ModLog.Error("grid npc body: thrusters", e); }
        ModLog.Write($"grid npcs: a '{b.Design.Name}' runs on {b.Batteries.Count} batter{(b.Batteries.Count == 1 ? "y" : "ies")}{(b.Batteries.Count == 0 ? " (none: only its power switch powers it down)" : "")}{(b.Ally ? "" : " (a hostile one: shoot them off and it powers down, yours to take)")}");
        // its cockpit (else any seat): a player sitting in it drives the body (allies only)
        for (int pass = 0; pass < 2 && b.Seat == null; pass++)
            for (int i = 0; i < b.Grids.Length && b.Seat == null; i++)
                foreach (var blk in BlocksOf(b.Grids[i]))
                {
                    var seat = Find<SeatComponent>(blk);
                    if (seat == null || (pass == 0 && Find<CockpitComponent>(blk) == null)) continue;
                    b.Seat = seat; b.SeatPart = i; break;
                }
        if (b.Seat != null && b.Ally) ModLog.Write($"grid npcs: a '{b.Design.Name}' can be driven from its {(Find<CockpitComponent>(b.Seat.Entity) != null ? "cockpit" : "seat")} ({Role(b.Parts[b.SeatPart])}): sit in it to walk, aim and fire it");
        b.InitialBlocks = BlocksOf(b.Main).Count;
        try { MakeHostileAndArmed(b); } catch (Exception e) { ModLog.Error("grid npc body: arming", e); }
        try { ArmReach(b); } catch (Exception e) { ModLog.Error("grid npc body: arm reach", e); }
        LimitSpeed(b);
        b.Ready = true; b.ReadyAt = ServerClock.Elapsed.TotalSeconds;
        Shielded[b.Npc] = 0;
        ModLog.Write($"grid npcs: '{b.Design.Name}' body ready: {b.Parts.Length} part(s) ({string.Join(", ", b.Parts.Select(Role))}), {d.Height:0.00} m tall");
        try { WalkLayer(b); } catch (Exception e) { ModLog.Error("grid npc body: its collision as it walks", e); }
        return true;
    }

    /// <summary>A design's parts set where another reading of the same assembly has them (its places, joints and what
    /// each part is): each part found by the joint it hangs on (its pivot's place on the part it hangs from, which no
    /// pose changes). False (nothing changed): they aren't the same assembly.</summary>
    static bool TakePose(Design d, Design from, out string why)
    {
        why = null;
        int n = d.Parts.Count;
        if (from?.Parts == null || from.Parts.Count != n) { why = $"{from?.Parts?.Count ?? 0} part(s) then, {n} now"; return false; }
        // (a design saved to disk keeps no pivots, and parts were matched by their place in the list: a body read pulled
        // about lists its parts in another order (which side is left is read from where they lie), so no saved body was
        // ever matched. Now each part is found by its joint's pivot on the part it hangs from, in that part's own grid
        // space, worked out from where the design has its joint and its parent; then by its grid's name, its blocks, and
        // how many parts hang from it)
        var fromRest = from.Parts.Select(q => q.RestP != null && q.RestQ != null ? Rest(q) : (Matrix?)null).ToArray();
        Vector3? PivotIn(int j)
        {
            var q = from.Parts[j];
            if (q.PivotParent.HasValue) return q.PivotParent.Value.Translation;
            if (q.Pivot == null || q.Parent < 0 || q.Parent >= n || fromRest[q.Parent] == null) return null;
            return Vector3.Transform(Vec(q.Pivot), Matrix.Invert(fromRest[q.Parent].Value));
        }
        static int Kids(IList<PartRec> ps, int k) { int c = 0; foreach (var x in ps) if (x.Parent == k) c++; return c; }
        var map = new int[n]; var taken = new bool[n];
        if (n > 0) taken[0] = true;
        for (int i = 1; i < n; i++)
        {
            var p = d.Parts[i];
            if (p.Parent < 0 || p.Parent >= i) { why = $"its part {i} hangs from nothing"; return false; }
            Vector3? pa = p.PivotParent?.Translation;
            Vector3? pu = p.PivotParent.HasValue ? Vector3.Normalize(Vector3.TransformNormal(Vector3.Forward, p.PivotParent.Value)) : null;
            int fp = map[p.Parent], best = -1; float bd = float.MaxValue;
            for (int j = 1; j < n; j++)
            {
                var q = from.Parts[j];
                if (taken[j] || q.Parent != fp) continue;
                float score;
                var qa = PivotIn(j);
                if (pa.HasValue && qa.HasValue)
                {
                    // (on its joint's axis line, and near the same point on it: a design's pivot may lie anywhere along it)
                    var dv = qa.Value - pa.Value;
                    float along = pu.HasValue ? Vector3.Dot(dv, pu.Value) : 0f;
                    float perp = pu.HasValue ? (dv - pu.Value * along).Length() : dv.Length();
                    score = perp + 0.25f * MathF.Abs(along);
                }
                else score = j == i ? 0f : 0.5f;
                if (!string.Equals(p.Grid, q.Grid, StringComparison.Ordinal)) score += 0.3f;
                if (p.Blocks.Count != q.Blocks.Count || p.Armor.Count != q.Armor.Count) score += 0.3f;   // (built on, or shot at, since)
                if (Kids(d.Parts, i) != Kids(from.Parts, j)) score += 0.5f;
                if (score < bd) { bd = score; best = j; }
            }
            if (best < 0 || bd > 1.0f) { why = $"its part {i} ('{p.Grid}') isn't as it was ({(best < 0 ? "nothing hangs there" : $"the nearest {bd:0.00} off")})"; return false; }
            map[i] = best; taken[best] = true;
        }
        for (int i = 0; i < n; i++)
        {
            var q = from.Parts[map[i]];
            if (q.RestP == null || q.RestQ == null) { why = $"its part {i} had no place"; return false; }
        }
        for (int i = 0; i < n; i++)
        {
            var p = d.Parts[i]; var q = from.Parts[map[i]];
            p.RestP = (float[])q.RestP.Clone(); p.RestQ = (float[])q.RestQ.Clone();
            p.Pivot = (float[])q.Pivot?.Clone(); p.Axis = (float[])q.Axis?.Clone();
            p.Limb = q.Limb; p.Side = q.Side; p.Depth = q.Depth; p.LegNo = q.LegNo; p.RigRole = q.RigRole;
        }
        d.Height = from.Height; d.ShutGap = from.ShutGap; d.ShutTurn = from.ShutTurn;
        return true;
    }

    /// <summary>How far a design's places are from its joints as they are built (each joint's two halves, read from its
    /// grids): the widest gap (m) and the most an axis is turned off its other half's (radians). Nothing is moved.</summary>
    static (float Gap, float Turn) JointMisfit(Design d)
    {
        float gap = 0f, turn = 0f;
        var rest = d.Parts.Select(q => q.RestP != null && q.RestQ != null ? Rest(q) : Matrix.Identity).ToArray();
        for (int i = 0; i < d.Parts.Count; i++)
        {
            var p = d.Parts[i];
            if (p.Parent < 0 || p.Parent >= rest.Length || !p.PivotOwn.HasValue || !p.PivotParent.HasValue) continue;
            var pp = p.PivotParent.Value * rest[p.Parent];
            var pc = p.PivotOwn.Value * rest[i];
            var fp = Vector3.Normalize(Vector3.TransformNormal(Vector3.Forward, pp));
            var fc = Vector3.Normalize(Vector3.TransformNormal(Vector3.Forward, pc));
            turn = MathF.Max(turn, MathF.Acos(Math.Clamp(MathF.Abs(Vector3.Dot(fp, fc)), 0f, 1f)));
            var g = pp.Translation - pc.Translation;
            if (!p.PivotFull) g -= fp * Vector3.Dot(g, fp);   // (a piston: only across its axis)
            gap = MathF.Max(gap, g.Length());
        }
        return (gap, turn);
    }

    /// <summary>
    /// The body belongs to the NPC's owner (so it fights on the NPC's side and the engineer's turrets shoot it), its
    /// weapon blocks get ammo if it is a hostile one (Armed: an NPC Spawner's; the player's keep what their
    /// blueprint holds), and the first weapon block on an arm becomes the NPC's main gun: aimed and fired as the NPC
    /// aims and fires its own rifle, whose rounds the gun fires instead. Its batteries are left as its blueprint spawned
    /// them, charged or not (the blueprint's own charge is never changed).
    /// </summary>
    static void MakeHostileAndArmed(Body b)
    {
        var owner = Find<OwnershipComponent>(b.Npc)?.Owner;   // (already the body's owner: set in its bundle)
        int ammo = 0;
        var toolsFound = new List<(Entity Block, int Part, ArmToolKind Kind)>();
        var gravityFound = new List<(Entity Block, int Part)>();
        var gearsFound = new List<(Entity Block, MagneticBlockComponent Comp, int Part)>();
        var connectorsFound = new List<(Entity Block, Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks.ConnectorComponent Comp, int Part)>();
        b.BodyGuns.Clear(); b.Turrets.Clear();
        for (int i = 0; i < b.Parts.Length; i++)
        {
            var g = b.Grids[i];
            foreach (var blk in BlocksOf(g))
            {
                if (Find<MagneticBlockComponent>(blk) is { } mag) gearsFound.Add((blk, mag, i));   // (a landing gear: GridNpcGears.cs)
                if (Find<Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks.ConnectorComponent>(blk) is { } con) connectorsFound.Add((blk, con, i));   // (a connector: GridNpcConnectors.cs)
                var weapon = Find<ProjectileWeaponBaseComponent>(blk);
                // a Ship Gravity Wave Gun (Gravity Waves): no gun to fight with (no ammo, no trigger); on an arm it hauls
                // freight for the Mech Command Pad (GridNpcFreight.cs)
                if (weapon != null && IsGravityGun(blk))
                {
                    if (b.Parts[i].Limb == "arm") gravityFound.Add((blk, i));
                    continue;
                }
                // its ammo, a hostile one's: gatling boxes, or rockets for a rocket launcher (a weapon's inventory takes
                // only its own)
                if (weapon != null && b.Armed)
                {
                    int got = BlockFill.Fill(blk, BlockFill.AmmoItem, 6, quiet: true);
                    ammo += got > 0 ? got : BlockFill.Fill(blk, BlockFill.RocketItem, 6);
                }
                // a hand weapon: a weapon block that isn't a turret (a turret aims by itself), on an arm
                if (weapon != null && b.Parts[i].Limb == "arm" && Find<AutoTargetingComponent>(blk) == null)
                {
                    var barrel = weapon.GetProjectileTransform() * blk.Data.GetWorldTransform();
                    var arm = ArmFor(b, b.GunArms, i, blk, g, Vector3.Transform(Vector3.Forward, barrel.Orientation));
                    arm.Weapons.Add((weapon, i));
                }
                // a fixed gun off its arms (head, torso, legs), or a turret anywhere (GridNpcBodyGuns.cs)
                if (weapon != null) NoteBodyWeapon(b, blk, weapon, i);
                // a tool block on an arm (a grinder, welder or drill): an arm of tools unless a gun is on it too (MakeToolArms)
                if (weapon == null && b.Parts[i].Limb == "arm" && ToolKindOf(blk) is ArmToolKind tk) toolsFound.Add((blk, i, tk));
            }
        }
        int stocked = b.Armed ? StockAmmo(b, 2) : 0;   // (a hostile one's guns are kept stocked, and reload as any do: GridNpcAmmo.cs)
        MakeToolArms(b, toolsFound);
        try { MakeBladeArms(b); } catch (Exception e) { ModLog.Error("grid npc body: its Energy Blades", e); }   // (before gravity guns and hand gears: they ride on a blade's arm, GridNpcMelee.cs)
        MakeFreightArms(b, gravityFound);
        MakeGears(b, gearsFound);
        try { MakeConnectors(b, connectorsFound); } catch (Exception e) { ModLog.Error("grid npc body: its connectors", e); }
        b.RifleEntity = b.Npc.TryGet<ToolsComponent>()?.CurrentTool;
        b.Rifle = Find<ProjectileWeaponBaseComponent>(b.RifleEntity);
        if (b.Rifle != null) RifleTriggers[b.Rifle] = false;   // its trigger fires the body's guns (RifleTriggerPatch), never itself
        var guns = string.Join(", ", b.GunArms.Select(a => $"{a.Name}: {a.Weapons.Count} weapon(s), {a.Joints?.Length ?? 0} joint(s) from part {a.Shoulder}, " +
            (a.Across ? $"the gun across its hand ({a.MountDeg:0} deg off the arm's line): the arm hangs and {(a.Wrist >= 0 ? "the hand aims it at its wrist" : a.Elbow >= 0 ? "the forearm aims it" : "it aims from the shoulder")}"
                      : $"the gun along the arm ({a.MountDeg:0} deg off its line): the arm aims it")));
        ModLog.Write($"grid npcs: '{b.Design.Name}' body armed: {(b.Armed ? $"{ammo} ammo given, {stocked} more weapon(s) stocked with their own (kept stocked: they reload as any gun, nothing needed in its cargo)" : "its ammo what its blueprint holds")}, owner {(owner.HasValue ? "the NPC's" : "unchanged")}, hand guns {(b.GunArms.Count > 0 ? $"{guns}; {(b.Rifle != null ? "fired by the NPC's trigger" : "no rifle to follow")}" : "none (no weapon block on an arm)")}; {BodyWeaponsSaid(b)}");
    }

    /// <summary>
    /// The arm (in list) holding part i's block, made if new: its shoulder (the top of its arm; everything from it down
    /// aims as one), its joints out to the block, its elbow and how it holds the block (ArmMount). barrelWorld: the way
    /// the block points (a gun's barrel; a tool toward where it works), in the world as the body stands now.
    /// </summary>
    static GunArm ArmFor(Body b, List<GunArm> list, int i, Entity blk, Entity g, Vector3 barrelWorld)
    {
        int sh = ShoulderOf(b, i);
        var arm = list.FirstOrDefault(a => a.Shoulder == sh);
        if (arm == null)
        {
            arm = new GunArm { Shoulder = sh, Name = $"{b.Parts[i].Side} arm".Trim() };
            var local = Vector3.Transform(barrelWorld, Quaternion.Inverse(g.Data.GetWorldTransform().Orientation));
            arm.Barrel0 = Vector3.TransformNormal(local, b.RestM[i]);
            arm.BarrelPart = i;
            for (int q = 0; q < b.Parts.Length; q++)
                for (int k = q; k >= 0; k = b.Parts[k].Parent)
                    if (k == sh && q != sh) { arm.Chain.Add(q); break; }
            // its joints: the shoulder out to the gun's part, and the hinge piece the shoulder hangs from (a part of
            // its own between it and the torso that carries nothing else)
            var path = new List<int>();
            for (int k = i; k >= 0; k = b.Parts[k].Parent) { path.Insert(0, k); if (k == sh) break; }
            int up = b.Parts[sh].Parent;
            if (up > 0 && (b.Parts[up].Limb.Length == 0 || b.Parts[up].Twist) && b.Parts[up].Pivot != null && b.Parts[up].Axis != null &&
                Enumerable.Range(0, b.Parts.Length).Count(q => b.Parts[q].Parent == up) == 1) path.Insert(0, up);
            arm.Joints = path.Where(k => b.Parts[k].Pivot != null && b.Parts[k].Axis != null).ToArray();
            int si = path.IndexOf(sh);
            // the elbow: the next bend down from the shoulder (a twist between them, the upper arm's roll, skipped)
            int ei = si + 1;
            while (si >= 0 && ei < path.Count && b.Parts[path[ei]].Twist) ei++;
            if (si >= 0 && ei < path.Count && b.Parts[path[ei]].Pivot != null)
            {
                arm.Elbow = path[ei];
                for (int q = 0; q < b.Parts.Length; q++)
                    for (int k = q; k >= 0; k = b.Parts[k].Parent)
                        if (k == arm.Elbow && q != arm.Elbow) { arm.ElbowChain.Add(q); break; }
            }
            // the gun along the arm or across the hand; the arm's ready poses
            try
            {
                var gunAt = Vector3.Transform((Vector3)WorldTransform.GetRelativeTransform(blk.Data.GetWorldTransform(), g.Data.GetWorldTransform()).Position, b.RestM[i]);
                ArmMount(b, arm, path, si, i, gunAt);
            }
            catch (Exception e) { ModLog.Error("grid npc body: how an arm holds its gun or tool", e); }
            list.Add(arm);
        }
        return arm;
    }

    /// <summary>
    /// How an arm holds its gun: along the arm (the barrel near the line from its shoulder out to the gun's part: a
    /// gatling gun on the end of it), aimed by turning the arm; or across the hand (the barrel well off that line: a rocket
    /// launcher on its side mount), aimed by its hand while the arm hangs. And the ready pose (barrel ahead) of the joint
    /// that aims it: a gun across the hand held below the wrist in line with the forearm, not out to the side.
    /// </summary>
    static void ArmMount(Body b, GunArm arm, List<int> path, int si, int gunPart, Vector3 gunAt)
    {
        var parts = b.Parts;
        if (parts[arm.Shoulder].Pivot == null) return;
        var sp = Vec(parts[arm.Shoulder].Pivot);
        var end = gunPart != arm.Shoulder && parts[gunPart].Pivot != null ? Vec(parts[gunPart].Pivot) : gunAt;
        var line = end - sp;
        if (line.LengthSquared() < 0.01f) line = gunAt - sp;
        float cos = line.LengthSquared() > 1e-4f && arm.Barrel0.LengthSquared() > 1e-6f ? Vector3.Dot(Vector3.Normalize(line), Vector3.Normalize(arm.Barrel0)) : 1f;
        arm.MountDeg = MathF.Acos(Math.Clamp(cos, -1f, 1f)) * 180f / MathF.PI;
        arm.Across = arm.MountDeg > 50f;
        if (!arm.Across)
        {
            // a gun (or tool) along an arm that hangs, as the puppet stands: its barrel points down. Turned like a turret
            // straight from there (about the body's vertical first), the little its barrel is off the vertical said which
            // way the whole arm was swung round its shoulder, through its torso if it came to that (a hostile mech's gun
            // arm met its torso and stopped 50 to 80 degrees short of its aim; it never fired). Its ready pose: raised in
            // its own plane until its barrel is level ahead; the turret's turn starts from there
            if (arm.Barrel0.LengthSquared() > 1e-6f)
            {
                var b0 = Vector3.Normalize(arm.Barrel0);
                if (b0.X * b0.X + b0.Z * b0.Z < SteepBarrel)
                {
                    arm.ShoulderReady = AheadTurn(b0, Vector3.Forward, Vector3.Up);
                    if (arm.Elbow >= 0 && parts[arm.Elbow].Pivot != null)
                    {
                        var shp = parts[arm.Shoulder];
                        var invH = Matrix.Invert(shp.HangAxis != null ? Matrix.CreateFromAxisAngle(Vec(shp.HangAxis), shp.HangAngle) : Matrix.Identity);
                        arm.ElbowReady = AheadTurn(b0, Vector3.Normalize(Vector3.TransformNormal(Vector3.Forward, invH)), Vector3.Normalize(Vector3.TransformNormal(Vector3.Up, invH)));
                    }
                    ModLog.Write($"grid npcs: a '{b.Design.Name}''s {arm.Name} hangs with its barrel {MathF.Asin(Math.Clamp(-b0.Y, -1f, 1f)) * 180f / MathF.PI:0} deg below level: aimed, it is raised in its own plane first, then turned like a turret (not swung round its shoulder from where it hangs)");
                }
            }
            return;
        }
        int wi = path.IndexOf(gunPart);
        // a wrist: the gun's part two bends or more below the shoulder (twists between don't count); a twist itself
        // (a robotic elbow's turntable holding the gun) turns the hand too
        int bends = 0;
        for (int k = si + 1; si >= 0 && k <= wi; k++) if (!parts[path[k]].Twist) bends++;
        if (si >= 0 && wi > si && (bends >= 2 || parts[gunPart].Twist && wi >= si + 2) && parts[gunPart].Pivot != null) arm.Wrist = gunPart;
        var sh = parts[arm.Shoulder];
        var hang = sh.HangAxis != null ? Matrix.CreateFromAxisAngle(Vec(sh.HangAxis), sh.HangAngle) : Matrix.Identity;
        if (arm.Wrist >= 0)
        {
            // the hand turns at its wrist; the arm above it hangs, its elbow a little bent: the gun below the wrist, in
            // line with the forearm
            var wp = Vec(parts[arm.Wrist].Pivot);
            var ep = arm.Elbow >= 0 && arm.Elbow != arm.Wrist && parts[arm.Elbow].Pivot != null ? Vec(parts[arm.Elbow].Pivot) : sp;
            var bend = arm.Elbow >= 0 && arm.Elbow != arm.Wrist && parts[arm.Elbow].BendAxis != null
                ? Matrix.CreateFromAxisAngle(Vec(parts[arm.Elbow].BendAxis), ArmBend) : Matrix.Identity;
            arm.WristReady = ReadyTurn(arm.Barrel0, gunAt - wp, wp - ep, bend * hang);
        }
        else if (arm.Elbow >= 0 && parts[arm.Elbow].Pivot != null)
        {
            // the forearm (the gun's own part) turns at the elbow below the hanging upper arm: it hangs on down
            var ep = Vec(parts[arm.Elbow].Pivot);
            arm.ElbowReady = ReadyTurn(arm.Barrel0, gunAt - ep, Vector3.TransformNormal(Vector3.Down, Matrix.Invert(hang)), hang);
        }
        else
        {
            // a one-piece arm, turned at its shoulder: it hangs down beside the body, a little out
            float side = MathF.Sign(sh.Pivot[0]);
            arm.ShoulderReady = ReadyTurn(arm.Barrel0, gunAt - sp, Vector3.Normalize(Vector3.Down + Vector3.Right * side * 0.35f), Matrix.Identity);
        }
    }

    /// <summary>The NPC rifles whose trigger is a body's gun: the last trigger state the AI asked for.</summary>
    static readonly ConcurrentDictionary<ProjectileWeaponBaseComponent, bool> RifleTriggers = new();

    /// <summary>RifleTriggerPatch: a body NPC's rifle doesn't fire; its trigger is kept for the body's gun.</summary>
    internal static bool TakeTrigger(ProjectileWeaponBaseComponent weapon, bool value)
    {
        if (!RifleTriggers.ContainsKey(weapon)) return false;
        RifleTriggers[weapon] = value;
        return true;
    }

    /// <summary>
    /// The NPC's own capsule stands inside the body; the body is moved by the mod and would shove it (and the body goes
    /// where the NPC goes: it would shove it again, faster and faster). The design is moved so the NPC stands in an empty
    /// column of it (between the legs, say): no block within 0.6 m of it up to 2.4 m, at rest and all through the walk.
    /// </summary>
    static void FreeColumn(IList<PartRec> parts, Matrix[] restM, float[] sign)
    {
        var pts = new List<Vector3>();
        for (int k = 0; k <= 8; k++)
        {
            var pose = PoseM(parts, restM, sign, k * Math.PI / 4, k == 8 ? 0 : 1, 0, 0);
            for (int i = 0; i < parts.Count; i++)
                foreach (var pt in Points(parts[i])) { var w = Vector3.Transform(pt, pose[i]); if (w.Y < 2.4f) pts.Add(w); }
        }
        bool Free(float x, float z) => pts.All(w => (w.X - x) * (w.X - x) + (w.Z - z) * (w.Z - z) > 0.36f);
        if (Free(0, 0)) return;
        for (float r = 0.25f; r <= 6f; r += 0.25f)
            for (int k = 0; k < 16; k++)
            {
                float a = k * MathF.PI / 8, x = r * MathF.Cos(a), z = r * MathF.Sin(a);
                if (!Free(x, z)) continue;
                var shift = new Vector3(x, 0, z);
                foreach (var p in parts)
                {
                    p.RestP = V(Vec(p.RestP) - shift);
                    if (p.Pivot != null) p.Pivot = V(Vec(p.Pivot) - shift);
                }
                ModLog.Write($"grid npcs: the NPC stands {r:0.00} m off the design's centre, clear of its blocks as it walks");
                return;
            }
        ModLog.Write("grid npcs: no clear column in the design for the NPC to stand in as it walks; it may push the body");
    }

    // ================= powered down: the player's grid again, to build on =================
    const string PoweredDownSuffix = " (powered down)";
    /// <summary>A body powered down: its NPC's name, where it stood, and each of its grids' place in its standing pose.</summary>
    sealed class Sleeper
    {
        public string Name; public WorldTransform At; public double Since; public bool NeedsBattery;
        public WorldTransform? MainAt; public double TrackUntil;   // where its main grid lies once slumped (moved since: it stands up there)
        public WorldTransform? MainDown; public bool Flew;          // where its main grid was as it was switched off; ... in flight
        public readonly Dictionary<Entity, RelativeTransform> Rest = new();
        public Dictionary<Entity, WorldTransform> Pose; public long PoseFrame; public int Restored;   // stood up to be woken (held there)
        public Dictionary<string, (Matrix rel, Vector3? pivot, Vector3? axis)> Fix;                    // where each of its parts sat
        public int RigTag;                                                                             // the animations of its own it had
        public int RigKept;                                                                            // (and the own ones it had turned off)
        public int JobTag; public MechProgram Prog;                                                    // its program (GridNpcProgram.cs)
    }
    static readonly Dictionary<Entity, Sleeper> Sleepers = new();               // simulation thread: by the main grid
    static readonly ConcurrentDictionary<string, Design> OneOffs = new();      // a rebuilt bot's own design (not saved), by its key
    static readonly ConcurrentQueue<string> Notices = new();                   // for the player's screen (client frame)
    static int _oneOffs;
    static readonly HashSet<Entity> StrayLogged = new();
    static readonly HashSet<Entity> UnpoweredTold = new();

    /// <summary>
    /// A grid named "NPC: ..." (pasted or built): is it powered, every grid of it switched on and, if it has batteries, one
    /// of them working (on, not wrecked, charged)? Not: it stays a grid (the player told once), and is looked at again
    /// with the next scans, so it becomes an NPC as its power comes on.
    /// </summary>
    static bool PastePowered(Session server, Entity grid, string npcName, out List<Entity> asm)
    {
        asm = null;
        if (!Live(grid)) return false;
        (_, asm) = Analyze(server, grid, npcName, out _, quiet: true);
        var bats = asm.SelectMany(BlocksOf).Where(IsBattery).ToList();
        static bool IsOn(Entity g) => !Live(g) || (g.TryGet<CubeGridComponent>()?.GridIsTurnedOn ?? true);
        // switched on by its player: at its main grid (the one that carries its name), or, seen with every grid of it off,
        // at any one of them. The rest of it comes on with that one, and its batteries that are off too, as a powered-down
        // body's do when it is switched back
        bool allOn = asm.All(IsOn), mainOn = IsOn(grid), anyOn = asm.Any(g => Live(g) && IsOn(g));
        if (!anyOn) PasteSeenOff.Add(grid);
        bool on = allOn || mainOn || (anyOn && PasteSeenOff.Contains(grid));
        string why;
        if (!on)
        {
            foreach (var g in asm) if (!IsOn(g)) SwitchedOffSeen.Add(g);
            why = "it is switched off";
        }
        else
        {
            int gridsOn = 0, batsOn = 0;
            foreach (var g in asm)
            {
                if (IsOn(g)) continue;
                SwitchedOffSeen.Add(g);
                try { var cg = g.TryGet<CubeGridComponent>(); if (cg != null) { cg.SetGridPower(true); gridsOn++; } } catch { }
            }
            bool charged = bats.Count == 0 || BatteriesWork(bats);
            // (its batteries: only those of one that was switched off as a whole. Pasted switched on with its batteries
            // off, they are left as its player has them)
            if (!charged && (gridsOn > 0 || PasteSeenOff.Contains(grid) || asm.Any(SwitchedOffSeen.Contains)))
            {
                foreach (var blk in bats)
                {
                    if (!Live(blk)) continue;
                    var pb = Find<PowerableBlockComponent>(blk);
                    if (pb != null && !pb.Enabled) try { pb.Enabled = true; batsOn++; } catch { }
                }
                charged = BatteriesWork(bats);
            }
            if (gridsOn + batsOn > 0) ModLog.Write($"grid npcs: '{npcName}' was switched on: {gridsOn} more grid(s) of it and {batsOn} batter{(batsOn == 1 ? "y" : "ies")} switched on with it");
            if (charged)
            {
                UnpoweredTold.Remove(grid); PasteSeenOff.Remove(grid); PasteWhy.Remove(grid);
                foreach (var g in asm) SwitchedOffSeen.Remove(g);
                return true;
            }
            why = bats.Any(blk => Live(blk) && Find<PowerableBlockComponent>(blk) is { Enabled: false }) ? $"its {bats.Count} batter{(bats.Count == 1 ? "y is" : "ies are")} switched off" : $"none of its {bats.Count} batteries works (empty or wrecked)";
        }
        // (told once, and again when what it lacks changes)
        if (UnpoweredTold.Add(grid) | (!PasteWhy.TryGetValue(grid, out var said) || said != why))
        {
            PasteWhy[grid] = why;
            ModLog.Write($"grid npcs: '{npcName}' ({asm.Count} grid(s)) isn't powered ({why}): it stays a grid until its power is on");
            Notices.Enqueue(why.StartsWith("it is switched", StringComparison.Ordinal) ? $"'{Hud.Name(npcName)}' is switched off: power it on to assemble it"
                          : why.Contains("switched off", StringComparison.Ordinal) ? $"'{Hud.Name(npcName)}': its batteries are off. Switch one on"
                          : $"'{Hud.Name(npcName)}': its batteries are empty. It stays a grid");
        }
        return false;
    }
    static readonly HashSet<Entity> PasteSeenOff = new();             // pastes seen with every grid of them switched off
    static readonly Dictionary<Entity, string> PasteWhy = new();      // what each unpowered paste lacked, as last told

    /// <summary>
    /// Each part's place in the body, the same for the same part however the body's grids are numbered: the roles from
    /// the torso down to it (a part with no limb of its own named by the parts hanging from it). Null where two share one.
    /// </summary>
    static string[] PartKeys(IList<PartRec> parts)
    {
        var keys = new string[parts.Count];
        for (int i = 0; i < parts.Count; i++)
        {
            var p = parts[i];
            string own = Role(p);
            if (p.Limb.Length == 0 && p.Parent >= 0)
                own += "[" + string.Join(",", Enumerable.Range(0, parts.Count).Where(q => parts[q].Parent == i).Select(q => Role(parts[q])).OrderBy(x => x, StringComparer.Ordinal)) + "]";
            keys[i] = p.Parent < 0 ? own : (keys[p.Parent] ?? "?") + "/" + own;
        }
        foreach (var dup in keys.GroupBy(k => k).Where(gr => gr.Count() > 1).Select(gr => gr.Key).ToList())
            for (int i = 0; i < keys.Length; i++) if (keys[i] == dup) keys[i] = null;
        return keys;
    }

    /// <summary>
    /// Every joint shut: each part (parents first, its own parts moved along with it) set where its joint's half meets the
    /// half on the part it hangs from, its axis lined up with that half's (the game joins them so: the two pivots at one
    /// point). A body read from grids whose joints were pulled apart (a paste or a spawn the game's physics moved before
    /// it was read: in gravity, thrusters on its torso holding it up as its limbs sagged) came out with its limbs off its
    /// joints, and stayed so. The angle each joint is turned to stays as it was.
    /// </summary>
    static void CloseJoints(Design d, bool quiet = false)
    {
        var parts = d.Parts;
        var before = parts.Select(Rest).ToArray();
        var after = (Matrix[])before.Clone();
        float worst = 0, worstTurn = 0, mostStood = 0; int shut = 0, stood = 0; string worstWhat = "";
        for (int i = 0; i < parts.Count; i++)
        {
            var p = parts[i];
            if (p.Parent < 0) continue;
            // with its parent wherever its parent went
            var m = before[i] * Matrix.Invert(before[p.Parent]) * after[p.Parent];
            if (p.PivotOwn.HasValue && p.PivotParent.HasValue)
            {
                var pp = p.PivotParent.Value * after[p.Parent];
                var pc = p.PivotOwn.Value * m;
                var fp = Vector3.Normalize(Vector3.TransformNormal(Vector3.Forward, pp));
                var fc = Vector3.Normalize(Vector3.TransformNormal(Vector3.Forward, pc));
                if (Vector3.Dot(fp, fc) < 0) fp = -fp;   // (the halves' axes may face each other)
                // its axis lined up, about its own pivot
                float cos = Math.Clamp(Vector3.Dot(fc, fp), -1f, 1f);
                float turn = MathF.Acos(cos);
                var cpos = pc.Translation;
                if (turn > 0.2f * MathF.PI / 180f)
                {
                    var ax = Vector3.Cross(fc, fp);
                    if (ax.LengthSquared() > 1e-10f)
                    {
                        ax = Vector3.Normalize(ax);
                        var r = Matrix.CreateFromAxisAngle(ax, turn);
                        if (Vector3.Dot(Vector3.TransformNormal(fc, r), fp) < cos) r = Matrix.CreateFromAxisAngle(ax, -turn);   // (whichever way turns it onto it)
                        m = m * Matrix.CreateTranslation(-cpos) * r * Matrix.CreateTranslation(cpos);
                    }
                }
                else turn = 0;
                // and its pivot onto its parent's
                var gap = pp.Translation - cpos;
                if (!p.PivotFull) gap -= fp * Vector3.Dot(gap, fp);   // (a piston: only across its axis)
                float len = gap.Length();
                if (len > 0.005f || turn > 0) { m *= Matrix.CreateTranslation(gap); shut++; }
                // turned to its standing angle (kept on its hinge: however it lies now, slumped or pulled about, it stands
                // as built)
                if (p.StandAngle is float want)
                {
                    var ppS = p.PivotParent.Value * after[p.Parent];
                    float dA = Wrap(want - JointAngle(p.PivotParent.Value, p.PivotOwn.Value, after[p.Parent], m));
                    if (MathF.Abs(dA) > 0.3f * MathF.PI / 180f)
                    {
                        var ax = Vector3.Normalize(Vector3.TransformNormal(Vector3.Forward, ppS));
                        var at = ppS.Translation;
                        var m2 = m * Matrix.CreateTranslation(-at) * Matrix.CreateFromAxisAngle(ax, dA) * Matrix.CreateTranslation(at);
                        if (MathF.Abs(Wrap(want - JointAngle(p.PivotParent.Value, p.PivotOwn.Value, after[p.Parent], m2))) > MathF.Abs(dA) * 0.5f)
                            m2 = m * Matrix.CreateTranslation(-at) * Matrix.CreateFromAxisAngle(ax, -dA) * Matrix.CreateTranslation(at);   // (the other way round)
                        m = m2; stood++; mostStood = MathF.Max(mostStood, MathF.Abs(dA));
                    }
                }
                if (len > worst) { worst = len; worstWhat = $"{Role(p)}{(p.Grid.Length > 0 ? $" ({p.Grid})" : "")}"; }
                worstTurn = MathF.Max(worstTurn, turn);
                p.Pivot = V(pp.Translation);
                p.Axis = V(fp);
            }
            after[i] = m;
            p.RestP = V(m.Translation);
            p.RestQ = Q(Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(m)));
        }
        d.ShutGap = worst; d.ShutTurn = worstTurn;
        if (!quiet && stood > 0 && ShutLogged.Add($"{d.Name}|stood|{stood}|{mostStood * 180 / MathF.PI:0}"))
            ModLog.Write($"grid npcs: '{d.Name}': {stood} joint(s) turned to their standing angles (kept on its hinges; up to {mostStood * 180 / MathF.PI:0} deg): it stands as built");
        if (!quiet && (worst > 0.02f || worstTurn > 1f * MathF.PI / 180f))
        {
            var key = $"{d.Name}|{worst:0.0}";
            if (ShutLogged.Add(key))
                ModLog.Write($"grid npcs: '{d.Name}': {shut} joint(s) shut (the widest {worst:0.00} m apart, its {worstWhat}; axes off by up to {worstTurn * 180 / MathF.PI:0} deg): its limbs set back on their joints");
        }
    }
    static readonly HashSet<string> ShutLogged = new();

    // ---- each joint's standing angle, kept on its hinge: a body powered down slumps (its hinges have no power), and a
    // save or a blueprint keeps it so; the angle each joint stands at is kept in its hinge's DirectControlVelocity (saved
    // and blueprinted with it; nothing in the game reads it), 4.5 + angle/pi*1.5 (3..6: never the default 0)
    static Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks.HingeComponent HingeOf(MechanicalBlockComponent m)
    {
        if (m == null) return null;
        if (m is Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks.HingeComponent h) return h;
        try { return m.IsConnected ? m.GetConnectedComponent() as Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks.HingeComponent : null; } catch { return null; }
    }

    /// <summary>A joint's kept standing angle (radians), or null: none kept.</summary>
    static float? ReadStandAngle(MechanicalBlockComponent m)
    {
        var h = HingeOf(m);
        if (h == null) return null;
        float v = h.DirectControlVelocity;
        if (v < 2.999f || v > 6.001f) return null;
        return Wrap((v - 4.5f) / 1.5f * MathF.PI);
    }

    /// <summary>How far a joint is turned (radians, about its parent half's axis): its child half's top against its parent half's.</summary>
    static float JointAngle(Matrix pivotParent, Matrix pivotOwn, Matrix parentM, Matrix ownM)
    {
        var pp = pivotParent * parentM; var pc = pivotOwn * ownM;
        var ax = Vector3.Normalize(Vector3.TransformNormal(Vector3.Forward, pp));
        Vector3 Across(Matrix x)
        {
            var u = Vector3.TransformNormal(Vector3.Up, x); u -= ax * Vector3.Dot(u, ax);
            if (u.LengthSquared() < 1e-4f) { u = Vector3.TransformNormal(Vector3.Right, x); u -= ax * Vector3.Dot(u, ax); }
            return u.LengthSquared() > 1e-8f ? Vector3.Normalize(u) : Vector3.UnitX;
        }
        var a = Across(pp); var c = Across(pc);
        return MathF.Atan2(Vector3.Dot(ax, Vector3.Cross(a, c)), Vector3.Dot(a, c));
    }

    /// <summary>Each joint's angle in this (standing) pose kept on its hinge. How many were kept.</summary>
    static int WriteStandAngles(IList<PartRec> parts, Matrix[] rest, IList<MechanicalBlockComponent> joints)
    {
        int n = 0;
        for (int i = 0; i < parts.Count && i < rest.Length; i++)
        {
            var p = parts[i];
            if (p.Parent < 0 || !p.PivotOwn.HasValue || !p.PivotParent.HasValue || joints == null || i >= joints.Count) continue;
            var h = HingeOf(joints[i]);
            if (h == null || h.Entity == null || !Live(h.Entity)) continue;
            float a = Wrap(JointAngle(p.PivotParent.Value, p.PivotOwn.Value, rest[p.Parent], rest[i]));
            float enc = 4.5f + a / MathF.PI * 1.5f;
            try { h.SetDirectControlVelocity(enc); } catch { continue; }
            if (MathF.Abs(h.DirectControlVelocity - enc) > 1e-3f)
            {
                if (!_standKeepLogged) { _standKeepLogged = true; ModLog.Write($"grid npcs: a joint's standing angle can't be kept on its hinge (it holds {h.DirectControlVelocity:0.000}, not {enc:0.000})"); }
                continue;
            }
            p.StandAngle = a;
            n++;
        }
        return n;
    }
    static bool _standKeepLogged;
    static readonly HashSet<string> StandNoted = new();
    static void NoteStandAngles(string name, int n, string when)
    {
        if (n > 0 && StandNoted.Add($"{name}|{when}")) ModLog.Write($"grid npcs: '{name}' {when}: {n} joint(s)' standing angles kept on its hinges (saved with it, in its blueprints too): it is put back together standing as built");
    }

    /// <summary>Joints with no standing angle kept (a body powered down before they were kept): from the saved design of
    /// that name, when it has the same parts (the same grids, hanging from the same parts).</summary>
    static void FillStandAngles(Design d)
    {
        if (!d.Parts.Any(p => p.Parent >= 0 && p.StandAngle == null && p.PivotOwn.HasValue && p.PivotParent.HasValue)) return;
        if (!Designs.TryGetValue(d.Name, out var saved) || saved == null || saved.Parts.Count != d.Parts.Count) return;
        for (int i = 0; i < d.Parts.Count; i++)
            if (saved.Parts[i].Parent != d.Parts[i].Parent || saved.Parts[i].Grid != d.Parts[i].Grid) return;
        int n = 0;
        for (int i = 0; i < d.Parts.Count; i++)
        {
            var p = d.Parts[i];
            if (p.Parent < 0 || p.StandAngle != null || !p.PivotOwn.HasValue || !p.PivotParent.HasValue || saved.Parts[i].RestP == null || saved.Parts[p.Parent].RestP == null) continue;
            p.StandAngle = Wrap(JointAngle(p.PivotParent.Value, p.PivotOwn.Value, Rest(saved.Parts[p.Parent]), Rest(saved.Parts[i])));
            n++;
        }
        if (n > 0 && StandNoted.Add($"{d.Name}|saved")) ModLog.Write($"grid npcs: '{d.Name}': {n} joint(s) with no standing angle kept: as its saved design stands");
    }

    /// <summary>
    /// How far apart a saved design's joints are (the widest gap, the most an axis is off; -1: can't tell): its parts with
    /// the joint halves of a fresh read of the same build (the halves' places in their grids are the build's own), shut on
    /// a copy. Only when the two have the same parts in the same order.
    /// </summary>
    static (float gap, float turn) SavedGaps(Design saved, Design fresh)
    {
        if (saved.Parts.Count != fresh.Parts.Count) return (-1, -1);
        for (int i = 0; i < saved.Parts.Count; i++)
            if (saved.Parts[i].Grid != fresh.Parts[i].Grid || saved.Parts[i].Parent != fresh.Parts[i].Parent) return (-1, -1);
        try
        {
            var copy = new Design { Name = saved.Name, Parts = saved.Parts.Select(p => JsonSerializer.Deserialize<PartRec>(JsonSerializer.Serialize(p, Json), Json)).ToList() };
            for (int i = 0; i < copy.Parts.Count; i++)
            {
                copy.Parts[i].PivotOwn = fresh.Parts[i].PivotOwn;
                copy.Parts[i].PivotParent = fresh.Parts[i].PivotParent;
                copy.Parts[i].PivotFull = fresh.Parts[i].PivotFull;
            }
            CloseJoints(copy, quiet: true);
            return (copy.ShutGap, copy.ShutTurn);
        }
        catch (Exception e) { ModLog.Error("grid npcs: measuring a saved design's joints", e); return (-1, -1); }
    }
    static bool _resimLogged;

    const string RootKey = "#torso";

    /// <summary>Where each part sits on the part it hangs from (and its joint there), by its place in the body; the torso:
    /// how it stands in the body's frame.</summary>
    static Dictionary<string, (Matrix rel, Vector3? pivot, Vector3? axis)> PartPlaces(IList<PartRec> parts)
    {
        var keys = PartKeys(parts);
        var map = new Dictionary<string, (Matrix, Vector3?, Vector3?)>();
        for (int i = 0; i < parts.Count; i++)
        {
            var p = parts[i];
            if (p.Parent < 0) { map[RootKey] = (Rest(p), null, null); continue; }   // the torso: how it stands in the body's frame
            if (keys[i] == null) continue;
            var inv = Matrix.Invert(Rest(parts[p.Parent]));
            map[keys[i]] = (Rest(p) * inv,
                p.Pivot != null ? Vector3.Transform(Vec(p.Pivot), inv) : null,
                p.Axis != null ? Vector3.Normalize(Vector3.TransformNormal(Vec(p.Axis), inv)) : null);
        }
        return map;
    }

    /// <summary>
    /// A rebuilt body's parts set back where they sat on it before (each on the part it hangs from, parents first); parts
    /// built on since keep their place on the part they hang from, moved along with it.
    /// </summary>
    static void SetPartsBack(Design d, Dictionary<string, (Matrix rel, Vector3? pivot, Vector3? axis)> fix)
    {
        var keys = PartKeys(d.Parts);
        var before = d.Parts.Select(Rest).ToArray();
        var after = (Matrix[])before.Clone();
        int set = 0, kept = 0;
        string torso = "";
        for (int i = 0; i < d.Parts.Count; i++)
        {
            var p = d.Parts[i];
            if (p.Parent < 0)
            {
                // the torso stands as it stood (the rebuilt body's frame comes from its cockpit, which can be turned or
                // tipped on the head's joint: then the whole body came out tilted, its limbs set back on a tilted torso)
                if (fix.TryGetValue(RootKey, out var r))
                {
                    var q0 = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(before[i]));
                    var q1 = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(r.rel));
                    float deg = 2f * MathF.Acos(Math.Clamp(MathF.Abs(Quaternion.Dot(q0, q1)), 0f, 1f)) * 180f / MathF.PI;
                    after[i] = Matrix.CreateFromQuaternion(q1) * Matrix.CreateTranslation(before[i].Translation);
                    p.RestP = V(after[i].Translation);
                    p.RestQ = Q(q1);
                    torso = $"; its torso turned back {deg:0} deg to stand as it stood";
                }
                continue;
            }
            var parentNow = after[p.Parent];
            if (keys[i] != null && fix.TryGetValue(keys[i], out var f))
            {
                after[i] = f.rel * parentNow;
                if (f.pivot.HasValue && p.Pivot != null) p.Pivot = V(Vector3.Transform(f.pivot.Value, parentNow));
                if (f.axis.HasValue && p.Axis != null) p.Axis = V(Vector3.Normalize(Vector3.TransformNormal(f.axis.Value, parentNow)));
                set++;
            }
            else
            {
                // (new since: where it sits on its parent, as built)
                var inv = Matrix.Invert(before[p.Parent]);
                after[i] = before[i] * inv * parentNow;
                if (p.Pivot != null) p.Pivot = V(Vector3.Transform(Vector3.Transform(Vec(p.Pivot), inv), parentNow));
                if (p.Axis != null) p.Axis = V(Vector3.Normalize(Vector3.TransformNormal(Vector3.TransformNormal(Vec(p.Axis), inv), parentNow)));
                kept++;
            }
            p.RestP = V(after[i].Translation);
            p.RestQ = Q(Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(after[i])));
        }
        ModLog.Write($"grid npcs: a rebuilt '{d.Name}': {set} part(s) set back where they sat on it{(kept > 0 ? $", {kept} new or changed part(s) as built" : "")}{torso}");
    }

    /// <summary>A powered-down body held up to stand that won't stand after all: the physics has it again.</summary>
    static void ReleaseHold(Sleeper sl)
    {
        foreach (var hg in sl.Pose.Keys) SimulateAgain(hg);
        sl.Pose = null;
        ModLog.Write($"grid npcs: a powered-down '{sl.Name}' is let go again (the physics has it)");
    }

    /// <summary>Is its power switched on: every grid of it still on it (any one switched off powers it down)?</summary>
    static bool PowerOn(Body b)
    {
        for (int i = 0; i < b.Grids.Length; i++)
        {
            if (b.Detached[i] || !Live(b.Grids[i])) continue;
            var cg = b.Grids[i].TryGet<CubeGridComponent>();
            if (cg != null && !cg.GridIsTurnedOn) return false;
        }
        return true;
    }

    /// <summary>
    /// Would this powered-down body be helpless as an NPC: no leg to stand on and no gun on an arm (it would go down again
    /// at once)? Then it stays a grid, and the player is told what it needs.
    /// </summary>
    static bool Helpless(Session server, Entity main, string name)
    {
        var (d, order) = Analyze(server, main, name);
        bool legs = d.Parts.Any(p => p.Limb == "leg");
        bool gun = false;
        for (int i = 0; i < order.Count && !gun; i++)
            if (d.Parts[i].Limb == "arm")
                foreach (var blk in BlocksOf(order[i]))
                    if (Find<ProjectileWeaponBaseComponent>(blk) != null && Find<AutoTargetingComponent>(blk) == null && !IsGravityGun(blk)) { gun = true; break; }
        if (legs || gun) { HelplessTold.Remove(main); return false; }
        if (HelplessTold.Add(main))
        {
            ModLog.Write($"grid npcs: a powered-down '{name}' is switched on but has no legs and no gun on an arm: it stays a grid until it has one");
            Notices.Enqueue($"'{Hud.Name(name)}' can't be an NPC yet. Give it legs or a gun on an arm");
        }
        return true;
    }
    static readonly HashSet<Entity> HelplessTold = new();

    /// <summary>
    /// A body is only made from a grid that is switched on with a battery working, but a body is spawned from its saved
    /// blueprint, which may have been saved with its batteries (or a grid) switched off: a mech pasted again keeps the
    /// blueprint saved the first time. Its body had them off, so it never powered. Switched on.
    /// </summary>
    static void SwitchOn(Body b)
    {
        int grids = 0, bats = 0;
        foreach (var g in b.Grids)
        {
            if (!Live(g)) continue;
            var cg = g.TryGet<CubeGridComponent>();
            if (cg != null && !cg.GridIsTurnedOn) try { cg.SetGridPower(true); grids++; } catch { }
        }
        foreach (var blk in b.Batteries)
        {
            if (!Live(blk)) continue;
            var pb = Find<PowerableBlockComponent>(blk);
            if (pb != null && !pb.Enabled) try { pb.Enabled = true; bats++; } catch { }
        }
        if (grids + bats > 0)
            ModLog.Write($"grid npcs: a '{b.Design.Name}' body's blueprint had {bats} batter{(bats == 1 ? "y" : "ies")} and {grids} grid(s) switched off: switched on");
    }

    /// <summary>
    /// Its landing gears let go of what they are locked to, as it is switched on to fly together (or pasted to): a foot
    /// locked to a deck held that grid there while the rest flew into its pose. Asked as the game asks (powered: it
    /// works); the count still locked is returned.
    /// </summary>
    static (int let, int held) UnlockGears(IEnumerable<Entity> grids)
    {
        int let = 0, held = 0;
        foreach (var g in grids)
        {
            if (!Live(g)) continue;
            foreach (var blk in BlocksOf(g))
            {
                var mag = Find<MagneticBlockComponent>(blk);
                if (mag == null || !mag.IsLocked) continue;
                try { mag.AutoLock = false; mag.RequestUnlock(); } catch { }
                if (mag.IsLocked) held++; else let++;
            }
        }
        return (let, held);
    }

    /// <summary>Every grid of an assembly switched on?</summary>
    static bool AllOn(IEnumerable<Entity> grids) => grids.All(g => !Live(g) || (g.TryGet<CubeGridComponent>()?.GridIsTurnedOn ?? true));

    /// <summary>A battery: a block storing a resource that isn't a gas (hydrogen, oxygen tanks are left out).</summary>
    static bool IsBattery(Entity blk)
    {
        var rc = Find<Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources.ResourceContainerComponent>(blk);
        if (rc == null) return false;
        string type = "";
        try { type = rc.ResourceType?.ToString() ?? ""; } catch { }
        if (BatteryTypesLogged.Add(type)) ModLog.Write($"grid npcs: a resource container on a body stores '{type}'");
        return !(type.Contains("Hydrogen", StringComparison.OrdinalIgnoreCase) || type.Contains("Oxygen", StringComparison.OrdinalIgnoreCase) || type.Contains("Gas", StringComparison.OrdinalIgnoreCase));
    }
    static readonly HashSet<string> BatteryTypesLogged = new();

    /// <summary>Does any of these batteries work: still there, not wrecked, switched on, with charge left? (none at all: yes)</summary>
    static bool BatteriesWork(List<Entity> batteries)
    {
        if (batteries.Count == 0) return true;
        foreach (var blk in batteries)
        {
            if (!Live(blk)) continue;
            try
            {
                var fb = Find<FunctionalBlockComponent>(blk);
                if (fb != null && !fb.Functional) continue;
                var pb = Find<PowerableBlockComponent>(blk);
                if (pb != null && !pb.Enabled) continue;
                var rc = Find<Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources.ResourceContainerComponent>(blk);
                if (rc != null && (float)rc.CurrentChargeValue <= 0f) continue;
                return true;
            }
            catch { }
        }
        return false;
    }

    /// <summary>The player's own identity (their character's owner, else the local player's).</summary>
    static IdentityId? PlayerIdentity(Session server, Entity player)
    {
        try
        {
            if (player != null && !player.Components.IsDefault)
                foreach (var c in player.Components) if (c is IOwnerProvider op) return op.Owner;
            return server.TryGet<IPlayerIdentityProvider>()?.LocalIdentity;
        }
        catch { return null; }
    }

    /// <summary>The player a body's grids go to: the one driving it, else the nearest.</summary>
    static IdentityId? PlayerFor(Session server, Body b)
    {
        var ids = server.TryGet<INPCIdentityProvider>();
        Entity player = b.Pilot;
        if (player == null && Live(b.Npc))
        {
            double best = double.MaxValue;
            var here = b.Npc.Data.GetWorldTransform().Position;
            foreach (var e in server.GetEntitiesOfType<CharacterLifeComponent>())
            {
                if (e == b.Npc || (ids != null && ids.IsNPC(e))) continue;
                double d = (e.Data.GetWorldTransform().Position - here).LengthSquared();
                if (d < best) { best = d; player = e; }
            }
        }
        return PlayerIdentity(server, player);
    }

    static bool _partsGivenLogged;

    /// <summary>
    /// A body's grids and every block on them made the player's (all of them, or only the parts that came off it): theirs
    /// to weld, grind and build on, never an NPC's left lying about.
    /// </summary>
    static IdentityId? GiveParts(Session server, Body b, bool onlyDetached, out int ownedGrids, out int owned)
    {
        ownedGrids = 0; owned = 0;
        if (b.Grids == null) return null;
        IdentityId? owner;
        try { owner = PlayerFor(server, b); } catch { owner = null; }
        if (!owner.HasValue) return null;
        for (int i = 0; i < b.Grids.Length; i++)
        {
            var g = b.Grids[i];
            if ((onlyDetached && !b.Detached[i]) || !Live(g)) continue;
            try { var o = Find<OwnershipComponent>(g); if (o != null) { o.Owner = owner.Value; ownedGrids++; } } catch { }
            foreach (var blk in BlocksOf(g)) try { var o = Find<OwnershipComponent>(blk); if (o != null) { o.Owner = owner.Value; owned++; } } catch { }
        }
        if (onlyDetached && ownedGrids > 0 && !_partsGivenLogged) { _partsGivenLogged = true; ModLog.Write($"grid npcs: the parts that fell off the player's '{b.Design.Name}' are the player's ({ownedGrids} grid(s), {owned} block(s))"); }
        return owner;
    }

    /// <summary>
    /// Powered down: the NPC goes, and its body's grids are an ordinary grid again: the game's physics has them (it slumps
    /// or falls), they are the player's (to weld, grind and build on), and the main grid is named "... (powered down)"
    /// (not a new NPC, not a leftover body). Where it stood and its standing pose are kept, to stand it up again.
    /// </summary>
    static void PowerDown(Session server, Body b, double now, bool quiet = false)
    {
        var sl = new Sleeper { Name = b.Design.Name, At = b.LastAt, Since = now, TrackUntil = now + 5, MainDown = Live(b.Main) ? b.Main.Data.GetWorldTransform() : null, Flew = b.Flying, NeedsBattery = b.Batteries.Count > 0, Fix = PartPlaces(b.Parts), RigTag = b.RigTag, RigKept = b.RigKept, JobTag = b.JobTag, Prog = b.Ally ? b.Prog : null };
        // its joints' standing angles kept on its hinges: saved, loaded or blueprinted slumped, it still stands as built
        try { NoteStandAngles(b.Design.Name, WriteStandAngles(b.Parts, b.RestM, b.Joints), "powered down"); }
        catch (Exception e) { ModLog.Error("grid npc: keeping its joints' standing angles", e); }
        var rest = Transforms(b.RestM);
        for (int i = 0; i < b.Grids.Length; i++) if (!b.Detached[i] && Live(b.Grids[i])) sl.Rest[b.Grids[i]] = rest[i];
        foreach (var arm in b.GunArms) foreach (var (w, _) in arm.Weapons) try { if (w.Entity?.Scene != null) w.IsShooting = false; } catch { }
        StopBodyGuns(b);
        ToolsOff(b);
        BladesOff(b);   // (its Energy Blades the mod switched on: GridNpcMelee.cs)
        for (int i = 0; i < b.Grids.Length; i++)
        {
            var g = b.Grids[i];
            if (b.Detached[i] || !Live(g)) continue;
            BodyGrids.Remove(g);
            Unpin(g);           // the player's now: it counts as theirs
            SimulateAgain(g);   // the game's physics has it again (and its own collision layer)
        }
        // the player's, every part: the ones shot or broken off it too
        var owner = GiveParts(server, b, onlyDetached: false, out int ownedGrids, out int owned);
        foreach (var g in b.Grids) Unpin(g);   // (limbs shot off it too: the game's own debris now)
        try { b.Main.TryGet<CubeGridComponent>().DisplayName = new Keen.VRage.Library.Localization.LocalizableText(RigNameOf(b) + JobSuffix(b) + PoweredDownSuffix); }
        catch (Exception e) { ModLog.Error("grid npc: naming a powered-down body", e); }
        Sleepers[b.Main] = sl;
        // the NPC goes
        if (b.Rifle != null) RifleTriggers.TryRemove(b.Rifle, out _);
        Views.TryRemove(b.Npc, out _); SeatGrids.TryRemove(b.Npc, out _); PilotedSeats.TryRemove(b.Npc, out _); PilotInputs.TryRemove(b.Npc, out _);
        Shielded.TryRemove(b.Npc, out _); Anims.TryRemove(b.Npc, out _);
        Humanoids.Forget(b.Npc);
        try { server.TryGet<Keen.Game2.Simulation.GameSystems.AI.NPC.NPCSpawnerSessionComponent>()?.DespawnNPC(new Keen.Game2.Simulation.GameSystems.AI.NPC.NPCSpawnerSessionComponent.SpawnedNPC(b.Npc)); }
        catch (Exception e) { ModLog.Error("grid npc: removing a powered-down body's NPC", e); }
        b.KeepGrids = true;
        ModLog.Write($"grid npcs: a '{b.Design.Name}' is powered down: an ordinary grid again ({sl.Rest.Count} grid(s), {(owner.HasValue ? $"now the player's ({owner.Value}): {ownedGrids} grid(s), {owned} block(s) with an owner of their own" : "no player identity found to own it")})");
        if (!quiet) Notices.Enqueue(b.Ally ? $"'{Hud.Name(b.Design.Name)}' powered down. Build on it, then power it back on"
                               : $"'{Hud.Name(b.Design.Name)}' is yours now. Power it back on to have it fight for you");
    }

    /// <summary>
    /// A powered-down body switched back on: it is stood up in its old pose (every grid it had back in its standing place;
    /// grids built on since come along with the grid they hang from), taken as this bot's own new design (its blocks as
    /// they are now: its health counts them afresh), and it is an NPC again where it stood: the player's.
    /// </summary>
    static void WakeUp(Session server, Entity main, string name, Sleeper sl, int rigTag = 0, int jobTag = 0)
    {
        List<Entity> posedNoPose = null;   // (no pose kept: its grids held to stand as its joints say)
        try
        {
            var (d0, order) = Analyze(server, main, name, out var joints0);
            var (gearsLet, gearsHeld) = UnlockGears(order);
            if (gearsLet + gearsHeld > 0)
                ModLog.Write($"grid npcs: a powered-down '{name}' is switched back on: {gearsLet} landing gear(s) let go of what they held{(gearsHeld > 0 ? $" ({gearsHeld} wouldn't: unpowered or broken)" : "")}, so it flies together whole");
            WorldTransform at;
            int restored = 0;
            Design rescued = null;   // (a body saved with the world that came back pulled about: its saved design stands it)
            Dictionary<Entity, WorldTransform> slumped = null;   // where each grid lay, to fly together from
            if (sl != null)
            {
                if (sl.Pose == null) sl.At = ClearStand(server, MovedSleeperAt(server, main, order, sl), d0, order, name);   // (never inside another grid: GridNpcClearStand.cs)
                at = sl.At;
                if (sl.Pose == null)
                {
                    // it is stood up: taken from the physics (which would hold it where it slumped and stretched its joints)
                    // and every grid put in its standing place, then taken as it stands at once (held there any longer, a
                    // stiff joint can snap)
                    var oldW = order.Select(g => g.Data.GetWorldTransform()).ToArray();
                    slumped = new Dictionary<Entity, WorldTransform>();
                    for (int i = 0; i < order.Count; i++) slumped[order[i]] = oldW[i];
                    var newW = new WorldTransform[order.Count];
                    for (int i = 0; i < order.Count; i++)
                    {
                        if (sl.Rest.TryGetValue(order[i], out var r)) { newW[i] = r * at; restored++; }
                        else if (d0.Parts[i].Parent >= 0)
                        {
                            int p = d0.Parts[i].Parent;
                            var rel = WorldTransform.GetRelativeTransform(oldW[i], oldW[p]);
                            newW[i] = new RelativeTransform((Vector3)rel.Position, rel.Orientation) * newW[p];
                        }
                        else newW[i] = oldW[i];
                    }
                    sl.Pose = new Dictionary<Entity, WorldTransform>();
                    for (int i = 0; i < order.Count; i++)
                    {
                        if (!Live(order[i])) continue;
                        // held as a live body is: moved by the mod (not the physics) and colliding with nothing, its own grids
                        // included, so its joints can't be wrenched apart or its grids thrown into each other as it stands up
                        OffPhysics(order[i]);   // (switched off on the move: its speed goes no further)
                        if (GhostBodies) ToGhostLayer(server, order[i]);
                        order[i].Data.SetWorldTransform(newW[i]);
                        sl.Pose[order[i]] = newW[i];
                    }
                    sl.Restored = restored; sl.PoseFrame = _frame;
                    ModLog.Write($"grid npcs: a powered-down '{name}' is switched back on: standing it up ({restored} of {order.Count} grid(s) back in its pose)");
                }
                restored = sl.Restored;
            }
            else
            {
                // (no pose kept: the world was loaded since it powered down) it stands as its joints say (their standing
                // angles, kept on its hinges: CloseJoints), upright on the ground under it, and flies together there as
                // when switched on in the same session (pulled about, or with no standing angles kept: its saved design of
                // that name stands it, and its new body is built from that design)
                rescued = SavedRescue(d0, name, out string rescueWhy);
                if (rescueWhy != null)
                    ModLog.Write(rescued != null ? $"grid npcs: a '{name}' saved with the world came back pulled about ({rescueWhy}): it is put back together as its saved design stands, and built from that design"
                                                 : $"grid npcs: a '{name}' saved with the world came back pulled about ({rescueWhy}): it stands as its joints say");
                // (its design's standing angles onto its hinges at once: the ones kept there were taken from it pulled
                // about, and reading it again below turned its joints back to them, a foot bent up into its leg.)
                if (rescued != null)
                    try { NoteStandAngles(name, WriteStandAngles(d0.Parts, d0.Parts.Select(Rest).ToArray(), joints0), "put back together from its saved design"); }
                    catch (Exception e) { ModLog.Error("grid npc: its saved design's standing angles", e); }
                at = ClearStand(server, PastedStand(server, main, d0, order), d0, order, name);
                var rest0 = Transforms(d0.Parts.Select(Rest).ToArray());
                slumped = new Dictionary<Entity, WorldTransform>();
                posedNoPose = new List<Entity>();
                for (int i = 0; i < order.Count && i < rest0.Length; i++)
                {
                    if (!Live(order[i])) continue;
                    slumped[order[i]] = order[i].Data.GetWorldTransform();
                    OffPhysics(order[i]);
                    if (GhostBodies) ToGhostLayer(server, order[i]);
                    order[i].Data.SetWorldTransform(rest0[i] * at);
                    posedNoPose.Add(order[i]);
                }
                restored = posedNoPose.Count;
                int kept = d0.Parts.Count(p => p.StandAngle != null), joints = d0.Parts.Count(p => p.Parent >= 0);
                ModLog.Write($"grid npcs: a powered-down '{name}' is switched back on with no pose kept (a load since): it stands as its joints say ({kept} of {joints} standing angle(s) kept), upright where it lies");
            }
            var (design, order2) = Analyze(server, main, name, out var wakeJoints);
            design.KeepPose = true;   // (its new body stands as this one does: MakeReady)
            try { NoteStandAngles(name, WriteStandAngles(design.Parts, design.Parts.Select(Rest).ToArray(), wakeJoints), "switched back on"); }
            catch (Exception e) { ModLog.Error("grid npc: keeping its joints' standing angles", e); }
            if (sl?.Pose != null)
            {
                int loose = 0;
                foreach (var hg in sl.Pose.Keys) if (!order2.Contains(hg)) { SimulateAgain(hg); loose++; }
                if (loose > 0) ModLog.Write($"grid npcs: {loose} grid(s) came apart from a powered-down '{name}' before it stood up: the physics has them");
            }
            // its blueprint is taken as it lay (its grids put back there a moment, then stood up again): the game keeps a
            // hinge's angle only while its grid is simulated, so taken as it stands (held off the physics) every hinge kept
            // the angle it slumped to, and a body slumped far (its feet locked as it sagged, a knock in the air) came out
            // of that blueprint pulled apart. Its standing angles, kept on its hinges just now, stand the new body up as
            // built (CloseJoints), as a paste's do
            var stood = new List<(Entity g, WorldTransform w)>();
            if (slumped != null && SaveAsLay)
                foreach (var g in order2)
                    if (Live(g) && slumped.TryGetValue(g, out var lay)) { stood.Add((g, g.Data.GetWorldTransform())); g.Data.SetWorldTransform(lay); }
            var res = GridSerializationExtensions.SerializeGridToBundle(main.TryGet<CubeGridComponent>(), null, server);
            foreach (var (g, w) in stood) if (Live(g)) g.Data.SetWorldTransform(w);
            if (stood.Count > 0 && !_layLogged) { _layLogged = true; ModLog.Write($"grid npcs: a powered-down '{name}' is saved as it lay ({stood.Count} grid(s): its hinges' angles are the ones it slumped to), then stands up as built from its kept standing angles"); }
            if (!res.HasValue)
            {
                ModLog.Write($"grid npcs: a powered-down '{name}' could not be saved as a blueprint: it stays a grid");
                if (sl?.Pose != null) foreach (var hg in sl.Pose.Keys) SimulateAgain(hg);
                if (posedNoPose != null) foreach (var hg in posedNoPose) SimulateAgain(hg);
                Sleepers.Remove(main); return;
            }
            var (ver, build) = BundleStore.CurrentGameVersion();
            design.GameVersion = ver; design.GameBuild = build;
            design.Bundle = BundleStore.Write(res.Value.Item1, ver, build);
            design.Bundle.Read();   // it must read back
            // (rescued: its new body is built from its saved design's own blueprint, whole and as it was made, not from its
            // grids as they came back)
            if (rescued != null) { design.Bundle = rescued.Bundle; design.GameVersion = rescued.GameVersion; design.GameBuild = rescued.GameBuild; }
            string key = $"{name} #{++_oneOffs}";
            design.Fix = sl?.Fix;
            design.RigTag = sl != null && sl.RigTag > 0 ? sl.RigTag : rigTag;
            design.RigKept = sl?.RigKept ?? 0;
            design.JobTag = sl != null && sl.JobTag > 0 ? sl.JobTag : jobTag; design.Prog = sl?.Prog;
            OneOffs[key] = design;
            Sleepers.Remove(main);
            try { NoteSeatedPilot(server, key, name, order2); } catch (Exception e) { ModLog.Error("grid npc: its pilot as it is switched back on", e); }
            string how = sl != null ? $"{restored} grid(s) stood back in its pose" : $"no pose kept: {restored} grid(s) stood as its joints say";
            // taken as it stands. Now it is put back where it lay and flies together into that pose, magnetically, before
            // the NPC stands there (its old grids go then: what happens to them on the way doesn't change the design)
            if (slumped != null && Reassemble && StartAssembly(server, main, name, key, at, order2, design, slumped, how)) return;
            StandUpAgain(server, name, key, at, order2, design, how);
        }
        catch (Exception e)
        {
            ModLog.Error($"grid npc: switching a powered-down '{name}' back on", e);
            if (sl?.Pose != null) ReleaseHold(sl);   // physics has it again
            if (posedNoPose != null) foreach (var hg in posedNoPose) try { SimulateAgain(hg); } catch { }
            Sleepers.Remove(main);
        }
    }

    static bool SaveAsLay => Tuning.B("grid_npc_wake_save_as_lay", true);
    static bool _layLogged;

    /// <summary>
    /// Where a powered-down body stands up: where it was powered down, unless it was moved. Its main grid moved over 1.5 m
    /// along the ground or turned over 10 deg about up since it lay still: its standing place moved and turned as far, its
    /// feet at its lowest block there.
    /// </summary>
    static WorldTransform MovedSleeperAt(Session server, Entity main, List<Entity> grids, Sleeper sl)
    {
        if (!Live(main)) return sl.At;
        var now = main.Data.GetWorldTransform();
        // switched off on the move: its pieces flew on with the speed they had. Where its main grid lay was followed for
        // its first 5 s (MainAt), its standing place was not: switched on again inside those 5 s it had "not moved",
        // after them it stood up as far back from its main grid as that had flown. Its place is reckoned from where its
        // main grid was as it was switched off instead
        WorldTransform then; bool flew = false;
        if (sl.MainDown is WorldTransform down && ((Vector3)(now.Position - down.Position)).Length() > (sl.Flew ? 3f : 15f)) { then = down; flew = true; }
        else if (sl.MainAt is WorldTransform lay) then = lay;
        else return sl.At;
        var up = Vector3.Transform(Vector3.Up, sl.At.Orientation);
        var moved = (Vector3)(now.Position - then.Position);
        var along = moved - up * Vector3.Dot(moved, up);
        // its turn about up: its main grid's forward (or, lying along up, its right), flattened, then and now
        Vector3 Flat(Quaternion q)
        {
            var f = Vector3.Transform(Vector3.Forward, q); f -= up * Vector3.Dot(f, up);
            if (f.LengthSquared() < 0.04f) { f = Vector3.Transform(Vector3.Right, q); f -= up * Vector3.Dot(f, up); }
            return f.LengthSquared() > 1e-6f ? Vector3.Normalize(f) : Vector3.Zero;
        }
        var f0 = Flat(then.Orientation); var f1 = Flat(now.Orientation);
        float yaw = f0 != Vector3.Zero && f1 != Vector3.Zero ? MathF.Atan2(Vector3.Dot(up, Vector3.Cross(f0, f1)), Vector3.Dot(f0, f1)) : 0f;
        if (!flew && along.Length() < 1.5f && MathF.Abs(yaw) < 10f * MathF.PI / 180f && MathF.Abs(Vector3.Dot(moved, up)) < 3f) return sl.At;
        // turned about where its main grid lay: its standing place swings round with it
        var turn = Quaternion.CreateFromAxisAngle(up, yaw);
        var off = Vector3.Transform((Vector3)(sl.At.Position - then.Position), turn);
        off -= up * Vector3.Dot(off, up);
        var pos = now.Position + (Vector3D)off;
        // its feet on the ground under it there: the first thing straight down from over its highest block that isn't
        // its own (reckoned from its lowest block's middle less half a large block, its feet were put under the terrain
        // and it fell through the ground); nothing found: at its lowest block
        double low = double.MaxValue, high = double.MinValue;
        foreach (var gr in grids)
            if (Live(gr))
                foreach (var blk in BlocksOf(gr))
                {
                    double h = Vector3D.Dot(blk.Data.GetWorldTransform().Position - pos, (Vector3D)up);
                    low = Math.Min(low, h); high = Math.Max(high, h);
                }
        if (low < double.MaxValue)
        {
            var ground = GroundFrom(server, pos + (Vector3D)up * (high + 2.0), up, (float)(high - low + 2.0 + 10.0), grids);
            if (ground.HasValue) pos += (Vector3D)up * Vector3D.Dot(ground.Value - pos, (Vector3D)up);
            else pos += (Vector3D)up * (low - 0.25);
        }
        var fwd = Vector3.Transform(Vector3.Transform(Vector3.Forward, sl.At.Orientation), turn);
        var at = World.Stand(pos, fwd, up);
        ModLog.Write($"grid npcs: a powered-down '{sl.Name}' was moved {(now.Position - then.Position).Length():0.0} m (turned {yaw * 180 / MathF.PI:0} deg) since {(flew ? "it was switched off (its pieces went on moving)" : "it lay still")}: it stands up where it is now");
        return at;
    }

    /// <summary>The rebuilt body an NPC again: its old grids go and the NPC stands where it stood, in that pose.</summary>
    static void StandUpAgain(Session server, string name, string key, WorldTransform at, List<Entity> grids, Design design, string how, bool fresh = false)
    {
        // a player sitting in its cockpit: the whole old body stays (held, in the new one's place) until its new body's
        // cockpit takes them (TickReseats). Not just their seat's grid: their hotbar still lists its guns, and a gun
        // removed under it crashed the game (19:32:48, the weapons' HUD read a deleted block)
        var held = Reseats.FirstOrDefault(r => r.Key == key && r.OldGrid != null && Live(r.OldGrid) && r.OldSeat?.Pilot == r.Pilot);
        if (held != null)
        {
            held.Kept = grids.Where(g => g != held.OldGrid && Live(g)).ToList();
            SeatHeld.Add(held.OldGrid);
            foreach (var g in held.Kept) SeatHeld.Add(g);
            // (held exactly where it stands until it goes: HoldKept)
            foreach (var g in grids) if (Live(g) && SeatHeld.Contains(g)) { StillGrid(g); HeldAt[g] = g.Data.GetWorldTransform(); }
            held.StoodAt = ServerClock.Elapsed.TotalSeconds;
            ModLog.Write($"grid npcs: a '{name}''s old body kept ({held.Kept.Count + 1} grid(s)) until its pilot is in the new one (their hotbar still lists its guns)");
        }
        else DeleteCaptured(server, grids);
        var row = Data.Humanoids.FirstOrDefault(h => h.Id == HumanoidId);
        if (row == null) { ModLog.Write("grid npcs: no gridbot humanoid row: the rebuilt bot can't be stood up"); return; }
        Humanoids.Showcase(row, at.Position, Vector3.Transform(Vector3.Forward, at.Orientation), Vector3.Transform(Vector3.Up, at.Orientation), key);
        ModLog.Write($"grid npcs: a {(fresh ? "pasted" : "powered-down")} '{name}' stands up: {design.Parts.Count} part(s), {design.Parts.Sum(p => p.Blocks.Count)} blocks + {design.Parts.Sum(p => p.Armor.Count)} armour ({how}): an NPC {(fresh ? "now" : "again")}");
        Notices.Enqueue($"'{Hud.Name(name)}' is an NPC {(fresh ? "now" : "again")}");
    }

    /// <summary>A player sitting in a powered-down body's seat as it is switched back on: kept seated through its
    /// reassembly, then moved into the same seat on its new body.</summary>
    sealed class Reseat
    {
        public Entity Pilot, OldGrid; public SeatComponent OldSeat, Target; public string Key, Name; public Body Body;
        public double Since, StoodAt = -1, StepAt, NextAt; public bool Cleared; public int Tries;
        public Keen.VRage.Library.Threading.Task<bool> Clear, Set; public bool Clearing, Setting;   // (the game's own tasks)
        public List<Entity> Kept;   // the old body's other grids, kept with their seat's
    }
    static readonly List<Reseat> Reseats = new();           // simulation thread
    static readonly HashSet<Entity> SeatHeld = new();       // their old bodies' grids, kept until the pilot is moved (simulation thread)
    static readonly List<(List<Entity> Grids, double At)> LateDeletes = new();   // an old body's other grids, a second after its seat's (simulation thread)

    /// <summary>Switched back on: a player (not an NPC) in a seat on its grids is noted, to keep them seated.</summary>
    static void NoteSeatedPilot(Session server, string key, string name, List<Entity> grids)
    {
        var ids = server.TryGet<INPCIdentityProvider>();
        foreach (var g in grids)
        {
            if (!Live(g)) continue;
            foreach (var blk in BlocksOf(g))
            {
                var seat = Find<SeatComponent>(blk);
                var who = seat?.Pilot;
                if (who == null || !Live(who) || (ids != null && ids.IsNPC(who))) continue;
                Reseats.Add(new Reseat { Pilot = who, OldSeat = seat, OldGrid = g, Key = key, Name = name, Since = ServerClock.Elapsed.TotalSeconds });
                ModLog.Write($"grid npcs: a powered-down '{name}' is switched back on with its pilot in its {(Find<CockpitComponent>(blk) != null ? "cockpit" : "seat")}: they stay in it as it reassembles, then sit in its new body's");
                return;
            }
        }
    }

    /// <summary>Server, every tick: each pilot kept seated, moved into their new body's seat once it is ready.</summary>
    static void TickReseats(Session server)
    {
        double now = ServerClock.Elapsed.TotalSeconds;
        for (int k = LateDeletes.Count - 1; k >= 0; k--)
        {
            if (now < LateDeletes[k].At) continue;
            var gone = LateDeletes[k].Grids;
            LateDeletes.RemoveAt(k);
            foreach (var g in gone) { SeatHeld.Remove(g); HeldAt.Remove(g); }
            DeleteCaptured(server, gone.Where(Live).ToList());
        }
        HoldKept();
        if (Reseats.Count == 0) return;
        for (int k = Reseats.Count - 1; k >= 0; k--)
        {
            var r = Reseats[k];
            string done;
            try { done = StepReseat(r, now); }
            catch (Exception e) { done = "couldn't be kept seated"; ModLog.Error("grid npc: moving its pilot into its new seat", e); }
            if (done == null) continue;
            Reseats.RemoveAt(k);
            // its old seat's grid goes now (its pilot moved out of it first: they aren't thrown out); the rest of the old
            // body a second later, its hotbar no longer theirs (its seat's grid was removed in the same tick its pilot
            // was set in the new seat, while the game's own messages about the two seats were still on their way to the
            // client; a seat with its pilot still in it is cleared first, and nothing of the old body goes until those
            // have landed)
            if (r.OldGrid != null && SeatHeld.Contains(r.OldGrid))
            {
                bool still = false;
                try { still = Live(r.OldGrid) && r.OldSeat != null && r.Pilot != null && r.OldSeat.Pilot == r.Pilot; } catch { }
                if (still) try { r.OldSeat.TryClearPilotAsync(); } catch (Exception e) { ModLog.Error("grid npc: clearing its old seat", e); }
                var all = new List<Entity> { r.OldGrid };
                if (r.Kept != null) all.AddRange(r.Kept);
                LateDeletes.Add((all, now + (still ? 2.0 : 1.0)));
            }
            else if (r.Kept != null && r.Kept.Count > 0) LateDeletes.Add((r.Kept, now + 1.0));
            ModLog.Write($"grid npcs: a switched-back-on '{r.Name}''s pilot {done}");
        }
    }

    /// <summary>One step of moving a pilot into their new seat; null: not yet (else how it ended).</summary>
    static string StepReseat(Reseat r, double now)
    {
        if (!Live(r.Pilot)) return "is gone";
        bool inOld = r.OldSeat != null && r.OldGrid != null && Live(r.OldGrid) && r.OldSeat.Pilot == r.Pilot;
        if (Assembling.Contains(r.OldGrid))   // flying together: they ride along in it (F gets them out, as ever)
            return inOld ? null : "got out while it reassembled";
        if (r.StoodAt < 0)   // it stood up without keeping their seat (they had got out, or it never flew together)
            return now - r.Since > 60 || !inOld ? "was left where they were" : null;
        if (!r.Cleared && !inOld) return "got out on their own";
        if (r.Setting)
        {
            if (!r.Set.IsCompleted) return now - r.StepAt > 5 ? "couldn't be seated in its new body (no answer)" : null;
            r.Setting = false;
            bool ok = false;
            try { r.Set.TryGetResult(out ok); } catch { ok = false; }
            if (ok) return "sits in its new body's seat (F gets them out, as ever)";
            r.NextAt = now + 0.25;
            return ++r.Tries > 20 ? "couldn't be seated in its new body" : null;
        }
        if (r.Clearing)
        {
            if (!r.Clear.IsCompleted) return now - r.StepAt > 5 ? "couldn't be moved out of its old seat" : null;
            r.Clearing = false;
        }
        if (now < r.NextAt) return null;
        var b = r.Body;
        if (b == null || !b.Ready || b.Seat == null || b.Grids == null)
            return now - r.StoodAt > 15 ? "was left in its old seat's place (its new body has no seat ready)" : null;
        // the seat on its new body where theirs was (nearest it), else its cockpit
        SeatComponent seat = r.Cleared ? r.Target : null;   // (picked before they left the old one)
        if (seat == null && inOld)
        {
            var was = r.OldSeat.Entity.Data.GetWorldTransform().Position;
            double best = 3.0 * 3.0;
            for (int i = 0; i < b.Grids.Length; i++)
            {
                if (b.Detached[i] || !Live(b.Grids[i])) continue;
                foreach (var blk in BlocksOf(b.Grids[i]))
                {
                    var s = Find<SeatComponent>(blk);
                    if (s == null) continue;
                    double d = (blk.Data.GetWorldTransform().Position - was).LengthSquared();
                    if (d < best) { best = d; seat = s; }
                }
            }
        }
        seat ??= b.Seat;
        r.Target = seat;
        if (seat.Pilot == r.Pilot) return "sits in its new body's seat (F gets them out, as ever)";
        if (seat.Pilot != null) return "found its new body's seat taken";
        // not out of the old one until the new one can take them (its power and its block come up a moment after it spawns)
        if (!seat.CanSeat(r.Pilot)) { r.NextAt = now + 0.25; return now - r.StoodAt > 15 ? "couldn't be seated (its new body's seat isn't ready)" : null; }
        if (!r.Cleared)
        {
            r.Cleared = true; r.StepAt = now;
            r.Clear = r.OldSeat.TryClearPilotAsync(); r.Clearing = true;
            if (!r.Clear.IsCompleted) return null;
            r.Clearing = false;
        }
        r.StepAt = now;
        r.Set = seat.TrySetPilotAsync(r.Pilot); r.Setting = true;
        return null;
    }

    static void Release(Body b, double now)
    {
        b.Released = true; b.DiedAt = now;
        Shielded.TryRemove(b.Npc, out _);
        foreach (var arm in b.GunArms) foreach (var (w, _) in arm.Weapons) try { if (w.Entity?.Scene != null) w.IsShooting = false; } catch { }
        StopBodyGuns(b);
        ToolsOff(b);
        BladesOff(b);   // (its Energy Blades the mod switched on: GridNpcMelee.cs)
        if (b.Rifle != null) RifleTriggers.TryRemove(b.Rifle, out _);
        Views.TryRemove(b.Npc, out _); SeatGrids.TryRemove(b.Npc, out _); PilotedSeats.TryRemove(b.Npc, out _);
        try { DropWalkGroup(b); } catch { }   // (a wreck: its pieces hit each other as they fall)
        // nothing on it acts any more: its thrusters and gyroscopes off (a wreck torso's thrusters and their dampeners
        // lifted it off the floor and burned what was round it: GridNpcSteady.cs)
        int off = 0;
        try { off = WreckOff(b.Grids ?? Array.Empty<Entity>()); } catch { }
        foreach (var g in b.Grids ?? Array.Empty<Entity>())
            SimulateAgain(g);   // the game simulates it again: it falls
        try { WreckFeet(b); } catch { }   // (destroyed: one foot's landing gear locks by itself: GridNpcTies.cs)
        // its main grid named a wreck: a body no more
        try { if (Live(b.Main)) b.Main.TryGet<CubeGridComponent>().DisplayName = new Keen.VRage.Library.Localization.LocalizableText(RigNameOf(b) + JobSuffix(b) + WreckSuffix); } catch { }
        ModLog.Write($"grid npcs: a '{b.Design.Name}' is down; its body falls (a wreck now: never an NPC again by itself{(off > 0 ? $"; its {off} thruster(s) and gyroscope(s) switched off" : "")})");
    }

    static System.Reflection.FieldInfo _forCloseRef;
    static System.Reflection.FieldInfo ForClose => _forCloseRef ??= HarmonyLib.AccessTools.Field(typeof(Session), "EntitiesForClose");
    static System.Reflection.FieldInfo _pendingForCloseRef;
    static System.Reflection.FieldInfo PendingForClose => _pendingForCloseRef ??= HarmonyLib.AccessTools.Field(typeof(Session), "PendingEntitiesForClose");

    /// <summary>
    /// Is this entity still a live part of the world: in its scene, not destroyed (a grid the game already took apart, its
    /// blocks shot away, can still point at its scene) and not on its way out? Removing anything else again trips the
    /// game's bookkeeping, or worse.
    /// </summary>
    /// <summary>In the world and not destroyed (a grid taken apart by damage can still point at its scene; its slot then
    /// no longer holds it, which IsEntityAlive sees without throwing).</summary>
    static bool Live(Entity e)
    {
        if (e == null) return false;
        var scene = e.Scene;
        return scene != null && Keen.VRage.DCS.Signals.EntityInternalSignalsApi.Constructed(e) && scene.IsEntityAlive(e.DEntity);
    }

    /// <summary>
    /// This entity and all it hangs from (a block: its grid) are live. Reading a world transform walks up to them, and one
    /// destroyed above it throws (a NullReferenceException, ~175 ms in SE2): a mech's arm gun, its arm shot up, threw
    /// every frame for 24 s (~5 fps) until the arm came off.
    /// </summary>
    static bool LiveChain(Entity e)
    {
        for (int k = 0; e != null && k < 8; k++)
        {
            if (!Live(e)) return false;
            e = e.TryGet<HierarchyComponent>()?.Parent;
        }
        return true;
    }

    static bool Alive(Session server, Entity e)
    {
        try
        {
            if (e == null || e.Scene == null || !Keen.VRage.DCS.Signals.EntityInternalSignalsApi.Constructed(e)) return false;
            if (IsClosing(server, e)) return false;
            return !(e.Scene.EntitySerializer?.EntitiesInDestruction?.ContainsKey(e) ?? false);
        }
        catch { return false; }
    }

    /// <summary>Is the game already removing this entity (destroyed, or deleted earlier)? Deleting it again trips its bookkeeping.</summary>
    static bool IsClosing(Session server, Entity e)
    {
        try
        {
            return (ForClose?.GetValue(server) is HashSet<Entity> a && a.Contains(e)) ||
                   (PendingForClose?.GetValue(server) is HashSet<Entity> b && b.Contains(e));
        }
        catch { return false; }
    }

    /// <summary>
    /// A body is taken away the gentle way: its hinges and rotors are let go first (the game's own disconnect, which
    /// removes their physics constraints), then its grids are removed one at a time, hands and feet first, each well after
    /// the one before is gone. Removing linked grids together can leave the physics engine a constraint to a body that
    /// is already gone (a crash).
    /// </summary>
    static void DeleteBody(Session server, Body b)
    {
        if (b.Rifle != null) RifleTriggers.TryRemove(b.Rifle, out _);
        Views.TryRemove(b.Npc, out _); SeatGrids.TryRemove(b.Npc, out _); PilotedSeats.TryRemove(b.Npc, out _);
        Shielded.TryRemove(b.Npc, out _);
        Anims.TryRemove(b.Npc, out _);
        int freed = 0;
        foreach (var j in b.Joints ?? Array.Empty<MechanicalBlockComponent>())
        {
            try
            {
                if (j == null || !Alive(server, j.Entity) || !j.IsConnected || !Alive(server, j.ConnectedEntity)) continue;
                if (j.TryDisconnect(j.ConnectedEntity)) freed++;
            }
            catch (Exception e) { ModLog.Error("letting go of a grid npc joint", e); }
        }
        var grids = b.Grids ?? Array.Empty<Entity>();
        // its landing gears and connectors let go too (a wreck's foot locks by itself): a grid is never removed while it
        // shares a motion with another (RemoveDying waits for it)
        foreach (var g in grids) try { if (Live(g)) LetGoGrid(g); } catch { }
        long due = _frame + 30;   // half a second for the joints to let go
        for (int i = grids.Length - 1; i >= 0; i--) { Dying.Add((grids[i], due)); due += 12; }
        ModLog.Write($"grid npcs: clearing a '{b.Design.Name}' wreck: {freed} joint(s) let go, {grids.Length} grid(s) to remove one by one");
        b.Grids = null;
    }

    static readonly Dictionary<Entity, int> DyingWaits = new();

    /// <summary>A grid to remove at a frame, in its place among the others (RemoveDying takes the first when it is due).</summary>
    static void DyingAdd(Entity g, long due)
    {
        int at = Dying.FindIndex(d => d.due > due);
        if (at < 0) Dying.Add((g, due)); else Dying.Insert(at, (g, due));
    }

    /// <summary>One wreck grid at most per tick, when its turn has come (and only if the game isn't removing it already).</summary>
    static void RemoveDying(Session server)
    {
        if (Dying.Count == 0 || Dying[0].due > _frame) return;
        var (g, _) = Dying[0];
        Dying.RemoveAt(0);
        // still in a shared motion (a gear of it locked, or another's onto it): let go again, its turn a little later
        // (two seconds at most: a lock that can't let go, unpowered, is the game's to break as its grid goes)
        try
        {
            if (Live(g) && InGroup(g))
            {
                DyingWaits.TryGetValue(g, out int waited);
                if (waited < 20) { DyingWaits[g] = waited + 1; LetGoGrid(g); Dying.Insert(0, (g, _frame + 6)); return; }
            }
        }
        catch { }
        DyingWaits.Remove(g);
        try { if (Live(g)) { int nb = g.TryGet<HierarchyComponent>()?.Children?.Count ?? 0; if (nb >= 500) TickWatch.Note($"removing '{g.TryGet<CubeGridComponent>()?.DisplayName}' ({nb} entities)"); } } catch { }
        BodyGrids.Remove(g);
        OwnLayers.Remove(g);
        GkGrids.Remove(g);
        Unpin(g);
        try { if (Alive(server, g)) server.TryGet<IEntitySpawner>()?.DeleteEntity(g); }
        catch (NullReferenceException) { }
        catch (Exception e) { ModLog.Error("removing a grid npc wreck grid", e); }
    }

    // ================= client frame: draw and animate =================
    /// <summary>Client frame: announce captures (and stand the new NPC up in front of the camera), draw the puppets.</summary>
    public static void ClientTick(double now)
    {
        while (Notices.TryDequeue(out var note)) RoboBrain.Notify(note);
        while (Captured.TryDequeue(out var name))
        {
            RoboBrain.Notify($"'{Hud.Name(name)}' is an NPC now");
            var row = Data.Humanoids.FirstOrDefault(h => h.Id == HumanoidId);
            if (row != null && World.HasPlayer)
            {
                var up = World.Up;
                var fwd = World.CameraForward - up * Vector3.Dot(World.CameraForward, up);
                if (fwd.LengthSquared() < 1e-4f) fwd = Vector3.Cross(up, World.CameraRight);
                fwd = Vector3.Normalize(fwd);
                var spot = World.PlayerPos + (Vector3D)(fwd * 6f);
                // not inside another body: a step to the side at a time (a big body needs room)
                var side = Vector3.Normalize(Vector3.Cross(fwd, up));
                for (int k = 1; k <= 8 && Views.Values.Any(v => (v.Npc - spot).LengthSquared() < 8.0 * 8.0); k++)
                    spot = World.PlayerPos + (Vector3D)(fwd * 6f) + (Vector3D)(side * (8f * ((k + 1) / 2) * (k % 2 == 1 ? 1 : -1)));
                var ground = World.Ground(spot, up, 10, 20) ?? spot;
                Humanoids.Showcase(row, ground, -fwd, up, name);
            }
        }
        try { HideHeldTools(); } catch (Exception e) { if (!_hideLogged) { _hideLogged = true; ModLog.Error("hiding body NPC tools", e); } }
        try { ReadPilot(); } catch (Exception e) { if (!_pilotErrLogged) { _pilotErrLogged = true; ModLog.Error("reading a body's pilot", e); } }
        try { ReadParkKey(); } catch (Exception e) { if (!_parkErrLogged) { _parkErrLogged = true; ModLog.Error("reading the park key", e); } }
        try { ReadThrusterKey(); } catch (Exception e) { if (!_parkErrLogged) { _parkErrLogged = true; ModLog.Error("reading the thruster key", e); } }
        CaptureAnimations();
        try { PlayJointSounds(); } catch (Exception e) { if (!_jointErrLogged) { _jointErrLogged = true; ModLog.Error("grid npc: its joints' sounds (client)", e); } }
        try { DrawAssemblies(now); } catch (Exception e) { if (!_assemblyErrLogged) { _assemblyErrLogged = true; ModLog.Error("grid npc: reassembly arcs (client)", e); } }
        try { ShipWarp.DrawPortals(now); } catch (Exception e) { if (!_assemblyErrLogged) { _assemblyErrLogged = true; ModLog.Error("grid warp: its portals (client)", e); } }   // (grids warped: ShipWarp.PortalTick)
        if (World.Render == null) return;
        foreach (var kv in Puppets)
        {
            var p = kv.Value;
            try { if (!Draw(p, now)) { Dispose(p); Puppets.TryRemove(kv.Key, out _); } }
            catch (Exception e) { ModLog.Error("grid npc draw", e); Dispose(p); Puppets.TryRemove(kv.Key, out _); }
        }
    }

    /// <summary>World closed: forget every puppet (the render entities go with the world's renderer).</summary>
    public static void Clear()
    {
        _clearBodies = true;
        RigLink.Latest = new RigSnapshot(); RigLink.SelectedId = 0; RigLink.Holo = null; RigStage.Forget(); HoloCache.Clear(); GkSpares.Clear();   // (the rig editor shows nothing of the world that closed)
        ForgetPlaces();
        try { SavePuppetGaits(); } catch { }   // (the puppet's steps learned in this world: kept, GridNpcGaitStore.cs)
        while (ThrusterSwitches.TryDequeue(out _)) { }
        _localPilotKey = null; _seatMatch = null;
        ClearAssemblies();
        foreach (var p in Puppets.Values) Dispose(p);
        Puppets.Clear();
        while (Captured.TryDequeue(out _)) { }
    }

    static void Dispose(Puppet p)
    {
        try { if (p.Renderers != null) foreach (var r in p.Renderers) r.Dispose(); } catch { }
        try { if (p.Sectors != null) foreach (var s in p.Sectors) s.Dispose(); } catch { }
        try { if (p.SectorData != null) foreach (var s in p.SectorData) s.Dispose(); } catch { }
        p.Sectors = null; p.SectorData = null;
        try { if (p.Roots != null) foreach (var r in p.Roots) r.Dispose(); } catch { }
        p.Renderers = null; p.Roots = null;
    }

    /// <summary>One frame of one puppet. False when it is finished (gone, or long dead).</summary>
    static bool Draw(Puppet p, double now)
    {
        WorldTransform at; bool alive, gone;
        double speed;
        lock (p.Gate) { at = p.At; alive = p.Alive; gone = p.Gone; speed = p.Speed; }
        if (gone) return false;
        if (p.Failed) return true;
        var d = p.Design;
        if (p.Roots == null && !Build(p, at)) { p.Failed = true; return true; }

        double dt = p.LastT > 0 ? Math.Clamp(now - p.LastT, 0, 0.1) : 0;
        p.LastT = now;
        Stride(ref p.Phase, ref p.Amp, speed, dt, d.Parts, d.Height, alive);
        if (!alive && p.DiedAt < 0) p.DiedAt = now;
        if (p.DiedAt >= 0 && now - p.DiedAt > 8) return false;

        double fall = p.DiedAt >= 0 ? Math.Clamp((now - p.DiedAt) / 0.8, 0, 1) : 0;
        var pose = Pose(d.Parts, p.RestM, p.Sign, p.Phase, p.Amp, fall, now);
        for (int i = 0; i < pose.Length; i++) p.Roots[i].UpdateTransform(pose[i] * at);
        return true;
    }

    /// <summary>
    /// Every part's place relative to the NPC now: its rest place turned about its own joint by the walk cycle, after
    /// its parent's turn. fall (0..1): the whole body tipping over backwards about its feet.
    /// </summary>
    static RelativeTransform[] Pose(IList<PartRec> parts, Matrix[] restM, float[] sign, double phase, double amp, double fall, double now,
        List<ArmAim> aims = null, float drop = 0, AnimFrame anim = null)
    {
        var m = PoseM(parts, restM, sign, phase, amp, fall, now, aims, drop, anim, null);
        var pose = new RelativeTransform[parts.Count];
        for (int i = 0; i < m.Length; i++)
            pose[i] = new RelativeTransform(m[i].Translation, Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(m[i])));
        return pose;
    }

    static RelativeTransform[] Transforms(Matrix[] m)
    {
        var pose = new RelativeTransform[m.Length];
        for (int i = 0; i < m.Length; i++)
            pose[i] = new RelativeTransform(m[i].Translation, Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(m[i])));
        return pose;
    }

    /// <summary>
    /// The body never stands in its own NPC: the NPC is a small character between its feet, and a block moved into it
    /// shoves it (and the body follows it: faster and faster). Whatever the pose (the game's walk, a fall, lying on the
    /// ground), if a block low enough to touch it comes within 0.75 m of it, the whole body slides aside just enough;
    /// when the way is clear it drifts back over it.
    /// </summary>
    /// <summary>Does its NPC pass through its own grids (in its collision group, or the bodies on the ghost layer)?</summary>
    static bool NpcPassesThrough(Body b)
    {
        if (!WalkCollides) return GhostBodies;
        try { return b.CollisionGroup != 0 && Live(b.Npc) && b.Npc.Data.TryGet<GroupCollisionFilterData>(out var f) && f.SystemGroupId == b.CollisionGroup; }
        catch { return false; }
    }

    static void KeepClear(Body b, Matrix[] pm, double dt)
    {
        const float R = 0.75f, H = 2.4f;
        b.PartPoints ??= b.Parts.Select(pt => Points(pt).ToArray()).ToArray();
        var off = b.ClearOffset * MathF.Max(0, 1 - (float)dt * 0.5f);   // drifting back
        var push = Vector3.Zero;
        // (its NPC passing through its own body, nothing shoves it: a body of any shape, low over its NPC, stays on it)
        bool through = NpcPassesThrough(b);
        for (int i = 0; i < pm.Length && !through; i++)
        {
            if (b.Detached[i]) continue;
            foreach (var pt in b.PartPoints[i])
            {
                var w = Vector3.Transform(pt, pm[i]);
                if (w.Y > H || w.Y < -1f) continue;
                float x = w.X + off.X, z = w.Z + off.Z, d = MathF.Sqrt(x * x + z * z);
                if (d >= R) continue;
                var dir = d > 1e-3f ? new Vector3(x / d, 0, z / d) : Vector3.Right;
                push += dir * (R - d);
            }
        }
        if (push.LengthSquared() > 1e-6f)
        {
            float len = push.Length();
            off += push / len * MathF.Min(len, 0.5f);   // at most half a metre a tick
        }
        b.ClearOffset = off;

        // and nothing below the ground the NPC stands on: the game's leg animations, made this big, can reach below it,
        // and a grid swept into the ground at that speed breaks. The body rises just enough.
        float low = float.MaxValue;
        for (int i = 0; i < pm.Length; i++)
        {
            if (b.Detached[i]) continue;
            foreach (var pt in b.PartPoints[i]) low = MathF.Min(low, Vector3.Transform(pt, pm[i]).Y);
        }
        float lift = low < 0.1f && low > -50f ? 0.1f - low : 0;
        var move = new Vector3(off.X, lift, off.Z);
        if (move.LengthSquared() < 1e-8f) return;
        for (int i = 0; i < pm.Length; i++) pm[i].Translation += move;
    }

    /// <summary>
    /// A body's free arms in motion: each upper arm on a spring toward its swing, each forearm a damped pendulum on
    /// its elbow driven by the upper arm's turning. Kept per body (its RestM), stepped once per moment.
    /// </summary>
    sealed class ArmSway
    {
        public readonly float[] A, V, Acc, Env; public readonly double[] T; readonly float _sc;
        public ArmSway(int n, float hip)
        {
            A = new float[n]; V = new float[n]; Acc = new float[n]; Env = new float[n]; T = new double[n];
            Array.Fill(T, -1);
            _sc = MathF.Sqrt(MathF.Max(0.6f, hip / 0.9f));   // a bigger body's arms swing slower (a longer pendulum)
        }

        /// <summary>The upper arm's swing now, following s a beat behind; its turning (Acc) drives the forearm.</summary>
        public float Shoulder(int i, float s, float legAbs, double now)
        {
            double dt = now - T[i];
            if (T[i] < 0 || dt > 0.3 || dt < 0) { A[i] = s; V[i] = 0; Acc[i] = 0; Env[i] = legAbs; T[i] = now; return s; }
            if (dt < 1e-5) return A[i];
            float w = 13f / _sc, z = 0.5f;
            Step(i, dt, (a, v) => w * w * (s - a) - 2 * z * w * v, -3f, 3f);
            Env[i] += (legAbs - Env[i]) * MathF.Min(1f, (float)dt * 1.5f);
            T[i] = now;
            return A[i];
        }

        /// <summary>The elbow's bend now: toward target, the forearm trailing the upper arm's turning (shoulderAcc).</summary>
        public float Elbow(int i, float target, float shoulderAcc, double now)
        {
            double dt = now - T[i];
            if (T[i] < 0 || dt > 0.3 || dt < 0) { A[i] = target; V[i] = 0; Acc[i] = 0; T[i] = now; return target; }
            if (dt < 1e-5) return A[i];
            float w = 7.5f / _sc, z = 0.3f, k = 0.6f;
            Step(i, dt, (a, v) => w * w * (target - a) - 2 * z * w * v - k * shoulderAcc, 0.03f, 2.0f);
            T[i] = now;
            return A[i];
        }

        void Step(int i, double dt, Func<float, float, float> acc, float lo, float hi)
        {
            int n = Math.Clamp((int)Math.Ceiling(dt * 120), 1, 40);
            float h = (float)dt / n, a = A[i], v = V[i], ac = 0;
            for (int s = 0; s < n; s++)
            {
                ac = acc(a, v); v += ac * h; a += v * h;
                if (a < lo) { a = lo; if (v < 0) v = 0; } else if (a > hi) { a = hi; if (v > 0) v = 0; }
            }
            A[i] = a; V[i] = v; Acc[i] = ac;
        }
    }
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Matrix[], ArmSway> Sways = new();

    /// <summary>Every part's place relative to the NPC now, as a matrix (design space).</summary>
    static Matrix[] PoseM(IList<PartRec> parts, Matrix[] restM, float[] sign, double phase, double amp, double fall, double now,
        List<ArmAim> aims = null, float drop = 0, AnimFrame anim = null, Vector3? look = null,
        float twist = 0, Vector3? waist = null, bool[] boundary = null, FlightPose fly = null)
    {
        var delta = new Matrix[parts.Count];
        if (parts.Count > 0 && parts[0].ArmJoint < 0) ArmJoints(parts);   // (which of each arm's joints is its shoulder, which its elbow)
        // two or more legs on a side: its own gait (GridNpcLegs.cs), not its NPC's two legs
        var legPlan = LegPlans.TryGetValue(restM, out var lpFound) ? lpFound : null;
        // the player's own animations, or the rig editor's pose (GridNpcRig.cs): over the dynamic pose, part by part
        RigNows.TryGetValue(restM, out var rigNow);
        int headFlipAt = rigNow != null && MathF.Abs(rigNow.HeadFlip) > 1e-4f ? HeadRootOf(parts) : -1;
        // the torso turned on its waist (about the vertical through it); the hips below turned back, so the legs don't
        Matrix? tw = null, twBack = null;
        if (waist.HasValue && boundary != null && MathF.Abs(twist) > 1e-4f)
        {
            var w = waist.Value;
            tw = Matrix.CreateTranslation(-w) * Matrix.CreateRotationY(twist) * Matrix.CreateTranslation(w);
            twBack = Matrix.CreateTranslation(-w) * Matrix.CreateRotationY(-twist) * Matrix.CreateTranslation(w);
        }
        var pose = new Matrix[parts.Count];
        for (int i = 0; i < parts.Count; i++)
        {
            var part = parts[i];
            Matrix own = Matrix.Identity;
            bool headLooks = false;
            ArmAim aim = null, hung = null, elbow = null, held = null;
            if (aims != null)
                foreach (var a in aims)
                {
                    if (a.Part == i) aim = a;
                    else if (a.Hang == i) hung = a;
                    else if (a.Elbow == i) elbow = a;
                    else if (a.Chain != null && a.Chain.Contains(i)) held = a;
                }
            if (hung != null && part.Pivot != null)
            {
                // a gun arm's upper arm hanging down beside the body, a little out (its forearm or its hand aims), swung
                // forward (about the body's side axis) as a gun held across its hand aims up
                var pv = Vec(part.Pivot);
                var hm = part.HangAxis != null ? Matrix.CreateFromAxisAngle(Vec(part.HangAxis), part.HangAngle) : Matrix.Identity;
                if (MathF.Abs(hung.Swing) > 1e-4f) hm *= Matrix.CreateRotationX(hung.Swing);
                own = Matrix.CreateTranslation(-pv) * hm * Matrix.CreateTranslation(pv);
            }
            else if (elbow != null && part.Pivot != null)
            {
                // its elbow, a little bent forward (as a free arm's)
                var pv = Vec(part.Pivot);
                if (part.BendAxis != null) own = Matrix.CreateTranslation(-pv) * Matrix.CreateFromAxisAngle(Vec(part.BendAxis), elbow.Bend) * Matrix.CreateTranslation(pv);
            }
            else if (aim != null && part.Parent >= 0 && part.Pivot != null)
            {
                // the joint that aims a gun arm (its shoulder; its elbow or wrist as above): turned from its ready pose so
                // its barrel points where the NPC aims (Dir, the NPC's frame), like a turret: about the body's vertical
                // first, then tipped up or down, so the gun stays as upright as it was (the shortest turn from rest to aim
                // rolls it over aiming high and across). The body's up and the aim as the part it hangs from sees them.
                var inv = Matrix.Invert(delta[part.Parent]);
                var t0 = Vector3.Normalize(Vector3.TransformNormal(aim.Dir, inv));
                var upL = Vector3.Normalize(Vector3.TransformNormal(Vector3.Up, inv));
                // (the player's "aim" clip on this arm: the joint turns from where the clip has it, and its barrel is where
                // the clip's own turns of what the joint carries put it, so however the arm is posed it still points on its
                // aim; a clip that brings the arm up first has it wholly on its aim only at its end: GridNpcFdk.cs)
                var ready = aim.Ready; var barrel = aim.Barrel0; float exact = 1f;
                if (rigNow != null) RigAimBase(rigNow, parts, aim, i, ref ready, ref barrel, ref exact);
                var b0 = Vector3.Normalize(Vector3.TransformNormal(barrel, ready));
                var pivot = Vec(part.Pivot);
                var onAim = TurretTurn(b0, t0, upL);
                if (exact < 0.999f) onAim = Matrix.CreateFromQuaternion(Quaternion.Slerp(Quaternion.Identity, Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(onAim)), exact));
                own = Matrix.CreateTranslation(-pivot) * ready * onAim * Matrix.CreateTranslation(pivot);
            }
            else if (held != null)
            {
                // the rest of a gun arm holds still: the joint that aims it carries it
            }
            else if (part.Parent < 0)
            {
                float hip = HipHeight(parts);
                if (legPlan != null) { }   // (on its own gait the body glides level: a person's hips' rise and dip isn't its)
                else if (anim != null)
                {
                    // the body rises and dips as the NPC's own pelvis does, scaled up to the body's size
                    if (hip > 0 && anim.SkelHip > 1e-4f) own = Matrix.CreateTranslation(0, anim.RootDy * hip / anim.SkelHip, 0);
                }
                // the hips dip as the legs spread (a straight leg reaching forward or back is shorter, upright), so the
                // standing foot stays on the ground
                else if (hip > 0 && amp > 0)
                {
                    float th = (float)(HipSwing * amp * Math.Sin(phase));
                    own = Matrix.CreateTranslation(0, -hip * (1 - MathF.Cos(th)), 0);
                }
                // falling: down by drop (to the ground, legs gone), tipping over backwards onto its back
                if (fall > 0) own = own * Matrix.CreateTranslation(0, -drop * (float)Math.Min(1, fall * 1.6), 0) * Matrix.CreateFromAxisAngle(Vector3.Right, (float)(fall * fall) * MathF.PI * 0.46f);
                if (tw.HasValue) own = tw.Value * own;
            }
            else if (fly != null && FlightTurn(part, sign[i], fly) is Matrix flying)
            {
                // in flight: its legs swung and bent as they hang under it, its free arms swung (GridNpcFlight.cs)
                own = flying;
            }
            else if (part.Limb == "arm" && part.Pivot != null && part.Axis != null && (part.ArmJoint == 1 || part.ArmJoint == 2))
            {
                // an arm with no weapon swings opposite its own side's leg: with the game's own walk (the thigh's swing
                // in the NPC's animation), else the mod's walk cycle; a slow sway on top, so it is never stock-still
                bool right = part.Pivot[0] > 0;
                float idle = 0.06f * MathF.Sin((float)now * 1.3f + (right ? 0 : 1.7f));
                // the swing: opposite this side's leg in the game's walk (else the mod's walk cycle), plus a slow sway
                float leg = anim != null && legPlan == null ? LegSwing(anim, right) : (float)(HipSwing * amp * Math.Sin(phase + (right ? Math.PI : 0)));
                var pivot = Vec(part.Pivot);
                // The upper arm follows its swing a beat behind the legs, on a spring; the forearm hangs from the elbow
                // as a damped pendulum, so it lags and whips as the upper arm turns about, bent more on the forward swing
                // and in a run. Bigger bodies swing slower. (Sampled poses, now 0, take the plain swing.)
                var sw = now > 0 ? Sways.GetValue(restM, _ => new ArmSway(parts.Count, HipHeight(parts))) : null;
                if (part.ArmJoint == 1)
                {
                    // hanging down (turned from how it was built), swinging forward and back about the body's side axis
                    float s = -1.0f * leg + idle;
                    if (sw != null) s = sw.Shoulder(i, s, MathF.Abs(leg), now);
                    var hang = part.HangAxis != null ? Matrix.CreateFromAxisAngle(Vec(part.HangAxis), part.HangAngle) : Matrix.Identity;
                    own = Matrix.CreateTranslation(-pivot) * hang * Matrix.CreateRotationX(s) * Matrix.CreateTranslation(pivot);
                }
                else
                {
                    // the elbow: a little bent, more on the forward swing and in a run, swaying behind the upper arm
                    int up = part.Parent;
                    while (up >= 0 && parts[up].ArmJoint != 1) up = parts[up].Parent;
                    float sA = -leg, sAcc = 0, env = MathF.Abs(leg);
                    if (sw != null && up >= 0 && sw.T[up] >= 0) { sA = sw.A[up]; sAcc = sw.Acc[up]; env = sw.Env[up]; }
                    float target = 0.2f + 0.7f * env + 0.4f * MathF.Max(0f, sA) + idle * 0.5f;
                    float bend = sw != null ? sw.Elbow(i, target, sAcc, now) : target;
                    var axis = part.BendAxis != null ? Vec(part.BendAxis) : Vector3.Right;
                    own = Matrix.CreateTranslation(-pivot) * Matrix.CreateFromAxisAngle(axis, bend) * Matrix.CreateTranslation(pivot);
                }
            }
            else if (look.HasValue && part.Limb == "head" && part.Depth == 1 && part.Pivot != null)
            {
                // the head looks at what the NPC is shooting at: turned (within a neck's reach) and tipped up or down
                // (seen from the torso, as it is turned now)
                var l = Vector3.TransformNormal(look.Value, Matrix.Invert(delta[part.Parent]));
                l = l.LengthSquared() > 1e-6f ? Vector3.Normalize(l) : Vector3.Forward;
                var h = new Vector3(l.X, 0, l.Z);
                float yaw = h.LengthSquared() > 1e-6f ? MathF.Atan2(-h.X, -h.Z) : 0;
                yaw = Math.Clamp(yaw, -1.4f, 1.4f);
                float pitch = Math.Clamp(MathF.Asin(Math.Clamp(l.Y, -1f, 1f)), -0.7f, 0.7f);
                var pivot = Vec(part.Pivot);
                // (Head: Custom: a head joint its clip drives takes the look's same turn away: GridNpcRig.cs)
                bool yawOn = true, pitchOn = true;
                if (rigNow != null) { RigHeadTakes(rigNow, parts, i, ref yawOn, ref pitchOn); headLooks = true; }
                own = Matrix.CreateTranslation(-pivot) * (pitchOn ? Matrix.CreateRotationX(pitch) : Matrix.Identity) * (yawOn ? Matrix.CreateRotationY(yaw) : Matrix.Identity) * Matrix.CreateTranslation(pivot);
            }
            else if (legPlan != null && part.Limb == "leg" && legPlan.Root[i] >= 0)
            {
                // a leg of a body with two or more on a side: its own gait (its legs clear of each other)
                own = LegTurn(legPlan, parts, sign, i, phase, amp);
            }
            else if (anim != null && part.Pivot != null && Retarget(part, anim) is Matrix turn)
            {
                // head and legs: turned at their joint the way the matching bone of the NPC's animated skeleton is turned
                var pivot = Vec(part.Pivot);
                own = Matrix.CreateTranslation(-pivot) * turn * Matrix.CreateTranslation(pivot);
            }
            else
            {
                // (an arm's other joints, between its shoulder and its elbow or below it: as they are; they don't swing)
                float angle = part.Limb == "arm" && part.ArmJoint == 0 ? 0f : Angle(part, phase, amp, now) * sign[i];
                if (angle != 0)
                {
                    var pivot = Vec(part.Pivot);
                    own = Matrix.CreateTranslation(-pivot) * Matrix.CreateFromAxisAngle(Vec(part.Axis), angle) * Matrix.CreateTranslation(pivot);
                }
            }
            if (rigNow != null) own = RigOwn(rigNow, i, part, own, aim != null || hung != null || elbow != null || held != null, aim != null, headLooks);
            if (rigNow?.SwingW != null) own = RigSwingOwn(rigNow, i, part, own, aim != null || hung != null || elbow != null || held != null);   // (a swing clip playing over it: GridNpcMelee.cs)
            if (i == headFlipAt) own *= HeadFlipM(part, rigNow.HeadFlip);   // (its state plays with its head turned round: GridNpcFlip.cs)
            // (its C.O.M, a part the player made the one that stays put: the body is set back by what the rig turns between
            // that part and it, so that part keeps its place and the rest moves round it: GridNpcFdk.cs)
            if (rigNow != null && part.Parent < 0 && rigNow.Com > 0) own = RigComBack(rigNow, parts) * own;
            if (twBack.HasValue && boundary[i]) own = own * twBack.Value;
            delta[i] = part.Parent < 0 ? own : own * delta[part.Parent];
            pose[i] = restM[i] * delta[i];
        }
        return pose;
    }

    const float MaxLegYaw = 1.0f;   // how far its legs turn toward where it walks (~57 degrees each way)

    /// <summary>Its hips and legs turned about the vertical (+ to the left): about its waist, else each leg about its hip.</summary>
    static void TurnLegs(Body b, Matrix[] pm, float yaw)
    {
        if (b.WaistAt.HasValue && b.Lower != null)
        {
            var wv = b.WaistAt.Value;
            var tw = Matrix.CreateTranslation(-wv) * Matrix.CreateRotationY(yaw) * Matrix.CreateTranslation(wv);
            for (int i = 0; i < pm.Length && i < b.Lower.Length; i++) if (b.Lower[i]) pm[i] *= tw;
            return;
        }
        for (int i = 0; i < pm.Length && i < b.Parts.Length; i++)
        {
            if (b.Parts[i].Limb != "leg" || b.Detached[i]) continue;
            int hip = i;
            while (hip >= 0 && b.Parts[hip].Depth > 1 && b.Parts[hip].Limb == "leg") hip = b.Parts[hip].Parent;
            if (hip < 0 || b.Parts[hip].Limb != "leg" || b.Parts[hip].Pivot == null) continue;
            var hp = Vector3.Transform(Vec(b.Parts[hip].Pivot), Matrix.Invert(b.RestM[hip]) * pm[hip]);   // (its hip as posed)
            pm[i] *= Matrix.CreateTranslation(-hp) * Matrix.CreateRotationY(yaw) * Matrix.CreateTranslation(hp);
        }
    }

    /// <summary>Between two part poses (rigid): turned and moved part of the way from a to c.</summary>
    static Matrix BlendPose(Matrix a, Matrix c, float t)
    {
        var qa = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(a));
        var qc = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(c));
        var q = Quaternion.Normalize(Quaternion.Slerp(qa, qc, t));
        var p = a.Translation + (c.Translation - a.Translation) * t;
        return Matrix.CreateFromQuaternion(q) * Matrix.CreateTranslation(p);
    }

    /// <summary>
    /// The turn that brings b0 round to t0 like a turret: about `up` first, then tipped up or down, so what it carries
    /// stays as upright as it was. Straight up or down (no way round to speak of): the shortest turn.
    /// </summary>
    static Matrix TurretTurn(Vector3 b0, Vector3 t0, Vector3 up)
    {
        var bh = b0 - up * Vector3.Dot(b0, up); var th = t0 - up * Vector3.Dot(t0, up);
        if (bh.LengthSquared() > 0.01f && th.LengthSquared() > 0.01f)
        {
            bh = Vector3.Normalize(bh); th = Vector3.Normalize(th);
            float yaw = MathF.Atan2(Vector3.Dot(up, Vector3.Cross(bh, th)), Vector3.Dot(bh, th));
            var ry = Matrix.CreateFromAxisAngle(up, yaw);
            var b1 = Vector3.Normalize(Vector3.TransformNormal(b0, ry));
            var pa = Vector3.Cross(b1, t0);   // level: b1 and t0 face the same way round
            float ps = pa.Length(), pc = Vector3.Dot(b1, t0);
            return ps > 1e-4f ? ry * Matrix.CreateFromAxisAngle(pa / ps, MathF.Atan2(ps, pc)) : ry;
        }
        var axis = Vector3.Cross(b0, t0);
        float sin = axis.Length(), cos = Vector3.Dot(b0, t0);
        return sin > 1e-4f ? Matrix.CreateFromAxisAngle(axis / sin, MathF.Atan2(sin, cos)) : Matrix.Identity;
    }

    /// <summary>
    /// A gun arm's ready pose at the joint that aims it: the turn (from rest, in the frame of the part it hangs from as
    /// the rest of the arm is posed then: `frame`) that points its barrel ahead, turned about the barrel so what the joint
    /// carries (`reach`, from the joint) lies as near as can be to `prefer` (that frame too): a gun held across the hand
    /// below the wrist, in line with the arm, not out to the side. A gun along the arm: no difference (just the turret's).
    /// </summary>
    const float SteepBarrel = 0.25f;   // (its level part squared: under this, a barrel is within 60 degrees of straight up or down)

    /// <summary>The turn that points a barrel ahead: like a turret's (about the vertical, then tipped) for one near
    /// level; for one that hangs or stands steeply, the shortest turn, raised in its own plane (a turret's turn from
    /// there goes by the little it is off the vertical: any way round).</summary>
    static Matrix AheadTurn(Vector3 b0, Vector3 f, Vector3 up)
    {
        var bh = b0 - up * Vector3.Dot(b0, up);
        if (bh.LengthSquared() >= SteepBarrel) return TurretTurn(b0, f, up);
        var axis = Vector3.Cross(b0, f);
        float sin = axis.Length(), cos = Vector3.Dot(b0, f);
        return sin > 1e-4f ? Matrix.CreateFromAxisAngle(axis / sin, MathF.Atan2(sin, cos)) : Matrix.Identity;
    }

    static Matrix ReadyTurn(Vector3 barrel0, Vector3 reach, Vector3 prefer, Matrix frame)
    {
        var inv = Matrix.Invert(frame);
        var f = Vector3.Normalize(Vector3.TransformNormal(Vector3.Forward, inv));
        var up = Vector3.Normalize(Vector3.TransformNormal(Vector3.Up, inv));
        var turn = AheadTurn(Vector3.Normalize(barrel0), f, up);
        if (reach.LengthSquared() < 1e-6f || prefer.LengthSquared() < 1e-6f) return turn;
        var r = Vector3.Normalize(Vector3.TransformNormal(reach, turn));
        var a = r - f * Vector3.Dot(r, f);
        var p = Vector3.Normalize(prefer); p -= f * Vector3.Dot(p, f);
        float la = a.Length();
        if (la < 0.25f || p.Length() < 0.25f) return turn;
        float roll = MathF.Atan2(Vector3.Dot(f, Vector3.Cross(a, p)), Vector3.Dot(a, p));
        float weight = Math.Clamp((la - 0.25f) / 0.35f, 0f, 1f);   // (barely off the barrel's line: barely turned)
        return turn * Matrix.CreateFromAxisAngle(f, roll * weight);
    }

    // ================= retargeting: the NPC's own animated skeleton moves the head and legs =================
    // the bones used (the game's character rig): pelvis, each leg's hip/knee/ankle, chest and head
    static readonly string[] AnimBones = { "Root_M", "Hip_L", "Knee_L", "Ankle_L", "Hip_R", "Knee_R", "Ankle_R", "Chest_M", "Head1_M" };
    const int BRoot = 0, BChest = 7, BHead = 8;

    /// <summary>
    /// One frame of the NPC's animated skeleton: each bone's turn from its rest pose (model space = the NPC's own frame,
    /// the body's design frame), how far the pelvis rose or sank, and how high the rig's hips are at rest.
    /// </summary>
    sealed class AnimFrame { public Matrix[] D; public float RootDy, SkelHip; public double T; }

    /// <summary>One whole cycle of the NPC's gait (two steps): its frames and where in the cycle each falls (0..1).</summary>
    sealed class Gait { public float[] U; public AnimFrame[] F; public double Period, Speed; }   // (Speed: what it was recorded at)
    static readonly string[] GaitNames = { "walk", "run", "sprint" };
    static int GaitBandOf(double speed) => speed < 1.8 ? 0 : speed < 3.4 ? 1 : 2;
    /// <summary>Its gait band at a speed: walk, run or Shift run, split halfway between its own speeds (as fast as it
    /// moves now: a big body walks faster than a person runs).</summary>
    static int GaitBandOf(Body b, double speed) =>
        b.RunSpd <= 0f ? GaitBandOf(speed) : speed < (b.WalkSpd + b.RunSpd) * 0.5 ? 0 : speed < (b.RunSpd + Math.Max(b.RunSpd, b.TopSpeed)) * 0.5 ? 1 : 2;

    /// <summary>
    /// Records the NPC's gait as it walks steadily: from one forward swing of its left thigh to the next (a whole cycle,
    /// two steps) is kept for the speed it moves at (walk, run, sprint), the latest one each.
    /// </summary>
    static void RecordGait(Body b, AnimFrame a)
    {
        float swing = LegSwing(a, false);
        int band = GaitBandOf(b, b.Speed);
        if (b.Speed < 0.5 || b.Legless || band != b.GaitBand || !b.AnimAhead)   // (its puppet walking plainly ahead only: not backing away, not sideways, not at an angle)
        {
            b.GaitRec.Clear(); b.GaitRecStart = -1; b.GaitBand = band; b.LastSwing = swing; b.GaitArmed = false;
            if (band >= 0 && band < b.GaitLastPeriod.Length) b.GaitLastPeriod[band] = 0;
            return;
        }
        // (a forward crossing counts only once the thigh has swung well back since the last one: a wobble at the crossing
        // isn't a new cycle. Whole cycles only: GridNpcGaitLearn.cs)
        if (swing < -GaitArmSwing) b.GaitArmed = true;
        bool crossed = b.GaitArmed && b.LastSwing < 0 && swing >= 0;
        b.LastSwing = swing;
        if (crossed)
        {
            b.GaitArmed = false;
            if (b.GaitRecStart >= 0 && b.GaitRec.Count >= 8 && b.GaitRec.Max(r => MathF.Abs(LegSwing(r.f, false))) > 0.1f)
            {
                var gait = WholeCycle(b, b.GaitRec, b.GaitRecStart, a, b.GaitRecSpeed, b.GaitOwn[band] ? b.Gaits[band] : null, ref b.GaitLastPeriod[band], GaitNames[band]);
                if (gait != null)
                {
                    bool first = b.Gaits[band] == null || !b.GaitOwn[band];
                    b.Gaits[band] = gait;
                    KeepPuppetGait(b, band, gait);   // (for every body, and the next world: GridNpcGaitStore.cs)
                    if (first) ModLog.Write($"grid npcs: a '{b.Design.Name}' learned its NPC's {GaitNames[band]} ({gait.F.Length} frames, {gait.Period:0.00} s a cycle at {b.Speed:0.0} m/s; a whole cycle): its legs play it at their own pace");
                }
            }
            b.GaitRec.Clear(); b.GaitRecStart = a.T; b.GaitRecSpeed = b.Speed;
        }
        if (b.GaitRecStart >= 0 && b.GaitRec.Count < 400) b.GaitRec.Add((a.T, a));
    }

    /// <summary>
    /// Records the NPC's sideways steps as it strafes steadily, to each side: from one outward swing of its left thigh to
    /// the next (a whole cycle), as its walk is recorded (RecordGait). The swing is taken about its own running mean (a
    /// strafing NPC's legs may stand apart, so the thigh needn't swing through straight down).
    /// </summary>
    static void RecordStrafe(Body b, AnimFrame a)
    {
        float lat = LegLateral(a);
        int sideN = b.AnimSide;   // (the side its puppet steps to in its own frame: a plain sideways step)
        if (b.Speed < 0.5 || b.Legless || sideN < 0 || sideN != b.StrafeRecSide)
        {
            b.StrafeRec.Clear(); b.StrafeRecStart = -1; b.StrafeRecSide = sideN; b.LatMean = lat; b.LastLat = 0; b.StrafeArmed = false;
            if (sideN >= 0 && sideN < b.StrafeLastPeriod.Length) b.StrafeLastPeriod[sideN] = 0;
            return;
        }
        b.LatMean += (lat - b.LatMean) * 0.02f;
        float swing = lat - b.LatMean;
        if (swing < -StrafeArmSwing) b.StrafeArmed = true;   // (as RecordGait: a wobble at the crossing isn't a new cycle)
        bool crossed = b.StrafeArmed && b.LastLat < 0 && swing >= 0;
        b.LastLat = swing;
        if (crossed)
        {
            b.StrafeArmed = false;
            if (b.StrafeRecStart >= 0 && b.StrafeRec.Count >= 8 &&
                b.StrafeRec.Max(r => LegLateral(r.f)) - b.StrafeRec.Min(r => LegLateral(r.f)) > 0.08f)
            {
                var gait = WholeCycle(b, b.StrafeRec, b.StrafeRecStart, a, b.StrafeRecSpeed, b.GaitOwn[3 + sideN] ? b.Strafes[sideN] : null, ref b.StrafeLastPeriod[sideN], $"sideways step to its {(sideN == 1 ? "right" : "left")}");
                if (gait != null)
                {
                    gait.Speed = 0;   // (its legs swing as recorded: no wider for a faster pace)
                    bool first = b.Strafes[sideN] == null || !b.GaitOwn[3 + sideN];
                    b.Strafes[sideN] = gait;
                    KeepPuppetGait(b, 3 + sideN, gait);
                    if (first) ModLog.Write($"grid npcs: a '{b.Design.Name}' learned its NPC's sideways step to its {(sideN == 1 ? "right" : "left")} ({gait.F.Length} frames, {gait.Period:0.00} s a cycle at {b.Speed:0.0} m/s; a whole cycle): its legs play it as it moves sideways");
                }
            }
            b.StrafeRec.Clear(); b.StrafeRecStart = a.T; b.StrafeRecSpeed = b.Speed;
        }
        if (b.StrafeRecStart >= 0 && b.StrafeRec.Count < 400) b.StrafeRec.Add((a.T, a));
    }

    /// <summary>How far the NPC's left thigh swings out to its right now (radians), from its animated skeleton.</summary>
    static float LegLateral(AnimFrame a)
    {
        var v = Vector3.TransformNormal(Vector3.Down, a.D[1] * Matrix.Invert(a.D[BRoot]));
        return MathF.Atan2(v.X, -v.Y);
    }

    /// <summary>
    /// The legs' frame now: the recorded gait (the band nearest its speed; moving sideways, its sideways step to that
    /// side, or the other side's played backwards) at the body's own stride phase, blended in as it gets moving; the
    /// pelvis and legs only (the chest and head as the NPC has them now). Sideways with no sideways step learned yet: as
    /// the NPC itself steps now (not its forward walk).
    /// </summary>
    static AnimFrame PaceGait(Body b, AnimFrame live)
    {
        Gait gait = null;
        bool reverse = false;
        // sideways: its step to that side; turning on the spot: its step toward the turn
        int side = b.Side >= 0 ? b.Side : b.TurnSide;
        if (side >= 0)
        {
            gait = b.Strafes[side];
            if (gait == null && b.Strafes[1 - side] != null) { gait = b.Strafes[1 - side]; reverse = true; }
        }
        // ahead (or turning with no sideways step learned yet): its walk
        if (gait == null && b.Side < 0)
        {
            int band = GaitBandOf(b, b.LegSpeed);
            gait = b.Gaits[band];
            for (int d = 1; gait == null && d < 3; d++) gait = (band - d >= 0 ? b.Gaits[band - d] : null) ?? (band + d < 3 ? b.Gaits[band + d] : null);
        }
        // none of its puppet's plain cycles yet: its puppet's last steps as they were (GridNpcGaitLoose.cs), paced as its own
        bool loose = false;
        if (gait == null && b.Side < 0 && b.LooseGait != null) { gait = b.LooseGait; loose = true; }
        b.GaitW = 0f;
        if (gait == null) return live;
        float w = Math.Clamp(((float)b.LegSpeed - 0.3f) / 0.7f, 0f, 1f);   // standing still: the NPC's own (standing) pose
        if (w <= 0) return live;
        b.GaitW = w;
        // ahead faster than it was recorded: its legs swing wider (a longer step), as far as a person's would
        float gain = 1f;
        if (side < 0 && gait.Speed > 0.5)
        {
            double legs = LegScale(b.Parts, b.Design.Height);
            gain = (float)Math.Clamp(PersonStep(b.LegSpeed / Math.Sqrt(legs)) / PersonStep(gait.Speed / Math.Sqrt(legs)), 0.85, 1.35);
        }
        double u = b.PosePhase / (2 * Math.PI); u -= Math.Floor(u);
        if (reverse) u = 1 - u;
        if (loose && b.LooseBackward) u = 1 - u;   // (taken as its puppet backed away: its own time runs the other way already)
        // the two recorded frames either side of u (the cycle wraps round)
        int n = gait.U.Length, j = 0;
        while (j + 1 < n && gait.U[j + 1] <= u) j++;
        int k = (j + 1) % n;
        float u0 = gait.U[j], u1 = k == 0 ? 1f : gait.U[k];
        float t = u1 > u0 ? Math.Clamp((float)((u - u0) / (u1 - u0)), 0f, 1f) : 0f;
        var a = gait.F[j]; var c = gait.F[k];
        var outD = (Matrix[])live.D.Clone();
        for (int i = 0; i <= 6 && i < outD.Length; i++)   // the pelvis and both legs
        {
            var q = Quaternion.Slerp(Quaternion.CreateFromRotationMatrix(a.D[i]), Quaternion.CreateFromRotationMatrix(c.D[i]), t);
            if (i > 0 && gain != 1f) q = ScaleTurn(q, gain);
            q = Quaternion.Slerp(Quaternion.CreateFromRotationMatrix(live.D[i]), Quaternion.Normalize(q), w);
            outD[i] = Matrix.CreateFromQuaternion(Quaternion.Normalize(q));
        }
        float dy = a.RootDy + (c.RootDy - a.RootDy) * t;
        return new AnimFrame { D = outD, RootDy = live.RootDy + (dy - live.RootDy) * w, SkelHip = live.SkelHip, T = live.T };
    }

    /// <summary>A recorded gait's frame at a place in its cycle (0..1): its pelvis and legs from the two frames either
    /// side; the rest of the skeleton as live has it (null: as the gait's own frame there).</summary>
    static AnimFrame GaitFrameAt(Gait gait, double u, AnimFrame live)
    {
        u -= Math.Floor(u);
        int n = gait.U.Length, j = 0;
        while (j + 1 < n && gait.U[j + 1] <= u) j++;
        int k = (j + 1) % n;
        float u0 = gait.U[j], u1 = k == 0 ? 1f : gait.U[k];
        float t = u1 > u0 ? Math.Clamp((float)((u - u0) / (u1 - u0)), 0f, 1f) : 0f;
        var a = gait.F[j]; var c = gait.F[k];
        var src = live ?? a;
        var outD = (Matrix[])src.D.Clone();
        for (int i = 0; i <= 6 && i < outD.Length && i < a.D.Length && i < c.D.Length; i++)
            outD[i] = Matrix.CreateFromQuaternion(Quaternion.Normalize(Quaternion.Slerp(Quaternion.CreateFromRotationMatrix(a.D[i]), Quaternion.CreateFromRotationMatrix(c.D[i]), t)));
        return new AnimFrame { D = outD, RootDy = a.RootDy + (c.RootDy - a.RootDy) * t, SkelHip = src.SkelHip, T = src.T };
    }

    /// <summary>Its pelvis and legs as its NPC last stood (as built, before it has stood), a share w of the way.</summary>
    static AnimFrame StandLegs(Body b, AnimFrame live, float w)
    {
        var outD = (Matrix[])live.D.Clone();
        var st = b.StandFrame;
        for (int i = 0; i <= 6 && i < outD.Length; i++)
        {
            var to = st != null && i < st.D.Length ? Quaternion.CreateFromRotationMatrix(st.D[i]) : Quaternion.Identity;
            var q = Quaternion.Slerp(Quaternion.CreateFromRotationMatrix(live.D[i]), Quaternion.Normalize(to), w);
            outD[i] = Matrix.CreateFromQuaternion(Quaternion.Normalize(q));
        }
        float dy = st?.RootDy ?? 0f;
        if (!b.StandLegsLogged) { b.StandLegsLogged = true; ModLog.Write($"grid npcs: a landed '{b.Design.Name}' stands on its legs as its NPC stands ({(st != null ? "its last standing pose" : "as built")}), not in its NPC's landing crouch"); }
        return new AnimFrame { D = outD, RootDy = live.RootDy + (dy - live.RootDy) * w, SkelHip = live.SkelHip, T = live.T };
    }

    /// <summary>
    /// The skeleton's turns, eased: each tick the body's copy moves part of the way to the newest frame (more slowly the
    /// bigger the body), so its limbs follow smoothly instead of jumping with every animation frame.
    /// </summary>
    static bool _gaitStoreErrLogged;
    static AnimFrame Smooth(Body b, AnimFrame a, double dt)
    {
        var prev = b.SmoothAnim;
        if (prev == null || prev.D.Length != a.D.Length) { b.SmoothAnim = new AnimFrame { D = (Matrix[])a.D.Clone(), RootDy = a.RootDy, SkelHip = a.SkelHip, T = a.T }; return b.SmoothAnim; }
        float size = Math.Max(1f, b.Design.Height / 1.8f);
        float k = Math.Clamp((float)dt * 8f / MathF.Sqrt(size), 0.03f, 1f);   // a person: about at once; 9 m: ~0.3 s behind
        // its recorded gait playing (smooth already): barely behind, else a fast stride's swing is flattened
        float fast = Math.Clamp((float)dt * 14f, 0f, 1f);
        k += (fast - k) * Math.Clamp(b.GaitW, 0f, 1f);
        // striding with no cycle of its puppet's to play yet, its pelvis and legs follow the puppet as closely: a third of
        // a second behind, a run's stride (0.6 to 0.9 s a cycle) came out at well under half its swing. Its chest and head
        // stay eased as before (a body near a person's size only: a big one stepping at its puppet's pace is what looked
        // jumpy; it has the mod's own stride, or its puppet's last cycle paced as its own, instead: GridNpcGaitLoose.cs)
        float striding = b.Legless || b.Flying || BigStride(b) ? 0f : Math.Clamp(((float)b.LegSpeed - 0.3f) / 0.7f, 0f, 1f);
        float kLegs = k + (fast - k) * striding;
        for (int i = 0; i < a.D.Length; i++)
        {
            var q0 = Quaternion.CreateFromRotationMatrix(prev.D[i]);
            var q1 = Quaternion.CreateFromRotationMatrix(a.D[i]);
            prev.D[i] = Matrix.CreateFromQuaternion(Quaternion.Normalize(Quaternion.Slerp(q0, q1, i <= 6 ? kLegs : k)));
        }
        prev.RootDy += (a.RootDy - prev.RootDy) * kLegs;
        prev.SkelHip = a.SkelHip; prev.T = a.T;
        return prev;
    }
    static readonly ConcurrentDictionary<Entity, AnimFrame> Anims = new();   // by the server's NPC entity

    /// <summary>
    /// The turn a part makes at its joint: its bone's turn relative to the bone above it (the parent part follows that
    /// one): thigh to pelvis, shin to thigh, foot to shin, head to chest. Which leg: the side of the body it hangs on.
    /// Null: the part isn't one that follows the skeleton (arms, the torso, unnamed parts).
    /// </summary>
    static Matrix? Retarget(PartRec part, AnimFrame a)
    {
        int bone, refBone;
        if (part.Limb == "leg" && part.Depth >= 1 && part.Depth <= 3)
        {
            int side = part.Pivot[0] > 0 ? 4 : 1;   // +X is the NPC's right
            bone = side + part.Depth - 1;
            refBone = part.Depth == 1 ? BRoot : bone - 1;
        }
        // the head: as the NPC's head is turned in the NPC's own frame. (Aiming a rifle, a character turns its chest
        // sideways and its head back round to the target; the body's torso doesn't twist, so the head relative to the
        // chest would look away.)
        else if (part.Limb == "head" && part.Depth == 1) { bone = BHead; refBone = BRoot; }
        else return null;
        return a.D[bone] * Matrix.Invert(a.D[refBone]);
    }

    /// <summary>How far the NPC's thigh on that side swings forward now (radians, + forward), from its animated skeleton.</summary>
    static float LegSwing(AnimFrame a, bool right)
    {
        int hip = right ? 4 : 1;
        var r = a.D[hip] * Matrix.Invert(a.D[BRoot]);
        var v = Vector3.TransformNormal(Vector3.Down, r);
        return MathF.Atan2(-v.Z, -v.Y);
    }

    sealed class SkelInfo { public int[] Index; public Matrix[] BindInv; public Vector3 RootBind; public float Hip; }
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, SkelInfo> Skels = new();
    static readonly Dictionary<Entity, Entity> ClientNpcs = new();   // client frame: the server's NPC -> the client's character
    /// <summary>The client's body NPC characters (a fresh set each time, never changed after: read from other threads).</summary>
    internal static volatile HashSet<Entity> ClientNpcSet = new();
    static bool _animLogged;

    /// <summary>Client frame: each body NPC's animated skeleton, read off its own (invisible) character.</summary>
    static void CaptureAnimations()
    {
        if (ClientNpcs.Count == 0) return;
        double t = ServerClock.Elapsed.TotalSeconds;
        foreach (var (key, e) in ClientNpcs)
        {
            try
            {
                if (e.Scene == null || e.Components.IsDefault) continue;
                Keen.VRage.Animation.Client.Animator.IRiggedAnimator ra = null;
                foreach (var c in e.Components) if (c is Keen.VRage.Animation.Client.Animator.IRiggedAnimator r) { ra = r; break; }
                if (ra?.Skeleton == null) continue;
                var info = Skels.GetValue(ra.Skeleton, sk => MakeSkel((Keen.VRage.Animation.Client.Resources.Skeleton)sk));
                if (info == null) continue;
                var pose = ra.GetPose();
                if (pose.Length < ra.Skeleton.Bones.Length) continue;
                var d = new Matrix[AnimBones.Length];
                for (int k = 0; k < d.Length; k++)
                {
                    var abs = pose.GetAbsolute(info.Index[k]);
                    var m = info.BindInv[k] * abs;          // rest -> now, in the model's space
                    m = Matrix.Normalize(m);
                    m.Translation = Vector3.Zero;           // only the turn: the body's own joints say where
                    d[k] = m;
                }
                float dy = pose.GetAbsolute(info.Index[BRoot]).Translation.Y - info.RootBind.Y;
                Anims[key] = new AnimFrame { D = d, RootDy = dy, SkelHip = info.Hip, T = t };
            }
            catch (Exception ex) { if (!_animLogged) { _animLogged = true; ModLog.Error("reading a body NPC's animation", ex); } }
        }
    }

    static SkelInfo MakeSkel(Keen.VRage.Animation.Client.Resources.Skeleton sk)
    {
        var bones = sk.Bones;
        var abs = new Matrix[bones.Length];
        for (int i = 0; i < bones.Length; i++)
            abs[i] = bones[i].Parent >= 0 && bones[i].Parent < i ? bones[i].Transform * abs[bones[i].Parent] : bones[i].Transform;
        var info = new SkelInfo { Index = new int[AnimBones.Length], BindInv = new Matrix[AnimBones.Length] };
        for (int k = 0; k < AnimBones.Length; k++)
        {
            var bone = sk.TryGetBone(AnimBones[k]);
            if (!bone.HasValue) { ModLog.Write($"grid npcs: the NPC's skeleton has no bone {AnimBones[k]}: bodies use the mod's own walk"); return null; }
            info.Index[k] = bone.Value.Index;
            info.BindInv[k] = Matrix.Invert(abs[bone.Value.Index]);
        }
        info.RootBind = abs[info.Index[BRoot]].Translation;
        info.Hip = abs[info.Index[1]].Translation.Y;
        NotePuppetBind(sk, abs);   // (its legs at rest: every mech stands on its own so, GridNpcStance.cs)
        ModLog.Write($"grid npcs: the NPC's skeleton: {bones.Length} bones, hips {info.Hip:0.###} up; head and legs of bodies follow it");
        return info;
    }

    /// <summary>How far a limb turns now (radians, before its sign): a walk cycle by limb and segment.</summary>
    const double HipSwing = 0.42;   // radians each way at a full stride

    static float Angle(PartRec part, double phase, double amp, double now)
    {
        double a = amp, ph = phase + (part.Side == "right" ? Math.PI : 0);
        switch (part.Limb)
        {
            case "leg":
                // hip: swings forward and back; knee: bends only while its leg swings forward (the foot lifts clear), the
                // other leg stands straight
                return part.Depth == 1 ? (float)(HipSwing * a * Math.Sin(ph))
                     : part.Depth == 2 ? (float)(-0.9 * a * Math.Max(0, Math.Cos(ph)))
                     : 0;
            case "arm":
                return part.Depth == 1 ? (float)(0.45 * a * Math.Sin(ph + Math.PI))                // shoulder: opposite the leg
                     : part.Depth == 2 ? (float)(0.3 * a * (0.6 + 0.4 * Math.Sin(ph + Math.PI)))  // elbow: bent, more as the arm swings forward
                     : 0;
            case "head":
                return (float)(0.05 * Math.Sin(now * 1.3));
            default:
                return 0;
        }
    }

    /// <summary>First frame: the render entities (one movable root per part, the game's block renderer per block).</summary>
    static bool Build(Puppet p, WorldTransform at)
    {
        var d = p.Design;
        var defs = Keen.VRage.Library.Utils.Singleton<Keen.VRage.Library.Definitions.DefinitionManager>.Instance;
        p.Roots = new RootEntity[d.Parts.Count];
        p.Renderers = new List<BlockModelRenderer>();
        p.RestM = new Matrix[d.Parts.Count];
        p.Sign = new float[d.Parts.Count];
        int missing = 0;
        for (int i = 0; i < d.Parts.Count; i++)
        {
            var part = d.Parts[i];
            p.RestM[i] = Rest(part);
            p.Sign[i] = SwingSign(part, p.RestM[i]);
            p.Roots[i] = World.Render.CreateRootEntity($"Grid Robotics {d.Name} {i}", new RelativeTransform(Vec(part.RestP), Quat(part.RestQ)) * at);
            foreach (var b in part.Blocks)
            {
                if (!defs.TryGetDefinition<CubeBlockDefinition>(b.Cube, out var cube) ||
                    !defs.TryGetDefinition<BlockModelComponentDefinition>(b.Model, out var model)) { missing++; continue; }
                var r = new BlockModelRenderer(World.Render, p.Roots[i], new RelativeTransform(Vec(b.P), Quat(b.Q)), $"Grid Robotics {d.Name}", model, cube, null);
                r.UpdateRenderModels(1f);
                if (b.Hsv != null) r.SetColor(new ColorHSV(b.Hsv[0], b.Hsv[1], b.Hsv[2], b.Hsv[3]));
                p.Renderers.Add(r);
            }
        }
        StrideAxes(d.Parts, p.RestM, p.Sign);
        int armor = 0;
        p.Sectors = new List<ArmorRenderSector>(); p.SectorData = new List<ArmorSectorRenderData>();
        for (int i = 0; i < d.Parts.Count; i++)
        {
            try { armor += BuildArmor(p, i, defs); }
            catch (Exception e) { ModLog.Error($"grid npc armour (part {i})", e); }
        }
        ModLog.Write($"grid npcs: drawing '{d.Name}': {p.Renderers.Count} blocks and {armor} armour blocks on {d.Parts.Count} part(s){(missing > 0 ? $", {missing} block type(s) not in this game" : "")}");
        return p.Renderers.Count + armor > 0;
    }

    /// <summary>
    /// A part's armour blocks as one mesh, made by the game's own armour mesher the way its build preview makes a single
    /// armour block (ArmorBlockPreviewRenderComponent): the blocks' cells moved to start at zero, the mesh placed back at
    /// the first cell under the part's root.
    /// </summary>
    static int BuildArmor(Puppet p, int i, Keen.VRage.Library.Definitions.DefinitionManager defs)
    {
        var part = p.Design.Parts[i];
        if (part.Armor == null || part.Armor.Count == 0) return 0;
        var mesher = World.Client?.TryGet<ArmorRenderMesherComponent>();
        if (mesher == null) { if (!_noMesherLogged) { _noMesherLogged = true; ModLog.Write("grid npcs: no armour mesher in this session; armour not drawn"); } return 0; }
        var min = new Vector3I(int.MaxValue); var max = new Vector3I(int.MinValue);
        foreach (var a in part.Armor)
        {
            min = Vector3I.Min(min, new Vector3I(a.Min[0], a.Min[1], a.Min[2]));
            max = Vector3I.Max(max, new Vector3I(a.Max[0], a.Max[1], a.Max[2]));
        }
        var infos = new List<ArmorBlockInfo>();
        var silver = ColorSRGB.Silver.ToHSV();
        foreach (var a in part.Armor)
        {
            if (!defs.TryGetDefinition<ArmorBlockDefinition>(a.Def, out var def)) continue;
            infos.Add(new ArmorBlockInfo
            {
                Model = Untyped(def.Model),
                Position = new Vector3I(a.Min[0], a.Min[1], a.Min[2]) - min,
                Rotation = new IntegerOrientation((Base6Directions.Direction)a.Fwd, (Base6Directions.Direction)a.Up),
                Coloring = a.Hsv != null ? new ColorHSV(a.Hsv[0], a.Hsv[1], a.Hsv[2], a.Hsv[3]) : silver,
                Skin = def.GetProgressSkin(1f, out _),
            });
        }
        if (infos.Count == 0) return 0;
        var box = new BoundingBoxI(Vector3I.Zero, max - min + Vector3I.One);
        var span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(infos);
        var geometry = mesher.ComposeGeometryData(span, box, box);
        var processed = ArmorRenderSector.ProcessGeometry(geometry, isRemovingInvisibleSides: false);
        try
        {
            var data = mesher.ComposeRenderData(processed.SideNodes);
            var sector = new ArmorRenderSector(p.Roots[i], box, mesher);
            sector.Update(data, geometry.GeometryBounds, default, box);
            sector.UpdateModelTransform(new RelativeTransform(CubeGridCoords.GridToLocal(min)));
            p.Sectors.Add(sector); p.SectorData.Add(data);
            geometry.Unpin();
        }
        finally { ((IDisposable)processed).Dispose(); }
        return infos.Count;
    }

    /// <summary>
    /// Which way a limb turns for "forward": +1 if turning it about its own axis moves it forward (-Z), -1 if back,
    /// scaled down for joints whose axis can't swing it forward (a twist joint along the limb barely moves).
    /// </summary>
    static float SwingSign(PartRec part, Matrix rest)
    {
        var pts = Points(part).ToList();
        if (part.Pivot == null || part.Axis == null || pts.Count == 0) return 0;
        var c = Vector3.Zero;
        foreach (var pt in pts) c += Vector3.Transform(pt, rest);
        c /= pts.Count;
        var pivot = Vec(part.Pivot);
        var arm = c - pivot;
        if (arm.LengthSquared() < 1e-4f) return 0;
        var turned = Vector3.Transform(c, Matrix.CreateTranslation(-pivot) * Matrix.CreateFromAxisAngle(Vec(part.Axis), 0.1f) * Matrix.CreateTranslation(pivot));
        float forward = Vector3.Dot(turned - c, Vector3.Forward) / (0.1f * arm.Length());
        return Math.Clamp(forward, -1f, 1f);
    }

    /// <summary>
    /// The walk cycle moves on with the distance walked: one step per half cycle, a step as long as the legs reach at
    /// this swing (so the feet don't skate); the swing grows with speed.
    /// </summary>
    static void Stride(ref double phase, ref double amp, double speed, double dt, IList<PartRec> parts, double height, bool alive, bool backward = false,
        double stepCap = double.MaxValue)
    {
        // a step as long as a person's at the same speed for its leg length: a body twice as long in the leg, moving 1.4
        // times as fast, takes steps twice as long, 0.7 times as often (as walkers do). 9 m tall, hips 3.3 m up: walking
        // 6.8 m/s ~4.7 m steps (1.4 a second), running 13.7 ~7.3 m (1.9), Shift 24.6 ~9.9 m (2.5); a person: ~0.75 m at
        // 1.4 m/s. (Many legs kept clear of each other: no longer than they swing, stepCap; more steps instead)
        double legs = LegScale(parts, height);
        double step = Math.Min(PersonStep(speed / Math.Sqrt(legs)) * legs, stepCap);
        // the mod's own walk cycle (no animation): the thighs swing as far as that step needs (within reason)
        float hip = HipHeight(parts);
        double reach = hip > 0 ? Math.Asin(Math.Min(0.95, step / (2 * hip))) / HipSwing : 1.0;
        double target = alive ? Math.Min(Math.Clamp(speed / 1.5, 0, 1) * Math.Max(1.0, reach), 1.8) : 0;
        amp += (target - amp) * Math.Min(1, dt * 6);
        phase += (backward ? -1 : 1) * speed * dt / Math.Max(0.6, step) * Math.PI;   // (walking backwards: the cycle runs backwards)
    }

    /// <summary>Its legs' length over a person's (hips 0.9 m up); no legs: by its height.</summary>
    static double LegScale(IList<PartRec> parts, double height)
    {
        float hip = HipHeight(parts);
        return Math.Max(0.5, hip > 0 ? hip / 0.9 : Math.Max(height, 1.0) / 1.8);
    }

    /// <summary>A person's step (m, one foot to the other) at a speed (m/s): walking to sprinting.</summary>
    static double PersonStep(double v)
    {
        var vs = StepSpeeds; var ls = StepLengths;
        v = Math.Max(0, v);
        for (int i = 1; i < vs.Length; i++)
            if (v <= vs[i]) return ls[i - 1] + (ls[i] - ls[i - 1]) * (v - vs[i - 1]) / (vs[i] - vs[i - 1]);
        return ls[^1];
    }
    static readonly double[] StepSpeeds = { 0, 1.4, 3, 4.5, 6, 8, 10, 13 };
    static readonly double[] StepLengths = { 0.3, 0.75, 1.15, 1.5, 1.8, 2.1, 2.4, 2.7 };

    /// <summary>A turn's angle scaled (same axis).</summary>
    static Quaternion ScaleTurn(Quaternion q, float k)
    {
        q = Quaternion.Normalize(q);
        if (q.W < 0) q = Quaternion.Negate(q);
        float half = MathF.Acos(Math.Clamp(q.W, -1f, 1f));
        float s = MathF.Sin(half);
        if (s < 1e-5f) return q;
        var axis = new Vector3(q.X, q.Y, q.Z) / s;
        return Quaternion.CreateFromAxisAngle(axis, Math.Min(2f * half * k, 3.0f));
    }

    /// <summary>How high the hip joints are above the feet (0: no legs).</summary>
    static float HipHeight(IList<PartRec> parts)
    {
        float h = 0;
        foreach (var p in parts) if (p.Limb == "leg" && p.Depth == 1 && p.Pivot != null) h = Math.Max(h, p.Pivot[1]);
        return h;
    }

    /// <summary>
    /// Every limb joint swings its limb straight forward and back, whatever way its hinge or rotor turns: about the axis
    /// that moves the limb (everything hanging from the joint) forward the most: across a hanging leg, upright for an
    /// arm held out sideways. The body is moved by the mod, so its joints can turn any way. Returns how many.
    /// </summary>
    static int StrideAxes(IList<PartRec> parts, Matrix[] restM, float[] sign)
    {
        ArmJoints(parts);   // (which of each arm's joints is its shoulder, which its elbow)
        int n = 0;
        for (int i = 0; i < parts.Count; i++)
        {
            var part = parts[i];
            if (part.Parent < 0 || part.Pivot == null || (part.Limb != "leg" && part.Limb != "arm")) continue;
            var c = Vector3.Zero; int cnt = 0;
            for (int j = 0; j < parts.Count; j++)
            {
                bool below = false;
                for (int k = j; k >= 0; k = parts[k].Parent) if (k == i) { below = true; break; }
                if (!below) continue;
                foreach (var pt in Points(parts[j])) { c += Vector3.Transform(pt, restM[j]); cnt++; }
            }
            if (cnt == 0) continue;
            c /= cnt;
            var pivot = Vec(part.Pivot);
            var r = c - pivot;
            if (r.LengthSquared() < 1e-4f) continue;
            var axis = Vector3.Cross(r, Vector3.Forward);
            if (axis.LengthSquared() < 0.05f * r.LengthSquared()) axis = Vector3.Right;   // it points forward already
            axis = Vector3.Normalize(axis);
            var moved = Vector3.Transform(c, Matrix.CreateTranslation(-pivot) * Matrix.CreateFromAxisAngle(axis, 0.1f) * Matrix.CreateTranslation(pivot));
            part.JointAxis ??= part.Axis;   // (the real joint's, before it is overwritten)
            part.Axis = V(axis);
            sign[i] = Vector3.Dot(moved - c, Vector3.Forward) >= 0 ? 1f : -1f;
            n++;
            // an arm (from its shoulder) hangs down beside the body when it has nothing to aim: a turn that brings it from
            // however it was built (held out sideways, say) to down and a little out, clear of the torso
            if (part.Limb == "arm" && part.ArmJoint == 1)
            {
                var rd = Vector3.Normalize(r);
                var hang = Vector3.Normalize(Vector3.Down + Vector3.Right * MathF.Sign(part.Pivot[0]) * 0.25f);   // (as a gun arm held at its side: SideDown)
                var ax = Vector3.Cross(rd, hang);
                float sin = ax.Length(), cos = Vector3.Dot(rd, hang);
                part.HangAxis = sin > 1e-4f ? V(ax / sin) : null;
                part.HangAngle = sin > 1e-4f ? MathF.Atan2(sin, cos) : 0;
                // a block named forward (or front) on the arm (its hand, say): hanging, the arm is turned about its own
                // length so that block faces forward (else it hangs as the shortest turn leaves it)
                Vector3? mark = null;
                for (int j = 0; j < parts.Count && mark == null; j++)
                {
                    if (parts[j].FrontDir == null) continue;
                    for (int k = j; k >= 0; k = parts[k].Parent) if (k == i) { mark = Vector3.Normalize(Vector3.TransformNormal(Vec(parts[j].FrontDir), restM[j])); break; }
                }
                if (mark.HasValue)
                {
                    var mh = sin > 1e-4f ? Matrix.CreateFromAxisAngle(ax / sin, part.HangAngle) : Matrix.Identity;
                    var m1 = Vector3.TransformNormal(mark.Value, mh);
                    var a1 = m1 - hang * Vector3.Dot(m1, hang); var f1 = Vector3.Forward - hang * Vector3.Dot(Vector3.Forward, hang);
                    if (a1.LengthSquared() > 1e-4f && f1.LengthSquared() > 1e-4f)
                    {
                        float tw = MathF.Atan2(Vector3.Dot(hang, Vector3.Cross(a1, f1)), Vector3.Dot(a1, f1));
                        var q = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(mh * Matrix.CreateFromAxisAngle(hang, tw)));
                        if (q.W < 0) q = new Quaternion(-q.X, -q.Y, -q.Z, -q.W);
                        float half = MathF.Acos(Math.Clamp(q.W, -1f, 1f)), sh = MathF.Sin(half);
                        if (sh > 1e-4f) { part.HangAxis = V(new Vector3(q.X, q.Y, q.Z) / sh); part.HangAngle = 2 * half; }
                    }
                }
            }
        }
        // its elbow (the next part down) bends forward: about what the body's side-to-side axis is once the arm hangs
        for (int i = 0; i < parts.Count; i++)
        {
            var part = parts[i];
            if (part.Limb != "arm" || part.ArmJoint != 2 || part.Parent < 0) continue;
            int sh = part.Parent;
            while (sh >= 0 && parts[sh].ArmJoint != 1) sh = parts[sh].Parent;
            var up = parts[sh >= 0 ? sh : part.Parent];
            var bend = up.HangAxis != null ? Vector3.TransformNormal(Vector3.Right, Matrix.Invert(Matrix.CreateFromAxisAngle(Vec(up.HangAxis), up.HangAngle))) : Vector3.Right;
            part.BendAxis = V(Vector3.Normalize(bend));
        }
        return n;
    }

    /// <summary>The highest point (at rest) of the chosen parts: which part, and the point in that part's grid space.</summary>
    static (int, Vector3) TopPoint(IList<PartRec> parts, Matrix[] restM, Func<int, bool> which)
    {
        int best = -1; Vector3 local = default; float y = float.MinValue;
        for (int i = 0; i < parts.Count; i++)
        {
            if (!which(i)) continue;
            foreach (var pt in Points(parts[i]))
            {
                float wy = Vector3.Transform(pt, restM[i]).Y;
                if (wy > y) { y = wy; best = i; local = pt; }
            }
        }
        return (best, local);
    }

    // ================= client: the health bar over the head, no rifle in the NPC's hands =================
    /// <summary>The head of the body NPC standing at this place (client side), if there is one.</summary>
    /// <summary>How tall the body NPC on this character is (0: not one).</summary>
    internal static float BodyHeight(Entity npc) => Bodies.FirstOrDefault(b => b.Npc == npc)?.Design.Height ?? 0;

    internal static bool HeadNear(Vector3D npcPos, out Vector3D head)
    {
        head = default;
        double best = 9.0;   // within 3 m: the client's NPC is where the server's is, give or take a frame
        foreach (var v in Views.Values)
        {
            double d = (v.Npc - npcPos).LengthSquared();
            if (d < best) { best = d; head = v.Head; }
        }
        return best < 9.0;
    }

    static long _clientFrame;
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Component, object> HiddenRenders = new();
    static System.Reflection.FieldInfo _strategiesRef;
    static System.Reflection.FieldInfo Strategies => _strategiesRef ??= HarmonyLib.AccessTools.Field(typeof(Keen.Game2.Client.GameSystems.Render.MultiStrategyRenderComponent), "_registeredStrategies");
    static bool _hideLogged;

    /// <summary>
    /// The body NPC's own character (already invisible) and whatever it holds aren't drawn: its body is the grid, and the
    /// grid's gun does the shooting. Checked a few times a second (it may draw a new tool). Each body's own NPC only: the
    /// character nearest where the server's NPC stands (within 1.2 m); never the player's own character, nor anyone else
    /// walking about between a body's legs.
    /// </summary>
    static void HideHeldTools()
    {
        if (++_clientFrame % 15 != 0) return;
        ClientNpcs.Clear();
        if (Views.IsEmpty || World.Client == null) { if (ClientNpcSet.Count > 0) ClientNpcSet = new HashSet<Entity>(); return; }
        var player = World.PlayerEntity;
        var nearest = new Dictionary<Entity, (Entity e, double d)>();
        foreach (var e in World.Client.GetEntitiesOfType<CharacterLifeComponent>())
        {
            if (e == player) continue;
            var pos = e.Data.GetWorldTransform().Position;
            if (World.HasPlayer && (pos - World.PlayerPos).LengthSquared() < 0.25) continue;   // (the player's own, however reached)
            foreach (var kv in Views)
            {
                double d = (kv.Value.Npc - pos).LengthSquared();
                if (d < 1.2 * 1.2 && (!nearest.TryGetValue(kv.Key, out var cur) || d < cur.d)) nearest[kv.Key] = (e, d);
            }
        }
        ClientNpcSet = new HashSet<Entity>(nearest.Values.Select(v => v.e));   // (swapped whole: read by the jetpack flames' job)
        foreach (var (key, (e, _)) in nearest)
        {
            ClientNpcs[key] = e;
            // the character itself stays as it is (its model is invisible already, and drawn it keeps being animated):
            // only what it holds is hidden
            int n = HideRenders(e, 0, strategies: false);
            var tool = e.TryGet<ToolsComponent>()?.CurrentTool;
            if (tool != null) n += HideRenders(tool, 0);
            if (!_hideLogged && n > 0 && tool != null)
            {
                _hideLogged = true;
                ModLog.Write($"grid npcs: a body NPC's own model and rifle aren't drawn ({n} render(s); tool {(tool != null ? "found" : "not found on the client")})");
            }
        }
    }

    static int HideRenders(Entity e, int depth, bool strategies = true)
    {
        int n = 0;
        if (e == null || depth > 6) return 0;
        if (!e.Components.IsDefault)
            foreach (var c in e.Components)
            {
                // a held tool's model (the rifle): drawn by a plain model renderer, whose model can be made again (when
                // the tool is drawn, holstered, the NPC respawns): hidden again every time
                if (c is Keen.VRage.Game.Client.Render.ModelRenderBaseComponent mr)
                {
                    try
                    {
                        var me = mr.RenderModelEntity;
                        if (me.IsValid) { me.SetRenderFlagsState(Keen.VRage.Render.Data.RenderFlags.Visible, false); n++; }
                    }
                    catch (Exception ex) { if (!_hideLogged) { _hideLogged = true; ModLog.Error("hiding a body NPC's tool model", ex); } }
                    continue;
                }
                if (!strategies || c is not Keen.Game2.Client.GameSystems.Render.MultiStrategyRenderComponent m || HiddenRenders.TryGetValue(c, out _)) continue;
                try
                {
                    int count = (Strategies?.GetValue(m) as Array)?.Length ?? 0;
                    var r = (Keen.Game2.Client.GameSystems.Render.IMultiStrategyRender)m;
                    for (int i = 0; i < count; i++)
                    {
                        var token = new Keen.Game2.Client.GameSystems.Render.RenderStrategyToken(i);
                        r.SetHiddenInMainView(token, true);
                        r.SetShadowsEnabled(token, false);
                    }
                    HiddenRenders.Add(c, null);
                    n += count;
                }
                catch (Exception ex) { if (!_hideLogged) { _hideLogged = true; ModLog.Error("hiding a body NPC's rifle", ex); } }
            }
        var kids = e.TryGet<HierarchyComponent>()?.Children;
        if (kids != null) foreach (var k in kids.ToList()) n += HideRenders(k, depth + 1);   // (held tools: everything hidden)
        return n;
    }

    /// <summary>Where a part's blocks are (in its own grid's space): model blocks and the centres of armour blocks.</summary>
    static IEnumerable<Vector3> Points(PartRec p)
    {
        foreach (var b in p.Blocks)
        {
            yield return Vec(b.P);
            if (b.Min != null)   // the block's extent, so big blocks count by their size, not just their centre
            {
                yield return CubeGridCoords.GridToLocal(new Vector3I(b.Min[0], b.Min[1], b.Min[2]));
                yield return CubeGridCoords.GridToLocal(new Vector3I(b.Max[0], b.Max[1], b.Max[2]));
            }
        }
        if (p.Armor != null)
            foreach (var a in p.Armor)
                yield return (CubeGridCoords.GridToLocal(new Vector3I(a.Min[0], a.Min[1], a.Min[2])) + CubeGridCoords.GridToLocal(new Vector3I(a.Max[0], a.Max[1], a.Max[2]))) * 0.5f;
    }

    // ================= small helpers =================
    static Matrix Rest(PartRec p) => Matrix.CreateFromQuaternion(Quat(p.RestQ)) * Matrix.CreateTranslation(Vec(p.RestP));
    static float[] V(Vector3 v) => new[] { v.X, v.Y, v.Z };
    static float[] Q(Quaternion q) => new[] { q.X, q.Y, q.Z, q.W };
    static Vector3 Vec(float[] a) => new(a[0], a[1], a[2]);
    static bool _noMesherLogged;
    /// <summary>A typed resource handle as the untyped one armour data carries (the game reinterprets it the same way).</summary>
    static Keen.VRage.Library.Utils.ResourceHandle Untyped<T>(T handle) where T : struct => System.Runtime.CompilerServices.Unsafe.As<T, Keen.VRage.Library.Utils.ResourceHandle>(ref handle);
    static Quaternion Quat(float[] a) => new(a[0], a[1], a[2], a[3]);
}

/// <summary>
/// A body NPC's rifle (its AI pulls the trigger) doesn't fire: the trigger is handed to the NPC's main gun, a weapon block
/// on the arm of the grid it wears (GridNpc). Every other weapon is untouched.
/// </summary>
[GridRobotics.Core.Feature(GridRobotics.Core.Features.GridNpcs)]
[HarmonyLib.HarmonyPatch(typeof(ProjectileWeaponBaseComponent), nameof(ProjectileWeaponBaseComponent.IsShooting), HarmonyLib.MethodType.Setter)]
static class RifleTriggerPatch
{
    static void Prefix(ProjectileWeaponBaseComponent __instance, ref bool value)
    {
        try { if (value && GridNpc.TakeTrigger(__instance, value)) value = false; else if (!value) GridNpc.TakeTrigger(__instance, false); }
        catch { }
    }
}

/// <summary>
/// The AI navigation's record of changed areas (Kythera InvalidationRanges) isn't safe to change from several threads at
/// once, and spawning a grid assembly builds its grids in parallel: each grid's armour tells navigation its area changed,
/// from its own worker thread, and two at once corrupted the record (an endless loop: the game froze). Area updates take
/// turns here; nothing else about them changes.
/// </summary>
[GridRobotics.Core.Feature(GridRobotics.Core.Features.GridNpcs)]
[HarmonyLib.HarmonyPatch]
static class NavInvalidateLock
{
    static readonly object Gate = new();

    static System.Reflection.MethodBase TargetMethod() =>
        HarmonyLib.AccessTools.GetDeclaredMethods(typeof(Keen.VRage.AI.Kythera.KytheraSessionComponent))
            .First(m => m.Name == "InvalidateArea" && m.GetParameters().Length == 3);

    static void Prefix(out bool __state) { System.Threading.Monitor.Enter(Gate); __state = true; }

    static Exception Finalizer(Exception __exception, bool __state)
    {
        if (__state) System.Threading.Monitor.Exit(Gate);
        return __exception;
    }
}

/// <summary>
/// A grid assembly written the way the game writes a blueprint (EntityContainerSerializer: its "grid.json" bundle and
/// "snapshot" files), held in memory and optionally on disk, and read back the way the game loads a blueprint for a paste
/// (EntityContainerDeserializer): each read gives a fresh bundle with its own new entities and every reference inside it
/// (joints, grid groups) intact. The game's container code runs here on an in-memory container whose every step is
/// already finished, so a write or a read completes on the spot.
/// </summary>
public sealed class BundleStore : Keen.Game2.Simulation.RuntimeSystems.Serialization.IEntityContainerAdapter<Keen.Game2.Client.GameSystems.Blueprints.BlueprintMetadata>
{
    readonly Dictionary<string, byte[]> _files = new();
    public string Id => "GridRobotics";
    public Keen.Game2.Client.GameSystems.Blueprints.BlueprintMetadata Meta { get; private set; }
    public int Size => _files.Values.Sum(f => f.Length);

    static BundleStore Make(int version, int build)
    {
        object meta = default(Keen.Game2.Client.GameSystems.Blueprints.BlueprintMetadata);
        typeof(Keen.Game2.Client.GameSystems.Blueprints.BlueprintMetadata).GetProperty("GameVersion")!.SetValue(meta, version);
        typeof(Keen.Game2.Client.GameSystems.Blueprints.BlueprintMetadata).GetProperty("GameBuildNumber")!.SetValue(meta, build);
        return new BundleStore { Meta = (Keen.Game2.Client.GameSystems.Blueprints.BlueprintMetadata)meta };
    }

    /// <summary>The version the game writes blueprints with (its blueprint system's), or 0.0 if it can't be found.</summary>
    public static (int, int) CurrentGameVersion()
    {
        try
        {
            var bp = World.Client?.TryGet<Keen.Game2.Client.GameSystems.Blueprints.BlueprintSystemComponent>();
            var f = HarmonyLib.AccessTools.Field(typeof(Keen.Game2.Client.GameSystems.Blueprints.BlueprintSystemComponent), "GameVersion");
            if (bp != null && f?.GetValue(bp) is Keen.VRage.Library.Utils.VersionExt v) return (v.Version, v.BuildNumber);
        }
        catch (Exception e) { ModLog.Error("blueprint version", e); }
        return (0, 0);
    }

    public static BundleStore Write(EntityBundle bundle, int version, int build)
    {
        var store = Make(version, build);
        using (var ser = new Keen.Game2.Simulation.RuntimeSystems.Serialization.EntityContainerSerializer<Keen.Game2.Client.GameSystems.Blueprints.BlueprintMetadata>(store))
            Finish(ser.Serialize(bundle, null, null));
        return store;
    }

    public EntityBundle Read()
    {
        var post = Keen.VRage.Library.Utils.Singleton<Keen.VRage.Library.Definitions.DefinitionManager>.Instance.GetPostProcessor<Keen.VRage.Core.Game.Definitions.DefaultPrefabsPostProcessor>();
        using var de = new Keen.Game2.Simulation.RuntimeSystems.Serialization.EntityContainerDeserializer<Keen.Game2.Client.GameSystems.Blueprints.BlueprintMetadata>(this, post);
        var t = de.Deserialize();
        if (!t.IsCompleted) throw new InvalidOperationException("the blueprint read did not finish at once");
        return t.GetAwaiter().GetResult();
    }

    static void Finish(Keen.VRage.Library.Threading.Task t)
    {
        if (!t.IsCompleted) throw new InvalidOperationException("the blueprint write did not finish at once");
        t.GetAwaiter().GetResult();   // rethrows a failure
    }

    public void SaveTo(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            foreach (var kv in _files) File.WriteAllBytes(Path.Combine(dir, kv.Key), kv.Value);
        }
        catch (Exception e) { ModLog.Error("saving an npc blueprint", e); }
    }

    /// <summary>A game blueprint folder (grid.json.vrb, snapshot.vrb: the same files as a design's, named with .vrb) read
    /// as a store; its icon, screenshots and container info left out.</summary>
    public static BundleStore LoadGame(string dir, int version, int build)
    {
        try
        {
            if (!Directory.Exists(dir)) return null;
            var store = Make(version, build);
            foreach (var f in Directory.GetFiles(dir))
            {
                string n = Path.GetFileName(f);
                if (n.StartsWith('.') || n.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) continue;
                if (n.EndsWith(".vrb", StringComparison.OrdinalIgnoreCase)) n = n[..^4];
                store._files[n] = File.ReadAllBytes(f);
            }
            return store._files.ContainsKey("grid.json") ? store : null;
        }
        catch (Exception e) { ModLog.Error("loading a game blueprint", e); return null; }
    }

    public static BundleStore LoadFrom(string dir, int version, int build)
    {
        try
        {
            if (!Directory.Exists(dir)) return null;
            var store = Make(version, build);
            foreach (var f in Directory.GetFiles(dir)) store._files[Path.GetFileName(f)] = File.ReadAllBytes(f);
            return store._files.Count > 0 ? store : null;
        }
        catch (Exception e) { ModLog.Error("loading an npc blueprint", e); return null; }
    }

    // ---- the container: files in memory; every operation finishes immediately ----
    public Keen.VRage.Library.Threading.Task<Stream?> TryOpenReadStream(string fileName) =>
        new(_files.TryGetValue(fileName, out var b) ? new MemoryStream(b, false) : null);

    public Keen.VRage.Library.Threading.Task<Stream> OpenWriteStream(string fileName) => new(new FileWriter(this, fileName));

    public Keen.VRage.Library.Threading.Task StoreBlobs(Keen.VRage.Core.Game.Data.BlobSetIndexer blobsIndex, Keen.VRage.Core.Game.Systems.IDataOffloadingSnapshot blobsData) => default;
    public Keen.VRage.Library.Threading.Task ExportBlobs(Keen.VRage.Core.Game.Data.BlobSetIndexer blobsIndex, Keen.VRage.Core.Game.Systems.IStreamedOutBlobs blobsData) => default;
    public Keen.VRage.Library.Threading.Task DeleteUnrelatedBlobs(Keen.VRage.Core.Game.Data.BlobSetIndexer blobsIndex, Keen.VRage.Core.Game.Systems.IStreamedOutBlobs? blobsData = null) => default;
    public Keen.VRage.Library.Threading.Task DeleteFileIfPresent(string fileName) { _files.Remove(fileName); return default; }
    public void Dispose() { }

    sealed class FileWriter : MemoryStream
    {
        readonly BundleStore _store; readonly string _name;
        public FileWriter(BundleStore store, string name) { _store = store; _name = name; }
        protected override void Dispose(bool disposing)
        {
            if (disposing) _store._files[_name] = ToArray();
            base.Dispose(disposing);
        }
    }
}

/// <summary>
/// A body NPC's health bar (the game's floating indicator over a character) is drawn above the head of the grid it
/// wears, not above the small invisible NPC standing between its feet. Every other character is untouched.
/// </summary>
[GridRobotics.Core.Feature(GridRobotics.Core.Features.GridNpcs)]
[HarmonyLib.HarmonyPatch(typeof(Keen.Game2.Client.WorldObjects.Character.CharacterSocialIndicatorComponent), "DrawIndicator")]
static class HealthBarAtHeadPatch
{
    static HarmonyLib.AccessTools.FieldRef<Keen.Game2.Client.WorldObjects.Character.CharacterSocialIndicatorComponent, Keen.Game2.Client.WorldObjects.Character.CharacterSocialIndicatorComponentDefinition> _defRef;
    static HarmonyLib.AccessTools.FieldRef<Keen.Game2.Client.WorldObjects.Character.CharacterSocialIndicatorComponent, Keen.Game2.Client.WorldObjects.Character.CharacterSocialIndicatorComponentDefinition> Def => _defRef ??= HarmonyLib.AccessTools.FieldRefAccess<Keen.Game2.Client.WorldObjects.Character.CharacterSocialIndicatorComponent, Keen.Game2.Client.WorldObjects.Character.CharacterSocialIndicatorComponentDefinition>("_definition");

    static void Prefix(Keen.Game2.Client.WorldObjects.Character.CharacterSocialIndicatorComponent __instance, ref WorldTransform wt, BoundingBoxData bbData)
    {
        try
        {
            if (!GridNpc.HeadNear(wt.Position, out var head)) return;
            // the game puts the bar at the character's box top (extents along its anchor direction): put that point on the head
            var anchor = bbData.BoundingBox.Extents * Def(__instance).AnchorDirection;
            var offset = Vector3.Transform(anchor, wt.Orientation);
            wt = new WorldTransform(head - (Vector3D)offset, wt.Orientation);
        }
        catch { }
    }
}

/// <summary>
/// A body NPC's own small (invisible) character takes no direct hits: its body's blocks are its hit box, and the mod
/// passes their damage on (GridNpc.LinkDamage). Every other character is untouched.
/// </summary>
[GridRobotics.Core.Feature(GridRobotics.Core.Features.GridNpcs)]
[HarmonyLib.HarmonyPatch(typeof(CharacterLifeComponent), nameof(CharacterLifeComponent.DoDamage))]
static class BodyNpcHitBoxPatch
{
    static bool _logged;
    static bool Prefix(CharacterLifeComponent __instance, float damage)
    {
        try
        {
            if (!GridNpc.BlocksDamage(__instance.Entity)) return true;
            if (!_logged) { _logged = true; ModLog.Write($"grid npcs: a hit on a body NPC's own small character ({damage:0.#}) is ignored: its blocks are its hit box"); }
            return false;
        }
        catch { return true; }
    }
}

/// <summary>A body NPC never sprints: its big body would move faster than grids can safely touch the ground (GridNpc.SafeSpeed).</summary>
[GridRobotics.Core.Feature(GridRobotics.Core.Features.GridNpcs)]
[HarmonyLib.HarmonyPatch(typeof(Keen.Game2.Simulation.GameSystems.AI.AIMovementComponent), "SetSprinting")]
static class BodySprintPatch
{
    static void Prefix(Keen.Game2.Simulation.GameSystems.AI.AIMovementComponent __instance, ref bool sprinting)
    {
        try { if (sprinting && GridNpc.IsBodyNpc(__instance.Entity)) sprinting = false; } catch { }
    }
}

/// <summary>A body NPC never crouches: its AI's crouch (taking cover) is turned into standing.</summary>
[GridRobotics.Core.Feature(GridRobotics.Core.Features.GridNpcs)]
[HarmonyLib.HarmonyPatch(typeof(Keen.Game2.Simulation.WorldObjects.Characters.EntityCrouchExtensions), nameof(Keen.Game2.Simulation.WorldObjects.Characters.EntityCrouchExtensions.SetCrouched), new[] { typeof(Entity), typeof(bool) })]
static class BodyCrouchPatch
{
    static void Prefix(Entity entity, ref bool crouched)
    {
        try { if (crouched && GridNpc.IsBodyNpc(entity)) crouched = false; } catch { }
    }
}

/// <summary>
/// A drivable body's cockpit shows the game's own targeting reticle (target-based gyro mode), as a ship's does: the game
/// shows it only on a grid with gyroscope torque and a physics body of its own, which a body (moved by the mod) hasn't.
/// Every other cockpit is untouched.
/// </summary>
[GridRobotics.Core.Feature(GridRobotics.Core.Features.GridNpcs)]
[HarmonyLib.HarmonyPatch(typeof(Keen.Game2.Client.GameSystems.PlayerControl.PlayerInput.InputHandlers.CockpitInputHandlerComponent), "CheckVisibility")]
static class BodyReticleVisiblePatch
{
    static HarmonyLib.AccessTools.FieldRef<Keen.Game2.Client.GameSystems.PlayerControl.PlayerInput.InputHandlers.CockpitInputHandlerComponent, CubeBlockComponent> _blockRef;
    internal static HarmonyLib.AccessTools.FieldRef<Keen.Game2.Client.GameSystems.PlayerControl.PlayerInput.InputHandlers.CockpitInputHandlerComponent, CubeBlockComponent> Block => _blockRef ??= HarmonyLib.AccessTools.FieldRefAccess<Keen.Game2.Client.GameSystems.PlayerControl.PlayerInput.InputHandlers.CockpitInputHandlerComponent, CubeBlockComponent>("_observedBlock");

    static void Postfix(Keen.Game2.Client.GameSystems.PlayerControl.PlayerInput.InputHandlers.CockpitInputHandlerComponent __instance, ref bool __result)
    {
        try
        {
            if (__result) return;
            var grid = Block(__instance)?.Grid?.Entity;
            if (grid != null && GridNpc.BodySeatOf(grid) != null) __result = true;
        }
        catch { }
    }
}

/// <summary>
/// A body's cockpit moves its reticle the mod's way (the game's needs the grid's physics, which a body hasn't) and hands
/// the pilot's aim, keys and trigger to the body. Every other cockpit is untouched.
/// </summary>
[GridRobotics.Core.Feature(GridRobotics.Core.Features.GridNpcs)]
[HarmonyLib.HarmonyPatch(typeof(Keen.Game2.Client.GameSystems.PlayerControl.PlayerInput.InputHandlers.CockpitInputHandlerComponent), "ComputeReticlePositioning")]
static class BodyReticleMovePatch
{
    static HarmonyLib.AccessTools.FieldRef<Keen.Game2.Client.GameSystems.PlayerControl.PlayerInput.InputHandlers.CockpitInputHandlerComponent, Keen.Game2.Simulation.WorldObjects.Movement.MovementInputs> _inputsRef;
    static HarmonyLib.AccessTools.FieldRef<Keen.Game2.Client.GameSystems.PlayerControl.PlayerInput.InputHandlers.CockpitInputHandlerComponent, Keen.Game2.Simulation.WorldObjects.Movement.MovementInputs> Inputs => _inputsRef ??= HarmonyLib.AccessTools.FieldRefAccess<Keen.Game2.Client.GameSystems.PlayerControl.PlayerInput.InputHandlers.CockpitInputHandlerComponent, Keen.Game2.Simulation.WorldObjects.Movement.MovementInputs>("_movementInputs");
    static bool _logged, _errLogged;

    static bool Prefix(Keen.Game2.Client.GameSystems.PlayerControl.PlayerInput.InputHandlers.CockpitInputHandlerComponent __instance)
    {
        try
        {
            var block = BodyReticleVisiblePatch.Block(__instance);
            var grid = block?.Grid?.Entity;
            if (grid == null) return true;
            var key = GridNpc.BodySeatOf(grid);
            if (key == null) return true;
            GridNpc.BodyReticle(key, block, ref Inputs(__instance));
            ReticleKeeper.InBodyCockpit();   // (left, the crosshair is looked after: ReticleKeeper.cs)
            if (!_logged) { _logged = true; ModLog.Write("grid npcs: a body's cockpit shows the game's targeting reticle: the mouse aims the body"); }
            return false;
        }
        catch (Exception e)
        {
            if (!_errLogged) { _errLogged = true; ModLog.Error("grid npc: a body's cockpit reticle", e); }
            return true;
        }
    }
}

/// <summary>
/// A body's cockpit starts in the targeting reticle mode on the client too (GridNpc.TargetGyroMode): set before the
/// game's cockpit input reads it. Every other cockpit is untouched.
/// </summary>
[GridRobotics.Core.Feature(GridRobotics.Core.Features.GridNpcs)]
[HarmonyLib.HarmonyPatch(typeof(Keen.Game2.Client.GameSystems.PlayerControl.PlayerInput.InputHandlers.CockpitInputHandlerComponent), "Activate")]
static class BodyCockpitGyroPatch
{
    static HarmonyLib.AccessTools.FieldRef<Keen.Game2.Client.GameSystems.PlayerControl.PlayerInput.InputHandlers.CockpitInputHandlerComponent, Keen.Game2.Simulation.WorldObjects.CubeBlocks.CockpitComponent> _ckRef;
    static bool _errLogged;

    static void Prefix(Keen.Game2.Client.GameSystems.PlayerControl.PlayerInput.InputHandlers.CockpitInputHandlerComponent __instance)
    {
        try
        {
            var grid = BodyReticleVisiblePatch.Block(__instance)?.Grid?.Entity;
            if (grid == null || GridNpc.BodySeatOf(grid) == null) return;
            var ck = (_ckRef ??= HarmonyLib.AccessTools.FieldRefAccess<Keen.Game2.Client.GameSystems.PlayerControl.PlayerInput.InputHandlers.CockpitInputHandlerComponent, Keen.Game2.Simulation.WorldObjects.CubeBlocks.CockpitComponent>("_cockpitComponent"))(__instance);
            if (ck == null || ck.TargetBasedGyro) return;
            ck.TargetBasedGyro = true;
            ModLog.Write("grid npcs: a body's cockpit (client) set to the targeting reticle mode as its pilot sits: the mouse aims and turns the body");
        }
        catch (Exception e) { if (!_errLogged) { _errLogged = true; ModLog.Error("grid npc: a body's cockpit gyro mode (client)", e); } }
    }
}

/// <summary>
/// A grid NPC's invisible NPC never speaks: its AI's voice lines (calling out targets, reloading, taking cover) are
/// dropped before they start. Every other NPC talks as before.
/// </summary>
[GridRobotics.Core.Feature(GridRobotics.Core.Features.GridNpcs)]
[HarmonyLib.HarmonyPatch(typeof(Keen.Game2.Simulation.GameSystems.AI.NPC.Dialog.NPCDialogComponent), nameof(Keen.Game2.Simulation.GameSystems.AI.NPC.Dialog.NPCDialogComponent.TryBark))]
static class BodyBarkPatch
{
    static bool Prefix(Keen.Game2.Simulation.GameSystems.AI.NPC.Dialog.NPCDialogComponent __instance, ref bool __result)
    {
        try { if (GridNpc.SilenceBark(__instance.Entity)) { __result = false; return false; } } catch { }
        return true;
    }
}

/// <summary>The same for voice lines asked for by kind (BodyBarkPatch).</summary>
[GridRobotics.Core.Feature(GridRobotics.Core.Features.GridNpcs)]
[HarmonyLib.HarmonyPatch(typeof(Keen.Game2.Simulation.GameSystems.AI.NPC.Dialog.NPCDialogComponent), nameof(Keen.Game2.Simulation.GameSystems.AI.NPC.Dialog.NPCDialogComponent.TryBarkType))]
static class BodyBarkTypePatch
{
    static bool Prefix(Keen.Game2.Simulation.GameSystems.AI.NPC.Dialog.NPCDialogComponent __instance, ref bool __result)
    {
        try { if (GridNpc.SilenceBark(__instance.Entity)) { __result = false; return false; } } catch { }
        return true;
    }
}

/// <summary>
/// A landing gear on a grid NPC (a foot) makes no sound: as the foot comes near the ground and leaves it, step after
/// step, the game would click its lock state each time. Every other landing gear (and magnetic plate) sounds as before,
/// a powered-down body's too.
/// </summary>
[GridRobotics.Core.Feature(GridRobotics.Core.Features.GridNpcs)]
[HarmonyLib.HarmonyPatch(typeof(Keen.Game2.Client.WorldObjects.CubeBlocks.Effects.MagneticBlockEffectsComponent), "PlayLockAudio")]
static class BodyLandingGearPatch
{
    static bool Prefix(Keen.Game2.Client.WorldObjects.CubeBlocks.Effects.MagneticBlockEffectsComponent __instance)
    {
        try { return !GridNpc.OnBodyGrid(__instance.Entity); } catch { return true; }
    }
}
