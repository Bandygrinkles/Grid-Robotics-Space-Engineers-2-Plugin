// The Gravity Wave Gun's beam, as its own scripts draw it (src/GravityWaves/Client/GravityBeamDraw.cs, copied here so the
// plugin can draw it without the gun's script assembly: the warp portal's tendrils and the beams between a body's parts).
// Gravity Waves: the gravity beam, drawn with the game's 3D UI (quads facing the camera, a colour at each corner; a mod's
// scripts can't place the game's particle effects): a white-hot core a few centimetres wide in a soft glow in the beam's
// colour, gravity waves running down it from the gun to the grid (a brighter pulse every quarter second, crossing the
// beam in 0.7 s) and a small hot point where it holds. It leaves the barrel's tip as a thin neon line (its core widening
// over 0.8 m, its glow opening over 2.5 m) and narrows again over its last 0.8 m into the grid, so the welder's sparks
// show round its end. Every corner's texture spot is the quad's middle (the 3D UI's outline material then draws no lines
// where pieces meet).
// Its colour: the wielder's suit colour at full strength (SuitTint: the suit's, or its trims' if the suit is black; both
// black, the gravity generator's green); a Tractor Beam Turret's, its light's (TintOfLight). A refused shot flashes
// red-orange.
using System;
using Keen.Game2.Client.GameSystems.UI3D;
using Keen.VRage.Library.Mathematics;

namespace GridRobotics.Game;

/// <summary>The beam, in the game's 3D UI.</summary>
static class GravityBeam
{
    // The cross-section, from the middle outwards: each band edge's distance from the middle (m), colour and alpha.
    // (The beam's profile: the core in the middle 13 % of its half-width, a glow 0.4 as bright across 42 %.)
    private static readonly float[] Offsets = { 0f, 0.0066f, 0.0156f, 0.03f, 0.051f, 0.081f, 0.12f };
    private const int CoreBand = 2;   // (the edge of its neon core, 1.56 cm out: a fade draws in only the glow beyond it)

    /// <summary>A band edge's distance from the middle (m, before the width): the core's as it is, the glow beyond it drawn
    /// in towards the core by fade (1: as it is; the gun's beam uses 0.6 so it stays inside the housing).</summary>
    private static float Off(int i, float fade) =>
        i <= CoreBand ? Offsets[i] : Offsets[CoreBand] + (Offsets[i] - Offsets[CoreBand]) * fade;

    /// <summary>A beam's colours: its cross-section's bands (Offsets'), a gravity wave's (whiter and brighter near the
    /// middle, drawn over the beam) and its hot points' (white-hot middle, glow, clear rim).</summary>
    private sealed class Palette
    {
        public ColorSRGB[] Bands, Waves;
        public ColorSRGB Hot, Glow, Rim;
    }

