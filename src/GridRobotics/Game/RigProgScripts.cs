using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using GridRobotics.Core;
using ProgView = GridRobotics.Game.GridNpc.ProgView;

namespace GridRobotics.Game;

/// <summary>The player's saved scripts: %APPDATA%\SpaceEngineers2\GridRobotics\scripts\&lt;name&gt;.json (UI thread).</summary>
static class ScriptLibrary
{
    static readonly JsonSerializerOptions Json = new() { IncludeFields = true, WriteIndented = true };
    static string Dir => Path.Combine(ModLog.DataDir, "scripts");
    static List<MechScript> _all;

    static string FileOf(string name) =>
        Path.Combine(Dir, string.Concat(name.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch)) + ".json");

    internal static List<MechScript> All()
    {
        if (_all != null) return _all;
        var list = new List<MechScript>();
        try
        {
            if (Directory.Exists(Dir))
                foreach (var f in Directory.GetFiles(Dir, "*.json"))
                {
                    try
                    {
                        var s = JsonSerializer.Deserialize<MechScript>(File.ReadAllText(f), Json);
                        if (s == null) continue;
                        s.Steps ??= new(); s.Steps.RemoveAll(x => x == null);
                        if (string.IsNullOrWhiteSpace(s.Name)) s.Name = Path.GetFileNameWithoutExtension(f);
                        list.Add(s);
                    }
                    catch (Exception e) { ModLog.Error($"saved scripts: reading {Path.GetFileName(f)}", e); }
                }
        }
        catch (Exception e) { ModLog.Error("saved scripts: reading the folder", e); }
        list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return _all = list;
    }

    internal static string Save(string name, MechScript code, bool asNew)
    {
        var all = All();
        if (string.IsNullOrWhiteSpace(name)) name = "Script";
        if (asNew)
        {
            string stem = name; int n = 2;
            while (all.Any(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) name = $"{stem} {n++}";
        }
        var saved = code.Clone(); saved.Name = name;
        try { Directory.CreateDirectory(Dir); File.WriteAllText(FileOf(name), JsonSerializer.Serialize(saved, Json)); ModLog.Write($"saved scripts: '{name}' saved ({saved.Steps.Count} step(s))"); }
        catch (Exception e) { ModLog.Error($"saved scripts: saving '{name}'", e); }
        all.RemoveAll(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        all.Add(saved);
        all.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return name;
    }

    internal static string Rename(string name, string to)
    {
        var all = All();
        var s = all.FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (s == null) return $"'{name}' is no longer among the saved scripts.";
        if (string.IsNullOrWhiteSpace(to)) return "No name given.";
        if (!to.Equals(name, StringComparison.OrdinalIgnoreCase) && all.Any(x => x.Name.Equals(to, StringComparison.OrdinalIgnoreCase))) return $"A saved script is named '{to}' already.";
        try
        {
            string old = FileOf(name);
            s.Name = to;
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FileOf(to), JsonSerializer.Serialize(s, Json));
            if (File.Exists(old) && !string.Equals(old, FileOf(to), StringComparison.OrdinalIgnoreCase)) File.Delete(old);
        }
        catch (Exception e) { ModLog.Error($"saved scripts: renaming '{name}'", e); return "It could not be renamed (see the log)."; }
        all.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return null;
    }

    internal static void Delete(string name)
    {
        try { var f = FileOf(name); if (File.Exists(f)) File.Delete(f); }
        catch (Exception e) { ModLog.Error($"saved scripts: deleting '{name}'", e); }
        _all?.RemoveAll(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>
/// The Grid Programming tab's right side: the picked mech's Mecha Brains, what each runs (the mech's program, or a
/// script of its own), and the script: a list of steps picked from menus, run from the top. Scripts are copied,
/// pasted and saved as programs are (GridNpcScripts.cs runs them).
/// </summary>
sealed partial class ProgTab
{
    StackPanel _scriptBox; string _scriptSig = ""; int _slot;
    MechScript _pend; long _pendAt; int _pendMech = -1, _pendSlot = -1;
    static MechScript _scriptCopied;

    static readonly (string Id, string Name)[] SwitchNames =
    {
        ("weapons", "Weapon use"), ("tools", "Tool use"), ("melee", "Melee weapons"), ("flight", "Thruster flight"), ("attack", "Attack enemies"),
        ("defend", "Defend the player"), ("repair", "Repair"), ("gather", "Gather and drop off"), ("patrol", "Patrol"),
    };

    static string SwitchName(string id) { foreach (var (i, n) in SwitchNames) if (i == id) return n; return id; }

    static string StepText(ScriptStep s) => s.Op switch
    {
        "wait" => $"Wait {s.N:0.#} s",
        "set" => $"{SwitchName(s.Arg)}: {(s.N > 0.5f ? "on" : "off")}",
        "stay" => s.N > 0.5f ? "Stay here: on" : "Stay here: off",
        "play" => $"Play '{s.Arg.Replace('_', ' ')}' for {s.N:0.#} s",
        "near" => $"Wait until a hostile is within {s.N:0} m",
        "clear" => "Wait until it has no target",
        "damage" => $"Wait until it has taken {s.N:0} % damage",
        _ => s.Op,
    };

    /// <summary>What a step's - and + change its number by, and its bounds (0: it has no number).</summary>
    static (float By, float Lo, float Hi) StepRange(ScriptStep s) => s.Op switch
    {
        "wait" => (s.N >= 10f ? 5f : 1f, 0.5f, 600f), "play" => (1f, 0.5f, 120f), "near" => (10f, 10f, 2000f), "damage" => (5f, 5f, 100f), _ => (0f, 0f, 0f),
    };

    Control BuildScripts()
    {
        _scriptBox = new StackPanel();
        return new Border { Background = _bg, Padding = new Thickness(12, 10), Margin = new Thickness(8, 0, 0, 0), Child = _scriptBox };
    }

    MechScript CodeNow(ProgView v)
    {
        if (_pend != null && _pendMech == v.Id && _pendSlot == _slot && Environment.TickCount64 - _pendAt < 900) return _pend;
        var slots = v.Prog.Slots;
        return slots != null && _slot < slots.Count && slots[_slot]?.Code != null ? slots[_slot].Code : new MechScript();
    }

    bool ScriptMode(ProgView v) => v.Prog.Slots != null && _slot < v.Prog.Slots.Count && v.Prog.Slots[_slot] != null && v.Prog.Slots[_slot].Script;

    void Push(ProgView v, MechScript code)
    {
        _pend = code; _pendAt = Environment.TickCount64; _pendMech = v.Id; _pendSlot = _slot; _scriptSig = "";
        int mech = v.Id, slot = _slot; var send = code.Clone();
        Send(() => GridNpc.ProgScriptSet(mech, slot, send));
    }

    void Edit(Action<MechScript> change)
    {
        var v = _sel;
        if (v == null) return;
        var code = CodeNow(v).Clone();
        change(code);
        Push(v, code);
    }

    void AddStep(ScriptStep s) => Edit(c => { if (c.Steps.Count >= 32) { Say("A script has 32 steps at most."); return; } c.Steps.Add(s); });

    void AddStepMenu(Control anchor)
    {
        var items = new List<(string, string, Action, Action)>
        {
            ("Wait", "1 s to begin with; - and + change it", () => AddStep(new ScriptStep { Op = "wait", N = 1f }), null),
            ("Play a state's clip", "pick the state next", () => StateMenu(anchor), null),
            ("Turn a switch on or off", "pick the switch next", () => SwitchMenu(anchor), null),
            ("Stay here: on", "it parks where it is (click the step to make it off)", () => AddStep(new ScriptStep { Op = "stay", N = 1f }), null),
            ("Wait until a hostile is near", "within 50 m to begin with", () => AddStep(new ScriptStep { Op = "near", N = 50f }), null),
            ("Wait until it has no target", null, () => AddStep(new ScriptStep { Op = "clear" }), null),
            ("Wait until it has taken damage", "25 % to begin with", () => AddStep(new ScriptStep { Op = "damage", N = 25f }), null),
        };
        Menu(anchor, null, items);
    }

    void StateMenu(Control anchor)
    {
        var items = new List<(string, string, Action, Action)>();
        foreach (var st in GridNpc.RigStates.Where(x => !GridNpc.RigIsSwing(x)))   // (not the swing states: they play as it swings its blades, GridNpcMelee.cs)
        {
            string state = st;
            items.Add((state.Replace('_', ' '), null, () => AddStep(new ScriptStep { Op = "play", Arg = state, N = 2f }), null));
        }
        Menu(anchor, "It plays that state's clip of yours (Grid Rigging) for the step's time.", items);
    }

    void SwitchMenu(Control anchor)
    {
        var items = new List<(string, string, Action, Action)>();
        foreach (var (id, name) in SwitchNames)
        {
            string sw = id;
            items.Add(($"{name}: on", null, () => AddStep(new ScriptStep { Op = "set", Arg = sw, N = 1f }), null));
        }
        Menu(anchor, "Click the step afterwards to make it off.", items);
    }

    void SavedScriptsMenu(Control anchor)
    {
        var all = ScriptLibrary.All();
        var items = new List<(string, string, Action, Action)>();
        foreach (var each in all.Take(12))
        {
            var sc = each;
            items.Add((sc.Name, $"{sc.Steps.Count} step(s){(sc.Loop ? ", loops" : "")}", () => { var v = _sel; if (v == null) return; Push(v, sc.Clone()); Say($"'{sc.Name}' is this brain's script now."); }, () => SavedScriptMenu(anchor, sc)));
        }
        if (items.Count == 0) items.Add(("None saved yet", "Make a script, then press Save as new.", null, null));
        Menu(anchor, all.Count > 0 ? "Click one: this brain gets it. Right click one: rename, replace, delete." : null, items);
    }

    void SavedScriptMenu(Control anchor, MechScript sc)
    {
        var items = new List<(string, string, Action, Action)>
        {
            ($"Rename '{sc.Name}'", null, () => NameBegin($"a new name for '{sc.Name}'", to => Say(ScriptLibrary.Rename(sc.Name, to) ?? $"'{sc.Name}' is '{to}' now.")), null),
            ("Replace it with this brain's script", null, () => { var v = _sel; if (v == null) return; ScriptLibrary.Save(sc.Name, CodeNow(v), false); Say($"'{sc.Name}' is this brain's script now."); }, null),
            ($"Delete '{sc.Name}'", null, () => { ScriptLibrary.Delete(sc.Name); Say($"'{sc.Name}' deleted from the saved scripts."); }, null),
        };
        Menu(anchor, null, items);
    }

    Border Mini(string text, Action click)
    {
        var b = Btn(text, click);
        b.Padding = new Thickness(6, 1); ((TextBlock)b.Child).FontSize = 12;
        return b;
    }

    /// <summary>Each refresh: the scripts' side, made again when what it shows changed.</summary>
    void ScriptRefresh(ProgView s)
    {
        if (_scriptBox == null) return;
        if (s == null) { if (_scriptBox.Children.Count > 0) { _scriptBox.Children.Clear(); _scriptSig = ""; } return; }
        int n = s.BrainOk.Length;
        if (_slot >= n) _slot = 0;
        var code = CodeNow(s);
        bool script = n > 0 && ScriptMode(s);
        int at = _slot < s.ScriptAt.Length ? s.ScriptAt[_slot] : 0;
        bool done = _slot < s.ScriptDone.Length && s.ScriptDone[_slot];
        string sig = $"{s.Id}|{_slot}|{string.Concat(s.BrainOk.Select(x => x ? '1' : '0'))}|{string.Concat((s.Prog.Slots ?? new()).Select(x => x != null && x.Script ? 'S' : 'P'))}|{s.ScriptOnly}|{s.Piloted}|{code.Loop}|{string.Join(";", code.Steps.Select(StepText))}|{at}|{done}|{ScriptLibrary.All().Count}|{_scriptCopied != null}";
        if (sig == _scriptSig) return;
        _scriptSig = sig;
        var box = _scriptBox;
        box.Children.Clear();
        TextBlock Note(string text, IBrush fg = null) { var t = Txt(text, 12, fg ?? _dim, wrap: true); t.MaxWidth = 440; t.HorizontalAlignment = HorizontalAlignment.Left; return t; }
        box.Children.Add(Txt("MECHA BRAINS AND SCRIPTS", 14, bold: true));
        if (n == 0)
        {
            box.Children.Add(Note("No Mecha Brain on it. Place one (build menu: Automation > Mecha Brain). Each brain runs either the mech's program (the switches on the left) or a script of its own: a list of steps."));
            return;
        }
        var brains = new WrapPanel();
        for (int i = 0; i < n; i++)
        {
            int to = i;
            bool isScript = s.Prog.Slots != null && i < s.Prog.Slots.Count && s.Prog.Slots[i] != null && s.Prog.Slots[i].Script;
            var b = Btn($"Brain {i + 1}  ·  {(isScript ? "script" : "program")}{(s.BrainOk[i] ? "" : "  (not working)")}", () => { _slot = to; _scriptSig = ""; _pend = null; });
            b.Background = i == _slot ? _btnOn : _btn;
            brains.Children.Add(b);
        }
        box.Children.Add(brains);
        int mech = s.Id, slot = _slot;
        var pb = Btn("Runs: the program", () => { Send(() => GridNpc.ProgBrainMode(mech, slot, false)); _scriptSig = ""; });
        var sb = Btn("Runs: a script", () => { Send(() => GridNpc.ProgBrainMode(mech, slot, true)); _scriptSig = ""; });
        pb.Background = script ? _btn : _btnOn; sb.Background = script ? _btnOn : _btn;
        box.Children.Add(Row(pb, sb));
        box.Children.Add(Note(!s.BrainOk[_slot] ? "This brain isn't working (no power, switched off or damaged): it runs nothing until it does."
            : s.ScriptOnly ? "Only script brains work on it now: the mech's switches are the script's own. Its jobs are off until a step turns one on; its patrol points and gathering places are the program's."
            : script ? "A brain on \"program\" works on it too: the mech does what the program's switches say, and this script's switch steps are passed over. Its other steps (wait, play, stay, wait until) still run."
            : "This brain runs the mech's program: the switches on the left. Set it to a script to give it steps of its own.", s.BrainOk[_slot] ? null : _warn));
        if (!script) return;

        string head = code.Steps.Count == 0 ? "SCRIPT  ·  no steps yet"
            : s.Piloted ? "SCRIPT  ·  waiting (a pilot is in it)"
            : done ? "SCRIPT  ·  finished (it doesn't loop)"
            : $"SCRIPT  ·  at step {Math.Min(at + 1, code.Steps.Count)} of {code.Steps.Count}";
        box.Children.Add(Txt(head, 13, bold: true, top: 8));
        for (int j = 0; j < code.Steps.Count; j++)
        {
            int k = j; var st = code.Steps[j];
            var num = Txt($"{j + 1}.", 12, _dim); num.Width = 24;
            var text = Btn(StepText(st), () =>
            {
                // (a switch or stay: on / off; the others have nothing to toggle)
                if (st.Op is "set" or "stay") Edit(c => { if (k < c.Steps.Count) c.Steps[k].N = c.Steps[k].N > 0.5f ? 0f : 1f; });
            });
            text.Width = 250; text.Padding = new Thickness(6, 2); ((TextBlock)text.Child).FontSize = 12; ((TextBlock)text.Child).HorizontalAlignment = HorizontalAlignment.Left;
            ((TextBlock)text.Child).TextTrimming = TextTrimming.CharacterEllipsis;
            text.Background = !done && !s.Piloted && j == at ? _btnOn : _btn;
            var row = Row(num, text);
            var (by, lo, hi) = StepRange(st);
            if (by > 0f)
            {
                row.Children.Add(Mini("-", () => Edit(c => { if (k < c.Steps.Count) c.Steps[k].N = Math.Clamp(c.Steps[k].N - StepRange(c.Steps[k]).By, lo, hi); })));
                row.Children.Add(Mini("+", () => Edit(c => { if (k < c.Steps.Count) c.Steps[k].N = Math.Clamp(c.Steps[k].N + StepRange(c.Steps[k]).By, lo, hi); })));
            }
            if (j > 0) row.Children.Add(Mini("up", () => Edit(c => { if (k > 0 && k < c.Steps.Count) (c.Steps[k - 1], c.Steps[k]) = (c.Steps[k], c.Steps[k - 1]); })));
            row.Children.Add(Mini("x", () => Edit(c => { if (k < c.Steps.Count) c.Steps.RemoveAt(k); })));
            box.Children.Add(row);
        }
        Border add = null;
        add = Btn("Add a step   v", () => AddStepMenu(add));
        var loop = Btn(code.Loop ? "Loop: on" : "Loop: off", () => Edit(c => c.Loop = !c.Loop));
        loop.Background = code.Loop ? _btnOn : _btn;
        box.Children.Add(Row(add, loop, Btn("Clear", () => Edit(c => c.Steps.Clear()))));
        box.Children.Add(Note("Steps run from the top; with Loop on it starts again after the last. Click a switch or stay step to flip it on or off; - and + change a step's number. Any change starts the script again from its first step."));

        box.Children.Add(Txt("SCRIPTS", 13, bold: true, top: 8));
        Border saved = null;
        saved = Btn($"Saved scripts ({ScriptLibrary.All().Count})   v", () => SavedScriptsMenu(saved));
        box.Children.Add(Row(Btn("Copy", () => { var v = _sel; if (v == null) return; _scriptCopied = CodeNow(v).Clone(); _scriptSig = ""; Say($"Script copied ({_scriptCopied.Steps.Count} step(s)). Pick another brain, or another mech, and press Paste."); }),
                             Btn("Paste", () => { var v = _sel; if (v == null) return; if (_scriptCopied == null) { Say("No script copied yet."); return; } Push(v, _scriptCopied.Clone()); Say("The copied script is this brain's now."); }),
                             Btn("Save as new", () => { var v = _sel; if (v == null) return; string name = ScriptLibrary.Save($"{v.Name} script", CodeNow(v), true); _scriptSig = ""; Say($"Saved as '{name}'. It is in Saved scripts: right click it there to rename it."); })));
        box.Children.Add(Row(saved));
    }
}
