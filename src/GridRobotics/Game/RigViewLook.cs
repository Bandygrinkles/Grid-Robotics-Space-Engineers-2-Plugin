using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using GridRobotics.Core;
using Vector3 = Keen.VRage.Library.Mathematics.Vector3;

namespace GridRobotics.Game;

/// <summary>
/// The stage's Brightness and Background, and GK's Floor: beside Auto reset on the top bar, in every mode. Later that day:
/// the Grid toggle folded into "Background" (the stage's walls, its light setting and the lines; off, the grid floating in
/// space as the game shows it), and beside it "Floor" in GK (its floor on or off). The light itself and the lines in the
/// world: RigStageLook.cs. And GK's Freeze Grid: every part frozen or thawed at once, as Shift + B does.
/// </summary>
sealed partial class RigView
{
    RigBar _lookBar; TextBlock _lookText; Border _bgBtn, _floorBtn, _gkFreezeBtn;

    /// <summary>A slider's value as wide as the widest it shows and no wider, its words to the right. Measured in its own
    /// font once it is on the screen.</summary>
    static void FitValue(TextBlock t, params string[] widest)
    {
        t.TextAlignment = TextAlignment.Right;
        t.Margin = new Thickness(t.Margin.Left, t.Margin.Top, 2, t.Margin.Bottom);
        t.AttachedToVisualTree += (_, _) =>
        {
            try
            {
                var face = new Typeface(t.FontFamily, t.FontStyle, t.FontWeight);
                double w = 0;
                foreach (var s in widest)
                    w = Math.Max(w, new FormattedText(s, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, t.FontSize, null).WidthIncludingTrailingWhitespace);
                if (w > 0 && double.IsFinite(w)) t.Width = Math.Ceiling(w) + 1;
            }
            catch { }
        };
    }
    RigBar _camBar; TextBlock _camText; Border _orbitBtn;   // the view's Camera speed and Orbit Cam (RigViewFly.cs)
    bool _gkFloor = true;   // GK's floor on (sent with GkMore)
    readonly List<Vector3> _gridSegs = new();

    Control BuildBrightness()
    {
        RigStageLook.Load();
        _lookBar = NewBar(); _lookBar.Min = 0; _lookBar.Max = 1; _lookBar.Width = 130;
        _lookText = Txt("100%", 12); _lookText.Width = 48; FitValue(_lookText, "888%");
        void Show()
        {
            string t = $"{MathF.Pow(2f, RigStageLook.Ev) * 100f:0}%";
            if (_lookText.Text != t) _lookText.Text = t;
        }
        Action<double> set = x =>
        {
            // (-3 EV to +2 EV: 12% to 400% as bright; a tenth of a stop at a time)
            RigStageLook.Ev = MathF.Round((float)(-3.0 + 5.0 * Math.Clamp(x, 0, 1)) * 10f) / 10f;
            RigStageLook.Changed();
            Show();
        };
        _lookBar.Value = Math.Clamp((RigStageLook.Ev + 3.0) / 5.0, 0, 1);
        Show();
        _lookBar.Changed = set;
        _lookBar.CtrlClick = _lookBar.RightClick = () => NumBegin("the stage's brightness (100: as the game shows it)", 12f, 400f, "0", "%", v =>
        {
            double x = Math.Clamp((Math.Log2(Math.Max(1.0, v) / 100.0) + 3.0) / 5.0, 0, 1);
            _lookBar.Value = x; _lookBar.InvalidateVisual(); set(x);
        });
        return new Border { Background = _btn, CornerRadius = new CornerRadius(3), Padding = new Thickness(6, 0), Margin = new Thickness(2), Child = Row(Txt("Brightness", 12), _lookBar, _lookText) };
    }

    Control BuildBackgroundBtn()
    {
        RigStageLook.Load();
        _bgBtn = Btn(RigStageLook.BackOn ? "Background: on" : "Background: off", () =>
        {
            RigStageLook.BackOn = !RigStageLook.BackOn;
            RigStageLook.Changed();
            ModLog.Write(RigStageLook.BackOn ? "rig editor: Background on: the stage's black walls, its light setting and the ground's lines" : "rig editor: Background off: the stage shows the world's own sky and sun, no walls or lines");
            Say(RigStageLook.BackOn ? "Background: on. The stage's dark walls, its light setting and the ground's lines (the square under a mech in FK and IK, the floor's lines in GK)."
                                    : "Background: off. The grid floats in space as the game shows it: the world's sky and sun, no lines. The stage is kept clear of asteroids.");
        });
        return _bgBtn;
    }

