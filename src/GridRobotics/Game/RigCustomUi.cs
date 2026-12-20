using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using GridRobotics.Core;
using ProgView = GridRobotics.Game.GridNpc.ProgView;

namespace GridRobotics.Game;

/// <summary>
/// The Robotics category's fifth tab, "Custom States".
///
/// Left: the player's mechs, robots and regular grids in the world. Middle: the picked one's custom states, in the order
/// they are tried (the first whose conditions hold plays). Right: the picked state's program: its clip, the state it
/// acts as (it moves the mech as that state does: GridNpcCustom.cs), when it plays, and the jobs it holds on or off
/// while it plays. Far right: its clips and the saved clips, each a click to give the picked state. Built as the Grid
/// Programming tab is; it never touches game state: its changes go to the simulation thread (GridNpc.CustomPut,
/// CustomTakeSaved), what it shows comes back with the editor's snapshots (RigLink.Latest.Progs, MachineProgs). A custom
/// state's own clip is made in Grid Rigging, where it is listed under the mech's own states. A regular grid's custom
/// states play clips on its own motors; it has no jobs, target or damage to wait on.
/// </summary>
sealed class CustomTab : Border, ICondHost
{
    readonly IBrush _bg = B(0xF0, 14, 18, 24), _fg = B(0xFF, 222, 228, 235), _dim = B(0xFF, 140, 150, 162), _btn = B(0xFF, 44, 56, 70), _btnOn = B(0xFF, 30, 120, 170),
        _btnOff = B(0xFF, 110, 60, 50), _row = B(0x00, 0, 0, 0), _rowSel = B(0xFF, 36, 70, 100), _warn = B(0xFF, 255, 150, 90), _good = B(0xFF, 90, 200, 120),
        _menuBg = B(0xFF, 20, 26, 34), _edge = B(0xFF, 30, 120, 170);
    static IBrush B(byte a, byte r, byte g, byte b) => new SolidColorBrush(Color.FromArgb(a, r, g, b));

    readonly StackPanel _list, _states, _detail, _clips;
    readonly TextBlock _mechLine, _status, _none, _clipsHint;
    string _clipsSig = "";
    readonly Canvas _overlay;
    Border _menu;
    ScrollColumn _detailScroll;
    int _selId, _scroll; string _selState = ""; string _listSig = "", _statesSig = "", _detailSig = "";
    long _lastPing, _noteUntil; string _note;
    ProgView _sel;
    // (what was just changed here, shown until the simulation's snapshots have it)
    List<CustomState> _work; int _workFor; long _workAt;
    const int Rows = 16;

    static readonly float[] DamageSteps = { 0, 10, 20, 30, 40, 50, 60, 70, 80, 90 };
    static readonly float[] SpeedSteps = { 0, 0.5f, 1, 2, 3, 4, 5, 6, 8, 10, 12, 15, 20, 25, 30, 40, 50, 75, 100 };
    static readonly float[] NearSteps = { 0, 5, 10, 15, 20, 30, 40, 50, 75, 100, 150, 200, 300, 500, 1000 };
    static readonly float[] HoldSteps = { 0, 0.5f, 1, 1.5f, 2, 3, 4, 5, 8, 10, 15, 20, 30, 60 };
    static readonly float[] RateSteps = { 0.25f, 0.5f, 0.75f, 1, 1.25f, 1.5f, 2, 3, 4 };
    static readonly (string Id, string Name)[] Switches =
    {
        ("weapons", "Weapon use"), ("flight", "Thruster flight"), ("tools", "Tool use"), ("melee", "Melee weapons"), ("attack", "Attack enemies"),
        ("defend", "Defend the player"), ("repair", "Repair"), ("gather", "Gather and drop off"), ("patrol", "Patrol"),
    };
    static readonly Dictionary<string, string> JobNames = new()
    {
        ["attack"] = "attacking", ["defend"] = "defending you", ["follow"] = "following you", ["repair"] = "repairing", ["gather"] = "gathering or dropping off",
        ["patrol"] = "patrolling", ["stay"] = "told to stay", ["standby"] = "standing by",
    };

    public CustomTab()
    {
        HorizontalAlignment = HorizontalAlignment.Stretch; VerticalAlignment = VerticalAlignment.Stretch;
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("360,400,*,350") };   // (its mechs, the picked one's custom states, the picked state's program, its clips)

        var left = new StackPanel();
        left.Children.Add(Txt("MECHS AND ROBOTS", 14, bold: true));
        left.Children.Add(Txt("yours, in the world (regular grids too); click one for its custom states", 11, _dim, wrap: true));
        _list = new StackPanel(); left.Children.Add(_list);
        left.Children.Add(Row(Btn("up", () => { _scroll = Math.Max(0, _scroll - 6); _listSig = ""; }), Btn("down", () => { _scroll += 6; _listSig = ""; })));
        // (each column keeps to its panel and scrolls with the wheel when it is taller: RigScroll.cs)
        var leftBack = new Border { Background = _bg, Padding = new Thickness(10), Child = Col(left) };
        Grid.SetColumn(leftBack, 0); grid.Children.Add(leftBack);

        var mid = new StackPanel();
        mid.Children.Add(Txt("CUSTOM STATES", 14, bold: true));
        _mechLine = Txt("", 12, _dim, wrap: true);
        mid.Children.Add(_mechLine);
        var midHint = Txt("States of your own, beside the ones it has by itself (idle, walk, ...). The first one from the top that is on and whose conditions hold plays; with none, it does as always.", 11, _dim, wrap: true);
        midHint.MaxWidth = 370; midHint.HorizontalAlignment = HorizontalAlignment.Left;
        mid.Children.Add(midHint);
        mid.Children.Add(Row(Btn("New custom state", NewState), Btn("Move up", () => Move(-1)), Btn("Move down", () => Move(1))));
        _states = new StackPanel(); mid.Children.Add(_states);
        var midBack = new Border { Background = _bg, Padding = new Thickness(10), Margin = new Thickness(8, 0, 0, 0), Child = Col(mid) };
        Grid.SetColumn(midBack, 1); grid.Children.Add(midBack);

