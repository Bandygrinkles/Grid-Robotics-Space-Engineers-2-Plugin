using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using GridRobotics.Core;
using Vector3 = Keen.VRage.Library.Mathematics.Vector3;
using VMatrix = Keen.VRage.Library.Mathematics.Matrix;
using Rig = GridRobotics.Game.GridNpc.Rig;
using RigClip = GridRobotics.Game.GridNpc.RigClip;

namespace GridRobotics.Game;

/// <summary>
/// The rig editor's editing tools: undo and redo of a clip's changes; a key's own menu (remove it, make it loose to drag
/// it along the clip's time, make it static again); a joint turned by itself by dragging across it (a rotor, a head on
/// its neck: where pulling a handle has no lever); and the saved clips: kept apart from any mech (RigClipLibrary), put on
/// another mech's state whole, or dragged onto one limb in the parts list.
/// </summary>
sealed partial class RigView
{
    readonly IBrush _menuBg = B(0xFF, 24, 31, 41), _looseKey = B(0xFF, 90, 210, 235);
    Border _undoBtn, _redoBtn, _libBtn;
    readonly List<(Border Row, int Part, string Key)> _partRows = new();
    readonly List<(Border Row, string State)> _stateRows = new();

    // ================= undo and redo =================
    // A step is a burst of changes (a drag's many small ones are one): the rig as it was before the burst is kept when the
    // burst begins, and the burst is over half a second after its last change.
    readonly List<Rig> _undo = new(), _redo = new();
    Rig _settled = new(); bool _burst; long _burstAt; bool _zWas, _yWas;
    const int UndoMax = 80;

    /// <summary>A change was just made to the rig (Changed).</summary>
    void UndoNote()
    {
        if (!_burst)
        {
            _undo.Add(_settled); _redo.Clear(); _burst = true;
            if (_undo.Count > UndoMax) _undo.RemoveAt(0);
        }
        _burstAt = Environment.TickCount64;
    }

    void UndoSettle(long now, bool force = false)
    {
        if (_burst && (force || now - _burstAt > 500)) { _settled = _rig.Clone(); _burst = false; }
    }

    /// <summary>Another rig is being edited (another mech picked): nothing of the last one's to undo.</summary>
    void UndoReset() { _undo.Clear(); _redo.Clear(); _settled = _rig.Clone(); _burst = false; }

    void Undo()
    {
        UndoSettle(0, force: true);
        if (_undo.Count == 0) { Say("Nothing to undo."); return; }
        _redo.Add(_settled);
        var to = _undo[^1]; _undo.RemoveAt(_undo.Count - 1);
        Restore(to);
        Say(_undo.Count > 0 ? $"Undone ({_undo.Count} more step(s) back)." : "Undone.");
    }

    void Redo()
    {
        UndoSettle(0, force: true);
        if (_redo.Count == 0) { Say("Nothing to redo."); return; }
        _undo.Add(_settled);
        var to = _redo[^1]; _redo.RemoveAt(_redo.Count - 1);
        Restore(to);
        Say("Redone.");
    }

