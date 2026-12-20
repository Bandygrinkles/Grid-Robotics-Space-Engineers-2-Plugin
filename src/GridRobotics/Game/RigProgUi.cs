using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using GridRobotics.Core;
using ProgView = GridRobotics.Game.GridNpc.ProgView;
using Vector3D = Keen.VRage.Library.Mathematics.Vector3D;

namespace GridRobotics.Game;

/// <summary>
/// The Robotics category's second tab, "Grid Programming".
///
/// Left: the player's mechs and robots in the world, each with what it is doing. Right: the picked one's program: what
/// it may use (its weapons, its tools), its jobs, each a switch, and the places its jobs need (picked in the world: the
/// terminal closes, a click sets where the player looks, Escape ends it). Built as the rig editor is (plain panels,
/// borders and text); it never touches game state: its switches go to the simulation thread (GridNpc.Prog*), what it
/// shows comes back with the editor's snapshots (GridNpc.RigLink.Latest.Progs).
/// </summary>
sealed partial class ProgTab : Border, ICondHost
{
    readonly IBrush _bg = B(0xF0, 14, 18, 24), _fg = B(0xFF, 222, 228, 235), _dim = B(0xFF, 140, 150, 162), _btn = B(0xFF, 44, 56, 70), _btnOn = B(0xFF, 30, 120, 170),
        _row = B(0x00, 0, 0, 0), _rowSel = B(0xFF, 36, 70, 100), _warn = B(0xFF, 255, 150, 90), _good = B(0xFF, 90, 200, 120);
    static IBrush B(byte a, byte r, byte g, byte b) => new SolidColorBrush(Color.FromArgb(a, r, g, b));

    readonly StackPanel _list, _savedList;
    const string NoneText = "No mech or robot of yours is in the world. Build one, name its grid \"NPC: <name>\" and power it; it shows here once it stands up. Programs can be made without one: New program, under SAVED PROGRAMS on the right.";
    ProgLibrary.Saved _saved; string _selProg, _savedSig = ""; int _savedScroll;
    readonly List<Control> _mechOnly = new(), _savedOnly = new();
    Border _designBtn;
    readonly TextBlock _title, _doing, _warnText, _has, _gatherText, _routeText, _status, _none;
    readonly StackPanel _panel;
    readonly Dictionary<string, Border> _switches = new();
    readonly Dictionary<string, string> _names = new();
    int _selId, _scroll; string _listSig = ""; long _lastPing, _noteUntil; string _note; int _noteTicket = -1;
    ProgView _sel;
    ScrollColumn _progScroll;
    const int Rows = 10;

    public ProgTab()
    {
        HorizontalAlignment = HorizontalAlignment.Stretch; VerticalAlignment = VerticalAlignment.Stretch;
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("380,*,380") };   // (its blocks, the picked one's program, the mechs and saved programs)

        var left = new StackPanel();
        left.Children.Add(Txt("MECHS AND ROBOTS", 14, bold: true));
        left.Children.Add(Txt("yours, in the world; click one for its program", 11, _dim, wrap: true));
        _list = new StackPanel(); left.Children.Add(_list);
        left.Children.Add(Row(Btn("up", () => { _scroll = Math.Max(0, _scroll - 6); _listSig = ""; }), Btn("down", () => { _scroll += 6; _listSig = ""; })));
        left.Children.Add(Txt("SAVED PROGRAMS", 14, bold: true, top: 14));
        left.Children.Add(Txt("made here, no mech needed: click one to set its switches. A mech takes one from its Saved programs; a custom state runs one (Custom States tab: Runs). Right click: rename, replace, delete.", 11, _dim, wrap: true));
        _savedList = new StackPanel(); left.Children.Add(_savedList);
        _savedList.PointerWheelChanged += (_, e) => { e.Handled = true; _savedScroll = Math.Max(0, _savedScroll - (e.Delta.Y > 0 ? 1 : -1)); _savedSig = ""; };
        left.Children.Add(Row(Btn("New program", NewSaved)));
        // (each column keeps to its panel and scrolls with the wheel when it is taller: RigScroll.cs)
        var leftBack = new Border { Background = _bg, Padding = new Thickness(10), Margin = new Thickness(8, 0, 0, 0), Child = Col(left) };
        Grid.SetColumn(leftBack, 2); grid.Children.Add(leftBack);
        var blocks = BuildBlocks();   // (RigProgBlocks.cs)
        Grid.SetColumn(blocks, 0); grid.Children.Add(blocks);

        _panel = new StackPanel();
        _none = Txt(NoneText, 13, _dim, wrap: true);
        _title = Txt("", 17, bold: true);
        _doing = Txt("", 13, _dim, wrap: true);
        _warnText = Txt("", 12, _warn, wrap: true);
        _has = Txt("", 12, _dim, wrap: true);
        _panel.Children.Add(_title); _panel.Children.Add(_doing); _panel.Children.Add(_warnText);

