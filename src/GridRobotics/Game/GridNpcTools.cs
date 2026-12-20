using System;
using System.Collections.Generic;
using System.Linq;
using Keen.Game2.Simulation.GameSystems.EntityDetection;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.Tools;
using Keen.Game2.Simulation.WorldObjects.Tools.Voxels;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>A tool block a body carries on an arm.</summary>
enum ArmToolKind { Grinder, Welder, Drill }

sealed class ArmTool
{
    public Entity Block; public int Part; public ArmToolKind Kind;
    public bool On;                       // switched on by the mod (soft: the terminal's own switch still wins)
    public double OffSince = -1;          // wanted off since (it lingers a moment: no flicker)
    public double SafeT = -1; public string Unsafe;   // what its reach would hurt besides its target, checked now and then
}

/// <summary>
/// Tools on a grid mech's arms. The tools are switched on the way a cockpit's tool key does it
/// (IntegrityToolComponent.TrySetActivation / DrillComponent. TrySetPrimaryAction, soft), so power, conveyors, ore and
/// components work as on any grid. Its AI:
/// - grinders and drills are close-range weapons: the arm reaches the tool at its target, and on it goes once the target is
///   in the tool's reach; a body with no gun walks up to its target (the mod walks it, its AI resting, as it backs away);
/// - welders mend its own body, and the friendly grids within the arm's reach, from what its conveyors bring;
/// - never on while its reach takes in its own body, a friend or a friendly grid (a grinder leaves its own grid alone).
/// Piloted, the cockpit's hotbar runs them (the game's own click), and an arm aims its tools at the reticle while their slot
/// is picked.
/// </summary>
public static partial class GridNpc
{
    sealed partial class Body
    {
        public List<GunArm> ToolArms = new();   // arms holding tools and no gun
        public bool ClosingIn; public Entity CloseInFrom; public float CloseInStop, CloseInCheckD; public int CloseInTries;
        public double CloseInAt, CloseInCheckT, CloseInNext, CloseInLoggedAt = -100, ToolOnAt = -100, ToolLoggedAt = -100, HoldToolLoggedAt = -100;
        public Entity RepairBlock; public double RepairPickT = -100;
        public bool RepairLogged, MeleeLogged;
    }

    static readonly System.Reflection.FieldInfo AreaDetectorField =
        HarmonyLib.AccessTools.Field(typeof(AreaIntegrityToolEntityDetectorComponent), "_areaDetector");
    static bool _toolErrLogged;

    /// <summary>A grinder, a welder (its tool adds integrity), a drill; null: no tool.</summary>
    static ArmToolKind? ToolKindOf(Entity blk)
    {
        try
        {
            var it = Find<IntegrityToolComponent>(blk);
            if (it != null) return it.Definition != null && it.Definition.IntegrityChange > 0 ? ArmToolKind.Welder : ArmToolKind.Grinder;
            if (Find<DrillComponent>(blk) != null) return ArmToolKind.Drill;
        }
        catch { }
        return null;
    }

    /// <summary>The top of the arm part i is on (a twist at the very top left above it): everything from it down aims as one.</summary>
    static int ShoulderOf(Body b, int i)
    {
        int sh = i;
        while (b.Parts[sh].Parent >= 0 && b.Parts[b.Parts[sh].Parent].Limb == "arm" && b.Parts[b.Parts[sh].Parent].Side == b.Parts[i].Side) sh = b.Parts[sh].Parent;
        // a twist at the arm's top (a robotic elbow turning the arm on the torso): the shoulder is the part on its hinge;
        // the twist stays one of the arm's joints, above it
        while (b.Parts[sh].Twist && sh != i)
        {
            int k = i;
            while (b.Parts[k].Parent != sh) k = b.Parts[k].Parent;
            sh = k;
        }
        return sh;
    }

    /// <summary>
    /// Where a tool works: the ball its blocks are ground or welded in (the area detector's sphere), a drill's cutting
    /// shape (its detector's middle, about 1.5 m round). False: not known (the block going).
    /// </summary>
    static bool ToolSphere(ArmTool t, out Vector3D c, out float r)
    {
        c = default; r = 1.5f;
        if (t.Block?.Scene == null) return false;
        var bw = t.Block.Data.GetWorldTransform();
        try
        {
            ShapeEntityDetectorComponent det = null;
            if (t.Kind != ArmToolKind.Drill)
            {
                var area = Find<AreaIntegrityToolEntityDetectorComponent>(t.Block);
                var sphere = area != null ? AreaDetectorField?.GetValue(area) as SphereShapeEntityDetectorComponent : null;
                sphere ??= Find<SphereShapeEntityDetectorComponent>(t.Block);
                if (sphere != null) { det = sphere; r = MathF.Max(0.5f, sphere.Definition.QueryRadius); }
            }
            det ??= Find<ShapeEntityDetectorComponent>(t.Block);
            if (det != null)
            {
                c = det.GetTransform().Position;
                if ((c - bw.Position).LengthSquared() < 30.0 * 30.0) return true;   // (not the world's origin: no dummy for it)
            }
        }
        catch { }
        c = bw.Position + (Vector3D)(Vector3.Transform(Vector3.Forward, bw.Orientation) * 2.5f);
        r = 1.5f;
        return true;
    }

