using System;
using System.Linq;
using Keen.Game2.Simulation.GameSystems.Explosions;
using Keen.Game2.Simulation.GameSystems.ProjectileSystems;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.BlockOctrees;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.GameSystems.Gravity;
using Keen.VRage.Core.Game.GameSystems.Queries;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Memory;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Data;
using Keen.VRage.Physics.Queries;
using GridRobotics.Content;
using GridRobotics.Core;
using GridRobotics.Render;
using GridRobotics.Sheets;

namespace GridRobotics.Game;

/// <summary>
/// The Teleporter block (Mod SDK content, tools/teleporter: a 2.5 m light armor block with a window in its top over a
/// light in a cabled housing; underneath, the game's own light block, so its control panel sets the light's colour and
/// brightness; it costs what the game's large Reactor costs) and the Teleport Call that brings the player back to one.
///
/// The Teleport Call (orbitals sheet) goes through the Orbital Relay (OrbitalRelay) as the other calls do: its beacon
/// (the Teleport Beacon item, OrbitalItems) can be thrown only with the relay in range and a working Teleporter on its
/// grid (the player's ship). When its beacon has come to rest and its call-in delay is over, the teleport triangulates
/// for 5 seconds: the game's HUD says to stand still, jets of the game's ion thruster flame swirl round the player, ever
/// faster, from round their feet up their body until it is enveloped in spinning light (TeleportSwirl), and the ion
/// engines' hum rises (the game's own ship sound, its Velocity driven from rest to full speed). Standing still all that time, the player is put on
/// the Teleporter by the game's own teleport (as its admin tools teleport a player), standing on its window, at rest,
/// upright to the gravity there. Moving more than a step, the teleport fails: the triangulated charge goes off on them at
/// once, the game's own meteor explosion with its fire blue (3 m across). It fails the same way when something stands
/// where they would arrive (a block built onto the pad, another grid, anything in a player's space there): a space-time
/// anomaly, warned of on the game's HUD. Every notice of the teleport's is on the game's HUD, where its own warnings are.
/// </summary>
public static class Teleporter
{
    /// <summary>The Teleporter's block definition (make_teleporter_mod.py: its PowerableBlockDefinition).</summary>
    internal static readonly Guid Block = new("c524180d-b20f-4e0a-a0e9-f1268799264a");
    /// <summary>The failed teleport's explosion: the game's meteor explosion in blue (make_teleporter_mod.py).</summary>
    static readonly Guid Backfire = new("04acc794-900d-124f-df81-9bae1f5f00aa");
    /// <summary>The game's large Reactor (its PowerableBlockDefinition): the Teleporter costs what it costs.</summary>
    static readonly Guid Reactor = new("b3c2c4c7-3ebe-44b7-9ebf-a9906897621f");

    const double Triangulating = 5.0;   // seconds the player must stand still
    const float Step = 0.35f;           // moved further than this from where it began: the teleport fails
    const double Brace = 1.0;           // seconds to come to a stop first ("stand still"), before the triangulating starts
    const float HumTop = 300f;          // the ion hum's Velocity (m/s) at the end: the top of its range
    const float HumMass = 30000f;       // the ion hum's ship Mass (kg): a middling ship's engines
    // the space a player stands in on the pad, tested before they're sent there: points at these heights above where
    // they'd stand, at its middle and 8 round it PadRadius out (about a player's width), each reaching PadReach round it
    static readonly float[] PadHeights = { 0.15f, 0.45f, 0.75f, 1.05f, 1.35f, 1.65f, 1.85f };
    const float PadRadius = 0.3f, PadReach = 0.15f;
    const string AnomalyText = "Warning: SPACE-TIME ANOMALY DETECTED!";

    static Keen.VRage.Library.Definitions.DefinitionManager Defs => Keen.VRage.Library.Utils.Singleton<Keen.VRage.Library.Definitions.DefinitionManager>.Instance;

    /// <summary>Is this block a Teleporter?</summary>
    internal static bool IsTeleporter(Entity block) => block?.TryGet<CubeBlockComponent>()?.Definition?.Guid == Block;

    // ================= triangulating (client) =================
    sealed class Jump
    {
        public OrbitalsRow S;
        public Entity Target;   // the Teleporter picked (the Teleport Pad), or null: the nearest (the beacon)
        public Vector3D From;
        public Vector3 Up;
        public double Start;
        public Keen.VRage.Audio.IAudioEventInstance Hum;
    }