    // the gravity generator's green (no suit colour to take)
    private static readonly Palette Green = Make(new ColorSRGB((byte)156, (byte)255, (byte)0, (byte)255));
    // a refused shot's (a station, too heavy, piloted): a warning red-orange whatever the suit
    private static readonly Palette Refused = new()
    {
        Bands = new[]
        {
            Rgb(255, 235, 215, 1f), Rgb(255, 150, 90, 0.95f), Rgb(255, 70, 30, 0.62f), Rgb(255, 60, 20, 0.32f),
            Rgb(255, 60, 20, 0.15f), Rgb(255, 60, 20, 0.05f), Rgb(255, 60, 20, 0f),
        },
        Hot = Rgb(255, 240, 225, 0.95f),
        Glow = Rgb(255, 110, 50, 0.5f),
        Rim = Rgb(255, 60, 20, 0f),
    };
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, Palette> Palettes = new();   // each tint's
    // where it leaves the barrel's tip (v6): a thin neon line, its glow opening out after
    private const float Taper = 0.8f;   // m from the eye over which its width grows from a point to its full width
    private const float TaperTip = 0.1f;   // its width at the eye (of its full width)
    private const float HaloTaper = 2.5f;   // m from the eye over which its glow beyond the core opens out (and it brightens)
    private const float HaloTip = 0.1f;   // that glow's reach at the eye (of its full reach beyond the core)
    private const float TipBright = 0.35f;   // its brightness at the eye (of its full brightness): seen leaving it
    private const int StartPieces = 8;   // (the start drawn in this many pieces, closer together at the eye)
    private const float EyeSpark = 0.02f;   // m (times its width): the eye's spark, where the beam's point leaves it
    private const float EyeSparkBright = 0.5f;
    // where it meets the grid it narrows as it does leaving the barrel, so the sparks show
    private const float EndTaper = 0.8f;   // m before the grid over which it narrows to EndTip
    private const float EndTip = 0.1f;   // its width where it meets the grid (of its full width)
    private const float EndBright = 0.55f;   // its brightness there (of its full brightness)
    private const int EndPieces = 6;   // (the end drawn in this many pieces; the even length between is one)
    private const float GripGlow = 0.035f;   // m (times its width): its spark where it holds (v4's hot point was 0.16)
    private const double WaveEvery = 0.25;   // s between gravity waves (4 a second)
    private const double WaveLife = 0.7;   // s: each crosses the beam in this long (from 3 % to 97 % of it)
    private const float WaveLength = 0.06f;   // of the beam's length (at least 0.3 m)
    private const UI3DSessionComponent.DepthBehavior Depth = UI3DSessionComponent.DepthBehavior.InFront;
    private static readonly Vector2 Middle = new(0.5f, 0.5f);   // (each corner's texture spot: no outline drawn)

    private static ColorSRGB Rgb(int r, int g, int b, float alpha) =>
        new((byte)r, (byte)g, (byte)b, (byte)(Math.Clamp(alpha, 0f, 1f) * 255f));

    private static ColorSRGB Faded(ColorSRGB c, float times) => new(c.R, c.G, c.B, (byte)(Math.Clamp(times, 0f, 1f) * c.A));

    /// <summary>A colour k of the way from white to t (sRGB), at an alpha.</summary>
    private static ColorSRGB Mix(ColorSRGB t, float k, float alpha) =>
        Rgb((int)MathF.Round(255f + (t.R - 255f) * k), (int)MathF.Round(255f + (t.G - 255f) * k), (int)MathF.Round(255f + (t.B - 255f) * k), alpha);

    /// <summary>A colour's palette: from white to it as the green's always was (bands: nearly white, half way, then the
    /// colour fading out; waves a little whiter; hot points white to the colour).</summary>
    private static Palette Make(ColorSRGB t) => new()
    {
        Bands = new[] { Mix(t, 0.1f, 1f), Mix(t, 0.45f, 0.95f), Mix(t, 1f, 0.62f), Mix(t, 1f, 0.32f), Mix(t, 1f, 0.15f), Mix(t, 1f, 0.05f), Mix(t, 1f, 0f) },
        Waves = new[] { Mix(t, 0.04f, 0.9f), Mix(t, 0.3f, 0.85f), Mix(t, 0.7f, 0.55f), Mix(t, 1f, 0.3f), Mix(t, 1f, 0.12f), Mix(t, 1f, 0.03f), Mix(t, 1f, 0f) },
        Hot = Mix(t, 0.08f, 0.95f),
        Glow = Mix(t, 0.86f, 0.5f),
        Rim = Mix(t, 1f, 0f),
    };

    /// <summary>A suit colour as the beam's: its hue at full strength (its brightest channel up to full, in linear light,
    /// so a dark suit's beam still glows); black (nothing to see): null, the green. (The suit menu's darkest grey,
    /// 38,38,38, is a colour: white; a higher cut-off, 0.02, took it for black.)</summary>
    public static ColorSRGB? TintOf(ColorSRGB suit)
    {
        ColorLinear c = suit.ToLinear();
        float m = MathF.Max(c.R, MathF.Max(c.G, c.B));
        return m < 0.003f ? null : new ColorLinear(c.R / m, c.G / m, c.B / m).ToSRGB();
    }