    /// <summary>The arms of tools: a tool on a gun arm rides along with the gun (on as its target comes into reach).</summary>
    static void MakeToolArms(Body b, List<(Entity Block, int Part, ArmToolKind Kind)> found)
    {
        foreach (var (blk, i, kind) in found)
        {
            var t = new ArmTool { Block = blk, Part = i, Kind = kind };
            int sh = ShoulderOf(b, i);
            var gun = b.GunArms.FirstOrDefault(a => a.Shoulder == sh);
            if (gun != null) { gun.Tools.Add(t); continue; }
            // the way it points: from the block to where it works
            var bw = blk.Data.GetWorldTransform();
            var dir = Vector3.Transform(Vector3.Forward, bw.Orientation);
            if (ToolSphere(t, out var c, out _))
            {
                var to = (Vector3)(c - bw.Position);
                if (to.LengthSquared() > 0.04f) dir = Vector3.Normalize(to);
            }
            var arm = ArmFor(b, b.ToolArms, i, blk, b.Grids[i], dir);
            arm.Tools.Add(t);
        }
        var all = b.GunArms.Concat(b.ToolArms).Where(a => a.Tools.Count > 0).ToList();
        if (all.Count > 0)
            ModLog.Write($"grid npcs: '{b.Design.Name}' has tools on its arms: {string.Join(", ", all.Select(a => $"{a.Name}: {string.Join("+", a.Tools.Select(t => t.Kind.ToString().ToLowerInvariant()))}{(a.Weapons.Count > 0 ? " (beside its gun)" : "")}"))}" +
                         "; grinders and drills are used on its target up close, welders mend its body and friendly grids; piloted, its cockpit hotbar runs them");
    }

    static bool Melee(GunArm a) => a.Tools.Any(t => t.Kind != ArmToolKind.Welder);
    static bool Welds(GunArm a) => a.Tools.Any(t => t.Kind == ArmToolKind.Welder);

    /// <summary>Has the body a grinder or drill left on it?</summary>
    static bool CanTool(Body b) =>
        b.GunArms.Concat(b.ToolArms).Any(a => !b.Detached[a.Shoulder] && a.Tools.Any(t => t.Kind != ArmToolKind.Welder && !b.Detached[t.Part] && Live(t.Block)));

    /// <summary>The arm it fights with first: a gun arm, else an arm with a grinder or drill, or an Energy Blade's own arm
    /// (GridNpcMelee.cs) (null: none).</summary>
    static GunArm FightArm(Body b) => b.GunArms.FirstOrDefault() ?? b.ToolArms.FirstOrDefault(a => (Melee(a) || BladeLeads(b, a)) && !b.Detached[a.Shoulder]);

    /// <summary>Is one of this arm's tools on the pilot's picked hotbar slot?</summary>
    static bool ToolArmPicked(Body b, GunArm arm)
    {
        if (arm.Gears.Any(g => g.State != GearState.Down)) return true;   // (its hand gear held out or locked: GridNpcGears.cs)
        var set = b.PilotGuns;
        if (set == null || set.Count == 0) return false;
        foreach (var blk in arm.Tools.Select(t => t.Block).Append(arm.Gravity))
        {
            var e = blk;
            for (int k = 0; k < 4 && Live(e); k++, e = e.TryGet<HierarchyComponent>()?.Parent)
                if (set.Contains(e)) return true;
        }
        return false;
    }

    /// <summary>
    /// Piloted, an arm whose gun or tool isn't picked on the cockpit's hotbar is held down at its side, raised once it
    /// is.
    /// </summary>
    static bool ArmLowered(Body b, GunArm arm)
    {
        if (!b.Piloted || ArmPicked(b, arm) || ToolArmPicked(b, arm)) return false;
        if (!b.ArmsDownLogged) { b.ArmsDownLogged = true; ModLog.Write($"grid npcs: a piloted '{b.Design.Name}' holds its {arm.Name} at its side (its gun or tool isn't picked on the hotbar)"); }
        return true;
    }