    /// <summary>The view's Camera speed: how fast its keys fly and roll the view (and the wheel moves it with Orbit Cam
    /// off), 5% to 300%. Beside Background (FK, IK) and Floor (GK), where
    Control BuildCamSpeed()
    {
        RigStageLook.Load();
        _camBar = NewBar(); _camBar.Min = 0; _camBar.Max = 1; _camBar.Width = 90;
        _camText = Txt("100%", 12); _camText.Width = 40; FitValue(_camText, "888%");
        static double At(float v) => Math.Clamp(MathF.Log(Math.Clamp(v, 0.05f, 3f) / 0.05f) / MathF.Log(60f), 0, 1);
        void Show()
        {
            string t = $"{RigStageLook.CamSpeed * 100f:0}%";
            if (_camText.Text != t) _camText.Text = t;
        }
        Action<double> set = x =>
        {
            // (5% to 300%, finer at the slow end: a twentieth of the way along is 1.2 times as fast)
            float v = 0.05f * MathF.Pow(60f, (float)Math.Clamp(x, 0, 1));
            RigStageLook.CamSpeed = v < 0.2f ? MathF.Round(v * 100f) / 100f : MathF.Round(v * 20f) / 20f;
            RigStageLook.Changed();
            Show();
        };
        _camBar.Value = At(RigStageLook.CamSpeed);
        Show();
        _camBar.Changed = set;
        _camBar.CtrlClick = _camBar.RightClick = () => NumBegin("the camera's speed (100: as it was)", 5f, 300f, "0", "%", v =>
        {
            RigStageLook.CamSpeed = Math.Clamp(v / 100f, 0.05f, 3f);
            _camBar.Value = At(RigStageLook.CamSpeed); _camBar.InvalidateVisual();
            RigStageLook.Changed();
            Show();
        });
        return new Border { Background = _btn, CornerRadius = new CornerRadius(3), Padding = new Thickness(6, 0), Margin = new Thickness(2), Child = Row(Txt("Camera speed", 12), _camBar, _camText) };
    }

    /// <summary>Orbit Cam: off, a drag on empty space (or a right-drag) turns the view where it stands, and the wheel moves
    /// it forward and back; its keys fly it either way.</summary>
    Control BuildOrbitBtn()
    {
        RigStageLook.Load();
        _orbitBtn = Btn(RigStageLook.OrbitCam ? "Orbit Cam: on" : "Orbit Cam: off", () =>
        {
            RigStageLook.OrbitCam = !RigStageLook.OrbitCam;
            RigStageLook.Changed();
            Say(RigStageLook.OrbitCam ? "Orbit Cam: on. Dragging on empty space (or right-dragging) turns the view about the place it looks at; the wheel zooms."
                                      : $"Orbit Cam: off. Dragging on empty space (or right-dragging) turns the view where it stands, as the spectator camera does; the wheel moves it forward and back. {RigHotkeys.Text("cam_fwd")}, {RigHotkeys.Text("cam_left")}, {RigHotkeys.Text("cam_back")}, {RigHotkeys.Text("cam_right")} fly it, {RigHotkeys.Text("cam_up")} and {RigHotkeys.Text("cam_down")} up and down, {RigHotkeys.Text("cam_roll_left")} and {RigHotkeys.Text("cam_roll_right")} roll it.");
        });
        return _orbitBtn;
    }

    /// <summary>GK's Floor: off, the floor and the blocks on it are taken away; nothing stops the copy falling (0 g floats
    /// it).</summary>
    Control BuildFloorBtn()
    {
        _floorBtn = Btn("Floor: on", () =>
        {
            _gkFloor = !_gkFloor;
            _gkRealSetAt = 0;   // (told to GK's copy at once)
            Say(_gkFloor ? "Floor: on. GK's floor is under the copy again, with the blocks you built on it."
                         : "Floor: off. GK's floor and its blocks are taken away: nothing stops the copy falling (set gravity to 0 g to float it).");
        });
        _floorBtn.IsVisible = false;   // (GK only)
        return _floorBtn;
    }

