"""由 icon-map.json + 母版/预览 PNG 生成 review-board.jpg 与 preview.html。

Run from repo root: python art-source/border-recon/skill-icons/build_preview.py
"""
import base64
import html
import json
import os
from PIL import Image, ImageDraw, ImageFont

ROOT = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.abspath(os.path.join(ROOT, "..", "..", ".."))
SKILL_DIR = os.path.join(REPO, "game", "Assets", "Game", "Art", "UI", "Skills")
MAPPING = json.load(open(os.path.join(ROOT, "icon-map.json"), encoding="utf-8"))
ICONS = MAPPING["icons"]


def b64(path):
    return "data:image/png;base64," + base64.b64encode(open(path, "rb").read()).decode()


def icon_path(it):
    return os.path.join(SKILL_DIR, it["file"].split("/")[-1])


def preview_path(it, size):
    name = it["file"].split("/")[-1][:-4]
    return os.path.join(ROOT, "previews", f"{name}_{size}.png")


# ----------------------------------------------------------------------------
# review-board.jpg
# ----------------------------------------------------------------------------
def build_board():
    W, H = 1600, 1240
    BG = (8, 17, 28)
    PANEL = (15, 27, 44)
    FG = (232, 242, 255)
    MUTED = (134, 158, 186)
    ACC = (127, 216, 255)
    LINE = (38, 60, 86)
    LIGHT = (238, 243, 248)
    INK = (14, 34, 56)
    img = Image.new("RGB", (W, H), BG)
    d = ImageDraw.Draw(img)
    f_title = ImageFont.truetype("C:/Windows/Fonts/msyhbd.ttc", 32)
    f_sub = ImageFont.truetype("C:/Windows/Fonts/msyh.ttc", 14)
    f_sec = ImageFont.truetype("C:/Windows/Fonts/msyhbd.ttc", 17)
    f_name = ImageFont.truetype("C:/Windows/Fonts/msyhbd.ttc", 15)
    f_id = ImageFont.truetype("C:/Windows/Fonts/consola.ttf", 11)
    f_tiny = ImageFont.truetype("C:/Windows/Fonts/msyh.ttc", 11)
    f_px = ImageFont.truetype("C:/Windows/Fonts/consola.ttf", 9)

    d.rectangle([0, 0, W, 92], fill=(10, 21, 35))
    d.rectangle([0, 92, W, 93], fill=LINE)
    d.text((48, 22), "边境侦察 · 技能与状态图标评审板", font=f_title, fill=FG)
    d.text((50, 64),
           "21 icons  ·  技能/武器 9 张彩色圆形徽标（256 px，透明底）  ·  主舰/地图剪影 + 接触通道徽标 9 张（矢量 · 128 px）  ·  HUD 遮罩/徽标 3 张（128 px）  ·  单色白 alpha  ·  24 / 32 / 48 px previews",
           font=f_sub, fill=MUTED)
    d.text((W - 214, 30), "05 · 技能图标与状态栏", font=f_sub, fill=ACC)

    def paste_icon(it, size, box, ink=False):
        im = Image.open(icon_path(it)).convert("RGBA").resize((size, size), Image.LANCZOS)
        if ink:  # 单色图标在亮底上转成深色墨
            a = im.split()[3]
            solid = Image.new("RGBA", im.size, INK + (255,))
            solid.putalpha(a)
            im = solid
        img.paste(im, box, im)

    def wrap(text, font, maxw):
        lines, cur = [], ""
        for ch in text:
            if d.textlength(cur + ch, font=font) <= maxw:
                cur += ch
            else:
                lines.append(cur)
                cur = ch
        if cur:
            lines.append(cur)
        return lines

    def draw_section(y_label, label, items, y_card, card_h):
        d.text((48, y_label), label, font=f_sec, fill=ACC)
        n = len(items)
        gap = 14
        left = 48
        total_w = W - 96
        cw = (total_w - gap * (n - 1)) / n
        for i, it in enumerate(items):
            x0 = int(left + i * (cw + gap))
            x1 = int(x0 + cw)
            y0 = y_card
            y1 = y_card + card_h
            d.rounded_rectangle([x0, y0, x1, y1], radius=10, fill=PANEL, outline=LINE, width=1)
            big = 96 if cw < 215 else 108
            paste_icon(it, big, (int((x0 + x1) / 2 - big / 2), y0 + 16))
            tw = d.textlength(it["name_zh"], font=f_name)
            d.text((int((x0 + x1) / 2 - tw / 2), y0 + 124), it["name_zh"], font=f_name, fill=FG)
            iw = d.textlength(it["id"], font=f_id)
            d.text((int((x0 + x1) / 2 - iw / 2), y0 + 146), it["id"], font=f_id, fill=ACC)
            for li, line in enumerate(wrap(it["usage"], f_tiny, cw - 20)[:2]):
                lw = d.textlength(line, font=f_tiny)
                d.text((int((x0 + x1) / 2 - lw / 2), y0 + 166 + li * 15), line, font=f_tiny, fill=MUTED)
            rowy = y0 + 202
            xcur = x0 + 18
            for sz in (48, 32, 24):
                pv = Image.open(preview_path(it, sz)).convert("RGBA")
                img.paste(pv, (xcur, rowy + (48 - sz)), pv)
                tw2 = d.textlength(str(sz), font=f_px)
                d.text((xcur + sz / 2 - tw2 / 2, rowy + 52), str(sz), font=f_px, fill=MUTED)
                xcur += 54 if sz == 48 else 42
            chip_top = y1 - 56
            chip_bot = y1 - 14
            d.rounded_rectangle([x0 + 12, chip_top, x1 - 12, chip_bot], radius=7, fill=LIGHT)
            lsz = 30
            paste_icon(it, lsz, (int((x0 + x1) / 2 - lsz / 2), chip_top + (chip_bot - chip_top - lsz) // 2),
                       ink=not it.get("colored"))
            d.text((x1 - 66, chip_top + 9), "亮底", font=f_tiny, fill=(92, 112, 134))
            d.text((x1 - 66, chip_top + 22), "可读", font=f_tiny, fill=(92, 112, 134))

    skills_weapons = [it for it in ICONS if it["category"] in ("skill", "weapon")]
    maps = [it for it in ICONS if it["category"] == "map"]
    hud = [it for it in ICONS if it["category"] == "hud"]
    draw_section(110, "技能槽 / 武器槽（%d · 彩色徽标 · 256 px）" % len(skills_weapons), skills_weapons, 138, 330)
    draw_section(486, "主舰 / 地图剪影 / 通道徽标（%d · 单色白 alpha · 矢量 SVG）" % len(maps), maps, 514, 330)
    draw_section(862, "舰体遮罩 · 状态徽标（3 · 单色白 alpha · 128 px）", hud, 890, 330)
    d.rectangle([0, H - 38, W, H], fill=(10, 21, 35))
    d.rectangle([0, H - 39, W, H - 38], fill=LINE)
    d.text((48, H - 29),
           "彩色 9 张：256 px 透明底圆形徽标（圆外透明，不染色）  ·  单色 12 张：64×64 网格 / 白色 alpha 由 GUI.color 染色  ·  Unity：Default · alphaIsTransparency · no mipmap · bilinear · Clamp · uncompressed",
           font=f_tiny, fill=MUTED)
    d.text((W - 210, H - 29), "starpawns · border recon · 2026-12-18", font=f_px, fill=MUTED)
    out = os.path.join(ROOT, "review-board.jpg")
    img.save(out, quality=93, subsampling=0)
    print("saved", out)


# ----------------------------------------------------------------------------
# preview.html
# ----------------------------------------------------------------------------
EXTRA = {
    "cm.heat_flare": ("B", "技能槽 0 · 热诱弹", "就绪"),
    "cm.electromagnetic_jam": ("N", "电子战槽 · 形态 0", "降低自身被探测属性"),
    "sensor.active": ("T", "电子战槽 · 形态 1", "增强探测器属性"),
    "skill.wingman": ("V", "技能槽 3 · 僚机形态 0（基础）", "部署 / 选点 / 接管 / 释放"),
    "skill.guidance_wingman": ("V", "技能槽 3 · 僚机形态（驱逐舰）", "部署 / 选点 / 接管 / 释放 · 制导导弹"),
    "skill.marker_wingman": ("V", "技能槽 3 · 僚机形态（巡洋舰）", "部署 / 选点 / 接管 / 释放 · 热标记发射"),
    "weapon.cannon": ("Z", "武器槽 · 主炮", "重炮齐射"),
    "weapon.beam": ("Z", "武器槽 · 镭射炮", "蓄力后命中"),
    "weapon.secondary": ("Z", "武器槽 · 制导炮弹", "制导锁定后发射"),
    "ship.battleship": ("", "地图 / 世界舰标 · 旗舰 / 战列舰", "矢量 128 px · 单色白 alpha · 横向 · 舰首朝右"),
    "ship.cruiser": ("", "地图 / 世界舰标 · g_cruiser", "矢量 128 px · 单色白 alpha · 横向 · 舰首朝右"),
    "ship.destroyer": ("", "地图 / 世界舰标 · d_destroyer", "矢量 128 px · 单色白 alpha · 横向 · 舰首朝右"),
    "ship.patrol": ("", "地图 / 世界舰标 · a_patrol / u_patrol_craft", "矢量 SVG · 单色白 alpha · 横向 · 舰首朝右"),
    "ship.wingman": ("", "地图 / 世界舰标 · u_wingman", "矢量 SVG · 单色白 alpha · 横向 · 舰首朝右"),
    "signal.optical": ("", "接触发现通道 · 光学", "角标叠在敌舰图标右下角 · 淡黄染色"),
    "signal.thermal": ("", "接触发现通道 · 热信号", "角标叠在敌舰图标右下角 · 红橙染色"),
    "signal.electromagnetic": ("", "接触发现通道 · 电磁", "角标叠在敌舰图标右下角 · 青蓝染色"),
    "contact.generic": ("", "地图接触", "情报不足时的通用接触点"),
    "ship.hull_fill_mask": ("", "已弃用 · 旧统一舰体遮罩", "HUD 血量改用按舰型剪影（Solid）左半填充 + 分界竖线"),
    "status.shield": ("", "HUD 状态徽标", "护盾 / 破盾 / 无盾"),
    "status.propulsion": ("", "HUD 状态徽标", "推进 / 推进锁定"),
}


def build_html():
    def svg_inline(name):
        s = open(os.path.join(ROOT, "svg", name + ".svg"), encoding="utf-8").read()
        import re
        s = re.sub(r"<!--.*?-->", "", s, flags=re.S)
        s = re.sub(r'width="64" height="64"', 'width="100%" height="100%"', s, count=1)
        return s.strip()

    def svg_tag(name, w, h, extra=""):
        """矢量图标直接内联 SVG，任意缩放下都是锐利的（不经过 PNG 栅格）。"""
        t = svg_inline(name)
        t = t.replace('width="100%" height="100%"', f'width="{w}" height="{h}"', 1)
        if extra:
            t = t.replace("<svg ", f'<svg {extra} ', 1)
        return t

    cards = []
    for it in ICONS:
        name = it["file"].split("/")[-1][:-4]
        key, sub, note = EXTRA[it["id"]]
        colored = bool(it.get("colored"))
        use_svg = (not colored) and os.path.exists(os.path.join(ROOT, "svg", name + ".svg"))
        if use_svg:
            big = svg_tag(name, "100%", "100%")
            t48 = svg_tag(name, "48", "48"); t32 = svg_tag(name, "32", "32"); t24 = svg_tag(name, "24", "24")
            tag = "矢量 SVG · 单色 alpha"
        else:
            master = b64(icon_path(it))
            p24 = b64(preview_path(it, 24))
            p32 = b64(preview_path(it, 32))
            p48 = b64(preview_path(it, 48))
            alt = html.escape(it["name_zh"])
            big = f'<img src="{master}" alt="{alt}">'
            t48 = f'<img src="{p48}" width="48" height="48" alt="48px">'
            t32 = f'<img src="{p32}" width="32" height="32" alt="32px">'
            t24 = f'<img src="{p24}" width="24" height="24" alt="24px">'
            tag = "彩色徽标"
        cards.append(f'''
    <article class="card{' color' if colored else ''}" data-cat="{it['category']}" data-color="{1 if colored else 0}">
      <div class="card-head">
        <div class="bigicon" aria-hidden="true">{big}</div>
        <div class="meta">
          <h3>{html.escape(it['name_zh'])}{f' <span class="keycap">{key}</span>' if key else ''}</h3>
          <span class="tag">{tag}</span>
          <code>{html.escape(it['id'])}</code>
          <p class="usage">{html.escape(sub)}</p>
          <p class="glyph">{html.escape(note)}</p>
        </div>
      </div>
      <div class="sizes">
        <div class="sizecell">{t48}<span>48</span></div>
        <div class="sizecell">{t32}<span>32</span></div>
        <div class="sizecell">{t24}<span>24</span></div>
        <div class="lightchip">{t32}<span>亮底</span></div>
      </div>
    </article>''')

    def img(name):
        return b64(os.path.join(SKILL_DIR, name + ".png"))

    import urllib.parse
    ship_bbox = {
        "battleship": (23.02, 40.98),
        "cruiser": (23.22, 40.78),
        "destroyer": (25.27, 38.73),
        "patrol": (24.97, 39.03),
    }
    ship_mask_uris = {}
    for k, (y0, y1) in ship_bbox.items():
        svg = svg_inline("ship_" + k).replace(
            'viewBox="0 0 64 64"', 'viewBox="6 %.2f 52 %.2f"' % (y0, y1 - y0), 1)
        ship_mask_uris[k] = "data:image/svg+xml," + urllib.parse.quote(svg)
    ship_mask_js = json.dumps(ship_mask_uris)
    ship_mask_default = ship_mask_uris["battleship"]
    _flame_svg = svg_inline("signal_thermal").replace('fill="#FFFFFF"', 'fill="currentColor"')
    _flame_slot = '<span class="fl">' + _flame_svg + "</span>"
    html_doc = f'''<!doctype html>
<html lang="zh-CN">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>边境侦察 · 技能与状态图标预览</title>
<style>
:root {{
  --bg:#07111c; --panel:#0e1a2b; --panel2:#13233a; --line:#243a56; --fg:#e8f2ff; --muted:#8ba2bd;
  --accent:#7fd8ff; --good:#59d8b0; --warn:#ffd166; --bad:#ff6b5c; --ink:#0e2238; --light:#eef3f8;
}}
* {{ box-sizing:border-box; }}
html,body {{ margin:0; padding:0; }}
body {{ background:radial-gradient(1200px 600px at 50% -10%, #10243a 0%, var(--bg) 55%); color:var(--fg);
  font-family:"Microsoft YaHei","PingFang SC","Segoe UI",sans-serif; min-height:100vh; }}
.wrap {{ max-width:1240px; margin:0 auto; padding:26px 22px 60px; }}
header.top {{ display:flex; align-items:flex-end; justify-content:space-between; gap:20px; border-bottom:1px solid var(--line); padding-bottom:16px; margin-bottom:18px; }}
h1 {{ font-size:26px; margin:0 0 6px; letter-spacing:.5px; }}
.sub {{ color:var(--muted); font-size:13px; margin:0; line-height:1.55; }}
.badge {{ color:var(--accent); border:1px solid #2c5b78; background:#0b2233; border-radius:999px; padding:6px 12px; font-size:12px; white-space:nowrap; }}
.toolbar {{ display:flex; flex-wrap:wrap; gap:12px 20px; align-items:center; margin:14px 0 20px; font-size:13px; color:var(--muted); }}
.toolbar .group {{ display:flex; align-items:center; gap:6px; flex-wrap:wrap; }}
button {{ font:inherit; color:var(--fg); background:#13243a; border:1px solid var(--line); border-radius:8px; padding:7px 11px; cursor:pointer; }}
button:hover {{ border-color:#3f6c90; }}
button.on {{ background:#163a52; border-color:var(--accent); color:#dff6ff; }}
#grid {{ display:grid; grid-template-columns:repeat(auto-fill, minmax(300px, 1fr)); gap:14px; }}
.card {{ background:var(--panel); border:1px solid var(--line); border-radius:12px; padding:14px; display:flex; flex-direction:column; gap:12px; transition:.15s; }}
.card:hover {{ border-color:#3d6587; }}
.card-head {{ display:flex; gap:14px; align-items:flex-start; }}
.bigicon {{ width:92px; height:92px; flex:0 0 92px; border-radius:50%; background:#0a1727; border:1px solid #1d334d;
  display:flex; align-items:center; justify-content:center; padding:2px; overflow:hidden; }}
.card:not(.color) .bigicon {{ border-radius:10px; padding:12px; }}
.bigicon img {{ width:100%; height:100%; object-fit:contain; display:block; }}
.bigicon svg {{ width:100%; height:100%; display:block; }}
.sizecell svg, .lightchip svg {{ display:block; }}
.meta h3 {{ margin:2px 0 5px; font-size:15px; }}
.tag {{ display:inline-block; font-size:10px; border-radius:4px; padding:1px 6px; margin:0 0 5px; border:1px solid #2c5b78; color:#9fe0ff; background:#0b2233; }}
.meta code {{ color:var(--accent); font-family:Consolas,"Courier New",monospace; font-size:11px; }}
.usage {{ margin:7px 0 3px; font-size:12px; color:#c8d8ea; line-height:1.45; }}
.glyph {{ margin:0; font-size:11px; color:var(--muted); line-height:1.45; }}
.keycap {{ display:inline-block; min-width:20px; text-align:center; border:1px solid #3a6384; border-radius:4px; padding:0 5px; font-size:11px; color:#bfeaff; font-family:Consolas,monospace; margin-left:4px; }}
.sizes {{ display:flex; align-items:flex-end; gap:12px; border-top:1px solid #1a2d44; padding-top:10px; margin-top:auto; }}
.sizecell {{ display:flex; flex-direction:column; align-items:center; justify-content:flex-end; gap:3px; min-width:36px; }}
.sizecell img {{ display:block; }}
.sizecell span {{ font-size:10px; color:var(--muted); font-family:Consolas,monospace; }}
.lightchip {{ margin-left:auto; background:var(--light); border-radius:7px; padding:4px 9px; display:flex; align-items:center; gap:5px; }}
.lightchip img {{ display:block; }}
.lightchip span {{ font-size:10px; color:#5c6f82; }}
/* 背景模式 */
.stage.light .card {{ background:#f4f7fa; border-color:#d5dfe9; color:var(--ink); }}
.stage.light .bigicon {{ background:#ffffff; border-color:#d5dfe9; }}
.stage.light .card[data-color="0"] .bigicon img,
.stage.light .card[data-color="0"] .sizecell img,
.stage.light .lightchip img[data-mono="1"],
.stage.light .card[data-color="0"] .bigicon svg,
.stage.light .card[data-color="0"] .sizecell svg,
.stage.light .lightchip svg {{ filter:brightness(0); }}
.stage.light .meta code {{ color:#11638a; }}
.stage.light .usage {{ color:#26394d; }}
.stage.light .glyph, .stage.light .sizecell span {{ color:#5a6e83; }}
.stage.light .sizes {{ border-color:#d5dfe9; }}
.stage.light .lightchip {{ background:#e4ecf4; }}
.stage.checker .bigicon, .stage.checker .card {{ background-image:linear-gradient(45deg,#182739 25%,transparent 25%),linear-gradient(-45deg,#182739 25%,transparent 25%),linear-gradient(45deg,transparent 75%,#182739 75%),linear-gradient(-45deg,transparent 75%,#182739 75%);
  background-size:14px 14px; background-position:0 0,0 7px,7px -7px,-7px 0px; background-color:#0e1a2b; }}
.stage.checker .lightchip {{ background:#eef3f8; }}
section.block {{ margin-top:30px; }}
h2 {{ font-size:18px; margin:0 0 6px; }}
.hint {{ color:var(--muted); font-size:12.5px; margin:0 0 14px; line-height:1.55; }}
.hudstage {{ background:linear-gradient(180deg,#0a1a2d 0%,#06101c 100%); border:1px solid var(--line); border-radius:12px; padding:22px 18px 26px; position:relative; overflow:hidden; }}
.hudtop {{ display:flex; justify-content:space-between; font-size:11px; color:#88a6c2; font-family:Consolas,monospace; margin-bottom:18px; }}
.hudplay {{ position:relative; height:182px; margin-bottom:4px; }}
.hudbar {{ position:absolute; left:50%; bottom:0; transform:translateX(-50%); display:flex; gap:4px; flex-wrap:nowrap; }}
.statuspanel {{ position:absolute; left:0; bottom:0; width:300px; height:176px; box-sizing:border-box; background:rgba(11,24,40,.92); border:1px solid #2e4660; border-radius:2px; }}
.hpnum {{ position:absolute; left:10px; top:4px; width:190px; text-align:center; font-family:Consolas,monospace; font-size:12px; line-height:18px; color:#dce9f7; }}
.shipbox {{ position:absolute; left:10px; top:22px; width:190px; height:84px; }}
.shipbox .base, .shipbox .fill {{ position:absolute; left:0; top:0; height:100%; -webkit-mask:var(--shipmask) left top / 190px 84px no-repeat; mask:var(--shipmask) left top / 190px 84px no-repeat; }}
.shipbox .base {{ width:100%; background:#4c5c6c; }}
.shipbox .fill {{ width:calc(var(--h, 1) * 100%); background:var(--hpc, #69de94); }}
.bars {{ position:absolute; left:10px; top:108px; width:190px; }}
.brow {{ display:flex; align-items:center; height:16px; gap:2px; }}
.blabel {{ width:32px; font-size:11px; color:#bfd0e2; font-family:Consolas,monospace; }}
.bar {{ position:relative; width:156px; height:8px; background:#1d2a3a; border:1px solid #3d5673; box-sizing:border-box; }}
.bar i {{ position:absolute; left:0; top:0; bottom:0; width:0%; background:#61b8ff; display:block; transition:width .15s; }}
.bar.green {{ border-color:#2f5a48; }}
.bar.green i {{ background:#61db94; }}
.bar.broken {{ border-color:#ff5a4a; }}
.bar.broken i {{ background:#ff5a4a; animation:brokenflash .7s steps(2,end) infinite; }}
@keyframes brokenflash {{ 0%, 100% {{ opacity:1; }} 50% {{ opacity:.35; }} }}
.gauge {{ position:absolute; left:230px; top:22px; width:46px; height:144px; }}
.gauge .track {{ position:absolute; left:22px; top:0; bottom:0; width:2px; background:#6b8399; }}
.gauge .tick {{ position:absolute; left:14px; width:18px; height:2px; background:#9db6cc; }}
.gauge .tick.minor {{ left:17px; width:12px; }}
.gauge .ptr {{ position:absolute; left:11px; width:24px; height:3px; background:#ffed9e; bottom:calc(var(--sp, 0) * 100%); margin-bottom:-1.5px; }}
.gauge .ptrhead {{ position:absolute; left:33px; width:4px; height:8px; background:#ffed9e; bottom:calc(var(--sp, 0) * 100%); margin-bottom:-4px; }}
.gauge .val {{ position:absolute; left:39px; bottom:calc(var(--sp, 0) * 100%); transform:translateY(50%); font:10px Consolas,monospace; line-height:14px; color:#ffed9e; white-space:nowrap; }}
.flames {{ position:absolute; left:205px; top:2px; width:52px; display:flex; gap:2px; color:#ff8b38; }}
.unit {{ position:absolute; right:4px; top:2px; height:14px; line-height:14px; font:10px Consolas,monospace; color:#b8ccdd; }}
.flames.rev {{ color:#6bd1ff; }}
.flames .fl {{ width:16px; height:16px; opacity:0; }}
.flames .fl.on {{ opacity:1; }}
.flames svg {{ width:16px; height:16px; display:block; }}
.slot {{ width:72px; height:72px; background:rgba(11,26,43,.92); border:1px solid #314b66; border-radius:2px; position:relative; display:flex; align-items:center; justify-content:center; box-shadow:0 0 0 1px rgba(0,0,0,.25) inset; }}
.slot.active {{ border-color:var(--good); box-shadow:0 0 0 1px var(--good) inset, 0 0 14px rgba(89,216,176,.18); }}
.slot-icon {{ position:relative; width:56px; height:56px; border-radius:50%; overflow:hidden; }}
.slot-icon img {{ position:absolute; left:0; top:0; width:56px; height:56px; display:block; border-radius:50%; }}
.slot-icon .tone-gray {{ filter:grayscale(1) brightness(.62); }}
.slot-icon .tone-color {{ z-index:1; }}
.slot .key {{ position:absolute; left:4px; top:4px; width:18px; height:18px; line-height:16px; text-align:center; font-family:Consolas,monospace; font-size:11px; color:#e8f2ff; background:rgba(10,22,38,.92); border:1px solid #73b8eb; border-radius:2px; z-index:2; }}
.slot .pips {{ position:absolute; top:6px; right:5px; display:flex; gap:2px; z-index:2; }}
.slot .pips i {{ width:4px; height:4px; border-radius:50%; background:#3a536a; display:block; }}
.slot .pips i.on {{ background:#8fdcff; }}
.slot .count {{ position:absolute; left:50%; bottom:1px; transform:translateX(-50%); min-width:34px; text-align:center; font-family:Consolas,monospace; font-size:12px; line-height:15px; color:#f2f7ff; background:rgba(4,12,24,.82); border-radius:2px; z-index:2; }}
.slot .count.center {{ top:50%; bottom:auto; transform:translate(-50%,-50%); font-size:13px; line-height:18px; min-width:30px; padding:0 3px; background:transparent; color:#ffed9e; }}
.demo-controls {{ display:flex; flex-wrap:wrap; gap:8px; margin-top:14px; align-items:center; }}
.speedctl {{ display:flex; align-items:center; gap:8px; font-size:12px; color:var(--muted); border:1px solid var(--line); border-radius:8px; padding:5px 11px; background:#13243a; }}
.speedctl input {{ width:150px; accent-color:#ffed9e; cursor:pointer; }}
.speedctl #speedVal {{ font-family:Consolas,monospace; color:var(--fg); min-width:118px; }}
.demo-log {{ margin-top:10px; font-size:12px; color:var(--good); font-family:Consolas,monospace; min-height:18px; }}
footer {{ margin-top:34px; border-top:1px solid var(--line); padding-top:14px; color:var(--muted); font-size:12px; line-height:1.7; }}
footer code {{ color:var(--accent); font-family:Consolas,monospace; }}
@media (max-width:560px) {{ .slot {{ width:calc(50% - 4px); }} }}
</style>
</head>
<body class="stage">
<div class="wrap">
  <header class="top">
    <div>
      <h1>边境侦察 · 技能与状态图标预览</h1>
      <p class="sub">{len(ICONS)} 个图标：技能 / 武器 {sum(1 for it in ICONS if it.get("colored"))} 张彩色圆形徽标（256 px 透明 PNG）· 主舰 / 地图剪影 {sum(1 for it in ICONS if it["category"] == "map")} 张单色白 alpha（矢量 SVG 内联显示，128 px 母版）· HUD 遮罩 / 徽标 3 张（128 px），由 <code>GUI.color</code> 染色<br>
      技能槽按新交互：多形态槽短按切换、长按 0.8 s 释放当前形态。</p>
    </div>
    <span class="badge">05 · 技能图标与状态栏</span>
  </header>

  <div class="toolbar">
    <div class="group"><span>背景</span>
      <button class="on" data-bg="dark">深色 HUD</button>
      <button data-bg="light">浅色纸面</button>
      <button data-bg="checker">透明棋盘格</button>
    </div>
    <div class="group"><span>筛选</span>
      <button class="on" data-filter="all">全部 {len(ICONS)}</button>
      <button data-filter="skill">技能 {sum(1 for it in ICONS if it["category"] == "skill")}</button>
      <button data-filter="weapon">武器 {sum(1 for it in ICONS if it["category"] == "weapon")}</button>
      <button data-filter="map">地图剪影 {sum(1 for it in ICONS if it["category"] == "map")}</button>
      <button data-filter="hud">遮罩 / 徽标 {sum(1 for it in ICONS if it["category"] == "hud")}</button>
    </div>
  </div>

  <div id="grid">{''.join(cards)}
  </div>

  <section class="block">
    <h2>战斗 HUD 技能栏模拟（4 槽 · 图标主体）</h2>
    <p class="hint">左下角复刻 <code>BattleHud.DrawShipStatus</code>：耐久数字居中在条区上方，下方为按舰型取的对应剪影（Solid，裁掉留白后拉满条区宽度），<strong>左半按血量占比填充、右半留空</strong>；剪影下方 4 条各带文本说明：护盾（份额）/ 缓冲（破盾红闪）/ 攻击（份额）/ 推进（份额）；最右侧为竖直速度刻度（连续，5 条刻度只是标尺分度）+ 指针，刻度上方火焰个数表示推进档位（反推青蓝）。技能栏复刻 <code>BattleSkillBar.cs</code>：左上角为槽位键位 B / H / Z / V，右上角圆点为形态位置，底部中央为装填比 <code>已装填/总数</code>（满装也显示），<strong>灰度 = 未就绪</strong>（冷却 / 禁用 / 装填中 / 无此武器）。武器槽固定三形态：主炮 → 镭射炮 → 制导炮弹，当前舰没装的形态灰调显示 <code>0/0</code>。界面不再显示名称 / 状态 / 提示文案。</p>
    <div class="hudstage">
      <div class="hudtop"><span>操控 分队主舰　传感器 常规探测</span><span>边境侦察 · 00.0 s</span></div>
      <div class="hudplay">
        <div class="statuspanel" id="statuspanel">
          <div class="shipbox" id="shipbox" style="--shipmask:url('{ship_mask_default}')"><div class="base"></div><div class="fill"></div></div>
          <div class="hpnum" id="hpnum">400 / 400</div>
          <div class="bars">
            <div class="brow"><span class="blabel">护盾</span><div class="bar" id="barShield"><i></i></div></div>
            <div class="brow"><span class="blabel">缓冲</span><div class="bar green" id="barBuffer"><i></i></div></div>
            <div class="brow"><span class="blabel">攻击</span><div class="bar" id="barWeapon"><i></i></div></div>
            <div class="brow"><span class="blabel">推进</span><div class="bar" id="barProp"><i></i></div></div>
          </div>
          <div class="flames" id="flames">{_flame_slot * 3}</div>
          <span class="unit">km/s</span>
          <div class="gauge" id="gauge">
            <div class="track"></div>
            <div class="tick" style="top:0"></div>
            <div class="tick minor" style="top:36px"></div>
            <div class="tick" style="top:72px"></div>
            <div class="tick minor" style="top:108px"></div>
            <div class="tick" style="top:142px"></div>
            <div class="ptr"></div><div class="ptrhead"></div><span class="val" id="gaugeVal">0.00</span>
          </div>
        </div>
        <div class="hudbar" id="hudbar">
        <div class="slot" id="slotB"><span class="key">B</span><span class="slot-icon"><img class="tone-gray" src="{img('cm_heat_flare')}" alt=""><img class="tone-color" src="{img('cm_heat_flare')}" alt=""></span><span class="count center" id="centerB"></span></div>
        <div class="slot" id="slotH"><span class="key">H</span><span class="pips" id="pipsH"><i class="on"></i><i></i></span><span class="slot-icon"><img class="tone-gray" src="{img('cm_electromagnetic_jam')}" alt=""><img class="tone-color" src="{img('cm_electromagnetic_jam')}" alt=""></span><span class="count center" id="centerH"></span></div>
        <div class="slot" id="slotZ"><span class="key">Z</span><span class="pips" id="pipsZ"><i class="on"></i><i></i><i></i></span><span class="slot-icon"><img class="tone-gray" src="{img('weapon_cannon')}" alt=""><img class="tone-color" src="{img('weapon_cannon')}" alt=""></span><span class="count" id="countZ">4/4</span></div>
        <div class="slot" id="slotV"><span class="key">V</span><span class="pips" id="pipsV"><i class="on"></i><i></i><i></i></span><span class="slot-icon"><img class="tone-gray" src="{img('skill_wingman')}" alt=""><img class="tone-color" src="{img('skill_wingman')}" alt=""></span><span class="count center" id="centerV"></span></div>
        </div>
      </div>
      <div class="demo-controls">
        <button data-act="elec-short">短按 H：切电子形态</button>
        <button data-act="elec-long">长按 H：释放当前形态</button>
        <button data-act="weapon-short">短按 Z：切武器形态</button>
        <button data-act="weapon-long">长按 Z：按住开火</button>
        <button data-act="cannon-load">模拟主炮装填：4/4 → 3/4 → 0/4</button>
        <button data-act="cd-H">模拟冷却 4→0（灰→彩 + 居中倒计时）</button>
        <button data-act="active-H">模拟生效 3→0（彩→灰 + 居中倒计时）</button>
        <button data-act="wing-short">短按 V：切僚机类型</button>
        <button data-act="wing-long">长按 V：执行 / 释放</button>
        <button data-act="st-hp">状态：血量 400/400 → 320/400 → 60/400</button>
        <button data-act="st-ship">状态：舰型 战列舰 → 巡洋舰 → 驱逐舰 → 巡逻艇</button>
        <button data-act="st-shield">状态：护盾 正常 → 破盾红闪 → 无护盾</button>
        <button data-act="st-power">状态：能源 导航档 → 均衡档 → 交战档 → 防御档</button>
        <button data-act="st-thrust">状态：推进 0 → 1/3 → 2/3 → 满推 → 反推</button>
        <span class="speedctl"><label for="speedSlider">速度</label><input type="range" id="speedSlider" min="0" max="2" step="0.01" value="0"><span id="speedVal">0.00 / 2.0 km/s</span></span>
      </div>
      <div class="demo-log" id="demolog">等待操作…</div>
    </div>
  </section>

  <footer>
    <b>文件位置</b>：彩色源截图 <code>art-source/border-recon/skill-icons/source/color-sheet.jpg</code>（裁切脚本 <code>cut_color_icons.py</code>）· 僚机三形态源图 <code>source/wingman-icons/*.jpg</code>（裁切脚本 <code>cut_wingman_icons.py</code>）· 单色源稿 <code>art-source/border-recon/skill-icons/svg/*.svg</code> · 预览 <code>art-source/border-recon/skill-icons/previews/</code> · 评审板 <code>art-source/border-recon/skill-icons/review-board.jpg</code> · Unity 资源 <code>game/Assets/Game/Art/UI/Skills/*.png</code>（均含 .meta 与 <code>icon-map.json</code>）。<br>
    <b>Unity 导入</b>：Texture Type = Default · alphaIsTransparency = true · mipmap off · bilinear · Clamp · uncompressed · max 256。彩色图标原色显示不染色；单色白色 alpha 图标由 <code>GUI.color</code> 与状态叠层负责着色。
  </footer>
</div>
<script>
const icons = {{
  flare: "{img('cm_heat_flare')}",
  jam: "{img('cm_electromagnetic_jam')}",
  sensor: "{img('sensor_active')}",
  wingman: "{img('skill_wingman')}",
  guidanceWingman: "{img('skill_guidance_wingman')}",
  markerWingman: "{img('skill_marker_wingman')}",
  cannon: "{img('weapon_cannon')}",
  secondary: "{img('weapon_secondary')}",
  beam: "{img('weapon_beam')}"
}};
document.querySelectorAll('[data-bg]').forEach(b => b.onclick = () => {{
  document.body.className = 'stage ' + b.dataset.bg;
  document.querySelectorAll('[data-bg]').forEach(x => x.classList.toggle('on', x === b));
}});
document.querySelectorAll('[data-filter]').forEach(b => b.onclick = () => {{
  const f = b.dataset.filter;
  document.querySelectorAll('[data-filter]').forEach(x => x.classList.toggle('on', x === b));
  document.querySelectorAll('.card').forEach(c => c.style.display = (f === 'all' || c.dataset.cat === f) ? '' : 'none');
}});
let elec = 0, elecActive = false, weapon = 0, wingControlled = false, cannonLoaded = 0, wingmanIdx = 0;
const wingmen = [
  {{ title:'普通僚机', id:'skill.wingman', img:icons.wingman }},
  {{ title:'制导僚机', id:'skill.guidance_wingman', img:icons.guidanceWingman }},
  {{ title:'热标记僚机', id:'skill.marker_wingman', img:icons.markerWingman }}
];
const log = t => document.getElementById('demolog').textContent = t;
const weapons = [
  {{ title:'主炮', img:icons.cannon }},
  {{ title:'镭射炮', img:icons.beam }},
  {{ title:'制导炮弹', img:icons.secondary }}
];
const cannonCounts = ['4/4', '3/4', '0/4'];
const fmtSec = r => r >= 1 ? String(Math.floor(r)) : r.toFixed(1);
let animTimer = null;
function setTone(slotId, src, color01) {{
  const slot = document.getElementById(slotId);
  slot.querySelectorAll('.slot-icon img').forEach(im => im.src = src);
  const front = slot.querySelector('.tone-color');
  const p = Math.max(0, Math.min(1, color01));
  let mask = 'none';
  if (p <= 0) mask = 'linear-gradient(to right, transparent 0%, transparent 100%)';
  else if (p < 1) {{
    const a = Math.max(0, p * 100 - 14), b = Math.min(100, p * 100 + 2);
    mask = 'linear-gradient(to right, #000 ' + a + '%, transparent ' + b + '%)';
  }}
  front.style.webkitMaskImage = mask;
  front.style.maskImage = mask;
}}
function stopAnim() {{
  if (animTimer) {{ clearInterval(animTimer); animTimer = null; }}
  ['centerB', 'centerH', 'centerV'].forEach(id => document.getElementById(id).textContent = '');
}}
function playTimed(slotId, src, centerId, total, cooldown) {{
  stopAnim();
  const center = document.getElementById(centerId);
  const t0 = performance.now();
  const step = () => {{
    const elapsed = Math.min(total, (performance.now() - t0) / 1000);
    const rem = Math.max(0, total - elapsed);
    const color01 = cooldown ? elapsed / total : rem / total;   // 冷却：彩色擦出；生效：灰吃掉彩色
    setTone(slotId, src, color01);
    center.textContent = rem > 0.02 ? fmtSec(rem) : '';
    if (rem <= 0.02) {{ stopAnim(); renderHud(); }}
  }};
  step();
  animTimer = setInterval(step, 60);
}}
const st = {{ hullRatio: 1, maxHull: 400, shieldState: 0, buffer: 0.72, power: 0, thrustIdx: 0, speed: 0, shipIdx: 0 }};
const shipMaskUris = {ship_mask_js};
const shipKinds = [['battleship', '战列舰'], ['cruiser', '巡洋舰'], ['destroyer', '驱逐舰'], ['patrol', '巡逻艇']];
const powerPresets = [[0.2, 0.3, 0.5, '导航档'], [0.33, 0.33, 0.34, '均衡档'], [0.3, 0.5, 0.2, '交战档'], [0.5, 0.3, 0.2, '防御档']];
const thrustCases = [[0, '无推力'], [0.3, '1/3 推力'], [0.65, '2/3 推力'], [1.0, '满推'], [-0.2, '反推 1 档'], [-0.5, '反推 2 档']];
function flameCount(t) {{
  if (Math.abs(t) < 0.01) return 0;
  if (t < 0) return Math.abs(t) <= 0.25 ? 1 : 2;
  return t <= 0.333 ? 1 : (t <= 0.666 ? 2 : 3);
}}
function renderStatus() {{
  const hp = document.getElementById('hpnum'), box = document.getElementById('shipbox');
  const hull = Math.round(st.maxHull * st.hullRatio);
  hp.textContent = hull + ' / ' + st.maxHull;
  const sk = shipKinds[st.shipIdx];
  box.style.setProperty('--shipmask', 'url("' + shipMaskUris[sk[0]] + '")');
  box.style.setProperty('--h', st.hullRatio);
  box.style.setProperty('--hpc', st.hullRatio < 0.25 ? '#ff4d33' : (st.hullRatio < 0.6 ? '#ffcc59' : '#69de94'));
  const preset = powerPresets[st.power];
  const barShield = document.getElementById('barShield'), barBuffer = document.getElementById('barBuffer');
  const hasShield = st.shieldState !== 2;
  barShield.style.display = '';
  barBuffer.style.display = '';
  if (hasShield) {{
    barShield.querySelector('i').style.width = (preset[0] * 100) + '%';
    const broken = st.shieldState === 1;
    barBuffer.classList.toggle('broken', broken);
    barBuffer.querySelector('i').style.width = (broken ? 100 : st.buffer * 100) + '%';
  }} else {{   // 无护盾：不删条，两行都变空暗条
    barBuffer.classList.remove('broken');
    barShield.querySelector('i').style.width = '0%';
    barBuffer.querySelector('i').style.width = '0%';
  }}
  document.getElementById('barWeapon').querySelector('i').style.width = (preset[1] * 100) + '%';
  document.getElementById('barProp').querySelector('i').style.width = (preset[2] * 100) + '%';
  const fl = document.getElementById('flames');
  const t = thrustCases[st.thrustIdx][0];
  fl.classList.toggle('rev', t < 0);
  fl.querySelectorAll('.fl').forEach((el, i) => el.classList.toggle('on', i < flameCount(t)));
  document.getElementById('gauge').style.setProperty('--sp', st.speed / 2.0);
  document.getElementById('speedVal').textContent = st.speed.toFixed(2) + ' / 2.0 km/s';
  document.getElementById('gaugeVal').textContent = st.speed.toFixed(2);
}}
function renderHud() {{
  renderStatus();
  const hSrc = elec ? icons.sensor : icons.jam;
  setTone('slotH', hSrc, 1);
  document.getElementById('pipsH').innerHTML = elec ? '<i></i><i class="on"></i>' : '<i class="on"></i><i></i>';
  document.getElementById('slotH').classList.toggle('active', elecActive);
  const w = weapons[weapon];
  document.getElementById('pipsZ').innerHTML = '<i class="' + (weapon === 0 ? 'on' : '') + '"></i><i class="' + (weapon === 1 ? 'on' : '') + '"></i><i class="' + (weapon === 2 ? 'on' : '') + '"></i>';
  const countEl = document.getElementById('countZ');
  let zColor = 1;
  if (weapon === 0) {{
    const text = cannonCounts[cannonLoaded];
    countEl.textContent = text;
    zColor = text === '0/4' ? 0 : 1;
  }} else if (weapon === 1) {{
    countEl.textContent = '1/1';
  }} else {{
    countEl.textContent = '0/0';
    zColor = 0;
  }}
  setTone('slotZ', w.img, zColor);
  setTone('slotB', icons.flare, 1);
  const wm = wingmen[wingmanIdx];
  setTone('slotV', wm.img, 1);
  document.getElementById('pipsV').innerHTML = '<i class="' + (wingmanIdx === 0 ? 'on' : '') + '"></i><i class="' + (wingmanIdx === 1 ? 'on' : '') + '"></i><i class="' + (wingmanIdx === 2 ? 'on' : '') + '"></i>';
  document.getElementById('slotV').classList.toggle('active', wingControlled);
}}
document.querySelectorAll('[data-act]').forEach(b => b.onclick = () => {{
  const act = b.dataset.act;
  if (act === 'elec-short') {{ stopAnim(); elec = 1 - elec; elecActive = false; log('短按 H → 切换到「' + (elec ? '主动探测' : '电磁屏蔽') + '」，未触发技能'); }}
  if (act === 'elec-long') {{ stopAnim(); elecActive = !elecActive; log('长按 H（0.8 s）→ 释放「' + (elec ? '主动探测' : '电磁屏蔽') + '」：' + (elecActive ? '生效中' : '已关闭')); }}
  if (act === 'cd-H') {{ stopAnim(); elec = 0; elecActive = false; renderHud(); playTimed('slotH', icons.jam, 'centerH', 4, true); log('模拟冷却 4 s：彩色自左向右擦出（分界线），正中显示剩余秒数'); }}
  if (act === 'active-H') {{ stopAnim(); elec = 0; elecActive = false; renderHud(); document.getElementById('slotH').classList.add('active'); playTimed('slotH', icons.jam, 'centerH', 3, false); log('模拟生效 3 s：灰色自右向左吞掉彩色（分界线），正中显示剩余持续时间'); }}
  if (act === 'weapon-short') {{ weapon = (weapon + 1) % 3; log('短按 Z → 武器切到「' + weapons[weapon].title + '」' + (weapon === 2 ? '（当前舰未装制导炮弹：灰调 0/0）' : '')); }}
  if (act === 'weapon-long') {{ log('长按 Z（0.8 s）→ 按住以「' + weapons[weapon].title + '」开火，等效左键'); }}
  if (act === 'cannon-load') {{ cannonLoaded = (cannonLoaded + 1) % 3; log('主炮装填 ' + cannonCounts[cannonLoaded] + (cannonLoaded === 2 ? ' → 全在装填：图标灰调' : ' → 有炮可用：原色')); }}
  if (act === 'wing-short') {{ wingmanIdx = (wingmanIdx + 1) % wingmen.length; log('短按 V → 切到「' + wingmen[wingmanIdx].title + '」（' + wingmen[wingmanIdx].id + '）'); }}
  if (act === 'wing-long') {{ wingControlled = !wingControlled; log('长按 V（0.8 s）→ 执行「' + wingmen[wingmanIdx].title + '」动作：' + (wingControlled ? '接管领头机' : '释放控制权')); }}
  if (act === 'st-hp') {{ st.hullRatio = [1, 0.8, 0.15][(st.hullRatio === 1 ? 1 : (st.hullRatio === 0.8 ? 2 : 0))]; log('血量 ' + Math.round(st.maxHull * st.hullRatio) + ' / ' + st.maxHull + (st.hullRatio > 0.999 ? '：满血整张填充、无分界竖线，剪影绿色' : (st.hullRatio < 0.25 ? '：左半填充 15%，剪影红色告急' : '：左半填充 80%，剪影绿色'))); }}
  if (act === 'st-ship') {{ st.shipIdx = (st.shipIdx + 1) % shipKinds.length; log('血量剪影切到「' + shipKinds[st.shipIdx][1] + '」：按舰型取对应剪影，左半按血量填充、右半留空，交界竖线标出分界'); }}
  if (act === 'st-shield') {{ st.shieldState = (st.shieldState + 1) % 3; log(['护盾正常：蓝条（份额）+ 绿条（缓冲）', '破盾：绿条变红闪烁', '无护盾：护盾条保留为空暗条'][st.shieldState]); }}
  if (act === 'st-power') {{ st.power = (st.power + 1) % powerPresets.length; log('能源切到「' + powerPresets[st.power][3] + '」：护盾/攻击/推进份额 ' + powerPresets[st.power][0] + ' / ' + powerPresets[st.power][1] + ' / ' + powerPresets[st.power][2]); }}
  if (act === 'st-thrust') {{ st.thrustIdx = (st.thrustIdx + 1) % thrustCases.length; const tc = thrustCases[st.thrustIdx]; log('推进「' + tc[1] + '」→ ' + flameCount(tc[0]) + ' 个' + (tc[0] < 0 ? '青蓝反向火焰' : '橙色正向火焰')); }}
  renderHud();
}});
document.getElementById('speedSlider').addEventListener('input', e => {{
  st.speed = parseFloat(e.target.value);
  renderStatus();
  log('速度 ' + st.speed.toFixed(2) + ' / 2.0 km/s：指针连续移动（刻度仅为标尺分度）');
}});
renderHud();
</script>
</body>
</html>
'''
    out = os.path.join(ROOT, "preview.html")
    open(out, "w", encoding="utf-8").write(html_doc)
    print("saved", out)


if __name__ == "__main__":
    build_board()
    build_html()
