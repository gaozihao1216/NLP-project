# 工程与架构 · Unity / Blender 表现层缺口

> 上级索引：[工程与架构 文档索引](README.md) ｜ 原文档：`docs/工程与架构.md` 第 11 节（2026-12-05 整合）。

---

## 11. Unity / Blender 表现层缺口

分级：P0 = 打通第一帧，P1 = 可玩可读，P2 = 看着像。状态图例：☐ 未开始 ｜ ◐ 代码已写、待编辑器验证 ｜ ☑ 已完成。

### 11.1 P0：打通第一帧

| 编号 | 问题 | 缺口 | 负责 | 状态 |
|---|---|---|---|---|
| R1 | Unity 工程未真正初始化 | 用 2021.3 打开 `game/` 生成完整 ProjectSettings；决定是否引入 URP | B | ◐ 编辑器已打开过（`ProjectSettings/` 已是完整配置、`Library/` 已生成）；URP 未引入，仍用内置管线 |
| R2 | 无场景 | `BattleSandbox.unity` / `StrategicSandbox.unity` | B | ◐ 场景由 Editor 菜单脚本生成，`Assets/Game/Scenes/` 目前为空 |
| R3 | presentation 包零源码 | 7 个战斗类落位 | B | ◐ 已落位（见 [§11.5](11-Unity与Blender表现层缺口.md)） |
| R4 | 战斗循环未接线 | `FixedUpdate` 以 1/30 s 推进仿真，`Update` 读快照刷画面 | B | ◐ 已接线 |
| R5 | 实体映射缺失 | `EntityId → View` 注册表，新实体建 View、死亡隐藏并播效果 | B | ◐ `BattleViewRegistry` 已实现 |
| R6 | 装配入口缺失 | 场景内组件调 `GameBootstrap.Create(contentRoot)` 并把 facade 交给表现层 | B | ◐ `BattleDemoLauncher` 用 `[RuntimeInitializeOnLoadMethod]` 零场景启动 |
| G2 | 本机无法验 Unity 运行的兜底 | 在能跑 Unity 的机器上完成 R1–R6 并录 30–60 s 视频 | B | ☐ 垂直切片的首个里程碑 |

### 11.2 P1：可玩可读

| 编号 | 问题 | 缺口 | 负责 | 状态 |
|---|---|---|---|---|
| R7 / G3 | 相机与比例尺换算未实现、无责任人 | 追舰第三人称相机 + 统一缩放因子（与 M3 联动） | B | ◐ `SimMath` 定 1 单位 = 1 km，相机已接入 |
| R8 | 环境渲染缺失 | 星空天空盒、星点、恒星光源、程序化陨石视觉层 | B | ◐ `StarfieldBuilder` |
| R9 | 特效缺失 | 尾焰、炮口焰、命中火花，驱动源是 `BattleEvent` | B | ◐ `BattleFx` 程序化闪光池 |
| R10 | HUD 缺失 | 血/盾三档亮度、装填、能量三档 + 当前加速度、速度、准星与提前量 | B | ◐ `BattleHud`，灰盒下要能读出"为什么打不出去 / 为什么没推力" |
| C1 | 视觉模型与碰撞球不对齐 | 约定"模型包围盒 ↔ 仿真半径"对齐规则 | A+B | ☐ 换上真舰模后 TTK 突变不超过 ±15% |
| C2 | 舰-陨石碰撞缺失 | `MovementSystem` 增加舰体 vs 陨石球推开/停挡 | A | ◐ 已有扫掠与去穿透（冒烟有回归块） |
| C3 | 舰-舰碰撞缺失 | 最低版本：不可穿越 | A | ☐ |
| G1 | content 在 Unity 中的位置未定 | StreamingAssets / Addressables / 编辑器直读 | B | ☐ |

Unity PhysX 被有意绕开（仿真自算物理、固定步长保证确定性），C2/C3 要在仿真侧做，**不是**给场景加 Collider。

### 11.3 P2：看着像

| 编号 | 问题 | 缺口 | 负责 | 状态 |
|---|---|---|---|---|
| M1 | 无任何 Blender 资产 | 最小集合：共用低模舰、陨石低模、天空盒 | B | ☐ 换模后仍能完整打一局 |
| M2 | 挂点规范未定义 | 模型定义 muzzle / engine / hit 根节点并写进资产清单 | A+B | ☐ 特效从挂点发射、随姿态正确 |
| M3 | 单位/缩放换算未定 | 统一缩放因子与换算常量落点 | A+B | ◐ `SimMath` 一处定义，全部 View 复用 |
| M4 | 导出导入管线未定 | glTF vs FBX、轴向与缩放参数、命名与目录规范 | B | ☐ 有一份资产导入规范 |
| M5 | 舰种区分未落 | 共用模型 + 涂装/缩放/挂载区分三型 | B | ☐ 三型肉眼可辨 |
| C4 | 部位判定几何升级（延后） | 球模型撑不起船头/船身分区，未来需 capsule/OBB | A | ☐ 决策记录留档即可 |

