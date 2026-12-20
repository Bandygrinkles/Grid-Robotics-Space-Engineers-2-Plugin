using System;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics.Data;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// Its legs gone, a body is the game's physics'. Until now the mod tipped it over backwards and lowered it at a safe
/// speed, then felt for the ground under it.
///
/// Now its grids go onto the physics as a flying body's do (EnterPhysics: simulated, colliding, in one collision group),
/// and its torso is left alone there: it falls under the game's own gravity, lands, rolls and lies as the physics has
/// it. Everything still on it (hips, arms, head) is sent each step to its place in the pose on the torso as it really
/// is (ShipMotion.Track, as in flight, pushed less hard), so it still aims and fires, its head looks, and its rig's
/// clips play. Its body's frame is worked back from where its torso lies; its NPC is carried along just over its torso.
/// With no physics to hand it to (the ships' scripts not loaded, tuning grid_npc_legless_physics off) it is lowered as
/// before.
/// </summary>
public static partial class GridNpc
{
    static bool FallenOn => Tuning.B("grid_npc_legless_physics", true);
    const float FallenPush = 60f, FallenTwist = 40f;   // (m/s^2, rad/s^2: what a limb on a lying torso is pushed with at most)
    static bool _fallenErrLogged, _fallenCarryErrLogged;

    sealed partial class Body
    {
        public bool Fallen, FallenTried, FallSet;      // its torso is the physics'; tried once; its frame on its torso is known
        public Vector3 FallPos; public Quaternion FallRot = Quaternion.Identity;   // its frame, in its torso's
        public Vector3 FallVel, FallSpin;              // how its torso moves now (its limbs are sent a step ahead)
    }

    /// <summary>Each tick while it is legless: handed to the physics once (and again if anything took it off: a warp).</summary>
    static void FallenTick(Session server, Body b, double now)
    {
        if (b.Released || b.Flying || b.Riding) return;   // (in the air: landed first, UpdateFlight)
        if (b.Detached[0] || !Live(b.Grids[0])) { b.Fallen = false; return; }
        if (!b.Fallen)
        {
            if (b.FallenTried || !FallenOn) return;
            // (a hand's landing gear or a connector still holding on: let go first; it stands as it is until then)
            // (one of its grids in a shared motion, a lock of its own not yet out of the physics: they let go, and it is
            // handed over once none is: GridNpcTies.cs)
            if (!MayChangeMotion(b, now)) { BodyLetGo(b, now); b.LeglessAt = now; return; }
            b.FallenTried = true;
            // (as fast as its NPC went: it falls on from its stride)
            var v = Vector3.Zero;
            try { if (b.Npc.Data.TryGet<RigidBodyData>(out var nrb)) v = nrb.LinearVelocity; } catch { }
            float sp = v.Length();
            if (!float.IsFinite(sp)) v = Vector3.Zero; else if (sp > 20f) v *= 20f / sp;
            EnterPhysics(server, b);
            if (!b.OnPhysics)
            {
                ModLog.Write($"grid npcs: a legless '{b.Design.Name}' can't be handed to the game's physics here (the ships' scripts aren't loaded, or tuning grid_npc_fly_physics is off): it is lowered to the ground by the mod, as before");
                return;
            }
            int n = 0;
            for (int i = 0; i < b.Grids.Length; i++)
            {
                var g = b.Grids[i];
                if (b.Detached[i] || !Live(g)) continue;
                try { if (g.Data.Has<RigidBodyData>()) g.Data.Set(new RigidBodyData(v, Vector3.Zero)); n++; } catch { }
            }
            b.Fallen = true; b.FallSet = false; b.Drop = 0; b.DownAt = null; b.FallVel = v; b.FallSpin = Vector3.Zero;
            // (its frame as it was posed last, on its torso as it is: it goes on from exactly where it stood)
            try
            {
                var torso = b.Grids[0].Data.GetWorldTransform();
                var last = b.LastAt;
                if (float.IsFinite(last.Orientation.W) && last.Orientation.LengthSquared() > 0.5f && (last.Position - torso.Position).LengthSquared() < 60.0 * 60.0)
                { (b.FallPos, b.FallRot) = InFrame(torso, last); b.FallSet = true; }
            }
            catch { }
            ModLog.Write($"grid npcs: a legless '{b.Design.Name}' is handed to the game's physics ({n} grid(s), going {v.Length():0.0} m/s): its torso falls and lies as the physics has it; what is still on it is posed on it there (it aims and fires, its clips play)");
            return;
        }
        if (!b.OnPhysics) { EnterPhysics(server, b); b.FallSet = false; }   // (taken off it: a warp)
        else if (_frame % 30 == 0) MotorsOff(b);
    }

