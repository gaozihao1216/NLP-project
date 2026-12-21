# 巡洋舰 3D 模型规格

对应 09 号六视图（`generated-images/边境侦察-巡洋舰六视图-09.png`）。路线：着色六视图 → 单舰 3/4 主视图 → HY-3D-3.1 图生 3D → 整盒归一化。

## 资产

| 用途 | 路径 |
|---|---|
| 确认的六视图（白模） | `generated-images/边境侦察-巡洋舰六视图-09.png` |
| 着色六视图 | `generated-images/边境侦察-巡洋舰六视图-着色.png` |
| 3/4 主视图（图生 3D 输入） | `generated-images/边境侦察-巡洋舰着色主视图.png` |
| 最终模型 | `art-source/border-recon/models/cruiser/hero_hy31/cruiser_hero_norm.glb` |
| 生成原始模型 | `hero_hy31/cruiser_hero.glb`（48 MB） |
| OBJ + 4 PBR 贴图 | `hero_hy31/cruiser_hero_src.zip` / `obj_extracted/` |
| 归一化记录 | `hero_hy31/cruiser_norm_review.json` |
| 六视图渲染 | `generated-images/cruiser_hero_norm_renders/norm_六视图检查.png` |
| 交互预览 | `http://127.0.0.1:18901/preview_cruiser_hero_norm.html` |
| 可编辑源文件 | `art-source/border-recon/models/cruiser/cruiser_norm.blend`（56 MB） |
| Unity 网格 | `game/Assets/Game/Art/Battle/Cruiser.fbx`（4.7 MB） |
| Unity 材质 + 贴图 | `Art/Battle/Materials/Cruiser_Mat.mat` + `Textures/Cruiser_{Albedo,Normal,Metallic,Roughness}.png` |
| Unity Prefab | `game/Assets/Game/Resources/Battle/Cruiser.prefab`（7 个 `HP_*` 挂点） |
| 导出 / 资源脚本 | `hero_hy31/{normalize,export_unity,make_assets,make_prefab}.py` |

## 规格

| 项 | 值 |
|---|---|
| 包围盒 | `1.55 × 1.75 × 6.0`（X 宽 × Y 高 × Z 长，1 unit = 1 km） |
| 轴向 | 舰首 +Z、上 +Y、右舷 +X（与 ShipView 约定一致） |
| 原点 | 包围盒中心 |
| 顶点 / 三角面 | 41,159 / 60,000（1 mesh，1 套 PBR 材质） |
| 生成任务 | `1525417963271815168`，40 credits（图生 3D 单图） |
| 归一化 | 原盒 `0.3869 × 1.1692 × 0.396`（长轴 Y）→ 轴重映射 Y→Z、Z→Y + 非等比缩放；误差 0 |

## 与 09 六视图的对照

| 特征 | 结果 |
|---|---|
| 双尖臂舰首 | ✅ TOP 清晰可见 |
| 深蓝装甲 + 橙窗 + 青引擎 | ✅ 着色主视图带入 |
| 塔桥 / 腹部结构 | ✅ 侧视可见 |
| 尺寸 | ✅ 精确 1.55×1.75×6.0 |
| 梯形凹口 | ⚠️ 图生 3D 未精确复现平底梯形，简化为双尖臂缺口 |
| 尾部喷口数 | ⚠️ 模型 6 个，09 设计为 3 个（图生 3D 自由发挥） |

**已知取舍**：图生 3D 按单张 3/4 图还原，比例已归一化达标，但局部细节（凹口形状、喷口数）与 09 六视图不完全一致。这是"先出大致成果"的中间态，若需精确对齐凹口/喷口数，需后续在 Blender 里手工修。

## 法线修复（空心显示）

- **症状**：Three.js 预览（单面渲染）里舰体呈空心/不可见，但 Blender Cycles（双面着色）渲染正常。
- **根因**：归一化的轴重映射矩阵交换 Y/Z 两轴，行列式为负（−sx·sz·sy），烘焙进顶点后翻转了面绕序 → 法线朝内。有符号体积从原始 `+0.056` 变为 `−5.086` 即为证据。
- **修复**：`normalize.py` 在 `transform_apply` 后对全部面做 `bmesh.ops.reverse_faces`，并清除 glTF 导入的旧自定义法线让导出重算。修复后有符号体积 `+5.086`（朝外），六视图 PBR 光照正常。
- **Unity FBX**：`export_unity.py` 再做一次纯旋转 `(x,y,z)→(-x,z,y)`（det=+1，不翻法线），把舰首从 −Z 转到 −Y，配合 `axis_forward=-Z/axis_up=Y` 导出后落在 Unity +Z；回导包围盒仍 `1.55×6.0×1.75`（Blender）= Unity `1.55×1.75×6.0`。

## Unity 接线

- `ShipView.cs`：新增 `SetModelPrefabFor(definitionId, prefab)` 按舰型注入；`ResolveModelPrefab(definitionId)` 按优先级取「按 ID 注入 → 全局注入 → Resources 自动」。
- 自动探测：`ship.g_cruiser` → `Battle/Cruiser`；其余舰 → `Battle/Battleship_Flagship`；巡洋舰 Prefab 缺失时退回旗舰，都没有则灰盒。**舰型只看 DefinitionId，不看 SquadRole**（本关四舰 role 全是 Flagship）。
- 编辑器菜单 `StarPawn/重建巡洋舰 Prefab`（`BattlePrefabBuilder.RebuildCruiser`）用 ModelImporter 真 mesh 重建，避免手写 FBX fileID 漂移。
- 全量 22 个 csproj 编译通过；Prefab GUID/fileID 引用闭合校验通过。

## 失败路线记录（未交付）

- HY-3D-3.1 多视图白模：任务 `1525411720511676416`（50 credits），模型为方块，失败。
- HY-3D-3.1 多视图着色：任务 `1525414979729113088`（50 credits），模型为盒子+碎块，失败。
- 根因：多视图重建把"双尖臂 + 梯形凹口"误读成独立物体。着色提升识别度但解决不了该几何歧义。
