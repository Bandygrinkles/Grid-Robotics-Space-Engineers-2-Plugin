using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using GridRobotics.Core;
using Vector3 = Keen.VRage.Library.Mathematics.Vector3;
using VMatrix = Keen.VRage.Library.Mathematics.Matrix;
using RigMechView = GridRobotics.Game.GridNpc.RigMechView;

namespace GridRobotics.Game;

/// <summary>
/// The rig editor's third mode, GK: gravity kinematics.
///
/// The body in the editor's picture as a jointed body under gravity, in the editor alone: the real one in the world is
/// never put in these poses. Each part is its box, its eight corners points with its grid's mass shared out among them,
/// kept the box's shape; a joint is two points on its axis that both its parts carry (a hinge); a joint held is its two
/// parts kept as one; the whole mech held is its torso kept where it is. Moved by position (a Verlet step, then every
/// length put right a few times over: stable whatever is pulled), the ground a floor no point goes under (with friction:
/// it comes to rest), joints kept inside their limits. A drag pulls a point of a part to the mouse; let go, what moved
/// keeps its speed (thrown). What it does can be recorded: a key every tenth of a second, each joint's angle and the
/// body's own channels read back from where the parts lie.
/// </summary>
sealed class GkSim
{
    readonly RigMechView _m;
    readonly int _n;
    readonly List<Vector3> _p = new(), _q = new();     // the points now, and a step ago
    readonly List<float> _w = new();                   // one over each point's mass
    readonly List<(int A, int B, float Len, int Hold)> _links = new();   // Hold: -1 always; -2 the drag's; i: while part i's joint is held
    readonly int[] _axisA;                             // per part: its joint's first axis point (the second follows it); -1: no hinge
    readonly Vector3[] _boxC, _boxH;                   // per part: its box here (its grid's space), never thinner than can be told which way it lies
    readonly float[] _yawPitchRoll = new float[3];     // the body's own channels as last read (kept going the same way round)
    public readonly bool[] Held;                       // per part: its joint held
    public bool BodyHeld = true;                       // the whole mech held where it is
    public float G = 1f;                               // gravity (g)
    public VMatrix[] Pose;                             // each part's place (design space), as the points lie
    public string Bad;                                 // why it can't run (null: it runs)
    int _grab = -1, _grabPart = -1; Vector3 _target; bool _dragBody;
    static readonly int[] Tetra = { 0, 3, 5, 6 };      // four of a box's corners, not in one plane
    static float _sJoint, _sPitch, _sYaw, _sRoll;      // which way the rig's own turns run, tried once

    public bool Dragging => _grab >= 0 || _dragBody;
    public int DragPart => _grabPart;

    public GkSim(RigMechView m, VMatrix[] pose, VMatrix[] delta)
    {
        _m = m; _n = m.Parts.Length;
        Held = Enumerable.Repeat(true, _n).ToArray();
        _axisA = Enumerable.Repeat(-1, _n).ToArray();
        _boxC = new Vector3[_n]; _boxH = new Vector3[_n];
        Pose = (VMatrix[])pose.Clone();
        try
        {
            Calibrate();
            for (int i = 0; i < _n; i++)
            {
                var part = m.Parts[i];
                _boxC[i] = part.BoxC;
                _boxH[i] = new Vector3(MathF.Max(0.15f, part.BoxH.X), MathF.Max(0.15f, part.BoxH.Y), MathF.Max(0.15f, part.BoxH.Z));
                float w = 8f / MathF.Max(20f, part.Gone ? 20f : part.Mass);
                for (int k = 0; k < 8; k++)
                {
                    var local = _boxC[i] + new Vector3((k & 1) == 0 ? -_boxH[i].X : _boxH[i].X, (k & 2) == 0 ? -_boxH[i].Y : _boxH[i].Y, (k & 4) == 0 ? -_boxH[i].Z : _boxH[i].Z);
                    Add(Vector3.Transform(local, pose[i]), w);
                }
                for (int a = 0; a < 8; a++) for (int b = a + 1; b < 8; b++) Link(8 * i + a, 8 * i + b, -1);
            }
            for (int i = 1; i < _n; i++)
            {
                var part = m.Parts[i];
                int up = part.Parent;
                if (up < 0 || up >= i) continue;
                bool hinge = part.Posable && part.Kind == 0 && !part.Gone;
                if (hinge)
                {
                    // its joint: two points on its axis, each carried by both parts
                    var pivot = Vector3.Transform(part.Pivot, delta[up]);
                    var axis = Vector3.Normalize(Vector3.TransformNormal(part.Axis, delta[up]));
                    float light = 4f * MathF.Max(_w[8 * i], _w[8 * up]);
                    _axisA[i] = _p.Count;
                    Add(pivot + axis * 0.5f, light); Add(pivot - axis * 0.5f, light);
                    foreach (int k in Tetra) { Link(_axisA[i], 8 * up + k, -1); Link(_axisA[i], 8 * i + k, -1); Link(_axisA[i] + 1, 8 * up + k, -1); Link(_axisA[i] + 1, 8 * i + k, -1); }
                }
                // held (or no hinge there: a piston, a part with no joint): the two kept as one
                foreach (int a in Tetra) foreach (int b in Tetra) Link(8 * i + a, 8 * up + b, hinge ? i : -1);
            }
            _grab = _p.Count; Add(_p[0], 0f);   // (the drag's own point: carried by a part while it is dragged)
            _grab = -1;
            MakePose();
            // (the parts' places read back from the points must be the ones they were made from)
            for (int i = 0; i < _n && Bad == null; i++)
                if ((Vector3.Transform(_boxC[i] + new Vector3(0.3f, 0.2f, 0.1f), Pose[i]) - Vector3.Transform(_boxC[i] + new Vector3(0.3f, 0.2f, 0.1f), pose[i])).Length() > 0.02f)
                    Bad = "its parts' places don't read back as they were set";
        }
        catch (Exception e) { Bad = "it failed to start (see the log)"; ModLog.Error("rig editor: starting its gravity mode", e); }
    }

    void Add(Vector3 at, float w) { _p.Add(at); _q.Add(at); _w.Add(w); }
    void Link(int a, int b, int hold) { _links.Add((a, b, (_p[a] - _p[b]).Length(), hold)); }

    /// <summary>Which way the rig's own turns run (a joint's angle, the body's pitch, turn and roll): tried once on the
    /// rig's own matrices, so what is read back here is what they would make.</summary>
    static void Calibrate()
    {
        if (_sJoint != 0) return;
        var axis = Vector3.UnitY; var u0 = Vector3.UnitX;
        var u1 = Vector3.TransformNormal(u0, GridNpc.RigJointM(Vector3.Zero, axis, 0.3f));
        _sJoint = Vector3.Dot(axis, Vector3.Cross(u0, u1)) >= 0 ? 1f : -1f;
        _sPitch = Vector3.TransformNormal(Vector3.UnitZ, GridNpc.RigRootM(0, new[] { 0f, 0.3f, 0f, 0f })).Y >= 0 ? 1f : -1f;
        _sYaw = Vector3.TransformNormal(Vector3.UnitZ, GridNpc.RigRootM(0, new[] { 0f, 0f, 0f, 0.3f })).X >= 0 ? 1f : -1f;
        _sRoll = Vector3.TransformNormal(Vector3.UnitX, GridNpc.RigRootM(0, new[] { 0f, 0f, 0.3f, 0f })).Y >= 0 ? 1f : -1f;
    }

