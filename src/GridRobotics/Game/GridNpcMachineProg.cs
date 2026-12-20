using System;
using System.Collections.Generic;
using System.Linq;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Weapons;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.Tools;
using Keen.Game2.Simulation.WorldObjects.Tools.Voxels;
using Keen.Game2.Simulation.WorldObjects.Weapons;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>A gun on a regular grid: its block, the part it is on, and the hinges and rotors between it and the main
/// grid (its arm, the one nearest the gun first). None: it is fixed on the main grid, or on pistons only.</summary>
sealed class MachineGun { public BodyGun Gun; public int Part; public int[] Chain = Array.Empty<int>(); }

/// <summary>
/// A regular grid's custom state running a program. While a custom state of a regular grid plays (RigMachines.cs,
/// GridNpcCustom.cs) and it runs a saved program (Grid Programming), or has switches of its own set: what a grid with no
/// NPC can do of a program:
///   Attack enemies   its guns' arms (the hinges and rotors between a gun and the main grid) turn the gun onto the nearest
///                    hostile within its rounds' range: characters (a hostile mech's torso) and hostile grids, as a mech's
///                    guns pick them (GridNpc.Choose), in sight;
///   Defend the player  the same for hostiles within 60 m of the player or of the grid;
///   Weapon use       its guns fire at that target once they point within 30 degrees of it (their rounds turned onto it,
///                    as BodyGuns turn a mech's: the game's own convergence), never with one of its own grids in the way;
///   Tool use         its drills, grinders and welders run (the way a cockpit's tool key runs them: soft).
/// The arms are turned by their joints' own motors (MachineDrive: their own speed, torque and limits), aimed in the poses'
/// space the editor animates in, so a joint's value turns its part as Grid Rigging's would. With no target the arms play
/// the state's clip with the rest of the grid. Turret blocks are the game's, as on any grid. A regular grid with custom
/// states is taken as one by itself once it is in the world (no editor needed for its states to play).
/// </summary>
public static partial class GridNpc
{
    static readonly HashSet<Entity> MachineTried = new();   // grids looked at for MachineAutoTake (each once)
    static readonly string[] AutoTakeSkip = { "(powered down)", "(wreck)", "(GK copy)", "(body)" };
    static readonly HashSet<string> AutoTakeSaid = new(StringComparer.OrdinalIgnoreCase);   // (a name whose grid couldn't be taken: said once)
    static double _autoTakeAt = -100;
    static bool _machineProgErrLogged;
    static readonly Dictionary<string, (int Rev, ProgLibrary.Saved Saved)> SavedProgCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A saved program (Grid Programming) by name, as the simulation reads it (null: none of that name).</summary>
    static ProgLibrary.Saved SavedProgram(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        int rev = ProgLibrary.Rev;
        if (SavedProgCache.TryGetValue(name, out var had) && had.Rev == rev) return had.Saved;
        var s = ProgLibrary.Find(name);
        SavedProgCache[name] = (rev, s);
        return s;
    }

