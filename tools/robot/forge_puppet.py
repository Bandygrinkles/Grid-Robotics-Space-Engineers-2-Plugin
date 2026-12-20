"""Blender: the grid mechs' invisible NPC body (sdkmod/GridRobotics/Assets/Puppet: Puppet.fbx, _LOD1, _LOD2).

The puppet is the NPC character a grid mech's body is built over: it walks, aims and takes hits as an NPC, and is never
seen. It is the Mod SDK's example character's skeleton (ExampleMod1/CharacterModel/ModdingGuideCharacter*.fbx: the
engineer's bones, which the game's animations drive) carrying six meshes in the puppet's six materials (Puppet.model's;
named Robot1_*, as the robot its design began from named them), each a speck at its feet weighted to its root bone, so
there is nothing to see. Nothing of the example character but its skeleton is kept, and the SDK is read where it is
installed.

Usage:  blender --background --factory-startup --python tools/robot/forge_puppet.py -- [<out folder>] [--sdk "<Mod SDK folder>"]
(default: sdkmod/GridRobotics/Assets/Puppet). Then python build.py.
"""
import os
import sys

import bpy

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(os.path.dirname(HERE))
argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
SDK_ARG = None
if "--sdk" in argv:
    i = argv.index("--sdk")
    SDK_ARG = argv[i + 1]
    del argv[i:i + 2]
OUT = os.path.abspath(argv[0]) if argv else os.path.join(ROOT, "sdkmod", "GridRobotics", "Assets", "Puppet")

PARTS = ["Accent", "Frame", "Glass", "Glow", "Joint", "Plate"]   # the materials Puppet.model gives a mesh each
LEVELS = ["", "_LOD1", "_LOD2"]
SPECK = 0.001   # (each mesh one triangle this big, in the skeleton's own units: nothing to see)


def find_sdk():
    for c in (SDK_ARG, os.environ.get("SE2_MODSDK")):
        if c and os.path.isdir(c):
            return c
    try:   # (the tools' own search: a modding copy, or the Steam libraries)
        sys.path.insert(0, os.path.dirname(HERE))
        from rmtools import find_sdk as tools_find_sdk
        p = tools_find_sdk(None)
        if p and os.path.isdir(str(p)):
            return str(p)
    except Exception:
        pass
    raise SystemExit("forge_puppet: the Space Engineers 2 Mod SDK wasn't found: pass --sdk <its folder>")


def forge(sdk, level, index):
    bpy.ops.wm.read_factory_settings(use_empty=True)
    # (the first level's skeleton for every level: one skeleton, as the game's animations know it)
    src = os.path.join(sdk, "ExampleMod1", "CharacterModel", "ModdingGuideCharacter.fbx")
    if not os.path.isfile(src):
        raise SystemExit(f"forge_puppet: the Mod SDK has no {src}")
    bpy.ops.import_scene.fbx(filepath=src)
    arm = next((o for o in bpy.data.objects if o.type == "ARMATURE"), None)
    if arm is None:
        raise SystemExit(f"forge_puppet: no skeleton in {src}")
    # its skeleton only: every mesh of the character goes (and with them its materials)
    for o in list(bpy.data.objects):
        if o.type == "MESH":
            bpy.data.objects.remove(o, do_unlink=True)
    for m in list(bpy.data.meshes):
        bpy.data.meshes.remove(m)
    for m in list(bpy.data.materials):
        bpy.data.materials.remove(m)
    # (every level's file carries the first level's marker, as the puppet's always have)
    for o in bpy.data.objects:
        if o.type == "EMPTY" and o.name.startswith("LOD"):
            o.name = "LOD0"
    root = "Root_M" if "Root_M" in arm.data.bones else arm.data.bones[0].name
    for part in PARTS:
        name = f"Robot1{part}_LOD{index}"
        me = bpy.data.meshes.new(name)
        me.from_pydata([(0.0, 0.0, 0.0), (SPECK, 0.0, 0.0), (0.0, SPECK, 0.0)], [], [(0, 1, 2)])
        uv = me.uv_layers.new(name="UVMap")
        for k, loop in enumerate(uv.data):
            loop.uv = ((0.0, 0.0), (1.0, 0.0), (0.0, 1.0))[k % 3]
        me.materials.append(bpy.data.materials.new(f"Robot1_{part}"))
        ob = bpy.data.objects.new(name, me)
        bpy.context.scene.collection.objects.link(ob)
        ob.parent = arm
        group = ob.vertex_groups.new(name=root)
        group.add([0, 1, 2], 1.0, "REPLACE")
        mod = ob.modifiers.new("Armature", "ARMATURE")
        mod.object = arm
    path = os.path.join(OUT, f"Puppet{level}.fbx")
    bpy.ops.export_scene.fbx(filepath=path, use_selection=False, object_types={"ARMATURE", "MESH", "EMPTY"},
                             mesh_smooth_type="FACE", use_tspace=True, path_mode="STRIP", use_triangles=True,
                             add_leaf_bones=False, bake_anim=False, use_armature_deform_only=False)
    print(f"forge_puppet: {path} ({len(arm.data.bones)} bones, {len(PARTS)} meshes)")


sdk = find_sdk()
os.makedirs(OUT, exist_ok=True)
for index, level in enumerate(LEVELS):
    forge(sdk, level, index)
