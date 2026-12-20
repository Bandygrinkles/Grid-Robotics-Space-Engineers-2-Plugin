using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using GridRobotics.Core;
using Vector3 = Keen.VRage.Library.Mathematics.Vector3;
using RigClip = GridRobotics.Game.GridNpc.RigClip;
using RigSubKey = GridRobotics.Game.GridNpc.RigSubKey;

namespace GridRobotics.Game;

/// <summary>
/// The rig editor's Key Menu, sub-keys and fine tuning, and the one slider for every joint's drag speed.
///
/// Key Menu (right click a key on the time bar, "Key Menu"): the key's parts, each with its value there; its sub-keys;
/// fine tuning.
///
/// Sub-keys: while a part is held with the left button, a right click keeps what has moved since it was grabbed (or
/// since the last right click) as a sub-key of the key being shaped: the parts that moved and by how much. The key's
/// values already hold the movement (the clip plays as it always did: nothing of this reaches the simulation); removing
/// a sub-key takes just its movement out of the key again.
///
/// Fine tuning: the editor plays the little stretch of time round one key, slowly, over and over. Grabbing a part stops
/// it on the key, so what is dragged is the key itself; let go, it plays on. Every change made meanwhile goes into that
/// key.
///
/// The slider beside the top bar's second row sets every joint's drag speed at once: each joint's own slider (its Block
/// Options) still sets it alone after.
/// </summary>
sealed partial class RigView
{
    // ================= every joint's drag speed at once =================
    RigBar _allSpeedBar; TextBlock _allSpeedText;

    Control BuildAllSpeed()
    {
        _allSpeedBar = NewBar(); _allSpeedBar.Min = 0; _allSpeedBar.Max = 1; _allSpeedBar.Value = 1; _allSpeedBar.Width = 190;
        _allSpeedBar.Changed = v => SetAllSpeed(v);
        // (Ctrl + click, or a right click: typed, as every number of the editor's)
        _allSpeedBar.CtrlClick = _allSpeedBar.RightClick = () => NumBegin("every joint's drag speed", 0.01f, DragSpeedMax, "0.0#", "m/s", v =>
        {
            double x = v >= DragSpeedMax - 0.05f ? 1.0 : Math.Cbrt(v / DragSpeedMax);
            _allSpeedBar.Value = x; _allSpeedBar.InvalidateVisual(); SetAllSpeed(x);
        });
        _allSpeedText = Txt("no limit", 12); _allSpeedText.Width = 76; FitValue(_allSpeedText, "no limit", "88.88 m/s");
        var label = Txt("All joints' drag speed", 12);
        return new Border { Background = _btn, CornerRadius = new CornerRadius(3), Padding = new Thickness(6, 0), Margin = new Thickness(2), Child = Row(label, _allSpeedBar, _allSpeedText) };
    }

    /// <summary>The slider moved (0..1; finer at the slow end): every joint of the mech shown gets that drag speed now.
    /// At its top: no limit, for any of them.</summary>
    void SetAllSpeed(double x)
    {
        if (_mech == null) return;
        bool none = x >= 0.995;
        float v = none ? DragSpeedMax : MathF.Round(DragSpeedMax * (float)(x * x * x) * 100f) / 100f;
        _rig.DragSpeed ??= new();
        int n = 0;
        foreach (var p in _mech.Parts)
        {
            if (!p.Posable || p.Gone) continue;
            if (none) _rig.DragSpeed.Remove(p.Key); else _rig.DragSpeed[p.Key] = v;
            n++;
        }
        _dirty = true; _dirtyAt = Environment.TickCount64; _blockSig = "";
        string text = none ? "no limit" : $"{v:0.0#} m/s";
        if (_allSpeedText.Text != text) _allSpeedText.Text = text;
        Say(none ? $"All {n} joints: no drag speed limit. Each joint's own slider (right click it, Block Options) still sets it alone."
                 : $"All {n} joints drag at {v:0.0#} m/s at most now. Each joint's own slider (right click it, Block Options) still sets it alone.");
    }