    static Jump _jump;
    static bool _reported;

    /// <summary>Is a teleport triangulating (or about to)? (Read from the server too: a beacon item's use.)</summary>
    public static bool Busy => _jump != null;

    /// <summary>The world closed: no teleport in progress.</summary>
    public static void Clear()
    {
        if (_jump != null) Quiet(_jump);
        _jump = null;
        _reported = false;
        TeleportSwirl.Clear();
    }

    /// <summary>The Teleport Call's row (its colour and sounds): the Teleport Pad's teleport is the beacon's.</summary>
    internal static OrbitalsRow CallRow => GridRobotics.Sheets.Data.Orbitals.FirstOrDefault(r => r.Effect == "teleport");

    /// <summary>Client: the Teleport Call's beacon arrived (target null: the nearest Teleporter in the relay network), or the
    /// Teleport Pad confirmed (the Teleporter picked): the teleport triangulates where the player stands.</summary>
    public static void Begin(OrbitalsRow s, Entity target = null)
    {
        if (_jump != null) { Hud.Show("A teleport is already triangulating", Hud.Kind.Warning); return; }
        if (!World.HasPlayer) return;
        if (!OrbitalRelay.InRange) { Hud.Show("Teleport failed: out of relay range", Hud.Kind.RelayLost); return; }
        if (OrbitalRelay.Teleporters == 0) { Hud.Show("Teleport failed: no working Teleporter", Hud.Kind.Error); return; }
        if (Seated) { Hud.Show("Teleport failed: leave your seat first", Hud.Kind.Warning); return; }
        // a moment to stop first (Brace: where they stand is taken when it ends), then the triangulating
        _jump = new Jump { S = s, Target = target, From = World.PlayerPos, Up = World.CharUp, Start = RoboBrain.Now + Brace,
                           Hum = Audio.Start("snd_teleport_hum", World.PlayerPos + (Vector3D)World.CharUp) };   // (on the player)
        // the game's own ship engine sound as its ion engines play it (GridThrustEffectsComponentDefinition): a middling
        // ship, heard from close by, accelerating (Load), running (OnOff 0: 1 is the thrust ending); its Velocity rises as
        // it triangulates (Tick)
        bool ion = Audio.SetLabel(_jump.Hum, "ShipType", "Ion");
        var set = new[] { ("Mass", HumMass), ("Distance", 0f), ("Load", 1f), ("OnOff", 0f), ("Velocity", 0f) }
            .Where(p => Audio.Set(_jump.Hum, p.Item1, p.Item2)).Select(p => p.Item1).ToList();
        if (ion) set.Insert(0, "ShipType");
        Hud.Show($"Stand still: triangulating ({Triangulating:0} s)", Hud.Kind.Warning);
        ModLog.Write($"teleport: triangulating at {World.PlayerPos} (the hum {(_jump.Hum != null ? "playing, its " + (set.Count > 0 ? string.Join(", ", set) : "no parameters") + " set" : "not playing")})");
    }

    /// <summary>The hum stops: the engines' thrust ending (as the game ends a ship's), fading out; the swirl goes.</summary>
    static void Quiet(Jump j)
    {
        Audio.Set(j.Hum, "OnOff", 1f);
        Audio.Stop(j.Hum);
        TeleportSwirl.Hide();
    }

    /// <summary>Client frame: the teleport triangulating. Moved: it fails; still to the end: it sends the player.</summary>
    public static void Tick()
    {
        var j = _jump;
        if (j == null) return;
        double t = RoboBrain.Now - j.Start;
        if (!World.HasPlayer)   // (dead, or gone)
        {
            _jump = null;
            Quiet(j);
            ModLog.Write("teleport: the player is gone; the teleport stopped");
            return;
        }
        Audio.Place(j.Hum, World.PlayerPos + (Vector3D)j.Up);
        if (t < 0)   // (coming to a stop: where they stand when it ends is where it triangulates)
        {
            j.From = World.PlayerPos;
            Show(j, t);
            return;
        }
        float moved = (float)(World.PlayerPos - j.From).Length();
        if (moved > Step || Seated)
        {
            _jump = null;
            Quiet(j);
            Hud.Show("Teleport failed: you moved", Hud.Kind.Error);
            ModLog.Write($"teleport: failed after {t:0.0} s (moved {moved:0.00} m)");
            var at = World.PlayerPos;
            var up = World.CharUp;
            RoboBrain.ServerQueue.Enqueue(server => Backlash(server, at, up));
            return;
        }
        float k = (float)Math.Min(1.0, t / Triangulating);
        Audio.Set(j.Hum, "Velocity", k * HumTop);   // (the engines' hum rising as a ship speeds up)
        if (t >= Triangulating)
        {
            _jump = null;
            Quiet(j);
            var at = World.PlayerPos;
            var look = World.CameraForward;
            var up = World.CharUp;
            var row = j.S;
            var target = j.Target;
            RoboBrain.ServerQueue.Enqueue(server => Send(server, row, at, look, up, target));
            return;
        }
        Show(j, t);
    }