    void Restore(Rig to)
    {
        _rig = to.Clone(); _settled = to; _burst = false;
        if (IsMachine && (_state == null || !_rig.Clips.ContainsKey(_state)))
            _state = _rig.Clips.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).FirstOrDefault() ?? "";
        var c = Clip;
        _time = c != null ? Math.Clamp(_time, 0f, c.Length) : 0f;
        // (a clip that plays plays on, undone or redone. Its clip gone with the step: it stops)
        if (c == null) { _playing = false; EndDemo(); }
        MarkPlay(); _over.Clear(); _spinHeld.Clear(); _smoothTouched.Clear(); _subDragBase.Clear(); _subDeltaSig = "";   // (another clip state: the keys a drag set are no longer these)
        _dirty = true; _dirtyAt = Environment.TickCount64; _listsSig = ""; _touched = true;   // (saved, shown and held on the mech as any change)
    }

    /// <summary>Each refresh while the panel shows: Ctrl+Z undoes, Ctrl+Y (or Ctrl+Shift+Z) redoes.</summary>
    void EditKeys()
    {
        if (Hot("undo")) Undo();
        if (Hot("redo") | Hot("redo2")) Redo();
        // (the same keys in the editor and posing in the world)
        if (_typeId != null) return;   // (a value is being typed: its keys are the number's)
        if (Hot("w_state_prev")) StateStep(-1);
        if (Hot("w_state_next")) StateStep(1);
        if (Hot("w_play")) ToggleDemo();
        if (Hot("w_key_add")) AddKey();
        if (Hot("w_key_remove")) RemoveKey();
        if (Hot("w_key_prev")) StepKey(-1);
        if (Hot("w_key_next")) StepKey(1);
        if (Hot("w_nudge_back")) Nudge(-0.05f);
        if (Hot("w_nudge_on")) Nudge(0.05f);
        var m = _mech;
        if (m != null && _selPart >= 0 && _selPart < m.Parts.Length && Clip != null && !_demo && !_gkOn)
        {
            bool slide = m.Parts[_selPart].Kind == 1;
            float deg = slide ? AngleOf(_selPart) : AngleOf(_selPart) * 180 / MathF.PI, by = slide ? 0.02f : 1.5f;   // (a piston's in m)
            if (RigHotkeys.Down("w_turn_up")) SetAngle(_selPart, deg + by);
            else if (RigHotkeys.Down("w_turn_down")) SetAngle(_selPart, deg - by);
        }
        SocketKeys();   // (the part held turned in its socket: RigViewState.cs)
        FlyKeys();      // (Ctrl or Shift + a right click while a part is held: a new key)
        TimeBarKeys();  // (Z, X, C, V: pause, play, back to the start, loop: RigViewRec.cs)
        SubKeys();      // (a right click while a part is held: its movement kept as a sub-key: RigViewKeys.cs)
    }

    readonly Dictionary<string, bool> _hot = new();
    /// <summary>One of the editor's hotkeys (RigHotkeys) pressed just now (not held since before).</summary>
    bool Hot(string id)
    {
        bool down = RigHotkeys.Down(id), was = _hot.TryGetValue(id, out var w) && w;
        _hot[id] = down;
        return down && !was;
    }

    // ================= keys made on the fly =================
    internal bool Dragging => _drag >= 0;
    bool _flyWas; long _flyAt;

    /// <summary>Each refresh: the right button pressed while a part is held keys the pose (with Alt held it is a
    /// sub-key instead: SubKeys).</summary>
    void FlyKeys()
    {
        int held = _world ? _grab : (_gkDrag ? -1 : _drag);
        var c = Clip;
        bool on = held >= 0 && c != null && GridNpc.RigKeyDown(0x02) && !GridNpc.RigKeyDown(0x12);
        if (on && !_flyWas) KeyOnTheFly();
        _flyWas = on;
    }

    /// <summary>
    /// A key made on the fly: the pose being dragged is kept as the key it is on, and a new key is begun a step further
    /// on in the clip's time, holding the same pose, so the drag goes straight on shaping the next one. The step: an
    /// eighth of the clip, or halfway to the next key if one is nearer; at the clip's end the clip grows by it.
    /// </summary>
    internal void KeyOnTheFly()
    {
        var c = Clip;
        int held = _world ? _grab : _drag;
        if (c == null || held < 0 || _gkOn) return;   // (not in GK mode: its Record keeps the keys)
        // (with Alt it is a sub-key, SubTick)
        if (GridNpc.RigKeyDown(0x12)) return;
        FineEnd(null);
        long now = Environment.TickCount64;
        if (now - _flyAt < 200) return;   // (one press: heard of both ways)
        _flyAt = now;
        int at = KeyHere(c);
        float t0 = c.T[at], step = MathF.Max(0.05f, c.Length / 8f), t1 = t0 + step;
        float next = c.T.Where(t => t > t0 + 1e-3f).DefaultIfEmpty(float.MaxValue).Min();
        if (next <= t1 + 0.02f) t1 = (t0 + next) * 0.5f;                  // (a key in the way: halfway to it)
        else if (t1 > c.Length) { if (c.Length + step > 30f) { Say("The clip is as long as it gets (30 s)."); return; } c.Length = t1; }
        if (t1 - t0 < 0.02f) { Say("No room for another key before the next one."); return; }
        var pose = c.Ch.ToDictionary(ch => ch.Key, ch => at < ch.Value.Count ? ch.Value[at] : 0f);
        int to = c.T.Count(t => t < t1);
        c.T.Insert(to, t1); LooseInserted(c, to);
        foreach (var ch in c.Ch) ch.Value.Insert(Math.Min(to, ch.Value.Count), pose[ch.Key]);
        _time = t1; _playing = false; MarkPlay();
        Changed();
        Say($"Key kept at {t0:0.00} s; now shaping the next at {t1:0.00} s ({c.T.Count} keys).");
    }

    // ================= keys: loose and static =================
    static bool IsLoose(RigClip c, int k) => c.Loose != null && k >= 0 && k < c.Loose.Count && c.Loose[k];

    static void LooseFit(RigClip c)
    {
        c.Loose ??= new();
        while (c.Loose.Count < c.T.Count) c.Loose.Add(false);
        while (c.Loose.Count > c.T.Count) c.Loose.RemoveAt(c.Loose.Count - 1);
    }

    /// <summary>A key was just put among the clip's times, at a place: its flag with it (static).</summary>
    static void LooseInserted(RigClip c, int at)
    {
        c.Loose ??= new();
        while (c.Loose.Count < c.T.Count - 1) c.Loose.Add(false);
        if (c.Loose.Count < c.T.Count) c.Loose.Insert(Math.Min(at, c.Loose.Count), false);
    }

    static void LooseRemoved(RigClip c, int k) { if (c.Loose != null && k >= 0 && k < c.Loose.Count) c.Loose.RemoveAt(k); }

    int KeyAtTime(RigClip c, float t) => c.T.FindIndex(x => MathF.Abs(x - t) < 1e-3f);

    void RemoveKeyAt(int k)
    {
        _subDragBase.Clear();   // (the keys' indices shift: a play-time drag's bases no longer fit)
        var c = Clip;
        if (c == null || k < 0 || k >= c.T.Count) return;
        if (c.T.Count <= 1) { Say("A clip keeps at least one key."); return; }
        c.T.RemoveAt(k);
        foreach (var ch in c.Ch.Values) if (k < ch.Count) ch.RemoveAt(k);
        LooseRemoved(c, k);
        Changed();
    }

    void SetKeyLoose(int k, bool loose)
    {
        var c = Clip;
        if (c == null || k < 0 || k >= c.T.Count) return;
        LooseFit(c);
        c.Loose[k] = loose;
        Changed();
        Say(loose ? "A loose key now: drag it along the clip's time. Right click it to make it static again."
                  : "A static key now: it stays where it is.");
    }

    static void SwapKeys(RigClip c, int a, int b)
    {
        (c.T[a], c.T[b]) = (c.T[b], c.T[a]);
        foreach (var ch in c.Ch.Values) if (a < ch.Count && b < ch.Count) (ch[a], ch[b]) = (ch[b], ch[a]);
        LooseFit(c);
        (c.Loose[a], c.Loose[b]) = (c.Loose[b], c.Loose[a]);
    }

    /// <summary>A (loose) key dragged to a time: it goes there, past its neighbours if need be (the keys stay in order of
    /// time), never onto another key. Its place among the keys now.</summary>
    int MoveKeyTo(int k, float t)
    {
        var c = Clip;
        if (c == null || k < 0 || k >= c.T.Count) return k;
        float gap = MathF.Max(0.01f, c.Length * 0.004f);
        t = Math.Clamp(t, 0f, c.Length);
        for (int j = 0; j < c.T.Count; j++)
            if (j != k && MathF.Abs(c.T[j] - t) < gap) t = c.T[j] + (t >= c.T[j] ? gap : -gap);   // (beside it)
        if (t < 0f || t > c.Length) return k;
        for (int j = 0; j < c.T.Count; j++) if (j != k && MathF.Abs(c.T[j] - t) < gap * 0.5f) return k;   // (no room there)
        if (MathF.Abs(c.T[k] - t) < 1e-5f) return k;
        // (what goes with the key: its sub-keys, its fine tuning, its menu)
        if (c.Subs != null) foreach (var sk in c.Subs) if (sk != null && MathF.Abs(sk.T - c.T[k]) < 1e-3f) sk.T = t;
        if (_fineOn && MathF.Abs(_fineT - c.T[k]) < 1e-3f) _fineT = t;
        if (_keyPanel != null && MathF.Abs(_keyMenuT - c.T[k]) < 1e-3f) _keyMenuT = t;
        c.T[k] = t;
        while (k > 0 && c.T[k - 1] > c.T[k]) { SwapKeys(c, k - 1, k); k--; }
        while (k < c.T.Count - 1 && c.T[k + 1] < c.T[k]) { SwapKeys(c, k, k + 1); k++; }
        _time = t; _playing = false;
        Changed();
        return k;
    }

    void WireTimeline() => WireTl(_timeline);

    void WireTl(RigTimeline tl)
    {
        tl.Track = _track; tl.Fill = _fill; tl.Head = _thumb;
        tl.KeyStatic = _mark; tl.KeyLoose = _looseKey; tl.KeyHeld = _thumb;
        tl.Scrub = t => { _playing = false; MarkPlay(); _time = SnapToKey(t); _touched = true; };
        tl.GrabKey = k =>
        {
            var c = Clip;
            if (c == null || k < 0 || k >= c.T.Count) return false;
            _playing = false; MarkPlay(); _time = c.T[k]; _touched = true;
            return IsLoose(c, k);
        };
        tl.MoveKey = MoveKeyTo;
        tl.KeyMenu = (k, at) => KeyMenu(tl, k, at);
        tl.SubMenu = (t, at) => SubLaneMenu(tl, t, at);   // (its sub-keys' lane: RigViewSplit.cs)
        tl.BarMenu = (t, at) =>
        {
            if (Clip == null) { Say(IsMachine ? "Make a clip first (New clip)." : "This state is dynamic. Make it custom first."); return; }
            var items = new List<(string, Action)> { ("Add a key here", () => { _playing = false; MarkPlay(); _time = t; AddKey(); }) };
            if (_keyCopy != null) items.Add(("Copy Key Here", () => PasteKey(t)));
            items.Add(("Loop Start", () => SetLoopPoint(true, SnapToKey(t))));
            items.Add(("Loop End", () => SetLoopPoint(false, SnapToKey(t))));
            if (HasLoopPoints(Clip)) items.Add(("Clear the loop points", ClearLoopPoints));
            items.Add(("Remove Keys Up To Here", () => RemoveKeysUpTo(t)));
            items.Add(("Remove All Keys", RemoveAllKeys));
            items.Add((InvertLabel(Clip), InvertClip));
            items.Add((_tlSplit ? "Time bar: keys only" : "Time bar: split, sub-keys under the keys", SplitToggle));
            if (TlSectionCount(Clip) > 1)
            {
                items.Add(("Time bar: close the sections but this one", () => TlCloseOthers(t)));
                if (_tlClosed.Count > 0) items.Add(("Time bar: open every section", () => { _tlClosed.Clear(); Say("Every section of the time bar is open."); }));
            }
            items.Add((PlayModeLabel(0), () => PlayModeSet(0))); items.Add((PlayModeLabel(1), () => PlayModeSet(1))); items.Add((PlayModeLabel(2), () => PlayModeSet(2)));
            Menu(tl, at, items.ToArray());
        };
    }

    // ---- the clip turned end to start ----
    static string InvertLabel(GridNpc.RigClip c) => c != null && c.Inverted ? "Invert Clip: on (click: back as it was)" : "Invert Clip (play it in reverse)";

    /// <summary>
    /// The clip's keys turned end to start: a key at t goes to the clip's length less t (a looping clip's first key stays
    /// at its start), its sub-keys and loop points with them, so the time bar runs on as ever and the clip plays in
    /// reverse, in the editor, on the mech and in GK. Done again, it is back as it was. Ctrl+Z undoes it.
    /// </summary>
    void InvertClip()
    {
        var c = Clip;
        if (c == null || c.T.Count == 0) return;
        float len = MathF.Max(1e-3f, c.Length);
        float Map(float t) => c.Loop && t <= 1e-4f ? 0f : Math.Clamp(len - t, 0f, len);
        int n = c.T.Count;
        var order = Enumerable.Range(0, n).OrderBy(k => Map(c.T[k])).ToList();
        var times = order.Select(k => Map(c.T[k])).ToList();
        foreach (var key in c.Ch.Keys.ToList())
        {
            var v = c.Ch[key];
            c.Ch[key] = order.Select(k => k < v.Count ? v[k] : v.Count > 0 ? v[^1] : 0f).ToList();
        }
        if (c.Loose != null && c.Loose.Count > 0) { var lo = c.Loose; c.Loose = order.Select(k => k < lo.Count && lo[k]).ToList(); }
        c.T = times;
        if (c.Subs != null) foreach (var sk in c.Subs) if (sk != null) sk.T = Map(sk.T);
        if (GridNpc.RigLoopSpan(c, out float a, out float b))
        {
            float from = Math.Clamp(len - b, 0f, len), to = Math.Clamp(len - a, 0f, len);
            c.LoopFrom = from; c.LoopTo = to >= len - 1e-3f && from <= 1e-3f ? 0f : to;
        }
        c.Inverted = !c.Inverted;
        _time = Map(_time);
        FineEnd(null); _subPlay = null; _over.Clear(); _spinHeld.Clear(); _smoothTouched.Clear(); _subDragBase.Clear(); _subDeltaSig = "";
        Changed();
        Say(c.Inverted ? $"Invert Clip: '{_state.Replace('_', ' ')}' plays in reverse ({n} key(s) turned end to start; the time bar runs on as ever). Click it again, or Ctrl+Z, to turn it back."
                       : $"Invert Clip off: '{_state.Replace('_', ' ')}' plays as it was made again.");
    }

    // ---- keys removed in one go ----
    /// <summary>Every key at or before a time removed (a clip keeps one key: with none after it, its last stays).</summary>
    void RemoveKeysUpTo(float t)
    {
        var c = Clip;
        if (c == null) return;
        int n = 0;
        for (int k = c.T.Count - 1; k >= 0; k--)
        {
            if (c.T[k] > t + 1e-3f || c.T.Count <= 1) continue;
            c.T.RemoveAt(k);
            foreach (var ch in c.Ch.Values) if (k < ch.Count) ch.RemoveAt(k);
            LooseRemoved(c, k);
            n++;
        }
        if (n == 0) { Say("No key before here to remove (a clip keeps at least one key)."); return; }
        FineEnd(null); _subPlay = null;
        Changed();
        Say($"{n} key(s) up to {t:0.00} s removed; {c.T.Count} left. Ctrl+Z brings them back.");
    }

    /// <summary>Every key removed but one: the pose at the clip's start, as its only key (a clip keeps one).</summary>
    void RemoveAllKeys()
    {
        var c = Clip;
        if (c == null) return;
        if (c.T.Count <= 1) { Say("It has one key only: a clip keeps at least one."); return; }
        int n = c.T.Count - 1;
        var first = c.Ch.ToDictionary(ch => ch.Key, ch => ch.Value.Count > 0 ? ch.Value[0] : 0f);
        c.T.Clear(); c.T.Add(0f);
        foreach (var ch in c.Ch) { ch.Value.Clear(); ch.Value.Add(first[ch.Key]); }
        c.Loose = new List<bool> { false };
        c.Subs?.Clear(); c.LoopFrom = 0f; c.LoopTo = 0f;
        FineEnd(null); _subPlay = null; CloseKey();
        _time = 0f; _playing = false; MarkPlay();
        Changed();
        Say($"All keys removed ({n}); its first pose is left as its one key, at 0 s. Ctrl+Z brings them back.");
    }

    /// <summary>A key right-clicked: its menu.</summary>
    void KeyMenu(RigTimeline tl, int k, Point at)
    {
        var c = Clip;
        if (c == null || k < 0 || k >= c.T.Count) return;
        float t = c.T[k];
        // (only the menu: the clip plays on and the play line stays where it is)
        bool loose = IsLoose(c, k);
        var items = new List<(string, Action)>
        {
            ("Key Menu", () => OpenKey(t)),   // (its parts, its sub-keys, fine tuning: RigViewKeys.cs)
            ("Copy Key", () => CopyKey(t)),
        };
        if (_keyCopy != null) items.Add(("Paste the copied key onto this key", () => PasteKey(t)));
        items.Add(("Loop Start", () => SetLoopPoint(true, t)));
        items.Add(("Loop End", () => SetLoopPoint(false, t)));
        if (HasLoopPoints(c)) items.Add(("Clear the loop points", ClearLoopPoints));
        items.Add(("Remove this key", () => { var c2 = Clip; if (c2 != null) RemoveKeyAt(KeyAtTime(c2, t)); }));
        items.Add(("Remove Keys Up To Here", () => RemoveKeysUpTo(t)));
        items.Add(("Remove All Keys", RemoveAllKeys));
        items.Add((loose ? "Make it a static key (it stays put)" : "Make it a loose key (drag it along the time)",
            () => { var c2 = Clip; if (c2 != null) SetKeyLoose(KeyAtTime(c2, t), !loose); }));
        items.Add((InvertLabel(c), InvertClip));
        items.Add((_tlSplit ? "Time bar: keys only" : "Time bar: split, sub-keys under the keys", SplitToggle));
        items.Add((PlayModeLabel(0), () => PlayModeSet(0))); items.Add((PlayModeLabel(1), () => PlayModeSet(1))); items.Add((PlayModeLabel(2), () => PlayModeSet(2)));
        Menu(tl, at, items.ToArray());
    }

    // ================= a small menu of the editor's own =================
    // (plain panels: the game's theme styles Avalonia's own menus and pop-ups its own way)
    Canvas _overlay; Border _menu;

    void Menu(Control anchor, Point at, params (string Text, Action Do)[] items)
    {
        CloseMenu();
        if (_overlay == null) return;
        Point p;
        try { p = anchor.TranslatePoint(at, _overlay) ?? new Point(60, 60); } catch { p = new Point(60, 60); }
        var list = new StackPanel { MinWidth = 230 };
        foreach (var (text, act) in items)
        {
            var b = Btn(text, () => { CloseMenu(); act(); });
            b.HorizontalAlignment = HorizontalAlignment.Stretch;
            ((TextBlock)b.Child).HorizontalAlignment = HorizontalAlignment.Left;
            list.Children.Add(b);
        }
        _menu = new Border { Background = _menuBg, BorderBrush = _fill, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(4), Child = list };
        double w = 320, h = 14 + items.Length * 36;
        Canvas.SetLeft(_menu, Math.Clamp(p.X - 8, 4, Math.Max(4, Bounds.Width - w - 4)));
        Canvas.SetTop(_menu, Math.Clamp(p.Y + 8, 4, Math.Max(4, Bounds.Height - h - 4)));
        _overlay.Children.Add(_menu);
    }

    void CloseMenu()
    {
        var m = _menu;
        if (m == null) return;
        _menu = null;
        try { _overlay.Children.Remove(m); } catch { }
    }

    /// <summary>Any press in the editor (before what is pressed hears of it): off the menu, the menu closes.</summary>
    void OnAnyPress(object sender, PointerPressedEventArgs e)
    {
        var m = _menu;
        if (m == null) return;
        try { if (Over(m, e)) return; } catch { }
        CloseMenu();
    }

    static bool Over(Control c, PointerEventArgs e)
    {
        var p = e.GetPosition(c);
        return p.X >= 0 && p.Y >= 0 && p.X <= c.Bounds.Width && p.Y <= c.Bounds.Height;
    }

    // ================= a joint turned by itself =================
    /// <summary>
    /// A joint turned by dragging across it (FK, with no handle to pull: a rotor seen along or across its axis, a head on
    /// its neck): a lever is taken on its part, out from its axis toward the view (looking along the axis: toward the
    /// mouse), and the joint turns as far as the mouse's move carries that lever's tip across the picture. Which way its
    /// angle carries it is looked up, not assumed: the tip is posed a little on and seen where it went.
    /// </summary>
    void TwistDrag(int j, Point from, Point to)
    {
        var c = Clip;
        if (c == null || _mech == null || j <= 0 || j >= _mech.Parts.Length || !_vOk) return;
        var part = _mech.Parts[j];
        if (!part.Posable || part.Kind == 1 || part.Parent < 0) return;
        double dx = to.X - from.X, dy = to.Y - from.Y;
        if (dx * dx + dy * dy < 0.2) return;
        var ang = new float[_mech.Parts.Length];
        for (int i = 0; i < ang.Length; i++) ang[i] = AngleOf(i);
        var root = RootNow();
        var pose = GridNpc.RigFk(_mech, i => ang[i], root, out var delta, ResOf);
        var pivot = Vector3.Transform(part.Pivot, delta[part.Parent]);
        var axis = Vector3.Normalize(Vector3.TransformNormal(part.Axis, delta[part.Parent]));
        var toEye = _vCam - pivot;
        if (toEye.LengthSquared() < 1e-6f) return;
        toEye = Vector3.Normalize(toEye);
        var lever = toEye - axis * Vector3.Dot(toEye, axis);
        if (lever.LengthSquared() < 0.05f)
        {
            lever = Unproj(from, MathF.Max(0.3f, Depth(pivot))) - pivot;
            lever -= axis * Vector3.Dot(lever, axis);
            if (lever.LengthSquared() < 1e-6f) lever = _vRight - axis * Vector3.Dot(_vRight, axis);
        }
        if (lever.LengthSquared() < 1e-8f) return;
        float reach = MathF.Max(0.3f, MathF.Max(part.BoxH.X, MathF.Max(part.BoxH.Y, part.BoxH.Z)));
        var tip = pivot + Vector3.Normalize(lever) * reach;
        var local = Vector3.Transform(tip, VMatrix.Invert(pose[j]));   // (the lever's tip as its part carries it)
        const float small = 0.03f;
        float keep = ang[j];
        ang[j] = keep + small;
        var moved = GridNpc.RigFk(_mech, i => ang[i], root, out _, ResOf);
        ang[j] = keep;
        Point a0 = Proj(tip), a1 = Proj(Vector3.Transform(local, moved[j]));
        double sx = (a1.X - a0.X) / small, sy = (a1.Y - a0.Y) / small, len2 = sx * sx + sy * sy;   // (across the picture, for each radian)
        if (len2 < 4) return;   // (it doesn't move across the picture from here)
        float turn = Math.Clamp((float)((dx * sx + dy * sy) / len2), -0.6f, 0.6f);
        // (no faster than its own drag speed: its lever's tip, m/s)
        float dt = DragDt();
        if (_rig.DragSpeed != null && _rig.DragSpeed.TryGetValue(part.Key, out float spd))
        {
            float most = spd * dt / MathF.Max(0.25f, reach);
            turn = Math.Clamp(turn, -most, most);
            if (MathF.Abs(turn) < 1e-5f) return;
        }
        int at = KeyHere(c);
        PutHeld(c, at, part.Key, Math.Clamp(keep + turn, part.Min, part.Max));
        Changed();
    }

    // ================= saved clips =================
    Border _libPanel, _ghost; StackPanel _libRows; TextBlock _ghostText; int _libScroll;
    RigClipLibrary.Saved _libDrag; bool _libDragging; Point _libFrom;
    const int LibRows = 9;

    void SaveClip(bool asNew)
    {
        var c = Clip;
        if (c == null || _mech == null) { Say(IsMachine ? "Nothing to save: make a clip first (New clip)." : "Nothing to save: this state is dynamic. Make it a clip of your own first."); return; }
        string name = RigClipLibrary.Save($"{_mechName} {(_state ?? "").Replace('_', ' ')}".Trim(), c.Clone(), _mechName, _state ?? "", IsMachine, asNew);
        Say($"Saved as '{name}'. It is in Saved clips, for this and any other mech, in any world.");
        if (_libPanel != null) LibraryRows();
    }

    void ToggleLibrary()
    {
        if (_libPanel != null) { CloseLibrary(); return; }
        if (_overlay == null) return;
        RigClipLibrary.All(reload: true);
        _libRows = new StackPanel();
        var box = new StackPanel { Width = 340 };
        box.Children.Add(Txt("SAVED CLIPS", 14, bold: true));
        box.Children.Add(Txt("Click one to use it for the state picked. Drag one onto a limb in the parts list (that limb only), or onto a state. Right click one to delete it.", 11, _dim, wrap: true));
        box.Children.Add(_libRows);
        box.Children.Add(Row(Btn("up", () => { _libScroll = Math.Max(0, _libScroll - 4); LibraryRows(); }),
                             Btn("down", () => { _libScroll += 4; LibraryRows(); }),
                             Btn("Close", CloseLibrary)));
        _libPanel = new Border { Background = _menuBg, BorderBrush = _fill, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(8), Child = box };
        // beside the right-hand column, over the picture's right edge (clear of the parts list it is dragged to)
        Canvas.SetLeft(_libPanel, Math.Max(330, Bounds.Width - 360 - 364));
        Canvas.SetTop(_libPanel, 96);
        _overlay.Children.Add(_libPanel);
        LibraryRows();
    }

    void CloseLibrary()
    {
        var p = _libPanel;
        _libPanel = null; _libRows = null; _libDrag = null; _libDragging = false;
        HideGhost();
        if (p != null) try { _overlay.Children.Remove(p); } catch { }
    }

    void LibraryRows()
    {
        if (_libRows == null) return;
        _libRows.Children.Clear();
        var all = RigClipLibrary.All();
        _libScroll = Math.Clamp(_libScroll, 0, Math.Max(0, all.Count - LibRows));
        if (all.Count == 0) _libRows.Children.Add(Txt("None yet. \"Save clip\" keeps the clip you are editing here.", 12, _dim, wrap: true));
        foreach (var each in all.Skip(_libScroll).Take(LibRows))
        {
            var sc = each;
            var name = new TextBlock { Text = sc.Name, FontSize = 13, Foreground = _fg, Width = 320, TextTrimming = TextTrimming.CharacterEllipsis };
            var info = new TextBlock
            {
                Text = $"{(sc.Machine ? "regular grid" : "mech")}  ·  {sc.State.Replace('_', ' ')}  ·  {sc.Clip.T.Count} key(s)  ·  {sc.Clip.Length:0.0} s  ·  {sc.Clip.Ch.Count} part(s)",
                FontSize = 11, Foreground = _dim, Width = 320, TextTrimming = TextTrimming.CharacterEllipsis,
            };
            var cell = new StackPanel(); cell.Children.Add(name); cell.Children.Add(info);
            var row = new Border { Background = _btn, CornerRadius = new CornerRadius(3), Padding = new Thickness(6, 3), Margin = new Thickness(0, 2), Child = cell };
            row.PointerPressed += (_, e) =>
            {
                e.Handled = true;
                try
                {
                    if (e.GetCurrentPoint(row).Properties.IsRightButtonPressed)
                    {
                        Menu(row, e.GetPosition(row),
                            ($"Rename '{sc.Name}'", () => NameBegin($"a new name for the saved clip '{sc.Name}'", "", to =>
                            {
                                if (to.Length == 0) { Say("No name typed: left as it was."); return; }
                                string err = RigClipLibrary.Rename(sc.Name, to);
                                LibraryRows();
                                Say(err ?? $"'{sc.Name}' is '{to}' now.");
                            })),
                            ($"Delete '{sc.Name}' from the saved clips", () => { RigClipLibrary.Delete(sc.Name); LibraryRows(); Say($"'{sc.Name}' deleted from the saved clips."); }));
                        return;
                    }
                    _libDrag = sc; _libDragging = false; _libFrom = e.GetPosition(this);
                    e.Pointer.Capture(row);
                }
                catch (Exception ex) { ModLog.Error("rig editor: a saved clip", ex); }
            };
            row.PointerMoved += (_, e) =>
            {
                if (!ReferenceEquals(_libDrag, sc)) return;
                try
                {
                    var at = e.GetPosition(this);
                    if (!_libDragging && (Math.Abs(at.X - _libFrom.X) > 6 || Math.Abs(at.Y - _libFrom.Y) > 6)) _libDragging = true;
                    if (_libDragging) Ghost(at, sc.Name);
                }
                catch { }
            };
            row.PointerReleased += (_, e) =>
            {
                if (!ReferenceEquals(_libDrag, sc)) return;
                bool dragged = _libDragging;
                _libDrag = null; _libDragging = false;
                try { e.Pointer.Capture(null); } catch { }
                HideGhost();
                try { if (dragged) DropClip(sc, e); else UseClip(sc, _state, replace: false); }
                catch (Exception ex) { ModLog.Error("rig editor: using a saved clip", ex); }
            };
            _libRows.Children.Add(row);
        }
    }

    /// <summary>The clip being dragged, named beside the mouse.</summary>
    void Ghost(Point at, string name)
    {
        if (_overlay == null) return;
        if (_ghost == null)
        {
            _ghostText = new TextBlock { FontSize = 12, Foreground = _fg };
            _ghost = new Border { Background = _btnOn, CornerRadius = new CornerRadius(3), Padding = new Thickness(6, 2), Child = _ghostText, IsHitTestVisible = false };
            _overlay.Children.Add(_ghost);
        }
        string text = $"{name}  →  a limb, or a state";
        if (_ghostText.Text != text) _ghostText.Text = text;
        Canvas.SetLeft(_ghost, at.X + 14); Canvas.SetTop(_ghost, at.Y + 10);
        if (!_ghost.IsVisible) _ghost.IsVisible = true;
    }

    void HideGhost() { try { if (_ghost != null && _ghost.IsVisible) _ghost.IsVisible = false; } catch { } }

    /// <summary>A saved clip let go of somewhere: on a limb's row (that limb), a state's row (that state), the picture (the
    /// state picked).</summary>
    void DropClip(RigClipLibrary.Saved sc, PointerEventArgs e)
    {
        foreach (var (row, part, key) in _partRows.ToList())
        {
            bool on; try { on = Over(row, e); } catch { on = false; }
            if (on) { ClipOntoLimb(sc, part, key); return; }
        }
        foreach (var (row, state) in _stateRows.ToList())
        {
            bool on; try { on = Over(row, e); } catch { on = false; }
            if (on) { UseClip(sc, state, replace: true); return; }
        }
        bool onPicture; try { onPicture = Over(_canvas, e); } catch { onPicture = false; }
        if (onPicture) { UseClip(sc, _state, replace: false); return; }
        Say("Drop a saved clip on a limb in the parts list, on a state, or on the picture.");
    }

    /// <summary>A part's name from the top of its limb on ("left arm 1/left arm 2"): the same limb has the same on
    /// another mech, whatever it hangs from there.</summary>
    static string Tail(string key)
    {
        var seg = key.Split('/');
        for (int i = 0; i < seg.Length; i++)
        {
            string s = seg[i];
            if (s.StartsWith("head", StringComparison.Ordinal) || s.Contains("arm ", StringComparison.Ordinal) || s.Contains("leg ", StringComparison.Ordinal))
                return string.Join("/", seg, i, seg.Length - i);
        }
        return key;
    }

    /// <summary>The limb a part is of ("left arm" for "body/left arm 1/left arm 2"; "": none, something riding along).</summary>
    static string LimbOf(string key)
    {
        int cut = key.LastIndexOf('/');
        string s = cut >= 0 ? key[(cut + 1)..] : key;
        int hash = s.IndexOf('#');
        if (hash >= 0) s = s[..hash];
        foreach (var word in LimbWords)
        {
            int at = s.IndexOf(word, StringComparison.Ordinal);
            if (at >= 0 && (at == 0 || s[at - 1] == ' ')) return s[..(at + word.Length)];
        }
        return "";
    }
    static readonly string[] LimbWords = { "arm", "leg", "head" };

    static string OtherSide(string tail) =>
        tail.Contains("left", StringComparison.Ordinal) ? tail.Replace("left", "right") : tail.Contains("right", StringComparison.Ordinal) ? tail.Replace("right", "left") : null;

    /// <summary>This mech's posable parts by their limb names (Tail), those one part alone has.</summary>
    Dictionary<string, int> PartsByTail()
    {
        var map = new Dictionary<string, int>(); var twice = new HashSet<string>();
        for (int i = 0; i < _mech.Parts.Length; i++)
        {
            if (!_mech.Parts[i].Posable) continue;
            string t = Tail(_mech.Parts[i].Key);
            if (!map.TryAdd(t, i)) twice.Add(t);
        }
        foreach (var t in twice) map.Remove(t);
        return map;
    }

    static Dictionary<string, List<float>> ChannelsByTail(RigClip src)
    {
        var map = new Dictionary<string, List<float>>(); var twice = new HashSet<string>();
        foreach (var (key, vals) in src.Ch)
        {
            if (Array.IndexOf(GridNpc.RigRoot, key) >= 0) continue;
            string t = Tail(key);
            if (!map.TryAdd(t, vals)) twice.Add(t);
        }
        foreach (var t in twice) map.Remove(t);
        return map;
    }

    static List<float> Fitted(List<float> vals, int n, float lo, float hi, float sign = 1f)
    {
        var list = new List<float>(n);
        for (int k = 0; k < n; k++) list.Add(Math.Clamp(sign * (k < vals.Count ? vals[k] : vals.Count > 0 ? vals[^1] : 0f), lo, hi));
        return list;
    }

    /// <summary>A saved clip as this mech's own: its channels under this mech's names for the same parts (the same name,
    /// else the same limb name), each inside its joint's limits; those of parts this mech hasn't are left out.</summary>
    (RigClip Clip, int Matched, int Total) FitClip(RigClip src)
    {
        var c = new RigClip { Length = src.Length, Loop = src.Loop, T = new List<float>(src.T), Loose = new List<bool>(src.Loose ?? new List<bool>()) };
        LooseFit(c);
        var byKey = new Dictionary<string, int>();
        for (int i = 0; i < _mech.Parts.Length; i++) if (_mech.Parts[i].Posable) byKey[_mech.Parts[i].Key] = i;
        var byTail = PartsByTail();
        int matched = 0, total = 0;
        foreach (var (key, vals) in src.Ch)
        {
            if (Array.IndexOf(GridNpc.RigRoot, key) >= 0) { if (!IsMachine) c.Ch[key] = Fitted(vals, c.T.Count, -1e6f, 1e6f); continue; }
            total++;
            int to = byKey.TryGetValue(key, out int same) ? same : byTail.TryGetValue(Tail(key), out int limb) ? limb : -1;
            if (to < 0 || c.Ch.ContainsKey(_mech.Parts[to].Key)) continue;
            c.Ch[_mech.Parts[to].Key] = Fitted(vals, c.T.Count, _mech.Parts[to].Min, _mech.Parts[to].Max);
            matched++;
        }
        return (c, matched, total);
    }

    /// <summary>A saved clip used whole: a mech's or robot's state plays it from now (replace: a regular grid's clip of that
    /// name is replaced; else it is one more clip of the grid's).</summary>
    void UseClip(RigClipLibrary.Saved sc, string state, bool replace)
    {
        if (_mech == null) { Say("Pick a mech, robot or grid first."); return; }
        var (clip, matched, total) = FitClip(sc.Clip);
        if (matched == 0 && total > 0) { Say($"'{sc.Name}' fits none of this one's joints (its parts are named differently)."); return; }
        if (IsMachine)
        {
            string name = replace && state != null && _rig.Clips.ContainsKey(state) ? state
                        : !string.IsNullOrWhiteSpace(sc.State) && !_rig.Clips.ContainsKey(sc.State) ? sc.State : FreeClipName();
            _rig.Clips[name] = clip; _state = name;
        }
        else
        {
            if (!StateOk(state)) state = StateOk(_state) ? _state : "idle";
            _rig.Clips[state] = clip; _rig.States[state] = state; _state = state;
        }
        _time = 0; _playing = false; MarkPlay();
        Changed();
        Say($"'{sc.Name}' is now {(IsMachine ? $"the clip '{_state}'" : $"its '{_state.Replace('_', ' ')}'")}: {matched} of {total} joint(s) fitted{(matched < total ? "; the others aren't in it" : "")}.");
    }

    bool Under(int part, int top)
    {
        for (int p = _mech.Parts[part].Parent, guard = 0; p >= 0 && guard < 64; p = _mech.Parts[p].Parent, guard++) if (p == top) return true;
        return false;
    }

    /// <summary>
    /// A saved clip put on one limb: the part its row is and every part hanging from it get the clip's movement for the
    /// same parts (by name, else by limb name, else the other side's, mirrored); the rest of the clip being edited stays as
    /// it is, and a dynamic state becomes a clip with only that limb in it (the rest of the body stays dynamic). The saved
    /// clip's keys become keys here too, at the same places in the cycle.
    /// </summary>
    void ClipOntoLimb(RigClipLibrary.Saved sc, int part, string key)
    {
        if (_mech == null) return;
        var src = sc.Clip;
        var pairs = new List<(string To, List<float> From, float Sign, float Lo, float Hi)>();
        string what;
        if (part <= -2)
        {
            what = "the whole body's " + key.Replace("root.", "");
            if (src.Ch.TryGetValue(key, out var body)) pairs.Add((key, body, 1f, -1e6f, 1e6f));
        }
        else
        {
            if (part >= _mech.Parts.Length) return;
            what = Short(_mech.Parts[part].Label);
            var srcTails = ChannelsByTail(src); var byTail = PartsByTail();
            for (int j = 0; j < _mech.Parts.Length; j++)
            {
                var pj = _mech.Parts[j];
                if (!pj.Posable || !(j == part || Under(j, part))) continue;
                List<float> from = null; float sign = 1f;
                string tail = Tail(pj.Key);
                if (src.Ch.TryGetValue(pj.Key, out var same)) from = same;
                else if (srcTails.TryGetValue(tail, out var limb)) from = limb;
                else
                {
                    string other = OtherSide(tail);
                    if (other != null && srcTails.TryGetValue(other, out var across))
                    {
                        from = across;
                        // (a turn mirrored left to right: the same angle about the axis mirrored as a turn's is; this
                        // part's own axis may point the other way)
                        if (byTail.TryGetValue(other, out int twin))
                        {
                            var a = _mech.Parts[twin].Axis;
                            sign = Vector3.Dot(new Vector3(a.X, -a.Y, -a.Z), pj.Axis) >= 0 ? 1f : -1f;
                        }
                    }
                }
                if (from != null) pairs.Add((pj.Key, from, sign, pj.Min, pj.Max));
            }
        }
        if (pairs.Count == 0) { Say($"'{sc.Name}' has nothing for {what}."); return; }
        var dst = Clip;
        if (dst == null)
        {
            dst = new RigClip { Length = src.Length, Loop = src.Loop, T = new List<float>(src.T), Loose = new List<bool>() };
            foreach (var (to, from, sign, lo, hi) in pairs) dst.Ch[to] = Fitted(from, dst.T.Count, lo, hi, sign);
            if (IsMachine) { string name = FreeClipName(); _rig.Clips[name] = dst; _state = name; }
            else { _rig.Clips[_state] = dst; _rig.States[_state] = _state; }
            _time = 0;
        }
        else
        {
            float k = dst.Length / MathF.Max(0.05f, src.Length);
            foreach (float ts in src.T)
            {
                float td = Math.Clamp(ts * k, 0f, dst.Length);
                if (dst.T.Count >= 48 || dst.T.Any(t => MathF.Abs(t - td) < MathF.Max(0.012f, dst.Length * 0.01f))) continue;
                var held = dst.Ch.ToDictionary(ch => ch.Key, ch => GridNpc.RigSample(dst, ch.Value, td));
                int at = dst.T.Count(t => t < td);
                dst.T.Insert(at, td); LooseInserted(dst, at);
                foreach (var ch in dst.Ch) ch.Value.Insert(Math.Min(at, ch.Value.Count), held[ch.Key]);
            }
            foreach (var (to, from, sign, lo, hi) in pairs)
            {
                var list = new List<float>(dst.T.Count);
                foreach (float t in dst.T) list.Add(Math.Clamp(sign * GridNpc.RigSample(src, from, t / k), lo, hi));
                dst.Ch[to] = list;
            }
        }
        _playing = false; MarkPlay();
        Changed();
        Say($"'{sc.Name}' put on {what}: {pairs.Count} joint(s).");
    }
}
