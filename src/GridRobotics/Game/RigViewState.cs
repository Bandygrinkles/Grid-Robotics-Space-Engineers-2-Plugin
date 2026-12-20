using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using GridRobotics.Core;
using Vector3 = Keen.VRage.Library.Mathematics.Vector3;
using VMatrix = Keen.VRage.Library.Mathematics.Matrix;
using RigClip = GridRobotics.Game.GridNpc.RigClip;

namespace GridRobotics.Game;

/// <summary>
/// The rig editor's State Menu.
///
/// Right click a state: every state's clips at a glance; the state's own clip and its speed; its further clips
/// (GridNpc.RigRule), each with its speed and its conditions, the first whose conditions hold playing in the own clip's
/// place; clips added (a copy of its own, a blank one, another clip of this mech, a saved one) and removed. "Edit" makes
/// a further clip the one the editor shows and changes, until another state is picked.
///
/// And the part held turned in its socket with two keys (Q and E unless set otherwise).
/// </summary>
sealed partial class RigView
{
    string _stateMenu, _ruleClip, _captureInto; int _stateMenuFor;
    Border _statePanel; StackPanel _stateBox; string _stateSig = "";

    List<GridNpc.RigRule> RulesOf(string state, bool make = false)
    {
        _rig.Rules ??= new();
        if (_rig.Rules.TryGetValue(state, out var list) && list != null) return list;
        if (!make) return null;
        return _rig.Rules[state] = new List<GridNpc.RigRule>();
    }

    float RateOf(string state) => _rig.Rates != null && _rig.Rates.TryGetValue(state, out float v) && v > 0f ? v : 1f;

    string OwnClipOf(string state) => _rig.States.TryGetValue(state, out var n) && !string.IsNullOrEmpty(n) && _rig.Clips.ContainsKey(n) ? n : null;

