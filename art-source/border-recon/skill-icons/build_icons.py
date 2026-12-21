"""Render monochrome SVG sources to master PNGs (128px) and preview PNGs (24/32/48px).

7 个技能/武器图标已换成彩色圆形徽标（见 cut_color_icons.py），这里只渲染剩余 6 个单色图标，
避免覆盖彩色母版。彩色 7 张的旧单色 SVG 仍保留在 svg/ 作为回退参考。
Requires: pip install resvg-py
Run from repo root: python art-source/border-recon/skill-icons/build_icons.py
"""
import glob
import os
import resvg_py

ROOT = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.abspath(os.path.join(ROOT, "..", "..", ".."))
MASTER = os.path.join(REPO, "game", "Assets", "Game", "Art", "UI", "Skills")
PREVIEW = os.path.join(ROOT, "previews")

# 已由彩色截图裁切的图标：不覆盖母版
COLORED = {
    "cm_heat_flare", "cm_electromagnetic_jam", "sensor_active", "skill_wingman",
    "weapon_cannon", "weapon_beam", "weapon_secondary",
}
# 所有单色图标母版统一 128 px（矢量 SVG 渲染，保证任意显示尺寸清晰；实际显示大小由绘制处决定）
MASTER_PX = {}

os.makedirs(MASTER, exist_ok=True)
os.makedirs(PREVIEW, exist_ok=True)

for svg in sorted(glob.glob(os.path.join(ROOT, "svg", "*.svg"))):
    name = os.path.basename(svg)[:-4]
    if name in COLORED:
        print("skip colored", name)
        continue
    master_px = MASTER_PX.get(name, 128)
    with open(os.path.join(MASTER, name + ".png"), "wb") as f:
        f.write(resvg_py.svg_to_bytes(svg_path=svg, width=master_px, height=master_px))
    for size in (24, 32, 48):
        with open(os.path.join(PREVIEW, f"{name}_{size}.png"), "wb") as f:
            f.write(resvg_py.svg_to_bytes(svg_path=svg, width=size, height=size))
    print("rendered", name, master_px)
