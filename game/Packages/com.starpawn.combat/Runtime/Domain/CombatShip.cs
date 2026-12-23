// 单舰运行时状态。存绝对点数（血量/护盾），不存 0..1 百分比：
// 伤害单位是点，每帧反算百分比会累积误差；只在导出快照时做一次除法。
// Stats 是只读引用，不复制、不改写——同一份属性对象会被多艘同型舰共用。

using System.Collections.Generic;
using StarPawn.Combat.Contracts;
using StarPawn.Foundation;

namespace StarPawn.Combat.Domain
{
    /// <summary>过载滑动窗口的一笔记录：时刻 + 这一击护盾实际吸收掉的伤害。</summary>
    public struct OverloadLoad
    {
        public float Time;
        public float Absorbed;
    }

    /// <summary>
    /// 单座炮在本 tick 解出的射击状态。WeaponSystem 每 tick 刷新一次，
    /// 开火判定、就位计数、快照三处读的都是这一份——**只解一次**，就不会出现
    /// 「HUD 说这门能打、按开火却没出弹」这种自相矛盾。
    /// </summary>
    public struct TurretAim
    {
        /// <summary>是否解出了有效射击解（射程内 + 有锁定或瞄准点）。</summary>
        public bool HasAim;
        /// <summary>瞄准方向，**世界坐标**单位向量。无解时是沿舰首的待机朝向。</summary>
        public Vec3 Dir;
        /// <summary>瞄准距离 km。无解时为 0。</summary>
        public float DistKm;
        /// <summary>是否落在本座射界内（已含俯仰限位）。无解时恒为 false。</summary>
        public bool InArc;
        public CombatShip BeamTarget;
        public bool RequiresLock;
        public bool Obstructed;
        public bool CanAttempt => HasAim && InArc && !Obstructed && (BeamTarget == null || BeamTarget.IsAlive);
    }

    public struct TurretCharge
    {
        public EntityId TargetId;
        public float Elapsed;
    }

    /// <summary>
    /// 能量三路分配。**每舰一份**：不同舰可以各自处在导航/交战档，不存在「全队共用一套」。
    /// 原作里靠一句口令切换，所以这里仍是整体预设，不是实时滑条。
    /// </summary>
    public struct PowerAllocation
    {
        public float Propulsion;
        public float Shield;
        public float Weapons;
        public PowerPreset Preset;

        public static PowerAllocation Balanced => ForPreset(PowerPreset.Balanced);

        /// <summary>四档预设。和必须为 1，由 BattleRules.ValidatePower 把关。</summary>
        public static PowerAllocation ForPreset(PowerPreset preset)
        {
            switch (preset)
            {
                case PowerPreset.Navigation:
                    return new PowerAllocation { Propulsion = 0.5f, Shield = 0.2f, Weapons = 0.3f, Preset = preset };
                case PowerPreset.Defense:
                    return new PowerAllocation { Propulsion = 0.2f, Shield = 0.5f, Weapons = 0.3f, Preset = preset };
                case PowerPreset.Engagement:
                    return new PowerAllocation { Propulsion = 0.2f, Shield = 0.3f, Weapons = 0.5f, Preset = preset };
                case PowerPreset.Custom:
                case PowerPreset.Balanced:
                default:
                    return new PowerAllocation { Propulsion = 0.34f, Shield = 0.33f, Weapons = 0.33f, Preset = preset };
            }
        }
    }