    float W(int i) => i < 8 && BodyHeld ? 0f : _w[i];   // (the whole mech held (a regular grid's main grid too): its torso's points stay)

    // ---- dragging ----
    /// <summary>A part taken hold of at a point (design space). Its torso, with the whole mech held: it is moved where
    /// the mouse goes, all of it.</summary>
    public void Grab(int part, Vector3 at)
    {
        Release();
        _grabPart = part; _target = at;
        if (part == 0 && BodyHeld) { _dragBody = true; _grabAt = at; return; }   // (a regular grid's main grid too, as a torso)
        _grab = _p.Count - 1;
        _p[_grab] = at; _q[_grab] = at;
        _links.RemoveAll(l => l.Hold == -2);
        foreach (int k in Tetra) Link(_grab, 8 * part + k, -2);
    }
    Vector3 _grabAt;

    public void Target(Vector3 at) { _target = at; }

    /// <summary>Let go: what moved keeps its speed.</summary>
    public void Release()
    {
        _grab = -1; _grabPart = -1; _dragBody = false;
        _links.RemoveAll(l => l.Hold == -2);
    }

    /// <summary>Is anything free to move when this part is pulled (its own joint, one above it, or the whole mech)?</summary>
    public bool CanMove(int part)
    {
        if (!BodyHeld) return true;
        for (int i = part, guard = 0; i > 0 && guard < 64; i = _m.Parts[i].Parent, guard++)
            if (_axisA[i] >= 0 && !Held[i]) return true;
        return part == 0;
    }

    // ---- a step ----
    public void Step(float dt)
    {
        if (Bad != null) return;
        try
        {
            int sub = Math.Clamp((int)MathF.Ceiling(dt * 120f), 1, 6);
            float h = dt / sub;
            for (int s = 0; s < sub; s++) Sub(h);
            MakePose();
        }
        catch (Exception e) { Bad = "it failed (see the log)"; ModLog.Error("rig editor: its gravity mode", e); }
    }

    void Sub(float h)
    {
        var fall = new Vector3(0, -9.81f * G * h * h, 0);
        float keep = MathF.Max(0f, 1f - 0.5f * h);   // (the air, its joints' own drag: it comes to rest)
        int count = _p.Count - 1;
        for (int i = 0; i < count; i++)
        {
            if (W(i) <= 0f) { _q[i] = _p[i]; continue; }
            var v = (_p[i] - _q[i]) * keep;
            _q[i] = _p[i];
            _p[i] += v + fall;
        }
        if (_dragBody)
        {
            // the whole mech, held, moved where the mouse goes (its free limbs trail)
            var by = (_target - _grabAt) * 0.35f;
            _grabAt += by;
            for (int i = 0; i < 8; i++) { _p[i] += by; _q[i] = _p[i]; }
        }
        else if (_grab >= 0) { _p[_grab] += (_target - _p[_grab]) * 0.35f; _q[_grab] = _p[_grab]; }
        for (int it = 0; it < 10; it++)
        {
            for (int l = 0; l < _links.Count; l++)
            {
                var (a, b, len, hold) = _links[l];
                if (hold >= 0 && !Held[hold]) continue;
                float wa = a == _grab ? 0f : W(a), wb = b == _grab ? 0f : W(b), ws = wa + wb;
                if (ws <= 0f) continue;
                var d = _p[b] - _p[a];
                float now = d.Length();
                if (now < 1e-6f) continue;
                var fix = d * ((now - len) / now / ws);
                _p[a] += fix * wa; _p[b] -= fix * wb;
            }
            // the ground: a floor (a regular grid has none of its own: its picture floats)
            if (!_m.HasCentre)
                for (int i = 0; i < 8 * _n; i++)
                {
                    if (_p[i].Y >= 0f || W(i) <= 0f) continue;
                    var at = _p[i]; var was = _q[i];
                    at.Y = 0f;
                    was.X = at.X - (at.X - was.X) * 0.6f; was.Z = at.Z - (at.Z - was.Z) * 0.6f;   // (it drags on the ground)
                    if (was.Y < 0f) was.Y = 0f;
                    _p[i] = at; _q[i] = was;
                }
        }
        Limits();
    }

    /// <summary>Each free joint kept inside its limits: its part turned back about its axis by what it is over.</summary>
    void Limits()
    {
        for (int i = 1; i < _n; i++)
        {
            if (_axisA[i] < 0 || Held[i]) continue;
            var part = _m.Parts[i];
            if (part.Min <= -MathF.PI + 0.01f && part.Max >= MathF.PI - 0.01f) continue;   // (it goes right round)
            var mine = Frame(i); var above = Frame(part.Parent);
            float angle = AngleOf(i, mine, above);
            float over = angle < part.Min ? angle - part.Min : angle > part.Max ? angle - part.Max : 0f;
            if (MathF.Abs(over) < 1e-3f) continue;
            // (back by what it is over: the rig's angle runs _sJoint * Sign times the turn about the axis as it lies)
            float turn = -over * part.Sign * _sJoint;
            var a = _p[_axisA[i]]; var axis = a - _p[_axisA[i] + 1];
            if (axis.LengthSquared() < 1e-8f) continue;
            axis = Vector3.Normalize(axis);
            var mid = (a + _p[_axisA[i] + 1]) * 0.5f;
            float c = MathF.Cos(turn), s = MathF.Sin(turn);
            for (int k = 8 * i; k < 8 * i + 8; k++)
            {
                _p[k] = Turn(_p[k], mid, axis, c, s);
                _q[k] = Turn(_q[k], mid, axis, c, s);
            }
        }
        static Vector3 Turn(Vector3 v, Vector3 about, Vector3 axis, float c, float s)
        {
            var r = v - about;
            return about + r * c + Vector3.Cross(axis, r) * s + axis * (Vector3.Dot(axis, r) * (1 - c));
        }
    }

    // ---- reading it back ----
    /// <summary>A part's place from its box's corners: its grid's own axes as they lie, its grid's origin under them.</summary>
    VMatrix Frame(int i)
    {
        int o = 8 * i;
        var x = _p[o + 1] - _p[o]; var y = _p[o + 2] - _p[o];
        if (x.LengthSquared() < 1e-10f || y.LengthSquared() < 1e-10f) return Pose[i];
        x = Vector3.Normalize(x);
        y -= x * Vector3.Dot(x, y);
        if (y.LengthSquared() < 1e-10f) return Pose[i];
        y = Vector3.Normalize(y);
        var z = Vector3.Cross(x, y);
        var mid = Vector3.Zero;
        for (int k = 0; k < 8; k++) mid += _p[o + k];
        mid *= 0.125f;
        var origin = mid - (x * _boxC[i].X + y * _boxC[i].Y + z * _boxC[i].Z);
        return VMatrix.CreateWorld(origin, -z, y);
    }

    void MakePose()
    {
        var pose = new VMatrix[_n];
        for (int i = 0; i < _n; i++) pose[i] = Frame(i);
        Pose = pose;
    }