        _panel.Children.Add(Txt("WHAT IT MAY USE", 14, bold: true, top: 10));
        _panel.Children.Add(_has);
        Switch("weapons", "Weapon use", "Its guns fire at hostiles. Off: it holds fire whatever its jobs are (its pilot still fires them).");
        Switch("flight", "Thruster flight", "It may use its thrusters to fly by itself (to reach a target, or where its jobs send it). Off: it stays on the ground, and lands if it is in the air (its pilot still flies it).");
        Switch("tools", "Tool use", "Its grinders, welders and drills run by themselves: a grinder on what it fights up close, a welder on damage within its arm's reach, a drill where it gathers. Off: none of them runs (its pilot still runs them).");
        Switch("melee", "Melee weapons", "Its Energy Blades swing at a target in their reach. Off: it never swings them (its tools go by Tool use).");

        _panel.Children.Add(Txt("JOBS", 14, bold: true, top: 10));
        _panel.Children.Add(Txt("Each is on or off. It does the first of them that has work, from the top; with none, it follows you if it defends you, else it stays where it is.", 11, _dim, wrap: true));
        _panel.Children.Add(Txt("A job's Parameter is a condition as the game's Event Controller has one: with one set, the job runs only while it holds.", 11, _dim, wrap: true));
        Switch("attack", "Attack enemies", "It goes after hostiles it knows of, up to 1.5 km away, and comes back to its other jobs once there are none.");
        CondRow("attack");
        Switch("defend", "Defend the player", "It stays by you and fights what comes near. With other jobs on it does those, and comes to your side when hostiles are within 60 m of you.");
        CondRow("defend");
        Switch("repair", "Repair", "It goes to damaged or unfinished blocks of yours within 150 m and welds them from what its conveyors hold. Needs a welder on an arm, and tool use.");
        CondRow("repair");
        Switch("gather", "Gather and drop off", "It drills at its gathering place until it is full, brings what it mined to its drop-off (into your containers within 15 m of it; with a connector on it and a free one of yours by the drop-off, it docks and unloads through that), and goes out again. Needs a drill on an arm, and tool use.");
        CondRow("gather");
        _gatherText = Txt("", 12, _dim, wrap: true);
        _mechOnly.Add(Put(Row(Pad(214), Btn("Set where it gathers", () => Pick("site")), Btn("Set its drop-off", () => Pick("drop")), Btn("Clear both", () => { Clear("site"); Clear("drop"); }))));
        _mechOnly.Add(Put(Row(Pad(214), _gatherText)));
        Switch("patrol", "Patrol", "It walks its points one after the other, round again (one point: its post). With Attack enemies on, it leaves its route to fight and comes back.");
        CondRow("patrol");
        _routeText = Txt("", 12, _dim, wrap: true);
        _mechOnly.Add(Put(Row(Pad(214), Btn("Add patrol points", () => Pick("route")), Btn("Clear its route", () => Clear("route")))));
        _mechOnly.Add(Put(Row(Pad(214), _routeText)));

        _mechOnly.Add(Put(Txt("ORDERS", 14, bold: true, top: 10)));
        _mechOnly.Add(Switch("stay", "Stay here", "It parks where it is and does none of its jobs until this is off again (the Command Pad's Stay, its cockpit's park switch)."));
        _mechOnly.Add(Put(Row(Btn("Keep these switches as its design's default", SaveDefault), Txt("new ones of this design begin with them (not its places)", 11, _dim))));
        _panel.Children.Add(Txt("PROGRAMS", 14, bold: true, top: 10));
        _progBtn = Btn("Saved programs (0)   v", ProgList);
        _panel.Children.Add(Row(Btn("Copy", CopyProg), Btn("Paste", PasteProg), Btn("Save as new", SaveProg), _progBtn));
        _designBtn = Btn("Make it a design's default   v", DesignMenu);
        _savedOnly.Add(Put(Row(Btn("Rename", RenameSaved), Btn("Delete", DeleteSaved), _designBtn)));
        var progHint = Txt("Copy and Paste carry this program's switches to another mech. Save as new keeps them under a name; pick a saved program to give it to this mech. Right click a saved program: rename it, replace it with this mech's, delete it. Places (gathering, drop-off, patrol points) stay each mech's own.", 11, _dim, wrap: true);
        progHint.MaxWidth = 900; progHint.HorizontalAlignment = HorizontalAlignment.Left;
        _panel.Children.Add(progHint);
        _status = Txt("", 12, _dim, wrap: true, top: 8);
        _panel.Children.Add(_status);

