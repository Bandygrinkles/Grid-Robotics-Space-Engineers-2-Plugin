using System;
using System.Collections.Generic;
using System.Linq;
using Keen.VRage.Audio.EngineComponents;
using Keen.VRage.Core;
using Keen.VRage.Core.EngineComponents;
using Keen.VRage.Core.Game.GameSystems.Audio;
using Keen.VRage.Library.Mathematics;
using GridRobotics.Core;
using GridRobotics.Sheets;

namespace GridRobotics.Content;

/// <summary>
/// Plays the sounds sheet's rows as Space Engineers 2's own audio events (its FMOD banks), through the game's audio
/// engine. They go through the game's mixer, so the in-game volume options (master, effects, UI) apply to them.
/// The mod ships no sound files of its own.
/// </summary>
public static class Audio
{
    static AudioEngineComponent _engine;
    static readonly HashSet<string> Missing = new();
    static bool _checked;
    public static int Played;

    static AudioEngineComponent Engine => _engine ??= EngineComponent.TryGet<AudioEngineComponent>();

    /// <summary>The game's audio is up and every event the sounds sheet names exists in its banks.</summary>
    public static bool Ready
    {
        get
        {
            var e = Engine;
            if (e == null || !e.IsLoaded) return false;
            if (!_checked)
            {
                _checked = true;
                var known = new HashSet<string>(e.AudioEvents.Select(a => a.Path), StringComparer.OrdinalIgnoreCase);
                foreach (var row in Data.Sounds)
                    if (known.Count > 0 && !known.Contains(row.Event)) Missing.Add(row.Id);
                ModLog.Write($"game audio: {known.Count} events; sounds sheet: {Data.Sounds.Length - Missing.Count}/{Data.Sounds.Length} found" +
                             (Missing.Count > 0 ? " (missing: " + string.Join(", ", Missing) + ")" : ""));
            }
            return true;
        }
    }

    public static IReadOnlyCollection<string> MissingEvents => Missing;

    /// <summary>Plays a sounds-sheet row: positional rows at `at` in the world, the others as UI sounds.</summary>
    public static bool Play(string soundId, Vector3D? at = null)
    {
        try
        {
            if (!Ready) return false;
            var row = Data.Sounds.FirstOrDefault(s => s.Id == soundId);
            if (row == null || Missing.Contains(row.Id)) return false;
            var evt = new AudioEvent(row.Event, isVanilla: true);
            if (row.Positional && at.HasValue) Engine.Play(evt, new WorldTransform(at.Value), (float)row.Volume);
            else Engine.PlayOneShot(evt, (float)row.Volume);
            Played++;
            return true;
        }
        catch (Exception e) { ModLog.Error("sound " + soundId, e); return false; }
    }

    /// <summary>Starts a sounds-sheet row as a held sound: one the mod drives while it plays (its parameters, as the game's
    /// own engines drive theirs; a positional row's place, Place) and stops when done (Stop). Positional rows play at `at`
    /// (the game's 3D events, such as its ship sounds, need a place), the others as UI sounds. Null if it can't play.</summary>
    public static Keen.VRage.Audio.IAudioEventInstance Start(string soundId, Vector3D? at = null)
    {
        try
        {
            if (!Ready) return null;
            var row = Data.Sounds.FirstOrDefault(s => s.Id == soundId);
            if (row == null || Missing.Contains(row.Id)) return null;
            var evt = new AudioEvent(row.Event, isVanilla: true);
            Keen.VRage.Audio.IAudioEventInstance inst;
            if (row.Positional && at.HasValue)
            {
                var placed = Engine.CreateAudioEventInstance3D(evt);
                if (placed == null || placed.IsInvalid) return null;
                placed.UpdatePosition(at.Value);
                inst = placed;
            }
            else inst = Engine.CreateAudioEventInstance(evt);
            if (inst == null || inst.IsInvalid) return null;
            inst.SetVolume((float)row.Volume);
            inst.Play();
            Played++;
            return inst;
        }
        catch (Exception e) { ModLog.Error("sound " + soundId, e); return null; }
    }

    /// <summary>Moves a positional held sound (each frame, to follow something).</summary>
    public static void Place(Keen.VRage.Audio.IAudioEventInstance sound, Vector3D at)
    {
        if (sound is not Keen.VRage.Audio.IAudioEventInstance3D placed) return;
        try { placed.UpdatePosition(at); }
        catch (Exception e) { ModLog.Error("sound place", e); }
    }

    /// <summary>Sets one of a held sound's parameters (by its name in the game's audio project): false if it has none
    /// of that name.</summary>
    public static bool Set(Keen.VRage.Audio.IAudioEventInstance sound, string parameter, float value)
    {
        if (sound == null) return false;
        try { return sound.TrySetParameterFromString(parameter, value); }
        catch (Exception e) { ModLog.Error("sound parameter " + parameter, e); return false; }
    }

    /// <summary>Sets one of a held sound's labelled parameters (a named setting, such as a ship's thruster type): false if
    /// it has none of that name or label.</summary>
    public static bool SetLabel(Keen.VRage.Audio.IAudioEventInstance sound, string parameter, string label)
    {
        if (sound == null) return false;
        try { return sound.TrySetParameterLabel(parameter, label); }
        catch (Exception e) { ModLog.Error("sound parameter " + parameter, e); return false; }
    }

    /// <summary>Stops a held sound (fading out) and lets the game take it back.</summary>
    public static void Stop(Keen.VRage.Audio.IAudioEventInstance sound)
    {
        if (sound == null) return;
        try { sound.Stop(true); sound.MarkDisposeOnStop(); }
        catch (Exception e) { ModLog.Error("sound stop", e); }
    }
}