    /// <summary>
    /// An arm with nothing to aim at hangs limp and swings as a free arm does (its upper arm on its spring, its forearm a
    /// pendulum on its elbow: PoseM; in flight FlightTurn), not held pointed down at its side or ahead: its pilot hasn't
    /// picked its gun or tool (ArmLowered), or, left to its AI, it has no target or goal yet (idle). In flight first, as a
    /// held aim fell back to the arm as built whenever its sway reached into the torso; walking too. Eased in and out over
    /// LimpEase (LimpW; DriveBody blends the poses), aimed again from where it swung to. Not while riding, holding on with
    /// its hand gear or hauling freight.
    /// </summary>
    static bool Limp(Body b, GunArm arm, bool lowered, bool idle, double dt)
    {
        bool limp = (lowered || idle) && !b.Riding && arm.Gears.All(g => g.State == GearState.Down)
                    && !(arm.Gravity != null && b.Freight != FreightPhase.None);
        float step = (float)Math.Max(0, dt) / LimpEase;
        arm.LimpW = limp ? MathF.Min(1f, arm.LimpW + step) : MathF.Max(0f, arm.LimpW - step);
        if (limp && !arm.Limp)
        {
            string why = lowered ? "its gun or tool isn't picked on the hotbar" : "nothing to aim at";
            if (b.Flying && !b.LimpLogged) { b.LimpLogged = true; ModLog.Write($"grid npcs: a flying '{b.Design.Name}''s {arm.Name} hangs limp and swings as a free arm does ({why})"); }
            else if (!b.Flying && !b.LimpWalkLogged) { b.LimpWalkLogged = true; ModLog.Write($"grid npcs: a '{b.Design.Name}''s {arm.Name} swings as a free arm as it walks ({why}); aimed again, it eases up from where it swung"); }
        }
        arm.Limp = limp;
        return limp;
    }
    const float LimpEase = 0.35f;   // s from aimed to limp, and back

    /// <summary>
    /// Down at its side: hanging a little out to its own side and ahead (clear of its leg), as its torso is turned; in
    /// flight swaying limp: as its flight swings it (lagging what it does) and a slow sway of its own, eased in with
    /// the flight's pose. On the ground they hang still.
    /// </summary>
    static Vector3 SideDown(Body b, GunArm arm, Quaternion torsoTurn)
    {
        float side = b.Parts[arm.Shoulder].Pivot != null && b.Parts[arm.Shoulder].Pivot[0] < 0 ? -1f : 1f;
        float s = side > 0 ? 1f : 0f;
        float fwd = 0f, outward = 0.25f;
        var fp = b.Pose;
        if (fp.Blend > 0f)
        {
            float k = fp.Blend, ts = fp.SwayT;
            var wl = fp.TurnLocal;
            // (out on a turn's outer side, back as its front comes up)
            fwd = k * (fp.ArmP + 0.2f * MathF.Sin(ts * 1.05f + s * 1.9f) + 0.08f * MathF.Sin(ts * 0.43f + s * 2.6f) - 0.15f * Math.Clamp(wl.X, -2f, 2f));
            outward += k * (0.1f * MathF.Sin(ts * 0.8f + s * 1.7f) + 0.04f * MathF.Sin(ts * 1.6f + s) + 0.15f * Math.Clamp(wl.Y, -1.5f, 1.5f) * side);
        }
        float f = 0.29f + Math.Clamp(fwd, -0.6f, 0.8f);
        var dir = new Vector3(side * MathF.Max(0.08f, outward), -MathF.Cos(f), -MathF.Sin(f));
        return Vector3.Transform(Vector3.Normalize(dir), torsoTurn);
    }

    static void SetTool(Body b, ArmTool t, bool on)
    {
        if (t.On == on) return;
        try
        {
            if (t.Block?.Scene == null) { t.On = false; return; }
            if (t.Kind == ArmToolKind.Drill) Find<DrillComponent>(t.Block)?.TrySetPrimaryAction(on, isSoftActivation: true);
            else Find<IntegrityToolComponent>(t.Block)?.TrySetActivation(on, isSoftActivation: true);
            t.On = on;
            if (on) b.ToolOnAt = ServerClock.Elapsed.TotalSeconds;
        }
        catch (Exception e)
        {
            t.On = false;
            if (!_toolErrLogged) { _toolErrLogged = true; ModLog.Error("grid npc: switching a tool on its arm", e); }
        }
    }

    /// <summary>Every tool the mod switched on, off (powered down, gone, a part shot off).</summary>
    static void ToolsOff(Body b, int part = -1)
    {
        foreach (var arm in b.GunArms.Concat(b.ToolArms))
            foreach (var t in arm.Tools)
                if (part < 0 || t.Part == part) SetTool(b, t, false);
    }

    /// <summary>A part fell off: its tools are off and gone from its arms.</summary>
    static void DropTools(Body b, int part)
    {
        ToolsOff(b, part);
        foreach (var arm in b.GunArms.Concat(b.ToolArms))
        {
            arm.Tools.RemoveAll(t => t.Part == part);
            if (arm.GravityPart == part) { arm.Gravity = null; arm.GravityPart = -1; }
        }
        b.GravityGuns.RemoveAll(g => g.Part == part);
        b.ToolArms.RemoveAll(a => (a.Tools.Count == 0 && a.Gravity == null && a.Gears.Count == 0 && !ArmHasBlade(b, a)) || b.Detached[a.Shoulder]);
    }

