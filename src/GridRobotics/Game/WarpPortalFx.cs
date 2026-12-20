using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Keen.Game2.Client.GameSystems.UI3D;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Game.Client.Effects.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Render.Contracts;
using Keen.VRage.Render.Data;
using GridRobotics.Content;
using GridRobotics.Core;
using GridRobotics.Render;

namespace GridRobotics.Game;

/// <summary>
/// A warp portal as the player sees it (client; GridNpcPortal.cs), drawn with Future Tech's blue photon orb (Grid
/// Robotics' own copies, recoloured: tools/warp/make_warp_fx.py). Twice the size it first was, in layers:
/// - its face: a haze (the orb's halo and glow, deep blue, twice the size) filling the ring, pulsing, with the orb's
///   white core over its middle (the orb's waves and throbs were a plume boiling out of the face: left out);
/// - a burst as it opens and as it shuts, and the teleporter's hum while it is open.
/// Deep blue outside, glowing light blue and white at the cores. Each part coming out (or going in) wears an aura: a neon
/// strip of the game's ion thruster flame along each of the twelve edges of its blocks' box (WarpEdge, stretched to each
/// edge), and one soft bubble of the orb's halo round it (WarpBubble, sized to it), brighter as it is pulled in; gone once
/// it is welded on. (Before: the game's highlight outline, a soft glow and a shell of small ion flame orbs.) Without those
/// effects in the game: the highlight outline, as before. Every glow here is a soft radial fan of quads (Fx.Glow is one
/// flat quad: a big blue box on screen). Without the effects in the game (the SDK content not built) the ring is drawn
/// with lines.
/// </summary>
static class WarpPortalFx
{
    static Guid Id(string name) => new(MD5.HashData(Encoding.UTF8.GetBytes("RoboMod:warp:" + name)));
    static readonly Guid OrbId = new("9a26ab1f-0288-b91b-94c3-aee0e1480a2f"), BurstId = new("369f770d-0a37-3692-0e10-d782edf6ee1f");
    static readonly Guid HazeId = Id("variant:Haze");

    sealed class Piece
    {
        public RootEntity Root; public ParticleEffectEntity Effect; public bool Made, Parked; public float Scale, Param = -1f, Size = 1f, Aspect = 1f, Bright = 1f;
    }

    /// <summary>A part's aura: its bubble and a strip on each edge of its box.</summary>
    sealed class PartFx
    {
        public readonly Piece Bubble = new();
        public readonly Piece[] Edges = Enumerable.Range(0, 24).Select(_ => new Piece()).ToArray();   // (12 edges; a long one: two bars, one from each corner)
    }
    static readonly Guid EdgeId = Id("edge:Effect"), BubbleId = Id("variant:Bubble"), DiscId = Id("disc:Effect");
    const float BubbleBase = 0.77f;  // the halo's radius at scale 1

    sealed class Gate
    {
        public readonly Piece[] Mid = New(2);   // (Mid: the haze, the middle orb)
        public float Spin, Open; public double Last, T;
        public Keen.VRage.Audio.IAudioEventInstance Hum; public double HumAt;
        static Piece[] New(int n) { var a = new Piece[n]; for (int i = 0; i < n; i++) a[i] = new Piece(); return a; }
    }

    static readonly Dictionary<object, Gate> Gates = new();
    static readonly Dictionary<object, Dictionary<int, PartFx>> PartAuras = new();

    // Parts' neon bars kept for the next part: a part done with its bars gives them to the next one coming through, put
    // out of sight meanwhile, instead of each part making its 13 effects anew and destroying them (a mech's 15 parts
    // came 0.22 s apart: about 60 effects made and destroyed a second). Destroyed once no portal is left. Its look is
    // the same.
    static readonly Stack<PartFx> Spare = new();
    const int SpareMax = 40;
    static int _made, _reused, _frames, _slow, _slower;
    static double _worst, _lastNow;

