using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using GridRobotics.Core;
using RigClip = GridRobotics.Game.GridNpc.RigClip;
using RigSubKey = GridRobotics.Game.GridNpc.RigSubKey;

namespace GridRobotics.Game;

/// <summary>
/// The time bars split in two: the keys above, under each key a mark for its sub-keys. One sub-key of a key is the one
/// picked: a right click while holding a part adds what moved to the picked sub-key (with none picked, it makes a new
/// one).
///
/// And keys worked on while the clip plays: taking hold of a part no longer stops the clip; what is dragged goes into
/// the key the play head is nearest.
/// </summary>
sealed partial class RigView
{
    bool _tlSplit; string _subMarkSig = ""; List<(float T, int Count, int Picked)> _subMarks = new();
    readonly Dictionary<long, RigSubKey> _subPicked = new();

    static long SubAt(float t) => (long)MathF.Round(t * 1000f);

    /// <summary>The key nearest a time.</summary>
    static int NearKey(RigClip c, float t)
    {
        int best = 0; float d = float.MaxValue;
        for (int k = 0; k < c.T.Count; k++) { float x = MathF.Abs(c.T[k] - t); if (x < d) { d = x; best = k; } }
        return best;
    }

    /// <summary>The sub-key picked on the key at a time (null: none, or it is gone).</summary>
    RigSubKey SubPickedOf(RigClip c, float t)
    {
        if (!_subPicked.TryGetValue(SubAt(t), out var s) || c?.Subs == null || !c.Subs.Contains(s) || MathF.Abs(s.T - t) > 1e-3f) return null;
        return s;
    }

    void SplitToggle()
    {
        _tlSplit = !_tlSplit; _subMarkSig = "";
        Say(_tlSplit ? "The time bars show the sub-keys under the keys. Right click a sub-key mark to pick which of that key's sub-keys you are working on."
                     : "The time bars show the keys alone again.");
    }

    /// <summary>Each refresh: both time bars told whether they are split, and where the sub-keys lie.</summary>
    void SplitFeed(RigClip clip)
    {
        string sig = clip?.Subs == null ? "" : string.Join(";", clip.Subs.Where(s => s != null).Select(s => $"{s.T:0.###}:{(ReferenceEquals(SubPickedOf(clip, s.T), s) ? 1 : 0)}"));
        if (sig != _subMarkSig)
        {
            _subMarkSig = sig;
            var marks = new List<(float, int, int)>();
            if (clip?.Subs != null)
                foreach (var grp in clip.Subs.Where(s => s != null).GroupBy(s => SubAt(s.T)))
                {
                    var list = grp.ToList();
                    marks.Add((list[0].T, list.Count, list.IndexOf(SubPickedOf(clip, list[0].T))));
                }
            _subMarks = marks;
        }
        foreach (var tl in new[] { _timeline, _bigTl })
        {
            if (tl == null) continue;
            tl.Split = _tlSplit; tl.SubMarks = _subMarks;
        }
    }

    /// <summary>A sub-key mark right-clicked: that key's sub-keys, to pick the one worked on, play, copy or remove.</summary>
    void SubLaneMenu(RigTimeline tl, float t, Point at)
    {
        var c = Clip;
        if (c == null) return;
        int k = KeyAtTime(c, t);
        if (k < 0) return;
        float kt = c.T[k];
        _time = kt; _touched = true;
        var subs = SubsOf(c).Where(s => s != null && MathF.Abs(s.T - kt) < 1e-3f).ToList();
        var picked = SubPickedOf(c, kt);
        var items = new List<(string, Action, Action)>();
        for (int j = 0; j < subs.Count; j++)
        {
            var s = subs[j]; int n = j + 1;
            string name = s.Name.Length > 30 ? s.Name[..30] + "..." : s.Name;
            items.Add(($"{n}. {name}{(ReferenceEquals(s, picked) ? "   (picked)" : "")}",
                () => { _subPicked[SubAt(kt)] = s; _subMarkSig = ""; _keySig = ""; Say($"Sub-key {n} is the one you work on, on the key at {kt:0.00} s: Alt + right click while holding a part adds what moved to it."); },
                () => SubPlayFromLane(kt, s)));
        }
        if (picked != null)
        {
            items.Add(("Play the picked one by itself", () => SubPlayFromLane(kt, picked), null));
            items.Add(("Copy the picked one", () => CopySubKey(picked), null));
            items.Add(("Remove the picked one", () => { var cc = Clip; if (cc != null) { if (ReferenceEquals(_subPlay, picked)) _subPlay = null; _subPicked.Remove(SubAt(kt)); RemoveSubKey(cc, picked); _subMarkSig = ""; } }, null));
            items.Add(("Pick none (the next Alt + right click makes a new sub-key)", () => { _subPicked.Remove(SubAt(kt)); _subMarkSig = ""; Say("None picked: the next Alt + right click while holding a part makes a new sub-key on this key."); }, null));
        }
        if (_subCopy != null) items.Add(("Paste the copied sub-key onto this key", () => PasteSubKey(kt), null));
        MenuEx(tl, at, "Click one to pick it. Right click one to play it by itself.", items.ToArray());
    }

    void SubPlayFromLane(float kt, RigSubKey s)
    {
        if (_keyPanel == null || MathF.Abs(_keyMenuT - kt) > 1e-3f) OpenKey(kt);   // (its own movement plays while its key's menu is open)
        if (!ReferenceEquals(_subPlay, s)) SubPlayToggle(s);
    }
}