        var right = new Panel();
        right.Children.Add(_panel); right.Children.Add(_none);
        _progScroll = Col(right);
        var rightBack = new Border { Background = _bg, Padding = new Thickness(14, 10), Margin = new Thickness(8, 0, 0, 0), Child = _progScroll };
        Grid.SetColumn(rightBack, 1); grid.Children.Add(rightBack);
        // (the Mecha Brains' scripts column (RigProgScripts.cs) is no longer built: its refresh finds no box and does nothing;
        // scripts a mech's brains already have still run)
        _overlay = new Canvas();
        var root = new Panel();
        root.Children.Add(grid); root.Children.Add(_overlay);
        Child = root;
        AddHandler(PointerPressedEvent, (_, e) => { var m = _menu; if (m == null) return; try { var at = e.GetPosition(m); if (at.X >= 0 && at.Y >= 0 && at.X <= m.Bounds.Width && at.Y <= m.Bounds.Height) return; } catch { } CloseMenu(); },
                   Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    // ================= saved programs, copy and paste =================
    Border _progBtn, _menu; Canvas _overlay;
    static ProgLibrary.Saved _copied;   // (the program copied: kept while the game runs)
    readonly IBrush _menuBg = B(0xFF, 20, 26, 34), _edge = B(0xFF, 30, 120, 170);

    /// <summary>A column of this tab that scrolls (RigScroll.cs); a menu open over it closes as it does.</summary>
    ScrollColumn Col(Control content) { var s = new ScrollColumn(content); s.Scrolled += CloseMenu; return s; }

    void CloseMenu()
    {
        var m = _menu;
        if (m == null) return;
        _menu = null;
        try { _overlay.Children.Remove(m); } catch { }
    }

    /// <summary>A small menu of the tab's own under a control: each row with a left click's doing and (or null) a right click's.</summary>
    void Menu(Control anchor, string hint, List<(string Text, string Sub, Action Left, Action Right)> items)
    {
        CloseMenu();
        Point p;
        try { p = anchor.TranslatePoint(new Point(0, anchor.Bounds.Height + 2), _overlay) ?? new Point(60, 60); } catch { p = new Point(60, 60); }
        var list = new StackPanel { MinWidth = 300 };
        foreach (var (text, subText, left, right) in items)
        {
            var cell = new StackPanel();
            cell.Children.Add(new TextBlock { Text = text, Foreground = _fg, FontSize = 13 });
            if (!string.IsNullOrEmpty(subText)) cell.Children.Add(new TextBlock { Text = subText, Foreground = _dim, FontSize = 11 });
            var b = new Border { Background = _btn, CornerRadius = new CornerRadius(3), Padding = new Thickness(8, 4), Margin = new Thickness(2), Child = cell };
            b.PointerPressed += (_, e) =>
            {
                e.Handled = true;
                bool rightDown = e.GetCurrentPoint(b).Properties.IsRightButtonPressed;
                CloseMenu();
                try { if (rightDown) right?.Invoke(); else left?.Invoke(); } catch (Exception ex) { ModLog.Error($"grid programming: '{text}'", ex); }
            };
            list.Children.Add(b);
        }
        if (!string.IsNullOrEmpty(hint)) { var h = Txt(hint, 11, _dim, wrap: true); h.MaxWidth = 300; list.Children.Add(h); }
        _menu = new Border { Background = _menuBg, BorderBrush = _edge, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(4), Child = list };
        double hgt = 20 + items.Count * 46 + (string.IsNullOrEmpty(hint) ? 0 : 36);
        Canvas.SetLeft(_menu, Math.Clamp(p.X, 4, Math.Max(4, Bounds.Width - 330)));
        Canvas.SetTop(_menu, Math.Clamp(p.Y, 4, Math.Max(4, Bounds.Height - hgt - 4)));
        _overlay.Children.Add(_menu);
    }

    Control Put(Control c) { _panel.Children.Add(c); return c; }

    // ================= its jobs' conditions (the Event Controller's parameters: RigCondUi.cs) =================
    sealed class CondSlot { public StackPanel Box; public string Sig = ""; }
    readonly Dictionary<string, CondSlot> _condRows = new();
    readonly Dictionary<string, (GridCondition C, long At)> _condWork = new();   // (just changed here, shown until the snapshots have it)
    string _condWorkFor = "";

    void CondRow(string job)
    {
        var slot = new CondSlot { Box = new StackPanel() };
        _condRows[job] = slot;
        // (in a grid, not a row: the editor gets the width that is left, so its notes wrap there instead of running under
        // the next column)
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("214,*") };
        Grid.SetColumn(slot.Box, 1); g.Children.Add(slot.Box);
        Put(g);
    }

    void ICondHost.CondPopup(Control anchor, Border menu, double width, double height) { CloseMenu(); _menu = menu; CondUi.Place(anchor, menu, _overlay, Bounds.Size, width, height); }
    void ICondHost.CondClose() => CloseMenu();

