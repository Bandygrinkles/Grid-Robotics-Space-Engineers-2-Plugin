using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.ObjectBuilders;
using Keen.VRage.Library.Collections.Readers;
using Keen.VRage.Library.Mathematics;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// A design's rig: the player's own animations for a mech or robot, made in the game (the terminal's Robotics tab,
/// Game/RigUi.cs) and played on top of the mod's own, dynamic ones.
///
/// A clip is key poses over time; a pose is one angle per joint, about that joint's own hinge or rotor axis from how the
/// body was built (so a pose is always one its real joints can take), plus the body's own rise, pitch, roll and turn
/// ("root.*"). A clip drives only the parts it has a channel for: the rest stay dynamic (a custom walk for the legs, the
/// arms still aiming). Each state of the body (RigStates: idle, walk, run, ...) may name a clip; with none it is dynamic.
/// Walking states play their clip in step with the body's own stride (one clip = one stride cycle), so its feet keep
/// pace with its speed; the others play in real time. States cross-fade over a quarter of a second; keys are joined by
/// smooth curves (Catmull-Rom).
///
/// Saved beside the design: %APPDATA%\SpaceEngineers2\GridRobotics\npcs\&lt;name&gt;.rig (JSON).
/// The editor (client, UI thread) talks to this (simulation thread) through RigLink: commands in, snapshots out.
/// </summary>
public static partial class GridNpc
{
    // ================= data =================
    /// <summary>A movement kept on one key by itself (the editor's: RigViewKeys.cs): the key it is on (its time), and
    /// how much each channel was changed. The key's own values hold it already; removing it takes it out of them.</summary>
    public sealed class RigSubKey
    {
        public float T; public string Name = "";
        public Dictionary<string, float> D = new();
        public RigSubKey Clone() => new() { T = T, Name = Name, D = new(D ?? new()) };
    }

    public sealed class RigClip
    {
        public float Length = 1.2f; public bool Loop = true;
        // its loop points: looping, it plays from its start to LoopTo, then round from LoopFrom to LoopTo (0 and 0: the
        // whole clip, as ever)
        public float LoopFrom, LoopTo;
        public List<float> T = new();                           // key times (0..Length), ascending
        public Dictionary<string, List<float>> Ch = new();      // per driven part (its RigKeys key, or a RigRoot name): a value per key
        public List<bool> Loose = new();                        // per key (the editor's): it may be dragged along the clip's time (else it stays put); short or empty: none is
        // Constraints off: its joints' angles aren't held to their hinges' limits, and a part's turn off its joint's own
        // axis (RigRes: channels "<key>#rx", "#ry", "#rz", a turn as a vector) plays too
        public bool Free;
        public List<RigSubKey> Subs = new();                    // the editor's: movements kept on single keys, each removable by itself
        public bool Inverted;                                   // its keys turned end to start by Invert Clip (an odd number of times)

        public RigClip Clone() => new()
        {
            Length = Length, Loop = Loop, LoopFrom = LoopFrom, LoopTo = LoopTo, Free = Free, Inverted = Inverted, T = new(T), Ch = Ch.ToDictionary(k => k.Key, k => new List<float>(k.Value)), Loose = new(Loose ?? new()),
            Subs = (Subs ?? new()).Where(x => x != null).Select(x => x.Clone()).ToList(),
        };
    }

    /// <summary>A further clip of a state: it plays in the state's own clip's place while its conditions hold
    /// (GridNpcRigRules.cs).</summary>
    public sealed class RigRule
    {
        public string Clip = "";            // its clip's name (Rig.Clips)
        public float Speed = 1f;            // how fast it plays (1: as it was made)
        public float Damage;                // the body has taken at least this much damage (%; 0: any)
        public float SpeedMin, SpeedMax;    // the body moves at least / at most this fast (m/s; 0: no bound)
        public string Joint = ""; public float JointSpeed;   // a joint (its part's key) turns at least this fast (deg/s; 0: any)
        public RigRule Clone() => (RigRule)MemberwiseClone();
    }

    public sealed class Rig
    {
        public Dictionary<string, RigClip> Clips = new();
        public Dictionary<string, string> States = new();       // state -> clip name (none: dynamic)
        public string Kind = "";                                // a mech's or robot's: what the player designated it ("mech", "robot"; "": as its legs say)
        public Dictionary<string, float> Speeds = new();        // a regular grid's (RigMachines.cs): each joint's speed, as its block's Velocity was set
        // the editor's own: parts grouped to be dragged together (a part's key -> its group, 1..6: dragging one turns the
        // joints above it that are in its group too), and how fast a joint may be dragged (m/s at its handle; none kept:
        // as fast as the mouse goes)
        public Dictionary<string, int> Groups = new();
        public Dictionary<int, string> GroupNames = new();      // a group's own name (the editor's; none: "G<n>")
        public Dictionary<string, float> DragSpeed = new();
        // how its head and its aiming take the player's clips. Its head stays the look's (its pilot's, or at its
        // target) while it looks somewhere, unless HeadCustom: then a head joint its clip drives is the clip's.
        // AimDynamic: its "aim" clip isn't played, every limb aims on its own. Fdk (forward dynamic kinematics,
        // GridNpcFdk.cs): an arm its "aim" clip poses is aimed by its hand, the arm above following it. Hands: the
        // parts (their keys) the player made leading points.
        public bool HeadCustom, AimDynamic, Fdk;
        public List<string> Hands = new();
        // DDK (designated dynamic kinematics: what FDK is called) is switched on a limb at a time: the limbs it is on,
        // each by a part of it (its key). (Fdk, the old switch for the whole body, still counts for every arm.)
        public List<string> Ddk = new();
        // its C.O.M: the part (its key) that stays put while the rig turns its joints, the rest of the body moving round
        // it. "": its body, as always
        public string Com = "";
        // a state's further clips, each under conditions (the first whose conditions hold plays; none: the state's own,
        // States), and how fast a state's own clip plays (1: as made)
        public Dictionary<string, List<RigRule>> Rules = new();
        public Dictionary<string, float> Rates = new();
        // the states that play with the head turned round, and with the pilot's aim turned round (GridNpcFlip.cs: the
        // state menu's Flip head, Flip aim)
        public List<string> FlipHead = new(), FlipAim = new();
        // the states whose clips (and dynamic animation) play turned front to back (GridNpcFlip.cs: Flip Grid)
        public List<string> FlipBody = new();
        // the player's own states (GridNpcCustom.cs: the Custom States tab), in the order they are tried; CustomRev
        // counts the tab's changes (the editor's copy of the rig takes them over when it is behind)
        public List<CustomState> Custom = new();
        public int CustomRev;
        // how its swings follow each other (GridNpcMelee.cs): Swing1, 2, 3 and 4 in turn, or at random
        public bool SwingRandom;

        public Rig Clone() => new()
        {
            Clips = Clips.ToDictionary(k => k.Key, k => k.Value.Clone()), States = new(States), Kind = Kind ?? "", Speeds = new(Speeds ?? new()), Groups = new(Groups ?? new()), DragSpeed = new(DragSpeed ?? new()),
            HeadCustom = HeadCustom, AimDynamic = AimDynamic, Fdk = Fdk, SwingRandom = SwingRandom, Hands = new(Hands ?? new()), Ddk = new(Ddk ?? new()), Com = Com ?? "",
            Rules = (Rules ?? new()).ToDictionary(k => k.Key, k => (k.Value ?? new()).Where(r => r != null).Select(r => r.Clone()).ToList()), Rates = new(Rates ?? new()),
            FlipHead = new(FlipHead ?? new()), FlipAim = new(FlipAim ?? new()), FlipBody = new(FlipBody ?? new()),
            Custom = (Custom ?? new()).Where(c => c != null).Select(c => c.Clone()).ToList(), CustomRev = CustomRev,
        };
    }

    /// <summary>What a body can be doing, each with a clip of its own if the player made one (the swing states play over
    /// it as it swings its Energy Blades: GridNpcMelee.cs).</summary>
    public static readonly string[] RigStates = { "idle", "walk", "run", "back", "strafe_left", "strafe_right", "turn_left", "turn_right", "fly", "hover", "fly_forward", "fly_back", "fly_left", "fly_right", "fly_up", "fly_down", "parked", "aim", "swing1", "swing2", "swing3", "swing4" };
    /// <summary>The body's own channels: up (m), tipped forward, rolled to its right, turned to its left (radians).</summary>
    public static readonly string[] RigRoot = { "root.y", "root.pitch", "root.roll", "root.yaw" };
    /// <summary>A part's turn off its joint's axis (a free clip's): its channels' names after the part's key.</summary>
    public static readonly string[] RigRes = { "#rx", "#ry", "#rz" };
    /// <summary>In the editor's held pose: its clip is a free one (no limits, turns off the joints' axes).</summary>
    public const string RigFreeKey = "#free";

    static readonly ConcurrentDictionary<string, Rig> Rigs = new(StringComparer.OrdinalIgnoreCase);
    static string RigFile(string design) => Path.Combine(Dir, SafeName(design) + ".rig");

    static void LoadRigs()
    {
        try
        {
            if (!Directory.Exists(Dir)) return;
            foreach (var f in Directory.GetFiles(Dir, "*.rig"))
            {
                try
                {
                    var r = JsonSerializer.Deserialize<Rig>(File.ReadAllText(f), Json);
                    if (r != null) { r.Clips ??= new(); r.States ??= new(); r.Speeds ??= new(); r.Kind ??= ""; r.Hands ??= new(); r.Rules ??= new(); r.Rates ??= new(); r.Ddk ??= new(); r.Com ??= ""; r.Custom = (r.Custom ?? new()).Where(c => c != null && !string.IsNullOrWhiteSpace(c.Name)).Select(c => c.Clone()).ToList(); Rigs[Path.GetFileNameWithoutExtension(f)] = r; }
                }
                catch (Exception e) { ModLog.Error($"grid npcs: reading the rig {Path.GetFileName(f)}", e); }
            }
            if (!Rigs.IsEmpty) ModLog.Write($"grid npcs: {Rigs.Count} rig(s) with the player's own animations: {string.Join(", ", Rigs.Select(r => $"{r.Key} ({r.Value.Clips.Count} clip(s))"))}");
        }
        catch (Exception e) { ModLog.Error("grid npcs: reading the rigs", e); }
        LoadMachineRigs();   // (regular grids animated by hand: RigMachines.cs)
        LoadHingeConv();
    }

    /// <summary>Simulation thread: the editor's rig for a design takes the place of the one in use, and is saved.</summary>
    internal static void RigStore(string design, Rig rig)
    {
        if (string.IsNullOrEmpty(design) || rig == null) return;
        Rigs[SafeName(design)] = rig;
        try { Directory.CreateDirectory(Dir); File.WriteAllText(RigFile(design), JsonSerializer.Serialize(rig, Json)); }
        catch (Exception e) { ModLog.Error($"grid npcs: saving '{design}''s rig", e); }
    }

    /// <summary>Simulation thread: the editor's copy of a design's rig stored: its clips and states are the editor's; what the
    /// design was designated (mech or robot: RigDesignate) is the simulation's own, which the editor's copy may have from
    /// before (a designation was lost to the next clip edit so).</summary>
    internal static void RigStoreFromEditor(string design, Rig rig)
    {
        if (rig == null) return;
        var have = RigOf(design);
        rig.Kind = have?.Kind ?? rig.Kind ?? "";
        CustomMerge(rig, have);   // (its custom states are the Custom States tab's: GridNpcCustom.cs)
        RigStore(design, rig);
    }

    /// <summary>
    /// The name a body's animations are kept under: its design's, or, once the player gave it animations of its own,
    /// "&lt;design&gt; [rig N]". The tag goes with the body through a power cycle in its powered-down grid's name.
    /// </summary>
    static string RigNameOf(Body b) => b.RigTag > 0 ? $"{b.Design.Name} [rig {b.RigTag}]" : b.Design.Name;

    static Rig RigOf(Body b) => (b.RigTag > 0 ? RigOf(RigNameOf(b)) : null) ?? RigOf(b.Design.Name);

    /// <summary>"Name [rig 2]": the tag, taken off the name (0: none).</summary>
    static int RigTagOf(ref string name)
    {
        int at = name.LastIndexOf(" [rig ", StringComparison.Ordinal);
        if (at <= 0 || !name.EndsWith("]", StringComparison.Ordinal)) return 0;
        if (!int.TryParse(name.AsSpan(at + 6, name.Length - at - 7), out int tag) || tag <= 0) return 0;
        name = name[..at].TrimEnd();
        return tag;
    }

    /// <summary>The editor: a body gets animations of its own (a copy of its design's to begin with), or goes back to its
    /// design's.</summary>
    internal static void RigOwn(int id, bool own)
    {
        var b = Bodies.FirstOrDefault(x => x.RigId == id && x.Ready && !x.Released);
        if (b == null) return;
        if (!own)
        {
            if (b.RigTag == 0) return;
            ModLog.Write($"grid npcs: a '{b.Design.Name}' plays its design's animations again (its own, [rig {b.RigTag}], are kept for it)");
            b.RigKept = b.RigTag; b.RigTag = 0; RigNows.Remove(b.RestM);
            RigNote($"'{b.Design.Name}' plays its design's animations again.");
            return;
        }
        if (b.RigTag > 0) return;
        // its own from before taken back (test: off and on again made a new copy each time, [rig 7], [rig 8], [rig 9])
        int kept = b.RigKept;
        if (kept > 0 && Rigs.ContainsKey(SafeName($"{b.Design.Name} [rig {kept}]"))
            && !Bodies.Any(x => x != b && x.RigTag == kept && x.Design.Name.Equals(b.Design.Name, StringComparison.OrdinalIgnoreCase)))
        {
            b.RigTag = kept; b.RigKept = 0; RigNows.Remove(b.RestM);
            ModLog.Write($"grid npcs: a '{b.Design.Name}' has its own animations back ('{RigNameOf(b)}', as it left them)");
            RigNote($"This '{b.Design.Name}' has its own animations back, as they were.");
            return;
        }
        int tag = 1;
        while (Rigs.ContainsKey(SafeName($"{b.Design.Name} [rig {tag}]")) || Bodies.Any(x => x != b && x.RigTag == tag && x.Design.Name.Equals(b.Design.Name, StringComparison.OrdinalIgnoreCase))) tag++;
        var copy = RigOf(b.Design.Name)?.Clone() ?? new Rig();
        copy.Kind = "";
        b.RigTag = tag;
        RigStore(RigNameOf(b), copy);
        RigNows.Remove(b.RestM);
        ModLog.Write($"grid npcs: a '{b.Design.Name}' has animations of its own from now ('{RigNameOf(b)}', begun as a copy of its design's)");
        RigNote($"This '{b.Design.Name}' has animations of its own now (begun as a copy). The others keep the design's.");
    }

    static Rig RigOf(string design) => design != null && Rigs.TryGetValue(SafeName(design), out var r) ? r : null;

    // ================= which part is which =================
    /// <summary>May a part be posed: it hangs from another on a joint with an axis.</summary>
    static bool RigPosable(PartRec p) => p.Parent >= 0 && p.Pivot != null && (p.JointAxis ?? p.Axis) != null && Vec(p.JointAxis ?? p.Axis).LengthSquared() > 1e-6f;

