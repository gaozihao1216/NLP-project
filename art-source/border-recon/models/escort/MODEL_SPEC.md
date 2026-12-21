# A 级护航舰 / 巡逻艇 3D 模型规格

路线：用户参考图（大型深灰战机 + 行星云层背景）→ 净化为单舰 3/4 主视图 → 混元 HY-3D 3.1 图生 3D → 纯轴向重映射（尺寸不调整）→ Unity FBX/Prefab → `ShipView` 按 `ship.a_patrol` 绑定。

## 资产

| 用途 | 路径 |
|---|---|
| 3/4 主视图（图生 3D 输入） | `generated-images/护航舰3-4主视图.png`（2048×2048） |
| 图生 3D 原始模型 | `hero_hy31/escort_hy31.glb`（62 MB） |
| OBJ + 4 PBR 贴图 | `hero_hy31/escort_src.zip`（50 MB）/ `obj_extracted/` |
| 归一化记录 | `hero_hy31/escort_norm_review.json` |
| 最终模型（轴重映射，尺寸未改） | `hero_hy31/escort_norm.glb` |
| 可编辑源文件 | `escort_norm.blend` |
| 原始六视图 | `hero_hy31/views_src/contact_sheet.png` |
| 重映射后六视图 | `hero_hy31/views_norm/contact_sheet.png` |
| 交互预览（原始 / 重映射） | `hero_hy31/preview_escort.html` / `preview_escort_norm.html` |
| Unity 网格 | `game/Assets/Game/Art/Battle/Escort.fbx` |
| Unity 材质 + 贴图 | `Art/Battle/Materials/Escort_Mat.mat` + `Textures/Escort_{Albedo,Normal,Metallic,Roughness}.png` |
| Unity Prefab | `game/Assets/Game/Resources/Battle/Escort.prefab`（7 个 `HP_*` 挂点） |
| 生成/归一化/导出/资源脚本 | `hero_hy31/{normalize,export_unity,make_assets,probe,render_views}.py` |

## 规格

| 项 | 值 |
|---|---|
| 包围盒 | `0.8775 × 0.25 × 1.1948`（X 翼展 × Y 厚 × Z 长，1 unit = 1 km） |
| 尺寸 | **未调整**（用户要求），仅做轴向重映射；原始盒 `(0.8775, 1.1948, 0.25)` 置换而来 |
| 命中半径 | 半长 `0.5974` ≈ `ship.a_patrol` 的 `hullRadiusKm 0.6`，自洽 |
| 轴向 | 舰首 +Z、上 +Y、右舷 +X（与 ShipView 约定一致） |
| 原点 | 包围盒中心 |
| 顶点 / 三角面 | 316,558 / 500,210（1 mesh，1 套 PBR 材质） |
| 生成任务 | `1526114223301476352`，30 credits（图生 3D 单图，HY-3D-3.1，Normal + PBR） |
| 有符号体积 | `+0.0408`（法线朝外） |

## 轴向判定（关键）

与僚机不同，本批图生 3D 舰首在 **+Y**（僚机是 −Y）：

- 原始 EXT `(0.8775, 1.1948, 0.25)`：X=翼展、Y=长轴（舰首 **+Y**）、Z=厚度（机背 **+Z**）。
- 六视图判定依据：`Xplus` / `Zplus` 视图见尖首在 +Y 侧，`Zplus` 见机背。
- 映射 `newX=−oldX, newY=oldZ, newZ=+oldY`：翼展取负使 det=+1（舰左右对称，镜像无影响），法线朝外，**无需翻面绕序**。
- 若误用 `newZ=−oldY`（僚机方案）会把舰首指向 −Z，与 ShipView 相反。
- FBX 导出沿用 `(x,y,z)→(x,−z,y)` 纯旋转（det=+1）+ `axis_forward=-Z/axis_up=Y`，回导 Blender `(0.8776,1.1948,0.25)` = Unity `(0.8776,0.25,1.1948)`。

## Unity 接线

- `ShipView.cs`：新增 `EscortPrefabResource = "Battle/Escort"`、`EscortDefinitionId = "ship.a_patrol"`；`PrefabResourceFor` 加 `ship.a_patrol → Battle/Escort` 分支。关卡里两艘敌巡逻舰即此舰型，此前走旗舰兜底。
- 编辑器菜单 `StarPawn/重建护航舰 Prefab`（`BattlePrefabBuilder.RebuildEscort`）。
- SmokeTests 断言 `舰模 Prefab：巡洋舰/驱逐舰/僚机/护航舰/兜底按 ID 分流`，636 用例全通过。
- 全量 22 个 csproj 编译通过；Prefab/FBX/材质/贴图 GUID 引用闭合校验通过。

## 图生 3D 输入图说明

参考图是大型深灰战机 + 行星云层背景 + 远处两架小僚机 + 橙蓝发光点。先用 ImageGen 净化为单舰干净 3/4 主视图（纯灰背景、去行星/云层/远处小舰/光轨），再提交混元。图生 3D 输入图 >1 MB 时 base64 作命令行参数会超长（Argument list too long），必须走 AI-HIVE media upload 拿 URL。
