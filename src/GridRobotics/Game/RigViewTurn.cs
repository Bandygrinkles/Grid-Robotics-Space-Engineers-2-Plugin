using System;
using System.Collections.Generic;
using System.Linq;
using GridRobotics.Core;
using Vector3 = Keen.VRage.Library.Mathematics.Vector3;
using VMatrix = Keen.VRage.Library.Mathematics.Matrix;

namespace GridRobotics.Game;

/// <summary>
/// A joint turned by its block's velocity or the angle bar wherever the editor is. In a clip: its keys (RigViewRec.cs,
/// SetAngle). In GK: the real copy's joint, turned on the simulation (GridNpcGkSpin.cs). In a dynamic state, which has no
/// clip to keep it in: the picture shows it turned, with what hangs from it, and nothing is kept.
/// </summary>
sealed partial class RigView
{
    readonly Dictionary<int, float> _turnTo = new();      // part -> the value the picture shows its joint at (a dynamic state)
    (int Id, string State) _turnFor; bool _turnSaid;
    readonly Dictionary<string, float> _spinHeld = new(); // channel -> a joint turning by its block's velocity while the clip plays
    long _gkPlaySentAt; bool _gkPlaying;                  // GK: the clip's pose last sent to the real copy; a clip was playing on it

    /// <summary>A joint's value as a pose shows it (the picture's, the real copy's): a hinge's or rotor's angle as the rig
    /// keeps it, a piston's metres.</summary>
    float PoseValue(int part, VMatrix[] pose)
    {
        if (_mech == null || pose == null || part <= 0 || part >= _mech.Parts.Length || pose.Length != _mech.Parts.Length) return 0f;
        int par = _mech.Parts[part].Parent;
        if (par < 0 || par >= part) return 0f;
        float v = GkSim.ValueOf(_mech, part, pose[part], pose[par]);
        return float.IsFinite(v) ? v : 0f;
    }

    /// <summary>A joint's value as the editor shows it now: its clip's (FK, IK); in GK the real copy's as it lies; in a
    /// dynamic state the pose shown (the real mech's, with a turn shown on it).</summary>
    float ShownValue(int part)
    {
        bool fromPicture = (_gkOn || Clip == null) && _mech != null && _pose != null && _pose.Length == _mech.Parts.Length;
        return fromPicture ? PoseValue(part, _pose) : AngleOf(part);
    }

    void TurnSet(int part, float to)
    {
        var key = (_selId, _state ?? "");
        if (_turnFor != key) { _turnTo.Clear(); _turnFor = key; _turnSaid = false; }
        _turnTo[part] = to;
    }

    /// <summary>The angle bar in a dynamic state (not GK): the picture shows the joint at that value. False: not here.</summary>
    bool TurnPreviewTo(int part, float value)
    {
        if (_mech == null || _world || _gkOn || part <= 0 || part >= _mech.Parts.Length) return false;
        var p = _mech.Parts[part];
        if (!p.Posable || p.Gone || p.Parent < 0 || p.Parent >= part) return false;
        float v = p.Kind == 1 ? value : value * MathF.PI / 180f;
        bool round = p.Kind == 0 && GridNpc.RigRound(p.Min, p.Max);
        v = round ? WrapPi(v) : Math.Clamp(v, p.Min, p.Max);
        TurnSet(part, v);
        RotorNote(part, "the angle bar (a dynamic state: shown only)", v);
        if (!_turnSaid) { _turnSaid = true; Say("This state is dynamic: the picture shows the joint turned, but nothing is kept (make the state custom to keep a pose)."); }
        return true;
    }