        var right = new StackPanel();
        _none = Txt("", 13, _dim, wrap: true);
        _none.MaxWidth = 760; _none.HorizontalAlignment = HorizontalAlignment.Left;
        _detail = new StackPanel();
        _status = Txt("", 12, _dim, wrap: true, top: 8);
        _status.MaxWidth = 900; _status.HorizontalAlignment = HorizontalAlignment.Left;
        right.Children.Add(_none); right.Children.Add(_detail); right.Children.Add(_status);
        _detailScroll = Col(right);
        var rightBack = new Border { Background = _bg, Padding = new Thickness(14, 10), Margin = new Thickness(8, 0, 0, 0), Child = _detailScroll };
        Grid.SetColumn(rightBack, 2); grid.Children.Add(rightBack);

        var clipsCol = new StackPanel();
        clipsCol.Children.Add(Txt("CLIPS", 14, bold: true));
        _clipsHint = Txt("", 11, _dim, wrap: true); _clipsHint.MaxWidth = 320; _clipsHint.HorizontalAlignment = HorizontalAlignment.Left;
        clipsCol.Children.Add(_clipsHint);
        _clips = new StackPanel(); clipsCol.Children.Add(_clips);
        var clipsBack = new Border { Background = _bg, Padding = new Thickness(10), Margin = new Thickness(8, 0, 0, 0), Child = Col(clipsCol) };
        Grid.SetColumn(clipsBack, 3); grid.Children.Add(clipsBack);

