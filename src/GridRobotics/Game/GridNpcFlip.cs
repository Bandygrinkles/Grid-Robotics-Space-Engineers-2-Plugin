using System;
using System.Collections.Generic;
using System.Linq;
using Keen.VRage.Core;
using Keen.VRage.Library.Mathematics;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// A state's head turned round, and its pilot's aim. Kept in the rig, by state (Rig.FlipHead, Rig.FlipAim).
///
/// Head flipped: its head (the top part of its head limb, and all on it) turned half round about the vertical through
/// its neck, over whatever it plays there (its clip, the dynamic animation, its look), eased in and out over a third of
/// a second. Its pilot's seat on that head (a cockpit, a seat, a command chair): the pilot's view turns with it, so the
/// body faces away from the view (its front: where the head faced before), its head looks where the pilot's reticle
/// is, and the pilot's keys are the body's own (W ahead of the body). Else the body turned toward the reticle would turn
/// the view with it, and chase it round.
///
/// Aim flipped: what its guns and tools aim at from the pilot's reticle is turned half round about the vertical through
/// the pilot's seat (the reticle behind: ahead). With no pilot, or no reticle (aimed straight ahead of the body), the
/// aim is the dynamic one, not flipped.
///
/// Clip flipped: the body turned half round on its NPC, so its back leads, and its steps played backwards (its stride's
/// cycle run the other way; not turning on the spot), so its feet still push it the way it goes; a clip's whole-body
/// lean turned with it. Its head is turned back the other way on its neck, so it faces where it did (Flip head turns
/// that): a pilot's view from a seat on the head stays where it was, and the keys stay as they were. On its feet only:
/// in the air it flies as built (it turns round again when it lands). Piloted from a seat not on its head (the view
/// fixed to the turned body), it isn't turned.
///
/// Its pilot's seat on a head turned round (Flip head): the body faces away from the view, the keys are the body's own
/// (W: the way its NPC faces), else the body turned toward the reticle would turn the view with it and chase it round.
/// Its head's look is turned in the body's frame (LookTurn) so it reaches what it looks at with the turns it has.
/// </summary>
public static partial class GridNpc
{
    sealed partial class Body
    {
        public float HeadFlipW;                 // how far its head is turned round now (0 .. 1, eased)
        public bool HeadFlipOn, AimFlipOn;      // the state it plays has its head / its pilot's aim flipped
        public int SeatHead = -2;               // its pilot's seat rides on its head (1), doesn't (0); -2 not looked at yet
        public Vector3D? PilotLook;             // where its head looks while piloted (the reticle)
        public bool FlipLogged;
        public float BodyFlipW;                 // how far it is turned front to back now (0 .. 1, eased; its clip flipped)
        public bool BodyFlipOn, FlipPhase;      // the state it plays has its clip flipped; its steps played backwards now
        public double PosePhase => FlipPhase && BodyFlipW >= 0.5f ? -Phase : Phase;   // its stride's cycle, as its pose plays it
        public bool PilotHasReticle;            // its pilot aims by the reticle now (not straight ahead)
    }

    /// <summary>The states a clip can be turned front to back on (on its feet).</summary>
    internal static readonly string[] FlipBodyStates = { "idle", "walk", "run", "back", "strafe_left", "strafe_right", "turn_left", "turn_right", "parked" };

    /// <summary>Each body tick (UpdateRig): the state's flips, the head's turn eased toward them.</summary>
    static void FlipStep(Body b, Rig rig, string state, bool aiming, double dt, RigNow rn)
    {
        bool Has(List<string> l, string s) => l != null && s != null && l.Contains(s);
        bool head = rig != null && (Has(rig.FlipHead, state) || (aiming && Has(rig.FlipHead, "aim")));
        bool aim = rig != null && (Has(rig.FlipAim, state) || (aiming && Has(rig.FlipAim, "aim")));
        bool body = rig != null && Has(rig.FlipBody, state) && Array.IndexOf(FlipBodyStates, state) >= 0;
        b.HeadFlipOn = head; b.AimFlipOn = aim; b.BodyFlipOn = body;
        b.HeadFlipW = Math.Clamp(b.HeadFlipW + (head ? 1f : -1f) * (float)dt * 3f, 0f, 1f);
        // (piloted from a seat that isn't on its head: the view turns with the body, so it isn't turned)
        bool bodyNow = body && !(b.Piloted && !SeatOnHead(b));
        if (b.Flying || b.Riding || b.Legless || b.OnPhysics) b.BodyFlipW = 0f;   // (in the air: as built, at once)
        else b.BodyFlipW = Math.Clamp(b.BodyFlipW + (bodyNow ? 1f : -1f) * (float)dt * 2f, 0f, 1f);
        // the head's turn on its neck: its own flip, less the body's (it faces where it did as the body turns round)
        if (rn != null) rn.HeadFlip = HeadTurn(b) - BodyTurn(b);
        b.FlipPhase = bodyNow && state != "turn_left" && state != "turn_right";
        if ((head || aim || body) && !b.FlipLogged)
        {
            b.FlipLogged = true;
            var what = new List<string>();
            if (body) what.Add("its clip turned front to back (its back leads, its steps played backwards)");
            if (head) what.Add("its head turned round");
            if (aim) what.Add("its pilot's aim turned round");
            ModLog.Write($"grid npcs: a '{b.Design.Name}' plays '{state}' with {string.Join(", ", what)} (its rig's state menu); its pilot's seat {(SeatOnHead(b) ? "is on its head" : "is not on its head")}");
        }
    }