    // ================= sub-keys =================
    Dictionary<string, float> _subBase; int _subHeld = -1; bool _subRmbWas; float _subT;

    static Dictionary<string, float> ValuesAt(RigClip c, float t) => c.Ch.ToDictionary(ch => ch.Key, ch => GridNpc.RigSample(c, ch.Value, t));

    static List<RigSubKey> SubsOf(RigClip c) => c.Subs ??= new();

    /// <summary>Sub-keys whose key is gone go with it (a key removed any way).</summary>
    static void SubsTidy(RigClip c)
    {
        if (c?.Subs == null || c.Subs.Count == 0) return;
        c.Subs.RemoveAll(s => s == null || !c.T.Any(t => MathF.Abs(t - s.T) < 1e-3f));
    }

    /// <summary>Each refresh: Alt + right click while a part is held keeps what moved since it was grabbed as a sub-key of
    /// the key it is on (a right click without Alt keys the pose: KeyOnTheFly).</summary>
    void SubKeys()
    {
        var c = Clip;
        int held = _world ? _grab : (_gkDrag ? -1 : _drag);
        bool rmb = GridNpc.RigKeyDown(0x02);
        if (c == null || _mech == null || held < 0 || _gkOn || _demo) { _subHeld = -1; _subBase = null; _subRmbWas = rmb; return; }
        // (while the clip plays: the key the play head is nearest)
        float tNow = _fineOn ? _fineT : _playing && c.T.Count > 0 ? c.T[NearKey(c, _time)] : _time;
        if (held != _subHeld || _subBase == null || MathF.Abs(tNow - _subT) > 1e-3f)   // (grabbed just now, or moved on to another key while held)
        {
            _subHeld = held; _subT = tNow;
            _subBase = ValuesAt(c, _subT);
        }
        // (Alt + right click: a sub-key; a right click without Alt keys the pose: KeyOnTheFly)
        bool subKey = GridNpc.RigKeyDown(0x12);
        if (rmb && !_subRmbWas && subKey) AddSubKey(c);
        _subRmbWas = rmb;
    }

    // ---- a sub-key played by itself ----
    RigSubKey _subPlay; long _subPlayAt;

    /// <summary>How much of the played sub-key's movement is in the pose shown now (0: none of it, 1: all, as the key
    /// has it): none for a moment, eased in, held, eased out, over and over.</summary>
    float SubW()
    {
        float u = (Environment.TickCount64 - _subPlayAt) % 2400 / 2400f;
        static float S(float x) => x * x * (3f - 2f * x);
        return u < 0.12f ? 0f : u < 0.55f ? S((u - 0.12f) / 0.43f) : u < 0.8f ? 1f : 1f - S((u - 0.8f) / 0.2f);
    }

    /// <summary>What a channel shows less (or more) than its key has, while a sub-key of that key is played by itself.</summary>
    float SubAdj(string key) => _subPlay != null && (_world ? _grab : _drag) < 0 && _subPlay.D != null && _subPlay.D.TryGetValue(key, out float by) ? (SubW() - 1f) * by : 0f;   // (never while a part is held: what is dragged is the key itself)

    void SubPlayToggle(RigSubKey s)
    {
        if (ReferenceEquals(_subPlay, s)) { _subPlay = null; _keySig = ""; Say("Its sub-key's own movement is no longer played."); return; }
        FineEnd(null);
        _subPlay = s; _subPlayAt = Environment.TickCount64; _playing = false; MarkPlay(); EndDemo(); _time = s.T; _touched = true; _keySig = "";
        Say($"Playing this sub-key's own movement, over and over: the key without it, then with it ({s.Name}). The rest of the key stays as it is. Click Play again to stop; grabbing a part stops it too.");
    }

    /// <summary>Each refresh: the sub-key played stays on its key; ended when its key or its clip is gone, or a part is held.</summary>
    void SubPlayTick()
    {
        if (_subPlay == null) return;
        var c = Clip;
        bool held = (_world ? _grab : _drag) >= 0;
        if (c == null || _keyPanel == null || held || _playing || _demo || _gkOn || c.Subs == null || !c.Subs.Contains(_subPlay) || KeyAtTime(c, _subPlay.T) < 0) { _subPlay = null; _keySig = ""; return; }
        _time = _subPlay.T;
    }