    public sealed class CombatShip
    {
        // 身份
        public EntityId Id;
        public ContentId DefinitionId;
        public bool IsAlly;
        public SquadRole Role;
        public int SquadIndex;
        /// <summary>实体身份：常规主舰 / 护航舰 / 临时巡逻舰 / 临时僚机。</summary>
        public UnitKind UnitKind = UnitKind.Core;
        /// <summary>锁定权限。可见性只决定"看不看得见"，这里决定"能不能常规锁定"。</summary>
        public LockPermission LockPermission = LockPermission.RegularLockable;
        /// <summary>技能单位所属小队；常规舰船为空。</summary>
        public EntityId SkillGroupId;
        /// <summary>技能单位队内序号，0 为领头舰。</summary>
        public int SkillUnitIndex;
        /// <summary>是否是小队领头舰。领头舰执行导航 / 攻击意图，成员运动学跟队。</summary>
        public bool SkillIsLeader;
        /// <summary>玩家是否正在直接操控该技能单位；true 时 AI 不再写它的控制意图。</summary>
        public bool PlayerControlled;
        /// <summary>技能单位小队阶段。</summary>
        public SkillUnitPhase SkillPhase = SkillUnitPhase.None;
        /// <summary>
        /// 运动学跟随目标。护航舰用分队主舰，技能单位成员用本队领头舰。
        /// </summary>
        public EntityId FormationLeaderId;
        /// <summary>技能单位不消耗推进 / 转向能源，但仍会产生尾焰暴露。</summary>
        public bool FreeMovementCost;
        /// <summary>副炮式自动开火标记。只有护航舰会置位，主舰仍由玩家手动开火。</summary>
        public bool AutoFire;
        /// <summary>任务运输舰：固定沿航线推进、可被敌方锁定并击沉，但不属于玩家永久舰队。</summary>
        public bool IsConvoyTransport;
        /// <summary>由 ConvoySystem 自动沿任务航线推进。</summary>
        public bool RouteFollower;

        /// <summary>只读属性引用，来自配置解析，不在这里改。</summary>
        public ResolvedShipStats Stats;
        /// <summary>控制系统升级后的技能冷却倍率（1 = 未降低冷却）。</summary>
        public float SkillCooldownMultiplier = 1f;

        // 位置与姿态
        public Vec3 Pos;
        /// <summary>上一 tick 位置，供扫掠碰撞与被弹判定用。</summary>
        public Vec3 PrevPos;
        public Quat Attitude = Quat.Identity;

        // 平移：真空无阻力，速度矢量独立于朝向
        public Vec3 Velocity;
        /// <summary>主推力归一化输入：档位值，-0.5 反推，1 全速。</summary>
        public float ThrustSetpoint;

        // 转动：本体轴角速度（x=俯仰 y=偏航 z=滚转，度/秒）与归一化输入
        public Vec3 AngularVelocity;
        public Vec3 AngularInput;
        /// <summary>飞控开关。关掉后退化为纯牛顿：角速度不再被反喷衰减。</summary>
        public bool FlightAssist = true;

        // 飞行辅助：玩家可切换的自主飞行辅助（自动对齐速度方向 / 自动制动）。
        // **与上面的 FlightAssist 不是一回事**——那个是飞控阻尼（关掉就没有反喷），
        // 这个是有阶段、有结束原因的独立辅助模式。状态机见 Systems/AssistSystem.cs。
        /// <summary>当前辅助模式。Off 表示没有辅助在运行。</summary>
        public AssistMode AssistMode = AssistMode.Off;
        /// <summary>当前辅助阶段。与 AssistMode 成对，不会出现互相矛盾的状态。</summary>
        public AssistStage AssistStage = AssistStage.Idle;
        /// <summary>辅助结束原因。只在辅助停下来之后才有意义。</summary>
        public AssistEndReason AssistEndReason = AssistEndReason.None;
        public long AssistResultVersion;

        // 自动朝向（飞行辅助用的共用转向能力）：辅助接管时给出目标方向与目标角速度。
        // **与 FlightAssist 无关**——那个是飞控阻尼开关，这里是辅助自己的转向意图。
        /// <summary>自动朝向是否接管本舰姿态轴。为 true 时姿态由 AssistTargetRate 决定。</summary>
        public bool AssistHeadingActive;
        /// <summary>自动朝向的世界目标方向：舰首要指向它。长度为零表示无效方向（不转）。</summary>
        public Vec3 AssistTargetDir;
        /// <summary>自动朝向算出的目标角速度（本体坐标，度/秒）。由 AssistSystem 每 tick 写入。</summary>
        public Vec3 AssistTargetRate;
        /// <summary>
        /// 本 tick 真正生效的操舵输入（归一化）。由 MovementSystem.ResolveAppliedInput 合成，
        /// **能源计费与运动积分读的是同一份**——否则会出现「转了没扣电」或「扣了电没转」。
        /// </summary>
        public Vec3 AppliedAngularInput;

