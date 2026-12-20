using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Game.Client.Effects.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Render.Contracts;
using Keen.VRage.Render.Data;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// A grid NPC flying back together, as the player sees it (client). Each bolt runs from the socket on the part a part hangs
/// from to the joint on that part (GridNpcAssembly). It is L.A.S.E.R's Tesla lightning (tools/assembly/make_assembly_fx.py:
/// AssemblyBoltShort and Near, axis billboards the aspect ratio stretches): up to three pieces, each on a render root of
/// the mod's own, kinked off the line in 3D and kinked again every few hundredths of a second. Where it touches the parts
/// the hand welder's contact sparks play (AssemblySparks, the game's own, not drawn over things in first person), spraying
/// out of the part, but only while the part is pulled in and as its joint locks: not while it lifts off and swirls. Without
/// the effects in the game (the SDK content not built), or should they fail, Arc returns false and the old lines are drawn.
/// </summary>
static class AssemblyFx
{
    static Guid Id(string name) => new(MD5.HashData(Encoding.UTF8.GetBytes("RoboMod:assembly:" + name)));
    static readonly Guid ShortId = Id("BoltShort:Effect"), NearId = Id("BoltNear:Effect"), SparksId = Id("Sparks:Effect");
    const float ShortUpTo = 1.3f;     // m: a piece this long or shorter takes the short atlas (L.A.S.E.R coilfx.STRETCHES)
    const float PieceLength = 2.2f;   // m: about how long each piece of a bolt is
    const int MaxPieces = 3;
    const float Merge = 0.15f;        // m: the two ends this near (the part in place): one shower of sparks

    sealed class Piece
    {
        public RootEntity Root;
        public ParticleEffectEntity Effect;
        public bool Short;
        public float Length, Scale, Bright;
    }

    sealed class Bolt
    {
        public readonly Piece[] Pieces = new Piece[MaxPieces];
        public readonly float[] KinkA = new float[MaxPieces], KinkB = new float[MaxPieces];   // each kink's way off the line
        public int Count;
        public double NextShape;
        public float Shown = 1f;
        public bool Seen;
        public readonly ParticleEffectHandle[] Sparks = new ParticleEffectHandle[2];   // at the joint, at the socket
        public readonly double[] SparkRetry = new double[2];
    }

    static readonly Dictionary<object, Dictionary<int, Bolt>> Live = new();
    static readonly Random Rnd = new();
    static ParticleEffectDefinition _short, _near, _sparks;
    static bool _looked, _off, _told;

    /// <summary>Client frame: can the bolts be drawn with the mod's effects?</summary>
    public static bool Ready()
    {
        if (_off || World.Render == null) return false;
        if (!_looked) Look();
        return !_off;
    }

    static void Look()
    {
        _looked = true;
        var defs = Singleton<DefinitionManager>.Instance;
        if (!defs.TryGetDefinition<ParticleEffectDefinition>(ShortId, out _short) || !defs.TryGetDefinition<ParticleEffectDefinition>(NearId, out _near))
        {
            _off = true;
            ModLog.Write($"grid npcs: the reassembly's lightning isn't in the game ({NearId}: the SDK content isn't built): the old lines instead");
            return;
        }
        if (!defs.TryGetDefinition<ParticleEffectDefinition>(SparksId, out _sparks))
        {
            _sparks = null;
            ModLog.Write($"grid npcs: the reassembly's welder sparks aren't in the game ({SparksId}): its lightning alone");
        }
    }

