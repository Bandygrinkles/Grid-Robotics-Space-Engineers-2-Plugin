using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using GridRobotics.Core;
using RigClip = GridRobotics.Game.GridNpc.RigClip;

namespace GridRobotics.Game;

/// <summary>
/// The rig editor
///
/// Record in every mode: on, while a part is held the time runs on and a key is kept every tenth of a second, each
/// holding the pose as it was dragged to; let go, it waits. In GK mode the same button is GK's own recording.
///
/// A block's velocity in the editor: a velocity set in Block Options turns (or slides) that joint in the editor at that
/// speed, in the key picked, until it meets its limit or the velocity is set to 0.
///
/// The large time bar: a second, wide one under the editor, on the window's overlay layer, doing all the small one
/// does.
///
/// Z, X, C, V: pause, play, back to the start, loop on or off (the Hotkeys tab changes them).
/// </summary>
sealed partial class RigView
{
    // ================= record =================
    bool _recOn; float _recAcc; Border _recBtn;

    // (named Clip)
    Control BuildRec() => _recBtn = Btn("Clip: off", RecToggle);

    void RecToggle()
    {
        if (_gkOn) { GkRecord(); return; }
        if (_recOn) { _recOn = false; Changed(); Say("Recording stopped: its keys are in the clip (Play shows it; Undo takes them back a step at a time)."); return; }
        var c = Clip;
        if (c == null) { Say(IsMachine ? "Make a clip first (New clip): the recording goes into it." : "This state is dynamic. Make it custom first (from dynamic, or blank): the recording goes into its clip."); return; }
        _playing = false; MarkPlay(); EndDemo(); FineEnd(null);
        KeyHere(c);
        _recOn = true; _recAcc = 0f;
        Changed();
        // (Now only the keys the recording passes over are replaced; the rest stay)
        Say("Recording: hold a part and move it. While you hold one the time runs and a key is kept every tenth of a second; let go and it waits. Keys it passes over are replaced; the rest of the clip stays. Clip again to stop.");
    }

    /// <summary>The keys after one, up to a time: removed (the recording passes over them; their sub-keys go with them, SubsTidy).</summary>
    static void RecCutBetween(RigClip c, int at, float upTo)
    {
        for (int k = c.T.Count - 1; k > at; k--)
        {
            if (c.T[k] > upTo + 1e-3f) continue;
            c.T.RemoveAt(k);
            if (c.Loose != null && k < c.Loose.Count) c.Loose.RemoveAt(k);
            foreach (var ch in c.Ch.Values) if (k < ch.Count) ch.RemoveAt(k);
        }
    }

    /// <summary>Each refresh: the button's words; recording, the next key begun once a tenth of a second has been held.</summary>
    void RecTick(float dt)
    {
        if (_recBtn != null)
        {
            bool on = _gkOn ? _gkRec : _recOn;
            string text = on ? "Clip: on (stop)" : "Clip: off";
            var tb = (TextBlock)_recBtn.Child;
            if (tb.Text != text) tb.Text = text;
            var bg = on ? _warn : _btn;
            if (!ReferenceEquals(_recBtn.Background, bg)) _recBtn.Background = bg;
        }
        if (!_recOn) return;
        var c = Clip;
        if (c == null || _gkOn || _demo || _mech == null) { _recOn = false; return; }
        if (_playing) { _playing = false; MarkPlay(); }
        bool held = (_world ? _grab : _drag) >= 0;
        if (!held) { _recAcc = 0f; return; }
        _recAcc += dt;
        if (_recAcc < 0.1f) return;
        int from = KeyAtTime(c, _time);
        if (from < 0) from = KeyHere(c);
        float t1 = c.T[from] + _recAcc;
        _recAcc = 0f;
        if (t1 > 60f) { _recOn = false; Changed(); Say("Recording stopped at a minute."); return; }
        RecCutBetween(c, from, t1);   // (the keys it passes over: replaced by this one)
        // (a little of the clip left after its last key: at its very end a looping clip shows its first key)
        if (t1 + 0.1f > c.Length) c.Length = t1 + 0.1f;
        var vals = c.Ch.ToDictionary(ch => ch.Key, ch => from < ch.Value.Count ? ch.Value[from] : ch.Value.Count > 0 ? ch.Value[^1] : 0f);
        int to = c.T.Count(t => t < t1);
        c.T.Insert(to, t1); LooseInserted(c, to);
        foreach (var ch in c.Ch) ch.Value.Insert(Math.Min(to, ch.Value.Count), vals[ch.Key]);
        _time = t1;
        Changed();
    }

