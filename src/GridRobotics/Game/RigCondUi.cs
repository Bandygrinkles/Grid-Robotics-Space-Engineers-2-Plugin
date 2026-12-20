using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>A Robotics tab that shows the condition editor's dropdowns in its own overlay (as its menus).</summary>
interface ICondHost
{
    void CondPopup(Control anchor, Border menu, double width, double height);
    void CondClose();
}

/// <summary>
/// The condition editor of Grid Programming and Custom States. Laid out as the game's Event Controller: its Parameter
/// dropdown (the game's parameters, in its order, with a Search box), When True / When False, Comparison Mode and
/// Compared value, the blocks it reads (Selected Blocks, Add Block from the mech's own) and And/Or over several. Built
/// of the tabs' own plain controls; it changes nothing itself (set: the tab sends the condition to the simulation).
/// </summary>
static class CondUi
{
    static IBrush B(byte a, byte r, byte g, byte b) => new SolidColorBrush(Color.FromArgb(a, r, g, b));
    // (the game's dropdown: dark teal, a lighter edge, the picked row orange, the row under the mouse grey-blue)
    static readonly IBrush Fg = B(0xFF, 222, 228, 235), Dim = B(0xFF, 140, 150, 162), Warn = B(0xFF, 255, 150, 90), Good = B(0xFF, 90, 200, 120),
        BtnBg = B(0xFF, 44, 56, 70), DdHead = B(0xFF, 13, 47, 59), DdBg = B(0xFF, 16, 55, 68), DdEdge = B(0xFF, 52, 104, 120),
        DdSel = B(0xFF, 232, 146, 30), DdHover = B(0xFF, 76, 95, 108), DdSearch = B(0xFF, 9, 34, 44), Clear = B(0, 0, 0, 0);

    static readonly string[] ModeNames = { "Equal To", "Not Equal To", "Greater Than", "Greater Than or Equal", "Less Than", "Less Than or Equal" };
    static readonly int[] NumberModes = { 2, 3, 4, 5, 0, 1 }, BoolModes = { 0, 1 };   // (the game's order for each kind)

    // ================= the game's dropdown =================
    /// <summary>A dropdown's head: its value centred, the game's small triangle on the right.</summary>
    internal static Border DropButton(string text, double width, Action click)
    {
        var label = new TextBlock { Text = text, Foreground = Fg, FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 14, 0) };
        var arrow = new Polygon { Points = new List<Point> { new(0, 0), new(10, 0), new(5, 6) }, Fill = Fg, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        var g = new Grid(); g.Children.Add(label); g.Children.Add(arrow);
        var b = new Border { Background = DdHead, BorderBrush = DdEdge, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(2), Padding = new Thickness(8, 4), Margin = new Thickness(2), Width = width, Child = g };
        b.PointerPressed += (_, e) => { e.Handled = true; try { click(); } catch (Exception ex) { ModLog.Error("conditions: a dropdown", ex); } };
        return b;
    }

    internal sealed class Item { public string Text = "", Sub; public bool Selected; public Action Pick; }

