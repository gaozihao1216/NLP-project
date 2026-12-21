"""从 source/color-sheet.jpg 裁出 7 个彩色圆形图标 -> 256px 透明底母版 + 24/32/48 预览。

源图是 7 张卡片（上排 4、下排 3）的截图；每张卡片里一个圆形徽标。
裁切用 4x 超采样圆形遮罩（圆外全透明、边缘抗锯齿），再缩到 256px。
Run from repo root: python art-source/border-recon/skill-icons/cut_color_icons.py
"""
import os
from PIL import Image, ImageDraw

ROOT = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.abspath(os.path.join(ROOT, "..", "..", ".."))
SHEET = os.path.join(ROOT, "source", "color-sheet.jpg")
MASTER = os.path.join(REPO, "game", "Assets", "Game", "Art", "UI", "Skills")
PREVIEW = os.path.join(ROOT, "previews")
MASTER_PX = 256

# 卡片在 1455x732 截图里的矩形 (x0, x1, y0, y1) 与圆 (cx, cy, r, 相对卡片左上角)
# 顺序：热诱弹、电磁屏蔽、主动探测、释放僚机、主炮、镭射炮、制导炮弹
ITEMS = [
    ("cm_heat_flare",            (21, 360, 9, 361),    (172.2, 175.8, 166.0)),
    ("cm_electromagnetic_jam",   (374, 725, 9, 361),   (175.8, 175.8, 149.0)),
    ("sensor_active",            (732, 1084, 9, 361),  (174.6, 177.0, 152.0)),
    ("skill_wingman",            (1091, 1442, 9, 361), (175.8, 175.8, 154.0)),
    ("weapon_cannon",            (21, 360, 368, 719),  (171.0, 175.8, 172.0)),
    ("weapon_beam",              (374, 725, 368, 719), (173.4, 175.8, 149.0)),
    ("weapon_secondary",         (732, 1084, 368, 719),(177.0, 175.8, 155.0)),
]


def cut(sheet, card, circle, size):
    x0, x1, y0, y1 = card
    cx, cy, r = circle
    crop = sheet.crop((x0, y0, x1 + 1, y1 + 1))
    ss = 4
    big = Image.new("RGBA", (int(2 * r * ss), int(2 * r * ss)), (0, 0, 0, 0))
    part = crop.resize((crop.width * ss, crop.height * ss), Image.LANCZOS)
    big.paste(part, (int((r - cx) * ss), int((r - cy) * ss)))
    mask = Image.new("L", big.size, 0)
    pad = 1.0 * ss  # 留 1px 抗锯齿安全边，避免切到金属外环
    ImageDraw.Draw(mask).ellipse([pad, pad, big.width - pad - 1, big.height - pad - 1], fill=255)
    big.putalpha(mask)
    return big.resize((size, size), Image.LANCZOS)


def main():
    os.makedirs(MASTER, exist_ok=True)
    os.makedirs(PREVIEW, exist_ok=True)
    sheet = Image.open(SHEET).convert("RGB")
    for name, card, circle in ITEMS:
        master = cut(sheet, card, circle, MASTER_PX)
        master.save(os.path.join(MASTER, name + ".png"), optimize=True)
        for sz in (24, 32, 48):
            cut(sheet, card, circle, sz).save(os.path.join(PREVIEW, f"{name}_{sz}.png"), optimize=True)
        print("cut", name, MASTER_PX)


if __name__ == "__main__":
    main()
