using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// The rig editor's typed values, and its menus with a right click.
///
/// Typed values: Ctrl + click a number's - or + button, its slider, or the number itself, type it, Enter. It is typed
/// on the editor's status line (the game's theme has no text box of its own here: the keys are read as the editor's
/// hotkeys are). A name (a group's) is typed the same way.
/// </summary>
sealed partial class RigView
{
    const string NumId = "#num";
    string _numLabel, _numText = "", _numFmt = "0.##", _numUnit = ""; float _numLo, _numHi; Action<float> _numSet; Action<string> _nameSet;
    bool[] _numWas; long _numAt, _numSaidAt; bool _numName;

    static bool CtrlHeld => GridNpc.RigKeyDown(0x11);

    void NumBegin(string label, float lo, float hi, string fmt, string unit, Action<float> set)
    {
        TypeEnd();
        _typeId = NumId; _numName = false; _numLabel = label; _numLo = lo; _numHi = hi; _numFmt = fmt; _numUnit = unit; _numSet = set; _nameSet = null; _numText = "";
        NumArm();
    }

    void NameBegin(string label, string was, Action<string> set)
    {
        TypeEnd();
        _typeId = NumId; _numName = true; _numLabel = label; _numSet = null; _nameSet = set; _numText = was ?? "";
        NumArm();
    }

    void NumArm()
    {
        _numAt = Environment.TickCount64;
        _numWas = new bool[256];
        for (int vk = 8; vk < 255; vk++) _numWas[vk] = GridNpc.RigKeyDown(vk);
        NumSay();
    }

    void NumEnd()
    {
        _numSet = null; _nameSet = null;
        if (_typeId == NumId) _typeId = null;
    }

    void NumSay()
    {
        _numSaidAt = Environment.TickCount64;
        Say(_numName ? $"Type {_numLabel}: {_numText}_    (Enter keeps it, Esc leaves it as it was)"
                     : $"Type {_numLabel} ({_numLo.ToString(_numFmt)} to {_numHi.ToString(_numFmt)}{(_numUnit.Length > 0 ? " " + _numUnit : "")}): {_numText}_    (Enter sets it, Esc leaves it as it was)");
    }

