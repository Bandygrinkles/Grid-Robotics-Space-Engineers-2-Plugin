using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using HarmonyLib;
using Keen.Game2.Client.UI.TerminalScreen.ControlPanel;
using Keen.Game2.Client.UI.TerminalScreen.ControlPanel.Views;
using Keen.Game2.Simulation.StreamedUI.Terminal.ControlPanel;
using Keen.VRage.Multiplayer.SecureIds;
using Keen.VRage.UI.Shared.ObjectInspector.PropertyElements;
using Keen.VRage.UI.Shared.ObjectInspector.PropertyElements.Interfaces;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>A control panel's block settings got their view model: the Energy Shield's rows go over them (ShieldPanel).
/// (BlockControlsScreen.OnDataContextChanged: Avalonia calls this override; see RigRelayUi.cs.)</summary>
[Feature(Features.EnergyShield)]
[HarmonyPatch(typeof(BlockControlsScreen), "OnDataContextChanged")]
static class ShieldPanelPatch
{
    static bool _told;

    static void Postfix(BlockControlsScreen __instance)
    {
        try { ShieldPanel.For(__instance); }
        catch (Exception e) { if (!_told) { _told = true; ModLog.Error("energy shield: its rows in the control panel", e); } }
    }
}

/// <summary>
/// The Energy Shield's control panel: with shields picked, the generator's gravity strength slider reads "Shield Strength"
/// (its element's Label); with one picked, two rows under Turned On: a bar of its hit points and a bar of its charge with
/// the time left to full. The server keeps them; this asks it about the block picked (EnergyShield.Ask) through
/// RoboBrain.ServerQueue, 4 times a second.
/// </summary>
sealed class ShieldPanel : StackPanel
{
    static readonly IBrush Track = B(0xFF, 22, 32, 44), Edge = B(0xFF, 70, 86, 104), HpFill = B(0xFF, 30, 150, 210),
        ChargeFill = B(0xFF, 210, 150, 40), DownFill = B(0xFF, 170, 60, 50), Dim = B(0xFF, 150, 160, 172);
    static IBrush B(byte a, byte r, byte g, byte b) => new SolidColorBrush(Color.FromArgb(a, r, g, b));
    static readonly ConditionalWeakTable<BlockControlsScreen, ShieldPanel> Panels = new();
    const string Label = "Shield Strength";
    static bool _toldNoPlace, _toldErr, _toldShown, _toldRenamed, _toldRows;

    readonly BlockControlsScreen _screen;
    readonly ItemsControl _rows;
    readonly TextBlock _hpLabel, _chargeLabel, _note;
    readonly Bar _hp, _charge;
    readonly DispatcherTimer _timer;
    ControlPanelViewModel _vm;
    EntityId _id; bool _has, _composite, _styled;
    long _askedAt, _pickedAt;
    EnergyShield.View _view;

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

    /// <summary>Its place: right over the inspector's rows (under Turned On), inside the settings' ScrollViewer, as the Mecha
    /// Relay's panel is (either may have put the rows in a StackPanel first).</summary>
    static ShieldPanel Attach(BlockControlsScreen screen)
    {
        static bool Holds(ScrollViewer s) => s.Content is ItemsControl || s.Content is StackPanel sp && sp.Children.OfType<ItemsControl>().Any();
        var sv = (screen.Content as Grid)?.Children.OfType<ScrollViewer>().FirstOrDefault(Holds);
        ItemsControl rows = sv?.Content as ItemsControl ?? (sv?.Content as StackPanel)?.Children.OfType<ItemsControl>().FirstOrDefault();
        if (rows == null)
        {
            if (!_toldNoPlace) { _toldNoPlace = true; ModLog.Write("energy shield: the control panel's block settings weren't found: its hit point rows can't be shown there"); }
            return null;
        }
        var panel = new ShieldPanel(screen, rows);
        if (sv.Content is StackPanel stack) stack.Children.Insert(stack.Children.IndexOf(rows), panel);
        else
        {
            sv.Content = null;   // (the rows let go first: a control has one parent)
            var wrap = new StackPanel();
            wrap.Children.Add(panel);
            wrap.Children.Add(rows);
            sv.Content = wrap;
        }
        return panel;
    }

