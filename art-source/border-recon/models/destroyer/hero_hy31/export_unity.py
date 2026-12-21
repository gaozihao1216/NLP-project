# -*- coding: utf-8 -*-
"""Export normalized destroyer to .blend + Unity .fbx.

destroyer_norm.glb: bow=+Z, up=+Y, length=Z, bbox 1.0 x 1.5 x 4.5 (X width, Y height, Z length).
ShipView wants Unity bow=+Z, up=+Y. Blender FBX export axis_forward=-Z/axis_up=Y maps
Blender -Y -> Unity +Z, Blender +Z -> Unity +Y. So in Blender we need bow=-Y, up=+Z.
Pure rotation R: (x,y,z)->(x,-z,y), det=+1:
  old bow +Z -> new -Y  (Blender forward) -> Unity +Z  OK
  old up  +Y -> new +Z  (Blender up)      -> Unity +Y  OK
"""
import bpy, os
from mathutils import Vector, Matrix

BASE = r"D:\清华课程\大一上\NLP\project\art-source\border-recon\models\destroyer\hero_hy31"
MODEL = os.path.join(BASE, "destroyer_norm.glb")
BLEND = r"D:\清华课程\大一上\NLP\project\art-source\border-recon\models\destroyer\destroyer_norm.blend"
UNITY_ART = r"D:\清华课程\大一上\NLP\project\game\Assets\Game\Art\Battle"
FBX = os.path.join(UNITY_ART, "Destroyer.fbx")
os.makedirs(UNITY_ART, exist_ok=True)

bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.gltf(filepath=MODEL)
objs = [o for o in bpy.context.scene.objects if o.type == "MESH"]

def stats(tag):
    pts = [o.matrix_world @ v.co for o in objs for v in o.data.vertices]
    lo = tuple(round(min(p[i] for p in pts), 4) for i in range(3))
    hi = tuple(round(max(p[i] for p in pts), 4) for i in range(3))
    print(tag, "LO", lo, "HI", hi, "EXT", tuple(round(hi[i]-lo[i], 4) for i in range(3)))

stats("SRC")  # expect X1.0 Y1.5 Z4.5

R = Matrix(((1, 0, 0, 0),
            (0, 0, -1, 0),
            (0, 1, 0, 0),
            (0, 0, 0, 1)))
for o in objs:
    o.matrix_world = R @ o.matrix_world
bpy.ops.object.select_all(action="DESELECT")
for o in objs:
    o.select_set(True)
bpy.context.view_layer.objects.active = objs[0]
bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)
stats("ROTATED")  # expect X1.0 Y4.5 Z1.5 in Blender

V = 0.0
for o in objs:
    me = o.data
    for p in me.polygons:
        vs = [o.matrix_world @ me.vertices[i].co for i in p.vertices]
        for i in range(1, len(vs)-1):
            V += vs[0].dot(vs[i].cross(vs[i+1])) / 6.0
print("SIGNED_VOL %.4f" % V, "->", "OUTWARD(ok)" if V > 0 else "INWARD(BAD)")

bpy.ops.wm.save_as_mainfile(filepath=BLEND)
print("BLEND_SAVED", BLEND)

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

bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.fbx(filepath=FBX)
objs = [o for o in bpy.context.scene.objects if o.type == "MESH"]
pts = [o.matrix_world @ v.co for o in objs for v in o.data.vertices]
lo = tuple(round(min(p[i] for p in pts), 4) for i in range(3))
hi = tuple(round(max(p[i] for p in pts), 4) for i in range(3))
print("FBX_REIMPORT_BOUNDS", lo, hi, "EXT", tuple(round(hi[i]-lo[i], 4) for i in range(3)))
print("FBX_MESHES", len(objs), "MATS", [m.name for m in bpy.data.materials])
print("DONE")