    /// <summary>The dropdown's list under its head: rows as the game's (the picked one orange), the mouse wheel scrolls
    /// it; with search, letters typed while it is open filter it (its Search box shows them; Backspace, Esc closes).</summary>
    internal static void Open(ICondHost host, Control anchor, List<Item> items, bool search, double width, string empty = null)
    {
        const int Visible = 9;
        string filter = ""; int top = 0;
        var root = new StackPanel { Width = width };
        TextBlock searchText = null;
        if (search)
        {
            searchText = new TextBlock { Text = "Search", Foreground = Dim, FontSize = 14, VerticalAlignment = VerticalAlignment.Center };
            root.Children.Add(new Border { Background = DdSearch, BorderBrush = DdEdge, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(2), Padding = new Thickness(10, 6), Margin = new Thickness(4, 4, 4, 4), Child = searchText });
        }
        var rows = new StackPanel();
        var thumb = new Border { Background = DdEdge, Width = 5, CornerRadius = new CornerRadius(2), VerticalAlignment = VerticalAlignment.Top };
        var track = new Panel { Width = 7, Margin = new Thickness(2, 0, 2, 0) }; track.Children.Add(thumb);
        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(rows, 0); Grid.SetColumn(track, 1); body.Children.Add(rows); body.Children.Add(track);
        root.Children.Add(body);
        var menu = new Border { Background = DdBg, BorderBrush = DdEdge, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(2), Padding = new Thickness(0, 0, 0, 4), Child = root };

        int sel = items.FindIndex(i => i.Selected);
        if (sel > 0) top = sel - 2;
        void Render()
        {
            var shown = filter.Length == 0 ? items : items.Where(i => i.Text.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();
            top = Math.Clamp(top, 0, Math.Max(0, shown.Count - Visible));
            rows.Children.Clear();
            foreach (var each in shown.Skip(top).Take(Visible))
            {
                var it = each;
                var cell = new StackPanel();
                cell.Children.Add(new TextBlock { Text = it.Text, Foreground = Fg, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis });
                if (!string.IsNullOrEmpty(it.Sub)) cell.Children.Add(new TextBlock { Text = it.Sub, Foreground = it.Selected ? Fg : Dim, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis });
                var row = new Border { Background = it.Selected ? DdSel : Clear, Padding = new Thickness(14, 6), Child = cell };
                row.PointerEntered += (_, _) => { if (!it.Selected) row.Background = DdHover; };
                row.PointerExited += (_, _) => { row.Background = it.Selected ? DdSel : Clear; };
                row.PointerPressed += (_, e) =>
                {
                    e.Handled = true;
                    host.CondClose();
                    try { it.Pick?.Invoke(); } catch (Exception ex) { ModLog.Error($"conditions: '{it.Text}'", ex); }
                };
                rows.Children.Add(row);
            }
            if (shown.Count == 0) rows.Children.Add(new TextBlock { Text = filter.Length > 0 ? $"Nothing matches '{filter}'" : empty ?? "Nothing to pick", Foreground = Dim, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(14, 8) });
            // (the scroll bar: its thumb's share and place of the list)
            double h = Math.Max(1, Math.Min(Visible, shown.Count)) * 33;
            track.Height = h;
            thumb.IsVisible = shown.Count > Visible;
            if (shown.Count > Visible) { thumb.Height = Math.Max(16, h * Visible / shown.Count); thumb.Margin = new Thickness(0, (h - thumb.Height) * top / Math.Max(1, shown.Count - Visible), 0, 0); }
            if (searchText != null) { searchText.Text = filter.Length > 0 ? filter + "_" : "Search"; searchText.Foreground = filter.Length > 0 ? Fg : Dim; }
        }
        Render();
        menu.PointerWheelChanged += (_, e) => { e.Handled = true; top -= Math.Sign(e.Delta.Y) * 2; Render(); };
        double hgt = (search ? 44 : 0) + Math.Max(1, Math.Min(Visible, items.Count)) * 33 + 10;
        host.CondPopup(anchor, menu, width, hgt);

        if (!search) return;
        // the keys typed while it is open (no text box of the game's theme here: read as the tabs read names)
        var was = new bool[256];
        for (int vk = 8; vk < 255; vk++) was[vk] = GridNpc.RigKeyDown(vk);
        Avalonia.Threading.DispatcherTimer timer = null;
        timer = new Avalonia.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(30), Avalonia.Threading.DispatcherPriority.Background, (_, _) =>
        {
            try
            {
                if (menu.Parent == null || !menu.IsEffectivelyVisible) { timer.Stop(); return; }
                bool Pressed(int vk) { bool down = GridNpc.RigKeyDown(vk), w = was[vk]; was[vk] = down; return down && !w; }
                bool changed = false;
                for (int vk = 0x41; vk <= 0x5A; vk++) if (Pressed(vk) && filter.Length < 24) { filter += (char)(vk + 32); changed = true; }
                for (int d = 0; d <= 9; d++) if ((Pressed(0x30 + d) | Pressed(0x60 + d)) && filter.Length < 24) { filter += (char)('0' + d); changed = true; }
                if (Pressed(0x20) && filter.Length is > 0 and < 24) { filter += ' '; changed = true; }
                if ((Pressed(0xBF) | Pressed(0x6F)) && filter.Length < 24) { filter += '/'; changed = true; }
                if (Pressed(0x08) && filter.Length > 0) { filter = filter[..^1]; changed = true; }
                if (Pressed(0x1B)) { timer.Stop(); host.CondClose(); return; }
                if (changed) { top = 0; Render(); }
            }
            catch (Exception e) { timer.Stop(); ModLog.Error("conditions: the search typed", e); }
        });
        timer.Start();
    }

