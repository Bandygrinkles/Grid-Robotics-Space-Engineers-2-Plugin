using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// A clip's time in the rig editor, with its keys on it. A static key is a solid bar: a left press on it goes to it. A
/// loose key is a hollow, wider one: a left press on it takes hold of it, and it goes along the time with the mouse (past
/// other keys too). A left press off the keys, dragged, moves through the clip's time. A right press on a key, or off them,
/// asks for its menu. What each does is the editor's (RigView): this only draws and says what was pressed.
/// </summary>
sealed class RigTimeline : Control
{
    public float Length = 1f, Time;
    public float LoopFrom, LoopTo;            // its clip's own loop points (both 0: none)
    // split: the keys above, their sub-keys' marks below (each: its key's time, how many, which one is picked or -1)
    public bool Split; public IReadOnlyList<(float T, int Count, int Picked)> SubMarks; public Action<float, Point> SubMenu;
    double KeysH => Split ? Top + (Bounds.Height - Top) * 0.56 : Bounds.Height;   // (the keys' lane under the tabs)
    public int MaxKeys = 64; public bool Big;  // the large time bar under the editor: every key, wider, with a mark each second
    public IReadOnlyList<float> Keys; public IReadOnlyList<bool> Loose;
    public IBrush Track, Fill, Head, KeyStatic, KeyLoose, KeyHeld;
    public Action<float> Scrub;               // the time picked (a left press or drag off the keys, or on a static key)
    public Func<int, bool> GrabKey;           // a left press on a key: is it taken hold of (a loose one)?
    public Func<int, float, int> MoveKey;     // the key held, dragged to a time: its place among the keys now
    public Action DropKey;                    // let go
    public Action<int, Point> KeyMenu;        // a right press on a key (where: in this control)
    public Action<float, Point> BarMenu;      // a right press off the keys (the time there)
    int _held = -1; bool _scrub;
    // sections: the clip in equal stretches, each a tab along the top; a closed one is a narrow stub and its keys are out
    // of the way, the open ones share the rest of the width
    public int Sections = 1; public HashSet<int> Closed; public Action<int> ToggleSection;
    const double Stub = 14, TabH = 8;
    double Top => Sections > 1 ? TabH : 0;
    float SecLen => Length / Math.Max(1, Sections);
    bool IsClosed(int s) => Sections > 1 && Closed != null && Closed.Contains(s);
    int SecOf(float t) => Sections > 1 ? Math.Clamp((int)(t / Math.Max(1e-4f, SecLen)), 0, Sections - 1) : 0;
    int ClosedCount { get { if (Sections <= 1 || Closed == null) return 0; int n = 0; foreach (int s in Closed) if (s >= 0 && s < Sections) n++; return n; } }
    double OpenW { get { int open = Sections - ClosedCount; return open > 0 ? Math.Max(0, Bounds.Width - ClosedCount * Stub) / open : 0; } }
    double SecW(int s) => IsClosed(s) ? Stub : OpenW;
    double SecX(int s) { double x = 0; for (int i = 0; i < s && i < Sections; i++) x += SecW(i); return x; }
    int SecAt(double x) { double x0 = 0; for (int s = 0; s < Sections; s++) { x0 += SecW(s); if (x < x0) return s; } return Sections - 1; }

    public RigTimeline() { Height = 30; Margin = new Thickness(2); }

    double X(float t)
    {
        if (Sections <= 1) return Math.Clamp(t / Math.Max(1e-3f, Length), 0f, 1f) * Bounds.Width;
        int s = SecOf(t); double x0 = SecX(s);
        if (IsClosed(s)) return x0 + Stub / 2;
        double u = Math.Clamp((t - s * SecLen) / Math.Max(1e-4f, SecLen), 0, 1);
        return x0 + u * OpenW;
    }
    float T(double x)
    {
        if (Sections <= 1) return (float)(Math.Clamp(x / Math.Max(1, Bounds.Width), 0, 1) * Length);
        int s = SecAt(x); double x0 = SecX(s);
        if (IsClosed(s)) return Math.Clamp(s * SecLen, 0f, Length);
        double u = Math.Clamp((x - x0) / Math.Max(1, OpenW), 0, 1);
        return Math.Clamp((float)(s * SecLen + u * SecLen), 0f, Length);
    }
    bool IsLoose(int k) => Loose != null && k < Loose.Count && Loose[k];

    int KeyAt(double x)
    {
        var keys = Keys;
        if (keys == null) return -1;
        int best = -1; double near = 7;
        for (int k = 0; k < keys.Count; k++)
        {
            if (IsClosed(SecOf(keys[k]))) continue;   // (a closed section's keys are out of the way)
            double d = Math.Abs(X(keys[k]) - x);
            if (d < near) { near = d; best = k; }
        }
        return best;
    }

