using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Weapons;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.Weapons;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>A fixed weapon block on a mech off its arms (its head, torso, legs): fired at its target as it points there.</summary>
sealed class BodyGun
{
    public ProjectileWeaponBaseComponent Weapon; public int Part; public string Where;
    public bool Firing, GameAimed;                    // shooting; its rounds last turned by the game (a pilot's reticle), not the mod
    public Quaternion Offset = Quaternion.Identity;   // its rounds turned onto the target (the game's own convergence's way)
}

/// <summary>
/// Guns and turrets on a mech's body, not on its arms.
///   fixed guns  left to its AI, each fires at its target once it points within 30 degrees of it: its rounds turned onto
///               it, as the game's own fixed guns turn theirs onto a cockpit's reticle (ConvergeTargetingComponent), never
///               into its own body. Piloted, those on the cockpit's grid are the game's (its hotbar, its reticle); the
///               others fire as the arms' do, picked on the hotbar.
///   turrets     the game's own: they aim, fire and reload from the conveyors by themselves. Only watched for the log.
/// </summary>
public static partial class GridNpc
{
    sealed partial class Body
    {
        public List<BodyGun> BodyGuns = new();
        public List<(Entity Block, int Part)> Turrets = new();
        public double BodyHoldLoggedAt = -100, TurretsLoggedAt = -100, WeaponScanAt = -100; public int TurretLogs, WeaponScanBlocks = -1;
        public HashSet<ProjectileWeaponBaseComponent> ArmGunsSaid = new();   // (new guns on its arms, logged once)
    }

    const float BendMax = 30f * MathF.PI / 180f;   // (the game's fixed guns' MaxConvergenceAngle)
    static bool _bodyGunErrLogged;

    /// <summary>Its fixed guns off the arms and its turrets (MakeHostileAndArmed, as it goes over its blocks).</summary>
    static void NoteBodyWeapon(Body b, Entity blk, ProjectileWeaponBaseComponent weapon, int part)
    {
        if (Find<AutoTargetingComponent>(blk) != null) { b.Turrets.Add((blk, part)); return; }
        if (b.Parts[part].Limb == "arm") return;   // (an arm's: aimed by its arm, GunArms)
        b.BodyGuns.Add(new BodyGun { Weapon = weapon, Part = part, Where = b.Parts[part].Limb.Length > 0 ? b.Parts[part].Limb : part == 0 ? "torso" : "body" });
    }

    static string BodyWeaponsSaid(Body b)
    {
        var guns = b.BodyGuns.Count == 0 ? "no fixed guns off its arms" :
            $"fixed guns off its arms: {string.Join(", ", b.BodyGuns.GroupBy(g => g.Where).Select(x => $"{x.Count()} on its {x.Key}"))} (fired as they point at its target)";
        var turrets = b.Turrets.Count == 0 ? "no turrets" : $"{b.Turrets.Count} turret(s) (the game's own: they aim, fire and reload from its conveyors)";
        return $"{guns}; {turrets}";
    }