    // ================= the editor =================
    /// <summary>
    /// A condition's editor: cond (null: none), the mech's blocks by name (for Add Block), its state now (1 holds, 0
    /// not, -1 nothing to read, -2 unknown parameter, -3 not read: no mech), set: the condition changed (null: none).
    /// </summary>
    internal static Control Editor(ICondHost host, GridCondition cond, CondBlock[] blocks, int state, Action<GridCondition> set, string noneSaid, double wrap = 520)
    {
        var box = new StackPanel();
        var cat = GridNpc.CondCatalogue;
        bool on = cond != null && cond.IsSet();
        var p = on ? GridNpc.CondParamOf(cond.Param) : null;
        int pi = p != null && cat != null ? Array.IndexOf(cat, p) : -1;
        blocks ??= Array.Empty<CondBlock>();

        // Its first list is None, the grid itself (what an Event Controller reads off its own grid) and each block on it
        // that a parameter reads; a block picked, the same dropdown lists the parameters that read that block, then the one
        // picked is set on that block.
        Border head = null;
        void Blocks()
        {
            if (cat == null) return;
            var items = new List<Item> { new() { Text = "None", Sub = "no condition", Selected = !on, Pick = () => set(null) } };
            if (cat.Any(c => c.Grid))
                items.Add(new Item { Text = "The grid itself", Sub = "its speed, mass, gravity and more, read off its main grid", Selected = on && p != null && p.Grid, Pick = () => Params(null) });
            foreach (var each in blocks)
            {
                var cb = each;
                if (!cat.Where((c, i) => !c.Grid && (cb.Mask & (1UL << i)) != 0).Any()) continue;
                bool picked = on && p != null && !p.Grid && cond.Blocks.Any(n => n.Equals(cb.Name, StringComparison.OrdinalIgnoreCase));
                items.Add(new Item { Text = cb.Name, Sub = cb.Count > 1 ? $"{cb.Count} blocks of this name: all are read" : "pick it, then what it is tested for", Selected = picked, Pick = () => Params(cb) });
            }
            Open(host, head, items, true, 300, blocks.Length == 0 ? "No blocks to list: pick a mech or robot (or have one in the world) to list its blocks here." : null);
        }
        void Params(CondBlock cb)
        {
            var items = new List<Item> { new() { Text = "< Back", Sub = "to the blocks", Pick = Blocks } };
            for (int i = 0; i < cat.Length; i++)
            {
                var cp = cat[i]; int at = i;
                if (cb == null ? !cp.Grid : cp.Grid || (cb.Mask & (1UL << i)) == 0) continue;
                items.Add(new Item { Text = cp.Label, Sub = cb?.Name, Selected = on && cond.Param == cp.Type && (cb == null || cond.Blocks.Any(n => n.Equals(cb.Name, StringComparison.OrdinalIgnoreCase))),
                                     Pick = () => set(cb == null ? NewFor(cp, cond, blocks, at) : ForBlock(cp, cond, cb)) });
            }
            Open(host, head, items, true, 300);
        }
        head = DropButton(!on ? "None" : p == null ? "(not a parameter of this game)" : p.Grid || cond.Blocks.Count == 0 ? p.Label : $"{cond.Blocks[0]}: {p.Label}", 300, Blocks);
        box.Children.Add(Line(Label("Parameter"), head, Said(cat == null ? "The game's parameters are read once a world is loaded."
            : !on ? noneSaid : p == null ? "The game has no such parameter now: it never holds. Pick another, or None." : StateSaid(state), wrap, !on || p != null ? (on ? StateBrush(state) : Dim) : Warn)));
        if (p == null) return box;

        // When True / When False (the game's dropdown beside its action slots)
        Border when = null;
        when = DropButton(cond.WhenFalse ? "When False" : "When True", 140, () => Open(host, when, new List<Item>
        {
            new() { Text = "When True", Sub = "while the test below is true", Selected = !cond.WhenFalse, Pick = () => set(With(cond, c => c.WhenFalse = false)) },
            new() { Text = "When False", Sub = "while the test below is false", Selected = cond.WhenFalse, Pick = () => set(With(cond, c => c.WhenFalse = true)) },
        }, false, 220));
        box.Children.Add(Line(Label(""), when, Said(cond.WhenFalse ? "It runs while the test below is false." : "It runs while the test below is true.", wrap, Dim)));

        // Comparison Mode (the game's carousel) and Compared value
        var modes = p.Kind == 1 ? BoolModes : NumberModes;
        int mi = Math.Max(0, Array.IndexOf(modes, cond.Mode));
        box.Children.Add(Line(Label("Comparison Mode"), Value(ModeNames[Math.Clamp(cond.Mode, 0, 5)], 190),
            SmallBtn("<", () => set(With(cond, c => c.Mode = modes[(mi + modes.Length - 1) % modes.Length]))),
            SmallBtn(">", () => set(With(cond, c => c.Mode = modes[(mi + 1) % modes.Length]))), new Border()));
        if (p.Kind == 1)
            box.Children.Add(Line(Label("Compared value"), Value(cond.Value >= 0.5f ? "True" : "False", 190),
                SmallBtn("<", () => set(With(cond, c => c.Value = c.Value >= 0.5f ? 0f : 1f))), SmallBtn(">", () => set(With(cond, c => c.Value = c.Value >= 0.5f ? 0f : 1f))), new Border()));
        else
        {
            var steps = StepsOf(p);
            box.Children.Add(Line(Label("Compared value"), Value(GridNpc.CondValueSaid(p, cond.Value), 190),
                SmallBtn("-", () => set(With(cond, c => c.Value = StepOf(steps, c.Value, -1)))), SmallBtn("+", () => set(With(cond, c => c.Value = StepOf(steps, c.Value, 1)))),
                Said(p.Event ? "it counts for a second after it happens" : "", wrap, Dim)));
        }

        // the blocks it reads
        if (p.Grid)
        {
            box.Children.Add(Line(Label(""), Said("Read off the grid itself (its main grid), as an Event Controller reads its own grid.", wrap, Dim)));
            return box;
        }
        box.Children.Add(Line(Label("Selected Blocks"), Said(cond.Blocks.Count == 0 ? "None yet: Add Block picks one of its blocks this parameter reads (by name: all of that name are read)." : "", wrap, cond.Blocks.Count == 0 ? Warn : Dim)));
        foreach (var each in cond.Blocks)
        {
            string name = each;
            var have = blocks.FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            string said = have == null ? (blocks.Length == 0 ? "" : "none of that name on it now") : have.Count > 1 ? $"{have.Count} of that name: all are read" : "";
            box.Children.Add(Line(Label(""), Value(name, 300), Btn("Remove Block", () => set(With(cond, c => c.Blocks.RemoveAll(n => n.Equals(name, StringComparison.OrdinalIgnoreCase))))),
                Said(said, wrap, have == null ? Warn : Dim)));
        }
        Border add = null;
        add = DropButton("Add Block", 300, () =>
        {
            var items = new List<Item>();
            foreach (var each in blocks)
            {
                var cb = each;
                if (pi < 0 || (cb.Mask & (1UL << pi)) == 0 || cond.Blocks.Any(n => n.Equals(cb.Name, StringComparison.OrdinalIgnoreCase))) continue;
                items.Add(new Item { Text = cb.Name, Sub = cb.Count > 1 ? $"{cb.Count} blocks of this name: all are read" : null, Pick = () => set(With(cond, c => c.Blocks.Add(cb.Name))) });
            }
            Open(host, add, items, true, 300, blocks.Length == 0 ? "No mech picked to list blocks from: pick a mech, or one in the world shows its blocks here." : "None of its blocks (left) is one this parameter reads.");
        });
        box.Children.Add(Line(Label(""), add, Said("Available Blocks: the blocks on its grids this parameter reads.", wrap, Dim)));
        if (cond.Blocks.Count > 1)
            box.Children.Add(Line(Label("Condition Mode"), Value(cond.Or ? "Or" : "And", 190),
                SmallBtn("<", () => set(With(cond, c => c.Or = !c.Or))), SmallBtn(">", () => set(With(cond, c => c.Or = !c.Or))),
                Said(cond.Or ? "any of the blocks" : "all of the blocks", wrap, Dim)));
        return box;
    }