    /// <summary>The triangulation, as the player sees it: the swirl of ion flame round them (TeleportSwirl), from the
    /// moment they're told to stand still; without it, the old rings (Draw).</summary>
    static void Show(Jump j, double t)
    {
        float k = (float)Math.Clamp(t / Triangulating, 0.0, 1.0);   // (0 while coming to a stop)
        if (!TeleportSwirl.Show(j.From, j.Up, t + Brace, k)) Draw(j, t);
    }

    /// <summary>The old triangulation (no swirl in the game): a ring in the beacon's colour closing in round the feet,
    /// another rising up the body.</summary>
    static void Draw(Jump j, double t)
    {
        var c = Fx.Hex(j.S.BeaconColor);
        var up = j.Up;
        var a = Vector3.Cross(up, World.CameraRight);
        if (a.LengthSquared() < 1e-4f) a = Vector3.Cross(up, Vector3.Forward);
        a = Vector3.Normalize(a);
        var b = Vector3.Cross(up, a);
        float k = (float)Math.Clamp(t / Triangulating, 0.0, 1.0);   // (0 while coming to a stop)
        float r = 0.95f - 0.55f * k;
        double spin = Math.Max(0, t) * (2 + 6 * k);
        const int n = 18;
        for (int i = 0; i < n; i++)
        {
            double ang = spin + i * Math.PI * 2 / n;
            var dir = a * (float)Math.Cos(ang) + b * (float)Math.Sin(ang);
            Fx.Glow(j.From + (Vector3D)(dir * r + up * 0.05f), 0.035f + 0.02f * k, c);          // round the feet, closing in
            Fx.Glow(j.From + (Vector3D)(dir * 0.45f + up * (0.1f + 1.7f * k)), 0.03f, c);      // rising up the body
        }
    }

    /// <summary>Is the player in a seat (a cockpit, a chair): controlling something other than their own character?</summary>
    static bool Seated => World.PlayerSeated;

    // ================= the teleport (server) =================
    static void Tell(string text, Hud.Kind kind = Hud.Kind.Info) => Hud.Post(text, kind);

    /// <summary>Server: the triangulation held: the player onto the Teleporter on the relay's grid, by the game's own
    /// teleport, at rest. Something standing where they'd arrive: a space-time anomaly, and the charge goes off on them
    /// where they are, as when they move.</summary>
    static void Send(Session server, OrbitalsRow call, Vector3D at, Vector3 look, Vector3 up, Entity pick = null)
    {
        try
        {
            // the one picked (the Teleport Pad), else the nearest the relay network reaches (the beacon)
            Entity tp;
            if (pick != null)
            {
                if (pick.Scene == null || !OrbitalRelay.TeleporterBlocks.Contains(pick) || !OrbitalRelay.Working(pick))
                { Tell("Teleport failed: that Teleporter isn't working or in relay range", Hud.Kind.Error); return; }
                tp = pick;
            }
            else
                tp = OrbitalRelay.TeleporterBlocks.Where(e => e.Scene != null && OrbitalRelay.Working(e))
                                                  .OrderBy(e => (e.Data.GetWorldTransform().Position - at).LengthSquared()).FirstOrDefault();
            if (tp == null) { Tell("Teleport failed: no working Teleporter", Hud.Kind.Error); return; }
            string tpName = OrbitalRelay.Find<FunctionalBlockComponent>(tp)?.DisplayName.ToString()?.Trim();
            string ship = tp.TryGet<CubeBlockComponent>()?.Grid?.Entity?.TryGet<CubeGridComponent>()?.DisplayName.ToString() ?? OrbitalRelay.Ship;
            if (string.IsNullOrEmpty(tpName)) tpName = "Teleporter";
            var ch = CharacterAt(server, at);
            if (ch == null) { Tell("Teleport failed: it lost track of you", Hud.Kind.Error); ModLog.Write($"teleport: no character found at {at}"); return; }
            var target = Arrival(server, tp, look);
            var blocked = Obstruction(server, tp, target, ch);
            if (blocked != null)
            {
                ModLog.Write($"teleport: {call.Name}: the Teleporter '{tpName}' on '{ship}' is blocked ({blocked}): a space-time anomaly; the charge goes off on the player");
                Backlash(server, at, up);
                Tell(AnomalyText, Hud.Kind.Error);
                Tell("Teleport failed: the Teleporter is blocked", Hud.Kind.Error);
                return;
            }
            ch.Data.Teleport(in target);
            if (ch.Data.Has<RigidBodyData>()) ch.Data.Set(default(RigidBodyData));   // (arrives at rest)
            var sound = call.SoundImpact;
            RoboBrain.ClientLater(() => Audio.Play(sound));
            Tell($"Teleported to '{Hud.Name(tpName, 22)}'", Hud.Kind.Done);
            ModLog.Write($"teleport: {call.Name}: to the Teleporter '{tpName}' on '{ship}' at {target.Position}");
        }
        catch (Exception e) { ModLog.Error("teleport", e); Tell("Teleport failed", Hud.Kind.Error); }
    }

