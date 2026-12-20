#!/usr/bin/env python3
"""Writes the grid NPCs' reassembly effects (sdkmod/GridRobotics/Assets/AssemblyFx). The plugin draws them
(Game/AssemblyFx.cs) between the parts of a mech flying back together.

- AssemblyBoltShort, AssemblyBoltNear: L.A.S.E.R's Tesla lightning. Its CoilZagShort and CoilZagNear atlases (drawn by
  L.A.S.E.R's tools/tesla/coil/coilfx.py; copied here as TeslaZag*.png), its colours, frame rate and light curve. Each is
  a looping axis billboard (radius 0.5 m, so the aspect ratio the plugin sets is the length in m) along the effect's -Z,
  in its own space, with a thinner blue strand over it. The plugin strings a few of them between two points, kinked.
- AssemblySparks: the hand welder's contact sparks (the game's Welder_Contact_ParticleEffect, looping, with its light).
  Its five emitters are copied with AlwaysVisibleInFirstPersonView off (on, they show through grids in first person).

Usage:  python tools/assembly/make_assembly_fx.py [--sdk "<Space Engineers 2 - Mod SDK folder>"]
Then build with build.py.
"""
import argparse
import copy
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
from rmtools import ROOT, Fail, find_sdk, meta, put, read_json, run_main, stable_id, to_json  # noqa: E402

S = lambda name: stable_id("assembly:" + name)   # noqa: E731  (AssemblyFx.cs finds the effects by these)
HERE = Path(__file__).resolve().parent
PARTICLES = ("System", "Particles")
EMITTER_TEMPLATE = PARTICLES + ("Generic", "Smoke", "V1", "ParticleEmitter_Smoke_V1_Smoke_A.def")   # every field
EFFECT_TEMPLATE = PARTICLES + ("Generic", "Smoke", "V1", "SmokeLarge_V1_ParticleEffect.def")
TEXTURE_TEMPLATE = PARTICLES + ("Textures", "Monochrome", "Dot_C_Variant_A.comptex")   # monochrome texture settings
WELDER = PARTICLES + ("Tools and Weapons", "Welder", "WelderContact")
WELDER_EFFECT = "Welder_Contact_ParticleEffect.def"
LOOP = 2.0   # s: each bolt effect's loop

# the Tesla look (L.A.S.E.R tools/tesla/make_tesla_gun.py): its glow, its white-hot core, the bolts' pale blue between
COLOUR = (0.30, 0.55, 1.0)
CORE = (0.85, 0.92, 1.0)
PALE = tuple(round(0.55 * a + 0.45 * b, 4) for a, b in zip(COLOUR, CORE))
# the atlases: (source, frames across, half the streak's width in m: coilfx.STRETCHES)
ATLASES = {"Short": ("TeslaZagShort.png", 8, 0.13), "Near": ("TeslaZagNear.png", 8, 0.21)}
# a bolt's layers. Short lives, a frame of the atlas each (22 a second, from a random one): it flickers and changes shape,
# as the Tesla Coil's bolts do. Its light as the Tesla bolt's over its life (17, 7, 14, 3), here a few hundredths of a second
BOLT = dict(pps=26, life=0.075, life_var=0.035, fps=22, width=1.0, colour=PALE,
            alpha=[(0, 0), (0.12, 1), (0.6, 1), (1, 0)], emissivity=[(0, 16), (0.38, 8), (0.55, 13), (1, 4)])
STRAND = dict(pps=18, life=0.06, life_var=0.03, fps=28, width=0.6, colour=COLOUR,
              alpha=[(0, 0), (0.15, 1), (0.6, 0.9), (1, 0)], emissivity=[(0, 10), (0.38, 5), (0.55, 8), (1, 2)])