    // ---- sub-keys and whole keys copied ----
    RigSubKey _subCopy; Dictionary<string, float> _keyCopy; List<RigSubKey> _keyCopySubs; float _keyCopyT;

    void CopySubKey(RigSubKey s) { _subCopy = s.Clone(); _keySig = ""; Say($"Sub-key copied ({s.Name}). Open another key's Key Menu and paste it there: its movement is added to that key."); }

    void PasteSubKey(float t)
    {
        var c = Clip;
        if (c == null || _subCopy == null) return;
        int at = KeyAtTime(c, t);
        if (at < 0) return;
        var d = new Dictionary<string, float>();
        foreach (var (key, by) in _subCopy.D)
        {
            if (!c.Ch.TryGetValue(key, out var ch) || at >= ch.Count) continue;
            float v = ch[at] + by;
            var part = key.Contains('#') || c.Free ? null : _mech?.Parts.FirstOrDefault(x => x.Key == key);
            if (part != null) v = Math.Clamp(v, part.Min, part.Max);   // (a joint's own value stays in its range)
            if (MathF.Abs(v - ch[at]) < 1e-5f) continue;
            d[key] = v - ch[at]; ch[at] = v;
        }
        if (d.Count == 0) { Say("Nothing of that sub-key can be added here: its parts aren't custom in this clip, or are at their limits already."); return; }
        SubsOf(c).Add(new RigSubKey { T = c.T[at], Name = _subCopy.Name, D = d });
        _keySig = ""; _subBase = null;
        Changed();
        Say($"Sub-key pasted onto the key at {c.T[at]:0.00} s: {_subCopy.Name}.");
    }

    void CopyKey(float t)
    {
        var c = Clip;
        int k = c == null ? -1 : KeyAtTime(c, t);
        if (k < 0) return;
        _keyCopy = c.Ch.Where(ch => k < ch.Value.Count).ToDictionary(ch => ch.Key, ch => ch.Value[k]);
        _keyCopySubs = SubsOf(c).Where(x => x != null && MathF.Abs(x.T - c.T[k]) < 1e-3f).Select(x => x.Clone()).ToList();
        _keyCopyT = c.T[k];
        Say($"Key at {c.T[k]:0.00} s copied ({_keyCopy.Count(x => !x.Key.Contains('#'))} part(s){(_keyCopySubs.Count > 0 ? $", {_keyCopySubs.Count} sub-key(s)" : "")}). Right click an empty place on the time bar: Copy Key Here.");
    }

    /// <summary>The copied key put at a time: a new key there, or (onto: a key that is there) in that key's place.</summary>
    void PasteKey(float t)
    {
        var c = Clip;
        if (c == null) return;
        if (_keyCopy == null) { Say("No key copied yet: right click a key, Copy Key."); return; }
        FineEnd(null); _subPlay = null;
        _playing = false; MarkPlay(); EndDemo();
        _time = Math.Clamp(t, 0f, c.Length);
        int at = KeyHere(c);
        int set = 0;
        foreach (var (key, v) in _keyCopy)
            if (c.Ch.TryGetValue(key, out var ch) && at < ch.Count) { ch[at] = v; if (!key.Contains('#')) set++; }
        var subs = SubsOf(c);
        subs.RemoveAll(x => x == null || MathF.Abs(x.T - c.T[at]) < 1e-3f);
        foreach (var x in _keyCopySubs ?? new()) { var y = x.Clone(); y.T = c.T[at]; y.D = y.D.Where(e => c.Ch.ContainsKey(e.Key)).ToDictionary(e => e.Key, e => e.Value); if (y.D.Count > 0) subs.Add(y); }
        _keySig = ""; _subBase = null; _touched = true;
        Changed();
        Say(set == 0 ? "None of the copied key's parts are custom in this clip: the key here is as the clip had it."
                     : $"The key from {_keyCopyT:0.00} s is copied to {c.T[at]:0.00} s ({set} part(s)).");
    }

