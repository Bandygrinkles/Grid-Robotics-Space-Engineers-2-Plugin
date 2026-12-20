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
/// A regular grid's states and clips in the editor. Its STATES, where a mech's are: how it moves (idle, walk, run, back,
/// the strafes, the turns, fly: read from its motion, RigMachines.cs) and its custom states (the Custom States tab's, kept
/// with its clips); each plays a clip of the grid's (its rig's States, as the grid plays them by itself: MachineAuto; a
/// custom state's other clip: its own Clip). Its CLIPS below, with their buttons and menu as they were. A custom state's
/// clip and the states made or removed here go through the Custom States tab's own command (GridNpc.CustomPut), so the tab
/// and the editor always agree.
/// </summary>
sealed partial class RigView
{
    static readonly string[] MachineMotion = { "idle", "walk", "run", "back", "strafe_left", "strafe_right", "turn_left", "turn_right", "fly" };
    string _mState = "idle";   // a regular grid's state picked in its STATES list (the clip open is _state)
    int _clipScroll;
    Control _demoRow, _customRow, _backRow;   // a mech's buttons under its states
    StackPanel _clipsBox, _clipsPanel; TextBlock _clipsHead, _clipsHint; Border _mPlayBtn, _mLoopBtn;

    IEnumerable<string> MachineStatesAll() => MachineMotion.Concat(CustomNames());
    bool MachineStateOk(string s) => !string.IsNullOrEmpty(s) && (Array.IndexOf(MachineMotion, s) >= 0 || IsCustomState(s));

    /// <summary>The clip a regular grid's state plays (null: none): a custom state's other clip, else its own (the rig's States).</summary>
    string MachineClipOf(string s)
    {
        if (string.IsNullOrEmpty(s) || _rig == null) return null;
        var cs = CustomOf(s);
        // (as the grid plays it, CustomClip and MachineAuto: a clip with no keys is none; a custom state's other clip, else its own)
        if (cs != null && !string.IsNullOrEmpty(cs.Clip) && _rig.Clips.TryGetValue(cs.Clip, out var other) && other.T.Count > 0) return cs.Clip;
        return _rig.States != null && _rig.States.TryGetValue(s, out var n) && !string.IsNullOrEmpty(n) && _rig.Clips.TryGetValue(n, out var own) && own.T.Count > 0 ? n : null;
    }