    /// <summary>Where the player arrives: standing on the Teleporter's window, upright to the gravity there (in none, to the
    /// window), facing the way they looked. A Teleporter whose window doesn't face up (on a wall): in front of the window.</summary>
    static WorldTransform Arrival(Session server, Entity tp, Vector3 look)
    {
        var wt = tp.Data.GetWorldTransform();
        // the window's middle: the top of the 2.5 m cube, in block space (its first cell centred on the block's origin)
        var top = wt.Position + (Vector3D)Vector3.Transform(new Vector3(0.125f, 1.375f, 0.125f), wt.Orientation);
        var normal = Vector3.Normalize(Vector3.Transform(Vector3.Up, wt.Orientation));
        var up = UpAt(server, top, normal);
        Vector3D at = Vector3.Dot(normal, up) > 0.7f ? top + (Vector3D)(up * 0.05f) : top + (Vector3D)(normal * 0.8f);
        return World.Stand(at, look, up);
    }

    /// <summary>
    /// Server: what stands where the player would arrive, or null when nothing does: anything but the Teleporter (and the
    /// player) in the space a player stands in there (PadHeights up from their feet, PadRadius round). The Teleporter's own
    /// grid by its cells (a block built onto the pad; the physics can't tell it from the Teleporter, one body), everything
    /// else (other grids, the ground, things lying there) by the game's physics, the Teleporter's grid and the player left
    /// out.
    /// </summary>
    static string Obstruction(Session server, Entity tp, in WorldTransform target, Entity player)
    {
        var up = Vector3.Normalize(Vector3.Transform(Vector3.Up, target.Orientation));
        var a = Vector3.Normalize(Vector3.Cross(up, MathF.Abs(up.Y) < 0.9f ? Vector3.Up : Vector3.Right));
        var b = Vector3.Cross(up, a);
        var grid = tp.TryGet<HierarchyComponent>()?.Parent;
        var octree = grid?.TryGet<BlockOctreeComponent>();
        var gridAt = grid != null ? grid.Data.GetWorldTransform() : default;
        var physics = server.TryGet<IPhysics>();
        using Buffer<Keen.VRage.DCS.Accessors.DEntity> ignored = default;
        if (grid != null) ignored.Add(grid.DEntity);
        if (player != null) ignored.Add(player.DEntity);
        foreach (float h in PadHeights)
            for (int i = -1; i < 8; i++)   // (the middle, then 8 round it)
            {
                var side = i < 0 ? Vector3.Zero : (a * MathF.Cos(i * MathF.PI / 4) + b * MathF.Sin(i * MathF.PI / 4)) * PadRadius;
                var p = target.Position + (Vector3D)(up * h + side);
                if (octree != null)
                {
                    var block = octree.TryGetCubeBlock(CubeGridCoords.WorldToGrid(p, gridAt));
                    if (block != null && block.Entity != tp) return $"a block on its grid: {block.Entity?.DebugName}, {h:0.00} m up";
                }
                if (physics == null) continue;
                using Buffer<NearestQueryHit> buffer = default;
                BufferReference<NearestQueryHit> hits = buffer;
                var args = new PointQueryArgs { Position = p, MaxDistance = PadReach, IgnoredEntities = ignored };
                physics.QueryPoint(hits, in args, CollisionPreset.Default);   // (every hit)
                for (int k = 0; k < buffer.Count; k++)
                {
                    var e = Entity.TryGetFromDataEntity(new Keen.VRage.DCS.Accessors.DEntityContext(server.Scene, buffer[k].Body));
                    if (e != null && Loose(e)) continue;   // (loose items lying there: the arrival pushes them aside)
                    return $"{e?.DebugName ?? "something"}, {h:0.00} m up";
                }
            }
        return null;
    }

