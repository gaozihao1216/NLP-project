# -*- coding: utf-8 -*-
"""
Border Recon Battleship - procedural low-poly builder (Blender 3.6, bpy/bmesh).
Target silhouette per docs/战斗层/边境侦察任务书/04 + 03 colored six-view.
Bounds: X=1.6 (beam), Y=8.1 (length), Z=1.8 (height).
Blender scene: bow at -Y, up +Z, starboard +X.
After glTF/Unity Y-up conversion: bow +Z, up +Y.
Run: blender -b --python build_battleship.py
"""
import bpy
import bmesh
import math
import os
import json
from mathutils import Vector, Matrix, Euler

PROJECT = r"D:\清华课程\大一上\NLP\project"
OUT_DIR = os.path.join(PROJECT, "art-source", "border-recon", "models", "battleship")
RENDER_DIR = os.path.join(PROJECT, "generated-images", "battleship_renders")
os.makedirs(OUT_DIR, exist_ok=True)
os.makedirs(RENDER_DIR, exist_ok=True)

TARGET = (1.6, 8.1, 1.8)
PI = math.pi


def srgb(hexstr):
    hexstr = hexstr.lstrip("#")
    vals = [int(hexstr[i:i + 2], 16) / 255.0 for i in (0, 2, 4)]
    lin = lambda c: c / 12.92 if c <= 0.04045 else ((c + 0.055) / 1.055) ** 2.4
    return tuple(lin(c) for c in vals)


# ---------------------------------------------------------------- materials
MATS = {}


def build_materials():
    specs = {
        "ArmorBlue":  dict(color="#22394f", metallic=0.30, rough=0.52),
        "ArmorLight": dict(color="#365a7a", metallic=0.40, rough=0.42),
        "ArmorDark":  dict(color="#0e1c29", metallic=0.25, rough=0.60),
        "Gunmetal":   dict(color="#171d24", metallic=0.60, rough=0.42),
        "Steel":      dict(color="#556470", metallic=0.55, rough=0.38),
        "Orange":     dict(color="#ff8a20", metallic=0.10, rough=0.45,
                           emission="#ff6a0c", strength=3.8),
        "Cyan":       dict(color="#38c8ff", metallic=0.10, rough=0.35,
                           emission="#1fb0ff", strength=5.5),
        "EngineCore": dict(color="#1d63d8", metallic=0.20, rough=0.35,
                           emission="#1a55cc", strength=2.2),
        "Black":      dict(color="#05070a", metallic=0.30, rough=0.60),
        "White":      dict(color="#b9c6d1", metallic=0.05, rough=0.55),
    }
    for name, sp in specs.items():
        m = bpy.data.materials.new(name)
        m.use_nodes = True
        bsdf = m.node_tree.nodes.get("Principled BSDF")
        c = srgb(sp["color"])
        bsdf.inputs["Base Color"].default_value = (*c, 1.0)
        bsdf.inputs["Metallic"].default_value = sp["metallic"]
        bsdf.inputs["Roughness"].default_value = sp["rough"]
        if "emission" in sp:
            e = srgb(sp["emission"])
            bsdf.inputs["Emission"].default_value = (*e, 1.0)
            bsdf.inputs["Emission Strength"].default_value = sp["strength"]
        MATS[name] = m


# ---------------------------------------------------------------- bmesh group
AXIS = {
    "Z": Matrix.Identity(4),
    "Y": Matrix.Rotation(-PI / 2, 4, "X"),   # local +Z -> world +Y
    "X": Matrix.Rotation(PI / 2, 4, "Y"),    # local +Z -> world +X
}


class Group:
    def __init__(self, name, coll):
        self.name = name
        self.coll = coll
        self.bm = bmesh.new()
        self.mats = []

    def mi(self, mat):
        if mat not in self.mats:
            self.mats.append(mat)
        return self.mats.index(mat)

    def tag(self, start, mat):
        self.bm.faces.ensure_lookup_table()
        idx = self.mi(mat)
        for i in range(start, len(self.bm.faces)):
            self.bm.faces[i].material_index = idx

    # ---- primitives
    def box(self, mat, center, size, rot=(0, 0, 0)):
        bm = self.bm
        start = len(bm.faces)
        M = (Matrix.Translation(Vector(center))
             @ Euler(rot, "XYZ").to_matrix().to_4x4()
             @ Matrix.Diagonal((size[0], size[1], size[2], 1.0)))
        bmesh.ops.create_cube(bm, size=1.0, matrix=M)
        self.tag(start, mat)

    def cyl(self, mat, center, r, depth, axis="Z", segs=12, r2=None, rot=(0, 0, 0)):
        bm = self.bm
        start = len(bm.faces)
        M = (Matrix.Translation(Vector(center))
             @ AXIS[axis]
             @ Euler(rot, "XYZ").to_matrix().to_4x4())
        bmesh.ops.create_cone(bm, cap_ends=True, cap_tris=False, segments=segs,
                              radius1=r, radius2=(r if r2 is None else r2),
                              depth=depth, matrix=M)
        self.tag(start, mat)

    def ngon(self, mat, cx, cy, rx, ry, z0, z1, n=8, rot=None, top_scale=1.0):
        """N-gon frustum/prism along Z. rot = vertex phase (default PI/n)."""
        if rot is None:
            rot = PI / n
        bm = self.bm
        mi = self.mi(mat)
        bot, top = [], []
        for k in range(n):
            a = rot + 2 * PI * k / n
            ca, sa = math.cos(a), math.sin(a)
            bot.append(bm.verts.new((cx + rx * ca, cy + ry * sa, z0)))
            top.append(bm.verts.new((cx + rx * top_scale * ca, cy + ry * top_scale * sa, z1)))
        f = bm.faces.new(tuple(reversed(bot)))
        f.material_index = mi
        f = bm.faces.new(tuple(top))
        f.material_index = mi
        for k in range(n):
            nk = (k + 1) % n
            f = bm.faces.new((bot[k], bot[nk], top[nk], top[k]))
            f.material_index = mi

    def loft(self, mat, sections, cap=True):
        """sections: list of (y, [(x,z), ...]) with equal point counts."""
        bm = self.bm
        mi = self.mi(mat)
        rings = []
        for y, pts in sections:
            rings.append([bm.verts.new((x, y, z)) for (x, z) in pts])
        n = len(rings[0])
        for i in range(len(rings) - 1):
            a, b = rings[i], rings[i + 1]
            for k in range(n):
                nk = (k + 1) % n
                f = bm.faces.new((a[k], a[nk], b[nk], b[k]))
                f.material_index = mi
        if cap:
            f = bm.faces.new(tuple(reversed(rings[0])))
            f.material_index = mi
            f = bm.faces.new(tuple(rings[-1]))
            f.material_index = mi

    def hexa(self, mat, verts8):
        """Arbitrary hexahedron from 8 points (bottom 0-3, top 4-7)."""
        bm = self.bm
        mi = self.mi(mat)
        vs = [bm.verts.new(v) for v in verts8]
        faces = [(0, 1, 2, 3), (4, 5, 6, 7), (0, 1, 5, 4),
                 (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)]
        for ind in faces:
            f = bm.faces.new(tuple(vs[i] for i in ind))
            f.material_index = mi

    def finish(self, bevel_width=0.0, smooth=True):
        bmesh.ops.recalc_face_normals(self.bm, faces=self.bm.faces)
        me = bpy.data.meshes.new(self.name + "_Mesh")
        self.bm.to_mesh(me)
        self.bm.free()
        for m in self.mats:
            me.materials.append(MATS[m])
        ob = bpy.data.objects.new(self.name, me)
        self.coll.objects.link(ob)
        if smooth:
            for p in me.polygons:
                p.use_smooth = True
            me.use_auto_smooth = True
            me.auto_smooth_angle = math.radians(32)
        if bevel_width > 0:
            bpy.context.view_layer.objects.active = ob
            ob.select_set(True)
            mod = ob.modifiers.new("Bevel", "BEVEL")
            mod.width = bevel_width
            mod.segments = 1
            mod.limit_method = "ANGLE"
            mod.angle_limit = math.radians(40)
            bpy.ops.object.modifier_apply(modifier=mod.name)
            ob.select_set(False)
        return ob


