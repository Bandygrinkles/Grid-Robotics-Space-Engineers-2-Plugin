using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// The rig editor's head and aim switches, and a limb's own menu.
///
/// Three switches beside Constraints, each kept with the mech's or robot's animations (GridNpc.Rig): "Head: dynamic /
/// custom": dynamic, its head follows its pilot's look (or its target) while there is one, whatever its clips have for
/// it; custom, a head joint a clip drives is the clip's. "Aim: custom / dynamic": custom, its "aim" clip plays on an
/// aiming limb's parts that the clip drives (the ones left dynamic in it aim on their own); dynamic, the clip isn't
/// played at all. DDK (designated dynamic kinematics; it was "DDK", a third switch here): now in the Limb Menu, a limb
/// at a time (RigViewPick.cs). An arm the "aim" clip poses is aimed by its hand (GridNpcFdk.cs), the arm above it
/// following.
///
/// The Limb Menu (right click a part in the parts list): its group, picked outright; whether it is a hand (a leading
/// point); what it follows; and its limb made custom or dynamic in the clip picked, all its parts at once.
/// </summary>
sealed partial class RigView
{
    Border _headBtn, _aimBtn;
    int _limbPart = -1, _limbFor; Border _limbPanel; StackPanel _limbBox; string _limbSig = "";

    // ================= the three switches =================
    bool RigSwitchOk()
    {
        if (_mech == null) return false;
        if (_mech.Machine) { Say("A regular grid has no head or aiming of its own: its joints are moved by their own blocks."); return false; }
        return true;
    }

    void RigSwitched() { _dirty = true; _dirtyAt = Environment.TickCount64; _listsSig = ""; _limbSig = ""; }

    void ToggleHead()
    {
        if (!RigSwitchOk()) return;
        _rig.HeadCustom = !_rig.HeadCustom; RigSwitched();
        Say(_rig.HeadCustom ? "Head: custom. A head joint a clip drives is the clip's, with a pilot aboard too; the look's other turn (the neck's turning, or the tipping up and down) stays the pilot's. Make a head joint dynamic in a clip to leave it to the pilot."
                            : "Head: dynamic. While its pilot looks about (or it looks at a target) its head follows that, whatever its clips have for it. With nothing to look at, the clips play on it.");
    }

    void ToggleAim()
    {
        if (!RigSwitchOk()) return;
        _rig.AimDynamic = !_rig.AimDynamic; RigSwitched();
        Say(_rig.AimDynamic ? "Aim: dynamic. Its \"aim\" clip isn't played: every arm, its torso and its head aim on their own."
                            : "Aim: custom. Its \"aim\" clip plays on an aiming limb's parts that are custom in it; a limb left dynamic in the clip aims on its own (a part's Limb Menu sets a whole limb at once).");
    }

    /// <summary>Each refresh while the tab shows: the two switches' words.</summary>
    void LimbLabels()
    {
        bool mech = _mech != null && !_mech.Machine;
        Label(_headBtn, mech && _rig.HeadCustom ? "Head: custom" : "Head: dynamic", mech && _rig.HeadCustom);
        Label(_aimBtn, mech && _rig.AimDynamic ? "Aim: dynamic" : "Aim: custom", mech && !_rig.AimDynamic && _rig.States.TryGetValue("aim", out var n) && !string.IsNullOrEmpty(n));
        void Label(Border b, string text, bool on)
        {
            if (b == null) return;
            if (((TextBlock)b.Child).Text != text) ((TextBlock)b.Child).Text = text;
            var bg = on ? _btnOn : _btn;
            if (!ReferenceEquals(b.Background, bg)) b.Background = bg;
            if (b.IsVisible != mech) b.IsVisible = mech;
        }
    }

    // ================= hands (leading points) =================
    bool IsHandMade(string key) => _rig.Hands != null && _rig.Hands.Contains(key);