    static bool Damaged(Entity blk)
    {
        var c = blk?.TryGet<CubeBlockComponent>();
        return c != null && !c.IsDestroyed && (c.HealthIntegrity < 0.999f || c.BuildProgress < 0.999f);
    }

    /// <summary>A grid that isn't the enemy's: owned, and not hostile to the body's NPC.</summary>
    static bool FriendlyGrid(Session server, Body b, Entity grid)
    {
        var mine = Find<OwnershipComponent>(b.Npc)?.Owner;
        var o = Find<OwnershipComponent>(grid)?.Owner;
        if (!mine.HasValue || !o.HasValue) return false;
        var relations = server.TryGet<Keen.Game2.Simulation.GameSystems.Relations.IRelations>();
        return relations != null && relations.GetRelationFromOwners(mine.Value, o.Value) != Keen.Game2.Simulation.GameSystems.Relations.RelationState.Hostile;
    }

    /// <summary>
    /// What a grinder's or drill's reach (centre c, radius r) would hurt besides its target: its own body (a grinder leaves
    /// its own grid alone, as the game does), its own NPC, a friend, another body or grid that isn't hostile. Null: nothing.
    /// </summary>
    static string HurtsFriend(Session server, Body b, ArmTool t, Vector3D c, float r)
    {
        const float block = 1.3f;   // a large block's half size, about (its cells, not its middle, meet the ball)
        double near = (r + block) * (r + block);
        for (int i = 0; i < b.Grids.Length; i++)
        {
            var g = b.Grids[i];
            if (!Live(g) || (t.Kind == ArmToolKind.Grinder && i == t.Part)) continue;
            foreach (var blk in BlocksOf(g))
                if (blk != t.Block && (blk.Data.GetWorldTransform().Position - c).LengthSquared() < near) return "its own body";
        }
        var spawner = server.TryGet<Keen.Game2.Simulation.GameSystems.AI.NPC.NPCSpawnerSessionComponent>();
        foreach (var e in server.GetEntitiesOfType<CharacterLifeComponent>())
        {
            if (e == b.Target) continue;
            var life = e.TryGet<CharacterLifeComponent>();
            if (life == null || !life.IsAlive) continue;
            if (e != b.Npc && spawner != null && spawner.GetRelationship(b.Npc, e) == Keen.VRage.AI.Perception.Relationship.Hostile) continue;
            var w = e.Data.GetWorldTransform();
            var mid = w.Position + (Vector3D)(Vector3.Transform(Vector3.Up, w.Orientation) * 0.9f);
            if ((mid - c).LengthSquared() < (r + 1.0) * (r + 1.0)) return e == b.Npc ? "its own NPC" : "a friend";
        }
        Entity targetGrid = b.Target != null && b.Target.TryGet<CharacterLifeComponent>() == null ? b.Target : null;
        foreach (var gr in server.GetEntitiesOfType<CubeGridComponent>())
        {
            if (gr == targetGrid || b.Grids.Contains(gr)) continue;
            if ((gr.Data.GetWorldTransform().Position - c).LengthSquared() > 300.0 * 300.0) continue;
            bool friendly;
            var other = BodyGrids.Contains(gr) ? Bodies.FirstOrDefault(x => x.Grids != null && x.Grids.Contains(gr)) : null;
            if (other != null) friendly = other.Npc != b.Target && (spawner == null || spawner.GetRelationship(b.Npc, other.Npc) != Keen.VRage.AI.Perception.Relationship.Hostile);
            else friendly = FriendlyGrid(server, b, gr) || Find<OwnershipComponent>(gr)?.Owner == null;   // (unowned: only the one it targets)
            if (!friendly) continue;
            foreach (var blk in BlocksOf(gr))
                if ((blk.Data.GetWorldTransform().Position - c).LengthSquared() < near) return other != null ? "a friendly body" : "a friendly grid";
        }
        return null;
    }

