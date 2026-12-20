using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using Avalonia.Threading;
using Keen.Game2.Client.UI.HUD.Character;
using Keen.Game2.Client.UI.HUD.Notification;
using Keen.Game2.Client.UI.InGame;
using Keen.Game2.Client.UI.Library;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Localization;
using Keen.VRage.Library.Utils;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// The mod's notices on the game's own HUD: the notifications that pop up where the game's own warnings do (as its
/// "inventory full" does), with the game's own icons and colours, the way the game shows its NPCs' notices
/// (BehaviorTreeNotificationSessionComponent): a warning (its warning sign, in its error colour), an error (its cross),
/// news of the Orbital Relay (its antenna), something done (its success colour) or plain information (its "i").
/// <para>A notice is one line, and the game cuts a longer one off with "..." (HUDNotificationView: its text column is
/// at most 480 of the UI's units wide, no wrapping). So the mod's notices are short (the log has the details), and
/// one that would still be too long (a long grid name in it) is shown as two or more notices, split where it reads
/// best (Lines).</para>
/// </summary>
public static class Hud
{
    public enum Kind { Info, Done, Warning, Error, Relay, RelayLost }

    static readonly ConcurrentQueue<(string Text, Kind Kind)> Posted = new();

    /// <summary>From any thread (the server's too): shown on the client's next frame.</summary>
    public static void Post(string text, Kind kind = Kind.Info) => Posted.Enqueue((text, kind));

    /// <summary>Client frame: the notices posted since the last one.</summary>
    internal static void Tick()
    {
        while (Posted.TryDequeue(out var n)) Show(n.Text, n.Kind);
    }

    /// <summary>The world closed: nothing left to show.</summary>
    internal static void Clear() { while (Posted.TryDequeue(out _)) { } }

    /// <summary>How much fits on a notice's line, in thousandths of the font's height (Width). Measured on a notice the
    /// game cut off (at 2560 x 1440): about 23 500 of these. The mod keeps to 22 000, for the widths' guesswork.</summary>
    internal const int LineWidth = 22000;

    /// <summary>A text's width on the HUD, roughly: each letter's width in a plain sans-serif font like the game's
    /// (thousandths of the font's height).</summary>
    internal static int Width(string s)
    {
        int w = 0;
        foreach (char c in s)
            w += c switch
            {
                >= 'a' and <= 'z' => Lower[c - 'a'],
                >= 'A' and <= 'Z' => Upper[c - 'A'],
                >= '0' and <= '9' => 572,
                ' ' => 260,
                '\'' or ',' => 230,
                '.' or ':' or ';' or '!' or '|' => 268,
                '(' or ')' or '[' or ']' => 296,
                '-' => 322,
                '/' => 372,
                '?' => 429,
                '%' => 801,
                '…' => 800,
                _ => 600,
            };
        return w;
    }

    static readonly int[] Lower = { 561, 615, 480, 615, 564, 344, 615, 618, 258, 258, 534, 258, 935, 618, 605, 615, 615, 413, 479, 361, 618, 508, 786, 529, 510, 470 };
    static readonly int[] Upper = { 639, 648, 632, 729, 556, 516, 726, 739, 279, 267, 619, 524, 907, 763, 789, 603, 789, 623, 549, 553, 733, 603, 925, 579, 559, 566 };

    /// <summary>A notice's text as lines that each fit (LineWidth): as it is when it fits, else split where it reads
    /// best (after a colon, a full stop, a semicolon or a comma, before a bracket, else between two words), as late on
    /// each line as fits.</summary>
    internal static List<string> Lines(string text)
    {
        var lines = new List<string>();
        var rest = text.Trim();
        while (rest.Length > 0 && Width(rest) > LineWidth && lines.Count < 4)
        {
            int best = -1, bestRank = int.MaxValue;
            for (int i = 1; i < rest.Length - 1; i++)
            {
                if (rest[i] != ' ') continue;
                if (Width(rest[..i]) > LineWidth) break;
                char before = rest[i - 1], after = rest[i + 1];
                int rank = before is ':' or '.' or ';' ? 0 : before == ',' ? 1 : after == '(' ? 2 : 3;
                if (rank <= bestRank) { best = i; bestRank = rank; }
            }
            if (best < 0)   // (one word longer than a line: cut it)
            {
                int n = 1;
                while (n < rest.Length && Width(rest[..(n + 1)]) <= LineWidth) n++;
                best = n;
            }
            lines.Add(rest[..best].TrimEnd(' ', ','));
            rest = rest[best..].TrimStart();
        }
        if (rest.Length > 0) lines.Add(rest);
        return lines;
    }

    /// <summary>A grid's or ship's name as a notice quotes it: a long one shortened (the log has it whole).</summary>
    internal static string Name(string name, int max = 18)
    {
        name = (name ?? "").Trim();
        return name.Length <= max ? name : name[..(max - 1)].TrimEnd() + "…";
    }

    /// <summary>Client thread: a notice on the HUD now (the game's UI shows it on its own thread); a long one as two or
    /// more, one under another (Lines).</summary>
    public static void Show(string text, Kind kind = Kind.Info)
    {
        ModLog.Write($"hud ({kind}): {text}");
        var lines = Lines(text);
        if (lines.Count > 1) ModLog.Write($"hud: too long for one line, shown as {lines.Count} notices");
        foreach (var line in lines) ShowLine(line, kind);
    }

    static void ShowLine(string text, Kind kind)
    {
        try
        {
            var ui = World.Client?.TryGet<SessionInGameUISessionComponent>();
            if (ui == null) return;
            var defs = Singleton<DefinitionManager>.Instance;
            var icons = defs.GetConfiguration<IconsConfiguration>();
            var hud = defs.GetConfiguration<CharacterHUDConfiguration>();
            var (icon, type) = kind switch
            {
                Kind.Warning => (hud.SpeedometerWarningIcon, NotificationType.Error),
                Kind.Error => (icons.CrossIcon, NotificationType.Error),
                Kind.Relay => (hud.AntennaIcon, NotificationType.Info),
                Kind.RelayLost => (hud.AntennaIcon, NotificationType.Error),
                Kind.Done => (icons.InfoIcon, NotificationType.Success),
                _ => (icons.InfoIcon, NotificationType.Info),
            };
            var note = HudNotification.CreateTextNotification(icon, LocKey.FromString(text), NotificationPriority.Normal, type);
            Dispatcher.UIThread.Post(() =>
            {
                try { ui.ShowNotification(note); }
                catch (Exception e) { ModLog.Error("hud notice", e); }
            });
        }
        catch (Exception e) { ModLog.Error("hud notice", e); }
    }
}