    /// <summary>Each refresh after the pose is worked out: in a dynamic state, each joint given a value (the angle bar, its
    /// block's velocity) shown at it, what hangs from it turned with it.</summary>
    void TurnPreview()
    {
        if (_turnTo.Count == 0) return;
        if (_mech == null || Clip != null || _gkOn || _world || _turnFor != (_selId, _state ?? "")) { _turnTo.Clear(); return; }
        if (_pose == null || _pose.Length != _mech.Parts.Length) return;
        var pose = (VMatrix[])_pose.Clone(); var delta = new VMatrix[pose.Length];
        for (int i = 0; i < pose.Length; i++) delta[i] = VMatrix.Invert(_mech.RestM[i]) * pose[i];
        foreach (int part in _turnTo.Keys.OrderBy(k => k).ToList())   // (nearer the body first: each turns what hangs from it)
        {
            if (part <= 0 || part >= pose.Length) { _turnTo.Remove(part); continue; }
            var p = _mech.Parts[part];
            if (!p.Posable || p.Gone || p.Parent < 0 || p.Parent >= part) continue;
            bool round = p.Kind == 0 && GridNpc.RigRound(p.Min, p.Max);
            float now = GkSim.ValueOf(_mech, part, pose[part], pose[p.Parent]);
            float d = round ? WrapPi(_turnTo[part] - now) : _turnTo[part] - now;
            if (!float.IsFinite(d) || MathF.Abs(d) < 1e-6f) continue;
            // (its joint turned by what is left, about its axis as built; the same turn carried to where it lies now)
            var j = p.Kind == 1 ? VMatrix.CreateTranslation(p.Axis * (d * p.Sign)) : GridNpc.RigJointM(p.Pivot, p.Axis, d * p.Sign);
            var w = VMatrix.Invert(delta[part]) * j * delta[part];
            for (int k = part; k < pose.Length; k++)
                if (k == part || Under(k, part)) { pose[k] *= w; delta[k] *= w; }
        }
        _pose = pose; _delta = delta;
    }

    /// <summary>GK on the game's physics: the real copy's joint set to a value (the angle bar's: degrees, a piston's
    /// metres), on the simulation. False: no copy to set.</summary>
    bool GkTurnTo(int part, float value)
    {
        if (!_gkOn || !GkReal || !_gkRealOn || !_gkRealReady || _mech == null || part <= 0 || part >= _mech.Parts.Length) return false;
        var p = _mech.Parts[part];
        if (!p.Posable || p.Gone) return false;
        if (GkIsFrozen(part)) { Say($"It is frozen: thaw it ({RigHotkeys.Text("gk_freeze")}) to turn it."); return true; }
        float v = p.Kind == 1 ? value : value * MathF.PI / 180f;
        int mech = _gkRealId; var view = _mech;
        Send(() => GridNpc.GkTurn(mech, view, part, v));
        RotorNote(part, "the angle bar (GK)", v);
        return true;
    }

    /// <summary>The joints that turn by their block's velocity on the real copy (none while the clip plays: its keys have
    /// the turn then, BlockVelTick).</summary>
    Dictionary<int, float> GkSpinsNow(bool play)
    {
        var d = new Dictionary<int, float>();
        if (play || _mech == null) return d;
        foreach (var (part, v) in _blockVel)
            if (part > 0 && part < _mech.Parts.Length && _mech.Parts[part].Posable && !_mech.Parts[part].Gone && !GkIsFrozen(part)) d[part] = v;
        return d;
    }

    /// <summary>GK, each refresh: a joint turning by its velocity on the copy stops at its limit (a rotor with none goes
    /// right round).</summary>
    void GkSpinWatch()
    {
        if (_blockVel.Count == 0 || !_gkRealReady || _mech == null || _pose == null || _pose.Length != _mech.Parts.Length) return;
        foreach (var (part, v) in _blockVel.ToList())
        {
            if (part <= 0 || part >= _mech.Parts.Length) { _blockVel.Remove(part); continue; }
            var p = _mech.Parts[part];
            if (p.Kind == 0 && GridNpc.RigRound(p.Min, p.Max)) continue;
            float a = PoseValue(part, _pose), room = p.Kind == 1 ? 0.005f : 0.004f;
            if ((v > 0 && a >= p.Max - room) || (v < 0 && a <= p.Min + room))
            {
                _blockVel.Remove(part); _gkRealSetAt = 0;
                Say($"{Short(p.Label)} is at its limit: it stops there.");
            }
        }
    }
}
