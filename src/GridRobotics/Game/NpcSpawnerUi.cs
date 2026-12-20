using System;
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

/// <summary>A control panel's block settings got their view model: the NPC Spawner's menus go over them (SpawnerPanel),
/// as the Mecha Relay's do (RelayPanelPatch).</summary>
[Feature(Features.GridNpcs + "|" + Features.HostileShips)]
[HarmonyPatch(typeof(BlockControlsScreen), "OnDataContextChanged")]
static class SpawnerPanelPatch
{
    static bool _told;

    static void Postfix(BlockControlsScreen __instance)
    {
        try { SpawnerPanel.For(__instance); }
        catch (Exception e) { if (!_told) { _told = true; ModLog.Error("npc spawner: its panel in the control panel", e); } }
    }
}

/// <summary>
/// The NPC Spawner's menus in its control panel: over the timer's settings while one NPC Spawner is picked. Blueprint: a
/// mech or robot design (a grid NPC) or one of the player's blueprints (a hostile ship); Game NPC: the game's NPCs, then
/// the weapon to give them; Side: hostile or ally. The picks are written into the block's name as it was typed before
/// (NpcSpawner.Set), so more can still be typed there.
/// </summary>
sealed class SpawnerPanel : Border
{
    static readonly IBrush Bg = B(0xE6, 14, 18, 24), Fg = B(0xFF, 222, 228, 235), Dim = B(0xFF, 150, 160, 172), Btn = B(0xFF, 44, 56, 70),
        BtnOn = B(0xFF, 30, 120, 170), Head = B(0xFF, 240, 190, 70), Edge = B(0xFF, 70, 86, 104);
    static IBrush B(byte a, byte r, byte g, byte b) => new SolidColorBrush(Color.FromArgb(a, r, g, b));
    static readonly ConditionalWeakTable<BlockControlsScreen, SpawnerPanel> Panels = new();
    static bool _toldNoPlace, _toldErr, _toldShown;

    readonly BlockControlsScreen _screen;
    readonly TextBlock _bpText = new(), _npcText = new(), _sideText = new(), _now;
    readonly Border _bpBtn, _npcBtn, _sideBtn;
    readonly StackPanel _list = new();
    readonly ScrollViewer _listView;
    readonly DispatcherTimer _timer;
    ControlPanelViewModel _vm;
    EntityId _id; bool _has;
    SpawnerView _view;
    string _open;        // the menu open: "bp", "npc" or null
    string _npcPicked;   // the Game NPC menu's second stage: the NPC whose weapon is picked now

    internal static void For(BlockControlsScreen screen)
    {
        if (!Panels.TryGetValue(screen, out var panel))
        {
            panel = Attach(screen);
            if (panel == null) return;
            Panels.Add(screen, panel);
        }
        panel.Hook();
        if (screen.GetVisualRoot() != null && !panel._timer.IsEnabled) panel._timer.Start();
    }

