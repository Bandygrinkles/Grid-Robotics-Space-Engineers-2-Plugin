using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using GridRobotics.Core;
using HarmonyLib;

namespace GridRobotics.Game;

/// <summary>
/// The rig editor's hotkeys. Each is a key with Ctrl, Shift and Alt held or not (Ctrl, Shift or Alt alone can be a key
/// too); kept in rig_hotkeys.ini beside tuning.ini. Read by the editor with the game's window in front
/// (GridNpc.RigKeyDown), never through the game's own input.
/// </summary>
public static class RigHotkeys
{
    public sealed class Bind
    {
        public string Id = "", Name = "", Group = "";
        public string Shares = "";   // another hotkey that may have the same key: the two never answer at the same time
        public int Vk, DefVk; public bool Ctrl, Shift, Alt, DefCtrl, DefShift, DefAlt;
        public bool IsDefault => Vk == DefVk && Ctrl == DefCtrl && Shift == DefShift && Alt == DefAlt;
    }

    public const string Editor = "In the editor and posing in the world", Gk = "GK mode (the editor)", World = "Posing in the world only";
    public const string Cam = "The editor's view (FK, IK and GK)";
    static readonly List<Bind> _all = new();
    static readonly Dictionary<string, Bind> _byId = new();
    public static IReadOnlyList<Bind> All => _all;

    static void Def(string id, string group, string name, int vk, bool ctrl = false, bool shift = false, bool alt = false, string shares = "")
    {
        var b = new Bind { Id = id, Group = group, Name = name, Vk = vk, DefVk = vk, Ctrl = ctrl, DefCtrl = ctrl, Shift = shift, DefShift = shift, Alt = alt, DefAlt = alt, Shares = shares };
        _all.Add(b); _byId[id] = b;
    }

    static RigHotkeys()
    {
        Def("undo", Editor, "Undo", 0x5A, ctrl: true);
        Def("redo", Editor, "Redo", 0x59, ctrl: true);
        Def("redo2", Editor, "Redo (second key)", 0x5A, ctrl: true, shift: true);
        // (their ids are as they were, so keys the player set stay)
        Def("w_state_prev", Editor, "The state before", 0x21);
        Def("w_state_next", Editor, "The next state", 0x22);
        Def("w_play", Editor, "Play on the mech", 0x24);
        Def("w_key_add", Editor, "Add a key", 0x2D);
        Def("tl_pause", Editor, "Time bar: pause", 0x5A);                    // Z
        Def("tl_play", Editor, "Time bar: play", 0x58);                      // X
        Def("tl_rewind", Editor, "Time bar: back to the start", 0x54);   // T (C: C flies the view down now)
        Def("tl_loop", Editor, "Time bar: loop on / off", 0x56);             // V
        Def("w_key_remove", Editor, "Remove the key", 0x2E);
        Def("w_key_prev", Editor, "The key before", 0x25);
        Def("w_key_next", Editor, "The next key", 0x27);
        Def("w_nudge_back", Editor, "The time a little back", 0x25, shift: true);
        Def("w_nudge_on", Editor, "The time a little on", 0x27, shift: true);
        Def("w_turn_up", Editor, "Turn the picked joint one way (held)", 0x26);
        Def("w_turn_down", Editor, "Turn it the other way (held)", 0x28);
        Def("roll_left", Editor, "Turn the part you hold in its socket one way (held)", 0x51);
        Def("roll_right", Editor, "Turn it in its socket the other way (held)", 0x45);
        // the view flown: RigViewFly.cs. Q and E twist a part held with the left button in FK and IK (roll_left,
        // roll_right) and roll the view the rest of the time. Later that day
        Def("cam_fwd", Cam, "Fly the view forward (held)", 0x57);          // W
        Def("cam_back", Cam, "Fly the view back (held)", 0x53);            // S
        Def("cam_left", Cam, "Fly the view left (held)", 0x41);            // A
        Def("cam_right", Cam, "Fly the view right (held)", 0x44);          // D
        Def("cam_up", Cam, "Fly the view up (held)", 0x20);                // Space
        Def("cam_down", Cam, "Fly the view down (held)", 0x43);            // C
        Def("cam_roll_left", Cam, "Roll the view one way (held)", 0x51, shares: "roll_left");      // Q
        Def("cam_roll_right", Cam, "Roll the view the other way (held)", 0x45, shares: "roll_right"); // E
        Def("gk_hold", Gk, "Hold or free the joint you have", 0x48);   // H (Space)
        Def("gk_hold_limb", Gk, "Hold or free its whole limb", 0x48, ctrl: true);        // Ctrl + H
        Def("gk_hold_all", Gk, "Every hold back on", 0x48, shift: true);                 // Shift + H
        Def("gk_hold_drag", Gk, "Hold or free the part you are dragging", 0x20, shares: "cam_up");   // Space
        Def("gk_hold_drag_limb", Gk, "Hold or free the dragged part's limb", 0x20, ctrl: true);         // Ctrl + Space
        Def("gk_hold_drag_all", Gk, "Every hold back on, while dragging", 0x20, shift: true);           // Shift + Space
        Def("gk_clip", Gk, "Clip on or off", 0x12);
        Def("gk_freeze", Gk, "Freeze or thaw the part you have", 0x42);              // B
        Def("gk_freeze_limb", Gk, "Freeze or thaw its whole limb", 0x42, ctrl: true);  // Ctrl + B
        Def("gk_freeze_all", Gk, "Freeze or thaw everything", 0x42, shift: true);      // Shift + B
        Def("w_leave", World, "Leave posing in the world", 0x23);
        Def("w_cursor", World, "The mouse cursor, for the panels (on or off)", 0x12);   // (Alt)
        Load();
    }