# ---------------------------------------------------------------- hull data
HULL = [
    (-4.05, 0.015, 0.060, -0.020),
    (-3.70, 0.090, 0.115, -0.090),
    (-3.10, 0.220, 0.160, -0.180),
    (-2.30, 0.390, 0.205, -0.280),
    (-1.30, 0.535, 0.250, -0.360),
    (-0.20, 0.650, 0.275, -0.430),
    (0.90, 0.710, 0.280, -0.450),
    (2.00, 0.720, 0.270, -0.430),
    (2.90, 0.690, 0.245, -0.390),
    (3.55, 0.600, 0.205, -0.310),
    (3.95, 0.520, 0.170, -0.240),
    (4.02, 0.500, 0.155, -0.220),
]


def hull_at(y):
    """Linear interpolation (w, z_top, z_bot) along y."""
    if y <= HULL[0][0]:
        return HULL[0][1:]
    if y >= HULL[-1][0]:
        return HULL[-1][1:]
    for i in range(len(HULL) - 1):
        y0, w0, t0, b0 = HULL[i]
        y1, w1, t1, b1 = HULL[i + 1]
        if y0 <= y <= y1:
            t = (y - y0) / (y1 - y0)
            return (w0 + (w1 - w0) * t, t0 + (t1 - t0) * t, b0 + (b1 - b0) * t)
    return HULL[-1][1:]


def hull_profile(w, zt, zb):
    mid = zt - (zt - zb) * 0.40
    low = zb + (zt - zb) * 0.12
    return [
        (-0.45 * w, zt), (-0.85 * w, zt - 0.045), (-1.00 * w, mid),
        (-0.78 * w, low), (-0.28 * w, zb),
        (0.28 * w, zb), (0.78 * w, low), (1.00 * w, mid),
        (0.85 * w, zt - 0.045), (0.45 * w, zt),
    ]


def linspace(a, b, n):
    return [a + (b - a) * i / n for i in range(n + 1)]


# ---------------------------------------------------------------- builders
def build_hull(g):
    sections = []
    for y, w, zt, zb in HULL:
        sections.append((y, hull_profile(w, zt, zb)))
    g.loft("ArmorBlue", sections, cap=True)


def add_strake(g, mat, sx, y0, y1, n=3, out=0.032, z_shift=0.0, depth=0.20):
    sections = []
    for y in linspace(y0, y1, n):
        w, zt, zb = hull_at(y)
        zt2 = zt + z_shift
        pts = [
            (sx * 0.55 * w, zt2 + 0.012),
            (sx * (0.88 * w + out * 0.55), zt2 - 0.010),
            (sx * (1.00 * w + out), zt2 - 0.075),
            (sx * (0.99 * w + out * 0.65), zt2 - 0.150),
            (sx * (0.86 * w), zt2 - depth),
        ]
        sections.append((y, pts))
    g.loft(mat, sections, cap=True)


def build_strakes(g):
    for sx in (-1, 1):
        # raised upper armor strakes (gaps = panel seams)
        for (y0, y1) in [(-2.78, -1.30), (-1.12, 0.38), (0.55, 2.45), (2.65, 3.55)]:
            add_strake(g, "ArmorLight", sx, y0, y1, n=2, out=0.028, z_shift=0.012)
        # dark lower skirt under the strake
        for (y0, y1) in [(-3.45, -2.85), (-2.78, -1.20), (1.0, 3.5)]:
            add_strake(g, "ArmorDark", sx, y0, y1, n=2, out=0.018,
                       z_shift=-0.105, depth=0.16)


def add_side_block(g, sx, y0, y1, x_in, x_out, z0, z1,
                   top_plate=True, panel=True, orange=True):
    yc, yl = (y0 + y1) / 2, (y1 - y0)
    zc, zh = (z0 + z1) / 2, (z1 - z0)
    xc, xl = sx * (x_in + x_out) / 2, (x_out - x_in)
    g.box("ArmorBlue", (xc, yc, zc), (xl, yl, zh))
    if top_plate:
        g.box("ArmorLight", (sx * (x_out - 0.035), yc, z1 + 0.014),
              (xl - 0.05, yl - 0.08, 0.032))
        g.box("ArmorLight", (sx * (x_out - 0.030), yc, z1 + 0.036),
              (0.115, yl - 0.10, 0.040), rot=(0, -sx * math.radians(32), 0))
        g.box("ArmorDark", (sx * (x_in + 0.05), yc, z1 + 0.006),
              (0.07, yl - 0.16, 0.03))
    if panel:
        g.box("ArmorDark", (sx * (x_out + 0.002), yc + 0.02, zc + 0.015),
              (0.012, yl * 0.56, zh * 0.42))
        g.box("ArmorLight", (sx * (x_out - 0.004), yc - yl * 0.30, zc - zh * 0.18),
              (0.014, yl * 0.20, 0.05))
    if orange:
        ox = sx * (x_out + 0.003)
        # dark housing + orange window strip, kept nearly flush with the armor face
        g.box("Black", (ox, yc + yl * 0.12, zc + 0.045),
              (0.010, min(0.34, yl * 0.42) + 0.04, 0.062))
        g.box("Orange", (ox + sx * 0.004, yc + yl * 0.12, zc + 0.045),
              (0.010, min(0.34, yl * 0.42), 0.034))
        # small vents
        for dy in (-0.18, -0.10, -0.02):
            g.box("Black", (sx * (x_out + 0.003), yc + yl * dy, zc - 0.085),
                  (0.010, 0.055, 0.022))


