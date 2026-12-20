using System;
using System.Collections.Generic;
using System.Linq;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Library.Mathematics;
using GridRobotics.Content;
using GridRobotics.Core;
using GridRobotics.Render;
using GridRobotics.Sheets;

namespace GridRobotics.Game;

/// <summary>
/// What an orbital does once called (orbitals sheet): its beacon (a light block, BeaconBlock: a 0.5 m cube with a light
/// on each face) is thrown and the game's physics carries it until it touches down, where it sticks; 5 s after the throw
/// (tuning beacon_fuse_s; the sheet's callinDelayS is no longer read) its effect arrives: "salvo" (Salvo 1-3), the turrets in that Salvo Group on the Orbital Relay's ship fire at points
/// within its radius of the beacon for its seconds; "planet_buster", every turret in the Salvo Groups fires everything it
/// holds (OrbitalGuns). With no relay needed (tuning orbital_relay=off), real game explosions there instead.
/// The beacon items (OrbitalItems: one per orbital, used from the hotbar) decide which
/// orbital is thrown (RoboBrain.ThrowBeacon); everything after the throw lives here.
/// </summary>
public static class Orbitals
{
    sealed class Beacon { public OrbitalsRow S; public BeaconBlock.Handle Block; public Vector3D Pos; public bool Landed; public double LandedAt, ThrownAt; public Vector3 Up; public bool Fired; }
    sealed class Strike { public OrbitalsRow S; public Vector3D Center; public Vector3 Up; public double At; public int Left; }

    static readonly List<Beacon> Beacons = new();
    static readonly List<Strike> Strikes = new();
    static Random _rng = new(1);

    static double Now => RoboBrain.Now;

    /// <summary>A world session started: a fresh random sequence for strike scatter.</summary>
    public static void Start(int seed) => _rng = new Random(seed);

    /// <summary>The world closed: forget every beacon and strike.</summary>
    public static void Clear() { Beacons.Clear(); Strikes.Clear(); BeaconBlock.Clear(); }

    /// <summary>A thrown beacon for this orbital: the bulb light block leaves `from` with velocity `vel`, lit in the
    /// orbital's beacon colour, as bright as its beacon's row in the projectiles sheet says (lightBrightness).</summary>
    public static void Launch(OrbitalsRow s, Vector3D from, Vector3D vel, Vector3 up)
        => Beacons.Add(new Beacon { S = s, Pos = from, Up = up, ThrownAt = Now, Block = BeaconBlock.Throw(from, (Vector3)vel, up, Fx.Hex(s.BeaconColor),
                                                                                           (float)(Projectiles.BeaconOf(s.Id)?.LightBrightness ?? 400)) });

    /// <summary>Client frame.</summary>
    public static void Tick(double dt)
    {
        try { TickBeacons(dt); } catch (Exception e) { ModLog.Error("beacons", e); }
        try { TickStrikes(); } catch (Exception e) { ModLog.Error("strikes", e); }
    }

    // ================= beacons: the thrown bulb light block (BeaconBlock), moved only by the game's physics =================
    static void TickBeacons(double dt)
    {
        foreach (var b in Beacons.ToList())
        {
            var blk = b.Block;
            if (blk.Failed || blk.Lost) { Beacons.Remove(b); ModLog.Write($"beacon gone before the call arrived: {b.S.Name}"); continue; }
            if (!blk.Spawned) continue;
            b.Pos = blk.Settled ? blk.RestPosition : blk.Position;   // (at rest: where it came to rest, before it rose)
            if (!b.Landed)
            {
                if ((b.Pos - World.CameraPos).Length() > 400) { blk.Remove(); Beacons.Remove(b); continue; }
                if (!blk.Settled) continue;
                // the game's physics brought it to rest: the call-in delay starts
                b.Landed = true; b.LandedAt = Now;
                ModLog.Write($"beacon at rest: {b.S.Name}");
            }
            // it goes off 5 s after the throw (tuning beacon_fuse_s), or as soon as it is down if it was still in
            // the air then (off a cliff, say)
            if (!b.Fired && Now - b.ThrownAt >= Fuse)
            {
                b.Fired = true;
                blk.Remove();   // the call arrives where the beacon lies and takes its place
                Arrive(b);
                Beacons.Remove(b);
            }
        }
    }

    /// <summary>A thrown beacon (BeaconThrowables: the flashbang copies) went off where it lay: its orbital arrives there now.
    /// (Its middle a few cm over the ground; the bulb's, which the effects below were placed by, was 0.25 m over it.)</summary>
    public static void ArriveAt(OrbitalsRow s, Vector3D at)
    {
        try
        {
            var up = World.UpAt(at, World.Up);
            Arrive(new Beacon { S = s, Pos = at + (Vector3D)(up * 0.21f), Up = up, Landed = true, Fired = true });
        }
        catch (Exception e) { ModLog.Error($"beacon {s.Id}: its call", e); }
    }

    /// <summary>Seconds from the throw until the call goes off (tuning beacon_fuse_s, 5 by default).</summary>
    static double Fuse => Math.Clamp(Tuning.F("beacon_fuse_s", 5f), 0.5f, 60f);

