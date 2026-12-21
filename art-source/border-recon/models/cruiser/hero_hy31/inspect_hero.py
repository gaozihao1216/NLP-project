# -*- coding: utf-8 -*-
"""Inspect cruiser model: long axis Z. Render views with long axis horizontal."""
import bpy, os
from mathutils import Vector, Matrix
MODEL = r"D:\清华课程\大一上\NLP\project\art-source\border-recon\models\cruiser\hero_hy31\cruiser_hero.glb"
OUT = r"D:\清华课程\大一上\NLP\project\generated-images\cruiser_hero_inspect"
os.makedirs(OUT, exist_ok=True)
bpy.ops.wm.read_factory_settings(use_empty=True)
scene = bpy.context.scene
bpy.ops.import_scene.gltf(filepath=MODEL)
objs=[o for o in bpy.context.scene.objects if o.type=="MESH"]
pts=[o.matrix_world@v.co for o in objs for v in o.data.vertices]
lo=[min(p[i] for p in pts) for i in range(3)]; hi=[max(p[i] for p in pts) for i in range(3)]
center=Vector([(lo[i]+hi[i])/2 for i in range(3)])
ext=[hi[i]-lo[i] for i in range(3)]
print("EXT",tuple(round(x,4) for x in ext),"CENTER",tuple(round(x,4) for x in center))

scene.render.engine="CYCLES"; scene.cycles.device="CPU"; scene.cycles.samples=28; scene.cycles.use_denoising=True
scene.render.resolution_x=900; scene.render.resolution_y=600
scene.render.image_settings.file_format="PNG"; scene.render.image_settings.color_mode="RGB"
scene.view_settings.view_transform="Standard"; scene.view_settings.look="None"
world=bpy.data.worlds.new("W"); scene.world=world; world.use_nodes=True
nt=world.node_tree; nt.nodes.clear()
o=nt.nodes.new("ShaderNodeOutputWorld"); bg=nt.nodes.new("ShaderNodeBackground")
bg.inputs["Color"].default_value=(0.86,0.87,0.88,1); bg.inputs["Strength"].default_value=1.0
nt.links.new(bg.outputs["Background"],o.inputs["Surface"])
cam_data=bpy.data.cameras.new("C"); cam=bpy.data.objects.new("C",cam_data); scene.collection.objects.link(cam); scene.camera=cam
cam_data.type="ORTHO"; cam_data.clip_start=0.01; cam_data.clip_end=200
key=bpy.data.lights.new("Key","AREA"); key.energy=350; key.size=4
klo=bpy.data.objects.new("Key",key); scene.collection.objects.link(klo)
fill=bpy.data.lights.new("Fill","AREA"); fill.energy=180; fill.size=5
flo=bpy.data.objects.new("Fill",fill); scene.collection.objects.link(flo)

def place(viewdir, up, scale):
    z=Vector(viewdir).normalized(); u=Vector(up).normalized(); r=u.cross(z).normalized()
    R=Matrix.Identity(4)
    loc=center+z*12
    for i in range(3):
        R[i][0]=r[i]; R[i][1]=u[i]; R[i][2]=z[i]; R[i][3]=loc[i]
    cam.matrix_world=R; cam_data.ortho_scale=scale
    klo.location=center+r*2+u*3+z*6; klo.rotation_euler=(center-klo.location).to_track_quat("-Z","Y").to_euler()
    flo.location=center-r*3+u*1+z*5; flo.rotation_euler=(center-flo.location).to_track_quat("-Z","Y").to_euler()

# long axis Z: looking along X or Y shows Z horizontally if up = X or Y
views=[
 ("SIDE_X", (1,0,0),(0,1,0),1.40),   # along X: YZ plane, up Y -> Z horizontal
 ("TOP_Y",  (0,1,0),(1,0,0),1.40),   # along Y: XZ plane, up X -> Z horizontal
 ("END_Z",  (0,0,1),(0,1,0),0.75),   # along Z: XY plane = cross section
]
for name,vd,up,sc in views:
    place(vd,up,sc)
    scene.render.filepath=os.path.join(OUT,name+".png")
    bpy.ops.render.render(write_still=True)
    print("RENDERED",name)