    /// <summary>The way from an arm's gun up to its shoulder (the joint nearest the gun first), for the arm this part
    /// is on that way of; null: it is on none (no gun or tool on its limb, or it hangs off to the side of the way).</summary>
    List<int> ArmWay(int part)
    {
        if (_mech == null) return null;
        var parts = _mech.Parts;
        for (int h = 1; h < parts.Length; h++)
        {
            if (!parts[h].Hand) continue;
            var way = new List<int>();
            for (int k = h, guard = 0; k > 0 && k < parts.Length && parts[k].Aims && guard < 64; k = parts[k].Parent, guard++) way.Add(k);
            if (way.Contains(part)) return way;
        }
        return null;
    }

    /// <summary>An arm's hand as it is now: the part on its way the player made one (nearest the gun), else the joint
    /// nearest the gun.</summary>
    int HandOf(List<int> way)
    {
        foreach (int k in way) if (_mech.Parts[k].Posable && _mech.Parts[k].Kind == 0 && IsHandMade(_mech.Parts[k].Key)) return k;
        return way[0];
    }

    /// <summary>Is this part a hand now (made one, or its arm's own with none made)? made: the player's.</summary>
    bool IsHandNow(int part, out bool made)
    {
        made = false;
        if (_mech == null || part <= 0 || part >= _mech.Parts.Length) return false;
        made = IsHandMade(_mech.Parts[part].Key);
        var way = ArmWay(part);
        return way != null ? HandOf(way) == part : made || _mech.Parts[part].Grip;   // (a landing gear's or magnetic plate's part: a hand or foot by itself)
    }

    void ToggleHand(int part)
    {
        if (_mech == null || part <= 0 || part >= _mech.Parts.Length) return;
        var p = _mech.Parts[part];
        if (!p.Posable || p.Kind != 0) { Say("A hand or foot turns on its joint: a piston, or a part with no joint, can't be one."); return; }
        _rig.Hands ??= new();
        bool to = !_rig.Hands.Remove(p.Key);
        if (to) _rig.Hands.Add(p.Key);
        RigSwitched();
        var way = ArmWay(part);
        bool ddk = DdkOnFor(part);
        Say(!to ? "No longer a leading point."
          : way == null ? (ddk ? "A leading point (a hand or foot): dragged, it turns its limb's joints above it too. In the world only an arm with a gun or tool is aimed by its hand."
                               : "A leading point (a hand or foot). DDK is off for this limb: turn it on in this menu and dragging it turns the limb's joints above it too.")
          : ddk ? "This is its arm's hand now: dragged, the arm follows it; in the world it aims, and the arm above it follows."
                : "This is its arm's hand now. DDK is off for this limb: turn it on in this menu for the hand to lead.");
    }

    /// <summary>What a part follows, in words (the Limb Menu).</summary>
    string FollowsText(int part)
    {
        var parts = _mech.Parts; var p = parts[part];
        string Name(int k) => k >= 0 && k < parts.Length ? Short(parts[k].Label) : "the body";
        var way = ArmWay(part);
        if (way == null)
        {
            string hangs = $"Follows: {Name(p.Parent)} (what it hangs from).";
            if (IsHandMade(p.Key)) return hangs + (_mech.Live ? " A leading point here leads nothing yet: hands lead the arms that carry a gun or tool." : " Its leading point counts once one is in the world.");
            return hangs + (p.Aims ? " It rides on an arm with a gun or tool, off the way from the gun to the shoulder." : "");
        }
        int hand = HandOf(way), at = way.IndexOf(part), handAt = way.IndexOf(hand);
        int hg = GroupOf(parts[hand].Key);
        if (part == hand)
        {
            int n = 0;
            for (int i = handAt + 1; i < way.Count; i++) if (parts[way[i]].Posable && parts[way[i]].Kind == 0 && (hg == 0 || GroupOf(parts[way[i]].Key) == hg)) n++;
            return $"It is its arm's hand ({(IsHandMade(p.Key) ? "you made it one" : "the joint nearest the gun")}): it aims, and {(n == 0 ? "no joint above it follows" : n == 1 ? "the joint above it follows" : $"{n} joints above it follow")}{(hg > 0 ? $" (group {hg})" : "")}.";
        }
        if (at < handAt) return $"Follows: {Name(hand)} (its arm's hand), which carries it: it keeps its clip's pose.";
        if (hg > 0 && GroupOf(p.Key) != hg) return $"Follows: {Name(p.Parent)} (what it hangs from). Its arm's hand, {Name(hand)}, is in group {hg}: put this part in group {hg} to have it follow the hand.";
        return $"Follows: {Name(hand)} (its arm's hand), a beat behind it.";
    }

