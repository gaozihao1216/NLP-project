# -*- coding: utf-8 -*-
"""Re-render hero of normalized model with a wider camera framing."""
import bpy, os
from mathutils import Vector, Matrix
BASE = r"D:\清华课程\大一上\NLP\project\art-source\border-recon\models\battleship\multiview_hy31"
MODEL = os.path.join(BASE, "battleship_hy31_norm.glb")
RENDER = r"D:\清华课程\大一上\NLP\project\generated-images\hy31_norm_renders"

bpy.ops.wm.read_factory_settings(use_empty=True)
scene = bpy.context.scene
bpy.ops.import_scene.gltf(filepath=MODEL)
scene.render.engine = "CYCLES"
scene.cycles.device = "CPU"
scene.cycles.samples = 48
scene.cycles.use_denoising = True
scene.render.resolution_x = 1280
scene.render.resolution_y = 800
scene.render.image_settings.file_format = "PNG"
scene.render.image_settings.color_mode = "RGB"
scene.view_settings.view_transform = "Standard"
scene.view_settings.look = "None"

world = bpy.data.worlds.new("W")
scene.world = world
world.use_nodes = True
nt = world.node_tree
nt.nodes.clear()
out = nt.nodes.new("ShaderNodeOutputWorld")
mix = nt.nodes.new("ShaderNodeMixShader")
lp = nt.nodes.new("ShaderNodeLightPath")
bga = nt.nodes.new("ShaderNodeBackground")
bgc = nt.nodes.new("ShaderNodeBackground")
bga.inputs["Color"].default_value = (0.72, 0.75, 0.79, 1)
bga.inputs["Strength"].default_value = 0.55
bgc.inputs["Color"].default_value = (0.88, 0.89, 0.90, 1)
bgc.inputs["Strength"].default_value = 1.0
nt.links.new(lp.outputs["Is Camera Ray"], mix.inputs["Fac"])
nt.links.new(bga.outputs["Background"], mix.inputs[1])
nt.links.new(bgc.outputs["Background"], mix.inputs[2])
nt.links.new(mix.outputs["Shader"], out.inputs["Surface"])

cam_data = bpy.data.cameras.new("C")
cam = bpy.data.objects.new("C", cam_data)
scene.collection.objects.link(cam)
scene.camera = cam
cam_data.type = "ORTHO"
cam_data.ortho_scale = 12.0
cam.location = Vector((9, -15, 5.5))
cam.rotation_euler = (Vector((0, 0, 0)) - cam.location).to_track_quat("-Z", "Y").to_euler()

for name, energy, size, p in (
    ("Key", 900, 10, Vector((10, -12, 14))),
    ("Fill", 320, 12, Vector((4, -18, 6))),
    ("Rim", 520, 8, Vector((-9, 12, 7))),
):
    ld = bpy.data.lights.new(name, "AREA")
    ld.energy, ld.size = energy, size
    lo = bpy.data.objects.new(name, ld)
    scene.collection.objects.link(lo)
    lo.location = p
    lo.rotation_euler = (Vector((0, 0, 0)) - p).to_track_quat("-Z", "Y").to_euler()

scene.render.filepath = os.path.join(RENDER, "norm_HERO.png")
bpy.ops.render.render(write_still=True)
print("HERO_DONE")