        _overlay = new Canvas();
        var root = new Panel();
        root.Children.Add(grid); root.Children.Add(_overlay);
        Child = root;
        AddHandler(PointerPressedEvent, (_, e) => { var m = _menu; if (m == null) return; try { var at = e.GetPosition(m); if (at.X >= 0 && at.Y >= 0 && at.X <= m.Bounds.Width && at.Y <= m.Bounds.Height) return; } catch { } CloseMenu(); },
                   Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    // ================= what is shown, what is changed =================
    /// <summary>The picked mech's custom states: what was just changed here, until the simulation's snapshots have it.</summary>
    List<CustomState> Cur(ProgView v)
    {
        if (v == null) return new();
        if (_work != null && _workFor == v.Id && Environment.TickCount64 - _workAt < 900) return _work;
        _work = null;
        return v.Custom.Select(c => c.Clone()).ToList();
    }

    /// <summary>A change to the picked mech's custom states: made here, sent to the simulation (which keeps it with its
    /// animations).</summary>
    void Edit(Action<List<CustomState>> change, string renamedFrom = null, string renamedTo = null)
    {
        var v = _sel;
        if (v == null) return;
        var list = Cur(v).Select(c => c.Clone()).ToList();
        change(list);
        _work = list; _workFor = v.Id; _workAt = Environment.TickCount64;
        var send = list.Select(c => c.Clone()).ToList(); int id = v.Id;
        Send(() => GridNpc.CustomPut(id, send, renamedFrom, renamedTo));
        _statesSig = ""; _detailSig = "";
    }

    /// <summary>A change to the picked state.</summary>
    void EditState(Action<CustomState> change)
    {
        string name = _selState;
        Edit(list => { var c = list.FirstOrDefault(x => x.Name == name); if (c != null) change(c); });
    }

    string NameProblem(string name, ProgView v, string but = null)
    {
        if (string.IsNullOrWhiteSpace(name)) return "No name typed.";
        string asState = name.Trim().ToLowerInvariant().Replace(' ', '_');
        if (Array.IndexOf(GridNpc.RigStates, asState) >= 0) return $"'{name}' is one of its own states: give yours another name.";
        if (Cur(v).Any(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && c.Name != but)) return $"It has a custom state named '{name}' already.";
        if (v.Clips.Any(k => k.Equals(name, StringComparison.OrdinalIgnoreCase)) && !(but != null && name.Equals(but, StringComparison.OrdinalIgnoreCase))) return $"One of its clips is named '{name}' already: give the state another name.";
        return null;
    }

    void NewState()
    {
        var v = _sel;
        if (v == null) { Say("Pick a mech or robot first."); return; }
        if (Cur(v).Count >= GridNpc.CustomMax) { Say($"It has {GridNpc.CustomMax} custom states: the most one may have."); return; }
        NameBegin("a name for the new custom state", name =>
        {
            var now = _sel;
            if (now == null || now.Id != v.Id) return;
            string bad = NameProblem(name, now);
            if (bad != null) { Say(bad); return; }
            Edit(list => list.Add(new CustomState { Name = name, On = false }));
            _selState = name;
            Say($"'{name}' made, off for now. Set when it plays and its jobs here, make its clip in Grid Rigging (it is in the STATES list there), then switch it on.");
        });
    }

    void Rename()
    {
        var v = _sel; string from = _selState;
        if (v == null || string.IsNullOrEmpty(from)) return;
        NameBegin($"a new name for '{from}'", to =>
        {
            var now = _sel;
            if (now == null || now.Id != v.Id) return;
            string bad = NameProblem(to, now, from);
            if (bad != null) { Say(bad); return; }
            Edit(list => { var c = list.FirstOrDefault(x => x.Name == from); if (c != null) c.Name = to; }, from, to);
            _selState = to;
            Say($"'{from}' is '{to}' now (its own clip went with it).");
        });
    }

    void Delete()
    {
        string name = _selState;
        if (_sel == null || string.IsNullOrEmpty(name)) return;
        Edit(list => list.RemoveAll(c => c.Name == name));
        _selState = "";
        Say($"'{name}' deleted, its own clip with it.");
    }

    void Move(int dir)
    {
        string name = _selState;
        if (_sel == null || string.IsNullOrEmpty(name)) { Say("Pick one of its custom states first."); return; }
        Edit(list =>
        {
            int at = list.FindIndex(c => c.Name == name), to = at + dir;
            if (at < 0 || to < 0 || to >= list.Count) return;
            (list[at], list[to]) = (list[to], list[at]);
        });
    }

    /// <summary>A custom state's own clip as the simulation has it, told ("": none yet).</summary>
    static string OwnClip(ProgView v, string name)
    {
        int i = Array.FindIndex(v.Custom, c => c.Name == name);
        return i >= 0 && i < v.CustomClips.Length ? v.CustomClips[i] : "";
    }

    static float StepOf(float[] steps, float now, int dir)
    {
        int at = 0; float best = float.MaxValue;
        for (int i = 0; i < steps.Length; i++) { float d = MathF.Abs(steps[i] - now); if (d < best) { best = d; at = i; } }
        return steps[Math.Clamp(at + dir, 0, steps.Length - 1)];
    }

    // ================= the picked state's program =================
    void BuildDetail(ProgView v, CustomState c, int index)
    {
        _detail.Children.Clear();
        bool plays = v.CustomNow == c.Name;
        _detail.Children.Add(Row(Txt(c.Name, 17, bold: true), Txt(!c.On ? "off" : plays ? "plays now" : "on, waiting for its conditions", 13, !c.On ? _dim : plays ? _good : _fg)));
        _detail.Children.Add(Row(
            Tog(c.On ? "On" : "Off", c.On, () => EditState(x => x.On = !x.On), 70),
            Btn("Rename", Rename), Btn("Delete", Delete)));

        // ---- its clip
        _detail.Children.Add(Txt("ITS CLIP", 14, bold: true, top: 10));
        string own = OwnClip(v, c.Name);
        bool other = !string.IsNullOrEmpty(c.Clip);
        Border clipBtn = null;
        clipBtn = Btn(other ? $"Plays: '{c.Clip}'   v" : "Plays: its own clip   v", () => ClipMenu(clipBtn, v, 0), 260);
        string clipSaid = other ? (v.Clips.Contains(c.Clip) ? $"another of this {(v.Machine ? "grid" : "mech")}'s clips" : $"that clip is gone: it plays its own, or {(v.Machine ? "the clip of its state at the time" : "the state's usual animation")}")
            : own.Length > 0 ? (v.Machine ? $"its own: {own}" : $"its own: {own} (edit it in Grid Rigging: '{c.Name}' in the STATES list)")
            : v.Machine ? $"none yet: click one of this grid's clips in CLIPS (on the right), or in Grid Rigging right click '{c.Name}' in its STATES and give it the clip open there. Until then the clip of its state at the time plays, if it has one (its program below still runs)."
            : $"none of its own yet: in Grid Rigging pick '{c.Name}' in the STATES list, then Custom: blank or Custom: from dynamic. Until then its usual animation plays (its jobs below still count).";
        var clipText = Txt(clipSaid, 12, own.Length > 0 || (other && v.Clips.Contains(c.Clip)) ? _dim : _warn, wrap: true);
        clipText.MaxWidth = 560;
        _detail.Children.Add(Line(clipBtn, clipText));
        _detail.Children.Add(Stepper("Clip speed", $"{(c.Speed > 0 ? c.Speed : 1f):0.##}x", "how fast its clip plays (1x: as made)",
            dir => EditState(x => x.Speed = StepOf(RateSteps, x.Speed > 0 ? x.Speed : 1f, dir))));

        // ---- when it plays ----
        _detail.Children.Add(Txt("WHEN IT PLAYS", 14, bold: true, top: 10));
        var whenHint = Txt("Every condition that is set must hold. With none set it plays all the time it is on.", 11, _dim, wrap: true);
        _detail.Children.Add(whenHint);
        Border baseBtn = null;
        baseBtn = Btn($"While it is: {(c.Base.Length > 0 ? c.Base.Replace('_', ' ') : "in any state")}   v", () => BaseMenu(baseBtn), 260);
        _detail.Children.Add(Line(baseBtn, Said(v.Machine ? "its own state at the time, read from how it moves: idle, walk (under 4 m/s), run, back, a strafe, a turn on the spot, fly (up against gravity)."
                                                         : "its own state at the time (fly: any of its flight states). In a walking state its clip keeps pace with its stride.")));
        if (!v.Machine)
        {
            Border jobBtn = null;
            jobBtn = Btn($"Its job is: {(c.Job.Length > 0 ? JobNames.GetValueOrDefault(c.Job, c.Job) : "any")}   v", () => JobMenu(jobBtn), 260);
            _detail.Children.Add(Line(jobBtn, Said("what its program has it doing (Grid Programming)")));
            _detail.Children.Add(Stepper("Damage taken", c.Damage > 0 ? $"at least {c.Damage:0}%" : "any", "how much of it has been shot away",
                dir => EditState(x => x.Damage = StepOf(DamageSteps, x.Damage, dir))));
        }
        _detail.Children.Add(Stepper("Speed at least", c.SpeedMin > 0 ? $"{c.SpeedMin:0.#} m/s" : "no bound", "how fast it moves",
            dir => EditState(x => x.SpeedMin = StepOf(SpeedSteps, x.SpeedMin, dir))));
        _detail.Children.Add(Stepper("Speed at most", c.SpeedMax > 0 ? $"{c.SpeedMax:0.#} m/s" : "no bound", "",
            dir => EditState(x => x.SpeedMax = StepOf(SpeedSteps, x.SpeedMax, dir))));
        if (!v.Machine)
        {
            _detail.Children.Add(Line(
                Btn($"Target: {(c.Target == 1 ? "it has one" : c.Target == 2 ? "it has none" : "any")}", () => EditState(x => x.Target = (x.Target + 1) % 3), 260),
                Said("whether its guns have something to aim at (click: any, it has one, it has none)")));
            _detail.Children.Add(Stepper("Target within", c.Near > 0 ? $"{c.Near:0} m" : "any distance", "how near its target is",
                dir => EditState(x => x.Near = StepOf(NearSteps, x.Near, dir))));
        }
        _detail.Children.Add(Line(
            Btn($"Pilot: {(c.Pilot == 1 ? "aboard" : c.Pilot == 2 ? "none aboard" : "any")}", () => EditState(x => x.Pilot = (x.Pilot + 1) % 3), 260),
            Said(v.Machine ? "whether someone sits in a seat on it (click: any, aboard, none aboard)" : "whether someone pilots it (click: any, aboard, none aboard)")));
        // A parameter as the game's Event Controller's (RigCondUi.cs): it plays only while that holds too
        _detail.Children.Add(Txt("PARAMETER (AS AN EVENT CONTROLLER'S)", 13, bold: true, top: 6));
        _detail.Children.Add(CondUi.Editor(this, c.Cond, v.CondBlocks, CondNowOf(v, c), nc => EditState(x => x.Cond = nc?.Clone()),
            "None: the conditions above decide alone. Pick one of the game's parameters to have it play only while that holds too."));
        _detail.Children.Add(Stepper("Plays at least", c.Hold > 0 ? $"{c.Hold:0.#} s" : "no least time", "once begun, it plays this long even if its conditions end sooner",
            dir => EditState(x => x.Hold = StepOf(HoldSteps, x.Hold, dir))));

        // ---- what it does ----
        if (!v.Machine)
        {
            _detail.Children.Add(Txt("WHAT IT DOES WHILE IT PLAYS", 14, bold: true, top: 10));
            Border asBtn = null;
            asBtn = Btn($"Acts as: {(c.As.Length > 0 ? c.As.Replace('_', ' ') : "nothing: it stays as it is")}   v", () => AsMenu(asBtn), 260);
            _detail.Children.Add(Line(asBtn, Said("the state whose moves it makes: walk, run, back or a strafe walk it that way, a turn turns it on the spot, fly lifts it to hover 4 m up, idle and parked hold it still; its animation is that state's unless it has a clip. It needs a working Mecha Brain and no pilot aboard. Once it plays, \"While it is\" and the speed bounds are the trigger it began on, not read again (its own moves change them).")));
        }

        // ---- its program while it plays, laid out as Grid Programming is
        if (v.Machine) { BuildMachineProgram(v, c); return; }
        _detail.Children.Add(Txt("ITS PROGRAM WHILE IT PLAYS", 14, bold: true, top: 10));
        _detail.Children.Add(Said("Its switches are its own program's (Grid Programming), or those of a saved program it runs; each can be left so, or held on or off while this state plays. Click one: as programmed, on, off. Its places (where it gathers, its drop-off, its patrol points) stay its program's."));
        Border run = null;
        run = Btn($"Runs: {(c.Program.Length > 0 ? $"'{c.Program}'" : "its own program")}   v", () => RunMenu(run, false), 260);
        _detail.Children.Add(Line(run, Said(c.Program.Length == 0 ? "Its own program (Grid Programming) while this state plays, with the switches below set over it."
            : ProgLibrary.Exists(c.Program) ? $"The saved program '{c.Program}' in place of its own while this state plays (its places and Mecha Brain scripts stay its own), with the switches below set over it. Changed in Grid Programming, it runs as changed."
            : $"'{c.Program}' is no saved program now (renamed or deleted?): its own program runs.")));
        _detail.Children.Add(Txt("WHAT IT MAY USE", 13, bold: true, top: 6));
        for (int i = 0; i < Switches.Length; i++)
        {
            if (Switches[i].Id == "attack") _detail.Children.Add(Txt("JOBS", 13, bold: true, top: 6));
            var (id, name) = Switches[i];
            _detail.Children.Add(Line(JobBtn(c, id, name, c.Program.Length > 0 ? "as its program" : "as programmed"), Said(SwitchWhat.GetValueOrDefault(id, ""))));
        }
        // a whole program's switches at once, copied: the mech's own as it stands, or one saved in Grid Programming
        _detail.Children.Add(Txt("PROGRAMS", 13, bold: true, top: 6));
        Border progBtn = null;
        progBtn = Btn($"Copy a saved program's switches ({ProgLibrary.All().Count})   v", () => ProgMenu(progBtn), 320);
        _detail.Children.Add(Wrap(
            Btn("Take its program as it is now", () => { var pv = _sel; if (pv?.Prog == null) return; var now = ProgLibrary.Saved.Of("", pv.Prog).Switches; EditState(x => { x.Jobs.Clear(); foreach (var (id, on) in now) x.Jobs[id] = on; }); }),
            progBtn,
            Btn("All as programmed", () => EditState(x => x.Jobs.Clear()))));
        _detail.Children.Add(Said("Copy a saved program's switches sets every switch above as that program has them (a copy: it doesn't change with the program; Runs does). Take its program as it is now copies the mech's own switches as they stand. Either way they are this state's then: change any of them above."));
    }

    /// <summary>A regular grid's state's program: the saved program it runs and its own switches over it, of what a grid
    /// with no NPC can do (GridNpcMachineProg.cs).</summary>
    void BuildMachineProgram(ProgView v, CustomState c)
    {
        _detail.Children.Add(Txt("ITS PROGRAM WHILE IT PLAYS", 14, bold: true, top: 10));
        _detail.Children.Add(Said($"It has: {(v.Has.Length > 0 ? v.Has : "...")}. A regular grid has no NPC: of a program it does what a grid can, while this state plays."));
        Border run = null;
        run = Btn($"Runs: {(c.Program.Length > 0 ? $"'{c.Program}'" : "no program")}   v", () => RunMenu(run, true), 260);
        _detail.Children.Add(Line(run, Said(c.Program.Length == 0 ? "No saved program: only the switches below that are on."
            : ProgLibrary.Exists(c.Program) ? $"The saved program '{c.Program}' (Grid Programming), with the switches below set over it. Changed there, it runs as changed."
            : $"'{c.Program}' is no saved program now (renamed or deleted?): only the switches below that are on.")));
        foreach (var (id, name) in Switches)
            if (Array.IndexOf(GridNpc.MachineSwitches, id) >= 0)
                _detail.Children.Add(Line(JobBtn(c, id, name, c.Program.Length > 0 ? "as its program" : "off"), Said(MachineSwitchWhat.GetValueOrDefault(id, ""))));
        _detail.Children.Add(Said("Thruster flight, repair, gather and patrol are a mech's or robot's (its NPC does them). Its clip plays on its other joints while its guns' arms aim; with no target the arms play the clip too. Its program pauses while Grid Rigging holds the grid or plays a clip on it."));
    }

    /// <summary>A state's condition now, as the simulation read it (-3: not read yet).</summary>
    static int CondNowOf(ProgView v, CustomState c)
    {
        if (c?.Cond == null || !c.Cond.IsSet()) return -3;
        int i = Array.FindIndex(v.Custom, x => x.Name == c.Name);
        return i >= 0 && i < v.CustomCondNow.Length && v.Custom[i].Cond?.Key() == c.Cond.Key() ? v.CustomCondNow[i] : -3;
    }

    void ICondHost.CondPopup(Control anchor, Border menu, double width, double height) { CloseMenu(); _menu = menu; CondUi.Place(anchor, menu, _overlay, Bounds.Size, width, height); }
    void ICondHost.CondClose() => CloseMenu();

    /// <summary>A switch's three-way button: left to its program (asWhat), held on, held off.</summary>
    Border JobBtn(CustomState c, string id, string name, string asWhat)
    {
        bool set = c.Jobs.TryGetValue(id, out bool on);
        var b = Btn($"{name}: {(set ? (on ? "on" : "off") : asWhat)}", () => EditState(x =>
        {
            // (as programmed -> on -> off -> as programmed)
            if (!x.Jobs.TryGetValue(id, out bool was)) x.Jobs[id] = true;
            else if (was) x.Jobs[id] = false;
            else x.Jobs.Remove(id);
        }), 270);
        b.Background = set ? (on ? _btnOn : _btnOff) : _btn;
        return b;
    }

    /// <summary>The saved programs (Grid Programming): the one picked is run by this state while it plays.</summary>
    void RunMenu(Control anchor, bool machine)
    {
        if (_menu != null) { CloseMenu(); return; }
        var all = ProgLibrary.All();
        var items = new List<(string, string, Action)> { (machine ? "No program" : "Its own program", machine ? "only the switches set below" : "as Grid Programming has it", () => EditState(x => x.Program = "")) };
        foreach (var each in all.Take(14)) { var p = each; items.Add((p.Name, p.Line(), () => EditState(x => x.Program = p.Name))); }
        if (all.Count == 0) items.Add(("None saved yet", "Make one in Grid Programming: New program, under SAVED PROGRAMS.", null));
        else if (all.Count > 14) items.Add(($"... and {all.Count - 14} more", "Grid Programming lists them all", null));
        Menu(anchor, "This state runs it while it plays; changed in Grid Programming, it runs as changed.", items);
    }

    /// <summary>What each switch does on a regular grid (GridNpcMachineProg.cs).</summary>
    static readonly Dictionary<string, string> MachineSwitchWhat = new()
    {
        ["weapons"] = "Its guns fire at what it aims at once they point within 30 degrees of it (never with one of its own grids in the way). Its turrets aim and fire by themselves, as on any grid.",
        ["tools"] = "Its drills, grinders and welders run while this state plays (its clip moves them).",
        ["attack"] = "The hinges and rotors under each gun turn it onto the nearest hostile in its rounds' range (characters, a hostile mech by its torso, hostile grids), in sight.",
        ["defend"] = "The same, for hostiles within 60 m of you or of the grid.",
    };

    /// <summary>What each switch does, in a line (the long form is Grid Programming's).</summary>
    static readonly Dictionary<string, string> SwitchWhat = new()
    {
        ["weapons"] = "Its guns fire at hostiles. Off: it holds fire (its pilot still fires them).",
        ["flight"] = "It may fly by its thrusters, to reach a target or where its jobs send it. Off: it stays on the ground, and lands if it is up.",
        ["tools"] = "Its grinders, welders and drills run by themselves. Off: none of them does.",
        ["melee"] = "Its Energy Blades swing at a target in their reach. Off: it never swings them.",
        ["attack"] = "It goes after hostiles it knows of, up to 1.5 km away.",
        ["defend"] = "It stays by you and fights what comes near.",
        ["repair"] = "It welds damaged or unfinished blocks of yours within 150 m. Needs a welder on an arm, and tool use.",
        ["gather"] = "It drills at its gathering place and brings what it mined to its drop-off. Needs a drill on an arm, tool use, and its places set in Grid Programming.",
        ["patrol"] = "It walks its patrol points round and round (set in Grid Programming).",
    };

    /// <summary>The programs saved in Grid Programming: one picked sets this state's switches as it has them.</summary>
    void ProgMenu(Control anchor)
    {
        if (_menu != null) { CloseMenu(); return; }
        var all = ProgLibrary.All();
        var items = new List<(string, string, Action)>();
        foreach (var each in all.Take(12))
        {
            var p = each;
            items.Add((p.Name, p.Line(), () => EditState(x => { x.Jobs.Clear(); foreach (var (id, on) in p.Switches) x.Jobs[id] = on; })));
        }
        if (items.Count == 0) items.Add(("None saved yet", "In Grid Programming set a mech's switches, then press Save as new.", null));
        Menu(anchor, all.Count > 0 ? "Click one: this state holds every switch as it has them." : null, items);
    }

    void ClipMenu(Control anchor, ProgView v, int from)
    {
        if (_menu != null && from == 0) { CloseMenu(); return; }
        var items = new List<(string, string, Action)> { ("Its own clip", "made in Grid Rigging under this state's name", () => EditState(x => x.Clip = "")) };
        var names = v.Clips.Where(k => k != _selState).ToArray();
        const int page = 9;
        foreach (var each in names.Skip(from).Take(page)) { string n = each; items.Add(($"'{n}'", null, () => EditState(x => x.Clip = n))); }
        if (from + page < names.Length) items.Add(($"More ({names.Length - from - page})...", null, () => ClipMenu(anchor, v, from + page)));
        Menu(anchor, names.Length == 0 ? "It has no clips yet: make them in Grid Rigging." : "Another of this mech's clips may play in place of its own.", items);
    }

    void BaseMenu(Control anchor)
    {
        if (_menu != null) { CloseMenu(); return; }
        var items = new List<(string, string, Action)> { ("In any state", null, () => EditState(x => x.Base = "")) };
        foreach (var each in GridNpc.CustomBases) { string s = each; items.Add((s.Replace('_', ' '), null, () => EditState(x => x.Base = s))); }
        Menu(anchor, null, items);
    }

    void AsMenu(Control anchor)
    {
        if (_menu != null) { CloseMenu(); return; }
        var items = new List<(string, string, Action)> { ("Nothing: it stays as it is", null, () => EditState(x => x.As = "")) };
        foreach (var each in GridNpc.CustomActs) { string s = each; items.Add((s.Replace('_', ' '), null, () => EditState(x => x.As = s))); }
        Menu(anchor, "While this state plays the mech moves as that state does.", items);
    }

    // ================= its clips (the far right) =================
    /// <summary>The picked one's clips and the saved clips, each a click to give the picked custom state.</summary>
    void BuildClips(ProgView v, CustomState c)
    {
        _clips.Children.Clear();
        Set(_clipsHint, c == null ? "Pick one of its custom states: its clips are listed here, and a click gives the state that clip."
                                  : $"Click a clip to make it '{c.Name}''s. With none picked its own clip plays (made in Grid Rigging under the state's name); a saved clip becomes that own clip.");
        _clips.Children.Add(Txt(v.Machine ? "This grid's clips" : "This mech's clips", 12, bold: true, top: 6));
        int shown = 0;
        foreach (var each in v.Clips)
        {
            string name = each;
            if (c != null && name == c.Name) continue;   // (its own clip: plays with none picked)
            if (++shown > 14) { _clips.Children.Add(Txt($"... and {v.Clips.Length - 14} more (the Plays menu lists them all)", 11, _dim, wrap: true)); break; }
            bool used = c != null && c.Clip == name;
            var b = Btn(used ? $"'{name}'   (plays)" : $"'{name}'", () =>
            {
                if (_selState.Length == 0) { Say("Pick one of its custom states first."); return; }
                EditState(x => x.Clip = x.Clip == name ? "" : name);
            }, 310);
            if (used) b.Background = _btnOn;
            _clips.Children.Add(b);
        }
        if (shown == 0) _clips.Children.Add(Txt(v.Machine ? "None yet: make them in Grid Rigging (New clip), or add a saved one below." : "None yet: make them in Grid Rigging, or add a saved one below.", 11, _dim, wrap: true));
        _clips.Children.Add(Txt("Saved clips", 12, bold: true, top: 10));
        var saved = RigClipLibrary.All().Where(x => x.Machine == v.Machine).ToList();
        int k = 0;
        foreach (var each in saved)
        {
            var sc = each;
            if (++k > 14) { _clips.Children.Add(Txt($"... and {saved.Count - 14} more (Grid Rigging's Saved clips lists them all)", 11, _dim, wrap: true)); break; }
            _clips.Children.Add(Btn($"Saved: {sc.Name}", () =>
            {
                var now = _sel; string state = _selState;
                if (now == null || state.Length == 0) { Say("Pick one of its custom states first."); return; }
                int id = now.Id; var clip = sc.Clip;
                Send(() => GridNpc.CustomTakeSaved(id, state, clip));
                Say($"'{sc.Name}' is put on it as '{state}''s own clip (its parts matched by name); the state plays it with no other clip picked.");
                _detailSig = ""; _clipsSig = "";
            }, 310));
        }
        if (k == 0) _clips.Children.Add(Txt("None saved yet: Save clip in Grid Rigging keeps one here for every mech.", 11, _dim, wrap: true));
    }

    void JobMenu(Control anchor)
    {
        if (_menu != null) { CloseMenu(); return; }
        var items = new List<(string, string, Action)> { ("Any", null, () => EditState(x => x.Job = "")) };
        foreach (var each in GridNpc.CustomJobs) { string j = each; items.Add((JobNames.GetValueOrDefault(j, j), null, () => EditState(x => x.Job = j))); }
        Menu(anchor, null, items);
    }

    // ================= small builders (the Grid Programming tab's own way) =================
    TextBlock Txt(string s, double size = 13, IBrush fg = null, bool bold = false, bool wrap = false, double top = 0) => new()
    {
        Text = s, FontSize = size, Foreground = fg ?? _fg, FontWeight = bold ? FontWeight.Bold : FontWeight.Normal,
        TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 2 + top, 6, 2),
    };

    TextBlock Said(string s) { var t = Txt(s, 12, _dim, wrap: true); t.MaxWidth = 560; return t; }

    Border Btn(string text, Action click, double width = double.NaN)
    {
        var b = new Border
        {
            Background = _btn, CornerRadius = new CornerRadius(3), Padding = new Thickness(8, 4), Margin = new Thickness(2), Width = width,
            Child = new TextBlock { Text = text, Foreground = _fg, FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis },
        };
        b.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            try { click(); } catch (Exception ex) { ModLog.Error($"custom states: '{text}'", ex); }
        };
        return b;
    }

