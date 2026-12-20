using System;
using Keen.Game2.Client.GameSystems.PlayerControl;
using Keen.Game2.Client.GameSystems.UI3D;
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
using Keen.VRage.Physics.Queries;
using Keen.VRage.Render.Contracts;

namespace GridRobotics.Core;

/// <summary>What the mod knows about the running Space Engineers 2 world this frame.</summary>
public static class World
{
    public static Session Client;   // the session with the in-game UI (this player's view)
    public static Session Server;   // the simulation session (explosions, damage)
    public static RenderContracts Render;
    public static ClientPlayersSessionComponent Players;
    public static UI3DSessionComponent UI3D;

    public static bool HasCamera;
    public static Vector3D CameraPos;
    public static Vector3 CameraForward = Vector3.Forward;
    public static Vector3 CameraRight = Vector3.Right;
    public static Vector3 CameraUp = Vector3.Up;

    public static bool HasPlayer;
    public static Vector3D PlayerPos;
    public static Entity PlayerEntity;   // the local player's own character (client), or null
    public static bool PlayerSeated;     // the player is in a seat (a cockpit, a chair): controlling something else (Seated)
    public static bool FirstPerson;      // the view is first person (InFirstPerson: the game's own test)
    public static Vector3 Up = Vector3.Up; // away from the planet
    public static Vector3 CharUp = Vector3.Up; // the engineer's own up (the game keeps characters upright in gravity)
    public static bool GravityFound;
    static bool _gravityLogged;