    /// <summary>What of a program a regular grid's custom state has it do now (null: nothing): its saved program's
    /// switches (none: all off), the state's own set over them.</summary>
    static MechProgram MachineProgOf(Machine m)
    {
        var c = m.CustomNow;
        // (a Mecha Relay on it detecting something: its program in place of the state's, the state's jobs over it:
        // GridNpcRelay.cs)
        var relay = !string.IsNullOrEmpty(m.RelayProg) ? SavedProgram(m.RelayProg) : null;
        if (!string.IsNullOrEmpty(m.RelayProg) && relay == null && m.RelayMissing != m.RelayProg)
        {
            m.RelayMissing = m.RelayProg;
            ModLog.Write($"mecha relay: '{m.RelayFrom}' gives '{m.Name}' the program '{m.RelayProg}', which is no saved program now");
        }
        if (c == null && relay == null) return null;
        var runs = relay ?? SavedProgram(c?.Program);
        if (runs == null && (c?.Jobs == null || c.Jobs.Count == 0))
        {
            if (c != null && !string.IsNullOrEmpty(c.Program) && m.ProgMissing != c.Program) { m.ProgMissing = c.Program; ModLog.Write($"machines: '{m.Name}''s custom state '{c.Name}' runs '{c.Program}', which is no saved program now"); }
            return null;
        }
        var p = m.Prog ??= new MechProgram();
        p.Weapons = runs?.Weapons ?? false; p.Tools = runs?.Tools ?? false; p.Attack = runs?.Attack ?? false; p.Defend = runs?.Defend ?? false;
        p.Flight = false; p.Repair = false; p.Gather = false; p.Patrol = false;
        p.Attack = p.Attack && MachineCondOk(m, runs?.Conds, "attack"); p.Defend = p.Defend && MachineCondOk(m, runs?.Conds, "defend");   // (its saved program's job conditions)
        foreach (var (what, on) in c?.Jobs ?? new())
            switch (what)
            {
                case "weapons": p.Weapons = on; break;
                case "tools": p.Tools = on; break;
                case "attack": p.Attack = on; break;
                case "defend": p.Defend = on; break;
            }
        return p.Weapons || p.Tools || p.Attack || p.Defend ? p : null;
    }

    // ================= its arms =================
    /// <summary>Its guns (not turrets: those are the game's) and tools, each gun with its arm's hinges and rotors.</summary>
    static void MachineArms(Machine m, double now)
    {
        m.ArmsAt = now;
        var guns = new List<MachineGun>(); var tools = new List<ArmTool>(); int turrets = 0;
        for (int i = 0; i < m.Grids.Length; i++)
        {
            var g = m.Grids[i];
            if (g == null || !Live(g)) continue;
            foreach (var blk in BlocksOf(g))
            {
                if (!Live(blk)) continue;
                var w = Find<ProjectileWeaponBaseComponent>(blk);
                if (w != null)
                {
                    if (Find<AutoTargetingComponent>(blk) != null) { turrets++; continue; }
                    var had = m.Guns.FirstOrDefault(x => x.Gun.Weapon == w);
                    guns.Add(had ?? new MachineGun { Gun = new BodyGun { Weapon = w, Part = i, Where = "arm" }, Part = i, Chain = MachineChain(m, i) });
                    continue;
                }
                var kind = ToolKindOf(blk);
                if (kind.HasValue) tools.Add(m.Tools.FirstOrDefault(t => t.Block == blk) ?? new ArmTool { Block = blk, Part = i, Kind = kind.Value });
            }
        }
        foreach (var old in m.Guns) if (!guns.Contains(old) && old.Gun.Firing) StopGun(old.Gun);
        foreach (var old in m.Tools) if (!tools.Contains(old)) MachineTool(old, false);
        m.Guns = guns; m.Tools = tools; m.Turrets = turrets;
    }

    /// <summary>The hinges and rotors between a part and the main grid, the part's own joint first.</summary>
    static int[] MachineChain(Machine m, int part)
    {
        var list = new List<int>();
        int k = part;
        for (int n = 0; k > 0 && k < m.Parts.Length && n < m.Parts.Length; n++)
        {
            if (m.Blocks[k] != null && m.Kind[k] == 0 && m.Views[k] != null && m.Views[k].Posable) list.Add(k);
            int up = m.Parts[k].Parent;
            if (up < 0 || up == k) break;
            k = up;
        }
        return list.ToArray();
    }

