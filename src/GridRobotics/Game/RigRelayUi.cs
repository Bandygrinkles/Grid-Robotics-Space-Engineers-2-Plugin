using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using HarmonyLib;
using Keen.Game2.Client.UI.TerminalScreen.ControlPanel;
using Keen.Game2.Client.UI.TerminalScreen.ControlPanel.Views;
using Keen.Game2.Simulation.StreamedUI.Terminal.ControlPanel;
using Keen.VRage.Multiplayer.SecureIds;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>A control panel's block settings (its middle column, BlockControlsScreen) got their view model: the Mecha
/// Relay's panel goes over them (RelayPanel). (Not ControlPanelRightScreen's constructor: the game's precompiled code has
/// it inlined into ControlPanelScreen's XAML builder, so a patch on it never runs. Avalonia calls this override.)</summary>
[Feature(Features.GridNpcs)]
[HarmonyPatch(typeof(BlockControlsScreen), "OnDataContextChanged")]
static class RelayPanelPatch
{
    static bool _told;

    static void Postfix(BlockControlsScreen __instance)
    {
        try { RelayPanel.For(__instance); }
        catch (Exception e) { if (!_told) { _told = true; ModLog.Error("mecha relay: its panel in the control panel", e); } }
    }
}

/// <summary>
/// The Mecha Relay's own settings in its control panel: over the sensor's settings when one Mecha Relay is picked in the
/// list, a Program and a State menu (the saved programs; this grid's custom states, then other grids'), what it does now,
/// and its grid. The server keeps the picks in the block's name (GridNpcRelay.cs); this asks it about the block picked
/// (RelayLink.View) and sends picks through RoboBrain.ServerQueue. Built as the Robotics tabs are.
/// </summary>
sealed class RelayPanel : Border
{
    static readonly IBrush Bg = B(0xE6, 14, 18, 24), Fg = B(0xFF, 222, 228, 235), Dim = B(0xFF, 150, 160, 172), Btn = B(0xFF, 44, 56, 70),
        BtnOn = B(0xFF, 30, 120, 170), Head = B(0xFF, 240, 190, 70), Edge = B(0xFF, 70, 86, 104);
    static IBrush B(byte a, byte r, byte g, byte b) => new SolidColorBrush(Color.FromArgb(a, r, g, b));
    static readonly ConditionalWeakTable<BlockControlsScreen, RelayPanel> Panels = new();
    static bool _toldNoPlace, _toldErr, _toldShown, _toldPlaced;

    readonly BlockControlsScreen _screen;
    readonly TextBlock _progText = new(), _stateText = new(), _grid, _now;
    readonly Border _progBtn, _stateBtn;
    readonly StackPanel _list = new();
    readonly ScrollViewer _listView;   // (its choices scroll past a few: the block's settings stay in sight under it)
    readonly DispatcherTimer _timer;
    ControlPanelViewModel _vm;
    EntityId _id; bool _has; long _askedAt;
    RelayView _view;
    string _open;   // the menu open: "program", "state" or null

    /// <summary>A control panel's block settings: their panel (made the first time), its view model looked at again.</summary>
    internal static void For(BlockControlsScreen screen)
    {
        if (!Panels.TryGetValue(screen, out var panel))
        {
            panel = Attach(screen);
            if (panel == null) return;
            Panels.Add(screen, panel);
        }
        panel.Hook();
        // (made after the screen was put on screen: its AttachedToVisualTree has been and gone, so its timer starts here)
        if (screen.GetVisualRoot() != null && !panel._timer.IsEnabled) panel._timer.Start();
    }

    /// <summary>Its place: the top of the block's settings list (the screen's ScrollViewer of the inspector's rows, row 4 of
    /// its grid). That list is a fixed 545 px high, so the panel goes inside it, over the rows, and scrolls with them.</summary>
    static RelayPanel Attach(BlockControlsScreen screen)
    {
        // (the Energy Shield's rows may have put the rows in a StackPanel first: ShieldPanel)
        static bool Holds(ScrollViewer s) => s.Content is ItemsControl || s.Content is StackPanel sp && sp.Children.OfType<ItemsControl>().Any();
        var sv = (screen.Content as Grid)?.Children.OfType<ScrollViewer>().FirstOrDefault(Holds) ?? Below<ScrollViewer>(screen, Holds);
        if (sv == null)
        {
            if (!_toldNoPlace) { _toldNoPlace = true; ModLog.Write("mecha relay: the control panel's block settings weren't found: the relay's menus can't be shown there"); }
            return null;
        }
        var panel = new RelayPanel(screen);
        if (sv.Content is StackPanel held) held.Children.Insert(0, panel);
        else
        {
            var rows = (ItemsControl)sv.Content;
            sv.Content = null;   // (the rows let go first: a control has one parent)
            var stack = new StackPanel();
            stack.Children.Add(panel);
            stack.Children.Add(rows);
            sv.Content = stack;
        }
        if (!_toldPlaced) { _toldPlaced = true; ModLog.Write("mecha relay: its panel is in the control panel's block settings (shown while one Mecha Relay is picked)"); }
        return panel;
    }