    // ================= a limb =================
    /// <summary>The parts of the limb a part is on: from the limb's first part down (a part that is on no limb: itself
    /// and what hangs from it).</summary>
    List<int> LimbOf(int part)
    {
        var parts = _mech.Parts; var list = new List<int>();
        if (part <= 0 || part >= parts.Length) return list;
        string limb = parts[part].Limb ?? "";
        int root = part;
        if (limb.Length > 0)
            while (parts[root].Parent > 0 && parts[root].Parent < root && (parts[parts[root].Parent].Limb ?? "") == limb) root = parts[root].Parent;
        var inLimb = new bool[parts.Length];
        inLimb[root] = true;
        for (int i = root; i < parts.Length; i++)
        {
            if (i != root && parts[i].Parent >= 0 && parts[i].Parent < i && inLimb[parts[i].Parent]) inLimb[i] = true;
            if (inLimb[i] && !parts[i].Gone) list.Add(i);
        }
        return list;
    }

    void LimbDriven(int part, bool custom)
    {
        var c = Clip;
        if (c == null) { Say(IsMachine ? "Make a clip first (New clip)." : "This state is dynamic. Make it custom first (from dynamic, or blank)."); return; }
        int n = 0;
        foreach (int k in LimbOf(part))
        {
            var p = _mech.Parts[k];
            if (!p.Posable) continue;
            if (custom) { if (!c.Ch.ContainsKey(p.Key)) { Channel(c, p.Key); n++; } }
            else if (c.Ch.Remove(p.Key)) n++;
        }
        if (n == 0) { Say(custom ? "Its limb's parts are all custom in this clip already." : "Its limb's parts are all dynamic in this clip already."); return; }
        Changed();
        Say(custom ? $"Its limb is custom in '{_state.Replace('_', ' ')}': {n} part(s) play the clip."
                   : $"Its limb is dynamic in '{_state.Replace('_', ' ')}': {n} part(s) are left to the mod{(_state == "aim" ? " (it aims on its own)" : "")}.");
    }

    void SetGroup(string key, int g)
    {
        _rig.Groups ??= new();
        if (g == 0) _rig.Groups.Remove(key); else _rig.Groups[key] = g;
        RigSwitched();
    }

    // ================= the Limb Menu =================
    /// <summary>A part's row right-clicked in the parts list: its menu (its limb's, and its joint's block's).</summary>
    void LimbRowMenu(int part, Control anchor, Point at)
    {
        if (_mech == null || part <= 0 || part >= _mech.Parts.Length) return;
        _selPart = part; _listsSig = "";
        var items = new List<(string, Action, Action)> { ("Limb Menu", () => OpenLimb(part), null) };
        if (_mech.Live && _mech.Parts[part].Posable) items.Add(("Block Options", () => OpenBlock(part), null));
        string key = _mech.Parts[part].Key;
        int grp = GroupOf(key);
        if (_mech.Parts[part].Posable)
        {
            if (grp > 0)
            {
                items.Add(($"Remove it from {GroupName(grp)}", () => SetGroupSay(key, 0), null));
                items.Add(($"Rename {GroupName(grp)}", () => RenameGroup(grp), null));
                items.Add(($"Disband {GroupName(grp)}", () => DisbandGroup(grp), null));
            }
            foreach (int g in UsedGroups().Where(g => g != grp).Take(6))
            {
                int to = g;
                items.Add(($"{(grp > 0 ? "Move it" : "Add it")} to {GroupName(g)}  ·  {GroupCount(g)} part(s)", () => SetGroupSay(key, to), () => RenameGroup(to)));
            }
            int next = NextGroup();
            items.Add(($"{(grp > 0 ? "Move it" : "Add it")} to a new group ({GroupName(next)})", () => SetGroupSay(key, next), null));
        }
        MenuEx(anchor, at, null, items.ToArray());
    }