    /// <summary>Each refresh while a value or a name is typed: the keys pressed since the last one.</summary>
    void NumTick(long now)
    {
        if (_numSet == null && _nameSet == null) return;
        if (_typeId != NumId) { _numSet = null; _nameSet = null; return; }   // (another value's typing took its place)
        if (now - _numAt > 30000) { NumEnd(); Say("Nothing typed for a while: left as it was."); return; }
        bool Pressed(int vk) { bool down = GridNpc.RigKeyDown(vk), was = _numWas[vk]; _numWas[vk] = down; return down && !was; }
        bool changed = false;
        if (_numName)
        {
            bool shift = GridNpc.RigKeyDown(0x10);
            for (int vk = 0x41; vk <= 0x5A; vk++) if (Pressed(vk) && _numText.Length < 16) { _numText += (char)(shift ? vk : vk + 32); changed = true; }
            for (int d = 0; d <= 9; d++) if ((Pressed(0x30 + d) | Pressed(0x60 + d)) && _numText.Length < 16) { _numText += (char)('0' + d); changed = true; }
            if (Pressed(0x20) && _numText.Length is > 0 and < 16) { _numText += ' '; changed = true; }
            if ((Pressed(0xBD) | Pressed(0x6D)) && _numText.Length < 16) { _numText += '-'; changed = true; }
        }
        else
            foreach (var (vk, ch) in TypeKeys)
            {
                if (!Pressed(vk)) continue;
                if (ch == '-') { if (_numText.Length == 0) _numText = "-"; }
                else if (ch == '.') { if (!_numText.Contains('.')) _numText += "."; }
                else if (_numText.Length < 12) _numText += ch;
                changed = true;
            }
        if (Pressed(0x08) && _numText.Length > 0) { _numText = _numText[..^1]; changed = true; }
        if (Pressed(0x1B)) { NumEnd(); Say("Left as it was."); return; }
        if (Pressed(0x0D))
        {
            var set = _numSet; var name = _nameSet; string text = _numText.Trim(), label = _numLabel; float lo = _numLo, hi = _numHi; string fmt = _numFmt, unit = _numUnit;
            NumEnd();
            try
            {
                if (name != null) name(text);
                else if (float.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float v))
                {
                    float to = Math.Clamp(v, lo, hi);
                    Say(to != v ? $"{label}: {to.ToString(fmt)} {unit} (as far as it goes)." : $"{label}: {to.ToString(fmt)} {unit}.");
                    set(to);
                }
                else Say("That isn't a number: left as it was.");
            }
            catch (Exception e) { ModLog.Error("rig editor: a typed value", e); }
            return;
        }
        if (changed) _numAt = now;
        if (changed || now - _numSaidAt > 2000) NumSay();
    }

    /// <summary>A button's click that types the value instead with Ctrl held.</summary>
    Action Typed(Action plain, string label, float lo, float hi, string fmt, string unit, Action<float> set)
        => () => { if (CtrlHeld) NumBegin(label, lo, hi, fmt, unit, set); else plain(); };

    /// <summary>A number shown as text: clicked (with Ctrl or without), it is typed.</summary>
    void TypeOn(TextBlock text, string label, float lo, float hi, string fmt, string unit, Action<float> set)
    {
        text.Background = Brushes.Transparent;   // (so the whole of it takes the click)
        text.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            try { NumBegin(label, lo, hi, fmt, unit, set); } catch (Exception ex) { ModLog.Error("rig editor: a value typed", ex); }
        };
    }

    /// <summary>A stepper (label, -, value, +) whose value can be typed too: Ctrl + click - or +, or click the value.</summary>
    Control Stepper(string label, string value, Action minus, Action plus, float lo, float hi, string fmt, string unit, Action<float> set)
    {
        var name = Txt(label, 12); name.Width = 170; name.VerticalAlignment = VerticalAlignment.Center;
        var val = Txt(value, 12); val.Width = 84; val.VerticalAlignment = VerticalAlignment.Center; val.TextAlignment = Avalonia.Media.TextAlignment.Center;
        string what = label.Trim();
        TypeOn(val, what, lo, hi, fmt, unit, set);
        var m = Btn("-", Typed(minus, what, lo, hi, fmt, unit, set)); var p = Btn("+", Typed(plus, what, lo, hi, fmt, unit, set));
        ((TextBlock)m.Child).FontSize = 12; ((TextBlock)p.Child).FontSize = 12; m.Padding = new Thickness(8, 1); p.Padding = new Thickness(8, 1);
        return Row(name, m, val, p);
    }

    // ================= a menu whose rows have a right click too =================
    /// <summary>The editor's small menu, each row with what a left click does and (or null) what a right click does.</summary>
    void MenuEx(Control anchor, Point at, string hint, params (string Text, Action Left, Action Right)[] items)
    {
        CloseMenu();
        if (_overlay == null) return;
        Point p;
        try { p = anchor.TranslatePoint(at, _overlay) ?? new Point(60, 60); } catch { p = new Point(60, 60); }
        var list = new StackPanel { MinWidth = 230 };
        foreach (var (text, left, right) in items)
        {
            var b = new Border
            {
                Background = _btn, CornerRadius = new CornerRadius(3), Padding = new Thickness(8, 4), Margin = new Thickness(2), HorizontalAlignment = HorizontalAlignment.Stretch,
                Child = new TextBlock { Text = text, Foreground = _fg, FontSize = 13, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center },
            };
            b.PointerPressed += (_, e) =>
            {
                e.Handled = true;
                bool rightDown = e.GetCurrentPoint(b).Properties.IsRightButtonPressed;
                CloseMenu();
                try { if (rightDown) { if (right != null) right(); } else left?.Invoke(); } catch (Exception ex) { ModLog.Error($"rig editor: '{text}'", ex); }
            };
            list.Children.Add(b);
        }
        if (!string.IsNullOrEmpty(hint)) list.Children.Add(Txt(hint, 11, _dim, wrap: true));
        _menu = new Border { Background = _menuBg, BorderBrush = _fill, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(4), MaxWidth = 320, Child = list };
        double w = 320, h = 14 + items.Length * 36 + (string.IsNullOrEmpty(hint) ? 0 : 40);
        Canvas.SetLeft(_menu, Math.Clamp(p.X - 8, 4, Math.Max(4, Bounds.Width - w - 4)));
        Canvas.SetTop(_menu, Math.Clamp(p.Y + 8, 4, Math.Max(4, Bounds.Height - h - 4)));
        _overlay.Children.Add(_menu);
    }
}