    /// <summary>Its place: the top of the block's settings list, as the Mecha Relay's panel (which may have put the rows
    /// in a StackPanel already).</summary>
    static SpawnerPanel Attach(BlockControlsScreen screen)
    {
        static bool Holds(ScrollViewer s) => s.Content is ItemsControl || s.Content is StackPanel sp && sp.Children.OfType<ItemsControl>().Any();
        var sv = (screen.Content as Grid)?.Children.OfType<ScrollViewer>().FirstOrDefault(Holds) ?? Below<ScrollViewer>(screen, Holds);
        if (sv == null)
        {
            if (!_toldNoPlace) { _toldNoPlace = true; ModLog.Write("npc spawner: the control panel's block settings weren't found: its menus can't be shown there"); }
            return null;
        }
        var panel = new SpawnerPanel(screen);
        if (sv.Content is StackPanel held) held.Children.Insert(0, panel);
        else
        {
            var rows = (ItemsControl)sv.Content;
            sv.Content = null;
            var stack = new StackPanel();
            stack.Children.Add(panel);
            stack.Children.Add(rows);
            sv.Content = stack;
        }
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

    SpawnerPanel(BlockControlsScreen screen)
    {
        _screen = screen;
        IsVisible = false;
        Background = Bg; BorderBrush = Edge; BorderThickness = new Thickness(1); CornerRadius = new CornerRadius(4);
        Padding = new Thickness(12, 10); Margin = new Thickness(0, 7.5, 14, 6);
        var col = new StackPanel();
        col.Children.Add(new TextBlock { Text = "NPC SPAWNER", FontSize = 17, FontWeight = FontWeight.Bold, Foreground = Head });
        col.Children.Add(Txt("Each time its timer fires, what is picked here stands up on top of it. The picks go in its name: more can be typed there (e.g. 2x Rifleman).", 13, Dim));
        _bpBtn = Menu(_bpText, () => Toggle("bp"));
        _npcBtn = Menu(_npcText, () => Toggle("npc"));
        _sideBtn = Menu(_sideText, () => { if (_view != null) Send(null, null, null, false, !_view.Ally); });
        col.Children.Add(Row("Blueprint", _bpBtn));
        col.Children.Add(Row("Game NPC", _npcBtn));
        col.Children.Add(Row("Side", _sideBtn));
        _listView = new ScrollViewer { Content = _list, MaxHeight = 320, Margin = new Thickness(0, 4, 0, 0), IsVisible = false };
        col.Children.Add(_listView);
        _now = Txt("", 13, Fg); _now.Margin = new Thickness(0, 8, 0, 0);
        col.Children.Add(_now);
        Child = col;
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) =>
        {
            try { Tick(); }
            catch (Exception e) { if (!_toldErr) { _toldErr = true; ModLog.Error("npc spawner: its panel", e); } }
        });
        screen.AttachedToVisualTree += (_, _) => { try { Hook(); _timer.Start(); } catch { } };
        screen.DetachedFromVisualTree += (_, _) =>
        {
            try { _timer.Stop(); if (_vm != null) _vm.PropertyChanged -= OnVm; } catch { }
            _vm = null; _has = false; _view = null; _open = null; _npcPicked = null;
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
        b.PointerPressed += (_, e) => { e.Handled = true; try { click(); } catch (Exception ex) { ModLog.Error("npc spawner: a menu", ex); } };
        return b;
    }

    static Border Choice(string text, string sub, bool on, Action click)
    {
        var cell = new StackPanel();
        cell.Children.Add(new TextBlock { Text = text, FontSize = 14, Foreground = Fg, TextTrimming = TextTrimming.CharacterEllipsis });
        if (!string.IsNullOrEmpty(sub)) cell.Children.Add(new TextBlock { Text = sub, FontSize = 12, Foreground = Dim, TextTrimming = TextTrimming.CharacterEllipsis });
        var b = new Border { Background = on ? BtnOn : Btn, CornerRadius = new CornerRadius(3), Padding = new Thickness(10, 3), Margin = new Thickness(110, 2, 0, 0), Child = cell };
        b.PointerPressed += (_, e) => { e.Handled = true; try { click(); } catch (Exception ex) { ModLog.Error("npc spawner: a choice", ex); } };
        return b;
    }

    static TextBlock Heading(string s) => new() { Text = s, FontSize = 13, FontWeight = FontWeight.Bold, Foreground = Head, Margin = new Thickness(110, 8, 0, 2) };
    static TextBlock Hint(string s) { var t = Txt(s, 12, Dim); t.Margin = new Thickness(110, 4, 0, 0); return t; }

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

