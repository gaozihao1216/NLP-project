# 僚机 / 临时小舰 3D 模型规格

路线：用户参考图（编队战机）→ 净化为单舰 3/4 主视图 → 混元 HY-3D 3.1 图生 3D → 整盒归一化 + 轴重映射 → Unity FBX/Prefab → ShipView 按 `ship.u_*` 绑定。

## 资产

| 用途 | 路径 |
|---|---|
| 3/4 主视图（图生 3D 输入） | `generated-images/僚机3-4主视图.png`（2048×2048） |
| 图生 3D 原始模型 | `hero_hy31/wingman_hy31.glb`（62 MB） |
| OBJ + 4 PBR 贴图 | `hero_hy31/wingman_src.zip`（50 MB）/ `obj_extracted/` |
| 归一化记录 | `hero_hy31/wingman_norm_review.json` |
| 最终模型 | `hero_hy31/wingman_norm.glb` |
| 可编辑源文件 | `wingman_norm.blend` |
| 原始六视图 | `hero_hy31/views_src/contact_sheet.png` |
| 归一化六视图 | `hero_hy31/views_norm/contact_sheet.png` |
| 交互预览（原始 / 归一化） | `hero_hy31/preview_wingman.html` / `preview_wingman_norm.html` |
| Unity 网格 | `game/Assets/Game/Art/Battle/Wingman.fbx` |
| Unity 材质 + 贴图 | `Art/Battle/Materials/Wingman_Mat.mat` + `Textures/Wingman_{Albedo,Normal,Metallic,Roughness}.png` |
| Unity Prefab | `game/Assets/Game/Resources/Battle/Wingman.prefab`（7 个 `HP_*` 挂点） |
| 生成/归一化/导出/资源脚本 | `hero_hy31/{normalize,export_unity,make_assets,probe,render_views}.py` |

## 规格

| 项 | 值 |
|---|---|
| 包围盒（整舰） | `4.0 × 0.7 × 3.2`（X 翼展 × Y 厚 × Z 长，1 unit = 1 km） |
| 运行时缩放 | `0.2`（僚机 role 为 Scout/Carrier，非 Flagship）→ 实战 `0.8 × 0.14 × 0.64` |
| 命中半径 | 半翼展 `0.4` = `hullRadiusKm 0.4`（`u_*.json`），自洽 |
| 轴向 | 舰首 +Z、上 +Y、右舷 +X（与 ShipView 约定一致） |
| 原点 | 包围盒中心 |
| 顶点 / 三角面 | 301,015 / 500,000（1 mesh，1 套 PBR 材质） |
| 生成任务 | `1526094438421512192`，30 credits（图生 3D 单图，HY-3D-3.1，Normal + PBR） |
| 归一化 | 原盒 `1.1732 × 0.9379 × 0.1668`（X 翼展 / Y 长，舰首 −Y / Z 厚，机背 +Z）→ 轴重映射 X→X、Z→Y、−Y→Z + 非等比缩放；误差 0 |
| 有符号体积 | `+1.0013`（法线朝外） |

## 轴向判定（关键）

图生 3D 原始轴向与本批其它舰都不同：

- 原始 EXT `(1.1732, 0.9379, 0.1668)`：X=翼展、Y=长轴（舰首 **−Y**）、Z=厚度（机背 **+Z**）。
- 六视图判定依据：`Zplus`（俯视）见完整机背 + 蓝座舱在 −Y 侧；`Yplus` 见机腹 + 双引擎。
- 映射 `newX=oldX, newY=oldZ, newZ=−oldY`，行列式 det=+1，**法线朝外，无需翻面绕序**（与巡洋舰 det<0 需 `reverse_faces` 不同）。
- FBX 导出沿用 `(x,y,z)→(x,−z,y)` 纯旋转（det=+1）+ `axis_forward=-Z/axis_up=Y`，回导 Blender `(4.0,3.2,0.7)` = Unity `(4.0,0.7,3.2)`。

## Unity 接线

- `ShipView.cs`：新增 `WingmanPrefabResource = "Battle/Wingman"` 与纯函数 `PrefabResourceFor(definitionId)`；`ship.u_*`（`u_wingman` / `u_guidance_wingman` / `u_marker_wingman` / `u_patrol_craft`）统一解析到 `Battle/Wingman`，其余舰按原逻辑（巡洋舰 / 驱逐舰 / 旗舰兜底）。判定只看 DefinitionId，不用 SquadRole。
- 编辑器菜单 `StarPawn/重建僚机 Prefab`（`BattlePrefabBuilder.RebuildWingman`）用 ModelImporter 真 mesh 重建。
- SmokeTests 新增断言 `舰模 Prefab：巡洋舰/驱逐舰/僚机/兜底按 ID 分流`，636 用例全通过。
- 全量 22 个 csproj 编译通过；Prefab/FBX/材质/贴图 GUID 引用闭合校验通过。

## 图生 3D 输入图说明

参考图是编队 3 艘 + 强蓝引擎光轨 + 星空背景，直接进图生 3D 会把 3 艘读成一团、光轨当几何。先用 ImageGen 以参考图为输入生成单舰干净 3/4 主视图（纯灰背景、去光轨、去编队），再提交混元。图生 3D 输入图 >1 MB 时 base64 作命令行参数会超长（Argument list too long），必须走 AI-HIVE media upload 拿 URL。
