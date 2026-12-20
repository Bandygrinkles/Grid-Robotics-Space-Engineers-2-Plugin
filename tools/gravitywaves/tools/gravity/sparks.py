"""The Gravity Wave Gun's sparks where its beam holds (Gravity Waves): a harmless "spark round" the gun's script fires
into the grip, so the game plays the hand welder's sparks there. Mod scripts can't spawn particle effects (that code is
in assemblies they can't use), but they can fire the game's projectiles, and the game plays a projectile's impact
effect itself, from content (seen in game).

write_sparks(put_doc, S) writes, into the gun's assets folder:
- GravitySparks_Weld: the hand welder's own contact sparks (the game's Welder_Contact_ParticleEffect: its five emitters,
  core flash, sparks, secondary sparks, small 360 sparks, smoke) as a one-shot: not looping, each emitter emitting for
  one spark round's interval, so rounds fired that often add up to the welder's steady stream. The welder's sparks
  spray along its up, which the game turns out of the hit surface for an impact;
- GravitySparks_WeldEmitter0-4: copies of those five emitters, the same but for AlwaysVisibleInFirstPersonView off (the
  game's are drawn over everything in first person, so the sparks showed through the grid);
- GravitySparks_WeldLight0: the welder's flickering light, copied to live one burst (the game refuses an effect whose
  light outlives it, and then loads no world at all);
- GravitySparks_AudioVisualEffect: the impact wrapper the game's projectile visuals ask for (the sparks, no sound,
  facing out of the hit surface);
- GravitySparks_Visuals: no tracer; every material group the game's rifle round knows plays the sparks (a group left
  out would fall back to the game's default bullet impact, with its sound);
- GravitySparks_Round: a hitscan round with no damage, push, decal, voxel cut or noise, 200 m reach, these visuals.
Each particle effect is first checked as the game checks it at load (validate_effect).
"""
import copy
import json
from pathlib import Path

from gwtools import Fail

EMIT_FOR = 0.12   # s: each emitter's emission (the script fires a round this often)
LAST_FOR = 0.6   # s: a burst's whole life (its sparks live on after the emission)
# the game's welder contact sparks and its light, in the Mod SDK's copy of the game's content
WELDER = ("System", "Particles", "Tools and Weapons", "Welder", "WelderContact")
WELDER_EFFECT = "Welder_Contact_ParticleEffect.def"
LIGHT_FILES = {"76b127b3-3a0a-4690-90ec-b341e63a266a": "ParticleLight_Welder_Contact.def"}
# the material effect groups the game's rifle round lists (Rifle/ProjectileRifle_VisualsDefinition.def): grids
# (a6ec4448), voxels (44ac27b1), characters (77b8800a) and the rest
MATERIAL_GROUPS = [
    "a6ec4448-db7e-4446-8a28-7ace385919bd", "44ac27b1-7c39-4a2b-bc71-6a31b80db2c1", "cb39081f-c52d-4a0e-ae5f-106e218f76eb",
    "39c1cfce-31fa-4503-b99a-50511d73ab64", "d7459919-32b7-4bb1-bcc0-9ba1a94d7bca", "d14e99db-54fc-411a-91f9-3d3db7212c76",
    "2a32e418-fe92-43bd-9379-15e346f2d49d", "e2431cdd-c4d1-4455-a303-06fde11a922c", "56dd2b0b-15d2-479f-a33e-f49129afe00a",
    "b0daa08e-c571-4d3f-bdc6-7b25dcc5baea", "a052bbc9-5465-4e12-8781-7d4105dec352", "77b8800a-2b36-4dd5-b821-578fb4dde07d",
    "bdcb6026-d19e-49ba-a98c-9a51c2cb5d21", "ef4babe2-f6c6-4446-8318-f818528b065b", "79499795-d863-4b42-8ba4-535848247fd8",
]
RIFLE_ICON = "{G}41bd3d9e-f614-4bc5-9a42-f239c45032a3"
RIFLE_ICON_HIGHLIGHT = "{G}2ae6b95c-8ddc-4738-a4dd-2921d3ce3daa"