def build_side_blocks(g):
    specs = [
        # y0, y1, x_in, x_out, z0, z1
        (-1.98, -0.88, 0.50, 0.700, -0.32, 0.030),
        (-0.76, 0.96, 0.57, 0.786, -0.34, 0.070),
        (1.10, 2.52, 0.61, 0.786, -0.32, 0.090),
        (2.68, 3.52, 0.52, 0.768, -0.28, 0.070),
    ]
    for sx in (-1, 1):
        for sp in specs:
            add_side_block(g, sx, *sp)


def build_deck(g):
    # deck armor plates (slightly lifted thin lofts)
    def deck_plate(mat, y0, y1, hw0, hw1, lift=0.0, thick=0.03, n=3):
        sections = []
        for y in linspace(y0, y1, n):
            w, zt, zb = hull_at(y)
            t = (y - y0) / (y1 - y0) if y1 != y0 else 0
            hw = hw0 + (hw1 - hw0) * t
            z = zt + lift
            pts = [(-hw, z), (hw, z), (hw, z + thick), (-hw, z + thick)]
            sections.append((y, pts))
        g.loft(mat, sections, cap=True)

    deck_plate("ArmorLight", -3.35, -0.55, 0.085, 0.235, lift=0.010, thick=0.028, n=4)
    deck_plate("ArmorBlue", -0.45, 0.50, 0.250, 0.265, lift=0.012, thick=0.026, n=2)
    deck_plate("ArmorLight", 0.60, 3.42, 0.295, 0.320, lift=0.008, thick=0.026, n=4)
    # raised prow spine (chisel ridge)
    deck_plate("ArmorLight", -3.96, -2.55, 0.012, 0.085, lift=0.020, thick=0.050, n=3)
    deck_plate("ArmorBlue", -2.55, -1.45, 0.085, 0.130, lift=0.020, thick=0.040, n=2)

    # dark seams across fore deck
    for y in (-3.10, -2.72, -2.30, -1.25, -0.95, 0.05, 0.32, 0.72, 2.62, 3.02, 3.28):
        w, zt, zb = hull_at(y)
        hw = min(0.28, 0.42 * w)
        g.box("ArmorDark", (0, y, zt + 0.026), (hw * 1.75, 0.028, 0.020))

    # deck greeble tiles (armor tiles / hatches)
    tiles = [
        (-2.93, -0.15, 0.10, 0.22, 0.022),
        (-2.93, 0.15, 0.10, 0.22, 0.022),
        (-2.55, -0.12, 0.08, 0.18, 0.020),
        (-1.30, 0.19, 0.10, 0.22, 0.022),
        (-1.30, -0.19, 0.10, 0.22, 0.022),
        (-0.92, 0.21, 0.09, 0.18, 0.020),
        (-0.92, -0.21, 0.09, 0.18, 0.020),
        (0.72, 0.31, 0.12, 0.26, 0.026),
        (0.72, -0.31, 0.12, 0.26, 0.026),
        (2.72, 0.30, 0.11, 0.24, 0.026),
        (2.72, -0.30, 0.11, 0.24, 0.026),
        (3.02, 0.21, 0.09, 0.22, 0.024),
        (3.02, -0.21, 0.09, 0.22, 0.024),
    ]
    for y, x, hw, yl, zoff in tiles:
        w, zt, zb = hull_at(y)
        g.box("ArmorLight", (x, y, zt + zoff), (hw * 2, yl, 0.022))
        g.box("ArmorDark", (x, y, zt + zoff + 0.010), (hw * 1.1, yl * 0.55, 0.012))

    # vent grilles near bow and mid deck
    for yc in (-3.18, -1.58, -0.72, 0.88, 2.86):
        w, zt, zb = hull_at(yc)
        for dx in (-0.035, 0.0, 0.035):
            g.box("Black", (dx, yc, zt + 0.040), (0.022, 0.16, 0.014))

    # bow sensor tab
    g.box("ArmorDark", (0, -3.62, hull_at(-3.62)[1] + 0.055), (0.07, 0.16, 0.045))
    g.box("Steel", (0, -3.70, hull_at(-3.62)[1] + 0.082), (0.025, 0.035, 0.03))
    # fore deck orange markers
    for sx in (-1, 1):
        g.box("Orange", (sx * 0.14, -2.05, hull_at(-2.05)[1] + 0.045), (0.020, 0.12, 0.018))
        g.box("Orange", (sx * 0.205, -0.85, hull_at(-0.85)[1] + 0.045), (0.018, 0.10, 0.018))


def add_window_ring(g, cx, cy, z, rx, ry, count=8, face_phase=0.0,
                    radial=0.02, tangent=0.12, height=0.045,
                    angles_deg=None, mat="Orange"):
    """Place window boxes on n-gon facets (faces at angles face_phase + 2pi k/n)."""
    ap = math.cos(PI / count)
    if angles_deg is None:
        angs = [face_phase + 2 * PI * k / count for k in range(count)]
    else:
        angs = [math.radians(a) for a in angles_deg]
    for a in angs:
        px = cx + (rx * ap + radial * 0.5 + 0.006) * math.cos(a)
        py = cy + (ry * ap + radial * 0.5 + 0.006) * math.sin(a)
        g.box(mat, (px, py, z), (radial, tangent, height), rot=(0, 0, a))


