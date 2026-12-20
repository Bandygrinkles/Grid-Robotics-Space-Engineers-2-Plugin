using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using GridRobotics.Core;
using RigClip = GridRobotics.Game.GridNpc.RigClip;
using RigRule = GridRobotics.Game.GridNpc.RigRule;

namespace GridRobotics.Game;

/// <summary>
/// The states list's own menu. A mech's or robot's states are the ones it has by itself (idle, walk, fly, ...): one
/// can be copied onto another, emptied, saved and loaded. A regular grid's states are its clips, each with a name of
/// its own: added, renamed, removed, copied, saved and loaded. The list scrolls (the mouse wheel) when it is longer
/// than its place.
/// </summary>
sealed partial class RigView
{
    RigStateLibrary.Saved _stateCopy;
    int _stateScroll; string _stateSeen;

    /// <summary>The states shown now: the window of the list the wheel has scrolled to (before, after: how many lie
    /// outside it).</summary>
    string[] StateWindow(out int before, out int after)
    {
        // (a regular grid's: how it moves and its custom states, its clips listed under them: RigViewMStates.cs)
        var all = IsMachine ? MachineStatesAll().ToArray() : GridNpc.RigStates.Where(StateShown).Concat(CustomNames()).ToArray();
        int max = IsMachine || _worldHosted ? 9 : 14;
        string seen = IsMachine ? _mState : _state;
        // (the state picked comes into the window when it changes)
        if (seen != _stateSeen)
        {
            _stateSeen = seen;
            int at = Array.IndexOf(all, seen);
            if (at >= 0 && at < _stateScroll) _stateScroll = at;
            else if (at >= _stateScroll + max) _stateScroll = at - max + 1;
        }
        _stateScroll = Math.Clamp(_stateScroll, 0, Math.Max(0, all.Length - max));
        before = _stateScroll; after = Math.Max(0, all.Length - max - _stateScroll);
        return all.Skip(_stateScroll).Take(max).ToArray();
    }

    // ---- the player's custom states (the Custom States tab makes them; their clips are made here) ----
    IEnumerable<string> CustomNames() => (_rig?.Custom ?? new()).Where(c => c != null && !string.IsNullOrEmpty(c.Name)).Select(c => c.Name);
    CustomState CustomOf(string state) => string.IsNullOrEmpty(state) ? null : (_rig?.Custom ?? new()).FirstOrDefault(c => c != null && c.Name == state);
    bool IsCustomState(string state) => CustomOf(state) != null;
    /// <summary>Is it a state of a mech or robot: one of its own, or one of the player's custom states?</summary>
    bool StateOk(string state) => !string.IsNullOrEmpty(state) && (Array.IndexOf(GridNpc.RigStates, state) >= 0 || IsCustomState(state));

    /// <summary>The Custom States tab changed its custom states (made, renamed, deleted one): the editor's copy takes
    /// them over, with the places and clips that went with them.</summary>
    void CustomSync(GridNpc.Rig theirs)
    {
        if (_rig == null || theirs == null || theirs.CustomRev == _rig.CustomRev) return;
        GridNpc.CustomMerge(_rig, theirs, clone: true);
        _listsSig = "";
        // (a regular grid's too, since its states show here: the clip open stays, a state gone is no longer picked)
        if (IsMachine) { if (!MachineStateOk(_mState)) _mState = "idle"; return; }
        if (!StateOk(_state)) { _ruleClip = null; _state = "idle"; _time = 0; _playing = false; MarkPlay(); }
    }

    void StatesWheel(double notches)
    {
        _stateScroll -= notches > 0 ? 1 : -1;
        if (_stateScroll < 0) _stateScroll = 0;
        _listsSig = "";
    }