    /// <summary>A condition for a parameter newly picked: the game's own starting test (yes/no: Equal To True;
    /// numbers: Greater Than 0), the blocks kept that it reads too, When True or False kept.</summary>
    static GridCondition NewFor(CondParam cp, GridCondition old, CondBlock[] blocks, int index)
    {
        var c = new GridCondition { Param = cp.Type, Mode = cp.Kind == 1 ? 0 : 2, Value = cp.Kind == 1 ? 1f : 0f, WhenFalse = old?.WhenFalse ?? false, Or = old?.Or ?? false };
        if (old != null && old.Param == cp.Type) return old.Clone();
        if (old != null && !cp.Grid && index >= 0)
            foreach (var n in old.Blocks)
                if (blocks.Any(b => b.Name.Equals(n, StringComparison.OrdinalIgnoreCase) && (b.Mask & (1UL << index)) != 0)) c.Blocks.Add(n);
        return c;
    }

    /// <summary>A condition for a parameter picked on a block (the Parameter dropdown's second list): that block read
    /// (with the others it read, if the parameter is the one it had), When True or False and And/Or kept.</summary>
    static GridCondition ForBlock(CondParam cp, GridCondition old, CondBlock cb)
    {
        GridCondition c;
        if (old != null && old.Param == cp.Type) c = old.Clone();
        else c = new GridCondition { Param = cp.Type, Mode = cp.Kind == 1 ? 0 : 2, Value = cp.Kind == 1 ? 1f : 0f, WhenFalse = old?.WhenFalse ?? false, Or = old?.Or ?? false };
        if (!c.Blocks.Any(n => n.Equals(cb.Name, StringComparison.OrdinalIgnoreCase))) c.Blocks.Add(cb.Name);
        return c;
    }