def build_tower(g):
    ty = 1.55
    # base deckhouse + buttress plates
    g.ngon("ArmorBlue", 0, ty, 0.44, 0.58, 0.255, 0.405, n=8)
    g.box("ArmorDark", (0, ty - 0.58, 0.33), (0.30, 0.16, 0.13))
    g.box("ArmorDark", (0, ty + 0.58, 0.31), (0.26, 0.14, 0.11))
    for sx in (-1, 1):
        g.box("ArmorBlue", (sx * 0.36, ty - 0.34, 0.36), (0.16, 0.26, 0.10),
              rot=(0, 0, sx * math.radians(18)))
        g.box("ArmorBlue", (sx * 0.38, ty + 0.30, 0.34), (0.15, 0.24, 0.10),
              rot=(0, 0, -sx * math.radians(18)))
        g.box("ArmorLight", (sx * 0.44, ty, 0.44), (0.055, 0.34, 0.05))
    # base ring windows (tier 0)
    add_window_ring(g, 0, ty, 0.355, 0.44, 0.58, count=8,
                    angles_deg=[-112.5, -90, -67.5], tangent=0.11, height=0.04)

    # drum 1 + windows + roof 1
    g.ngon("ArmorDark", 0, ty, 0.315, 0.405, 0.405, 0.505, n=8)
    add_window_ring(g, 0, ty, 0.458, 0.315, 0.405, count=8,
                    angles_deg=[-135, -90, -45, 0, 45, 90, 135, 180],
                    tangent=0.115, height=0.042)
    g.ngon("ArmorBlue", 0, ty, 0.475, 0.615, 0.505, 0.560, n=8)
    g.ngon("ArmorLight", 0, ty, 0.410, 0.530, 0.560, 0.582, n=8)

    # drum 2 + windows + roof 2
    g.ngon("ArmorDark", 0, ty, 0.250, 0.325, 0.582, 0.668, n=8)
    add_window_ring(g, 0, ty, 0.628, 0.250, 0.325, count=8,
                    angles_deg=[-112.5, -90, -67.5, 0, 180],
                    tangent=0.095, height=0.038)
    g.ngon("ArmorBlue", 0, ty, 0.345, 0.430, 0.668, 0.712, n=8)
    g.ngon("ArmorLight", 0, ty, 0.290, 0.360, 0.712, 0.730, n=8)

    # drum 3 / top block / roof 3
    g.ngon("ArmorDark", 0, ty, 0.155, 0.205, 0.730, 0.788, n=8)
    add_window_ring(g, 0, ty, 0.760, 0.155, 0.205, count=8,
                    angles_deg=[-135, -90, -45, 45, 135],
                    tangent=0.065, height=0.026)
    g.ngon("ArmorBlue", 0, ty, 0.225, 0.290, 0.788, 0.820, n=8)
    g.ngon("ArmorLight", 0, ty, 0.175, 0.225, 0.820, 0.836, n=8)
    g.box("ArmorDark", (0, ty, 0.852), (0.17, 0.22, 0.038))

    # radar dome / mast / crossbars / antennas - top exactly 0.900
    g.box("Steel", (0, ty, 0.878), (0.115, 0.07, 0.026))
    g.box("ArmorLight", (0, ty, 0.892), (0.075, 0.05, 0.020))
    g.cyl("Steel", (0, ty, 0.870), 0.016, 0.060, axis="Z", segs=10)   # 0.840..0.900
    g.box("Steel", (0, ty - 0.005, 0.880), (0.19, 0.022, 0.016))
    g.box("Gunmetal", (0, ty, 0.842), (0.24, 0.11, 0.022))
    # side antenna posts (top 0.900)
    for sx in (-1, 1):
        g.cyl("Steel", (sx * 0.10, ty + 0.02, 0.858), 0.007, 0.084, axis="Z", segs=8)
        g.box("ArmorDark", (sx * 0.135, ty + 0.02, 0.822), (0.045, 0.045, 0.035))
        g.cyl("Steel", (sx * 0.205, ty + 0.05, 0.805), 0.007, 0.070, axis="Z", segs=8,
              rot=(math.radians(sx * 14), 0, 0))
    # small sensor dish on roof 2 front
    g.cyl("Steel", (0.17, ty - 0.36, 0.746), 0.050, 0.022, axis="Y", segs=14,
          rot=(0, 0, 0))
    g.cyl("Gunmetal", (0.17, ty - 0.37, 0.746), 0.028, 0.030, axis="Y", segs=12)


def build_turrets(g, hps):
    # ---- forward main turret near bow, twin barrels facing -Y
    fy = -1.85
    zdeck = hull_at(fy)[1]
    g.cyl("ArmorLight", (0, fy, zdeck + 0.038), 0.195, 0.045, axis="Z", segs=20)
    g.cyl("Gunmetal", (0, fy, zdeck + 0.064), 0.165, 0.036, axis="Z", segs=20)
    g.ngon("ArmorBlue", 0, fy, 0.150, 0.185, zdeck + 0.080, zdeck + 0.165, n=8)
    g.box("ArmorLight", (0, fy - 0.015, zdeck + 0.180), (0.20, 0.24, 0.030))
    g.box("ArmorDark", (0, fy + 0.10, zdeck + 0.155), (0.14, 0.11, 0.055))
    g.box("Black", (0, fy - 0.205, zdeck + 0.118), (0.115, 0.035, 0.050))
    zb = zdeck + 0.118
    for sx in (-1, 1):
        bx = sx * 0.052
        g.cyl("Gunmetal", (bx, fy - 0.37, zb), 0.021, 0.40, axis="Y", segs=10)
        g.cyl("Steel", (bx, fy - 0.585, zb), 0.026, 0.055, axis="Y", segs=10)
        g.cyl("Black", (bx, fy - 0.615, zb), 0.017, 0.025, axis="Y", segs=10)
    g.box("Orange", (0.105, fy + 0.02, zdeck + 0.135), (0.018, 0.075, 0.022))
    g.box("Orange", (-0.105, fy + 0.02, zdeck + 0.135), (0.018, 0.075, 0.022))
    hps["HP_Turret_Fore"] = (0, fy, zdeck + 0.15)
    hps["HP_Muzzle_Fore_L"] = (0.052, fy - 0.62, zb)
    hps["HP_Muzzle_Fore_R"] = (-0.052, fy - 0.62, zb)

    # ---- two side secondary turrets on flank blocks (fore-facing single barrel)
    sy = 0.20
    for sx, tag in ((1, "Starboard"), (-1, "Port")):
        sx_x = sx * 0.675
        sz = 0.075
        g.cyl("ArmorLight", (sx_x, sy, sz + 0.035), 0.105, 0.050, axis="Z", segs=16)
        g.cyl("Gunmetal", (sx_x, sy, sz + 0.065), 0.085, 0.034, axis="Z", segs=16)
        g.ngon("ArmorBlue", sx_x, sy, 0.074, 0.092, sz + 0.080, sz + 0.150, n=8)
        g.box("ArmorLight", (sx_x, sy - 0.01, sz + 0.160), (0.11, 0.13, 0.025))
        g.cyl("Gunmetal", (sx_x, sy - 0.235, sz + 0.112), 0.017, 0.31, axis="Y", segs=10)
        g.cyl("Steel", (sx_x, sy - 0.405, sz + 0.112), 0.022, 0.045, axis="Y", segs=10)
        hps["HP_Turret_%s_2" % tag] = (sx_x, sy, sz + 0.12)
        hps["HP_Muzzle_%s_2" % tag] = (sx_x, sy - 0.43, sz + 0.112)

    # ---- small deck CIWS / sensor turret on aft deck? (tower flanks keep clean)


