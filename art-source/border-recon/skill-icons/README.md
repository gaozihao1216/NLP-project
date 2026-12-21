# 边境侦察 · 技能与状态图标（05 号交付）

21 个图标：技能 / 武器 9 张为**彩色圆形徽标**（256 px 透明底 PNG，其中僚机三形态来自 `source/wingman-icons/`）；主舰 / 地图剪影 5 张、通用接触 1 张、接触通道徽标 3 张、HUD 遮罩 / 状态徽标 3 张均为**矢量 SVG → 128 px 母版 · 单色白 alpha**（由 `GUI.color` 染色）。旧 `ship.flagship` / `ship.light` 已删除。

## 目录

| 路径 | 内容 |
| --- | --- |
| `source/color-sheet.jpg` | 彩色 7 图原始截图（上排 4、下排 3） |
| `source/wingman-icons/` | 僚机三形态源图：`wingman_standard.jpg`（普通）/ `wingman_guidance.jpg`（制导）/ `wingman_marker.jpg`（热标记，白底圆形徽标） |
| `source/ship_*.jpg` | 主舰剪影源图（战列舰 / 巡洋舰 / 驱逐舰 / 巡逻舰 / 僚机各一张，AI 生成黑底白舰） |
| `source/signal_*.jpg` | 接触通道徽标源图（火焰=热信号、灯泡=光学、信号波纹=电磁，AI 生成黑底白图） |
| `cut_color_icons.py` | 圆形裁切脚本：4x 超采样遮罩，圆外全透明，输出 256 px 母版 + 24/32/48 预览 |
| `cut_wingman_icons.py` | 僚机三形态裁切脚本（4x 超采样圆裁，支持椭圆参数；marker 按白底外接圆取 `(768.5, 769, 709, 706)`） |
| `svg/` | 单色 SVG 源稿（64×64 viewBox）；已换彩色的 7 张保留作旧单色回退参考 |
| `previews/` | `{name}_24.png` / `_32.png` / `_48.png` 三档预览（共 63 张） |
| `review-board.jpg` | 1600×1240 评审板（深底 + 亮底可读性 + 三档尺寸预览） |
| `preview.html` | 交互预览页（背景切换、分类筛选、HUD 四槽模拟） |
| `build_preview.py` | 由 `icon-map.json` 与 PNG 重新生成评审板与预览页 |
| `icon-map.json` | 图标 ID ↔ 文件 ↔ 用途映射（同时复制到 Unity 目录） |
| `../../../game/Assets/Game/Art/UI/Skills/` | 透明 PNG 母版、`.meta`、`icon-map.json` |

## 图标清单

| 顺序 | 语义 ID | 文件 | 类别 | 名称 / 用途 |
| --- | --- | --- | --- | --- |
| 1 | `cm.heat_flare` | `cm_heat_flare.png` | 技能（彩色） | 热诱弹（B 释放）：红橙尾焰与环形热浪 |
| 2 | `cm.electromagnetic_jam` | `cm_electromagnetic_jam.png` | 技能（彩色） | 电磁屏蔽（N / H）：紫色屏蔽罩罩住本舰，降低自身被探测属性 |
| 3 | `sensor.active` | `sensor_active.png` | 技能（彩色） | 主动探测（T / H）：雷达扫描扇区，增强探测器属性 |
| 4 | `skill.wingman` | `skill_wingman.png` | 技能（彩色） | 释放普通僚机（V 短按切换 / 长按执行）：战机居中 + 两架伴飞僚机 |
| 5 | `skill.guidance_wingman` | `skill_guidance_wingman.png` | 技能（彩色） | 释放制导僚机（驱逐舰）：战机 + 制导导弹伴飞 + 瞄准准星 |
| 6 | `skill.marker_wingman` | `skill_marker_wingman.png` | 技能（彩色） | 释放热标记僚机（巡洋舰）：战机 + 机腹热标记发射器 + 蓝色光束 |
| 7 | `weapon.cannon` | `weapon_cannon.png` | 武器（彩色） | 主炮（Z）：双联重炮塔 + 炮口光束 |
| 8 | `weapon.beam` | `weapon_beam.png` | 武器（彩色） | 镭射炮（Z）：多管镭射炮组 + 横贯光束 |
| 9 | `weapon.secondary` | `weapon_secondary.png` | 武器（彩色） | 制导炮弹（Z）：导弹升空 + 制导准星 |
| 10 | `ship.battleship` | `ship_battleship.png` | 地图（矢量单色） | 战列舰 / 旗舰剪影（`ResolveShipId` 旗舰兜底），源 `svg/ship_battleship.svg` |
| 11 | `ship.cruiser` | `ship_cruiser.png` | 地图（矢量单色） | 巡洋舰剪影（`ship.g_cruiser`），源 `svg/ship_cruiser.svg` |
| 12 | `ship.destroyer` | `ship_destroyer.png` | 地图（矢量单色） | 驱逐舰剪影（`ship.d_destroyer`），源 `svg/ship_destroyer.svg` |
| 13 | `ship.patrol` | `ship_patrol.png` | 地图（矢量单色） | 巡逻舰剪影（`ship.a_patrol` / `ship.u_patrol_craft`），源 `svg/ship_patrol.svg` |
| 14 | `ship.wingman` | `ship_wingman.png` | 地图（矢量单色） | 僚机剪影（`ship.u_wingman`），源 `svg/ship_wingman.svg` |
| 15 | `contact.generic` | `contact_generic.png` | 地图（单色） | 通用接触点（情报不足） |
| 16 | `signal.optical` | `signal_optical.png` | 接触通道徽标（单色） | 光学发现角标：灯泡 + 光芒，界面淡黄染色 |
| 17 | `signal.thermal` | `signal_thermal.png` | 接触通道徽标（单色） | 热信号发现角标：火焰 + 交叉柴堆，界面红橙染色 |
| 18 | `signal.electromagnetic` | `signal_electromagnetic.png` | 接触通道徽标（单色） | 电磁发现角标：信号波纹 + 感叹号，界面青蓝染色 |
| 19 | `ship.hull_fill_mask` | `ship_hull_fill_mask.png` | HUD（单色） | 舰体填充遮罩（旧统一遮罩，HUD 已改用按舰型剪影左半填充，保留备查） |
| 20 | `status.shield` | `status_shield.png` | HUD（单色） | 护盾 / 破盾状态徽标 |
| 21 | `status.propulsion` | `status_propulsion.png` | HUD（单色） | 推进锁定 / 推进状态徽标 |