    // ---- its clip's loop points ----
    void SetLoopPoint(bool start, float t)
    {
        var c = Clip;
        if (c == null) return;
        t = Math.Clamp(t, 0f, c.Length);
        float from = Math.Clamp(c.LoopFrom, 0f, c.Length), to = c.LoopTo > 0f ? MathF.Min(c.LoopTo, c.Length) : c.Length;
        if (start) { from = t; if (to - from < 0.05f) to = c.Length; }
        else { to = t; if (to - from < 0.05f) from = 0f; }
        if (to - from < 0.05f) { Say("Its loop needs some time between its start and its end."); return; }
        c.LoopFrom = from; c.LoopTo = to >= c.Length - 1e-3f ? 0f : to;
        bool was = c.Loop; c.Loop = true;
        Changed();
        Say($"Loop {(start ? "start" : "end")} at {t:0.00} s: it plays from its beginning to {to:0.00} s, then round from {from:0.00} s to {to:0.00} s{(was ? "" : " (Loop is on now)")}. Right click the time bar, Clear the loop points, for the whole clip again.");
    }

    void ClearLoopPoints()
    {
        var c = Clip;
        if (c == null) return;
        c.LoopFrom = 0f; c.LoopTo = 0f;
        Changed();
        Say("Its loop is the whole clip again.");
    }

    bool HasLoopPoints(RigClip c) => c != null && (c.LoopFrom > 1e-3f || c.LoopTo > 1e-3f);

    string ValueText(string key, float v)
    {
        int root = Array.IndexOf(GridNpc.RigRoot, key);
        if (root == 0) return $"{v:+0.00;-0.00} m";
        if (root > 0) return $"{v * 180 / MathF.PI:+0;-0} deg";
        var p = _mech?.Parts.FirstOrDefault(x => x.Key == key);
        return p != null && p.Kind == 1 ? $"{v:+0.00;-0.00} m" : $"{v * 180 / MathF.PI:+0;-0} deg";
    }

    string KeyLabel(string key)
    {
        int root = Array.IndexOf(GridNpc.RigRoot, key);
        if (root >= 0) return new[] { "whole body: up and down", "whole body: pitch", "whole body: roll", "whole body: turn" }[root];
        var p = _mech?.Parts.FirstOrDefault(x => x.Key == key);
        return p != null ? Short(p.Label) : Leaf(key);
    }

    void AddSubKey(RigClip c)
    {
        int at = KeyAtTime(c, _subT);
        if (at < 0) { Say("Nothing has moved yet: move the part you hold, then Alt + right click to keep that movement as a sub-key."); return; }
        var d = new Dictionary<string, float>();
        foreach (var ch in c.Ch)
        {
            if (at >= ch.Value.Count) continue;
            float was = _subBase != null && _subBase.TryGetValue(ch.Key, out float w) ? w : DefaultOf(ch.Key.Contains('#') ? ch.Key : ch.Key);
            float by = ch.Value[at] - was;
            if (MathF.Abs(by) > 1e-4f) d[ch.Key] = by;
        }
        if (d.Count == 0) { Say("It hasn't moved since you grabbed it (or since the last sub-key): nothing to keep."); return; }
        string name = SubName(d);
        var subs = SubsOf(c);
        // (a sub-key of this key picked on the time bar's lower half: what moved is added to it)
        if (SubPickedOf(c, c.T[at]) is RigSubKey into)
        {
            foreach (var (key, by) in d) into.D[key] = (into.D.TryGetValue(key, out float had) ? had : 0f) + by;
            _subBase = ValuesAt(c, c.T[at]); _keySig = ""; _subMarkSig = "";
            Changed();
            Say($"Added to the picked sub-key on the key at {c.T[at]:0.00} s: {name}.");
            return;
        }
        subs.Add(new RigSubKey { T = c.T[at], Name = name, D = d });
        _subBase = ValuesAt(c, c.T[at]);
        _keySig = "";
        Changed();
        Say($"Sub-key {subs.Count(s => MathF.Abs(s.T - c.T[at]) < 1e-3f)} kept on the key at {c.T[at]:0.00} s: {name}. Right click the key, Key Menu, to see or remove it.");
    }

