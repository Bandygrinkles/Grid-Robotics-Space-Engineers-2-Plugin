using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// GK mode, parts frozen ("Freeze/Thaw Joint", "Limb", "All"), a dampener, and drags no faster than the part's drag
/// speed ("dragged and thrown in slow-motion").
/// </summary>
sealed partial class RigView
{
    bool[] _gkFrozen; float _gkDamp; RigBar _gkDampBar; TextBlock _gkDampText; Border _gkDampBox;
    RigBar _gkStrengthBar; TextBlock _gkStrengthText; Border _gkStrengthBox;

    bool GkIsFrozen(int part) => _gkFrozen != null && part >= 0 && part < _gkFrozen.Length && _gkFrozen[part];

    bool[] GkFrozenNow()
    {
        int n = _mech?.Parts.Length ?? 0;
        if (_gkFrozen == null || _gkFrozen.Length != n) _gkFrozen = new bool[n];
        return (bool[])_gkFrozen.Clone();
    }

    /// <summary>The fastest the part held may be brought (m/s): its drag speed (Block Options, or the slider for all).</summary>
    float GkDragMax()
    {
        if (_mech == null || _drag < 0 || _drag >= _mech.Parts.Length) return 40f;
        if (_rig.DragSpeed != null && _rig.DragSpeed.TryGetValue(_mech.Parts[_drag].Key, out float v)) return Math.Clamp(v, 0.01f, 40f);
        // (a part with no drag speed of its own, its torso above all, dragged with the whole mech free: the speed the
        // slider for all joints has)
        if (_allSpeedBar != null && _allSpeedBar.Value < 0.995)
        {
            double x = _allSpeedBar.Value;
            return Math.Clamp(MathF.Round(DragSpeedMax * (float)(x * x * x) * 100f) / 100f, 0.01f, 40f);
        }
        return 40f;
    }

    /// <summary>Frozen or thawed: 0 the picked part, 1 its limb, 2 everything.</summary>
    void GkFreeze(int what)
    {
        if (_mech == null) return;
        GkFrozenNow();
        int sel = _selPart >= 0 && _selPart < _mech.Parts.Length ? _selPart : -1;
        if (what == 2)
        {
            bool to = !_gkFrozen.Any(f => f);
            for (int i = 0; i < _gkFrozen.Length; i++) _gkFrozen[i] = to && !_mech.Parts[i].Gone;
            Say(to ? "Everything is frozen: nothing moves or can be dragged until it is thawed. Its holds are as they were." : "Everything is thawed.");
        }
        else if (sel < 0) { Say("Pick a part first (in the list, or on the picture)."); return; }
        else if (what == 0)
        {
            _gkFrozen[sel] = !_gkFrozen[sel];
            Say(_gkFrozen[sel] ? $"{Short(_mech.Parts[sel].Label)} is frozen: it stays exactly where it is and can't be dragged. What hangs from it still swings unless it is held or frozen too."
                               : $"{Short(_mech.Parts[sel].Label)} is thawed.");
        }
        else
        {
            bool to = !_gkFrozen[sel];
            if (sel == 0) _gkFrozen[0] = to;
            else foreach (int k in LimbOf(sel)) _gkFrozen[k] = to;
            Say(to ? "Its limb is frozen: none of it moves or can be dragged." : "Its limb is thawed.");
        }
        _gkRealSetAt = 0; _listsSig = "";
    }

    // ---- Loop Throw: a throw played again and again from where the grid was let go, as fast as it was thrown, every Throw
    // Loop Time seconds (up to 30); thrown again, the new throw loops. GridNpcGkLoop.cs ----
    bool _gkLoop; float _gkLoopTime = 5f; RigBar _gkLoopBar; TextBlock _gkLoopText;

    void GkLoopToggle()
    {
        _gkLoop = !_gkLoop;
        _gkRealSetAt = 0;   // (told to the copy at once)
        Say(_gkLoop ? $"Loop Throw: on. Throw a part: every {_gkLoopTime:0.#} s the throw starts over from where you let go, as fast as you threw it. Throw it again to change it."
                    : "Loop Throw: off. A throw plays once.");
    }

