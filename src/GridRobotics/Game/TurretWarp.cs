using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using HarmonyLib;
using Keen.Game2.Simulation.GameSystems.BlockPlacement;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.GameSystems.ProjectileSystems;
using Keen.Game2.Simulation.Utils;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Weapons;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.BlockOctrees;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.ResourceDistribution.Conveyors;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.Game2.Simulation.WorldObjects.Tools;
using Keen.Game2.Simulation.WorldObjects.Weapons;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Definitions;
using Keen.VRage.DCS.ObjectBuilders;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Physics.Data;
using GridRobotics.Content;
using GridRobotics.Core;
using GridRobotics.Sheets;

namespace GridRobotics.Game;

/// <summary>
/// The Turret Warp (the orbitals sheet's sentry_drop row: its id kept, so the beacons players hold still work) and the
/// Turret Teleporter block (Mod SDK content, tools/teleporter/make_turret_teleporter.py: the Teleporter's copy). A turret
/// built on a Turret Teleporter (any turret: a block with the game's turret targeting, standing in the cells over the
/// pad's window) on the
/// Orbital Relay's grid can be warped to the call's beacon:
/// <list type="bullet">
/// <item>When the beacon has come to rest and its delay is over, the teleport's swirl (TeleportSwirl: the game's ion
/// thruster flame, at the turret's size) gathers where the beacon lay and round the turret on its pad, with the ion
/// engines' hum, for Charge seconds.</item> <item>The turret is warped: the game's own serialisation reads the whole
/// block (its state: the ammo in it and loaded, damage, settings, owner; as the game's undo of a removed block keeps it),
/// a copy of it is put up where the beacon lay on a small static grid of its own, upright to the gravity there, owned by
/// the player, and only then is the block taken off the ship. It arrives with the teleport's own materialise
/// sound.</item> <item>Its ammo is what it holds when it warps: nothing is added. In creative mode the game's own rules
/// let it fire without ammo.</item> <item>Its power is its ship's: it ran on the ship's grid on its pad, so while it's
/// away it is kept powered (marked supplied, as the beacon's light is: KeepPowered). Its grid on the field has no power
/// of its own: no battery. (a 1.5 m battery was built buried under it, but it was cells away from the turret, so the game
/// split it off onto a grid of its own and left it behind: LookForLeftBatteries logs any.)</item> <item>It fights with
/// the game's own targeting for the lifetime (60 s), then the swirl gathers round it again and it is warped back onto its
/// pad (the same block, in its cells on the ship: put back first, its field grid gone after). If its pad is gone or
/// something stands in its cells there, it stays where it is (a grid of the player's). Destroyed, it is lost.</item>
/// </list>
/// Each move puts the copy up before the original goes (the bundle cloned, as the game's undo and grid copy do), so a
/// failure on the way leaves the turret where it was.
/// The engine work is the server's, at the start of its frame (entities spawned and removed there: SessionUpdatePatch);
/// the swirl and the notices are the client's. Single player.
/// </summary>
public static class TurretWarp
{
    /// <summary>The Turret Teleporter block (make_turret_teleporter.py: stable_id("turret-teleporter:Powerable")).</summary>
    internal static readonly Guid Pad = new(MD5.HashData(Encoding.UTF8.GetBytes("RoboMod:turret-teleporter:Powerable")));
    /// <summary>The block the field grid is built with (a grid can't be built empty, and the turret is put on it a frame
    /// later): the game's 1.5 m battery's server prefab (Blocks/Batteries/Battery/150/Battery150_Server), any block would
    /// do. Taken away as soon as the turret stands on the grid, so the turret is its only block.</summary>
    static readonly Guid HolderPrefab = new("7046873e-c9fe-408c-96c8-53a7f0e62bcd");
    /// <summary>The game's 1.5 m battery block (Battery150_BatteriesPowerableBlockDefinition): what the warps left
    /// buried (LookForLeftBatteries).</summary>
    static readonly Guid BatteryBlock = new("68ab6f18-d6ff-407c-ba58-55dca595b0db");
    const double Charge = 3.0;     // s: the swirl gathering before the turret arrives
    const double Leave = 2.5;      // s: the swirl gathering round it before it goes back
    const int HolderDepth = -14;   // the holder's cell, under the ground beneath the turret, clear of its cells (0.25 m cells)
    // the pad: its middle in its block space (a 2.5 m cube, its first cell centred on the block's origin: the window, its
    // top face, is (0.125, 1.375, 0.125)) and half its size; its faces, the window's first; points over a face looked at
    static readonly Vector3 Middle = new(0.125f, 0.125f, 0.125f);
    const float Half = 1.25f;
    static readonly Vector3[] Faces = { Vector3.Up, Vector3.Down, Vector3.Forward, Vector3.Backward, Vector3.Left, Vector3.Right };
    static readonly float[] Across = { -1.0f, -0.5f, 0f, 0.5f, 1.0f };
    const float HumTop = 300f, HumMass = 30000f;   // the ion hum (as the Teleporter's)