    /// <summary>A sub-key's name from its movement: its three biggest parts' changes, and how many more.</summary>
    string SubName(Dictionary<string, float> d)
    {
        var named = d.Where(x => !x.Key.Contains('#')).OrderByDescending(x => MathF.Abs(x.Value)).Take(3).Select(x => $"{KeyLabel(x.Key)} {ValueText(x.Key, x.Value)}").ToList();
        int parts = d.Keys.Select(k => k.Contains('#') ? k[..k.IndexOf('#')] : k).Distinct().Count();
        return named.Count > 0 ? string.Join(", ", named) + (parts > named.Count ? $" and {parts - named.Count} more" : "") : $"{parts} part(s) turned off their joints' axes";
    }

    void RemoveSubKey(RigClip c, RigSubKey s)
    {
        var subs = SubsOf(c);
        if (!subs.Remove(s)) return;
        int at = KeyAtTime(c, s.T);
        if (at >= 0)
            foreach (var (key, by) in s.D)
            {
                if (!c.Ch.TryGetValue(key, out var ch) || at >= ch.Count) continue;
                float v = ch[at] - by;
                // (a joint's own value stays in its range)
                var p = key.Contains('#') ? null : _mech?.Parts.FirstOrDefault(x => x.Key == key);
                if (p != null) v = Math.Clamp(v, p.Min, p.Max);
                ch[at] = v;
            }
        _keySig = ""; _subBase = null;
        Changed();
        Say($"Sub-key removed: its movement ({s.Name}) is out of the key at {s.T:0.00} s again.");
    }

    // ================= fine tuning =================
    bool _fineOn; float _fineT = -1f; long _fineHoldUntil;
    const float FineRate = 0.25f;

    /// <summary>The stretch of time played round the key being fine tuned: halfway to its neighbours (0.4 s at most
    /// each way, 0.1 s at least).</summary>
    (float Lo, float Hi) FineSpan(RigClip c, int k)
    {
        float t = c.T[k];
        float before = k > 0 ? t - c.T[k - 1] : c.Loop && c.T.Count > 1 ? t + c.Length - c.T[^1] : 0f;
        float after = k < c.T.Count - 1 ? c.T[k + 1] - t : c.Loop && c.T.Count > 1 ? c.Length - t + c.T[0] : 0f;
        float lo = MathF.Max(0f, t - Math.Clamp(before * 0.5f, 0.1f, 0.4f)), hi = MathF.Min(c.Length, t + Math.Clamp(after * 0.5f, 0.1f, 0.4f));
        return (lo, hi);
    }

    /// <summary>Each refresh: the fine-tuned key's stretch of time plays slowly, over and over; stopped on the key while a
    /// part is held (and a moment after any change), so what is changed is the key itself.</summary>
    void FineTick(RigClip clip, float dt, long now)
    {
        if (!_fineOn) return;
        int k = clip == null ? -1 : KeyAtTime(clip, _fineT);
        if (k < 0 || _demo || _gkOn || IsMachine && clip == null) { FineEnd(null); return; }
        if (_playing) { _playing = false; MarkPlay(); }
        bool held = (_world ? _grab : _drag) >= 0 || _typeId != null;
        if (held) _fineHoldUntil = now + 500;
        if (now < _fineHoldUntil) { _time = _fineT; return; }
        var (lo, hi) = FineSpan(clip, k);
        _time += dt * FineRate;
        if (_time > hi || _time < lo) _time = lo;
    }

    void FineBegin(float t)
    {
        var c = Clip;
        if (c == null || KeyAtTime(c, t) < 0) return;
        _fineOn = true; _fineT = c.T[KeyAtTime(c, t)]; _time = _fineT; _fineHoldUntil = Environment.TickCount64 + 400;
        _playing = false; MarkPlay(); EndDemo(); _keySig = ""; _touched = true;
        Say($"Fine tuning the key at {_fineT:0.00} s: the time round it plays slowly, over and over. Grab a part to change the key (it stops on the key while you hold it); every change goes into this key. Alt + right click while holding keeps a sub-key.");
    }