    /// <summary>A loose item (a floating object: ore, a dropped component), or part of one.</summary>
    static bool Loose(Entity e)
    {
        if (e.TryGet<Keen.Game2.Simulation.WorldObjects.FloatingObjects.FloatingObjectComponent>() != null) return true;
        var top = e.GetTopLevelParent() ?? e;
        return top.TryGet<Keen.Game2.Simulation.WorldObjects.FloatingObjects.FloatingObjectComponent>() != null;
    }

    /// <summary>"Up" at a point: against the gravity felt there, as the server's gravity has it; else the fallback.</summary>
    static Vector3 UpAt(Session server, Vector3D pos, Vector3 fallback)
    {
        try
        {
            var felt = server.TryGet<IGravitySystem>()?.GetGravityAtPoint(default, pos).GravitySum ?? Vector3.Zero;
            if (felt.LengthSquared() > 1e-4f) return -Vector3.Normalize(felt);
        }
        catch { }
        return fallback;
    }

    /// <summary>The living character standing nearest this point (the player, on the server), within 3 m.</summary>
    static Entity CharacterAt(Session server, Vector3D at)
    {
        Entity best = null;
        double nearest = 3.0;
        foreach (var e in server.GetEntitiesOfType<CharacterLifeComponent>())
        {
            try
            {
                if (!(e.TryGet<CharacterLifeComponent>()?.IsAlive ?? false)) continue;
                double d = (e.Data.GetWorldTransform().Position - at).Length();
                if (d < nearest) { nearest = d; best = e; }
            }
            catch { }
        }
        return best;
    }

    /// <summary>Server: the teleport failed: the triangulated charge goes off on the player at once, the game's meteor
    /// explosion with its fire blue (its particles and sound, the meteor's damage, 4 m across), where they stand.</summary>
    static void Backlash(Session server, Vector3D at, Vector3 up)
    {
        try
        {
            var ch = CharacterAt(server, at);
            var where = (ch?.Data.GetWorldTransform().Position ?? at) + (Vector3D)(up * 0.5f);   // (round their legs)
            var explosions = server.TryGet<IExplosions>();
            if (explosions == null || !Defs.TryGetDefinition(Backfire, out ExplosionDefinition def) || def == null)
            {
                ModLog.Write("teleport: the failed teleport's explosion isn't loaded");
                return;
            }
            explosions.CreateExplosionAsync(new ExplosionHit(def, where, false, 1f, 1f), def.CollisionMaterial, true, false);
            ModLog.Write($"teleport: the failed teleport's explosion at {where}");
        }
        catch (Exception e) { ModLog.Error("teleport backlash", e); }
    }

    /// <summary>Server thread, every tick: once a world, how the game took the block (beside the large Reactor, whose
    /// cost it has) and the failed teleport's explosion.</summary>
    public static void ServerTick(Session server)
    {
        if (_reported) return;
        _reported = true;
        try
        {
            if (!Defs.TryGetDefinition(Block, out CubeBlockDefinition def) || def == null)
            {
                ModLog.Write("teleporter: its block isn't loaded (the mod's game content missing?)");
                return;
            }
            ModLog.Write($"teleporter: in the game as {def.Guid}");
            ModLog.Write(Defs.TryGetDefinition(Backfire, out ExplosionDefinition x) && x != null
                ? $"teleporter: the failed teleport's explosion is in the game ({x})"
                : "teleporter: the failed teleport's explosion isn't loaded");
        }
        catch (Exception e) { ModLog.Error("teleporter: reading its block", e); }
    }
}