    /// <summary>What it has, told in a line (the Custom States tab).</summary>
    static string MachineHas(Machine m)
    {
        int armed = m.Guns.Count(g => g.Chain.Length > 0), fixedGuns = m.Guns.Count - armed;
        var has = new List<string>();
        if (armed > 0) has.Add($"{armed} gun(s) on hinge or rotor arms");
        if (fixedGuns > 0) has.Add($"{fixedGuns} fixed gun(s)");
        if (m.Turrets > 0) has.Add($"{m.Turrets} turret(s) (they aim and fire by themselves)");
        foreach (var k in m.Tools.GroupBy(t => t.Kind)) has.Add($"{k.Count()} {k.Key.ToString().ToLowerInvariant()}(s)");
        return has.Count > 0 ? string.Join(", ", has) : "no guns or tools";
    }

    static void MachineTool(ArmTool t, bool on)
    {
        if (t.On == on) return;
        try
        {
            if (t.Block?.Scene == null) { t.On = false; return; }
            if (t.Kind == ArmToolKind.Drill) Find<DrillComponent>(t.Block)?.TrySetPrimaryAction(on, isSoftActivation: true);
            else Find<IntegrityToolComponent>(t.Block)?.TrySetActivation(on, isSoftActivation: true);
            t.On = on;
        }
        catch (Exception e) { t.On = false; if (!_machineProgErrLogged) { _machineProgErrLogged = true; ModLog.Error("machines: switching a tool", e); } }
    }

    // ================= each tick =================
    /// <summary>Each machine tick while its custom state runs a program: its target, its arms turned onto it (their joints'
    /// values put in targets, over the clip's), its guns fired, its tools run.</summary>
    static void MachineProgTick(Session server, Machine m, MechProgram prog, double now, float dt, ref Dictionary<string, float> targets)
    {
        string said = $"{m.CustomNow?.Name}|{m.CustomNow?.Program}|{prog.Weapons}{prog.Tools}{prog.Attack}{prog.Defend}";
        if (!m.ProgOn || now - m.ArmsAt > 10) MachineArms(m, now);
        if (!m.ProgOn || said != m.ProgSaid)
        {
            m.ProgOn = true; m.ProgSaid = said;
            var c = m.CustomNow;
            ModLog.Write($"machines: '{m.Name}''s custom state '{c?.Name}' runs {(string.IsNullOrEmpty(c?.Program) ? "switches of its own" : $"the program '{c.Program}'")}: {ProgSaid(prog)}; it has {MachineHas(m)}");
        }
        // what it aims at (looked for twice a second)
        if (!prog.Attack && !prog.Defend) MachineTargetDrop(m);
        else if (now - m.TargetPickAt > 0.5) { m.TargetPickAt = now; MachineChoose(server, m, prog, now); }
        Vector3D? aimAt = null;
        if (m.Target != null)
        {
            if (!MachineTargetLive(server, m)) MachineTargetDrop(m);
            else
            {
                var p = MachineTargetPoint(m);
                if (dt > 1e-4f && m.TargetSeenAt > 0) m.TargetVel += ((Vector3)(p - m.TargetWas) / dt - m.TargetVel) * 0.2f;
                m.TargetWas = p; m.TargetSeenAt = now;
                aimAt = p;
            }
        }
        // its arms turned onto it
        if (aimAt.HasValue && m.Guns.Any(g => g.Chain.Length > 0))
        {
            var pose = MachinePose(m);
            if (pose != null)
            {
                MachineLearnSigns(m, pose);
                targets ??= new Dictionary<string, float>();
                var claimed = new HashSet<int>();
                foreach (var g in m.Guns)
                    if (g.Chain.Length > 0 && LiveChain(g.Gun.Weapon?.Entity))
                        try { MachineAimArm(m, pose, g, MachineLead(m, g.Gun.Weapon, aimAt.Value), targets, claimed); }
                        catch (Exception e) { if (!_machineProgErrLogged) { _machineProgErrLogged = true; ModLog.Error($"machines: aiming '{m.Name}''s arm", e); } }
            }
        }
        // its guns
        string why = null;
        foreach (var g in m.Guns)
        {
            var w = g.Gun.Weapon;
            if (!LiveChain(w?.Entity)) continue;
            bool fire = false;
            if (aimAt.HasValue)
            {
                var at = MachineLead(m, w, aimAt.Value);
                bool bent = BendOnto(g.Gun, at);
                if (!bent) { Unbend(g.Gun); bent = g.Gun.Weapon is not ProjectileWeaponComponent && MachinePointsAt(w, at, 3f); }   // (a gun whose rounds can't be turned: when it points at it)
                fire = prog.Weapons && bent;
                if (prog.Weapons && !bent) why ??= "its guns don't point within 30 deg of it yet";
                if (fire && !MachineClearShot(server, m, w, at)) { fire = false; why = "one of its own grids is in a gun's line of fire"; }
            }
            else Unbend(g.Gun);
            if (fire != g.Gun.Firing)
            {
                g.Gun.Firing = fire;
                try { if (w.Entity?.Scene != null) w.IsShooting = fire; } catch { }
            }
        }
        if (aimAt.HasValue && why != null && now - m.HoldLoggedAt > 10 && now - m.TargetSince > 3)
        {
            m.HoldLoggedAt = now;
            ModLog.Write($"machines: '{m.Name}''s guns hold fire: {why} (its target {(aimAt.Value - m.Main.Data.GetWorldTransform().Position).Length():0} m away)");
        }
        // its tools
        if (prog.Tools != m.ToolsRun || (prog.Tools && now - m.ArmsAt < 0.01))
        {
            m.ToolsRun = prog.Tools;
            foreach (var t in m.Tools) MachineTool(t, prog.Tools);
        }
    }