    /// <summary>The call-in delay is over: the orbital's effect (orbitals sheet, effect column) starts at the beacon.</summary>
    static void Arrive(Beacon b)
    {
        switch (b.S.Effect)
        {
            case "salvo":
            case "planet_buster":
                {
                    // points on the ground anywhere within the call's radius of the beacon, for the Salvo Groups' turrets
                    var points = new List<Vector3D>();
                    for (int i = 0; i < SalvoPoints; i++) points.Add(AimPoint(b.S, b.Pos, b.Up));
                    if (OrbitalRelay.Required)
                    {
                        OrbitalGuns.Request(b.S, b.Pos, points);
                        ModLog.Write($"salvo called: {b.S.Name}, {points.Count} points within {b.S.RadiusM:0} m");
                    }
                    else   // (no relay needed, tuning orbital_relay=off: no ship to answer; game explosions there instead)
                        Strikes.Add(new Strike { S = b.S, Center = b.Pos, Up = b.Up, At = Now, Left = b.S.Effect == "planet_buster" ? 12 : 6 });
                }
                break;
            case "warp":   // (a turret on a Turret Teleporter on a relay ship, warped to where the beacon lay)
                {
                    var up = World.UpAt(b.Pos, b.Up, farPlanets: true);
                    var facing = Vector3.Normalize(Vector3.Cross(up, World.CameraRight));
                    if (!float.IsFinite(facing.X) || facing.LengthSquared() < 0.5f) facing = Vector3.Normalize(Vector3.Cross(up, Vector3.Right + Vector3.Forward * 0.3f));
                    TurretWarp.Begin(b.S, b.Pos - (Vector3D)(up * 0.25f), up, facing);   // (the bulb's centre is 0.25 m over the ground)
                }
                break;
            case "ship_warp":   // (Grid Warp N: the grid Grid Warper N is on warped in above the beacon, or its mech stood there: ShipWarp)
                ShipWarp.Request(b.S, b.Pos);
                Audio.Play(b.S.SoundImpact, b.Pos);
                break;
            case "teleport":   // (the teleport to the Teleporter on a relay ship: the player must stand still)
                Teleporter.Begin(b.S);
                break;
            default:
                ModLog.Write($"orbital {b.S.Id}: unknown effect '{b.S.Effect}'");
                break;
        }
    }

    // ================= orbital strikes =================
    static void TickStrikes()
    {
        foreach (var s in Strikes.ToList())
        {
            if (s.Left <= 0) { Strikes.Remove(s); continue; }
            if (Now < s.At) continue;
            var ground = AimPoint(s.S, s.Center, s.Up);
            Fx.Line(ground + (Vector3D)(s.Up * 300f), ground, new ColorSRGB(255, 240, 200, 220), 0.6f);   // the shell's streak
            Audio.Play(s.S.SoundImpact, ground);
            Blast(ground, 9f);
            s.Left--;
            s.At = Now + 0.7 + _rng.NextDouble() * 0.6;   // (any more: a moment apart)
        }
    }

    /// <summary>Points a salvo's rounds are drawn from.</summary>
    const int SalvoPoints = 64;

    /// <summary>Where one of a salvo's rounds lands: on the ground, at random within its radius of the beacon.</summary>
    static Vector3D AimPoint(OrbitalsRow s, Vector3D center, Vector3 up)
    {
        var a = Vector3.Normalize(Vector3.Cross(up, Vector3.Right + Vector3.Forward * 0.3f));
        var b = Vector3.Cross(up, a);
        double r = Math.Sqrt(_rng.NextDouble()) * s.RadiusM;
        double ang = _rng.NextDouble() * Math.PI * 2;
        var guess = center + (Vector3D)((a * (float)Math.Cos(ang) + b * (float)Math.Sin(ang)) * (float)r);
        return World.Ground(guess, up, 40, 80) ?? guess;
    }

    static readonly Guid MeteorExplosion = new("1982c6d4-161e-4926-be5a-df05b1c766ae");

    /// <summary>A real Space Engineers 2 explosion (craters, damage to whatever is there, effects and sound).</summary>
    static void Blast(Vector3D at, float radius)
    {
        RoboBrain.ServerQueue.Enqueue(server =>
        {
            var explosions = server.TryGet<Keen.Game2.Simulation.GameSystems.Explosions.IExplosions>();
            if (explosions == null) { ModLog.Write("no IExplosions on server session"); return; }
            if (!Keen.VRage.Library.Utils.Singleton<Keen.VRage.Library.Definitions.DefinitionManager>.Instance
                    .TryGetDefinition<Keen.Game2.Simulation.GameSystems.Explosions.ExplosionDefinition>(MeteorExplosion, out var def))
            { ModLog.Write("meteor explosion definition missing"); return; }
            var hit = new Keen.Game2.Simulation.GameSystems.ProjectileSystems.ExplosionHit(def, at, false, 1f, radius / 10f);
            explosions.CreateExplosionAsync(hit, def.CollisionMaterial, true, false);
            ModLog.Write($"game explosion at {at} r={radius}");
        });
    }
}