    void FineEnd(string why)
    {
        if (!_fineOn) return;
        _fineOn = false; _keySig = "";
        if (_fineT >= 0) _time = _fineT;
        if (why != null) Say(why);
    }

    // ================= the Key Menu =================
    Border _keyPanel; StackPanel _keyBox; string _keySig = ""; float _keyMenuT = -1f; int _keyMenuFor; string _keyMenuState;

    void OpenKey(float t)
    {
        if (_overlay == null || _mech == null || Clip == null) return;
        CloseKey(); CloseState(); CloseLimb(); if (_blockPanel != null) CloseBlock();
        _keyMenuT = t; _keyMenuFor = _selId; _keyMenuState = _state; _keySig = "";
        _keyBox = new StackPanel { Width = 430 };
        _keyPanel = new Border { Background = _menuBg, BorderBrush = _fill, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(8), Child = _keyBox };
        Canvas.SetLeft(_keyPanel, Math.Max(332, Bounds.Width - 360 - 460)); Canvas.SetTop(_keyPanel, 96);   // (beside the clip's panel, on its left)
        _overlay.Children.Add(_keyPanel);
        KeyRefresh();
    }

    void CloseKey()
    {
        var p = _keyPanel;
        if (p == null) return;
        _keyPanel = null; _keyBox = null; _keySig = "";
        try { _overlay.Children.Remove(p); } catch { }
    }