> 僚机三形态按 `BattleHudData.WingmanForms` 结构化发现（`skill.wingman` / `skill.guidance_wingman` / `skill.marker_wingman`），V 短按循环、长按释放当前形态。三张源图均为独立 AI 原图。

## 风格规范

- 彩色 9 张：256×256 透明底圆形徽标，含金属外环；圆外 alpha=0，边缘 4x 超采样抗锯齿；**原色显示，不染色**（禁用态由 `GUI.color` 乘暗、冷却遮罩与边框表达）。
- 单色 12 张（含信号角标）：64×64 viewBox、8 px 安全区、约 4 px 视觉粗细、纯白 `#FFFFFF` + alpha，由 `GUI.color` 按阵营/状态/通道染色。通道角标在世界/地图上以约 12 px 叠在敌舰图标右下角（深色底片）。
- 顺序：热诱弹 → 电磁屏蔽 → 主动探测 → 释放普通 / 制导 / 热标记僚机 → 主炮 → 镭射炮 → 制导炮弹（与界面槽位 0–3 及武器形态一致）。

## Unity 导入

- 目录：`game/Assets/Game/Art/UI/Skills/`，每张 PNG 附带 `.meta`（目录也有 `.meta`）。
- 设置：Texture Type = Default（HUD 用 `GUI.DrawTexture` 直接取 `Texture2D`）；`alphaIsTransparency=1`；mipmap 关闭；bilinear；Clamp；uncompressed；maxSize 256。
- 绑定：按 `icon-map.json` 的 `id` 填 `BattleIconAsset[]`（`BattleDemoLauncher.IconAssets` / `BattleIconCatalog.Register`）。
- 状态叠层由 `BattleSkillBar.cs` 负责：冷却遮罩、生效环、禁用变暗、长按进度条；图标本身不带冷却/高亮帧。

## 重新生成

- 彩色：`python art-source/border-recon/skill-icons/cut_color_icons.py`（只读 `source/color-sheet.jpg`，覆盖 7 张彩色母版与 24/32/48 预览）；僚机三形态另跑 `cut_wingman_icons.py`（读 `source/wingman-icons/*.jpg`，生成 `skill_wingman` / `skill_guidance_wingman` / `skill_marker_wingman`）。
- 主舰剪影：`python art-source/border-recon/skill-icons/vectorize_ship_silhouettes.py`（读 `source/ship_battleship.jpg` / `ship_cruiser.jpg` / `ship_destroyer.jpg` / `ship_patrol.jpg` / `ship_wingman.jpg`，白色主体 → 轮廓多边形 → 64×64 SVG 写到 `svg/`，横向（舰首朝右）、单色白 alpha）；随后跑 `build_icons.py` 用 resvg 矢量渲染母版统一 128 px 母版 + 24/32/48 预览。
- 通道徽标：`python art-source/border-recon/skill-icons/vectorize_signal_icons.py`（读 `source/signal_thermal.jpg` / `signal_optical.jpg` / `signal_electromagnetic.jpg`，白色主体 → 轮廓多边形 → 64×64 SVG）。
- 单色（含主舰剪影、通道徽标、HUD 徽标）：`python art-source/border-recon/skill-icons/build_icons.py`（需 `pip install resvg-py`；跳过彩色 7 张，不覆盖其母版）。
- 评审板与 `preview.html`：`python art-source/border-recon/skill-icons/build_preview.py`（依赖 `icon-map.json` 与上述 PNG）。