    /// <summary>The one block picked in the list (a spawner or not: the server says).</summary>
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
        _has = true; _id = model.EntityId; _view = null; _open = null; _npcPicked = null;
        Show(null);
        var id = _id;
        RoboBrain.ServerQueue.Enqueue(s => NpcSpawner.Ask(s, id));
    }

    void Tick()
    {
        Pick();
        if (!_has) return;
        var v = SpawnerLink.View;
        if (v != null && v.Id == _id && !ReferenceEquals(v, _view)) { _view = v; Show(v); }
    }

    void Show(SpawnerView v)
    {
        bool on = v != null && v.Spawner;
        IsVisible = on;
        if (!on) { _listView.IsVisible = false; return; }
        if (!_toldShown) { _toldShown = true; ModLog.Write("npc spawner: its Blueprint and Game NPC menus are shown in its control panel"); }
        _bpText.Text = (v.Blueprint.Length > 0 ? (v.Ship ? "Ship: " : "") + v.Blueprint : "None") + "   ▾";
        _npcText.Text = (v.Npc.Length > 0 ? v.Npc + (v.Weapon.Length > 0 ? $" with {v.Weapon}" : "") : "None") + "   ▾";
        _sideText.Text = v.Ally ? "Ally (follows and fights for you)" : "Hostile";
        _bpBtn.Background = _open == "bp" ? BtnOn : Btn;
        _npcBtn.Background = _open == "npc" ? BtnOn : Btn;
        var what = new System.Collections.Generic.List<string>();
        if (v.Npc.Length > 0) what.Add((v.NpcCount > 1 ? $"{v.NpcCount}x " : "") + v.Npc + (v.Weapon.Length > 0 ? $" with a {v.Weapon}" : ""));
        if (v.Blueprint.Length > 0) what.Add((v.BlueprintCount > 1 ? $"{v.BlueprintCount}x " : "") + (v.Ship ? $"the ship '{v.Blueprint}'" : $"a '{v.Blueprint}'"));
        _now.Text = what.Count > 0 ? $"Spawns {(v.Ally ? "allied" : "hostile")}: {string.Join(", ", what)}" : "Spawns nothing it knows (its name names no NPC)";
        List();
    }

    void Toggle(string which)
    {
        _open = _open == which ? null : which;
        _npcPicked = null;
        if (_view != null) Show(_view);
    }

    /// <summary>The open menu's choices, under the menus.</summary>
    void List()
    {
        _list.Children.Clear();
        var v = _view;
        _listView.IsVisible = _open != null && v != null && v.Spawner;
        if (!_listView.IsVisible) return;
        if (_open == "bp")
        {
            _list.Children.Add(Choice("None", "no blueprint", v.Blueprint.Length == 0, () => Send(null, null, "", false, null)));
            if (v.Designs.Length > 0)
            {
                _list.Children.Add(Heading("Mechs and robots (grid NPCs)"));
                foreach (var d in v.Designs)
                    _list.Children.Add(Choice(d, "stands up as a grid NPC", !v.Ship && d.Equals(v.Blueprint, StringComparison.OrdinalIgnoreCase), () => Send(null, null, d, false, null)));
            }
            if (v.Ships.Length > 0)
            {
                _list.Children.Add(Heading("Your blueprints (flown as ships)"));
                foreach (var s in v.Ships)
                    _list.Children.Add(Choice(s, "flies past as a ship", v.Ship && s.Equals(v.Blueprint, StringComparison.OrdinalIgnoreCase), () => Send(null, null, s, true, null)));
            }
            if (v.Designs.Length == 0 && v.Ships.Length == 0) _list.Children.Add(Hint("No designs or blueprints yet: rig a mech in Robotics > Grid Rigging, or save a blueprint in the game."));
            return;
        }
        // the game's NPCs; one picked: its weapon (the second stage)
        if (_npcPicked == null)
        {
            _list.Children.Add(Choice("None", "no game NPC", v.Npc.Length == 0, () => Send("", "", null, false, null)));
            foreach (var n in v.Npcs)
                _list.Children.Add(Choice(n, "then pick its weapon", n.Equals(v.Npc, StringComparison.OrdinalIgnoreCase), () => { _npcPicked = n; List(); }));
            if (v.Npcs.Length == 0) _list.Children.Add(Hint("The game's NPCs aren't known yet."));
            return;
        }
        var npc = _npcPicked;
        bool same = npc.Equals(v.Npc, StringComparison.OrdinalIgnoreCase);
        _list.Children.Add(Choice("< Back", "the NPCs", false, () => { _npcPicked = null; List(); }));
        _list.Children.Add(Heading($"{npc}: its weapon"));
        _list.Children.Add(Choice("Its own weapon", "as the game gives it", same && v.Weapon.Length == 0, () => Send(npc, "", null, false, null)));
        foreach (var w in v.Weapons)
            _list.Children.Add(Choice(w, null, same && w.Equals(v.Weapon, StringComparison.OrdinalIgnoreCase), () => Send(npc, w, null, false, null)));
    }

    void Send(string npc, string weapon, string blueprint, bool ship, bool? ally)
    {
        var id = _id;
        _open = null; _npcPicked = null;
        _listView.IsVisible = false;
        _bpBtn.Background = Btn; _npcBtn.Background = Btn;
        RoboBrain.ServerQueue.Enqueue(s => NpcSpawner.Set(s, id, npc, weapon, blueprint, ship, ally));
    }
}
