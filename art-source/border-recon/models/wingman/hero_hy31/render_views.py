# -*- coding: utf-8 -*-
"""渲染原始混元 GLB 六视图，确认轴向/舰首方向。"""
import bpy, os
from mathutils import Vector, Matrix

BASE = r"D:\清华课程\大一上\NLP\project\art-source\border-recon\models\wingman\hero_hy31"
MODEL = os.path.join(BASE, "wingman_hy31.glb")
RENDER = os.path.join(BASE, "views_src")
os.makedirs(RENDER, exist_ok=True)

bpy.ops.wm.read_factory_settings(use_empty=True)
scene = bpy.context.scene
bpy.ops.import_scene.gltf(filepath=MODEL)
objs = [o for o in bpy.context.scene.objects if o.type == "MESH"]
pts = [o.matrix_world @ v.co for o in objs for v in o.data.vertices]
center = Vector([(min(p[i] for p in pts)+max(p[i] for p in pts))/2 for i in range(3)])
for o in objs:
    o.matrix_world = Matrix.Translation(-center) @ o.matrix_world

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
key = bpy.data.lights.new("Key", "AREA"); key.energy = 500; key.size = 6
klo = bpy.data.objects.new("Key", key); scene.collection.objects.link(klo)
fill = bpy.data.lights.new("Fill", "AREA"); fill.energy = 200; fill.size = 7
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
 ("Xplus",(1,0,0),(0,1,0),1.5), ("Xminus",(-1,0,0),(0,1,0),1.5),
 ("Yplus",(0,1,0),(0,0,1),1.5), ("Yminus",(0,-1,0),(0,0,1),1.5),
 ("Zplus",(0,0,1),(0,1,0),1.5), ("Zminus",(0,0,-1),(0,1,0),1.5),
]
for name,vd,up,sc in views:
    place(vd,up,sc)
    scene.render.filepath = os.path.join(RENDER, name+".png")
    bpy.ops.render.render(write_still=True)
    print("RENDERED", name)
print("DONE")