    // what each key does, told in full (the Info tab's Hotkeys topic)
    static readonly Dictionary<string, string> Whats = new()
    {
        ["undo"] = "Undo: takes back the last change (a clip that plays keeps playing).",
        ["redo"] = "Redo: puts back what Undo took.",
        ["redo2"] = "Redo, the second key for it.",
        ["w_state_prev"] = "Picks the state above in the states list.",
        ["w_state_next"] = "Picks the state below in the states list.",
        ["w_play"] = "Plays the picked state on the real mech (Play on mech); again: stops it.",
        ["w_key_add"] = "Adds a key at the time picked.",
        ["tl_pause"] = "Pauses the clip.",
        ["tl_play"] = "Plays the clip.",
        ["tl_rewind"] = "Back to the start of the clip (or of its loop).",
        ["tl_loop"] = "Turns Loop on or off.",
        ["w_key_remove"] = "Removes the key picked (while the clip plays: the one the play head is nearest).",
        ["w_key_prev"] = "Steps to the key before.",
        ["w_key_next"] = "Steps to the next key.",
        ["w_nudge_back"] = "Moves the time a little back.",
        ["w_nudge_on"] = "Moves the time a little on.",
        ["w_turn_up"] = "Turns the picked joint one way while held (FK, IK and posing in the world; not GK).",
        ["w_turn_down"] = "Turns the picked joint the other way while held (not GK).",
        ["roll_left"] = "While you hold a part with the left button (FK, IK and posing in the world; not GK): twists it about its own length one way (a rotor: about its axis). In the editor, holding no part, the same key rolls the view.",
        ["roll_right"] = "The same, the other way.",
        ["cam_fwd"] = "Flies the view forward, the way it looks, while held. Shift: faster. Right-drag still turns it, about the place it has flown to; 3D, Back, Side or Top brings it back to the grid.",
        ["cam_back"] = "Flies the view back while held.",
        ["cam_left"] = "Flies the view left while held.",
        ["cam_right"] = "Flies the view right while held.",
        ["cam_up"] = "Flies the view up (its own up) while held. Not while you drag a part: then Space holds or frees it.",
        ["cam_down"] = "Flies the view down while held.",
        ["cam_roll_left"] = "Rolls the view about its line of sight one way while held. While you hold a part with the left button in FK or IK, this key twists the part instead.",
        ["cam_roll_right"] = "Rolls the view the other way while held (the same: holding a part in FK or IK, it twists the part).",
        ["gk_hold"] = "Holds or frees the part you hold or picked (the torso: the whole mech).",
        ["gk_hold_limb"] = "Holds or frees its whole limb.",
        ["gk_hold_all"] = "Puts every hold back on.",
        ["gk_hold_drag"] = "While you drag a part: holds or frees it (the torso: the whole mech). The view doesn't fly up meanwhile.",
        ["gk_hold_drag_limb"] = "While you drag a part: holds or frees its whole limb.",
        ["gk_hold_drag_all"] = "While you drag a part: puts every hold back on.",
        ["gk_clip"] = "Clip on or off: records what the copy does (the same as clicking Clip on the top bar).",
        ["gk_freeze"] = "Freezes or thaws the part you hold or picked: frozen, it stays exactly where it is.",
        ["gk_freeze_limb"] = "Freezes or thaws its whole limb.",
        ["gk_freeze_all"] = "Freezes or thaws everything.",
        ["w_leave"] = "Ends posing in the world; you stay in the world.",
        ["w_cursor"] = "Brings the mouse cursor out to click the panels, and puts it away again (Escape puts it away too). While it is out your view stands still.",
    };
    public static string What(Bind b) => Whats.TryGetValue(b.Id, out var w) ? w : b.Name;

