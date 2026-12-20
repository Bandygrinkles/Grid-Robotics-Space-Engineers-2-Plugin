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
/// Grid Programming's block list: laid out as the game's Control Panel list, a Search Blocks box, a Name heading and each
/// of the picked mech's grids with its block groups and named blocks under it (a grid's row folds it). Right click a block
/// or a group for its menu (Rename), or click one, then Rename at the bottom; the name is typed as the tab's other names
/// are (Enter keeps it). Shows what the snapshots bring (GridNpc.PanelOf); renaming goes to the simulation.
/// </summary>
sealed partial class ProgTab
{
    readonly IBrush _blkSelBg = B(0xFF, 232, 146, 30), _blkSearchBg = B(0xFF, 9, 34, 44), _blkEdge = B(0xFF, 52, 104, 120), _blkHead = B(0xFF, 24, 36, 46);
    StackPanel _blkPanel; TextBlock _blkSearchText, _blkNote; Border _blkSearch; object _blkRenaming;
    object _blkSel, _blkSelGroup; string _blkSelName, _blkSig = "", _blkFilter = "";   // (_blkSelGroup: a group picked, its grid's groups)
    readonly HashSet<string> _blkFolded = new(StringComparer.OrdinalIgnoreCase);
    Avalonia.Threading.DispatcherTimer _blkTimer; bool[] _blkWas; bool _blkTyping;

    Control BuildBlocks()
    {
        var col = new StackPanel();
        col.Children.Add(Txt("BLOCKS", 14, bold: true));
        col.Children.Add(Txt("the picked mech's grids, as the Control Panel lists them: right click a block or group to rename it", 11, _dim, wrap: true));
        // (what the tab says, here by the list too: the prompt for a name typed showed only at the foot of the right-hand
        // panel, so Rename looked as if it did nothing)
        _blkNote = Txt("", 12, _fg, wrap: true); _blkNote.IsVisible = false;
        col.Children.Add(_blkNote);
        _blkSearchText = new TextBlock { Text = "Search Blocks", Foreground = _dim, FontSize = 14, VerticalAlignment = VerticalAlignment.Center };
        _blkSearch = new Border { Background = _blkSearchBg, BorderBrush = _blkEdge, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(2), Padding = new Thickness(10, 6), Margin = new Thickness(2, 6, 2, 2), Child = _blkSearchText };
        _blkSearch.PointerPressed += (_, e) => { e.Handled = true; try { if (_blkTyping) BlkTypeEnd(); else BlkTypeBegin(); } catch (Exception ex) { ModLog.Error("grid programming: the block search", ex); } };
        col.Children.Add(_blkSearch);
        col.Children.Add(new Border { Background = _blkHead, Padding = new Thickness(10, 5), Margin = new Thickness(2, 2, 2, 0), Child = Txt("Name", 13) });
        _blkPanel = new StackPanel();
        col.Children.Add(_blkPanel);
        col.Children.Add(Row(Btn("Rename", RenameBlock)));
        return new Border { Background = _bg, Padding = new Thickness(10), Child = Col(col) };
    }

