# -*- coding: utf-8 -*-
"""Inspect HY-3D-3.1 multiview model: stats + six orthographic renders."""
import bpy, os, math, json
from mathutils import Vector, Matrix

MODEL = r"D:\清华课程\大一上\NLP\project\art-source\border-recon\models\battleship\multiview_hy31\battleship_hy31.glb"
OUT = r"D:\清华课程\大一上\NLP\project\generated-images\hy31_renders"
os.makedirs(OUT, exist_ok=True)

bpy.ops.wm.read_factory_settings(use_empty=True)
scene = bpy.context.scene
bpy.ops.import_scene.gltf(filepath=MODEL)
objs = [o for o in bpy.context.scene.objects if o.type == "MESH"]
print("MESHES", len(objs))
for o in objs:
    o.data.calc_loop_triangles()
    print("OBJ", o.name, "verts", len(o.data.vertices), "polys", len(o.data.polygons), "tris", len(o.data.loop_triangles), "dims", tuple(round(v, 4) for v in o.dimensions))
print("MATS", len(bpy.data.materials))

scene.render.engine = "CYCLES"
scene.cycles.device = "CPU"
scene.cycles.samples = 32
scene.cycles.use_denoising = True
scene.render.resolution_x = 832
scene.render.resolution_y = 832
scene.render.image_settings.file_format = "PNG"
scene.render.image_settings.color_mode = "RGB"
scene.view_settings.view_transform = "Standard"
scene.view_settings.look = "None"
scene.render.film_transparent = False

world = bpy.data.worlds.new("Studio")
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
bgc.inputs["Color"].default_value = (0.86, 0.87, 0.88, 1)
bgc.inputs["Strength"].default_value = 1.0
nt.links.new(lp.outputs["Is Camera Ray"], mix.inputs["Fac"])
nt.links.new(bga.outputs["Background"], mix.inputs[1])
nt.links.new(bgc.outputs["Background"], mix.inputs[2])
nt.links.new(mix.outputs["Shader"], out.inputs["Surface"])

cam_data = bpy.data.cameras.new("InspectCam")
cam = bpy.data.objects.new("InspectCam", cam_data)
scene.collection.objects.link(cam)
scene.camera = cam
cam_data.type = "ORTHO"
cam_data.clip_start = 0.01
cam_data.clip_end = 200

lights = []
for name, energy, size in (("Key", 560, 6), ("Fill", 190, 7), ("Rim", 380, 5)):
    ld = bpy.data.lights.new(name, "AREA")
    ld.energy, ld.size = energy, size
    lo = bpy.data.objects.new(name, ld)
    scene.collection.objects.link(lo)
    lights.append(lo)

def place(center, right, up, zaxis, scale):
    z = Vector(zaxis).normalized()
    loc = Vector(center) + z * 14.0
    R = Matrix.Identity(4)
    for i in range(3):
        R[i][0] = right[i]
        R[i][1] = up[i]
        R[i][2] = z[i]
        R[i][3] = loc[i]
    cam.matrix_world = R
    cam.data.ortho_scale = scale
    r, u = Vector(right), Vector(up)
    tgt = Vector(center)
    poss = [tgt + r*3.2 + u*4.2 + z*5.5,
            tgt - r*3.8 + u*1.0 + z*4.2,
            tgt - r*1.5 + u*2.5 - z*4.5]
    for lo, p in zip(lights, poss):
        lo.location = p
        lo.rotation_euler = (tgt - Vector(p)).to_track_quat("-Z", "Y").to_euler()

views = [
    ("FRONT", (1,0,0), (0,1,0), (0,0,-1), 0.85),
    ("BACK", (-1,0,0), (0,1,0), (0,0,1), 0.85),
    ("LEFT", (0,0,1), (0,1,0), (1,0,0), 1.40),
    ("RIGHT", (0,0,-1), (0,1,0), (-1,0,0), 1.40),
    ("TOP", (0,0,1), (1,0,0), (0,1,0), 1.40),
    ("BOTTOM", (0,0,1), (-1,0,0), (0,-1,0), 1.40),
]
for name, right, up, zaxis, scale in views:
    place((0,0,0), right, up, zaxis, scale)
    scene.render.filepath = os.path.join(OUT, "hy31_%s.png" % name)
    bpy.ops.render.render(write_still=True)
    print("RENDERED", name)

# hero
cam.data.type = "PERSP"
cam.data.lens = 55
cam.location = Vector((7, -10, 4.6))
cam.rotation_euler = (Vector((0,0,-0.05)) - cam.location).to_track_quat("-Z", "Y").to_euler()
for lo, p in zip(lights, [Vector((9, -10, 8)), Vector((3, -14, 5)), Vector((-5, 8, 4))]):
    lo.location = p
    lo.rotation_euler = (Vector((0,0,0)) - Vector(p)).to_track_quat("-Z", "Y").to_euler()
scene.render.resolution_x = 1280
scene.render.resolution_y = 800
scene.render.filepath = os.path.join(OUT, "hy31_HERO.png")
bpy.ops.render.render(write_still=True)
print("RENDERED HERO")