    /// <summary>Each tick, after the arms: the body's fixed guns aimed (their rounds turned) and fired.</summary>
    static void BodyGunsTick(Session server, Body b, WorldTransform at, Vector3D? chest, bool steady, double now)
    {
        bool canFire = !b.Riding && !b.Rooted && !b.RigHold && !b.Piloted && chest.HasValue && b.TargetSeen && steady && b.Act.Weapons && !(b.Ally && Humanoids.IsPassive(b.Npc));   // (held by the rig editor: it holds fire)
        string why = null;
        foreach (var g in b.BodyGuns)
        {
            var w = g.Weapon;
            if (b.Detached[g.Part] || !LiveChain(w?.Entity)) continue;
            Vector3D? aimAt = null;
            bool fire;
            if (b.Piloted)
            {
                // the cockpit's own grid: the game's (its hotbar fires them, its reticle turns their rounds)
                if (g.Part == b.SeatPart) { if (g.Firing) StopGun(g); g.GameAimed = true; continue; }
                aimAt = b.PilotAim;
                fire = !b.Riding && !b.Rooted && b.PilotFire && GunPicked(b, w);
            }
            else
            {
                if (g.GameAimed)   // (the game's turn left on it by a pilot's reticle: off)
                {
                    g.GameAimed = false; g.Offset = Quaternion.Identity;
                    try { if (w is ProjectileWeaponComponent pw0) pw0.SetProjectileDirectionOffset(Quaternion.Identity); } catch { }
                }
                if (chest.HasValue) aimAt = LeadFor(b, w, chest.Value);
                fire = canFire;
            }
            bool bent = aimAt.HasValue && BendOnto(g, aimAt.Value);
            if (!bent) Unbend(g);
            if (fire && !b.Piloted && !bent) { fire = false; why ??= $"its {g.Where}'s gun points more than {BendMax * 180 / MathF.PI:0} deg off its target"; }
            if (fire && !ClearGunShot(server, b, w, g.Part, aimAt)) { fire = false; why ??= $"its own body is in its {g.Where}'s gun's line of fire"; }
            if (fire != g.Firing || (b.Piloted && fire && _frame % 10 == 0))
            {
                g.Firing = fire;
                try { if (w.Entity?.Scene != null) w.IsShooting = fire; } catch { }
            }
        }
        if (!b.Piloted && chest.HasValue && why != null && now - b.BodyHoldLoggedAt > 10 && now - b.AcquiredAt > 3)
        {
            b.BodyHoldLoggedAt = now;
            ModLog.Write($"grid npcs: a '{b.Design.Name}''s fixed guns hold fire: {why} (target {(chest.Value - at.Position).Length():0} m away)");
        }
    }

    /// <summary>Where its rounds should meet the target: ahead of it if it moves (a rocket flies a while).</summary>
    static Vector3D LeadFor(Body b, ProjectileWeaponBaseComponent w, Vector3D chest)
    {
        if (b.TargetVel.LengthSquared() <= 0.04f) return chest;
        float speed = 0;
        Vector3D from = chest;
        try
        {
            if (w.LoadedProjectile is Keen.Game2.Simulation.GameSystems.ProjectileSystems.SimulatedProjectileDefinition sp) speed = sp.Velocity;
            from = (w.GetProjectileTransform() * w.Entity.Data.GetWorldTransform()).Position;
        }
        catch { }
        float lead = 0.12f + (speed > 1 ? (float)((chest - from).Length() / speed) : 0f);
        return chest + (Vector3D)(b.TargetVel * MathF.Min(lead, 1.5f));
    }