    // ================= a block's velocity, in the editor =================
    readonly Dictionary<int, float> _blockVel = new();   // part -> its value a second (rad/s; a piston's m/s)

    void BlockVelSet(int part, float value)
    {
        if (_mech == null || part <= 0 || part >= _mech.Parts.Length) return;
        var p = _mech.Parts[part];
        float v = p.Kind == 1 ? value : value * (2f * MathF.PI / 60f);   // (a hinge's is in RPM)
        _gkRealSetAt = 0;   // (GK: told to the real copy at once)
        if (MathF.Abs(v) < 1e-4f) { if (_blockVel.Remove(part)) { _spinHeld.Remove(p.Key); Changed(); Say("Velocity 0: it stays where it is."); } return; }
        bool was = _blockVel.ContainsKey(part);
        _blockVel[part] = v;
        if (was) return;
        // (wherever the editor is)
        Say(_gkOn && !(_playing && Clip != null) ? "It turns at that velocity on the real copy, until it meets its limit (a rotor with none goes right round). Set the velocity to 0 to stop it."
          : Clip == null ? "It turns at that velocity in the picture (this state is dynamic: nothing is kept; make it custom to keep a pose). Set the velocity to 0 to stop it."
          : _playing ? "It turns at that velocity as the clip plays, into each key the play head passes, until it meets its limit. Set the velocity to 0 to stop it."
          : "It moves at that velocity in the editor too, in the key picked, until it meets its limit. Set the velocity to 0 to stop it.");
    }

    void BlockVelTick(float dt, long now)
    {
        var c = Clip;
        bool play = _playing && c != null && c.T.Count > 0;
        if (!play && _spinHeld.Count > 0) _spinHeld.Clear();
        if (_blockVel.Count == 0) return;
        if (_mech == null || _blockPanel == null) { _blockVel.Clear(); _spinHeld.Clear(); _gkRealSetAt = 0; return; }
        if (_demo || _world) return;
        if (_gkOn && !play) { GkSpinWatch(); return; }   // (GK: the copy's joint turns on the simulation, GridNpcGkSpin.cs; its limits are watched here)
        bool moved = false, ended = false;
        foreach (var (part, v) in _blockVel.ToList())
        {
            if (part >= _mech.Parts.Length || !_mech.Parts[part].Posable || _mech.Parts[part].Gone) { _blockVel.Remove(part); continue; }
            var p = _mech.Parts[part];
            // (a rotor with no limits turns right round, on and on, as the game's does; it stopped at half a turn)
            bool round = p.Kind == 0 && GridNpc.RigRound(p.Min, p.Max);
            if (c == null)
            {
                // a dynamic state: the picture shows it turning (it has no clip to keep it in: RigViewTurn.cs)
                if (_pose == null || _pose.Length != _mech.Parts.Length || p.Parent < 0) continue;
                float from = _turnTo.TryGetValue(part, out float t0) && _turnFor == (_selId, _state ?? "") ? t0 : PoseValue(part, _pose);
                float next = round ? WrapPi(from + v * dt) : Math.Clamp(from + v * dt, p.Min, p.Max);
                if (!round && MathF.Abs(next - from) < 1e-6f) { _blockVel.Remove(part); Say($"{Short(p.Label)} is at its limit: it stops there."); continue; }
                TurnSet(part, next);
                RotorNote(part, "its velocity (a dynamic state: shown only)", next);
                continue;
            }
            float a = play && _spinHeld.TryGetValue(p.Key, out float held) ? held : AngleOf(part);
            float to = round ? WrapPi(a + v * dt) : Math.Clamp(a + v * dt, p.Min, p.Max);
            if (!round && MathF.Abs(to - a) < 1e-6f) { _blockVel.Remove(part); _spinHeld.Remove(p.Key); ended = true; Say($"{Short(p.Label)} is at its limit: it stops there."); continue; }
            if (play)
            {
                // while the clip plays it turns on as it plays: shown as it turns, and into the key the play head is
                // nearest, so the loop takes it as it goes round
                _spinHeld[p.Key] = to;
                if (_liveKey) Channel(c, p.Key)[NearKey(c, _time)] = to;   // (Key while playing off: shown turning, not keyed)
            }
            else Channel(c, p.Key)[KeyHere(c)] = to;
            RotorNote(part, "its velocity", to);
            moved = true;
        }
        if (moved) { _dirty = true; _dirtyAt = now; _touched = true; }
        if (ended) Changed();
    }