    static GridCondition With(GridCondition c, Action<GridCondition> change) { var x = c.Clone(); change(x); return x; }

    static string StateSaid(int state) => state switch
    {
        1 => "It holds now.", 0 => "It doesn't hold now.", -1 => "Nothing to read: none of its blocks of those names is one this parameter reads.",
        -2 => "The game has no such parameter now.", _ => "",
    };

    static IBrush StateBrush(int state) => state == 1 ? Good : state == 0 ? Dim : state == -3 ? Dim : Warn;

    /// <summary>The steps a compared value goes by (in the game's units; % ones 0..1).</summary>
    static float[] StepsOf(CondParam p)
    {
        if (GridNpc.CondPercent(p)) return Enumerable.Range(0, 21).Select(i => i * 0.05f).ToArray();
        if (p.Kind == 2) return Enumerable.Range(-10, 61).Select(i => (float)i).ToArray();
        return p.Short switch
        {
            "HingeAngleParameter" => Enumerable.Range(-36, 109).Select(i => i * 5f).ToArray(),
            "PistonDistanceParameter" => new[] { 0, 0.1f, 0.25f, 0.5f, 0.75f, 1, 1.25f, 1.5f, 2, 2.5f, 3, 4, 5, 6, 7, 8, 10, 12, 15, 20 },
            "LinearSpeedParameter" => new[] { 0, 0.5f, 1, 2, 3, 4, 5, 7.5f, 10, 15, 20, 30, 40, 50, 75, 100, 150, 200, 300 },
            "AngularSpeedParameter" => new[] { 0, 0.05f, 0.1f, 0.2f, 0.3f, 0.5f, 0.75f, 1, 1.5f, 2, 3, 5 },
            "GravityParameter" => new[] { 0, 0.05f, 0.1f, 0.2f, 0.3f, 0.5f, 0.75f, 1, 1.25f, 1.5f, 2, 3 },
            "AtmosphereParameter" => Enumerable.Range(0, 21).Select(i => i * 0.05f).ToArray(),
            "MassParameter" => new[] { 0, 100, 250, 500, 1000, 2500, 5000, 10000, 25000, 50000, 100000, 250000, 500000, 1000000f },
            "VelocityParameterForward" or "VelocityParameterRight" or "VelocityParameterUp" => new[] { -100, -50, -20, -10, -5, -2, -1, -0.5f, 0, 0.5f, 1, 2, 5, 10, 20, 50, 100 },
            _ => Enumerable.Range(-10, 21).Select(i => i * 0.1f).ToArray(),   // (the stick's axes: -1..1)
        };
    }