    /// <summary>A hinge's angle as the rig has it, from where its part and the one it hangs from lie.</summary>
    float AngleOf(int i, VMatrix mine, VMatrix above) => AngleOf(_m, i, mine, above);

    static float AngleOf(RigMechView m, int i, VMatrix mine, VMatrix above)
    {
        var part = m.Parts[i];
        var rel = (VMatrix.Invert(m.RestM[i]) * mine) * VMatrix.Invert(VMatrix.Invert(m.RestM[part.Parent]) * above);
        var axis = part.Axis;
        var u0 = Vector3.Normalize(Vector3.Cross(axis, MathF.Abs(axis.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX));
        var u1 = Vector3.TransformNormal(u0, rel);
        float raw = MathF.Atan2(Vector3.Dot(axis, Vector3.Cross(u0, u1)), Vector3.Dot(u0, u1));
        return raw * _sJoint / (part.Sign == 0 ? 1f : part.Sign) + part.Zero;
    }

    /// <summary>A joint's value as two of its parts lie (any pose: the editor's picture, the real copy's): a hinge's or
    /// rotor's angle as the rig keeps it (not held to its limits), a piston's metres.</summary>
    internal static float ValueOf(RigMechView m, int i, VMatrix mine, VMatrix above)
    {
        var part = m.Parts[i];
        if (part.Kind == 1)
        {
            var rel = (VMatrix.Invert(m.RestM[i]) * mine) * VMatrix.Invert(VMatrix.Invert(m.RestM[part.Parent]) * above);
            float along = Vector3.Dot(rel.Translation, part.Axis) / MathF.Max(1e-6f, part.Axis.LengthSquared());
            return along / (part.Sign == 0 ? 1f : part.Sign) + part.Zero;
        }
        Calibrate();
        return AngleOf(m, i, mine, above);
    }

    /// <summary>
    /// The pose as the rig keeps one: each hinge's angle (inside its limits) and, for a mech or robot, the body's own
    /// channels (up, pitch, roll, turn), read off its torso; its turns keep going the way they went (no jump of a whole
    /// turn between one reading and the next, and of the two ways a pitch past straight up or down can be told, the one
    /// nearer the last).
    /// </summary>
    public void Read(float[] angle, float[] root) => ReadPose(_m, Pose, angle, root, _yawPitchRoll);

    /// <summary>The same, of any pose of a body (GK on the game's physics: the real copy's parts as they lie). last: the
    /// body's turn, pitch and roll as last read (kept going the same way round).</summary>
    public static void ReadPose(RigMechView m, VMatrix[] pose, float[] angle, float[] root, float[] last)
    {
        Calibrate();
        var _yawPitchRoll = last;
        for (int i = 1; i < m.Parts.Length; i++)
        {
            var part = m.Parts[i];
            if (!part.Posable || part.Gone || part.Parent < 0 || part.Parent >= i) continue;
            // (a piston: how far out it is, in metres)
            float a = part.Kind == 1 ? ValueOf(m, i, pose[i], pose[part.Parent]) : AngleOf(m, i, pose[i], pose[part.Parent]);
            if (float.IsFinite(a)) angle[i] = Math.Clamp(a, part.Min, part.Max);
        }
        if (root == null) return;   // (a regular grid's main grid has the body's channels too)
        var d0 = VMatrix.Invert(m.RestM[0]) * pose[0];
        var mid = new Vector3(0, m.Mid, 0);
        root[0] = Vector3.Transform(mid, d0).Y - m.Mid;
        var f = Vector3.TransformNormal(Vector3.UnitZ, d0);
        float pitch = _sPitch * MathF.Asin(Math.Clamp(f.Y, -1f, 1f));
        float yaw = MathF.Abs(f.Y) < 0.9995f ? _sYaw * MathF.Atan2(f.X, f.Z) : _yawPitchRoll[0];
        var flat = GridNpc.RigRootM(0, new[] { 0f, pitch, 0f, yaw });
        var v = Vector3.TransformNormal(Vector3.TransformNormal(Vector3.UnitX, d0), VMatrix.Invert(flat));
        float roll = _sRoll * MathF.Atan2(v.Y, v.X);
        // the same turn told the other way (past straight up or down): the nearer of the two to the last reading
        float[] one = { Near(yaw, _yawPitchRoll[0]), Near(pitch, _yawPitchRoll[1]), Near(roll, _yawPitchRoll[2]) };
        float[] two = { Near(yaw + MathF.PI, _yawPitchRoll[0]), Near(MathF.PI - pitch, _yawPitchRoll[1]), Near(roll + MathF.PI, _yawPitchRoll[2]) };
        float d1 = 0, d2 = 0;
        for (int k = 0; k < 3; k++) { d1 += MathF.Abs(one[k] - _yawPitchRoll[k]); d2 += MathF.Abs(two[k] - _yawPitchRoll[k]); }
        var pick = d1 <= d2 ? one : two;
        Array.Copy(pick, _yawPitchRoll, 3);
        root[1] = pick[1]; root[2] = pick[2]; root[3] = pick[0];
        static float Near(float a, float to) { while (a - to > MathF.PI) a -= 2 * MathF.PI; while (a - to < -MathF.PI) a += 2 * MathF.PI; return a; }
    }

    /// <summary>The body's own channels as it starts (its last reading: its turns go on from there).</summary>
    public void Began(float[] root) { if (root != null && root.Length >= 4) { _yawPitchRoll[0] = root[3]; _yawPitchRoll[1] = root[1]; _yawPitchRoll[2] = root[2]; } }

    /// <summary>How fast it still moves (the fastest of its points, m/s over the last step).</summary>
    public float Speed(float dt)
    {
        float top = 0;
        for (int i = 0; i < 8 * _n; i++) top = MathF.Max(top, (_p[i] - _q[i]).LengthSquared());
        return MathF.Sqrt(top) * 120f;
    }
}

sealed partial class RigView
{
    // ================= GK: gravity kinematics (GkSim) =================
    // GK runs on the game's own physics (a real copy built on the stage: GridNpcGk.cs); tuning rig_gk_real=0: the
    // editor's own simulation (GkSim) instead
    static bool GkReal => Tuning.B("rig_gk_real", true);
    bool _gkRealOn, _gkRealReady, _gkRealTargetDirty; int _gkRealId, _gkRealSaid = -1; long _gkRealSetAt, _gkRealStartAt, _gkRealTargetAt; Vector3 _gkRealTarget;
    readonly float[] _gkLast = new float[3];
    bool GkActive => GkReal ? _gkRealReady : _gk != null && _gk.Bad == null;
    // (a rotor's ring held in GK: the point held, on its part; where round the ring the mouse has it, and where it is now, both
    // counted on past a whole turn)
    bool _gkRing; int _gkRingPart = -1; Vector3 _gkRingLocal; float _gkRingWant, _gkRingCur;
    // (its joint's value when it was taken hold of, where round the ring that was, how far round the ring the point goes for
    // each unit of the joint's value (+-1 a radian), the value last sent, and when)
    float _gkRingVal0, _gkRingPhase0, _gkRingPer = 1f, _gkRingSent = float.NaN; long _gkRingSentAt;
    bool _gkOn, _gkRec, _gkDrag; GkSim _gk; float _gkG = 1f, _gkDepth, _gkTime = -1, _gkRecNext; bool _gkBodyHeld = true; bool[] _gkHeld; bool _gkBadSaid;
    Control[] _gkRow; bool _gkRowOn; Border _gkPartBtn, _gkLoopBtn, _gkBodyBtn; TextBlock _gkGText;