    /// <summary>UI thread: the list as the picked mech has it now (rebuilt when what it shows changes).</summary>
    void BlocksRefresh(ProgView s, long now)
    {
        if (_blkPanel == null) return;
        var grids = s?.Panel ?? Array.Empty<PanelGrid>();
        string note = _note != null && now < _noteUntil ? _note : "";
        if (_blkNote.Text != note) _blkNote.Text = note;
        if (_blkNote.IsVisible != (note.Length > 0)) _blkNote.IsVisible = note.Length > 0;
        if (_naming == null) _blkRenaming = null;
        string sig = $"{s?.Id}|{_blkFilter}|{_blkTyping}|{_blkSelName}|{(_blkRenaming != null ? "~" + _nameText : "")}|{string.Join(",", _blkFolded)}|{string.Join(";", grids.Select(g => g.Name + ":" + string.Join(",", g.Groups.Select(b => b.Name)) + ":" + string.Join(",", g.Blocks.Select(b => b.Name))))}";
        if (_blkSel != null && !grids.Any(g => g.Blocks.Concat(g.Groups).Any(b => ReferenceEquals(b.Block, _blkSel)))) { _blkSel = null; _blkSelName = null; _blkSelGroup = null; }
        if (sig == _blkSig) return;
        _blkSig = sig;
        _blkSearchText.Text = _blkTyping ? _blkFilter + "_" : _blkFilter.Length > 0 ? _blkFilter : "Search Blocks";
        _blkSearchText.Foreground = _blkTyping || _blkFilter.Length > 0 ? _fg : _dim;
        _blkPanel.Children.Clear();
        if (s == null) { _blkPanel.Children.Add(Txt("Pick a mech or robot on the right to list its blocks.", 12, _dim, wrap: true)); return; }
        int shown = 0;
        foreach (var each in grids)
        {
            var g = each;
            var rows = _blkFilter.Length == 0 ? g.Blocks : g.Blocks.Where(b => b.Name.Contains(_blkFilter, StringComparison.OrdinalIgnoreCase)).ToArray();
            var groups = _blkFilter.Length == 0 ? g.Groups : g.Groups.Where(b => b.Name.Contains(_blkFilter, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (rows.Length == 0 && groups.Length == 0 && _blkFilter.Length > 0) continue;
            bool folded = _blkFolded.Contains(g.Name);
            var head = new Border { Background = _row, Padding = new Thickness(6, 4), Child = Txt((folded ? "\u25B6  " : "\u25BC  ") + g.Name, 14) };
            head.PointerPressed += (_, e) => { e.Handled = true; if (!_blkFolded.Remove(g.Name)) _blkFolded.Add(g.Name); _blkSig = ""; };
            _blkPanel.Children.Add(head);
            if (folded) continue;
            // (its groups first, as the Control Panel shows them; then its blocks)
            foreach (var r in groups) { _blkPanel.Children.Add(BlkRow(r, true)); shown++; }
            foreach (var r in rows) { _blkPanel.Children.Add(BlkRow(r, false)); shown++; }
        }
        if (shown == 0 && grids.Length > 0 && _blkFilter.Length > 0) _blkPanel.Children.Add(Txt($"Nothing matches '{_blkFilter}'", 12, _dim, wrap: true));
        if (grids.Length == 0) _blkPanel.Children.Add(Txt("No named blocks on its grids.", 12, _dim, wrap: true));
    }

    /// <summary>A block's or group's row: click picks it; right click picks it and opens its menu (Rename) there, so it is
    /// renamed where it is in the list.</summary>
    Border BlkRow(PanelBlock r, bool group)
    {
        var blk = r;
        bool sel = ReferenceEquals(blk.Block, _blkSel);
        // (being renamed: the name typed so far shows in its own row)
        bool naming = _blkRenaming != null && ReferenceEquals(blk.Block, _blkRenaming);
        string shown = naming ? $"{blk.Name}  \u2192  {_nameText}_   (Enter keeps it, Esc cancels)" : group ? "\u25A0  " + blk.Name : blk.Name;
        var text = new TextBlock { Text = shown, FontSize = 14, Foreground = _fg, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var row = new Border { Background = sel ? _blkSelBg : _row, Padding = new Thickness(28 + (group ? blk.Depth * 16 : 0), 4, 6, 4), Child = text };
        row.PointerEntered += (_, _) => { if (!ReferenceEquals(blk.Block, _blkSel)) row.Background = _btn; };
        row.PointerExited += (_, _) => { row.Background = ReferenceEquals(blk.Block, _blkSel) ? _blkSelBg : _row; };
        row.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            bool right = e.GetCurrentPoint(row).Properties.IsRightButtonPressed;
            _blkSel = blk.Block; _blkSelName = blk.Name; _blkSelGroup = group ? blk.Owner : null; _blkSig = "";
            if (!right) return;
            try
            {
                Menu(row, null, new List<(string, string, Action, Action)>
                {
                    ($"Rename '{blk.Name}'", group ? "a block group" : null, RenameBlock, null),
                });
            }
            catch (Exception ex) { ModLog.Error("grid programming: a block's menu", ex); }
        };
        return row;
    }

    /// <summary>The block or group picked renamed: its new name typed (Enter keeps it), sent to the simulation.</summary>
    void RenameBlock()
    {
        var blk = _blkSel; string was = _blkSelName; var owner = _blkSelGroup;
        if (blk == null) { Say("Click a block or group in the list first, then Rename (or right click it)."); return; }
        if (_blkTyping) BlkTypeEnd();
        _blkRenaming = blk; _blkSig = "";
        NameBegin($"a new name for '{was}'", to =>
        {
            _blkRenaming = null;
            if (owner != null) Send(() => GridNpc.ProgRenameGroup(owner, blk, to));
            else Send(() => GridNpc.ProgRenameBlock(blk, to));
            _blkSelName = to; _blkSig = "";
            Say($"'{was}' is '{to}' now.");
        });
    }

    // ---- the search box: letters typed while it is on filter the list (as the dropdowns' search) ----
    void BlkTypeBegin()
    {
        _blkTyping = true; _blkSig = "";
        _blkWas = new bool[256];
        for (int vk = 8; vk < 255; vk++) _blkWas[vk] = GridNpc.RigKeyDown(vk);
        _blkTimer ??= new Avalonia.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(30), Avalonia.Threading.DispatcherPriority.Background, (_, _) =>
        {
            try { BlkTypeTick(); } catch (Exception e) { ModLog.Error("grid programming: the block search typed", e); BlkTypeEnd(); }
        });
        _blkTimer.Start();
    }

    void BlkTypeEnd() { _blkTyping = false; _blkSig = ""; try { _blkTimer?.Stop(); } catch { } }

    void BlkTypeTick()
    {
        if (!_blkTyping || !IsEffectivelyVisible || _naming != null) { BlkTypeEnd(); return; }
        bool Pressed(int vk) { bool down = GridNpc.RigKeyDown(vk), w = _blkWas[vk]; _blkWas[vk] = down; return down && !w; }
        bool changed = false;
        for (int vk = 0x41; vk <= 0x5A; vk++) if (Pressed(vk) && _blkFilter.Length < 24) { _blkFilter += (char)(vk + 32); changed = true; }
        for (int d = 0; d <= 9; d++) if ((Pressed(0x30 + d) | Pressed(0x60 + d)) && _blkFilter.Length < 24) { _blkFilter += (char)('0' + d); changed = true; }
        if (Pressed(0x20) && _blkFilter.Length is > 0 and < 24) { _blkFilter += ' '; changed = true; }
        if (Pressed(0x08) && _blkFilter.Length > 0) { _blkFilter = _blkFilter[..^1]; changed = true; }
        if (Pressed(0x0D)) { BlkTypeEnd(); return; }
        if (Pressed(0x1B)) { _blkFilter = ""; BlkTypeEnd(); return; }
        if (changed) _blkSig = "";
    }
}