    static float StepOf(float[] steps, float now, int dir)
    {
        int at = 0; float best = float.MaxValue;
        for (int i = 0; i < steps.Length; i++) { float d = MathF.Abs(steps[i] - now); if (d < best) { best = d; at = i; } }
        return steps[Math.Clamp(at + dir, 0, steps.Length - 1)];
    }

    // ---- small builders (the tabs' own way) ----
    static TextBlock Label(string s) => new() { Text = s, Foreground = Fg, FontSize = 13, Width = 130, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 2, 6, 2) };

    static TextBlock Said(string s, double wrap, IBrush fg) => new() { Text = s, Foreground = fg, FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxWidth = wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 2, 6, 2) };

    static Border Value(string text, double width) => new()
    {
        Background = DdHead, BorderBrush = DdEdge, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(2), Padding = new Thickness(8, 4), Margin = new Thickness(2), Width = width,
        Child = new TextBlock { Text = text, Foreground = Fg, FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis },
    };

    static Border Btn(string text, Action click, double width = double.NaN)
    {
        var b = new Border
        {
            Background = BtnBg, CornerRadius = new CornerRadius(3), Padding = new Thickness(8, 4), Margin = new Thickness(2), Width = width,
            Child = new TextBlock { Text = text, Foreground = Fg, FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        b.PointerPressed += (_, e) => { e.Handled = true; try { click(); } catch (Exception ex) { ModLog.Error($"conditions: '{text}'", ex); } };
        return b;
    }

    static Border SmallBtn(string text, Action click) => Btn(text, click, 31);

    /// <summary>A row whose last item takes what is left of the width (its words wrap there).</summary>
    static Grid Line(params Control[] items)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions(string.Join(",", Enumerable.Repeat("Auto", Math.Max(0, items.Length - 1)).Append("*"))) };
        for (int i = 0; i < items.Length; i++) { Grid.SetColumn(items[i], i); g.Children.Add(items[i]); }
        return g;
    }

    /// <summary>A tab's popup placed under its anchor in the tab's overlay, kept inside the tab.</summary>
    internal static void Place(Control anchor, Border menu, Canvas overlay, Size tab, double width, double height)
    {
        Point at;
        try { at = anchor.TranslatePoint(new Point(0, anchor.Bounds.Height + 2), overlay) ?? new Point(60, 60); } catch { at = new Point(60, 60); }
        Canvas.SetLeft(menu, Math.Clamp(at.X, 4, Math.Max(4, tab.Width - width - 8)));
        Canvas.SetTop(menu, Math.Clamp(at.Y, 4, Math.Max(4, tab.Height - height - 4)));
        overlay.Children.Add(menu);
    }
}
