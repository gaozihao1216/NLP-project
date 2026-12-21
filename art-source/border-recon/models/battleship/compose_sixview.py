# -*- coding: utf-8 -*-
"""Compose procedural model 6-view sheet + comparison against reference 03."""
import os
from PIL import Image, ImageDraw, ImageFont

PROJECT = r"D:\清华课程\大一上\NLP\project"
REN = os.path.join(PROJECT, "generated-images", "battleship_renders")
OUT = os.path.join(PROJECT, "generated-images")
REF = os.path.join(OUT, "边境侦察-战列舰六视图-着色.png")

CELL = 832
ORDER = [["FRONT", "TOP", "LEFT"], ["BACK", "BOTTOM", "RIGHT"]]

# background sample from render (pixel 5,5)
sample = Image.open(os.path.join(REN, "model_FRONT.png")).convert("RGB")
BG = sample.getpixel((5, 5))
print("BG", BG)

sheet = Image.new("RGB", (CELL * 3, CELL * 2), BG)
draw = ImageDraw.Draw(sheet)
font_label = ImageFont.truetype(r"C:\Windows\Fonts\arialbd.ttf", 48)
for r in range(2):
    for c in range(3):
        name = ORDER[r][c]
        im = Image.open(os.path.join(REN, "model_%s.png" % name)).convert("RGB")
        if im.size != (CELL, CELL):
            im = im.resize((CELL, CELL), Image.LANCZOS)
        x0, y0 = c * CELL, r * CELL
        sheet.paste(im, (x0, y0))
        # label at top center, matching the blueprint look
        bbox = draw.textbbox((0, 0), name, font=font_label)
        tw = bbox[2] - bbox[0]
        draw.text((x0 + (CELL - tw) / 2, y0 + 56), name, font=font_label, fill=(34, 38, 44))

sheet_path = os.path.join(OUT, "边境侦察-战列舰六视图-模型渲染.png")
sheet.save(sheet_path)
print("WROTE", sheet_path, sheet.size)

# comparison: reference on top, model below, with header bars
ref = Image.open(REF).convert("RGB")
W = ref.size[0]
HEADER = 76
comp = Image.new("RGB", (W, HEADER + ref.size[1] + HEADER + sheet.size[1] + 12), (245, 245, 246))
d = ImageDraw.Draw(comp)
font_h = ImageFont.truetype(r"C:\Windows\Fonts\msyhbd.ttc", 40)
font_s = ImageFont.truetype(r"C:\Windows\Fonts\msyh.ttc", 26)
comp.paste(ref, (0, HEADER))
d.text((40, 18), "参考：03 号着色六视图（用户选定设计）", font=font_h, fill=(25, 30, 36))
y2 = HEADER + ref.size[1]
comp.paste(sheet, (0, y2 + HEADER))
d.text((40, y2 + 18), "模型：Blender 参数化重建 · 六视图正交渲染", font=font_h, fill=(25, 30, 36))
# footer note
d.text((40, y2 + HEADER + sheet.size[1] - 46),
       "bounds 1.600 x 1.800 x 8.100 km (X x Z x Y)  |  21,712 tris  |  bpy procedural low-poly",
       font=font_s, fill=(70, 76, 84))
comp_path = os.path.join(OUT, "边境侦察-战列舰六视图-对照-模型vs03.png")
comp.save(comp_path)
print("WROTE", comp_path, comp.size)