    /// <summary>
    /// Its rounds turned onto aimAt, if that is within 30 degrees of where it points (the turn is the weapon's own
    /// direction offset, set after its barrel's way: as ConvergeTargetingComponent sets it for a cockpit's reticle).
    /// </summary>
    static bool BendOnto(BodyGun g, Vector3D aimAt)
    {
        if (g.Weapon is not ProjectileWeaponComponent pw) return false;
        try
        {
            var wt = pw.Entity.Data.GetWorldTransform();
            var pt = pw.GetProjectileTransform();
            var f0 = Vector3.Transform(Vector3.Transform(Vector3.Forward, pt.Orientation), Quaternion.Inverse(g.Offset));   // (the barrel's own way)
            var muzzle = (pt * wt).Position;
            var to = (Vector3)(aimAt - muzzle);
            if (to.LengthSquared() < 1f) return false;
            var dir = Vector3.Transform(Vector3.Normalize(to), Quaternion.Inverse(wt.Orientation));
            float cos = Math.Clamp(Vector3.Dot(Vector3.Normalize(f0), dir), -1f, 1f);
            float angle = MathF.Acos(cos);
            if (angle > BendMax) return false;
            var axis = Vector3.Cross(Vector3.Normalize(f0), dir);
            var turn = axis.LengthSquared() > 1e-10f ? Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), angle) : Quaternion.Identity;
            pw.SetProjectileDirectionOffset(turn);
            g.Offset = turn;
            return true;
        }
        catch { return false; }
    }

    static void Unbend(BodyGun g)
    {
        if (g.Offset == Quaternion.Identity) return;
        try { if (g.Weapon is ProjectileWeaponComponent pw && pw.Entity?.Scene != null) pw.SetProjectileDirectionOffset(Quaternion.Identity); } catch { }
        g.Offset = Quaternion.Identity;
    }

    static void StopGun(BodyGun g)
    {
        g.Firing = false;
        try { if (g.Weapon.Entity?.Scene != null) g.Weapon.IsShooting = false; } catch { }
        Unbend(g);
    }

    /// <summary>Every fixed gun off its arms stops (powered down, released); those on parts that fell off are let go.</summary>
    static void StopBodyGuns(Body b, int fallen = -1)
    {
        for (int i = b.BodyGuns.Count - 1; i >= 0; i--)
        {
            var g = b.BodyGuns[i];
            if (fallen >= 0 && g.Part != fallen) continue;
            StopGun(g);
            if (fallen >= 0) b.BodyGuns.RemoveAt(i);
        }
        if (fallen >= 0) b.Turrets.RemoveAll(t => t.Part == fallen || !Live(t.Block));
    }

    /// <summary>
    /// Blocks built onto it since it was made ready (or lost): every 3 s its block count is checked; changed, new fixed guns
    /// off its arms and new turrets are taken on (a gun new on an arm only once it is powered down and up again: its arm's
    /// aim is worked out then).
    /// </summary>
    static void RefreshWeapons(Body b, double now)
    {
        if (now - b.WeaponScanAt < 3) return;
        b.WeaponScanAt = now;
        int n = 0;
        for (int i = 0; i < b.Grids.Length; i++) if (!b.Detached[i] && Live(b.Grids[i])) n += BlocksOf(b.Grids[i]).Count;
        if (n == b.WeaponScanBlocks) return;
        bool first = b.WeaponScanBlocks < 0;
        b.WeaponScanBlocks = n;
        if (first) return;
        b.BodyGuns.RemoveAll(g => { if (LiveChain(g.Weapon?.Entity)) return false; Unbend(g); return true; });
        b.Turrets.RemoveAll(t => !Live(t.Block));
        var known = new HashSet<ProjectileWeaponBaseComponent>(b.BodyGuns.Select(g => g.Weapon).Concat(b.GunArms.SelectMany(a => a.Weapons.Select(x => x.Weapon))).Concat(b.ArmGunsSaid));
        var knownTurrets = new HashSet<Entity>(b.Turrets.Select(t => t.Block));
        int guns = 0, turrets = 0, onArms = 0;
        for (int i = 0; i < b.Grids.Length; i++)
        {
            if (b.Detached[i] || !Live(b.Grids[i])) continue;
            foreach (var blk in BlocksOf(b.Grids[i]))
            {
                var w = Find<ProjectileWeaponBaseComponent>(blk);
                if (w == null || known.Contains(w) || knownTurrets.Contains(blk) || IsGravityGun(blk)) continue;
                int g0 = b.BodyGuns.Count, t0 = b.Turrets.Count;
                NoteBodyWeapon(b, blk, w, i);
                guns += b.BodyGuns.Count - g0; turrets += b.Turrets.Count - t0;
                if (b.BodyGuns.Count == g0 && b.Turrets.Count == t0) { onArms++; b.ArmGunsSaid.Add(w); }
                known.Add(w);
            }
        }
        if (guns + turrets + onArms > 0)
            ModLog.Write($"grid npcs: a '{b.Design.Name}' has weapons built on: {guns} fixed gun(s) off its arms and {turrets} turret(s) taken on" +
                         (onArms > 0 ? $"; {onArms} on its arms (aimed once it's powered down and up again)" : ""));
    }

    /// <summary>Is this gun (its block, or a block it sits in) on the pilot's picked hotbar slot?</summary>
    static bool GunPicked(Body b, ProjectileWeaponBaseComponent w)
    {
        var set = b.PilotGuns;
        if (set == null || set.Count == 0) return false;
        var e = w?.Entity;
        for (int k = 0; k < 4 && Live(e); k++, e = e.TryGet<HierarchyComponent>()?.Parent)
            if (set.Contains(e)) return true;
        return false;
    }

    /// <summary>
    /// Is the gun's line of fire (as its rounds leave, turned) clear of its own body: the first thing along it, out to the
    /// target (60 m at most), isn't one of its other grids? (Its own grid aside: the line starts on it.)
    /// </summary>
    static bool ClearGunShot(Session server, Body b, ProjectileWeaponBaseComponent w, int part, Vector3D? target)
    {
        try
        {
            var physics = server.TryGet<Keen.VRage.Physics.IPhysics>();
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

    // ---- the turrets, watched: what each is doing every 10 s while it has a target or fires (12 lines a body at most)
    static readonly FieldInfo TurretTargetField = typeof(AutoTargetingComponent).GetField("_target", BindingFlags.Instance | BindingFlags.NonPublic);
    static readonly FieldInfo TurretSightField = typeof(AutoTargetingComponent).GetField("_targetLineOfSight", BindingFlags.Instance | BindingFlags.NonPublic);

    static void TurretsTick(Body b, double now)
    {
        if (b.Turrets.Count == 0 || b.TurretLogs >= 12 || now - b.TurretsLoggedAt < 10) return;
        var says = new List<string>();
        bool busy = false;
        foreach (var (blk, part) in b.Turrets)
        {
            if (!Live(blk) || b.Detached[part]) continue;
            try
            {
                var aim = Find<AutoTargetingComponent>(blk);
                var w = Find<ProjectileWeaponBaseComponent>(blk);
                if (aim == null || w == null) continue;
                bool target = aim.Entity.Data.Has<AutoTargetingComponent.TargetTag>();
                string what = "no target";
                if (target)
                {
                    Entity t = null;
                    try
                    {
                        var r = TurretTargetField?.GetValue(aim);
                        t = (r?.GetType().GetProperty("Entity")?.GetValue(r) ?? r?.GetType().GetField("Entity")?.GetValue(r)) as Entity;
                    }
                    catch { }
                    string kind = t == null ? "?" : t.TryGet<CharacterLifeComponent>() == null ? "a grid" : Bodies.Any(x => x.Npc == t) ? "a body NPC" :
                                  Humanoids.FactionOf(t) == null ? "a player" : "an NPC";
                    int sight = -1;
                    try { if (TurretSightField != null) sight = Convert.ToInt32(TurretSightField.GetValue(aim)); } catch { }
                    what = $"target {kind} ({(sight == 2 ? "in sight" : sight == 1 ? "its own grid in the way" : sight == 0 ? "out of sight" : "?")})";
                }
                int ammo = -1;
                try { if (w.Entity.Data.Has<ProjectileWeaponBaseComponent.ProjectileWeaponData>()) ammo = w.Entity.Data.GetReadPtr<ProjectileWeaponBaseComponent.ProjectileWeaponData>().Ammo; } catch { }
                bool shooting = false, reloading = false;
                try { shooting = w.IsShooting; reloading = w.IsReloading; } catch { }
                busy |= target || shooting;
                string on = b.Parts[part].Limb.Length > 0 ? b.Parts[part].Limb : part == 0 ? "torso" : "body";
                says.Add($"{on}: {(aim.IsPowered ? "on" : "OFF")}, {what}{(shooting ? ", firing" : "")}, {(ammo >= 0 ? $"{ammo} round(s) loaded" : "?")}{(reloading ? ", reloading" : "")}");
            }
            catch (Exception e) { says.Add($"? ({e.GetType().Name})"); }
        }
        if (!busy || says.Count == 0) return;
        b.TurretsLoggedAt = now; b.TurretLogs++;
        string owner = "?";
        try { var o = Find<OwnershipComponent>(b.Npc)?.Owner; owner = o.HasValue ? "the NPC's" : "nobody's"; } catch { }
        ModLog.Write($"grid npcs: a '{b.Design.Name}''s turrets ({(b.Ally ? "an ally" : "a hostile")}, its blocks {owner}): {string.Join("; ", says)}");
    }
}