def build_engines(g, hps):
    # main engine housings and nozzles at stern (+Y up to 4.05)
    for sx in (-1, 1):
        x = 0.295 * sx
        z = -0.025
        # blue armored engine block over each nozzle
        g.box("ArmorBlue", (x, 3.62, z + 0.155), (0.30, 0.58, 0.15))
        g.box("ArmorLight", (x, 3.63, z + 0.238), (0.25, 0.46, 0.026))
        g.box("ArmorDark", (x, 3.88, z + 0.095), (0.33, 0.12, 0.14))
        # outer shroud (front radius1 -> rear radius2), shortened to expose glow bell
        g.cyl("Gunmetal", (x, 3.79, z), 0.112, 0.36, axis="Y", segs=20, r2=0.172)
        g.cyl("ArmorDark", (x, 3.74, z), 0.192, 0.085, axis="Y", segs=20)
        g.cyl("ArmorDark", (x, 3.965, z), 0.188, 0.050, axis="Y", segs=20)
        # glowing engine bell protruding aft (visible from side + rear)
        g.cyl("Cyan", (x, 4.000, z), 0.128, 0.084, axis="Y", segs=20, r2=0.162)
        # rear face: bright cyan ring around darker blue core
        g.cyl("Cyan", (x, 4.044, z), 0.140, 0.014, axis="Y", segs=20)
        g.cyl("EngineCore", (x, 4.049, z), 0.088, 0.016, axis="Y", segs=20)
        # nozzle petals around rim
        for k in range(8):
            a = PI / 8 + k * PI / 4
            g.box("Gunmetal", (x + 0.182 * math.cos(a), 3.975, z + 0.182 * math.sin(a)),
                  (0.038, 0.070, 0.040), rot=(0, -a, 0))
        hps["HP_Engine_Main_%s" % ("R" if sx > 0 else "L")] = (x, 4.05, z)
        # secondary small dark nozzles around main
        for (dx, dz, rr) in ((sx * 0.125, 0.245, 0.050), (sx * 0.185, -0.225, 0.056)):
            nx = x + dx
            g.cyl("Gunmetal", (nx, 3.86, z + dz), rr * 0.78, 0.30, axis="Y",
                  segs=14, r2=rr)
            g.cyl("Black", (nx, 4.012, z + dz), rr * 0.80, 0.020, axis="Y", segs=14)

        # side thruster pod at beam edge x = 0.80
        g.cyl("ArmorDark", (sx * 0.665, 3.30, 0.00), 0.145, 0.060, axis="X", segs=16)
        g.cyl("Gunmetal", (sx * 0.730, 3.30, 0.00), 0.112, 0.140, axis="X", segs=18)
        g.cyl("Black", (sx * 0.794, 3.30, 0.00), 0.080, 0.030, axis="X", segs=18)
        g.cyl("Steel", (sx * 0.792, 3.30, 0.00), 0.030, 0.040, axis="X", segs=12)
        # armor bracket around thruster
        g.box("ArmorBlue", (sx * 0.665, 3.22, 0.085), (0.16, 0.34, 0.10))
        g.box("ArmorLight", (sx * 0.665, 3.22, 0.145), (0.13, 0.26, 0.024))

    # central stern core (vertical octagonal stack + orange slit)
    g.cyl("Gunmetal", (0, 3.76, -0.02), 0.135, 0.50, axis="Y", segs=8, r2=0.125)
    g.box("Steel", (0, 4.015, -0.02), (0.145, 0.075, 0.294))
    g.box("ArmorDark", (0, 4.030, 0.075), (0.115, 0.050, 0.095))
    g.box("ArmorDark", (0, 4.030, -0.115), (0.115, 0.050, 0.095))
    g.box("Orange", (0, 4.050, -0.02), (0.036, 0.014, 0.155))
    g.box("Steel", (0, 4.045, 0.155), (0.090, 0.020, 0.042))
    hps["HP_Engine_Center"] = (0, 4.05, -0.02)

    # blue aft side armor shoulders wrapping engines
    for sx in (-1, 1):
        g.box("ArmorBlue", (sx * 0.545, 3.72, 0.145), (0.28, 0.42, 0.13),
              rot=(0, 0, sx * math.radians(-8)))
        g.box("ArmorLight", (sx * 0.565, 3.62, 0.215), (0.23, 0.30, 0.026),
              rot=(0, 0, sx * math.radians(-8)))
        g.box("ArmorDark", (sx * 0.52, 3.50, -0.22), (0.30, 0.44, 0.13))
    g.box("ArmorDark", (0, 3.52, -0.315), (0.52, 0.52, 0.12))
    g.box("ArmorBlue", (0, 3.45, -0.355), (0.32, 0.40, 0.055))


def add_fin_plate(g, mat, sx, ry0, ry1, ty0, ty1, rx, tx, rz, tz, th=0.020):
    def P(x, y, z):
        return (sx * x, y, z)
    verts = [
        P(rx - th, ry0, rz), P(rx + th, ry0, rz), P(rx + th, ry1, rz), P(rx - th, ry1, rz),
        P(tx - th, ty0, tz), P(tx + th, ty0, tz), P(tx + th, ty1, tz), P(tx - th, ty1, tz),
    ]
    g.hexa(mat, verts)