def validate_effect(effect: dict, lights: list, emitters: dict):
    """The game's own checks of a particle effect (VRage.Render's ParticleEffectDefinitionValidation and
    ParticleLightDefinitionValidation, read), made here before building: a failed one stops every world loading, and
    the Mod SDK's builder doesn't run them. emitters: each emitter definition's id -> its definition's $Value (for
    IsParameterDriven)."""
    problems = []
    duration = effect.get("EffectDuration", 0)
    driven = bool(effect.get("IsParameterDriven", False))
    if duration <= 0:
        problems.append("Effect duration should always be positive")
    if effect.get("EffectMaxDistance", 0) <= 0:
        problems.append("Effect max distance should always be positive")
    longest = 0.0
    for e in effect.get("ParticleEmitters") or []:
        p = e["Value"]["Parameters"]
        if p.get("EmitterStartTime", 0) < 0:
            problems.append("Emitter start time should always be positive")
        if p.get("EmitterLifeTime", 0) <= 0:
            problems.append("Emitter duration should always be positive")
        if p.get("GlobalScaleFactor", 0) <= 0:
            problems.append("Emitter scale factor should always be positive")
        longest = max(longest, p.get("EmitterStartTime", 0) + p.get("EmitterLifeTime", 0))
        emitter = emitters.get(e["Value"]["Definition"])
        if emitter is None:
            problems.append(f"emitter {e['Value']['Definition']} not found to check")
        elif bool((emitter.get("EmissionParameters") or {}).get("IsParameterDriven", False)) != driven:
            problems.append(f"Emitter {e['Value']['Definition']} and the effect must agree on IsParameterDriven")
    if duration < longest:
        problems.append(f"Emitters duration cannot exceed the duration of the effect ({longest} > {duration})")
    lit = 0.0
    for light in lights:
        if light.get("LifeTime", 0) <= 0:
            problems.append("Light duration should always be strictly positive")
        if light.get("StartTime", 0) < 0 or light.get("StartTimeVariance", 0) < 0 or light.get("LifeTimeVariance", 0) < 0:
            problems.append("Light start time, start time variance and duration variance should always be positive")
        lit = max(lit, light.get("StartTime", 0) + light.get("StartTimeVariance", 0) + light.get("LifeTime", 0) + light.get("LifeTimeVariance", 0))
    if duration < lit:
        problems.append(f"Lights duration cannot exceed the duration of the effect ({lit} > {duration})")
    if problems:
        raise Fail("a particle effect would fail the game's checks (and stop worlds loading): " + "; ".join(problems))


