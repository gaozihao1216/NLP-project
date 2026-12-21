# -*- coding: utf-8 -*-
"""Normalize HY-3D-3.1 multiview model bounding box to 1.6 x 8.1 x 1.8 (X x Y x Z)."""
import bpy, os, json
from mathutils import Vector, Matrix

BASE = r"D:\清华课程\大一上\NLP\project\art-source\border-recon\models\battleship\multiview_hy31"
MODEL = os.path.join(BASE, "battleship_hy31.glb")
OUT_GLB = os.path.join(BASE, "battleship_hy31_norm.glb")
RENDER = r"D:\清华课程\大一上\NLP\project\generated-images\hy31_norm_renders"
os.makedirs(RENDER, exist_ok=True)

TARGET = Vector((1.6, 8.1, 1.8))  # X=width, Y=length, Z=height

bpy.ops.wm.read_factory_settings(use_empty=True)
scene = bpy.context.scene
bpy.ops.import_scene.gltf(filepath=MODEL)
objs = [o for o in bpy.context.scene.objects if o.type == "MESH"]

def world_pts():
    return [o.matrix_world @ v.co for o in objs for v in o.data.vertices]

pts = world_pts()
lo = Vector(tuple(min(p[i] for p in pts) for i in range(3)))
hi = Vector(tuple(max(p[i] for p in pts) for i in range(3)))
ext = hi - lo
center = (lo + hi) / 2
scale = Vector((TARGET[i] / ext[i] for i in range(3)))
print("PRE_MIN", tuple(round(v, 4) for v in lo))
print("PRE_MAX", tuple(round(v, 4) for v in hi))
print("PRE_EXT", tuple(round(v, 4) for v in ext))
print("SCALE", tuple(round(v, 6) for v in scale))

# p' = S * (p - center), applied via object matrix so Blender updates custom normals
S = Matrix.Diagonal((scale.x, scale.y, scale.z, 1.0))
Tc = Matrix.Translation(-center)
for o in objs:
    o.matrix_world = S @ Tc @ o.matrix_world

# bake matrix into mesh data (correctly transforms custom split normals)
bpy.ops.object.select_all(action="DESELECT")
for o in objs:
    o.select_set(True)
bpy.context.view_layer.objects.active = objs[0]
bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)

pts = world_pts()
lo = Vector(tuple(min(p[i] for p in pts) for i in range(3)))
hi = Vector(tuple(max(p[i] for p in pts) for i in range(3)))
print("POST_MIN", tuple(round(v, 4) for v in lo))
print("POST_MAX", tuple(round(v, 4) for v in hi))
print("POST_EXT", tuple(round(v, 4) for v in hi - lo))
print("POST_ERR", tuple(round(abs((hi[i]-lo[i]) - TARGET[i]), 6) for i in range(3)))

total_v = total_p = total_t = 0
mat_names = set()
for o in objs:
    o.data.calc_loop_triangles()
    total_v += len(o.data.vertices)
    total_p += len(o.data.polygons)
    total_t += len(o.data.loop_triangles)
    for m in o.data.materials:
        if m:
            mat_names.add(m.name)
print("STATS", total_v, total_p, total_t, "MATS", len(mat_names))

bpy.ops.export_scene.gltf(filepath=OUT_GLB, export_format="GLB",
                          use_selection=True, export_yup=True,
                          export_apply=True, export_materials="EXPORT",
                          export_cameras=False, export_lights=False)
print("SAVED", OUT_GLB)

# ---- renders: length along world Y, up world Z ----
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
bgc.inputs["Color"].default_value = (0.86, 0.87, 0.88, 1)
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
cam_data.clip_start = 0.01
cam_data.clip_end = 500

lights = []
for name, energy, size in (("Key", 700, 8), ("Fill", 240, 9), ("Rim", 460, 6)):
    ld = bpy.data.lights.new(name, "AREA")
    ld.energy, ld.size = energy, size
    lo = bpy.data.objects.new(name, ld)
    scene.collection.objects.link(lo)
    lights.append(lo)

def place(right, up, zaxis, scale):
    z = Vector(zaxis).normalized()
    loc = z * 30
    R = Matrix.Identity(4)
    for i in range(3):
        R[i][0] = right[i]
        R[i][1] = up[i]
        R[i][2] = z[i]
        R[i][3] = loc[i]
    cam.matrix_world = R
    cam.data.ortho_scale = scale
    r, u = Vector(right), Vector(up)
    tgt = Vector((0, 0, 0))
    poss = [tgt + r*4 + u*6 + z*12,
            tgt - r*6 + u*2 + z*9,
            tgt - r*3 + u*5 - z*10]
    for lo, p in zip(lights, poss):
        lo.location = p
        lo.rotation_euler = (tgt - Vector(p)).to_track_quat("-Z", "Y").to_euler()

views = [
    ("FRONT",  (1,0,0),  (0,0,1),  (0,-1,0), 2.30),
    ("BACK",   (-1,0,0), (0,0,1),  (0,1,0),  2.30),
    ("LEFT",   (0,1,0),  (0,0,1),  (1,0,0),  9.00),
    ("RIGHT",  (0,-1,0), (0,0,1),  (-1,0,0), 9.00),
    ("TOP",    (0,1,0),  (1,0,0),  (0,0,1),  9.00),
    ("BOTTOM", (0,1,0),  (-1,0,0), (0,0,-1), 9.00),
]
for name, right, up, zaxis, sc in views:
    place(right, up, zaxis, sc)
    scene.render.filepath = os.path.join(RENDER, "norm_%s.png" % name)
    bpy.ops.render.render(write_still=True)
    print("RENDERED", name)

cam.data.type = "PERSP"
cam.data.lens = 50
cam.location = Vector((8, -16, 6))
cam.rotation_euler = (Vector((0, 0, 0)) - cam.location).to_track_quat("-Z", "Y").to_euler()
for lo, p in zip(lights, [Vector((10, -14, 12)), Vector((3, -20, 7)), Vector((-8, 12, 6))]):
    lo.location = p
    lo.rotation_euler = (Vector((0, 0, 0)) - Vector(p)).to_track_quat("-Z", "Y").to_euler()
scene.render.resolution_x = 1280
scene.render.resolution_y = 800
scene.render.filepath = os.path.join(RENDER, "norm_HERO.png")
bpy.ops.render.render(write_still=True)
print("RENDERED HERO")

meta = {
    "source_model": "battleship_hy31.glb",
    "output_model": "battleship_hy31_norm.glb",
    "job_id": "1525387785036251136",
    "operation": "non-uniform bounding-box normalization to 1.6 x 8.1 x 1.8 (X x Y x Z), centered at origin",
    "pre_extents_xyz": [round(v, 4) for v in ext],
    "target_extents_xyz": [round(v, 4) for v in TARGET],
    "post_extents_xyz": [round(v, 4) for v in hi - lo],
    "axis_scale_factors": [round(v, 6) for v in scale],
    "vertices": total_v, "polygons": total_p, "triangles": total_t,
    "materials": sorted(mat_names),
    "note": "Non-uniform scale distorts detail: length detail stretched ~6.99x, width ~2.39x, height ~3.31x. Bounding box exact; silhouette detail deformed.",
}
with open(os.path.join(BASE, "hy31_norm_review.json"), "w", encoding="utf-8") as f:
    json.dump(meta, f, ensure_ascii=False, indent=2)
print("DONE")