def build_ventral(g):
    # central ventral keel blade (deepest point reaches z=-0.90)
    secs = [
        (-1.55, 0.018, -0.30, -0.39),
        (-1.00, 0.040, -0.34, -0.55),
        (-0.30, 0.062, -0.39, -0.72),
        (0.45, 0.072, -0.42, -0.86),
        (0.95, 0.075, -0.42, -0.900),
        (1.65, 0.066, -0.42, -0.82),
        (2.35, 0.050, -0.40, -0.66),
        (2.95, 0.030, -0.36, -0.48),
    ]
    sections = []
    for y, hw, ztop, zbot in secs:
        pts = [(hw, ztop), (hw * 0.34, zbot), (-hw * 0.34, zbot), (-hw, ztop)]
        sections.append((y, pts))
    g.loft("ArmorDark", sections, cap=True)
    # thin lighter armor strip on the keel
    secs2 = [(y, hw * 1.35, ztop - 0.01, ztop - 0.10) for (y, hw, ztop, zbot) in secs[2:6]]
    sections2 = []
    for y, hw, ztop, zbot in secs2:
        sections2.append((y, [(hw, ztop), (hw * 0.55, zbot), (-hw * 0.55, zbot), (-hw, ztop)]))
    g.loft("ArmorBlue", sections2, cap=True)

    # side fins (swept, mirror both sides)
    for sx in (-1, 1):
        add_fin_plate(g, "ArmorBlue", sx, 0.50, 1.70, 1.05, 1.95,
                      0.29, 0.455, -0.335, -0.720, th=0.022)
        add_fin_plate(g, "ArmorDark", sx, 0.62, 1.66, 1.12, 1.90,
                      0.30, 0.44, -0.36, -0.705, th=0.012)
        add_fin_plate(g, "ArmorBlue", sx, 2.02, 2.94, 2.30, 3.12,
                      0.41, 0.545, -0.280, -0.600, th=0.020)
        add_fin_plate(g, "ArmorBlue", sx, -1.62, -0.86, -1.28, -0.64,
                      0.275, 0.345, -0.235, -0.440, th=0.016)

    # ventral greeble pods / skids
    pods = [
        ((0.30, 0.10, -0.48), (0.16, 0.42, 0.08)),
        ((0.26, -1.15, -0.38), (0.14, 0.32, 0.06)),
        ((0.38, 2.75, -0.42), (0.12, 0.30, 0.06)),
    ]
    for sx in (-1, 1):
        for c, s in pods:
            g.box("ArmorDark", (sx * c[0], c[1], c[2]), s)
        g.box("ArmorDark", (sx * 0.52, 3.15, -0.36), (0.14, 0.34, 0.09))
        g.box("Orange", (sx * 0.585, 3.15, -0.345), (0.014, 0.14, 0.022))
    g.box("ArmorDark", (0, -0.35, -0.43), (0.24, 0.72, 0.085))
    g.box("ArmorBlue", (0, 1.85, -0.43), (0.22, 0.85, 0.07))


def build_flank_windows(g):
    """Long orange window strip along bow/mid flank strake."""
    for sx in (-1, 1):
        for yc in (-2.46, -2.06, -1.66, -1.26):
            w, zt, zb = hull_at(yc)
            x = 0.955 * w + 0.020
            z = zt - 0.070
            g.box("Black", (sx * (x + 0.002), yc, z), (0.014, 0.30, 0.060))
            g.box("Orange", (sx * (x + 0.008), yc, z), (0.010, 0.24, 0.032))
        # lower bow flank marker
        for yc in (-3.20, -2.74):
            w, zt, zb = hull_at(yc)
            x = 0.90 * w + 0.010
            z = zt - 0.085
            g.box("Black", (sx * (x + 0.002), yc, z), (0.014, 0.22, 0.048))
            g.box("Orange", (sx * (x + 0.008), yc, z), (0.010, 0.16, 0.026))


def build_greebles(g, hps):
    # ---- side hull detail clusters (pipes, boxes, plates)
    for sx in (-1, 1):
        # longitudinal light rail along upper hull beneath strake
        g.box("Steel", (sx * 0.724, 0.72, -0.155), (0.026, 1.70, 0.026))
        g.box("ArmorDark", (sx * 0.715, -1.75, -0.175), (0.028, 0.95, 0.034))
        # twin small pipes / conduits near midship
        for dy in (-0.45, 0.02, 0.50):
            g.cyl("Steel", (sx * 0.748, 0.25 + dy, -0.10), 0.018, 0.36, axis="Y", segs=8)
        # white hull marking block (tiny stencil plate)
        g.box("White", (sx * 0.791, 0.72, 0.020), (0.008, 0.12, 0.055))
        g.box("White", (sx * 0.791, 0.86, 0.020), (0.008, 0.07, 0.055))
        # greeble boxes on side blocks
        for (yc, zc, yl, zh) in [(0.15, -0.205, 0.32, 0.085),
                                 (1.55, -0.195, 0.36, 0.085),
                                 (-1.42, -0.185, 0.26, 0.075)]:
            g.box("Steel", (sx * 0.778, yc, zc), (0.026, yl, zh - 0.025))
            g.box("Black", (sx * 0.790, yc, zc), (0.010, yl * 0.72, zh - 0.042))
        # raised armor rib plates along the flank blocks
        for yc in (-0.55, 0.52, 1.24, 2.34):
            g.box("ArmorLight", (sx * 0.774, yc, 0.035), (0.024, 0.11, 0.09),
                  rot=(math.radians(sx * 5), 0, 0))
        # extra deck-edge antenna/sensor nubs
        g.box("Steel", (sx * 0.31, 2.30, 0.305), (0.035, 0.12, 0.035))
        g.cyl("Steel", (sx * 0.33, 2.30, 0.345), 0.012, 0.075, axis="Z", segs=8)

    # ---- fore-mid deck fittings: crates, hatches
    for (x, y, sx_, sy_, sz_, m) in [
        (0.20, -0.55, 0.12, 0.16, 0.055, "ArmorDark"),
        (-0.20, -0.55, 0.12, 0.16, 0.055, "ArmorDark"),
        (0.16, -2.62, 0.09, 0.12, 0.040, "Steel"),
        (-0.16, -2.62, 0.09, 0.12, 0.040, "Steel"),
        (0.0, -0.78, 0.22, 0.09, 0.040, "ArmorDark"),
    ]:
        w, zt, zb = hull_at(y)
        g.box(m, (x, y, zt + 0.05 + sz_ / 2), (sx_, sy_, sz_))
    # stern small fittings beside tower
    for sx in (-1, 1):
        g.box("ArmorLight", (sx * 0.46, 1.30, 0.300), (0.14, 0.20, 0.030))
        g.box("ArmorLight", (sx * 0.48, 2.35, 0.300), (0.13, 0.18, 0.030))
        g.box("Orange", (sx * 0.36, 2.52, 0.292), (0.035, 0.09, 0.020))

    # ---- hardpoints empties (not mesh)
    hps["HP_Aim"] = (0.0, -4.05, 0.075)
    hps["HP_Sensor_Bow"] = (0.0, -3.70, 0.16)
    hps["HP_Camera_Chase"] = (0.0, 6.40, 2.20)
    hps["HP_Formation"] = (0.0, 0.0, 0.0)