    /// <summary>Its program is over (its custom state ended, the editor or a clip took it over, the grid is gone): its
    /// guns stop and straighten, the tools it ran stop, its target is let go.</summary>
    static void MachineProgEnd(Machine m, string why)
    {
        if (!m.ProgOn) return;
        m.ProgOn = false; m.ProgSaid = null;
        foreach (var g in m.Guns) try { if (g.Gun.Firing || g.Gun.Offset != Quaternion.Identity) StopGun(g.Gun); } catch { }
        if (m.ToolsRun) { foreach (var t in m.Tools) MachineTool(t, false); m.ToolsRun = false; }
        MachineTargetDrop(m);
        ModLog.Write($"machines: '{m.Name}''s program stops ({why})");
    }

    // ================= its target =================
    static void MachineTargetDrop(Machine m) { m.Target = null; m.TargetBlock = null; m.TargetSeenAt = -100; m.TargetVel = Vector3.Zero; }

    static bool MachineTargetLive(Session server, Machine m)
    {
        var t = m.Target;
        if (t == null || !Live(t)) return false;
        var life = t.TryGet<CharacterLifeComponent>();
        if (life != null) return life.IsAlive;
        return m.TargetBlock != null && Live(m.TargetBlock);
    }

    static Vector3D MachineTargetPoint(Machine m) =>
        m.Target.TryGet<CharacterLifeComponent>() != null ? AimPoint(m.Target) : m.TargetBlock.Data.GetWorldTransform().Position;

    /// <summary>Does the gun's barrel point within maxDeg degrees of a point?</summary>
    static bool MachinePointsAt(ProjectileWeaponBaseComponent w, Vector3D at, float maxDeg)
    {
        try
        {
            var m = w.GetProjectileTransform() * w.Entity.Data.GetWorldTransform();
            var to = (Vector3)(at - m.Position);
            if (to.LengthSquared() < 1f) return false;
            return Vector3.Dot(Vector3.Normalize(Vector3.Transform(Vector3.Forward, m.Orientation)), Vector3.Normalize(to)) > MathF.Cos(maxDeg * MathF.PI / 180f);
        }
        catch { return false; }
    }

