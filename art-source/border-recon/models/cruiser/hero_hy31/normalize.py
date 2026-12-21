# -*- coding: utf-8 -*-
"""Normalize hero-generated cruiser to 1.55 x 1.75 x 6.0 and map long axis Y->Z (Unity convention)."""
import bpy, os, json, bmesh
from mathutils import Vector, Matrix
BASE = r"D:\清华课程\大一上\NLP\project\art-source\border-recon\models\cruiser\hero_hy31"
MODEL = os.path.join(BASE, "cruiser_hero.glb")
OUT = os.path.join(BASE, "cruiser_hero_norm.glb")
RENDER = r"D:\清华课程\大一上\NLP\project\generated-images\cruiser_hero_norm_renders"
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

# source: X=width(0.3869), Y=length(1.1692), Z=height(0.396)
# target Unity: X=width 1.55, Y=height 1.75, Z=length 6.0
# map: newX = oldX * sx ; newY = oldZ * sz ; newZ = oldY * sy
sx = 1.55 / ext[0]
sz = 1.75 / ext[2]
sy = 6.0  / ext[1]
print("SCALE", "X", round(sx,6), "Y->Z", round(sy,6), "Z->Y", round(sz,6))

# transform via object matrix: translate to center, axis-swap+scale, then bake
# permutation: (x,y,z) -> (x*sx, z*sz, y*sy)
M = Matrix(((sx, 0, 0, 0),
            (0, 0, sz, 0),
            (0, sy, 0, 0),
            (0, 0, 0, 1)))
Tc = Matrix.Translation(-center)
for o in objs:
    o.matrix_world = M @ Tc @ o.matrix_world
bpy.ops.object.select_all(action="DESELECT")
for o in objs:
    o.select_set(True)
bpy.context.view_layer.objects.active = objs[0]
bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)

# The axis-swap matrix above has a NEGATIVE determinant (Y<->Z swap). Baking it into
# vertex coords reverses face winding -> normals point inward. Cycles shades both sides
# so renders looked fine, but single-sided viewers show a hollow/invisible hull.
# Flip face winding back so normals point outward again.
for o in objs:
    bm = bmesh.new()
    bm.from_mesh(o.data)
    bmesh.ops.reverse_faces(bm, faces=bm.faces[:])
    bm.normal_update()
    bm.to_mesh(o.data)
    bm.free()
    o.data.update()
    # glTF import stores per-corner custom normals; reverse_faces leaves them pointing
    # inward. Clear them so Blender/glTF exporter recompute outward face normals.
    if o.data.has_custom_normals:
        bpy.context.view_layer.objects.active = o
        bpy.ops.object.mode_set(mode="EDIT")
        bpy.ops.mesh.select_all(action="SELECT")
        bpy.ops.mesh.customdata_custom_splitnormals_clear()
        bpy.ops.object.mode_set(mode="OBJECT")
        print("CLEARED_CUSTOM_NORMALS", o.name)
    print("FLIPPED", o.name)

pts = [o.matrix_world @ v.co for o in objs for v in o.data.vertices]
lo = [min(p[i] for p in pts) for i in range(3)]
hi = [max(p[i] for p in pts) for i in range(3)]
ext2 = [hi[i]-lo[i] for i in range(3)]
print("POST_EXT", tuple(round(x,4) for x in ext2))
print("POST_ERR", tuple(round(abs(ext2[i]-t),6) for i,t in enumerate([1.55,1.75,6.0])))

total_v=sum(len(o.data.vertices) for o in objs)
total_t=sum(len(o.data.polygons) for o in objs)
print("STATS", total_v, total_t, "MATS", len(bpy.data.materials))

bpy.ops.export_scene.gltf(filepath=OUT, export_format="GLB", use_selection=True,
                          export_yup=True, export_apply=True, export_materials="EXPORT",
                          export_cameras=False, export_lights=False)
print("SAVED", OUT)

