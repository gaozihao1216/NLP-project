# -*- coding: utf-8 -*-
"""Normalize destroyer to 1.0 x 1.5 x 4.5 and map long axis X->Z (Unity convention).

Source (from probe): EXT X1.1882 (length, bow +X) x Y0.5644 (up) x Z0.2015 (width).
Target Unity: X=width 1.0, Y=height 1.5, Z=length 4.5, bow +Z, up +Y.
Map: newX = oldZ * sx ; newY = oldY * sy ; newZ = oldX * sl
Permutation swaps X/Z -> determinant -1 -> face winding flips -> must reverse faces.
"""
import bpy, os, json, bmesh
from mathutils import Vector, Matrix

BASE = r"D:\清华课程\大一上\NLP\project\art-source\border-recon\models\destroyer\hero_hy31"
MODEL = os.path.join(BASE, "destroyer.glb")
OUT = os.path.join(BASE, "destroyer_norm.glb")
RENDER = r"D:\清华课程\大一上\NLP\project\generated-images\destroyer_norm_renders"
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

# source: X=length(1.1882), Y=up(0.5644), Z=width(0.2015)
# target: newX=oldZ(width), newY=oldY(height), newZ=oldX(length)
sw = 1.0 / ext[2]   # width: old Z -> new X  (was 1.3; user asked to shrink width to 1.0)
sh = 1.5 / ext[1]   # height: old Y -> new Y
sl = 4.5 / ext[0]   # length: old X -> new Z
print("SCALE", "width_Z->X", round(sw,6), "height_Y", round(sh,6), "length_X->Z", round(sl,6))

# bow is -X, stern(+X) has the engine. Map (x,y,z)->(z*sw, y*sh, -x*sl)
# so bow -X -> +Z (Unity forward) and stern +X -> -Z. det=+1 -> normals stay outward.
M = Matrix(((0, 0, sw, 0),
            (0, sh, 0, 0),
            (-sl, 0, 0, 0),
            (0, 0, 0, 1)))
Tc = Matrix.Translation(-center)
for o in objs:
    o.matrix_world = M @ Tc @ o.matrix_world
bpy.ops.object.select_all(action="DESELECT")
for o in objs:
    o.select_set(True)
bpy.context.view_layer.objects.active = objs[0]
bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)

# det=+1: face winding preserved, no flip needed

# ---- Local engine-nozzle de-ovalization ----
# Width scale shrank from 6.45 (bbox 1.3) to 4.96 (bbox 1.0), so the raw nozzle
# ellipse is now ~1.35:1 (was ~1.75:1). Keep the same round result: old XK 0.62
# applied to 1.75 gave ~1.09:1; new XK = 1.09 / 1.35 = 0.806. Ramp geometry
# scales with the width ratio so it still covers the same physical region.
W_RATIO = 1.0 / 1.3
NOZZLE_Z0 = -1.7                # ramp start along Z (length axis unchanged)
NOZZLE_Z1 = -2.2                # full compression at/after this
NOZZLE_XK = 0.806               # X scale at full compression -> nozzle stays round
NOZZLE_CX = -0.15 * W_RATIO     # nozzle center X (scales with width)
NOZZLE_R0 = 0.28 * W_RATIO      # full compression within this radius
NOZZLE_R1 = 0.55 * W_RATIO      # zero compression beyond this radius (outer armor wings)
for o in objs:
    for v in o.data.vertices:
        z = v.co.z
        if z >= NOZZLE_Z0:
            continue
        wz = min(1.0, (NOZZLE_Z0 - z) / (NOZZLE_Z0 - NOZZLE_Z1))
        rad = abs(v.co.x - NOZZLE_CX)
        wx = 1.0 if rad <= NOZZLE_R0 else (0.0 if rad >= NOZZLE_R1 else (NOZZLE_R1 - rad) / (NOZZLE_R1 - NOZZLE_R0))
        w = wz * wx
        k = 1.0 - (1.0 - NOZZLE_XK) * w
        v.co.x = NOZZLE_CX + (v.co.x - NOZZLE_CX) * k
    o.data.update()
print("NOZZLE_COMPRESS", "z<=", NOZZLE_Z0, "xk=", NOZZLE_XK, "center", NOZZLE_CX)

pts = [o.matrix_world @ v.co for o in objs for v in o.data.vertices]
lo = [min(p[i] for p in pts) for i in range(3)]
hi = [max(p[i] for p in pts) for i in range(3)]
ext2 = [hi[i]-lo[i] for i in range(3)]
print("POST_EXT", tuple(round(x,4) for x in ext2))
print("POST_ERR", tuple(round(abs(ext2[i]-t),6) for i,t in enumerate([1.0,1.5,4.5])))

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
print("STATS", total_v, total_t, "MATS", len(bpy.data.materials))

bpy.ops.export_scene.gltf(filepath=OUT, export_format="GLB", use_selection=True,
                          export_yup=True, export_apply=True, export_materials="EXPORT",
                          export_cameras=False, export_lights=False)
print("SAVED", OUT)

# renders: long axis Z, up Y (Unity)
scene.render.engine = "CYCLES"; scene.cycles.device = "CPU"
scene.cycles.samples = 32; scene.cycles.use_denoising = True
scene.render.resolution_x = 832; scene.render.resolution_y = 832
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
key = bpy.data.lights.new("Key", "AREA"); key.energy = 700; key.size = 8
klo = bpy.data.objects.new("Key", key); scene.collection.objects.link(klo)
fill = bpy.data.lights.new("Fill", "AREA"); fill.energy = 260; fill.size = 9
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
 ("FRONT",(0,0,1),(0,1,0),1.5),
 ("BACK", (0,0,-1),(0,1,0),1.5),
 ("LEFT", (1,0,0),(0,1,0),5.1),
 ("RIGHT",(-1,0,0),(0,1,0),5.1),
 ("TOP",  (0,1,0),(0,0,1),5.1),
 ("BOTTOM",(0,-1,0),(0,0,1),5.1),
]
for name,vd,up,sc in views:
    place(vd,up,sc)
    scene.render.filepath = os.path.join(RENDER, "norm_%s.png" % name)
    bpy.ops.render.render(write_still=True)
    print("RENDERED", name)

meta = {
 "source_model":"destroyer.glb", "output_model":"destroyer_norm.glb",
 "job_id":"1525891646893211648",
 "operation":"axis-remap X(length)->Z, Z(width)->X, Y(height)->Y, non-uniform scale to 1.0x1.5x4.5, centered, normals flipped outward",
 "pre_extents_xyz":[round(x,4) for x in ext],
 "post_extents_xyz":[round(x,4) for x in ext2],
 "scale_factors":{"length_X_to_Z":round(sl,6),"height_Y":round(sh,6),"width_Z_to_X":round(sw,6)},
 "vertices":total_v,"triangles":total_t,"materials":len(bpy.data.materials),
 "signed_volume":round(V,4),
 "nozzle_fix":{"ramp_z":[NOZZLE_Z0,NOZZLE_Z1],"x_scale":NOZZLE_XK,"center_x":NOZZLE_CX,"radius":[NOZZLE_R0,NOZZLE_R1]},
 "note":"Hero image-to-3D single view. Bounding box exact; detail proportions may deviate from reference."
}
json.dump(meta, open(os.path.join(BASE,"destroyer_norm_review.json"),"w",encoding="utf-8"), ensure_ascii=False, indent=2)
print("DONE")
