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
/// The rig editor's picked parts, control groups, C.O.M and DDK.
///
/// Ctrl + left click: a part clicked with Ctrl held, in the picture, in the parts list or under the crosshair in the
/// world, is picked or unpicked; any number may be. Ctrl let go, they are a group together: the first one free. There are
/// as many groups as the player makes; each can be given a name. (Ctrl + a digit while they are picked: that group; 0:
/// none.)
///
/// C.O.M: one part is the one that stays put (the body, unless another is made it). The pose is set round it: with the
/// hips the C.O.M, turning the waist turns the torso over still legs. Dragging a part, the joints of its group on the way
/// to the C.O.M turn too, so what lies between rides along.
///
/// DDK (designated dynamic kinematics; it was "FDK"): switched on a limb at a time, in the Limb Menu of a part of that
/// limb. On a limb, dragging its hand or foot (the leading point) turns the limb's joints above it as IK does, whatever FK
/// / IK says; in the world an arm with a gun or tool that the "aim" clip poses is aimed by its hand (GridNpcFdk.cs).
/// </summary>
sealed partial class RigView
{
    readonly HashSet<string> _picked = new();
    readonly IBrush _rowPicked = B(0xFF, 28, 84, 78);
    StackPanel _pickBar; TextBlock _pickText; string _pickSig = ""; bool _pickCtrlWas;
    readonly Dictionary<int, bool> _pickKeys = new();

    // ================= C.O.M =================
    /// <summary>The part that stays put (0: the body).</summary>
    int ComIndex()
    {
        if (_mech == null || _mech.Machine || string.IsNullOrEmpty(_rig.Com)) return 0;
        for (int i = 1; i < _mech.Parts.Length; i++) if (_mech.Parts[i].Key == _rig.Com) return _mech.Parts[i].Gone ? 0 : i;
        return 0;
    }

    void ToggleCom(int part)
    {
        if (_mech == null || part <= 0 || part >= _mech.Parts.Length) return;
        if (_mech.Machine) { Say("A regular grid has no C.O.M: its joints are moved by their own blocks."); return; }
        var p = _mech.Parts[part];
        bool to = _rig.Com != p.Key;
        _rig.Com = to ? p.Key : "";
        RigSwitched(); _lastSent = null; _lastSentAt = 0;
        Say(to ? $"{Short(p.Label)} is the C.O.M now: it stays put, and the rest of the body moves round it. Parts in a group with the part you drag, on the way to it, turn too."
               : "The C.O.M is the body again.");
    }

    // ================= DDK, a limb at a time =================
    /// <summary>Is DDK on for the limb a part is on?</summary>
    bool DdkOnFor(int part)
    {
        if (_mech == null || part <= 0 || part >= _mech.Parts.Length || _mech.Machine) return false;
        if (_rig.Fdk) return true;   // (the old switch for the whole body)
        if (_rig.Ddk == null || _rig.Ddk.Count == 0) return false;
        foreach (int k in LimbOf(part)) if (_rig.Ddk.Contains(_mech.Parts[k].Key)) return true;
        return false;
    }

    void ToggleDdk(int part)
    {
        if (!RigSwitchOk() || part <= 0 || part >= _mech.Parts.Length) return;
        var limb = LimbOf(part);
        if (limb.Count == 0) return;
        _rig.Ddk ??= new();
        bool was = DdkOnFor(part);
        if (_rig.Fdk)
        {
            // (the old switch was on for the whole body: every limb that has a hand keeps it, each by itself from now)
            _rig.Fdk = false;
            for (int i = 1; i < _mech.Parts.Length; i++)
                if (_mech.Parts[i].Hand) { var l = LimbOf(i); if (l.Count > 0 && !_rig.Ddk.Contains(_mech.Parts[l[0]].Key)) _rig.Ddk.Add(_mech.Parts[l[0]].Key); }
        }
        foreach (int k in limb) _rig.Ddk.Remove(_mech.Parts[k].Key);
        if (!was) _rig.Ddk.Add(_mech.Parts[limb[0]].Key);
        RigSwitched();
        string name = string.IsNullOrEmpty(_mech.Parts[part].Limb) ? Short(_mech.Parts[limb[0]].Label) : $"this {_mech.Parts[part].Limb}";
        Say(!was ? $"DDK on for {name}: dragging its hand or foot turns the limb's joints above it too. In the world, an arm with a gun or tool that the \"aim\" clip poses is aimed by its hand, the arm above following."
                 : $"DDK off for {name}.");
    }

    /// <summary>Dragged, does this part lead its limb (a hand or foot on a limb with DDK on)?</summary>
    bool DdkLeads(int part) => DdkOnFor(part) && IsHandNow(part, out _);