    /// <summary>Each refresh while the Key Menu is open: made again when what it shows changed.</summary>
    void KeyRefresh()
    {
        if (_keyPanel == null) { _subPlay = null; return; }
        SubPlayTick();
        var c = Clip;
        int k = c == null ? -1 : KeyAtTime(c, _keyMenuT);
        if (_mech == null || _selId != _keyMenuFor || _state != _keyMenuState || k < 0) { CloseKey(); return; }
        float t = c.T[k];
        var subs = SubsOf(c).Where(s => MathF.Abs(s.T - t) < 1e-3f).ToList();
        bool fine = _fineOn && MathF.Abs(_fineT - t) < 1e-3f;
        var sb = new System.Text.StringBuilder();
        foreach (var ch in c.Ch) if (k < ch.Value.Count) sb.Append(ch.Key).Append('=').Append(ch.Value[k].ToString("0.###")).Append(';');
        string sig = $"{_subCopy != null}|{(_subPlay == null ? -1 : subs.IndexOf(_subPlay))}|{_selId}|{_state}|{_ruleClip}|{k}|{t:0.###}|{c.T.Count}|{fine}|{IsLoose(c, k)}|{subs.Count}|{string.Join("/", subs.Select(s => s.Name))}|{sb}";
        if (sig == _keySig) return;
        _keySig = sig;
        var box = _keyBox;
        box.Children.Clear();
        box.Children.Add(Txt("KEY MENU", 14, bold: true));
        box.Children.Add(Txt($"key {k + 1} of {c.T.Count}, at {t:0.00} s of {c.Length:0.00} s  ·  {(IsLoose(c, k) ? "loose (it can be dragged along the time bar)" : "static (it stays put)")}", 12, _dim, wrap: true));

        box.Children.Add(Stepper("its time", $"{t:0.00} s",
            () => { var cc = Clip; if (cc != null) MoveKeyTo(KeyAtTime(cc, _keyMenuT), _keyMenuT - 0.05f); },
            () => { var cc = Clip; if (cc != null) MoveKeyTo(KeyAtTime(cc, _keyMenuT), _keyMenuT + 0.05f); },
            0f, c.Length, "0.00", "s", v => { var cc = Clip; if (cc != null) MoveKeyTo(KeyAtTime(cc, _keyMenuT), v); }));

        box.Children.Add(Txt("FINE TUNING", 12, bold: true, top: 8));
        var fb = Btn(fine ? "Fine tuning: on" : "Fine tuning: off", () => { if (_fineOn && MathF.Abs(_fineT - t) < 1e-3f) FineEnd("Fine tuning off."); else FineBegin(t); });
        fb.Background = fine ? _btnOn : _btn;
        box.Children.Add(Row(fb));
        box.Children.Add(Txt("On: the little stretch of time round this key plays slowly, over and over. Grab a part and it stops on the key while you move it, then plays on, so you see the change in motion. Every change goes into this key.", 11, _dim, wrap: true));

        box.Children.Add(Txt("SUB-KEYS", 12, bold: true, top: 8));
        if (subs.Count == 0)
            box.Children.Add(Txt("None. Hold a part with the left button, move it, and Alt + right click while still holding it: what moved since you grabbed it (or since the last one) is kept here as a sub-key, which can be removed again by itself.", 11, _dim, wrap: true));
        else
            for (int j = 0; j < subs.Count; j++)
            {
                var s = subs[j];
                var name = Txt($"{j + 1}. {s.Name}", 12, wrap: true); name.Width = 222;
                bool playing = ReferenceEquals(_subPlay, s);
                var play = Btn(playing ? "Stop" : "Play", () => SubPlayToggle(s));
                play.Background = playing ? _btnOn : _btn;
                box.Children.Add(Row(name, play, Btn("Copy", () => CopySubKey(s)), Btn("Remove", () => { var cc = Clip; if (cc != null) { if (ReferenceEquals(_subPlay, s)) _subPlay = null; RemoveSubKey(cc, s); } })));
            }
        if (subs.Count > 0) box.Children.Add(Txt("Play: that sub-key's movement alone, over and over, on what the editor shows (the picture, the live window, the mech held in the world).", 11, _dim, wrap: true));
        if (_subCopy != null) box.Children.Add(Row(Btn($"Paste the copied sub-key here", () => PasteSubKey(t)), Txt(_subCopy.Name.Length > 34 ? _subCopy.Name[..34] + "..." : _subCopy.Name, 11, _dim)));

        box.Children.Add(Txt("ITS PARTS", 12, bold: true, top: 8));
        var parts = new WrapPanel();
        var inSubs = new HashSet<string>(subs.SelectMany(s => s.D.Keys).Select(x => x.Contains('#') ? x[..x.IndexOf('#')] : x));
        int shown = 0;
        foreach (var ch in c.Ch.Where(x => !x.Key.Contains('#')).OrderBy(x => Array.IndexOf(GridNpc.RigRoot, x.Key) >= 0 ? 0 : 1).ThenBy(x => PartOrder(x.Key)))
        {
            if (k >= ch.Value.Count) continue;
            float off = 0f;
            if (c.Free && c.Ch.TryGetValue(ch.Key + GridNpc.RigRes[0], out var rx) && c.Ch.TryGetValue(ch.Key + GridNpc.RigRes[1], out var ry) && c.Ch.TryGetValue(ch.Key + GridNpc.RigRes[2], out var rz) && k < rx.Count && k < ry.Count && k < rz.Count)
                off = new Vector3(rx[k], ry[k], rz[k]).Length() * 180f / MathF.PI;
            var line = Txt($"{KeyLabel(ch.Key)}: {ValueText(ch.Key, ch.Value[k]).TrimStart('+')}{(off > 0.5f ? $" (+{off:0} off its axis)" : "")}", 11, inSubs.Contains(ch.Key) ? _custom : _fg);
            line.Width = 208; line.TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis;
            parts.Children.Add(line);
            if (++shown >= 40) break;
        }
        box.Children.Add(parts);
        if (inSubs.Count > 0) box.Children.Add(Txt("In green: parts one of its sub-keys moved.", 11, _dim));

        var foot = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        foot.Children.Add(Btn("Copy Key", () => CopyKey(t)));
        foot.Children.Add(Btn("Remove this key", () => { var cc = Clip; if (cc != null) { RemoveKeyAt(KeyAtTime(cc, t)); } }));
        foot.Children.Add(Btn("Close", CloseKey));
        box.Children.Add(foot);
    }

    int PartOrder(string key)
    {
        if (_mech == null) return 0;
        for (int i = 0; i < _mech.Parts.Length; i++) if (_mech.Parts[i].Key == key) return i;
        return int.MaxValue;
    }
}
