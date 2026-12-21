# -*- coding: utf-8 -*-
"""纯轴向重映射（不缩放尺寸）到 Unity 约定：舰首 +Z、上 +Y、翼展 X。

源 GLB（混元）：EXT (0.8775, 1.1948, 0.25) = X翼展 x Y长(舰首 +Y) x Z厚(机背 +Z)。
六视图判定：Xplus/Zplus 视图见尖首在 +Y 侧，Zplus 见机背。

映射（det=+1，法线朝外，无需翻面）：
  newX = -oldX*sx  (翼展镜像；舰左右对称，无影响)
  newY =  oldZ*sy  (机背 +Z -> Unity +Y)
  newZ =  oldY*sz  (舰首 +Y -> Unity +Z)
sx=sy=sz=1（用户要求尺寸不调整）。重映射后包围盒 = 0.8775 x 0.25 x 1.1948，
半长 0.6 = A级巡逻艇 hullRadiusKm 0.6，自洽。
"""
import bpy, os, json
from mathutils import Vector, Matrix

BASE = r"D:\清华课程\大一上\NLP\project\art-source\border-recon\models\escort\hero_hy31"
MODEL = os.path.join(BASE, "escort_hy31.glb")
OUT = os.path.join(BASE, "escort_norm.glb")
RENDER = os.path.join(BASE, "views_norm")
os.makedirs(RENDER, exist_ok=True)

bpy.ops.wm.read_factory_settings(use_empty=True)
scene = bpy.context.scene
bpy.ops.import_scene.gltf(filepath=MODEL)
objs = [o for o in bpy.context.scene.objects if o.type == "MESH"]
pts = [o.matrix_world @ v.co for o in objs for v in o.data.vertices]
lo = [min(p[i] for p in pts) for i in range(3)]
hi = [max(p[i] for p in pts) for i in range(3)]
ext = [hi[i]-lo[i] for i in range(3)]
center = Vector([(lo[i]+hi[i])/2 for i in range(3)])
print("PRE_EXT", tuple(round(x,4) for x in ext), "CENTER", tuple(round(x,4) for x in center))

# 用户要求尺寸不改：sx=sy=sz=1。只做轴重映射 + 居中。
sx = sy = sz = 1.0
print("SCALE (identity, size unchanged):", sx, sy, sz)

M = Matrix(((-sx, 0.0, 0.0, 0.0),
            (0.0, 0.0,  sy, 0.0),
            (0.0,  sz, 0.0, 0.0),
            (0.0, 0.0, 0.0, 1.0)))
Tc = Matrix.Translation(-center)
for o in objs:
    o.matrix_world = M @ Tc @ o.matrix_world
bpy.ops.object.select_all(action="DESELECT")
for o in objs:
    o.select_set(True)
bpy.context.view_layer.objects.active = objs[0]
bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)

pts = [o.matrix_world @ v.co for o in objs for v in o.data.vertices]
lo2 = [min(p[i] for p in pts) for i in range(3)]
hi2 = [max(p[i] for p in pts) for i in range(3)]
ext2 = [hi2[i]-lo2[i] for i in range(3)]
print("POST_EXT", tuple(round(x,4) for x in ext2))

V = 0.0
for o in objs:
    me = o.data
    for p in me.polygons:
        vs = [o.matrix_world @ me.vertices[i].co for i in p.vertices]
        for i in range(1, len(vs)-1):
            V += vs[0].dot(vs[i].cross(vs[i+1])) / 6.0
print("SIGNED_VOL %.4f" % V, "->", "OUTWARD(ok)" if V > 0 else "INWARD(BAD)")

total_v = sum(len(o.data.vertices) for o in objs)
total_t = sum(len(o.data.polygons) for o in objs)
print("STATS", total_v, "verts", total_t, "tris", "MATS", len(bpy.data.materials))

bpy.ops.export_scene.gltf(filepath=OUT, export_format="GLB", use_selection=True,
                          export_yup=True, export_apply=True, export_materials="EXPORT",
                          export_cameras=False, export_lights=False)