    /// <summary>Each refresh: the Background, Floor and Freeze Grid buttons as they stand.</summary>
    void LookTick()
    {
        if (_bgBtn != null)
        {
            string t = RigStageLook.BackOn ? "Background: on" : "Background: off";
            if (((TextBlock)_bgBtn.Child).Text != t) ((TextBlock)_bgBtn.Child).Text = t;
            var bg = RigStageLook.BackOn ? _btnOn : _btn;
            if (!ReferenceEquals(_bgBtn.Background, bg)) _bgBtn.Background = bg;
        }
        if (_floorBtn != null)
        {
            bool show = _gkOn;   // (a regular grid has its floor too, under its lowest point)
            if (_floorBtn.IsVisible != show) _floorBtn.IsVisible = show;
            string t = _gkFloor ? "Floor: on" : "Floor: off";
            if (((TextBlock)_floorBtn.Child).Text != t) ((TextBlock)_floorBtn.Child).Text = t;
            var bg = _gkFloor ? _btnOn : _btn;
            if (!ReferenceEquals(_floorBtn.Background, bg)) _floorBtn.Background = bg;
        }
        if (_orbitBtn != null)
        {
            string t = RigStageLook.OrbitCam ? "Orbit Cam: on" : "Orbit Cam: off";
            if (((TextBlock)_orbitBtn.Child).Text != t) ((TextBlock)_orbitBtn.Child).Text = t;
            var bg = RigStageLook.OrbitCam ? _btnOn : _btn;
            if (!ReferenceEquals(_orbitBtn.Background, bg)) _orbitBtn.Background = bg;
        }
        if (_gkFreezeBtn != null && _gkOn)
        {
            bool all = GkAllFrozen();
            string t = all ? "Freeze Grid: on" : "Freeze Grid: off";
            if (((TextBlock)_gkFreezeBtn.Child).Text != t) ((TextBlock)_gkFreezeBtn.Child).Text = t;
            var bg = all ? _btnOn : _btn;
            if (!ReferenceEquals(_gkFreezeBtn.Background, bg)) _gkFreezeBtn.Background = bg;
        }
    }

    /// <summary>A ground line, in the editor's pose space: on the stage itself (depth-tested) while its picture shows, else
    /// drawn over the picture as before (depthCheck: one behind the view left out).</summary>
    void GridLine(DrawingContext c, Vector3 a, Vector3 b, bool depthCheck)
    {
        if (RigStageLook.Lines3D && RigStage.CamOn) { _gridSegs.Add(a); _gridSegs.Add(b); return; }
        if (depthCheck && (Depth(a) < 0.3f || Depth(b) < 0.3f)) return;
        c.DrawLine(_groundPen, Proj(a), Proj(b));
    }

    /// <summary>This picture's ground lines told to the stage (none: no lines there a moment later).</summary>
    void GridPublish()
    {
        RigStageLook.Want = _gridSegs.Count >= 2 ? new RigStageLook.Lines { Pts = _gridSegs.ToArray(), Until = Environment.TickCount64 + 400 } : null;
    }

    // ---- GK's Freeze Grid ----
    bool GkAllFrozen()
    {
        if (_mech == null || _gkFrozen == null || _gkFrozen.Length != _mech.Parts.Length) return false;
        bool any = false;
        for (int i = 0; i < _gkFrozen.Length; i++)
        {
            if (_mech.Parts[i].Gone) continue;
            if (!_gkFrozen[i]) return false;
            any = true;
        }
        return any;
    }

    void GkFreezeGrid()
    {
        if (_mech == null) return;
        GkFrozenNow();
        bool to = !GkAllFrozen();
        for (int i = 0; i < _gkFrozen.Length; i++) _gkFrozen[i] = to && !_mech.Parts[i].Gone;
        _gkRealSetAt = 0; _listsSig = "";
        Say(to ? "Freeze Grid: on. Every part stays exactly where it is: nothing moves or can be dragged until it is off. Its holds are as they were."
               : "Freeze Grid: off. Every part is thawed.");
    }
}