    /// <summary>
    /// The keys and clicks that can't be changed: what to press and what it does, by where. Listed in the Hotkeys tab
    /// under the ones that can be changed, and in the Info tab's Hotkeys topic.
    /// </summary>
    public static readonly (string Group, string Keys, string What)[] Fixed =
    {
        ("Typing a number or a name", "Ctrl + click a - or + button, or click the number", "The clip's length, the State Menu's and the Key Menu's numbers: type a new value on the status line."),
        ("Typing a number or a name", "Right click (or Ctrl + click) a slider", "The angle bar, the drag speeds, Dampener, Throw Loop Time, the Smoothing strength and the Block Options sliders: type its value. A Block Options slider right clicked again: left as it was."),
        ("Typing a number or a name", "0 to 9, point, minus", "While typing: the digits, a decimal point, a minus sign. A name (a group's, a saved clip's) also takes letters (Shift for capitals) and spaces."),
        ("Typing a number or a name", "Enter", "While typing: sets it."),
        ("Typing a number or a name", "Escape", "While typing: leaves it as it was."),
        ("Typing a number or a name", "Backspace", "While typing: deletes the last character."),
        ("The picture", "Left drag a handle", "Turns that part's joint. In IK the joints above it in its limb turn too."),
        ("The picture", "Left drag the body's square", "The hollow square at the body's middle: up and down raises and lowers the whole body, sideways turns it."),
        ("The picture", "Shift + drag the body's square", "Pitches and rolls the whole body instead."),
        ("The picture", "Left drag a rotor's ring", "Spins the rotor round."),
        ("The picture", "Drag across a hinge's dot", "Twists a hinge seen end-on."),
        ("The picture", "Shift + drag a part", "With Constraints off: the part goes any way with the mouse, off its joint's axis too."),
        ("The picture", "Right drag, or left drag on empty space", "Turns the view about the place it looks at."),
        ("The picture", "Mouse wheel", "Zooms the view."),
        ("The picture", "Shift, with the view's keys", "The view's keys (above: W, A, S, D, Space, C, Q, E unless set otherwise) fly it faster. 3D, Back, Side or Top brings it back to the grid, upright. Camera speed (top bar) sets how fast they fly it."),
        ("The picture", "Shift or Ctrl + mouse wheel", "Pushes the part you hold (holding none: the one picked) away from you or pulls it nearer."),
        ("The picture", "Right click a joint", "Its menu: Block Options (its limits, its velocity, its drag speed in the editor)."),
        ("The picture", "Ctrl + left click a part", "Picks it with others (in the parts list too). Let go of Ctrl: the parts picked become a control group."),
        ("The picture", "Ctrl + 1 to 9", "With parts picked: puts them in that group. Ctrl + 0 takes them out of their groups."),
        ("While you hold a part", "Right click", "Keeps the pose as a key here and starts the next key a little later in time, so you go straight on posing (Shift or Ctrl with it: the same)."),
        ("While you hold a part", "Alt + right click", "Keeps what you moved since you grabbed it (or since the last one) as a sub-key of the key you are on."),
        ("Lists, menus and the time bar", "Click a part's row", "Picks it. Right click it: its Limb Menu (and its joint's Block Options)."),
        ("Lists, menus and the time bar", "Click custom / dynamic", "On a part's row: whether this clip moves it, or the mod does. In GK the tag says held or free: click it to hold or free that part."),
        ("Lists, menus and the time bar", "Click a group tag", "A list of the groups in use, and a new one. Right click the tag: no group."),
        ("Lists, menus and the time bar", "Right click a group", "In a list of groups, or on Group in the Limb Menu: renames that group."),
        ("Lists, menus and the time bar", "Click a state", "Picks it. Right click it: its menu (State Menu, copy, paste, save, remove, flip head, flip aim, Flip Grid)."),
        ("Lists, menus and the time bar", "Right click the STATES heading", "The picked state's menu, as a right click on its row."),
        ("Lists, menus and the time bar", "Regular grid: right click a state", "Give it the clip open now, or no clip; Add State (a custom state); Remove State (a custom state)."),
        ("Lists, menus and the time bar", "Regular grid: right click a clip", "In its CLIPS list: add, rename, remove, copy, paste or save that clip. Right click the CLIPS heading: the open clip's menu."),
        ("Lists, menus and the time bar", "Click the time bar", "Goes to that time. Right click it: its menu (add a key here, copy a key here, loop points, remove keys, Invert Clip, split the bar, its sections, the play modes)."),
        ("Lists, menus and the time bar", "Click a section tab", "Above a time bar: closes that section (its keys out of the way) or opens it again. Right click a tab: the bar's menu."),
        ("Lists, menus and the time bar", "Right click a key", "Its menu: the Key Menu (every part's value, its time, its sub-keys, Fine tuning), copy and paste the key, make it loose or static, loop points, remove keys, the bar's split and play modes."),
        ("Lists, menus and the time bar", "Drag a loose key", "Moves it along the time bar (a key is made loose from its menu)."),
        ("Lists, menus and the time bar", "Right click a sub-key mark", "On a split time bar: that key's sub-keys. Click one to work on it, right click one to play it; play, copy or remove the picked one."),
        ("Lists, menus and the time bar", "Click a saved clip", "Uses it for the picked state. Drag it onto a limb, a state or the picture. Right click it: rename or delete."),
        ("Lists, menus and the time bar", "Drag in the live window", "Turns the live copy where it stands. Right click it: back as it was."),
        ("Lists, menus and the time bar", "Mouse wheel", "Over the states list, the Info page or this list: scrolls it (or their Page up and Page down buttons)."),
        ("GK mode", "Left drag a part", "Drags it on the physics. Let go while it moves to throw it."),
        ("GK mode", "Ctrl + mouse wheel", "While you hold a part: pushes it away from you or pulls it nearer."),
        ("GK mode", "R + move the mouse", "While you drag a part: turns it any way round, about the point you hold it by, instead of moving it (as the Gravity Wave Gun turns what it holds)."),
        ("GK mode", "Left click (a block shape picked)", "Puts that light armor block where its green outline shows, against the floor or a block. A drag still turns the view."),
        ("GK mode", "Right click a block", "Takes the block away (its orange outline). The floor stays."),
        ("Posing in the world", "Hold the left button", "On a handle (the crosshair on it): grabs that part. Move your view to drag it."),
        ("Posing in the world", "Shift + mouse wheel", "While you hold a part: pushes it away or pulls it nearer (the hotbar doesn't change then)."),
        ("Posing in the world", "Ctrl + left click a handle", "Picks that part with others, for a control group."),
        ("Posing in the world", "Right click", "While you hold a part: keeps the pose as a key, as in the editor. Sub-keys are made in the editor (here Alt brings the cursor out)."),
        ("Posing in the world", "Shift + drag a part", "With Constraints off: the part goes any way, off its joint's axis too."),
        ("Posing in the world", "Escape", "With the cursor out: puts it away."),
        ("Picking in the world", "Left click", "Add the grid I look at, a mech's places (Programming): picks what you look at. A patrol: one point a click."),
        ("Picking in the world", "Escape", "Ends picking."),
        ("Programming tab", "Right click a saved program or script", "Rename, replace or delete it."),
        ("Driving a mech (the game's own keys)", "W, A, S, D", "Walk forward, left, back, right. Shift runs; flying, Shift boosts (its thrusters at full)."),
        ("Driving a mech (the game's own keys)", "Mouse, left button", "Aim, and fire."),
        ("Driving a mech (the game's own keys)", "Space, C", "Hold Space to lift off and climb, if its thrusters carry it; let go in gravity and it sinks gently and lands. C flies it down."),
        ("Driving a mech (the game's own keys)", "Q / E", "Flying: rolls it."),
        ("Driving a mech (the game's own keys)", "P", "Parks it: one foot's landing gear locks (the only way its feet lock, a wreck's aside). P again: it walks."),
        ("Driving a mech (the game's own keys)", "Y", "The game's power key: switches it off, an ordinary grid to build on (batteries off). On again, it reassembles with your changes."),
        ("Driving a mech (the mod's own keys)", "X", "Switches all its thrusters off, or on again."),
        ("Your mech, on foot", "P, looking at it (within 40 m)", "Parks it, or lets it walk again (its feet don't lock)."),
        ("Hand tools", "Mech Command Pad", "Right click: the next order. Left click: gives it, where you look."),
        ("Hand tools", "Grid Warp Remote", "Right click: picks one of your grids with a Grid Warper. R: lists them. Left click: that grid warps in where you look."),
        ("Hand tools", "Gravity Wave Gun", "Left click takes the loose grid in its sights (within 40 m); click again to let go. Hold right click to steer what you hold: W / S push and pull, A / D turn, Q / E roll, Shift + W / S tip it. Shift + mouse turns it any way (your view stays still)."),
        ("Hand tools", "Grid Remote", "Right click: picks the next of your grids with a working Remote Control. R: lists them. Left click: takes its seat from afar. F (the game's own) leaves the seat and puts you back where you stood."),
        ("Hand tools", "Gravity Wave Gun, Ctrl", "While it holds a grid: one of the grid's connectors connects to a free one near it (6 m, facing it); the gun lets go. Holding nothing, looking at a connected connector: it disconnects. Neither needs power."),
        ("Any weapon", "Ctrl + fire", "The shot camera: your view follows the next round you fire (a hand weapon, your ship's guns, a turret you control, a grenade launcher's grenade). Ctrl again ends it."),
        ("Tractor Beam Turret", "At its controls", "Hold right click and move the mouse to turn what it holds; Shift + W / S moves it nearer or farther."),
        ("Orbital beacons", "Use one from the hotbar", "Throws it, as a grenade is thrown."),
    };