    Border Tog(string text, bool on, Action click, double width = double.NaN)
    {
        var b = Btn(text, click, width);
        b.Background = on ? _btnOn : _btn;
        return b;
    }

    /// <summary>A value stepped down and up: its name and value, - and +, and what it is (its words wrap: Line).</summary>
    Control Stepper(string name, string value, string what, Action<int> step)
    {
        var label = new Border
        {
            Background = _btn, CornerRadius = new CornerRadius(3), Padding = new Thickness(8, 4), Margin = new Thickness(2), Width = 190,
            Child = new TextBlock { Text = $"{name}: {value}", Foreground = _fg, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis },
        };
        return Line(label, Btn("-", () => step(-1), 31), Btn("+", () => step(1), 31), Said(what));
    }

    /// <summary>A row whose last item (its words) takes what is left of the column's width and wraps there (a
    /// horizontal row gave its words all the width they asked for, and they ran on under the CLIPS column).</summary>
    static Grid Line(params Control[] items)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions(string.Join(",", Enumerable.Repeat("Auto", Math.Max(0, items.Length - 1)).Append("*"))) };
        for (int i = 0; i < items.Length; i++) { Grid.SetColumn(items[i], i); g.Children.Add(items[i]); }
        return g;
    }

    /// <summary>Buttons side by side, onto a next line when the column is too narrow for them.</summary>
    static WrapPanel Wrap(params Control[] items)
    {
        var p = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var c in items) p.Children.Add(c);
        return p;
    }

    static StackPanel Row(params Control[] items)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var c in items) p.Children.Add(c);
        return p;
    }

    /// <summary>A column of this tab that scrolls (RigScroll.cs); a menu open over it closes as it does.</summary>
    ScrollColumn Col(Control content) { var s = new ScrollColumn(content); s.Scrolled += CloseMenu; return s; }

    void CloseMenu()
    {
        var m = _menu;
        if (m == null) return;
        _menu = null;
        try { _overlay.Children.Remove(m); } catch { }
    }

    /// <summary>A small menu of the tab's own under a control.</summary>
    void Menu(Control anchor, string hint, List<(string Text, string Sub, Action Click)> items)
    {
        CloseMenu();
        Point p;
        try { p = anchor.TranslatePoint(new Point(0, anchor.Bounds.Height + 2), _overlay) ?? new Point(60, 60); } catch { p = new Point(60, 60); }
        var list = new StackPanel { MinWidth = 260 };
        double hgt = 12;
        foreach (var (text, subText, click) in items)
        {
            var cell = new StackPanel();
            cell.Children.Add(new TextBlock { Text = text, Foreground = _fg, FontSize = 13 });
            if (!string.IsNullOrEmpty(subText)) cell.Children.Add(new TextBlock { Text = subText, Foreground = _dim, FontSize = 11 });
            var b = new Border { Background = _btn, CornerRadius = new CornerRadius(3), Padding = new Thickness(8, 3), Margin = new Thickness(2), Child = cell };
            b.PointerPressed += (_, e) =>
            {
                e.Handled = true;
                CloseMenu();
                try { click?.Invoke(); } catch (Exception ex) { ModLog.Error($"custom states: '{text}'", ex); }
            };
            list.Children.Add(b);
            hgt += string.IsNullOrEmpty(subText) ? 30 : 44;
        }
        if (!string.IsNullOrEmpty(hint)) { var h = Txt(hint, 11, _dim, wrap: true); h.MaxWidth = 260; list.Children.Add(h); hgt += 36; }
        _menu = new Border { Background = _menuBg, BorderBrush = _edge, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(4), Child = list };
        Canvas.SetLeft(_menu, Math.Clamp(p.X, 4, Math.Max(4, Bounds.Width - 290)));
        Canvas.SetTop(_menu, Math.Clamp(p.Y, 4, Math.Max(4, Bounds.Height - hgt - 4)));
        _overlay.Children.Add(_menu);
    }

    // ---- a name typed (no text box of the game's theme here: the keys are read, as the Grid Programming tab's are) ----
    Action<string> _naming; string _nameWhat = ""; string _nameText = ""; bool[] _nameWas; long _nameAt; Avalonia.Threading.DispatcherTimer _nameTimer;

    void NameBegin(string what, Action<string> done)
    {
        _naming = done; _nameWhat = what; _nameText = ""; _nameAt = Environment.TickCount64;
        _nameWas = new bool[256];
        for (int vk = 8; vk < 255; vk++) _nameWas[vk] = GridNpc.RigKeyDown(vk);
        _nameTimer ??= new Avalonia.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(30), Avalonia.Threading.DispatcherPriority.Background, (_, _) => { try { NameTick(); } catch (Exception e) { ModLog.Error("custom states: a name typed", e); NameEnd(); } });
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

    static void Send(Action a) => RoboBrain.ServerQueue.Enqueue(_ => { try { a(); } catch (Exception e) { ModLog.Error("custom states: a command", e); } });

    void Say(string text) { _note = text; _noteUntil = Environment.TickCount64 + 9000; }

    static void Set(TextBlock t, string text) { if (t.Text != text) t.Text = text; }

    // ================= each refresh =================
    /// <summary>UI thread, ten times a second: the lists and the picked state's program as the simulation has them.</summary>
    internal void Refresh()
    {
        if (!IsEffectivelyVisible) return;
        long now = Environment.TickCount64;
        if (now - _lastPing > 150) { _lastPing = now; Send(GridNpc.ProgPing); }
        var snap = GridNpc.RigLink.Latest;
        var all = (snap?.Progs ?? Array.Empty<ProgView>()).Concat(snap?.MachineProgs ?? Array.Empty<ProgView>()).ToArray();
        if (all.Length > 0 && !all.Any(x => x.Id == _selId)) { _selId = all[0].Id; _selState = ""; }
        _sel = all.FirstOrDefault(x => x.Id == _selId);

        // its mechs (rebuilt when what the list shows changes)
        string sig = $"{_selId}|{_scroll}|{string.Join(";", all.Select(x => $"{x.Id},{x.Name},{x.Kind},{x.Custom.Length},{x.CustomNow}"))}";
        if (sig != _listSig)
        {
            _listSig = sig;
            _list.Children.Clear();
            _scroll = Math.Clamp(_scroll, 0, Math.Max(0, all.Length - Rows));
            var seen = new Dictionary<string, int>(); var count = all.GroupBy(x => x.Name).ToDictionary(g => g.Key, g => g.Count());
            var rows = new List<(ProgView V, string Name)>();
            foreach (var v in all)
            {
                seen[v.Name] = seen.TryGetValue(v.Name, out int k) ? k + 1 : 1;
                rows.Add((v, count[v.Name] > 1 ? $"{v.Name} ({seen[v.Name]})" : v.Name));
            }
            foreach (var (v, name) in rows.Skip(_scroll).Take(Rows))
            {
                var top = new TextBlock { Text = $"{name}  ·  {v.Kind}", FontSize = 13, Foreground = _fg, TextTrimming = TextTrimming.CharacterEllipsis, Width = 320 };
                string lowText = v.Custom.Length == 0 ? "no custom states" : $"{v.Custom.Length} custom state(s){(v.CustomNow.Length > 0 ? $"  ·  plays '{v.CustomNow}'" : "")}";
                var low = new TextBlock { Text = lowText, FontSize = 11, Foreground = v.CustomNow.Length > 0 ? _good : _dim, TextTrimming = TextTrimming.CharacterEllipsis, Width = 320 };
                var both = new StackPanel(); both.Children.Add(top); both.Children.Add(low);
                var row = new Border { Background = v.Id == _selId ? _rowSel : _row, Padding = new Thickness(4, 2), Child = both };
                int id = v.Id;
                row.PointerPressed += (_, e) => { e.Handled = true; if (_selId != id) { _selId = id; _selState = ""; CloseMenu(); _detailScroll?.ToTop(); } _listSig = ""; _statesSig = ""; _detailSig = ""; };
                _list.Children.Add(row);
            }
        }

        var s = _sel;
        string status = _note != null && now < _noteUntil ? _note : "";
        if (s == null)
        {
            Set(_mechLine, "");
            if (_states.Children.Count > 0) { _states.Children.Clear(); _statesSig = ""; }
            if (_detail.Children.Count > 0) { _detail.Children.Clear(); _detailSig = ""; }
            Set(_none, "No mech or robot of yours is in the world. Build one, name its grid \"NPC: <name>\" and power it; it shows here once it stands up. A regular grid shows once Grid Rigging has picked it (one with custom states shows by itself).");
            if (!_none.IsVisible) _none.IsVisible = true;
            if (_clips.Children.Count > 0) { _clips.Children.Clear(); _clipsSig = ""; Set(_clipsHint, ""); }
            Set(_status, status);
            return;
        }
        var list = Cur(s);
        if (list.Count > 0 && !list.Any(c => c.Name == _selState)) { _selState = list[0].Name; _detailSig = ""; }
        if (list.Count == 0) _selState = "";
        Set(_mechLine, $"{s.Name}  ·  now: {s.State.Replace('_', ' ')}{(s.Job.Length > 0 ? $"  ·  job: {JobNames.GetValueOrDefault(s.Job, s.Job)}" : "")}{(s.Piloted ? "  ·  piloted" : "")}{(s.CustomNow.Length > 0 ? $"  ·  plays '{s.CustomNow}'" : "")}");

        // its custom states
        string ssig = $"{s.Id}|{_selState}|{s.CustomNow}|{string.Join(";", list.Select(c => $"{c.Name},{c.On},{GridNpc.CustomSaid(c)}"))}";
        if (ssig != _statesSig)
        {
            _statesSig = ssig;
            _states.Children.Clear();
            int k = 0;
            foreach (var c in list)
            {
                k++;
                bool plays = s.CustomNow == c.Name;
                var top = new TextBlock { Text = $"{k}.  {c.Name}{(plays ? "  ·  plays now" : c.On ? "" : "  ·  off")}", FontSize = 13, Foreground = plays ? _good : c.On ? _fg : _dim, TextTrimming = TextTrimming.CharacterEllipsis, Width = 360 };
                var low = new TextBlock { Text = GridNpc.CustomSaid(c), FontSize = 11, Foreground = _dim, TextTrimming = TextTrimming.CharacterEllipsis, Width = 360 };
                var both = new StackPanel(); both.Children.Add(top); both.Children.Add(low);
                var row = new Border { Background = c.Name == _selState ? _rowSel : _row, Padding = new Thickness(4, 2), Child = both };
                string name = c.Name;
                row.PointerPressed += (_, e) => { e.Handled = true; CloseMenu(); if (_selState != name) _detailScroll?.ToTop(); _selState = name; _statesSig = ""; _detailSig = ""; };
                _states.Children.Add(row);
            }
            if (list.Count == 0) _states.Children.Add(Txt("None yet: press New custom state and type its name.", 12, _dim, wrap: true));
        }

        // the picked state's program
        int at = list.FindIndex(c => c.Name == _selState);
        var pick = at >= 0 ? list[at] : null;
        if (pick == null)
        {
            if (_detail.Children.Count > 0) { _detail.Children.Clear(); _detailSig = ""; }
            Set(_none, s.Machine ? $"'{s.Name}' is a regular grid with no custom states yet. A custom state plays a clip of its own on the grid's hinges, rotors and pistons (by their own motors) while its conditions hold: the grid's own state (read from how it moves: idle, walk, run, back, a strafe, a turn, fly), its speed, someone seated. It can run a program meanwhile: its guns' arms aim at hostiles and fire, its tools run. Press New custom state to make one."
                                 : $"'{s.Name}' has no custom states yet. A custom state is a state of your own: it has a clip (made in Grid Rigging), the conditions under which it plays (its own state at the time, its job, damage, speed, a target, a pilot), what it does meanwhile (acts as walk, run, fly, ...), and the jobs it holds on or off while it plays. Press New custom state to make one.");
            if (!_none.IsVisible) _none.IsVisible = true;
        }
        else
        {
            if (_none.IsVisible) _none.IsVisible = false;
            string own = OwnClip(s, pick.Name);
            string dsig = $"{s.Id}|{s.Machine}|{pick.Name}|{pick.On}|{pick.Clip}|{pick.Program}|{ProgLibrary.Rev}|{s.Has}|{pick.Speed}|{pick.As}|{pick.Base}|{pick.Job}|{pick.Damage}|{pick.SpeedMin}|{pick.SpeedMax}|{pick.Target}|{pick.Near}|{pick.Pilot}|{pick.Hold}|{string.Join(",", pick.Jobs.OrderBy(j => j.Key).Select(j => $"{j.Key}{j.Value}"))}|{own}|{s.CustomNow == pick.Name}|{string.Join(",", s.Clips)}|{ProgLibrary.All().Count}|{(s.Prog == null ? "" : string.Join("", ProgLibrary.Saved.Of("", s.Prog).Switches.Select(x => x.On ? "1" : "0")))}"
                + $"|{pick.Cond?.Key()}|{CondNowOf(s, pick)}|{string.Join(",", s.CondBlocks.Select(b => $"{b.Name}:{b.Count}:{b.Mask}"))}|{GridNpc.CondCatalogue != null}";
            if (dsig != _detailSig && _menu == null)
            {
                _detailSig = dsig;
                BuildDetail(s, pick, at);
            }
        }
        // its clips (the far right)
        string csig = $"{s.Id}|{s.Machine}|{_selState}|{pick?.Clip}|{string.Join(",", s.Clips)}|{RigClipLibrary.All().Count}";
        if (csig != _clipsSig && _menu == null) { _clipsSig = csig; BuildClips(s, pick); }
        Set(_status, status);
    }
}