    /// <summary>Where its rounds should meet the target: ahead of it as it moves (a slow round flies a while).</summary>
    static Vector3D MachineLead(Machine m, ProjectileWeaponBaseComponent w, Vector3D at)
    {
        if (m.TargetVel.LengthSquared() <= 0.04f) return at;
        try
        {
            if (w.LoadedProjectile is Keen.Game2.Simulation.GameSystems.ProjectileSystems.SimulatedProjectileDefinition sp && sp.Velocity > 1f)
            {
                var from = (w.GetProjectileTransform() * w.Entity.Data.GetWorldTransform()).Position;
                double t = Math.Min(3.0, (at - from).Length() / sp.Velocity);
                return at + (Vector3D)(m.TargetVel * (float)t);
            }
        }
        catch { }
        return at;
    }

    /// <summary>
    /// The nearest hostile its guns may aim at (as a mech's guns pick them, GridNpc.Choose): characters the game counts
    /// hostile to the grid's owner (a hostile mech by its torso), grids of hostile owners (at their nearest block), within
    /// its guns' rounds' range; for Defend only, within 60 m of the player or of the grid. The one it has stays a little
    /// longer (no switching for a hair). In sight: nothing but its own grids between its first gun and the target.
    /// </summary>
    static void MachineChoose(Session server, Machine m, MechProgram prog, double now)
    {
        var spawner = server.TryGet<Keen.Game2.Simulation.GameSystems.AI.NPC.NPCSpawnerSessionComponent>();
        var relations = server.TryGet<Keen.Game2.Simulation.GameSystems.Relations.IRelations>();
        var mine = m.Main.TryGet<OwnershipComponent>()?.Owner;
        var mw = m.Main.Data.GetWorldTransform();
        Vector3D from = mw.Position;
        float reach = 0;
        foreach (var g in m.Guns)
            try
            {
                if (!LiveChain(g.Gun.Weapon?.Entity)) continue;
                var pr = g.Gun.Weapon.LoadedProjectile; if (pr != null && pr.Range > reach) reach = pr.Range;
                if (reach > 0 && from == mw.Position) from = (g.Gun.Weapon.GetProjectileTransform() * g.Gun.Weapon.Entity.Data.GetWorldTransform()).Position;
            }
            catch { }
        float charRange = reach > 0 ? reach : CharacterRange, gridRange = reach > 0 ? reach : GridRange;
        Vector3D? you = null;
        if (prog.Defend && !prog.Attack) { try { var pc = PlayerCharacter(server); if (pc != null) you = pc.Data.GetWorldTransform().Position; } catch { } }
        float near = DefendNear + MathF.Max(0f, m.Height * 0.5f);
        bool Wanted(Vector3D p)
        {
            if (prog.Attack) return true;
            return (you.HasValue && (p - you.Value).LengthSquared() < DefendNear * DefendNear) || (p - mw.Position).LengthSquared() < near * near;
        }
        var list = new List<(double Score, Entity T, Entity Blk, Vector3D At)>();
        if (spawner != null)
            foreach (var e in server.GetEntitiesOfType<CharacterLifeComponent>())
            {
                try
                {
                    var life = e.TryGet<CharacterLifeComponent>();
                    if (life == null || !life.IsAlive || !Live(e)) continue;
                    if (spawner.GetRelationship(m.Main, e) != Keen.VRage.AI.Perception.Relationship.Hostile) continue;
                    var p = AimPoint(e);
                    double d = (p - from).Length();
                    if (d > charRange || d < 2.0 || !Wanted(p)) continue;
                    list.Add((d - (e == m.Target ? KeepBonus : 0), e, null, p));
                }
                catch { }
            }
        if (mine.HasValue && relations != null)
            foreach (var g in server.GetEntitiesOfType<CubeGridComponent>())
            {
                if (BodyGrids.Contains(g) || GkGrids.Contains(g) || m.Grids.Contains(g)) continue;   // (bodies: aimed at through their NPC; GK's copy: never)
                try
                {
                    var o = g.TryGet<OwnershipComponent>()?.Owner;
                    if (!o.HasValue || relations.GetRelationFromOwners(mine.Value, o.Value) != Keen.Game2.Simulation.GameSystems.Relations.RelationState.Hostile) continue;
                    var gp = g.Data.GetWorldTransform().Position;
                    if ((gp - from).LengthSquared() > (gridRange + 50) * (gridRange + 50)) continue;
                    Entity nb = null; double nd = double.MaxValue; Vector3D np = gp;
                    foreach (var blk in BlocksOf(g))
                    {
                        var bp = blk.Data.GetWorldTransform().Position;
                        double dd = (bp - from).LengthSquared();
                        if (dd < nd) { nd = dd; nb = blk; np = bp; }
                    }
                    if (nb == null || Math.Sqrt(nd) > gridRange || !Wanted(np)) continue;
                    list.Add((Math.Sqrt(nd) + GridPenalty - (g == m.Target ? KeepBonus : 0), g, nb, np));
                }
                catch { }
            }
        int looks = 0;
        foreach (var c in list.OrderBy(x => x.Score))
        {
            if (looks++ >= 8) break;
            if (!MachineSees(server, m, from, c.T, c.At)) continue;
            if (c.T != m.Target)
            {
                m.TargetSince = now; m.TargetSeenAt = -100; m.TargetVel = Vector3.Zero;
                if (now - m.TargetLoggedAt > 5)
                {
                    m.TargetLoggedAt = now;
                    string kind = c.T.TryGet<CharacterLifeComponent>() == null ? "grid" : Bodies.Any(x => x.Npc == c.T) ? "mech" : "character";
                    ModLog.Write($"machines: '{m.Name}' aims at a hostile {kind} {(c.At - from).Length():0} m away ({(prog.Attack ? "attack" : "defend")}; {(prog.Weapons ? "weapons on" : "weapons off: it only aims")})");
                }
            }
            m.Target = c.T; m.TargetBlock = c.Blk;
            return;
        }
        if (m.Target != null) ModLog.Write($"machines: '{m.Name}' has no target now");
        MachineTargetDrop(m);
    }

