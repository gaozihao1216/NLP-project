"""把 source/wingman-icons/*.jpg 三张 AI 生成源图裁成圆形技能图标。

输出 256px 透明底母版（圆外 alpha=0，4x 超采样抗锯齿）到 Unity 的 Skills 目录，
并输出 24/32/48px 预览到 previews/。

- wingman_standard.jpg -> skill_wingman.png          释放普通僚机（替换旧图）
- wingman_guidance.jpg -> skill_guidance_wingman.png 释放制导僚机
- wingman_marker.jpg   -> skill_marker_wingman.png   释放热标记僚机
Run from repo root: python art-source/border-recon/skill-icons/cut_wingman_icons.py
"""
import os
from PIL import Image, ImageDraw

ROOT = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.abspath(os.path.join(ROOT, "..", "..", ".."))
SRC = os.path.join(ROOT, "source", "wingman-icons")
MASTER = os.path.join(REPO, "game", "Assets", "Game", "Art", "UI", "Skills")
PREVIEW = os.path.join(ROOT, "previews")
MASTER_PX = 256

# (源文件名, 输出名, (cx, cy, rx, ry))
# 参数按 1536x1536 源图量取：圆环外缘刚好贴裁切边，四角背景与右下角水印都在圆外。
ITEMS = [
    ("wingman_standard", "skill_wingman",          (775.0, 774.0, 718.0, 718.0)),
    ("wingman_guidance", "skill_guidance_wingman", (775.0, 766.0, 680.0, 680.0)),
    ("wingman_marker",   "skill_marker_wingman",   (768.5, 769.0, 709.0, 706.0)),
]


def cut(sheet, ellipse, size):
    cx, cy, rx, ry = ellipse
    ss = 4
    box = (int(round(cx - rx)), int(round(cy - ry)), int(round(cx + rx)), int(round(cy + ry)))
    crop = sheet.crop(box).resize((size * ss, size * ss), Image.LANCZOS).convert("RGBA")
    mask = Image.new("L", (size * ss, size * ss), 0)
    pad = ss * 1.0  # 留 1 输出像素安全边，避免切到金属外环
    ImageDraw.Draw(mask).ellipse([pad, pad, size * ss - pad - 1, size * ss - pad - 1], fill=255)
    crop.putalpha(mask)
    return crop.resize((size, size), Image.LANCZOS)


def main():
    os.makedirs(MASTER, exist_ok=True)
    os.makedirs(PREVIEW, exist_ok=True)
    for src_name, out_name, ellipse in ITEMS:
        sheet = Image.open(os.path.join(SRC, src_name + ".jpg")).convert("RGB")
        cut(sheet, ellipse, MASTER_PX).save(os.path.join(MASTER, out_name + ".png"), optimize=True)
        for sz in (24, 32, 48):
            cut(sheet, ellipse, sz).save(os.path.join(PREVIEW, f"{out_name}_{sz}.png"), optimize=True)
        print("cut", out_name, MASTER_PX)


if __name__ == "__main__":
    main()