    /// <summary>The GK mode's own controls (a group of the top bar's, under the view's buttons; shown in GK mode).</summary>
    Control[] BuildGk()
    {
        // (its own Clip button is gone. Its hotkey, Alt, still turns it on and off in GK)
        _gkGText = Txt("Gravity: 1.0 g", 13);
        _gkPartBtn = Btn("Part: held", () => GkHold(0));
        // (RigViewGk2.cs)
        _gkLoopBtn = Btn("Loop Throw: off", GkLoopToggle);
        _gkBodyBtn = Btn("Whole mech: held", () => GkHold(2));
        // (a row that wraps: on a narrow screen its last buttons go to a second line, never under the right panel) (Swim up
        // beside the Speed limit, RigUi's second row)
        _gkRow = new Control[] { Btn("-", () => GkGravity(-0.1f)), _gkGText, Btn("+", () => GkGravity(0.1f)),
                     _gkPartBtn, _gkLoopBtn, BuildGkLoopTime(), _gkBodyBtn, Btn("Free all", () => GkHold(3)), Btn("Hold all", () => GkHold(4)),
                     _gkFreezeBtn = Btn("Freeze Grid: off", GkFreezeGrid), Btn("Start over", GkReset) };   // (Freeze Grid: RigViewLook.cs)
        foreach (var it in _gkRow) it.IsVisible = false;
        _gkRowOn = false;
        return _gkRow;
    }

    /// <summary>The mode picked by its own button: 0 FK, 1 IK, 2 GK.</summary>
    void SetMode(int mode)
    {
        int cur = _gkOn ? 2 : _ik ? 1 : 0;
        if (mode == cur) return;
        if (mode == 2 && _world) { Say("GK is the editor's own (its stage, its gravity): go back to the editor for it."); return; }
        if (_gkOn) { _gkOn = false; GkEnd(); }
        _ik = mode == 1;
        if (mode == 2)
        {
            _gkOn = true; _gk = null; _gkTime = -1;
            // (as the game's own gravity is where it stands in the world; from there down to none with - and +)
            if (_mech != null && _mech.Live && _mech.GravityG >= 0f) _gkG = MathF.Round(Math.Clamp(_mech.GravityG, 0f, 1f) * 10f) / 10f;
            Say("GK: gravity. Everything is held at first: free a part, its limb or the whole mech (the buttons below the view), then drag it, drop it, throw it. It is built for real on the editor's stage while GK is on; the one in the world isn't moved.");
        }
        else Say(mode == 1 ? "IK: the limb's joints above the part grabbed turn with it." : "FK: the joint grabbed turns alone.");
    }

    /// <summary>
    /// A piston the real copy found sliding the other way from how the editor had it (an older design: GkMakeReady sets it
    /// right from the piston's own blocks and the copy with it): the editor's part takes the copy's way at once, so no pose
    /// worked out the old way goes to the copy before the next picture of the grid comes with it.
    /// </summary>
    void GkSignsOnto(RigMechView m)
    {
        var v = GridNpc.RigLink.Gk;
        if (m == null || v?.Signs == null || !_gkRealOn || v.Over || v.Id != m.Id || v.Signs.Length != m.Parts.Length) return;
        for (int i = 0; i < v.Signs.Length; i++)
            if (v.Signs[i] != 0f && m.Parts[i].Kind == 1 && m.Parts[i].Sign != v.Signs[i]) m.Parts[i].Sign = v.Signs[i];
    }

    void GkEnd()
    {
        if (_gkRec) GkRecord();
        GkRealEnd();
        _gk = null; _gkDrag = false; _listsSig = "";
    }

    /// <summary>The real copy is removed (GK left, the tab hidden, another mech picked): its blueprint shows again.</summary>
    void GkRealEnd()
    {
        if (_gkRealOn) RoboBrain.ServerQueue.Enqueue(server => { try { GridNpc.GkStop(server, "GK was left"); } catch (Exception e) { ModLog.Error("rig editor (GK): leaving", e); } });
        _gkRealOn = false; _gkRealReady = false; _gkRealTargetDirty = false; _gkDrag = false; _gkPlaying = false;
    }

    long _gkMovedAt;
    /// <summary>GK: the player has hold of it: its handles aren't drawn (they trail it). (Not while it only falls or lies
    /// there)</summary>
    bool GkBusy => _gkOn && _gkDrag;

    /// <summary>GK only, each refresh while the panel shows: H holds the joint that is grabbed (or picked; the torso: the
    /// whole mech), Shift + H puts every hold back on (Space: Space flies the view up now). While a part is dragged Space
    /// holds or frees it again, and the view doesn't fly up.</summary>
    void GkKeys()
    {
        // (its hotkeys: RigHotkeys; Alt, H and Shift + H unless the player set others)
        bool clip = Hot("gk_clip"), holdAll = Hot("gk_hold_all"), hold = Hot("gk_hold"), holdLimb = Hot("gk_hold_limb");
        // (a part being dragged: Space holds or frees it as H does, Ctrl + Space its limb, Shift + Space every hold; the
        // view doesn't fly up meanwhile, ViewFly.)
        bool dHold = Hot("gk_hold_drag"), dLimb = Hot("gk_hold_drag_limb"), dAll = Hot("gk_hold_drag_all");
        if (_drag >= 0) { hold |= dHold; holdLimb |= dLimb; holdAll |= dAll; }
        bool freeze = Hot("gk_freeze"), freezeLimb = Hot("gk_freeze_limb"), freezeAll = Hot("gk_freeze_all");
        if (!_gkOn || _mech == null || _typeId != null) return;   // (a value or a name being typed: its keys are the text's, as in EditKeys)
        if (clip) GkRecord();   // Clip (what it does goes into the clip) on or off
        // (B: the part you hold or picked frozen or thawed; Ctrl + B its limb; Shift + B everything.)
        if (freezeAll) GkFreeze(2);
        else if (freeze || freezeLimb)
        {
            int fp = _gkDrag && _drag >= 0 ? _drag : _selPart;
            if (fp < 0 || fp >= _mech.Parts.Length) Say($"Grab or pick a part first: {RigHotkeys.Text("gk_freeze")} freezes or thaws it ({RigHotkeys.Text("gk_freeze_limb")}: its limb; {RigHotkeys.Text("gk_freeze_all")}: everything).");
            else { _selPart = fp; _listsSig = ""; GkFreeze(freezeLimb && fp > 0 ? 1 : 0); }
        }
        if (!hold && !holdAll && !holdLimb) return;
        int n = _mech.Parts.Length;
        if (_gkHeld == null || _gkHeld.Length != n) _gkHeld = Enumerable.Repeat(true, n).ToArray();
        if (holdAll)
        {
            for (int i = 0; i < n; i++) _gkHeld[i] = true;
            _gkBodyHeld = true;
            Say("Every hold is on again.");
        }
        else
        {
            int p = _gkDrag && _drag >= 0 ? _drag : _selPart;
            if (p < 0 || p >= n) { Say($"Grab or pick a part first: {RigHotkeys.Text("gk_hold")} holds or frees its joint ({RigHotkeys.Text("gk_hold_limb")}: its limb; {RigHotkeys.Text("gk_hold_all")}: every hold)."); return; }
            // (a part with no hinge, rotor or piston of its own (a docked module): held or freed with the part it is on, as
            // it moves with it.)
            for (int guard = 0; guard < 64 && p > 0 && !_mech.Parts[p].Posable && _mech.Parts[p].Parent >= 0 && _mech.Parts[p].Parent < n; guard++) p = _mech.Parts[p].Parent;
            // (on, and off again)
            if (p == 0) GkHold(2);   // (the torso: the whole mech, held or free; a regular grid's main grid the same)
            else if (_mech.Parts[p].Posable)
            {
                _selPart = p;
                GkHold(holdLimb ? 1 : 0);
                string what = Short(_mech.Parts[p].Label);
                Say(holdLimb ? (_gkHeld[p] ? $"{what}: its whole limb is held where it is." : $"{what}: its whole limb is free: it swings and falls.")
                             : (_gkHeld[p] ? $"{what} is held where it is (as the torso is)." : $"{what} is free: it swings and falls."));
            }
            else { Say("That part has no hinge, rotor or piston to hold."); return; }
        }
        _gkRealSetAt = 0;   // (told to the real copy at once)
        _listsSig = "";
    }