    /// <summary>The Info tab's Hotkeys topic: every key and click, those that can be changed as they are set now. A line
    /// beginning with '@' is a key and what it does (split at a tab); '#' a heading.</summary>
    public static string[] InfoLines()
    {
        var l = new List<string>
        {
            "Every key and click there is. The first ones can be changed in the Hotkeys tab (click one there, then press the new key): they are shown as they are set now. The rest are always the same.",
        };
        string group = null;
        foreach (var b in _all)
        {
            if (b.Group != group) { group = b.Group; l.Add("#Can be changed: " + group); }
            l.Add($"@{Text(b.Vk, b.Ctrl, b.Shift, b.Alt)}\t{What(b)}");
        }
        l.Add($"{Text("tl_pause")}, {Text("tl_play")}, {Text("tl_rewind")} and {Text("tl_loop")} don't answer while Ctrl or Alt is held ({Text("undo")} is Undo).");
        group = null;
        foreach (var (g, keys, what) in Fixed)
        {
            if (g != group) { group = g; l.Add("#Always the same: " + g); }
            l.Add($"@{keys}\t{what}");
        }
        return l.ToArray();
    }

    /// <summary>A topic's line with each {hotkey id} in it as that key is set now (Info: keys that can be changed).</summary>
    public static string Fill(string line) =>
        line.IndexOf('{') < 0 ? line : System.Text.RegularExpressions.Regex.Replace(line, @"\{([a-z0-9_]+)\}", m => Get(m.Groups[1].Value) is Bind b ? Text(b.Vk, b.Ctrl, b.Shift, b.Alt) : m.Value);

    static string FilePath => Path.Combine(ModLog.DataDir, "rig_hotkeys.ini");