def write_sparks(vanilla: Path, put_doc, S) -> dict:
    """Writes the sparks (above) with put_doc(name, doc, guid); S(part) makes the gun's ids. Returns their ids."""
    welder_dir = vanilla.joinpath(*WELDER)
    welder = json.loads((welder_dir / WELDER_EFFECT).read_text(encoding="utf-8"))
    emitters = {}
    for f in welder_dir.glob("*.def"):
        doc = json.loads(f.read_text(encoding="utf-8"))
        if doc.get("$Type", "").endswith("ParticleEmitterDefinitionObjectBuilder"):
            emitters[doc["$Value"]["Guid"]] = doc["$Value"]
    ids = {"Effect": S("sparks:Weld"), "AV": S("sparks:AudioVisualEffect"), "Visuals": S("sparks:Visuals"), "Round": S("sparks:Round")}
    weld = copy.deepcopy(welder["$Value"])
    weld.update({"Guid": ids["Effect"], "IsLooping": False, "EffectDuration": LAST_FOR})
    for i, e in enumerate(weld["ParticleEmitters"]):
        e["Key"] = S(f"sparks:Weld:emitter{i}")   # (its own keys)
        e["Value"]["Parameters"]["EmitterLifeTime"] = EMIT_FOR
        # its own copy of the game's emitter, not drawn over everything in first person: the welder's emitters are
        # AlwaysVisibleInFirstPersonView (the particle shader then squashes their depth to the camera, as the hands' and
        # the tool's, so the welder's sparks show over its own model), and the sparks showed through the held grid
        game = emitters.get(e["Value"]["Definition"])
        if game is None:
            raise Fail(f"the welder's emitter {e['Value']['Definition']} isn't in its folder")
        own = copy.deepcopy(game)
        own["Guid"] = S(f"sparks:WeldEmitter{i}")
        flags = own.get("EmitterFlags")
        if not isinstance(flags, dict) or "AlwaysVisibleInFirstPersonView" not in flags:
            raise Fail(f"the welder's emitter {game['Guid']} has no AlwaysVisibleInFirstPersonView flag to turn off")
        flags["AlwaysVisibleInFirstPersonView"] = False
        source = next(f for f in welder_dir.glob("ParticleEmitter_*.def")
                      if json.loads(f.read_text(encoding="utf-8"))["$Value"]["Guid"] == game["Guid"])
        doc = json.loads(source.read_text(encoding="utf-8"))
        put_doc(f"GravitySparks_WeldEmitter{i}.def", {"$Bundles": doc["$Bundles"], "$Type": doc["$Type"], "$Value": own}, own["Guid"])
        emitters[own["Guid"]] = own
        e["Value"]["Definition"] = own["Guid"]
    lights = []
    for i, light in enumerate(weld.get("ParticleLight") or []):
        if light["Value"] not in LIGHT_FILES:
            raise Fail(f"the welder's light {light['Value']} isn't the one it was")
        own = json.loads((welder_dir / LIGHT_FILES[light["Value"]]).read_text(encoding="utf-8"))
        own["$Value"].update({"Guid": S(f"sparks:WeldLight{i}"), "LifeTime": EMIT_FOR, "LifeTimeVariance": 0, "StartTime": 0})
        put_doc(f"GravitySparks_WeldLight{i}.def", own, own["$Value"]["Guid"])
        light["Key"] = S(f"sparks:Weld:light{i}")
        light["Value"] = own["$Value"]["Guid"]
        lights.append(own["$Value"])
    validate_effect(weld, lights, emitters)
    put_doc("GravitySparks_Weld.def", {"$Bundles": welder["$Bundles"], "$Type": welder["$Type"], "$Value": weld}, ids["Effect"])
    put_doc("GravitySparks_AudioVisualEffect.def",
            {"$Bundles": {"System.Runtime": "1.0.0.0", "VRage": "4.0.0.3169"},
             "$Type": "VRage:Keen.VRage.Game.Client.Effects.Definitions.AudioVisualEffectDefinitionObjectBuilder",
             "$Value": {"Guid": ids["AV"], "ParticleEffectDefinition": ids["Effect"], "ProjectileHitOrientation": "HitNormal"}},
            ids["AV"])
    put_doc("GravitySparks_Visuals.def",
            {"$Bundles": {"Game2": "4.0.0.3169", "System.Runtime": "1.0.0.0", "VRage": "4.0.0.3169"},
             "$Type": "Game2:Keen.Game2.Client.GameSystems.ProjectileSystems.ProjectileVisualsDefinitionObjectBuilder",
             "$Value": {"Guid": ids["Visuals"], "TracerEffect": None, "TracerVelocityMultiplier": 1,
                        "ImpactMaterialEffectList": {g: ids["AV"] for g in MATERIAL_GROUPS}, "CriticalImpactMaterialEffectList": {},
                        "ImpactScale": 0, "RespectProjectileAreaEffectsRadius": False}},
            ids["Visuals"])
    put_doc("GravitySparks_Round.def",
            {"$Bundles": {"Game2": "4.0.0.3169", "System.Runtime": "1.0.0.0", "VRage": "4.0.0.3169"},
             "$Type": "Game2:Keen.Game2.Simulation.GameSystems.ProjectileSystems.HitscanProjectileDefinitionObjectBuilder",
             "$Value": {"Guid": ids["Round"], "AmmoIcon": RIFLE_ICON, "AmmoHighlightIcon": RIFLE_ICON_HIGHLIGHT, "Range": 200,
                        "DamageTypeToDamage": {}, "MaximumVoxelHardnessAffected": 0, "Integrity": 0, "DefaultDecal": None,
                        "DeformationCoefficient": 0, "AreaEffectsRadius": 0, "Visuals": ids["Visuals"],
                        "GunshotStimulusIntensityMultiplier": 0, "GunshotStimulusRadiusMultiplier": 0,
                        "ImpactStimulusIntensityMultiplier": 0, "ImpactStimulusRadiusMultiplier": 0, "Impulse": 0}},
            ids["Round"])
    return ids