    // ================= picked parts =================
    Control BuildPickBar()
    {
        _pickText = Txt("", 11, _fg, wrap: true);
        _pickBar = new StackPanel { IsVisible = false, Margin = new Thickness(0, 4, 0, 2) };
        _pickBar.Children.Add(_pickText);
        return new Border { Child = _pickBar };
    }

    // ---- groups: as many as are made, each with a name of its own if given one ----
    /// <summary>The groups that have a part of this mech in them, in order.</summary>
    List<int> UsedGroups()
    {
        var used = new SortedSet<int>();
        if (_mech == null || _rig.Groups == null) return used.ToList();
        foreach (var q in _mech.Parts) if (!q.Gone && q.Key != null && _rig.Groups.TryGetValue(q.Key, out int g) && g > 0) used.Add(g);
        return used.ToList();
    }

    /// <summary>The first group with nothing in it.</summary>
    int NextGroup() { var used = UsedGroups(); int g = 1; while (used.Contains(g)) g++; return g; }

    string GroupName(int g) => g <= 0 ? "none" : _rig.GroupNames != null && _rig.GroupNames.TryGetValue(g, out var n) && !string.IsNullOrWhiteSpace(n) ? n : $"G{g}";

    /// <summary>A group's name as a part's row shows it (short).</summary>
    string GroupTag(int g) { string n = GroupName(g); return n.Length > 7 ? n[..7] : n; }

    string GroupNamesSig() => _rig.GroupNames == null ? "" : string.Join(",", _rig.GroupNames.Select(x => x.Key + "=" + x.Value));

    int GroupCount(int g) => _mech == null || _rig.Groups == null ? 0 : _mech.Parts.Count(q => !q.Gone && q.Key != null && _rig.Groups.TryGetValue(q.Key, out int x) && x == g);

    void RenameGroup(int g)
    {
        if (g <= 0) return;
        NameBegin($"a name for {GroupName(g)} (nothing: G{g} again)", "", name =>
        {
            _rig.GroupNames ??= new();
            if (name.Length == 0) _rig.GroupNames.Remove(g); else _rig.GroupNames[g] = name;
            RigSwitched();
            Say(name.Length == 0 ? $"It is G{g} again." : $"G{g} is named '{name}' now.");
        });
    }

    void SetGroupSay(string key, int g)
    {
        SetGroup(key, g);
        Say(g == 0 ? "In no group: dragged, only its own joint turns (FK)."
                   : $"In {GroupName(g)} now ({GroupCount(g)} part(s)): dragging one turns the others of the group that it hangs from, and those on the way to the C.O.M.");
    }

    /// <summary>A part's group picked from a list: none, each group that has parts in it, or a new one. A group right
    /// clicked there is renamed.</summary>
    void GroupPickMenu(string key, Control anchor, Point at)
    {
        if (_mech == null) return;
        int grp = GroupOf(key);
        var items = new List<(string, Action, Action)> { (grp == 0 ? "none  (it is in none)" : "none", () => SetGroupSay(key, 0), null) };
        foreach (int g in UsedGroups().Take(14))
        {
            int to = g;
            items.Add(($"{GroupName(g)}  ·  {GroupCount(g)} part(s){(g == grp ? "  (it is in this one)" : "")}", () => SetGroupSay(key, to), () => RenameGroup(to)));
        }
        int next = NextGroup();
        items.Add(($"A new group ({GroupName(next)})", () => SetGroupSay(key, next), null));
        MenuEx(anchor, at, "Right click a group here to rename it.", items.ToArray());
    }

    Border Small(string text, Action click)
    {
        var b = Btn(text, click);
        b.Padding = new Thickness(6, 2); ((TextBlock)b.Child).FontSize = 12;
        return b;
    }

    List<int> PickedParts()
    {
        var list = new List<int>();
        if (_mech == null) return list;
        for (int i = 1; i < _mech.Parts.Length; i++) if (!_mech.Parts[i].Gone && _picked.Contains(_mech.Parts[i].Key)) list.Add(i);
        return list;
    }

    int OnePicked() { var l = PickedParts(); return l.Count == 1 ? l[0] : -1; }

    /// <summary>A part clicked with Ctrl held: picked, or unpicked.</summary>
    void PickToggle(int part)
    {
        if (_mech == null || part <= 0 || part >= _mech.Parts.Length) return;
        string key = _mech.Parts[part].Key;
        if (!_picked.Remove(key)) _picked.Add(key);
        _listsSig = "";
        int n = PickedParts().Count;
        Say(n == 0 ? "Nothing picked." : $"{n} part(s) picked: let go of Ctrl and they are {GroupName(NextGroup())} together. (Ctrl + 0 instead: out of their groups.)");
    }