    /// <summary>
    /// Each part's name in a rig: its place in the body (PartKeys' way: the roles from the torso down to it), parts that
    /// share one (two wheels' arms on a robot, two legs on a side) numbered by where they hang (left to right, low to
    /// high, front to back), so the same part has the same name however the body's grids are numbered. A robot's legs
    /// keep their names (PartRec.RigRole): a clip plays the same on it designated a mech or a robot.
    /// </summary>
    static string[] RigKeys(IList<PartRec> parts)
    {
        var keys = new string[parts.Count];
        for (int i = 0; i < parts.Count; i++)
        {
            var p = parts[i];
            string own = p.RigRole ?? Role(p);
            keys[i] = p.Parent < 0 || p.Parent >= i ? own : keys[p.Parent] + "/" + own;
        }
        foreach (var dup in keys.Select((k, i) => (k, i)).GroupBy(x => x.k).Where(g => g.Count() > 1).ToList())
        {
            int n = 0;
            foreach (var (_, i) in dup.OrderBy(x => Spot(parts[x.i], 0)).ThenBy(x => Spot(parts[x.i], 1)).ThenBy(x => Spot(parts[x.i], 2)).ThenBy(x => x.i))
                keys[i] += "#" + (++n);
        }
        return keys;
        static float Spot(PartRec p, int axis) => p.Pivot != null ? MathF.Round(p.Pivot[axis] * 10f) : p.RestP != null ? MathF.Round(p.RestP[axis] * 10f) : 0f;
    }

    // ================= playing =================
    /// <summary>A body's rig as it plays now: each part's angle about its joint and how far it takes the dynamic pose's
    /// place (0 not at all .. 1 wholly), the body's own channels, and where its states' cross-fade comes from.</summary>
    sealed class RigNow
    {
        public float[] A, W, FromA, FromW; public string[] Keys;
        public Vector3[] R, FromR;             // each part's turn off its joint's axis (a free clip's; zero: none)
        // the "aim" state's clip: an aiming arm's parts as it has them (weight 1 where it drives one), over whatever state
        // the body is in. The joint that points the gun or tool stays the dynamic aim's (it still points where it aims).
        public float[] AimA, AimW; public Vector3[] AimR; public double AimT; public bool AimFree;
        // how far the joint that points an arm has it on its aim (0: the arm is as the clip has it .. 1: its barrel on
        // the aim): a clip that doesn't loop brings the arm up first (its beginning the arm at rest), a looping one is on it throughout
        public float AimExact = 1f;
        // its head (Rig.HeadCustom): the clips' own, or the look's while it looks somewhere (HeadDynW: 0 no look .. 1, eased)
        public bool HeadCustom; public float HeadDynW;
        // forward dynamic kinematics (GridNpcFdk.cs): each part's further turn about its joint, following its limb's hand
        public float[] FdkA;
        // a swing clip playing over it (GridNpcMelee.cs, RigSwingStep): each part's angle, its weight, its turn off its axis
        public float[] SwingA, SwingW; public Vector3[] SwingR;
        public readonly float[] Root = new float[4], FromRoot = new float[4]; public float RootW, FromRootW;
        public float HeadFlip;                 // its head turned round now (radians: GridNpcFlip.cs)
        public int StrideN = 1; public float StrideLen = -1f;   // a stride state's clip: over how many strides it plays (RigStridesPerClip), for its length then
        public bool All;                       // the editor's pose: every joint, an aiming arm's too
        public Rig Rig;                        // the rig it plays (null: none, the editor's pose alone)
        public int Com;                        // its C.O.M's part (0: its body)
        public string State = "", ClipName = ""; public double T; public float Fade = 1f; public float Mid = 1f;
    }
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Matrix[], RigNow> RigNows = new();
    static int _rigIds;
    static bool _rigErrLogged, _rigPlayLogged;

    sealed partial class Body
    {
        public readonly int RigId = System.Threading.Interlocked.Increment(ref _rigIds);
        public int RigTag;                           // its own animations ("<design> [rig N]"); 0: its design's, shared with every body of it
        public int RigKept;                          // its own it had before it went back to its design's: taken back if it is given its own again
        public float[] RigMin, RigMax, RigGRest, RigGSign;   // each part's range of motion (the editor's angle), from its hinge's own limits (RigLimits)
        public Dictionary<string, float> RigEdit;   // the editor's pose, held (null: none)
        public string RigDemo;                       // the editor plays a state on it, in place (null: none)
        public double RigUiAt = -100;                // when the editor last said so (it lets go when the editor is gone)
        public Matrix[] RigLastPm;                   // its pose as last put on its grids (design space): the editor's live view
        public string RobotKind;                     // no legs: "wheeled", "tracked", "hover" or "tower" (null: a mech, or not looked at yet)
        public bool PilotRun;                        // its pilot runs it (Shift) this moment: its run state, else its walk
        public bool Static;                          // a tower: it neither moves nor turns its base
        public bool RigHold => RigEdit != null || RigDemo != null;
        public bool MakeRegular;                     // the player designated it a regular grid: powered down for good at its next tick (RigDesignate)
        public bool Redesignate;                     // designated a mech or robot: powered down at its next tick, its grid left on, to stand up again as one
        public List<(Vector3 c, Vector3 h)>[] RigBoxes; public HashSet<long> RigRestMeet; public string[] RigClash = Array.Empty<string>(); public double RigClashAt = -100;
        public int RigShape; public long RigShapeSig; public double RigShapeAt = -100;   // its grids' blocks as the editor last saw them (RigShapeCheck)
    }

    /// <summary>The state of a body its rig plays a clip for.</summary>
    static string RigStateOf(Body b)
    {
        if (b.RigDemo != null) return b.RigDemo;
        if (b.ScriptAnim != null && !b.Piloted) return b.ScriptAnim;   // (a script's "play" step: GridNpcScripts.cs)
        if (b.Flying) return "fly";
        if (b.Legless) return "idle";
        if (b.TurnSide >= 0) return b.TurnSide == 0 ? "turn_left" : "turn_right";
        if (b.LegSpeed > 0.3)
        {
            if (b.Side >= 0) return b.Side == 0 ? "strafe_left" : "strafe_right";
            if (b.Backward) return "back";
            // (piloted: W walks it, Shift runs it, whatever its speed)
            if (b.Piloted) return b.PilotRun ? "run" : "walk";
            return GaitBandOf(b, b.LegSpeed) >= 1 ? "run" : "walk";
        }
        return b.Parked ? "parked" : "idle";
    }

    static bool RigStrides(string state) => state is "walk" or "run" or "back" or "strafe_left" or "strafe_right" or "turn_left" or "turn_right";

    /// <summary>
    /// A clip's whole-body channels on the real body: as the clip has them, as the editor shows them. (they were held
    /// to limits and a top speed. What threw the mech about was the clip's own playing: a long clip played whole in one
    /// stride, a rotor's turn read the long way round, a frozen capture. Those are put right where they happen.) Only a
    /// value that isn't a number is taken as none.
    /// </summary>
    static void RigRootSafe(RigNow rn)
    {
        for (int k = 0; k < 4; k++) if (float.IsNaN(rn.Root[k]) || float.IsInfinity(rn.Root[k])) rn.Root[k] = 0f;
    }

    /// <summary>Does a joint go right round (a rotor, a hinge with no limits): its angle is a direction, -pi and pi the same.</summary>
    internal static bool RigRound(float min, float max) => min <= -MathF.PI + 0.01f && max >= MathF.PI - 0.01f;
    static bool RigRound(Body b, int i) => !b.Parts[i].Slides && b.RigMin != null && i < b.RigMin.Length && RigRound(b.RigMin[i], b.RigMax[i]);

    /// <summary>
    /// A stride state's clip: over how many strides it plays. One, as the dynamic one it is taken from (a stride cycle
    /// long); a longer clip (made or recorded in the editor) over as many strides as it lasts at the state's own pace, so
    /// it plays about as fast as it does in the editor (a 12.6 s recording on the run state was played whole in each 0.65
    /// s stride, nineteen times as fast: its limbs were flung about).
    /// </summary>
    static int RigStridesPerClip(Body b, string state, RigClip clip)
    {
        float len = RigLoopSpan(clip, out float lo, out float hi) ? hi - lo : clip.Length;
        double pace = state == "run" ? (b.RunSpd > 0f ? b.RunSpd : 3.0) : (b.WalkSpd > 0f ? b.WalkSpd : 1.4);
        double legs = LegScale(b.Parts, b.Design.Height);
        double step = Math.Min(PersonStep(pace / Math.Sqrt(legs)) * legs, b.Legs?.StepCap ?? double.MaxValue);
        double hz = pace / (2 * Math.Max(0.6, step));   // (stride cycles a second, as Stride moves its phase on)
        return Math.Max(1, (int)Math.Round(len * hz));
    }

    /// <summary>A looping clip's own loop points, if it has any (else its whole length).</summary>
    internal static bool RigLoopSpan(RigClip c, out float lo, out float hi)
    {
        lo = 0f; hi = c.Length;
        if (!c.Loop) return false;
        float a = Math.Clamp(c.LoopFrom, 0f, c.Length), b = c.LoopTo > 0f ? Math.Clamp(c.LoopTo, 0f, c.Length) : c.Length;
        if ((a <= 1e-3f && b >= c.Length - 1e-3f) || b - a < 0.05f) return false;
        lo = a; hi = b; return true;
    }

    /// <summary>A time run on from 0, as its clip plays it: up to its loop's end, then round its loop.</summary>
    internal static float RigLoopT(RigClip c, float t) => !RigLoopSpan(c, out float lo, out float hi) || t <= hi ? t : lo + (t - hi) % (hi - lo);

    /// <summary>A channel's value at a time: its keys joined by a smooth curve (Catmull-Rom; a looping clip's last key
    /// runs on into its first).</summary>
    internal static float RigSample(RigClip c, List<float> v, float t, bool round = false)
    {
        int n = Math.Min(c.T.Count, v.Count);
        if (n == 0) return 0f;
        if (n == 1) return round ? Wrap(v[0]) : v[0];
        float len = MathF.Max(1e-3f, c.Length);
        bool loop = c.Loop;
        if (loop) { t %= len; if (t < 0) t += len; } else t = Math.Clamp(t, 0f, len);
        int i = -1;
        for (int k = 0; k < n; k++) if (c.T[k] <= t) i = k;
        if (!loop) { if (i < 0) return v[0]; if (i >= n - 1) return v[n - 1]; }
        float Time(int k) => loop ? c.T[((k % n) + n) % n] + len * MathF.Floor((float)k / n) : c.T[Math.Clamp(k, 0, n - 1)];
        float Val(int k) => loop ? v[((k % n) + n) % n] : v[Math.Clamp(k, 0, n - 1)];
        float t0 = Time(i), t1 = Time(i + 1);
        float u = t1 - t0 > 1e-5f ? Math.Clamp((t - t0) / (t1 - t0), 0f, 1f) : 0f;
        float p0 = Val(i - 1), p1 = Val(i), p2 = Val(i + 1), p3 = Val(i + 2);
        // (a joint that goes right round: each key the short way from the one before it, so a turn from 179 to -179
        // degrees is 2 degrees, not a whole turn back: a recording's rotors spun a full turn between keys)
        if (round) { p0 = p1 + Wrap(p0 - p1); p2 = p1 + Wrap(p2 - p1); p3 = p2 + Wrap(p3 - p2); }
        float r = 0.5f * (2f * p1 + (p2 - p0) * u + (2f * p0 - 5f * p1 + 4f * p2 - p3) * u * u + (3f * p1 - p0 - 3f * p2 + p3) * u * u * u);
        return round ? Wrap(r) : r;
    }

