﻿using System;
using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using HarmonyLib;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.Tools;
using Keen.VRage.AI.BehaviorTree.Components;
using Keen.VRage.Game.Components.Animations;
using Keen.VRage.Library.Utils;
using GridRobotics.Core;

namespace GridRobotics.Game;

/// <summary>
/// NPCs hold, aim, walk and fire with any hand gun as with the game's own. The NPC animation graph
/// (Characters/Shared/AnimationControllers/NPC_Controller.def) picks its states, walking too, by the held tool's name
/// ("EquippedHandTool" on the character's animation blackboard, ToolComponentDefinition.Name) compared with "HandRifle",
/// "HandRocketLauncher" and "HandGrenade" only. A mod gun keeps its own name ("HandTeslaGun", "HandPlasmaCannon"; Future
/// Tech adds its poses to the player's graph only, by its controller overrides), so the NPC's graph matched nothing and
/// stood in its bind pose. Each time a tool name is put on an NPC's blackboard (a character with a behaviour tree), a
/// gun's other name is put as the pose it fits: HandRocketLauncher for a launcher or cannon by its name, HandRifle for
/// any other gun. Players keep their tools' own names. (The first try patched the blackboard's private tool hook and
/// read its tool wrongly, so it never ran; this is the blackboard's own public setter, in another assembly, which every
/// change goes through.)
/// </summary>
[Feature(Features.GridNpcs)]
[HarmonyPatch(typeof(AnimationBlackboardComponent), nameof(AnimationBlackboardComponent.ChangeString))]
static class NpcWeaponPosePatch
{
    static readonly StringId Key = StringId.Get("EquippedHandTool");
    static readonly StringId Rifle = StringId.Get("HandRifle"), Launcher = StringId.Get("HandRocketLauncher"), Grenade = StringId.Get("HandGrenade");
    static readonly Regex Heavy = new("rocket|launcher|cannon|bazooka|mortar|artillery|rpg", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly ConcurrentDictionary<string, bool> Logged = new();
    static bool _said;

    static void Prefix(AnimationBlackboardComponent __instance, StringId name, ref StringId value)
    {
        try
        {
            if (name != Key || value == Rifle || value == Launcher || value == Grenade) return;
            var who = __instance.Entity;
            if (who == null || who.TryGet<BehaviorTreeComponent>() == null) return;   // (a player: as the game does)
            string text = value.ToString() ?? "";
            // (empty hands ("HandEmpty", the game's EmptyHandToolName) and tools not held in the hands: as they are)
            if (!text.StartsWith("Hand", StringComparison.OrdinalIgnoreCase) || text.Equals("HandEmpty", StringComparison.OrdinalIgnoreCase)) return;
            // a tool in its hands that isn't a gun: left as it is
            var tool = who.TryGet<ToolsComponent>()?.CurrentTool;
            if (tool != null && tool.TryGet<GunToolComponent>() == null) return;
            var pose = Heavy.IsMatch(text) ? Launcher : Rifle;
            value = pose;
            if (!_said) { _said = true; ModLog.Write("npc weapons: NPCs holding guns their animations don't know are posed as with the rifle or the rocket launcher"); }
            if (Logged.TryAdd(text, true)) ModLog.Write($"npc weapons: an NPC holding '{text}' is posed as with {(pose == Launcher ? "the rocket launcher" : "the rifle")}");
        }
        catch (Exception e) { if (Logged.TryAdd("!error", true)) ModLog.Error("npc weapons: posing an NPC's gun", e); }
    }
}
