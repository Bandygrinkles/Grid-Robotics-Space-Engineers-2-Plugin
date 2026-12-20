using System;
using System.Globalization;
using System.IO;
using Keen.VRage.Core;
using Keen.VRage.Core.Render;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Render.Contracts;
using Keen.VRage.Render.EngineComponents;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// How the editor's stage looks.
///
/// Its light: the game's eye adaptation sets the exposure from how bright the picture is, leaving out only its darkest
/// quarter (PostProcessSettings.HistogramFilterMin, 25%). On the stage most of the picture is the black backdrop, so the
/// exposure went up as in a dark room and the sunlit grid came out washed out. While the stage's view is up, more of the
/// dark is left out of that measure (rig_stage_histogram_min, 70%: the grid and its floor set the exposure, the backdrop
/// barely counts), and the Brightness slider is the game's own exposure compensation (LuminanceExposure, in EV: night
/// vision changes these settings the same way). The game's own values are put back the moment the stage's view is down
/// (one the game set meanwhile is kept).
///
/// Its grid: the ground's lines (the square under a mech in FK and IK, GK's floor lines) drawn in the world on the stage,
/// depth-tested (a mesh builder of the game's 3D UI kind: the debug kind draws only with the game's debug drawing on), so
/// what stands in front of them hides them; before, they were drawn over the picture, through the grid. Where they can't
/// be made, the editor draws them over the picture as before.
///
/// Its Background: on, the stage's black walls (RigStage), the exposure measure above and the ground's lines; off, none of
/// them: the world's sky, sun and light as the game shows them (Brightness still applies). Brightness and Background, and
/// the editor's Camera speed and Orbit Cam, are kept for the next session (editor_view.txt).
/// </summary>
static class RigStageLook
{
    /// <summary>The ground's lines as the editor wants them: pairs of points in its pose space, until a moment.</summary>
    internal sealed class Lines { public Vector3[] Pts = Array.Empty<Vector3>(); public long Until; }

    internal static volatile Lines Want;            // from the editor, each picture it draws
    internal static volatile bool Lines3D = true;   // drawn in the world (false: the editor draws them over the picture)
    internal static volatile bool BackOn = true;    // Background: the black walls, the exposure measure for them, the ground's lines
    internal static volatile float Ev;              // the Brightness slider, in EV (0: as the game would show it)
    internal static volatile float CamSpeed = 1f;   // the editor's Camera speed (1: as before); RigViewFly.cs
    internal static volatile bool OrbitCam = true;  // the editor's Orbit Cam (off: the view turns where it stands); RigViewFly.cs
    internal static volatile float DragStrength = 1f;   // GK's Drag strength (1: as before): how hard a dragged part is brought to the mouse; RigViewGk2.cs

    // ---- kept between sessions ----
    static string PrefsFile => Path.Combine(ModLog.DataDir, "editor_view.txt");
    static bool _loaded; static long _saveAt = -1;