    Control BuildGkLoopTime()
    {
        _gkLoopBar = NewBar(); _gkLoopBar.Min = 0; _gkLoopBar.Max = 1; _gkLoopBar.Width = 64;
        _gkLoopText = Txt("5 s", 12); _gkLoopText.Width = 36; FitValue(_gkLoopText, "88.8 s");
        Action<double> set = x =>
        {
            // (half a second to 30; finer at the short end)
            _gkLoopTime = MathF.Round((0.5f + 29.5f * (float)(x * x)) * 10f) / 10f;
            string t = $"{_gkLoopTime:0.#} s";
            if (_gkLoopText.Text != t) _gkLoopText.Text = t;
            _gkRealSetAt = 0;
        };
        _gkLoopBar.Value = Math.Sqrt((5.0 - 0.5) / 29.5);
        _gkLoopBar.Changed = set;
        _gkLoopBar.CtrlClick = _gkLoopBar.RightClick = () => NumBegin("how long a throw plays before it starts over", 0.5f, 30f, "0.#", "s", v => { double x = Math.Sqrt(Math.Clamp((v - 0.5) / 29.5, 0, 1)); _gkLoopBar.Value = x; _gkLoopBar.InvalidateVisual(); set(x); });
        return new Border { Background = _btn, CornerRadius = new CornerRadius(3), Padding = new Thickness(6, 0), Margin = new Thickness(2), Child = Row(Txt("Throw Loop Time", 12), _gkLoopBar, _gkLoopText) };
    }

    Control BuildGkDamp()
    {
        _gkDampBar = NewBar(); _gkDampBar.Min = 0; _gkDampBar.Max = 1; _gkDampBar.Value = 0; _gkDampBar.Width = 130;
        _gkDampText = Txt("off", 12); _gkDampText.Width = 52; FitValue(_gkDampText, "off", "8.88x");
        Action<double> set = x =>
        {
            // (the game's own dampeners on the copy, at this strength: 1x as hard as its thrusters could brake it, up to 4x;
            // finer at the gentle end. GridNpcGkAir.cs)
            _gkDamp = (float)(4.0 * x * x);
            string t = _gkDamp < 0.01f ? "off" : $"{_gkDamp:0.0#}x";
            if (_gkDampText.Text != t) _gkDampText.Text = t;
            _gkRealSetAt = 0;
        };
        _gkDampBar.Changed = set;
        _gkDampBar.CtrlClick = _gkDampBar.RightClick = () => NumBegin("the dampeners' strength (1 = the game's own)", 0f, 4f, "0.0#", "x", v => { double x = Math.Sqrt(v / 4.0); _gkDampBar.Value = x; _gkDampBar.InvalidateVisual(); set(x); });
        _gkDampBox = new Border { Background = _btn, CornerRadius = new CornerRadius(3), Padding = new Thickness(6, 0), Margin = new Thickness(2), IsVisible = false, Child = Row(Txt("Dampener", 12), _gkDampBar, _gkDampText) };
        return _gkDampBox;
    }

    /// <summary>
    /// GK's Drag strength: how hard a dragged part is brought to the mouse, 0.1x to 10x (1x: as before), finer at the
    /// gentle end. It scales how fast the drag closes on the mouse and how much its speed may change each tick; the drag
    /// speed (the joints' drag speed slider) still caps it. Kept between sessions (editor_view.txt). At the right of the
    /// status line under the view, GK only.
    /// </summary>
    Control BuildGkStrength()
    {
        RigStageLook.Load();
        _gkStrengthBar = NewBar(); _gkStrengthBar.Min = 0; _gkStrengthBar.Max = 1; _gkStrengthBar.Width = 160;
        _gkStrengthText = Txt("1.0x", 12); _gkStrengthText.Width = 44; FitValue(_gkStrengthText, "10.0x", "0.10x");
        static double At(float v) => Math.Clamp(MathF.Log(Math.Clamp(v, 0.1f, 10f) / 0.1f) / MathF.Log(100f), 0, 1);
        void Show()
        {
            float s = RigStageLook.DragStrength;
            string t = s < 1f ? $"{s:0.0#}x" : $"{s:0.0}x";
            if (_gkStrengthText.Text != t) _gkStrengthText.Text = t;
        }
        Action<double> set = x =>
        {
            float v = 0.1f * MathF.Pow(100f, (float)Math.Clamp(x, 0, 1));
            RigStageLook.DragStrength = v < 1f ? MathF.Round(v * 100f) / 100f : MathF.Round(v * 10f) / 10f;
            RigStageLook.Changed();
            Show();
            _gkRealSetAt = 0;   // (told to the real copy at once)
        };
        _gkStrengthBar.Value = At(RigStageLook.DragStrength);
        Show();
        _gkStrengthBar.Changed = set;
        _gkStrengthBar.CtrlClick = _gkStrengthBar.RightClick = () => NumBegin("how hard a dragged part is brought to the mouse (1: as before)", 0.1f, 10f, "0.0#", "x", v =>
        {
            RigStageLook.DragStrength = Math.Clamp(v, 0.1f, 10f);
            _gkStrengthBar.Value = At(RigStageLook.DragStrength); _gkStrengthBar.InvalidateVisual();
            RigStageLook.Changed();
            Show();
            _gkRealSetAt = 0;
        });
        _gkStrengthBox = new Border { Background = _btn, CornerRadius = new CornerRadius(3), Padding = new Thickness(6, 0), Margin = new Thickness(8, 2, 0, 2), IsVisible = false,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Child = Row(Txt("Drag strength", 12), _gkStrengthBar, _gkStrengthText) };
        return _gkStrengthBox;
    }