    /// <summary>Each job's condition editor, rebuilt when what it shows changes (never under an open dropdown).</summary>
    void CondRefresh(ProgView s, ProgLibrary.Saved saved, ProgView[] all)
    {
        string forKey = saved != null ? "p:" + saved.Name : s != null ? "m:" + s.Id : "";
        if (forKey != _condWorkFor) { _condWork.Clear(); _condWorkFor = forKey; }
        if (_menu != null) return;
        var conds = saved != null ? saved.Conds : s?.Prog?.Conds;
        // (a saved program: the blocks of every mech in the world, by name)
        var blocks = s != null ? s.CondBlocks : all.SelectMany(x => x.CondBlocks).GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => new CondBlock { Name = g.First().Name, Count = g.Max(x => x.Count), Mask = g.Aggregate(0UL, (m, x) => m | x.Mask) }).OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        string bsig = string.Join(",", blocks.Select(b => $"{b.Name}:{b.Count}:{b.Mask}"));
        long now = Environment.TickCount64;
        foreach (var (job, slot) in _condRows)
        {
            GridCondition c = conds != null && conds.TryGetValue(job, out var cc) ? cc : null;
            if (_condWork.TryGetValue(job, out var wk) && now - wk.At < 900) c = wk.C;
            int state = s == null || c == null ? -3 : s.CondNow.TryGetValue(job, out int st) ? st : -3;
            string sig = $"{forKey}|{c?.Key()}|{state}|{bsig}|{GridNpc.CondCatalogue != null}";
            if (sig == slot.Sig) continue;
            slot.Sig = sig;
            slot.Box.Children.Clear();
            string j = job;
            slot.Box.Children.Add(CondUi.Editor(this, c, blocks, state, nc => SetCond(j, nc), "No condition: it does this job whenever the job is on.", 420));
        }
    }

    void SetCond(string job, GridCondition c)
    {
        _condWork[job] = (c?.Clone(), Environment.TickCount64);
        string said = c == null ? "no condition" : "runs while " + GridNpc.CondSaid(c);
        if (_saved != null)
        {
            var sp = _saved;
            Say(ProgLibrary.SetCond(sp.Name, job, c) ? $"'{sp.Name}': {job}: {said}." : $"'{sp.Name}' is no longer among the saved programs.");
            return;
        }
        var v = _sel;
        if (v == null) return;
        int mech = v.Id; var send = c?.Clone();
        Send(() => GridNpc.ProgSetCond(mech, job, send));
        Say($"'{v.Name}': {job}: {said}.");
    }

    // ================= saved programs on their own (no mech needed) =================
    /// <summary>The saved programs' list (left, under the mechs): click one to set its switches here.</summary>
    void SavedRows()
    {
        var progs = ProgLibrary.All();
        const int rows = 8;
        _savedScroll = Math.Clamp(_savedScroll, 0, Math.Max(0, progs.Count - rows));
        string sig = $"{_selProg}|{_savedScroll}|{ProgLibrary.Rev}|{progs.Count}";
        if (sig == _savedSig) return;
        _savedSig = sig;
        _savedList.Children.Clear();
        if (progs.Count == 0) { _savedList.Children.Add(Txt("none yet: New program makes one", 11, _dim)); return; }
        if (_savedScroll > 0) _savedList.Children.Add(Txt($"{_savedScroll} more above (mouse wheel)", 11, _dim));
        foreach (var each in progs.Skip(_savedScroll).Take(rows))
        {
            var p = each;
            var top = new TextBlock { Text = p.Name, FontSize = 13, Foreground = _fg, TextTrimming = TextTrimming.CharacterEllipsis, Width = 340 };
            var low = new TextBlock { Text = p.Line(), FontSize = 11, Foreground = _dim, TextTrimming = TextTrimming.CharacterEllipsis, Width = 340 };
            var both = new StackPanel(); both.Children.Add(top); both.Children.Add(low);
            bool picked = _selProg != null && p.Name.Equals(_selProg, StringComparison.OrdinalIgnoreCase);
            var row = new Border { Background = picked ? _rowSel : _row, Padding = new Thickness(4, 2), Child = both };
            row.PointerPressed += (_, e) =>
            {
                e.Handled = true;
                bool menu = e.GetCurrentPoint(row).Properties.IsRightButtonPressed;
                CloseMenu();
                if (_selProg != p.Name) _progScroll?.ToTop();
                _selProg = p.Name; _listSig = ""; _savedSig = "";
                if (menu) ProgMenu(p, row);
            };
            _savedList.Children.Add(row);
        }
        int below = progs.Count - rows - _savedScroll;
        if (below > 0) _savedList.Children.Add(Txt($"{below} more below (mouse wheel)", 11, _dim));
    }

    /// <summary>The saved program picked on its own: its switches as the library has them.</summary>
    void SavedShow(ProgLibrary.Saved p, long now)
    {
        Set(_title, p.Name);
        Set(_doing, $"a saved program  ·  {p.Line()}");
        if (_warnText.IsVisible) _warnText.IsVisible = false;
        Set(_has, "Its switches, for any mech that takes it (its Saved programs) and any custom state that runs it (Custom States: Runs). Places (where it gathers, its drop-off, patrol points) are each mech's own: set them on the mech.");
        foreach (var (id, b) in _switches)
        {
            if (id == "stay") continue;
            bool on = p.Get(id);
            string text = $"{_names[id]}: {(on ? "on" : "off")}";
            var tb = (TextBlock)b.Child;
            if (tb.Text != text) tb.Text = text;
            var bg = on ? _btnOn : _btn;
            if (!ReferenceEquals(b.Background, bg)) b.Background = bg;
        }
        Set(_status, _note != null && now < _noteUntil ? _note : "Changes are kept at once. A mech that took it keeps its own copy; custom states that run it run it as changed.");
    }

    /// <summary>The scripts column while a saved program is picked: a note (scripts are each mech's brains').</summary>
    void ScriptNote(string text)
    {
        if (_scriptBox == null || _scriptSig == "note:" + text) return;
        _scriptSig = "note:" + text;
        _scriptBox.Children.Clear();
        _scriptBox.Children.Add(Txt("MECHA BRAINS AND SCRIPTS", 14, bold: true));
        var t = Txt(text, 12, _dim, wrap: true); t.MaxWidth = 440; t.HorizontalAlignment = HorizontalAlignment.Left;
        _scriptBox.Children.Add(t);
    }

    /// <summary>A new saved program, made at once and picked; then a name for it may be typed (Esc: it keeps the one it
    /// has).</summary>
    void NewSaved()
    {
        string made = ProgLibrary.Save("New program", new MechProgram(), true);
        _selProg = made; _listSig = ""; _savedSig = "";
        NameBegin($"a name for '{made}' (Esc: it stays '{made}')", to =>
        {
            string why = ProgLibrary.Rename(made, to);
            if (why != null) { Say(why); return; }
            if (_selProg != null && _selProg.Equals(made, StringComparison.OrdinalIgnoreCase)) _selProg = to;
            _savedSig = "";
            Say($"'{to}' made: set its switches here (it began with a new mech's: weapons, tools and flight on, defend on).");
        });
    }

    void RenameSaved()
    {
        var p = _saved;
        if (p == null) return;
        string was = p.Name;
        NameBegin($"a new name for '{was}'", to =>
        {
            string why = ProgLibrary.Rename(was, to);
            if (why != null) { Say(why); return; }
            if (_selProg != null && _selProg.Equals(was, StringComparison.OrdinalIgnoreCase)) _selProg = to;
            _savedSig = "";
            Say($"'{was}' is '{to}' now (custom states that run it run it under its new name).");
        });
    }

    void DeleteSaved()
    {
        var p = _saved;
        if (p == null) return;
        ProgLibrary.Delete(p.Name);
        _selProg = null; _savedSig = ""; _listSig = "";
        Say($"'{p.Name}' deleted from the saved programs (custom states that ran it go by their own switches now).");
    }

    /// <summary>A design's default made the saved program picked: new mechs and robots of it begin with its switches.</summary>
    void DesignMenu()
    {
        if (_menu != null) { CloseMenu(); return; }
        var p = _saved;
        if (p == null) return;
        var snap = GridNpc.RigLink.Latest;
        var names = (snap?.Mechs ?? Array.Empty<(int Id, string Name, string Kind)>()).Where(x => x.Kind != "regular grid").Select(x => x.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        var items = new List<(string, string, Action, Action)>();
        foreach (var each in names.Take(14))
        {
            string d = each;
            items.Add((d, null, () => { var prog = p.ToProgram(); Send(() => GridNpc.ProgDesignDefault(d, prog)); Say($"New '{d}'s begin with '{p.Name}''s switches from now on."); }, null));
        }
        if (items.Count == 0) items.Add(("No designs yet", "A grid named \"NPC: <name>\" that stood up once is a design.", null, null));
        Menu(_designBtn, "New mechs and robots of the design picked begin with these switches (the ones in the world keep theirs).", items);
    }

    void Apply(ProgLibrary.Saved p, string how)
    {
        var v = _sel;
        if (v == null || p == null) return;
        int mech = v.Id;
        foreach (var (id, on) in p.Switches) { string what = id; bool to = on; Send(() => GridNpc.ProgSet(mech, what, to)); }
        // (its jobs' conditions with it: those it hasn't, none)
        foreach (var job in GridNpc.CondJobs) { string j = job; var c = p.Conds != null && p.Conds.TryGetValue(job, out var cc) ? cc?.Clone() : null; Send(() => GridNpc.ProgSetCond(mech, j, c)); }
        Say($"{how}: {p.Line()}.");
    }

    void CopyProg()
    {
        if (_saved != null) { _copied = _saved.Clone(); Say($"'{_saved.Name}' copied ({_copied.Line()}). Pick a mech or another saved program and press Paste."); return; }
        var v = _sel;
        if (v == null) return;
        _copied = ProgLibrary.Saved.Of(v.Name, v.Prog);
        Say($"'{v.Name}''s program copied ({_copied.Line()}). Pick another mech and press Paste.");
    }

    void PasteProg()
    {
        if (_copied == null) { Say("No program copied yet: pick a mech or a saved program and press Copy."); return; }
        if (_saved != null)
        {
            var into = _saved;
            ProgLibrary.Save(into.Name, _copied.ToProgram(), false);
            Say($"'{into.Name}' has the switches copied from '{_copied.Name}' now.");
            return;
        }
        if (_sel == null) return;
        Apply(_copied, $"The program copied from '{_copied.Name}' is '{_sel.Name}''s now");
    }

    void SaveProg()
    {
        if (_saved != null)
        {
            var from = _saved;
            string made = ProgLibrary.Save(from.Name, from.ToProgram(), true);
            _selProg = made; _savedSig = "";
            Say($"Saved as '{made}' (a copy of '{from.Name}'), picked here: right click it to rename it.");
            return;
        }
        var v = _sel;
        if (v == null) return;
        string name = ProgLibrary.Save($"{v.Name} program", v.Prog, true);
        Say($"Saved as '{name}'. It is in Saved programs: right click it there to rename it.");
    }

    void ProgList()
    {
        if (_menu != null) { CloseMenu(); return; }
        var all = ProgLibrary.All();
        var items = new List<(string, string, Action, Action)>();
        foreach (var each in all.Take(12))
        {
            var p = each;
            items.Add((p.Name, p.Line(), () => { if (_saved != null) { _selProg = p.Name; _savedSig = ""; } else if (_sel != null) Apply(p, $"'{p.Name}' is '{_sel.Name}''s program now"); }, () => ProgMenu(p)));
        }
        if (items.Count == 0) items.Add(("None saved yet", "New program (left) makes one; or set a mech's switches and press Save as new.", null, null));
        Menu(_progBtn, all.Count == 0 ? null : _saved != null ? "Click one: it is picked here. Right click one: rename, replace, delete." : "Click one: this mech gets it. Right click one: rename, replace, delete.", items);
    }

    void ProgMenu(ProgLibrary.Saved p, Control anchor = null)
    {
        string name = p.Name;
        var items = new List<(string, string, Action, Action)>
        {
            ($"Rename '{name}'", null, () => NameBegin($"a new name for '{name}'", to =>
            {
                string why = ProgLibrary.Rename(name, to);
                if (why == null && _selProg != null && _selProg.Equals(name, StringComparison.OrdinalIgnoreCase)) _selProg = to;
                _savedSig = "";
                Say(why ?? $"'{name}' is '{to}' now (custom states that run it run it under its new name)."); }), null),
        };
        if (_sel != null) items.Add(("Replace it with this mech's program", null, () => { var v = _sel; if (v == null) return; ProgLibrary.Save(name, v.Prog, false); Say($"'{name}' is '{v.Name}''s program now."); }, null));
        else if (_saved != null && !_saved.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            items.Add(($"Replace it with '{_saved.Name}'", null, () => { var from = _saved; if (from == null) return; ProgLibrary.Save(name, from.ToProgram(), false); Say($"'{name}' has '{from.Name}''s switches now."); }, null));
        items.Add(($"Delete '{name}'", null, () =>
        {
            ProgLibrary.Delete(name);
            if (_selProg != null && _selProg.Equals(name, StringComparison.OrdinalIgnoreCase)) _selProg = null;
            _savedSig = ""; _listSig = "";
            Say($"'{name}' deleted from the saved programs.");
        }, null));
        Menu(anchor ?? _progBtn, null, items);
    }

    // ---- a name typed (no text box of the game's theme here: the keys are read, as the rig editor's are) ----
    Action<string> _naming; string _nameWhat = ""; string _nameText = ""; bool[] _nameWas; long _nameAt; Avalonia.Threading.DispatcherTimer _nameTimer;

    void NameBegin(string what, Action<string> done)
    {
        _naming = done; _nameWhat = what; _nameText = ""; _nameAt = Environment.TickCount64;
        _nameWas = new bool[256];
        for (int vk = 8; vk < 255; vk++) _nameWas[vk] = GridNpc.RigKeyDown(vk);
        _nameTimer ??= new Avalonia.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(30), Avalonia.Threading.DispatcherPriority.Background, (_, _) => { try { NameTick(); } catch (Exception e) { ModLog.Error("grid programming: a name typed", e); NameEnd(); } });
        _nameTimer.Start();
        NameSay();
    }

    void NameEnd() { _naming = null; try { _nameTimer?.Stop(); } catch { } }

    void NameSay() { _note = $"Type {_nameWhat}: {_nameText}_    (Enter keeps it, Esc leaves it as it was)"; _noteUntil = Environment.TickCount64 + 31000; }

    void NameTick()
    {
        if (_naming == null) { NameEnd(); return; }
        long now = Environment.TickCount64;
        if (!IsEffectivelyVisible || now - _nameAt > 30000) { NameEnd(); Say("Left as it was."); return; }
        bool Pressed(int vk) { bool down = GridNpc.RigKeyDown(vk), was = _nameWas[vk]; _nameWas[vk] = down; return down && !was; }
        bool changed = false, shift = GridNpc.RigKeyDown(0x10);
        for (int vk = 0x41; vk <= 0x5A; vk++) if (Pressed(vk) && _nameText.Length < 24) { _nameText += (char)(shift ? vk : vk + 32); changed = true; }
        for (int d = 0; d <= 9; d++) if ((Pressed(0x30 + d) | Pressed(0x60 + d)) && _nameText.Length < 24) { _nameText += (char)('0' + d); changed = true; }
        if (Pressed(0x20) && _nameText.Length is > 0 and < 24) { _nameText += ' '; changed = true; }
        if ((Pressed(0xBD) | Pressed(0x6D)) && _nameText.Length < 24) { _nameText += '-'; changed = true; }
        if (Pressed(0x08) && _nameText.Length > 0) { _nameText = _nameText[..^1]; changed = true; }
        if (Pressed(0x1B)) { NameEnd(); Say("Left as it was."); return; }
        if (Pressed(0x0D))
        {
            var done = _naming; string to = _nameText.Trim();
            NameEnd();
            if (to.Length == 0) { Say("No name typed: left as it was."); return; }
            done(to);
            return;
        }
        if (changed) { _nameAt = now; NameSay(); }
    }

    // ---- small builders (the rig editor's own way) ----
    TextBlock Txt(string s, double size = 13, IBrush fg = null, bool bold = false, bool wrap = false, double top = 0) => new()
    {
        Text = s, FontSize = size, Foreground = fg ?? _fg, FontWeight = bold ? FontWeight.Bold : FontWeight.Normal,
        TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 2 + top, 6, 2),
    };

    Border Btn(string text, Action click, double width = double.NaN)
    {
        var b = new Border
        {
            Background = _btn, CornerRadius = new CornerRadius(3), Padding = new Thickness(8, 4), Margin = new Thickness(2), Width = width,
            Child = new TextBlock { Text = text, Foreground = _fg, FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        b.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            try { click(); } catch (Exception ex) { ModLog.Error($"grid programming: '{text}'", ex); }
        };
        return b;
    }

    static StackPanel Row(params Control[] items)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var c in items) p.Children.Add(c);
        return p;
    }

    static Control Pad(double width) => new Border { Width = width };

    /// <summary>A switch's row: its button (its name and on or off) and what it does.</summary>
    Control Switch(string id, string name, string what)
    {
        var b = Btn(name + ": off", () => Toggle(id), 206);
        _switches[id] = b; _names[id] = name;
        var text = Txt(what, 12, _dim, wrap: true);
        text.MaxWidth = 620;
        var row = Row(b, text);
        _panel.Children.Add(row);
        return row;
    }

    static void Send(Action a) => RoboBrain.ServerQueue.Enqueue(_ => { try { a(); } catch (Exception e) { ModLog.Error("grid programming: a command", e); } });

    void Say(string text) { _note = text; _noteUntil = Environment.TickCount64 + 7000; }

    static bool IsOn(ProgView v, string id) => id switch
    {
        "weapons" => v.Prog.Weapons, "tools" => v.Prog.Tools, "melee" => v.Prog.Melee, "flight" => v.Prog.Flight, "attack" => v.Prog.Attack, "defend" => v.Prog.Defend,
        "repair" => v.Prog.Repair, "gather" => v.Prog.Gather, "patrol" => v.Prog.Patrol, "stay" => v.Stays, _ => false,
    };

    void Toggle(string id)
    {
        if (_saved != null)
        {
            if (id == "stay") return;
            var sp = _saved; bool to = !sp.Get(id);
            if (!ProgLibrary.SetSwitch(sp.Name, id, to)) { Say($"'{sp.Name}' is no longer among the saved programs."); return; }
            Say($"'{sp.Name}': {_names[id]} {(to ? "on" : "off")}.");
            return;
        }
        var v = _sel;
        if (v == null) return;
        bool on = !IsOn(v, id); int mech = v.Id;
        if (id == "stay") Send(() => GridNpc.ProgStay(mech, on));
        else Send(() => GridNpc.ProgSet(mech, id, on));
        // what the job needs, told as it is switched on
        if (on && id == "repair" && !v.Welder) Say("It has no welder on an arm: the job waits for one.");
        else if (on && id == "gather" && !v.Drill) Say("It has no drill on an arm: the job waits for one.");
        else if (on && id == "gather" && v.Prog.Site == null) Say("Set where it gathers (and its drop-off): the job waits for them.");
        else if (on && id == "patrol" && v.Prog.Route.Count == 0) Say("Add its patrol points: the job waits for them.");
        else if (on && (id == "repair" || id == "gather") && !v.Prog.Tools) Say("Its tool use is off: the job waits for it.");
        else if (on && id == "attack" && !v.Prog.Weapons && !v.Melee && !(v.Blades && v.Prog.Melee)) Say("Its weapon use is off and it has no grinder: it has nothing to attack with.");
        else if (on && id == "melee" && !v.Blades) Say("It has no Energy Blade on an arm: the switch waits for one.");
        else if (on && id != "stay" && id != "weapons" && id != "tools" && id != "flight" && id != "melee" && !v.Moves && id != "repair") Say("It can't move (a tower, or it has lost its legs): it does this only from where it stands.");
    }

    void Pick(string what)
    {
        var v = _sel;
        if (v == null) return;
        RigUi.PickPlace(what, v.Id, TopLevel.GetTopLevel(this));
    }

    void Clear(string what)
    {
        var v = _sel;
        if (v == null) return;
        int mech = v.Id;
        Send(() => GridNpc.ProgClear(mech, what));
    }

    void SaveDefault()
    {
        var v = _sel;
        if (v == null) return;
        int mech = v.Id;
        Send(() => GridNpc.ProgSaveDefault(mech));
        Say($"New '{v.Name}'s begin with these switches from now on.");
    }

    static void Set(TextBlock t, string text) { if (t.Text != text) t.Text = text; }

    /// <summary>UI thread, ten times a second: the list and the picked one's switches as the simulation has them.</summary>
    internal void Refresh()
    {
        if (!IsEffectivelyVisible) return;
        long now = Environment.TickCount64;
        if (now - _lastPing > 150) { _lastPing = now; Send(GridNpc.ProgPing); }
        var snap = GridNpc.RigLink.Latest;
        var all = snap?.Progs ?? Array.Empty<ProgView>();
        if (snap != null && snap.NoteTicket != _noteTicket)
        {
            bool first = _noteTicket < 0;
            _noteTicket = snap.NoteTicket;
            if (!first && !string.IsNullOrEmpty(snap.Note)) Say(snap.Note);
        }
        // (a saved program picked on its own: no mech needed)
        var saved = _selProg == null ? null : ProgLibrary.All().FirstOrDefault(x => x.Name.Equals(_selProg, StringComparison.OrdinalIgnoreCase));
        if (_selProg != null && saved == null) { _selProg = null; _listSig = ""; _savedSig = ""; }
        _saved = saved;
        if (saved == null && all.Length > 0 && !all.Any(x => x.Id == _selId)) _selId = all[0].Id;
        _sel = saved != null ? null : all.FirstOrDefault(x => x.Id == _selId);

        // the list (rebuilt when what it shows changes)
        string sig = $"{_selId}|{_selProg}|{_scroll}|{string.Join(";", all.Select(x => $"{x.Id},{x.Name},{x.Kind},{x.Doing}"))}";
        if (sig != _listSig)
        {
            _listSig = sig;
            _list.Children.Clear();
            _scroll = Math.Clamp(_scroll, 0, Math.Max(0, all.Length - Rows));
            // (several of one design: numbered, in the order they are listed)
            var seen = new Dictionary<string, int>(); var count = all.GroupBy(x => x.Name).ToDictionary(g => g.Key, g => g.Count());
            var rows = new List<(ProgView V, string Name)>();
            foreach (var v in all)
            {
                seen[v.Name] = seen.TryGetValue(v.Name, out int k) ? k + 1 : 1;
                rows.Add((v, count[v.Name] > 1 ? $"{v.Name} ({seen[v.Name]})" : v.Name));
            }
            foreach (var (v, name) in rows.Skip(_scroll).Take(Rows))
            {
                var top = new TextBlock { Text = $"{name}  ·  {v.Kind}", FontSize = 13, Foreground = _fg, TextTrimming = TextTrimming.CharacterEllipsis, Width = 340 };
                var low = new TextBlock { Text = v.Doing.Length > 0 ? v.Doing : "…", FontSize = 11, Foreground = v.Brain ? _dim : _warn, TextTrimming = TextTrimming.CharacterEllipsis, Width = 340 };
                var both = new StackPanel(); both.Children.Add(top); both.Children.Add(low);
                var row = new Border { Background = _selProg == null && v.Id == _selId ? _rowSel : _row, Padding = new Thickness(4, 2), Child = both };
                int id = v.Id;
                row.PointerPressed += (_, e) => { e.Handled = true; if (_selId != id || _selProg != null) _progScroll?.ToTop(); _selId = id; _selProg = null; _listSig = ""; _savedSig = ""; };
                _list.Children.Add(row);
            }
            if (all.Length == 0) _list.Children.Add(Txt("none in the world now", 11, _dim));
        }
        SavedRows();
        BlocksRefresh(saved != null ? null : _sel, now);

        { string pt = $"Saved programs ({ProgLibrary.All().Count})   v"; var ptb = (TextBlock)_progBtn.Child; if (ptb.Text != pt) ptb.Text = pt; }
        var s = _sel;
        bool any = s != null || saved != null;
        if (_panel.IsVisible != any) _panel.IsVisible = any;
        if (_none.IsVisible != !any) _none.IsVisible = !any;
        if (!any) Set(_none, _note != null && now < _noteUntil ? _note : NoneText);   // (what it says, where it can be seen with nothing picked)
        foreach (var c in _mechOnly) if (c.IsVisible != (s != null)) c.IsVisible = s != null;
        foreach (var c in _savedOnly) if (c.IsVisible != (saved != null)) c.IsVisible = saved != null;
        if (saved != null)
        {
            ScriptNote("Each Mecha Brain on a mech runs its program or a script of its own: pick a mech above to give its brains scripts. A saved program is its switches only.");
            SavedShow(saved, now);
            CondRefresh(null, saved, all);
            return;
        }
        ScriptRefresh(s);
        if (s == null) return;
        Set(_title, s.Name);
        Set(_doing, $"{s.Kind}  ·  now: {(s.Doing.Length > 0 ? s.Doing : "…")}");
        string warn = s.Piloted ? "A pilot is in it: its program waits until they leave."
            : !s.Brain ? $"No working Mecha Brain ({s.BrainWhy ?? "none on it"}): it acts on its own only with one. Its program is kept for when it has one."
            : s.Stays ? "It is told to stay: its jobs wait (Stay here, below)."
            : "";
        Set(_warnText, warn);
        if (_warnText.IsVisible != (warn.Length > 0)) _warnText.IsVisible = warn.Length > 0;
        Set(_has, $"It has: {s.Has}.");
        foreach (var (id, b) in _switches)
        {
            bool on = IsOn(s, id);
            string text = $"{_names[id]}: {(on ? "on" : "off")}";
            var tb = (TextBlock)b.Child;
            if (tb.Text != text) tb.Text = text;
            var bg = on ? _btnOn : _btn;
            if (!ReferenceEquals(b.Background, bg)) b.Background = bg;
        }
        CondRefresh(s, null, all);
        var cam = RigUi.Cam;
        string Far(double[] p) => p == null ? "not set" : cam == null ? "set" : $"set, {(new Vector3D(p[0], p[1], p[2]) - cam.Pos).Length():0} m from you";
        Set(_gatherText, $"It gathers: {Far(s.Prog.Site)}.  Its drop-off: {Far(s.Prog.Drop)}.{(s.Drill ? (s.Cargo >= 0 ? $"  Its drill is {s.Cargo * 100:0}% full." : "") : "  It has no drill on an arm.")}");
        Set(_routeText, s.Prog.Route.Count == 0 ? "No patrol points yet." : $"{s.Prog.Route.Count} patrol point(s){(cam != null ? $"; the first {(new Vector3D(s.Prog.Route[0][0], s.Prog.Route[0][1], s.Prog.Route[0][2]) - cam.Pos).Length():0} m from you" : "")}.");
        string st = _note != null && now < _noteUntil ? _note
            : s.JobTag > 0 ? $"This one's program is its own (kept as '{s.Name} [job {s.JobTag}]': it goes with it through a power cycle)."
            : "This one runs its design's default program. Change a switch and its program is its own.";
        Set(_status, st);
    }
}