    internal static void Load()
    {
        if (_loaded) return;
        _loaded = true;
        try
        {
            if (!Tuning.B("rig_grid_3d", true)) Lines3D = false;
            if (!File.Exists(PrefsFile)) return;
            foreach (var line in File.ReadAllLines(PrefsFile))
            {
                int at = line.IndexOf('=');
                if (at <= 0) continue;
                string k = line[..at].Trim(), v = line[(at + 1)..].Trim();
                if (k == "brightness_ev" && float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out float ev) && float.IsFinite(ev)) Ev = Math.Clamp(ev, -3f, 2f);
                else if (k == "background") BackOn = v != "0" && !v.Equals("off", StringComparison.OrdinalIgnoreCase);
                else if (k == "camera_speed" && float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out float cs) && float.IsFinite(cs)) CamSpeed = Math.Clamp(cs, 0.05f, 3f);
                else if (k == "orbit_cam") OrbitCam = v != "0" && !v.Equals("off", StringComparison.OrdinalIgnoreCase);
                else if (k == "drag_strength" && float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out float ds) && float.IsFinite(ds)) DragStrength = Math.Clamp(ds, 0.1f, 10f);
            }
        }
        catch (Exception e) { ModLog.Error("rig editor: reading editor_view.txt", e); }
    }

    /// <summary>Brightness or Background changed (the UI): kept a moment later.</summary>
    internal static void Changed() => _saveAt = Environment.TickCount64 + 600;

    static void SaveIfDue(long now)
    {
        if (_saveAt < 0 || now < _saveAt) return;
        _saveAt = -1;
        try
        {
            Directory.CreateDirectory(ModLog.DataDir);
            File.WriteAllText(PrefsFile, string.Create(CultureInfo.InvariantCulture, $"brightness_ev={Ev:0.0#}\nbackground={(BackOn ? 1 : 0)}\ncamera_speed={CamSpeed:0.0##}\norbit_cam={(OrbitCam ? 1 : 0)}\ndrag_strength={DragStrength:0.0##}\n"));
        }
        catch (Exception e) { ModLog.Error("rig editor: saving editor_view.txt", e); }
    }

    /// <summary>The client's frame: the stage's light while its view is up (the game's own back once it is down), and its
    /// grid's lines.</summary>
    internal static void RenderTick()
    {
        long now = Environment.TickCount64;
        SaveIfDue(now);
        bool stage = RigStage.CamOn;
        try { Light(stage, BackOn); }
        catch (Exception e) { if (!_lightErr) { _lightErr = true; ModLog.Error("rig editor: the stage's brightness (the game's own stays)", e); } }
        try { Grid(stage, now); }
        catch (Exception e) { GridFail("drawing them", e); }
    }

    /// <summary>The world closed: the game's own light settings back, the lines taken down.</summary>
    internal static void Forget()
    {
        try { Light(false, false); } catch { }
        // (its lines and their root go with the world's renderer, as the stage's backdrop does: RigStage.Forget. Disposed
        // now they would be committed to a renderer on its way out)
        _gridUp = false; _drawn = false; _mb = null; _root = default; Want = null;
        _lightOn = false; _setEv = float.NaN; _setMin = float.NaN;
    }

    // ================= its light =================
    static bool _lightOn, _lightErr, _lightLogged;
    static float _baseEv, _baseMin, _setEv = float.NaN, _setMin = float.NaN, _loggedEv = float.NaN; static bool _loggedBack;

    static void Light(bool on, bool back)
    {
        if (_lightErr || (!on && !_lightOn)) return;
        var rs = World.Render?.GetSettings();
        if (rs == null) return;
        var pp = rs.PostProcessSettings;
        if (on)
        {
            // (the game's own values: as they were when the stage's view came up, or as the game set them since)
            if (!_lightOn || pp.LuminanceExposure != _setEv) _baseEv = pp.LuminanceExposure;
            if (!_lightOn || pp.HistogramFilterMin != _setMin) _baseMin = pp.HistogramFilterMin;
            _lightOn = true;
            float ev = Math.Clamp(_baseEv + Ev, -5f, 5f);
            // (the black walls left out of the measure; with the Background off the game's own measure, the sky as it shows it)
            float min = back ? Math.Clamp(MathF.Max(_baseMin, Tuning.F("rig_stage_histogram_min", 70f)), 0f, MathF.Max(0f, pp.HistogramFilterMax - 2f)) : _baseMin;
            if (pp.LuminanceExposure != ev || pp.HistogramFilterMin != min)
            {
                pp.LuminanceExposure = ev; pp.HistogramFilterMin = min;
                rs.PostProcessSettings = pp;
            }
            _setEv = ev; _setMin = min;
            if (!_lightLogged || (Ev != _loggedEv && MathF.Abs(Ev - _loggedEv) >= 0.5f) || back != _loggedBack)
            {
                _lightLogged = true; _loggedEv = Ev; _loggedBack = back;
                ModLog.Write(back ? $"rig editor: on its stage the game's exposure leaves out the darker {min:0}% of the picture (the black backdrop; the game's own {_baseMin:0}%), Brightness {Ev:+0.0;-0.0;0} EV ({MathF.Pow(2f, Ev) * 100f:0}%); the game's own come back when the stage's view is down"
                                  : $"rig editor: its stage's Background is off: the game's own exposure (the sky as the game shows it), Brightness {Ev:+0.0;-0.0;0} EV ({MathF.Pow(2f, Ev) * 100f:0}%)");
            }
            return;
        }
        if (!_lightOn) return;
        _lightOn = false;
        bool evOurs = pp.LuminanceExposure == _setEv, minOurs = pp.HistogramFilterMin == _setMin;
        if (evOurs || minOurs)
        {
            if (evOurs) pp.LuminanceExposure = _baseEv;
            if (minOurs) pp.HistogramFilterMin = _baseMin;
            rs.PostProcessSettings = pp;
        }
        _setEv = float.NaN; _setMin = float.NaN;
    }

    // ================= its grid =================
    static MeshBuilder _mb; static RootEntity _root; static bool _gridUp, _gridFailed, _gridLogged, _drawn; static long _gridShownAt;
    static readonly ColorSRGB LineColor = new(150, 172, 200, 210);

    static void Grid(bool on, long now)
    {
        if (_gridFailed) return;
        var want = Want; var st = RigStage.StageNow;
        bool draw = on && BackOn && Lines3D && want != null && now < want.Until && st != null && want.Pts.Length >= 2 && World.Render != null;
        if (!draw)
        {
            if (_gridUp && now - _gridShownAt > 1500) Down();                      // (a while unused: taken down)
            else if (_gridUp && _drawn) { _mb.Commit(); _drawn = false; }         // (an empty commit: the last lines go)
            return;
        }
        var o = st.At.Position;
        if (!_gridUp)
        {
            var factory = Singleton<VRageCore>.Instance?.Engine?.Get<DebugDrawClientEngineComponent>()?.RenderMeshBuilderFactory;
            if (factory == null) { GridFail("the game's line drawing isn't there", null); return; }
            var at = new WorldTransform(o);
            _root = World.Render.CreateRootEntity("Grid Robotics rig grid", in at);
            _mb = factory.CreateMeshBuilder(MeshBuilder.Type.UI3D, _root, 256, "Grid Robotics rig grid");
            _mb.DisableUpdateSupport(); _mb.DisableAABBComputing();
            _gridUp = true;
            if (!_gridLogged) { _gridLogged = true; ModLog.Write("rig editor: its ground's lines are drawn on the stage itself, depth-tested (what stands in front of them hides them)"); }
        }
        _root.UpdateTransform(new WorldTransform(o));
        _mb.SetPrimitiveOffset(o);
        var rot = st.At.Orientation;
        var lift = Vector3.Transform(new Vector3(0f, 0.03f, 0f), rot);   // (a hair over the floor's top: never in it)
        var pts = want.Pts;
        for (int i = 0; i + 1 < pts.Length; i += 2)
        {
            var a = o + (Vector3D)(Vector3.Transform(pts[i], rot) + lift);
            var b = o + (Vector3D)(Vector3.Transform(pts[i + 1], rot) + lift);
            _mb.AddLine(a, b, LineColor, true);
        }
        _mb.Commit();
        _drawn = true; _gridShownAt = now;
    }

    static void Down()
    {
        _gridUp = false; _drawn = false;
        try { _mb?.Dispose(); } catch { }
        try { _root.Dispose(); } catch { }
        _mb = null;
    }

    static void GridFail(string why, Exception e)
    {
        if (_gridFailed) return;
        _gridFailed = true; Lines3D = false;
        try { if (_gridUp) Down(); } catch { }
        if (e != null) ModLog.Error($"rig editor: its ground's lines on the stage ({why}): drawn over the picture instead", e);
        else ModLog.Write($"rig editor: its ground's lines can't be drawn on the stage ({why}): drawn over the picture instead");
    }
}