    /// <summary>Each refresh: the dampener (and the Drag strength) show in GK mode only.</summary>
    void GkDampTick()
    {
        if (_gkDampBox != null && _gkDampBox.IsVisible != _gkOn) _gkDampBox.IsVisible = _gkOn;
        if (_gkStrengthBox != null && _gkStrengthBox.IsVisible != _gkOn) _gkStrengthBox.IsVisible = _gkOn;
        if (_speedBtn != null)
        {
            string t = _speedLimit ? "Speed limit: on" : "Speed limit: off";
            if (((TextBlock)_speedBtn.Child).Text != t) ((TextBlock)_speedBtn.Child).Text = t;
            var bg = _speedLimit ? _btnOn : _warn;
            if (!ReferenceEquals(_speedBtn.Background, bg)) _speedBtn.Background = bg;
        }
        if (_autoResetBtn != null)
        {
            if (_autoResetBtn.IsVisible != _gkOn) _autoResetBtn.IsVisible = _gkOn;
            string t = _gkAutoReset ? "Auto reset: on" : "Auto reset: off";
            if (((TextBlock)_autoResetBtn.Child).Text != t) ((TextBlock)_autoResetBtn.Child).Text = t;
            var bg = _gkAutoReset ? _btnOn : _btn;
            if (!ReferenceEquals(_autoResetBtn.Background, bg)) _autoResetBtn.Background = bg;
        }
        if (_swimBtn != null)
        {
            if (_swimBtn.IsVisible != _gkOn) _swimBtn.IsVisible = _gkOn;   // (beside the Speed limit, GK only)
            string t = _gkSwim ? "Swim: on" : "Swim: off";
            if (((TextBlock)_swimBtn.Child).Text != t) ((TextBlock)_swimBtn.Child).Text = t;
            var bg = _gkSwim ? _btnOn : _btn;
            if (!ReferenceEquals(_swimBtn.Background, bg)) _swimBtn.Background = bg;
        }
    }

    // ---- Swim: on, the copy is placed by the mod, off the physics; the part dragged leads and each part past it trails
    // on its joint (GridNpcGkSwim.cs) ----
    Border _swimBtn; bool _gkSwim;

    // ---- Auto reset: on (as it was), GK's copy is set back where it began when a part is pulled off its joint, a joint
    // tears, or it goes under the floor or far off; off, never by itself (Start over still does, and builds it again if a
    // joint has torn). Beside the Dampener, in GK only ----
    Border _autoResetBtn; bool _gkAutoReset = true;

    Control BuildAutoReset()
    {
        _autoResetBtn = Btn("Auto reset: on", () =>
        {
            _gkAutoReset = !_gkAutoReset;
            _gkRealSetAt = 0;   // (told to GK's copy at once)
            Say(_gkAutoReset ? "Auto reset: on. A part pulled off its joint, a torn joint, or the copy under the floor or far off sets it back where it began."
                             : "Auto reset: off. The copy is never set back by itself: a throw plays out wherever it lands. Start over sets it back (and builds it again if a joint has torn).");
        });
        _autoResetBtn.IsVisible = false;
        return _autoResetBtn;
    }

    Control BuildSwim()
    {
        _swimBtn = Btn("Swim: off", () =>
        {
            _gkSwim = !_gkSwim;
            _gkRealSetAt = 0;   // (told to GK's copy at once)
            Say(_gkSwim ? "Swim: on. Drag any part: the rest trail after it on their joints, as if dragged through water. Held parts (not the one dragged) and frozen parts anchor it; gravity and throws are off meanwhile."
                        : "Swim: off. The copy is the physics' again where it is.");
        });
        _swimBtn.IsVisible = false;   // (GK only: GkDampTick)
        return _swimBtn;
    }

    // ---- the speed limit: on, nothing in GK goes faster than the world lets a grid move; off, no limit. Constraints no
    // longer have a say in it ----
    Border _speedBtn; bool _speedLimit = true;

    Control BuildSpeedLimit()
    {
        _speedBtn = Btn("Speed limit: on", () =>
        {
            _speedLimit = !_speedLimit;
            _gkRealSetAt = 0;   // (told to GK's copy at once)
            Say(_speedLimit ? "Speed limit: on. In GK nothing goes faster than the world lets a grid move."
                            : "Speed limit: off. In GK things may go as fast as they are thrown (the floor still stops them).");
        });
        return _speedBtn;
    }
}