    /// <summary>
    /// Client frame: bolt i of an owner's (a body flying together) from one point (the socket on the part it hangs from) to
    /// another (the joint on the part), the parts' middles (the sparks spray out of them), at a pull (0..1: how hard the
    /// part is drawn in; brighter, thicker and steadier as it grows); weld: its sparks play (the part pulled in, or its
    /// joint locking). False: not drawn (no effects, or they failed).
    /// </summary>
    public static bool Arc(object owner, int i, Vector3D from, Vector3D to, Vector3D fromMiddle, Vector3D toMiddle, float pull, bool weld,
                           double now)
    {
        if (!Ready()) return false;
        try
        {
            if (!Live.TryGetValue(owner, out var bolts)) Live[owner] = bolts = new Dictionary<int, Bolt>();
            if (!bolts.TryGetValue(i, out var b)) bolts[i] = b = new Bolt();
            b.Seen = true;
            pull = Math.Clamp(pull, 0f, 1f);
            var d = to - from;
            double len = d.Length();
            int count = len < 0.05 ? 0 : Math.Clamp((int)Math.Ceiling(len / PieceLength), 1, MaxPieces);
            // a new shape every few hundredths of a second; now and then dim (it flickers: steadier as it's pulled in)
            if (now >= b.NextShape || count != b.Count)
            {
                b.NextShape = now + 0.05 + 0.04 * Rnd.NextDouble();
                for (int k = 0; k < MaxPieces; k++)
                {
                    b.KinkA[k] = (float)(Rnd.NextDouble() * 2 - 1);
                    b.KinkB[k] = (float)(Rnd.NextDouble() * 2 - 1);
                }
                b.Shown = Rnd.NextDouble() < 0.4 + 0.6 * pull ? 1f : 0.25f;
                b.Count = count;
            }
            if (count > 0)
            {
                var dir = (Vector3)(d / len);
                var p1 = Vector3.Normalize(Vector3.Cross(dir, MathF.Abs(dir.Y) < 0.9f ? Vector3.Up : Vector3.Right));
                var p2 = Vector3.Cross(dir, p1);
                double amp = Math.Min(0.35, len * 0.12);
                float scale = 0.55f + 0.45f * pull, bright = b.Shown * (0.45f + 0.55f * pull);
                var prev = from;
                for (int k = 0; k < MaxPieces; k++)
                {
                    if (k >= count) { Drop(ref b.Pieces[k]); continue; }
                    var next = to;
                    if (k < count - 1)
                    {
                        double f = (k + 1.0) / count;
                        next = from + d * f + (Vector3D)((p1 * b.KinkA[k] + p2 * b.KinkB[k]) * (float)(amp * Math.Sin(f * Math.PI)));
                    }
                    Place(ref b.Pieces[k], prev, next, scale, bright);
                    prev = next;
                }
            }
            else for (int k = 0; k < MaxPieces; k++) Drop(ref b.Pieces[k]);
            // the welder's sparks where it touches the parts while it welds (one shower once they meet); stopped, they die out
            if (!weld)
            {
                StopSpark(ref b.Sparks[0]);
                StopSpark(ref b.Sparks[1]);
            }
            else
            {
                Spark(b, 0, to, Out(to, toMiddle, from), now);
                if (len < Merge) StopSpark(ref b.Sparks[1]);
                else Spark(b, 1, from, Out(from, fromMiddle, to), now);
            }
            if (!_told)
            {
                _told = true;
                ModLog.Write($"grid npcs: a reassembly drawn with the Tesla lightning{(_sparks != null ? " and the welder's sparks" : "")}");
            }
            return true;
        }
        catch (Exception e)
        {
            _off = true;   // (an exception every frame would cost a frame each: not tried again this world)
            ModLog.Error("grid npcs: the reassembly's lightning failed (the old lines instead)", e);
            foreach (var o in Live.Keys.ToList()) Hide(o);
            return false;
        }
    }

    /// <summary>Client frame, after an owner's bolts: those not drawn this frame go.</summary>
    public static void EndFrame(object owner)
    {
        if (!Live.TryGetValue(owner, out var bolts)) return;
        foreach (var k in bolts.Keys.ToList())
        {
            var b = bolts[k];
            if (b.Seen) { b.Seen = false; continue; }
            Drop(b);
            bolts.Remove(k);
        }
    }

    /// <summary>The way sparks spray where a bolt touches a part: its way in, turned back off the part (out from its middle
    /// through the point), as the welder's off a surface.</summary>
    static Vector3 Out(Vector3D at, Vector3D middle, Vector3D other)
    {
        var inc = at - other;
        double il = inc.Length();
        var v = il > 1e-4 ? (Vector3)(inc / il) : Vector3.Up;
        var n = at - middle;
        double nl = n.Length();
        if (nl < 0.05) return -v;
        var nn = (Vector3)(n / nl);
        var r = v - 2f * Vector3.Dot(v, nn) * nn;
        return r.LengthSquared() > 1e-6f ? Vector3.Normalize(r) : nn;
    }

    /// <summary>A bolt's sparks at one end (spawned if they aren't there yet), facing up the way they spray.</summary>
    static void Spark(Bolt b, int end, Vector3D at, Vector3 up, double now)
    {
        if (_sparks == null) return;
        var side = Vector3.Normalize(Vector3.Cross(up, MathF.Abs(up.Y) < 0.9f ? Vector3.Up : Vector3.Right));
        var place = new WorldTransform(at, Quaternion.CreateFromForwardUp(side, up));
        ref var h = ref b.Sparks[end];
        if (h != null && !h.IsDisposed) { h.UpdateParent(null, place); return; }
        if (now < b.SparkRetry[end]) return;
        h = World.Client?.TryGet<ParticleEffectsSessionComponent>()?.TrySpawnEffect(place, _sparks, new ParticleEffectUserParameters(), null);
        if (h == null) b.SparkRetry[end] = now + 0.25;   // (none to spare, or too far off: tried again a little later)
    }

    static void StopSpark(ref ParticleEffectHandle h)
    {
        var fx = h;
        h = null;
        if (fx == null) return;
        try { if (!fx.IsDisposed) fx.DisposeAfterParticlesDie(); } catch { }
    }

    /// <summary>A piece of a bolt from one point to another (made if it isn't there yet): its width scale times the
    /// atlas's, its brightness bright. Its parameters are sent only when they change.</summary>
    static void Place(ref Piece p, Vector3D a, Vector3D b, float scale, float bright)
    {
        var d = b - a;
        float len = (float)d.Length();
        if (len < 0.02f) { Drop(ref p); return; }
        var dir = (Vector3)(d / len);
        var up = MathF.Abs(Vector3.Dot(dir, World.CameraUp)) < 0.95f ? World.CameraUp : World.CameraRight;
        var at = new WorldTransform(a, Quaternion.CreateFromForwardUp(dir, up));
        bool shortOne = len <= ShortUpTo;
        if (p != null && p.Short != shortOne) Drop(ref p);   // (the other atlas: the other effect)
        // (radius 0.5 m times the scale: the aspect ratio takes the scale back out of its length)
        ParticleEffectUserParameters Params() => new()
        {
            ColorMultiplier = new ColorSRGB(bright, bright, bright),
            EmitterScaleMultiplier = scale,
            ParticleAspectRatio = len / scale,
        };
        if (p == null)
        {
            var render = World.Render;
            var root = render.CreateRootEntity("GridRobotics assembly bolt", at);
            p = new Piece { Root = root, Short = shortOne, Length = len, Scale = scale, Bright = bright };
            p.Effect = render.CreateParticleEffectEntity("GridRobotics assembly bolt", new WorldTransform(Vector3D.Zero, Quaternion.Identity),
                                                         shortOne ? _short : _near, Params(), root);
            return;
        }
        p.Root.UpdateTransform(in at);
        if (Math.Abs(len - p.Length) > 0.01f * Math.Max(1f, p.Length) || Math.Abs(scale - p.Scale) > 0.01f || Math.Abs(bright - p.Bright) > 0.01f)
        {
            p.Effect.SetParameters(Params());
            p.Length = len;
            p.Scale = scale;
            p.Bright = bright;
        }
    }

    static void Drop(ref Piece p)
    {
        if (p == null) return;
        try { if (p.Effect.IsValid) p.Effect.Dispose(); } catch { }
        try { if (p.Root.IsValid) p.Root.Dispose(); } catch { }
        p = null;
    }

    static void Drop(Bolt b)
    {
        for (int k = 0; k < MaxPieces; k++) Drop(ref b.Pieces[k]);
        StopSpark(ref b.Sparks[0]);
        StopSpark(ref b.Sparks[1]);
    }

    /// <summary>Client: an owner's bolts gone (its body stood up).</summary>
    public static void Hide(object owner)
    {
        if (!Live.Remove(owner, out var bolts)) return;
        foreach (var b in bolts.Values) Drop(b);
    }

    /// <summary>The world closed: nothing left, the effects looked for again in the next.</summary>
    public static void Clear()
    {
        foreach (var o in Live.Keys.ToList()) Hide(o);
        _looked = _off = _told = false;
        _short = _near = _sparks = null;
    }
}