    /// <summary>What a state plays, in a few words.</summary>
    string StateLine(string state)
    {
        string own = OwnClipOf(state); var rules = RulesOf(state);
        int more = rules?.Count(r => _rig.Clips.ContainsKey(r.Clip)) ?? 0;
        string text = own == null ? "dynamic" : $"'{own}'{(MathF.Abs(RateOf(state) - 1f) > 0.01f ? $" x{RateOf(state):0.0#}" : "")}";
        return more > 0 ? $"{text} + {more} under conditions" : text;
    }

    string FreeRuleName(string state)
    {
        for (int k = 2; k < 200; k++) { string name = $"{state} {k}"; if (!_rig.Clips.ContainsKey(name)) return name; }
        return $"{state} {Environment.TickCount64}";
    }

    /// <summary>Is a clip still played by a state (its own, or one of its further ones)?</summary>
    bool ClipUsed(string name) =>
        _rig.States.Values.Any(v => v == name) || (_rig.Rules != null && _rig.Rules.Values.Any(l => l != null && l.Any(r => r.Clip == name)));

    void RuleChanged() { Changed(); _stateSig = ""; }

    void AddRule(string state, string clipName, RigClip made)
    {
        if (made != null) _rig.Clips[clipName] = made;
        if (!_rig.Clips.ContainsKey(clipName)) return;
        RulesOf(state, true).Add(new GridNpc.RigRule { Clip = clipName });
        RuleChanged();
        Say($"'{clipName}' is one of '{state.Replace('_', ' ')}''s further clips now. Give it a condition (it plays in the state's own clip's place while its conditions hold); with none it always plays.");
    }

    void RemoveRule(string state, GridNpc.RigRule r)
    {
        var rules = RulesOf(state);
        if (rules == null || !rules.Remove(r)) return;
        if (rules.Count == 0) _rig.Rules.Remove(state);
        if (_ruleClip == r.Clip) { _ruleClip = null; _time = 0; }
        if (!ClipUsed(r.Clip)) _rig.Clips.Remove(r.Clip);   // (no state plays it any more: gone with it)
        RuleChanged();
    }

    void EditRule(string state, GridNpc.RigRule r)
    {
        if (_state != state) PickState(state);
        _ruleClip = _ruleClip == r.Clip ? null : r.Clip;
        _time = 0; _playing = false; MarkPlay(); _listsSig = ""; _stateSig = ""; _lastSent = null;
        Say(_ruleClip != null ? $"The editor shows and changes '{r.Clip}' now (one of '{state.Replace('_', ' ')}''s further clips). Pick a state, or Edit again, for the state's own."
                              : $"The editor shows '{state.Replace('_', ' ')}''s own clip again.");
    }

    // ================= the menu =================
    void OpenState(string state)
    {
        if (_overlay == null || _mech == null || IsMachine) return;
        CloseState(); CloseKey(); CloseLimb(); if (_blockPanel != null) CloseBlock();
        _stateMenu = state; _stateMenuFor = _selId; _stateSig = "";
        _stateBox = new StackPanel { Width = 430 };
        _statePanel = new Border { Background = _menuBg, BorderBrush = _fill, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(8), Child = _stateBox };
        Canvas.SetLeft(_statePanel, Math.Max(332, Bounds.Width - 360 - 460)); Canvas.SetTop(_statePanel, 96);   // (beside the states, on their left)
        _overlay.Children.Add(_statePanel);
        StateRefresh();
    }

    void CloseState()
    {
        var p = _statePanel;
        if (p == null) return;
        _statePanel = null; _stateBox = null; _stateMenu = null; _stateSig = "";
        try { _overlay.Children.Remove(p); } catch { }
    }

    Control Stepper(string label, string value, Action minus, Action plus)
    {
        var name = Txt(label, 12); name.Width = 170; name.VerticalAlignment = VerticalAlignment.Center;
        var val = Txt(value, 12); val.Width = 84; val.VerticalAlignment = VerticalAlignment.Center; val.TextAlignment = Avalonia.Media.TextAlignment.Center;
        var m = Btn("-", minus); var p = Btn("+", plus);
        ((TextBlock)m.Child).FontSize = 12; ((TextBlock)p.Child).FontSize = 12; m.Padding = new Thickness(8, 1); p.Padding = new Thickness(8, 1);
        return Row(name, m, val, p);
    }

    static float StepTo(float v, float by, float lo, float hi) => MathF.Round(Math.Clamp(v + by, lo, hi) * 100f) / 100f;

    /// <summary>Each refresh while the State Menu is open: made again when what it shows changed.</summary>
    void StateRefresh()
    {
        if (_statePanel == null) return;
        if (_mech == null || IsMachine || _selId != _stateMenuFor || Array.IndexOf(GridNpc.RigStates, _stateMenu) < 0) { CloseState(); return; }
        string state = _stateMenu; var rules = RulesOf(state);
        string picked = _selPart > 0 && _selPart < _mech.Parts.Length && _mech.Parts[_selPart].Posable ? _mech.Parts[_selPart].Key : "";
        string sig = $"{_selId}|{state}|{_ruleClip}|{picked}|{string.Join(",", GridNpc.RigStates.Select(StateLine))}|{RateOf(state)}|{string.Join(";", (rules ?? new()).Select(r => $"{r.Clip}:{r.Speed}:{r.Damage}:{r.SpeedMin}:{r.SpeedMax}:{r.Joint}:{r.JointSpeed}"))}|{string.Join(",", _rig.Clips.Keys)}|{RigClipLibrary.All().Count}";
        if (sig == _stateSig) return;
        _stateSig = sig;
        var box = _stateBox;
        box.Children.Clear();
        box.Children.Add(Txt("STATE MENU", 14, bold: true));
        box.Children.Add(Txt("EVERY STATE'S CLIPS", 12, bold: true, top: 6));
        foreach (var s in GridNpc.RigStates)
        {
            if (!StateShown(s) && s != state) continue;
            string st = s;
            var name = Txt(GridNpc.RigStateTitle(s), 12); name.Width = 96;
            var what = Txt(StateLine(s), 12, OwnClipOf(s) != null || (RulesOf(s)?.Count ?? 0) > 0 ? _custom : _dim);
            var row = new Border { Background = s == state ? _rowSel : _row, Padding = new Thickness(3, 1), Child = Row(name, what) };
            row.PointerPressed += (_, e) => { e.Handled = true; try { _stateMenu = st; _stateSig = ""; if (_state != st) PickState(st); } catch (Exception ex) { ModLog.Error("rig editor: a state in its menu", ex); } };
            box.Children.Add(row);
        }

        string label = GridNpc.RigStateTitle(state);
        box.Children.Add(Txt($"'{label.ToUpperInvariant()}': ITS OWN CLIP", 12, bold: true, top: 8));
        string own = OwnClipOf(state);
        if (own == null) box.Children.Add(Txt("None: it is dynamic (the mod's own animation) unless one of its further clips' conditions holds. \"Custom: from dynamic\" or \"Custom: blank\" (the states' panel) makes it one.", 11, _dim, wrap: true));
        else
        {
            box.Children.Add(Row(Txt($"'{own}'  ·  {_rig.Clips[own].T.Count} key(s), {_rig.Clips[own].Length:0.0#} s", 12),
                                 Btn("Remove", () => { _ruleClip = null; if (_state != state) PickState(state); BackToDynamic(); _stateSig = ""; })));
            box.Children.Add(Stepper("plays at speed", $"x{RateOf(state):0.0#}",
                () => { _rig.Rates ??= new(); _rig.Rates[state] = StepTo(RateOf(state), -0.1f, 0.1f, 4f); RuleChanged(); },
                () => { _rig.Rates ??= new(); _rig.Rates[state] = StepTo(RateOf(state), 0.1f, 0.1f, 4f); RuleChanged(); },
                0.05f, 8f, "0.0#", "x", v => { _rig.Rates ??= new(); _rig.Rates[state] = MathF.Round(v * 100f) / 100f; RuleChanged(); }));
        }

        box.Children.Add(Txt("ITS FURTHER CLIPS", 12, bold: true, top: 8));
        box.Children.Add(Txt("Each plays in the own clip's place while all its conditions hold; of several that hold, the first in the list. A condition at 0 is no condition.", 11, _dim, wrap: true));
        if (rules == null || rules.Count == 0) box.Children.Add(Txt("None yet.", 11, _dim));
        else
            for (int j = 0; j < rules.Count; j++)
            {
                var r = rules[j]; int at = j;
                bool has = _rig.Clips.TryGetValue(r.Clip, out var rc);
                var edit = Btn(_ruleClip == r.Clip ? "Editing" : "Edit", () => EditRule(state, r));
                edit.Background = _ruleClip == r.Clip ? _btnOn : _btn;
                var up = Btn("Up", () => { var l = RulesOf(state); if (l == null || at <= 0 || at >= l.Count) return; (l[at - 1], l[at]) = (l[at], l[at - 1]); RuleChanged(); });
                up.IsVisible = j > 0;
                box.Children.Add(Row(Txt($"{j + 1}. '{r.Clip}'{(has ? $"  ·  {rc.T.Count} key(s), {rc.Length:0.0#} s" : "  ·  (its clip is gone)")}", 12, has ? _fg : _warn), edit, up, Btn("Remove", () => RemoveRule(state, r))));
                box.Children.Add(Stepper("   plays at speed", $"x{(r.Speed > 0 ? r.Speed : 1f):0.0#}",
                    () => { r.Speed = StepTo(r.Speed > 0 ? r.Speed : 1f, -0.1f, 0.1f, 4f); RuleChanged(); }, () => { r.Speed = StepTo(r.Speed > 0 ? r.Speed : 1f, 0.1f, 0.1f, 4f); RuleChanged(); },
                    0.05f, 8f, "0.0#", "x", v => { r.Speed = MathF.Round(v * 100f) / 100f; RuleChanged(); }));
                box.Children.Add(Stepper("   damage taken, at least", r.Damage > 0 ? $"{r.Damage:0} %" : "any",
                    () => { r.Damage = StepTo(r.Damage, -5f, 0f, 100f); RuleChanged(); }, () => { r.Damage = StepTo(r.Damage, 5f, 0f, 100f); RuleChanged(); },
                    0f, 100f, "0.#", "%", v => { r.Damage = v; RuleChanged(); }));
                box.Children.Add(Stepper("   its speed, at least", r.SpeedMin > 0 ? $"{r.SpeedMin:0.0} m/s" : "any",
                    () => { r.SpeedMin = StepTo(r.SpeedMin, -0.5f, 0f, 100f); RuleChanged(); }, () => { r.SpeedMin = StepTo(r.SpeedMin, 0.5f, 0f, 100f); RuleChanged(); },
                    0f, 300f, "0.0#", "m/s", v => { r.SpeedMin = v; RuleChanged(); }));
                box.Children.Add(Stepper("   its speed, at most", r.SpeedMax > 0 ? $"{r.SpeedMax:0.0} m/s" : "any",
                    () => { r.SpeedMax = StepTo(r.SpeedMax, -0.5f, 0f, 100f); RuleChanged(); }, () => { r.SpeedMax = StepTo(r.SpeedMax, 0.5f, 0f, 100f); RuleChanged(); },
                    0f, 300f, "0.0#", "m/s", v => { r.SpeedMax = v; RuleChanged(); }));
                string jointName = string.IsNullOrEmpty(r.Joint) ? "no joint picked" : Short(_mech.Parts.FirstOrDefault(p => p.Key == r.Joint)?.Label ?? "a part it no longer has");
                var use = Btn("Use the picked part", () => { if (picked.Length == 0) { Say("Pick a part with a joint first (the parts list, or the mech)."); return; } r.Joint = picked; if (r.JointSpeed <= 0f) r.JointSpeed = 30f; RuleChanged(); });
                var none = Btn("None", () => { r.Joint = ""; r.JointSpeed = 0f; RuleChanged(); });
                ((TextBlock)use.Child).FontSize = 12; ((TextBlock)none.Child).FontSize = 12; use.Padding = new Thickness(6, 1); none.Padding = new Thickness(6, 1);
                var jn = Txt($"   a joint's speed: {jointName}", 12); jn.VerticalAlignment = VerticalAlignment.Center;
                box.Children.Add(Row(jn, use, none));
                if (!string.IsNullOrEmpty(r.Joint))
                    box.Children.Add(Stepper("   it turns at least", r.JointSpeed > 0 ? $"{r.JointSpeed:0} deg/s" : "any",
                        () => { r.JointSpeed = StepTo(r.JointSpeed, -5f, 0f, 720f); RuleChanged(); }, () => { r.JointSpeed = StepTo(r.JointSpeed, 5f, 0f, 720f); RuleChanged(); },
                        0f, 720f, "0.#", "deg/s", v => { r.JointSpeed = v; RuleChanged(); }));
            }

        box.Children.Add(Txt("ADD A CLIP TO THIS STATE", 12, bold: true, top: 8));
        var add = new WrapPanel();
        if (own != null) add.Children.Add(Btn("A copy of its own", () => AddRule(state, FreeRuleName(state), _rig.Clips[own].Clone())));
        add.Children.Add(Btn("A blank one", () =>
        {
            var c = new RigClip { Length = state is "idle" or "parked" or "fly" or "aim" ? 2f : 1.2f };
            c.T.Add(0f);
            foreach (var p in _mech.Parts) if (p.Posable && !p.Rides) c.Ch[p.Key] = new List<float> { 0f };
            AddRule(state, FreeRuleName(state), c);
        }));
        foreach (var name in _rig.Clips.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).Where(k => k != own && (rules == null || !rules.Any(r => r.Clip == k))).Take(10).ToList())
        {
            string n = name;
            add.Children.Add(Btn($"'{n}'", () => AddRule(state, n, null)));
        }
        foreach (var sc in RigClipLibrary.All().Where(x => !x.Machine).Take(8).ToList())
        {
            var saved = sc;
            add.Children.Add(Btn($"Saved: {saved.Name}", () =>
            {
                var (clip, matched, total) = FitClip(saved.Clip);
                if (matched == 0 && total > 0) { Say($"'{saved.Name}' fits none of this one's joints (its parts are named differently)."); return; }
                AddRule(state, FreeRuleName(state), clip);
            }));
        }
        box.Children.Add(add);
        box.Children.Add(Txt("A clip in quotes is another of this mech's clips: both states then play the same clip (a change to it shows in both).", 11, _dim, wrap: true));
        var foot = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        foot.Children.Add(Btn("Close", CloseState));
        box.Children.Add(foot);
    }

    // ================= the part held, turned in its socket =================
    long _socketAt;

    /// <summary>Each refresh while a part is held with the left button (dragged in the editor, grabbed in the world) and
    /// one of the two keys is down.</summary>
    void SocketKeys()
    {
        long tick = Environment.TickCount64;
        float dt = Math.Clamp((tick - _socketAt) / 1000f, 0.005f, 0.1f);
        _socketAt = tick;
        int held = SocketHeld();
        if (held <= 0) return;
        float by = (RigHotkeys.Down("roll_left") ? 1f : 0f) - (RigHotkeys.Down("roll_right") ? 1f : 0f);
        if (by != 0f) SocketTurn(held, by * 1.4f * dt);
    }

    /// <summary>The part the two keys twist now (held with the left button, a clip to key it in, not GK), or -1; else the
    /// same keys roll the editor's view (RigViewFly.cs).</summary>
    int SocketHeld()
    {
        var m = _mech;
        int held = _world ? _grab : (_gkDrag ? -1 : _drag);   // (a rotor held by its ring too: it turns about its own axis, SocketTurn)
        return m == null || held <= 0 || held >= m.Parts.Length || Clip == null || _demo || _gkOn || _pose == null || _delta == null || _pose.Length != m.Parts.Length ? -1 : held;
    }

    /// <summary>
    /// The part held is turned in its socket: about its own length (from its joint to its handle), so its handle stays
    /// under the mouse. Constraints off: any part, kept as its turn off its joint's axis. Constraints on: only as its
    /// joints allow: the joint that lies most along its length turns (its own, or one above it in its limb: an upper
    /// arm's rotor for a forearm on a hinge), inside its range. A piston slides.
    /// </summary>
    void SocketTurn(int part, float angle)
    {
        var c = Clip; var m = _mech;
        var p = m.Parts[part];
        if (c == null || !p.Posable || p.Parent < 0 || p.Parent >= _delta.Length) return;
        // a rotor turns about its own axis: its own joint, right round when it has no limits
        if (p.Kind == 0 && p.Rotor)
        {
            float cur = AngleOf(part), spun = cur + angle;
            spun = GridNpc.RigRound(p.Min, p.Max) ? WrapPi(spun) : Math.Clamp(spun, p.Min, p.Max);
            if (MathF.Abs(WrapPi(spun - cur)) < 1e-6f) return;
            PutHeld(c, KeyHere(c), p.Key, spun);
            if (_dragRing && _drag == part) _ringRebase = true;   // (its ring's held point is taken where it is now: the mouse doesn't turn it back)
            RotorNote(part, "Q/E", spun);
            Changed();
            return;
        }
        if (p.Kind == 1)
        {
            int ks = KeyHere(c);
            PutHeld(c, ks, p.Key, Math.Clamp(AngleOf(part) + angle * 0.35f, p.Min, p.Max));
            Changed();
            return;
        }
        var pivot = Vector3.Transform(p.Pivot, _delta[p.Parent]);
        var lever = Handle(part) - pivot;
        var axis = Vector3.Normalize(Vector3.TransformNormal(p.Axis, _delta[p.Parent]));
        var along = lever.Length() > 0.05f ? Vector3.Normalize(lever) : axis;
        if (c.Free)
        {
            var inParent = Vector3.TransformNormal(along, VMatrix.Invert(_delta[p.Parent]));
            if (inParent.LengthSquared() < 1e-8f) return;
            int kf = KeyHere(c);
            var r = GridNpc.RigResJoin(ResOf(part), Vector3.Normalize(inParent), angle);
            Channel(c, p.Key);   // (it plays the clip from now, if it didn't)
            PutHeld(c, kf, p.Key + GridNpc.RigRes[0], r.X); PutHeld(c, kf, p.Key + GridNpc.RigRes[1], r.Y); PutHeld(c, kf, p.Key + GridNpc.RigRes[2], r.Z);
            Changed();
            return;
        }
        int best = part; float bestDot = Vector3.Dot(axis, along);
        if (MathF.Abs(bestDot) < 0.8f)
        {
            string limb = m.Machine ? null : LimbOf(p.Key);
            for (int q = p.Parent, guard = 0; q > 0 && guard < 8 && m.Parts[q].Posable && (limb == null || LimbOf(m.Parts[q].Key) == limb); q = m.Parts[q].Parent, guard++)
            {
                if (m.Parts[q].Kind != 0) continue;
                float d = Vector3.Dot(Vector3.Normalize(Vector3.TransformNormal(m.Parts[q].Axis, _delta[m.Parts[q].Parent])), along);
                if (MathF.Abs(d) > MathF.Abs(bestDot) + 0.1f) { best = q; bestDot = d; }
            }
        }
        if (MathF.Abs(bestDot) < 0.35f)
        {
            Say("With Constraints on, none of its limb's joints turns it about its own length: turn Constraints off to twist it freely.");
            return;
        }
        var bp = m.Parts[best];
        int at = KeyHere(c);
        float to = Math.Clamp(AngleOf(best) + angle * MathF.Sign(bestDot), bp.Min, bp.Max);
        PutHeld(c, at, bp.Key, to);
        Changed();
    }
}