        // 分队导航（Systems/NavigationSystem.cs）。寻址单位是分队，执行者是主舰；
        // 副舰跑编队保持（目标点 = 主舰位置 + 冻结偏移）。状态口径与 Assist* 一致：
        // Stage 描述「正在做什么」，EndReason 描述「最近一次为什么结束」。
        /// <summary>是否有导航任务在身。主舰=分队导航执行中；副舰=编队保持中（常态行为）。</summary>
        public bool NavActive;
        /// <summary>本舰目标点（世界坐标 km）。</summary>
        public Vec3 NavTargetKm;
        /// <summary>导航阶段。</summary>
        public NavStage NavStage = NavStage.None;
        /// <summary>导航结束原因。只在导航停下来之后才有意义。</summary>
        public NavEndReason NavEndReason = NavEndReason.None;
        public long NavResultVersion;
        /// <summary>
        /// 副舰相对主舰的编队偏移（主舰局部坐标 km），**出场布阵时快照、整场冻结**。
        /// 将来战略层的分队准备落地后，编队偏移由那边下发，战斗侧只读这里。
        /// </summary>
        public Vec3 NavFormationOffsetKm;
        /// <summary>本舰在分队里的角色：false=主舰（执行到达链），true=副舰（编队保持）。</summary>
        public bool NavIsEscort;
        /// <summary>
        /// 编队运动学跟随：护航舰不走推进/转向控制律，位置与姿态直接由主舰槽位驱动。
        /// 手动操舵不作用于这种舰；推力恒为 0，因此编队保持不耗推进电。
        /// </summary>
        public bool FormationKinematic;
        /// <summary>传感器模式。Active 会增强电磁探测并提高自身电磁暴露。</summary>
        public SensorMode SensorMode = SensorMode.Normal;
        /// <summary>每种对抗措施一个运行时状态，按定义 ID 索引。</summary>
        public readonly Dictionary<string, CountermeasureState> Countermeasures =
            new Dictionary<string, CountermeasureState>(System.StringComparer.Ordinal);
        /// <summary>是否有护盾层。我方护航舰为 false，伤害直接走装甲与结构。</summary>
        public bool HasShield = true;

        // —— 陨石避让（导航层的一部分，主舰与副舰共用同一套逻辑）——
        /// <summary>
        /// 绕行航点激活中：本 tick 的追踪目标暂时换成 <see cref="NavAvoidWaypointKm"/>，
        /// 「本舰位置 → 原目标」路线重新无阻且离石足够远后自动解除。
        /// </summary>
        public bool NavAvoidActive;
        /// <summary>绕行航点（世界坐标 km）：位于膨胀陨石球面外侧的通过点。</summary>
        public Vec3 NavAvoidWaypointKm;
        /// <summary>
        /// 当前绕行侧（+1/-1）。一旦选定就保持（即使绕行已解除也不复位）——
        /// 同一块石头反复触发时不会每帧左右横跳。
        /// </summary>
        public int NavAvoidSide;
        /// <summary>正在绕开的陨石。石头被炮火削没（IsAlive=false）后自动解除绕行。</summary>
        public EntityId NavAvoidObstacleId;
        /// <summary>本 tick 被陨石挡住（两个绕行侧都通不过）：减速等待并向上反馈。</summary>
        public bool NavBlocked;

        // 生存
        public float Hull;