    /// <summary>A suit's beam colour: its colour's (TintOf); the suit black, its second colour's (its trims, which a
    /// black suit shows); both black: null, the green.</summary>
    public static ColorSRGB? SuitTint(Keen.Game2.Simulation.WorldObjects.Characters.SkinComponent skin) =>
        skin == null ? null : TintOf(skin.SuitColor) ?? TintOf(skin.SuitSecondaryColor);

    /// <summary>A light's colour (a block's light menu: the Tractor Beam Turret's) as a beam's: as a suit's (TintOf), from
    /// linear light; black: null, the green.</summary>
    public static ColorSRGB? TintOfLight(ColorLinear light)
    {
        float m = MathF.Max(light.R, MathF.Max(light.G, light.B));
        return m < 0.003f ? null : new ColorLinear(light.R / m, light.G / m, light.B / m).ToSRGB();
    }

    /// <summary>The palette for a tint (null: the green), made once per colour.</summary>
    private static Palette For(ColorSRGB? tint)
    {
        if (tint is not ColorSRGB c)
            return Green;

        int key = (c.R << 16) | (c.G << 8) | c.B;
        if (Palettes.TryGetValue(key, out Palette p))
            return p;

        if (Palettes.Count > 64)   // (a suit's colour scrolled through, a light's slid: never many kept)
            Palettes.Clear();
        return Palettes[key] = Make(c);
    }

    /// <summary>The beam from one world point to another this frame (t: seconds, for its waves), in a tint (the wielder's
    /// suit colour, TintOf; null: the green), its width times width (the Tractor Beam Turret's 1.4: its projectiles sheet
    /// row's beamWidth, to be seen at its longer reach).</summary>
    public static void Draw(UI3DSessionComponent ui, Vector3D fromWorld, Vector3D toWorld, double t, ColorSRGB? tint, float width = 1f, float fade = 1f) =>
        Beam(ui, fromWorld, toWorld, t, 1f, For(tint), true, true, width, fade);

    /// <summary>A shot's flash: the beam at a strength (0..1, fading), red-orange for a refused shot (to the grid it hit,
    /// with a hot point there), in the tint into the air for a shot at nothing.</summary>
    public static void Flash(UI3DSessionComponent ui, Vector3D fromWorld, Vector3D toWorld, double t, float strength, bool refused, ColorSRGB? tint, float width = 1f, float fade = 1f) =>
        Beam(ui, fromWorld, toWorld, t, strength, refused ? Refused : For(tint), false, refused, width, fade);

    private static void Beam(UI3DSessionComponent ui, Vector3D fromWorld, Vector3D toWorld, double t, float strength, Palette p, bool waves, bool ends, float width, float fade)
    {
        Vector3D camera = ui.CameraTransform;
        Vector3 a = (Vector3)(fromWorld - camera);
        Vector3 b = (Vector3)(toWorld - camera);
        Vector3 along = b - a;
        float length = along.Length();
        if (length < 0.05f)
            return;

        Vector3 way = along / length;
        // the beam: out of the eye as a thin neon line, its core widening over its first 0.8 m, its glow opening out and
        // it brightening over its first 2.5 m (pieces closer together at the eye), even along its length (one piece), and
        // where it meets a grid narrowing again over its last 0.8 m (a few pieces, v5b)
        Shape s = new(length, ends);
        float m0 = 0f, f0 = s.B(0f) * strength, w0 = s.W(0f) * width, h0 = s.H(0f) * fade;
        for (int i = 1; i <= StartPieces + 1 + EndPieces; i++)
        {
            float k = i / (float)StartPieces;
            float m1 = i <= StartPieces ? s.Start * k * k                                   // (the eye's start)
                : i == StartPieces + 1 ? length - s.End                                   // (the even length)
                : length - s.End + s.End * (i - StartPieces - 1) / EndPieces;             // (the grid's end)
            if (m1 <= m0)
                continue;

            float f1 = s.B(m1) * strength, w1 = s.W(m1) * width, h1 = s.H(m1) * fade;
            Piece(ui, a, way, m0, m1, f0, f1, w0, w1, h0, h1, p.Bands);
            m0 = m1;
            f0 = f1;
            w0 = w1;
            h0 = h1;
        }

        if (!waves)
        {
            if (ends)
                Glow(ui, b, GripGlow * 1.3f * width, strength, p);
            return;   // (a flash: no waves)
        }
        // the gravity waves running down it, gun to grid
        double newest = Math.Floor(t / WaveEvery);
        float half = MathF.Max(0.15f, WaveLength * length * 0.5f);
        for (int j = 0; j < 3; j++)
        {
            double age = (t - (newest - j) * WaveEvery) / WaveLife;
            if (age < 0 || age >= 1)
                continue;

            float centre = (float)(0.03 + 0.94 * age) * length;
            float bright = WaveBrightness((float)age) * s.B(centre) * strength;
            float start = MathF.Max(0f, centre - half);
            float end = MathF.Min(length, centre + half);
            Piece(ui, a, way, start, centre, 0f, bright, s.W(start) * width, s.W(centre) * width, s.H(start) * fade, s.H(centre) * fade, p.Waves);
            Piece(ui, a, way, centre, end, bright, 0f, s.W(centre) * width, s.W(end) * width, s.H(centre) * fade, s.H(end) * fade, p.Waves);
        }

        // a spark where it holds (v5b's: the welder's sparks fly round it), and the eye's own at the barrel's tip
        if (ends)
            Glow(ui, b, GripGlow * width, 0.8f * strength, p);
        Glow(ui, a, EyeSpark * width, EyeSparkBright * strength, p);
    }