    /// <summary>The CLIPS section under a regular grid's states: its clips, their buttons, the wheel and the heading's menu.</summary>
    Control BuildMachineClips()
    {
        _clipsBox = new StackPanel { IsVisible = false };
        _clipsHead = Txt("CLIPS", 14, bold: true, top: 10); _clipsBox.Children.Add(_clipsHead);
        _clipsHint = Txt("this grid's own clips: its hinges, rotors and pistons go where a clip has them, by their own motors. A timer block on it named \"Rig: play <clip>\" plays one. Right click one for its menu.", 11, _dim, wrap: true);
        _clipsBox.Children.Add(_clipsHint);
        _clipsPanel = new StackPanel(); _clipsBox.Children.Add(_clipsPanel);
        _mPlayBtn = Btn("Play on the grid", () => ToggleDemo(false));
        _mLoopBtn = Btn("Loop on the grid", () => ToggleDemo(true));
        _clipsBox.Children.Add(Row(_mPlayBtn, _mLoopBtn));
        _clipsBox.Children.Add(Row(Btn("New clip", NewClip), Btn("Rename clip", RenameClip), Btn("Delete clip", BackToDynamic)));
        _clipsPanel.PointerWheelChanged += (_, e) => { e.Handled = true; _clipScroll = Math.Max(0, _clipScroll - (e.Delta.Y > 0 ? 1 : -1)); _listsSig = ""; };
        foreach (var head in new[] { _clipsHead, _clipsHint })
        {
            var h = head;
            h.Background = Brushes.Transparent;
            h.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(h).Properties.IsRightButtonPressed) return;
                e.Handled = true;
                try { StateRowMenu(_state, h, e.GetPosition(h)); } catch (Exception ex) { ModLog.Error("rig editor: the clips' menu", ex); }
            };
        }
        return _clipsBox;
    }

    /// <summary>Each refresh: a regular grid shows its CLIPS section and its own buttons there; a mech its buttons under its states.</summary>
    void MachineLabels(bool mc)
    {
        if (_clipsBox == null) return;
        if (_clipsBox.IsVisible != mc) _clipsBox.IsVisible = mc;
        foreach (var r in new[] { _demoRow, _customRow, _backRow }) if (r != null && r.IsVisible == mc) r.IsVisible = !mc;
        if (!mc) return;
        static void Name(Border b, string text) { var t = (TextBlock)b.Child; if (t.Text != text) t.Text = text; }
        Name(_mPlayBtn, _demo && !_demoLoop ? "Stop playing" : "Play on the grid");
        Name(_mLoopBtn, _demo && _demoLoop ? "Stop looping" : "Loop on the grid");
    }

    /// <summary>A regular grid's state's row in its STATES list.</summary>
    void MachineStateRow(string s)
    {
        var cs = CustomOf(s);
        string clip = MachineClipOf(s);
        var name = new TextBlock { Text = s.Replace('_', ' '), FontSize = 13, Foreground = _fg, Width = 150, VerticalAlignment = VerticalAlignment.Center };
        string what = (cs != null ? "custom state  · " : "") + (clip != null ? $"plays '{clip}'" : "no clip") + (cs != null && !cs.On ? "  · off" : "");
        var whatT = new TextBlock { Text = what, FontSize = 12, Foreground = clip != null || cs != null ? _custom : _dim, VerticalAlignment = VerticalAlignment.Center };
        var row = new Border { Background = s == _mState ? _rowSel : _row, Padding = new Thickness(4, 2), Child = Row(name, whatT) };
        row.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            try
            {
                // (a right click: the state picked, the clip open left open, so its menu can give the state that clip)
                if (e.GetCurrentPoint(row).Properties.IsRightButtonPressed) { _mState = s; _listsSig = ""; MachineStateMenu(s, row, e.GetPosition(row)); }
                else MachinePickState(s);
            }
            catch (Exception ex) { ModLog.Error("rig editor: a regular grid's state", ex); }
        };
        _statesPanel.Children.Add(row);
    }

    /// <summary>A regular grid's CLIPS list (its clips, a window the wheel scrolls); nothing for a mech.</summary>
    void MachineClipRows()
    {
        if (_clipsPanel == null) return;
        _clipsPanel.Children.Clear();
        if (!IsMachine) return;
        var all = _rig.Clips.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToArray();
        const int max = 5;
        int at = Array.IndexOf(all, _state);   // (the clip open comes into the window)
        if (at >= 0 && at < _clipScroll) _clipScroll = at; else if (at >= _clipScroll + max) _clipScroll = at - max + 1;
        _clipScroll = Math.Clamp(_clipScroll, 0, Math.Max(0, all.Length - max));
        if (all.Length == 0) { _clipsPanel.Children.Add(Txt("none yet: New clip makes one", 11, _dim)); return; }
        if (_clipScroll > 0) _clipsPanel.Children.Add(Txt($"{_clipScroll} more above (mouse wheel)", 11, _dim));
        var states = MachineStatesAll().ToArray();
        foreach (var c in all.Skip(_clipScroll).Take(max))
        {
            var uses = states.Where(st => MachineClipOf(st) == c).Select(st => st.Replace('_', ' ')).ToList();
            var name = new TextBlock { Text = c, FontSize = 13, Foreground = _fg, Width = 150, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            var whatT = new TextBlock { Text = uses.Count > 0 ? "in: " + string.Join(", ", uses) : "your clip", FontSize = 12, Foreground = _custom, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 170 };
            var row = new Border { Background = c == _state ? _rowSel : _row, Padding = new Thickness(4, 2), Child = Row(name, whatT) };
            string cn = c;
            row.PointerPressed += (_, e) =>
            {
                e.Handled = true;
                try { PickState(cn); if (e.GetCurrentPoint(row).Properties.IsRightButtonPressed) StateRowMenu(cn, row, e.GetPosition(row)); }
                catch (Exception ex) { ModLog.Error("rig editor: picking a clip", ex); }
            };
            _clipsPanel.Children.Add(row);
            _stateRows.Add((row, cn));   // (a saved clip dropped on it takes its place, as before)
        }
        int after = all.Length - max - _clipScroll;
        if (after > 0) _clipsPanel.Children.Add(Txt($"{after} more below (mouse wheel)", 11, _dim));
    }

    /// <summary>A regular grid's state picked: the clip it plays is opened (none: said how to give it one).</summary>
    void MachinePickState(string s)
    {
        _mState = s; _listsSig = "";
        var clip = MachineClipOf(s);
        if (clip != null) { PickState(clip); return; }
        string label = s.Replace('_', ' ');
        Say($"'{label}' plays no clip yet: open a clip below (CLIPS) or make one (New clip), then right click '{label}': Play it in '{label}'.");
    }

    /// <summary>A regular grid's state right-clicked (or its STATES heading): its menu.</summary>
    void MachineStateMenu(string s, Control anchor, Point at)
    {
        if (_mech == null || !IsMachine) return;
        string label = (s ?? "").Replace('_', ' ');
        var cs = CustomOf(s);
        var items = new List<(string, Action, Action)>();
        if (MachineStateOk(s))
        {
            if (!string.IsNullOrEmpty(_state) && _rig.Clips.ContainsKey(_state) && MachineClipOf(s) != _state) items.Add(($"Play '{_state}' in '{label}'", () => MachineAssign(s, _state), null));
            if (MachineClipOf(s) != null || (cs != null && !string.IsNullOrEmpty(cs.Clip))) items.Add(($"No clip in '{label}'", () => MachineAssign(s, null), null));
        }
        items.Add(("Add State (a custom state)", MachineAddState, null));
        if (cs != null) items.Add(($"Remove State '{label}'", () => MachineRemoveState(s), null));
        MenuEx(anchor, at, cs != null ? "When it plays and what it does then: the Custom States tab." : MachineStateOk(s) ? $"'{label}': read from how the grid moves; its clip plays while it does." : null, items.ToArray());
    }

    /// <summary>A regular grid's state given a clip (null: none). A custom state's through the Custom States tab's command.</summary>
    void MachineAssign(string s, string clip)
    {
        if (!MachineStateOk(s)) return;
        string label = s.Replace('_', ' ');
        var cs = CustomOf(s);
        if (cs != null)
        {
            var list = (_rig.Custom ?? new()).Where(c => c != null).Select(c => c.Clone()).ToList();
            var mine = list.FirstOrDefault(c => c.Name == s);
            if (mine == null) return;
            mine.Clip = clip ?? "";
            cs.Clip = clip ?? "";   // (the editor's copy at once; the tab's from its command)
            int id = _selId;
            Send(() => GridNpc.CustomPut(id, list));
            if (clip == null && _rig.States.Remove(s)) Changed();
        }
        else
        {
            UndoNote();
            if (clip == null) _rig.States.Remove(s); else _rig.States[s] = clip;
            Changed();
        }
        _listsSig = "";
        Say(clip == null ? $"'{label}' plays no clip now."
            : cs != null ? $"'{label}' plays '{clip}' now, while its conditions hold (the Custom States tab)."
            : $"'{label}' plays '{clip}' now: while the grid is {label} (read from how it moves) and nothing else plays on it, round and round on its own motors.");
    }

    /// <summary>A new custom state of the regular grid's (named as typed), made with the Custom States tab's command.</summary>
    void MachineAddState()
    {
        if (_mech == null || !IsMachine) return;
        int id = _selId;
        NameBegin("a name for the new custom state", "", name =>
        {
            var list = (_rig.Custom ?? new()).Where(c => c != null).Select(c => c.Clone()).ToList();
            if (list.Count >= GridNpc.CustomMax) { Say($"It has {GridNpc.CustomMax} custom states already."); return; }
            string stem = name.Trim().Length > 0 ? name.Trim() : "state", made = stem; int k = 2;
            if (!GridNpc.CustomNameOk(stem)) { Say($"'{stem}' can't be a state's name: up to 24 letters, digits, spaces or '-', and not one of the grid's own states (idle, walk, ...)."); return; }
            while (list.Any(c => c.Name.Equals(made, StringComparison.OrdinalIgnoreCase)) || Array.IndexOf(MachineMotion, made) >= 0) made = $"{stem} {k++}";
            if (!GridNpc.CustomNameOk(made)) { Say($"'{made}' is too long for a state's name (24 at most)."); return; }
            list.Add(new CustomState { Name = made });
            Send(() => GridNpc.CustomPut(id, list));
            _mState = made; _listsSig = "";
            Say($"'{made}' is a custom state of this grid now: right click it to give it the clip open now. When it plays: the Custom States tab.");
        });
    }

    /// <summary>A custom state removed, a regular grid's or a mech's (its own clip with it; its other clips stay), with the
    /// tab's command.</summary>
    void MachineRemoveState(string s)
    {
        if (CustomOf(s) == null) return;
        var list = (_rig.Custom ?? new()).Where(c => c != null && c.Name != s).Select(c => c.Clone()).ToList();
        int id = _selId;
        Send(() => GridNpc.CustomPut(id, list));
        if (_mState == s) _mState = "idle";
        // (a mech's picked state: idle instead, as the tab's sync would have it)
        if (!IsMachine && _state == s) { _ruleClip = null; _state = "idle"; _time = 0; _playing = false; MarkPlay(); }
        _listsSig = "";
        Say($"'{s.Replace('_', ' ')}' is no custom state of this {(IsMachine ? "grid" : "mech")} now (its own clip went with it; its other clips stay).");
    }

    /// <summary>A regular grid's clip renamed or deleted: the states that played it follow (renamed: they play the new name;
    /// deleted: none). A custom state's with the tab's command.</summary>
    void MachineClipMoved(string from, string to)
    {
        if (_rig?.States == null || string.IsNullOrEmpty(from)) return;
        foreach (var k in _rig.States.Where(kv => kv.Value == from).Select(kv => kv.Key).ToList())
        {
            if (to == null) _rig.States.Remove(k); else _rig.States[k] = to;
        }
        var list = (_rig.Custom ?? new()).Where(c => c != null).Select(c => c.Clone()).ToList();
        bool any = false;
        foreach (var c in list) if (c.Clip == from) { c.Clip = to ?? ""; any = true; }
        if (!any) return;
        foreach (var c in _rig.Custom ?? new()) if (c != null && c.Clip == from) c.Clip = to ?? "";
        int id = _selId;
        Send(() => GridNpc.CustomPut(id, list));
    }
}