    void PickedGroup(int g)
    {
        var parts = PickedParts().Where(i => _mech.Parts[i].Posable).ToList();
        if (parts.Count == 0) { Say("Only parts with a joint can be in a group: Ctrl + left click those (in the picture, or in the list)."); return; }
        _rig.Groups ??= new();
        foreach (int i in parts) { if (g == 0) _rig.Groups.Remove(_mech.Parts[i].Key); else _rig.Groups[_mech.Parts[i].Key] = g; }
        RigSwitched();
        Say(g == 0 ? $"{parts.Count} part(s) are in no group now."
                   : $"{GroupName(g)}: {parts.Count} part(s) ({string.Join(", ", parts.Take(4).Select(i => Short(_mech.Parts[i].Label)))}{(parts.Count > 4 ? ", ..." : "")}). Dragging one turns the others of the group that it hangs from. Right click one of them to rename or disband the group.");
    }

    /// <summary>A control group disbanded: every part in it is in no group again.</summary>
    void DisbandGroup(int g)
    {
        if (g <= 0 || _rig.Groups == null) return;
        var keys = _rig.Groups.Where(x => x.Value == g).Select(x => x.Key).ToList();
        string was = GroupName(g);
        foreach (var k in keys) _rig.Groups.Remove(k);
        _rig.GroupNames?.Remove(g);
        RigSwitched();
        Say(keys.Count == 0 ? $"{was} was empty already." : $"{was} is disbanded: its {keys.Count} part(s) are in no group now.");
    }

    /// <summary>Each refresh: the bar over the parts list, and Ctrl + a digit.</summary>
    void PickTickBar()
    {
        if (_pickBar == null) return;
        if (_mech == null) { if (_pickBar.IsVisible) _pickBar.IsVisible = false; return; }
        var picked = PickedParts();
        // (keys of parts this mech hasn't: another mech's, or parts since gone)
        if (picked.Count != _picked.Count) { _picked.Clear(); foreach (int i in picked) _picked.Add(_mech.Parts[i].Key); }
        string sig = $"{_selId}|{string.Join(",", picked)}";
        if (sig != _pickSig)
        {
            _pickSig = sig;
            _pickBar.IsVisible = picked.Count > 0;
            _pickText.Text = picked.Count == 0 ? "" : $"{picked.Count} picked: {string.Join(", ", picked.Take(4).Select(i => Short(_mech.Parts[i].Label)))}{(picked.Count > 4 ? $" and {picked.Count - 4} more" : "")}. Let go of Ctrl: they are {GroupName(NextGroup())}.";
        }
        bool ctrlAny = GridNpc.RigKeyDown(0x11);
        if (_typeId != null) { _pickKeys.Clear(); _pickCtrlWas = ctrlAny; return; }
        if (picked.Count > 0)
        {
            // (Ctrl + a digit: that group at once; 0: out of their groups)
            bool ctrl = ctrlAny && !GridNpc.RigKeyDown(0x10) && !GridNpc.RigKeyDown(0x12);
            for (int d = 0; d <= 9; d++)
            {
                bool down = ctrl && GridNpc.RigKeyDown(0x30 + d), was = _pickKeys.TryGetValue(d, out var w) && w;
                _pickKeys[d] = down;
                if (down && !was) { PickedGroup(d); _picked.Clear(); _listsSig = ""; picked.Clear(); break; }
            }
            // (Ctrl let go: the parts picked while it was held are a group together, the first one free)
            if (!ctrlAny && picked.Count > 0) { PickedGroup(NextGroup()); _picked.Clear(); _listsSig = ""; }
        }
        else _pickKeys.Clear();
        _pickCtrlWas = ctrlAny;
    }

    /// <summary>The joints that turn with a part dragged, beyond its own: the others of its group it hangs from (whatever
    /// limb), and those of its group on the way from the C.O.M up to where that way meets the part's own.</summary>
    void GroupWay(List<int> chain, int drag)
    {
        var parts = _mech.Parts;
        int grp = GroupOf(parts[drag].Key);
        if (grp <= 0) return;
        var above = new HashSet<int>();
        for (int p = drag, guard = 0; p >= 0 && guard < 64; p = parts[p].Parent, guard++)
        {
            above.Add(p);
            if (p != drag && p > 0 && chain.Count < 12 && parts[p].Posable && !parts[p].Gone && GroupOf(parts[p].Key) == grp && !chain.Contains(p)) chain.Add(p);
        }
        int com = ComIndex();
        for (int q = com, guard = 0; q > 0 && guard < 64 && !above.Contains(q); q = parts[q].Parent, guard++)
            if (chain.Count < 12 && parts[q].Posable && !parts[q].Gone && GroupOf(parts[q].Key) == grp && !chain.Contains(q)) chain.Add(q);
    }
}