    static PartFx TakePart() { if (Spare.Count > 0) { _reused++; return Spare.Pop(); } return new PartFx(); }

    static void Retire(PartFx p)
    {
        if (Spare.Count >= SpareMax) { Drop(p); return; }
        Park(p.Bubble);
        foreach (var f in p.Edges) Park(f);
        Spare.Push(p);
    }

    /// <summary>An effect put out of sight (no colour, far away), kept to be placed again.</summary>
    static void Park(Piece f)
    {
        if (!f.Made || f.Parked) return;
        try
        {
            f.Root.UpdateTransform(new WorldTransform(new Vector3D(0, -2e7, 0), Quaternion.Identity));
            f.Effect.SetParameters(new ParticleEffectUserParameters { EmitterScaleMultiplier = f.Scale, EmitterSizeMultiplier = f.Size, ParticleAspectRatio = f.Aspect, ColorMultiplier = new ColorSRGB(0, 0, 0, 0) });
            f.Bright = -1f;   // (its brightness set again when it is placed)
            f.Parked = true;
        }
        catch { Drop(f); }
    }
    static ParticleEffectDefinition _orb, _burst, _haze, _edge, _bubble, _disc;
    static bool _looked, _off, _outlineErrLogged;
    // deep blue outside, light blue and white in
    static readonly ColorSRGB LineGlow = Fx.Hex("1A3FD6", 0.6f), LineCore = Fx.Hex("DCEBFF");
    static readonly ColorSRGB AuraDeep = Fx.Hex("0E2EC8", 0.32f), AuraMid = Fx.Hex("3C7CFF", 0.38f), AuraCore = Fx.Hex("DCEBFF", 0.6f);
    static readonly ColorSRGB RingDeep = Fx.Hex("1B48E8", 0.9f), RingLight = Fx.Hex("BFE0FF", 0.95f);
    static readonly Vector2 Mid = new(0.5f, 0.5f);
    static readonly ColorSRGB OutlineWhite = Fx.Hex("FFFFFF", 0.95f), OutlineBlue = Fx.Hex("3C8CFF", 0.8f);

    static ColorSRGB Faded(ColorSRGB c, float k) => new(c.R, c.G, c.B, (byte)(Math.Clamp(k, 0f, 1f) * c.A));