    /// <summary>Is the target in sight from there: nothing but its own grids (they turn out of the way, and its guns
    /// hold fire while one is in their line) before it?</summary>
    static bool MachineSees(Session server, Machine m, Vector3D from, Entity target, Vector3D at)
    {
        var to = (Vector3)(at - from);
        if (to.LengthSquared() < 0.25f) return true;
        Entity[] theirs = Bodies.FirstOrDefault(x => x.Npc == target)?.Grids;
        foreach (var (_, top) in RayHits(server, from, to))
        {
            if (top != null && m.Grids.Contains(top)) continue;
            if (top == null) return false;   // (the ground)
            if (top == target || (theirs != null && theirs.Contains(top)) || top == GridOf(target)) return true;
            return false;
        }
        return true;
    }

    /// <summary>Is a gun's line of fire (its rounds turned onto the target) clear of the grid's own grids, out to the
    /// target (300 m at most)? Its own grid aside: the line starts on it.</summary>
    static bool MachineClearShot(Session server, Machine m, ProjectileWeaponBaseComponent w, Vector3D at)
    {
        try
        {
            var physics = server.TryGet<Keen.VRage.Physics.IPhysics>();
            if (physics == null || w.Entity?.Scene == null) return true;
            var muzzle = (w.GetProjectileTransform() * w.Entity.Data.GetWorldTransform()).Position;
            var to = (Vector3)(at - muzzle);
            float len = MathF.Min(300f, to.Length());
            if (len < 0.5f) return true;
            var f = Vector3.Normalize(to);
            using var ignored = default(Keen.VRage.Library.Memory.Buffer<Keen.VRage.DCS.Accessors.DEntity>);
            var own = GridOf(w.Entity);
            if (own != null && Live(own)) ignored.Add(own.DEntity);
            using var hits = default(Keen.VRage.Library.Memory.Buffer<Keen.VRage.Physics.Queries.SweepQueryHit, Keen.VRage.Library.Memory.Inline1<Keen.VRage.Physics.Queries.SweepQueryHit>>);
            var args = new Keen.VRage.Core.Game.GameSystems.Queries.RayCastArgs { Position = muzzle + (Vector3D)(f * 0.2f), Direction = f * len, IgnoredEntities = ignored };
            physics.CastRay(hits, in args, Keen.VRage.Physics.CollisionPreset.Closest);
            if (hits.Count == 0) return true;
            var hb = hits[0].Body;
            foreach (var g in m.Grids) if (g != null && g.DEntity == hb) return false;
            return true;
        }
        catch { return true; }
    }