    /// <summary>May anything move when this part is pulled (its own joint free, one above it, or the whole mech)?</summary>
    bool GkCanMove(int part)
    {
        if (_mech == null) return false;
        if (GkIsFrozen(part)) return false;   // (frozen: it can't be moved at all)
        // (held or free, a part can be dragged: a held one (holds keep a part where it is) goes where it is put, with what
        // is held to it, as the held torso does; a regular grid's main grid as a torso)
        return true;
    }

    /// <summary>
    /// GK on the game's physics, each refresh: the real copy asked for once the stage is up (built there by the
    /// simulation thread), its holds and gravity sent as they are set (and that the editor still shows it: left alone
    /// for three seconds it is removed), its parts' places taken as the picture's pose, and recorded if asked.
    /// </summary>
    void GkRealTick(float dt)
    {
        long now = Environment.TickCount64;
        bool can = _gkOn && _mech != null && _pose != null && _delta != null && _pose.Length == _mech.Parts.Length && !_demo;
        if (!can) { if (_gkRec) GkRecord(); GkRealEnd(); return; }
        // a clip playing plays: the copy's held parts go where it has them (GridNpcGkSpin.cs), from the pose worked out
        // just now; its free parts swing after them
        bool play = _playing && Clip != null;
        if (play && _gkRec) GkRecord();   // (Play while recording: the recording stops, as before)
        int n = _mech.Parts.Length;
        if (_gkHeld == null || _gkHeld.Length != n) _gkHeld = Enumerable.Repeat(true, n).ToArray();
        if (!_gkRealOn)
        {
            var st = RigStage.StageNow;
            if (st == null || st.Id != _selId || !HoloUp) return;   // (the stage first: its blueprint's)
            int id = _selId; var stage = st.At; var pose = (VMatrix[])_pose.Clone();
            RoboBrain.ServerQueue.Enqueue(server => { try { GridNpc.GkStart(server, id, stage, pose); } catch (Exception e) { ModLog.Error("rig editor (GK): starting", e); } });
            _gkRealOn = true; _gkRealReady = false; _gkRealId = id; _gkRealStartAt = now; _gkRealSetAt = 0; _gkTime = _time;
            var r0 = RootNow(); _gkLast[0] = r0[3]; _gkLast[1] = r0[1]; _gkLast[2] = r0[2];
            Say("GK: building it for real on the stage (the game's own physics has it from here)...");
        }
        int mech = _gkRealId;
        if (now - _gkRealSetAt > 150)
        {
            _gkRealSetAt = now;
            var held = (bool[])_gkHeld.Clone(); bool body = _gkBodyHeld; float g = _gkG;
            Send(() => GridNpc.GkSet(mech, held, body, g));
            // (its frozen parts, its dampener, and the drag speed of the part held: RigViewGk2.cs)
            var frozen = GkFrozenNow(); float damp = _gkDamp, fastest = GkDragMax(); bool noLimit = !_speedLimit, loop = _gkLoop, swim = _gkSwim, autoReset = _gkAutoReset, floorOn = _gkFloor; float loopTime = _gkLoopTime;
            float strength = RigStageLook.DragStrength;
            Send(() => GridNpc.GkMore(mech, frozen, damp, fastest, noLimit, loop, loopTime, swim, autoReset, floorOn, strength));
            // (a joint's block velocity: it turns on the copy; while the clip plays its keys have the turn: RigViewTurn.cs)
            var spin = GkSpinsNow(play); var mv = _mech;
            Send(() => GridNpc.GkSpin(mech, mv, spin));
        }
        if (play && _gkRealReady)
        {
            _gkTime = _time;   // (the time moves as it plays: not a time picked to start over from)
            if (now - _gkPlaySentAt > 25)
            {
                _gkPlaySentAt = now; _gkPlaying = true; var playPose = (VMatrix[])_pose.Clone();
                // (the parts the clip turns: a channel of their own in it; the rest swing, free)
                var pc = Clip; var driven = new bool[_mech.Parts.Length];
                for (int i = 0; i < driven.Length; i++) { var pp = _mech.Parts[i]; driven[i] = pp.Posable && !pp.Gone && pc.Ch.ContainsKey(pp.Key); }
                Send(() => GridNpc.GkPlay(mech, playPose, driven));
            }
        }
        else if (_gkPlaying) { _gkPlaying = false; _gkTime = _time; Send(() => GridNpc.GkPlay(mech, null)); }   // (stopped: the held parts stay where it left them)
        if (_gkDrag && _gkRing) GkRingAim();   // (a ring held: its target kept just ahead of where its point is now, round the ring)
        if (_gkDrag && _gkRealTargetDirty && now - _gkRealTargetAt > 15)   // (each frame: the drag starts and follows without waiting)
        {
            _gkRealTargetAt = now; _gkRealTargetDirty = false; var to = _gkRealTarget;
            Send(() => GridNpc.GkTarget(mech, to));
        }
        if (!play && !_gkRec && _gkRealReady && MathF.Abs(_time - _gkTime) > 1e-4f)
        {
            // another time picked: set in the clip's pose there (worked out by Pose just now)
            _gkTime = _time; var pose = (VMatrix[])_pose.Clone();
            Send(() => GridNpc.GkRepose(mech, pose));
        }
        var view = GridNpc.RigLink.Gk;
        if (view == null || view.Id != mech) { if (now - _gkRealStartAt > 8000) GkRealEnd(); return; }
        if (view.Why != null && view.Version != _gkRealSaid) { _gkRealSaid = view.Version; Say(view.Why); }
        if (view.Over)
        {
            if (now - _gkRealStartAt < 1500) return;   // (one from before, not yet replaced)
            bool failed = view.Why != null;
            _gkRealOn = false; _gkRealReady = false; _gkDrag = false;
            if (failed) { if (_gkRec) GkRecord(); _gkOn = false; _listsSig = ""; }   // (it can't be built: back to FK, with why told)
            return;
        }
        _gkRealReady = view.Ready;
        GkSignsOnto(_mech);   // (a piston found sliding the other way when the copy was made: the editor's the same from now)
        if (!view.Ready || view.Pose == null || view.Pose.Length != n) return;
        for (int i = 0; i < n; i++)
            if ((view.Pose[i].Translation - _pose[i].Translation).LengthSquared() > 0.02f * 0.02f) { _gkMovedAt = now; break; }
        _pose = view.Pose;
        _delta = new VMatrix[n];
        for (int i = 0; i < n; i++) _delta[i] = VMatrix.Invert(_mech.RestM[i]) * _pose[i];
        if (play) GkPlayOverdub(view.Offset.Y);
        GkRecordStep(dt, (angle, root) => GkSim.ReadPose(_mech, _pose, angle, root, _gkLast));
    }