    static void Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return;
            foreach (var line in File.ReadAllLines(FilePath))
            {
                int eq = line.IndexOf('=');
                if (eq <= 0 || line.TrimStart().StartsWith("#")) continue;
                if (!_byId.TryGetValue(line[..eq].Trim(), out var b)) continue;
                var parts = line[(eq + 1)..].Split('+').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
                if (parts.Count == 0) continue;
                string key = parts[^1];
                if (!int.TryParse(key.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? key[2..] : key, System.Globalization.NumberStyles.HexNumber, null, out int vk) || vk <= 0 || vk > 0xFE) continue;
                b.Vk = vk;
                b.Ctrl = parts.Take(parts.Count - 1).Any(x => x.Equals("Ctrl", StringComparison.OrdinalIgnoreCase));
                b.Shift = parts.Take(parts.Count - 1).Any(x => x.Equals("Shift", StringComparison.OrdinalIgnoreCase));
                b.Alt = parts.Take(parts.Count - 1).Any(x => x.Equals("Alt", StringComparison.OrdinalIgnoreCase));
            }
        }
        catch (Exception e) { ModLog.Error("rig editor: reading its hotkeys", e); }
    }

    public static void Save()
    {
        try
        {
            Directory.CreateDirectory(ModLog.DataDir);
            var lines = new List<string> { "# The rig editor's hotkeys (the Robotics category's Hotkeys/Info tab writes this): id = [Ctrl+][Shift+][Alt+]0x<virtual key>" };
            foreach (var b in _all.Where(x => !x.IsDefault))
                lines.Add($"{b.Id}={(b.Ctrl ? "Ctrl+" : "")}{(b.Shift ? "Shift+" : "")}{(b.Alt ? "Alt+" : "")}0x{b.Vk:X2}");
            File.WriteAllLines(FilePath, lines);
        }
        catch (Exception e) { ModLog.Error("rig editor: keeping its hotkeys", e); }
    }

    public static Bind Get(string id) => _byId.TryGetValue(id, out var b) ? b : null;
    internal static bool IsMod(int vk) => vk is 0x10 or 0x11 or 0x12 or (>= 0xA0 and <= 0xA5);

    /// <summary>Is a hotkey's key down now, with exactly its Ctrl, Shift and Alt (the game's window in front)?</summary>
    public static bool Down(string id)
    {
        var b = Get(id);
        if (b == null || b.Vk <= 0 || !GridNpc.RigKeyDown(b.Vk)) return false;
        bool ctrl = GridNpc.RigKeyDown(0x11), shift = GridNpc.RigKeyDown(0x10), alt = GridNpc.RigKeyDown(0x12);
        return (b.Vk == 0x11 || ctrl == b.Ctrl) && (b.Vk == 0x10 || shift == b.Shift) && (b.Vk == 0x12 || alt == b.Alt);
    }

    public static string Text(string id) { var b = Get(id); return b == null ? "?" : Text(b.Vk, b.Ctrl, b.Shift, b.Alt); }
    public static string Text(int vk, bool ctrl, bool shift, bool alt) =>
        $"{(ctrl && vk != 0x11 ? "Ctrl + " : "")}{(shift && vk != 0x10 ? "Shift + " : "")}{(alt && vk != 0x12 ? "Alt + " : "")}{KeyName(vk)}";

    public static string KeyName(int vk) => vk switch
    {
        0x08 => "Backspace", 0x09 => "Tab", 0x0D => "Enter", 0x10 or 0xA0 or 0xA1 => "Shift", 0x11 or 0xA2 or 0xA3 => "Ctrl", 0x12 or 0xA4 or 0xA5 => "Alt",
        0x13 => "Pause", 0x14 => "Caps Lock", 0x1B => "Escape", 0x20 => "Space", 0x21 => "Page Up", 0x22 => "Page Down", 0x23 => "End", 0x24 => "Home",
        0x25 => "Left", 0x26 => "Up", 0x27 => "Right", 0x28 => "Down", 0x2D => "Insert", 0x2E => "Delete",
        >= 0x30 and <= 0x39 => ((char)vk).ToString(), >= 0x41 and <= 0x5A => ((char)vk).ToString(),
        >= 0x60 and <= 0x69 => $"Numpad {vk - 0x60}", 0x6A => "Numpad *", 0x6B => "Numpad +", 0x6D => "Numpad -", 0x6E => "Numpad .", 0x6F => "Numpad /",
        >= 0x70 and <= 0x87 => $"F{vk - 0x6F}",
        0xBA => ";", 0xBB => "=", 0xBC => ",", 0xBD => "-", 0xBE => ".", 0xBF => "/", 0xC0 => "`", 0xDB => "[", 0xDC => "\\", 0xDD => "]", 0xDE => "'",
        _ => $"key 0x{vk:X2}",
    };

    // ================= what else has a key =================
    /// <summary>The game's own key binds as they are now (the player's own included): each action's name and its keyboard
    /// key with Ctrl, Shift, Alt. Read from the game's input processor's mapping (found by RigInputProbe); empty until
    /// that is seen, or if the game's input isn't as this build of the plugin knows it.</summary>
    static List<(string Name, int Vk, bool Ctrl, bool Shift, bool Alt)> _game; static long _gameAt; static bool _gameErr;

    static List<(string Name, int Vk, bool Ctrl, bool Shift, bool Alt)> GameBinds()
    {
        long now = Environment.TickCount64;
        if (_game != null && now - _gameAt < 5000) return _game;
        var list = new List<(string, int, bool, bool, bool)>();
        try
        {
            var proc = RigInputProbe.Processor;
            var mapping = proc != null ? AccessTools.Property(proc.GetType(), "Mapping")?.GetValue(proc) : null;
            if (mapping is System.Collections.IEnumerable pairs)
                foreach (var kv in pairs)
                {
                    if (kv == null) continue;
                    var kt = kv.GetType();
                    object control = kt.GetProperty("Key")?.GetValue(kv), action = kt.GetProperty("Value")?.GetValue(kv);
                    if (control == null || action == null) continue;
                    if (control.GetType().GetProperty("Inputs")?.GetValue(control) is not System.Collections.IEnumerable inputs) continue;
                    int main = 0; bool ctrl = false, shift = false, alt = false, keyboard = true;
                    foreach (var id in inputs)
                    {
                        if (id == null) continue;
                        var it = id.GetType();
                        string dev = it.GetProperty("IsGeneric")?.GetValue(id) is true ? it.GetProperty("GenericClass")?.GetValue(id)?.ToString() ?? "" : "";
                        if (!dev.Contains("Keyboard", StringComparison.OrdinalIgnoreCase)) { keyboard = false; break; }
                        int vk = it.GetField("Index")?.GetValue(id) is int ix ? ix : 0;
                        if (vk is 0x11 or 0xA2 or 0xA3) ctrl = true;
                        else if (vk is 0x10 or 0xA0 or 0xA1) shift = true;
                        else if (vk is 0x12 or 0xA4 or 0xA5) alt = true;
                        else main = vk;
                    }
                    if (!keyboard) continue;
                    if (main == 0) { main = alt ? 0x12 : shift ? 0x10 : ctrl ? 0x11 : 0; if (main == 0) continue; }   // (a modifier alone)
                    string name = "";
                    try
                    {
                        var at = action.GetType();
                        name = (at.GetProperty("DisplayName")?.GetValue(action) ?? at.GetField("DisplayName")?.GetValue(action))?.ToString() ?? "";
                        if (name.Length == 0 || name.StartsWith("{", StringComparison.Ordinal))
                            name = (at.GetProperty("Name")?.GetValue(action) ?? at.GetField("Name")?.GetValue(action))?.ToString() ?? name;
                    }
                    catch { }
                    list.Add((name.Length > 0 ? name : "an action", main, ctrl, shift, alt));
                }
            if (list.Count > 0 && !_gameSaid) { _gameSaid = true; ModLog.Write($"rig editor: the game's own key binds are read for its hotkeys' conflicts ({list.Count} keyboard bind(s))"); }
        }
        catch (Exception e) { if (!_gameErr) { _gameErr = true; ModLog.Error("rig editor: reading the game's key binds", e); } }
        _game = list; _gameAt = now;
        return list;
    }
    static bool _gameSaid;
    internal static int GameBindCount => GameBinds().Count;

    /// <summary>What else answers to a key: the editor's other hotkeys that can be on at the same time (the editor's and GK
    /// mode's together; posing in the world apart), and the game's own binds.</summary>
    public static List<string> Conflicts(Bind self, int vk, bool ctrl, bool shift, bool alt)
    {
        var found = new List<string>();
        bool Same(int v, bool c, bool s, bool a) => v == vk && (IsMod(vk) || (c == ctrl && s == shift && a == alt));
        // (the editor's own: the shared ones, GK's and the view's; in the world: the shared ones and the world's)
        static bool InEditor(string g) => g != World;
        static bool InWorld(string g) => g == Editor || g == World;
        foreach (var b in _all)
        {
            if (ReferenceEquals(b, self)) continue;
            if (b.Shares == self.Id || self.Shares == b.Id) continue;   // (one key for two that never answer at once: Q and E)
            bool together = (InEditor(b.Group) && InEditor(self.Group)) || (InWorld(b.Group) && InWorld(self.Group));
            if (together && Same(b.Vk, b.Ctrl, b.Shift, b.Alt)) found.Add($"the editor's \"{b.Name}\"");
        }
        var game = GameBinds();
        var names = game.Where(g => Same(g.Vk, g.Ctrl, g.Shift, g.Alt)).Select(g => g.Name).Distinct().Take(4).ToList();
        if (names.Count > 0) found.Add($"the game's {string.Join(", ", names.Select(n => $"\"{n}\""))}");
        return found;
    }
}