    // ================= aiming an arm =================
    /// <summary>
    /// A gun's arm turned so its barrel points at aimAt: its hinges and rotors, the one nearest the gun first, each turned
    /// as far as its own limits let it toward the line to the target, a few rounds over (each joint's turn moves the gun's
    /// muzzle and the joints beyond it). Done in the poses' space the editor animates in (Grid Rigging's RigFk: a joint's
    /// value turns its part about its pivot and axis by (value - zero) x sign), from where the grid's parts are now. The
    /// values go into targets (MachineDrive sends each joint there by its own motor); a joint another gun's arm took this
    /// tick is left as that one set it.
    /// </summary>
    static void MachineAimArm(Machine m, Matrix[] pose, MachineGun mg, Vector3D aimAt, Dictionary<string, float> targets, HashSet<int> claimed)
    {
        var w = mg.Gun.Weapon;
        var w0 = m.Main.Data.GetWorldTransform();
        var back = Quaternion.Inverse(w0.Orientation);
        var rest0 = m.RestM[0];
        Vector3 ToPose(Vector3D x) => Vector3.Transform(Vector3.Transform((Vector3)(x - w0.Position), back), rest0);
        Vector3 DirToPose(Vector3 v) => Vector3.Normalize(Vector3.TransformNormal(Vector3.Transform(v, back), rest0));
        var wt = w.Entity.Data.GetWorldTransform();
        var pt = w.GetProjectileTransform();
        var barrel = Vector3.Transform(Vector3.Transform(Vector3.Forward, pt.Orientation), Quaternion.Inverse(mg.Gun.Offset));   // (its barrel's own way, its rounds' turn taken off)
        var mz = ToPose((pt * wt).Position);
        var d = DirToPose(Vector3.Transform(barrel, wt.Orientation));
        var tgt = ToPose(aimAt);
        int n = mg.Chain.Length;
        var piv = new Vector3[n]; var ax = new Vector3[n]; var cur = new float[n]; var tot = new float[n]; var use = new bool[n];
        for (int k = 0; k < n; k++)
        {
            int j = mg.Chain[k], up = m.Parts[j].Parent;
            if (up < 0 || up >= pose.Length) return;
            var pd = Matrix.Invert(m.RestM[up]) * pose[up];
            piv[k] = Vector3.Transform(Vec(m.Parts[j].Pivot), pd);
            ax[k] = Vector3.Normalize(Vector3.TransformNormal(Vec(m.Parts[j].Axis), pd));
            use[k] = !claimed.Contains(j) && MachineValue(m, j, out cur[k]);
        }
        for (int it = 0; it < 4; it++)
            for (int k = 0; k < n; k++)
            {
                if (!use[k]) continue;
                var to = tgt - mz;
                if (to.LengthSquared() < 1e-4f) return;
                var t = Vector3.Normalize(to); var a = ax[k];
                var dp = d - a * Vector3.Dot(a, d); var tp = t - a * Vector3.Dot(a, t);
                if (dp.LengthSquared() < 1e-6f || tp.LengthSquared() < 1e-6f) continue;
                dp = Vector3.Normalize(dp); tp = Vector3.Normalize(tp);
                float ang = MathF.Atan2(Vector3.Dot(a, Vector3.Cross(dp, tp)), Vector3.Dot(dp, tp));
                // (the turn's way as the joint matrices turn it: checked, not assumed)
                if (Vector3.Dot(Vector3.TransformNormal(dp, Matrix.CreateFromAxisAngle(a, ang)), tp) < Vector3.Dot(Vector3.TransformNormal(dp, Matrix.CreateFromAxisAngle(a, -ang)), tp)) ang = -ang;
                int j = mg.Chain[k];
                float s = m.Sign[j] == 0f ? 1f : m.Sign[j];
                if (!m.Wrap[j])
                {
                    float want = Math.Clamp(cur[k] + (tot[k] + ang) / s, m.Min[j], m.Max[j]);
                    ang = (want - cur[k]) * s - tot[k];
                }
                if (MathF.Abs(ang) < 1e-5f) continue;
                tot[k] += ang;
                var r = Matrix.CreateTranslation(-piv[k]) * Matrix.CreateFromAxisAngle(a, ang) * Matrix.CreateTranslation(piv[k]);
                mz = Vector3.Transform(mz, r); d = Vector3.Normalize(Vector3.TransformNormal(d, r));
                for (int q = 0; q < k; q++) { piv[q] = Vector3.Transform(piv[q], r); ax[q] = Vector3.Normalize(Vector3.TransformNormal(ax[q], r)); }   // (the joints nearer the gun go round with it)
            }
        for (int k = 0; k < n; k++)
        {
            if (!use[k]) continue;
            int j = mg.Chain[k];
            float s = m.Sign[j] == 0f ? 1f : m.Sign[j];
            targets[m.Keys[j]] = cur[k] + tot[k] / s;
            claimed.Add(j);
        }
    }

