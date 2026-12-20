using System;
using System.Collections.Generic;
using System.Linq;
using Keen.VRage.Library.Mathematics;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// Its puppet's last steps, whatever way it went. A big body strides with its puppet's own cycle paced by its own legs: a
/// step as long as its legs, where its puppet takes several small quick ones. The plain cycles (a walk, a run, a sprint
/// straight ahead: RecordGait) are learned only while its puppet goes plainly ahead in its own frame, which a mech in a
/// fight hardly ever does (it circles its target, facing it). With none of them, its legs followed its puppet's steps as
/// they came: a person's pace on legs four times as long.
///
/// So, beside the plain ones, the last cycle of its puppet's left thigh is always kept as it was (ahead, backing away, at
/// an angle: closed into a loop by MakeGait), and played, paced as its own, whenever it has no plain cycle to play. It
/// is never saved or shared: it is only what this puppet did a moment ago. Before even that (the first second of a
/// mech's first walk), a big body takes the mod's own stride.
/// </summary>
public static partial class GridNpc
{
    sealed partial class Body
    {
        public bool AnimAhead; public int AnimSide = -1; public float AnimAlong;   // how its puppet moves in its own frame
        public Gait LooseGait; public bool LooseBackward;                          // its puppet's last cycle; taken as it backed away
        public readonly List<(double t, AnimFrame f)> LooseRec = new();
        public double LooseStart = -1; public float LooseLast; public bool LooseArmed, LooseRecBack, LooseLogged;
    }

    /// <summary>Is its own stride much slower than its puppet's (its legs well over a person's length)?</summary>
    static bool BigStride(Body b) => LegScale(b.Parts, b.Design.Height) > 1.5;

    /// <summary>Each new frame of its puppet's skeleton: its last cycle kept, from one forward swing of its left thigh to
    /// the next, as long as it moves ahead or back (not plainly sideways: that is its sideways step's).</summary>
    static void RecordLoose(Body b, AnimFrame a)
    {
        float swing = LegSwing(a, false);
        bool back = b.AnimAlong < -0.3f;
        if (b.Speed < 0.5 || b.Legless || b.Flying || b.AnimSide >= 0 || (b.LooseStart >= 0 && back != b.LooseRecBack))
        {
            b.LooseRec.Clear(); b.LooseStart = -1; b.LooseArmed = false; b.LooseLast = swing; b.LooseRecBack = back;
            return;
        }
        if (swing < -GaitArmSwing) b.LooseArmed = true;
        bool crossed = b.LooseArmed && b.LooseLast < 0 && swing >= 0;
        b.LooseLast = swing;
        if (crossed)
        {
            b.LooseArmed = false;
            double period = a.T - b.LooseStart;
            if (b.LooseStart >= 0 && b.LooseRec.Count >= 8 && period >= 0.4 && period <= 3.0 && b.LooseRec.Max(r => MathF.Abs(LegSwing(r.f, false))) > 0.1f)
            {
                try
                {
                    b.LooseGait = MakeGait(b.LooseRec, b.LooseStart, a, period, b.Speed);
                    b.LooseBackward = b.LooseRecBack;
                    if (!b.LooseLogged)
                    {
                        b.LooseLogged = true;
                        ModLog.Write($"grid npcs: a '{b.Design.Name}' has its puppet's last steps ({b.LooseRec.Count} frames, {period:0.00} s a cycle at {b.Speed:0.0} m/s{(b.LooseBackward ? ", backing away" : "")}): with no plain walk of its puppet's learned yet, its legs play them at their own pace");
                    }
                }
                catch { }
            }
            b.LooseRec.Clear(); b.LooseStart = a.T; b.LooseRecBack = back;
        }
        if (b.LooseStart >= 0 && b.LooseRec.Count < 400) b.LooseRec.Add((a.T, a));
    }
}