    /// <summary>
    /// While the clip plays, a free part dragged: where it is goes into the key the play head is nearest, held there while
    /// it is dragged (OverOn, OverTick), as a part held in FK or IK; the torso, free, its body channels (up, pitch, roll,
    /// turn; up from where the clip is played). A held part dragged moves where the clip is played (no key changes).
    /// </summary>
    void GkPlayOverdub(float offsetUp)
    {
        var c = Clip;
        if (_gkRec || !_gkDrag || c == null || c.T.Count == 0 || _mech == null || _drag < 0 || _drag >= _mech.Parts.Length) return;
        int near = NearKey(c, _time);
        if (_drag == 0) return;   // (its torso: where the clip is played moves, no key changes)
        if (_drag > 0)
        {
            var p = _mech.Parts[_drag];
            if (_gkHeld == null || _drag >= _gkHeld.Length || _gkHeld[_drag] || !p.Posable || p.Gone || p.Parent < 0) return;
            float v = GkSim.ValueOf(_mech, _drag, _pose[_drag], _pose[p.Parent]);
            if (!float.IsFinite(v)) return;
            v = p.Kind == 0 && GridNpc.RigRound(p.Min, p.Max) ? WrapPi(v) : Math.Clamp(v, p.Min, p.Max);   // (a piston: metres, inside its travel)
            PutHeld(c, near, p.Key, v);
            return;
        }
        if (_gkBodyHeld) return;
        var ang = new float[_mech.Parts.Length]; var root = new float[4];
        GkSim.ReadPose(_mech, _pose, ang, root, _gkLast);
        root[0] -= offsetUp;
        for (int k = 0; k < 4; k++) if (float.IsFinite(root[k])) PutHeld(c, near, GridNpc.RigRoot[k], root[k]);
    }

    /// <summary>Recording: the time goes on, and every tenth of a second what the body does is keyed (each hinge that is
    /// free or in the clip already; the body's own channels once the whole mech is free or they are in the clip).</summary>
    void GkRecordStep(float dt, Action<float[], float[]> read)
    {
        if (!_gkRec) return;
        var c = Clip;
        if (c == null) { _gkRec = false; return; }
        _time += dt;
        if (_time > 60f) { _time = 60f; GkRecord(); Say("Recording stopped at a minute."); return; }
        if (_time + 1e-4f < _gkRecNext) return;
        _gkRecNext = _time + 0.1f;
        if (_time > c.Length) c.Length = _time;
        var angle = new float[_mech.Parts.Length]; var root = new float[4];   // (a regular grid's main grid: the body's channels too)
        read(angle, root);
        int at = KeyHere(c);
        for (int i = 1; i < _mech.Parts.Length; i++)
        {
            var part = _mech.Parts[i];
            if (!part.Posable || part.Gone) continue;
            if (_gkHeld[i] && !c.Ch.ContainsKey(part.Key) && !_blockVel.ContainsKey(i)) continue;   // (a joint turning by its velocity: taken too)
            Channel(c, part.Key)[at] = angle[i];
        }
        if (root != null && !(_gkBodyHeld && !GridNpc.RigRoot.Any(c.Ch.ContainsKey)))
            for (int k = 0; k < 4; k++) Channel(c, GridNpc.RigRoot[k])[at] = root[k];
        Changed();
    }

    void GkGravity(float by)
    {
        _gkG = MathF.Round(Math.Clamp(_gkG + by, 0f, 1f) * 10f) / 10f;
        Say(_gkG <= 0f ? "No gravity: what is let go drifts as it was moving." : $"Gravity: {_gkG:0.0} g.");
    }

    /// <summary>The holds: 0 the picked part's joint, 1 its limb's joints, 2 the whole mech, 3 all free, 4 all held.</summary>
    void GkHold(int what)
    {
        if (_mech == null) return;
        _gkHeld ??= Enumerable.Repeat(true, _mech.Parts.Length).ToArray();
        if (_gkHeld.Length != _mech.Parts.Length) _gkHeld = Enumerable.Repeat(true, _mech.Parts.Length).ToArray();
        bool joint = _selPart > 0 && _selPart < _mech.Parts.Length && _mech.Parts[_selPart].Posable;
        switch (what)
        {
            case 0:
                if (!joint) { Say("Pick a part with a hinge, rotor or piston first (in the list, or on the picture)."); return; }
                _gkHeld[_selPart] = !_gkHeld[_selPart];
                break;
            case 1:
            {
                if (!joint) { Say("Pick a part of the limb first."); return; }
                string limb = _mech.Machine ? null : LimbOf(_mech.Parts[_selPart].Key);
                bool to = !_gkHeld[_selPart];
                // (its limb: the parts named as it is; a part of no limb, or a regular grid's: it and all that hangs from it)
                for (int i = 1; i < _mech.Parts.Length; i++)
                {
                    bool same = !string.IsNullOrEmpty(limb) ? LimbOf(_mech.Parts[i].Key) == limb : i == _selPart || Under(i, _selPart);
                    if (same) _gkHeld[i] = to;
                }
                break;
            }
            case 2:
                _gkBodyHeld = !_gkBodyHeld;
                if (_mech.Machine) Say(_gkBodyHeld ? "Its main grid is held where it is (drag it to move the whole grid)." : "Its main grid is free: the whole grid falls onto the floor, and can be dragged and thrown as a mech's torso can.");
                else Say(_gkBodyHeld ? "The whole mech is held where it is." : "The whole mech is free: it falls. With nothing held, the part you drag leads and the rest follows it on its joints; let go, it is thrown. While a clip plays it stands and plays it, on the physics.");
                break;
            case 3: for (int i = 0; i < _gkHeld.Length; i++) _gkHeld[i] = false; if (!_mech.Machine) _gkBodyHeld = false; break;
            case 4: for (int i = 0; i < _gkHeld.Length; i++) _gkHeld[i] = true; _gkBodyHeld = true; break;
        }
        _listsSig = "";
    }

    void GkReset()
    {
        if (_gkRec) GkRecord();
        _gk = null; _gkDrag = false;
        if (GkReal && _gkRealReady && _mech != null)
        {
            int mech = _gkRealId; var pose = GridNpc.RigFk(_mech, AngleOf, RootNow(), out _, ResOf);
            Send(() => GridNpc.GkRepose(mech, pose, home: true));
        }
        Say("Started over from the clip's pose at this time, in the middle of the stage.");
    }