        // 护盾：三面 DR 是常驻几何状态（不消耗资源），会掉、会回的是过载缓冲池。
        // 缓冲池只在短窗口内吸收量超阈值时被扣，所以它不会退化成第二条血条。
        public float ShieldBuffer;
        /// <summary>破盾失效中：DR = 0、缓冲池锁定 0、回充与窗口累计全部暂停。</summary>
        public bool ShieldBroken;
        /// <summary>失效结束时刻（秒，绝对仿真时间）。到时只恢复 RecoverFraction，不是回满。</summary>
        public float ShieldBrokenUntil;
        /// <summary>最近一次被命中的仿真时间，用于「4 秒未受击才回充」。初值给负，开战即可回充。</summary>
        public float LastHitTime = -999f;
        /// <summary>最近一次实际出膛的仿真时间，用于开火闪光 / 余热暴露。初值给负。</summary>
        public float LastFireTime = -999f;
        /// <summary>热标记强度 0..1。由标记型僚机的热标记枪写入，只抬高目标的 thermal 暴露。</summary>
        public float HeatMarkStrength;
        /// <summary>热标记到期时刻（仿真秒）。到时归零；再次标记取更强的强度与更晚的到期。</summary>
        public float HeatMarkUntil = -999f;
        /// <summary>本窗口已经扣过的超额。不记它，同一笔超额会被重复扣，缓冲池两倍速漏。</summary>
        public float OverloadDeducted;
        /// <summary>最近 WindowSeconds 内的 {时刻, 吸收量} 记录，按插入序，超出窗口在 ShieldSystem 里剪掉。</summary>
        public readonly List<OverloadLoad> OverloadWindow = new List<OverloadLoad>();

        // 能源：每舰独立，**全舰记账**——护航舰与敌舰一样扣电、一样会熄火。
        // 曾经有过「只算主舰」的简化（SimulatesEnergy 开关），已按 T06 删除：
        // 敌舰无限电会让「玩家被压制」的结论带假象，也会让饱和战术的收益算错。
        public PowerAllocation Power = PowerAllocation.Balanced;
        /// <summary>当前储能点数（0..Stats.Power.Capacity），不是百分比。</summary>
        public float Energy;
        /// <summary>能源见底导致推进被锁：推力档位已被强制归零，回充到 RestartFraction 才解锁。</summary>
        public bool PropulsionLocked;

        // 锁定
        public EntityId LockedTargetId;
        public bool HasLock => !LockedTargetId.IsEmpty;
        public EntityId AutoFireTargetId;

        // 武器：装填是**每座炮**独立的，所以这里是一个和 Stats.Turrets 等长的数组（0 = 已装填）。
        // 一门炮打出去只让那一门进 CD，其余照常待发。
        public float[] TurretReload;
        /// <summary>逐座的瞄准结果，与 TurretReload 等长，由 WeaponSystem 每 tick 刷新。</summary>
        public TurretAim[] TurretAims;
        public float[] TurretReloadTotal;
        public TurretCharge[] TurretCharges;
        /// <summary>本 tick 已装填完的炮座数（HUD 的「X/Y 就位」左边那个 X）。</summary>
        public int TurretsLoaded;
        /// <summary>既装填完、目标又落在射界内的炮座数。这才是「现在按开火能打出去几发」。</summary>
        public int TurretsInArc;
        public Vec3 AimPoint;
        public bool HasAim;
        /// <summary>当前瞄准点来自锁定目标的提前量解算；非锁定 AimCommand 为 false。</summary>
        public bool AimUsesLead;
        /// <summary>本 tick 是否请求开火，由 ApplyCommands 置位，WeaponSystem 消费后清掉。</summary>
        public bool FireRequested;
        /// <summary>本次开火只响应哪个炮种；null = 全部炮座。由 FireCommand.OnlyKind 写入。</summary>
        public WeaponKind? FireOnlyKind;
        /// <summary>
        /// 上一 tick 的「按了开火但一门都对不上」是否已经报过事件。
        /// 不解这个：AI 每 tick 都会重提开火，事件流会被同一句 OutOfArc 刷屏。
        /// </summary>
        public bool FireRejected;

        public bool IsAlive => Hull > 0f;
        public float RadiusKm => Stats != null ? Stats.HullRadiusKm : 0f;