### 11.4 执行顺序

1. **P0**：R1 → R2 → R6 → R3 → R4 → R5，目标是灰盒 Cube 在 Unity 里随仿真动起来。
2. **P1**：R7–R10、C1–C3、G1，目标是完整打完一局且 HUD 可读、碰撞不穿模。
3. **P2**：M1–M5、C4，目标是用真模型替换 Primitive，涂装区分舰种。

约 85% 条目落在 B（表现与资产装配），A 名下只有 C2/C3 两条仿真侧碰撞规则——与 [§6.3](06-并行开发机制.md) 的边界表一致，不需要重新切分。

> 决策更新（2026-12-05）：主舰灰盒改为细长长方体 `1.8 × 1.6 × 8.1`（宽 × 高 × 长，km），长轴与 `Fleet.FlagshipAxisLengthKm` 一致；护航舰沿用同一外形并缩到主舰 1/5。战斗相机默认视距同步缩到 14 km（最小 6 km），R 键恢复默认视距。护航舰击沉后的换位由 `Fleet.RemoveEscort` 产出计划：应用层提交 `EscortSlotCommand` 更新仿真槽位，表现层按固定速度 6 km/s 直线平移播放过渡动画（时长按距离限幅 0.3–2.5 s，无外扩折返），终点与快照一致。战术地图滚轮缩放改为**光标锚点**：缩放前后取光标下的地图平面点，把差值补到相机焦点上，焦点限制在显示球内，重置时归零。

### 11.5 落地记录（2026-11-26 下午）

表现层灰盒管线已写完并通过离线编译验证（BuildCheck 22 个工程 0 错误，其中 Presentation / Bootstrap 首次含真源码）：

| 文件 | 内容 |
|---|---|
| `presentation/Runtime/Battle/BattleSceneController.cs` | 总控：`FixedUpdate` 1/30 s 推进仿真 → 读快照 → 排事件；`Update` 同步 View、追舰相机、胜负与结算、重开 |
| `presentation/Runtime/Battle/BattleViewRegistry.cs` | `EntityId → View` 映射与生命周期；`BattleEvent → 特效` |
| `presentation/Runtime/Battle/ShipView.cs` | 灰盒舰：Box + 舰首标 + 逐炮座视觉炮塔（按 `Turrets` 快照转 `localRotation`、装填压暗） |
| `presentation/Runtime/Battle/ProjectileView.cs`、`ObstacleView.cs` | 曳光弹（按帧位移拉长）；陨石（半径取快照、血量调暗、ID 派生固定姿态） |
| `presentation/Runtime/Battle/BattleFx.cs` | 程序化闪光池（无粒子资产） |
| `presentation/Runtime/Battle/BattleInputController.cs` | 键位 → 命令：W/S 档位、AD 偏航、RF 俯仰、QE 滚转、T 循环锁定、G 飞辅、Space/左键开火、1/2/3 能量档 |
| `presentation/Runtime/Battle/BattleHud.cs` | `OnGUI` HUD：血/盾/能/装填条、炮塔计数、三面 DR 亮度、提前量准星、目标框 + 距离、拒绝命令回显、胜负横幅 |
| `presentation/Runtime/Battle/TacticalMap*.cs` | 战术地图数据、选点与视图：独立相机 + 图层隔离 + 红线选点 |
| `presentation/Runtime/Environment/StarfieldBuilder.cs` | 程序化星空：逐像素全景天空盒 + 恒星定向光 + 深空环境光 |
| `presentation/Runtime/SimMath.cs` | 1 单位 = 1 km 口径 + 仿真 → Unity 坐标换算 |
| `Assets/Game/Bootstrap/BattleDemoLauncher.cs` | 组合根：零场景启动，自动找 `content/` 并调 `GameBootstrap.Create` |
| `presentation/Editor/BattleSceneBuilder.cs` | Editor 菜单生成战斗沙盒场景 |
| `tools/BuildCheck/UnityEngine.CoreModule/` | UnityEngine 离线编译桩（只服务 BuildCheck，不进 Unity 工程） |

已解决与未解决要分清：

- **已解决**：表现层从 0 行源码到完整灰盒管线；编译在离线下可验；HUD 与输入覆盖到全部规则可读项。
- **未解决**：编译走的是 UnityEngine **桩**，桩通过 ≠ 编辑器内通过；`Assets/Game/Scenes`、`Prefabs`、`Art` 仍是空目录，场景资产未入库（`BattleSandbox` 由 Editor 菜单现场生成）；因此 R2–R6 只能标 ◐，G2 的视频仍未产出。

---