    static readonly AccessTools.FieldRef<ProjectileWeaponBaseComponent, ProjectileWeaponBaseDefinition> WeaponDef =
        AccessTools.FieldRefAccess<ProjectileWeaponBaseComponent, ProjectileWeaponBaseDefinition>("_definition");

    enum Phase { Finding, Charging, Deployed, Returned, Stayed, Lost, Failed }

    sealed class Warp
    {
        public OrbitalsRow S;
        public Vector3D At;                 // the field: the ground where the beacon lay
        public Vector3 Up, Facing;
        public volatile Phase P = Phase.Finding;
        public volatile bool WantDepart, WantReturn;
        public volatile string Name = "turret", Why = "", Ship = "";
        public float Radius = 1.25f, Height = 2.5f;   // the turret's size (for the swirl)
        public Vector3D Home;               // the turret's foot on its pad, and the pad's up (for the swirl there)
        public Vector3 HomeUp;
        // client
        public double ChargeStart = -1, Until, LeaveStart = -1;
        public bool Warned, Told;
        public Keen.VRage.Audio.IAudioEventInstance Hum;
        public readonly object HomeSwirl = new();
        // server
        public Entity PadBlock, Turret, HomeGrid, FieldGrid, FieldTurret, Holder;
        public RelativeTransform HomeAt, PadAt;
        public Vector3 Face = Vector3.Up;    // the pad's face the turret stands on (its block space: its window, +Y, usually)
        public int Stage;
        public IdentityId Owner;
        public double PowerAt = double.MaxValue;   // (when to log its power on the field: a moment after it arrived)
        public bool Forced;                         // (marked supplied by the warp: on its ship's power while away)
    }

    static readonly List<Warp> Live = new();                     // client
    static readonly ConcurrentQueue<Warp> Incoming = new();      // client -> server
    static readonly List<Warp> Working = new();                  // server
    static readonly HashSet<Entity> Reserved = new();            // server: pads whose turret is about to warp
    static readonly List<(Entity Block, double At, string What)> PowerChecks = new();   // server: power states to log, when
    static volatile int _inFlight;
    static double _leftAt = -1;   // server: when to look for batteries earlier warps left (once a world)

    /// <summary>Is this block a Turret Teleporter?</summary>
    internal static bool IsPad(Entity block) => block?.TryGet<CubeBlockComponent>()?.Definition?.Guid == Pad;

    /// <summary>Warps on their way (found a pad, not yet arrived): a beacon more than the ready turrets is refused.</summary>
    public static int InFlight => _inFlight;

    /// <summary>Server: the turret standing on a pad: a turret block (the game's turret targeting) in the cells just over
    /// its window, on its grid; else null.</summary>
    internal static Entity TurretOn(Entity pad) => TurretOnFace(pad).Turret;

    /// <summary>Server: the turret standing on a pad, and the pad's face it stands on (its block space): a turret block (the
    /// game's turret targeting) in the cells just outside that face, its window's looked at first, then its other faces
    /// (a pad built turned over, or on a wall); none: (null, its window).</summary>
    internal static (Entity Turret, Vector3 Face) TurretOnFace(Entity pad)
    {
        foreach (var f in Faces)
            foreach (var e in BlocksOver(pad, f))
                if (IsTurret(e)) return (e, f);
        return (null, Vector3.Up);
    }

    /// <summary>A turret that may warp: a block with the game's turret targeting.</summary>
    static bool IsTurret(Entity e) => e.TryGet<AutoTargetingComponent>() != null || Find<AutoTargetingComponent>(e) != null;

    /// <summary>The blocks of the pad's grid in the cells just outside one of its faces (a 2 m square of points over it).</summary>
    static IEnumerable<Entity> BlocksOver(Entity pad, Vector3 face)
    {
        var grid = pad?.TryGet<HierarchyComponent>()?.Parent;
        var octree = grid?.TryGet<BlockOctreeComponent>();
        if (octree == null) yield break;
        var gridAt = grid.Data.GetWorldTransform();
        var wt = pad.Data.GetWorldTransform();
        var u = MathF.Abs(face.Y) > 0.5f ? Vector3.Right : Vector3.Up;
        var v = Vector3.Cross(face, u);
        var seen = new HashSet<Entity>();
        foreach (float a in Across)
            foreach (float b in Across)
            {
                var local = Middle + face * (Half + 0.125f) + u * a + v * b;
                var p = wt.Position + (Vector3D)Vector3.Transform(local, wt.Orientation);
                var e = octree.TryGetCubeBlock(CubeGridCoords.WorldToGrid(p, gridAt))?.Entity;
                if (e != null && e != pad && seen.Add(e)) yield return e;
            }
    }

