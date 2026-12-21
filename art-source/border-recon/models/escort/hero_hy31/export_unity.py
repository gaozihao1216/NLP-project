# -*- coding: utf-8 -*-
"""导出归一化僚机到 .blend + Unity .fbx。

escort_norm.glb: bow=+Z, up=+Y, wingspan=X, bbox 0.8775 x 0.25 x 1.1948.
Unity 要 bow=+Z, up=+Y。FBX 导出 axis_forward=-Z/axis_up=Y 把 Blender -Y -> Unity +Z,
Blender +Z -> Unity +Y，所以 Blender 里需 bow=-Y, up=+Z。
纯旋转 R: (x,y,z)->(x,-z,y), det=+1: 旧 +Z(bow)->-Y(Blender forward)->Unity +Z OK;
旧 +Y(up)->+Z(Blender up)->Unity +Y OK。
"""
import bpy, os
from mathutils import Matrix

BASE = r"D:\清华课程\大一上\NLP\project\art-source\border-recon\models\escort\hero_hy31"
MODEL = os.path.join(BASE, "escort_norm.glb")
BLEND = r"D:\清华课程\大一上\NLP\project\art-source\border-recon\models\escort\escort_norm.blend"
UNITY_ART = r"D:\清华课程\大一上\NLP\project\game\Assets\Game\Art\Battle"
FBX = os.path.join(UNITY_ART, "Escort.fbx")
os.makedirs(UNITY_ART, exist_ok=True)

bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.gltf(filepath=MODEL)
objs = [o for o in bpy.context.scene.objects if o.type == "MESH"]

def stats(tag):
    pts = [o.matrix_world @ v.co for o in objs for v in o.data.vertices]
    lo = tuple(round(min(p[i] for p in pts), 4) for i in range(3))
    hi = tuple(round(max(p[i] for p in pts), 4) for i in range(3))
    print(tag, "LO", lo, "HI", hi, "EXT", tuple(round(hi[i]-lo[i], 4) for i in range(3)))

stats("SRC")  # expect 0.8775 x 0.25 x 1.1948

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
stats("ROTATED")  # expect 0.8775 x 1.1948 x 0.25 in Blender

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
    filepath=FBX, use_selection=True, object_types={"MESH"},
    axis_forward="-Z", axis_up="Y", apply_unit_scale=True, global_scale=1.0,
    bake_space_transform=False, use_mesh_modifiers=True, mesh_smooth_type="FACE",
    use_tspace=True, add_leaf_bones=False, path_mode="AUTO", embed_textures=False)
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
