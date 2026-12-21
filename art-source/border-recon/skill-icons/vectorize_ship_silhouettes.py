"""把三张舰体剪影源图矢量化为 64×64 SVG 源稿（舰首朝上、单色白 alpha）。

流程：源图白色主体 → 二值掩码 → 去水印 → 保持横向（舰首朝右）→
cv2.findContours 取外轮廓与孔洞 → approxPolyDP 简化为多边形 → 映射进 64×64 viewBox
（6 单位安全边）→ 单条 path + fill-rule=evenodd。

源图映射：ship_battleship.jpg → 战列舰，ship_cruiser.jpg → 巡洋舰，ship_destroyer.jpg → 驱逐舰，
ship_patrol.jpg → 巡逻舰，ship_wingman.jpg → 僚机。
输出 svg/ship_*.svg 后，用 build_icons.py（resvg）渲染 128 px 母版与 24/32/48 预览。

Run from repo root: python art-source/border-recon/skill-icons/vectorize_ship_silhouettes.py
"""
import os
import cv2
import numpy as np

ROOT = os.path.dirname(os.path.abspath(__file__))
SOURCE = os.path.join(ROOT, "source")
OUT = os.path.join(ROOT, "svg")
VIEW = 64.0
MARGIN = 6.0
EPSILON_PX = 1.6  # 源图（1536）像素；约 0.08 个 viewBox 单位

ITEMS = [
    ("ship_battleship", "ship_battleship.jpg"),
    ("ship_cruiser", "ship_cruiser.jpg"),
    ("ship_destroyer", "ship_destroyer.jpg"),
    ("ship_patrol", "ship_patrol.jpg"),
    ("ship_wingman", "ship_wingman.jpg"),
]


def vectorize(name, filename):
    im = cv2.imdecode(np.fromfile(os.path.join(SOURCE, filename), dtype=np.uint8), cv2.IMREAD_COLOR)
    gray = cv2.cvtColor(im, cv2.COLOR_BGR2GRAY)
    mask = (gray > 180).astype(np.uint8) * 255
    mask[1350:, 1100:] = 0  # 右下角水印（保持横向，舰首朝右）

    contours, _ = cv2.findContours(mask, cv2.RETR_CCOMP, cv2.CHAIN_APPROX_SIMPLE)
    polys = []
    for c in contours:
        if cv2.contourArea(c) < 24:
            continue
        approx = cv2.approxPolyDP(c, EPSILON_PX, True)
        if len(approx) >= 3:
            polys.append(approx.reshape(-1, 2).astype(float))
    if not polys:
        raise RuntimeError("no contour: " + name)

    all_pts = np.concatenate(polys, axis=0)
    x0, y0 = all_pts.min(axis=0)
    x1, y1 = all_pts.max(axis=0)
    w, h = x1 - x0, y1 - y0
    scale = (VIEW - 2 * MARGIN) / max(w, h)
    cx, cy = (x0 + x1) / 2.0, (y0 + y1) / 2.0

    parts = []
    for pts in polys:
        xy = (pts - np.array([cx, cy])) * scale + VIEW / 2.0
        seg = "M" + " L".join(f"{x:.2f} {y:.2f}" for x, y in xy) + " Z"
        parts.append(seg)

    d = " ".join(parts)
    svg = (
        '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 64 64" width="64" height="64" fill="none">\n'
        f'  <path d="{d}" fill="#FFFFFF" fill-rule="evenodd"/>\n'
        "</svg>\n"
    )
    out = os.path.join(OUT, name + ".svg")
    open(out, "w", encoding="utf-8").write(svg)
    print("vectorized", name, "polys", len(polys), "points", sum(len(p) for p in polys), "bbox", int(w), int(h))


if __name__ == "__main__":
    for name, fn in ITEMS:
        vectorize(name, fn)