print("SAVED", OUT)

# 六视图（Unity 口径：长轴 Z，上 Y，翼展 X）
scene.render.engine = "CYCLES"; scene.cycles.device = "CPU"
scene.cycles.samples = 24; scene.cycles.use_denoising = True
scene.render.resolution_x = 640; scene.render.resolution_y = 640
scene.render.image_settings.file_format = "PNG"; scene.render.image_settings.color_mode = "RGB"
scene.view_settings.view_transform = "Standard"; scene.view_settings.look = "None"
world = bpy.data.worlds.new("W"); scene.world = world; world.use_nodes = True
nt = world.node_tree; nt.nodes.clear()
o = nt.nodes.new("ShaderNodeOutputWorld"); bg = nt.nodes.new("ShaderNodeBackground")
bg.inputs["Color"].default_value = (0.86,0.87,0.88,1); bg.inputs["Strength"].default_value = 1.0
nt.links.new(bg.outputs["Background"], o.inputs["Surface"])
cam_data = bpy.data.cameras.new("C"); cam = bpy.data.objects.new("C", cam_data)
scene.collection.objects.link(cam); scene.camera = cam
cam_data.type = "ORTHO"; cam_data.clip_start = 0.01; cam_data.clip_end = 200
key = bpy.data.lights.new("Key", "AREA"); key.energy = 900; key.size = 8
klo = bpy.data.objects.new("Key", key); scene.collection.objects.link(klo)
fill = bpy.data.lights.new("Fill", "AREA"); fill.energy = 320; fill.size = 9
flo = bpy.data.objects.new("Fill", fill); scene.collection.objects.link(flo)

def place(viewdir, up, scale):
    z = Vector(viewdir).normalized(); u = Vector(up).normalized(); r = u.cross(z).normalized()
    R = Matrix.Identity(4); loc = z*20
    for i in range(3):
        R[i][0]=r[i]; R[i][1]=u[i]; R[i][2]=z[i]; R[i][3]=loc[i]
    cam.matrix_world = R; cam_data.ortho_scale = scale
    klo.location = r*4+u*6+z*12; klo.rotation_euler = (-klo.location).to_track_quat("-Z","Y").to_euler()
    flo.location = -r*6+u*2+z*9; flo.rotation_euler = (-flo.location).to_track_quat("-Z","Y").to_euler()

views = [
 ("FRONT",(0,0,1),(0,1,0),1.6), ("BACK",(0,0,-1),(0,1,0),1.6),
 ("LEFT",(1,0,0),(0,1,0),1.6), ("RIGHT",(-1,0,0),(0,1,0),1.6),
 ("TOP",(0,1,0),(0,0,1),1.6), ("BOTTOM",(0,-1,0),(0,0,1),1.6),
]
for name,vd,up,sc in views:
    place(vd,up,sc)
    scene.render.filepath = os.path.join(RENDER, name+".png")
    bpy.ops.render.render(write_still=True)
    print("RENDERED", name)

meta = {
 "source_model": "escort_hy31.glb", "output_model": "escort_norm.glb",
 "job_id": "1526114223301476352",
 "operation": "axis-remap only (NO size change): wingspan X->-X, up Z->Y, bow +Y->Z, centered",
 "pre_extents_xyz": [round(x,4) for x in ext],
 "post_extents_xyz": [round(x,4) for x in ext2],
 "scale_factors": {"wingspan_X":sx,"up_Z_to_Y":sy,"bow_Y_to_Z":sz},
 "vertices": total_v, "triangles": total_t, "materials": len(bpy.data.materials),
 "signed_volume": round(V,4),
 "note": "Size unchanged per user request. Remapped bbox 0.8775x0.25x1.1948, half-length 0.6 = ship.a_patrol hullRadiusKm 0.6.",
}
json.dump(meta, open(os.path.join(BASE,"escort_norm_review.json"),"w",encoding="utf-8"), ensure_ascii=False, indent=2)
print("DONE")
