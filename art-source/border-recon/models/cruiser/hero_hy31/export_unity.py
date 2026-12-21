# -*- coding: utf-8 -*-
"""Export normalized cruiser (normals fixed) to editable .blend and Unity-ready .fbx.

Axis reasoning:
  cruiser_hero_norm.glb is in Unity convention already: bow=-Z, up=+Y, length=Z,
  bbox X1.55 x Y1.75 x Z6.0. ShipView expects bow=+Z, up=+Y in Unity.
  Blender FBX export uses axis_forward='-Z', axis_up='Y', which maps Blender -Y -> Unity +Z
  and Blender +Z -> Unity +Y. So inside Blender we need bow=-Y, up=+Z, length=Y.
  Apply pure rotation R (det=+1, keeps normals outward): (x,y,z) -> (-x, z, y).
    old bow -Z -> new -Y  (Blender forward) -> Unity +Z  OK
    old up  +Y -> new +Z  (Blender up)      -> Unity +Y  OK
  Net Unity bbox stays X1.55 x Y1.75 x Z6.0.
"""
import bpy, os
from mathutils import Vector, Matrix

BASE = r"D:\清华课程\大一上\NLP\project\art-source\border-recon\models\cruiser\hero_hy31"
MODEL = os.path.join(BASE, "cruiser_hero_norm.glb")
BLEND = r"D:\清华课程\大一上\NLP\project\art-source\border-recon\models\cruiser\cruiser_norm.blend"
UNITY_ART = r"D:\清华课程\大一上\NLP\project\game\Assets\Game\Art\Battle"
FBX = os.path.join(UNITY_ART, "Cruiser.fbx")
os.makedirs(UNITY_ART, exist_ok=True)

bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.gltf(filepath=MODEL)
objs = [o for o in bpy.context.scene.objects if o.type == "MESH"]


def stats(tag):
    pts = [o.matrix_world @ v.co for o in objs for v in o.data.vertices]
    lo = tuple(round(min(p[i] for p in pts), 4) for i in range(3))
    hi = tuple(round(max(p[i] for p in pts), 4) for i in range(3))
    print(tag, "LO", lo, "HI", hi, "EXT", tuple(round(hi[i]-lo[i], 4) for i in range(3)))


stats("SRC")  # expect X1.55 Y1.75 Z6.0

# pure rotation R: (x,y,z)->(-x, z, y), det=+1 (no normal flip)
R = Matrix(((-1, 0, 0, 0),
            (0, 0, 1, 0),
            (0, 1, 0, 0),
            (0, 0, 0, 1)))
for o in objs:
    o.matrix_world = R @ o.matrix_world
bpy.ops.object.select_all(action="DESELECT")
for o in objs:
    o.select_set(True)
bpy.context.view_layer.objects.active = objs[0]
bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)

stats("ROTATED")  # expect X1.55 Y6.0 Z1.75 in Blender

# signed volume must stay positive after rotation
V = 0.0
for o in objs:
    me = o.data
    for p in me.polygons:
        vs = [o.matrix_world @ me.vertices[i].co for i in p.vertices]
        for i in range(1, len(vs)-1):
            V += vs[0].dot(vs[i].cross(vs[i+1])) / 6.0
print("SIGNED_VOL %.4f" % V, "->", "OUTWARD(ok)" if V > 0 else "INWARD(BAD)")

# editable source (Blender scene, post-rotation orientation preserved)
bpy.ops.wm.save_as_mainfile(filepath=BLEND)
print("BLEND_SAVED", BLEND)

# Unity FBX: Blender(-Y forward, Z up) -> Unity(+Z forward, Y up)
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
print("FBX_MESHES", len(objs), "MATS", [m.name for m in bpy.data.materials])
print("DONE")