    ShieldPanel(BlockControlsScreen screen, ItemsControl rows)
    {
        _screen = screen; _rows = rows;
        IsVisible = false;
        Margin = new Thickness(0, 4, 10, 4);   // (the rows' own right padding)
        _hp = new Bar(); _charge = new Bar();
        Children.Add(Row(_hpLabel = Txt("Shield Hit Points"), _hp));
        Children.Add(Row(_chargeLabel = Txt("Recharge"), _charge));
        _note = Txt(""); _note.Foreground = Dim; _note.FontSize = 13; _note.TextWrapping = TextWrapping.Wrap; _note.IsVisible = false;
        _note.Margin = new Thickness(0, 2, 0, 4);
        Children.Add(_note);
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) =>
        {
            try { Tick(); }
            catch (Exception e) { if (!_toldErr) { _toldErr = true; ModLog.Error("energy shield: its control panel rows", e); } }
        });
        screen.AttachedToVisualTree += (_, _) => { try { Hook(); _timer.Start(); } catch { } };
        screen.DetachedFromVisualTree += (_, _) =>
        {
            try { _timer.Stop(); if (_vm != null) _vm.PropertyChanged -= OnVm; } catch { }
            _vm = null; _has = false; _view = null;
        };
    }

    static TextBlock Txt(string s) => new() { Text = s, FontSize = 15, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };

    /// <summary>A row as the game's: its label on the left, its bar where the sliders are.</summary>
    static Grid Row(TextBlock label, Control bar)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("45*,55*"), Margin = new Thickness(0, 6, 0, 6) };
        Grid.SetColumn(label, 0); Grid.SetColumn(bar, 1);
        g.Children.Add(label); g.Children.Add(bar);
        return g;
    }

    /// <summary>An outlined bar with its text over it.</summary>
    sealed class Bar : Border
    {
        readonly ColumnDefinition _full = new(new GridLength(0.0001, GridUnitType.Star)), _rest = new(new GridLength(1, GridUnitType.Star));
        readonly Border _fill = new();
        readonly TextBlock _text = new() { FontSize = 15, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

        public Bar()
        {
            Height = 34; Background = Track; BorderBrush = Edge; BorderThickness = new Thickness(1); CornerRadius = new CornerRadius(2);
            var g = new Grid();
            g.ColumnDefinitions.Add(_full); g.ColumnDefinitions.Add(_rest);
            Grid.SetColumn(_fill, 0);
            Grid.SetColumnSpan(_text, 2);
            g.Children.Add(_fill); g.Children.Add(_text);
            Child = g;
        }

        public void Set(float frac, string text, IBrush fill)
        {
            frac = Math.Clamp(float.IsFinite(frac) ? frac : 0f, 0f, 1f);
            _full.Width = new GridLength(Math.Max(0.0001, frac), GridUnitType.Star);
            _rest.Width = new GridLength(Math.Max(0.0001, 1 - frac), GridUnitType.Star);
            _fill.Background = fill;
            if (_text.Text != text) _text.Text = text;
        }

        public void Style(TextBlock like)
        {
            _text.FontSize = like.FontSize; _text.FontFamily = like.FontFamily; _text.Foreground = like.Foreground;
        }
    }

    void Hook()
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
        // (the inspector's rows are made just after DetailsInfo changes: looked at once they are)
        if (e.PropertyName is "DetailsInfo" or "BlockTerminalSelection" or "HasMultipleBlocksSelected")
            Dispatcher.UIThread.Post(() => { try { Pick(); Rename(); } catch { } }, DispatcherPriority.Background);
    }

    /// <summary>The blocks picked in the list: one shield (its rows shown), or all shields (the slider renamed only).</summary>
    void Pick()
    {
        var picked = new List<ControlPanelEntityModel>();
        try
        {
            var sel = _vm?.BlockTerminalSelection;
            if (sel != null) foreach (var item in sel) if (item is ControlPanelEntityViewModel e && e.Model != null) picked.Add(e.Model);
        }
        catch { }
        _composite = picked.Count > 0 && picked.All(m => EnergyShield.IsShieldComposite(m.Composite));
        if (picked.Count != 1) { if (_has) { _has = false; _view = null; } Show(); return; }
        var model = picked[0];
        if (_has && _id == model.EntityId) return;
        _has = true; _id = model.EntityId; _view = null; _pickedAt = Environment.TickCount64;
        Ask();
        Show();
    }

    void Ask()
    {
        if (World.Server == null) return;   // (a client of another server: nothing here keeps its hit points)
        var id = _id;
        _askedAt = Environment.TickCount64;
        RoboBrain.ServerQueue.Enqueue(s => EnergyShield.Ask(s, id));
    }

    void Tick()
    {
        Pick();
        if (_has)
        {
            var v = EnergyShield.LastView;
            if (v != null && v.Id == _id) _view = v;
            if ((_composite || _view?.Shield == true) && Environment.TickCount64 - _askedAt > 250) Ask();
        }
        Rename();
        Show();
    }

    bool IsShield => _composite || (_has && _view?.Shield == true);

    /// <summary>The generator's gravity strength slider, on shields: "Shield Strength". (Its element's Label: the inspector
    /// makes new elements for each pick, so another block's slider keeps its own name.)</summary>
    void Rename()
    {
        if (!IsShield) return;
        var els = _vm?.Inspector?.PropertyElements;
        if (els == null) return;
        int n = 0;
        foreach (var pe in els) n += Rename(pe);
        if (n > 0 && !_toldRenamed)
        {
            _toldRenamed = true;
            ModLog.Write("energy shield: its control panel's gravity strength slider reads \"Shield Strength\"; rows: " +
                         string.Join(", ", els.Select(e => $"{e.GetType().Name.Split('`')[0]} {(e as IValuePropertyElement)?.Member.Name} '{e.Label}'")));
        }
    }

    static int Rename(PropertyElement pe)
    {
        if (pe is not IValuePropertyElement v || v.Member.Name != "GravityStrength") return 0;
        int n = 0;
        if (pe.Label != Label) { pe.Label = Label; n++; }
        if (pe.GetType().GetProperty("ValuePropertyElement")?.GetValue(pe) is PropertyElement inner && inner.Label != Label) { inner.Label = Label; n++; }
        return n;
    }

    void Show()
    {
        bool shield = _has && IsShield;
        IsVisible = shield;
        if (!shield) return;
        if (!_styled) Style();
        if (!_toldShown) { _toldShown = true; ModLog.Write("energy shield: its hit point and recharge rows are shown in its control panel"); }
        var v = _view;
        if (World.Server == null)
        {
            _hp.Set(0f, "Kept by the server", Track); _charge.Set(0f, "Kept by the server", Track);
            Note("Hit points and recharge are kept by the server, which doesn't send them to clients.");
            return;
        }
        if (v == null || !v.Shield)
        {
            if (Environment.TickCount64 - _pickedAt > 2000) { _hp.Set(0f, "No answer", Track); _charge.Set(0f, "No answer", Track); }
            return;
        }
        float frac = v.Max > 0f ? v.Hp / v.Max : 0f;
        string hp = $"{v.Hp:N0} / {v.Max:N0}";
        if (!v.On)
        {
            _hp.Set(0f, "Off: " + hp, DownFill);
            _charge.Set(0f, $"Off: {Time(v.FullTime)} to full once on", ChargeFill);
            Note($"Strength {v.Strength:0.0}: switched on (and powered) it charges from empty, its bubble up when full.");
        }
        else if (!v.Up)
        {
            _hp.Set(frac, "Down: " + hp, DownFill);
            _charge.Set(frac, $"{Time(v.ToFull)} to full", ChargeFill);
            Note($"Strength {v.Strength:0.0}: down, charging on {Power(v.Draw)}. Its bubble is up again when full.");
        }
        else
        {
            _hp.Set(frac, hp, HpFill);
            _charge.Set(frac, v.ToFull > 0.5f ? $"{Time(v.ToFull)} to full" : "Full", ChargeFill);
            Note($"Strength {v.Strength:0.0}: up, drawing {Power(v.Draw)}. Empty to full takes {Time(v.FullTime)}.");
        }
    }

    void Note(string s) { _note.Text = s; _note.IsVisible = true; }

    static string Time(float s)
    {
        if (!float.IsFinite(s) || s < 0f) s = 0f;
        int t = (int)MathF.Ceiling(s);
        return $"{t / 60}:{t % 60:00}";
    }

    static string Power(float kw) => kw >= 1000f ? $"{kw / 1000f:0.0#} MW" : $"{kw:0} kW";

    /// <summary>Its text as the rows' own labels (their size, font and colour), once they are drawn.</summary>
    void Style()
    {
        var like = _rows.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => !string.IsNullOrWhiteSpace(t.Text) && t.IsVisible);
        if (like == null) return;
        _styled = true;
        foreach (var t in new[] { _hpLabel, _chargeLabel }) { t.FontSize = like.FontSize; t.FontFamily = like.FontFamily; t.Foreground = like.Foreground; }
        _hp.Style(like); _charge.Style(like);
        if (!_toldRows) { _toldRows = true; ModLog.Write($"energy shield: its rows take the control panel's label style ({like.FontSize:0} pt, from '{like.Text}')"); }
    }
}