def validate_effect(effect: dict, lights: list, emitters: dict):
    """The game's own load checks of a particle effect (VRage.Render's ParticleEffectDefinitionValidation and
    ParticleLightDefinitionValidation, as Gravity Waves' tools/gravity/sparks.py has them): one that fails stops every
    world loading, and the Mod SDK's builder doesn't run them."""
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
        if p.get("EmitterStartTime", 0) < 0 or p.get("EmitterLifeTime", 0) <= 0 or p.get("GlobalScaleFactor", 0) <= 0:
            problems.append("emitter start, life or scale out of range")
        longest = max(longest, p.get("EmitterStartTime", 0) + p.get("EmitterLifeTime", 0))
        em = emitters.get(e["Value"]["Definition"])
        if em is None:
            problems.append(f"emitter {e['Value']['Definition']} not found to check")
        elif bool((em.get("EmissionParameters") or {}).get("IsParameterDriven", False)) != driven:
            problems.append(f"emitter {e['Value']['Definition']} and the effect must agree on IsParameterDriven")
        else:
            for name, tl in (em.get("TimeLines") or {}).items():
                keys = (tl.get("KeyFrames") or {}).get("_data") or []
                if not 1 <= len(keys) <= 8:
                    problems.append(f"{name}: {len(keys)} keys (1-8)")
                for k in keys:
                    inner = k["Value"]["Value"]
                    if isinstance(inner, dict) and "KeyFrames" in inner:
                        ik = inner["KeyFrames"]["_data"]
                        if not 1 <= len(ik) <= 4 or ik[0]["Value"]["Key"] != 0:
                            problems.append(f"{name}: a curve over life needs 1-4 keys, the first at 0")
    if duration < longest:
        problems.append(f"emitters outlast the effect ({longest} > {duration})")
    lit = 0.0
    for light in lights:
        if light.get("LifeTime", 0) <= 0:
            problems.append("a light's duration should be positive")
        lit = max(lit, light.get("StartTime", 0) + light.get("StartTimeVariance", 0) + light.get("LifeTime", 0) + light.get("LifeTimeVariance", 0))
    if duration < lit:
        problems.append(f"lights outlast the effect ({lit} > {duration})")
    if problems:
        raise Fail("a particle effect would fail the game's checks (and stop worlds loading): " + "; ".join(problems))


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--sdk", help="Space Engineers 2 - Mod SDK folder (default: found through Steam)")
    a = ap.parse_args()
    sdk = find_sdk(a.sdk)
    if not sdk:
        raise Fail("Mod SDK not found. Pass --sdk or set SE2_MODSDK.")
    vanilla = sdk / "GameData" / "Vanilla" / "Assets"
    if not vanilla.joinpath(*WELDER, WELDER_EFFECT).exists():
        raise Fail(f"Mod SDK game data not found under {sdk}")
    assets = ROOT / "sdkmod" / "GridRobotics" / "Assets" / "AssemblyFx"
    assets.mkdir(parents=True, exist_ok=True)
    meta(assets, S("Folder"))
    written = set()

    def put_doc(name, doc, guid):
        put(assets / name, to_json(doc))
        meta(assets / name, guid)
        written.update((name, name + ".meta"))

    def v4(*c):
        return dict(zip("XYZW", c))

    # ---- the atlases: the PNG and its texture settings (the game's soft dot's: monochrome)
    textures = {}
    for key, (source, _, _) in ATLASES.items():
        png = (HERE / source).read_bytes()
        name = f"AssemblyBolt{key}"
        path = assets / f"{name}.png"
        if not path.exists() or path.read_bytes() != png:
            path.write_bytes(png)
        meta(path, S(f"{key}:Image"))
        written.update((path.name, path.name + ".meta"))
        tex = read_json(vanilla.joinpath(*TEXTURE_TEMPLATE))
        sources = tex["$Value"]["PresetModel"]["TextureSourceModels"]
        if not sources or not str(sources[0].get("Texture", "")).startswith("{G}"):
            raise Fail("the game's soft dot texture isn't as it was (its comptex)")
        sources[0]["Texture"] = "{G}" + S(f"{key}:Image")
        put_doc(f"{name}.comptex", tex, S(f"{key}:Texture"))
        textures[key] = S(f"{key}:Texture")

    # ---- the bolts
    template = read_json(vanilla.joinpath(*EMITTER_TEMPLATE))
    tv = template["$Value"]
    want = {"AccelerationFactor", "ParticlesPerSecond", "ParticleLifeSpan", "EmitterSize", "EmitterShellThickness", "ConeAngle",
            "ConeInnerAngle", "LinearVelocity", "LinearVelocityVariance", "Color", "ScatteringIntensity", "Emissivity",
            "ParticleSize", "ParticleThickness", "Offset"}
    flags = {"EnableAxisOrientedBillboard", "EnableLocalSpaceSimulation", "AlwaysVisibleInFirstPersonView", "EnableExposureCompensation",
             "EnhanceVisibility", "EnableLighting"}
    if not want <= set(tv["TimeLines"]) or not flags <= set(tv["EmitterFlags"]) or "NumFramesInAtlas" not in tv["AnimationParameters"]:
        raise Fail("the game's particle emitters aren't as they were (" + "/".join(EMITTER_TEMPLATE) + ")")
    effect_template = read_json(vanilla.joinpath(*EFFECT_TEMPLATE))
    if set(effect_template["$Value"]["ParticleEmitters"][0]["Value"]["Parameters"]) != {
            "GlobalScaleFactor", "EmitterLifeTime", "EmitterStartTime", "GravityMultiplier", "WindMultiplier"}:
        raise Fail("the game's particle effects aren't as they were (" + "/".join(EFFECT_TEMPLATE) + ")")
    emitters = {}

    def emitter(key, layer, e, half, frames):
        doc = copy.deepcopy(template)
        v = doc["$Value"]
        p = f"Bolt{key}:{layer}"
        v["Guid"] = S(p)
        tl = v["TimeLines"]
        n = 0

        def frame(at, value):
            nonlocal n
            n += 1
            return {"Key": S(f"{p}:key:{n}"), "Value": {"Value": value, "Key": at}}

        def one(t, value):
            tl[t] = {"KeyFrames": {"_data": [frame(0, value)]}}

        def life(t, points):
            tl[t] = {"KeyFrames": {"_data": [frame(0, {"KeyFrames": {"_data": [frame(at, value) for at, value in points]}})]}}
        one("ParticlesPerSecond", e["pps"])
        one("ParticleLifeSpan", e["life"])
        one("EmitterSize", v4(0, 0, 0))
        one("EmitterShellThickness", 1)
        one("ConeAngle", 0)
        one("ConeInnerAngle", 0)
        one("LinearVelocity", 0)
        one("LinearVelocityVariance", 0)
        one("Offset", v4(0, 0, 0))
        life("AccelerationFactor", [(0, 0), (1, 0)])
        life("ScatteringIntensity", [(0, 0), (1, 0)])
        life("Color", [(at, v4(*e["colour"], alpha)) for at, alpha in e["alpha"]])
        life("Emissivity", e["emissivity"])
        life("ParticleSize", [(0, 0.5), (1, 0.5)])
        # (an axis billboard is 2 x radius x thickness wide: the streak the atlas was drawn for, or a share of it)
        width = round(2 * half * e["width"], 4)
        life("ParticleThickness", [(0, width), (1, width)])
        # its light what's seen in any light (exposure compensation) and its lighting flag, as the Tesla bolts' have them;
        # never drawn over things in first person
        on = {"EnableAxisOrientedBillboard", "EnableLocalSpaceSimulation", "EnableExposureCompensation", "EnableLighting"}
        v["EmitterFlags"] = {k: k in on for k in v["EmitterFlags"]}
        v["EmissionParameters"].update({"ParticleBurst": 0, "ParticleLifeSpanVariance": e["life_var"], "Direction": v4(0, 0, -1),
                                        "AngularVelocity": 0, "AngularVelocityVariance": 0,
                                        "RotationAngle": v4(0, 0, 0), "RotationAngleVariance": v4(0, 0, 0)})
        v["EmissionParameters"].pop("IsParameterDriven", None)
        v["SimulationParameters"].update({"Bounciness": 0, "AngularVelocityCollisionMultiplier": 0, "CollisionCountToKill": 0,
                                          "EmitterMotionInheritance": 1})
        # (soft 0: it touches the parts at both ends; what of it is within half a metre of the camera fades)
        v["RenderingParameters"].update({"AmbientMultiplier": 10, "HueColorVariance": 0, "SaturationColorVariance": 0,
                                         "ValueColorVariance": 0, "SoftParticleDistanceScale": 0, "ShadowParticleAlphaMultiplier": 0,
                                         "StreakMultiplier": 0, "OITWeightFactor": 1.1, "CameraSoftRadius": 0.5, "CameraBias": 0,
                                         "ParticleSizeVariance": 0, "DistanceScalingFactor": 0, "MaxDistanceScale": 1})
        anim = v["AnimationParameters"]
        for k in ("FlowMapTexture", "FlowMapStrength"):
            anim.pop(k, None)
        anim.update({"NumFramesInAtlas": {"X": frames, "Y": 1}, "FirstFrameIndex": 0, "NumFramesInAnimation": frames,
                     "AnimationFramerate": e["fps"], "AnimationStartTimeVariance": round(frames / e["fps"], 6),
                     "AtlasTexture": "{G}" + textures[key], "TextureIsMonochromatic": True, "TextureIsAdditive": True})
        put_doc(f"AssemblyBolt{key}_{layer}.def", doc, v["Guid"])
        emitters[v["Guid"]] = v
        return v["Guid"]

    for key, (_, frames, half) in ATLASES.items():
        doc = copy.deepcopy(effect_template)
        v = doc["$Value"]
        v.update({"Guid": S(f"Bolt{key}:Effect"), "EffectDuration": LOOP, "EffectDurationVariation": 0, "EffectMaxDistance": 300,
                  "IsLooping": True, "IsParameterDriven": False, "ParticleAudio": None, "ParticleLight": []})
        v["ParticleEmitters"] = [{"Key": S(f"Bolt{key}:Effect:{layer}"),
                                  "Value": {"Definition": emitter(key, layer, e, half, frames),
                                            "Parameters": {"GlobalScaleFactor": 1, "EmitterLifeTime": LOOP, "EmitterStartTime": 0,
                                                           "GravityMultiplier": 0, "WindMultiplier": 0}}}
                                 for layer, e in (("Bolt", BOLT), ("Strand", STRAND))]
        validate_effect(v, [], emitters)
        put_doc(f"AssemblyBolt{key}.def", doc, v["Guid"])

    # ---- the welder's sparks: the game's effect and light as they are, its emitters copied with the first-person flag off
    welder_dir = vanilla.joinpath(*WELDER)
    welder = read_json(welder_dir / WELDER_EFFECT)
    game = {}
    for f in sorted(welder_dir.glob("ParticleEmitter_*.def")):
        doc = read_json(f)
        game[doc["$Value"]["Guid"]] = doc
    sparks = copy.deepcopy(welder["$Value"])
    sparks["Guid"] = S("Sparks:Effect")
    for i, e in enumerate(sparks["ParticleEmitters"]):
        e["Key"] = S(f"Sparks:Effect:emitter{i}")
        src = game.get(e["Value"]["Definition"])
        if src is None:
            raise Fail(f"the welder's emitter {e['Value']['Definition']} isn't in its folder any more")
        own = copy.deepcopy(src)
        ov = own["$Value"]
        ov["Guid"] = S(f"Sparks:Emitter{i}")
        if "AlwaysVisibleInFirstPersonView" not in (ov.get("EmitterFlags") or {}):
            raise Fail(f"the welder's emitter {src['$Value']['Guid']} has no AlwaysVisibleInFirstPersonView flag to turn off")
        ov["EmitterFlags"]["AlwaysVisibleInFirstPersonView"] = False
        put_doc(f"AssemblySparks_Emitter{i}.def", own, ov["Guid"])
        emitters[ov["Guid"]] = ov
        e["Value"]["Definition"] = ov["Guid"]
    lights = []
    for i, light in enumerate(sparks.get("ParticleLight") or []):
        light["Key"] = S(f"Sparks:Effect:light{i}")
        f = welder_dir / "ParticleLight_Welder_Contact.def"
        lv = read_json(f)["$Value"]
        if lv["Guid"] != light["Value"]:
            raise Fail(f"the welder's light {light['Value']} isn't the one it was")
        lights.append(lv)
    validate_effect(sparks, lights, emitters)
    put_doc("AssemblySparks.def", {"$Bundles": welder["$Bundles"], "$Type": welder["$Type"], "$Value": sparks}, sparks["Guid"])

    # nothing left over from an older run
    for f in assets.iterdir():
        if f.is_file() and f.name not in written:
            f.unlink()
            print(f"removed {f.name}")
    print(f"Wrote {len(written) // 2} files to {assets}")
    for key in ATLASES:
        print(f"  AssemblyBolt{key}: {S(f'Bolt{key}:Effect')}")
    print(f"  AssemblySparks: {S('Sparks:Effect')}")


if __name__ == "__main__":
    run_main(main)