    /// <summary>
    /// A damaged block for this welding arm to mend: of its own body, or of a friendly grid near it, within what the arm
    /// can reach (its length and the welder's ball); the nearest to the welder. Chosen again twice a second.
    /// </summary>
    static Entity RepairBlock(Session server, Body b, GunArm arm, WorldTransform at, double now)
    {
        if (now - b.RepairPickT < 0.5 && (b.RepairBlock == null || (Live(b.RepairBlock) && Damaged(b.RepairBlock)))) return b.RepairBlock;
        b.RepairPickT = now;
        b.RepairBlock = null;
        var welder = arm.Tools.FirstOrDefault(t => t.Kind == ArmToolKind.Welder && Live(t.Block));
        if (welder == null || b.Parts[arm.Shoulder].Pivot == null || !ToolSphere(welder, out var c, out float r)) return null;
        var shoulder = (new RelativeTransform(Vec(b.Parts[arm.Shoulder].Pivot), Quaternion.Identity) * at).Position;
        double reach = arm.Reach + r + 1.3;
        double best = double.MaxValue;
        void Consider(Entity blk)
        {
            if (!Damaged(blk)) return;
            var p = blk.Data.GetWorldTransform().Position;
            if ((p - shoulder).LengthSquared() > reach * reach) return;
            double d = (p - c).LengthSquared();
            if (d < best) { best = d; b.RepairBlock = blk; }
        }
        for (int i = 0; i < b.Grids.Length; i++) if (!b.Detached[i] && Live(b.Grids[i])) foreach (var blk in BlocksOf(b.Grids[i])) Consider(blk);
        foreach (var gr in server.GetEntitiesOfType<CubeGridComponent>())
        {
            if (BodyGrids.Contains(gr) || GkGrids.Contains(gr) || (gr.Data.GetWorldTransform().Position - shoulder).LengthSquared() > 200.0 * 200.0) continue;
            if (!FriendlyGrid(server, b, gr)) continue;
            foreach (var blk in BlocksOf(gr)) Consider(blk);
        }
        if (b.RepairBlock != null && !b.RepairLogged)
        {
            b.RepairLogged = true;
            bool own = b.Grids.Any(g => g != null && b.RepairBlock.TryGet<CubeBlockComponent>()?.Grid?.Entity == g);
            ModLog.Write($"grid npcs: a '{b.Design.Name}' mends {(own ? "its own body" : "a friendly grid")} with the welder on its {arm.Name} (what its conveyors bring)");
        }
        return b.RepairBlock;
    }

    /// <summary>Is a damaged block (its own, a friend's) in this welder's ball?</summary>
    static bool RepairInReach(Session server, Body b, Vector3D c, float r)
    {
        double near = (r + 1.3) * (r + 1.3);
        for (int i = 0; i < b.Grids.Length; i++)
            if (!b.Detached[i] && Live(b.Grids[i]))
                foreach (var blk in BlocksOf(b.Grids[i]))
                    if ((blk.Data.GetWorldTransform().Position - c).LengthSquared() < near && Damaged(blk)) return true;
        foreach (var gr in server.GetEntitiesOfType<CubeGridComponent>())
        {
            if (BodyGrids.Contains(gr) || GkGrids.Contains(gr) || (gr.Data.GetWorldTransform().Position - c).LengthSquared() > 200.0 * 200.0 || !FriendlyGrid(server, b, gr)) continue;
            foreach (var blk in BlocksOf(gr))
                if ((blk.Data.GetWorldTransform().Position - c).LengthSquared() < near && Damaged(blk)) return true;
        }
        return false;
    }