    /// <summary>The beam's shape along its length, at m metres from the eye: its width, its brightness and its glow's
    /// reach beyond its core, each of its full.</summary>
    private readonly struct Shape
    {
        private readonly float _length, _taper, _halo;
        public readonly float Start, End;   // (m: the eye's start, drawn in StartPieces; the grid's end, in EndPieces)

        public Shape(float length, bool ends)
        {
            _length = length;
            _taper = MathF.Min(Taper, length * 0.4f);
            _halo = MathF.Min(HaloTaper, length * 0.4f);
            Start = MathF.Max(_taper, _halo);
            End = ends ? MathF.Min(EndTaper, length * 0.4f) : 0f;
        }

        /// <summary>Its width: TaperTip at the eye, widening fast at first and easing into its full width at the taper's
        /// end (a rounded point), and narrowing to EndTip over the grid's end.</summary>
        public float W(float m)
        {
            float w = 1f;
            if (_taper > 1e-4f && m < _taper)
            {
                float x = MathF.Max(0f, m) / _taper;
                w = TaperTip + (1f - TaperTip) * (1f - (1f - x) * (1f - x));
            }

            float d = _length - m;
            if (End <= 1e-4f || d >= End)
                return w;

            float y = MathF.Max(0f, d) / End;   // (1 where the grid's end starts, 0 at the grid)
            return w * (EndTip + (1f - EndTip) * (1f - (1f - y) * (1f - y)));
        }

        /// <summary>Its brightness: TipBright at the eye, full where its glow has opened out, a little dimmer at the grid
        /// (EndBright).</summary>
        public float B(float m)
        {
            float f = _halo <= 1e-4f ? 1f : TipBright + (1f - TipBright) * Smooth(m / _halo);
            float d = _length - m;
            if (End <= 1e-4f || d >= End)
                return f;

            return f * (EndBright + (1f - EndBright) * Smooth(MathF.Max(0f, d) / End));
        }

        /// <summary>Its glow's reach beyond the core: HaloTip at the eye, opening out smoothly to all of it.</summary>
        public float H(float m) => _halo <= 1e-4f ? 1f : HaloTip + (1f - HaloTip) * Smooth(m / _halo);
    }