    static bool Ready()
    {
        if (_off || World.Render == null) return false;
        if (!_looked)
        {
            _looked = true;
            var defs = Singleton<DefinitionManager>.Instance;
            if (!defs.TryGetDefinition<ParticleEffectDefinition>(OrbId, out _orb)) { _off = true; ModLog.Write($"grid npcs: the warp portal's photon orb isn't in the game ({OrbId}: the SDK content isn't built): its ring drawn with lines"); return false; }
            if (!defs.TryGetDefinition(BurstId, out _burst)) _burst = null;
            if (!defs.TryGetDefinition(HazeId, out _haze)) _haze = null;
            if (!defs.TryGetDefinition(EdgeId, out _edge)) _edge = null;
            if (!defs.TryGetDefinition(BubbleId, out _bubble)) _bubble = null;
            if (!defs.TryGetDefinition(DiscId, out _disc)) _disc = null;
            ModLog.Write($"grid npcs: a warp portal is drawn with Future Tech's photon orb (Grid Robotics' own copy, deep blue with white cores) at its middle" +
                         $"{(_haze != null ? ", a dark haze on its face" : "")}{(_burst != null ? ", a burst as it opens and shuts" : "")}" +
                         $"; the parts wear {(_edge != null ? $"a solid neon bar along each edge{(_bubble != null ? " and a bubble of the orb's halo" : "")}" : "the game's highlight outline (WarpEdge isn't in the game)")} as an aura");
        }
        return !_off;
    }

    /// <summary>Client frame: a portal (by its body's main grid) as it is now: its middle, its face, its up, its radius,
    /// how far open (0..1); suck: it draws a body in. show false: it is gone.</summary>
    public static void Frame(object key, bool show, Vector3D at, Vector3 n, Vector3 up, float r, float open, bool suck, double now)
    {
        // (the frames while portals show: how smooth, logged when the last one goes, for the stutter)
        if (now != _lastNow)
        {
            double step = now - _lastNow;
            if (_lastNow > 0 && step > 0 && step < 2) { _frames++; if (step > _worst) _worst = step; if (step > 1 / 30.0) _slow++; if (step > 0.1) _slower++; }
            _lastNow = now;
        }
        Gates.TryGetValue(key, out var g);
        if (!show) { if (g != null) Hide(key); return; }
        if (g == null) { g = new Gate { Last = now }; Gates[key] = g; }
        float dt = (float)Math.Clamp(now - g.Last, 0, 0.1); g.Last = now; g.T += dt;
        if (n.LengthSquared() < 1e-6f || up.LengthSquared() < 1e-6f) return;
        n = Vector3.Normalize(n); up = Vector3.Normalize(up);
        if (open > 0.02f && g.Open <= 0.02f) Burst(at, n, up, r);
        else if (open <= 0.02f && g.Open > 0.25f) Burst(at, n, up, r * 0.7f);
        g.Open = open;
        try
        {
            if (open > 0.02f)
            {
                if (g.Hum == null || (!g.Hum.IsPlaying && now - g.HumAt > 0.5)) { if (g.Hum != null) Audio.Stop(g.Hum); g.Hum = Audio.Start("snd_teleport_hum", at); g.HumAt = now; }
                else Audio.Place(g.Hum, at);
            }
            else if (g.Hum != null) { Audio.Stop(g.Hum); g.Hum = null; }
        }
        catch { }
        if (open <= 0.02f) { Drop(g); return; }
        var side = Vector3.Cross(up, n);
        side = side.LengthSquared() > 1e-6f ? Vector3.Normalize(side) : Vector3.Right;
        float ring = r * (0.3f + 0.7f * open);
        g.Spin += dt * (suck ? -1.4f : 1.4f);
        if (!Ready()) { Lines(at, n, up, side, ring, g.Spin); return; }
        // its face: ONE effect, a textured disc in its plane, turning slowly (the disc of drawn quads before it was
        // segmented and the haze and orb were more effects)
        if (_disc != null)
        {
            float turn = g.Spin * 0.12f;
            var upT = up * MathF.Cos(turn) + side * MathF.Sin(turn);
            PlaceFx(g.Mid[0], _disc, new WorldTransform(at, Quaternion.CreateFromForwardUp(n, upT)), MathF.Max(0.2f, ring), 1f, 1f, 0.35f + 0.65f * open, -1f);
            return;
        }
        float scale = Math.Clamp(r / 2.4f, 0.8f, r > 14.5f ? 50f : 4f) * (0.55f + 0.85f * open);   // (a ship's portal (ShipWarp) as big as the ship; a mech's as it was)
        // its face: the dark haze filling the ring; the middle orb, its trail out of the face (into it, drawing in)
        if (_haze != null) Place(g.Mid[0], _haze, new WorldTransform(at, Quaternion.CreateFromForwardUp(n, up)), scale * (0.8f + 0.6f * open) * (1f + 0.06f * MathF.Sin((float)g.T * 3f)));
        // (the middle orb, big: its trail runs along the face (its forward the portal's up), never out of it) (a ship's
        // portal: the orb a bright core, not a blur over all of it)
        Place(g.Mid[1], _orb, new WorldTransform(at, Quaternion.CreateFromForwardUp(up, n)), MathF.Min(scale * (1.9f + 0.7f * open), 14f));
    }

    /// <summary>Client frame: the parts of a body going through a portal (their middles), each one's aura (0: none) and
    /// size: a solid neon bar along each edge of its blocks' box and a bubble round it where the effects are in
    /// the game; else the game's highlight outline round it, over a faint glow.</summary>
    public static void Auras(object key, Vector3D[] points, float[] aura, float[] size, BoundingBoxI[] box = null, WorldTransform[] wt = null)
    {
        if (points == null || aura == null) return;
        var ui = World.UI3D;
        bool fx = Ready() && _edge != null;
        if (fx && !PartAuras.TryGetValue(key, out _)) PartAuras[key] = new Dictionary<int, PartFx>();
        var set = fx ? PartAuras[key] : null;
        for (int i = 0; i < points.Length && i < aura.Length; i++)
        {
            float a = aura[i];
            float s = size != null && i < size.Length ? MathF.Max(0.6f, size[i]) : 1f;
            PartFx part = null;
            set?.TryGetValue(i, out part);
            // (made once its pull is above 0.02, kept until it is all but none: a pull wavering round one level made and dropped
            // its bars over and over)
            if (a <= (part != null ? 0.005f : 0.02f)) { if (part != null) { Retire(part); set.Remove(i); } continue; }
            if (fx && box != null && wt != null && i < box.Length && i < wt.Length && !_neonErrLogged)
            {
                if (part == null) set[i] = part = TakePart();
                try { Neon(part, box[i], wt[i], a); continue; }
                catch (Exception e)
                {
                    // (the outline from here on, for every part: the strips already made go at once, not left hanging)
                    _neonErrLogged = true; ModLog.Error("grid npcs: a portal part's neon aura", e);
                    foreach (var parts in PartAuras.Values) foreach (var pf in parts.Values) Drop(pf);
                    foreach (var parts in PartAuras.Values) parts.Clear();
                    part = null;
                }
            }
            // the aura: the game's own highlight outline round the part's blocks' box, white, with a wider blue one just
            // outside it (brighter and thicker as the part is pulled in), over a faint glow
            bool outlined = false;
            if (ui != null && box != null && wt != null && i < box.Length && i < wt.Length)
            {
                try
                {
                    var local = (BoundingBoxD)CubeGridCoords.GridToLocal(box[i]);
                    var m = (MatrixD)wt[i];
                    var pad = new Vector3D(0.18 + 0.1 * a);
                    var wide = new OrientedBoundingBoxD(new BoundingBoxD(local.Min - pad, local.Max + pad), m);
                    // (the thickness is in pixels on screen, as the game's own highlight's is)
                    ui.DrawHighlightOutline(wide, Faded(OutlineBlue, 0.5f + 0.5f * a), 6f + 3f * a, 0.3f);
                    ui.DrawHighlightOutline(new OrientedBoundingBoxD(local, m), Faded(OutlineWhite, 0.6f + 0.4f * a), 2.5f + 1.5f * a, 0.3f);
                    outlined = true;
                }
                catch (Exception e) { if (!_outlineErrLogged) { _outlineErrLogged = true; ModLog.Error("grid npcs: a portal part's highlight outline", e); } }
            }
            if (!outlined)
            {
                var toCam = (Vector3)(World.CameraPos - points[i]);
                toCam = toCam.LengthSquared() > 1e-4f ? Vector3.Normalize(toCam) : Vector3.Up;
                float rr = s * (0.95f + 0.1f * a);
                Fx.Ring(points[i], toCam, rr, Faded(RingDeep, 0.4f + 0.6f * a), 0.10f + 0.06f * a, 36);
                Fx.Ring(points[i], toCam, rr, Faded(RingLight, 0.5f + 0.5f * a), 0.035f, 36);
            }
            SoftGlow(points[i], s * 1.15f, Faded(AuraDeep, 0.1f + 0.15f * a));
        }
    }

    static bool _neonErrLogged;

    /// <summary>A part's aura as the effects draw it: a strip along each edge of its blocks' box (a hair out from them), each
    /// stretched to its edge and drawing as many quads as its length needs; a bubble round the box; all brighter as the part
    /// is pulled harder (a: 0 to 1).</summary>
    static void Neon(PartFx p, BoundingBoxI cells, WorldTransform wt, float a)
    {
        var local = (BoundingBoxD)CubeGridCoords.GridToLocal(cells);
        var lo = (Vector3)local.Min - new Vector3(0.04f); var hi = (Vector3)local.Max + new Vector3(0.04f);
        Vector3D W(Vector3 v) => wt.Position + (Vector3D)Vector3.Transform(v, wt.Orientation);
        // (the bars at one brightness all the way: a brightness following the pull set the effect anew every few frames)
        const float bright = 1f;
        if (_bubble != null)
        {
            float r = (hi - lo).Length() * 0.5f;
            PlaceFx(p.Bubble, _bubble, new WorldTransform(W((lo + hi) * 0.5f), wt.Orientation), Math.Clamp(r / BubbleBase, 0.3f, 40f), 1f, 1f, 0.35f + 0.35f * a, -1f);
        }
        static float Get(Vector3 v, int k) => k == 0 ? v.X : k == 1 ? v.Y : v.Z;
        int e = 0;
        for (int ax = 0; ax < 3; ax++)
        {
            int o1 = ax == 0 ? 1 : 0, o2 = ax == 2 ? 1 : 2;   // (the other two axes)
            for (int o = 0; o < 4; o++, e++)
            {
                Vector3 Corner(int end)
                {
                    float x = 0, y = 0, z = 0;
                    for (int k = 0; k < 3; k++)
                    {
                        int bit = k == ax ? end : k == o1 ? (o & 1) : (o >> 1) & 1;
                        float val = Get(bit == 0 ? lo : hi, k);
                        if (k == 0) x = val; else if (k == 1) y = val; else z = val;
                    }
                    return new Vector3(x, y, z);
                }
                var aW = W(Corner(0)); var bW = W(Corner(1));
                var dv = (Vector3)(bW - aW); float len = dv.Length();
                if (len < 0.05f || !float.IsFinite(len)) { Park(p.Edges[e]); Park(p.Edges[e + 12]); continue; }
                var f = dv / len;
                // (one solid bar from A to B: the effect's still billboards run from its origin along its forward, as long
                // as the aspect ratio says (radius 0.5: the length in m).)
                var up = MathF.Abs(Vector3.Dot(f, Vector3.Up)) < 0.9f ? Vector3.Up : Vector3.Right;
                // (past each corner by half the bar's width, so the bars meeting there cover its outer corner too. A long
                // edge: two bars, each from its own corner, overlapping in the middle: a bar's drawn length falls a little
                // short of its aspect ratio, which on a big ship's box left its far corner open) (three bars meeting there
                // close it)
                const float past = 0f;
                if (len <= 3f)
                {
                    PlaceFx(p.Edges[e], _edge, new WorldTransform(aW - (Vector3D)(f * past), Quaternion.CreateFromForwardUp(f, up)), 1f, 1f, len + 2f * past, bright, -1f);
                    Park(p.Edges[e + 12]);
                }
                else
                {
                    float half = len * 0.6f + past;
                    PlaceFx(p.Edges[e], _edge, new WorldTransform(aW - (Vector3D)(f * past), Quaternion.CreateFromForwardUp(f, up)), 1f, 1f, half, bright, -1f);
                    PlaceFx(p.Edges[e + 12], _edge, new WorldTransform(bW + (Vector3D)(f * past), Quaternion.CreateFromForwardUp(-f, up)), 1f, 1f, half, bright, -1f);
                }
            }
        }
    }

    /// <summary>An effect kept at a place: made the first time, then moved, its scale, line length (EmitterSizeMultiplier),
    /// quad length (ParticleAspectRatio), brightness and parameter changed only when they do.</summary>
    static void PlaceFx(Piece f, ParticleEffectDefinition def, WorldTransform place, float scale, float size, float aspect, float bright, float param)
    {
        ParticleEffectUserParameters P()
        {
            byte b = (byte)Math.Clamp(255f * bright, 0f, 255f);
            return new ParticleEffectUserParameters { EmitterScaleMultiplier = scale, EmitterSizeMultiplier = size, ParticleAspectRatio = aspect, ColorMultiplier = new ColorSRGB(b, b, b, (byte)255) };
        }
        if (!f.Made)
        {
            var render = World.Render;
            f.Root = render.CreateRootEntity("GridRobotics warp portal", place);
            f.Effect = render.CreateParticleEffectEntity("GridRobotics warp portal", new WorldTransform(Vector3D.Zero, Quaternion.Identity), def, P(), f.Root);
            f.Scale = scale; f.Size = size; f.Aspect = aspect; f.Bright = bright; f.Made = true; f.Parked = false; _made++;
            if (param >= 0f) { f.Effect.SetParameter(param); f.Param = param; }
            return;
        }
        f.Root.UpdateTransform(in place);
        f.Parked = false;
        if (MathF.Abs(scale - f.Scale) > 0.02f * MathF.Max(1f, f.Scale) || MathF.Abs(size - f.Size) > 0.02f || MathF.Abs(aspect - f.Aspect) > 0.05f || MathF.Abs(bright - f.Bright) > 0.04f)
        {
            f.Effect.SetParameters(P());
            f.Scale = scale; f.Size = size; f.Aspect = aspect; f.Bright = bright;
        }
        if (param >= 0f && MathF.Abs(param - f.Param) > 0.02f) { f.Effect.SetParameter(param); f.Param = param; }
    }

    static void Place(Piece f, ParticleEffectDefinition def, WorldTransform place, float scale, float param = -1f)
    {
        if (!f.Made)
        {
            var render = World.Render;
            f.Root = render.CreateRootEntity("GridRobotics warp portal", place);
            f.Effect = render.CreateParticleEffectEntity("GridRobotics warp portal", new WorldTransform(Vector3D.Zero, Quaternion.Identity), def, new ParticleEffectUserParameters { EmitterScaleMultiplier = scale }, f.Root);
            f.Scale = scale; f.Made = true;
            if (param >= 0f) { f.Effect.SetParameter(param); f.Param = param; }
            return;
        }
        f.Root.UpdateTransform(in place);
        if (MathF.Abs(scale - f.Scale) > 0.03f) { f.Effect.SetParameters(new ParticleEffectUserParameters { EmitterScaleMultiplier = scale }); f.Scale = scale; }
        if (param >= 0f && MathF.Abs(param - f.Param) > 0.02f) { f.Effect.SetParameter(param); f.Param = param; }
    }

    static void Burst(Vector3D at, Vector3 n, Vector3 up, float r)
    {
        if (!Ready() || _burst == null) return;
        try
        {
            up -= n * Vector3.Dot(up, n);
            if (up.LengthSquared() < 1e-6f) up = MathF.Abs(n.Y) < 0.9f ? Vector3.Up : Vector3.Right;
            var place = new WorldTransform(at, Quaternion.CreateFromForwardUp(-n, Vector3.Normalize(up)));
            World.Client?.TryGet<ParticleEffectsSessionComponent>()?.TrySpawnEffect(place, _burst, new ParticleEffectUserParameters { EmitterScaleMultiplier = Math.Clamp(r / 1.8f, 0.8f, r > 14.5f ? 60f : 5f) }, null);
        }
        catch { }
    }

    /// <summary>Without the effects: the ring as glowing lines, turning.</summary>
    static void Lines(Vector3D at, Vector3 n, Vector3 up, Vector3 side, float ring, float spin)
    {
        const int seg = 32;
        Vector3D P(float ang) => at + (Vector3D)((up * MathF.Cos(ang) + side * MathF.Sin(ang)) * ring);
        for (int k = 0; k < seg; k++)
        {
            float a0 = spin + k * MathF.Tau / seg, a1 = spin + (k + 1) * MathF.Tau / seg;
            Fx.Line(P(a0), P(a1), LineGlow, 0.12f);
            Fx.Line(P(a0), P(a1), LineCore, 0.035f);
        }
        SoftGlow(at, ring * 0.5f, LineGlow);
    }

    /// <summary>A soft round glow facing the player: a fan of quads from the colour at its middle to clear at its rim
    /// (the 3D UI's one quad is flat and square: a blue box on screen).</summary>
    static void SoftGlow(Vector3D centre, float radius, ColorSRGB c)
    {
        var ui = World.UI3D;
        if (ui == null || radius <= 0f || c.A == 0) return;
        Vector3D cam = ui.CameraTransform;
        var o = (Vector3)(centre - cam);
        float l = o.Length();
        if (l < 1e-3f) return;
        var toCam = -o / l;
        var u = Vector3.Normalize(Vector3.Cross(toCam, MathF.Abs(toCam.Y) < 0.9f ? Vector3.Up : Vector3.Right));
        var v = Vector3.Cross(toCam, u);
        var rim = new ColorSRGB(c.R, c.G, c.B, (byte)0);
        const int Spokes = 16;
        var last = u;
        for (int i = 1; i <= Spokes; i++)
        {
            float ang = i * MathF.Tau / Spokes;
            var dir = u * MathF.Cos(ang) + v * MathF.Sin(ang);
            ui.DrawQuad(o, c, Mid, Vector2.One, o + last * radius, rim, Mid, Vector2.One, o + dir * radius, rim, Mid, Vector2.One, o, c, Mid, Vector2.One, 1f, UI3DSessionComponent.DepthBehavior.InFront);
            last = dir;
        }
    }

    static void Drop(Piece f)
    {
        if (!f.Made) return;
        try { if (f.Effect.IsValid) f.Effect.Dispose(); } catch { }
        try { if (f.Root.IsValid) f.Root.Dispose(); } catch { }
        f.Effect = default; f.Root = default; f.Made = false; f.Parked = false; f.Param = -1f;
    }

    static void Drop(PartFx p)
    {
        Drop(p.Bubble);
        foreach (var f in p.Edges) Drop(f);
    }

    static void Drop(Gate g)
    {
        foreach (var f in g.Mid) Drop(f);
    }

    /// <summary>Client: a portal gone (its body stood up, or the world closed), its parts' auras with it.</summary>
    public static void Hide(object key)
    {
        if (PartAuras.Remove(key, out var set)) foreach (var f in set.Values) Retire(f);
        if (PartAuras.Count == 0 && Gates.Count <= (Gates.ContainsKey(key) ? 1 : 0))
        {
            // (no portal left: the kept bars go)
            if (_made + _reused > 0 || _frames > 0)
                ModLog.Write($"grid npcs: portals done: {_frames} frame(s) drawn while they showed, the longest {_worst * 1000:0} ms, {_slow} over 33 ms, {_slower} over 100 ms; parts' neon bars: {_made} effect(s) made, a part's bars passed on {_reused} time(s) instead of made anew, {Spare.Count} set(s) kept until now destroyed");
            while (Spare.Count > 0) Drop(Spare.Pop());
            _made = _reused = 0; _frames = _slow = _slower = 0; _worst = 0; _lastNow = 0;
        }
        if (!Gates.Remove(key, out var g)) return;
        Drop(g);
        try { if (g.Hum != null) Audio.Stop(g.Hum); } catch { }
    }

    public static void Clear()
    {
        foreach (var k in Gates.Keys.Concat(PartAuras.Keys).Distinct().ToList()) Hide(k);
        while (Spare.Count > 0) Drop(Spare.Pop());
        _looked = _off = false; _orb = _burst = _haze = _edge = _bubble = _disc = null;
    }
}