    /// <summary>
    /// Each tick: the tool arms aim (at the target up close, at a block to mend, at the pilot's reticle with their slot
    /// picked; else held ready ahead, as a gun arm is) and every tool on the body is switched on or off. Their poses go
    /// after the gun arms' in aims (the same order as GunArms then ToolArms).
    /// </summary>
    static void ToolArmsTick(Session server, Body b, WorldTransform at, Vector3D? chest, Quaternion torsoTurn, bool reacted, List<ArmAim> aims, double now, double dt)
    {
        var ray = Vector3.Transform(Vector3.Forward, at.Orientation);
        foreach (var arm in b.GunArms) foreach (var t in arm.Tools) DriveTool(server, b, arm, t, chest, now);
        foreach (var arm in b.ToolArms)
        {
            if (b.BladeArms.Count > 0 && MeleeArmTick(server, b, arm, at, chest, torsoTurn, reacted, aims, now, dt)) continue;   // (its Energy Blade has the arm now: GridNpcMelee.cs)
            Vector3D? goal = null;
            if (b.Piloted) { if (b.PilotAim.HasValue && ToolArmPicked(b, arm)) goal = b.PilotAim; }
            else if (FreightAim(b, arm) is Vector3D cargo) goal = cargo;   // (its gravity gun on the freight: GridNpcFreight.cs)
            else if (Melee(arm) && chest.HasValue && b.Target != null && b.Act.Tools && (b.TargetSeen || NearTarget(b, at))) goal = chest;
            else if (Digging(b, now) && arm.Tools.Any(t => t.Kind == ArmToolKind.Drill)) goal = b.DigAt;   // (gathering: its drill on the ground, GridNpcProgram.cs)
            else if (Welds(arm) && !b.Mindless && b.Act.Tools)
            {
                var fix = RepairBlock(server, b, arm, at, now);
                if (fix != null) goal = fix.Data.GetWorldTransform().Position;
            }
            // from the tool block toward its goal
            var aimWorld = ray;
            var lead = arm.Tools.FirstOrDefault(t => Live(t.Block))?.Block ?? (Live(arm.Gravity) ? arm.Gravity : null) ?? arm.Gears.Select(g => g.Block).FirstOrDefault(Live);
            if (goal.HasValue && lead != null)
            {
                var to = (Vector3)(goal.Value - lead.Data.GetWorldTransform().Position);
                if (to.LengthSquared() > 0.25f) aimWorld = Vector3.Normalize(to);
            }
            var aimLocal = Vector3.Transform(aimWorld, Quaternion.Inverse(at.Orientation));
            var want = Vector3.Transform(KeepToSide(Vector3.Transform(aimLocal, Quaternion.Inverse(torsoTurn)), b.Parts[arm.Shoulder].Pivot[0]), torsoTurn);
            if (!b.Piloted && !reacted && goal.HasValue && goal == chest) want = arm.Aim;   // still looking: a moment before it reaches
            bool lowered = ArmLowered(b, arm);
            if (lowered) want = SideDown(b, arm, torsoTurn);
            Limp(b, arm, lowered, !b.Piloted && !goal.HasValue, dt);
            if (GearHolds(arm)) want = arm.Aim;   // (its hand gear holds on to something: the arm stays put)
            {
                float size = Math.Max(1f, b.Design.Height / 1.8f);
                float maxRate = MathF.Max(1.2f, 3.6f / MathF.Sqrt(size)) * (b.Piloted ? 1.5f : 1f);
                maxRate = MathF.Min(maxRate, ArmSafeSpeed / MathF.Max(0.5f, arm.Reach));
                float off = MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(arm.Aim), Vector3.Normalize(want)), -1f, 1f));
                float speedWant = MathF.Min(off * 3.5f, maxRate);
                arm.Speed += Math.Clamp(speedWant - arm.Speed, -8f * (float)dt, 8f * (float)dt);
                arm.Aim = TurnToward(arm.Aim, want, 1f, MathF.Max(0, arm.Speed) * (float)dt);
            }
            // posed as a gun arm is (a tool held across the hand turns at its wrist)
            if (arm.LimpW >= 1f) { }   // (nothing to aim at: posed as a free arm, swinging limp)
            else if (RigFdkAim(b, arm) is ArmAim fdk) aims.Add(fdk);   // (its "aim" clip poses it, its hand aims it: GridNpcFdk.cs)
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
                var ta = Vector3.Transform(arm.Aim, Quaternion.Inverse(torsoTurn));
                float pitch = MathF.Asin(Math.Clamp(ta.Y / MathF.Max(1e-4f, ta.Length()), -1f, 1f));
                float swing = pitch > 0.35f ? MathF.Min(1.2f, 0.85f * (pitch - 0.35f)) : 0f;
                aims.Add(new ArmAim { Of = arm, BarrelPart = arm.BarrelPart, Part = arm.Elbow, Chain = arm.ElbowChain, Barrel0 = arm.Barrel0, Dir = arm.Aim, Ready = arm.ElbowReady,
                                      Hang = arm.Shoulder, Swing = swing });
            }
            else aims.Add(new ArmAim { Of = arm, BarrelPart = arm.BarrelPart, Part = arm.Shoulder, Chain = arm.Chain, Barrel0 = arm.Barrel0, Dir = arm.Aim, Ready = arm.ShoulderReady });
            foreach (var t in arm.Tools) DriveTool(server, b, arm, t, goal ?? chest, now);
        }
        if (!b.Piloted) MaybeCloseIn(server, b, at, chest, now);
    }

    /// <summary>
    /// One tool, on or off: a grinder or drill once its target is in its reach (and nothing friendly is); a welder while
    /// something of its own or a friend's is damaged in its ball. Piloted: the cockpit's hotbar runs it, the mod lets go.
    /// </summary>
    static void DriveTool(Session server, Body b, GunArm arm, ArmTool t, Vector3D? goal, double now)
    {
        if (b.Piloted || b.Mindless || !b.Act.Tools || b.Detached[t.Part] || !Live(t.Block)) { SetTool(b, t, false); return; }   // (no Mecha Brain: it mends nothing by itself; its program's tool use off: none runs)
        if (!ToolSphere(t, out var c, out float r)) { SetTool(b, t, false); return; }
        bool want = false;
        if (t.Kind == ArmToolKind.Drill && Digging(b, now))
        {
            // gathering (GridNpcProgram.cs): its drill runs once it is over the place it works (a drill cuts only the ground)
            want = (b.DigAt.Value - c).LengthSquared() < (r + 4.0) * (r + 4.0);
        }
        else if (t.Kind == ArmToolKind.Welder)
        {
            if (now - t.SafeT > 0.5) { t.SafeT = now; t.Unsafe = RepairInReach(server, b, c, r) ? null : "nothing to mend"; }
            want = t.Unsafe == null;
        }
        else if (goal.HasValue && b.Target != null)
        {
            float pad = b.Target.TryGet<CharacterLifeComponent>() != null ? 0.7f : 1.3f;
            want = (goal.Value - c).LengthSquared() < (r + pad) * (r + pad);
            if (want)
            {
                if (now - t.SafeT > 0.2) { t.SafeT = now; t.Unsafe = HurtsFriend(server, b, t, c, r); }
                if (t.Unsafe != null)
                {
                    if (now - b.HoldToolLoggedAt > 10) { b.HoldToolLoggedAt = now; ModLog.Write($"grid npcs: a '{b.Design.Name}' holds its {t.Kind.ToString().ToLowerInvariant()}: {t.Unsafe} is in its reach"); }
                    SetTool(b, t, false); t.OffSince = -1;
                    return;
                }
            }
        }
        if (want)
        {
            t.OffSince = -1;
            if (!t.On)
            {
                SetTool(b, t, true);
                if (t.On && now - b.ToolLoggedAt > 10)
                {
                    b.ToolLoggedAt = now;
                    ModLog.Write($"grid npcs: a '{b.Design.Name}' turns on the {t.Kind.ToString().ToLowerInvariant()} on its {arm.Name} ({(t.Kind == ArmToolKind.Welder ? "something to mend in its reach" : "its target in its reach")}; the block works as on any grid: power, conveyors)");
                }
            }
        }
        else if (t.On)
        {
            if (t.OffSince < 0) t.OffSince = now;
            else if (now - t.OffSince > 0.5) { SetTool(b, t, false); t.OffSince = -1; }
        }
    }

    // ================= walking up to its target (a body whose only weapons are grinders and drills) =================
    const float CloseInFar = 80f;   // no further than this: past it, its own AI brings it closer

    /// <summary>A body with grinders or drills and no gun to fire, its target out of their reach: the mod walks it up.</summary>
    static void MaybeCloseIn(Session server, Body b, WorldTransform at, Vector3D? chest, double now)
    {
        if (b.ClosingIn || b.BackingOff || b.Legless || b.Held || b.Flying || b.CustomDriving || now < b.CloseInNext) return;
        if (b.Target == null || !chest.HasValue || now - b.AcquiredAt < 1.0 || CanFire(b)) return;
        if (MeleeCloseIn(server, b, at, chest.Value, now)) return;   // (an Energy Blade to swing: its reach says how near, GridNpcMelee.cs)
        if (!ToolCloseIn(b, out var arm, out var t, out float stop)) return;
        b.CloseInStop = stop;
        var up = Vector3.Transform(Vector3.Up, at.Orientation);
        var rel = (Vector3)(chest.Value - at.Position); rel -= up * Vector3.Dot(rel, up);
        float d = rel.Length();
        if (d <= b.CloseInStop || d > CloseInFar) return;
        if (!ClearBehind(server, b, at, rel / d)) { b.CloseInNext = now + 2; return; }
        try { Find<Keen.VRage.AI.BehaviorTree.Components.BehaviorTreeComponent>(b.Npc)?.Stop(); } catch { }
        var mv = b.Npc.TryGet<Keen.Game2.Simulation.GameSystems.AI.AIMovementComponent>();
        try { mv?.ClearFacingOverride(); } catch { }
        try { mv?.Stop(); } catch { }
        b.ClosingIn = true; b.CloseInFrom = b.Target; b.CloseInAt = b.CloseInCheckT = now; b.CloseInCheckD = d; b.CloseInTries = 0; b.CloseInBlade = false;
        if (now - b.CloseInLoggedAt > 10)
        {
            b.CloseInLoggedAt = now;
            ModLog.Write($"grid npcs: a '{b.Design.Name}' walks up to its target ({d:0.0} m off) to use the {t.Kind.ToString().ToLowerInvariant()} on its {arm.Name} (in reach at {b.CloseInStop:0.0} m; its own AI rests meanwhile)");
        }
    }

    /// <summary>The grinder or drill a body walks up to use (on its longest such arm) and how near it must stand: from the
    /// NPC's middle, about the arm's length and the tool's ball out (where the shoulder is aside).</summary>
    static bool ToolCloseIn(Body b, out GunArm arm, out ArmTool t, out float stop)
    {
        t = null; stop = 0f;
        arm = b.ToolArms.Where(a => Melee(a) && !b.Detached[a.Shoulder]).OrderByDescending(a => a.Reach).FirstOrDefault();
        if (arm == null) return false;
        t = arm.Tools.FirstOrDefault(x => x.Kind != ArmToolKind.Welder && Live(x.Block));
        if (t == null || !ToolSphere(t, out _, out float r)) return false;
        var sp = b.Parts[arm.Shoulder].Pivot;
        float side = sp != null ? MathF.Sqrt(sp[0] * sp[0] + sp[2] * sp[2]) : 0f;
        stop = MathF.Max(1.2f, side + arm.Reach * 0.8f + r * 0.5f);
        return true;
    }

    /// <summary>
    /// Each tick while it walks up: toward the target, turning to face it; in reach it stands there facing it while its
    /// tools work (its AI still resting). It stops when the target is gone or another chosen, when it gets no closer (a
    /// wall, a drop), or when its tools haven't been on it for a while (the target out of the arms' reach from there).
    /// </summary>
    static void UpdateCloseIn(Session server, Body b, double now)
    {
        if (!b.ClosingIn) return;
        if (b.Piloted) { b.ClosingIn = false; b.CloseInFrom = null; return; }
        if (b.Legless || b.Held || b.Flying) { EndCloseIn(b, now, "it can't walk now", 2); return; }
        var t = b.CloseInFrom;
        if (t == null || b.Target != t || !Alive(server, t)) { EndCloseIn(b, now, "its target is gone or another chosen", 1); return; }
        if (CanFire(b)) { EndCloseIn(b, now, "it has a gun to fire", 2); return; }
        if (b.CloseInBlade && !CanBlade(b) && !(b.Act.Tools && CanTool(b))) { EndCloseIn(b, now, "its Melee is off or its blades are gone", 2); return; }   // (GridNpcMelee.cs)
        Vector3D tp;
        try { tp = TargetPoint(b); } catch { EndCloseIn(b, now, "its target is gone", 1); return; }
        var at = b.Npc.Data.GetWorldTransform();
        var up = Vector3.Transform(Vector3.Up, at.Orientation);
        var rel = (Vector3)(tp - at.Position); rel -= up * Vector3.Dot(rel, up);
        float d = rel.Length();
        bool working = now - Math.Max(b.ToolOnAt, b.MeleeSwungAt) < 6;   // (its tools on, or its blade swung: GridNpcMelee.cs)
        if (d > CloseInFar + 10) { EndCloseIn(b, now, "its target is far off", 2, d); return; }
        if (now - b.CloseInAt > 12 && !working)
        {
            b.Ignored[t] = now + 10; b.TargetFrame = -1000;
            EndCloseIn(b, now, "it can't get its tools on it from where it can stand", 3, d);
            return;
        }
        var stick = Vector3.Zero;
        if (d > b.CloseInStop)
        {
            var dir = d > 0.1f ? rel / d : Vector3.Zero;
            if (now - b.CloseInCheckT >= 1.0)
            {
                if (b.CloseInCheckD - d < 0.3f || !ClearBehind(server, b, at, dir))
                {
                    if (++b.CloseInTries > 3) { b.Ignored[t] = now + 10; b.TargetFrame = -1000; EndCloseIn(b, now, "it gets no closer (a wall, a drop)", 3, d); return; }
                }
                else b.CloseInTries = 0;
                b.CloseInCheckT = now; b.CloseInCheckD = d;
            }
            var local = Vector3.Transform(dir, Quaternion.Inverse(at.Orientation)); local.Y = 0;
            float big = MathF.Max(MathF.Abs(local.X), MathF.Abs(local.Z));
            if (big > 1e-4f) stick = local / big * MathF.Min(b.StickMax, b.WalkStick * 1.5f);
        }
        else { b.CloseInCheckT = now; b.CloseInCheckD = d; b.CloseInTries = 0; b.CloseInAt = working ? now : b.CloseInAt; }
        float yaw = 0;
        var lt = Vector3.Transform((Vector3)(tp - at.Position), Quaternion.Inverse(at.Orientation));
        if (lt.X * lt.X + lt.Z * lt.Z > 0.25f)
        {
            float off = MathF.Atan2(lt.X, -lt.Z);
            float size = Math.Max(1f, b.Design.Height / 1.8f);
            float perTick = MathF.Max(0.5f, 1.4f / MathF.Sqrt(size)) / 60f;
            if (MathF.Abs(off) > 0.035f) yaw = Math.Clamp(off, -perTick, perTick);
        }
        b.Npc.Data.Set(new Keen.Game2.Simulation.WorldObjects.Movement.ControlData { Movement = stick, Rotation = new Vector3(0, yaw, 0) });
    }

    /// <summary>It stops walking up: its own AI takes over again.</summary>
    static void EndCloseIn(Body b, double now, string why, double wait, float d = -1)
    {
        b.ClosingIn = false; b.CloseInFrom = null; b.CloseInNext = now + wait;
        try { b.Npc.Data.Set(new Keen.Game2.Simulation.WorldObjects.Movement.ControlData()); } catch { }
        var mv = b.Npc.TryGet<Keen.Game2.Simulation.GameSystems.AI.AIMovementComponent>();
        try { mv?.ClearFacingOverride(); } catch { }
        try { mv?.Stop(); } catch { }
        var tree = Find<Keen.VRage.AI.BehaviorTree.Components.BehaviorTreeComponent>(b.Npc);
        try { if (tree != null) TreePaused?.SetValue(tree, false); } catch (Exception e) { ModLog.Error("grid npc: waking its AI after walking up", e); }
        if (now - b.CloseInLoggedAt > 10 || why.StartsWith("it can't") || why.StartsWith("it gets"))
        {
            b.CloseInLoggedAt = now;
            ModLog.Write($"grid npcs: a '{b.Design.Name}' stops walking up to its target: {why}{(d >= 0 ? $" ({d:0.0} m from it)" : "")}; its own AI takes over again");
        }
    }
}