    // ================= regular grids with custom states, taken by themselves =================
    /// <summary>Every 2 s: a grid named as a regular grid with custom states (one on) is taken as one, so its states play
    /// (and run their programs) without the editor having picked it this session. One grid a pass; each grid once.</summary>
    static void MachineAutoTake(Session server, double now)
    {
        if (now - _autoTakeAt < 2.0) return;
        _autoTakeAt = now;
        if (MachineRigs.IsEmpty) return;
        var want = new HashSet<string>(MachineRigs.Where(kv => kv.Value?.Custom != null && kv.Value.Custom.Any(c => c != null && c.On)).Select(kv => kv.Key), StringComparer.OrdinalIgnoreCase);
        if (want.Count == 0) return;
        MachineTried.RemoveWhere(e => !Live(e));
        foreach (var g in server.GetEntitiesOfType<CubeGridComponent>())
        {
            if (MachineTried.Contains(g) || !Live(g) || BodyGrids.Contains(g) || GkGrids.Contains(g)) continue;
            string name = "";
            try { name = g.TryGet<CubeGridComponent>()?.DisplayName.ToString()?.Trim() ?? ""; } catch { }
            if (name.Length == 0 || name.Equals("Grid", StringComparison.OrdinalIgnoreCase) || name.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) continue;
            if (AutoTakeSkip.Any(x => name.EndsWith(x, StringComparison.OrdinalIgnoreCase))) continue;   // (the mod's own: a body's, a wreck, GK's copy)
            if (!want.Contains(SafeName(name))) continue;
            MachineTried.Add(g);
            if (Machines.Any(x => x.Grids.Contains(g))) continue;
            try
            {
                var m = MachineFor(server, g, false, out string why);
                if (m != null) ModLog.Write($"machines: '{m.Name}' has custom states: taken as a regular grid by itself, so they play (and run their programs) without the editor");
                // (each is tried once, said once)
                else if (AutoTakeSaid.Add(name)) ModLog.Write($"machines: '{name}' has custom states, but a grid of that name couldn't be taken ({why}); other grids of the name are tried without a word");
            }
            catch (Exception e) { ModLog.Error($"machines: taking '{name}' for its custom states", e); }
            return;   // (one a pass: reading a big grid's blocks takes a moment)
        }
    }
}
