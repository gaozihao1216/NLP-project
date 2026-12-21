# -*- coding: utf-8 -*-
"""探查混元生成的僚机 GLB：轴向、包围盒、舰首方向、顶点/面数、材质。"""
import bpy, os
from mathutils import Vector

BASE = r"D:\清华课程\大一上\NLP\project\art-source\border-recon\models\wingman\hero_hy31"
MODEL = os.path.join(BASE, "wingman_hy31.glb")

bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.gltf(filepath=MODEL)
objs = [o for o in bpy.context.scene.objects if o.type == "MESH"]
pts = [o.matrix_world @ v.co for o in objs for v in o.data.vertices]
lo = [min(p[i] for p in pts) for i in range(3)]
hi = [max(p[i] for p in pts) for i in range(3)]
ext = [hi[i]-lo[i] for i in range(3)]
center = [(lo[i]+hi[i])/2 for i in range(3)]
print("EXT_XYZ", tuple(round(x,4) for x in ext))
print("LO", tuple(round(x,4) for x in lo), "HI", tuple(round(x,4) for x in hi))
print("CENTER", tuple(round(x,4) for x in center))
total_v = sum(len(o.data.vertices) for o in objs)
total_t = sum(len(o.data.polygons) for o in objs)
print("STATS", total_v, "verts", total_t, "tris", "MESHES", len(objs), "MATS", len(bpy.data.materials))
for o in objs:
    print("OBJ", o.name, "verts", len(o.data.vertices), "mats", [m.name for m in o.data.materials])

# 蓝座舱/机鼻位置：蓝色像素顶点在参考里位于舰首。用顶点色不可靠，这里只报几何极值，
# 舰首方向需结合六视图渲染判断（尖端一侧）。
V = 0.0
for o in objs:
    me = o.data
    for p in me.polygons:
        vs = [o.matrix_world @ me.vertices[i].co for i in p.vertices]
        for i in range(1, len(vs)-1):
            V += vs[0].dot(vs[i].cross(vs[i+1])) / 6.0
print("SIGNED_VOL %.4f" % V)