    // ================= Z, X, C, V =================
    void TimeBarKeys()
    {
        bool pause = Hot("tl_pause"), play = Hot("tl_play"), rewind = Hot("tl_rewind"), loop = Hot("tl_loop");
        if (CtrlHeld || GridNpc.RigKeyDown(0x12)) return;   // (Ctrl+Z, Ctrl+C, ... are other things)
        var c = Clip;
        if (c == null) return;
        if (pause && _playing) { _playing = false; MarkPlay(); }
        if (play && !_playing) { FineEnd(null); _subPlay = null; EndDemo(); _playing = true; _touched = true; MarkPlay(); }
        if (rewind) { _time = GridNpc.RigLoopSpan(c, out float lo, out _) && _time > lo + 1e-3f ? lo : 0f; _touched = true; }
        if (loop) { c.Loop = !c.Loop; Changed(); Say(c.Loop ? "Loop: on." : "Loop: off (it plays once and holds its end)."); }
    }

    // ================= the large time bar =================
    RigTimeline _bigTl; Border _bigTlBox; Panel _bigTlLayer; bool _bigTlFailed;

    void BigTlOff()
    {
        var box = _bigTlBox;
        if (box == null || _bigTlLayer == null) return;
        try { _bigTlLayer.Children.Remove(box); } catch { }
        _bigTlLayer = null;
    }

    /// <summary>Each refresh: the large time bar under the editor while its tab shows in the terminal (not over the
    /// game's view: the game's own HUD lies there), fed as the small one is.</summary>
    void BigTlTick(bool shown, RigClip clip)
    {
        if (!shown || _world || _worldHosted || _bigTlFailed) { BigTlOff(); return; }
        try
        {
            var top = TopLevel.GetTopLevel(this);
            var layer = top == null ? null : OverlayLayer.GetOverlayLayer(top);
            if (layer == null) { BigTlOff(); return; }
            var a = this.TranslatePoint(new Point(0, Bounds.Height), top); var b = this.TranslatePoint(new Point(Bounds.Width, Bounds.Height), top);
            if (a == null || b == null) { BigTlOff(); return; }
            double y = a.Value.Y + 18, room = top.ClientSize.Height - y - 6, wide = b.Value.X - a.Value.X;
            if (room < 46 || wide < 300) { BigTlOff(); return; }
            if (_bigTl == null)
            {
                _bigTl = new RigTimeline { Big = true, MaxKeys = 600, Margin = new Thickness(0) };
                WireTl(_bigTl);
                _bigTlBox = new Border { Background = _bg, CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 6), Child = _bigTl };
            }
            if (!ReferenceEquals(_bigTlLayer, layer))
            {
                BigTlOff();
                if (_bigTlBox.Parent is Panel old) old.Children.Remove(_bigTlBox);
                layer.Children.Add(_bigTlBox); _bigTlLayer = layer;
            }
            double h = Math.Min(86, room);
            Canvas.SetLeft(_bigTlBox, a.Value.X); Canvas.SetTop(_bigTlBox, y);
            if (Math.Abs(_bigTlBox.Width - wide) > 0.5 || double.IsNaN(_bigTlBox.Width)) _bigTlBox.Width = wide;
            if (Math.Abs(_bigTl.Height - (h - 12)) > 0.5) _bigTl.Height = h - 12;
            _bigTl.Length = clip?.Length ?? 1; _bigTl.Time = _time; _bigTl.Keys = clip?.T; _bigTl.Loose = clip?.Loose;
            TlSections(_bigTl, clip);
            _bigTl.LoopFrom = _timeline.LoopFrom; _bigTl.LoopTo = _timeline.LoopTo;
            _bigTl.InvalidateVisual();
        }
        catch (Exception e) { _bigTlFailed = true; BigTlOff(); ModLog.Error("rig editor: its large time bar", e); }
    }
}
