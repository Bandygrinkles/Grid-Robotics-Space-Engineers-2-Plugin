using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace GridRobotics.Game;

/// <summary>
/// The swing states in the rig editor's states list: under Swing1 its three further states, shown or folded away, and how
/// its swings follow each other (in turn, or at random: GridNpc.Rig.SwingRandom, kept with the rig). They play as it swings
/// its Energy Blades (GridNpcMelee.cs).
/// </summary>
sealed partial class RigView
{
    bool _swingOpen;

    /// <summary>Swing's own further states (Swing2, 3, 4) only when unfolded, picked, or given something of the player's.</summary>
    bool SwingShown(string s) => !GridNpc.RigIsSwingSub(s) || _swingOpen || s == _state
        || (_rig.States.TryGetValue(s, out var n) && n != null && _rig.Clips.ContainsKey(n)) || (RulesOf(s)?.Count ?? 0) > 0;

    /// <summary>Under Swing1 in the states list: its further states shown or folded away, and in turn / at random.</summary>
    void SwingRows()
    {
        var fold = Btn(_swingOpen ? "swing states: hide" : "swing states: Swing2, Swing3, Swing4", () => { _swingOpen = !_swingOpen; _listsSig = ""; });
        fold.Padding = new Thickness(6, 1); ((TextBlock)fold.Child).FontSize = 11;
        var order = Btn(_rig.SwingRandom ? "swings: at random" : "swings: in turn", ToggleSwingOrder);
        order.Padding = new Thickness(6, 1); ((TextBlock)order.Child).FontSize = 11;
        if (_rig.SwingRandom) order.Background = _btnOn;
        var row = Row(fold, order);
        row.HorizontalAlignment = HorizontalAlignment.Left;
        _statesPanel.Children.Add(row);
    }

    void ToggleSwingOrder()
    {
        if (!RigSwitchOk()) return;
        UndoNote();
        _rig.SwingRandom = !_rig.SwingRandom; RigSwitched();
        Say(_rig.SwingRandom ? "Swings: at random. Each swing plays one of Swing1 to Swing4 that has a clip, not the same one twice running."
                             : "Swings: in turn. Swing1, then Swing2, Swing3 and Swing4, round again; one with no clip is passed over. With no swing clip it swings by itself (the dynamic swing).");
    }
}