# ---------------------------------------------------------------- assembly
def main():
    bpy.ops.wm.read_factory_settings(use_empty=True)
    scene = bpy.context.scene
    scene.unit_settings.system = "METRIC"
    scene.unit_settings.scale_length = 1.0
    build_materials()

    coll = bpy.data.collections.new("Battleship")
    scene.collection.children.link(coll)
    root = bpy.data.objects.new("Battleship_Root", None)
    root.empty_display_type = "PLAIN_AXES"
    root.empty_display_size = 0.35
    coll.objects.link(root)

    hps = {}

    g_hull = Group("Battleship_Hull", coll)
    build_hull(g_hull)
    build_strakes(g_hull)

    g_armor = Group("Battleship_Armor", coll)
    build_side_blocks(g_armor)
    build_deck(g_armor)
    build_flank_windows(g_armor)
    build_ventral(g_armor)

    g_tower = Group("Battleship_Superstructure", coll)
    build_tower(g_tower)
    build_turrets(g_tower, hps)
    build_engines(g_tower, hps)

    g_detail = Group("Battleship_Greebles", coll)
    build_greebles(g_detail, hps)

    objs = []
    objs.append(g_hull.finish(bevel_width=0.006))
    objs.append(g_armor.finish(bevel_width=0.005))
    objs.append(g_tower.finish(bevel_width=0.004))
    objs.append(g_detail.finish(bevel_width=0.0))

    for ob in objs:
        ob.parent = root

    # ---- bounds before normalize
    def mesh_bounds(objs):
        mins = Vector((1e9, 1e9, 1e9))
        maxs = Vector((-1e9, -1e9, -1e9))
        for ob in objs:
            for v in ob.data.vertices:
                co = v.co
                for i in range(3):
                    mins[i] = min(mins[i], co[i])
                    maxs[i] = max(maxs[i], co[i])
        return mins, maxs

    mins, maxs = mesh_bounds(objs)
    ext = maxs - mins
    print("PRE_BOUNDS min", tuple(round(x, 4) for x in mins),
          "max", tuple(round(x, 4) for x in maxs),
          "ext", tuple(round(x, 4) for x in ext))
    center = (mins + maxs) / 2.0
    scale = Vector((TARGET[0] / ext.x, TARGET[1] / ext.y, TARGET[2] / ext.z))
    print("NORM_SCALE", tuple(round(s, 5) for s in scale))
    for ob in objs:
        for v in ob.data.vertices:
            v.co.x = (v.co.x - center.x) * scale.x
            v.co.y = (v.co.y - center.y) * scale.y
            v.co.z = (v.co.z - center.z) * scale.z
        ob.data.update()
    # empties follow same transform
    for name, p in hps.items():
        e = bpy.data.objects.new(name, None)
        e.empty_display_type = "SPHERE"
        e.empty_display_size = 0.06
        e.location = ((p[0] - center.x) * scale.x,
                      (p[1] - center.y) * scale.y,
                      (p[2] - center.z) * scale.z)
        e.parent = root
        coll.objects.link(e)

    mins, maxs = mesh_bounds(objs)
    ext = maxs - mins
    print("FINAL_BOUNDS min", tuple(round(x, 4) for x in mins),
          "max", tuple(round(x, 4) for x in maxs),
          "ext", tuple(round(x, 4) for x in ext))

    # stats
    tris = sum(len(p.loop_triangles) if p.loop_triangles else sum(len(p.vertices) - 2 for p in o.data.polygons)
               for o in objs for p in o.data.polygons) if False else 0
    total_tris = 0
    total_verts = 0
    total_polys = 0
    for ob in objs:
        me = ob.data
        me.calc_loop_triangles()
        total_tris += len(me.loop_triangles)
        total_verts += len(me.vertices)
        total_polys += len(me.polygons)
    print("STATS verts", total_verts, "polys", total_polys, "tris", total_tris)

    # ---------------------------------------------------------------- save blend
    blend_path = os.path.join(OUT_DIR, "battleship_procedural.blend")
    bpy.ops.wm.save_as_mainfile(filepath=blend_path)
    print("SAVED_BLEND", blend_path)

    # ---------------------------------------------------------------- render setup
    scene.render.engine = "CYCLES"
    scene.cycles.device = "CPU"
    scene.cycles.samples = 40
    scene.cycles.use_denoising = True
    scene.render.resolution_x = 832
    scene.render.resolution_y = 832
    scene.render.resolution_percentage = 100
    scene.render.image_settings.file_format = "PNG"
    scene.render.image_settings.color_mode = "RGB"
    scene.view_settings.view_transform = "Standard"
    scene.view_settings.look = "None"
    scene.view_settings.exposure = 0.0
    scene.render.film_transparent = False

    world = bpy.data.worlds.new("StudioWorld")
    scene.world = world
    world.use_nodes = True
    nt = world.node_tree
    nt.nodes.clear()
    out = nt.nodes.new("ShaderNodeOutputWorld")
    mix = nt.nodes.new("ShaderNodeMixShader")
    lp = nt.nodes.new("ShaderNodeLightPath")
    bg_amb = nt.nodes.new("ShaderNodeBackground")
    bg_cam = nt.nodes.new("ShaderNodeBackground")
    bg_amb.inputs["Color"].default_value = (0.72, 0.75, 0.79, 1.0)
    bg_amb.inputs["Strength"].default_value = 0.55
    bg_cam.inputs["Color"].default_value = (0.86, 0.87, 0.88, 1.0)
    bg_cam.inputs["Strength"].default_value = 1.0
    nt.links.new(lp.outputs["Is Camera Ray"], mix.inputs["Fac"])
    nt.links.new(bg_amb.outputs["Background"], mix.inputs[1])
    nt.links.new(bg_cam.outputs["Background"], mix.inputs[2])
    nt.links.new(mix.outputs["Shader"], out.inputs["Surface"])

    cam_data = bpy.data.cameras.new("PreviewCam")
    cam = bpy.data.objects.new("PreviewCam", cam_data)
    scene.collection.objects.link(cam)
    scene.camera = cam
    cam_data.type = "ORTHO"
    cam_data.clip_start = 0.01
    cam_data.clip_end = 200.0

    # three studio area lights updated per view (parented to camera basis)
    lights = []
    for name, energy, size in (("Key", 560.0, 6.0), ("Fill", 190.0, 7.0), ("Rim", 380.0, 5.0)):
        ld = bpy.data.lights.new(name, "AREA")
        ld.energy = energy
        ld.size = size
        lo = bpy.data.objects.new(name, ld)
        scene.collection.objects.link(lo)
        lights.append(lo)

    def place_camera(center_, right, up, zaxis, ortho_scale):
        """3x3 basis as columns + translation."""
        loc = Vector(center_) + Vector(zaxis).normalized() * 14.0
        R = Matrix.Identity(4)
        for i in range(3):
            R[i][0] = right[i]
            R[i][1] = up[i]
            R[i][2] = Vector(zaxis).normalized()[i]
            R[i][3] = loc[i]
        cam.matrix_world = R
        cam.data.ortho_scale = ortho_scale
        cam.data.type = "ORTHO"
        # lights relative to camera basis
        r, u, zv = Vector(right), Vector(up), Vector(zaxis).normalized()
        tgt = Vector(center_)
        pos = [
            tgt + r * 3.2 + u * 4.2 + zv * 5.5,
            tgt - r * 3.8 + u * 1.0 + zv * 4.2,
            tgt - r * 1.5 + u * 2.5 - zv * 4.5,
        ]
        tgt_light = tgt + Vector((0, 0, 0.0))
        for lo, p in zip(lights, pos):
            lo.location = p
            d = tgt_light - Vector(p)
            lo.rotation_euler = d.to_track_quat("-Z", "Y").to_euler()

    views = [
        # name, center, right, up, zaxis, ortho_scale
        ("FRONT", (0, 0, 0), (1, 0, 0), (0, 0, 1), (0, -1, 0), 2.32),
        ("BACK", (0, 0, 0), (-1, 0, 0), (0, 0, 1), (0, 1, 0), 2.32),
        ("LEFT", (0, 0, 0), (0, 1, 0), (0, 0, 1), (1, 0, 0), 9.20),
        ("RIGHT", (0, 0, 0), (0, -1, 0), (0, 0, 1), (-1, 0, 0), 9.20),
        ("TOP", (0, 0, 0), (0, -1, 0), (1, 0, 0), (0, 0, 1), 9.20),
        ("BOTTOM", (0, 0, 0), (0, -1, 0), (-1, 0, 0), (0, 0, -1), 9.20),
    ]
    for name, center_, right, up, zaxis, oscale in views:
        place_camera(center_, right, up, zaxis, oscale)
        scene.render.filepath = os.path.join(RENDER_DIR, "model_%s.png" % name)
        bpy.ops.render.render(write_still=True)
        print("RENDERED", name)

    # hero 3/4 view (perspective)
    cam.data.type = "PERSP"
    cam.data.lens = 55.0
    cam_loc = Vector((7.0, -10.0, 4.6))
    target = Vector((0, 0.0, -0.05))
    d = target - cam_loc
    cam.rotation_euler = d.to_track_quat("-Z", "Y").to_euler()
    cam.location = cam_loc
    right = cam.matrix_world.to_3x3() @ Vector((1, 0, 0))
    up = cam.matrix_world.to_3x3() @ Vector((0, 1, 0))
    zv = cam.matrix_world.to_3x3() @ Vector((0, 0, 1))
    pos = [
        Vector(cam_loc) + right * 3.0 + up * 4.0 + Vector((0, 0, 2.5)),
        Vector(cam_loc) - right * 4.0 + up * 1.0 + Vector((0, 0, 1.0)),
        Vector((-5, 8, 4)),
    ]
    for lo, p in zip(lights, pos):
        lo.location = p
        d2 = Vector((0, 0, 0)) - Vector(p)
        lo.rotation_euler = d2.to_track_quat("-Z", "Y").to_euler()
    scene.render.resolution_x = 1280
    scene.render.resolution_y = 800
    scene.render.filepath = os.path.join(RENDER_DIR, "model_HERO.png")
    bpy.ops.render.render(write_still=True)
    print("RENDERED HERO")

    # restore presentation camera to hero for the blend
    scene.render.resolution_x = 1280
    scene.render.resolution_y = 800
    bpy.ops.wm.save_as_mainfile(filepath=blend_path)

    # ---------------------------------------------------------------- export
    for o in bpy.context.selected_objects:
        o.select_set(False)
    root.select_set(True)
    for ch in root.children:
        ch.select_set(True)
    bpy.context.view_layer.objects.active = root
    glb_path = os.path.join(OUT_DIR, "battleship_procedural.glb")
    bpy.ops.export_scene.gltf(filepath=glb_path, export_format="GLB",
                              use_selection=True, export_yup=True,
                              export_apply=True, export_materials="EXPORT",
                              export_cameras=False, export_lights=False)
    print("EXPORTED_GLB", glb_path)

    # manifest
    manifest = {
        "name": "Battleship (Border Recon procedural low-poly)",
        "blender": "3.6.1",
        "axes_blender": "bow=-Y, up=+Z, starboard=+X",
        "axes_gltf_unity": "bow=+Z, up=+Y, starboard=+X",
        "origin": "bounding-box center of mesh; 1 unit = 1 km",
        "target_bounds": {"X_beam": 1.6, "Y_length": 8.1, "Z_height": 1.8},
        "final_bounds_min": [round(v, 4) for v in mins],
        "final_bounds_max": [round(v, 4) for v in maxs],
        "final_extents": [round(v, 4) for v in ext],
        "bounds_scale_applied": [round(v, 5) for v in scale],
        "vertices": total_verts,
        "polygons": total_polys,
        "triangles": total_tris,
        "mesh_objects": [o.name for o in objs],
        "materials": sorted(MATS.keys()),
        "hardpoints": {k: [round(x, 4) for x in v] for k, v in hps.items()},
    }
    with open(os.path.join(OUT_DIR, "battleship_procedural_manifest.json"), "w", encoding="utf-8") as f:
        json.dump(manifest, f, ensure_ascii=False, indent=2)
    print("DONE")


if __name__ == "__main__":
    main()