    /// <summary>A length of the beam (from m0 to m1 metres along it) in its cross-section's bands, both sides of its
    /// middle, faded by f0 at its start and f1 at its end, its widths times w0 at its start and w1 at its end, its glow
    /// beyond the core drawn in to h0 at its start and h1 at its end (Off).</summary>
    private static void Piece(UI3DSessionComponent ui, Vector3 a, Vector3 way, float m0, float m1, float f0, float f1, float w0, float w1, float h0, float h1, ColorSRGB[] bands)
    {
        if (m1 - m0 < 1e-4f || (f0 <= 0f && f1 <= 0f))
            return;

        Vector3 p0 = a + way * m0;
        Vector3 p1 = a + way * m1;
        Vector3 s0 = Side(p0, way);
        Vector3 s1 = Side(p1, way);
        for (int i = 0; i + 1 < Offsets.Length; i++)
        {
            ColorSRGB in0 = Faded(bands[i], f0), in1 = Faded(bands[i], f1);
            ColorSRGB out0 = Faded(bands[i + 1], f0), out1 = Faded(bands[i + 1], f1);
            float o0 = Off(i, h0) * w0, n0 = Off(i + 1, h0) * w0, o1 = Off(i, h1) * w1, n1 = Off(i + 1, h1) * w1;
            Quad(ui, p0 + s0 * o0, in0, p1 + s1 * o1, in1, p1 + s1 * n1, out1, p0 + s0 * n0, out0);
            Quad(ui, p0 - s0 * n0, out0, p1 - s1 * n1, out1, p1 - s1 * o1, in1, p0 - s0 * o0, in0);
        }
    }

    /// <summary>A quad with a colour at each corner and every corner's texture spot the middle (no outline).</summary>
    private static void Quad(UI3DSessionComponent ui, Vector3 p0, ColorSRGB c0, Vector3 p1, ColorSRGB c1, Vector3 p2, ColorSRGB c2, Vector3 p3, ColorSRGB c3)
    {
        ui.DrawQuad(p0, c0, Middle, Vector2.One, p1, c1, Middle, Vector2.One, p2, c2, Middle, Vector2.One, p3, c3, Middle, Vector2.One, 1f, Depth);
    }

    /// <summary>0..1, smoothly.</summary>
    private static float Smooth(float x)
    {
        x = Math.Clamp(x, 0f, 1f);
        return x * x * (3f - 2f * x);
    }

    /// <summary>A wave's brightness over its life (up by 15 %, 0.8 at 80 %, out at the end).</summary>
    private static float WaveBrightness(float age) =>
        age < 0.15f ? age / 0.15f : age < 0.8f ? 1f - 0.2f * (age - 0.15f) / 0.65f : 0.8f * (1f - age) / 0.2f;

    /// <summary>Across the beam at a point, facing the camera (points are the camera's offsets).</summary>
    private static Vector3 Side(Vector3 p, Vector3 way)
    {
        Vector3 s = Vector3.Cross(way, p);
        float l = s.Length();
        return l > 1e-5f ? s / l : Vector3.Up;
    }

    /// <summary>A round hot point facing the camera: white-hot in the middle, the palette's glow a quarter of the way
    /// out, clear at its rim (two rings of a fan), times a brightness.</summary>
    private static void Glow(UI3DSessionComponent ui, Vector3 centre, float radius, float bright, Palette p)
    {
        Vector3 toCamera = -centre;
        float l = toCamera.Length();
        if (l < 1e-4f)
            return;

        toCamera /= l;
        Vector3 u = Vector3.Normalize(Vector3.Cross(toCamera, MathF.Abs(toCamera.Y) < 0.9f ? Vector3.Up : Vector3.Right));
        Vector3 v = Vector3.Cross(toCamera, u);
        ColorSRGB hot = Faded(p.Hot, bright);
        ColorSRGB glow = Faded(p.Glow, bright);
        ColorSRGB rim = p.Rim;
        const int Spokes = 16;
        float inner = radius * 0.25f;
        Vector3 lastDir = u;
        for (int i = 1; i <= Spokes; i++)
        {
            float angle = i * MathF.PI * 2f / Spokes;
            Vector3 dir = u * MathF.Cos(angle) + v * MathF.Sin(angle);
            Quad(ui, centre, hot, centre + lastDir * inner, glow, centre + dir * inner, glow, centre, hot);
            Quad(ui, centre + lastDir * inner, glow, centre + lastDir * radius, rim, centre + dir * radius, rim, centre + dir * inner, glow);
            lastDir = dir;
        }
    }
}