    void WireStates()
    {
        _statesPanel.PointerWheelChanged += (_, e) => { e.Handled = true; try { StatesWheel(e.Delta.Y); } catch { } };
        foreach (var head in new[] { _statesHead, _statesHint })
        {
            var h = head;
            h.Background = Brushes.Transparent;
            h.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(h).Properties.IsRightButtonPressed) return;
                e.Handled = true;
                try { if (IsMachine) MachineStateMenu(_mState, h, e.GetPosition(h)); else StateRowMenu(_state, h, e.GetPosition(h)); } catch (Exception ex) { ModLog.Error("rig editor: the states' menu", ex); }
            };
        }
    }

    // ---- a state whole ----
    RigStateLibrary.Saved StateTake(string state)
    {
        if (_mech == null || string.IsNullOrEmpty(state)) return null;
        var d = new RigStateLibrary.Saved { Name = state.Replace('_', ' '), From = _mechName ?? "", State = state, Machine = IsMachine };
        if (IsMachine)
        {
            if (!_rig.Clips.TryGetValue(state, out var mc)) return null;
            d.Clip = mc.Clone();
            return d;
        }
        string own = OwnClipOf(state);
        if (own != null) d.Clip = _rig.Clips[own].Clone();
        d.Rate = RateOf(state);
        foreach (var r in RulesOf(state) ?? new List<RigRule>())
        {
            if (r == null || !_rig.Clips.TryGetValue(r.Clip, out var rc)) continue;
            d.Rules.Add(r.Clone()); d.RuleClips[r.Clip] = rc.Clone();
        }
        return d.Clip == null && d.Rules.Count == 0 ? null : d;
    }

    string FreeRigClip(string stem)
    {
        string name = stem; int n = 2;
        while (_rig.Clips.ContainsKey(name)) name = $"{stem} {n++}";
        return name;
    }

    /// <summary>A mech's state emptied: its own clip, its further clips and its speed go (clips nothing else plays are removed).</summary>
    void StateEmpty(string state)
    {
        var names = new List<string>();
        if (OwnClipOf(state) is string own) names.Add(own);
        foreach (var r in RulesOf(state) ?? new List<RigRule>()) if (r != null) names.Add(r.Clip);
        _rig.States.Remove(state); _rig.Rules?.Remove(state); _rig.Rates?.Remove(state);
        foreach (var n in names.Distinct()) if (!ClipUsed(n)) _rig.Clips.Remove(n);
    }

    void StatePut(string state, RigStateLibrary.Saved d)
    {
        if (_mech == null || d == null) return;
        if (IsMachine)
        {
            if (d.Clip == null) { Say("That state has no clip of its own to make a state of this grid from."); return; }
            string name = FreeRigClip(string.IsNullOrWhiteSpace(d.Name) ? "state" : d.Name);
            _rig.Clips[name] = d.Clip.Clone();
            _state = name; _time = 0; _playing = false; MarkPlay();
            Changed();
            Say($"'{name}' is a state of this grid now (pasted). Its joints are matched by name: any this grid hasn't are left out.");
            return;
        }
        if (!StateOk(state)) { Say("Pick one of its states first."); return; }
        StateEmpty(state);
        if (d.Clip != null)
        {
            string cn = _rig.Clips.ContainsKey(state) ? FreeRigClip(state) : state;
            _rig.Clips[cn] = d.Clip.Clone(); _rig.States[state] = cn;
        }
        var list = new List<RigRule>();
        foreach (var r in d.Rules)
        {
            if (r == null || !d.RuleClips.TryGetValue(r.Clip, out var rc) || rc == null) continue;
            string rn = FreeRigClip($"{state} + {list.Count + 1}");
            _rig.Clips[rn] = rc.Clone();
            var r2 = r.Clone(); r2.Clip = rn; list.Add(r2);
        }
        if (list.Count > 0) { _rig.Rules ??= new(); _rig.Rules[state] = list; }
        if (MathF.Abs(d.Rate - 1f) > 0.01f && d.Rate > 0f) { _rig.Rates ??= new(); _rig.Rates[state] = d.Rate; }
        _ruleClip = null; _time = 0; _playing = false; MarkPlay(); _stateSig = "";
        if (_state != state) PickState(state);
        Changed();
        Say($"'{d.Name}' is '{state.Replace('_', ' ')}' now{(list.Count > 0 ? $", with its {list.Count} further clip(s)" : "")}. Ctrl+Z takes its clip's change back; Remove State empties it.");
    }

    // ---- the menu's doings ----
    void AddState()
    {
        if (_mech == null) return;
        if (!IsMachine) { Say("A mech or robot has its states by itself (idle, walk, fly, ...): give any of them your clip, and further clips under conditions (State Menu). States of your own making are for regular grids."); return; }
        NewClip();
        string made = _state;
        NameBegin("a name for the new clip (Enter with nothing: it keeps the name it has)", "", name => { if (name.Length > 0) StateRename(made, name); });
    }

    void StateRename(string state, string to)
    {
        if (!IsMachine || !_rig.Clips.TryGetValue(state, out var c)) return;
        if (to.Equals(state, StringComparison.Ordinal)) return;
        if (_rig.Clips.ContainsKey(to)) { Say($"It has a clip named '{to}' already."); return; }
        _rig.Clips.Remove(state); _rig.Clips[to] = c;
        MachineClipMoved(state, to);   // (the states that played it play it under its new name)
        if (_state == state) _state = to;
        Changed();
        Say($"'{state}' is '{to}' now.");
    }

    void RemoveState(string state)
    {
        if (_mech == null || string.IsNullOrEmpty(state)) return;
        if (IsMachine)
        {
            if (!_rig.Clips.ContainsKey(state)) return;
            if (_state != state) PickState(state);
            BackToDynamic();
            Say($"'{state}' is removed from this grid.");
            return;
        }
        if (OwnClipOf(state) == null && (RulesOf(state)?.Count ?? 0) == 0) { Say("That state has nothing of yours: it is dynamic already."); return; }
        if (_state != state) PickState(state);
        _ruleClip = null;
        StateEmpty(state);
        _time = 0; _playing = false; MarkPlay(); _stateSig = "";
        Changed();
        Say($"'{state.Replace('_', ' ')}' is dynamic again: its clip and its further clips are removed.");
    }

    void CopyState(string state)
    {
        var d = StateTake(state);
        if (d == null) { Say("That state is dynamic: there is nothing of yours in it to copy."); return; }
        _stateCopy = d;
        Say($"State '{d.Name}' copied ({d.Line()}). Right click another state: Paste State.");
    }

    void SaveState(string state)
    {
        var d = StateTake(state);
        if (d == null) { Say("That state is dynamic: there is nothing of yours in it to save."); return; }
        string name = RigStateLibrary.Save($"{_mechName} {d.Name}".Trim(), d);
        Say($"Saved as '{name}'. It is under Saved states (right click a state), in every world; right click it there to rename or delete it.");
    }

    void SavedStatesMenu(string state, Control anchor, Point at)
    {
        var all = RigStateLibrary.All();
        if (all.Count == 0) { Say("No saved states yet: right click a state with a clip of yours, Save State."); return; }
        var items = new List<(string, Action, Action)>();
        foreach (var each in all.Take(12))
        {
            var s = each;
            items.Add(($"{s.Name}  ·  {(s.Clip != null ? $"{s.Clip.T.Count} key(s)" : "further clips only")}", () => StatePut(state, s), () => SavedStateMenu(s, anchor, at)));
        }
        MenuEx(anchor, at, IsMachine ? "Click one: it becomes a new state of this grid. Right click one: rename or delete it." : $"Click one: it becomes '{state.Replace('_', ' ')}'. Right click one: rename or delete it.", items.ToArray());
    }

    void SavedStateMenu(RigStateLibrary.Saved s, Control anchor, Point at)
    {
        Menu(anchor, at,
            ($"Rename '{s.Name}'", () => NameBegin($"a new name for the saved state '{s.Name}'", "", to =>
            {
                if (to.Length == 0) { Say("No name typed: left as it was."); return; }
                Say(RigStateLibrary.Rename(s.Name, to) ?? $"'{s.Name}' is '{to}' now.");
            })),
            ($"Delete '{s.Name}' from the saved states", () => { RigStateLibrary.Delete(s.Name); Say($"'{s.Name}' deleted from the saved states."); }));
    }

    /// <summary>A state right-clicked (or the states' heading): its menu.</summary>
    void StateRowMenu(string state, Control anchor, Point at)
    {
        if (_mech == null) return;
        bool has = !string.IsNullOrEmpty(state) && (IsMachine ? _rig.Clips.ContainsKey(state) : StateOk(state));
        bool mine = !IsMachine && IsCustomState(state);   // (a custom state: when it plays and its jobs are the Custom States tab's)
        var items = new List<(string, Action, Action)>();
        if (!IsMachine && has && !mine) items.Add(("State Menu", () => OpenState(state), null));
        // (a regular grid's: its clips, listed under its states, so the words say clip)
        items.Add((IsMachine ? "Add Clip" : "Add State", AddState, null));
        if (has)
        {
            // (a mech's custom state: the state itself removed, its own clip with it, as a regular grid's is; its clip
            // alone: Remove Clip)
            if (mine)
            {
                items.Add(($"Remove Custom State '{state.Replace('_', ' ')}'", () => MachineRemoveState(state), null));
                if (OwnClipOf(state) != null || (RulesOf(state)?.Count ?? 0) > 0) items.Add(("Remove its clip (the state stays)", () => RemoveState(state), null));
            }
            else items.Add((IsMachine ? "Remove Clip" : "Remove State (back to dynamic)", () => RemoveState(state), null));
            if (IsMachine) items.Add(("Rename Clip", () => NameBegin($"a new name for '{state}'", "", to => { if (to.Length > 0) StateRename(state, to); }), null));
            items.Add((IsMachine ? "Copy Clip" : "Copy State", () => CopyState(state), null));
        }
        if (_stateCopy != null && (has || IsMachine)) items.Add(($"{(IsMachine ? "Paste Clip" : "Paste State")} ('{_stateCopy.Name}')", () => StatePut(state, _stateCopy), null));
        if (has) items.Add((IsMachine ? "Save Clip (to the saved states)" : "Save State", () => SaveState(state), null));
        if (!IsMachine && has && !mine)
        {
            bool fh = FlipsOn(_rig.FlipHead, state), fa = FlipsOn(_rig.FlipAim, state);
            items.Add((fh ? "Flip head: on (click: back as it was)" : "Flip head (turn it round)", () => FlipSet(state, !fh, fa), null));
            items.Add((fa ? "Flip aim: on (click: back as it was)" : "Flip aim (turn it round)", () => FlipSet(state, fh, !fa), null));
            items.Add((fh && fa ? "Flip head and aim: both back as they were" : "Flip head and aim together", () => FlipSet(state, !(fh && fa), !(fh && fa)), null));
            if (Array.IndexOf(GridNpc.FlipBodyStates, state) >= 0)
            {
                bool fb = FlipsOn(_rig.FlipBody, state);
                items.Add((fb ? "Flip Grid: on (click: back as it was)" : "Flip Grid (turn it round in the clip)", () => FlipBodySet(new[] { state }, !fb), null));
            }
            bool allFb = GridNpc.FlipBodyStates.All(x => FlipsOn(_rig.FlipBody, x));
            items.Add((allFb ? "Flip Grid on every state: all back as they were" : "Flip Grid on every state", () => FlipBodySet(GridNpc.FlipBodyStates, !allFb), null));
        }
        items.Add(($"Saved states ({RigStateLibrary.All().Count})", () => SavedStatesMenu(state, anchor, at), null));
        MenuEx(anchor, at, null, items.ToArray());
    }

    static bool FlipsOn(List<string> l, string state) => l != null && l.Contains(state);

    /// <summary>States' clips (and dynamic animation) turned front to back, or back as they were (GridNpcFlip.cs).</summary>
    void FlipBodySet(IEnumerable<string> states, bool on)
    {
        if (!RigSwitchOk()) return;
        UndoNote();
        _rig.FlipBody ??= new();
        var list = states.ToList();
        foreach (var st in list) { _rig.FlipBody.Remove(st); if (on) _rig.FlipBody.Add(st); }
        RigSwitched();
        string which = list.Count == 1 ? $"'{list[0].Replace('_', ' ')}'" : "every state on its feet";
        Say(on ? $"Flip Grid, {which}: played turned front to back. The body is turned round inside the animation, its back leading, its steps played backwards so its feet push it the way it goes; its head keeps facing where it did (a pilot's view and keys don't change). For a body put together backwards. In the air it flies as built."
               : $"Flip Grid off, {which}: played as made again.");
    }

    /// <summary>A state's head and its pilot's aim, turned round or not, whatever it plays (GridNpcFlip.cs).</summary>
    void FlipSet(string state, bool head, bool aim)
    {
        if (!RigSwitchOk()) return;
        UndoNote();
        _rig.FlipHead ??= new(); _rig.FlipAim ??= new();
        _rig.FlipHead.Remove(state); _rig.FlipAim.Remove(state);
        if (head) _rig.FlipHead.Add(state);
        if (aim) _rig.FlipAim.Add(state);
        RigSwitched();
        string name = state.Replace('_', ' ');
        Say(head && aim ? $"'{name}': its head and its pilot's aim are turned round, whatever it plays there."
          : head ? $"'{name}': its head is turned round, whatever it plays there. With the pilot's seat on the head, the body faces away from the view and the keys are the body's own; its aim follows the reticle (Flip aim turns that round too)."
          : aim ? $"'{name}': its pilot's aim is turned round (its guns aim away from the reticle). With no pilot it aims as always."
          : $"'{name}': its head and aim are as they were.");
    }
}