    void OpenLimb(int part)
    {
        if (_overlay == null || _mech == null) return;
        CloseLimb(); CloseState(); if (_blockPanel != null) CloseBlock();   // (they lie in the same place)
        _limbPart = part; _limbFor = _selId; _limbSig = "";
        _limbBox = new StackPanel { Width = 340 };
        _limbPanel = new Border { Background = _menuBg, BorderBrush = _fill, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(8), Child = _limbBox };
        Canvas.SetLeft(_limbPanel, 332); Canvas.SetTop(_limbPanel, 96);   // (beside the parts list, where a joint's Block Options lie)
        _overlay.Children.Add(_limbPanel);
        LimbRefresh();
    }

    void CloseLimb()
    {
        var p = _limbPanel;
        if (p == null) return;
        _limbPanel = null; _limbBox = null; _limbPart = -1; _limbSig = "";
        try { _overlay.Children.Remove(p); } catch { }
    }

    /// <summary>Each refresh while the Limb Menu is open: made again when what it shows changed.</summary>
    void LimbRefresh()
    {
        if (_limbPanel == null) return;
        if (_mech == null || _selId != _limbFor || _limbPart <= 0 || _limbPart >= _mech.Parts.Length || _mech.Parts[_limbPart].Gone) { CloseLimb(); return; }   // (another mech picked: its parts are others)
        int part = _limbPart; var p = _mech.Parts[part]; var clip = Clip;
        var limb = LimbOf(part);
        int posable = limb.Count(k => _mech.Parts[k].Posable), custom = clip == null ? 0 : limb.Count(k => _mech.Parts[k].Posable && clip.Ch.ContainsKey(_mech.Parts[k].Key));
        bool hand = IsHandNow(part, out bool made);
        string sig = $"{GroupNamesSig()}|{_rig.Com}|{DdkOnFor(part)}|{_selId}|{part}|{p.Key}|{GroupOf(p.Key)}|{string.Join(",", _rig.Hands ?? new())}|{string.Join(",", (_rig.Groups ?? new()).Select(g => g.Key + g.Value))}|{_state}|{clip != null}|{custom}|{posable}|{clip != null && clip.Ch.ContainsKey(p.Key)}|{_rig.Fdk}|{_mech.Live}|{_mech.Shape}";
        if (sig == _limbSig) return;
        _limbSig = sig;
        var box = _limbBox;
        box.Children.Clear();
        box.Children.Add(Txt("LIMB MENU", 14, bold: true));
        box.Children.Add(Txt(p.Label, 13));
        string limbName = string.IsNullOrEmpty(p.Limb) ? "on no limb" : $"{p.Limb}, {limb.Count} part(s)";
        box.Children.Add(Txt($"{limbName}  ·  hangs from: {(p.Parent >= 0 && p.Parent < _mech.Parts.Length ? Short(_mech.Parts[p.Parent].Label) : "nothing")}", 11, _dim, wrap: true));

        box.Children.Add(Txt("GROUP", 12, bold: true, top: 8));
        if (p.Posable)
        {
            // (a drop-down: none, the groups that have parts in them, a new one; as many groups as are made.)
            int grp = GroupOf(p.Key);
            string gkey = p.Key;
            Border dd = null;
            dd = Btn($"{(grp > 0 ? GroupName(grp) : "none")}   v", () =>
            {
                if (GridNpc.RigKeyDown(0x02) && grp > 0) RenameGroup(grp);
                else GroupPickMenu(gkey, dd, new Point(0, dd.Bounds.Height));
            });
            dd.MinWidth = 150; dd.Background = grp > 0 ? _btnOn : _btn;
            ((TextBlock)dd.Child).HorizontalAlignment = HorizontalAlignment.Left;
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(dd);
            if (grp > 0)
            {
                int g0 = grp;
                row.Children.Add(Btn("Rename", () => RenameGroup(g0)));
                row.Children.Add(Btn("Disband", () => DisbandGroup(g0)));
            }
            box.Children.Add(row);
            // (who else is in its group)
            if (grp > 0)
            {
                var same = _mech.Parts.Where((q, i) => i != part && !q.Gone && GroupOf(q.Key) == grp).Select(q => Short(q.Label)).ToList();
                box.Children.Add(Txt(same.Count == 0 ? $"Alone in {GroupName(grp)}." : $"With it in {GroupName(grp)}: {string.Join(", ", same)}.", 11, _dim, wrap: true));
            }
            else box.Children.Add(Txt("Click it to put this part in a group, or to start a new one. Ctrl + click several parts, let go of Ctrl, and they are a new group together.", 11, _dim, wrap: true));
        }
        else box.Children.Add(Txt("It has no joint: it is in no group.", 11, _dim, wrap: true));

        // (DDK, designated dynamic kinematics: on this limb alone; its hand or foot is the point the limb's joints follow)
        box.Children.Add(Txt("DDK AND ITS LEADING POINT", 12, bold: true, top: 8));
        bool ddk = DdkOnFor(part);
        var ddkRow = new StackPanel { Orientation = Orientation.Horizontal };
        if (!_mech.Machine)
        {
            var db = Btn(ddk ? "DDK: on (this limb)" : "DDK: off (this limb)", () => ToggleDdk(part));
            db.Background = ddk ? _btnOn : _btn;
            ddkRow.Children.Add(db);
        }
        if (p.Posable && p.Kind == 0)
        {
            var hb = Btn(made ? "Hand / foot: on" : hand ? (p.Grip ? "Hand / foot: on (its landing gear or plate)" : "Hand: on (its arm's own)") : "Hand / foot: off", () => ToggleHand(part));
            hb.Background = made ? _btnOn : _btn;
            ddkRow.Children.Add(hb);
        }
        box.Children.Add(ddkRow);
        box.Children.Add(Txt(FollowsText(part), 11, _fg, wrap: true));
        box.Children.Add(Txt(ddk ? "DDK is on for this limb: drag its hand or foot and the limb's joints above it follow, whatever FK / IK says. In the world an arm with a gun or tool is aimed by its hand, the arm following."
                                 : "DDK is off for this limb. On, its hand or foot (the leading point) leads the limb's joints above it.", 11, _dim, wrap: true));

        // (its C.O.M: the part that stays put)
        box.Children.Add(Txt("C.O.M", 12, bold: true, top: 8));
        if (!_mech.Machine)
        {
            bool com = ComIndex() == part;
            var cb = Btn(com ? "C.O.M: this part" : "Make this the C.O.M", () => ToggleCom(part));
            cb.Background = com ? _btnOn : _btn;
            box.Children.Add(Row(cb));
            int ci = ComIndex();
            box.Children.Add(Txt(com ? "This part stays put; the rest of the body moves round it. Click again to give the C.O.M back to the body."
                                     : $"The C.O.M now: {(ci > 0 ? Short(_mech.Parts[ci].Label) : "the body")}. It is the part that stays put while joints turn: make the hips the C.O.M and turning the waist turns the torso, not the legs.", 11, _dim, wrap: true));
        }

        box.Children.Add(Txt($"IN THIS CLIP ({(clip == null ? "none: the state is dynamic" : _state.Replace('_', ' '))})", 12, bold: true, top: 8));
        if (clip != null)
        {
            bool own = clip.Ch.ContainsKey(p.Key);
            string key = p.Key;
            var one = Btn(own ? "This part: custom" : "This part: dynamic", () => ToggleDriven(key));
            one.Background = own ? _btnOn : _btn; one.IsVisible = p.Posable;
            box.Children.Add(Row(one));
            box.Children.Add(Row(Btn("Whole limb: custom", () => LimbDriven(part, true)), Btn("Whole limb: dynamic", () => LimbDriven(part, false))));
            box.Children.Add(Txt($"{custom} of its limb's {posable} joint(s) play this clip; the rest are the mod's{(_state == "aim" ? ": a limb left dynamic here aims on its own" : "")}.", 11, _dim, wrap: true));
        }
        else box.Children.Add(Txt("Make the state custom (from dynamic, or blank) to set its limbs custom or dynamic.", 11, _dim, wrap: true));

        var foot = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        if (_mech.Live && p.Posable) foot.Children.Add(Btn("Block Options", () => OpenBlock(part)));
        foot.Children.Add(Btn("Close", CloseLimb));
        box.Children.Add(foot);
    }
}