    /// <summary>The body's frame turned front to back as far as its clip's flip has it now (on its feet).</summary>
    static WorldTransform FlipBodyFrame(Body b, WorldTransform at)
    {
        if (b.BodyFlipW <= 1e-4f || b.Flying || b.Riding || b.Legless || b.OnPhysics) return at;
        return new WorldTransform(at.Position, Quaternion.Normalize(at.Orientation * Quaternion.CreateFromAxisAngle(Vector3.Up, BodyTurn(b))));
    }

    static float Smooth01(float w) => w * w * (3f - 2f * w);
    /// <summary>How far round its body is turned now (radians), and its head by its own flip.</summary>
    static float BodyTurn(Body b) => MathF.PI * Smooth01(b.BodyFlipW);
    static float HeadTurn(Body b) => MathF.PI * Smooth01(b.HeadFlipW);

    /// <summary>Its pilot's seat faces its back now (its seat on its head, the head turned round).</summary>
    static bool SeatFacesBack(Body b) => SeatFlipped(b);

    /// <summary>
    /// Its head's look (the body's frame) turned so that, with the head's own turns on its neck (its flip, less the
    /// body's), it ends up where it should: what it looks at, turned as its own flip has it; the pilot's reticle, for a
    /// seat on the head (the view stays on it). Radians about the vertical.
    /// </summary>
    static float LookTurn(Body b) => BodyTurn(b) - (b.Piloted && b.PilotHasReticle && SeatOnHead(b) ? HeadTurn(b) : 0f);

    /// <summary>The top part of its head limb (-1: no head).</summary>
    static int HeadRootOf(IList<PartRec> parts)
    {
        for (int i = 0; i < parts.Count; i++)
            if (parts[i].Limb == "head" && (parts[i].Parent < 0 || parts[parts[i].Parent].Limb != "head")) return i;
        return -1;
    }

    /// <summary>Does its pilot's seat ride on its head (the head's top part, or a part on it)?</summary>
    static bool SeatOnHead(Body b)
    {
        if (b.SeatHead == -2)
        {
            int h = HeadRootOf(b.Parts);
            b.SeatHead = h >= 0 && b.SeatPart >= 0 && b.SeatPart < b.Parts.Length && Under(b.Parts, b.SeatPart, h) ? 1 : 0;
        }
        return b.SeatHead == 1;
    }

    /// <summary>Its pilot's view turned round with its head (its seat on the head, more than half way round now).</summary>
    static bool SeatFlipped(Body b) => b.HeadFlipW >= 0.5f && SeatOnHead(b);

    /// <summary>A point turned half round about the vertical (up) through c.</summary>
    static Vector3D TurnedRound(Vector3D p, Vector3D c, Vector3 up)
    {
        var v = (Vector3)(p - c);
        return c + (Vector3D)(2f * Vector3.Dot(v, up) * up - v);
    }

    /// <summary>A direction turned half round about the vertical.</summary>
    static Vector3 TurnedRound(Vector3 v, Vector3 up) => 2f * Vector3.Dot(v, up) * up - v;

    /// <summary>The head's turn round (PoseM, over its own turn): about its neck's axis when that stands upright, else
    /// about the vertical through its neck.</summary>
    static Matrix HeadFlipM(PartRec part, float angle)
    {
        var pv = Vec(part.Pivot);
        var ax = Vector3.Up;
        var ja = part.JointAxis ?? part.Axis;
        if (ja != null)
        {
            var a = Vector3.Normalize(Vec(ja));
            if (MathF.Abs(a.Y) > 0.85f) ax = a.Y > 0 ? a : -a;
        }
        return Matrix.CreateTranslation(-pv) * Matrix.CreateFromAxisAngle(ax, angle) * Matrix.CreateTranslation(pv);
    }
}
