# -*- coding: utf-8 -*-
"""归一化僚机到 Unity 整舰口径 4.0(翼展X) x 0.7(厚Y) x 3.2(长Z)，舰首 +Z、上 +Y。

源 GLB（混元）：EXT (1.1732, 0.9379, 0.1668) = X翼展 x Y长(舰首 -Y) x Z厚(机背 +Z)。
映射：newX=oldX*sx, newY=oldZ*sy, newZ=-oldY*sz。
  - 原 -Y(舰首) -> +Z(Unity forward)
  - 原 +Z(机背) -> +Y(Unity up)
  - 原 X(翼展)  -> +X(右舷)
det = sx*sy*sz > 0 -> 法线朝外，无需翻面。

尺寸口径：ShipView 对非 Flagship 用 _visualScale=0.2。整舰 4.0x0.7x3.2
经 0.2 缩放 = 0.8x0.14x0.64，半宽 0.4 匹配僚机 hullRadiusKm=0.4。
"""
import bpy, os, json
from mathutils import Vector, Matrix

BASE = r"D:\清华课程\大一上\NLP\project\art-source\border-recon\models\wingman\hero_hy31"
MODEL = os.path.join(BASE, "wingman_hy31.glb")
OUT = os.path.join(BASE, "wingman_norm.glb")
RENDER = os.path.join(BASE, "views_norm")
os.makedirs(RENDER, exist_ok=True)

TARGET = (4.0, 0.7, 3.2)  # X wingspan, Y thickness, Z length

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

# 源: X=wingspan(ext[0]), Y=length(ext[1], bow=-Y), Z=thickness(ext[2], up=+Z)
# 目标: newX=wingspan=TARGET[0], newY=thickness=TARGET[1], newZ=length=TARGET[2]
sx = TARGET[0] / ext[0]   # old X -> new X (wingspan)
sy = TARGET[1] / ext[2]   # old Z -> new Y (thickness/up)
sz = TARGET[2] / ext[1]   # old Y -> new Z (length)
print("SCALE sx=%.6f sy(oldZ->Y)=%.6f sz(oldY->Z)=%.6f" % (sx, sy, sz))

M = Matrix((( sx, 0.0, 0.0, 0.0),
            (0.0, 0.0,  sy, 0.0),
            (0.0, -sz, 0.0, 0.0),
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
print("POST_ERR", tuple(round(abs(ext2[i]-TARGET[i]),6) for i in range(3)))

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

# ---- 六视图渲染（Unity 口径：长轴 Z，上 Y，翼展 X）----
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
 ("FRONT",(0,0,1),(0,1,0),4.6), ("BACK",(0,0,-1),(0,1,0),4.6),
 ("LEFT",(1,0,0),(0,1,0),4.0), ("RIGHT",(-1,0,0),(0,1,0),4.0),
 ("TOP",(0,1,0),(0,0,1),4.6), ("BOTTOM",(0,-1,0),(0,0,1),4.6),
]
for name,vd,up,sc in views:
    place(vd,up,sc)
    scene.render.filepath = os.path.join(RENDER, name+".png")
    bpy.ops.render.render(write_still=True)
    print("RENDERED", name)

meta = {
 "source_model": "wingman_hy31.glb", "output_model": "wingman_norm.glb",
 "job_id": "1526094438421512192",
 "operation": "axis-remap X(wingspan)->X, Z(up)->Y, -Y(bow)->Z, non-uniform scale to 4.0x0.7x3.2, centered",
 "pre_extents_xyz": [round(x,4) for x in ext],
 "post_extents_xyz": [round(x,4) for x in ext2],
 "scale_factors": {"wingspan_X":round(sx,6),"up_Z_to_Y":round(sy,6),"bow_Y_to_Z":round(sz,6)},
 "vertices": total_v, "triangles": total_t, "materials": len(bpy.data.materials),
 "signed_volume": round(V,4),
 "note": "Unity runtime scale 0.2 (scout/carrier) -> 0.8x0.14x0.64, half-span 0.4 = hullRadiusKm.",
}
json.dump(meta, open(os.path.join(BASE,"wingman_norm_review.json"),"w",encoding="utf-8"), ensure_ascii=False, indent=2)
print("DONE")
