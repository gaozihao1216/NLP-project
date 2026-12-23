// 战斗契约：应用层与其他模块只依赖这一层，不接触 Combat.Domain 内部。
//
// 空间约定（重要）：仿真是三维的。契约层不绑 Unity，但坐标按右手系理解：
//   X 右、Y 上、Z 前；舰体局部 +Z 为舰首。
// 单位：位置公里、速度 km/s、加速度 km/s²、角度度、角速度度/秒、时间秒。
// 星图绝对坐标（光分）只在进入战斗时由应用层换算成这里的公里坐标。

using System;
using System.Collections.Generic;
using StarPawn.Foundation;

namespace StarPawn.Combat.Contracts
{
    /// <summary>
    /// 三维向量。Domain 程序集是 noEngineReferences，不能用 UnityEngine.Vector3，
    /// 而提前量解算又必须和表现层共用同一套数学，所以放在契约层。
    /// </summary>
    public readonly struct Vec3
    {
        public readonly float X;
        public readonly float Y;
        public readonly float Z;

        public Vec3(float x, float y, float z) { X = x; Y = y; Z = z; }

        public static readonly Vec3 Zero = new Vec3(0f, 0f, 0f);
        public static readonly Vec3 Up = new Vec3(0f, 1f, 0f);
        public static readonly Vec3 Forward = new Vec3(0f, 0f, 1f);

        public static Vec3 operator +(Vec3 a, Vec3 b) => new Vec3(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static Vec3 operator -(Vec3 a, Vec3 b) => new Vec3(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static Vec3 operator -(Vec3 a) => new Vec3(-a.X, -a.Y, -a.Z);
        public static Vec3 operator *(Vec3 a, float s) => new Vec3(a.X * s, a.Y * s, a.Z * s);
        public static Vec3 operator *(float s, Vec3 a) => a * s;
        public static Vec3 operator /(Vec3 a, float s) => new Vec3(a.X / s, a.Y / s, a.Z / s);

        public float SqrLength => X * X + Y * Y + Z * Z;
        public float Length => (float)Math.Sqrt(X * X + Y * Y + Z * Z);

        public static float Dot(Vec3 a, Vec3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

        public static Vec3 Cross(Vec3 a, Vec3 b) => new Vec3(
            a.Y * b.Z - a.Z * b.Y,
            a.Z * b.X - a.X * b.Z,
            a.X * b.Y - a.Y * b.X);

        /// <summary>零向量归一化返回零向量，不产生 NaN。</summary>
        public Vec3 Normalized
        {
            get
            {
                float len = Length;
                return len > 1e-6f ? new Vec3(X / len, Y / len, Z / len) : Zero;
            }
        }

        public static float Distance(Vec3 a, Vec3 b) => (a - b).Length;

        public override string ToString() => "(" + X.ToString("0.###") + ", " + Y.ToString("0.###") + ", " + Z.ToString("0.###") + ")";
    }

    /// <summary>转动轴。三轴的转速上限与角加速度各自独立，都是舰体参数。</summary>
    public enum ManeuverAxis { Yaw = 0, Pitch = 1, Roll = 2 }

    /// <summary>
    /// 机动参数。全部来自舰体配置（content/ships 的 maneuver 块），不在战斗代码里写倍率。
    /// 舰级差异（轻快 / 笨重）只能靠这里的数不同来体现。
    /// </summary>
    public readonly struct ManeuverProfile
    {
        /// <summary>主推进最大加速度 km/s²。</summary>
        public readonly float MaxThrustKmS2;
        public readonly float YawRateDps;
        public readonly float PitchRateDps;
        public readonly float RollRateDps;
        public readonly float YawAccelDps2;
        public readonly float PitchAccelDps2;
        public readonly float RollAccelDps2;

        public ManeuverProfile(float maxThrustKmS2,
            float yawRateDps, float pitchRateDps, float rollRateDps,
            float yawAccelDps2, float pitchAccelDps2, float rollAccelDps2)
        {
            MaxThrustKmS2 = maxThrustKmS2;
            YawRateDps = yawRateDps; PitchRateDps = pitchRateDps; RollRateDps = rollRateDps;
            YawAccelDps2 = yawAccelDps2; PitchAccelDps2 = pitchAccelDps2; RollAccelDps2 = rollAccelDps2;
        }

        public float Rate(ManeuverAxis axis)
        {
            switch (axis)
            {
                case ManeuverAxis.Yaw: return YawRateDps;
                case ManeuverAxis.Pitch: return PitchRateDps;
                default: return RollRateDps;
            }
        }

        public float Accel(ManeuverAxis axis)
        {
            switch (axis)
            {
                case ManeuverAxis.Yaw: return YawAccelDps2;
                case ManeuverAxis.Pitch: return PitchAccelDps2;
                default: return RollAccelDps2;
            }
        }

        /// <summary>
        /// 缺省推导：只在配置缺失时使用（假实现、单元测试、旧调用点）。
        /// **不要把它当运行时规则** —— 真实数值一律走配置，否则舰级差异调不出来。
        /// </summary>
        public static ManeuverProfile Derive(float maxSpeedKps, float yawRateDps)
        {
            float pitch = yawRateDps * 0.6f;
            float roll = yawRateDps * 1.8f;
            return new ManeuverProfile(
                maxSpeedKps / 8f,
                yawRateDps, pitch, roll,
                yawRateDps * 4f, pitch * 4f, roll * 4f);
        }

        public static ManeuverProfile Default => Derive(20f, 30f);
    }

    /// <summary>
    /// 能源参数。同样全部来自舰体配置（content/ships 的 power 块），代码里不写死耗电率。
    ///
    /// 单位是「能量点」而不是千瓦：这里的数值只为游戏手感标定，不追求物理量纲一致。
    /// 容量 / 满推力耗电率 ≈ 满推力能撑的秒数，调手感就调这两个。
    /// </summary>
    public readonly struct PowerProfile
    {
        /// <summary>储能总量。</summary>
        public readonly float Capacity;
        /// <summary>反应堆再生速率（每秒回充点数）。</summary>
        public readonly float RegenPerSec;
        /// <summary>主推进满档时的耗电率（每秒）。</summary>
        public readonly float PropulsionDrainPerSec;
        /// <summary>三轴姿态控制满输入时的额外耗电率（每秒）。RCS 和主推进共用一路电力。</summary>
        public readonly float TurnDrainPerSec;
        /// <summary>每次开火消耗的点数。</summary>
        public readonly float WeaponDrainPerShot;
        /// <summary>
        /// 推进重启阈值（占容量的比例）。能源耗尽后推进被强制归零，
        /// 必须回充到这个比例以上才重新可用——滞回是为了避免「一有电就又熄火」的抖动。
        /// </summary>
        public readonly float RestartFraction;

        public PowerProfile(float capacity, float regenPerSec, float propulsionDrainPerSec,
            float turnDrainPerSec, float weaponDrainPerShot, float restartFraction)
        {
            Capacity = capacity > 1f ? capacity : 1f;
            RegenPerSec = regenPerSec > 0f ? regenPerSec : 0f;
            PropulsionDrainPerSec = propulsionDrainPerSec > 0f ? propulsionDrainPerSec : 0f;
            TurnDrainPerSec = turnDrainPerSec > 0f ? turnDrainPerSec : 0f;
            WeaponDrainPerShot = weaponDrainPerShot > 0f ? weaponDrainPerShot : 0f;
            RestartFraction = restartFraction > 0f && restartFraction < 1f ? restartFraction : 0.2f;
        }

        /// <summary>缺省值：只在配置缺失时使用（假实现、单元测试、旧调用点）。</summary>
        public static PowerProfile Default =>
            new PowerProfile(120f, 3.4f, 2.2f, 0.8f, 5f, 0.2f);
    }

    /// <summary>
    /// 伤害通道。**只决定防御侧走哪条结算分支**（判面 → 护盾 DR → 过载 → 装甲 DR → 结构），
    /// **不决定投送方式**：有没有飞行时间、要不要算提前量，由武器实现决定，不由这个枚举决定。
    /// </summary>
    public enum DamageChannel
    {
        /// <summary>光束结算分支：按装甲 BeamDr 减伤。</summary>
        Beam = 0,
        /// <summary>动能结算分支：按装甲 KineticDr 减伤。</summary>
        Kinetic = 1,
    }

    /// <summary>
    /// 攻击方式（弹药/结算类型）。Cannon / Secondary 投射实体弹，Beam 蓄力后即时命中。
    /// Missile（制导炮弹）/ Area / HeatMarker（热标记枪）已定义分类与数值字段，
    /// 制导飞行、热标记行为已接入：Missile 走寻的（受热诱弹干扰），HeatMarker 写目标热属性。Area 仍未实现。
    /// </summary>
    public enum WeaponKind
    {
        Cannon = 0,
        Secondary = 1,
        Beam = 2,
        Missile = 3,
        Area = 4,
        HeatMarker = 5
    }

    /// <summary>
    /// 炮台平台分类：描述这门炮座"是什么炮台"，与 WeaponKind（打什么弹）正交。
    /// 同一平台可因舰体不同而数值不同——数值一律写在 content/ships/*.json 里。
    /// 数据层字段；行为层（制导/热标记的专属流程）尚未接入。
    /// </summary>
    public enum TurretPlatform
    {
        /// <summary>动能炮台：发射主炮/副炮实体弹。</summary>
        KineticTurret = 0,
        /// <summary>镭射炮口：舰首安装、蓄力后发射光束。</summary>
        LaserEmitter = 1,
        /// <summary>制导炮台：发射制导炮弹，主舰可装数个、制导僚机至多一个。</summary>
        GuidanceTurret = 2,
        /// <summary>热标记枪：标记类僚机持有，提高目标热属性（行为未实现）。</summary>
        HeatMarkerGun = 3
    }

    /// <summary>炮台在舰体上的安装口语义，补充 mount 坐标供表现层与规则层共用。</summary>
    public enum TurretMountPort
    {
        Bow = 0, Stern = 1, Port = 2, Starboard = 3, Dorsal = 4, Ventral = 5, Unspecified = 6
    }

    /// <summary>
    /// 炮座在舰上的职能：主炮吃技能树的「主炮强化」，副炮吃「副炮齐射」。
    /// 旧配置未写 role 时按主炮处理，保证历史数据与技能树只有一个口径。
    /// </summary>
    public enum TurretRole { Main = 0, Secondary = 1 }

    /// <summary>
    /// 技能单位职能分类：区分巡逻/制导/标记/护航，决定可装配的炮台与行为分支。
    /// 数据层字段；按职能的行为差异尚未接入。
    /// </summary>
    public enum SkillUnitRole
    {
        /// <summary>巡逻/侦察型：提供视野，通常无武器。</summary>
        Scout = 0,
        /// <summary>制导型僚机：可装配制导炮台，发射制导炮弹。</summary>
        Guidance = 1,
        /// <summary>标记型僚机：装配热标记枪，提高敌舰热属性。</summary>
        Marker = 2,
        /// <summary>普通护航/战斗僚机：实体弹自卫。</summary>
        Escort = 3
    }

    /// <summary>受击面。绑定舰体的方向盾只有这三档，没有独立朝向角。</summary>
    public enum ShieldFace { Front = 0, Side = 1, Rear = 2 }

    /// <summary>
    /// 装甲：按通道给固定减伤。`DamageReduction` 一律表示「被挡掉的比例」，
    /// 实际伤害 = 伤害 × (1 − DR)。不要把它读成「承受比例」。
    /// </summary>
    public readonly struct ArmorProfile
    {
        public readonly float BeamDr;
        public readonly float KineticDr;

        public ArmorProfile(float beamDr, float kineticDr)
        {
            BeamDr = Clamp01(beamDr);
            KineticDr = Clamp01(kineticDr);
        }

        public float DrFor(DamageChannel channel)
            => channel == DamageChannel.Beam ? BeamDr : KineticDr;

        /// <summary>缺省：光束穿薄甲、投射体吃厚甲，与护盾的强弱互补。</summary>
        public static ArmorProfile Default => new ArmorProfile(0.20f, 0.35f);

        private static float Clamp01(float v) => v < 0f ? 0f : (v > 1f ? 1f : v);
    }

    /// <summary>
    /// 护盾几何与成本。盾面强化方向恒为舰体局部 +Z（绑定舰体，见设计稿 6.1），
    /// 因此这里没有朝向角，只有三档 DR、转向损耗、回充与「每点吸收要付多少电」。
    /// </summary>
    public readonly struct ShieldProfile
    {
        /// <summary>正/侧/背三档减伤。θ ≤45° 正面、45–135° 侧面、>135° 背面。</summary>
        public readonly float FrontDr;
        public readonly float SideDr;
        public readonly float RearDr;
        /// <summary>满转时的 DR 衰减比例（0.25 = 掉四分之一）。可被 CombatWorld.TurnLossEnabled 整体关掉。</summary>
        public readonly float TurnLossFactor;
        /// <summary>受击后多久开始回充缓冲池（秒）。</summary>
        public readonly float RegenDelaySeconds;
        /// <summary>缓冲池回充速率（点/秒），按护盾能量份额与供电状态折算。</summary>
        public readonly float RegenPerSec;
        /// <summary>每点被挡掉的伤害要付多少电。付不起时 DR 按可用电比例变薄，不是免费扛。</summary>
        public readonly float DrainPerDamage;
        /// <summary>破盾失效结束后的缓冲池恢复比例（0.3 = 只回三成）。</summary>
        public readonly float RecoverFraction;

        public ShieldProfile(float frontDr, float sideDr, float rearDr,
            float turnLossFactor, float regenDelaySeconds, float regenPerSec,
            float drainPerDamage, float recoverFraction)
        {
            FrontDr = Clamp01(frontDr);
            SideDr = Clamp01(sideDr);
            RearDr = Clamp01(rearDr);
            TurnLossFactor = Clamp01(turnLossFactor);
            RegenDelaySeconds = regenDelaySeconds > 0f ? regenDelaySeconds : 0f;
            RegenPerSec = regenPerSec > 0f ? regenPerSec : 0f;
            DrainPerDamage = drainPerDamage > 0f ? drainPerDamage : 0f;
            RecoverFraction = recoverFraction > 0f && recoverFraction <= 1f ? recoverFraction : 0.3f;
        }

        public float FaceDr(ShieldFace face)
        {
            switch (face)
            {
                case ShieldFace.Front: return FrontDr;
                case ShieldFace.Side: return SideDr;
                default: return RearDr;
            }
        }

        /// <summary>缺省：三档 DR 与成本走设计稿基线，只把回充速率交给调用方。</summary>
        public static ShieldProfile DefaultFor(float regenPerSec)
            => new ShieldProfile(0.85f, 0.55f, 0.15f, 0.25f, 4f, regenPerSec, 0.12f, 0.3f);

        private static float Clamp01(float v) => v < 0f ? 0f : (v > 1f ? 1f : v);
    }

    /// <summary>
    /// 过载：短窗口内吸收量超阈值才扣缓冲池，池空则护盾失效。
    /// 阈值与池容量都是舰体参数——小舰的池小、阈值也小，否则一碰就碎。
    /// </summary>
    public readonly struct OverloadProfile
    {
        /// <summary>窗口内累计吸收量的阈值。低于它不消耗缓冲池。</summary>
        public readonly float Threshold;
        /// <summary>滑动窗口长度（秒）。</summary>
        public readonly float WindowSeconds;
        /// <summary>缓冲池容量。过载时只扣「超出阈值的增量」。</summary>
        public readonly float BufferCapacity;
        /// <summary>破盾后的失效时长（秒），期间 DR = 0 且一切回充暂停。</summary>
        public readonly float BreakSeconds;

        public OverloadProfile(float threshold, float windowSeconds, float bufferCapacity, float breakSeconds)
        {
            Threshold = threshold > 0f ? threshold : 1f;
            WindowSeconds = windowSeconds > 0f ? windowSeconds : 1.5f;
            BufferCapacity = bufferCapacity > 0f ? bufferCapacity : 1f;
            BreakSeconds = breakSeconds > 0f ? breakSeconds : 6f;
        }

        /// <summary>
        /// 缺省：阈值按缓冲池的 0.4 倍给（巡洋舰 300 → 120，与设计稿基线一致）。
        /// 小舰不按同一绝对阈值，否则 80 点的池会被两发齐射直接打穿。
        /// </summary>
        public static OverloadProfile DefaultFor(float bufferCapacity)
            => new OverloadProfile(bufferCapacity * 0.4f, 1.5f, bufferCapacity, 6f);
    }

    /// <summary>战场中心相对坐标。仅选入 Lighting 的恒星参与光照，均不参与碰撞。</summary>
    public readonly struct BattleStar
    {
        public readonly Vec3 OffsetKm;
        public readonly float Brightness, Warmth;
        public readonly StellarBody Body;

        public BattleStar(StellarBody body)
        {
            Body = body;
            const double km = DistanceUnits.KilometersPerLightMinute;
            OffsetKm = new Vec3((float)((float)body.X * km), (float)((float)body.Y * km), (float)((float)body.Z * km));
            Brightness = body.VisualBrightness;
            Warmth = body.VisualWarmth;
        }

        public BattleStar(Vec3 offsetKm, float brightness, float warmth)
        {
            OffsetKm = offsetKm; Brightness = brightness; Warmth = warmth; Body = null;
        }
    }

    /// <summary>
    /// 战斗开始输入。只含解析后的数据，不含对战略模块的反向引用。
    /// 必须自包含：任务 ID 与星系锚点都在 spec 里，结算不依赖门面当时的当前任务。
    /// </summary>
    public sealed class BattleStartSpec
    {
        public EntityId BattleId;
        public string ScenarioId;
        public string Title;
        public bool ScanAtStart;
        // null uses the procedural layout. An empty array explicitly places no obstacles.
        public BattlefieldObstacle[] Obstacles;
        public BattlefieldWaypoint[] Waypoints;
        /// <summary>产生这场战斗的任务，奖励从它读，不由门面的可变字段决定。</summary>
        public string MissionId;
        /// <summary>出发星系。战斗只做局部仿真，不修改星图。</summary>
        public EntityId OriginSystemId;
        /// <summary>交战星系。胜利后由结算工作流主张管辖，Combat 自己不改星图。</summary>
        public EntityId TargetSystemId;
        public BattleStar[] BackgroundStars = Array.Empty<BattleStar>();
        public StellarLighting Lighting { get; private set; } = StellarLighting.Empty;
        public Vec3 WeightedLightDirection { get; private set; }
        public static Vec3 DirectionTo(StellarBody star) =>
            new Vec3((float)star.X, (float)star.Y, (float)star.Z).Normalized;
        public PrimaryStar PrimaryStar { get; private set; }
        /// <summary>从战场中心指向主星，光线传播方向与之相反。</summary>
        public Vec3 ToPrimary { get; private set; }

        public void BindPrimaryStar(PrimaryStar star)
            => BindStarField(star, star == null ? Array.Empty<BattleStar>() : new[] { new BattleStar(star) });

        public void BindStarField(PrimaryStar star, BattleStar[] stars)
        {
            if (star != null && star.SystemId != TargetSystemId)
                throw new ArgumentException("主星与交战星系不一致", nameof(star));
            var bodies = new List<StellarBody>(stars.Length);
            foreach (var point in stars)
            {
                if (point.Body == null) continue;
                if (point.Body.SystemId != TargetSystemId) throw new ArgumentException("恒星不属于目标星系");
                bodies.Add(point.Body);
            }
            PrimaryStar = star;
            ToPrimary = star == null ? Vec3.Zero : DirectionTo(star);
            BackgroundStars = stars;
            Lighting = bodies.Count == 0 ? StellarLighting.Empty : new StellarLighting(bodies.ToArray());
            // 线性相位项可预合并。不可再归一化，多方向照明会削弱背光效果。
            WeightedLightDirection = Vec3.Zero;
            for (int i = 0; i < Lighting.Sources.Count; i++)
                WeightedLightDirection += Lighting.Weight(i) * DirectionTo(Lighting.Sources[i]);
        }
        public FleetEntry[] Allies;
        public FleetEntry[] Enemies;
        public string BattlefieldLayout;
        public Vec3 BattlefieldCenterKm;
        public float BattlefieldRadiusKm = BattleRules.MaxNavTargetRadiusKm;
        /// <summary>陨石布局的目标数量，受安全约束可少生成，0 表示关闭。</summary>
        public int AsteroidCount = 40;
        /// <summary>己方最多携带的舰船（武器库装备）数量；0 表示沿用旧行为不限制。</summary>
        public int MaxAllyShips;
        /// <summary>己方最多携带的主舰数量；0 表示不单独限制主舰数。</summary>
        public int MaxAllyFlagships;
        /// <summary>恒星光照强度 0..1，只作用于光暴露；缺省取中等光照。</summary>
        private float _legacyStarlight = BattleRules.DefaultStarlight01;
        public float Starlight01
        {
            get => Lighting.Sources.Count == 0 ? _legacyStarlight : Lighting.Light01;
            set => _legacyStarlight = value;
        }
        /// <summary>技能单位小队定义。空数组表示本场没有可部署的巡逻舰 / 僚机。</summary>
        public SkillUnitDefinition[] SkillUnits;
        /// <summary>对抗措施定义（热诱弹 / 电磁干扰）。空数组表示本场没有可用对抗措施。</summary>
        public CountermeasureDefinition[] Countermeasures;
        /// <summary>可选：护航等任务的敌军持续增援规则；为空表示不增援。</summary>
        public EnemyReinforcementRule EnemyReinforcement;
        public BattleObjective Objective;
        /// <summary>难度档位与倍率参数。旧调用点未填时为 Normal 默认。</summary>
        public BattleDifficultyProfile Difficulty = BattleDifficultyProfile.Default;
        public int RandomSeed;
        public float FixedStep;

        public BattleStartSpec ForSession(EntityId battleId, EntityId system)
        {
            var spec = (BattleStartSpec)MemberwiseClone();
            spec.BattleId = battleId;
            spec.OriginSystemId = system;
            spec.TargetSystemId = system;
            if (system != TargetSystemId)
            {
                spec.BindPrimaryStar(null);
                spec.BackgroundStars = Array.Empty<BattleStar>();
            }
            return spec;
        }
    }

    /// <summary>
    /// 敌军持续增援规则：场上存活敌舰低于目标值时，按随机延迟逐艘补充。
    /// 模板只保留舰型/属性/身份，不沿用固定出生点；出生位置由运行期在战场内随机选取。
    /// </summary>
    public sealed class EnemyReinforcementRule
    {
        public bool Enabled;
        /// <summary>希望维持的场上存活敌舰数量（含初始敌舰）。</summary>
        public int TargetAliveEnemies = 2;
        public float MinDelaySeconds = 8f;
        public float MaxDelaySeconds = 20f;
        public float MinSpawnDistanceKm = 120f;
        public float MaxSpawnDistanceKm = 260f;
        /// <summary>0 表示不设总增援上限（任务时限内持续补充）。</summary>
        public int MaxSpawns;
        public FleetEntry[] Templates = new FleetEntry[0];
    }

    public readonly struct BattlefieldObstacle
    {
        public readonly EntityId Id;
        public readonly Vec3 PositionKm;
        public readonly float RadiusKm;

        public BattlefieldObstacle(EntityId id, Vec3 positionKm, float radiusKm)
        {
            Id = id;
            PositionKm = positionKm;
            RadiusKm = radiusKm;
        }
    }

    public readonly struct BattlefieldWaypoint
    {
        public readonly string Id;
        public readonly string Label;
        public readonly Vec3 PositionKm;

        public BattlefieldWaypoint(string id, string label, Vec3 positionKm)
        {
            Id = id;
            Label = label;
            PositionKm = positionKm;
        }
    }

    /// <summary>固定副本地图快照：中心、半径、障碍与航点。由内容层加载，应用层按目标星系注入战斗。</summary>
    public sealed class BattlefieldLayoutDefinition
    {
        public string Id;
        public string Name;
        public Vec3 CenterKm;
        public float RadiusKm;
        public int Seed;
        public BattlefieldObstacle[] Obstacles = new BattlefieldObstacle[0];
        public BattlefieldWaypoint[] Waypoints = new BattlefieldWaypoint[0];
    }

    /// <summary>固定战场布局来源。星图节点和星图任务通过 battlefieldId 引用它。</summary>
    public interface IBattlefieldSource
    {
        BattlefieldLayoutDefinition[] All { get; }
        bool TryGet(string battlefieldId, out BattlefieldLayoutDefinition layout);
    }

    /// <summary>战斗关卡模板来源（content/battles/*.json）。由 Bootstrap 装配，应用层只消费解析结果。</summary>
    public interface IBattleScenarioSource
    {
        bool TryGet(string scenarioId, out BattleStartSpec spec);
    }

    /// <summary>
    /// 已解析的战斗属性。由内容定义在进入战斗前算好，Combat 不查内容库、不认识 ContentId 的含义。
    /// 字段不可变，避免不同舰共用同一份属性对象时被互相改写。
    /// </summary>
    /// <summary>
    /// 一个炮座。装填、装药、射界**每座独立**：四门炮不会因为一门开火就一起等 CD。
    ///
    /// 不建模炮塔转向速度——这是有意的。数十门炮各带转速会让「能不能打」取决于一个玩家读不出来的
    /// 中间量；本作只判断两件事：**装填好了没**、**目标在不在射界里**。转向交给舰体。
    ///
    /// 朝向用「中心角 + 半张角」而不是 min/max，是为了避开 180° 处的回绕：
    /// 舰尾炮写 center=180 / half=140 就是 40..320，不需要任何跨零特判。
    /// </summary>
    public sealed class TurretProfile
    {
        /// <summary>"bow.l" / "stern" 之类，只用于事件与调试，不参与运算。</summary>
        public readonly string Id;
        /// <summary>炮座在舰体坐标里的位置（km）：x 右、y 上、z 舰首。</summary>
        public readonly float MountRightKm;
        public readonly float MountUpKm;
        public readonly float MountForwardKm;
        /// <summary>射界方位中心，相对舰首，右为正。</summary>
        public readonly float YawCenterDeg;
        /// <summary>射界半张角 0..180。140 表示「左右各 140°，打不到自己舰体」。</summary>
        public readonly float YawHalfArcDeg;
        /// <summary>俯仰上下限（度），抬头为正。</summary>
        public readonly float PitchMinDeg;
        public readonly float PitchMaxDeg;
        public readonly float ReloadSeconds;
        public readonly float Damage;
        public readonly float ShellVelocityKps;
        public readonly float MaxRangeKm;
        /// <summary>结算通道，决定装甲分支。</summary>
        public readonly DamageChannel Channel;
        /// <summary>武器种类。默认 Cannon，兼容所有旧配置与手工构造。</summary>
        public readonly WeaponKind Kind;
        public readonly float ChargeSeconds;

        /// <summary>炮台平台分类。默认按 Kind 推导，兼容旧配置。</summary>
        public readonly TurretPlatform Platform;
        /// <summary>安装口语义。默认 Unspecified。</summary>
        public readonly TurretMountPort MountPort;
        /// <summary>制导炮弹直线飞行后进入寻的的距离（km）。非制导炮台为 0。</summary>
        public readonly float GuidedFlightKm;
        /// <summary>僚机发射制导弹的自锁距离（km）。0 表示不启用。</summary>
        public readonly float HomingRangeKm;
        /// <summary>热标记强度 0..1（行为未实现，仅存数据）。非标记枪为 0。</summary>
        public readonly float HeatMarkStrength01;
        /// <summary>炮座职能：主炮 / 副炮。默认主炮，兼容旧配置。</summary>
        public readonly TurretRole Role;

        public TurretProfile(string id,
            float mountRightKm, float mountUpKm, float mountForwardKm,
            float yawCenterDeg, float yawHalfArcDeg, float pitchMinDeg, float pitchMaxDeg,
            float reloadSeconds, float damage, float shellVelocityKps, float maxRangeKm,
            DamageChannel channel, WeaponKind kind = WeaponKind.Cannon, float chargeSeconds = 0f,
            TurretPlatform? platform = null, TurretMountPort mountPort = TurretMountPort.Unspecified,
            float guidedFlightKm = 0f, float homingRangeKm = 0f, float heatMarkStrength01 = 0f,
            TurretRole role = TurretRole.Main)
        {
            Id = string.IsNullOrEmpty(id) ? "gun" : id;
            MountRightKm = mountRightKm;
            MountUpKm = mountUpKm;
            MountForwardKm = mountForwardKm;
            YawCenterDeg = yawCenterDeg;
            YawHalfArcDeg = yawHalfArcDeg < 0f ? 0f : (yawHalfArcDeg > 180f ? 180f : yawHalfArcDeg);
            PitchMinDeg = pitchMinDeg;
            PitchMaxDeg = pitchMaxDeg < pitchMinDeg ? pitchMinDeg : pitchMaxDeg;
            ReloadSeconds = reloadSeconds > 0f ? reloadSeconds : 0.01f;
            Damage = damage < 0f ? 0f : damage;
            ShellVelocityKps = kind == WeaponKind.Beam ? 0f : shellVelocityKps > 0f ? shellVelocityKps : 0.01f;
            MaxRangeKm = maxRangeKm > 0f ? maxRangeKm : 0.01f;
            Channel = channel;
            Kind = kind;
            ChargeSeconds = chargeSeconds;
            Platform = platform ?? DefaultPlatform(kind);
            MountPort = mountPort;
            GuidedFlightKm = Math.Max(0f, guidedFlightKm);
            HomingRangeKm = Math.Max(0f, homingRangeKm);
            HeatMarkStrength01 = heatMarkStrength01 < 0f ? 0f : (heatMarkStrength01 > 1f ? 1f : heatMarkStrength01);
            Role = role;
        }

        /// <summary>旧配置未写 platform 时的推导：仅用于让历史配置继续工作。</summary>
        private static TurretPlatform DefaultPlatform(WeaponKind kind)
        {
            switch (kind)
            {
                case WeaponKind.Beam: return TurretPlatform.LaserEmitter;
                case WeaponKind.Missile: return TurretPlatform.GuidanceTurret;
                case WeaponKind.HeatMarker: return TurretPlatform.HeatMarkerGun;
                default: return TurretPlatform.KineticTurret;
            }
        }

        /// <summary>炮座位置（舰体坐标）。</summary>
        public Vec3 MountLocal => new Vec3(MountRightKm, MountUpKm, MountForwardKm);
    }

    /// <summary>视野状态。默认 0 = Detected，避免旧的手工快照在表现层全部变成未知。</summary>
    public enum VisibilityState { Detected, LastKnown, Unknown }

    /// <summary>点亮该接触的主要通道。</summary>
    public enum DetectionChannel { None, Optical, Thermal, Electromagnetic }

    /// <summary>
    /// 某一阵营视角下对一艘敌舰的共享接触记录。
    /// 视野状态直接标在敌舰上，不维护每个友军的全量分数。
    /// </summary>
    public sealed class VisibilityRecord
    {
        public VisibilityState State = VisibilityState.Unknown;
        public Vec3 LastKnownPosition;
        public float LastDetectedTime = -999f;
        public float LastLostTime = -999f;
        public bool CanLockThisTick;
        public DetectionChannel DetectedBy = DetectionChannel.None;
        public EntityId BinderId;
    }

    /// <summary>
    /// 三通道探测 / 暴露配置。传感器与基础暴露都归一化到 [0,1]；
    /// falloff 是该通道指数衰减的特征距离（km）。
    /// </summary>
    public sealed class DetectionProfile
    {
        public readonly float OpticalSensor;
        public readonly float ThermalSensor;
        public readonly float ElectromagneticSensor;
        public readonly float OpticalBaseExposure;
        public readonly float ThermalBaseExposure;
        public readonly float ElectromagneticBaseExposure;
        public readonly float OpticalFalloffKm;
        public readonly float ThermalFalloffKm;
        public readonly float ElectromagneticFalloffKm;

        public DetectionProfile(float opticalSensor, float thermalSensor, float electromagneticSensor,
            float opticalBaseExposure, float thermalBaseExposure, float electromagneticBaseExposure,
            float opticalFalloffKm, float thermalFalloffKm, float electromagneticFalloffKm)
        {
            OpticalSensor = opticalSensor > 0f ? opticalSensor : 0f;
            ThermalSensor = thermalSensor > 0f ? thermalSensor : 0f;
            ElectromagneticSensor = electromagneticSensor > 0f ? electromagneticSensor : 0f;
            OpticalBaseExposure = Clamp01(opticalBaseExposure);
            ThermalBaseExposure = Clamp01(thermalBaseExposure);
            ElectromagneticBaseExposure = Clamp01(electromagneticBaseExposure);
            OpticalFalloffKm = opticalFalloffKm > 0f ? opticalFalloffKm : 1f;
            ThermalFalloffKm = thermalFalloffKm > 0f ? thermalFalloffKm : 1f;
            ElectromagneticFalloffKm = electromagneticFalloffKm > 0f ? electromagneticFalloffKm : 1f;
        }

        public static DetectionProfile Default => new DetectionProfile(
            1f, 0.8f, 1.2f, 0.4f, 0.3f, 0.6f, 900f, 350f, 2500f);

        private static float Clamp01(float v) => v < 0f ? 0f : (v > 1f ? 1f : v);
    }

    public sealed class ResolvedShipStats
    {
        public readonly float MaxHull;
        public readonly float MaxSpeedKps;
        /// <summary>偏航转速上限，等价于 Maneuver.YawRateDps，保留给旧调用点。</summary>
        public readonly float TurnRateDps;
        public readonly float GunDamage;
        public readonly float GunRangeKm;
        public readonly float ShellVelocityKps;
        public readonly float ReloadSeconds;
        public readonly float Accuracy01;

        /// <summary>碰撞半径 km。舰体尺寸参数，不由血量推导（血量只是缺省值来源）。</summary>
        public readonly float HullRadiusKm;
        public readonly float ShieldRadiusKm;
        /// <summary>机动参数：推力加速度、三轴转速上限与角加速度。</summary>
        public readonly ManeuverProfile Maneuver;
        /// <summary>散布角上限（度）。精度 1 时无散布，精度 0 时达到该上限。</summary>
        public readonly float MaxSpreadDeg;
        /// <summary>能源参数：容量、再生与各路耗电率。</summary>
        public readonly PowerProfile Power;
        /// <summary>装甲减伤，按通道给。</summary>
        public readonly ArmorProfile Armor;
        /// <summary>护盾几何、转向损耗与抗伤耗电。</summary>
        public readonly ShieldProfile Shield;
        /// <summary>过载缓冲池与破盾失效。</summary>
        public readonly OverloadProfile Overload;
        /// <summary>三通道探测 / 暴露属性；缺省时走 DetectionProfile.Default。</summary>
        public readonly DetectionProfile Detection;

        /// <summary>
        /// 炮座表，**武器参数的唯一真源**：射程/装药/装填/弹速都按座给。
        /// 上面的 GunDamage / GunRangeKm / ShellVelocityKps / ReloadSeconds 只是对外汇总口径
        /// （最大射程、最大单发、最快装填），给 AI 站位、HUD 与旧调用点用，不参与结算。
        /// </summary>
        public readonly TurretProfile[] Turrets;

        /// <summary>
        /// 配置缺省散布上限（度）。标定依据：在 60% 射程上，落点散布半径约等于 1.4 倍舰体半径，
        /// 保证命中率在三到五成之间。原计划的 8° 在 180 km 处横向 25 km，比舰体半径大两个量级，
        /// 会导致整场打不中——已作废。
        /// </summary>
        public const float DefaultMaxSpreadDeg = 1.0f;

        /// <summary>旧构造：缺省半径按血量三次方根推导，机动走 ManeuverProfile.Derive。</summary>
        public ResolvedShipStats(float maxHull, float maxSpeedKps, float turnRateDps,
            float gunDamage, float gunRangeKm, float shellVelocityKps, float reloadSeconds,
            float shieldCapacity, float shieldRegenPerSec, float accuracy01)
            : this(maxHull, maxSpeedKps, turnRateDps, gunDamage, gunRangeKm, shellVelocityKps,
                   reloadSeconds, shieldCapacity, shieldRegenPerSec, accuracy01,
                   HullRadiusKmFromHull(maxHull), ManeuverProfile.Derive(maxSpeedKps, turnRateDps),
                   DefaultMaxSpreadDeg, PowerProfile.Default)
        {
        }

        /// <summary>完整构造：机动与半径显式给出，能源/护盾/装甲走缺省（测试与旧调用点用）。</summary>
        public ResolvedShipStats(float maxHull, float maxSpeedKps, float turnRateDps,
            float gunDamage, float gunRangeKm, float shellVelocityKps, float reloadSeconds,
            float shieldCapacity, float shieldRegenPerSec, float accuracy01,
            float hullRadiusKm, ManeuverProfile maneuver, float maxSpreadDeg)
            : this(maxHull, maxSpeedKps, turnRateDps, gunDamage, gunRangeKm, shellVelocityKps,
                   reloadSeconds, shieldCapacity, shieldRegenPerSec, accuracy01,
                   hullRadiusKm, maneuver, maxSpreadDeg, PowerProfile.Default)
        {
        }

        /// <summary>全参构造：连能源一起给出，护盾/装甲/过载走缺省。</summary>
        public ResolvedShipStats(float maxHull, float maxSpeedKps, float turnRateDps,
            float gunDamage, float gunRangeKm, float shellVelocityKps, float reloadSeconds,
            float shieldCapacity, float shieldRegenPerSec, float accuracy01,
            float hullRadiusKm, ManeuverProfile maneuver, float maxSpreadDeg, PowerProfile power)
            : this(maxHull, maxSpeedKps, turnRateDps, gunDamage, gunRangeKm, shellVelocityKps,
                   reloadSeconds, shieldCapacity, shieldRegenPerSec, accuracy01,
                   hullRadiusKm, maneuver, maxSpreadDeg, power,
                   ArmorProfile.Default,
                   ShieldProfile.DefaultFor(shieldRegenPerSec),
                   OverloadProfile.DefaultFor(shieldCapacity))
        {
        }

        /// <summary>真实配置走这条：装甲、护盾、过载全部显式给出，战斗代码不写任何倍率。</summary>
        public ResolvedShipStats(float maxHull, float maxSpeedKps, float turnRateDps,
            float gunDamage, float gunRangeKm, float shellVelocityKps, float reloadSeconds,
            float shieldCapacity, float shieldRegenPerSec, float accuracy01,
            float hullRadiusKm, ManeuverProfile maneuver, float maxSpreadDeg, PowerProfile power,
            ArmorProfile armor, ShieldProfile shield, OverloadProfile overload,
            TurretProfile[] turrets = null, float? shieldRadiusKm = null, DetectionProfile detection = null,
            bool allowNoTurrets = false)
        {
            MaxHull = maxHull; MaxSpeedKps = maxSpeedKps; TurnRateDps = turnRateDps;
            GunDamage = gunDamage; GunRangeKm = gunRangeKm; ShellVelocityKps = shellVelocityKps;
            ReloadSeconds = reloadSeconds; Accuracy01 = accuracy01;
            HullRadiusKm = hullRadiusKm; Maneuver = maneuver;
            ShieldRadiusKm = shieldRadiusKm ?? hullRadiusKm;
            MaxSpreadDeg = maxSpreadDeg > 0f ? maxSpreadDeg : DefaultMaxSpreadDeg;
            Power = power; Armor = armor; Shield = shield; Overload = overload;
            Detection = detection ?? DetectionProfile.Default;

            // 没给炮座表 = 旧的单炮舰：一门全向炮，参数取舰体标量。行为与炮塔化之前一致，
            // 差别只在于旧代码把出界方向钳到 ±15° 锥边再开火，现在做的是「射界外就不打」。
            Turrets = turrets != null && (turrets.Length > 0 || allowNoTurrets)
                ? turrets
                : new[]
                {
                    new TurretProfile("gun", 0f, 0f, 0f, 0f, 180f, -90f, 90f,
                        reloadSeconds, gunDamage, shellVelocityKps, gunRangeKm, DamageChannel.Kinetic)
                };
        }

        /// <summary>
        /// 生成无武器单位属性：保留舰体、机动、能源与视野，炮座表置空。
        /// 巡逻舰按表格口径是纯传感器节点，不能用「没配炮就默认给一门炮」的旧规则。
        /// </summary>
        public ResolvedShipStats ForUnarmed()
            => new ResolvedShipStats(
                MaxHull, MaxSpeedKps, TurnRateDps,
                0f, GunRangeKm, ShellVelocityKps, ReloadSeconds,
                0f, 0f, Accuracy01, HullRadiusKm, Maneuver, MaxSpreadDeg,
                Power, Armor, Shield, Overload, new TurretProfile[0],
                ShieldRadiusKm, Detection, allowNoTurrets: true);

        /// <summary>我方护航舰相对原舰型血量的倍率：副炮定位需要更厚的结构。</summary>
        public const float EscortHullMultiplier = 2.5f;

        /// <summary>
        /// 生成护航舰专用属性：只加厚结构，机动、武器、能源、装甲与炮座保持原舰型配置。
        /// 护盾有无由 CombatShip.HasShield 控制，不在属性里做第二份口径。
        /// </summary>
        public ResolvedShipStats ForEscortHull(float multiplier = EscortHullMultiplier)
        {
            float hull = MaxHull * multiplier;
            return new ResolvedShipStats(hull, MaxSpeedKps, TurnRateDps,
                GunDamage, GunRangeKm, ShellVelocityKps, ReloadSeconds,
                0f, 0f, Accuracy01, HullRadiusKm, Maneuver, MaxSpreadDeg,
                Power, Armor, Shield, Overload, Turrets, ShieldRadiusKm, Detection);
        }

        /// <summary>缺省半径：0.04 × cbrt(MaxHull) → 120/300/800 血对应 0.20/0.27/0.37 km。</summary>
        public static float HullRadiusKmFromHull(float maxHull)
            => 0.04f * (float)Math.Pow(Math.Max(1f, maxHull), 1.0 / 3.0);

        /// <summary>测试与假实现用的默认属性。</summary>
        public static ResolvedShipStats Default => new ResolvedShipStats(
            100f, 20f, 30f, 10f, 300f, 3f, 3f, 60f, 2f, 0.9f);
    }

    /// <summary>
    /// 技能单位小队定义。舰体数值由 ShipDefinitionId 指向 content/ships/*.json，
    /// 这里只放 CD / 寿命 / 队规模 / 阵型等技能规则，避免调 CD 时误改舰体属性。
    /// </summary>
    public sealed class SkillUnitDefinition
    {
        public string Id;
        public UnitKind Kind;
        /// <summary>职能分类：巡逻/制导/标记/护航。默认按 Kind 推导，兼容旧配置。</summary>
        public SkillUnitRole Role = SkillUnitRole.Scout;
        /// <summary>本技能实例化出的僚机舰体定义 ID（content/ships/*.json）。</summary>
        public string ShipDefinitionId;
        /// <summary>
        /// 可释放本技能的主舰定义 ID（绑定舰体）。为空表示任意舰都可释放，兼容旧配置。
        /// 当前配置：制导僚机绑定 d_destroyer（驱逐舰高制导伤害），标记僚机绑定 g_cruiser。
        /// </summary>
        public string OwnerShipDefinitionId;
        public ResolvedShipStats Stats;
        public float CooldownSeconds;
        public float LifetimeSeconds;
        public int MaxActiveGroups;
        /// <summary>一次释放生成的单位数。Squad 模式是队员数；AreaSpread 模式是独立巡逻舰数。</summary>
        public int MembersPerGroup;
        /// <summary>Squad = 领头舰跟队；AreaSpread = 区域内独立散布。</summary>
        public SkillUnitDeployment DeploymentMode;
        public Vec3 SpawnOffsetLocalKm;
        /// <summary>队内横向间距。领头舰在中间，其余成员按左右展开。</summary>
        public float FormationSpacingKm;
        /// <summary>AreaSpread 模式下的巡逻点分布半径；Squad 模式可为 0。</summary>
        public float PatrolRadiusKm;
        /// <summary>Squad 模式只操控 / 驱动领头舰；AreaSpread 模式下每艘独立导航。</summary>
        public bool LeaderOnlyControl;
        /// <summary>巡逻舰固定无武器；配置里显式写明，避免“忘了配炮”被当成有武器。</summary>
        public bool Unarmed;
        public LockPermission LockPermission;

        public bool IsValid => !string.IsNullOrEmpty(Id) &&
            (Kind == UnitKind.PatrolCraft || Kind == UnitKind.Wingman) &&
            !string.IsNullOrEmpty(ShipDefinitionId) && Stats != null &&
            CooldownSeconds > 0f && LifetimeSeconds > 0f &&
            MaxActiveGroups > 0 &&
            MembersPerGroup == SkillUnitRules.ExpectedMembers(Kind) &&
            FormationSpacingKm >= 0f &&
            (DeploymentMode == SkillUnitDeployment.Squad ||
             (DeploymentMode == SkillUnitDeployment.AreaSpread && PatrolRadiusKm > 0f));
    }

    /// <summary>
    /// 对抗措施定义。舰体 / 技能参数仍由独立配置提供，这里只描述释放方式、CD、寿命与强度。
    /// </summary>
    public sealed class CountermeasureDefinition
    {
        public string Id;
        public CountermeasureKind Kind;
        public float CooldownSeconds;
        public float DurationSeconds;
        public float EnergyCost;
        /// <summary>热诱弹数量。电磁干扰忽略该字段。</summary>
        public int HeatFlareCount;
        /// <summary>热诱弹相对释放舰的初始散布半径（km）。</summary>
        public float HeatFlareSpreadKm;
        /// <summary>热诱弹强度。当前只给未来制导弹系统消费，不进入 DetectionSystem。</summary>
        public float HeatFlareStrength;
        /// <summary>电磁干扰期间自身电磁暴露倍率；必须大于 0。</summary>
        public float ElectromagneticExposureMultiplier;

        public bool IsValid
        {
            get
            {
                if (string.IsNullOrEmpty(Id) || CooldownSeconds <= 0f || DurationSeconds <= 0f ||
                    EnergyCost < 0f || HeatFlareCount < 0 || HeatFlareSpreadKm < 0f ||
                    HeatFlareStrength < 0f || ElectromagneticExposureMultiplier <= 0f ||
                    ElectromagneticExposureMultiplier > 1f) return false;
                if (Kind == CountermeasureKind.HeatFlare)
                    return HeatFlareCount > 0 && HeatFlareStrength > 0f;
                return Kind == CountermeasureKind.ElectromagneticJam;
            }
        }
    }

    /// <summary>按定义 ID 取对抗措施配置。由 Bootstrap 装配，Combat 不读文件。</summary>
    public interface ICountermeasureSource
    {
        CountermeasureDefinition[] All { get; }
        bool TryGet(string definitionId, out CountermeasureDefinition definition);
    }

    /// <summary>按定义 ID 取技能单位小队配置。由 Bootstrap 装配，Combat 不读文件。</summary>
    public interface ISkillUnitSource
    {
        SkillUnitDefinition[] All { get; }
        bool TryGet(string definitionId, out SkillUnitDefinition definition);
    }

    /// <summary>
    /// 按定义 ID 取已解析的战斗属性。应用层只认这个接口，
    /// 具体是读 content/ships 的 JSON、还是内存表，由 Bootstrap 装配时决定。
    /// </summary>
    public interface IShipStatsSource
    {
        bool TryGet(string definitionId, out ResolvedShipStats stats);
    }

    public sealed class FleetEntry
    {
        public EntityId ShipId;
        public ContentId DefinitionId;
        public SquadRole Role;
        /// <summary>玩家分队槽位 0..3；敌舰也填，用于统一的编成校验。</summary>
        public int SquadIndex;
        public SpawnPoint Spawn;
        /// <summary>护航舰是否像副炮一样自动开火；主舰恒为 false，由玩家手动开火。</summary>
        public bool AutoFire;
        /// <summary>任务运输舰/受保护单位：计入战场编成与目标判定，但不占玩家携带上限、不写入长期战损。</summary>
        public bool IsTransport;
        /// <summary>是否由战斗层沿任务航线自动推进（运输舰使用）。</summary>
        public bool FollowRoute;
        public ResolvedShipStats Stats;
        /// <summary>装备/升级项（槽位、类型、等级）。为空表示没有额外装备信息。</summary>
        public EquipmentSpec[] Equipment = new EquipmentSpec[0];
        /// <summary>控制系统升级后的技能冷却倍率（1 = 未降低冷却）。</summary>
        public float SkillCooldownMultiplier = 1f;
        /// <summary>继承的战损：0=上一场被摧毁，1=完好。Combat 不得无条件重置为满。</summary>
        public float InheritedHull01;
        public bool IsLaunchable => InheritedHull01 > 0f && Stats != null;
    }

    /// <summary>出场位置与初始姿态（3D）。3 参构造保留给旧调用点，等价于 z=0、pitch=0、roll=0。</summary>
    public readonly struct SpawnPoint
    {
        public readonly float X;
        public readonly float Y;
        public readonly float Z;
        public readonly float Yaw;
        public readonly float Pitch;
        public readonly float Roll;

        public SpawnPoint(float x, float y, float heading)
        {
            X = x; Y = y; Z = 0f; Yaw = heading; Pitch = 0f; Roll = 0f;
        }

        public SpawnPoint(float x, float y, float z, float yaw, float pitch, float roll)
        {
            X = x; Y = y; Z = z; Yaw = yaw; Pitch = pitch; Roll = roll;
        }
    }

    public enum SquadRole { Flagship, Escort, Scout, Carrier }
    public enum SquadOrder { Follow, AttackTarget, Scout, Withdraw, Hold, Launch }

    /// <summary>
    /// 战斗单位身份。与 SquadRole 分开：SquadRole 是玩家分队槽位，UnitKind 是实体类型，
    /// 技能召唤的临时小队不进 Fleet、不占 SquadRole 槽位。
    /// </summary>
    public enum UnitKind
    {
        /// <summary>常规主舰。零值，兼容旧快照与手工构造。</summary>
        Core = 0,
        Escort = 1,
        PatrolCraft = 2,
        Wingman = 3,
        /// <summary>任务运输舰 / 受保护单位。不属于玩家永久舰队，但可被敌方锁定与击沉。</summary>
        Transport = 4
    }

    /// <summary>
    /// 锁定权限。**与 VisibilityState 分开**：可见只说明传感器看到它，不说明玩家能常规锁定。
    /// </summary>
    public enum LockPermission
    {
        /// <summary>可被玩家 / 主炮常规锁定。零值，兼容旧快照。</summary>
        RegularLockable = 0,
        /// <summary>只接受僚机 / 专属武器锁定，玩家常规锁定不可用。</summary>
        WingmanLockableOnly = 1,
        /// <summary>只接受副炮自动锁定。</summary>
        AutoSecondaryOnly = 2,
        /// <summary>不可被锁定，但仍可被范围伤害 / 溅射处理。</summary>
        NotLockable = 3
    }

    /// <summary>
    /// 技能单位部署方式。
    /// Squad：一队舰，领头舰承载主动控制，其余成员运动学跟随；
    /// AreaSpread：一次释放若干独立单位，分别飞向目标区域内均匀分布的巡逻点。
    /// </summary>
    public enum SkillUnitDeployment { Squad = 0, AreaSpread = 1 }

    /// <summary>对抗措施种类。热诱弹作用于未来制导弹的寻的，不进入视野；电磁干扰作用于自身电磁暴露。</summary>
    public enum CountermeasureKind { None = 0, HeatFlare = 1, ElectromagneticJam = 2 }

    /// <summary>传感器模式。Normal 是现有配置基线；Active 提高电磁探测，同时提高自身电磁暴露。</summary>
    public enum SensorMode { Normal = 0, Active = 1 }

    /// <summary>技能单位小队阶段。</summary>
    public enum SkillUnitPhase
    {
        None = 0,
        Launching = 1,
        Transit = 2,
        OnStation = 3,
        Engaging = 4,
        Reforming = 5,
        Expired = 6,
        Destroyed = 7
    }

    /// <summary>
    /// 技能单位单次释放数量。当前按设计固定为每批 3 个，代码与配置都必须引用这一个口径。
    /// </summary>
    public static class SkillUnitRules
    {
        /// <summary>一次释放的巡逻舰数量；巡逻舰按区域散布，每艘独立。</summary>
        public const int PatrolCraftCountPerDeploy = 3;
        /// <summary>一次释放的僚机数量；僚机按小队部署，含 1 个领头机。</summary>
        public const int WingmanCountPerDeploy = 3;
        /// <summary>僚机接战距离 = 武器射程 × 该系数，避免贴脸追击。</summary>
        public const float WingmanEngageRangeFactor = 0.65f;
        /// <summary>无目标归队时，领头机相对释放舰的局部偏移。</summary>
        public const float WingmanHoldOffsetRightKm = -8f;
        public const float WingmanHoldOffsetForwardKm = 4f;
        /// <summary>归队位置 / 速度容差。</summary>
        public const float WingmanHoldTolKm = 4f;
        public const float WingmanHoldSpeedKps = 0.5f;

        public static int ExpectedMembers(UnitKind kind)
        {
            switch (kind)
            {
                case UnitKind.PatrolCraft: return PatrolCraftCountPerDeploy;
                case UnitKind.Wingman: return WingmanCountPerDeploy;
                default: return 0;
            }
        }
    }

    /// <summary>能量三档预设。原作靠一句口令切换，不做实时滑条。</summary>
    public enum PowerPreset { Navigation, Balanced, Engagement, Defense, Custom }

    /// <summary>
    /// 飞行辅助模式：玩家要求舰船自己完成的一段自主飞行。
    ///
    /// **与 <see cref="HelmCommand.FlightAssist"/> 不是一回事**：那个是飞控阻尼开关
    /// （关掉后退化为纯牛顿，角速度不再被反喷衰减）；这里是「自动对齐 / 自动制动」这类
    /// 有明确阶段与结束条件的自主行为，状态独立保存（见 CombatShip 的 Assist* 字段）。
    ///
    /// 零值是 Off：默认值与「显式取消」都落在它上面，手工构造的旧快照因此天然安全。
    /// </summary>
    public enum AssistMode
    {
        /// <summary>不启用任何辅助。零值。</summary>
        Off = 0,
        /// <summary>舰首自动对齐当前速度方向。</summary>
        AlignVelocity = 1,
        /// <summary>先自动转向速度反方向，再用主推进反向减速。</summary>
        Brake = 2,
    }

    /// <summary>
    /// 辅助阶段。与 <see cref="AssistMode"/> 成对出现：模式决定合法的阶段集合，
    /// 两者不会互相矛盾（判定见 <see cref="BattleRules.IsLegalAssistStage"/>）。
    /// </summary>
    public enum AssistStage
    {
        /// <summary>未运行。只有 AssistMode.Off 才有这个阶段。</summary>
        Idle = 0,
        /// <summary>对齐中：正在把舰首转向速度方向。</summary>
        Aligning = 1,
        /// <summary>制动转向中：正在把舰首转向速度反方向。</summary>
        BrakeTurning = 2,
        /// <summary>减速中：已经摆正，正在用主推进反向制动。</summary>
        Braking = 3,
    }

    /// <summary>
    /// 辅助结束原因。**只在辅助停下来之后才有意义**；再次启动新模式会清掉旧原因，
    /// 所以它永远描述「最近这一次辅助为什么结束」。
    /// </summary>
    public enum AssistEndReason
    {
        /// <summary>尚未结束：辅助仍在运行，或从未启动过。零值。</summary>
        None = 0,
        /// <summary>玩家手动取消（请求 AssistMode.Off）。</summary>
        Cancelled = 1,
        /// <summary>辅助自己判定目标达成。</summary>
        Completed = 2,
        /// <summary>舰船被击沉，辅助随舰结束。</summary>
        ShipLost = 3,
        /// <summary>战斗结束，辅助随战斗结束。</summary>
        BattleEnded = 4,
        /// <summary>
        /// 速度过低、没有可处理的速度方向（仅 AlignVelocity 用）。
        ///
        /// 为什么不沿用 Completed：HUD 读快照给出反馈时，「对齐好了」与「速度太低没法对齐」
        /// 是两句完全不同的话，玩家看到后者才知道该先加速。事件流里早有 AssistTooSlow，
        /// 但表现层只读快照、不接事件，所以在快照层面也把它分出来。
        /// </summary>
        TooSlow = 5,
    }

    /// <summary>
    /// 分队导航阶段。与 <see cref="NavEndReason"/> 成对出现，口径与 AssistStage/AssistEndReason 相同：
    /// 阶段描述「正在做什么」，结束原因描述「最近一次为什么结束」。
    /// 主舰跑完整的转向/航行/制动链；副舰是编队保持（目标点 = 主舰位置 + 冻结偏移），
    /// 阶段子集相同（含陨石避让的 Blocked）。
    /// </summary>
    public enum NavStage
    {
        /// <summary>没有导航任务。零值，默认安全。</summary>
        None = 0,
        /// <summary>转向中：舰首还没摆到目标方向，主推进为 0。</summary>
        Turning = 1,
        /// <summary>航行中：朝目标方向推进（副舰：朝编队保持点移动）。</summary>
        Cruising = 2,
        /// <summary>制动中：闭合速度超出期望曲线，负档反推减速。</summary>
        Braking = 3,
        /// <summary>已到达并保持（副舰：编队位置保持中）。任务完成后的驻留状态。</summary>
        Arrived = 4,
        /// <summary>
        /// 被陨石挡住：预测检测到无法用单个绕行航点解决（密集障碍 / 目标贴石），
        /// 减速等待并向上反馈。是普通阶段的**覆盖态**——任务仍在，障碍解除后自动恢复。
        /// </summary>
        Blocked = 5,
    }

    /// <summary>
    /// 分队导航结束原因。与 AssistEndReason 同口径：零值 = 尚未结束或从未启动。
    /// </summary>
    public enum NavEndReason
    {
        /// <summary>导航仍在运行，或从未启动。零值。</summary>
        None = 0,
        /// <summary>到达目标点（位置与速度都在容差内）。</summary>
        Arrived = 1,
        /// <summary>玩家通过地图/命令主动取消。</summary>
        Cancelled = 2,
        /// <summary>手动接管（按住姿态键/Shift/空格换档）自动取消。</summary>
        ManualOverride = 3,
        /// <summary>任务被拒绝或被清理：目标出任务区域等（预留）。</summary>
        OutOfRegion = 4,
        /// <summary>主舰被击沉，分队导航随舰结束。</summary>
        ShipLost = 5,
        /// <summary>战斗结束。</summary>
        BattleEnded = 6,
    }

    /// <summary>
    /// 一场战斗的模式。Unspecified 只用于兼容旧调用点（由 Objective.Kind 推导），
    /// 新接口必须显式给出其中一个模式，不要依赖零值。
    /// 当前只接入契约/校验/传递，具体胜负玩法由后续战斗层实现。
    /// </summary>
    public enum BattleMode
    {
        /// <summary>旧调用点省略模式：由 <see cref="BattleObjective.Kind"/> 推导。</summary>
        Unspecified = 0,
        /// <summary>歼灭全部敌舰。</summary>
        DestroyAll = 1,
        /// <summary>护送指定友舰沿航线从起点抵达终点；目标被击沉判负。</summary>
        Escort = 2,
        /// <summary>在时限内坚守存活。</summary>
        Survive = 3,
        /// <summary>在时限内截击/击毁指定敌舰。</summary>
        Intercept = 4,
        /// <summary>指定友舰（通常是旗舰）沿航线抵达终点。</summary>
        Breakthrough = 5,
    }

    /// <summary>难度档位。Normal 是零值，旧调用点不填也落在默认档。</summary>
    public enum BattleDifficulty
    {
        Normal = 0,
        Easy = 1,
        Hard = 2,
        Elite = 3,
    }

    /// <summary>
    /// 难度参数。这里只携带倍率数据，具体如何作用到敌舰/奖励由后续玩法实现决定；
    /// 不改动已有配置数值。所有倍率必须有限且为正。
    /// </summary>
    public sealed class BattleDifficultyProfile
    {
        public BattleDifficulty Kind = BattleDifficulty.Normal;
        public float EnemyHullMultiplier = 1f;
        public float EnemyDamageMultiplier = 1f;
        public float EnemyShieldMultiplier = 1f;
        public float RewardMultiplier = 1f;

        public static BattleDifficultyProfile For(BattleDifficulty kind)
        {
            switch (kind)
            {
                case BattleDifficulty.Easy:
                    return new BattleDifficultyProfile
                    {
                        Kind = kind, EnemyHullMultiplier = 0.85f,
                        EnemyDamageMultiplier = 0.85f, EnemyShieldMultiplier = 0.9f,
                        RewardMultiplier = 0.9f
                    };
                case BattleDifficulty.Hard:
                    return new BattleDifficultyProfile
                    {
                        Kind = kind, EnemyHullMultiplier = 1.15f,
                        EnemyDamageMultiplier = 1.15f, EnemyShieldMultiplier = 1.1f,
                        RewardMultiplier = 1.2f
                    };
                case BattleDifficulty.Elite:
                    return new BattleDifficultyProfile
                    {
                        Kind = kind, EnemyHullMultiplier = 1.35f,
                        EnemyDamageMultiplier = 1.3f, EnemyShieldMultiplier = 1.25f,
                        RewardMultiplier = 1.5f
                    };
                default:
                    return new BattleDifficultyProfile { Kind = BattleDifficulty.Normal };
            }
        }

        public static BattleDifficultyProfile Default => For(BattleDifficulty.Normal);
    }

    /// <summary>
    /// 航线：世界坐标 km 的航点序列，至少两个点（起点→终点，可含中途点）。
    /// 终点到达半径由 <see cref="ArrivalRadiusKm"/> 给出；边界校验在 BattleRules。
    /// </summary>
    public sealed class BattleRoute
    {
        public string RouteId;
        public Vec3[] Waypoints = new Vec3[0];
        public float ArrivalRadiusKm = 15f;
    }

    /// <summary>
    /// 单艘舰的装备/升级描述：槽位（或升级维度）、装备类型与等级。
    /// 战斗层只接收并携带这份数据，具体数值换算由后续玩法读取配置完成。
    /// </summary>
    public sealed class EquipmentSpec
    {
        /// <summary>槽位/升级维度，例如 hull、mainGun、shield、engine、sensor。</summary>
        public string SlotId;
        /// <summary>装备类型；为空时按 SlotId 处理。</summary>
        public string TypeId;
        public int Level;
        /// <summary>每级效果比例（来自升级配置）；0 表示该条目只携带等级、不改变战斗数值。</summary>
        public float PercentPerLevel;
    }

    public sealed class BattleObjective
    {
        /// <summary>
        /// 旧字段：DestroyAll / Survive / ProtectTarget / Escort / Intercept / Breakthrough。
        /// 新接口应与 <see cref="Mode"/> 保持一致；只在旧调用点允许省略 Mode。
        /// </summary>
        public string Kind;
        public BattleMode Mode = BattleMode.Unspecified;
        /// <summary>Escort / Breakthrough：受保护/突破的友舰 ID；Intercept：要击毁的敌舰 ID。</summary>
        public EntityId TargetId;
        public float TimeLimitSeconds;
        /// <summary>Escort / Breakthrough 的航线；Intercept 可选提供。</summary>
        public BattleRoute Route;
    }

    /// <summary>战斗契约的模式/航线/难度公共解析与校验辅助。</summary>
    public static class BattleContractRules
    {
        public static bool IsValidMode(BattleMode mode)
        {
            return mode == BattleMode.DestroyAll || mode == BattleMode.Escort ||
                   mode == BattleMode.Survive || mode == BattleMode.Intercept ||
                   mode == BattleMode.Breakthrough;
        }

        public static bool IsValidDifficulty(BattleDifficulty difficulty)
        {
            return difficulty == BattleDifficulty.Normal || difficulty == BattleDifficulty.Easy ||
                   difficulty == BattleDifficulty.Hard || difficulty == BattleDifficulty.Elite;
        }

        public static bool TryParseLegacyMode(string kind, out BattleMode mode)
        {
            mode = BattleMode.Unspecified;
            if (string.IsNullOrEmpty(kind)) return false;
            if (string.Equals(kind, "DestroyAll", StringComparison.OrdinalIgnoreCase))
                mode = BattleMode.DestroyAll;
            else if (string.Equals(kind, "Survive", StringComparison.OrdinalIgnoreCase))
                mode = BattleMode.Survive;
            else if (string.Equals(kind, "ProtectTarget", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(kind, "Escort", StringComparison.OrdinalIgnoreCase))
                mode = BattleMode.Escort;
            else if (string.Equals(kind, "Intercept", StringComparison.OrdinalIgnoreCase))
                mode = BattleMode.Intercept;
            else if (string.Equals(kind, "Breakthrough", StringComparison.OrdinalIgnoreCase))
                mode = BattleMode.Breakthrough;
            return mode != BattleMode.Unspecified;
        }

        /// <summary>把明确的 Mode 转成与旧 Objective.Kind 一致的字符串。</summary>
        public static string ModeToKind(BattleMode mode)
        {
            switch (mode)
            {
                case BattleMode.Escort: return "Escort";
                case BattleMode.Survive: return "Survive";
                case BattleMode.Intercept: return "Intercept";
                case BattleMode.Breakthrough: return "Breakthrough";
                default: return "DestroyAll";
            }
        }

        public static BattleMode ResolveMode(BattleObjective objective)
        {
            if (objective == null) return BattleMode.DestroyAll;
            if (objective.Mode != BattleMode.Unspecified) return objective.Mode;
            BattleMode mode;
            if (TryParseLegacyMode(objective.Kind, out mode)) return mode;
            return BattleMode.DestroyAll;
        }

        public static BattleMode ResolveMode(BattleStartSpec spec)
        {
            if (spec == null) return BattleMode.DestroyAll;
            return ResolveMode(spec.Objective);
        }
    }

    /// <summary>玩家/AI 输入统一走命令。分队和敌舰行为也必须生成命令，不能绕过装填与射程限制。</summary>
    public abstract class CombatCommand
    {
        public EntityId ShipId;
    }

    /// <summary>
    /// 操舵命令。Thrust 是主推力的归一化输入（由输入层的档位决定，-0.5 为反推），
    /// Yaw/Pitch/Roll 是角加速度输入（-1..1），不是转速本身。
    /// FlightAssist 是 sticky 开关：仿真记住最近一次值，关掉后退化为纯牛顿。
    /// </summary>
    public sealed class HelmCommand : CombatCommand
    {
        public float Thrust;
        public float Yaw;
        public float Pitch;
        public float Roll;
        public bool FlightAssist = true;
    }

    /// <summary>瞄准点（世界坐标，km）。炮有射界锥，出锥由仿真钳到锥边。</summary>
    public sealed class AimCommand : CombatCommand
    {
        public float WorldX;
        public float WorldY;
        public float WorldZ;
    }

    /// <summary>
    /// 锁定目标。锁定后由仿真每 tick 用相对速度解提前量、写回快照的 AimPoint，
    /// 玩家不必自己算提前量；目标死亡或超出锁定距离会自动解除。
    /// TargetId 留空表示主动解除锁定。
    /// </summary>
    public sealed class LockTargetCommand : CombatCommand
    {
        public EntityId TargetId;
    }

    public sealed class FireCommand : CombatCommand
    {
        /// <summary>
        /// 只让指定炮种响应本次开火；null 表示全部炮座（AI 与旧的齐射调用方保持原行为）。
        /// 玩家侧武器槽切换当前炮种时传对应值。
        /// </summary>
        public WeaponKind? OnlyKind;
    }

    /// <summary>
    /// 接管 / 释放技能单位控制权。只允许接管僚机小队领头机；
    /// 接管期间玩家发来的 Helm / Aim / Fire / Lock 命令都寻址这架僚机。
    /// </summary>
    public sealed class ControlSkillUnitCommand : CombatCommand
    {
        public bool TakeControl;
    }

    /// <summary>
    /// 部署技能单位小队。**寻址单位是主舰，部署结果是一队舰**：领头舰自主导航或自主攻击，
    /// 其余成员运动学跟随领头舰。玩家不能直接给成员下操舵 / 开火命令。
    /// </summary>
    public sealed class DeploySkillUnitCommand : CombatCommand
    {
        /// <summary>技能单位定义 ID，对应 content/skill_units/*.json。</summary>
        public string DefinitionId;
        public float TargetX;
        public float TargetY;
        public float TargetZ;
    }

    public sealed class SquadCommand : CombatCommand
    {
        public SquadRole Squad;
        public SquadOrder Order;
        public EntityId TargetId;
    }

    /// <summary>能量分配。三路比例需非负且和为 1，由 Combat 校验。</summary>
    public sealed class PowerAllocationCommand : CombatCommand
    {
        public float Propulsion;
        public float Shield;
        public float Weapons;
        public PowerPreset Preset;
    }

    /// <summary>
    /// 切换飞行辅助模式。<see cref="AssistMode.Off"/> 表示显式取消当前辅助。
    ///
    /// 与其它命令一样是入队语义：Submit 只做校验并入队，真正的状态切换发生在下一个固定步
    /// （CombatRuntime.ApplyPendingCommands）。同一批里有多条辅助命令时按提交顺序依次生效，
    /// 后一条覆盖前一条。
    /// </summary>
    public sealed class AssistCommand : CombatCommand
    {
        public AssistMode Mode;
    }

    /// <summary>
    /// 释放对抗措施。热诱弹生成独立诱饵实体；电磁干扰修改本舰运行时电磁暴露倍率。
    /// 定义 ID 对应 content/countermeasures/*.json。
    /// </summary>
    public sealed class ActivateCountermeasureCommand : CombatCommand
    {
        public string DefinitionId;
    }

    /// <summary>切换传感器模式。Active 提升电磁探测并同步提高本舰电磁暴露。</summary>
    public sealed class SetSensorModeCommand : CombatCommand
    {
        public SensorMode Mode;
    }

    /// <summary>
    /// 分队导航命令：把一支分队送到目标点。**寻址单位是分队，执行者是该分队的主舰**——
    /// 主舰跑完整的到达链（转向/航行/制动），副舰由编队保持跟随（见 NavigationSystem）。
    ///
    /// 目标是世界坐标（km）。入队语义与其它命令一致：Submit 校验入队，下一个固定步统一应用。
    /// 提交前校验：坐标有限、目标在任务区域内、分队存在且有存活主舰。
    /// 同一分队已有任务时新命令直接覆盖旧目标（Q4 默认值）。
    /// </summary>
    public sealed class SquadNavigationCommand : CombatCommand
    {
        /// <summary>目标分队（0..MaxSquads-1）。不使用基类的 ShipId 寻址。</summary>
        public int SquadIndex;
        public float TargetX;
        public float TargetY;
        public float TargetZ;
    }

    /// <summary>
    /// 取消一支分队的导航任务。副舰的编队保持不受影响（那是常态行为）。
    /// ManualOverride 区分「地图取消」与「手动接管自动取消」——两者在 HUD 是两种反馈。
    /// </summary>
    public sealed class SquadCancelNavigationCommand : CombatCommand
    {
        public int SquadIndex;
        public bool ManualOverride;
    }

    /// <summary>
    /// 护航舰换位：把编队保持的槽位（主舰局部坐标）改到新位置。
    /// 由应用层在护航舰击沉后按 Fleet 的换位计划提交，表现层用同样的 To 值做过渡动画。
    /// </summary>
    public sealed class EscortSlotCommand : CombatCommand
    {
        public float OffsetX;
        public float OffsetY;
        public float OffsetZ;
        public float TransitionSeconds;
    }

    /// <summary>单舰对抗措施快照。表现层只显示状态，不自行判断成功与否。</summary>
    public sealed class CountermeasureSnapshot
    {
        public EntityId ShipId;
        public string DefinitionId;
        public CountermeasureKind Kind;
        public bool Active;
        /// <summary>剩余寿命 0..1；不在激活期为 0。</summary>
        public float Remaining01;
        /// <summary>冷却完成度 0..1，1 表示可再次释放。</summary>
        public float Cooldown01;
    }

    /// <summary>热诱弹诱饵快照。当前只用于表现层显示与调试，不进入视野 / 接触记录。</summary>
    public sealed class HeatFlareSnapshot
    {
        public EntityId Id;
        public EntityId OwnerId;
        public float X;
        public float Y;
        public float Z;
        public float Strength;
        public float Lifetime01;
    }

    /// <summary>技能单位小队快照。表现层用它画队形、CD 与寿命，不改规则。</summary>
    public sealed class SkillUnitSnapshot
    {
        public EntityId GroupId;
        public EntityId OwnerShipId;
        public UnitKind Kind;
        public string DefinitionId;
        public SkillUnitDeployment DeploymentMode;
        public SkillUnitPhase Phase;
        public int MemberCount;
        public EntityId LeaderId;
        public float Cooldown01;
        public float Lifetime01;
        public EntityId TargetId;
    }

    /// <summary>护航任务航线与运输舰状态快照。非护航/突破任务时为 null。</summary>
    public sealed class ConvoySnapshot
    {
        public EntityId TargetId;
        public BattleRoute Route;
        public Vec3 StartKm;
        public Vec3 DestinationKm;
        /// <summary>沿固定航线已完成的比例 0..1。</summary>
        public float Progress01;
        /// <summary>下一个要抵达的航点下标；到达终点后等于航点数。</summary>
        public int NextWaypointIndex;
        public float DistanceToDestinationKm;
        public bool Arrived;
        public bool TargetAlive;
    }

    /// <summary>只读战场快照。表现层消费它，不能把插值结果写回仿真。</summary>
    public sealed class BattleSnapshot
    {
        public SimClock Clock;
        public Vec3 BattlefieldCenterKm;
        public float BattlefieldRadiusKm = BattleRules.MaxNavTargetRadiusKm;
        public ShipSnapshot[] Ships;
        /// <summary>Player-visible opposing contacts only. An unknown unit has no entry.</summary>
        public PlayerContactSnapshot[] PlayerContacts;
        public ShipSkillSnapshot[] ShipSkills;
        public EntityId ControlledWingmanId;
        public EntityId AvailableWingmanLeaderId;
        public ProjectileSnapshot[] Projectiles;
        public ObstacleSnapshot[] Obstacles;
        /// <summary>当前存在的技能单位小队。常规舰队不在这里。</summary>
        public SkillUnitSnapshot[] SkillUnits;
        public CountermeasureSnapshot[] Countermeasures;
        /// <summary>热诱弹诱饵。它们不是舰船，不进入视野 / 接触记录。</summary>
        public HeatFlareSnapshot[] HeatFlares;
        public BattlePhase Phase;
        /// <summary>护航任务状态（航线、起点/终点、进度）。非护航/突破任务为 null。</summary>
        public ConvoySnapshot Convoy;
    }

    public readonly struct PlayerContactSnapshot
    {
        public readonly EntityId ShipId;
        public readonly VisibilityState Visibility;
        public readonly Vec3 PositionKm;
        public readonly ContentId KnownDefinitionId;
        public readonly DetectionChannel DetectedBy;
        public readonly bool FireControlAvailable;
        public readonly bool RegularLockAllowed;
        public readonly float? HullIntegrity01;
        public readonly float? LostAtSeconds;

        public PlayerContactSnapshot(EntityId shipId, VisibilityState visibility, Vec3 positionKm,
            ContentId knownDefinitionId, DetectionChannel detectedBy, bool fireControlAvailable,
            bool regularLockAllowed, float? hullIntegrity01, float? lostAtSeconds = null)
        {
            ShipId = shipId;
            Visibility = visibility;
            PositionKm = positionKm;
            KnownDefinitionId = knownDefinitionId;
            DetectedBy = detectedBy;
            FireControlAvailable = fireControlAvailable;
            RegularLockAllowed = regularLockAllowed;
            HullIntegrity01 = hullIntegrity01;
            LostAtSeconds = lostAtSeconds;
        }
    }

    public readonly struct ShipSkillSnapshot
    {
        public readonly EntityId OwnerShipId;
        public readonly string DefinitionId;
        public readonly string DisabledReason;
        public readonly float CooldownSeconds;
        public readonly float CooldownRemainingSeconds;
        public readonly float ActiveRemainingSeconds;
        /// <summary>是否僚机类技能（技能单位部署）。false=对抗措施等其它技能。默认 false 兼容旧快照。</summary>
        public readonly bool IsWingmanSkill;

        public ShipSkillSnapshot(EntityId ownerShipId, string definitionId, string disabledReason,
            float cooldownSeconds, float cooldownRemainingSeconds, float activeRemainingSeconds,
            bool isWingmanSkill = false)
        {
            OwnerShipId = ownerShipId;
            DefinitionId = definitionId;
            DisabledReason = disabledReason;
            CooldownSeconds = cooldownSeconds;
            CooldownRemainingSeconds = cooldownRemainingSeconds;
            ActiveRemainingSeconds = activeRemainingSeconds;
            IsWingmanSkill = isWingmanSkill;
        }
    }

    /// <summary>单舰快照。位置/姿态/速度都是三维，HUD 靠 Vx/Vy/Vz 画速度矢量与提前量。</summary>
    public sealed class ShipSnapshot
    {
        public EntityId ShipId;
        public ContentId DefinitionId;
        public bool IsAlly;
        public SquadRole Role;
        /// <summary>实体类型。技能单位用它和常规舰队区分，默认 Core 兼容旧快照。</summary>
        public UnitKind UnitKind = UnitKind.Core;
        /// <summary>锁定权限。默认常规可锁定，兼容旧快照。</summary>
        public LockPermission LockPermission = LockPermission.RegularLockable;
        /// <summary>技能单位小队 ID；常规舰船为空。</summary>
        public EntityId SkillGroupId;
        /// <summary>技能单位队内序号，0 为领头舰。</summary>
        public int SkillUnitIndex;
        /// <summary>是否是小队领头舰。</summary>
        public bool SkillIsLeader;
        /// <summary>玩家是否正在直接操控该技能单位。</summary>
        public bool PlayerControlled;
        /// <summary>是否由编队槽位直接驱动位置 / 姿态（技能单位跟随成员为 true）。</summary>
        public bool FormationKinematic;
        /// <summary>传感器模式。Active 会增强电磁探测并提高自身电磁暴露。</summary>
        public SensorMode SensorMode = SensorMode.Normal;
        /// <summary>所属分队（0..MaxSquads-1）。表现层用它做分队选择与高亮。</summary>
        public int SquadIndex;
        public float X;
        public float Y;
        public float Z;
        /// <summary>偏航角（度，绕 +Y），右转为正。</summary>
        public float Yaw;
        /// <summary>俯仰角（度），抬头为正。</summary>
        public float Pitch;
        /// <summary>滚转角（度），右滚为正。</summary>
        public float Roll;
        public float Vx;
        public float Vy;
        public float Vz;
        /// <summary>本体轴角速度（度/秒）：x=俯仰 y=偏航 z=滚转。HUD 的转速表与输入层阻尼都要用。</summary>
        public float PitchRate;
        public float YawRate;
        public float RollRate;
        /// <summary>速度标量，HUD 显示用。</summary>
        public float Speed;
        public float Health01;
        /// <summary>当前舰体耐久点数（HUD 左下显示「当前 / 初始」）。旧快照为 0 时表现层退回 Health01 百分比。</summary>
        public float Hull;
        /// <summary>舰体耐久上限（满血初始值）。</summary>
        public float MaxHull;
        /// <summary>本舰最大航速（km/s），左下速度刻度按它自适应。</summary>
        public float MaxSpeedKps;
        /// <summary>能源三路分配份额（0..1，三者之和为 1）：护盾 / 攻击 / 推进。旧快照全 0 时表现层按 PowerMode 预设回退。</summary>
        public float PowerShield;
        public float PowerWeapons;
        public float PowerPropulsion;
        public bool IsAlive;
        /// <summary>玩家视角的可见性。默认 Detected，兼容手工构造快照。</summary>
        public VisibilityState Visibility = VisibilityState.Detected;
        /// <summary>当前 tick 是否达到火控阈值，可锁定。</summary>
        public bool CanLock = true;
        /// <summary>是否允许显示血量。LastKnown / Unknown 敌舰为 false。</summary>
        public bool HasHealthInfo = true;
        /// <summary>最后一次点亮该敌舰的通道。</summary>
        public DetectionChannel DetectedBy = DetectionChannel.None;
        /// <summary>当前瞄准点是否来自锁定后的提前量解算；非锁定为 false。</summary>
        public bool AimUsesLead;
        /// <summary>LastKnown 残影位置；Detected 时与真实位置一致。</summary>
        public float LastKnownX, LastKnownY, LastKnownZ;
        public float Reload01;
        /// <summary>炮座总数。HUD 的「X/Y 就位」右边那个 Y。</summary>
        public int TurretCount;
        /// <summary>已装填完的炮座数。</summary>
        public int TurretsLoaded;
        /// <summary>
        /// 具备射击条件的炮座数（装填完 + 目标在射界内）。能源不足时实际出弹会更少，
        /// 这个数是"有几门有资格"，不是"这一轮会打出几发"。
        /// </summary>
        public int TurretsInArc;
        /// <summary>过载缓冲池余量 0..1。护盾的「厚度」是三面 DR，不是这条进度条。</summary>
        public float Buffer01;
        public bool HasShield;
        /// <summary>护盾是否处于破盾失效（DR = 0、缓冲池锁定 0），失效期结束会自动恢复三成。</summary>
        public bool ShieldBroken;
        /// <summary>三面当前有效 DR，已含转向损耗。HUD 据此决定扇面亮度。</summary>
        public float FaceDrFront;
        public float FaceDrSide;
        public float FaceDrRear;
        /// <summary>本舰当前的能量三路分配预设。能源是每舰一份，不是全队共用。</summary>
        public PowerPreset PowerMode;
        /// <summary>剩余能源比例 0..1。HUD 的能源条读它。</summary>
        public float Energy01;
        /// <summary>能源耗尽导致推进被锁（推力档位已被强制归零）。</summary>
        public bool PropulsionLocked;
        /// <summary>
        /// 本 tick 实际生效的主推力档位（−0.5..1）。**不是**玩家按下的档位：
        /// 辅助接管期间它会被压成 0 或写成制动的正值，能源锁定后恒为 0。
        /// HUD 要显示「自动制动中，推力 65%」或者判断「辅助想推但被能源卡住」
        /// （本字段为 0 而 PropulsionLocked 为真）时读它——这两件事都没法从别的字段推出来。
        /// </summary>
        public float ThrustSetpoint;
        /// <summary>当前锁定目标；为空表示未锁定。</summary>
        public EntityId LockedTargetId;
        /// <summary>仿真为本舰解算出的开火瞄准点（含提前量）。HUD 画提前量准星读它。</summary>
        public float AimX;
        public float AimY;
        public float AimZ;
        public bool HasAim;
        /// <summary>
        /// 逐座炮的明细状态。上面 TurretCount/TurretsLoaded/TurretsInArc 是这三个数字的汇总，
        /// 表现层要转视觉炮塔、画逐座装填环、解释「为什么这一门打不出去」时读这里，
        /// 不要去解析 BattleEvent.Detail 的文案。
        /// 与开火判定读的是同一份数据，所以「快照说能打」与「按开火真的出弹」不会打架。
        /// </summary>
        public TurretSnapshot[] Turrets;
        /// <summary>
        /// 本舰当前的飞行辅助模式。Off 表示没有辅助在运行。
        /// **与 HelmCommand.FlightAssist（飞控阻尼开关）无关**，两者不要混用。
        /// </summary>
        public AssistMode AssistMode;
        /// <summary>本舰当前的辅助阶段。与 AssistMode 成对，不会出现「模式 Off 但还在对齐中」。</summary>
        public AssistStage AssistStage;
        /// <summary>辅助结束原因。只在辅助已经停下来之后才有意义。</summary>
        public AssistEndReason AssistEndReason;
        /// <summary>每次辅助结束递增，用于识别相同原因的重复结果。</summary>
        public long AssistResultVersion;
        /// <summary>本舰是否有导航任务在身（主舰=分队导航，副舰=编队保持）。</summary>
        public bool HasNavTarget;
        /// <summary>本舰目标点（世界坐标 km）：主舰是分队目标，副舰是编队保持点。</summary>
        public float NavTargetX;
        public float NavTargetY;
        public float NavTargetZ;
        /// <summary>本舰导航阶段。与 NavEndReason 成对出现。</summary>
        public NavStage NavStage;
        /// <summary>导航结束原因。只在导航停下来之后才有意义。</summary>
        public NavEndReason NavEndReason;
        /// <summary>每次导航结束递增，用于识别相同原因的重复结果。</summary>
        public long NavResultVersion;
        /// <summary>本 tick 被陨石挡住（无法选出安全绕行航点）：减速等待，HUD 应提示。</summary>
        public bool NavBlocked;
        /// <summary>当前热标记强度 0..1（热标记枪写入，只影响热暴露）。</summary>
        public float HeatMarkStrength;
        /// <summary>热标记剩余秒数。0 表示无标记。</summary>
        public float HeatMarkRemainingSeconds;
    }

    /// <summary>
    /// 单座炮的运行时状态。为表现层准备，规则层不读它。
    ///
    /// 方向一律给**舰体坐标**：视觉炮塔是舰体子物体，拿到就能直接设 localRotation，
    /// 舰体姿态转头时炮塔自动跟着转，不需要表现层每帧做世界方向反解。
    /// </summary>
    public sealed class TurretSnapshot
    {
        /// <summary>炮座 ID（来自配置，如 "bow.l"）。表现层按它匹配视觉炮塔。</summary>
        public string TurretId;
        /// <summary>武器种类，供表现层选择炮座外观。</summary>
        public WeaponKind Kind;
        public float Charge01;
        public bool RequiresLock;
        public bool Obstructed;
        public bool HasShotEnergy;
        /// <summary>炮座安装点（舰体坐标 km）：x 右、y 上、z 舰首。</summary>
        public Vec3 MountLocal;
        /// <summary>
        /// 装填进度 0..1，1 = 装填完毕。总时长在该炮座实际开火时确定。
        /// </summary>
        public float Reload01;
        /// <summary>装填完毕（等价于 Reload01 到 1，但免去浮点比较）。</summary>
        public bool Loaded;
        /// <summary>本座是否解出了有效射击解（射程内 + 有目标或瞄准点）。false 时 AimLocalDir 是待机朝向。</summary>
        public bool HasAim;
        /// <summary>本座的瞄准方向（**舰体坐标**单位向量）。装填中也有值，视觉炮塔照它转。</summary>
        public Vec3 AimLocalDir;
        /// <summary>瞄准距离 km。HasAim 为 false 时是 0。</summary>
        public float AimDistanceKm;
        /// <summary>是否落在本座射界内（已含方位角与俯仰限位）。</summary>
        public bool InArc;
        /// <summary>
        /// 具备尝试开火的条件。光束可开始或继续蓄力。实际开火以 Fire 事件为准。
        /// </summary>
        public bool CanFire;
    }

    public sealed class ProjectileSnapshot
    {
        public EntityId ProjectileId;
        public float X;
        public float Y;
        public float Z;
        /// <summary>是否制导弹。表现层据此画不同的弹体/尾迹。</summary>
        public bool Guided;
        /// <summary>是否处于寻的阶段（已直飞够距离或已自锁）。</summary>
        public bool HomingActive;
        /// <summary>是否被热诱弹诱离。表现层可画失的轨迹。</summary>
        public bool Decoyed;
        /// <summary>制导弹当前追踪的目标（空表示无锁定）。</summary>
        public EntityId TargetId;
    }

    /// <summary>有血量的静止掩体。无速度、无物理翻滚；炮弹命中后扣血，血量归零后不再挡弹。</summary>
    public sealed class ObstacleSnapshot
    {
        public EntityId ObstacleId;
        public float X;
        public float Y;
        public float Z;
        public float RadiusKm;
        public float Health01;
        public bool IsAlive;
    }

    /// <summary>
    /// 战斗契约的共享校验。Combat.Domain 与 Application 都调用这里，
    /// 避免并行开发时两个人各写一套边界检查，行为慢慢分叉。
    /// </summary>
    /// <summary>全局规则常量：能被多个系统共用的调参值必须放在这里，不留在计算式里。</summary>
    public static class BattleRules
    {
        /// <summary>缺省恒星光照强度；只作用于光暴露。</summary>
        public const float DefaultStarlight01 = 0.6f;
        /// <summary>
        /// 开局初始接触半径。Seed 只在该范围内注入接触，避免远距目标凭空全知；
        /// 范围外目标仍由第一帧真实探测决定是否出现。
        /// </summary>
        public const float InitialContactRadiusKm = 1200f;
        /// <summary>无恒星光照时仍保留的光暴露比例。</summary>
        public const float OpticalExposureFloor = 0.6f;
        /// <summary>恒星光照从 0 到 1 时额外叠加的光暴露比例。</summary>
        public const float OpticalExposureStarlightGain = 0.4f;
        // 仅调制反射光项，侧视保持原强度，正面和背面分别增减 25%。
        public const float OpticalPhaseContrast = 0.25f;
        /// <summary>护航舰跟随主舰暴露时的倍率；1 表示完全继承主舰暴露。</summary>
        public const float EscortExposureFollowFactor = 1f;

        // ---- 制导炮弹 / 热标记（行为层集中常量）----
        /// <summary>主舰制导弹寻的时，热诱弹的作用半径（km）。</summary>
        public const float GuidedDecoyRadiusKm = 120f;
        /// <summary>热诱弹强度 1 时，单次脱把判定的最大概率（实际概率 = 强度 × 该值）。</summary>
        public const float GuidedDecoyBreakChance = 0.85f;
        /// <summary>制导弹每 tick 的最大转向角速度（度/秒）。</summary>
        public const float GuidedTurnRateDps = 25f;
        /// <summary>热标记枪单次标记的强度 0..1。</summary>
        public const float HeatMarkStrength = 0.5f;
        /// <summary>热标记持续时间（秒）。</summary>
        public const float HeatMarkDurationSeconds = 8f;
        /// <summary>热标记枪射程（km）。</summary>
        public const float HeatMarkRangeKm = 600f;

        /// <summary>遮挡软边缘内圈系数：脱靶距离 ≤ 半径 × 该值时视为完全遮挡。</summary>
        public const float OcclusionInnerRadiusFactor = 0.85f;
        /// <summary>遮挡软边缘外圈系数：脱靶距离 ≥ 半径 × 该值 + 余量时无遮挡。</summary>
        public const float OcclusionOuterRadiusFactor = 1.15f;
        /// <summary>遮挡软边缘额外余量（km），避免贴边时结果抖动。</summary>
        public const float OcclusionMarginKm = 2f;
        /// <summary>实体遮挡对光通道的最大削弱比例。</summary>
        public const float OpticalBlockStrength = 1f;
        /// <summary>实体遮挡对热通道的最大削弱比例。</summary>
        public const float ThermalBlockStrength = 1f;
        /// <summary>实体遮挡对电磁通道的最大削弱比例；电磁允许部分绕射。</summary>
        public const float ElectromagneticBlockStrength = 0.65f;
        /// <summary>电磁通道即使被岩石连续遮挡，也保留的最低传输比例。</summary>
        public const float ElectromagneticTransmissionFloor = 0.35f;
        /// <summary>主动探测对观察者电磁传感器能力的倍率。</summary>
        public const float ActiveSensorGain = 1.5f;
        /// <summary>主动探测对本舰电磁暴露的倍率：开着主动雷达会更容易被电磁发现。</summary>
        public const float ActiveSensorExposureGain = 1.6f;
        /// <summary>热诱弹释放后的缓慢径向漂移速度（km/s）。</summary>
        public const float HeatFlareDriftKps = 0.05f;

        /// <summary>玩家最多指挥四个分队，对应原型的四个槽位。</summary>
        public const int MaxSquads = 4;
        /// <summary>推力档位下限（反推）与上限（全速）。</summary>
        public const float MinThrust = -0.5f;
        public const float MaxThrust = 1f;
        // 旧的全舰统一射界（±15°）已删除：射界现在是**每个炮座**自己的属性
        // （TurretProfile.YawCenterDeg / YawHalfArcDeg），舰首炮与舰尾炮本来就该不一样。
        /// <summary>
        /// 锁定距离 = 炮的射程 × 该系数。留一点余量，让玩家能在进入射程前先锁定、
        /// 观察提前量准星；再远锁定也没有意义（打不到）。
        /// </summary>
        public const float LockRangeFactor = 1.2f;

        public static CommandResult ValidateSpec(BattleStartSpec spec)
        {
            if (spec == null) return CommandResult.Fail("NULL_SPEC", "战斗输入为空");
            if (spec.BattleId.IsEmpty) return CommandResult.Fail("BAD_BATTLE_ID", "缺少战斗 ID");
            if (spec.AsteroidCount < 0 || spec.AsteroidCount > 200)
                return CommandResult.Fail("BAD_ASTEROID_COUNT", "陨石数量必须在 0 到 200 之间");
            if (float.IsNaN(spec.BattlefieldRadiusKm) || float.IsInfinity(spec.BattlefieldRadiusKm) ||
                spec.BattlefieldRadiusKm <= 0f || float.IsNaN(spec.BattlefieldCenterKm.Length) ||
                float.IsInfinity(spec.BattlefieldCenterKm.Length))
                return CommandResult.Fail("BAD_BATTLEFIELD", "战场中心和半径必须有限，半径必须为正");
            if (spec.FixedStep <= 0f) return CommandResult.Fail("BAD_FIXED_STEP", "仿真步长必须为正");
            if (spec.Allies == null || spec.Enemies == null)
                return CommandResult.Fail("MISSING_FLEET", "敌我编成不能为空");

            var seen = new HashSet<EntityId>();
            var squads = new HashSet<int>();
            var allyIds = new HashSet<EntityId>();
            var enemyIds = new HashSet<EntityId>();
            var allyCheck = ValidateFleetEntries(spec.Allies, seen, squads, allyIds);
            if (!allyCheck.Success) return allyCheck;
            var enemyCheck = ValidateFleetEntries(spec.Enemies, seen, squads, enemyIds);
            if (!enemyCheck.Success) return enemyCheck;
            if (spec.MaxAllyShips < 0 || spec.MaxAllyFlagships < 0)
                return CommandResult.Fail("BAD_ALLY_LIMIT", "己方携带上限不能为负");
            int allyCount = 0, allyFlagships = 0;
            for (int i = 0; i < spec.Allies.Length; i++)
            {
                var ally = spec.Allies[i];
                if (ally == null || !ally.IsLaunchable || ally.IsTransport) continue;
                allyCount++;
                if (ally.Role == SquadRole.Flagship) allyFlagships++;
            }
            if (spec.MaxAllyShips > 0 && allyCount > spec.MaxAllyShips)
                return CommandResult.Fail("TOO_MANY_ALLY_SHIPS",
                    "己方出战舰船数超过上限: " + allyCount + " > " + spec.MaxAllyShips);
            if (spec.MaxAllyFlagships > 0 && allyFlagships > spec.MaxAllyFlagships)
                return CommandResult.Fail("TOO_MANY_ALLY_FLAGSHIPS",
                    "己方主舰数超过上限: " + allyFlagships + " > " + spec.MaxAllyFlagships);
            if (squads.Count > MaxSquads)
                return CommandResult.Fail("TOO_MANY_SQUADS", "分队数超过 " + MaxSquads);
            if (spec.Obstacles != null)
            {
                var geometry = ValidatePlacedGeometry(spec, seen);
                if (!geometry.Success) return geometry;
            }
            if (spec.SkillUnits != null)
            {
                var skillIds = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < spec.SkillUnits.Length; i++)
                {
                    var def = spec.SkillUnits[i];
                    if (def == null || !def.IsValid)
                        return CommandResult.Fail("BAD_SKILL_UNIT", "技能单位配置非法：" + (def == null ? "null" : def.Id));
                    if (!skillIds.Add(def.Id))
                        return CommandResult.Fail("BAD_SKILL_UNIT", "技能单位 ID 重复: " + def.Id);
                }
            }
            if (spec.Countermeasures != null)
            {
                var counterIds = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < spec.Countermeasures.Length; i++)
                {
                    var def = spec.Countermeasures[i];
                    if (def == null || !def.IsValid)
                        return CommandResult.Fail("BAD_COUNTERMEASURE",
                            "对抗措施配置非法：" + (def == null ? "null" : def.Id));
                    if (!counterIds.Add(def.Id))
                        return CommandResult.Fail("BAD_COUNTERMEASURE", "对抗措施 ID 重复: " + def.Id);
                }
            }
            var objectiveCheck = ValidateObjective(spec.Objective, allyIds, enemyIds,
                spec.BattlefieldCenterKm, spec.BattlefieldRadiusKm);
            if (!objectiveCheck.Success) return objectiveCheck;
            var reinforcementCheck = ValidateEnemyReinforcement(spec.EnemyReinforcement);
            if (!reinforcementCheck.Success) return reinforcementCheck;
            return ValidateDifficulty(spec.Difficulty);
        }

        private static CommandResult ValidateEnemyReinforcement(EnemyReinforcementRule rule)
        {
            if (rule == null || !rule.Enabled) return CommandResult.Ok();
            if (rule.TargetAliveEnemies < 1)
                return CommandResult.Fail("BAD_REINFORCEMENT", "敌军增援目标存活数必须为正");
            if (!PositiveFinite(rule.MinDelaySeconds) || !PositiveFinite(rule.MaxDelaySeconds) ||
                rule.MaxDelaySeconds < rule.MinDelaySeconds)
                return CommandResult.Fail("BAD_REINFORCEMENT", "敌军增援延迟区间必须为正且上限不小于下限");
            if (!PositiveFinite(rule.MinSpawnDistanceKm) || !PositiveFinite(rule.MaxSpawnDistanceKm) ||
                rule.MaxSpawnDistanceKm < rule.MinSpawnDistanceKm)
                return CommandResult.Fail("BAD_REINFORCEMENT", "敌军增援出生距离区间必须为正且上限不小于下限");
            if (rule.MaxSpawns < 0)
                return CommandResult.Fail("BAD_REINFORCEMENT", "敌军增援总数上限不能为负");
            if (rule.Templates == null || rule.Templates.Length == 0)
                return CommandResult.Fail("BAD_REINFORCEMENT", "敌军增援至少需要一个舰船模板");
            for (int i = 0; i < rule.Templates.Length; i++)
            {
                var template = rule.Templates[i];
                if (template == null || template.Stats == null ||
                    string.IsNullOrEmpty(template.DefinitionId.ToString()))
                    return CommandResult.Fail("BAD_REINFORCEMENT", "敌军增援模板无效: " + i);
                if (template.IsTransport || template.FollowRoute)
                    return CommandResult.Fail("BAD_REINFORCEMENT", "敌军增援模板不能是任务运输舰: " + i);
                var statsCheck = ValidateStats(template.Stats);
                if (!statsCheck.Success) return statsCheck;
            }
            return CommandResult.Ok();
        }

        private static CommandResult ValidateFleetEntries(FleetEntry[] entries, HashSet<EntityId> seen,
            HashSet<int> squads, HashSet<EntityId> launchableIds)
        {
            for (int i = 0; i < entries.Length; i++)
            {
                var e = entries[i];
                if (e == null || !e.IsLaunchable) continue;
                if (e.ShipId.IsEmpty || !seen.Add(e.ShipId))
                    return CommandResult.Fail("BAD_SHIP_ID", "舰船 ID 为空或重复: " + e.ShipId);
                if (e.SquadIndex < 0 || e.SquadIndex >= MaxSquads)
                    return CommandResult.Fail("SQUAD_OUT_OF_RANGE", "分队序号必须在 0..3: " + e.SquadIndex);
                squads.Add(e.SquadIndex);
                if (e.InheritedHull01 <= 0f || e.InheritedHull01 > 1f)
                    return CommandResult.Fail("BAD_HULL", "继承战损必须在 (0,1]: " + e.InheritedHull01);
                var statCheck = ValidateStats(e.Stats);
                if (!statCheck.Success) return statCheck;
                var equipmentCheck = ValidateEquipment(e.Equipment);
                if (!equipmentCheck.Success) return equipmentCheck;
                launchableIds.Add(e.ShipId);
            }
            return CommandResult.Ok();
        }

        /// <summary>装备/升级项校验：槽位非空、等级在合法区间、同槽位同类型不重复。</summary>
        public static CommandResult ValidateEquipment(EquipmentSpec[] equipment)
        {
            if (equipment == null) return CommandResult.Ok();
            var keys = new HashSet<string>();
            for (int i = 0; i < equipment.Length; i++)
            {
                var item = equipment[i];
                if (item == null) return CommandResult.Fail("BAD_EQUIPMENT", "装备条目不能为空");
                if (string.IsNullOrEmpty(item.SlotId))
                    return CommandResult.Fail("BAD_EQUIPMENT", "装备缺少槽位/升级维度 ID");
                if (item.Level < 0 || item.Level > 99)
                    return CommandResult.Fail("BAD_EQUIPMENT_LEVEL", "装备等级必须在 0..99: " + item.Level);
                string type = string.IsNullOrEmpty(item.TypeId) ? item.SlotId : item.TypeId;
                string key = item.SlotId + "|" + type;
                if (!keys.Add(key))
                    return CommandResult.Fail("DUPLICATE_EQUIPMENT", "同一槽位/类型重复: " + key);
            }
            return CommandResult.Ok();
        }

        public static CommandResult ValidateDifficulty(BattleDifficultyProfile difficulty)
        {
            if (difficulty == null) return CommandResult.Ok();
            if (!BattleContractRules.IsValidDifficulty(difficulty.Kind))
                return CommandResult.Fail("BAD_DIFFICULTY", "未知难度类型: " + (int)difficulty.Kind);
            if (!PositiveFinite(difficulty.EnemyHullMultiplier) ||
                !PositiveFinite(difficulty.EnemyDamageMultiplier) ||
                !PositiveFinite(difficulty.EnemyShieldMultiplier) ||
                !PositiveFinite(difficulty.RewardMultiplier))
                return CommandResult.Fail("BAD_DIFFICULTY_MULTIPLIER", "难度倍率必须是有限正数");
            return CommandResult.Ok();
        }

        public static CommandResult ValidateRoute(BattleRoute route, Vec3 center, float radiusKm)
        {
            if (route == null) return CommandResult.Fail("MISSING_ROUTE", "缺少航线");
            if (route.Waypoints == null || route.Waypoints.Length < 2)
                return CommandResult.Fail("BAD_ROUTE", "航线至少需要两个航点");
            if (float.IsNaN(route.ArrivalRadiusKm) || float.IsInfinity(route.ArrivalRadiusKm) ||
                route.ArrivalRadiusKm <= 0f)
                return CommandResult.Fail("BAD_ROUTE_RADIUS", "航线到达半径必须有限且为正");
            for (int i = 0; i < route.Waypoints.Length; i++)
            {
                var p = route.Waypoints[i];
                if (float.IsNaN(p.X) || float.IsInfinity(p.X) ||
                    float.IsNaN(p.Y) || float.IsInfinity(p.Y) ||
                    float.IsNaN(p.Z) || float.IsInfinity(p.Z))
                    return CommandResult.Fail("BAD_ROUTE", "航点坐标必须有限: " + i);
                if (Vec3.Distance(p, center) > radiusKm + 1e-3f)
                    return CommandResult.Fail("ROUTE_OUT_OF_BOUNDS", "航点超出战场范围: " + i);
            }
            return CommandResult.Ok();
        }

        public static CommandResult ValidateObjective(BattleObjective objective,
            HashSet<EntityId> allyIds, HashSet<EntityId> enemyIds, Vec3 center, float radiusKm)
        {
            if (objective == null) return CommandResult.Ok();
            bool hasKind = !string.IsNullOrEmpty(objective.Kind);
            BattleMode kindMode = BattleMode.Unspecified;
            if (hasKind && !BattleContractRules.TryParseLegacyMode(objective.Kind, out kindMode))
                return CommandResult.Fail("UNKNOWN_OBJECTIVE_KIND", "未知目标类型: " + objective.Kind);

            BattleMode mode = objective.Mode;
            if (mode == BattleMode.Unspecified)
                mode = hasKind ? kindMode : BattleMode.DestroyAll;
            else
            {
                if (!BattleContractRules.IsValidMode(mode))
                    return CommandResult.Fail("BAD_BATTLE_MODE", "未知战斗模式: " + (int)mode);
                if (hasKind && kindMode != mode)
                    return CommandResult.Fail("OBJECTIVE_MODE_MISMATCH",
                        "目标 Kind 与 Mode 不一致: " + objective.Kind + " / " + mode);
            }

            if (float.IsNaN(objective.TimeLimitSeconds) || float.IsInfinity(objective.TimeLimitSeconds) ||
                objective.TimeLimitSeconds < 0f)
                return CommandResult.Fail("BAD_TIME_LIMIT", "目标时限必须是有限非负数");
            if (objective.Route != null)
            {
                var routeCheck = ValidateRoute(objective.Route, center, radiusKm);
                if (!routeCheck.Success) return routeCheck;
            }

            switch (mode)
            {
                case BattleMode.Escort:
                case BattleMode.Breakthrough:
                    if (objective.TargetId.IsEmpty)
                        return CommandResult.Fail("MISSING_OBJECTIVE_TARGET", mode + " 需要指定友方目标舰");
                    if (allyIds == null || !allyIds.Contains(objective.TargetId))
                        return CommandResult.Fail("OBJECTIVE_TARGET_NOT_ALLY",
                            "目标舰不在可出战友军编成中: " + objective.TargetId);
                    bool legacyProtect = objective.Mode == BattleMode.Unspecified && hasKind &&
                        string.Equals(objective.Kind, "ProtectTarget", StringComparison.OrdinalIgnoreCase);
                    if (objective.Route == null && !legacyProtect)
                        return CommandResult.Fail("MISSING_ROUTE", mode + " 需要提供航线");
                    break;
                case BattleMode.Intercept:
                    if (objective.TargetId.IsEmpty)
                        return CommandResult.Fail("MISSING_OBJECTIVE_TARGET", "Intercept 需要指定敌方目标舰");
                    if (enemyIds == null || !enemyIds.Contains(objective.TargetId))
                        return CommandResult.Fail("OBJECTIVE_TARGET_NOT_ENEMY",
                            "目标舰不在敌方编成中: " + objective.TargetId);
                    break;
                case BattleMode.Survive:
                    if (objective.TimeLimitSeconds <= 0f && objective.Mode != BattleMode.Unspecified)
                        return CommandResult.Fail("MISSING_TIME_LIMIT", "Survive 需要正数时限");
                    break;
            }
            return CommandResult.Ok();
        }

        private static bool PositiveFinite(float value)
            => !float.IsNaN(value) && !float.IsInfinity(value) && value > 0f;

        private static CommandResult ValidatePlacedGeometry(BattleStartSpec spec, HashSet<EntityId> ids)
        {
            if (spec.Allies.Length == 0 || spec.Enemies.Length == 0)
                return CommandResult.Fail("MISSING_FLEET", "战场需要敌我双方编成");
            if (spec.Obstacles.Length > 200)
                return CommandResult.Fail("BAD_ASTEROID_COUNT", "陨石数量不能超过 200");
            if (spec.Waypoints != null)
            {
                var waypointIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (var point in spec.Waypoints)
                {
                    var p = point.PositionKm;
                    if (string.IsNullOrEmpty(point.Id) || !waypointIds.Add(point.Id) ||
                        !ValidateNavTarget(p.X, p.Y, p.Z, spec.BattlefieldCenterKm, spec.BattlefieldRadiusKm).Success)
                        return CommandResult.Fail("BAD_WAYPOINT", "航点 ID 重复或位置越界: " + point.Id);
                }
            }
            foreach (var rock in spec.Obstacles)
            {
                float extent = Vec3.Distance(rock.PositionKm, spec.BattlefieldCenterKm) + rock.RadiusKm;
                if (rock.Id.IsEmpty || !ids.Add(rock.Id) || !(rock.RadiusKm > 0f) || !(extent <= spec.BattlefieldRadiusKm))
                    return CommandResult.Fail("BAD_OBSTACLE", "陨石 ID 重复或尺寸、位置越界: " + rock.Id);
            }
            var placedShips = new List<FleetEntry>();
            foreach (var ship in Enumerate(spec.Allies, spec.Enemies))
            {
                if (!ship.IsLaunchable) continue;
                var pos = new Vec3(ship.Spawn.X, ship.Spawn.Y, ship.Spawn.Z);
                float radius = Math.Max(ship.Stats.HullRadiusKm, ship.Stats.ShieldRadiusKm);
                if (!(Vec3.Distance(pos, spec.BattlefieldCenterKm) + radius <= spec.BattlefieldRadiusKm))
                    return CommandResult.Fail("SPAWN_OUT_OF_BOUNDS", "出生位置越界: " + ship.ShipId);
                foreach (var rock in spec.Obstacles)
                    if (Vec3.Distance(pos, rock.PositionKm) < radius + rock.RadiusKm)
                        return CommandResult.Fail("SPAWN_OVERLAP", "出生位置与陨石相交: " + ship.ShipId + " / " + rock.Id);
                foreach (var other in placedShips)
                    if (Vec3.Distance(pos, new Vec3(other.Spawn.X, other.Spawn.Y, other.Spawn.Z)) <
                        radius + Math.Max(other.Stats.HullRadiusKm, other.Stats.ShieldRadiusKm))
                        return CommandResult.Fail("SPAWN_OVERLAP", "舰船出生位置相交: " + ship.ShipId + " / " + other.ShipId);
                placedShips.Add(ship);
            }
            return CommandResult.Ok();
        }

        /// <summary>机动与尺寸参数必须是正数，否则仿真里会出现除零或负加速度。</summary>
        public static CommandResult ValidateStats(ResolvedShipStats stats)
        {
            if (stats == null) return CommandResult.Fail("MISSING_STATS", "缺少已解析的战斗属性");
            if (stats.MaxHull <= 0f) return CommandResult.Fail("BAD_STATS", "最大血量必须为正");
            if (float.IsNaN(stats.ShieldRadiusKm) || float.IsInfinity(stats.ShieldRadiusKm) ||
                stats.ShieldRadiusKm < stats.HullRadiusKm)
                return CommandResult.Fail("BAD_STATS", "护盾半径必须有限且不小于舰体半径");
            if (stats.HullRadiusKm <= 0f) return CommandResult.Fail("BAD_STATS", "碰撞半径必须为正");
            var m = stats.Maneuver;
            if (m.MaxThrustKmS2 <= 0f) return CommandResult.Fail("BAD_STATS", "最大推力必须为正");
            for (int i = 0; i < 3; i++)
            {
                var axis = (ManeuverAxis)i;
                if (m.Rate(axis) <= 0f) return CommandResult.Fail("BAD_STATS", "转速上限必须为正: " + axis);
                if (m.Accel(axis) <= 0f) return CommandResult.Fail("BAD_STATS", "角加速度必须为正: " + axis);
            }
            if (stats.Power.Capacity <= 0f) return CommandResult.Fail("BAD_STATS", "能源容量必须为正");

            if (stats.Turrets != null)
            {
                for (int i = 0; i < stats.Turrets.Length; i++)
                {
                    var t = stats.Turrets[i];
                    if (t.Kind != WeaponKind.Cannon && t.Kind != WeaponKind.Secondary &&
                        t.Kind != WeaponKind.Beam && t.Kind != WeaponKind.Missile && t.Kind != WeaponKind.HeatMarker)
                        return CommandResult.Fail("UNSUPPORTED_WEAPON", "炮座 " + t.Id + " 的投送方式尚未实现");
                    if (t.Channel != (t.Kind == WeaponKind.Beam ? DamageChannel.Beam : DamageChannel.Kinetic))
                        return CommandResult.Fail("UNSUPPORTED_CHANNEL",
                            "炮座 " + t.Id + " 的伤害通道与武器种类不匹配");
                    if (t.Kind == WeaponKind.Beam && (!(t.ChargeSeconds > 0f) || float.IsInfinity(t.ChargeSeconds)))
                        return CommandResult.Fail("BAD_BEAM_CHARGE", "光束炮座 " + t.Id + " 的蓄力时间必须为有限正数");
                    if (t.Kind != WeaponKind.Beam && t.ChargeSeconds != 0f)
                        return CommandResult.Fail("BAD_BEAM_CHARGE", "该炮座类型不使用蓄力时间: " + t.Id);
                    if (float.IsNaN(t.GuidedFlightKm) || float.IsInfinity(t.GuidedFlightKm) ||
                        float.IsNaN(t.HomingRangeKm) || float.IsInfinity(t.HomingRangeKm) ||
                        float.IsNaN(t.HeatMarkStrength01) || float.IsInfinity(t.HeatMarkStrength01))
                        return CommandResult.Fail("BAD_GUIDED_FIELD", "炮座 " + t.Id + " 的制导/标记数值必须有限");
                    if (t.HeatMarkStrength01 < 0f || t.HeatMarkStrength01 > 1f)
                        return CommandResult.Fail("BAD_HEAT_MARK", "炮座 " + t.Id + " 的热标记强度必须在 0..1");
                }
            }
            return CommandResult.Ok();
        }

        private static IEnumerable<FleetEntry> Enumerate(FleetEntry[] a, FleetEntry[] b)
        {
            foreach (var e in a) yield return e;
            foreach (var e in b) yield return e;
        }

        /// <summary>三路能量必须非负且和为 1。归一化不能掩盖负投入。</summary>
        public static CommandResult ValidatePower(PowerAllocationCommand cmd)
        {
            if (cmd == null) return CommandResult.Fail("NULL_COMMAND", "能量命令为空");
            if (cmd.ShipId.IsEmpty) return CommandResult.Fail("BAD_SHIP_ID", "能量命令缺少舰船 ID");
            if (cmd.Propulsion < 0f || cmd.Shield < 0f || cmd.Weapons < 0f)
                return CommandResult.Fail("INVALID_POWER", "三路能量比例不能为负");
            float sum = cmd.Propulsion + cmd.Shield + cmd.Weapons;
            if (sum < 0.999f || sum > 1.001f)
                return CommandResult.Fail("INVALID_POWER", "三路能量比例之和必须为 1，当前 " + sum);
            return CommandResult.Ok();
        }

        /// <summary>操舵输入范围。超出范围直接拒绝，不静默截断——截断会让玩家以为是别的问题。</summary>
        public static CommandResult ValidateHelm(HelmCommand cmd)
        {
            if (cmd == null) return CommandResult.Fail("NULL_COMMAND", "操舵命令为空");
            if (cmd.ShipId.IsEmpty) return CommandResult.Fail("BAD_SHIP_ID", "操舵命令缺少舰船 ID");
            if (float.IsNaN(cmd.Thrust) || cmd.Thrust < MinThrust - 1e-4f || cmd.Thrust > MaxThrust + 1e-4f)
                return CommandResult.Fail("BAD_THRUST", "推力必须在 [-0.5, 1]");
            if (!InUnit(cmd.Yaw) || !InUnit(cmd.Pitch) || !InUnit(cmd.Roll))
                return CommandResult.Fail("BAD_ROTATION", "三轴输入必须在 [-1, 1]");
            return CommandResult.Ok();
        }

        private static bool InUnit(float v) => !float.IsNaN(v) && v >= -1.0001f && v <= 1.0001f;

        /// <summary>
        /// 辅助模式必须是枚举里真实存在的值。**非法值不能静默当成 Off**——
        /// 静默降级会让玩家以为辅助开上了，而实际什么都没发生。
        /// </summary>
        public static bool IsValidAssistMode(AssistMode mode)
        {
            switch (mode)
            {
                case AssistMode.Off:
                case AssistMode.AlignVelocity:
                case AssistMode.Brake:
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// 模式与阶段的合法组合。状态机只允许保存这些配对，
        /// 所以快照里不会出现「模式 Off 却停在减速中」这种自相矛盾的组合。
        /// </summary>
        public static bool IsLegalAssistStage(AssistMode mode, AssistStage stage)
        {
            switch (mode)
            {
                case AssistMode.Off:
                    return stage == AssistStage.Idle;
                case AssistMode.AlignVelocity:
                    return stage == AssistStage.Aligning;
                case AssistMode.Brake:
                    return stage == AssistStage.BrakeTurning || stage == AssistStage.Braking;
                default:
                    return false;
            }
        }

        /// <summary>
        /// 导航目标允许的区域半径（km，相对战场原点）。实施方向 Q1 的初值 400：
        /// 战场尺度 0–320 km，出场阵位在 ±260 km 内，400 km 给足余量又拦住天外飞点。
        /// </summary>
        public const float MaxNavTargetRadiusKm = 400f;

        /// <summary>
        /// 分队导航目标的坐标校验：有限 + 在任务区域内。
        /// 分队存在性与主舰存活需要查世界，由 CombatRuntime.Submit 负责，这里只做纯数值检查。
        /// </summary>
        public static CommandResult ValidateNavTarget(float x, float y, float z,
            Vec3 center = default(Vec3), float radius = MaxNavTargetRadiusKm)
        {
            if (float.IsNaN(x) || float.IsNaN(y) || float.IsNaN(z) ||
                float.IsInfinity(x) || float.IsInfinity(y) || float.IsInfinity(z))
                return CommandResult.Fail("NAV_INVALID_TARGET", "导航目标坐标必须是有限数");

            double dx = (double)x - center.X, dy = (double)y - center.Y, dz = (double)z - center.Z;
            double distSq = dx * dx + dy * dy + dz * dz;
            if (distSq > (double)radius * radius)
                return CommandResult.Fail("NAV_OUT_OF_REGION",
                    "目标超出任务区域（距战场原点不得超过 " + radius + " km）");
            return CommandResult.Ok();
        }
    }

    /// <summary>
    /// 仿真与表现层共用的战斗数学。提前量公式放这里，HUD 的指示点才能和弹道一致。
    /// </summary>
    public static class CombatMath
    {
        /// <summary>
        /// 解算提前量：求炮弹该瞄准的世界坐标点。
        ///
        /// 关键点：炮弹世界速度 = 舰速 + 炮口方向 × 弹速，所以**必须用相对速度**算，
        /// 不能用目标的绝对速度——用绝对速度会漏掉自己这 30 km/s，150 km 上偏几度、几十公里，
        /// 结果就是全场打不中。
        ///
        /// 解 |rel + relVel·t| = 弹速·t 的二次方程（rel = 目标-本舰，relVel = 目标速度-本舰速度），
        /// 取最小正根；无正根表示目标跑得比炮弹快，追不上。
        /// </summary>
        public static bool TryLeadPoint(Vec3 shooterPos, Vec3 shooterVel,
            Vec3 targetPos, Vec3 targetVel, float shellSpeedKps, out Vec3 aimPoint)
        {
            aimPoint = targetPos;
            if (shellSpeedKps <= 0f) return false;

            Vec3 rel = targetPos - shooterPos;
            Vec3 relVel = targetVel - shooterVel;

            float a = Vec3.Dot(relVel, relVel) - shellSpeedKps * shellSpeedKps;
            float b = 2f * Vec3.Dot(rel, relVel);
            float c = Vec3.Dot(rel, rel);

            float t;
            if (Math.Abs(a) < 1e-4f)
            {
                if (Math.Abs(b) < 1e-6f) return false;
                t = -c / b;
                if (t <= 0f) return false;
            }
            else
            {
                float disc = b * b - 4f * a * c;
                if (disc < 0f) return false;
                float sqrt = (float)Math.Sqrt(disc);
                float t1 = (-b - sqrt) / (2f * a);
                float t2 = (-b + sqrt) / (2f * a);
                t = float.MaxValue;
                if (t1 > 0f && t1 < t) t = t1;
                if (t2 > 0f && t2 < t) t = t2;
                if (t == float.MaxValue) return false;
            }

            // 时间上限：超过 60 s 说明几乎追不上，按不可解处理，避免 AI 打一场空。
            if (t > 60f) return false;

            aimPoint = shooterPos + rel + relVel * t;
            return true;
        }

        /// <summary>把方向钳到射界锥内。返回 false 表示原始方向已出界（调用方可据此提示）。</summary>
        public static bool ClampToArc(Vec3 forward, Vec3 desiredDir, float halfAngleDeg, out Vec3 clampedDir)
        {
            Vec3 f = forward.Normalized;
            Vec3 d = desiredDir.Normalized;
            if (f.SqrLength < 1e-6f || d.SqrLength < 1e-6f) { clampedDir = f; return false; }

            float cosAngle = Vec3.Dot(f, d);
            if (cosAngle < -1f) cosAngle = -1f;
            if (cosAngle > 1f) cosAngle = 1f;
            float angle = (float)Math.Acos(cosAngle) * 57.29578f;
            if (angle <= halfAngleDeg) { clampedDir = d; return true; }

            // 斜边：把方向投影到锥面上（forward 与 desired 张成的平面内旋转 halfAngle）。
            Vec3 axis = Vec3.Cross(f, d);
            if (axis.SqrLength < 1e-8f)
            {
                // 正后方：任选一个垂直轴，避免叉积退化。
                axis = Vec3.Cross(f, Vec3.Up);
                if (axis.SqrLength < 1e-8f) axis = Vec3.Cross(f, new Vec3(1f, 0f, 0f));
            }
            axis = axis.Normalized;

            float rad = halfAngleDeg / 57.29578f;
            float cos = (float)Math.Cos(rad);
            float sin = (float)Math.Sin(rad);
            clampedDir = (f * cos + Vec3.Cross(axis, f) * sin).Normalized;
            return false;
        }
    }

    public enum BattlePhase { Running, Victory, Defeat }

    /// <summary>瞬时反馈事件，供特效/音效/副官提示消费。</summary>
    public sealed class BattleEvent
    {
        public string Kind;           // "Fire" / "Hit" / "Critical" / "Ricochet" / "Destroyed"
        public EntityId SourceId;
        public EntityId TargetId;
        public SimClock At;
        /// <summary>
        /// 给人看的一句话（副官提示、调试日志直接用）。**表现层不要解析它**——
        /// 文案随时会改，需要机器可读的数据时读结构化字段。
        /// </summary>
        public string Detail;
        /// <summary>
        /// Fire 事件的结构化载荷：哪座炮、打出哪颗弹、从哪出膛、朝哪飞。
        /// 表现层靠它把炮口火焰与具体弹丸直接对上，不需要解析 Detail、也不需要自己重算提前量。
        /// 其他事件为 null。
        /// </summary>
        public TurretShot Shot;
        /// <summary>命中时的实际世界位置，旧事件可为空。</summary>
        public Vec3? HitPosition;
    }

    /// <summary>
    /// 一次炮座开火的事实。
    ///
    /// 注意 Direction 是**炮口朝向**，不是弹丸的世界运动方向：当前弹丸初速 = 舰速 + Direction × 弹速，
    /// 所以舰体横移时两者会差出几度到十几度。要画长曳光或推弹道，请跟快照里弹丸的实际位置，
    /// 不要拿 Direction × 弹速 × t 外推。这条口径是否改成"世界初速方向"待决，
    /// 见 docs/战斗层.md 未决项一节。
    /// </summary>
    public sealed class TurretShot
    {
        /// <summary>开火炮座 ID，与 ShipSnapshot.Turrets[i].TurretId 对得上。</summary>
        public string TurretId;
        public WeaponKind Kind;
        /// <summary>光束即时命中的世界坐标。实体弹由弹丸快照继续追踪。</summary>
        public Vec3? ImpactPoint;
        /// <summary>打出的那颗弹丸 ID，与同一帧快照里 Projectiles 的 ProjectileId 对得上。</summary>
        public EntityId ProjectileId;
        /// <summary>出膛点（世界坐标 km）。</summary>
        public Vec3 Origin;
        /// <summary>
        /// 炮口朝向（世界坐标单位向量，**已含散布**）。它只描述炮管指向与散布，不含舰速。
        /// 弹丸真正的世界初速度目前没有单独字段，表现层需要时读快照跟踪弹丸。
        /// </summary>
        public Vec3 Direction;
    }

    /// <summary>逐舰战后事实。Fleet 据此回写长期损伤，Combat 不认识长期状态。</summary>
    public sealed class ShipBattleOutcome
    {
        public EntityId ShipId;
        public bool IsLost;
        public float HullAfter01;
        public int AmmoRemaining;
    }

    /// <summary>战斗事实，不指定剧情节点、不指定最终军功。奖励由战略侧决定。</summary>
    public sealed class BattleResult
    {
        public EntityId BattleId;
        public bool Victory;
        public EntityId[] DestroyedEnemyIds;
        public EntityId[] LostAllyIds;
        public ShipBattleOutcome[] ShipOutcomes;
        public float ElapsedSeconds;
        public bool ObjectivesComplete;
        /// <summary>护航/突破任务中目标舰是否抵达终点。</summary>
        public bool ConvoyArrived;
        /// <summary>护航/突破任务中目标舰是否被击沉。</summary>
        public bool ConvoyTargetLost;
    }

    /// <summary>
    /// 战斗会话。表现层/应用层通过它推进战斗、发命令、读快照与事件。
    /// 由 CampaignFacade 暴露，避免外部直接持有 ICombatRuntime 而绕过结算。
    /// </summary>
    public interface IBattleSession
    {
        BattleStartSpec Spec { get; }
        CommandResult CheckLock(EntityId shipId, EntityId targetId);
        CommandResult Submit(CombatCommand command);
        void Step();
        BattleSnapshot ReadSnapshot();
        BattleEvent[] DrainEvents();
        bool TryGetResult(out BattleResult result);
    }

    public interface ICombatRuntime : IBattleSession
    {
        void Initialize(BattleStartSpec spec);
    }
}