    public static void UpdateView()
    {
        HasCamera = false;
        if (Render == null) return;
        var cam = Render.GetSettings().CameraTransform;
        CameraPos = cam.Position;
        CameraForward = Vector3.Transform(Vector3.Forward, cam.Orientation);
        CameraRight = Vector3.Transform(Vector3.Right, cam.Orientation);
        CameraUp = Vector3.Transform(Vector3.Up, cam.Orientation);
        HasCamera = true;

        HasPlayer = false; PlayerEntity = null; PlayerSeated = false; FirstPerson = false;
        try
        {
            var pc = Players?.LocalPlayerController;
            FirstPerson = InFirstPerson(pc);
            var ent = pc?.GetBottomControllable()?.Entity;
            PlayerEntity = ent;
            if (ent != null)
            {
                var wt = ent.Data.GetWorldTransform();
                PlayerPos = wt.Position;
                CharUp = Vector3.Transform(Vector3.Up, wt.Orientation);
                HasPlayer = true;
                PlayerSeated = Seated(pc, ent);
            }
        }
        catch { }
        if (!HasPlayer) PlayerPos = CameraPos;

        GravityFound = false;
        Up = UpAt(PlayerPos, fallback: Vector3.Zero);
        if (Up != Vector3.Zero) GravityFound = true; else Up = HasPlayer ? CharUp : CameraUp;
        if (!_gravityLogged && HasPlayer) { _gravityLogged = true; ModLog.Write($"up: planet gravity {(GravityFound ? "found" : "not found, using the engineer's own up")} {Up}"); }
    }

    /// <summary>Is the view first person? The game's own test (CameraWeatherEffectsComponent.IsFirstPersonView): the
    /// player's active camera controller is the first-person camera, or the third-person camera zoomed all the way in
    /// (ThirdPersonCameraComponent.InFirstPerson).</summary>
    static bool InFirstPerson(PlayerControllerComponent pc)
    {
        try
        {
            var cam = pc?.CameraSystem?.ActiveCameraController;
            if (cam == null) return false;
            if (cam.TryGet<Keen.Game2.Client.GameSystems.CameraSystems.Modes.FirstPersonCameraComponent>() != null) return true;
            var third = cam.TryGet<Keen.Game2.Client.GameSystems.CameraSystems.Modes.ThirdPersonCameraComponent>();
            return third != null && third.InFirstPerson;
        }
        catch { return false; }
    }

    /// <summary>
    /// Is the player in a seat (a cockpit, a chair): controlling something that isn't their own character or part of it?
    /// The game puts what the character holds on the player's control stack as well, above the character: a welder, a
    /// rifle, the consumables tool with a consumable selected on the hotbar (a beacon item); those are the character's
    /// own children. Entries no longer in the world are left out too.
    /// </summary>
    static bool Seated(PlayerControllerComponent pc, Entity character)
    {
        var stack = pc.ControlledEntities;
        for (int i = stack.Count - 1; i >= 0; i--)
        {
            var e = stack[i].Controllable?.Entity;
            if (e == null || e.Scene == null || PartOf(e, character)) continue;
            return true;
        }
        return false;
    }

    /// <summary>Is this entity on the local player's control stack: controlled right now (the character, its seat, the
    /// tool in its hands; a tool put away isn't, though the game keeps its entity)?</summary>
    public static bool Controls(Entity e)
    {
        if (e == null) return false;
        try
        {
            var stack = Players?.LocalPlayerController?.ControlledEntities;
            if (stack == null) return false;
            for (int i = 0; i < stack.Count; i++)
                if (stack[i].Controllable?.Entity == e) return true;
        }
        catch { }
        return false;
    }

    /// <summary>Is e the character, or under it (its tools)?</summary>
    static bool PartOf(Entity e, Entity character)
    {
        for (int d = 0; e != null && d < 16; d++, e = e.TryGet<HierarchyComponent>()?.Parent)
            if (e == character) return true;
        return false;
    }

    /// <summary>
    /// "Up" at a point: against the gravity actually felt there (the sum of every field: the planet, plus any
    /// artificial gravity nearby: GravityField). Outside every field: the fallback (in zero-g the engineer's own up, so
    /// a body stands with its feet on the deck he stands on), or, with farPlanets (orbitals high above a planet), away
    /// from the nearest planet. (The game's own lookup, IGravitySystem.GetGravityAtPoint(default, ...), threw "Data not
    /// found" every frame: gravity was never found.)
    /// </summary>
    public static Vector3 UpAt(Vector3D pos, Vector3 fallback, bool farPlanets = false)
    {
        try
        {
            var felt = GravityField.At(Client, pos);
            if (felt.LengthSquared() > 1e-4f) return -Vector3.Normalize(felt);
            if (farPlanets && GravityField.NearestSphere(Client, pos) is { } centre)
            {
                var d = pos - centre;
                var len = d.Length();
                if (len > 1) return (Vector3)(d / len);
            }
        }
        catch { }
        return fallback;
    }

    /// <summary>First solid thing along a ray, or null. Uses the client's physics world.</summary>
    public static Vector3D? Raycast(Vector3D from, Vector3 dirTimesLength)
    {
        var physics = Client?.TryGet<IPhysics>();
        if (physics == null) return null;
        try
        {
            using Buffer<SweepQueryHit> buffer = default;
            BufferReference<SweepQueryHit> hits = buffer;
            var args = new RayCastArgs { Position = from, Direction = dirTimesLength };
            physics.CastRay(hits, in args, CollisionPreset.Closest);
            if (buffer.Count > 0) return buffer[0].Position;
        }
        catch (Exception e) { ModLog.Error("raycast", e); }
        return null;
    }

    /// <summary>Ground point under (or above) a position, searching along the local up axis.</summary>
    public static Vector3D? Ground(Vector3D pos, Vector3 up, double above = 30, double below = 80)
    {
        var start = pos + (Vector3D)up * above;
        return WalkableHit(start, -up * (float)(above + below), up);
    }

    /// <summary>
    /// Where a walking creature stands: the highest walkable surface (terrain or a built grid) at most maxStepUp above
    /// its feet and at most maxDrop below. Never a floating object (the mod's own body carriers, loose items), a
    /// character, or a wall face, so creatures can't climb onto themselves, each other, or the engineer.
    /// Null when nothing walkable is in range (the caller keeps its height).
    /// </summary>
    public static Vector3D? Footing(Vector3D pos, Vector3 up, double maxStepUp = 1.0, double maxDrop = 12)
        => WalkableHit(pos + (Vector3D)up * maxStepUp, -up * (float)(maxStepUp + maxDrop), up);

    static Vector3D? WalkableHit(Vector3D from, Vector3 dirTimesLength, Vector3 up)
    {
        var physics = Client?.TryGet<IPhysics>();
        if (physics == null) return null;
        try
        {
            using Buffer<SweepQueryHit> buffer = default;
            BufferReference<SweepQueryHit> hits = buffer;
            var args = new RayCastArgs { Position = from, Direction = dirTimesLength };
            physics.CastRay(hits, in args, default(Keen.VRage.Physics.CollisionPreset));   // every hit, sorted below
            Vector3D? best = null; double bestD = double.MaxValue;
            var scene = Client.Scene;
            for (int i = 0; i < buffer.Count; i++)
            {
                var h = buffer[i];
                double d = (h.Position - from).LengthSquared();
                if (d >= bestD) continue;
                if (Vector3.Dot(h.Normal, up) < 0.35f) continue;              // walls and undersides aren't ground
                var e = Entity.TryGetFromDataEntity(new Keen.VRage.DCS.Accessors.DEntityContext(scene, h.Body));
                if (e != null && !IsWalkable(e)) continue;
                best = h.Position; bestD = d;
            }
            return best;
        }
        catch (Exception e) { if (_groundErrors++ < 3) ModLog.Error("ground", e); }
        return null;
    }

    static int _groundErrors;

    static bool IsWalkable(Entity e)
    {
        if (e.TryGet<Keen.Game2.Simulation.WorldObjects.FloatingObjects.FloatingObjectComponent>() != null) return false;
        var top = e.GetTopLevelParent() ?? e;
        if (top.TryGet<Keen.Game2.Simulation.WorldObjects.FloatingObjects.FloatingObjectComponent>() != null) return false;
        if (top.TryGet<Keen.Game2.Simulation.WorldObjects.Characters.Damage.CharacterHitReceiverComponent>() != null) return false;
        return true;
    }

    /// <summary>A world transform standing at pos with its up along `up` and facing `forward` (flattened onto the ground).</summary>
    public static WorldTransform Stand(Vector3D pos, Vector3 forward, Vector3 up)
    {
        var f = forward - up * Vector3.Dot(forward, up);
        if (f.LengthSquared() < 1e-6f) f = Vector3.Cross(up, Vector3.Right);
        return new WorldTransform(pos, Quaternion.CreateFromForwardUp(Vector3.Normalize(f), up));
    }
}