/// <summary>The game's input processor, seen as it works (each of its frames): its mapping says which keys the game's own
/// binds have (RigHotkeys.GameBinds). Nothing of the game's input is changed.</summary>
[GridRobotics.Core.Feature(GridRobotics.Core.Features.GridNpcs)]
[HarmonyPatch]
static class RigInputProbe
{
    internal static volatile object Processor;
    static System.Reflection.MethodBase TargetMethod() =>
        AccessTools.Method(AccessTools.TypeByName("Keen.VRage.Input.GameInputProcessorComponent"), "ProcessInput");
    static void Postfix(object __instance) { if (Processor == null) Processor = __instance; }
}

/// <summary>
/// The Robotics category's third tab, "Hotkeys": the editor's hotkeys, each one changed by clicking it and pressing
/// the new key (Escape leaves it as it was), told when the key is already another hotkey's or one of the game's own.
/// (How the editor is used is the fourth tab's, "Info": RigInfoTab.cs.) Built as the editor is (plain panels and text).
/// </summary>
sealed class HotkeysTab : Border
{
    readonly IBrush _bg = B(0xF0, 14, 18, 24), _fg = B(0xFF, 222, 228, 235), _dim = B(0xFF, 140, 150, 162), _btn = B(0xFF, 44, 56, 70), _btnOn = B(0xFF, 30, 120, 170),
        _warn = B(0xFF, 255, 150, 90), _head = B(0xFF, 240, 190, 70), _key = B(0xFF, 130, 200, 255);
    static IBrush B(byte a, byte r, byte g, byte b) => new SolidColorBrush(Color.FromArgb(a, r, g, b));