    /// <summary>Each body tick, before its pose: what its rig (or the editor) makes of it now.</summary>
    static void UpdateRig(Body b, double now, double dt, bool looking = false, bool aiming = true)
    {
        if (b.RigHold && now - b.RigUiAt > 2.0)
        {
            b.RigEdit = null; b.RigDemo = null;   // (the editor closed, or looks at another)
            ModLog.Write($"grid npcs: a '{b.Design.Name}' is let go by the rig editor");
        }
        var rig = RigOf(b);
        bool hover = b.RobotKind == "hover" && !b.Flying && !b.Legless;
        // (no rig of its own: a Mecha Relay's program still runs, GridNpcRelay.cs)
        if (rig == null || b.RigEdit != null) { b.CustomNow = null; b.CustomProg = b.RigEdit == null ? RelayProgOf(b, b.CustomProg) : null; }
        if (rig == null && b.RigEdit == null && !hover) { RigNows.Remove(b.RestM); b.HeadFlipOn = b.AimFlipOn = b.BodyFlipOn = b.FlipPhase = false; b.HeadFlipW = b.BodyFlipW = 0f; return; }
        var rn = RigNows.GetValue(b.RestM, _ => new RigNow());
        rn.Rig = rig;
        int n = b.Parts.Length;
        if (b.RigMin == null || b.RigMin.Length != n) RigLimits(b);
        if (rn.A == null || rn.A.Length != n)
        {
            rn.A = new float[n]; rn.W = new float[n]; rn.FromA = new float[n]; rn.FromW = new float[n];
            rn.R = new Vector3[n]; rn.FromR = new Vector3[n];
            rn.Keys = RigKeys(b.Parts);
            float hip = HipHeight(b.Parts);
            rn.Mid = hip > 0.2f ? hip : MathF.Max(0.3f, b.Design.Height * 0.5f);
        }
        rn.Com = rig != null && !string.IsNullOrEmpty(rig.Com) ? Math.Max(0, Array.IndexOf(rn.Keys, rig.Com)) : 0;
        if (b.RigEdit != null)
        {
            var e = b.RigEdit;
            rn.All = true; rn.State = "edit"; rn.ClipName = ""; rn.Fade = 1f;
            bool freeEdit = e.ContainsKey(RigFreeKey);
            for (int i = 0; i < n; i++)
            {
                bool posable = RigPosable(b.Parts[i]);
                rn.W[i] = posable ? 1f : 0f;
                rn.A[i] = posable && e.TryGetValue(rn.Keys[i], out float a) ? (freeEdit ? a : Math.Clamp(a, b.RigMin[i], b.RigMax[i])) : 0f;
                rn.R[i] = posable && freeEdit ? new Vector3(e.TryGetValue(rn.Keys[i] + RigRes[0], out float rx) ? rx : 0f, e.TryGetValue(rn.Keys[i] + RigRes[1], out float ry) ? ry : 0f, e.TryGetValue(rn.Keys[i] + RigRes[2], out float rz) ? rz : 0f) : Vector3.Zero;
            }
            for (int k = 0; k < 4; k++) rn.Root[k] = e.TryGetValue(RigRoot[k], out float r) ? r : 0f;
            rn.RootW = 1f;
            RigRootSafe(rn);
            return;
        }
        rn.All = false;
        rn.HeadCustom = rig != null && rig.HeadCustom;
        rn.HeadDynW = Math.Clamp(rn.HeadDynW + (looking ? 1f : -1f) * (float)dt * 4f, 0f, 1f);
        {
            float aimRate = 1f;
            var aimClip = rig != null && rig.AimDynamic ? null : RigClipFor(b, rig, "aim", out _, out aimRate);   // (Aim: Dynamic: every limb aims on its own)
            if (aimClip == null) { rn.AimW = null; rn.AimExact = 1f; }
            else
            {
                rn.AimFree = aimClip.Free;
                if (rn.AimW == null || rn.AimW.Length != n) { rn.AimA = new float[n]; rn.AimW = new float[n]; rn.AimR = new Vector3[n]; rn.AimT = 0; }
                // (it plays from its beginning each time an arm takes aim)
                if (aiming) rn.AimT += dt * aimRate; else rn.AimT = 0;
                float through = Math.Clamp((float)rn.AimT / MathF.Max(0.05f, aimClip.Length), 0f, 1f);
                rn.AimExact = aimClip.Loop ? 1f : through * through * (3f - 2f * through);
                for (int i = 0; i < n; i++)
                {
                    if (RigPosable(b.Parts[i]) && aimClip.Ch.TryGetValue(rn.Keys[i], out var ach))
                    {
                        float a = RigSample(aimClip, ach, (float)rn.AimT, RigRound(b, i));
                        rn.AimA[i] = aimClip.Free ? a : Math.Clamp(a, b.RigMin[i], b.RigMax[i]);
                        rn.AimR[i] = RigResAt(aimClip, rn.Keys[i], (float)rn.AimT);
                        rn.AimW[i] = 1f;
                    }
                    else rn.AimW[i] = 0f;
                }
            }
        }
        string state = RigStateOf(b);
        // (flying: its own state by the way it moves, where the player gave that state something; else "fly")
        if (b.Flying && b.RigDemo == null) { string fs = RigFlyState(b, now); if (RigHasState(rig, fs)) state = fs; }
        FlipStep(b, rig, state, aiming, dt, rn);   // (its head, its pilot's aim turned round in this state: GridNpcFlip.cs)
        // a custom state of the player's whose conditions hold plays in the state's place, its jobs with it
        // (GridNpcCustom.cs); the editor playing one on it (Play on mech) plays that one
        var custom = CustomTick(b, rig, state, now);
        // (acting as one of its states: animated as that state, striding or not as it does; in the air its flight states)
        if (custom != null && !string.IsNullOrEmpty(custom.As) && !(custom.As == "fly" && b.Flying)) state = custom.As;
        var shown = custom ?? (b.RigDemo != null ? CustomNamed(rig, b.RigDemo) : null);
        RigClip clip = null; string clipName = ""; float rate = 1f;
        if (shown != null) { clip = CustomClip(rig, shown, out clipName); rate = RigRate(shown.Speed); }
        if (clip == null) clip = RigClipFor(b, rig, state, out clipName, out rate);
        else if (!RigStrides(state)) state = "custom:" + shown.Name;   // (in a striding state it keeps pace with the stride)
        if (state != rn.State || clipName != rn.ClipName)
        {
            Array.Copy(rn.A, rn.FromA, n); Array.Copy(rn.W, rn.FromW, n); Array.Copy(rn.R, rn.FromR, n);
            Array.Copy(rn.Root, rn.FromRoot, 4); rn.FromRootW = rn.RootW;
            rn.Fade = 0f; rn.State = state; rn.ClipName = clipName; rn.T = 0; rn.StrideLen = -1f;
            if (clip != null && !_rigPlayLogged) { _rigPlayLogged = true; ModLog.Write($"grid npcs: a '{b.Design.Name}' plays its own '{clipName}' ({state}): {clip.T.Count} key(s), {clip.Ch.Count} part(s) driven, {clip.Length:0.##} s"); }
        }
        float t = 0f;
        if (clip != null)
        {
            // (acting as a striding state while it stands still, its legs not moving: the clip runs on time instead)
            if (RigStrides(state) && custom != null && !string.IsNullOrEmpty(custom.As) && b.LegSpeed <= 0.3) { rn.T += dt * rate; t = RigLoopT(clip, (float)rn.T); }
            else if (RigStrides(state))
            {
                // (its speed: so many times through for each stride; a clip longer than a stride over as many strides as
                // it lasts: RigStridesPerClip. Its length changed in the editor: counted again)
                if (MathF.Abs(clip.Length - rn.StrideLen) > 1e-3f) { rn.StrideN = RigStridesPerClip(b, state, clip); rn.StrideLen = clip.Length; }
                double cyc = b.PosePhase / (2 * Math.PI) * rate / Math.Max(1, rn.StrideN);   // (turned front to back: played backwards, GridNpcFlip.cs)
                cyc -= Math.Floor(cyc);
                t = RigLoopSpan(clip, out float lo, out float hi) ? lo + (float)cyc * (hi - lo) : (float)(cyc * clip.Length);
            }
            else { rn.T += dt * rate; t = RigLoopT(clip, (float)rn.T); }
        }
        rn.Fade = MathF.Min(1f, rn.Fade + (float)dt / 0.25f);
        float f = rn.Fade * rn.Fade * (3f - 2f * rn.Fade);
        for (int i = 0; i < n; i++)
        {
            float toW = 0f, toA = 0f;
            var toR = Vector3.Zero;
            if (clip != null && RigPosable(b.Parts[i]) && clip.Ch.TryGetValue(rn.Keys[i], out var ch))
            {
                toW = 1f; toA = RigSample(clip, ch, t, RigRound(b, i));
                if (!clip.Free) toA = Math.Clamp(toA, b.RigMin[i], b.RigMax[i]);
                else toR = RigResAt(clip, rn.Keys[i], t);
            }
            float fw = rn.FromW[i];
            rn.W[i] = fw + (toW - fw) * f;
            float turn = toA - rn.FromA[i];
            if (RigRound(b, i)) turn = Wrap(turn);   // (from one state to the next the short way round too)
            rn.A[i] = toW > 0f && fw > 0f ? rn.FromA[i] + turn * f : toW > 0f ? toA : rn.FromA[i];
            rn.R[i] = toW > 0f && fw > 0f ? rn.FromR[i] + (toR - rn.FromR[i]) * f : toW > 0f ? toR : rn.FromR[i];
        }
        {
            bool any = false;
            var to = new float[4];
            if (clip != null)
                for (int k = 0; k < 4; k++)
                    if (clip.Ch.TryGetValue(RigRoot[k], out var ch)) { to[k] = RigSample(clip, ch, t); any = true; }
            // a robot on thrusters alone hovers: it bobs and sways a little where it floats (its own, dynamic; a clip's
            // root channels on top)
            if (hover)
            {
                float size = MathF.Max(1f, b.Design.Height / 2f);
                to[0] += 0.05f * size * MathF.Sin((float)now * 1.7f);
                to[1] += 0.012f * MathF.Sin((float)now * 1.1f + 0.7f);
                to[2] += 0.015f * MathF.Sin((float)now * 0.9f);
                any = true;
            }
            float toW = any ? 1f : 0f;
            if (b.BodyFlipW >= 0.5f) { to[1] = -to[1]; to[2] = -to[2]; }   // (turned front to back: its lean forward is still forward)
            for (int k = 0; k < 4; k++) rn.Root[k] = rn.FromRoot[k] * rn.FromRootW * (1f - f) + to[k] * toW * f;
            rn.RootW = MathF.Max(rn.FromRootW * (1f - f), toW * f) > 0f ? 1f : 0f;
            RigRootSafe(rn);
        }
        RigSwingStep(b, rig, rn, now);   // (a swing clip playing over it: GridNpcMelee.cs)
    }

    /// <summary>PoseM: a part's own turn as its rig has it (the dynamic one, own, where the rig doesn't drive it; between
    /// the two while states cross-fade). aimed: a gun or tool arm's joint that is aiming now (that wins, but not over the
    /// editor's pose).</summary>
    static Matrix RigOwn(RigNow rn, int i, PartRec part, Matrix own, bool aimed, bool aimJoint = false, bool headLooks = false)
    {
        if (rn.A == null || i >= rn.A.Length) return own;
        if (part.Parent < 0) return rn.RootW <= 0f ? own : RigRootM(rn.Mid, rn.Root) * own;
        // an aiming arm's part with the player's "aim" clip on it (not the joint that points it); following its arm's
        // hand, turned a little further about its joint (forward dynamic kinematics: RigFdkStep)
        if (aimed && !aimJoint && !rn.All && RigPosable(part))
        {
            bool clip = rn.AimW != null && i < rn.AimW.Length && rn.AimW[i] > 0f;
            float more = rn.FdkA != null && i < rn.FdkA.Length ? rn.FdkA[i] : 0f;
            if (clip) return part.Slides ? RigSlideM(part, rn.AimA[i]) : RigJointM(Vec(part.Pivot), Vector3.Normalize(Vec(part.JointAxis ?? part.Axis)), rn.AimA[i] + more, rn.AimR[i]);
            if (more != 0f && !part.Slides) return own * RigJointM(Vec(part.Pivot), Vector3.Normalize(Vec(part.JointAxis ?? part.Axis)), more);
        }
        float w = rn.W[i];
        if (w <= 0f || (aimed && !rn.All) || !RigPosable(part)) return own;
        // its head stays the look's while it looks somewhere (its pilot's, or at its target), whatever its clip has for
        // it (Head: Dynamic); the clip's own otherwise
        bool head = !rn.All && part.Limb == "head";
        if (head && !rn.HeadCustom)
        {
            float d = rn.HeadDynW * rn.HeadDynW * (3f - 2f * rn.HeadDynW);
            w *= 1f - d;
            if (w <= 0.001f) return own;
        }
        var custom = part.Slides ? RigSlideM(part, rn.A[i])
                   : RigJointM(Vec(part.Pivot), Vector3.Normalize(Vec(part.JointAxis ?? part.Axis)), rn.A[i], rn.R != null && i < rn.R.Length ? rn.R[i] : Vector3.Zero);
        // (Head: Custom, looking somewhere: this joint's turn is the clip's and takes the place of the look's same turn,
        // which PoseM left out; the look's other turn stays: the neck's turning first, then the tipping up and down)
        if (head && headLooks && rn.HeadCustom && !part.Slides)
            custom = MathF.Abs(Vector3.Normalize(Vec(part.JointAxis ?? part.Axis)).Y) > 0.7f ? own * custom : custom * own;
        return w >= 0.999f ? custom : BlendPose(own, custom, w);
    }

    /// <summary>PoseM, its head looking somewhere with Head: Custom: which of the look's two turns stay (the neck's
    /// turning, the tipping up and down). A head joint its clip drives takes its own away: one about the vertical the
    /// turning, any other the tipping.</summary>
    static void RigHeadTakes(RigNow rn, IList<PartRec> parts, int neck, ref bool yaw, ref bool pitch)
    {
        if (rn.All || !rn.HeadCustom || rn.W == null) return;
        for (int k = neck; k < parts.Count && k < rn.W.Length; k++)
        {
            var p = parts[k];
            if (p.Limb != "head" || rn.W[k] <= 0.5f || !RigPosable(p) || p.Slides) continue;
            int up = k;
            while (up > neck) up = parts[up].Parent;
            if (up != neck) continue;
            if (MathF.Abs(Vector3.Normalize(Vec(p.JointAxis ?? p.Axis)).Y) > 0.7f) yaw = false; else pitch = false;
        }
    }

    /// <summary>
    /// Which way along a sliding joint's axis is out: the game's own way, read off its piston's blocks (SlideOut, in the
    /// grid space of the part it hangs from) when the design has it; else, for one read before, the side of its joint the
    /// part's blocks are on (wrong for a part that reaches back over its base, as a telescoping segment does: GkMakeReady
    /// sets it right from the real copy's pistons).
    /// </summary>
    static float SlideDirOf(PartRec p)
    {
        if (p.SlideDir != 0f) return p.SlideDir;
        float dir = 1f;
        try
        {
            if (p.SlideOut != null && p.ParentRec?.RestP != null && p.ParentRec.RestQ != null)
            {
                var outD = Vector3.TransformNormal(Vec(p.SlideOut), Rest(p.ParentRec));
                var ax = Vector3.Normalize(Vec(p.JointAxis ?? p.Axis));
                p.SlideDir = Vector3.Dot(ax, outD) >= 0f ? 1f : -1f;
                return p.SlideDir;
            }
        }
        catch { }
        try
        {
            var axis = Vector3.Normalize(Vec(p.JointAxis ?? p.Axis)); var piv = Vec(p.Pivot); var m = Rest(p);
            float sum = 0; int n = 0;
            foreach (var v in Points(p)) { sum += Vector3.Dot(Vector3.Transform(v, m) - piv, axis); n++; }
            if (n > 0 && sum < 0) dir = -1f;
        }
        catch { }
        p.SlideDir = dir;
        return dir;
    }

    /// <summary>Each part told the part it hangs from, and its piston's way out worked out again from SlideOut (where the
    /// design has it: never the guess from where its blocks lie).</summary>
    internal static void SlideDirs(IList<PartRec> parts)
    {
        if (parts == null) return;
        for (int i = 0; i < parts.Count; i++)
        {
            var p = parts[i];
            p.ParentRec = p.Parent >= 0 && p.Parent < parts.Count && p.Parent != i ? parts[p.Parent] : null;
            if (p.Slides && p.SlideOut != null && p.ParentRec != null) p.SlideDir = 0f;
        }
        foreach (var p in parts) if (p.Slides && p.SlideOut != null && p.ParentRec != null) SlideDirOf(p);
    }

    /// <summary>
    /// A piston's travel and way out, as the game has them (its block, PistonComponent): its position is how far its top's
    /// pivot lies along its base's pivot's Z axis (CollectCurrentPosition), between LocalDistanceMin and Max. The part (its
    /// grid g) goes along that axis as the piston extends if it is the top's grid, the other way if it is the base's; told in
    /// the grid space of the part it hangs from (parentGrid). Travel: from how it is built now.
    /// </summary>
    static bool SlideOfPiston(MechanicalBlockComponent mech, Entity g, Entity parentGrid, PartRec part)
    {
        var pc = PistonOf(mech);
        if (pc == null) return false;
        var top = pc.IsConnected ? pc.GetConnectedComponent() : null;
        var basePivot = pc.WorldSpacePivotTransform;
        float cur = top != null ? (float)WorldTransform.TransformInv(top.WorldSpacePivotTransform.Position, basePivot).Z : pc.CurrentPosition;
        float plo = pc.LocalDistanceMin, phi = pc.LocalDistanceMax;
        if (!(phi > plo) || !(plo > -1e6f) || !(phi < 1e6f)) { plo = pc.DistanceMin; phi = pc.DistanceMax; }
        if (phi > plo && float.IsFinite(cur)) { part.SlideMin = MathF.Min(0f, plo - cur); part.SlideMax = MathF.Max(0f, phi - cur); }
        if (top == null || g == null || parentGrid == null) return false;   // (its travel kept; its way out not known)
        var outTop = Vector3.Transform(new Vector3(0f, 0f, 1f), basePivot.Orientation);   // (the top's way as it extends: the base pivot's +Z)
        bool isTop = GridOf(top.Entity) == g, isBase = GridOf(pc.Entity) == g;
        if (!isTop && !isBase) return false;
        var outPart = isTop ? outTop : -outTop;
        var local = Vector3.Transform(outPart, Quaternion.Inverse(parentGrid.Data.GetWorldTransform().Orientation));
        if (!(local.LengthSquared() > 1e-6f)) return false;
        part.SlideOut = V(Vector3.Normalize(local));
        return true;
    }

    /// <summary>A sliding joint (a piston) moved out by a length from how it was built (design space).</summary>
    static Matrix RigSlideM(PartRec p, float length) =>
        Matrix.CreateTranslation(Vector3.Normalize(Vec(p.JointAxis ?? p.Axis)) * (length * SlideDirOf(p)));

    /// <summary>A joint turned by an angle about its axis (design space, as built).</summary>
    internal static Matrix RigJointM(Vector3 pivot, Vector3 axis, float angle) =>
        Matrix.CreateTranslation(-pivot) * Matrix.CreateFromAxisAngle(axis, angle) * Matrix.CreateTranslation(pivot);