# ---- renders: long axis Z, up Y (Unity) ----
scene.render.engine="CYCLES"; scene.cycles.device="CPU"; scene.cycles.samples=32; scene.cycles.use_denoising=True
scene.render.resolution_x=832; scene.render.resolution_y=832
scene.render.image_settings.file_format="PNG"; scene.render.image_settings.color_mode="RGB"
scene.view_settings.view_transform="Standard"; scene.view_settings.look="None"
world=bpy.data.worlds.new("W"); scene.world=world; world.use_nodes=True
nt=world.node_tree; nt.nodes.clear()
o=nt.nodes.new("ShaderNodeOutputWorld"); bg=nt.nodes.new("ShaderNodeBackground")
bg.inputs["Color"].default_value=(0.86,0.87,0.88,1); bg.inputs["Strength"].default_value=1.0
nt.links.new(bg.outputs["Background"],o.inputs["Surface"])
cam_data=bpy.data.cameras.new("C"); cam=bpy.data.objects.new("C",cam_data); scene.collection.objects.link(cam); scene.camera=cam
cam_data.type="ORTHO"; cam_data.clip_start=0.01; cam_data.clip_end=200
key=bpy.data.lights.new("Key","AREA"); key.energy=700; key.size=8
klo=bpy.data.objects.new("Key",key); scene.collection.objects.link(klo)
fill=bpy.data.lights.new("Fill","AREA"); fill.energy=260; fill.size=9
flo=bpy.data.objects.new("Fill",fill); scene.collection.objects.link(flo)

def place(viewdir, up, scale):
    z=Vector(viewdir).normalized(); u=Vector(up).normalized(); r=u.cross(z).normalized()
    R=Matrix.Identity(4); loc=z*20
    for i in range(3):
        R[i][0]=r[i]; R[i][1]=u[i]; R[i][2]=z[i]; R[i][3]=loc[i]
    cam.matrix_world=R; cam_data.ortho_scale=scale
    klo.location=r*4+u*6+z*12; klo.rotation_euler=(-klo.location).to_track_quat("-Z","Y").to_euler()
    flo.location=-r*6+u*2+z*9; flo.rotation_euler=(-flo.location).to_track_quat("-Z","Y").to_euler()

# bow is -Y in source -> after map becomes -Z; TOP view (along +Z) shows bow at left/down
views=[
 ("FRONT",(0,0,1),(0,1,0),2.3),   # along +Z (bow end)
 ("BACK", (0,0,-1),(0,1,0),2.3),
 ("LEFT", (1,0,0),(0,1,0),7.0),   # side, long axis Z horizontal
 ("RIGHT",(-1,0,0),(0,1,0),7.0),
 ("TOP",  (0,1,0),(0,0,1),7.0),   # top, up=Z -> long axis horizontal
 ("BOTTOM",(0,-1,0),(0,0,1),7.0),
]
for name,vd,up,sc in views:
    place(vd,up,sc)
    scene.render.filepath=os.path.join(RENDER,"norm_%s.png"%name)
    bpy.ops.render.render(write_still=True)
    print("RENDERED",name)

meta={
 "source_model":"cruiser_hero.glb","output_model":"cruiser_hero_norm.glb",
 "job_id":"1525417963271815168",
 "operation":"axis-remap Y(length)->Z, Z(height)->Y, non-uniform scale to 1.55x1.75x6.0, centered",
 "pre_extents_xyz":[round(x,4) for x in ext],
 "post_extents_xyz":[round(x,4) for x in ext2],
 "scale_factors":{"width_X":round(sx,6),"length_Y_to_Z":round(sy,6),"height_Z_to_Y":round(sz,6)},
 "vertices":total_v,"triangles":total_t,"materials":len(bpy.data.materials),
 "note":"Hero image-to-3D single view. Bounding box exact; detail proportions may deviate from the 09 six-view blueprint."
}
json.dump(meta,open(os.path.join(BASE,"cruiser_norm_review.json"),"w",encoding="utf-8"),ensure_ascii=False,indent=2)
print("DONE")