    /// <summary>Recording on or off: on, what the body does goes into the clip from the time picked on (a key every tenth
    /// of a second; the keys there were after it go).</summary>
    void GkRecord()
    {
        if (_gkRec)
        {
            _gkRec = false;
            _gkTime = _time;
            Say("Recording stopped: its keys are in the clip (Play shows it; Undo takes the whole recording back).");
            return;
        }
        var c = Clip;
        if (c == null) { Say(IsMachine ? "Make a clip first (New clip): the recording goes into it." : "This state is dynamic. Make it custom first (from dynamic, or blank): the recording goes into its clip."); return; }
        if (!GkActive) { Say(GkReal ? "It isn't built on the stage yet: a moment." : "The gravity mode isn't running."); return; }
        // (it records as it always has: the clip stops and the recording runs its own time, new keys from here on. A clip
        // is worked on as it plays by dragging: GkPlayOverdub)
        _playing = false; MarkPlay(); EndDemo();
        // the keys after this time go (the recording takes their place)
        for (int k = c.T.Count - 1; k >= 0; k--)
        {
            if (c.T[k] <= _time + 1e-3f) continue;
            c.T.RemoveAt(k);
            if (c.Loose != null && k < c.Loose.Count) c.Loose.RemoveAt(k);
            foreach (var ch in c.Ch.Values) if (k < ch.Count) ch.RemoveAt(k);
        }
        _gkRec = true; _gkRecNext = _time;
        Say("Recording: drag, drop and throw it; every move goes into the clip from here on. Clip again to stop.");
    }

    /// <summary>Each refresh in GK mode (after the clip's pose is worked out): the body simulated on from where it was,
    /// started (again) from the clip's pose when there is none, the time was moved, or the clip plays; recorded if asked.</summary>
    void GkTick(float dt)
    {
        if (GkReal) { _gk = null; GkRealTick(dt); return; }
        if (!_gkOn || _mech == null || _pose == null || _delta == null || _pose.Length != _mech.Parts.Length) { _gk = null; return; }
        if (_playing || _demo) { _gk = null; _gkDrag = false; if (_gkRec) GkRecord(); return; }
        if (!_gkRec && _gk != null && MathF.Abs(_time - _gkTime) > 1e-4f) _gk = null;   // (another time picked: from its pose)
        if (_gk == null)
        {
            _gk = new GkSim(_mech, _pose, _delta);
            _gk.Began(RootNow());
            _gkTime = _time; _gkDrag = false;
            if (_gk.Bad != null && !_gkBadSaid) { _gkBadSaid = true; ModLog.Write($"rig editor: its gravity mode can't run: {_gk.Bad}"); }
        }
        if (_gk.Bad != null) { Say($"The gravity mode can't run: {_gk.Bad}."); return; }
        if (_gkHeld == null || _gkHeld.Length != _mech.Parts.Length) _gkHeld = Enumerable.Repeat(true, _mech.Parts.Length).ToArray();
        Array.Copy(_gkHeld, _gk.Held, _gkHeld.Length);
        _gk.BodyHeld = _gkBodyHeld; _gk.G = _gkG;
        _gk.Step(Math.Clamp(dt, 0.001f, 0.05f));
        // its picture: the parts as they lie
        _pose = _gk.Pose;
        _delta = new VMatrix[_pose.Length];
        for (int i = 0; i < _pose.Length; i++) _delta[i] = VMatrix.Invert(_mech.RestM[i]) * _pose[i];
        var sim = _gk;
        GkRecordStep(dt, (angle, root) => sim.Read(angle, root));
    }

    /// <summary>GK mode's buttons' words, each refresh.</summary>
    void GkLabels()
    {
        GkBlocksLabels();
        if (_gkRowOn != _gkOn) { _gkRowOn = _gkOn; foreach (var it in _gkRow) it.IsVisible = _gkOn; }
        if (!_gkOn) return;
        static void Name(Border b, string text, IBrush bg) { var t = (TextBlock)b.Child; if (t.Text != text) t.Text = text; if (!ReferenceEquals(b.Background, bg)) b.Background = bg; }
        string g = $"Gravity: {_gkG:0.0} g";
        if (_gkGText.Text != g) _gkGText.Text = g;
        bool joint = _mech != null && _selPart > 0 && _selPart < _mech.Parts.Length && _gkHeld != null && _selPart < _gkHeld.Length;
        Name(_gkPartBtn, joint ? (_gkHeld[_selPart] ? "Part: held" : "Part: free") : "Part: (pick one)", joint && !_gkHeld[_selPart] ? _btnOn : _btn);
        Name(_gkLoopBtn, _gkLoop ? "Loop Throw: on" : "Loop Throw: off", _gkLoop ? _btnOn : _btn);
        string whole = IsMachine ? "Whole grid" : "Whole mech";   // (a regular grid's main grid held or free as a torso)
        Name(_gkBodyBtn, _gkBodyHeld ? $"{whole}: held" : $"{whole}: free", _gkBodyHeld ? _btn : _btnOn);
    }

    /// <summary>GK mode, the left button down on the picture: the part under it is taken hold of (its torso by the square
    /// in its middle). True: taken (or nothing there to take: the view orbits).</summary>
    bool GkDown(Point pt)
    {
        if (!GkActive) return false;
        var (hit, joint, ring, phase) = PickAt(pt);
        Vector3 at;
        // a clip playing: a limb's handle poses its joint into the clip as it plays, as in FK. The clip's pose is what
        // the copy is put in (held parts) or sent to (free ones), so what is held follows the mouse and the rest plays
        // on. Its torso's own handle still moves the whole mech
        if (GkReal && hit > 0 && _playing && Clip != null && !_gkRec && _mech.Parts[hit].Posable && !_mech.Parts[hit].Gone && !GkIsFrozen(hit))
        {
            _selPart = hit; _listsSig = "";
            _drag = hit; _gkDrag = false;
            if (ring) { _dragRing = true; RingGrab(hit, phase); }
            else _dragTwist = _mech.Parts[hit].Kind == 0 && (joint || Lever(hit) < 18);
            return true;
        }
        if (hit < 0)
        {
            // its torso's own handle (GK only): its box's middle
            var mid = Vector3.Transform(_mech.Parts[0].BoxC, _pose[0]);
            if (Depth(mid) < 0.3f) return false;
            var mp = Proj(mid);
            if ((mp.X - pt.X) * (mp.X - pt.X) + (mp.Y - pt.Y) * (mp.Y - pt.Y) > 16 * 16) return false;
            hit = 0; at = mid;
        }
        else if (ring && RingOf(hit, out var g)) at = g.C + (g.U * MathF.Cos(phase) + g.V * MathF.Sin(phase)) * g.R;
        else at = Handle(hit);
        _gkRing = false; _gkRingPart = -1;
        _selPart = hit; _listsSig = "";
        // (a rotor's ring on the real copy: its joint is turned round with the mouse, as the angle bar turns it; the part
        // isn't taken hold of.)
        if (GkReal && ring && hit > 0 && hit < _pose.Length && RingOf(hit, out var rg))
        {
            if (GkIsFrozen(hit)) { Say($"It is frozen: thaw it ({RigHotkeys.Text("gk_freeze")}) to turn it."); return true; }
            _gkRing = true; _gkRingPart = hit; _gkRingLocal = Vector3.Transform(at, VMatrix.Invert(_pose[hit]));
            _gkRingWant = _gkRingCur = _gkRingPhase0 = phase;
            _gkRingVal0 = PoseValue(hit, _pose); _gkRingPer = RingPhasePer(hit, rg); _gkRingSent = float.NaN;
            _gkDrag = true; _drag = hit;
            return true;
        }
        if (GkReal ? !GkCanMove(hit) : !_gk.CanMove(hit))
        {
            Say(GkIsFrozen(hit) ? $"It is frozen: thaw it ({RigHotkeys.Text("gk_freeze")}; its limb {RigHotkeys.Text("gk_freeze_limb")}, everything {RigHotkeys.Text("gk_freeze_all")}) to move it."
              : hit == 0 ? "The whole mech is held (the button below the view frees it)." : "It is held: free the part, its limb or the whole mech (the buttons below the view), then drag it.");
            return true;
        }
        _gkDepth = MathF.Max(0.3f, Depth(at)); _gkPt = pt;
        if (GkReal) { int mech = _gkRealId, part = hit; var grab = at; _gkRealTarget = at; _gkRealTargetDirty = false; Send(() => GridNpc.GkGrab(mech, part, grab)); }
        else _gk.Grab(hit, at);
        _gkDrag = true; _drag = hit;
        return true;
    }

