# -*- coding: utf-8 -*-
"""Export normalized battleship to editable .blend (outside Unity) and Unity-ready .fbx."""
import bpy, os
from mathutils import Vector

BASE = r"D:\清华课程\大一上\NLP\project\art-source\border-recon\models\battleship\multiview_hy31"
MODEL = os.path.join(BASE, "battleship_hy31_norm.glb")
BLEND = os.path.join(os.path.dirname(BASE), "battleship_norm.blend")
UNITY_ART = r"D:\清华课程\大一上\NLP\project\game\Assets\Game\Art\Battle"
FBX = os.path.join(UNITY_ART, "Battleship.fbx")
os.makedirs(UNITY_ART, exist_ok=True)

bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.gltf(filepath=MODEL)
objs = [o for o in bpy.context.scene.objects if o.type == "MESH"]
pts = [o.matrix_world @ v.co for o in objs for v in o.data.vertices]
lo = tuple(round(min(p[i] for p in pts), 4) for i in range(3))
hi = tuple(round(max(p[i] for p in pts), 4) for i in range(3))
print("SRC_BOUNDS", lo, hi, "EXT", tuple(round(hi[i]-lo[i], 4) for i in range(3)))

# editable source (Blender scene, original orientation preserved)
bpy.ops.wm.save_as_mainfile(filepath=BLEND)
print("BLEND_SAVED", BLEND)

# Unity FBX: Blender(-Y forward, Z up) -> Unity(+Z forward, Y up)
# model bow = -Y in Blender world -> maps to Unity +Z, matching ShipView convention.
bpy.ops.object.select_all(action="DESELECT")
for o in objs:
    o.select_set(True)
bpy.context.view_layer.objects.active = objs[0]
bpy.ops.export_scene.fbx(
    filepath=FBX,
    use_selection=True,
    object_types={"MESH"},
    axis_forward="-Z",
    axis_up="Y",
    apply_unit_scale=True,
    global_scale=1.0,
    bake_space_transform=False,
    use_mesh_modifiers=True,
    mesh_smooth_type="FACE",
    use_tspace=True,
    add_leaf_bones=False,
    path_mode="AUTO",
    embed_textures=False,
)
print("FBX_SAVED", FBX)

# verify by re-importing the fbx into a clean scene
bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.fbx(filepath=FBX)
objs = [o for o in bpy.context.scene.objects if o.type == "MESH"]
pts = [o.matrix_world @ v.co for o in objs for v in o.data.vertices]
lo = tuple(round(min(p[i] for p in pts), 4) for i in range(3))
hi = tuple(round(max(p[i] for p in pts), 4) for i in range(3))
print("FBX_REIMPORT_BOUNDS", lo, hi, "EXT", tuple(round(hi[i]-lo[i], 4) for i in range(3)))
# bow direction probe: find max |Y| extent object tip vs stern via vertex cluster (informational)
print("DONE")