    static T Below<T>(ILogical root, Func<T, bool> ok) where T : class
    {
        foreach (var c in root.GetLogicalChildren())
        {
            if (c is T t && ok(t)) return t;
            var deeper = Below(c, ok);
            if (deeper != null) return deeper;
        }
        return null;
    }

    RelayPanel(BlockControlsScreen screen)
    {
        _screen = screen;
        IsVisible = false;
        Background = Bg; BorderBrush = Edge; BorderThickness = new Thickness(1); CornerRadius = new CornerRadius(4);
        Padding = new Thickness(12, 10); Margin = new Thickness(0, 7.5, 14, 6);   // (lined up with the rows under it)
        var col = new StackPanel();
        col.Children.Add(new TextBlock { Text = "MECHA RELAY", FontSize = 17, FontWeight = FontWeight.Bold, Foreground = Head });
        col.Children.Add(Txt("While its sensor detects something (its area and filters below), its grid runs the program and plays the custom state picked here, whatever that state's own conditions say. Nothing detected: its grid has its own again.", 13, Dim));
        _progBtn = Menu(_progText, () => Toggle("program"));
        _stateBtn = Menu(_stateText, () => Toggle("state"));
        col.Children.Add(Row("Program", _progBtn));
        col.Children.Add(Row("State", _stateBtn));
        _listView = new ScrollViewer { Content = _list, MaxHeight = 300, Margin = new Thickness(0, 4, 0, 0), IsVisible = false };
        col.Children.Add(_listView);
        _grid = Txt("", 13, Fg); _grid.Margin = new Thickness(0, 8, 0, 0);
        _now = Txt("", 13, Dim);
        col.Children.Add(_grid);
        col.Children.Add(_now);
        Child = col;
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) =>
        {
            try { Tick(); }
            catch (Exception e) { if (!_toldErr) { _toldErr = true; ModLog.Error("mecha relay: its panel", e); } }
        });
        // (its view model: RelayPanelPatch hooks each one the screen gets; shown again, it looks again)
        screen.AttachedToVisualTree += (_, _) => { try { Hook(); _timer.Start(); } catch { } };
        // (the terminal closed: its view model let go, so no panel left behind answers it; hooked again when shown)
        screen.DetachedFromVisualTree += (_, _) =>
        {
            try { _timer.Stop(); if (_vm != null) _vm.PropertyChanged -= OnVm; } catch { }
            _vm = null; _has = false; _view = null; _open = null;
        };
    }

    static TextBlock Txt(string s, double size, IBrush fg) =>
        new() { Text = s, FontSize = size, Foreground = fg, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2) };

    static Grid Row(string label, Control menu)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("110,*"), Margin = new Thickness(0, 6, 0, 0) };
        var l = new TextBlock { Text = label, FontSize = 15, Foreground = Fg, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(l, 0); Grid.SetColumn(menu, 1);
        g.Children.Add(l); g.Children.Add(menu);
        return g;
    }

    static Border Menu(TextBlock text, Action click)
    {
        text.FontSize = 15; text.Foreground = Fg; text.TextTrimming = TextTrimming.CharacterEllipsis;
        var b = new Border { Background = Btn, CornerRadius = new CornerRadius(3), Padding = new Thickness(10, 4), Child = text, HorizontalAlignment = HorizontalAlignment.Stretch };
        b.PointerPressed += (_, e) => { e.Handled = true; try { click(); } catch (Exception ex) { ModLog.Error("mecha relay: a menu", ex); } };
        return b;
    }

    static Border Choice(string text, string sub, bool on, Action click)
    {
        var cell = new StackPanel();
        cell.Children.Add(new TextBlock { Text = text, FontSize = 14, Foreground = Fg, TextTrimming = TextTrimming.CharacterEllipsis });
        if (!string.IsNullOrEmpty(sub)) cell.Children.Add(new TextBlock { Text = sub, FontSize = 12, Foreground = Dim, TextTrimming = TextTrimming.CharacterEllipsis });
        var b = new Border { Background = on ? BtnOn : Btn, CornerRadius = new CornerRadius(3), Padding = new Thickness(10, 3), Margin = new Thickness(110, 2, 0, 0), Child = cell };
        b.PointerPressed += (_, e) => { e.Handled = true; try { click(); } catch (Exception ex) { ModLog.Error("mecha relay: a choice", ex); } };
        return b;
    }

    internal void Hook()
    {
        var vm = _screen.DataContext as ControlPanelViewModel;
        if (ReferenceEquals(vm, _vm)) return;
        if (_vm != null) _vm.PropertyChanged -= OnVm;
        _vm = vm;
        if (_vm != null) _vm.PropertyChanged += OnVm;
        Pick();
    }

    void OnVm(object sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is "DetailsInfo" or "BlockTerminalSelection" or "HasMultipleBlocksSelected")
            try { Pick(); } catch { }
    }

    /// <summary>The one block picked in the list (a Mecha Relay or not: the server says), read as the game's own
    /// ControlPanelViewModel.OnClose reads it.</summary>
    void Pick()
    {
        ControlPanelEntityModel model = null;
        try
        {
            var sel = _vm?.BlockTerminalSelection;
            if (sel != null && sel.Count == 1 && sel[0] is ControlPanelEntityViewModel picked) model = picked.Model;
        }
        catch { }
        if (model == null) { if (_has) { _has = false; _open = null; Show(null); } return; }
        if (_has && _id == model.EntityId) return;
        _has = true; _id = model.EntityId; _view = null; _open = null;
        Show(null);
        Ask();
    }

    void Ask()
    {
        var id = _id;
        _askedAt = Environment.TickCount64;
        RoboBrain.ServerQueue.Enqueue(s => GridNpc.RelayAsk(s, id));
    }

    void Tick()
    {
        Pick();
        if (!_has) return;
        var v = RelayLink.View;
        if (v != null && v.Id == _id && !ReferenceEquals(v, _view)) { _view = v; Show(v); }
        // (what it detects changes: asked again each second while a relay is picked)
        if (_view != null && _view.Relay && Environment.TickCount64 - _askedAt > 1000) Ask();
    }

    void Show(RelayView v)
    {
        bool relay = v != null && v.Relay;
        IsVisible = relay;
        if (!relay) { _listView.IsVisible = false; return; }
        if (!_toldShown) { _toldShown = true; ModLog.Write("mecha relay: its Program and State menus are shown in its control panel"); }
        _progText.Text = (v.Program.Length > 0 ? v.Program : "None: its own program") + "   ▾";
        _stateText.Text = (v.State.Length > 0 ? v.State : "None: its own states") + "   ▾";
        _progBtn.Background = _open == "program" ? BtnOn : Btn;
        _stateBtn.Background = _open == "state" ? BtnOn : Btn;
        _grid.Text = string.IsNullOrEmpty(v.Grid) ? $"Its grid: {v.Kind}" : $"Its grid: {v.Grid} ({v.Kind})";
        _now.Text = v.Now;
        _now.Foreground = v.Working && v.Detects ? Head : Dim;
        List();
    }

    void Toggle(string which)
    {
        _open = _open == which ? null : which;
        if (_view != null) Show(_view);
    }

    /// <summary>The open menu's choices, under the two menus.</summary>
    void List()
    {
        _list.Children.Clear();
        var v = _view;
        _listView.IsVisible = _open != null && v != null && v.Relay;
        if (!_listView.IsVisible) return;
        if (_open == "program")
        {
            _list.Children.Add(Choice("None", "its own program (the Grid Programming tab's)", v.Program.Length == 0, () => Send("", null, null)));
            foreach (var p in v.Programs.Take(40))
                _list.Children.Add(Choice(p, null, p.Equals(v.Program, StringComparison.OrdinalIgnoreCase), () => Send(p, null, null)));
            if (v.Programs.Length == 0) _list.Children.Add(Hint("No saved programs yet: make one in Robotics > Grid Programming (New program)."));
        }
        else
        {
            _list.Children.Add(Choice("None", "its own states", v.State.Length == 0, () => Send(null, "", null)));
            foreach (var s in v.Own)
                _list.Children.Add(Choice(s, "this grid's", s.Equals(v.State, StringComparison.OrdinalIgnoreCase), () => Send(null, s, null)));
            foreach (var (s, from, label) in v.Others.Where(o => !v.Own.Contains(o.State, StringComparer.OrdinalIgnoreCase)))
                _list.Children.Add(Choice(s, $"from {label}: copied onto this grid (its clip fitted to its parts)", false, () => Send(null, s, from)));
            if (v.Own.Length == 0 && v.Others.Length == 0) _list.Children.Add(Hint("No custom states yet: make one in Robotics > Custom States, and its clip in Grid Rigging."));
        }
    }

    static TextBlock Hint(string s) { var t = Txt(s, 12, Dim); t.Margin = new Thickness(110, 4, 0, 0); return t; }

    void Send(string program, string state, string from)
    {
        var id = _id;
        _open = null;
        _listView.IsVisible = false;
        _progBtn.Background = Btn; _stateBtn.Background = Btn;
        _askedAt = Environment.TickCount64;
        RoboBrain.ServerQueue.Enqueue(s => GridNpc.RelaySet(s, id, program, state, from));
    }
}