    readonly Dictionary<string, (Border Key, TextBlock Note)> _rows = new();
    readonly TextBlock _status;
    // (its list scrolls)
    readonly StackPanel _page = new();
    readonly Canvas _pageHost = new() { ClipToBounds = true };
    readonly TextBlock _more;
    double _scroll;
    RigHotkeys.Bind _taking; long _takingFrom; bool[] _was; int _modAlone;
    internal bool Taking => _taking != null;

    public HotkeysTab()
    {
        HorizontalAlignment = HorizontalAlignment.Stretch; VerticalAlignment = VerticalAlignment.Stretch;
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("1120,*") };

        // its top stays in view (what to do, Page up and Page down, all back to their defaults, what was just done); the keys
        // under it scroll, by the mouse wheel or Page up and Page down, as the Info tab's pages do
        var top = new StackPanel();
        top.Children.Add(Txt("HOTKEYS", 16, bold: true));
        top.Children.Add(Txt("Click a key, then press the new one (with Ctrl, Shift or Alt held if you want them; Escape leaves it as it was). A key that something else already answers to is told beside it.", 13, _dim, wrap: true));
        _more = Txt("", 13, _dim);
        top.Children.Add(Row(Btn("Page up", () => ScrollBy(-0.8)), Btn("Page down", () => ScrollBy(0.8)),
            Btn("All back to their defaults", () => { foreach (var b in RigHotkeys.All) { b.Vk = b.DefVk; b.Ctrl = b.DefCtrl; b.Shift = b.DefShift; b.Alt = b.DefAlt; } RigHotkeys.Save(); _taking = null; Say("Every hotkey is its default again."); }),
            _more));
        _status = Txt("", 13, _dim, wrap: true, top: 2);
        top.Children.Add(_status);
        // (laid out as the Info tab's Start here page reads: each key in its own row, what it does beside it, its first
        // line level with the key's, a gap before the next.)
        string group = null;
        foreach (var b in RigHotkeys.All)
        {
            if (b.Group != group) { group = b.Group; _page.Children.Add(Head(group, 12)); }
            var bind = b;
            var key = Btn("", () => Take(bind)); key.MinWidth = 140; key.VerticalAlignment = VerticalAlignment.Top;
            var back = Btn("default", () => Reset(bind)); back.VerticalAlignment = VerticalAlignment.Top;
            var note = new TextBlock { FontSize = 14, Foreground = _warn, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(10, 2, 0, 0) };
            var name = Cell(b.Name, _key, true);
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("300,Auto,Auto,*"), Margin = new Thickness(0, 4, 0, 4) };
            Grid.SetColumn(name, 0); Grid.SetColumn(key, 1); Grid.SetColumn(back, 2); Grid.SetColumn(note, 3);
            row.Children.Add(name); row.Children.Add(key); row.Children.Add(back); row.Children.Add(note);
            _page.Children.Add(row);
            _rows[b.Id] = (key, note);
        }
        _page.Children.Add(new TextBlock { Text = "Keys and clicks that can't be changed", FontSize = 20, FontWeight = FontWeight.Bold, Foreground = _fg, Margin = new Thickness(0, 22, 0, 2) });
        string fixedGroup = null;
        foreach (var (g, keys, what) in RigHotkeys.Fixed)
        {
            if (g != fixedGroup) { fixedGroup = g; _page.Children.Add(Head(g, 12)); }
            var k = Cell(keys, _key, true);
            var w = Cell(what, _fg, false);
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("300,*"), Margin = new Thickness(0, 4, 0, 4) };
            Grid.SetColumn(k, 0); Grid.SetColumn(w, 1);
            row.Children.Add(k); row.Children.Add(w);
            _page.Children.Add(row);
        }
        _page.Children.Add(Txt("How the editor is used, and every key explained: the Info tab (its Hotkeys topic).", 14, _dim, wrap: true, top: 12));
        _pageHost.Children.Add(_page);
        var body = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        Grid.SetRow(top, 0); body.Children.Add(top);
        var list = new Border { Margin = new Thickness(0, 6, 0, 0), Child = _pageHost };
        Grid.SetRow(list, 1); body.Children.Add(list);
        var leftBack = new Border { Background = _bg, Padding = new Thickness(12), Child = body };
        leftBack.PointerWheelChanged += (_, e) => { e.Handled = true; try { ScrollBy(-e.Delta.Y * 0.18); } catch { } };
        _pageHost.SizeChanged += (_, _) => { try { Place(); } catch { } };
        _page.SizeChanged += (_, _) => { try { Place(); } catch { } };
        Grid.SetColumn(leftBack, 0); grid.Children.Add(leftBack);

        Child = grid;
    }

    /// <summary>The list moved by so many of its window's heights (the mouse wheel, Page up / Page down).</summary>
    void ScrollBy(double pages) { _scroll += pages * Math.Max(100, _pageHost.Bounds.Height); Place(); }

    void Place()
    {
        double w = _pageHost.Bounds.Width, h = _pageHost.Bounds.Height;
        if (w > 10 && Math.Abs(_page.Width - w) > 0.5) _page.Width = w;
        double max = Math.Max(0, _page.Bounds.Height - h);
        _scroll = Math.Clamp(_scroll, 0, max);
        Canvas.SetTop(_page, -_scroll);
        string more = max < 1 ? "" : _scroll < max - 1 ? "More below: mouse wheel, or Page down." : "The end of the list.";
        if (_more.Text != more) _more.Text = more;
    }

    /// <summary>A group's heading, as the Info tab's are.</summary>
    TextBlock Head(string s, double top) => new() { Text = s, FontSize = 17, FontWeight = FontWeight.Bold, Foreground = _head, Margin = new Thickness(0, top, 0, 3) };

    /// <summary>A key or what it does, in its row's column: wrapped there, both at the same line height (their first lines level).</summary>
    TextBlock Cell(string s, IBrush fg, bool bold) => new()
    {
        Text = s, FontSize = 16, FontWeight = bold ? FontWeight.Bold : FontWeight.Normal, Foreground = fg, TextWrapping = TextWrapping.Wrap,
        LineHeight = 23, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, bold ? 14 : 0, 0),
    };

    TextBlock Txt(string s, double size = 13, IBrush fg = null, bool bold = false, bool wrap = false, double top = 0) => new()
    {
        Text = s, FontSize = size, Foreground = fg ?? _fg, FontWeight = bold ? FontWeight.Bold : FontWeight.Normal,
        TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 1 + top, 8, 1),
    };

    Border Btn(string text, Action click)
    {
        var b = new Border
        {
            Background = _btn, CornerRadius = new CornerRadius(3), Padding = new Thickness(8, 2), Margin = new Thickness(2, 1),
            Child = new TextBlock { Text = text, Foreground = _fg, FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        b.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            try { click(); } catch (Exception ex) { ModLog.Error($"rig hotkeys: '{text}'", ex); }
        };
        return b;
    }

    static StackPanel Row(params Control[] items)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var c in items) p.Children.Add(c);
        return p;
    }

    string _note; long _noteUntil;
    void Say(string s) { _note = s; _noteUntil = Environment.TickCount64 + 8000; }

    void Take(RigHotkeys.Bind b)
    {
        if (ReferenceEquals(_taking, b)) { _taking = null; return; }
        _taking = b; _takingFrom = Environment.TickCount64; _modAlone = 0;
        _was = new bool[256];
        for (int vk = 8; vk < 255; vk++) _was[vk] = GridNpc.RigKeyDown(vk);
        Say($"Press the new key for \"{b.Name}\" (Escape: leave it).");
    }

    void Reset(RigHotkeys.Bind b)
    {
        _taking = null;
        Set(b, b.DefVk, b.DefCtrl, b.DefShift, b.DefAlt);
    }

    void Set(RigHotkeys.Bind b, int vk, bool ctrl, bool shift, bool alt)
    {
        b.Vk = vk; b.Ctrl = ctrl && vk != 0x11; b.Shift = shift && vk != 0x10; b.Alt = alt && vk != 0x12;
        RigHotkeys.Save();
        var clash = RigHotkeys.Conflicts(b, b.Vk, b.Ctrl, b.Shift, b.Alt);
        Say(clash.Count > 0 ? $"\"{b.Name}\" is {RigHotkeys.Text(b.Id)} now. That key is also {string.Join(" and ", clash)}: both answer to it."
                            : $"\"{b.Name}\" is {RigHotkeys.Text(b.Id)} now.");
    }

    /// <summary>UI thread, a few times a second (thirty while a key is being taken): the key pressed is taken, the rows
    /// say their keys and what else has them.</summary>
    internal void Refresh()
    {
        if (!IsEffectivelyVisible) { _taking = null; return; }
        long now = Environment.TickCount64;
        var t = _taking;
        if (t != null)
        {
            if (now - _takingFrom > 15000) { _taking = null; Say("No key pressed: left as it was."); }
            else
            {
                bool ctrl = GridNpc.RigKeyDown(0x11), shift = GridNpc.RigKeyDown(0x10), alt = GridNpc.RigKeyDown(0x12);
                for (int vk = 8; vk < 255 && _taking != null; vk++)
                {
                    if (vk is >= 0xA0 and <= 0xA5) continue;   // (the left and right ones: as Ctrl, Shift, Alt)
                    bool down = GridNpc.RigKeyDown(vk), was = _was[vk];
                    _was[vk] = down;
                    if (vk == 0x1B) { if (down && !was) { _taking = null; Say("Left as it was."); } continue; }
                    if (RigHotkeys.IsMod(vk))
                    {
                        // Ctrl, Shift or Alt pressed and let go with nothing else: that key alone
                        if (down && !was) _modAlone = vk;
                        else if (!down && was && _modAlone == vk) { _taking = null; Set(t, vk, false, false, false); }
                        continue;
                    }
                    if (down && !was) { _taking = null; Set(t, vk, ctrl, shift, alt); }
                }
            }
        }
        foreach (var b in RigHotkeys.All)
        {
            if (!_rows.TryGetValue(b.Id, out var row)) continue;
            bool taking = ReferenceEquals(_taking, b);
            string text = taking ? "press a key..." : RigHotkeys.Text(b.Id);
            var tb = (TextBlock)row.Key.Child;
            if (tb.Text != text) tb.Text = text;
            var bg = taking ? _btnOn : _btn;
            if (!ReferenceEquals(row.Key.Background, bg)) row.Key.Background = bg;
            var clash = taking ? null : RigHotkeys.Conflicts(b, b.Vk, b.Ctrl, b.Shift, b.Alt);
            string note = clash != null && clash.Count > 0 ? "also " + string.Join(" and ", clash) : "";
            if (row.Note.Text != note) row.Note.Text = note;
        }
        string st = now < _noteUntil ? _note : RigHotkeys.GameBindCount > 0 ? "" : "The game's own key binds aren't read yet (they are once a world is running): only the editor's own hotkeys are checked against each other for now.";
        if (_status.Text != st) _status.Text = st;
    }
}