        public Vec3 Forward => Attitude.Forward;
        public float Health01 => Stats != null && Stats.MaxHull > 0f ? Hull / Stats.MaxHull : 0f;
        /// <summary>过载缓冲池余量。0 且未破盾说明刚从零回充；破盾期间恒为 0。</summary>
        public float Buffer01 => Stats != null && Stats.Overload.BufferCapacity > 0f
            ? ShieldBuffer / Stats.Overload.BufferCapacity : 0f;
        public float Energy01 => Stats != null && Stats.Power.Capacity > 0f ? Energy / Stats.Power.Capacity : 0f;
        public float EnergyMax => Stats != null ? Stats.Power.Capacity : 0f;
        /// <summary>
        /// 装填进度 0..1，口径是「最快的那门炮」——HUD 只有一条装填条，
        /// 让它显示「下一发什么时候能出去」比显示平均进度有用。
        /// </summary>
        public float Reload01
        {
            get
            {
                var ts = TurretReload;
                if (Stats == null || ts == null || ts.Length == 0) return 1f;
                var defs = Stats.Turrets;
                float best = 0f;
                for (int i = 0; i < ts.Length && i < defs.Length; i++)
                {
                    float p = TurretReloadProgress(i);
                    if (p > best) best = p;
                }
                return best < 0f ? 0f : (best > 1f ? 1f : best);
            }
        }

        public float TurretReloadProgress(int index)
        {
            if (TurretReload == null || TurretReload[index] <= 0f) return 1f;
            float total = TurretReloadTotal != null && TurretReloadTotal[index] > 0f
                ? TurretReloadTotal[index] : Stats.Turrets[index].ReloadSeconds;
            return System.Math.Max(0f, 1f - TurretReload[index] / total);
        }

        /// <summary>
        /// 按当前属性重建炮座状态：开局全部装填完毕（0 = 可立刻开火）。
        /// 瞄准数组一起建，长度与装填数组对齐——两者少一个都会让 WeaponSystem 每 tick 重建。
        /// </summary>
        public void ResetTurrets()
        {
            int n = Stats != null && Stats.Turrets != null ? Stats.Turrets.Length : 0;
            TurretReload = new float[n];
            TurretReloadTotal = new float[n];
            TurretCharges = new TurretCharge[n];
            TurretAims = new TurretAim[n];
            TurretsLoaded = n;
            TurretsInArc = 0;
        }

        /// <summary>
        /// 重置辅助状态。新舰开局与战斗重新初始化都走这里：
        /// 上一局的模式、阶段与结束原因都不该留在新一局里。
        /// </summary>
        public void ResetAssistState()
        {
            AssistMode = AssistMode.Off;
            AssistStage = AssistStage.Idle;
            AssistEndReason = AssistEndReason.None;
            AssistResultVersion = 0;
        }

        /// <summary>
        /// 重置导航状态（编队偏移除外——它在 Initialize 布阵时快照，与编成绑定）。
        /// </summary>
        public void ResetNavState()
        {
            NavActive = false;
            NavTargetKm = Vec3.Zero;
            NavStage = NavStage.None;
            NavEndReason = NavEndReason.None;
            NavResultVersion = 0;
            NavIsEscort = false;
        }

        /// <summary>结束导航并写明原因：清任务、清推力与自动朝向、递增版本号。</summary>
        public void EndNav(NavEndReason reason)
        {
            NavActive = false;
            NavTargetKm = Vec3.Zero;
            NavStage = NavStage.None;
            NavEndReason = reason;
            NavResultVersion++;
            ThrustSetpoint = 0f;
            AssistHeadingActive = false;
            AssistTargetDir = Vec3.Zero;
            AssistTargetRate = Vec3.Zero;
        }

        /// <summary>结算后的完整度必须保留小数，不能把「擦伤」写成满血或击沉。</summary>
        public float HullAfter01
        {
            get
            {
                if (Hull <= 0f) return 0f;
                return Health01;
            }
        }
    }
}