    /// <summary>Server: what stands on a pad, for the log (none).</summary>
    internal static string WhatIsOn(Entity pad)
    {
        var parts = new List<string>();
        foreach (var f in Faces)
        {
            var names = BlocksOver(pad, f).Select(e => e.TryGet<CubeBlockComponent>()?.Definition?.DebugName ?? e.DebugName).Distinct().ToList();
            if (names.Count > 0) parts.Add((f == Vector3.Up ? "over its window: " : $"on its {FaceName(f)} side: ") + string.Join(", ", names));
        }
        return parts.Count == 0 ? "nothing on any of its sides" : string.Join("; ", parts);
    }

    static string FaceName(Vector3 f) => f == Vector3.Up ? "top" : f == Vector3.Down ? "bottom" : f == Vector3.Forward ? "front"
        : f == Vector3.Backward ? "back" : f == Vector3.Left ? "left" : "right";

    /// <summary>A turn of the pad's block space that brings a face of it to its top (+Y): one of the cube's quarter turns.</summary>
    static Quaternion FaceToTop(Vector3 face)
    {
        foreach (var q in new[] { Quaternion.Identity, Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI),
                                  Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2), Quaternion.CreateFromAxisAngle(Vector3.UnitX, -MathF.PI / 2),
                                  Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -MathF.PI / 2) })
            if (Vector3.Distance(Vector3.Transform(face, q), Vector3.Up) < 0.01f) return q;
        return Quaternion.Identity;
    }

    // ================= client =================
    /// <summary>Client: the Turret Warp's beacon arrived where it lay (ground, its up, the way the turret faces).</summary>
    public static void Begin(OrbitalsRow s, Vector3D ground, Vector3 up, Vector3 facing)
    {
        var w = new Warp { S = s, At = ground, Up = up, Facing = facing };
        Live.Add(w);
        Incoming.Enqueue(w);
        ModLog.Write($"turret warp: called to {ground}");
    }

    /// <summary>Client frame: each warp's swirl, sound and notices, as the server moves it on.</summary>
    public static void ClientTick(double now)
    {
        foreach (var w in Live.ToList())
        {
            try { Step(w, now); }
            catch (Exception e) { ModLog.Error("turret warp", e); End(w); }
        }
    }

    static void Step(Warp w, double now)
    {
        float scale = Math.Clamp(w.Height / 1.9f, 1f, 4f);
        switch (w.P)
        {
            case Phase.Finding:
                return;
            case Phase.Charging:
                if (w.ChargeStart < 0)
                {
                    w.ChargeStart = now;
                    w.Hum = Hum(w.At + (Vector3D)(w.Up * 1.5f));
                    Hud.Show($"Turret Warp: '{Hud.Name(w.Name, 20)}' incoming", Hud.Kind.Info);
                }
                {
                    float k = (float)Math.Clamp((now - w.ChargeStart) / Charge, 0, 1);
                    Swirls(w, now - w.ChargeStart, k, scale, home: true);
                    Audio.Set(w.Hum, "Velocity", k * HumTop);
                    if (k >= 1) w.WantDepart = true;
                }
                return;
            case Phase.Deployed:
                if (w.Until <= 0)
                {
                    w.Until = now + Math.Max(5, w.S.LifetimeS);
                    Quiet(w);
                    Audio.Play(w.S.SoundImpact, w.At + (Vector3D)(w.Up * 1f));
                    Hud.Show($"Turret warped in for {w.S.LifetimeS:0} s", Hud.Kind.Done);
                }
                if (!w.Warned && now >= w.Until - 10)
                {
                    w.Warned = true;
                    Hud.Show("Warped turret returns in 10 s", Hud.Kind.Info);
                }
                if (now >= w.Until - Leave)
                {
                    if (w.LeaveStart < 0) { w.LeaveStart = now; w.Hum = Hum(w.At + (Vector3D)(w.Up * 1.5f)); }
                    float k = (float)Math.Clamp((now - w.LeaveStart) / Leave, 0, 1);
                    Swirls(w, now - w.LeaveStart, k, scale, home: true);
                    Audio.Set(w.Hum, "Velocity", k * HumTop);
                    if (now >= w.Until) w.WantReturn = true;
                }
                return;
            case Phase.Returned:
                Audio.Play(w.S.SoundImpact, w.At + (Vector3D)(w.Up * 1f));
                Hud.Show($"Turret back on '{Hud.Name(w.Ship, 22)}'", Hud.Kind.Done);
                End(w);
                return;
            case Phase.Stayed:
                Hud.Show($"Turret stays here: {w.Why}", Hud.Kind.Warning);
                End(w);
                return;
            case Phase.Lost:
                Hud.Show("Warped turret destroyed", Hud.Kind.Warning);
                End(w);
                return;
            case Phase.Failed:
                Hud.Show($"Turret Warp failed: {w.Why}", Hud.Kind.Error);
                End(w);
                return;
        }
    }

    /// <summary>The swirl where the beacon lay and round the turret on its pad, at the turret's size.</summary>
    static void Swirls(Warp w, double tau, float k, float scale, bool home)
    {
        TeleportSwirl.Show(w, w.At, w.Up, tau, k, w.Radius * 1.5f, w.Radius, 0.12f * scale, w.Height, scale);
        if (home && w.HomeUp != default) TeleportSwirl.Show(w.HomeSwirl, w.Home, w.HomeUp, tau, k, w.Radius * 1.5f, w.Radius, 0.12f * scale, w.Height, scale);
    }

    /// <summary>The ion engines' hum, as the Teleporter's triangulation plays it (the game's ship engine sound).</summary>
    static Keen.VRage.Audio.IAudioEventInstance Hum(Vector3D at)
    {
        var hum = Audio.Start("snd_teleport_hum", at);
        Audio.SetLabel(hum, "ShipType", "Ion");
        foreach (var (name, v) in new[] { ("Mass", HumMass), ("Distance", 0f), ("Load", 1f), ("OnOff", 0f), ("Velocity", 0f) })
            Audio.Set(hum, name, v);
        return hum;
    }

    static void Quiet(Warp w)
    {
        if (w.Hum != null) { Audio.Set(w.Hum, "OnOff", 1f); Audio.Stop(w.Hum); w.Hum = null; }
        TeleportSwirl.Hide(w);
        TeleportSwirl.Hide(w.HomeSwirl);
    }

    static void End(Warp w)
    {
        Quiet(w);
        Live.Remove(w);
    }

    // ================= server (at the start of its frame) =================
    /// <summary>Server, at the start of its frame: new warps get their turret; each one warped there and back when asked.</summary>
    public static void ServerUpdate(Session server)
    {
        if (_leftAt < 0) _leftAt = RoboBrain.Now + 15;   // (once the world's grids are all in)
        else if (_leftAt > 0 && RoboBrain.Now >= _leftAt) { _leftAt = 0; LookForLeftBatteries(server); }
        while (Incoming.TryDequeue(out var w)) { Working.Add(w); Find(server, w); }
        for (int i = PowerChecks.Count - 1; i >= 0; i--)
        {
            var (block, at, what) = PowerChecks[i];
            if (RoboBrain.Now < at) continue;
            PowerChecks.RemoveAt(i);
            try { if (block != null && Alive(block)) ModLog.Write($"turret warp: {what}: {PowerState(block)}"); } catch { }
        }
        for (int i = Working.Count - 1; i >= 0; i--)
        {
            var w = Working[i];
            try
            {
                if (w.P == Phase.Charging && w.WantDepart) Depart(server, w);
                else if (w.P == Phase.Deployed && w.WantReturn) Return(server, w);
                else if (w.P == Phase.Deployed && (w.FieldTurret == null || !Alive(w.FieldTurret)))
                {
                    w.P = Phase.Lost;
                    ModLog.Write($"turret warp: '{w.Name}' destroyed where it was warped");
                    Delete(server, w.FieldGrid);
                }
                else if (w.P == Phase.Deployed)
                {
                    KeepPowered(w);   // (from its arrival: on its ship's power while it's away)
                    if (w.PowerAt > 0 && RoboBrain.Now >= w.PowerAt) { LogPower(w); w.PowerAt = 0; }   // (logged once)
                }
            }
            catch (Exception e)
            {
                ModLog.Error("turret warp", e);
                if (w.P == Phase.Charging)   // (the turret never left: its half-made grid gone)
                {
                    try { Delete(server, w.FieldGrid); } catch { }
                    w.FieldGrid = null;
                    w.Why = "an error (see gridrobotics.log)";
                    w.P = Phase.Failed;
                }
                else if (w.P == Phase.Deployed) { w.Why = "an error (see gridrobotics.log)"; w.P = Phase.Stayed; }
            }
            if (w.P is Phase.Returned or Phase.Stayed or Phase.Lost or Phase.Failed)
            {
                if (w.PadBlock != null) Reserved.Remove(w.PadBlock);
                Working.RemoveAt(i);
            }
        }
        _inFlight = Working.Count(w => w.P is Phase.Finding or Phase.Charging);
    }

    /// <summary>A pad on the relay's grid with a turret on it, not already warping: the warp's.</summary>
    static void Find(Session server, Warp w)
    {
        if (!OrbitalRelay.InRange) { w.Why = "out of relay range"; w.P = Phase.Failed; return; }
        foreach (var (pad, _) in OrbitalRelay.TurretPadBlocks.ToList())
        {
            if (!Alive(pad) || Reserved.Contains(pad) || !OrbitalRelay.Working(pad)) continue;
            var (turret, face) = TurretOnFace(pad);
            if (turret == null) continue;
            Reserved.Add(pad);
            w.PadBlock = pad;
            w.Turret = turret;
            w.HomeGrid = turret.TryGet<CubeBlockComponent>()?.Grid?.Entity;
            w.Ship = OrbitalRelay.Ship;
            w.Name = NameOf(turret);
            if (turret.Data.TryGet<BoundingBoxData>(out var bb))
            {
                var size = bb.BoundingBox.Size;
                w.Radius = Math.Clamp(0.5f * MathF.Max(size.X, size.Z) + 0.4f, 0.8f, 6f);
                w.Height = Math.Clamp(size.Y + 0.3f, 1.5f, 12f);
            }
            var wt = pad.Data.GetWorldTransform();
            w.Face = face;
            w.Home = wt.Position + (Vector3D)Vector3.Transform(Middle + face * Half, wt.Orientation);
            w.HomeUp = Vector3.Normalize(Vector3.Transform(face, wt.Orientation));
            w.Owner = Find<OwnershipComponent>(turret)?.Owner ?? server.TryGet<IPlayerIdentityProvider>()?.LocalIdentity ?? default;
            w.P = Phase.Charging;
            ModLog.Write($"turret warp: '{w.Name}' on its Turret Teleporter on '{w.Ship}' warps ({w.Radius:0.0} m across, {w.Height:0.0} m tall)");
            return;
        }
        w.Why = OrbitalRelay.TurretPads == 0 ? "no turret on a Turret Teleporter" : "every turret is already warping";
        w.P = Phase.Failed;
    }

    /// <summary>The turret off its pad and onto the field, never lost on the way: the field's grid put up (first frame,
    /// with a block to hold it); then the block serialised (with the ammo in it), a copy of it put up on that grid, the
    /// turret taken off the ship and the grid's holder taken away (second). Anything wrong before the turret is taken
    /// off: it stays on its pad.</summary>
    static void Depart(Session server, Warp w)
    {
        if (w.Turret == null || !Alive(w.Turret) || !Alive(w.PadBlock) || TurretOn(w.PadBlock) != w.Turret)
        {
            Delete(server, w.FieldGrid);
            w.FieldGrid = null;
            w.Why = "the turret left its Turret Teleporter";
            w.P = Phase.Failed;
            return;
        }
        switch (w.Stage)
        {
            case 0:
                {
                    var defs = Singleton<DefinitionManager>.Instance;
                    if (!defs.TryGetDefinition<Keen.VRage.Core.Game.Definitions.PrefabDefinition>(HolderPrefab, out var holder))
                        throw new InvalidOperationException("the game's 1.5 m battery (the field grid's holder) wasn't found");
                    var builder = new GridBuilder(server);
                    builder.SetOwner(w.Owner);
                    builder.SetMotionType(BodyArgs.Motion.Static);
                    // (the grid's first cell centred 0.125 m over the ground: the pad's window, imagined under the ground
                    // there, has its face on the ground, so the turret stands on it as it stood on its pad)
                    builder.SetTransform(World.Stand(w.At + (Vector3D)(w.Up * 0.125f), w.Facing, w.Up));
                    builder.AddBlock(new Vector3I(0, HolderDepth, 0), IntegerOrientation.Identity, holder);
                    w.FieldGrid = builder.BuildOne() ?? throw new InvalidOperationException("the grid builder returned nothing");
                    w.Holder = w.FieldGrid.TryGet<HierarchyComponent>()?.Children?.FirstOrDefault();
                    w.Stage = 1;
                    ModLog.Write($"turret warp: '{w.Name}': its grid put up at {w.At}");
                    return;
                }
            case 1:
                {
                    var grid = w.FieldGrid;
                    if (grid == null || !Alive(grid)) throw new InvalidOperationException("the warped turret's grid is gone");
                    var bundle = Serialize(server, w.Turret);
                    if (bundle == null || bundle.Roots < 1) throw new InvalidOperationException("the turret couldn't be read");
                    w.HomeAt = Root(bundle).OB<ChildTransformComponent, ChildTransformComponentObjectBuilder>().Transform;
                    w.PadAt = RelativeOf(w.PadBlock, w.HomeGrid);
                    // the turret where it stood on its pad, the pad imagined under the ground with the face it stood on
                    // turned up (that face's middle 0.125 m under the grid's first cell's middle: on the ground)
                    var inv = Quaternion.Inverse(w.PadAt.Orientation);
                    var top = FaceToTop(w.Face);
                    var local = Vector3.Transform(w.HomeAt.Position - w.PadAt.Position, inv) - (Middle + w.Face * Half);
                    var off = Vector3.Transform(local, top) + new Vector3(0.125f, -0.125f, 0.125f);
                    w.FieldTurret = Spawn(server, bundle, grid, new RelativeTransform(Snap(off), top * inv * w.HomeAt.Orientation));
                    if (w.FieldTurret == null) throw new InvalidOperationException("the turret wasn't put up");
                    string carried = AmmoState(w.Turret);
                    // there: now off the ship, and its grid's holder gone (the turret its only block)
                    server.Get<IBlockPlacement>().OnBlocksRemoved(new List<Entity> { w.Turret });
                    server.MarkEntityForClose(w.Turret);
                    w.Turret = null;
                    w.Stage = 0;
                    w.P = Phase.Deployed;
                    RemoveHolder(server, w);
                    w.PowerAt = RoboBrain.Now + 2;
                    ModLog.Write($"turret warp: '{w.Name}' warped in at {w.At}, off '{w.Ship}' (on its ship's power while it's away; " +
                                 $"its ammo what it holds: {carried})");
                    return;
                }
        }
    }

    /// <summary>The turret back onto its pad, never lost on the way: read, its cells there tested (blocked, or its pad
    /// gone: it stays), a copy of it put back on the ship, and only then its field grid gone (one frame).</summary>
    static void Return(Session server, Warp w)
    {
        var t = w.FieldTurret;
        if (t == null || !Alive(t)) { w.P = Phase.Lost; Delete(server, w.FieldGrid); return; }
        if (w.HomeGrid == null || !Alive(w.HomeGrid)) { Stay(w, "its ship is gone"); return; }
        if (w.PadBlock == null || !Alive(w.PadBlock)) { Stay(w, "its Turret Teleporter is gone"); return; }
        var bundle = Serialize(server, t);
        if (bundle == null || bundle.Roots < 1) { Stay(w, "it couldn't be read"); return; }
        Root(bundle).OB<ChildTransformComponent, ChildTransformComponentObjectBuilder>().Transform = w.HomeAt;
        var config = Singleton<DefinitionManager>.Instance.GetConfiguration<BlockPlacerConfiguration>();
        var tester = new BlockPlacementTester(server, config, w.HomeGrid.TryGet<OwnershipComponent>()?.Owner ?? w.Owner);
        var result = tester.IsPlacementPossible(new GridPlacementTarget(w.HomeGrid.Get<CubeGridComponent>()), new List<EntityObjectBuilder> { Root(bundle) });
        if (result != BuildResultEnum.Success) { Stay(w, "its pad is blocked"); ModLog.Write($"turret warp: '{w.Name}' can't go back ({result})"); return; }
        var back = Spawn(server, bundle, w.HomeGrid, w.HomeAt);
        if (back == null) { Stay(w, "it couldn't be put back"); return; }
        Delete(server, w.FieldGrid);
        w.FieldGrid = w.FieldTurret = null;
        w.P = Phase.Returned;
        ModLog.Write($"turret warp: '{w.Name}' back on its Turret Teleporter on '{w.Ship}'");
        PowerChecks.Add((back, RoboBrain.Now + 2, $"'{w.Name}' back on '{w.Ship}', a moment later (the ship's power)"));
    }

    /// <summary>Server: the warped turret a moment after it arrived, for the log: its power, its ammo, and its grid's
    /// blocks (the turret alone: the holder gone).</summary>
    static void LogPower(Warp w)
    {
        try
        {
            int blocks = w.FieldGrid?.TryGet<HierarchyComponent>()?.Children?.Count(e => e != null && e.TryGet<CubeBlockComponent>() != null) ?? 0;
            ModLog.Write($"turret warp: '{w.Name}' on the field: {PowerState(w.FieldTurret)}; {AmmoState(w.FieldTurret)}; its grid: {blocks} block(s)");
        }
        catch (Exception e) { ModLog.Error("turret warp: its power", e); }
    }

    /// <summary>Server: the field grid's holder taken away, now the turret stands on the grid (split off onto a grid of its
    /// own already: that grid gone).</summary>
    static void RemoveHolder(Session server, Warp w)
    {
        var holder = w.Holder;
        w.Holder = null;
        if (holder == null || !Alive(holder)) return;
        try
        {
            var grid = holder.TryGet<HierarchyComponent>()?.Parent;
            if (grid != null && grid != w.FieldGrid) { Delete(server, grid); return; }
            server.Get<IBlockPlacement>().OnBlocksRemoved(new List<Entity> { holder });
            server.MarkEntityForClose(holder);
        }
        catch (Exception e) { ModLog.Error("turret warp: its grid's holder", e); }
    }

    /// <summary>Server, once a world: grids of just a 1.5 m battery. The warps built one buried under the warped turret,
    /// cells away from it, so the game split it off onto a grid of its own and left it behind when the turret went home.
    /// Logged only (where they are), never taken away by this.</summary>
    static void LookForLeftBatteries(Session server)
    {
        try
        {
            var found = new List<string>();
            foreach (var g in server.GetEntitiesOfType<CubeGridComponent>())
            {
                var kids = g.TryGet<HierarchyComponent>()?.Children;
                if (kids == null) continue;
                var blocks = kids.Where(e => e != null && e.TryGet<CubeBlockComponent>() != null).Take(2).ToList();
                if (blocks.Count != 1 || blocks[0].TryGet<CubeBlockComponent>()?.Definition?.Guid != BatteryBlock) continue;
                var at = g.Data.GetWorldTransform().Position;
                found.Add($"{{X:{at.X:0} Y:{at.Y:0} Z:{at.Z:0}}}");
            }
            if (found.Count > 0)
                ModLog.Write($"turret warp: {found.Count} grid(s) of just a 1.5 m battery in this world (earlier warps' batteries, left buried under " +
                             $"where their turret landed?): {string.Join(", ", found.Take(12))}");
        }
        catch (Exception e) { ModLog.Error("turret warp: left batteries", e); }
    }

    /// <summary>Server, while a warped turret is out: on its ship's power, it is marked supplied, as the beacon's light is
    /// (BeaconBlock.KeepLit). The game changes that mark only when its power flow comes or goes, so it stays; its switch is
    /// still the player's.</summary>
    static void KeepPowered(Warp w)
    {
        var pb = Find<PowerableBlockComponent>(w.FieldTurret);
        if (pb == null || pb.Supplied) return;
        pb.Supplied = true;
        if (!w.Forced)
        {
            w.Forced = true;
            ModLog.Write($"turret warp: '{w.Name}': on its ship's power while it's away (marked supplied, as the beacon's light)");
        }
    }

    /// <summary>A block's power, for the log.</summary>
    static string PowerState(Entity block)
    {
        var pb = Find<PowerableBlockComponent>(block);
        if (pb == null) return "draws no power";
        return $"switched {(pb.Enabled ? "on" : "off")}, {(pb.Supplied ? "powered" : "NOT powered")}, {(pb.Functional ? "whole" : "not finished or damaged")}"
               + (block.Data.Has<DisabledTag>() ? ", not working" : ", working");
    }

    static void Stay(Warp w, string why)
    {
        w.Why = why;
        w.P = Phase.Stayed;
        ModLog.Write($"turret warp: '{w.Name}' stays where it was warped ({why})");
    }

    /// <summary>A block serialised as the game's undo of its removal serialises it: the block with what is its own, other
    /// grids, blocks and things it refers to (its target) left out.</summary>
    static EntityBundle Serialize(Session server, Entity block)
    {
        var bundle = new EntityBundle();
        var parameters = new GameEntitySerializer.BundleSerializationParameters { AllSerializedEntities = new Dictionary<Entity, EntityObjectBuilder>() };
        server.EntitySerializer.Serialize(block, bundle, (Entity e, bool index) =>
        {
            if (e.TryGet<CubeGridComponent>() != null) return false;
            return e.TryGet<CubeBlockComponent>() != null && e == block;
        }, parameters);
        return bundle;
    }

    static EntityObjectBuilder Root(EntityBundle bundle) => bundle.Builders[0];

    /// <summary>A copy of a serialised block (its bundle detached from the living block, which may still be there) put on
    /// a grid at a place of its (as the game's undo puts one back): the block, or null.</summary>
    static Entity Spawn(Session server, EntityBundle source, Entity grid, RelativeTransform at)
    {
        var bundle = source.DetachBundleFromLivingEntities();
        Root(bundle).OB<ChildTransformComponent, ChildTransformComponentObjectBuilder>().Transform = at;
        var parents = new Dictionary<Entity, Entity>();
        for (int k = 0; k < bundle.Roots; k++)
            if (bundle.Builders[k].TryGetOB<CubeBlockComponent, CubeBlockObjectBuilder>() != null && bundle.Entities[k] != null)
                parents[bundle.Entities[k]] = grid;
        var spawned = server.Get<IEntitySpawner>().SpawnBundle(new GameEntitySerializer.BundleInitArgs
        {
            Bundle = bundle, EntityParents = parents, AllSpawnedEntities = new Dictionary<Entity, EntityObjectBuilder>(),
        });
        var blocks = spawned.Where(e => e != null && e.TryGet<CubeBlockComponent>() != null).ToList();
        if (blocks.Count > 0) server.Get<IBlockPlacement>().OnBlocksAdded(blocks, new BoundingBox(Vector3.Zero, Vector3.Zero));
        return blocks.FirstOrDefault();
    }

    /// <summary>Is an entity still there? A destroyed block's handle keeps its scene (its Scene isn't null) after its data
    /// is gone, and reading it then throws "Data not found": so the scene's own test, by the entity's index and
    /// version.</summary>
    static bool Alive(Entity e)
    {
        if (e == null) return false;
        try { var scene = e.Scene; return scene != null && scene.IsEntityAlive(e.DEntity); }
        catch { return false; }
    }

    static void Delete(Session server, Entity grid)
    {
        try { if (grid != null && Alive(grid)) server.TryGet<IEntitySpawner>()?.DeleteEntity(grid); }
        catch (NullReferenceException) { }
    }

    /// <summary>A block's place on its grid (its transform relative to the grid's).</summary>
    static RelativeTransform RelativeOf(Entity block, Entity grid)
    {
        var b = block.Data.GetWorldTransform();
        var g = grid.Data.GetWorldTransform();
        var inv = Quaternion.Inverse(g.Orientation);
        return new RelativeTransform((Vector3)Vector3D.Transform(b.Position - g.Position, inv), inv * b.Orientation);
    }

    /// <summary>A place on a grid snapped to its 0.25 m cells.</summary>
    static Vector3 Snap(Vector3 v) => new(MathF.Round(v.X * 4) / 4, MathF.Round(v.Y * 4) / 4, MathF.Round(v.Z * 4) / 4);

    /// <summary>The ammo a turret carries, for the log: the items in it its weapon takes, and the rounds loaded.</summary>
    static string AmmoState(Entity turret)
    {
        try
        {
            var weapon = BlockFill.AllComponents<ProjectileWeaponBaseComponent>(turret).FirstOrDefault();
            var def = weapon != null ? WeaponDef(weapon) : null;
            if (def == null) return "no weapon of the game's";
            int items = 0;
            foreach (var inv in BlockFill.AllComponents<InventoryComponent>(turret))
                foreach (var item in def.AmmoTypes) items += (int)(float)inv.CountItem(item);
            var loaded = Find<ProjectileWeaponComponent>(turret)?.LoadedAmmoItem != null
                ? turret.Data.GetReadPtr<ProjectileWeaponBaseComponent.ProjectileWeaponData>().Ammo : 0;
            return $"{items} ammo item(s) in it, {loaded} round(s) loaded";
        }
        catch (Exception e) { return $"its ammo unread ({e.GetType().Name})"; }
    }

    static string NameOf(Entity block)
    {
        string name = null;
        try { name = Find<FunctionalBlockComponent>(block)?.DisplayName.ToString(); } catch { }
        return string.IsNullOrWhiteSpace(name) ? "turret" : name.Trim();
    }

    static T Find<T>(Entity e) where T : Component
    {
        if (e == null || e.Components.IsDefault) return null;
        foreach (var c in e.Components) if (c is T t) return t;
        return null;
    }

    /// <summary>The world closed: every warp forgotten (a turret warped out stays where it is, a grid of the player's).</summary>
    public static void Clear()
    {
        foreach (var w in Live) Quiet(w);
        Live.Clear();
        while (Incoming.TryDequeue(out _)) { }
        Working.Clear();
        Reserved.Clear();
        PowerChecks.Clear();
        _inFlight = 0;
        _leftAt = -1;
    }
}
