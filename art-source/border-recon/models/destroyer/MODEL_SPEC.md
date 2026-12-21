# D 级驱逐舰 3D 模型规格

对应参考网图（`clipboard-2026-12-18T09-01-46-240Z-f61bd776.jpg` 类风格，用户提供的 3/4 舰图）。路线：参考图 → 彩色 3/4 主视图 → HY-3D-3.1 图生 3D → 整盒归一化。

## 资产

| 用途 | 路径 |
|---|---|
| 3/4 主视图（图生 3D 输入） | `generated-images/边境侦察-驱逐舰着色主视图.png`（2496×1664） |
| 图生 3D 输入压缩图 | `generated-images/边境侦察-驱逐舰图生3D输入.jpg`（1024 宽） |
| 最终模型 | `art-source/border-recon/models/destroyer/hero_hy31/destroyer_norm.glb` |
| 生成原始模型 | `hero_hy31/destroyer.glb`（47 MB） |
| OBJ + 4 PBR 贴图 | `hero_hy31/destroyer_src.zip` / `obj_extracted/` |
| 归一化记录 | `hero_hy31/destroyer_norm_review.json` |
| 六视图渲染 | `generated-images/destroyer_norm_renders/norm_六视图检查.png` |
| 交互预览 | `http://127.0.0.1:18902/preview_destroyer_norm.html` |
| 可编辑源文件 | `art-source/border-recon/models/destroyer/destroyer_norm.blend` |
| Unity 网格 | `game/Assets/Game/Art/Battle/Destroyer.fbx` |
| Unity 材质 + 贴图 | `Art/Battle/Materials/Destroyer_Mat.mat` + `Textures/Destroyer_{Albedo,Normal,Metallic,Roughness}.png` |
| Unity Prefab | `game/Assets/Game/Resources/Battle/Destroyer.prefab`（7 个 `HP_*` 挂点） |
| 生成/导出/资源脚本 | `hero_hy31/{normalize,export_unity,make_assets,probe}.py` |

## 规格

| 项 | 值 |
|---|---|
| 包围盒 | `1.0 × 1.5 × 4.5`（X 宽 × Y 高 × Z 长，1 unit = 1 km） |
| 轴向 | 舰首 +Z、上 +Y、右舷 +X（与 ShipView 约定一致） |
| 原点 | 包围盒中心 |
| 顶点 / 三角面 | 44,484 / 60,004（1 mesh，1 套 PBR 材质） |
| 生成任务 | `1525891646893211648`，40 credits（图生 3D 单图，HY-3D-3.1） |
| 归一化 | 原盒 `1.1881 × 0.5644 × 0.2015`（长轴 X，舰首 −X）→ 轴重映射 X→Z（取负使舰首 +Z）、Z→X、Y→Y + 非等比缩放；误差 0 |
| 有符号体积 | `+1.2653`（法线朝外） |

## 引擎椭圆修正（2026-12-19）

- **症状**：BACK 视图主喷口横向椭圆（约 1.75:1），用户要求修正。
- **根因**：原始模型喷口横截面 Y:Z=0.155:0.112（1.39:1，图生 3D 自带轻微椭圆）；归一化时宽缩放 6.45、高缩放 2.66，比例 2.42 倍把椭圆放大到 1.75:1。
- **修正**：`normalize.py` 在整盒归一化后对尾部喷口区做**局部 X 压缩**——Z 方向 −1.7→−2.2 渐进（wz），径向以喷口中心为轴、半径渐进（wx），满压缩系数随宽度目标联动。喷口变圆，外侧装甲翼基本不动（避免条纹伪影），整体包围盒精确。
- 修正后 GLB/FBX/blend 已全部重导；Prefab/材质引用路径不变，无需改动。

## 与参考图的对照

| 特征 | 结果 |
|---|---|
| 尖楔舰首 | ✅ FRONT/TOP 清晰 |
| 宽厚层叠楔形舰体 | ✅ 还原 |
| 密集炮塔/舱盖/面板细节 | ✅ 保留 |
| 中央指挥塔 | ✅ 侧视可见 |
| 尾部青蓝喷口 | ✅ BACK 视图大圆喷口 |
| 深蓝装甲 + 橙窗 + 青引擎 | ✅ 着色主视图带入 |
| 尺寸 | ✅ 精确 1.0×1.5×4.5 |

## 轴向与法线处理（关键）

本批图生 3D 长轴是 **X**（战列舰长轴 Y、巡洋舰长轴 Y，均不同）——归一化前必须用 `probe.py` 实测轴向，不能假设。

- 原模型舰首在 **−X**、喷口在 **+X**。直接 `newZ = oldX` 会让舰首落到 −Z（与 ShipView 相反，已踩坑一次）。
- 修正：`newZ = −oldX`，映射行列式 det=+1，**不翻面绕序**，法线自然朝外。
- FBX 导出再做纯旋转 `(x,y,z)→(x,−z,y)`（det=+1），把 Blender 舰首 +Z→−Y，配合 `axis_forward=-Z/axis_up=Y` 导出后落在 Unity +Z。回导包围盒 `1.0×4.5×1.5`（Blender）= Unity `1.0×1.5×4.5`。

## Unity 接线

- `ShipView.cs`：`ship.d_destroyer` → `Battle/Destroyer`；`ship.g_cruiser` → `Battle/Cruiser`；其余 → `Battle/Battleship_Flagship`；专用 Prefab 缺失退回旗舰，都没有则灰盒。舰型只看 DefinitionId（本关四舰 role 全是 Flagship）。
- 编辑器菜单 `StarPawn/重建驱逐舰 Prefab`（`BattlePrefabBuilder.RebuildDestroyer`）用 ModelImporter 真 mesh 重建。
- 全量 22 个 csproj 编译通过；Prefab GUID/fileID 引用闭合校验通过。

## 额度说明

2026-12-18 首次提交触发 HTTP 429 `daily limit exceeded for dimension hy-3d`（战列舰+巡洋舰多轮消耗）。额度恢复后于 2026-12-19 重提交成功。期间调研过本地方案：`aihub-photo-to-3d` 是 AIHub 账号授权的 CPU 重建（非 GPU TripoSR），`single-image-to-3d` 是攻略文档无推理入口——均无法绕开，最终仍走混元。