    public override void Render(DrawingContext c)
    {
        try
        {
            double w = Bounds.Width, h = Bounds.Height;
            if (w < 1 || h < 1 || Track == null) return;
            c.FillRectangle(Track, new Rect(0, 0, w, h));
            double now = X(Time);
            c.FillRectangle(Fill, new Rect(0, h - 4, now, 4));
            if (Big && Length > 0.05f)
            {
                // a mark each second (each half second in a short clip, each five in a long one)
                float step = Length <= 4f ? 0.5f : Length <= 40f ? 1f : 5f;
                for (float t = step; t < Length - 1e-3f; t += step) { if (IsClosed(SecOf(t))) continue; c.FillRectangle(Fill, new Rect(X(t), h - 10, 1, 6)); }
            }
            double kh = KeysH, top = Top;
            if (Sections > 1)
            {
                // the tabs: one per section along the top (open: lit; closed: a dim stub with a + in it); a line under them
                for (int s = 0; s < Sections; s++)
                {
                    double x0 = SecX(s), sw = SecW(s);
                    bool closed = IsClosed(s);
                    c.FillRectangle(closed ? Track : Fill, new Rect(x0 + 1, 0, Math.Max(1, sw - 2), TabH - 2));
                    if (closed)
                    {
                        c.FillRectangle(KeyLoose ?? Fill, new Rect(x0 + 1, 0, Math.Max(1, sw - 2), TabH - 2));
                        c.FillRectangle(Track, new Rect(x0 + sw / 2 - 2.5, 2, 5, 1)); c.FillRectangle(Track, new Rect(x0 + sw / 2 - 0.5, 0.5, 1, 4));
                        c.FillRectangle(KeyLoose ?? Fill, new Rect(x0 + sw / 2 - 0.5, TabH, 1, h - TabH));   // (its stub down the bar)
                    }
                }
                c.FillRectangle(Fill, new Rect(0, TabH - 1, w, 1));
            }
            if (Split)
            {
                // the sub-keys' lane: a line over it, and under each key that has sub-keys a mark (a square for each, the
                // picked one brighter)
                c.FillRectangle(Fill, new Rect(0, kh - 3, w, 1));
                var marks = SubMarks;
                if (marks != null)
                    foreach (var (mt, count, picked) in marks)
                    {
                        if (IsClosed(SecOf(mt))) continue;
                        double mx = X(mt), mtop = kh + 1, mh = Math.Max(4, h - kh - 8);
                        int n = Math.Min(count, 6);
                        for (int j = 0; j < n; j++)
                            c.FillRectangle(j == picked ? KeyHeld : KeyLoose, new Rect(mx - 3 + j * 7, mtop, 6, mh));
                    }
            }
            var keys = Keys;
            if (keys != null)
                for (int k = 0; k < keys.Count && k < MaxKeys; k++)
                {
                    if (IsClosed(SecOf(keys[k]))) continue;
                    double x = X(keys[k]);
                    if (IsLoose(k))
                    {
                        // loose: wide and hollow (it can be taken hold of)
                        c.FillRectangle(k == _held ? KeyHeld : KeyLoose, new Rect(x - 5, 3 + top, 10, Math.Max(4, kh - 10 - top)));
                        c.FillRectangle(Track, new Rect(x - 3, 6 + top, 6, Math.Max(2, kh - 16 - top)));
                    }
                    else c.FillRectangle(KeyStatic, Big ? new Rect(x - 3, 3 + top, 6, Math.Max(4, kh - 14 - top)) : new Rect(x - 2, 3 + top, 4, Math.Max(4, kh - 10 - top)));
                }
            if (LoopTo > LoopFrom)
            {
                // its loop: a bracket at each end, a line along the top between them
                var lb = KeyLoose ?? Head; double a = X(LoopFrom), b = X(LoopTo);
                c.FillRectangle(lb, new Rect(a, 0, Math.Max(1, b - a), 2));
                c.FillRectangle(lb, new Rect(a, 0, 2, h)); c.FillRectangle(lb, new Rect(a, h - 2, 6, 2));
                c.FillRectangle(lb, new Rect(b - 2, 0, 2, h)); c.FillRectangle(lb, new Rect(b - 6, h - 2, 6, 2));
            }
            c.FillRectangle(Head, new Rect(now - 1, 0, 2, h));
            c.FillRectangle(Head, new Rect(now - 4, 0, 8, 3));
        }
        catch { }   // (never out of a render pass: the game doesn't survive that)
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        e.Handled = true;
        try
        {
            var at = e.GetPosition(this);
            if (Sections > 1 && at.Y < TabH + 1)
            {
                // a tab: opened or closed (a right click there: the bar's own menu)
                if (e.GetCurrentPoint(this).Properties.IsRightButtonPressed) BarMenu?.Invoke(T(at.X), at);
                else ToggleSection?.Invoke(SecAt(at.X));
                return;
            }
            int k = KeyAt(at.X);
            if (Split && at.Y > KeysH && e.GetCurrentPoint(this).Properties.IsRightButtonPressed)
            {
                // (the sub-keys' lane: the mark nearest, else the bar's own menu)
                float near = -1f; double best = 24;
                if (SubMarks != null) foreach (var (mt, _, _) in SubMarks) { if (IsClosed(SecOf(mt))) continue; double d = Math.Abs(X(mt) + 8 - at.X); if (d < best) { best = d; near = mt; } }
                if (near >= 0f && SubMenu != null) SubMenu(near, at); else BarMenu?.Invoke(T(at.X), at);
                return;
            }
            if (e.GetCurrentPoint(this).Properties.IsRightButtonPressed)
            {
                if (k >= 0) KeyMenu?.Invoke(k, at); else BarMenu?.Invoke(T(at.X), at);
                return;
            }
            e.Pointer.Capture(this);
            if (k >= 0 && GrabKey != null && GrabKey(k)) { _held = k; InvalidateVisual(); }
            else { _scrub = true; Scrub?.Invoke(k >= 0 && Keys != null ? Keys[k] : T(at.X)); }
        }
        catch (Exception ex) { ModLog.Error("rig editor: its timeline", ex); }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        try
        {
            if (_held >= 0 && MoveKey != null) { _held = MoveKey(_held, T(e.GetPosition(this).X)); InvalidateVisual(); }
            else if (_scrub) Scrub?.Invoke(T(e.GetPosition(this).X));
        }
        catch (Exception ex) { _held = -1; _scrub = false; ModLog.Error("rig editor: its timeline", ex); }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        bool was = _held >= 0;
        _held = -1; _scrub = false; e.Pointer.Capture(null);
        try { if (was) DropKey?.Invoke(); } catch { }
        InvalidateVisual();
    }
}
