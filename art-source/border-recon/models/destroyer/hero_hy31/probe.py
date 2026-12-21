# -*- coding: utf-8 -*-
"""Probe destroyer model axes + signed volume, render 3 orthographic views."""
import bpy, os
from mathutils import Vector, Matrix

BASE = r"D:\清华课程\大一上\NLP\project\art-source\border-recon\models\destroyer\hero_hy31"
MODEL = os.path.join(BASE, "destroyer.glb")
RENDER = r"D:\清华课程\大一上\NLP\project\generated-images\destroyer_probe"
os.makedirs(RENDER, exist_ok=True)

bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.gltf(filepath=MODEL)
objs = [o for o in bpy.context.scene.objects if o.type == "MESH"]
pts = [o.matrix_world @ v.co for o in objs for v in o.data.vertices]
lo = tuple(round(min(p[i] for p in pts), 4) for i in range(3))
hi = tuple(round(max(p[i] for p in pts), 4) for i in range(3))
ext = tuple(round(hi[i]-lo[i], 4) for i in range(3))
print("MESHES", len(objs), "BOUNDS", lo, hi, "EXT", ext)

V = 0.0
for o in objs:
    me = o.data
    for p in me.polygons:
        vs = [o.matrix_world @ me.vertices[i].co for i in p.vertices]
        for i in range(1, len(vs)-1):
            V += vs[0].dot(vs[i].cross(vs[i+1])) / 6.0
print("SIGNED_VOL %.4f" % V, "->", "OUTWARD" if V > 0 else "INWARD(flipped)")
print("VERTS", sum(len(o.data.vertices) for o in objs),
      "POLYS", sum(len(o.data.polygons) for o in objs),
      "MATS", len(bpy.data.materials))

scene = bpy.context.scene
scene.render.engine = "CYCLES"; scene.cycles.device = "CPU"
scene.cycles.samples = 24; scene.cycles.use_denoising = True
scene.render.resolution_x = 900; scene.render.resolution_y = 900
scene.render.image_settings.file_format = "PNG"
scene.view_settings.view_transform = "Standard"; scene.view_settings.look = "None"
world = bpy.data.worlds.new("W"); scene.world = world; world.use_nodes = True
bg = world.node_tree.nodes["Background"]
bg.inputs["Color"].default_value = (0.86, 0.87, 0.88, 1)
bg.inputs["Strength"].default_value = 1.0
cam_data = bpy.data.cameras.new("C"); cam = bpy.data.objects.new("C", cam_data)
scene.collection.objects.link(cam); scene.camera = cam
cam_data.type = "ORTHO"; cam_data.clip_start = 0.01; cam_data.clip_end = 200
key = bpy.data.lights.new("K", "AREA"); key.energy = 900; key.size = 8
klo = bpy.data.objects.new("K", key); scene.collection.objects.link(klo)

mx = max(ext)
def place(vd, up, scale):
    z = Vector(vd).normalized(); u = Vector(up).normalized(); r = u.cross(z).normalized()
    R = Matrix.Identity(4); loc = z * (mx*6)
    for i in range(3):
        R[i][0] = r[i]; R[i][1] = u[i]; R[i][2] = z[i]; R[i][3] = loc[i]
    cam.matrix_world = R; cam_data.ortho_scale = scale
    klo.location = r*mx + u*mx*2 + z*mx*4
    klo.rotation_euler = (-klo.location).to_track_quat("-Z", "Y").to_euler()

# look down each axis, long axis will be whichever shows the long dimension
place((1,0,0), (0,0,1), mx*1.2)   # PLUS_X: view YZ plane
place((0,1,0), (0,0,1), mx*1.2)   # PLUS_Y: view XZ plane
place((0,0,1), (0,1,0), mx*1.2)   # PLUS_Z: view XY plane
for name, vd in [("PLUS_X",(1,0,0)), ("PLUS_Y",(0,1,0)), ("PLUS_Z",(0,0,1))]:
    place(vd, (0,0,1) if name != "PLUS_Z" else (0,1,0), mx*1.2)
    scene.render.filepath = os.path.join(RENDER, name + ".png")
    bpy.ops.render.render(write_still=True)
    print("RENDERED", name)
print("DONE")