    /// <summary>... and then turned off its axis too (res: that turn as a vector, its length the angle; a free clip's).</summary>
    internal static Matrix RigJointM(Vector3 pivot, Vector3 axis, float angle, Vector3 res)
    {
        float r = res.Length();
        if (r < 1e-5f) return RigJointM(pivot, axis, angle);
        return Matrix.CreateTranslation(-pivot) * Matrix.CreateFromAxisAngle(axis, angle) * Matrix.CreateFromAxisAngle(res / r, r) * Matrix.CreateTranslation(pivot);
    }

    /// <summary>A turn off a joint's axis (a vector, its length the angle) with a further turn about an axis after it.</summary>
    internal static Vector3 RigResJoin(Vector3 res, Vector3 axis, float angle)
    {
        float r = res.Length();
        var m = r < 1e-5f ? Matrix.CreateFromAxisAngle(axis, angle) : Matrix.CreateFromAxisAngle(res / r, r) * Matrix.CreateFromAxisAngle(axis, angle);
        var q = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(m));
        if (q.W < 0) q = new Quaternion(-q.X, -q.Y, -q.Z, -q.W);
        float sin = MathF.Sqrt(q.X * q.X + q.Y * q.Y + q.Z * q.Z), ang = 2f * MathF.Atan2(sin, q.W);
        return sin > 1e-6f ? new Vector3(q.X, q.Y, q.Z) * (ang / sin) : Vector3.Zero;
    }

    /// <summary>A free clip's turn of a part off its joint's axis at a time (zero: it has none).</summary>
    internal static Vector3 RigResAt(RigClip c, string key, float t)
    {
        if (c == null || !c.Free) return Vector3.Zero;
        return new Vector3(c.Ch.TryGetValue(key + RigRes[0], out var x) ? RigSample(c, x, t) : 0f,
                           c.Ch.TryGetValue(key + RigRes[1], out var y) ? RigSample(c, y, t) : 0f,
                           c.Ch.TryGetValue(key + RigRes[2], out var z) ? RigSample(c, z, t) : 0f);
    }

    /// <summary>The body's own channels (RigRoot: up, pitch, roll, turn) as a move of the whole body, turned about its
    /// middle (its hips' height).</summary>
    internal static Matrix RigRootM(float mid, float[] root)
    {
        var c = new Vector3(0, mid, 0);
        return Matrix.CreateTranslation(-c) * Matrix.CreateRotationZ(-root[2]) * Matrix.CreateRotationX(-root[1]) * Matrix.CreateRotationY(root[3])
               * Matrix.CreateTranslation(c) * Matrix.CreateTranslation(0, root[0], 0);
    }

    /// <summary>The editor's own picture of a pose (as PoseM poses a body the rig drives wholly): every part's place
    /// (design space) from each joint's angle and the body's channels. delta: each part's move from how it was built.</summary>
    internal static Matrix[] RigFk(RigMechView m, Func<int, float> angle, float[] root, out Matrix[] delta, Func<int, Vector3> res = null)
    {
        int n = m.Parts.Length;
        delta = new Matrix[n];
        var pose = new Matrix[n];
        for (int i = 0; i < n; i++)
        {
            var p = m.Parts[i];
            Matrix own = p.Parent < 0 || p.Parent >= i ? RigRootM(m.Mid, root)   // (a regular grid's main grid moved by them too)
                       : !p.Posable ? Matrix.Identity
                       : p.Kind == 1 ? Matrix.CreateTranslation(p.Axis * ((angle(i) - p.Zero) * p.Sign))
                       : res != null ? RigJointM(p.Pivot, p.Axis, (angle(i) - p.Zero) * p.Sign, res(i))
                       : RigJointM(p.Pivot, p.Axis, (angle(i) - p.Zero) * p.Sign);
            delta[i] = p.Parent < 0 || p.Parent >= i ? own : own * delta[p.Parent];
            pose[i] = m.RestM[i] * delta[i];
        }
        // its C.O.M (a part the player made the one that stays put): the whole pose is set back by what the joints between
        // the body and that part turn it, so it keeps its place and the rest moves round it
        int com = m.Com;
        if (com > 0 && com < n && !m.Machine)
        {
            var back = Matrix.Invert(delta[com]) * delta[0];
            for (int i = 0; i < n; i++) { delta[i] *= back; pose[i] = m.RestM[i] * delta[i]; }
        }
        return pose;
    }

    /// <summary>The editor plays a state on a held body: its legs stride in place as if it moved so.</summary>
    static void RigDemoPace(Body b, ref double legSpeed)
    {
        if (b.RigDemo == null) return;
        double walk = b.WalkSpd > 0.3f ? b.WalkSpd : Math.Max(1.2, b.Design.Height * 0.6), run = b.RunSpd > walk ? b.RunSpd : walk * 2;
        b.Backward = false; b.Side = -1; b.TurnSide = -1;
        switch (b.RigDemo)
        {
            case "walk": legSpeed = walk; break;
            case "run": legSpeed = run; break;
            case "back": legSpeed = walk; b.Backward = true; break;
            case "strafe_left": legSpeed = walk; b.Side = 0; break;
            case "strafe_right": legSpeed = walk; b.Side = 1; break;
            case "turn_left": legSpeed = 1.0; b.TurnSide = 0; break;
            case "turn_right": legSpeed = 1.0; b.TurnSide = 1; break;
            default: legSpeed = 0; break;
        }
    }

    // ================= robots: bodies with no legs =================
    /// <summary>
    /// A body with no legs is a robot. What carries it, from its blocks: wheels (a wheel suspension), tracks (the Tank
    /// Track pieces), else thrusters (it hovers), else nothing: a tower, which stays where it stands and never turns its
    /// base (its waist, head, arms, fixed guns and turrets still work). Looked at once it is ready.
    /// </summary>
    static void RobotKindOf(Body b)
    {
        if (b.RobotKind != null || b.Parts.Any(p => p.Limb == "leg")) return;
        bool wheels = false, tracks = false, thrusters = false;
        bool mech = RigOf(b.Design.Name)?.Kind == "mech";   // (designated a mech: it never rolls on wheels or tracks)
        foreach (var g in b.Grids)
        {
            if (!Live(g)) continue;
            try
            {
                var kids = g.TryGet<HierarchyComponent>()?.Children;
                if (kids == null) continue;
                foreach (var blk in kids)
                {
                    if (blk == null) continue;
                    foreach (var c in blk.Components)
                    {
                        string tn = c?.GetType().Name ?? "";
                        if (tn.Contains("WheelCornerModule") || tn.Contains("WheelSuspension")) wheels = true;
                        else if (tn.Contains("Thruster")) thrusters = true;
                    }
                    string def = blk.TryGet<Keen.Game2.Simulation.WorldObjects.CubeBlocks.CubeBlockComponent>()?.Definition?.DebugName ?? "";
                    if (def.Contains("TankTrack", StringComparison.OrdinalIgnoreCase) || def.Contains("TankTread", StringComparison.OrdinalIgnoreCase)) tracks = true;
                }
            }
            catch { }
        }
        if (mech && (wheels || tracks))
        {
            ModLog.Write($"grid npcs: a '{b.Design.Name}' is designated a mech: its {(wheels ? "wheels" : "tracks")} aren't driven (designate it a robot to roll on them)");
            RigNote($"'{b.Design.Name}' is a mech: mechs don't roll on wheels or tracks. Designate it a robot for that.");
            wheels = false; tracks = false;
        }
        b.RobotKind = wheels ? "wheeled" : tracks ? "tracked" : thrusters ? "hover" : "tower";
        b.Static = b.RobotKind == "tower";
        if (b.Static)
        {
            var mv = b.Npc.TryGet<Keen.Game2.Simulation.GameSystems.AI.AIMovementComponent>();
            if (mv != null) { mv.WalkSpeedMultiplier = 0; mv.RunSpeedMultiplier = 0; mv.Stop(); }
        }
        ModLog.Write($"grid npcs: a '{b.Design.Name}' has no legs: a robot, {b.RobotKind switch { "wheeled" => "on wheels (it rolls where its NPC goes)", "tracked" => "on tracks (it rolls where its NPC goes)", "hover" => "on thrusters alone (it hovers where its NPC goes; it flies as a mech does)", _ => "a tower (no wheels, tracks or thrusters): it stays where it stands; its waist, head, arms, guns and turrets still work" }}");
    }

    // ================= the editor's link (RigLink) =================
    /// <summary>A part as the editor shows it.</summary>
    public sealed class RigPartView
    {
        public string Key, Label; public int Parent; public bool Posable;
        public bool Rides;                     // it rides along (a robot's legs too): left out of a new clip
        public bool Gone;                      // its grid is off the body or gone (broken off, ground away): not shown
        public bool Rotor;   // its joint is a rotor: grabbed by a ring round it
        public float Ring = 0.45f;             // ... the ring's radius (m): just outside the block at the joint
        public float Mass = 200f;              // its grid's mass (kg): what the editor's gravity mode (GK) lets fall
        public string Limb = "";               // what its limb is ("head", "arm", "leg"; "": none): the Limb Menu
        public int Depth;                      // its place in its limb (1: the first joint; 0: none)
        public bool Grip;                      // its grid carries a landing gear or magnetic plate: a hand or foot by itself
        public bool Aims, Hand;                // it is part of an arm with a gun or tool; ... and the joint nearest that gun: the arm's hand unless the player made another one
        public Vector3 Pivot, Axis;            // its joint (design space, as built)
        public Vector3 BoxC, BoxH;             // its blocks' bounds (its own grid's space)
        public Vector3 Grab;                   // where it is grabbed to turn its joint (its own grid's space): RigGrab
        public Vector3 Tip;                    // its far end from its joint (its own grid's space): a hand's or foot's own grab point, RigTip
        public float Min = -MathF.PI, Max = MathF.PI;   // how far its value may go
        // a regular grid's joint (RigMachines.cs): its value is its block's own (a hinge's angle, a piston's length: Kind 1),
        // Zero what that was as the grid was read (the pose RestM is), Sign which way it moves the part about (along) Axis
        public int Kind; public float Zero, Sign = 1f, Speed; public string Warn;
    }

    /// <summary>A mech or robot as the editor shows it (immutable once published).</summary>
    public sealed class RigMechView
    {
        public int Id; public string Name = "", Kind = "", State = ""; public bool Live, Flying, Piloted;
        public int Com;                        // the editor's own: its C.O.M's part (0: its body), set by the editor on the view it shows (RigFk)
        public RigPartView[] Parts = Array.Empty<RigPartView>(); public Matrix[] RestM = Array.Empty<Matrix>(), Pose;
        public float Height, Mid; public string[] Clash = Array.Empty<string>();
        public Rig Rig;                        // its rig as the simulation has it (a copy)
        public string RigName = ""; public int Own;   // what its animations are kept under; its own set's number (0: its design's, shared)
        public bool HasAt; public Vector3D AtPos; public Quaternion AtRot = Quaternion.Identity;   // where it stands in the world (its pose's frame): posing it there
        public Matrix ToAt = Matrix.Identity;  // (a regular grid's: from its poses' space to its main grid's own)
        public bool Machine; public float[] Now;   // a regular grid animated by hand; each joint's value now
        public bool HasCentre; public Vector3 CentreAt;   // (the middle of its picture, where it isn't over its feet)
        public int Shape;                      // counts up when its grids' blocks change (something broke off, was ground away or built on): its picture is read again
        public float GravityG = -1f;           // the game's own gravity where it stands (g; -1: not known): the editor's gravity mode begins with it
    }

    public sealed class RigSnapshot
    {
        public (int Id, string Name, string Kind)[] Mechs = Array.Empty<(int, string, string)>();
        public RigMechView Selected; public double T;
        public int CaptureTicket; public RigClip Captured; public string CapturedFor;
        public int PickTicket, PickedId, NoteTicket; public string Note;   // a grid picked for the editor; something to tell the player
        public RigBlockView Block;             // the joint's block whose settings the editor shows (null: none)
        public ProgView[] Progs = Array.Empty<ProgView>();   // the mechs' and robots' programs (GridNpcProgram.cs)
        public ProgView[] MachineProgs = Array.Empty<ProgView>();   // the regular grids' custom states (the Custom States tab only)
    }

    /// <summary>Between the editor (UI thread) and the bodies (simulation thread).</summary>
    public static class RigLink
    {
        public static volatile RigSnapshot Latest = new();
        internal static volatile int SelectedId;          // the mech the editor looks at (0: none; negative: a saved design, by its place)
        internal static double OpenAt = -100;             // when the editor last said it is open (simulation clock)
        internal static volatile string SelectedDesign;   // (a saved design looked at: its name)
        internal static int CaptureTicket; internal static RigClip Captured; internal static string CapturedFor;
        internal static int PickTicket, PickedId, NoteTicket; internal static string Note;
        internal static volatile bool Fast;               // the editor's live window is open: its view thirty times a second
        internal static volatile int BlockId, BlockPart;  // the joint whose block's settings the editor shows (BlockId 0: none)
        internal static volatile RigHolo Holo;            // the picked subject's grids as the game writes them (the editor's hologram: RigStage)
        internal static readonly ConcurrentQueue<int> HoloAsks = new();
        internal static volatile GkView Gk;   // GK mode: the real copy's parts as they lie (GridNpcGk.cs)
        internal static volatile GkBlocksView GkBlocks;   // GK mode: the blocks built on its floor (GridNpcGkBlocks.cs)
    }

    /// <summary>A mech's, robot's or regular grid's grids as the game writes them for a blueprint, one bundle per part (its
    /// grid alone), for the editor's hologram of it (RigStage). Parts null: none can be shown (Why).</summary>
    public sealed class RigHolo
    {
        public int Id, Version, Blocks; public EntityBundle[] Parts; public int[] Counts; public string Why;
    }
    static int _holoVersion;
    static readonly List<(Design D, object Bundle, RigHolo Holo)> HoloCache = new();   // simulation thread: designs' holograms split this world

    /// <summary>Simulation thread: a copy of a saved design's blueprint as read this world, never handed to the client (its
    /// hologram's builders are), that GK's real copy is built from a copy of (GK read a 27,157-block blueprint again, 4.2
    /// s, right after its hologram had read it). The last two designs.</summary>
    static readonly List<(Design D, object Bundle, EntityBundle Spare)> GkSpares = new();

    static EntityBundle GkSpareOf(Design d)
    {
        int k = GkSpares.FindIndex(x => ReferenceEquals(x.D, d) && ReferenceEquals(x.Bundle, d.Bundle));
        return k >= 0 ? GkSpares[k].Spare : null;
    }

    static void GkSpareKeep(Design d, EntityBundle spare)
    {
        GkSpares.RemoveAll(x => ReferenceEquals(x.D, d));
        GkSpares.Add((d, d.Bundle, spare));
        while (GkSpares.Count > 2) GkSpares.RemoveAt(0);
    }

    /// <summary>The most blocks the editor projects, builds for real (GK) or reads from a game blueprint: tuning.ini
    /// rig_max_blocks, 250,000 by default.</summary>
    internal static int RigMaxBlocks => (int)Math.Clamp(Tuning.F("rig_max_blocks", Tuning.F("rig_hologram_max_blocks", 250000f)), 100f, 2000000f);

    /// <summary>A part's place (a matrix in pose space) as a transform.</summary>
    internal static RelativeTransform RigRel(Matrix m) => new(m.Translation, Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(m)));

    /// <summary>
    /// Simulation thread: the grids of a body or machine written out for the editor's hologram, each alone (no connection
    /// followed: the game's own blueprint writer, told of no kind of connection, writes the one grid). Not past
    /// rig_max_blocks blocks (250,000 by default: the game's own blueprint preview draws it).
    /// </summary>
    static void RigHoloMake(Session server, int id)
    {
        void None(string why) { RigLink.Holo = new RigHolo { Id = id, Version = ++_holoVersion, Why = why }; }
        try
        {
            var b = Bodies.FirstOrDefault(x => x.RigId == id && x.Ready && !x.Released);
            var m = b == null ? Machines.FirstOrDefault(x => x.Id == id) : null;
            if (b == null && m == null)
            {
                // a saved design that isn't in the world: its own blueprint, each grid of it apart
                var saved = id < 0 ? Designs.Values.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ElementAtOrDefault(-id - 1) : null;
                if (saved == null) { None(null); return; }
                RigHoloOfDesign(saved, id);
                return;
            }
            var grids = b != null ? b.Grids : m.Grids;
            string name = b != null ? b.Design.Name : m.Name;
            int n = grids.Length, total = 0;
            var counts = new int[n];
            for (int i = 0; i < n; i++)
            {
                if ((b != null && b.Detached[i]) || !Live(grids[i])) continue;
                counts[i] = BlocksOf(grids[i]).Count; total += counts[i];
            }
            int cap = RigMaxBlocks;
            if (total > cap)
            {
                None($"{total} blocks: too many to project (over {cap}; tuning.ini rig_max_blocks): only its joints show.");
                ModLog.Write($"rig editor: '{name}' has {total} blocks: over {cap} (tuning rig_max_blocks), no hologram of it");
                return;
            }
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var alone = new HashSetReader<ConnectionGroupDefinition>(new HashSet<ConnectionGroupDefinition>());
            var parts = new EntityBundle[n]; int written = 0;
            for (int i = 0; i < n; i++)
            {
                if (counts[i] == 0) continue;
                var cg = grids[i].TryGet<CubeGridComponent>();
                if (cg == null) continue;
                var res = GridSerializationExtensions.SerializeGridToBundle(cg, alone, server);
                if (res.HasValue && res.Value.Item1.RootBuilders.Length == 1) { parts[i] = res.Value.Item1; written++; }
            }
            if (written == 0) { None("Its grids couldn't be written for its blueprint: only its joints show."); return; }
            RigLink.Holo = new RigHolo { Id = id, Version = ++_holoVersion, Parts = parts, Counts = counts, Blocks = total };
            ModLog.Write($"rig editor: '{name}''s grids written for its hologram ({written} of {n} grid(s), {total} block(s), {clock.Elapsed.TotalMilliseconds:0} ms)");
        }
        catch (Exception e)
        {
            ModLog.Error("rig editor: writing a grid for its hologram", e);
            None("Its grids couldn't be written for its blueprint (see the log): only its joints show.");
        }
    }

    /// <summary>
    /// A saved design's hologram: its blueprint kept with it (the whole assembly, as the game writes one) read back, and
    /// each grid's own builder put in a bundle of its own, as a live body's grids are written (the game's preview only
    /// reads each block's look from it, nothing of what joins the grids). Which builder is which part isn't kept with the
    /// design: each part takes the grid whose blocks lie where its own do (grids alike in every block are alike to look
    /// at).
    /// </summary>
    static void RigHoloOfDesign(Design d, int id)
    {
        void None(string why) { RigLink.Holo = new RigHolo { Id = id, Version = ++_holoVersion, Why = why }; }
        try
        {
            if (d.Bundle == null) { None("This design has no blueprint kept with it (an older one): only its joints show."); return; }
            // (split once a world: a ship's blueprint of 27,000 blocks took 4.3 s to read and split, and was again each time it
            // was picked; the same design, with the same blueprint, is shown from what was split before)
            int hc = HoloCache.FindIndex(x => ReferenceEquals(x.D, d) && ReferenceEquals(x.Bundle, d.Bundle) && x.Holo.Parts != null && x.Holo.Parts.Length == d.Parts.Count);
            if (hc >= 0)
            {
                var kept = HoloCache[hc].Holo;
                RigLink.Holo = new RigHolo { Id = id, Version = ++_holoVersion, Parts = kept.Parts, Counts = kept.Counts, Blocks = kept.Blocks };
                return;
            }
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var whole = d.Bundle.Read();
            long readMs = clock.ElapsedMilliseconds;
            int roots = whole?.Roots ?? 0, n = d.Parts.Count;
            if (roots == 0) { None("Its blueprint couldn't be read: only its joints show."); return; }
            static (int, int, int) Key(Vector3 v) => ((int)MathF.Round(v.X * 20f), (int)MathF.Round(v.Y * 20f), (int)MathF.Round(v.Z * 20f));
            var places = new HashSet<(int, int, int)>[roots]; var rootCount = new int[roots];
            for (int j = 0; j < roots; j++)
            {
                places[j] = new HashSet<(int, int, int)>();
                var kids = whole.Builders[j].TryGetOB<HierarchyComponent, HierarchyComponentObjectBuilder>()?.Children;
                if (kids == null) continue;
                foreach (var kid in kids)
                {
                    rootCount[j]++;
                    var ct = kid.TryGetOB<ChildTransformComponent, ChildTransformComponentObjectBuilder>();
                    if (ct != null) places[j].Add(Key(ct.Transform.Position));
                }
            }
            // every part against every grid: how many of its blocks aren't where that grid has one, and how far their counts
            // are apart; the best pairs first
            var pairs = new List<(int Cost, int Part, int Root)>();
            for (int i = 0; i < n; i++)
            {
                var p = d.Parts[i];
                int own = p.Blocks.Count + (p.Armor?.Count ?? 0);
                for (int j = 0; j < roots; j++)
                {
                    int miss = 0;
                    foreach (var blk in p.Blocks) if (blk.P == null || !places[j].Contains(Key(Vec(blk.P)))) miss++;
                    pairs.Add((miss * 4 + Math.Abs(rootCount[j] - own), i, j));
                }
            }
            var parts = new EntityBundle[n]; var counts = new int[n]; var taken = new bool[roots];
            int total = 0, matched = 0, loose = 0;
            foreach (var (cost, i, j) in pairs.OrderBy(x => x.Cost).ThenBy(x => x.Part).ThenBy(x => x.Root))
            {
                if (parts[i] != null || taken[j] || rootCount[j] == 0) continue;
                var one = new EntityBundle();
                one.Add(whole.Builders[j], null, isRoot: true);
                parts[i] = one; counts[i] = rootCount[j]; taken[j] = true; total += rootCount[j]; matched++;
                if (cost > 0) loose++;
            }
            int cap = RigMaxBlocks;
            if (total > cap) { None($"{total} blocks: too many to project (over {cap}; tuning.ini rig_max_blocks): only its joints show."); return; }
            if (matched == 0) { None("Its blueprint's grids couldn't be told apart: only its joints show."); return; }
            // (a copy of the blueprint kept for GK's real copy, made before the hologram has the builders: GK on now or later)
            long spareMs = -1;
            if (GkSpareOf(d) == null)
            {
                try { var sc = System.Diagnostics.Stopwatch.StartNew(); GkSpareKeep(d, whole.CloneBundle()); spareMs = sc.ElapsedMilliseconds; }
                catch (Exception e) { ModLog.Error("rig editor: a copy of a design's blueprint for GK", e); }
            }
            RigLink.Holo = new RigHolo { Id = id, Version = ++_holoVersion, Parts = parts, Counts = counts, Blocks = total };
            HoloCache.Add((d, d.Bundle, RigLink.Holo));
            while (HoloCache.Count > 3) HoloCache.RemoveAt(0);   // (the last three designs shown)
            TickWatch.Note($"the design '{d.Name}' split for its hologram ({total} blocks: read {readMs} ms, split {clock.ElapsedMilliseconds - readMs} ms)");
            ModLog.Write($"rig editor: the saved design '{d.Name}''s blueprint split for its hologram ({matched} of {n} part(s) from {roots} grid(s), {total} block(s){(loose > 0 ? $", {loose} matched by their nearest fit" : "")}, {clock.Elapsed.TotalMilliseconds:0} ms: its blueprint read in {readMs} ms; kept for the next time it is picked{(spareMs >= 0 ? $"; a copy kept for GK's real copy, made in {spareMs} ms" : "")})");
        }
        catch (Exception e)
        {
            ModLog.Error("rig editor: a saved design's hologram", e);
            None("Its blueprint couldn't be shown (see the log): only its joints show.");
        }
    }

    static double _rigViewAt = -100;

    /// <summary>Simulation thread, each tick: while the editor is open, what it shows (ten times a second).</summary>
    static void RigPublish(Session server, double now)
    {
        int asked = 0;
        while (RigLink.HoloAsks.TryDequeue(out int holoFor)) asked = holoFor;   // (the last one asked for)
        if (asked != 0) RigHoloMake(server, asked);
        if (now - RigLink.OpenAt > 2.0) return;
        RigStage.NoteFields(server);   // (where the planets are: the stage is put far from them)
        if (now - _rigViewAt < (RigLink.Fast ? 0.03 : 0.1)) return;
        _rigViewAt = now;
        try
        {
            var snap = new RigSnapshot { T = now, CaptureTicket = RigLink.CaptureTicket, Captured = RigLink.Captured, CapturedFor = RigLink.CapturedFor,
                                         PickTicket = RigLink.PickTicket, PickedId = RigLink.PickedId, NoteTicket = RigLink.NoteTicket, Note = RigLink.Note };
            var list = new List<(int, string, string)>();
            foreach (var b in Bodies)
                if (b.Ready && !b.Released && b.Ally) list.Add((b.RigId, b.Design.Name, KindOf(b) + (b.RigTag > 0 ? $"  ·  unique animations [rig {b.RigTag}]" : "") + (Designs.ContainsKey(b.Design.Name) ? "" : "  ·  no blueprint")));
            int k = 0;
            foreach (var d in Designs.Values.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
            {
                k++;
                if (!Bodies.Any(b => b.Ready && !b.Released && b.Ally && b.Design.Name.Equals(d.Name, StringComparison.OrdinalIgnoreCase))) list.Add((-k, d.Name, "saved design"));
            }
            foreach (var mc in Machines) list.Add((mc.Id, mc.Name, "regular grid"));
            snap.Mechs = list.ToArray();
            // (the Grid Programming tab: every mech and robot of the player's, its program and what it is doing)
            snap.Progs = Bodies.Where(b => b.Ready && !b.Released && b.Ally).Select(ProgViewOf).ToArray();
            snap.MachineProgs = Machines.Where(mc => Live(mc.Main)).Select(MachineProgViewOf).ToArray();
            int sel = RigLink.SelectedId;
            var body = sel > 0 ? Bodies.FirstOrDefault(b => b.RigId == sel && b.Ready && !b.Released) : null;
            var machine = sel > 0 && body == null ? Machines.FirstOrDefault(x => x.Id == sel) : null;
            if (machine != null) snap.Selected = ViewOf(machine);
            else if (body != null) snap.Selected = ViewOf(body, now);
            else if (sel < 0)
            {
                var d = Designs.Values.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ElementAtOrDefault(-sel - 1);
                if (d != null) snap.Selected = ViewOf(d, sel);
            }
            if (RigLink.BlockId != 0) snap.Block = BlockView(RigLink.BlockId, RigLink.BlockPart);
            RigLink.Latest = snap;
        }
        catch (Exception e) { if (!_rigErrLogged) { _rigErrLogged = true; ModLog.Error("grid npcs: the rig editor's view", e); } }
    }

    static string KindOf(Body b)
    {
        bool legs = b.Parts.Any(p => p.Limb == "leg");
        string kind = RigOf(b.Design.Name)?.Kind ?? "";
        if (kind == "robot") return legs ? "robot (walking)" : $"robot ({b.RobotKind ?? "?"})";
        if (kind == "mech") return "mech";
        return legs ? "mech" : $"robot ({b.RobotKind ?? "?"})";
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, RigPartView[]> RigPartViews = new();

    /// <summary>A body's or a design's parts as the editor shows them (worked out once: its blocks' bounds take a while).</summary>
    static RigPartView[] PartViews(object owner, IList<PartRec> parts)
    {
        if (RigPartViews.TryGetValue(owner, out var have) && have.Length == parts.Count) return have;
        var made = PartViews(parts);
        RigPartViews.AddOrUpdate(owner, made);
        return made;
    }

    /// <summary>
    /// Where a part is grabbed to turn its joint (its own grid's space): the middle of its blocks, unless that lies on, or
    /// nearly on, its joint's axis, where pulling it turns nothing (a head on its neck's rotor, a turntable): then the
    /// middle of the face of its blocks' box that lies furthest out from the axis, its front for choice. pivot and axis:
    /// its joint's, in the poses' space as built (rest: the part's place there).
    /// </summary>
    internal static Vector3 RigGrab(Vector3 pivot, Vector3 axis, Matrix rest, Vector3 boxC, Vector3 boxH)
    {
        var inv = Matrix.Invert(rest);
        var pv = Vector3.Transform(pivot, inv); var ax = Vector3.TransformNormal(axis, inv);
        if (ax.LengthSquared() < 1e-6f) return boxC;
        ax = Vector3.Normalize(ax);
        float Off(Vector3 pt) { var d = pt - pv; d -= ax * Vector3.Dot(d, ax); return d.Length(); }
        float size = MathF.Max(boxH.X, MathF.Max(boxH.Y, boxH.Z));
        if (Off(boxC) >= MathF.Max(0.2f, 0.4f * size)) return boxC;
        var front = Vector3.TransformNormal(Vector3.Forward, inv);   // (the body's front, as this part lies)
        Vector3 best = boxC; float bestScore = Off(boxC);
        for (int f = 0; f < 6; f++)
        {
            var n = f switch { 0 => Vector3.UnitX, 1 => -Vector3.UnitX, 2 => Vector3.UnitY, 3 => -Vector3.UnitY, 4 => Vector3.UnitZ, _ => -Vector3.UnitZ };
            var face = boxC + new Vector3(n.X * boxH.X, n.Y * boxH.Y, n.Z * boxH.Z);
            float score = Off(face) + 0.25f * size * Vector3.Dot(n, front);
            if (score > bestScore + 1e-3f) { bestScore = score; best = face; }
        }
        return best;
    }

    /// <summary>
    /// A part's far end from its joint (its own grid's space): where its blocks' box ends, out along the line from its
    /// joint through their middle (a hand's fingers, a foot's toe). The editor puts a hand's or foot's own grab point
    /// there. A part whose middle is on its joint: the middle of the face of its box furthest below it (a foot's sole).
    /// </summary>
    internal static Vector3 RigTip(Vector3 pivot, Matrix rest, Vector3 boxC, Vector3 boxH)
    {
        var inv = Matrix.Invert(rest);
        var d = boxC - Vector3.Transform(pivot, inv);
        if (d.LengthSquared() < 0.01f) d = Vector3.TransformNormal(Vector3.Down, inv);
        if (d.LengthSquared() < 1e-8f) return boxC;
        d = Vector3.Normalize(d);
        float t = float.MaxValue;
        if (MathF.Abs(d.X) > 1e-4f) t = MathF.Min(t, boxH.X / MathF.Abs(d.X));
        if (MathF.Abs(d.Y) > 1e-4f) t = MathF.Min(t, boxH.Y / MathF.Abs(d.Y));
        if (MathF.Abs(d.Z) > 1e-4f) t = MathF.Min(t, boxH.Z / MathF.Abs(d.Z));
        return t < float.MaxValue ? boxC + d * t : boxC;
    }

    static RigPartView[] PartViews(IList<PartRec> parts)
    {
        SlideDirs(parts);   // (its pistons' way out from SlideOut, where it is known)
        var keys = RigKeys(parts);
        var views = new RigPartView[parts.Count];
        for (int i = 0; i < parts.Count; i++)
        {
            var p = parts[i];
            var (c, h) = BoundOf(PartBoxes(p));
            // (a robot's leg keeps its name, as in its clips: "left leg 1 (rides along)")
            string role = Role(p), named = p.RigRole ?? role;
            var v = new RigPartView
            {
                Key = keys[i], Parent = p.Parent, Posable = RigPosable(p), Rides = role.StartsWith("rides along", StringComparison.Ordinal), Limb = p.Limb ?? "", Depth = p.Depth,
                Label = $"{(named == role ? role : $"{named} (rides along)")}{(p.Fixed ? " (docked)" : "")}{(string.IsNullOrWhiteSpace(p.Grid) ? "" : $"  ·  {p.Grid}")}",
                Pivot = p.Pivot != null ? Vec(p.Pivot) : Vector3.Zero,
                Axis = RigPosable(p) ? Vector3.Normalize(Vec(p.JointAxis ?? p.Axis)) : Vector3.UnitX,
                BoxC = c, BoxH = h,
            };
            // (a hinge or rotor: as far as its block turns, its limits kept with the design: JointRange; not known, right round)
            if (v.Posable && !p.Slides && p.Parent >= 0 && p.Parent < parts.Count && JointRange(p, parts[p.Parent], out float jmin, out float jmax)) { v.Min = jmin; v.Max = jmax; }
            if (v.Posable && p.Slides) { v.Kind = 1; v.Sign = SlideDirOf(p); v.Zero = 0f; v.Min = p.SlideMin ?? -2f; v.Max = p.SlideMax ?? 2f; }   // (a piston: metres from as built, its own travel when it was read with its block; a live one's own limits: PartViewsOf)
            v.Grab = v.Posable ? RigGrab(v.Pivot, v.Axis, Rest(p), c, h) : c;
            v.Tip = v.Posable ? RigTip(v.Pivot, Rest(p), c, h) : c;
            // (a saved design's joints' blocks aren't known: one whose part sits on its axis turns as a rotor does)
            v.Rotor = v.Posable && v.Kind == 0 && (v.Grab - c).LengthSquared() > 1e-6f;
            if (v.Posable && p.Parent >= 0 && p.Parent < parts.Count) v.Ring = RigRing(p, parts[p.Parent], v.Pivot, v.Axis);
            v.Mass = MathF.Max(50f, (p.Blocks.Count + (p.Armor?.Count ?? 0)) * 150f);   // (a saved design's: by its blocks; a live one's grid has its own, PartViewsOf)
            views[i] = v;
        }
        return views;
    }

    /// <summary>
    /// A hinge's or rotor's range in the editor's angle (from how the part stands in the design), from its block's own limits
    /// as kept with the design (JointLo, JointHi: the game's angle), worked out as a live body's are (RigLimits): its block's
    /// angle as the design stands, and which way the editor's angle runs against it (HingeConv, learned from the game). How
    /// it stands is always inside. False: not known (a design read before its limits were kept; the way hinges' angles run
    /// not learned yet), or it turns right round.
    /// </summary>
    static bool JointRange(PartRec p, PartRec parent, out float min, out float max)
    {
        min = -MathF.PI; max = MathF.PI;
        try
        {
            if (p.JointLo == null || p.JointHi == null || p.JointOnParent == null || p.JointPivotP is not { Length: 16 } || p.JointPivotO is not { Length: 16 }) return false;
            var axis = p.JointAxis ?? p.Axis;
            if (axis == null || p.RestP == null || p.RestQ == null || parent.RestP == null || parent.RestQ == null) return false;
            var (s, off) = HingeConv[p.JointOnParent.Value ? 0 : 1];
            if (s == 0f) return false;
            var pp = M16(p.JointPivotP); var po = M16(p.JointPivotO); var restPar = Rest(parent); var restOwn = Rest(p);
            var about = Vector3.TransformNormal(Vector3.Forward, pp * restPar);
            float k = Vector3.Dot(Vec(axis), about) >= 0 ? 1f : -1f;
            float rest = Wrap(s * (JointAngle(pp, po, restPar, restOwn) - off)), sign = s * k;
            float a = (p.JointLo.Value - rest) * sign, c = (p.JointHi.Value - rest) * sign;
            float lo = MathF.Max(-MathF.PI, MathF.Min(MathF.Min(a, c), 0f)), hi = MathF.Min(MathF.PI, MathF.Max(MathF.Max(a, c), 0f));
            if (!float.IsFinite(lo) || !float.IsFinite(hi) || hi < lo) return false;
            min = lo; max = hi;
            return true;
        }
        catch { min = -MathF.PI; max = MathF.PI; return false; }
    }

    /// <summary>A matrix as 16 numbers, row by row, and back (a joint's pivots kept with a design).</summary>
    static float[] M16(Matrix m) => new[] { m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24, m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44 };
    static Matrix M16(float[] a)
    {
        var m = Matrix.Identity;
        m.M11 = a[0]; m.M12 = a[1]; m.M13 = a[2]; m.M14 = a[3]; m.M21 = a[4]; m.M22 = a[5]; m.M23 = a[6]; m.M24 = a[7];
        m.M31 = a[8]; m.M32 = a[9]; m.M33 = a[10]; m.M34 = a[11]; m.M41 = a[12]; m.M42 = a[13]; m.M43 = a[14]; m.M44 = a[15];
        return m;
    }

    static bool IsRotor(HingeComponent h)
    {
        _hingeDef ??= HarmonyLib.AccessTools.Field(typeof(HingeComponent), "_definition");
        return (_hingeDef?.GetValue(h) as HingeDefinition)?.IsRotor ?? false;
    }

    /// <summary>How wide the ring round a rotor's joint is drawn (m): just outside the block at the joint (the block of the
    /// part, or of the one it hangs from, nearest its pivot), across its axis.</summary>
    static float RigRing(PartRec p, PartRec parent, Vector3 pivot, Vector3 axis)
    {
        var half = new Vector3(CubeGridCoords.HALF_CELL_SIZE);
        float best = float.MaxValue, r = 0.35f;
        foreach (var part in new[] { p, parent })
        {
            if (part?.Blocks == null) continue;
            var inv = Matrix.Invert(Rest(part));
            var pv = Vector3.Transform(pivot, inv); var ax = Vector3.TransformNormal(axis, inv);
            foreach (var b in part.Blocks)
            {
                if (b.Min == null || b.Max == null) continue;
                Vector3 lo = CubeGridCoords.GridToLocal(new Vector3I(b.Min[0], b.Min[1], b.Min[2])) - half, hi = CubeGridCoords.GridToLocal(new Vector3I(b.Max[0], b.Max[1], b.Max[2])) + half;
                Vector3 c = (lo + hi) * 0.5f, h = (hi - lo) * 0.5f, d = pv - c;
                float dist = new Vector3(MathF.Max(0, MathF.Abs(d.X) - h.X), MathF.Max(0, MathF.Abs(d.Y) - h.Y), MathF.Max(0, MathF.Abs(d.Z) - h.Z)).LengthSquared();
                if (dist >= best) continue;
                best = dist;
                float along = MathF.Abs(ax.X) * h.X + MathF.Abs(ax.Y) * h.Y + MathF.Abs(ax.Z) * h.Z;
                r = MathF.Sqrt(MathF.Max(0f, h.LengthSquared() - along * along));
            }
        }
        return Math.Clamp(r + 0.06f, 0.3f, 8f);
    }

    /// <summary>A body's parts as the editor shows them, each with its range of motion (its hinge's own limits); a part off
    /// the body or gone is marked so; a rotor's joint is known as one.</summary>
    static RigPartView[] PartViewsOf(Body b)
    {
        if (b.RigMin != null && b.RigMin.Length == b.Parts.Length && RigPartViews.TryGetValue(b, out var have) && have.Length == b.Parts.Length) return have;
        var made = PartViews(b.Parts);
        RigLimits(b);
        for (int i = 0; i < made.Length; i++)
        {
            made[i].Min = b.RigMin[i]; made[i].Max = b.RigMax[i];
            var p = b.Parts[i];
            bool gone = false;
            try { gone = i > 0 && (b.Detached[i] || !Live(b.Grids[i]) || p.Blocks.Count + (p.Armor?.Count ?? 0) == 0 || (p.Parent > 0 && p.Parent < i && made[p.Parent].Gone)); } catch { gone = true; }
            made[i].Gone = gone;
            try { var hg = !gone && b.Joints != null && i < b.Joints.Length ? HingeOf(b.Joints[i]) : null; if (hg != null) made[i].Rotor = made[i].Posable && IsRotor(hg); } catch { }
            try { float kg = gone ? 0f : MassOf(b.Grids[i]); if (kg > 1f && kg < 1e9f) made[i].Mass = kg; } catch { }
        }
        try
        {
            foreach (var g in b.HandGears) if (g.Part > 0 && g.Part < made.Length) made[g.Part].Grip = true;
            foreach (var g in b.FootGears) if (g.Part > 0 && g.Part < made.Length) made[g.Part].Grip = true;
        }
        catch { }
        // its arms with a gun or tool, and each one's hand as it is with none designated (the Limb Menu)
        try
        {
            foreach (var arm in b.GunArms.Concat(b.ToolArms))
            {
                if (arm.Shoulder >= 0 && arm.Shoulder < made.Length) made[arm.Shoulder].Aims = true;
                foreach (int k in arm.Chain) if (k >= 0 && k < made.Length) made[k].Aims = true;
                for (int k = arm.BarrelPart, guard = 0; k > 0 && k < made.Length && guard < 64; k = b.Parts[k].Parent, guard++)
                {
                    if (made[k].Posable && made[k].Kind == 0 && !made[k].Gone) { made[k].Hand = true; break; }
                    if (k == arm.Shoulder) break;
                }
            }
        }
        catch { }
        RigPartViews.AddOrUpdate(b, made);
        return made;
    }

    /// <summary>
    /// Simulation thread, twice a second for the body the editor shows: have its grids' blocks changed (one shot or ground
    /// away, a part broken off, something built on it)? Then its parts' blocks are read again from its grids as they are,
    /// and the editor's view of it is made anew (its parts' boxes and handles, its picture).
    /// </summary>
    static void RigShapeCheck(Body b, double now)
    {
        if (now - b.RigShapeAt < 0.5) return;
        b.RigShapeAt = now;
        int n = b.Grids.Length;
        var counts = new int[n];
        long sig = 1469598103934665603L;
        for (int i = 0; i < n; i++)
        {
            int c = -1;
            try { if (!b.Detached[i] && Live(b.Grids[i])) c = BlocksOf(b.Grids[i]).Count; } catch { c = -1; }
            counts[i] = c;
            sig = (sig ^ (c + 2)) * 1099511628211L;
        }
        if (sig == b.RigShapeSig) return;
        bool first = b.RigShapeSig == 0;
        b.RigShapeSig = sig;
        int changed = 0, gone = 0;
        for (int i = 0; i < n && i < b.Parts.Length; i++)
        {
            if (counts[i] < 0) { if (i > 0) gone++; continue; }
            try
            {
                var blocks = new List<BlockRec>(); var armor = new List<ArmorRec>();
                ReadBlocks(b.Grids[i], blocks, armor);
                var p = b.Parts[i];
                if (first && blocks.Count == p.Blocks.Count && armor.Count == (p.Armor?.Count ?? 0)) continue;   // (as it was read)
                p.Blocks = blocks; p.Armor = armor; changed++;
            }
            catch (Exception e) { if (!_rigErrLogged) { _rigErrLogged = true; ModLog.Error("rig editor: reading a body's blocks again", e); } }
        }
        if (first && changed == 0 && gone == 0) return;
        b.RigShape++; b.RigBoxes = null; RigPartViews.Remove(b);
        ModLog.Write($"rig editor: '{b.Design.Name}''s grids changed ({changed} part(s) with blocks lost or added{(gone > 0 ? $", {gone} off it or gone" : "")}): its parts and its picture are read again");
    }

    // ================= hinges' own angles and limits =================
    // A hinge's or rotor's limits are in its own angle (the game's). The poses here turn a part about its joint's axis from
    // how the body stands. Between the two: the angle JointAngle reads off two parts' places (the child half's top against
    // the parent half's, about the parent half's axis), and how the game's angle runs against that: the same way or the
    // other, from 0 or from half a turn, which may differ with the side the hinge block is on. Not assumed: learned from
    // every joint read with its block's angle known (a body captured, a regular grid taken), kept in npcs\hinge_conv.txt.
    static readonly int[,] ConvVotes = new int[2, 4];
    static readonly (float Sign, float Off)[] HingeConv = { (0f, 0f), (0f, 0f) };   // [the hinge block on the parent part, on the child part]; Sign 0: not known yet
    static int _convStamp;

    static void LoadHingeConv()
    {
        try
        {
            string f = Path.Combine(Dir, "hinge_conv.txt");
            if (!File.Exists(f)) return;
            var v = File.ReadAllText(f).Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(x => float.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            if (v.Length >= 4) { HingeConv[0] = (MathF.Sign(v[0]), v[1]); HingeConv[1] = (MathF.Sign(v[2]), v[3]); }
        }
        catch { }
    }

    static void LearnHingeConv(Design d)
    {
        bool voted = false;
        for (int i = 1; i < d.Parts.Count; i++)
        {
            var p = d.Parts[i];
            if (p.Parent < 0 || p.Parent >= i || p.HingeAngle == null || p.HingeOnParent == null || !p.PivotParent.HasValue || !p.PivotOwn.HasValue) continue;
            float ja = JointAngle(p.PivotParent.Value, p.PivotOwn.Value, Rest(d.Parts[p.Parent]), Rest(p)), g = p.HingeAngle.Value;
            int best = -1; float bestErr = float.MaxValue, second = float.MaxValue;
            for (int h = 0; h < 4; h++)
            {
                float err = MathF.Abs(Wrap((h < 2 ? 1f : -1f) * (ja - ((h & 1) == 0 ? 0f : MathF.PI)) - g));
                if (err < bestErr) { second = bestErr; bestErr = err; best = h; } else if (err < second) second = err;
            }
            if (best < 0 || bestErr > 0.06f || second < 0.2f) continue;   // (it fits none, or two alike: a joint at 0 or half a turn says nothing of the way round)
            ConvVotes[p.HingeOnParent.Value ? 0 : 1, best]++; voted = true;
        }
        if (!voted) return;
        bool changed = false;
        for (int c = 0; c < 2; c++)
        {
            int top = 0, next = 0, at = -1;
            for (int h = 0; h < 4; h++) { int v = ConvVotes[c, h]; if (v > top) { next = top; top = v; at = h; } else if (v > next) next = v; }
            if (at < 0 || top < 2 || top < next * 3) continue;
            var conv = (at < 2 ? 1f : -1f, (at & 1) == 0 ? 0f : MathF.PI);
            if (HingeConv[c] == conv) continue;
            HingeConv[c] = conv; changed = true;
            ModLog.Write($"grid npcs: a hinge's own angle runs {(conv.Item1 > 0 ? "the same way as" : "the other way from")} its parts' turn, from {(conv.Item2 == 0f ? "0" : "half a turn")}, with its block on the {(c == 0 ? "part it hangs from" : "part that hangs")} ({top} joint(s) say so, {next} otherwise): hinges' limits are read so");
        }
        if (!changed) return;
        _convStamp++;
        foreach (var b in Bodies) b.RigMin = null;
        foreach (var dz in Designs.Values) RigPartViews.Remove(dz);   // (a design's joints' ranges worked out again with it: JointRange)
        try { Directory.CreateDirectory(Dir); File.WriteAllText(Path.Combine(Dir, "hinge_conv.txt"), FormattableString.Invariant($"{HingeConv[0].Sign} {HingeConv[0].Off} {HingeConv[1].Sign} {HingeConv[1].Off}")); } catch { }
    }

    /// <summary>
    /// Each part's range of motion in the editor's angle (from how it stands), from its hinge's or rotor's own limits:
    /// its block's angle as it stands (RigGRest) and which way the editor's angle runs against it (RigGSign: 0 not
    /// known), and the limits between. How it stands is always inside (a body stood past a limit still stands). No
    /// limits, no hinge, or the way hinges' angles run not learned yet: a turn each way.
    /// </summary>
    static void RigLimits(Body b)
    {
        int n = b.Parts.Length;
        var min = new float[n]; var max = new float[n]; var rest = new float[n]; var sign = new float[n];
        for (int i = 0; i < n; i++)
        {
            min[i] = -MathF.PI; max[i] = MathF.PI;
            try
            {
                var p = b.Parts[i];
                if (p.Slides)
                {
                    // a piston: from how far out it is now (as built: 0) to its own ends; another sliding block: 2 m each way
                    min[i] = -2f; max[i] = 2f;
                    var pc = b.Joints != null && i < b.Joints.Length ? PistonOf(b.Joints[i]) : null;
                    if (pc != null && LiveChain(pc.Entity))
                    {
                        float plo = pc.LocalDistanceMin, phi = pc.LocalDistanceMax;
                        if (!(phi > plo) || !(plo > -1e6f) || !(phi < 1e6f)) { plo = pc.DistanceMin; phi = pc.DistanceMax; }
                        float cur = pc.CurrentPosition;
                        if (phi > plo) { min[i] = MathF.Min(0f, plo - cur); max[i] = MathF.Max(0f, phi - cur); }
                    }
                    continue;
                }
                if (p.Parent < 0 || b.Joints == null || i >= b.Joints.Length || p.HingeOnParent == null || !p.PivotParent.HasValue || !p.PivotOwn.HasValue) continue;
                var h = HingeOf(b.Joints[i]);
                var axis = p.JointAxis ?? p.Axis;
                if (h == null || axis == null || !LiveChain(h.Entity)) continue;
                var (s, off) = HingeConv[p.HingeOnParent.Value ? 0 : 1];
                if (s == 0f) continue;
                var about = Vector3.TransformNormal(Vector3.Forward, p.PivotParent.Value * b.RestM[p.Parent]);
                float k = Vector3.Dot(Vec(axis), about) >= 0 ? 1f : -1f;
                rest[i] = Wrap(s * (JointAngle(p.PivotParent.Value, p.PivotOwn.Value, b.RestM[p.Parent], b.RestM[i]) - off));
                sign[i] = s * k;
                float lo = h.LocalMinLimit, hi = h.LocalMaxLimit;
                if (!(lo > -1e6f)) lo = h.MinLimit;
                if (!(hi < 1e6f)) hi = h.MaxLimit;
                if (!(lo > -1e6f) || !(hi < 1e6f)) continue;   // (it turns right round)
                float a = (lo - rest[i]) * sign[i], c = (hi - rest[i]) * sign[i];
                min[i] = MathF.Max(-MathF.PI, MathF.Min(MathF.Min(a, c), 0f));
                max[i] = MathF.Min(MathF.PI, MathF.Max(MathF.Max(a, c), 0f));
            }
            catch { min[i] = -MathF.PI; max[i] = MathF.PI; }
            if (!float.IsFinite(min[i]) || !float.IsFinite(max[i]) || max[i] < min[i]) { min[i] = -MathF.PI; max[i] = MathF.PI; }   // (a range that isn't one: all the way round)
        }
        b.RigGRest = rest; b.RigGSign = sign; b.RigMax = max; b.RigMin = min;
    }

    // ================= a joint's block: its settings, shown and set from the editor =================
    /// <summary>A setting of a hinge, rotor or piston as the editor shows it (a slider, or a switch), in the units shown.</summary>
    public sealed class RigSetting
    {
        public string Id = "", Label = "", Unit = "", Format = "0.##"; public float Min, Max = 1, Value; public bool Toggle, On;
    }

    /// <summary>A joint's block for the editor's Block Options.</summary>
    public sealed class RigBlockView
    {
        public int Id, Part; public string Name = "", Kind = "", Note; public RigSetting[] Settings = Array.Empty<RigSetting>();
        public bool HasAngle; public float GRest, GSign;   // a body's: its block's angle as it stands, and which way the editor's runs against it
    }

    static RigSetting Num(string id, string label, string unit, float min, float max, float value, string format = "0.##") =>
        new() { Id = id, Label = label, Unit = unit, Min = MathF.Min(min, max), Max = MathF.Max(MathF.Max(min, max), MathF.Min(min, max) + 1e-4f), Value = value, Format = format };
    static RigSetting Switch(string id, string label, bool on) => new() { Id = id, Label = label, Toggle = true, On = on, Value = on ? 1 : 0 };

    const float Rpm = 60f / (2 * MathF.PI), Deg = 180f / MathF.PI;
    static (float Scale, string Unit) Big(float max, string unit) => max >= 2e6f ? (1e-6f, "M" + unit) : max >= 2e3f ? (1e-3f, "k" + unit) : (1f, unit);

    static bool JointBlock(int id, int part, out Body body, out Machine machine, out HingeComponent hinge, out PistonComponent piston)
    {
        hinge = null; piston = null;
        body = Bodies.FirstOrDefault(x => x.RigId == id && x.Ready && !x.Released);
        machine = body == null ? Machines.FirstOrDefault(x => x.Id == id) : null;
        MechanicalBlockComponent joint = null;
        if (body != null) { if (part > 0 && body.Joints != null && part < body.Joints.Length && !body.Detached[part]) joint = body.Joints[part]; }
        else if (machine != null) { if (part > 0 && part < machine.Blocks.Length) joint = machine.Blocks[part]; }
        if (joint == null) return false;
        hinge = HingeOf(joint);
        piston = hinge == null ? PistonOf(joint) : null;
        var blk = (MechanicalBlockComponent)hinge ?? piston;
        return blk != null && LiveChain(blk.Entity);
    }

    static RigBlockView BlockView(int id, int part)
    {
        var view = new RigBlockView { Id = id, Part = part };
        try
        {
            if (!JointBlock(id, part, out var b, out var m, out var h, out var p)) { view.Note = "No hinge, rotor or piston block is on this joint (or it is gone)."; return view; }
            var blk = (MechanicalBlockComponent)h ?? p;
            try { view.Name = Find<FunctionalBlockComponent>(blk.Entity)?.DisplayName.ToString()?.Trim() ?? ""; } catch { }
            var list = new List<RigSetting>();
            if (h != null)
            {
                _hingeDef ??= HarmonyLib.AccessTools.Field(typeof(HingeComponent), "_definition");
                var def = _hingeDef?.GetValue(h) as HingeDefinition;
                bool rotor = def?.IsRotor ?? false;
                view.Kind = rotor ? "rotor" : "hinge";
                if (view.Name.Length == 0) view.Name = rotor ? "Rotor" : "Hinge";
                float vmax = def != null ? MathF.Max(MathF.Abs(def.VelocityMin), MathF.Abs(def.VelocityMax)) : 1f, fmax = def?.ForceMax ?? MathF.Max(1f, h.Force);
                if (m != null) list.Add(Num("speed", "Speed when animated", "RPM", 0, vmax * Rpm, m.Speed[part] * Rpm, "0.00"));
                else list.Add(Num("velocity", "Velocity", "RPM", (def?.VelocityMin ?? -vmax) * Rpm, (def?.VelocityMax ?? vmax) * Rpm, h.Velocity * Rpm, "0.00"));
                var (fs, fu) = Big(fmax, "Nm");
                list.Add(Num("force", "Torque", fu, 0, fmax * fs, h.Force * fs));
                if (rotor) list.Add(Switch("limits", "Limits", h.EnableLocalLimits));
                if (!rotor || h.EnableLocalLimits)
                {
                    float lo = h.MinLimit > -1e6f ? h.MinLimit : -2 * MathF.PI, hi = h.MaxLimit < 1e6f ? h.MaxLimit : 2 * MathF.PI;
                    list.Add(Num("lower", "Lower limit", "deg", lo * Deg, hi * Deg, (h.LocalMinLimit > -1e6f ? h.LocalMinLimit : lo) * Deg, "0"));
                    list.Add(Num("upper", "Upper limit", "deg", lo * Deg, hi * Deg, (h.LocalMaxLimit < 1e6f ? h.LocalMaxLimit : hi) * Deg, "0"));
                }
                if (def != null && def.SupportsVerticalOffset) list.Add(Num("offset", "Displacement", "m", def.VerticalOffsetMin, def.VerticalOffsetMax, h.VerticalOffset, "0.00"));
                if (m != null) list.Add(Switch("locked", "Locked", h.Locked));
                if (b != null)
                {
                    if (b.RigMin == null) RigLimits(b);
                    if (b.RigGSign != null && part < b.RigGSign.Length && b.RigGSign[part] != 0f) { view.HasAngle = true; view.GRest = b.RigGRest[part]; view.GSign = b.RigGSign[part]; }
                    else if (!rotor || h.EnableLocalLimits) view.Note = "Which way this mech's hinges turn isn't known yet (it is read when a mech or grid with a bent joint is taken), so its limits don't hold the editor's poses yet.";
                }
            }
            else
            {
                _pistonDef ??= HarmonyLib.AccessTools.Field(typeof(PistonComponent), "_definition");
                var def = _pistonDef?.GetValue(p) as PistonDefinition;
                view.Kind = "piston";
                if (view.Name.Length == 0) view.Name = "Piston";
                float vmax = def != null ? MathF.Max(MathF.Abs(def.VelocityMin), MathF.Abs(def.VelocityMax)) : 1f, fmax = def?.ForceMax ?? MathF.Max(1f, p.Force);
                if (m != null) list.Add(Num("speed", "Speed when animated", "m/s", 0, vmax, m.Speed[part], "0.00"));
                else list.Add(Num("velocity", "Velocity", "m/s", def?.VelocityMin ?? -vmax, def?.VelocityMax ?? vmax, p.Velocity, "0.00"));
                var (fs, fu) = Big(fmax, "N");
                list.Add(Num("force", "Force", fu, 0, fmax * fs, p.Force * fs));
                float lo = p.DistanceMin, hi = p.DistanceMax;
                list.Add(Num("lower", "Shortest", "m", lo, hi, p.LocalDistanceMin > -1e6f && p.LocalDistanceMin < 1e6f ? p.LocalDistanceMin : lo, "0.00"));
                list.Add(Num("upper", "Longest", "m", lo, hi, p.LocalDistanceMax > -1e6f && p.LocalDistanceMax < 1e6f ? p.LocalDistanceMax : hi, "0.00"));
                if (m != null) list.Add(Switch("locked", "Locked", p.Locked));
            }
            view.Settings = list.ToArray();
        }
        catch (Exception e) { view.Note = "Its settings couldn't be read (see the log)."; if (!_rigErrLogged) { _rigErrLogged = true; ModLog.Error("rig editor: a joint's block's settings", e); } }
        return view;
    }

    /// <summary>The editor shows this joint's block's settings (part 0 or less: none).</summary>
    internal static void RigBlockAsk(int id, int part) { RigLink.BlockPart = part; RigLink.BlockId = part > 0 ? id : 0; }

    /// <summary>The editor set a joint's block's setting (the value as shown: RPM, degrees, the unit's thousands): the block's
    /// own setter takes it (and keeps it inside what the block allows). Its range of motion is read again.</summary>
    internal static void RigBlockSet(int id, int part, string what, float value)
    {
        try
        {
            if (!JointBlock(id, part, out var b, out var m, out var h, out var p)) return;
            if (b != null && b.Flying) { RigNote("It is flying: land it to change its blocks' settings."); return; }
            if (m != null && what == "speed")
            {
                // a regular grid's joint: its speed while it is animated (its block's velocity is the animation's to set)
                float unit = h != null ? Rpm : 1f;
                m.Speed[part] = MathF.Max(1e-3f, MathF.Abs(value) / unit); m.Views[part].Speed = m.Speed[part];
                m.SpeedsDirty = true; m.SpeedsAt = ServerClock.Elapsed.TotalSeconds;
                return;
            }
            if (h != null)
            {
                _hingeDef ??= HarmonyLib.AccessTools.Field(typeof(HingeComponent), "_definition");
                float fmax = (_hingeDef?.GetValue(h) as HingeDefinition)?.ForceMax ?? MathF.Max(1f, h.Force);
                switch (what)
                {
                    case "velocity": h.SetVelocity(value / Rpm); break;
                    case "force": h.SetForce(value / Big(fmax, "Nm").Scale); break;
                    case "limits": h.SetEnableLocalLimits(value > 0.5f); break;
                    case "lower": if (!h.EnableLocalLimits) h.SetEnableLocalLimits(true); h.SetLocalMinLimit(value / Deg); break;
                    case "upper": if (!h.EnableLocalLimits) h.SetEnableLocalLimits(true); h.SetLocalMaxLimit(value / Deg); break;
                    case "offset": h.SetVerticalOffset(value); break;
                    case "locked": if (m != null) h.SetLocked(value > 0.5f); break;
                }
            }
            else if (p != null)
            {
                _pistonDef ??= HarmonyLib.AccessTools.Field(typeof(PistonComponent), "_definition");
                float fmax = (_pistonDef?.GetValue(p) as PistonDefinition)?.ForceMax ?? MathF.Max(1f, p.Force);
                switch (what)
                {
                    case "velocity": p.SetVelocity(value); break;
                    case "force": p.SetForce(value / Big(fmax, "N").Scale); break;
                    case "lower": p.SetLocalDistanceMin(value); break;
                    case "upper": p.SetLocalDistanceMax(value); break;
                    case "locked": if (m != null) p.SetLocked(value > 0.5f); break;
                }
            }
            if (b != null) { b.RigMin = null; }                 // (its parts' ranges of motion: read again with the editor's next view)
            if (m != null) MachineLimits(m, part);
        }
        catch (Exception e) { ModLog.Error($"rig editor: setting a joint's block's {what}", e); }
    }

    static RigMechView ViewOf(Body b, double now)
    {
        RigShapeCheck(b, now);   // (its grids as they are now: a part lost, blocks shot away or built on)
        if (b.RigBoxes == null) RigClashSetup(b);
        return new RigMechView
        {
            Id = b.RigId, Name = b.Design.Name, Kind = KindOf(b), Live = true, Flying = b.Flying, Piloted = b.Piloted, Shape = b.RigShape, GravityG = RigGravityOf(b),
            State = b.RigEdit != null ? "edit" : b.CustomNow != null ? $"{b.CustomNow.Name} (custom, in {RigStateOf(b).Replace('_', ' ')})" : RigStateOf(b),
            Parts = PartViewsOf(b), RestM = (Matrix[])b.RestM.Clone(), Pose = (Matrix[])b.RigLastPm?.Clone(),
            Height = b.Design.Height, Mid = HipHeight(b.Parts) > 0.2f ? HipHeight(b.Parts) : MathF.Max(0.3f, b.Design.Height * 0.5f),
            Clash = b.RigClash, Rig = RigOf(b), RigName = RigNameOf(b), Own = b.RigTag,
            HasAt = b.RigLastPm != null, AtPos = b.LastAt.Position, AtRot = b.LastAt.Orientation,
        };
    }

    /// <summary>The game's own gravity on a body's NPC (g), as the game applies it there; -1: not known.</summary>
    static float RigGravityOf(Body b)
    {
        try { if (Live(b.Npc) && b.Npc.Data.TryGet<Keen.VRage.Core.Game.GameSystems.Gravity.GravityEffectData>(out var ge)) return ge.GravitySum.Length() / 9.81f; } catch { }
        return -1f;
    }

    static RigMechView ViewOf(Design d, int id)
    {
        var rest = d.Parts.Select(Rest).ToArray();
        return new RigMechView
        {
            Id = id, Name = d.Name, Kind = (RigOf(d.Name)?.Kind is "robot" ? "robot" : RigOf(d.Name)?.Kind is "mech" || d.Parts.Any(p => p.Limb == "leg") ? "mech" : "robot") + " (saved design)", Live = false,
            State = "saved design", Parts = PartViews(d, d.Parts), RestM = rest, Pose = null,
            Height = d.Height, Mid = HipHeight(d.Parts) > 0.2f ? HipHeight(d.Parts) : MathF.Max(0.3f, d.Height * 0.5f),
            Rig = RigOf(d.Name),
        };
    }

    /// <summary>Where an entity is (the grid whose terminal the editor was opened from), or null: gone.</summary>
    /// <summary>Is it a grid, or a block of one (the terminal was opened on a grid)?</summary>
    internal static bool RigOfGrid(Entity e)
    {
        try { return e != null && e.Scene != null && GridOf(e) != null; }
        catch { return false; }
    }

    internal static Vector3D? RigWhere(Entity e)
    {
        try { return e != null && e.Scene != null ? e.Data.GetWorldTransform().Position : null; }
        catch { return null; }
    }

    /// <summary>A key or mouse button is down with the game's window in front (the editor's posing in the world).</summary>
    internal static bool RigKeyDown(int vk) => KeyDown(vk);

    // ---- the editor's commands (queued to the simulation thread: RoboBrain.ServerQueue) ----
    /// <summary>The editor is open and looks at this mech (each few frames while it is).</summary>
    internal static void RigPing(int selected, bool fast = false)
    {
        RigLink.Fast = fast;
        RigLink.OpenAt = ServerClock.Elapsed.TotalSeconds;
        RigLink.SelectedId = selected;
        foreach (var b in Bodies)
            if (b.RigId == selected) b.RigUiAt = RigLink.OpenAt;
        foreach (var m in Machines)
            if (m.Id == selected) m.UiAt = RigLink.OpenAt;
    }

    /// <summary>The editor's pose held on a body (null: let go). In the air it isn't held: it lands first.</summary>
    internal static void RigSetEdit(int id, Dictionary<string, float> pose)
    {
        var mc = Machines.FirstOrDefault(x => x.Id == id);
        if (mc != null)
        {
            // (a regular grid: its joints the pose names are sent there by their own motors; the rest are left alone)
            if (pose != null && mc.Edit == null) ModLog.Write($"machines: '{mc.Name}' is held by the rig editor (its joints go where the editor has them)");
            mc.Edit = pose; mc.UiAt = ServerClock.Elapsed.TotalSeconds;
            if (pose != null) { mc.Play = null; mc.PlayOverAt = -1; }
            return;
        }
        var b = Bodies.FirstOrDefault(x => x.RigId == id && x.Ready && !x.Released);
        if (b == null) return;
        if (pose != null && (b.Flying || b.Legless)) return;
        if (pose != null && b.RigEdit == null) ModLog.Write($"grid npcs: a '{b.Design.Name}' is held by the rig editor (its pose is the editor's)");
        b.RigEdit = pose; if (pose != null) b.RigDemo = null;
        b.RigUiAt = ServerClock.Elapsed.TotalSeconds;
    }

    /// <summary>The editor plays a state on a body, in place (null: stops).</summary>
    internal static void RigSetDemo(int id, string state)
    {
        var b = Bodies.FirstOrDefault(x => x.RigId == id && x.Ready && !x.Released);
        if (b == null || b.Flying || b.Legless) return;
        b.RigDemo = state; if (state != null) b.RigEdit = null;
        b.RigUiAt = ServerClock.Elapsed.TotalSeconds;
    }

    /// <summary>
    /// The dynamic animation of a state as a clip the player can change: its poses over one cycle (keys of them), each
    /// part's turn about its own joint's axis (what of its dynamic turn its joint can take). From the mod's own walk
    /// cycle (or its many-legged gait), not the game's NPC animation a two-legged body borrows while it really walks.
    /// </summary>
    internal static void RigCapture(int id, string state, int keys, bool full = false)
    {
        var b = Bodies.FirstOrDefault(x => x.RigId == id && x.Ready && !x.Released);
        if (b == null) return;
        try
        {
            keys = Math.Clamp(keys, 2, full ? 48 : 16);
            if (RigIsSwing(state)) keys = Math.Max(keys, full ? 24 : 12);   // (a swing's quick slash wants more keys: GridNpcMelee.cs)
            var names = RigKeys(b.Parts);
            bool strides = RigStrides(state);
            double amp = state == "run" ? 1.5 : strides ? 1.0 : 0.0;
            var clip = new RigClip { Loop = true, Length = strides ? (state == "run" ? 0.8f : 1.2f) : 2.0f, Free = full };
            bool aimState = state == "aim";
            if (aimState) { clip.Loop = false; clip.Length = 0.8f; }   // (its arms brought up from rest onto their aim: played once each time one takes aim)
            // (full: Constraints off: every part, as the dynamic animation turns it, whatever its joint could take)
            for (int i = 0; i < b.Parts.Length; i++)
                if (RigPosable(b.Parts[i]) && (full || b.Parts[i].Limb.Length > 0)) clip.Ch[names[i]] = new List<float>();
            var res = full ? clip.Ch.Keys.ToDictionary(k => k, _ => new List<Vector3>()) : null;
            // full, a two-legged body: its legs as its puppet NPC walks them (the gait it learned walking; none yet: the
            // mod's own stride), the rest as the puppet stands
            Gait gait = null; bool reverse = false; AnimFrame live = null; string from = "the mod's own stride";
            if (full && b.Legs == null)
            {
                live = b.StandFrame;
                if (state is "walk" or "back") gait = b.Gaits[0] ?? b.Gaits[1] ?? b.Gaits[2];
                else if (state == "run") gait = b.Gaits[1] ?? b.Gaits[2] ?? b.Gaits[0];
                else if (state is "strafe_left" or "turn_left" or "strafe_right" or "turn_right")
                {
                    int side = state.EndsWith("left", StringComparison.Ordinal) ? 0 : 1;
                    gait = b.Strafes[side];
                    if (gait == null && b.Strafes[1 - side] != null) { gait = b.Strafes[1 - side]; reverse = true; }
                }
                if (gait != null) { clip.Length = (float)Math.Clamp(gait.Period, 0.4, 3.0); from = $"its puppet's own steps ({gait.F.Length} frames learned)"; }
                else if (strides) RigNote($"Its puppet's {state.Replace('_', ' ')} hasn't been seen yet (move it that way a few steps, then take it again): taken from the mod's own stride for now.");
                else if (live != null) from = "its puppet as it stands";
            }
            RigNows.TryGetValue(b.RestM, out var held);
            RigNows.Remove(b.RestM);   // (the dynamic pose, with nothing of the rig's in it)
            try
            {
                Matrix[][] aimPoses = aimState ? RigAimPoses(b, keys, live)
                                    : RigIsSwing(state) ? RigSwingPoses(b, keys, live, state, clip) : null;   // (a swing state: its blade arms' dynamic swing, played once: GridNpcMelee.cs)
                for (int k = 0; k < keys; k++)
                {
                    double phase = (state == "back" ? -1 : 1) * 2 * Math.PI * k / keys;
                    // (a stride with no gait of its puppet's learned yet: the mod's own stride cycle, its legs swung by the
                    // phase. The puppet's standing frame took its legs' place before: every key the same pose)
                    AnimFrame anim = strides && gait == null ? null : live;
                    if (gait != null)
                    {
                        double u = (double)k / keys;
                        if (state == "back") u = 1 - u;
                        anim = GaitFrameAt(gait, reverse ? 1 - u : u, live);
                    }
                    var pm = aimPoses != null ? aimPoses[k] : PoseM(b.Parts, b.RestM, b.Sign, phase, amp, 0, 0, aimState ? AimsAhead(b) : null, 0, anim, null, 0, b.WaistAt, b.Boundary, null);
                    clip.T.Add(aimPoses != null ? clip.Length * k / (keys - 1) : clip.Length * k / keys);
                    for (int i = 0; i < b.Parts.Length; i++)
                    {
                        if (!clip.Ch.TryGetValue(names[i], out var ch)) continue;
                        var p = b.Parts[i];
                        if (p.Slides) { ch.Add(0f); res?[names[i]].Add(Vector3.Zero); continue; }   // (a piston: as built; the dynamic animation doesn't move it)
                        var delta = Matrix.Invert(b.RestM[i]) * pm[i];
                        var parent = Matrix.Invert(b.RestM[p.Parent]) * pm[p.Parent];
                        var own = delta * Matrix.Invert(parent);
                        var q = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(own));
                        var axis = Vector3.Normalize(Vec(p.JointAxis ?? p.Axis));
                        float a = 2f * MathF.Atan2(q.X * axis.X + q.Y * axis.Y + q.Z * axis.Z, q.W);
                        if (a > MathF.PI) a -= 2 * MathF.PI; else if (a < -MathF.PI) a += 2 * MathF.PI;
                        ch.Add(a);
                        if (res == null) continue;
                        // what is left of its turn once its joint's own is taken out (first about its axis, then this)
                        var qr = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(Matrix.Invert(Matrix.CreateFromAxisAngle(axis, a)) * Matrix.CreateFromQuaternion(q)));
                        if (qr.W < 0) qr = new Quaternion(-qr.X, -qr.Y, -qr.Z, -qr.W);
                        float sin = MathF.Sqrt(qr.X * qr.X + qr.Y * qr.Y + qr.Z * qr.Z), ang = 2f * MathF.Atan2(sin, qr.W);
                        res[names[i]].Add(sin > 1e-6f ? new Vector3(qr.X, qr.Y, qr.Z) * (ang / sin) : Vector3.Zero);
                    }
                }
            }
            finally { if (held != null) RigNows.AddOrUpdate(b.RestM, held); }
            int withRes = 0;
            if (res != null)
            {
                for (int i = 0; i < b.Parts.Length; i++)
                {
                    string key = names[i];
                    if (!clip.Ch.TryGetValue(key, out var ch) || !res.TryGetValue(key, out var rv)) continue;
                    bool turns = ch.Any(v => MathF.Abs(v) > 1e-3f), off = rv.Any(v => v.Length() > 2e-3f);
                    // (a part riding along that the animation never moves: left out, it stays as it is)
                    if (!turns && !off && b.Parts[i].Limb.Length == 0) { clip.Ch.Remove(key); continue; }
                    if (!off) continue;
                    clip.Ch[key + RigRes[0]] = rv.Select(v => v.X).ToList();
                    clip.Ch[key + RigRes[1]] = rv.Select(v => v.Y).ToList();
                    clip.Ch[key + RigRes[2]] = rv.Select(v => v.Z).ToList();
                    withRes++;
                }
            }
            RigLink.Captured = clip; RigLink.CapturedFor = state; RigLink.CaptureTicket++;
            ModLog.Write(full
                ? $"grid npcs: a '{b.Design.Name}''s whole dynamic '{state}' taken as a clip for the rig editor (Constraints off: {keys} keys, {clip.Ch.Keys.Count(k => !k.Contains('#'))} part(s), {withRes} of them turned off their joints' axes too; from {from})"
                : $"grid npcs: a '{b.Design.Name}''s dynamic '{state}' taken as a clip for the rig editor ({keys} keys, {clip.Ch.Count} part(s))");
        }
        catch (Exception e) { ModLog.Error("grid npcs: taking a dynamic animation as a clip", e); }
    }

    /// <summary>Its gun and tool arms aimed straight ahead, as the dynamic aiming poses them (the "aim" state taken as a clip).</summary>
    static List<ArmAim> AimsAhead(Body b)
    {
        var aims = new List<ArmAim>();
        foreach (var arm in b.GunArms.Concat(b.ToolArms))
        {
            var dir = Vector3.Forward;
            if (arm.Across && arm.Wrist >= 0)
                aims.Add(new ArmAim { Of = arm, BarrelPart = arm.BarrelPart, Part = arm.Wrist, Chain = arm.Chain, Barrel0 = arm.Barrel0, Dir = dir, Ready = arm.WristReady, Hang = arm.Shoulder, Swing = 0f, Elbow = arm.Elbow != arm.Wrist ? arm.Elbow : -1, Bend = ArmBend });
            else aims.Add(new ArmAim { Of = arm, BarrelPart = arm.BarrelPart, Part = arm.Shoulder, Chain = arm.Chain, Barrel0 = arm.Barrel0, Dir = dir, Ready = arm.ShoulderReady });
        }
        return aims;
    }

    // ================= a pose that runs into itself =================
    static void RigClashSetup(Body b)
    {
        int n = b.Parts.Length;
        b.RigBoxes = new List<(Vector3 c, Vector3 h)>[n];
        for (int i = 0; i < n; i++) b.RigBoxes[i] = PartBoxes(b.Parts[i]);
        b.RigRestMeet = new HashSet<long>();
        foreach (var (i, j) in RigMeets(b, b.RestM)) b.RigRestMeet.Add(((long)i << 32) | (uint)j);   // (what touches as built doesn't count)
    }

    static List<(int, int)> RigMeets(Body b, Matrix[] pm)
    {
        var met = new List<(int, int)>();
        int n = b.Parts.Length;
        var bounds = new Obb[n];
        for (int i = 0; i < n; i++) bounds[i] = Place(BoundOf(b.RigBoxes[i]), pm[i]);
        for (int i = 0; i < n; i++)
        {
            if (b.Detached[i] || b.RigBoxes[i].Count == 0) continue;
            for (int j = i + 1; j < n; j++)
            {
                if (b.Detached[j] || b.RigBoxes[j].Count == 0) continue;
                if (b.Parts[j].Parent == i || b.Parts[i].Parent == j) continue;   // (joined: they meet at their joint)
                if (!Overlap(bounds[i], bounds[j])) continue;
                bool hit = false;
                foreach (var bi in b.RigBoxes[i])
                {
                    var oi = Place(bi, pm[i]);
                    foreach (var bj in b.RigBoxes[j])
                        if (Overlap(oi, Place(bj, pm[j]))) { hit = true; break; }
                    if (hit) break;
                }
                if (hit) met.Add((i, j));
            }
        }
        return met;
    }

    /// <summary>While the editor holds a pose on a body: which of its parts that pose runs into each other (five times a
    /// second; parts that already touch as built don't count).</summary>
    static void RigClashTick(Body b, Matrix[] pm, double now)
    {
        if (b.RigEdit == null && b.RigDemo == null) { if (b.RigClash.Length > 0) b.RigClash = Array.Empty<string>(); return; }
        if (now - b.RigClashAt < 0.2) return;
        b.RigClashAt = now;
        if (b.RigBoxes == null) RigClashSetup(b);
        var keys = RigNows.TryGetValue(b.RestM, out var rn) && rn.Keys != null ? rn.Keys : RigKeys(b.Parts);
        var found = new List<string>();
        foreach (var (i, j) in RigMeets(b, pm))
            if (!b.RigRestMeet.Contains(((long)i << 32) | (uint)j)) { found.Add(keys[i]); found.Add(keys[j]); }
        b.RigClash = found.Distinct().ToArray();
    }
}