    Point _gkPt;

    /// <summary>Ctrl + the wheel while a part is held in GK: what is held goes further from the view or nearer, along the
    /// line from it.</summary>
    internal bool GkPush(double notches)
    {
        if (!_gkOn || !_gkDrag || notches == 0 || _mech == null) return false;
        float step = MathF.Max(0.25f, _mech.Height * 0.06f) * (float)Math.Clamp(notches, -4, 4);
        _gkDepth = Math.Clamp(_gkDepth + step, 0.3f, 2000f);
        GkDragTo(_gkPt);
        return true;
    }

    void GkDragTo(Point pt)
    {
        if (!_gkDrag) return;
        _gkPt = pt;
        if (GkReal) { _gkRealTarget = Unproj(pt, _gkDepth); _gkRealTargetDirty = true; }
        else if (_gk != null) _gk.Target(Unproj(pt, _gkDepth));
    }

    /// <summary>
    /// R held while a part is held in GK: the mouse turns what is held about the point it is held by, sideways about the
    /// view's up, up and down about its sideways axis (the near side follows the mouse); it stays where it is meanwhile.
    /// The real copy only.
    /// </summary>
    void GkTurnBy(Point from, Point to)
    {
        if (!_gkDrag || !GkReal) return;
        float dx = (float)(to.X - from.X), dy = (float)(to.Y - from.Y);
        if (dx == 0f && dy == 0f) return;
        var turn = _vUp * (-dx * 0.008f) + _vRight * (-dy * 0.008f);   // (the turn as a vector: its axis times its angle, in the editor's frame)
        int mech = _gkRealId; var t = turn;
        Send(() => GridNpc.GkTurn(mech, t));
    }

    /// <summary>The mouse moved with a rotor's ring held (GK): where round the ring it has the point now. Seen from along its
    /// axis, where its line of sight meets the ring's plane; seen edge on, on by as far as the mouse goes along the stretch of
    /// the ring the point is on now (its section), the way that stretch runs on the screen.</summary>
    void GkRingMove(Point from, Point to)
    {
        if (!RingOf(_gkRingPart, out var g)) return;
        _gkRingWant = RingPhaseAt(g, to, _gkRingWant);   // (along the ring as drawn, from where the mouse had it: RigUi.RingPhaseAt)
        _gkRingWant = Math.Clamp(_gkRingWant, _gkRingCur - MathF.PI, _gkRingCur + MathF.PI);   // (never more than half a turn ahead)
        GkRingAim();
    }

    /// <summary>A rotor's ring held (GK), each refresh: the target is the ring's own point a little way round from where the
    /// point held is now, toward where the mouse has it (never more than 40 degrees on: pulled across the ring, a point turns
    /// the shortest way, not the way the mouse went).</summary>
    void GkRingAim()
    {
        if (_gkRingPart <= 0 || _pose == null || _mech == null || _gkRingPart >= _pose.Length || !RingOf(_gkRingPart, out var g)) return;
        // (where the point held is now: the stretch of the ring an edge-on drag goes along)
        var cur = Vector3.Transform(_gkRingLocal, _pose[_gkRingPart]);
        var rel = cur - g.C; var flat = rel - g.A * Vector3.Dot(rel, g.A);
        if (flat.LengthSquared() > 1e-6f) _gkRingCur += WrapPi(PhaseOf(g, flat) - _gkRingCur);
        // the joint's value that puts the point where the mouse has it round the ring, sent as the angle bar's is
        float want = _gkRingVal0 + (_gkRingWant - _gkRingPhase0) / _gkRingPer;
        long now = Environment.TickCount64;
        if (!float.IsFinite(want) || (float.IsFinite(_gkRingSent) && MathF.Abs(want - _gkRingSent) < 0.002f) || now - _gkRingSentAt < 16) return;
        _gkRingSent = want; _gkRingSentAt = now;
        int mech = _gkRealId, part = _gkRingPart; var view = _mech;
        Send(() => GridNpc.GkTurn(mech, view, part, want));
        RotorNote(part, "its ring (GK)", want);
    }

    /// <summary>How far round a rotor's ring the point held goes for each unit of its joint's value (+-1 a radian: which way
    /// the joint turns it), worked out from its part turned a little on its joint as the copy lies.</summary>
    float RingPhasePer(int part, RingAt g)
    {
        try
        {
            var p = _mech.Parts[part];
            var di = VMatrix.Invert(_mech.RestM[part]) * _pose[part];
            const float d = 0.05f;
            var w = VMatrix.Invert(di) * GridNpc.RigJointM(p.Pivot, p.Axis, d * p.Sign) * di;
            var a = Vector3.Transform(_gkRingLocal, _pose[part]) - g.C; var b = Vector3.Transform(_gkRingLocal, _pose[part] * w) - g.C;
            a -= g.A * Vector3.Dot(a, g.A); b -= g.A * Vector3.Dot(b, g.A);
            if (a.LengthSquared() < 1e-8f || b.LengthSquared() < 1e-8f) return 1f;
            float per = WrapPi(PhaseOf(g, b) - PhaseOf(g, a)) / d;
            return MathF.Abs(per) > 0.2f && float.IsFinite(per) ? per : 1f;
        }
        catch { return 1f; }
    }

    void GkUp()
    {
        bool ringTurn = _gkRing;
        _gkRing = false; _gkRingPart = -1;
        if (ringTurn) { _gkDrag = false; return; }   // (a ring turns its joint: nothing was taken hold of)
        if (GkReal) { if (_gkDrag && _gkRealOn) { int mech = _gkRealId; Send(() => GridNpc.GkRelease(mech)); } }
        else if (_gk != null) _gk.Release();
        _gkDrag = false;
    }
}
