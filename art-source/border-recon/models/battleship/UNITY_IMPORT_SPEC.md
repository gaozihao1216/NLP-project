# 战列舰模型 Unity 导入规格与挂点清单

对应任务书 04「舰船建模与战场美术」。来源：HY-3D-3.1 六视图重建模型，经整盒归一化到目标尺寸。

## 源资产与 Unity 资产

| 用途 | 路径（仓库相对） |
|---|---|
| 可编辑源文件（Unity 工程外） | `art-source/border-recon/models/battleship/battleship_norm.blend` |
| 归一化 GLB（工程外，中间格式） | `art-source/border-recon/models/battleship/multiview_hy31/battleship_hy31_norm.glb` |
| Unity 导入网格 | `game/Assets/Game/Art/Battle/Battleship.fbx` |
| 材质 | `game/Assets/Game/Art/Battle/Materials/Battleship_Mat.mat` |
| 贴图（4 张） | `game/Assets/Game/Art/Battle/Textures/Battleship_{Albedo,Normal,Metallic,Roughness}.png` |
| 旗舰 Prefab | `game/Assets/Game/Resources/Battle/Battleship_Flagship.prefab` |
| Prefab 重建脚本 | `game/Packages/com.starpawn.presentation/Editor/BattlePrefabBuilder.cs`（菜单 StarPawn/重建战列舰 Prefab） |

所有上述资产均带 `.meta`。

## 尺寸与坐标

| 项 | 值 |
|---|---|
| 单位 | 1 Unity unit = 1 km（与 `SimMath.ToWorld` 一致） |
| 包围盒（宽×长×高） | X 1.6 × Z 8.1 × Y 1.8（Unity），即 `Battleship_Flagship.prefab` 根节点局部尺寸 |
| 原点 | 包围盒中心（整盒归一化时居中） |
| 轴向 | 舰首 +Z、上 +Y、右舷 +X（与 `ShipView` 灰盒约定一致） |
| 导出轴向 | FBX 用 Blender `axis_forward=-Z / axis_up=Y` 导出，导入 Unity 后舰首落在 +Z |
| 缩放值 | Prefab 根节点 `localScale = (1,1,1)`；`ShipView` 对护航舰再乘 0.2 |
| 顶点 / 三角面 | 45,532 / 59,858（1 个 mesh，1 套 PBR 材质） |

**已知取舍**：AI 多视图重建的原始包围盒长宽比约 1.7:1，为达到任务书标注的 8.1:1.6，做了非等比整盒缩放（长 ×6.99、宽 ×2.39、高 ×3.31）。尺寸达标，但沿长轴的细节被拉长约 7 倍——塔桥、炮塔偏长，圆形喷口略呈椭圆。这是"尺寸达标优先"的代价；若改走"造型保真优先"，需回 03 六视图手工建模。

## 挂点清单（Prefab 子节点，局部坐标 km）

| 挂点 | 局部坐标 (x, y, z) | 用途 |
|---|---|---|
| `HP_Aim` | (0, 0.4, 0) | 追舰/瞄准相机瞄点 |
| `HP_Turret_Fore` | (0, 0.5, 2.6) | 前主炮塔基座 |
| `HP_Muzzle_Fore_L` | (-0.35, 0.5, 3.0) | 前主炮左炮口（出膛特效） |
| `HP_Muzzle_Fore_R` | (0.35, 0.5, 3.0) | 前主炮右炮口（出膛特效） |
| `HP_Engine_Main_L` | (-0.45, 0, -3.8) | 左主引擎（尾焰） |
| `HP_Engine_Main_R` | (0.45, 0, -3.8) | 右主引擎（尾焰） |
| `HP_Stern` | (0, 0, -4.0) | 舰尾参考点 |

挂点坐标依据模型包围盒与 03 六视图的相对位置估算，**需在 Unity 里对照实际出膛事件 `BattleEvent.Shot.Origin` 复核微调**。

## 接线方式

- `ShipView.Build()` 优先 `Resources.Load<GameObject>("Battle/Battleship_Flagship")` 实例化；拿不到则回退灰盒（Box + 舰首标）。
- 可由 Bootstrap/场景调 `ShipView.SetModelPrefab(prefab)` 显式注入，覆盖自动探测。
- Prefab 模式：禁用所有子物体 Collider（判定仍走仿真命中球，半径 1.11 km）；跳过灰盒炮塔叠加与按血量染色（PBR 材质避免破坏贴图），受击反馈由 `BattleFx` 承担。
- 灰盒模式：完全保留原有行为（含炮塔 `AimLocalDir` 驱动、血量染色）。

## 验收状态

- [x] `.blend` 源文件、`.fbx`、4 张 PBR 贴图、`.mat`、Prefab 及全部 `.meta` 已就位
- [x] FBX 回导 Blender 包围盒 = 1.6 × 8.1 × 1.8，单 mesh 单 UV
- [x] Prefab 外部 GUID 引用闭合、无悬空 fileID
- [x] `tools/BuildCheck` 全部 csproj 编译通过（含新增 Resources/Instantiate 桩）
- [ ] Unity 编辑器内打开工程：确认 Prefab 加载、轴向、挂点与出膛事件对齐（需人工在 Unity 复核）
- [ ] 换模前后固定脚本命中数/战损/胜负一致（数值负责人复核）