    /// <summary>Its body's frame, worked back from where its torso really is; its NPC carried along just over its torso
    /// (standing as its own AI turns it: it sees and aims from there).</summary>
    static WorldTransform FallenFrame(Body b, WorldTransform npcAt)
    {
        if (b.Detached[0] || !Live(b.Grids[0])) return npcAt;
        var torso = b.Grids[0].Data.GetWorldTransform();
        var at = b.FallSet ? OutOfFrame(torso, b.FallPos, b.FallRot) : npcAt;
        b.FallVel = Vector3.Zero; b.FallSpin = Vector3.Zero;
        try
        {
            if (b.Grids[0].Data.TryGet<RigidBodyData>(out var rb))
            {
                if (float.IsFinite(rb.LinearVelocity.LengthSquared()) && rb.LinearVelocity.LengthSquared() < 300f * 300f) b.FallVel = rb.LinearVelocity;
                if (float.IsFinite(rb.AngularVelocity.LengthSquared()) && rb.AngularVelocity.LengthSquared() < 20f * 20f) b.FallSpin = rb.AngularVelocity;
            }
        }
        catch { }
        try
        {
            var up = Vector3.Transform(Vector3.Up, npcAt.Orientation);
            var want = new WorldTransform(torso.Position + (Vector3D)(up * 0.5f), npcAt.Orientation);
            if ((want.Position - npcAt.Position).LengthSquared() > 0.01)
            {
                b.Npc.Data.Teleport(in want);
                if (b.Npc.Data.TryGet<RigidBodyData>(out var nrb)) { nrb.LinearVelocity = Vector3.Zero; b.Npc.Data.Set(nrb); }
            }
        }
        catch (Exception e) { if (!_fallenCarryErrLogged) { _fallenCarryErrLogged = true; ModLog.Error("grid npc: carrying its NPC with its torso (legless)", e); } }
        return at;
    }

    /// <summary>The pose is put on: its torso is not sent anywhere; where its frame lies in its torso's (as posed now)
    /// is kept for the next tick.</summary>
    static void FallenKeep(Body b, WorldTransform torsoPosed, WorldTransform at)
    {
        (b.FallPos, b.FallRot) = InFrame(torsoPosed, at);
        b.FallSet = true;
        try { ForgetPlace(b.Grids[0]); } catch { }
    }

    /// <summary>A part's place on its torso a physics step on: its torso moves on meanwhile (sent where it is now, a limb
    /// trailed a step behind a falling torso, and their joint pulled both back).</summary>
    static WorldTransform FallenAhead(Body b, WorldTransform w)
    {
        const float step = 1f / 60f;
        if (b.Detached[0] || !Live(b.Grids[0])) return w;
        var pos = w.Position + (Vector3D)(b.FallVel * step);
        var rot = w.Orientation;
        float spin = b.FallSpin.Length();
        if (spin > 1e-4f)
        {
            var torso = b.Grids[0].Data.GetWorldTransform();
            var com = torso.Position;
            try { if (b.Grids[0].Data.TryGet<RigidBodyMassProperties>(out var mp)) com += (Vector3D)Vector3.Transform(mp.CenterOfMass, torso.Orientation); } catch { }
            var dq = Quaternion.CreateFromAxisAngle(b.FallSpin / spin, spin * step);
            pos = com + (Vector3D)(b.FallVel * step) + (Vector3D)Vector3.Transform((Vector3)(w.Position - com), dq);
            rot = Quaternion.Normalize(dq * rot);
        }
        return new WorldTransform(pos, rot);
    }
}
