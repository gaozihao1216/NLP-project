# -*- coding: utf-8 -*-
"""Identify model axes by rendering three orthographic views."""
import bpy, os
from mathutils import Vector, Matrix

MODEL = r"D:\清华课程\大一上\NLP\project\art-source\border-recon\models\battleship\multiview_hy31\battleship_hy31.glb"
OUT = r"D:\清华课程\大一上\NLP\project\generated-images\hy31_renders\axes"
os.makedirs(OUT, exist_ok=True)
bpy.ops.wm.read_factory_settings(use_empty=True)
scene = bpy.context.scene
bpy.ops.import_scene.gltf(filepath=MODEL)
scene.render.engine = "CYCLES"
scene.cycles.device = "CPU"
scene.cycles.samples = 24
scene.cycles.use_denoising = True
scene.render.resolution_x = 700
scene.render.resolution_y = 700
scene.render.image_settings.file_format = "PNG"
scene.render.image_settings.color_mode = "RGB"
scene.view_settings.view_transform = "Standard"
scene.view_settings.look = "None"
world = bpy.data.worlds.new("W")
scene.world = world
world.use_nodes = True
bg = world.node_tree.nodes["Background"]
bg.inputs["Color"].default_value = (0.86, 0.87, 0.88, 1)
bg.inputs["Strength"].default_value = 0.8
cam_data = bpy.data.cameras.new("C")
cam = bpy.data.objects.new("C", cam_data)
scene.collection.objects.link(cam)
scene.camera = cam
cam_data.type = "ORTHO"
cam_data.ortho_scale = 1.6
cam_data.clip_end = 100

def place(right, up, zaxis):
    z = Vector(zaxis).normalized()
    loc = z * 8
    R = Matrix.Identity(4)
    for i in range(3):
        R[i][0] = right[i]
        R[i][1] = up[i]
        R[i][2] = z[i]
        R[i][3] = loc[i]
    cam.matrix_world = R

# screen-right chosen to make Z horizontal where possible
views = [
    ("CAM_PLUS_X", (0,0,1), (0,1,0), (1,0,0)),
    ("CAM_PLUS_Y", (1,0,0), (0,0,1), (0,1,0)),
    ("CAM_PLUS_Z", (1,0,0), (0,1,0), (0,0,1)),
]
for name, right, up, zaxis in views:
    place(right, up, zaxis)
    scene.render.filepath = os.path.join(OUT, name + ".png")
    bpy.ops.render.render(write_still=True)
    print("RENDERED", name)
