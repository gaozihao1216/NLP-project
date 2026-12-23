// 关键契约测试：不依赖 Unity，dotnet run 即可。
// 覆盖 GPT 审查点名的场景：重复结算、中途失败回滚、重复剧情选择、战损继承、随机源上界、内容校验。
//
// 测试按功能域归类：战略/应用层事务、战斗数学与锁定、护盾伤害、能源武器、飞行辅助、
// 表现层与地图投影、导航避障、舰队与护航。Main 只保留执行顺序，具体断言在各 Test* 方法中。

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using StarPawn.Application;
using StarPawn.Bootstrap;
using StarPawn.Combat.Content;
using StarPawn.Combat.Contracts;
using StarPawn.Combat.Domain;
using StarPawn.Combat.Domain.Systems;
using StarPawn.Economy.Contracts;
using StarPawn.Economy.Domain;
using StarPawn.Fleet.Contracts;
using StarPawn.Fleet.Domain;
using StarPawn.Foundation;
using StarPawn.Relations.Domain;
using StarPawn.Relations.Contracts;
using StarPawn.Infrastructure;
using StarPawn.Narrative.Contracts;
using StarPawn.Presentation;
using FleetModel = StarPawn.Fleet.Contracts.Fleet;
using CombatSquadRole = StarPawn.Combat.Contracts.SquadRole;

internal static class Program
{
    private static int _passed, _failed;

    private static void Check(string name, bool ok, string detail = "")
    {
        if (ok) { _passed++; Console.WriteLine("[PASS] " + name); }
        else { _failed++; Console.WriteLine("[FAIL] " + name + " - " + detail); }
    }

    private static string ErrorOf(Action action)
    {
        try { action(); return null; }
        catch (Exception ex) { return ex.Message; }
    }

    private static int Alloy(GameServices s)
    {
        foreach (var b in s.Economy.Read().Balances) if (b.Kind == ResourceKind.Alloy) return b.Amount;
        return -1;
    }

    private static int SkillPoints(GameServices s)
    {
        foreach (var b in s.Economy.Read().Balances) if (b.Kind == ResourceKind.SkillPoints) return b.Amount;
        return -1;
    }

    private static void FinishBattle(GameServices s, CampaignFacade f, EntityId battleId)
    {
        for (int i = 0; i < 10; i++) f.StepBattle();
    }

    /// <summary>护盾单测用的最小世界：只有时钟，没有编成与地形。</summary>
    private static CombatWorld ShieldWorld()
        => new CombatWorld { Clock = new SimClock(0, 1f / 30f) };

    private static CombatShip ShieldTarget(CombatWorld w, ResolvedShipStats stats, float energy = -1f)
    {
        var s = new CombatShip
        {
            Id = new EntityId("target"),
            Stats = stats,
            Pos = Vec3.Zero,
            // 必须给血量：IsAlive 是 Hull > 0，漏了就整个 ResolveHit 在入口处返回全零，
            // 断言会以「DR 全是 0」的形式失败，看起来像结算逻辑坏了。
            Hull = stats.MaxHull,
            ShieldBuffer = stats.Overload.BufferCapacity,
            // 全舰记账后每艘舰都有真实储能：默认满电，要测「电不够」就显式传 energy。
            Energy = energy >= 0f ? energy : stats.Power.Capacity,
            LastHitTime = -999f
        };
        w.Ships.Add(s);
        return s;
    }

    /// <summary>推进仿真时钟并让 ShieldSystem 走一遍：剪窗口、破盾恢复、延迟回充都靠它。</summary>
    private static void Advance(CombatWorld w, float seconds)
    {
        int ticks = (int)Math.Round(seconds / w.Clock.FixedStep);
        for (int i = 0; i < ticks; i++)
        {
            ShieldSystem.Step(w, w.Clock.FixedStep);
            w.Clock = w.Clock.Advance();
        }
    }

    /// <summary>
    /// 护盾测试基线：三面 DR 走设计稿，池 300 / 阈值 120，装甲按默认通道值。
    /// 缓冲池、阈值、DR 全显式给，避免测试跟着缺省推导漂移。
    /// </summary>
    private static ResolvedShipStats ShieldStats(float frontDr = 0.85f, float drainPerDamage = 0.12f,
        float armorKinetic = 0.35f, float sideDr = 0.55f, float rearDr = 0.15f)
        => new ResolvedShipStats(
            800f, 20f, 20f, 100f, 320f, 300f, 6f, 300f, 8f, 0.92f,
            0.37f, new ManeuverProfile(2.5f, 20f, 12f, 36f, 80f, 48f, 144f), 1f,
            new PowerProfile(120f, 3.2f, 4.4f, 0.9f, 7f, 0.18f),
            new ArmorProfile(0.20f, armorKinetic),
            new ShieldProfile(frontDr, sideDr, rearDr, 0.25f, 4f, 8f, drainPerDamage, 0.3f),
            new OverloadProfile(120f, 1.5f, 300f, 6f));

    /// <summary>
    /// 飞行辅助测试用的编成：一艘我方 + 一艘够不到的敌舰（5000 km，远超任何射程与装填时间）。
    ///
    /// 敌舰必须留着——战斗一开局就判「敌方全灭」的话，这一批测试全都在第一帧就结束了。
    /// 但它离得够远，既打不到也照不到我方，可以当纯粹的背景板。
    /// 我方限速给 200 km/s，免得「航速被钳住」把速度类断言变成假通过。
    /// </summary>
    private static BattleStartSpec AssistSpec(string battleId, EntityId allyId, EntityId enemyId,
        float timeLimit = 600f, string kind = "Survive")
        => new BattleStartSpec
        {
            BattleId = new EntityId(battleId),
            MissionId = "mission.smoke",
            OriginSystemId = new EntityId("sys.kaila"),
            TargetSystemId = new EntityId("sys.kaila"),
            Allies = new[]
            {
                new FleetEntry
                {
                    ShipId = allyId, DefinitionId = new ContentId("ship.test"),
                    Role = StarPawn.Combat.Contracts.SquadRole.Flagship, SquadIndex = 0,
                    Spawn = new SpawnPoint(0f, 0f, 0f, 0f, 0f, 0f),
                    Stats = new ResolvedShipStats(200f, 200f, 30f, 10f, 180f, 220f, 3f, 50f, 2f, 0.9f,
                        0.30f, new ManeuverProfile(2.5f, 20f, 12f, 36f, 80f, 48f, 144f), 1f),
                    InheritedHull01 = 1f
                }
            },
            Enemies = new[]
            {
                new FleetEntry
                {
                    ShipId = enemyId, DefinitionId = new ContentId("ship.test"),
                    Role = StarPawn.Combat.Contracts.SquadRole.Escort, SquadIndex = 1,
                    Spawn = new SpawnPoint(0f, 0f, 5000f, 180f, 0f, 0f),
                    Stats = new ResolvedShipStats(120f, 20f, 30f, 10f, 180f, 220f, 3f, 50f, 2f, 0.9f,
                        0.30f, new ManeuverProfile(2.5f, 20f, 12f, 36f, 80f, 48f, 144f), 1f),
                    InheritedHull01 = 1f
                }
            },
            BattlefieldLayout = "open_space",
            Objective = new BattleObjective { Kind = kind, TimeLimitSeconds = timeLimit },
            RandomSeed = 41,
            FixedStep = 1f / 30f
        };

    /// <summary>
    /// 自动朝向测试用的最小世界：只有一艘舰与时钟。
    /// </summary>
    private static CombatWorld HeadingWorld(CombatShip ship, float dt = 1f / 30f)
    {
        var w = new CombatWorld { Clock = new SimClock(0, dt) };
        w.Ships.Add(ship);
        return w;
    }

    /// <summary>测试用星图光照替身：始终返回固定值，验证加载器确实消费注入的 source。</summary>
    private sealed class FixedStarlightSource : IStarlightSource
    {
        private readonly float _value;
        public FixedStarlightSource(float value) { _value = value; }
        public bool TryGet(EntityId systemId, out float starlight01) { starlight01 = _value; return true; }
    }

    /// <summary>
    /// 跑一个固定步长，顺序与 CombatRuntime.Step 一致：
    /// 辅助算目标角速度 → 合成最终操舵意图 → 能源结算 → 运动积分。
    /// </summary>
    private static void HeadingTick(CombatWorld w)
    {
        float dt = w.Clock.FixedStep;
        AssistSystem.Step(w, dt);
        MovementSystem.ResolveAppliedInput(w, dt);
        PowerSystem.Step(w, dt);
        MovementSystem.Step(w, dt);
        w.Clock = w.Clock.Advance();
    }

    /// <summary>自动朝向测试用的舰：满血，姿态与角速度由调用方给。</summary>
    private static CombatShip HeadingShip(ResolvedShipStats stats, Quat attitude,
        float yawRate = 0f, float pitchRate = 0f, float rollRate = 0f)
    {
        var s = new CombatShip
        {
            Id = new EntityId("ship.heading"),
            Stats = stats,
            Attitude = attitude,
            AngularVelocity = new Vec3(pitchRate, yawRate, rollRate),
            Hull = stats.MaxHull,
            ShieldBuffer = stats.Overload.BufferCapacity,
            // 留一半电：满电时回充会把扣电盖住，测不出「回正到底扣没扣电」。
            Energy = stats.Power.Capacity * 0.5f,
            Power = PowerAllocation.Balanced
        };
        s.ResetTurrets();
        return s;
    }

    /// <summary>两向量夹角（度）。</summary>
    private static float AngleDeg(Vec3 a, Vec3 b)
    {
        float d = Vec3.Dot(a.Normalized, b.Normalized);
        if (d > 1f) d = 1f; else if (d < -1f) d = -1f;
        return (float)Math.Acos(d) * 57.29578f;
    }

    /// <summary>
    /// 几何滚转量：机体右轴与世界 +Y 的夹角（度）。
    /// 90 = 舰体水平（机翼水平），0 = 侧滚 90°（机翼指向天上）。
    /// 用几何量而不是欧拉角，滚转接近 ±90° 时不退化。
    /// </summary>
    private static float GeometricRoll(CombatShip s)
    {
        Vec3 f = s.Attitude.Forward;
        Vec3 r = s.Attitude.Right;
        Vec3 rp = r - f * Vec3.Dot(r, f);
        Vec3 up = Vec3.Up - f * Vec3.Dot(Vec3.Up, f);
        if (rp.Length < 1e-6f || up.Length < 1e-6f) return 0f;
        float d = Vec3.Dot(rp.Normalized, up.Normalized);
        if (d > 1f) d = 1f; else if (d < -1f) d = -1f;
        return (float)Math.Acos(d) * 57.29578f;
    }

    /// <summary>
    /// 跑自动朝向直到超时，返回最后一帧的方向误差（度），
    /// 并带出残余角速度、出现过的最大操舵输入、以及是否出现过 NaN。
    /// </summary>
    private static float RunHeading(CombatShip ship, Vec3 target, int maxTicks,
                                    out Vec3 omega, out float maxInput, out bool finite)
    {
        var w = HeadingWorld(ship);
        maxInput = 0f;
        finite = true;
        for (int i = 0; i < maxTicks; i++)
        {
            AssistSystem.AimHeading(ship, target);
            HeadingTick(w);

            var a = ship.AppliedAngularInput;
            float m = Math.Max(Math.Abs(a.X), Math.Max(Math.Abs(a.Y), Math.Abs(a.Z)));
            if (m > maxInput) maxInput = m;
            if (float.IsNaN(a.X) || float.IsNaN(a.Y) || float.IsNaN(a.Z) ||
                float.IsNaN(ship.AngularVelocity.X) || float.IsNaN(ship.AngularVelocity.Y) ||
                float.IsNaN(ship.Attitude.Forward.X) || float.IsNaN(ship.Attitude.Forward.Y))
                finite = false;
        }
        omega = ship.AngularVelocity;
        return AngleDeg(ship.Attitude.Forward, target);
    }

    /// <summary>转向负载口径：能源系统按最终执行意图算的那一份。</summary>
    private static float TurnUse(CombatShip s)
        => (Math.Abs(s.AppliedAngularInput.X) +
            Math.Abs(s.AppliedAngularInput.Y) +
            Math.Abs(s.AppliedAngularInput.Z)) / 3f;

    /// <summary>
    /// AlignVelocity 测试用的编成：我方一艘 + 5000 km 外的敌舰。
    /// 敌舰留着是为了让战斗不因「敌方全灭」提前结束，但远到打不到也照不到我方。
    /// 我方用指定属性与初始姿态，方便造不同机动能力、不同初始朝向的舰。
    /// </summary>
    private static BattleStartSpec AlignSpec(string battleId, EntityId allyId, EntityId enemyId,
        ResolvedShipStats allyStats, float yaw = 0f, float pitch = 0f, float roll = 0f,
        float timeLimit = 3000f)
        => new BattleStartSpec
        {
            BattleId = new EntityId(battleId),
            MissionId = "mission.smoke",
            OriginSystemId = new EntityId("sys.kaila"),
            TargetSystemId = new EntityId("sys.kaila"),
            Allies = new[]
            {
                new FleetEntry
                {
                    ShipId = allyId, DefinitionId = new ContentId("ship.test"),
                    Role = StarPawn.Combat.Contracts.SquadRole.Flagship, SquadIndex = 0,
                    Spawn = new SpawnPoint(0f, 0f, 0f, yaw, pitch, roll),
                    Stats = allyStats,
                    InheritedHull01 = 1f
                }
            },
            Enemies = new[]
            {
                new FleetEntry
                {
                    ShipId = enemyId, DefinitionId = new ContentId("ship.test"),
                    Role = StarPawn.Combat.Contracts.SquadRole.Escort, SquadIndex = 1,
                    Spawn = new SpawnPoint(0f, 0f, 5000f, 180f, 0f, 0f),
                    Stats = allyStats,
                    InheritedHull01 = 1f
                }
            },
            BattlefieldLayout = "open_space",
            Objective = new BattleObjective { Kind = "Survive", TimeLimitSeconds = timeLimit },
            RandomSeed = 47,
            FixedStep = 1f / 30f
        };

    /// <summary>
    /// 跑一遍完整的 AlignVelocity 流程，返回结束时的方向误差（度）。
    /// 两次调用应当给出同样的值——这是确定性检查的抓手。
    /// </summary>
    private static float AlignOutcome(string battleId, ResolvedShipStats stats)
    {
        var ally = new EntityId("ally.align");
        var enemy = new EntityId("enemy.far");
        var rt = new CombatRuntime();
        rt.Initialize(AlignSpec(battleId, ally, enemy, stats));
        BuildSideSlip(rt, ally, 60, 120, -1f);
        var run = RunAlign(rt, ally, 600);
        return AngleDeg(VelocityOf(run.Snap), ForwardOf(run.Snap));
    }

    /// <summary>
    /// 造出「有速度、但舰首没对上」的场景。
    ///
    /// 真实运行时开局速度恒为 0（SpawnPoint 不含速度），只能先推一段造出速度，
    /// 再停推、只转舰首，造出侧滑。推力档位是粘滞的：停推那一帧要显式写 Thrust=0。
    /// </summary>
    private static void BuildSideSlip(CombatRuntime rt, EntityId ally, int thrustTicks,
        int turnTicks, float yaw, float pitch = 0f, float roll = 0f)
    {
        for (int i = 0; i < thrustTicks; i++)
        {
            rt.Submit(new HelmCommand { ShipId = ally, Thrust = 1f });
            rt.Step();
        }
        for (int i = 0; i < turnTicks; i++)
        {
            rt.Submit(new HelmCommand { ShipId = ally, Thrust = 0f, Yaw = yaw, Pitch = pitch, Roll = roll });
            rt.Step();
        }
    }

    /// <summary>快照里的舰首方向（世界坐标）。</summary>
    private static Vec3 ForwardOf(ShipSnapshot s)
        => Quat.FromEulerDeg(s.Yaw, s.Pitch, s.Roll).Forward;

    /// <summary>快照里的速度矢量（世界坐标）。</summary>
    private static Vec3 VelocityOf(ShipSnapshot s) => new Vec3(s.Vx, s.Vy, s.Vz);

    /// <summary>快照里的几何滚转量（右轴与世界 +Y 的夹角，90 = 水平）。</summary>
    private static float GeometricRollOf(ShipSnapshot s)
    {
        var q = Quat.FromEulerDeg(s.Yaw, s.Pitch, s.Roll);
        Vec3 f = q.Forward;
        Vec3 r = q.Right;
        Vec3 rp = r - f * Vec3.Dot(r, f);
        Vec3 up = Vec3.Up - f * Vec3.Dot(Vec3.Up, f);
        if (rp.Length < 1e-6f || up.Length < 1e-6f) return 0f;
        float d = Vec3.Dot(rp.Normalized, up.Normalized);
        if (d > 1f) d = 1f; else if (d < -1f) d = -1f;
        return (float)Math.Acos(d) * 57.29578f;
    }

    /// <summary>快照里机体上轴与世界 +Y 的夹角（度）：0 = 舰体正立，90 = 侧躺，180 = 倒扣。</summary>
    private static float UpTiltOf(ShipSnapshot s)
        => AngleDeg(Quat.FromEulerDeg(s.Yaw, s.Pitch, s.Roll).Up, Vec3.Up);

    /// <summary>AlignVelocity 跑一遍的结果。</summary>
    private sealed class AlignRun
    {
        public bool SubmitOk;
        public string SubmitError = "";
        public int Ticks;
        public bool Ended;
        public string EndEvent = "";
        public ShipSnapshot Snap;
        public float MaxOmega;
        public float MaxSpeedDrift;
    }

    /// <summary>
    /// 提交 AssistCommand(AlignVelocity) 并跑若干 tick，记录结束时刻、事件与轨迹。
    /// yawHold &gt; 0 表示每 tick 持续给一个偏航指令（模拟玩家与辅助对抗）。
    /// </summary>
    private static AlignRun RunAlign(CombatRuntime rt, EntityId ally, int maxTicks,
        float yawHold = 0f, bool keepThrust = false)
    {
        var run = new AlignRun();
        var res = rt.Submit(new AssistCommand { ShipId = ally, Mode = AssistMode.AlignVelocity });
        run.SubmitOk = res.Success;
        run.SubmitError = res.Error.Code;

        var prevMode = AssistMode.Off;
        var firstSpeed = -1f;

        for (int i = 0; i < maxTicks; i++)
        {
            if (keepThrust || yawHold != 0f)
                rt.Submit(new HelmCommand { ShipId = ally, Thrust = keepThrust ? 1f : 0f, Yaw = yawHold });
            rt.Step();
            run.Ticks = i + 1;

            var s = rt.ReadSnapshot().Ships[0];
            if (firstSpeed < 0f) firstSpeed = s.Speed;
            float drift = Math.Abs(s.Speed - firstSpeed);
            if (drift > run.MaxSpeedDrift) run.MaxSpeedDrift = drift;

            float omega = (float)Math.Sqrt(s.PitchRate * s.PitchRate + s.YawRate * s.YawRate +
                                           s.RollRate * s.RollRate);
            if (omega > run.MaxOmega) run.MaxOmega = omega;

            foreach (var e in rt.DrainEvents())
                if (e.Kind == "AssistAligned" || e.Kind == "AssistTooSlow") run.EndEvent = e.Kind;

            // 结束信号有两个来源：模式从 AlignVelocity 变成 Off，
            // 或者辅助在**同一帧内**开完又结束（低速退出：模式还没被观测到就已经是 Off）。
            if (run.EndEvent != "") run.Ended = true;
            if (prevMode == AssistMode.AlignVelocity && s.AssistMode == AssistMode.Off) run.Ended = true;
            prevMode = s.AssistMode;
            run.Snap = s;
            if (run.Ended) break;
        }
        if (run.Snap == null) run.Snap = rt.ReadSnapshot().Ships[0];
        return run;
    }

    /// <summary>Brake 跑一遍的结果与沿途观测。</summary>
    private sealed class BrakeRun
    {
        public bool SubmitOk;
        public string SubmitError = "";
        public int Ticks;
        public int TurnTicks;             // 处于 BrakeTurning 的 tick 数
        public int BrakeTicks;            // 处于 Braking 的 tick 数
        public bool EndPaused;            // 退回转向的阶段事件是否出现过
        public bool Ended;
        public ShipSnapshot Snap;
        public float StartSpeed;
        public float MinSpeed = float.MaxValue;
        public float MaxSpeedRise;        // 减速阶段速度的最大回升量（振荡指标）
        public float MaxThrustWhileTurning;   // 转向阶段出现过的最大推力档位
        public float MinSpeedWhileTurning = float.MaxValue;
        public float MaxSpeedWhileTurning;
        public float MinThrustWhileBraking = float.MaxValue;
        public float MaxSpeedStepWhileLocked; // 锁定期间的速度变化量（应当为 0）
        public float MaxThrustWhileLocked;    // 锁定期间快照里的推力档位（应当为 0）
        public float MaxErrWhileBraking;      // 减速阶段舰首与反速度方向的最大夹角
        public bool SawLocked;            // 是否观测到「推进锁定 + 减速阶段」
        public bool LockedSpeedChanged;   // 锁定期间速度变过
        public bool StageIllegal;
        public bool NonFinite;
        public float EnergyAtStart;
        public float EnergyMin = float.MaxValue;
    }

    /// <summary>
    /// 提交 AssistCommand(Brake) 并跑若干 tick，记录阶段时长、推力、速度与能源轨迹。
    /// thrustHold != 0 表示每 tick 持续给一个推力命令（模拟玩家与辅助对抗）。
    /// </summary>
    private static BrakeRun RunBrake(CombatRuntime rt, EntityId ally, int maxTicks,
        float thrustHold = 0f)
    {
        var run = new BrakeRun();
        var res = rt.Submit(new AssistCommand { ShipId = ally, Mode = AssistMode.Brake });
        run.SubmitOk = res.Success;
        run.SubmitError = res.Error.Code;

        var prevMode = AssistMode.Off;
        float prevSpeed = -1f;
        run.EnergyAtStart = rt.ReadSnapshot().Ships[0].Energy01;

        for (int i = 0; i < maxTicks; i++)
        {
            if (thrustHold != 0f)
                rt.Submit(new HelmCommand { ShipId = ally, Thrust = thrustHold });
            rt.Step();
            run.Ticks = i + 1;

            var s = rt.ReadSnapshot().Ships[0];
            if (run.StartSpeed <= 0f) run.StartSpeed = s.Speed;
            if (s.Speed < run.MinSpeed) run.MinSpeed = s.Speed;
            if (s.Energy01 < run.EnergyMin) run.EnergyMin = s.Energy01;
            if (!BattleRules.IsLegalAssistStage(s.AssistMode, s.AssistStage)) run.StageIllegal = true;
            if (float.IsNaN(s.Speed) || float.IsNaN(s.Yaw) || float.IsNaN(s.Vx) ||
                float.IsNaN(s.YawRate)) run.NonFinite = true;

            if (s.AssistStage == AssistStage.BrakeTurning)
            {
                run.TurnTicks++;
                if (s.ThrustSetpoint > run.MaxThrustWhileTurning)
                    run.MaxThrustWhileTurning = s.ThrustSetpoint;
                if (s.Speed < run.MinSpeedWhileTurning) run.MinSpeedWhileTurning = s.Speed;
                if (s.Speed > run.MaxSpeedWhileTurning) run.MaxSpeedWhileTurning = s.Speed;
            }
            else if (s.AssistStage == AssistStage.Braking)
            {
                run.BrakeTicks++;
                if (s.ThrustSetpoint < run.MinThrustWhileBraking)
                    run.MinThrustWhileBraking = s.ThrustSetpoint;
                // 减速时舰首必须还朝着反速度方向：夹角大说明推力带出去了侧向分量。
                if (s.Speed > 1e-4f)
                {
                    float err = AngleDeg(VelocityOf(s), -ForwardOf(s));
                    if (err > run.MaxErrWhileBraking) run.MaxErrWhileBraking = err;
                }
                // 减速阶段的速度只该往下走；回升说明在振荡或推力方向错了。
                if (prevSpeed >= 0f && s.Speed > prevSpeed + 1e-5f)
                {
                    float rise = s.Speed - prevSpeed;
                    if (rise > run.MaxSpeedRise) run.MaxSpeedRise = rise;
                }
            }

            // 能源等待：推进被锁却仍停在减速阶段——实际推力必须是 0，速度不能动。
            if (s.PropulsionLocked && s.AssistStage == AssistStage.Braking)
            {
                run.SawLocked = true;
                if (s.ThrustSetpoint > run.MaxThrustWhileLocked)
                    run.MaxThrustWhileLocked = s.ThrustSetpoint;
                if (prevSpeed >= 0f && Math.Abs(s.Speed - prevSpeed) > 1e-6f)
                    run.LockedSpeedChanged = true;
                if (Math.Abs(s.Speed - prevSpeed) > run.MaxSpeedStepWhileLocked)
                    run.MaxSpeedStepWhileLocked = Math.Abs(s.Speed - prevSpeed);
            }
            prevSpeed = s.Speed;

            foreach (var e in rt.DrainEvents())
            {
                if (e.Kind == "AssistBrakeHold") run.EndPaused = true;
                if (e.Kind == "AssistStopped") run.Ended = true;
            }
            // 结束信号有两个来源：模式从 Brake 变成 Off，或同一帧内开完又结束。
            if (prevMode == AssistMode.Brake && s.AssistMode == AssistMode.Off) run.Ended = true;
            prevMode = s.AssistMode;

            run.Snap = s;
            if (run.Ended) break;
        }
        if (run.Snap == null) run.Snap = rt.ReadSnapshot().Ships[0];
        return run;
    }

    /// <summary>
    /// 用「反推」造出「舰首已经指向速度反方向」的场景：
    /// 舰首朝 yawDeg，给负档位 → 加速度沿 -Forward，速度反向于舰首建立起来，
    /// 于是「速度反方向」正好就是舰首。比掉头 180° 快得多。
    /// </summary>
    private static void BuildReverseVelocity(CombatRuntime rt, EntityId ally, int ticks)
    {
        for (int i = 0; i < ticks; i++)
        {
            rt.Submit(new HelmCommand { ShipId = ally, Thrust = -0.5f });
            rt.Step();
        }
        rt.Submit(new HelmCommand { ShipId = ally, Thrust = 0f });
        rt.Step();
    }

    private static GameServices Build(out CampaignFacade facade)
    {
        var s = new GameServices
        {
            Navigation = new StarPawn.Navigation.Domain.FakeNavigationService(new EntityId("sys.kaila")),
            Fleet = new StarPawn.Fleet.Domain.FakeFleetService(),
            Economy = new StarPawn.Economy.Domain.FakeEconomyService(false),
            Progression = new StarPawn.Progression.Domain.FakeProgressionService(),
            Relations = new StarPawn.Relations.Domain.FakeRelationsService(),
            Narrative = new StarPawn.Narrative.Domain.FakeNarrativeRuntime(),
            Combat = new StarPawn.Combat.Domain.FakeCombatRuntime(),
            // 配置源用内置镜像：契约测试不该依赖磁盘上 content 是否存在。
            Ships = ShipCatalog.Builtin,
            Advisor = new StarPawn.Officer.Domain.RuleBasedOfficer(),
            Shop = new FakeShopService(new BuiltinShopSource().Get())
        };
        facade = new CampaignFacade(s);
        return s;
    }

    private static int Credits(GameServices s)
    {
        foreach (var b in s.Economy.Read().Balances) if (b.Kind == ResourceKind.Credits) return b.Amount;
        return -1;
    }

    /// <summary>从 cwd 与程序目录各向上找 content/ships，兼容「仓库根运行」与「tools/SmokeTests 下运行」。</summary>
    private static string FindContentShipsDir()
    {
        var starts = new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory };
        foreach (var start in starts)
        {
            var dir = new DirectoryInfo(start);
            for (int i = 0; i < 8 && dir != null; i++, dir = dir.Parent)
            {
                var path = Path.Combine(dir.FullName, "content", "ships");
                if (Directory.Exists(path)) return path;
            }
        }
        return null;
    }

    /// <summary>逐字段比对两份属性，返回第一个差异的描述；完全一致返回 null。</summary>
    private static string DiffStats(ResolvedShipStats a, ResolvedShipStats b)
    {
        var d = new List<string>();
        void Num(string name, float x, float y)
        {
            if (Math.Abs(x - y) > 1e-4f) d.Add(name + " " + x.ToString("0.####") + "≠" + y.ToString("0.####"));
        }

        Num("hp", a.MaxHull, b.MaxHull);
        Num("maxSpeed", a.MaxSpeedKps, b.MaxSpeedKps);
        Num("gunDamage", a.GunDamage, b.GunDamage);
        Num("gunRange", a.GunRangeKm, b.GunRangeKm);
        Num("shellVelocity", a.ShellVelocityKps, b.ShellVelocityKps);
        Num("reload", a.ReloadSeconds, b.ReloadSeconds);
        Num("accuracy", a.Accuracy01, b.Accuracy01);
        Num("hullRadius", a.HullRadiusKm, b.HullRadiusKm);
        Num("maxSpread", a.MaxSpreadDeg, b.MaxSpreadDeg);

        Num("thrust", a.Maneuver.MaxThrustKmS2, b.Maneuver.MaxThrustKmS2);
        Num("yawRate", a.Maneuver.YawRateDps, b.Maneuver.YawRateDps);
        Num("pitchRate", a.Maneuver.PitchRateDps, b.Maneuver.PitchRateDps);
        Num("rollRate", a.Maneuver.RollRateDps, b.Maneuver.RollRateDps);
        Num("yawAccel", a.Maneuver.YawAccelDps2, b.Maneuver.YawAccelDps2);
        Num("pitchAccel", a.Maneuver.PitchAccelDps2, b.Maneuver.PitchAccelDps2);
        Num("rollAccel", a.Maneuver.RollAccelDps2, b.Maneuver.RollAccelDps2);

        Num("powerCapacity", a.Power.Capacity, b.Power.Capacity);
        Num("powerRegen", a.Power.RegenPerSec, b.Power.RegenPerSec);
        Num("propulsionDrain", a.Power.PropulsionDrainPerSec, b.Power.PropulsionDrainPerSec);
        Num("turnDrain", a.Power.TurnDrainPerSec, b.Power.TurnDrainPerSec);
        Num("weaponDrain", a.Power.WeaponDrainPerShot, b.Power.WeaponDrainPerShot);
        Num("restart", a.Power.RestartFraction, b.Power.RestartFraction);

        Num("beamDr", a.Armor.BeamDr, b.Armor.BeamDr);
        Num("kineticDr", a.Armor.KineticDr, b.Armor.KineticDr);

        Num("frontDr", a.Shield.FrontDr, b.Shield.FrontDr);
        Num("sideDr", a.Shield.SideDr, b.Shield.SideDr);
        Num("rearDr", a.Shield.RearDr, b.Shield.RearDr);
        Num("turnLoss", a.Shield.TurnLossFactor, b.Shield.TurnLossFactor);
        Num("regenDelay", a.Shield.RegenDelaySeconds, b.Shield.RegenDelaySeconds);
        Num("bufferRegen", a.Shield.RegenPerSec, b.Shield.RegenPerSec);
        Num("drainPerDamage", a.Shield.DrainPerDamage, b.Shield.DrainPerDamage);
        Num("recoverFraction", a.Shield.RecoverFraction, b.Shield.RecoverFraction);

        Num("threshold", a.Overload.Threshold, b.Overload.Threshold);
        Num("window", a.Overload.WindowSeconds, b.Overload.WindowSeconds);
        Num("bufferCapacity", a.Overload.BufferCapacity, b.Overload.BufferCapacity);
        Num("breakSeconds", a.Overload.BreakSeconds, b.Overload.BreakSeconds);

        // 炮座表必须逐座比：镜像漏改一门炮的射界或伤害，战斗里只会表现为「某一边偶尔打不出弹」，
        // 光看总伤害是发现不了的。
        int ta = a.Turrets != null ? a.Turrets.Length : 0;
        int tb = b.Turrets != null ? b.Turrets.Length : 0;
        if (ta != tb) d.Add("炮座数 " + ta + "≠" + tb);
        for (int i = 0; i < ta && i < tb; i++)
        {
            var x = a.Turrets[i];
            var y = b.Turrets[i];
            string p = "turret[" + i + "]";
            if (x.Id != y.Id) d.Add(p + ".id " + x.Id + "≠" + y.Id);
            Num(p + ".right", x.MountRightKm, y.MountRightKm);
            Num(p + ".up", x.MountUpKm, y.MountUpKm);
            Num(p + ".fwd", x.MountForwardKm, y.MountForwardKm);
            Num(p + ".yawCenter", x.YawCenterDeg, y.YawCenterDeg);
            Num(p + ".yawHalfArc", x.YawHalfArcDeg, y.YawHalfArcDeg);
            Num(p + ".pitchMin", x.PitchMinDeg, y.PitchMinDeg);
            Num(p + ".pitchMax", x.PitchMaxDeg, y.PitchMaxDeg);
            Num(p + ".reload", x.ReloadSeconds, y.ReloadSeconds);
            Num(p + ".damage", x.Damage, y.Damage);
            Num(p + ".velocity", x.ShellVelocityKps, y.ShellVelocityKps);
            Num(p + ".range", x.MaxRangeKm, y.MaxRangeKm);
            Num(p + ".chargeSeconds", x.ChargeSeconds, y.ChargeSeconds);
            if (x.Kind != y.Kind) d.Add(p + ".weaponKind " + x.Kind + "≠" + y.Kind);
            if (x.Channel != y.Channel) d.Add(p + ".channel " + x.Channel + "≠" + y.Channel);
            if (x.Platform != y.Platform) d.Add(p + ".platform " + x.Platform + "≠" + y.Platform);
            if (x.MountPort != y.MountPort) d.Add(p + ".mountPort " + x.MountPort + "≠" + y.MountPort);
            if (x.Role != y.Role) d.Add(p + ".role " + x.Role + "≠" + y.Role);
            Num(p + ".guidedFlightKm", x.GuidedFlightKm, y.GuidedFlightKm);
            Num(p + ".homingRangeKm", x.HomingRangeKm, y.HomingRangeKm);
            Num(p + ".heatMark", x.HeatMarkStrength01, y.HeatMarkStrength01);
        }

        return d.Count == 0 ? null : string.Join(", ", d);
    }

    private static void TestCombatLaunchInterface()
    {
        // 1. 旧入口兼容：默认 DestroyAll / Normal，且仍交给运行时。
        {
            GameServices s; CampaignFacade f; s = Build(out f);
            var spec = f.LaunchBattle(new[] { new EntityId("enemy.legacy.compat") });
            Check("旧启动入口默认 DestroyAll / Normal",
                spec.Objective != null && spec.Objective.Mode == BattleMode.DestroyAll &&
                spec.Objective.Kind == "DestroyAll" && spec.Difficulty != null &&
                spec.Difficulty.Kind == BattleDifficulty.Normal,
                (spec.Objective != null ? spec.Objective.Mode.ToString() : "null") + "/" +
                (spec.Difficulty != null ? spec.Difficulty.Kind.ToString() : "null"));
            Check("旧启动入口通过校验并交给运行时",
                ReferenceEquals(s.Combat.Spec, spec) && BattleRules.ValidateSpec(spec).Success);
        }

        // 2. 装备升级等级/类型：升级服务 → 门面 → BattleStartSpec → 战斗运行时。
        {
            GameServices s; CampaignFacade f; s = Build(out f);
            s.EquipmentUpgrades = new FakeEquipmentUpgradeService(new BuiltinEquipmentUpgradeSource().Get());
            var fleet = f.ReadFleet();
            var shipId = fleet.Ships[0].ShipId;
            var upgrade = f.UpgradeEquipment(shipId, "hull");
            var levels = s.EquipmentUpgrades.ReadLevels(shipId);
            Check("升级服务可按舰读取全部装备维度", levels != null && levels.Length == 9 &&
                Array.Exists(levels, r => r.DimensionId == "hull" && r.Level == 1) &&
                Array.Exists(levels, r => r.DimensionId == "control" && r.Level == 0),
                levels == null ? "null" : levels.Length.ToString());

            var spec = f.LaunchBattle(new BattleLaunchRequest
            {
                EnemyShipIds = new[] { new EntityId("enemy.equip") }
            });
            FleetEntry ally = null;
            foreach (var a in spec.Allies) if (a.ShipId == shipId) ally = a;
            bool hasHull = false, hasZero = false;
            if (ally != null && ally.Equipment != null)
                foreach (var eq in ally.Equipment)
                {
                    if (eq == null) continue;
                    if (eq.SlotId == "hull" && eq.TypeId == "hull" && eq.Level == 1) hasHull = true;
                    if (eq.SlotId == "control" && eq.TypeId == "control" && eq.Level == 0) hasZero = true;
                }
            Check("我方装备升级等级/类型进入战斗输入",
                upgrade.Success && ally != null && ally.Equipment != null &&
                ally.Equipment.Length == 9 && hasHull && hasZero,
                "upgrade=" + upgrade.Success + " equip=" +
                (ally != null && ally.Equipment != null ? ally.Equipment.Length : -1));
            Check("战斗运行时收到我方装备数据",
                s.Combat.Spec == spec && Array.Exists(s.Combat.Spec.Allies,
                    a => a.ShipId == shipId && a.Equipment != null &&
                        Array.Exists(a.Equipment, eq => eq.SlotId == "hull" &&
                            eq.TypeId == "hull" && eq.Level == 1)));
        }

        // 3. Escort + 航线 + 难度 + 敌舰装备/血量全链路。
        {
            GameServices s; CampaignFacade f; s = Build(out f);
            var allyId = f.ReadFleet().Ships[0].ShipId;
            var enemyId = new EntityId("enemy.escort.target");
            var request = new BattleLaunchRequest
            {
                Enemies = new[]
                {
                    new EnemyLaunchSpec
                    {
                        ShipId = enemyId,
                        DefinitionId = "ship.a_patrol",
                        SquadIndex = 0,
                        Spawn = new SpawnPoint(10f, 20f, 520f, 180f, 0f, 0f),
                        MaxHull = 777f,
                        MaxSpeedKps = 25f,
                        Equipment = new[]
                        {
                            new EquipmentSpec { SlotId = "mainGun", TypeId = "weapon.kinetic", Level = 3 },
                            new EquipmentSpec { SlotId = "hull", TypeId = "armor.plating", Level = 2 }
                        }
                    },
                    new EnemyLaunchSpec
                    {
                        ShipId = new EntityId("enemy.escort.target.2"),
                        DefinitionId = "ship.a_patrol",
                        SquadIndex = 1
                    }
                },
                Mode = BattleMode.Escort,
                ObjectiveTargetId = allyId,
                Route = new BattleRoute
                {
                    RouteId = "route.border",
                    Waypoints = new[]
                    {
                        new Vec3(0f, 0f, 0f), new Vec3(0f, 0f, 150f), new Vec3(80f, 0f, 300f)
                    },
                    ArrivalRadiusKm = 12f
                },
                TimeLimitSeconds = 420f,
                Difficulty = BattleDifficultyProfile.For(BattleDifficulty.Elite),
                EnemyEquipment = new[]
                {
                    new EquipmentSpec { SlotId = "sensor", TypeId = "sensor.optics", Level = 1 }
                },
                MissionId = "mission.launch.test",
                AsteroidCount = 12,
                RandomSeed = 12345
            };
            var spec = f.LaunchBattle(request);
            var r = s.Combat.Spec;
            Check("护送模式/目标/航线进入战斗层",
                r == spec && r.Objective != null && r.Objective.Mode == BattleMode.Escort &&
                r.Objective.Kind == "Escort" && r.Objective.TargetId == allyId &&
                r.Objective.TimeLimitSeconds == 420f && r.Objective.Route != null &&
                r.Objective.Route.RouteId == "route.border" &&
                r.Objective.Route.Waypoints.Length == 3 &&
                r.Objective.Route.ArrivalRadiusKm == 12f &&
                r.Objective.Route.Waypoints[2].X == 80f && r.Objective.Route.Waypoints[2].Z == 300f,
                "mode=" + (r.Objective != null ? r.Objective.Mode.ToString() : "null"));
            Check("难度与战场参数进入战斗层",
                r.Difficulty != null && r.Difficulty.Kind == BattleDifficulty.Elite &&
                Math.Abs(r.Difficulty.EnemyHullMultiplier - 1.35f) < 1e-4f &&
                Math.Abs(r.Difficulty.EnemyDamageMultiplier - 1.3f) < 1e-4f &&
                Math.Abs(r.Difficulty.RewardMultiplier - 1.5f) < 1e-4f &&
                r.MissionId == "mission.launch.test" && r.AsteroidCount == 12 && r.RandomSeed == 12345,
                "difficulty=" + (r.Difficulty != null ? r.Difficulty.Kind.ToString() : "null") +
                " mission=" + r.MissionId);
            var enemy0 = r.Enemies[0];
            var enemy1 = r.Enemies[1];
            Check("敌舰血量/装备参数进入战斗层",
                enemy0.ShipId == enemyId && enemy0.Stats.MaxHull == 777f &&
                enemy0.Stats.MaxSpeedKps == 25f && enemy0.SquadIndex == 0 &&
                enemy0.Spawn.X == 10f && enemy0.Spawn.Y == 20f && enemy0.Spawn.Z == 520f &&
                enemy0.Equipment.Length == 2 &&
                enemy0.Equipment[0].SlotId == "mainGun" &&
                enemy0.Equipment[0].TypeId == "weapon.kinetic" && enemy0.Equipment[0].Level == 3 &&
                enemy0.Equipment[1].TypeId == "armor.plating" && enemy0.Equipment[1].Level == 2 &&
                enemy1.Equipment.Length == 1 && enemy1.Equipment[0].SlotId == "sensor" &&
                enemy1.Equipment[0].Level == 1,
                "hull=" + enemy0.Stats.MaxHull + " eq=" + enemy0.Equipment.Length);

            // 请求对象事后修改不得污染已交给战斗层的快照。
            request.Route.Waypoints[2] = new Vec3(999f, 0f, 999f);
            request.Enemies[0].Equipment[0].Level = 9;
            Check("航线/装备与请求对象隔离",
                r.Objective.Route.Waypoints[2].X == 80f && r.Enemies[0].Equipment[0].Level == 3);
        }

        // 4. 新模式合法/非法校验。
        {
            GameServices s; CampaignFacade f; s = Build(out f);
            var allyId = f.ReadFleet().Ships[0].ShipId;
            var route = new BattleRoute
            {
                RouteId = "r", Waypoints = new[] { new Vec3(0f, 0f, 0f), new Vec3(0f, 0f, 100f) },
                ArrivalRadiusKm = 10f
            };
            var intercept = f.LaunchBattle(new BattleLaunchRequest
            {
                Enemies = new[] { new EnemyLaunchSpec { ShipId = new EntityId("enemy.target"), MaxHull = 500f } },
                Mode = BattleMode.Intercept,
                ObjectiveTargetId = new EntityId("enemy.target"),
                TimeLimitSeconds = 120f
            });
            Check("Intercept 模式通过校验并进入战斗层",
                s.Combat.Spec == intercept && intercept.Objective.Mode == BattleMode.Intercept &&
                intercept.Objective.Kind == "Intercept" &&
                intercept.Objective.TargetId == new EntityId("enemy.target"),
                "mode=" + intercept.Objective.Mode);
            var survive = f.LaunchBattle(new BattleLaunchRequest
            {
                Mode = BattleMode.Survive, TimeLimitSeconds = 90f
            });
            Check("Survive 模式通过校验并进入战斗层",
                s.Combat.Spec == survive && survive.Objective.Mode == BattleMode.Survive &&
                survive.Objective.Kind == "Survive" && survive.Objective.TimeLimitSeconds == 90f,
                "mode=" + survive.Objective.Mode);
            var breakthrough = f.LaunchBattle(new BattleLaunchRequest
            {
                Mode = BattleMode.Breakthrough, ObjectiveTargetId = allyId, Route = route
            });
            Check("Breakthrough 模式通过校验并进入战斗层",
                s.Combat.Spec == breakthrough && breakthrough.Objective.Mode == BattleMode.Breakthrough &&
                breakthrough.Objective.TargetId == allyId,
                "mode=" + breakthrough.Objective.Mode);

            string err = ErrorOf(() => f.LaunchBattle(new BattleLaunchRequest
            { Mode = BattleMode.Escort, ObjectiveTargetId = allyId }));
            Check("护送缺航线被拒", err != null && err.Contains("MISSING_ROUTE"), err ?? "no-error");
            err = ErrorOf(() => f.LaunchBattle(new BattleLaunchRequest
            {
                Enemies = new[] { new EnemyLaunchSpec { ShipId = new EntityId("enemy.e"), MaxHull = 100f } },
                Mode = BattleMode.Escort, ObjectiveTargetId = new EntityId("enemy.e"), Route = route
            }));
            Check("护送目标不是友军被拒", err != null && err.Contains("OBJECTIVE_TARGET_NOT_ALLY"),
                err ?? "no-error");
            err = ErrorOf(() => f.LaunchBattle(new BattleLaunchRequest
            {
                Mode = BattleMode.Breakthrough, ObjectiveTargetId = allyId,
                Route = new BattleRoute
                {
                    Waypoints = new[] { new Vec3(0f, 0f, 0f), new Vec3(5000f, 0f, 0f) }
                }
            }));
            Check("航线越界被拒", err != null && err.Contains("ROUTE_OUT_OF_BOUNDS"), err ?? "no-error");
            err = ErrorOf(() => f.LaunchBattle(new BattleLaunchRequest
            {
                Mode = BattleMode.Intercept, ObjectiveTargetId = allyId, TimeLimitSeconds = 60f
            }));
            Check("截击目标不是敌军被拒", err != null && err.Contains("OBJECTIVE_TARGET_NOT_ENEMY"),
                err ?? "no-error");
            err = ErrorOf(() => f.LaunchBattle(new BattleLaunchRequest
            { Mode = BattleMode.Survive, TimeLimitSeconds = 0f }));
            Check("Survive 缺时限被拒", err != null && err.Contains("MISSING_TIME_LIMIT"), err ?? "no-error");
        }

        // 5. 契约级校验：Mode/Kind 冲突、难度、装备。
        {
            GameServices s; CampaignFacade f; s = Build(out f);
            var spec = f.LaunchBattle(new[] { new EntityId("enemy.bad.base") });
            var mismatch = new BattleStartSpec
            {
                BattleId = new EntityId("battle.mismatch"), Allies = spec.Allies, Enemies = spec.Enemies,
                Objective = new BattleObjective
                { Kind = "Survive", Mode = BattleMode.DestroyAll, TimeLimitSeconds = 60f },
                BattlefieldRadiusKm = 700f, FixedStep = 1f / 30f
            };
            var mismatchCheck = BattleRules.ValidateSpec(mismatch);
            Check("Mode 与 Kind 冲突被拒",
                !mismatchCheck.Success && mismatchCheck.Error.Code == "OBJECTIVE_MODE_MISMATCH",
                mismatchCheck.Error.Code);
            var badDifficulty = new BattleStartSpec
            {
                BattleId = new EntityId("battle.difficulty"), Allies = spec.Allies, Enemies = spec.Enemies,
                Objective = new BattleObjective { Mode = BattleMode.DestroyAll },
                Difficulty = new BattleDifficultyProfile { Kind = (BattleDifficulty)99 },
                BattlefieldRadiusKm = 700f, FixedStep = 1f / 30f
            };
            var badDifficultyCheck = BattleRules.ValidateSpec(badDifficulty);
            Check("非法难度类型被拒",
                !badDifficultyCheck.Success && badDifficultyCheck.Error.Code == "BAD_DIFFICULTY",
                badDifficultyCheck.Error.Code);
            var badMultiplier = new BattleStartSpec
            {
                BattleId = new EntityId("battle.multiplier"), Allies = spec.Allies, Enemies = spec.Enemies,
                Objective = new BattleObjective { Mode = BattleMode.DestroyAll },
                Difficulty = new BattleDifficultyProfile { EnemyHullMultiplier = 0f },
                BattlefieldRadiusKm = 700f, FixedStep = 1f / 30f
            };
            var badMultiplierCheck = BattleRules.ValidateSpec(badMultiplier);
            Check("非正难度倍率被拒",
                !badMultiplierCheck.Success && badMultiplierCheck.Error.Code == "BAD_DIFFICULTY_MULTIPLIER",
                badMultiplierCheck.Error.Code);

            var legacyAllyId = spec.Allies[0].ShipId;
            var legacyProtect = new BattleStartSpec
            {
                BattleId = new EntityId("battle.legacy.protect"), Allies = spec.Allies, Enemies = spec.Enemies,
                Objective = new BattleObjective { Kind = "ProtectTarget", TargetId = legacyAllyId },
                BattlefieldRadiusKm = 700f, FixedStep = 1f / 30f
            };
            Check("旧 ProtectTarget 无航线仍兼容", BattleRules.ValidateSpec(legacyProtect).Success,
                BattleRules.ValidateSpec(legacyProtect).Error.Code);
            var legacySurvive = new BattleStartSpec
            {
                BattleId = new EntityId("battle.legacy.survive"), Allies = spec.Allies, Enemies = spec.Enemies,
                Objective = new BattleObjective { Kind = "Survive" },
                BattlefieldRadiusKm = 700f, FixedStep = 1f / 30f
            };
            Check("旧 Survive 省略时限仍兼容", BattleRules.ValidateSpec(legacySurvive).Success,
                BattleRules.ValidateSpec(legacySurvive).Error.Code);

            string err = ErrorOf(() => f.LaunchBattle(new BattleLaunchRequest
            {
                Enemies = new[]
                {
                    new EnemyLaunchSpec
                    {
                        ShipId = new EntityId("enemy.bad.eq"), MaxHull = 100f,
                        Equipment = new[]
                        {
                            new EquipmentSpec { SlotId = "hull", TypeId = "armor", Level = -1 }
                        }
                    }
                }
            }));
            Check("非法装备等级被拒", err != null && err.Contains("BAD_EQUIPMENT_LEVEL"), err ?? "no-error");
            err = ErrorOf(() => f.LaunchBattle(new BattleLaunchRequest
            {
                Enemies = new[]
                {
                    new EnemyLaunchSpec
                    {
                        ShipId = new EntityId("enemy.dup.eq"), MaxHull = 100f,
                        Equipment = new[]
                        {
                            new EquipmentSpec { SlotId = "hull", TypeId = "armor", Level = 1 },
                            new EquipmentSpec { SlotId = "hull", TypeId = "armor", Level = 2 }
                        }
                    }
                }
            }));
            Check("重复装备被拒", err != null && err.Contains("DUPLICATE_EQUIPMENT"), err ?? "no-error");
            err = ErrorOf(() => f.LaunchBattle(new BattleLaunchRequest
            {
                Enemies = new[] { new EnemyLaunchSpec { ShipId = new EntityId("enemy.bad.hp"), MaxHull = -5f } }
            }));
            Check("非法敌舰血量参数被拒", err != null && err.Contains("敌舰最大血量非法"), err ?? "no-error");
        }

        // 6. 真实战斗运行时也接受扩展后的输入并保留字段。
        {
            GameServices s; CampaignFacade f; s = Build(out f);
            s.Combat = new CombatRuntime();
            var enemyId = new EntityId("enemy.real.runtime");
            var spec = f.LaunchBattle(new BattleLaunchRequest
            {
                Enemies = new[] { new EnemyLaunchSpec { ShipId = enemyId, MaxHull = 640f } },
                Mode = BattleMode.Intercept, ObjectiveTargetId = enemyId, TimeLimitSeconds = 180f,
                Difficulty = BattleDifficultyProfile.For(BattleDifficulty.Hard)
            });
            var rt = (CombatRuntime)s.Combat;
            Check("真实战斗运行时接收扩展输入",
                rt.Spec == spec && rt.Spec.Objective.Mode == BattleMode.Intercept &&
                rt.Spec.Difficulty.Kind == BattleDifficulty.Hard &&
                rt.Spec.Enemies[0].Stats.MaxHull == 640f &&
                rt.ReadSnapshot() != null,
                "mode=" + rt.Spec.Objective.Mode + " hull=" + rt.Spec.Enemies[0].Stats.MaxHull);
        }
    }

    private static void TestEquipmentAndCollection()
    {
        string shipsDir = FindContentShipsDir();
        if (shipsDir == null) return;
        string root = Directory.GetParent(shipsDir).FullName;

        var definition = new JsonEquipmentUpgradeSource(root).Get();
        Check("装备升级配置可读取", definition.Id == "equipment.upgrades" && definition.Dimensions.Length == 9 &&
            Array.Exists(definition.Dimensions, d => d.Id == "hull" && d.MaxLevel == 3) &&
            Array.Exists(definition.Dimensions, d => d.Id == "reload" && d.Effect == "reload") &&
            Array.Exists(definition.Dimensions, d => d.Id == "range" && d.Effect == "range") &&
            Array.Exists(definition.Dimensions, d => d.Id == "accuracy" && d.Effect == "accuracy") &&
            Array.Exists(definition.Dimensions, d => d.Id == "armor" && d.Effect == "armor") &&
            Array.Exists(definition.Dimensions, d => d.Id == "shield" && d.Effect == "shield") &&
            Array.Exists(definition.Dimensions, d => d.Id == "engine" && d.FlagshipOnly) &&
            Array.Exists(definition.Dimensions, d => d.Id == "control" && d.FlagshipOnly),
            definition.Dimensions.Length.ToString());

        var boot = GameBootstrap.Create(true, root);
        Check("Bootstrap 注入装备与采集服务", boot.ReadEquipment() != null && boot.ReadCollection() != null);

        GameServices s;
        CampaignFacade f;
        s = Build(out f);
        s.EquipmentUpgrades = new FakeEquipmentUpgradeService(new BuiltinEquipmentUpgradeSource().Get());
        s.Collection = new FakeCollectionService();

        var fleet = f.ReadFleet();
        Check("装备页有可改装舰船", fleet != null && fleet.Ships != null && fleet.Ships.Length > 0);
        var shipId = fleet.Ships[0].ShipId;

        int creditsBefore = Credits(s);
        int alloyBefore = Alloy(s);
        var upgrade = f.UpgradeEquipment(shipId, "hull");
        Check("升级真实扣两种资源", upgrade.Success &&
            Credits(s) == creditsBefore - 40 && Alloy(s) == alloyBefore - 20,
            "credits " + creditsBefore + "→" + Credits(s) + ", alloy " + alloyBefore + "→" + Alloy(s));

        int hullLevel = -1;
        foreach (var row in f.ReadEquipment().Ships[0].Upgrades)
            if (row.DimensionId == "hull") hullLevel = row.Level;
        Check("升级等级写入视图", hullLevel == 1, "level=" + hullLevel);

        int creditsAfter = Credits(s), alloyAfter = Alloy(s);
        var bad = f.UpgradeEquipment(shipId, "not_a_dimension");
        Check("非法升级维度不扣款", !bad.Success && Credits(s) == creditsAfter && Alloy(s) == alloyAfter,
            bad.Error.Code);

        var collection = f.ReadCollection();
        Check("采集视图初始每周期一次", collection != null &&
            collection.RemainingSessions == 1 && collection.MaxSessionsPerCycle == 1 &&
            collection.AlloyPerOre == 20 && collection.CanCollect && !collection.InSession);

        int alloyBeforeMining = Alloy(s);
        var noSession = f.CollectAlloy();
        Check("未进入矿洞时矿石不入账", !noSession.Success &&
            noSession.Error.Code == "COLLECTION_NO_SESSION" && Alloy(s) == alloyBeforeMining,
            noSession.Error.Code);

        var begin = f.BeginMining();
        Check("每周期可进入矿洞一次", begin.Success &&
            f.ReadCollection().RemainingSessions == 0 && f.ReadCollection().InSession &&
            !f.ReadCollection().CanCollect, begin.Error.Code);

        int alloyBeforeCollect = Alloy(s);
        var collect = f.CollectAlloy();
        Check("洞内每块矿石都入账且不扣次数", collect.Success &&
            Alloy(s) == alloyBeforeCollect + 20 && f.ReadCollection().RemainingSessions == 0,
            "alloy=" + Alloy(s));

        int alloyBeforeMany = Alloy(s);
        for (int i = 0; i < 7; i++) f.CollectAlloy();
        Check("取消单周期 3 块矿石上限", Alloy(s) == alloyBeforeMany + 7 * 20 &&
            f.ReadCollection().InSession, "alloy=" + Alloy(s));

        int alloySession = Alloy(s);
        var again = f.BeginMining();
        Check("同周期不能重复进入矿洞", !again.Success &&
            again.Error.Code == "COLLECTION_SESSION_ACTIVE" &&
            Alloy(s) == alloySession, again.Error.Code);

        var ended = f.EndMining();
        Check("离开矿洞结束当前会话", ended.Success &&
            !f.ReadCollection().InSession && !f.ReadCollection().CanCollect);
        var afterEnd = f.CollectAlloy();
        Check("离开矿洞后不能再入账", !afterEnd.Success &&
            afterEnd.Error.Code == "COLLECTION_NO_SESSION" && Alloy(s) == alloySession,
            afterEnd.Error.Code);

        var resetSpec = f.LaunchBattle(new[] { new EntityId("enemy.collection.reset") });
        FinishBattle(s, f, resetSpec.BattleId);
        var settledReset = f.SettleBattle(resetSpec.BattleId);
        Check("战斗结算重置矿洞次数", settledReset.Success &&
            f.ReadCollection().RemainingSessions == 1 && f.ReadCollection().CanCollect &&
            !f.ReadCollection().InSession, settledReset.Error.Code);
    }

    private static GameServices BuildEquipmentServices(UpgradeDefinition definition, bool demoSquads)
    {
        var ships = ShipCatalog.Builtin;
        return new GameServices
        {
            Navigation = new StarPawn.Navigation.Domain.FakeNavigationService(new EntityId("sys.kaila")),
            Fleet = new FakeFleetService(demoSquads, 5),
            Economy = new FakeEconomyService(false),
            Progression = new StarPawn.Progression.Domain.FakeProgressionService(),
            Relations = new StarPawn.Relations.Domain.FakeRelationsService(),
            Narrative = new StarPawn.Narrative.Domain.FakeNarrativeRuntime(),
            Combat = new CombatRuntime(),
            Ships = ships,
            SkillUnits = SkillUnitCatalog.Builtin(ships),
            Countermeasures = CountermeasureCatalog.Builtin,
            Advisor = new StarPawn.Officer.Domain.RuleBasedOfficer(),
            EquipmentUpgrades = new FakeEquipmentUpgradeService(definition),
            SkillTree = new FakeSkillTreeService(new BuiltinSkillTreeSource().Get()),
            Shop = new FakeShopService(new BuiltinShopSource().Get())
        };
    }

    private static int UpgradeLevelOf(ShipUpgradeView ship, string dimensionId)
    {
        if (ship == null || ship.Upgrades == null) return -1;
        foreach (var row in ship.Upgrades)
            if (row != null && row.DimensionId == dimensionId) return row.Level;
        return -1;
    }

    private static int SkillNodeLevel(SkillTreeView tree, string nodeId)
    {
        if (tree == null || tree.Nodes == null) return -1;
        foreach (var node in tree.Nodes)
            if (node != null && node.Id == nodeId) return node.Level;
        return -1;
    }

    private static void TestEquipmentUpgradeRework()
    {
        string shipsDir = FindContentShipsDir();
        if (shipsDir == null) return;
        string root = Directory.GetParent(shipsDir).FullName;
        var disk = new JsonEquipmentUpgradeSource(root).Get();
        var builtin = new BuiltinEquipmentUpgradeSource().Get();

        bool same = disk.Dimensions.Length == builtin.Dimensions.Length &&
            disk.Dimensions.Length == 9;
        for (int i = 0; same && i < disk.Dimensions.Length; i++)
        {
            var a = disk.Dimensions[i];
            var b = builtin.Dimensions[i];
            same = a.Id == b.Id && a.Name == b.Name && a.Description == b.Description &&
                a.MaxLevel == b.MaxLevel && a.MaxLevel == 3 &&
                Math.Abs(a.PercentPerLevel - b.PercentPerLevel) < 1e-5f &&
                a.Effect == b.Effect && a.IconId == b.IconId &&
                a.FlagshipOnly == b.FlagshipOnly &&
                a.Costs.Length == b.Costs.Length &&
                Array.TrueForAll(a.Costs, c => c.Alloy > 0 && c.Credits > 0);
            for (int j = 0; same && j < a.Costs.Length; j++)
                same = a.Costs[j].Alloy == b.Costs[j].Alloy && a.Costs[j].Credits == b.Costs[j].Credits;
        }
        Check("装备升级配置：9项满级3级且内置镜像与JSON一致", same);

        var services = BuildEquipmentServices(builtin, true);
        var facade = new CampaignFacade(services);
        services.Economy.Grant(new ResourceAmount { Kind = ResourceKind.Credits, Amount = 5000 }, "测试");
        services.Economy.Grant(new ResourceAmount { Kind = ResourceKind.Alloy, Amount = 5000 }, "测试");

        var view = facade.ReadEquipment();
        int flagCount = 0, escortCount = 0;
        bool rowsOk = true;
        ShipUpgradeView flagSeed = null;
        foreach (var target in view.Ships)
        {
            if (target == null || target.IsGroup || target.MemberCount != 1) { rowsOk = false; continue; }
            if (target.AssignedRole == StarPawn.Fleet.Contracts.SquadRole.Flagship)
            {
                flagCount++;
                if (target.Upgrades.Length != 9) rowsOk = false;
                if (target.SquadIndex == 0) flagSeed = target;
            }
            else
            {
                escortCount++;
                rowsOk = false;
            }
        }
        Check("武器库只列出4艘主舰（护航舰强化已并入技能树）",
            view.Ships.Length == 4 && flagCount == 4 && escortCount == 0 && rowsOk &&
            flagSeed != null && flagSeed.Upgrades.Length == 9,
            "total=" + view.Ships.Length + " flags=" + flagCount + " escorts=" + escortCount +
            " rowsOk=" + rowsOk);

        // 装备强化：满级为 3 级，且提升上限不会恢复已损失的生命。
        var flagId = new EntityId("ship.flag.001");
        services.Fleet.ApplyBattleDamage(new[]
        {
            new ShipDamageReport { ShipId = flagId, IsLost = false, HullAfter01 = 0.5f }
        });
        int firstCredits = Credits(services), firstAlloy = Alloy(services);
        var firstHull = facade.UpgradeEquipment(flagId, "hull");
        Check("升级真实扣两种资源", firstHull.Success &&
            Credits(services) == firstCredits - 40 && Alloy(services) == firstAlloy - 20,
            "credits " + firstCredits + "→" + Credits(services) + ", alloy " + firstAlloy + "→" + Alloy(services));
        bool restHullOk = true;
        for (int i = 0; i < 2; i++)
            if (!facade.UpgradeEquipment(flagId, "hull").Success) restHullOk = false;
        int cMax = Credits(services), aMax = Alloy(services);
        var fourthHull = facade.UpgradeEquipment(flagId, "hull");
        Check("每项满级为3级且再升级被拒",
            restHullOk && !fourthHull.Success && fourthHull.Error.Code == "UPGRADE_MAX_LEVEL" &&
            Credits(services) == cMax && Alloy(services) == aMax, fourthHull.Error.Code);

        var repairFlag = Array.Find(facade.ReadRepairView().Ships, x => x.ShipId.Equals(flagId));
        Check("装备强化提高血量上限且不恢复已损失生命",
            repairFlag != null && repairFlag.MaxHull == 992 && repairFlag.CurrentHull == 400 &&
            repairFlag.MissingHull == 592 && repairFlag.AlloyCost == 30,
            repairFlag == null ? "no-view" : "max=" + repairFlag.MaxHull +
            " cur=" + repairFlag.CurrentHull + " missing=" + repairFlag.MissingHull +
            " cost=" + repairFlag.AlloyCost);

        // 护航舰强化并入技能树：逐舰升级入口关闭，护航分支同时作用于全部护航舰。
        var escortId = new EntityId("ship.esc.001");
        var siblingId = new EntityId("ship.esc.ring.0.1");
        int cDeny = Credits(services), aDeny = Alloy(services);
        var escortDenied = facade.UpgradeEquipment(escortId, "engine");
        var escortHullDenied = facade.UpgradeEquipment(escortId, "hull");
        Check("护航舰不再逐舰升级，提示前往技能树",
            !escortDenied.Success && escortDenied.Error.Code == "UPGRADE_ESCORT_VIA_SKILL_TREE" &&
            !escortHullDenied.Success && escortHullDenied.Error.Code == "UPGRADE_ESCORT_VIA_SKILL_TREE" &&
            Credits(services) == cDeny && Alloy(services) == aDeny, escortDenied.Error.Code);

        services.Economy.Grant(new ResourceAmount { Kind = ResourceKind.SkillPoints, Amount = 30 }, "测试");
        bool escortTree = facade.UpgradeSkillNode("tree.command_core").Success &&
            facade.UpgradeSkillNode("tree.escort_wing").Success &&
            facade.UpgradeSkillNode("tree.escort_secondary").Success &&
            facade.UpgradeSkillNode("tree.escort_main").Success &&
            facade.UpgradeSkillNode("tree.escort_armor").Success;
        Check("护航分支节点可学习（主炮 / 副炮 / 装甲）", escortTree);

        // 已击毁舰船：保留在仓库中但不可升级、维修、出击。
        var deadId = new EntityId("ship.esc.ring.0.2");
        services.Fleet.ApplyBattleDamage(new[]
        {
            new ShipDamageReport { ShipId = deadId, IsLost = true, HullAfter01 = 0f }
        });
        int cDead = Credits(services), aDead = Alloy(services);
        var deadUpgrade = facade.UpgradeEquipment(deadId, "hull");
        var deadRepair = facade.RepairShip(deadId);
        var preBattle = facade.ReadPreBattleView();
        var deadOption = Array.Find(preBattle.Ships, s => s.ShipId.Equals(deadId));
        Check("已击毁舰保留在仓库但不可升级/维修/出击",
            !deadUpgrade.Success && deadUpgrade.Error.Code == "SHIP_DESTROYED" &&
            !deadRepair.Success && deadRepair.Error.Code == "SHIP_DESTROYED" &&
            Credits(services) == cDead && Alloy(services) == aDead &&
            deadOption != null && deadOption.IsDestroyed && !deadOption.CanDeploy && !deadOption.Selected &&
            deadOption.StatusText == "已击毁",
            "upgrade=" + deadUpgrade.Error.Code + " repair=" + deadRepair.Error.Code +
            " option=" + (deadOption == null ? "null" : deadOption.StatusText));

        var spec = facade.LaunchBattle(new BattleLaunchRequest
        {
            EnemyShipIds = new[] { new EntityId("enemy.rework.hull") }
        });
        FleetEntry flagEntry = null, escortEntry = null, siblingEntry = null;
        bool deadLaunched = false;
        foreach (var ally in spec.Allies)
        {
            if (ally.ShipId == flagId) flagEntry = ally;
            if (ally.ShipId == escortId) escortEntry = ally;
            if (ally.ShipId == siblingId) siblingEntry = ally;
            if (ally.ShipId == deadId) deadLaunched = true;
        }
        Check("战斗输入携带真实升级后的血量上限与未恢复的当前血量",
            flagEntry != null && Math.Abs(flagEntry.Stats.MaxHull - 992f) < 0.01f &&
            Math.Abs(flagEntry.InheritedHull01 - 400f / 992f) < 1e-4f,
            flagEntry == null ? "no-flag" : "max=" + flagEntry.Stats.MaxHull +
            " inherited=" + flagEntry.InheritedHull01);

        var destroyerBase = ShipCatalog.Builtin.Get("ship.d_destroyer");
        // 护航编队 +5%、护航主炮 +10%（只吃主炮）、护航副炮 +12%（只吃副炮），
        // 且同一套增益同时作用于同型的所有护航舰。
        float escortGeneral = 1.05f * 1.05f; // 联合作战核心 + 护航编队
        float escortMain = escortGeneral * 1.10f;
        float escortSecondary = escortGeneral * 1.12f;
        bool escortsScaled = escortEntry != null && siblingEntry != null && !deadLaunched &&
            Math.Abs(escortEntry.Stats.MaxHull - destroyerBase.MaxHull) < 0.05f &&
            Math.Abs(escortEntry.Stats.Turrets[0].Damage - destroyerBase.Turrets[0].Damage * escortMain) < 0.01f &&
            Math.Abs(escortEntry.Stats.Turrets[1].Damage - destroyerBase.Turrets[1].Damage * escortMain) < 0.01f &&
            Math.Abs(escortEntry.Stats.Turrets[2].Damage - destroyerBase.Turrets[2].Damage * escortSecondary) < 0.01f &&
            Math.Abs(siblingEntry.Stats.MaxHull - destroyerBase.MaxHull) < 0.05f &&
            Math.Abs(siblingEntry.Stats.Turrets[0].Damage - destroyerBase.Turrets[0].Damage * escortMain) < 0.01f &&
            Math.Abs(siblingEntry.Stats.Turrets[2].Damage - destroyerBase.Turrets[2].Damage * escortSecondary) < 0.01f;
        Check("护航分支增益同时作用于同型护航舰并进入战斗输入",
            escortsScaled && !deadLaunched,
            "escort=" + (escortEntry == null ? "null" :
                "hull=" + escortEntry.Stats.MaxHull + " dmg=" + escortEntry.Stats.Turrets[0].Damage) +
            " sibling=" + (siblingEntry == null ? "null" : siblingEntry.Stats.MaxHull.ToString()) +
            " deadLaunched=" + deadLaunched);

        var snap0 = services.Combat.ReadSnapshot();
        ShipSnapshot flagSnap = null, escortSnap = null;
        foreach (var sn in snap0.Ships)
        {
            if (sn.ShipId == flagId) flagSnap = sn;
            if (sn.ShipId == escortId) escortSnap = sn;
        }
        Check("真实战斗运行时使用升级后的最大血量并保持当前血量",
            flagSnap != null && Math.Abs(flagSnap.MaxHull - 992f) < 0.05f &&
            Math.Abs(flagSnap.Hull - 400f) < 0.1f &&
            escortSnap != null && Math.Abs(escortSnap.MaxHull - destroyerBase.MaxHull * 2.5f) < 0.1f,
            flagSnap == null ? "no-ship" : "hull=" + flagSnap.Hull + "/" + flagSnap.MaxHull +
            " escortMax=" + (escortSnap == null ? -1f : escortSnap.MaxHull));

        // 全部 9 个维度：每项满级后都真实改写战斗属性；主舰专属项不影响其他主舰。
        var powerServices = BuildEquipmentServices(builtin, true);
        var powerFacade = new CampaignFacade(powerServices);
        powerServices.Economy.Grant(new ResourceAmount { Kind = ResourceKind.Credits, Amount = 5000 }, "测试");
        powerServices.Economy.Grant(new ResourceAmount { Kind = ResourceKind.Alloy, Amount = 5000 }, "测试");
        bool powerOk = true;
        string[] allDims = { "hull", "mainGun", "reload", "range", "accuracy", "armor", "shield", "engine", "control" };
        for (int i = 0; i < 3; i++)
            foreach (var dim in allDims)
                if (!powerFacade.UpgradeEquipment(flagId, dim).Success) powerOk = false;
        var powerSpec = powerFacade.LaunchBattle(new BattleLaunchRequest
        {
            EnemyShipIds = new[] { new EntityId("enemy.rework.power") }
        });
        FleetEntry powerFlag = null, otherFlag = null;
        foreach (var ally in powerSpec.Allies)
        {
            if (ally.ShipId == flagId) powerFlag = ally;
            if (ally.ShipId == new EntityId("ship.flag.demo.1")) otherFlag = ally;
        }
        var cruiser = ShipCatalog.Builtin.Get("ship.g_cruiser");
        var powerTurret = cruiser.Turrets[0];
        bool allStatEffects = powerOk && powerFlag != null &&
            Math.Abs(powerFlag.Stats.MaxHull - cruiser.MaxHull * 1.24f) < 0.05f &&
            Math.Abs(powerFlag.Stats.MaxSpeedKps - cruiser.MaxSpeedKps * 1.15f) < 0.01f &&
            Math.Abs(powerFlag.Stats.GunDamage - cruiser.GunDamage * 1.18f) < 0.01f &&
            Math.Abs(powerFlag.Stats.ReloadSeconds - cruiser.ReloadSeconds * 0.85f) < 0.001f &&
            Math.Abs(powerFlag.Stats.GunRangeKm - cruiser.GunRangeKm * 1.15f) < 0.01f &&
            Math.Abs(powerFlag.Stats.Turrets[0].Damage - powerTurret.Damage * 1.18f) < 0.01f &&
            Math.Abs(powerFlag.Stats.Turrets[0].ReloadSeconds - powerTurret.ReloadSeconds * 0.85f) < 0.001f &&
            Math.Abs(powerFlag.Stats.Turrets[0].MaxRangeKm - powerTurret.MaxRangeKm * 1.15f) < 0.01f &&
            Math.Abs(powerFlag.Stats.Accuracy01 - Math.Min(0.99f, cruiser.Accuracy01 + 0.06f)) < 0.001f &&
            Math.Abs(powerFlag.Stats.Armor.BeamDr - Math.Min(0.95f, cruiser.Armor.BeamDr + 0.09f)) < 0.001f &&
            Math.Abs(powerFlag.Stats.Armor.KineticDr - Math.Min(0.95f, cruiser.Armor.KineticDr + 0.09f)) < 0.001f &&
            Math.Abs(powerFlag.Stats.Shield.FrontDr - Math.Min(0.95f, cruiser.Shield.FrontDr + 0.09f)) < 0.001f &&
            Math.Abs(powerFlag.SkillCooldownMultiplier - 0.76f) < 0.001f;
        Check("9项武器库升级全部真实进入战斗属性",
            allStatEffects,
            powerFlag == null ? "no-flag" :
                "hull=" + powerFlag.Stats.MaxHull + " speed=" + powerFlag.Stats.MaxSpeedKps +
                " dmg=" + powerFlag.Stats.GunDamage + " reload=" + powerFlag.Stats.ReloadSeconds +
                " range=" + powerFlag.Stats.GunRangeKm + " acc=" + powerFlag.Stats.Accuracy01 +
                " armor=" + powerFlag.Stats.Armor.BeamDr + " shield=" + powerFlag.Stats.Shield.FrontDr +
                " cd=" + powerFlag.SkillCooldownMultiplier);

        Check("舰队改装只作用于被升级的舰船",
            powerFlag != null && otherFlag != null &&
            Math.Abs(otherFlag.Stats.MaxSpeedKps - destroyerBase.MaxSpeedKps) < 1e-4f &&
            Math.Abs(otherFlag.Stats.Turrets[0].Damage - destroyerBase.Turrets[0].Damage) < 0.01f &&
            Math.Abs(otherFlag.Stats.Turrets[0].ReloadSeconds - destroyerBase.Turrets[0].ReloadSeconds) < 1e-4f &&
            Math.Abs(otherFlag.SkillCooldownMultiplier - 1f) < 0.001f,
            otherFlag == null ? "no-other" :
                "otherSpeed=" + otherFlag.Stats.MaxSpeedKps +
                " otherDmg=" + otherFlag.Stats.Turrets[0].Damage +
                " otherCd=" + otherFlag.SkillCooldownMultiplier);

        var powerSnap = powerServices.Combat.ReadSnapshot();
        ShipSnapshot powerFlagSnap = null;
        foreach (var sn in powerSnap.Ships)
            if (sn.ShipId == flagId) powerFlagSnap = sn;
        Check("真实战斗运行时应用技能冷却倍率",
            powerOk && powerFlag != null && powerFlagSnap != null &&
            Math.Abs(powerFlagSnap.MaxHull - cruiser.MaxHull * 1.24f) < 0.05f &&
            Math.Abs(powerFlagSnap.MaxSpeedKps - cruiser.MaxSpeedKps * 1.15f) < 0.01f,
            powerFlag == null ? "no-flag" : "maxHull=" + (powerFlagSnap == null ? -1f : powerFlagSnap.MaxHull));

        var deploy = powerServices.Combat.Submit(new DeploySkillUnitCommand
        {
            ShipId = flagId,
            DefinitionId = "skill.marker_wingman",
            TargetX = 0f, TargetY = 0f, TargetZ = 325f
        });
        powerServices.Combat.Step();
        var skillSnap = powerServices.Combat.ReadSnapshot();
        bool markerFound = false, otherMarkerFound = false;
        float markerCooldown = -1f, otherMarkerCooldown = -1f;
        var otherMarkerOwner = new EntityId("ship.flag.demo.3");
        foreach (var skill in skillSnap.ShipSkills)
        {
            if (skill.DefinitionId != "skill.marker_wingman") continue;
            if (skill.OwnerShipId == flagId) { markerFound = true; markerCooldown = skill.CooldownSeconds; }
            if (skill.OwnerShipId == otherMarkerOwner)
            { otherMarkerFound = true; otherMarkerCooldown = skill.CooldownSeconds; }
        }
        Check("控制系统升级真正缩短战斗层技能冷却",
            deploy.Success && markerFound && Math.Abs(markerCooldown - 20f * 0.76f) < 0.01f &&
            otherMarkerFound && Math.Abs(otherMarkerCooldown - 20f) < 0.01f,
            "deploy=" + deploy.Error.Code + " cd=" + markerCooldown.ToString("0.00") +
            " other=" + otherMarkerCooldown.ToString("0.00"));

        string flareId = null;
        float flareBaseCd = 0f;
        foreach (var def in powerServices.Countermeasures.All)
            if (def != null && def.Kind == CountermeasureKind.HeatFlare)
            { flareId = def.Id; flareBaseCd = def.CooldownSeconds; break; }
        bool cmFound = false;
        float cmCooldown = -1f;
        foreach (var skill in skillSnap.ShipSkills)
            if (skill.OwnerShipId == flagId && flareId != null && skill.DefinitionId == flareId)
            { cmFound = true; cmCooldown = skill.CooldownSeconds; break; }
        Check("控制系统升级同步缩短对抗措施冷却",
            flareId != null && cmFound && Math.Abs(cmCooldown - flareBaseCd * 0.76f) < 0.01f,
            "id=" + (flareId ?? "null") + " cd=" + cmCooldown.ToString("0.00"));

        // 回归：主舰1满推 → 切到主舰2 → 切回主舰1，推进档位仍在。
        var throttleFacade = GameBootstrap.Create(true, root, demoSquads: true, escortCount: 5);
        throttleFacade.LaunchBattle(new[] { new EntityId("enemy.throttle") });
        var input = new BattleInputController();
        var inputFlags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        typeof(BattleInputController).GetField("_facade", inputFlags).SetValue(input, throttleFacade);
        input.Tick(throttleFacade, throttleFacade.ReadBattleSnapshot());
        throttleFacade.StepBattle();
        var cycleThrust = typeof(BattleInputController).GetMethod("CycleThrust", inputFlags);
        for (int i = 0; i < 3; i++) cycleThrust.Invoke(input, null);
        input.Tick(throttleFacade, throttleFacade.ReadBattleSnapshot());
        throttleFacade.StepBattle();
        ShipSnapshot flag1 = null;
        ShipSnapshot flag2 = null;
        foreach (var sn in throttleFacade.ReadBattleSnapshot().Ships)
        {
            if (sn.ShipId == new EntityId("ship.flag.001")) flag1 = sn;
            if (sn.ShipId == new EntityId("ship.flag.demo.1")) flag2 = sn;
        }
        bool firstThrust = flag1 != null && Math.Abs(flag1.ThrustSetpoint - 1f) < 1e-4f;
        input.SelectSquad(1);
        input.Tick(throttleFacade, throttleFacade.ReadBattleSnapshot());
        throttleFacade.StepBattle();
        bool secondZero = Math.Abs(input.ThrustSetpoint) < 1e-4f;
        ShipSnapshot flag1WhileOn2 = null;
        foreach (var sn in throttleFacade.ReadBattleSnapshot().Ships)
            if (sn.ShipId == new EntityId("ship.flag.001")) flag1WhileOn2 = sn;
        bool keptWhileAway = flag1WhileOn2 != null && Math.Abs(flag1WhileOn2.ThrustSetpoint - 1f) < 1e-4f;
        input.SelectSquad(0);
        input.Tick(throttleFacade, throttleFacade.ReadBattleSnapshot());
        throttleFacade.StepBattle();
        ShipSnapshot flag1Back = null;
        foreach (var sn in throttleFacade.ReadBattleSnapshot().Ships)
            if (sn.ShipId == new EntityId("ship.flag.001")) flag1Back = sn;
        Check("切换主舰视角后原有推进状态保持",
            firstThrust && secondZero && keptWhileAway && flag1Back != null &&
            Math.Abs(input.ThrustSetpoint - 1f) < 1e-4f &&
            Math.Abs(flag1Back.ThrustSetpoint - 1f) < 1e-4f,
            "first=" + firstThrust + " away=" + keptWhileAway +
            " back=" + (flag1Back == null ? -1f : flag1Back.ThrustSetpoint) +
            " local=" + input.ThrustSetpoint);
    }

    private static void TestShopAndEscortStorage()
    {
        var definition = new BuiltinEquipmentUpgradeSource().Get();

        // 商店后端：余额足够时扣两种资源、写入仓库一艘护航舰。
        var services = BuildEquipmentServices(definition, false);
        var facade = new CampaignFacade(services);
        services.Economy.Grant(new ResourceAmount { Kind = ResourceKind.Credits, Amount = 1000 }, "测试");
        services.Economy.Grant(new ResourceAmount { Kind = ResourceKind.Alloy, Amount = 200 }, "测试");
        var shop0 = facade.ReadShop();
        int c0 = Credits(services), a0 = Alloy(services);
        int shipsBefore = services.Fleet.Read().Ships.Length;
        var buy = facade.BuyShopItem("shop.d_destroyer");
        var fleetAfterBuy = services.Fleet.Read();
        var boughtShip = Array.Find(fleetAfterBuy.Ships, s => !s.ShipId.Equals(new EntityId("ship.flag.001")) &&
            !s.ShipId.Equals(new EntityId("ship.esc.001")));
        Check("商店购买：校验通过后扣信用点与合金并写入仓库护航舰",
            shop0 != null && buy.Success &&
            Credits(services) == c0 - 300 && Alloy(services) == a0 - 60 &&
            fleetAfterBuy.Ships.Length == shipsBefore + 1 && boughtShip != null &&
            boughtShip.AssignedRole == StarPawn.Fleet.Contracts.SquadRole.Escort &&
            boughtShip.IsInFleet && boughtShip.Readiness == ShipReadiness.Ready &&
            facade.ReadEquipment().EscortStorageUsed == 2 &&
            facade.ReadShop().EscortStorageUsed == 2,
            buy.Error.Code + " ships=" + fleetAfterBuy.Ships.Length +
            " credits=" + Credits(services) + " alloy=" + Alloy(services));

        // 信用点不足：拒绝且不扣任何资源、不新增舰船。
        int cDrain = Credits(services);
        services.Economy.Pay(new ResourceAmount { Kind = ResourceKind.Credits, Amount = cDrain }, "测试");
        int aPoor = Alloy(services);
        int countPoor = services.Fleet.Read().Ships.Length;
        var poor = facade.BuyShopItem("shop.a_patrol");
        var poorView = facade.ReadShop();
        var poorItem = Array.Find(poorView.Items, i => i.Id == "shop.a_patrol");
        Check("商店余额不足：拒绝购买且不扣合金、不增加舰船",
            !poor.Success && poor.Error.Code == "SHOP_CREDITS_INSUFFICIENT" &&
            Alloy(services) == aPoor && services.Fleet.Read().Ships.Length == countPoor &&
            poorItem != null && !poorItem.CanBuy && !string.IsNullOrEmpty(poorItem.Reason),
            poor.Error.Code + " reason=" + (poorItem == null ? "null" : poorItem.Reason));

        // 仓储上限：演示舰队 20 艘护航舰恰好达到基础容量 20，购买应被拒。
        var fullServices = BuildEquipmentServices(definition, true);
        var fullFacade = new CampaignFacade(fullServices);
        fullServices.Economy.Grant(new ResourceAmount { Kind = ResourceKind.Credits, Amount = 5000 }, "测试");
        fullServices.Economy.Grant(new ResourceAmount { Kind = ResourceKind.Alloy, Amount = 5000 }, "测试");
        var fullShop = fullFacade.ReadShop();
        int cFull = Credits(fullServices), aFull = Alloy(fullServices);
        int shipsFull = fullServices.Fleet.Read().Ships.Length;
        var fullBuy = fullFacade.BuyShopItem("shop.d_destroyer");
        Check("护航仓储满额时拒绝购买且不扣资源",
            fullShop != null && fullShop.EscortStorageUsed == 20 &&
            fullShop.EscortStorageCapacity == FleetRules.BaseEscortStorageCapacity &&
            fullShop.EscortStorageCapacity == 20 && !fullBuy.Success &&
            fullBuy.Error.Code == "SHOP_STORAGE_FULL" &&
            Credits(fullServices) == cFull && Alloy(fullServices) == aFull &&
            fullServices.Fleet.Read().Ships.Length == shipsFull,
            fullBuy.Error.Code + " used=" + (fullShop == null ? -1 : fullShop.EscortStorageUsed) +
            "/" + (fullShop == null ? -1 : fullShop.EscortStorageCapacity));

        // 学习「护航仓储」一级：容量 +5，原先被拒的购买随后成功。
        fullServices.Economy.Grant(new ResourceAmount { Kind = ResourceKind.SkillPoints, Amount = 10 }, "测试");
        bool storageTree = fullFacade.UpgradeSkillNode("tree.command_core").Success &&
            fullFacade.UpgradeSkillNode("tree.escort_wing").Success &&
            fullFacade.UpgradeSkillNode("tree.escort_storage").Success;
        var expandedShop = fullFacade.ReadShop();
        var expandedBuy = fullFacade.BuyShopItem("shop.d_destroyer");
        Check("技能树「护航仓储」提升仓库护航舰上限后商店可购买",
            storageTree && expandedShop != null &&
            expandedShop.EscortStorageCapacity == 25 &&
            expandedShop.EscortStorageUsed == 20 &&
            expandedBuy.Success &&
            fullFacade.ReadShop().EscortStorageUsed == 21 &&
            fullServices.Fleet.Read().Ships.Length == shipsFull + 1,
            expandedBuy.Error.Code + " cap=" + (expandedShop == null ? -1 : expandedShop.EscortStorageCapacity));
    }

    private static void TestPreBattleFleetFormation()
    {
        var definition = new BuiltinEquipmentUpgradeSource().Get();
        Check("舰队编成上限与战斗层分队上限一致",
            FleetRules.MaxSquads == BattleRules.MaxSquads);

        var poolServices = BuildEquipmentServices(definition, true);
        var poolFacade = new CampaignFacade(poolServices);
        var original = poolFacade.ReadPreBattleView();
        var initialAssignments = new System.Collections.Generic.Dictionary<EntityId, int>();
        foreach (var ship in original.Ships) initialAssignments.Add(ship.ShipId, ship.SquadIndex);
        var plan = new EscortPlan(original);
        int total = plan.Total;
        Check("编队格拒绝超过单队上限或库存的输入",
            plan.Allocate(new[] { 16, 0, 0, 0 }) == null && plan.Allocate(new[] { 15, 15, 15, 15 }) == null);
        bool cleared = poolFacade.ApplyFormation(plan.Allocate(new int[4])).Success;
        plan = new EscortPlan(poolFacade.ReadPreBattleView());
        Check("全部清空保留舰册，储备舰不随主舰出击", cleared && total > 0 && plan.Reserve == total &&
            plan.ActiveFlags == plan.ActiveShips && poolServices.Fleet.Read().Ships.Length == original.Ships.Length);
        var flagshipIds = new System.Collections.Generic.List<EntityId> { plan.Flags[0].ShipId, plan.Flags[1].ShipId };
        var partial = poolFacade.ReadPreBattleView(flagshipIds.ToArray());
        partial.MaxShips = 7;
        plan = new EscortPlan(partial);
        var balanced = plan.Balanced();
        Check("两支出战舰队平分五个护航位", balanced[0] == 3 && balanced[1] == 2 &&
            balanced[2] == 0 && balanced[3] == 0 && poolFacade.ApplyFormation(plan.Allocate(balanced)).Success);
        partial = poolFacade.ReadPreBattleView(flagshipIds.ToArray());
        partial.MaxShips = 5;
        plan = new EscortPlan(partial);
        var deployment = plan.Deployment(flagshipIds);
        Check("实际出击受携带上限约束且舰船不重复", deployment.Length == 5 &&
            new System.Collections.Generic.HashSet<EntityId>(deployment).Count == 5 && plan.Reserve == total - 5);
        var invalid = new System.Collections.Generic.Dictionary<EntityId,int> {
            [flagshipIds[0]] = 1, [new EntityId("ship.esc.001")] = 2 };
        Check("批量编成失败无部分写入", !poolFacade.ApplyFormation(invalid).Success &&
            new EscortPlan(poolFacade.ReadPreBattleView()).Reserve == total - 5);
        Check("恢复编成逐舰还原原始舰队", poolFacade.ApplyFormation(initialAssignments).Success &&
            Array.TrueForAll(poolFacade.ReadPreBattleView().Ships, o => initialAssignments[o.ShipId] == o.SquadIndex));

        // 演示舰队：护航舰可以在舰队之间自由调动，主舰调往已占用舰队时两舰互换。
        var demo = BuildEquipmentServices(definition, true);
        var demoFacade = new CampaignFacade(demo);
        var escortId = new EntityId("ship.esc.001");
        var movedEscort = demoFacade.AssignShipSquad(escortId, 1);
        var escortOption = Array.Find(demoFacade.ReadPreBattleView().Ships,
            s => s.ShipId.Equals(escortId));
        Check("舰队编成：护航舰可调入另一支舰队",
            movedEscort.Success && escortOption != null && escortOption.SquadIndex == 1,
            movedEscort.Error.Code + " squad=" + (escortOption == null ? -1 : escortOption.SquadIndex));

        var flag1 = new EntityId("ship.flag.demo.1");
        var flag2 = new EntityId("ship.flag.demo.2");
        var swap = demoFacade.AssignShipSquad(flag1, 2);
        var swapped1 = Array.Find(demoFacade.ReadPreBattleView().Ships, s => s.ShipId.Equals(flag1));
        var swapped2 = Array.Find(demoFacade.ReadPreBattleView().Ships, s => s.ShipId.Equals(flag2));
        Check("舰队编成：主舰调入已有主舰的舰队时互换位置",
            swap.Success && swapped1 != null && swapped2 != null &&
            swapped1.SquadIndex == 2 && swapped2.SquadIndex == 1,
            swap.Error.Code + " f1=" + (swapped1 == null ? -1 : swapped1.SquadIndex) +
            " f2=" + (swapped2 == null ? -1 : swapped2.SquadIndex));

        var deadEscort = new EntityId("ship.esc.ring.2.1");
        demo.Fleet.ApplyBattleDamage(new[]
        {
            new ShipDamageReport { ShipId = deadEscort, IsLost = true, HullAfter01 = 0f }
        });
        var deadMove = demoFacade.AssignShipSquad(deadEscort, 0);
        var badSquad = demoFacade.AssignShipSquad(flag1, StarPawn.Fleet.Contracts.FleetRules.MaxSquads);
        Check("舰队编成：已击毁舰与越界舰队编号被拒",
            !deadMove.Success && deadMove.Error.Code == "SHIP_DESTROYED" &&
            !badSquad.Success && badSquad.Error.Code == "BAD_SQUAD",
            deadMove.Error.Code + "/" + badSquad.Error.Code);

        // 每支舰队最多 15 艘护航舰：演示舰队里把其他舰队的护航舰不断调入 0 号舰队，超限后拒绝。
        var capServices = BuildEquipmentServices(definition, true);
        var capFacade = new CampaignFacade(capServices);
        int movedIn = 0, rejected = 0;
        foreach (var ship in capServices.Fleet.Read().Ships)
        {
            if (ship == null || ship.AssignedRole != StarPawn.Fleet.Contracts.SquadRole.Escort) continue;
            if (ship.SquadIndex == 0) continue;
            var r = capFacade.AssignShipSquad(ship.ShipId, 0);
            if (r.Success) movedIn++;
            else if (r.Error.Code == "SQUAD_ESCORT_FULL") rejected++;
        }
        Check("舰队编成：单支舰队护航舰达到 15 艘后拒绝继续调入",
            movedIn == 10 && rejected == 5, "moved=" + movedIn + " rejected=" + rejected);

        // 自动开火是舰队级开关：非 0 号分队的护航舰同样按开关出战。
        var afServices = BuildEquipmentServices(definition, true);
        var afFacade = new CampaignFacade(afServices);
        var afSpec = afFacade.LaunchBattle(new BattleLaunchRequest
        {
            EnemyShipIds = new[] { new EntityId("enemy.formation.autofire") },
            AllyShipIds = new[]
            {
                new EntityId("ship.flag.demo.1"), new EntityId("ship.esc.demo.1")
            },
            MaxAllyShips = 6, MaxAllyFlagships = 2
        });
        FleetEntry afEscort = null;
        foreach (var ally in afSpec.Allies)
            if (ally.ShipId == new EntityId("ship.esc.demo.1")) afEscort = ally;
        Check("舰队编成：任意分队的护航舰都继承舰队自动开火开关",
            afEscort != null && afEscort.AutoFire,
            afEscort == null ? "no-escort" : "autoFire=" + afEscort.AutoFire);

        // 没有主舰的舰队：其中的护航舰不可出击，调入主舰或跟随到有主舰的舰队后恢复可出击。
        var services = BuildEquipmentServices(definition, false);
        var facade = new CampaignFacade(services);
        var flagshipId = new EntityId("ship.flag.001");
        var loneEscortId = new EntityId("ship.esc.001");
        var flagMove = facade.AssignShipSquad(flagshipId, 1);
        var orphanView = facade.ReadPreBattleView();
        var orphan = Array.Find(orphanView.Ships, s => s.ShipId.Equals(loneEscortId));
        Check("舰队编成：主舰调走后原舰队的护航舰标记为需主舰且不再出击",
            flagMove.Success && orphan != null && !orphan.CanDeploy &&
            orphan.StatusText == "需主舰" && orphan.Reason == "所在舰队未配置主舰" &&
            !orphan.Selected,
            "can=" + (orphan == null ? false : orphan.CanDeploy) +
            " status=" + (orphan == null ? "null" : orphan.StatusText));

        var escortMove = facade.AssignShipSquad(loneEscortId, 1);
        var pairedView = facade.ReadPreBattleView();
        var pairedEscort = Array.Find(pairedView.Ships, s => s.ShipId.Equals(loneEscortId));
        var paired = facade.LaunchBattle(new BattleLaunchRequest
        {
            EnemyShipIds = new[] { new EntityId("enemy.formation.paired") },
            MaxAllyShips = 6, MaxAllyFlagships = 2
        });
        Check("舰队编成：护航舰调入有主舰的舰队后恢复可出击并进入战斗",
            escortMove.Success && pairedEscort != null && pairedEscort.CanDeploy &&
            pairedEscort.Selected && paired.Allies.Length == 2,
            escortMove.Error.Code + " can=" + (pairedEscort == null ? false : pairedEscort.CanDeploy) +
            " allies=" + paired.Allies.Length);
    }

    private static void TestSkillTreeAndPreBattle()
    {
        string shipsDir = FindContentShipsDir();
        if (shipsDir == null) return;
        string root = Directory.GetParent(shipsDir).FullName;
        var diskTree = new JsonSkillTreeSource(root).Get();
        var builtinTree = new BuiltinSkillTreeSource().Get();

        bool sameTree = diskTree.Nodes.Length == builtinTree.Nodes.Length && diskTree.Nodes.Length == 21;
        for (int i = 0; sameTree && i < diskTree.Nodes.Length; i++)
        {
            var a = diskTree.Nodes[i];
            var b = builtinTree.Nodes[i];
            sameTree = a.Id == b.Id && a.Name == b.Name && a.Description == b.Description &&
                a.IconId == b.IconId && a.Branch == b.Branch && a.ParentId == b.ParentId &&
                a.Depth == b.Depth && a.MaxLevel == b.MaxLevel &&
                a.Effect == b.Effect &&
                a.Scope == b.Scope && a.TargetRole == b.TargetRole &&
                a.AmountPerLevel == b.AmountPerLevel &&
                Math.Abs(a.PercentPerLevel - b.PercentPerLevel) < 1e-5f &&
                a.Costs.Length == b.Costs.Length && a.Costs.Length >= a.MaxLevel;
            for (int j = 0; sameTree && j < a.Costs.Length; j++)
                sameTree = a.Costs[j] == b.Costs[j];
        }
        Check("技能树配置：21节点（含护航分支）且内置镜像与JSON一致", sameTree);

        var branches = new HashSet<string>();
        int rootCount = 0, depth1Count = 0, depth2Count = 0, depth3Count = 0;
        bool layered = true;
        foreach (var node in diskTree.Nodes)
        {
            branches.Add(node.Branch);
            if (node.Costs.Length < node.MaxLevel || node.Costs[0] <= 0) layered = false;
            if (node.Depth == 0) depth1Count += 0;
            if (node.Depth == 1) depth1Count++;
            if (node.Depth == 2) depth2Count++;
            if (node.Depth == 3) depth3Count++;
            if (node.Depth == 0)
            {
                rootCount++;
                if (!string.IsNullOrEmpty(node.ParentId) || node.Costs[0] != 1) layered = false;
            }
            else
            {
                SkillNodeDefinition parent = null;
                foreach (var candidate in diskTree.Nodes)
                    if (candidate.Id == node.ParentId) parent = candidate;
                if (parent == null || parent.Depth + 1 != node.Depth) layered = false;
            }
        }
        Check("技能树单根5分支、护航分支可多级学习",
            rootCount == 1 && branches.Count == 5 && depth1Count == 4 &&
            depth2Count == 10 && depth3Count == 6 && layered,
            "roots=" + rootCount + " branches=" + branches.Count + " layers=" +
            depth1Count + "/" + depth2Count + "/" + depth3Count + " layered=" + layered);

        var boot = GameBootstrap.Create(true, root);
        Check("Bootstrap 注入技能树与武器库服务",
            boot.ReadSkillTree() != null && boot.ReadSkillTree().Nodes.Length == 21 &&
            boot.ReadSkillTree().SkillPoints == 0 && boot.ReadEquipment() != null &&
            boot.ReadEquipment().SkillPoints == 0,
            "tree=" + (boot.ReadSkillTree() == null ? "null" : boot.ReadSkillTree().Nodes.Length.ToString()));

        // 技能树校验：一次性节点、未解锁/点数不足/未知节点都拒绝且不扣点。
        var services = BuildEquipmentServices(new BuiltinEquipmentUpgradeSource().Get(), true);
        services.SkillTree = new FakeSkillTreeService(builtinTree);
        var facade = new CampaignFacade(services);
        int sp0 = SkillPoints(services);
        var none = facade.UpgradeSkillNode("tree.command_core");
        Check("技能点不足时拒绝学习技能节点", sp0 == 0 && !none.Success &&
            none.Error.Code == "SKILL_POINTS_INSUFFICIENT" && SkillPoints(services) == 0,
            none.Error.Code);
        services.Economy.Grant(new ResourceAmount { Kind = ResourceKind.SkillPoints, Amount = 3 }, "测试");
        var locked = facade.UpgradeSkillNode("tree.reload");
        var unknown = facade.UpgradeSkillNode("tree.unknown");
        Check("前置未解锁或未知技能节点被拒且不扣点", !locked.Success &&
            locked.Error.Code == "SKILL_NODE_LOCKED" && !unknown.Success &&
            unknown.Error.Code == "SKILL_NODE_UNKNOWN" && SkillPoints(services) == 3 &&
            facade.ReadEquipment().SkillPoints == 3,
            locked.Error.Code + "/" + unknown.Error.Code);
        var upRoot = facade.UpgradeSkillNode("tree.command_core");
        var upRootAgain = facade.UpgradeSkillNode("tree.command_core");
        var upFire = facade.UpgradeSkillNode("tree.firepower");
        int spAfterFire = SkillPoints(services);
        var upReload = facade.UpgradeSkillNode("tree.reload");
        Check("技能节点只可学习一次，扣除点数且点数不足时整笔回滚",
            upRoot.Success && upRootAgain.Error.Code == "SKILL_NODE_MAX_LEVEL" &&
            upFire.Success && spAfterFire == 0 && !upReload.Success &&
            upReload.Error.Code == "SKILL_POINTS_INSUFFICIENT" && SkillPoints(services) == 0 &&
            SkillNodeLevel(facade.ReadSkillTree(), "tree.command_core") == 1 &&
            SkillNodeLevel(facade.ReadSkillTree(), "tree.firepower") == 1 &&
            SkillNodeLevel(facade.ReadSkillTree(), "tree.reload") == 0,
            "again=" + upRootAgain.Error.Code + " reload=" + upReload.Error.Code +
            " sp=" + SkillPoints(services));

        // 全技能树：21 个节点共消耗 69 点（原 49 点 + 护航分支 20 点），增益进入战斗属性。
        var bonusServices = BuildEquipmentServices(new BuiltinEquipmentUpgradeSource().Get(), true);
        bonusServices.SkillTree = new FakeSkillTreeService(builtinTree);
        var bonusFacade = new CampaignFacade(bonusServices);
        bonusServices.Economy.Grant(new ResourceAmount { Kind = ResourceKind.SkillPoints, Amount = 200 }, "测试");
        string[] allNodes =
        {
            "tree.command_core", "tree.firepower", "tree.hull", "tree.speed",
            "tree.reload", "tree.range", "tree.armor", "tree.shield",
            "tree.accuracy", "tree.cooldown", "tree.overcharge", "tree.precision",
            "tree.reactive", "tree.aegis", "tree.firecontrol", "tree.overclock",
            "tree.escort_wing", "tree.escort_secondary", "tree.escort_main",
            "tree.escort_armor", "tree.escort_storage"
        };
        bool maxOk = true;
        var maxLevelById = new Dictionary<string, int>();
        foreach (var def in builtinTree.Nodes) maxLevelById[def.Id] = def.MaxLevel;
        foreach (var nodeId in allNodes)
            for (int level = 0; level < maxLevelById[nodeId]; level++)
                if (!bonusFacade.UpgradeSkillNode(nodeId).Success) maxOk = false;
        var repeatNode = bonusFacade.UpgradeSkillNode("tree.command_core");
        var fullTree = bonusFacade.ReadSkillTree();
        bool allMax = true;
        foreach (var nodeId in allNodes)
            if (SkillNodeLevel(fullTree, nodeId) != maxLevelById[nodeId]) allMax = false;
        Check("技能树全部21个节点可学满并累计扣除69点",
            maxOk && allMax && repeatNode.Error.Code == "SKILL_NODE_MAX_LEVEL" &&
            SkillPoints(bonusServices) == 131 &&
            fullTree.SkillPoints == 131 && bonusFacade.ReadEquipment().SkillPoints == 131 &&
            bonusFacade.ReadEquipment().EscortStorageCapacity ==
                FleetRules.BaseEscortStorageCapacity + 15,
            "sp=" + SkillPoints(bonusServices) + " repeat=" + repeatNode.Error.Code);

        var bonusSpec = bonusFacade.LaunchBattle(new BattleLaunchRequest
        {
            EnemyShipIds = new[] { new EntityId("enemy.skilltree") }
        });
        var flagId = new EntityId("ship.flag.001");
        var escortId = new EntityId("ship.esc.001");
        FleetEntry bonusFlag = null, bonusEscort = null;
        foreach (var ally in bonusSpec.Allies)
        {
            if (ally.ShipId == flagId) bonusFlag = ally;
            if (ally.ShipId == escortId) bonusEscort = ally;
        }
        var cruiser = ShipCatalog.Builtin.Get("ship.g_cruiser");
        var destroyer = ShipCatalog.Builtin.Get("ship.d_destroyer");
        const float damageMul = 1.05f * 1.08f * 1.12f;
        const float reloadMul = 0.92f;
        const float rangeMul = 1.08f * 1.12f;
        const float hullMul = 1.08f;
        const float speedMul = 1.08f;
        const float cooldownMul = 0.92f * 0.90f;
        const float accAdd = 0.03f + 0.04f;
        const float armorAdd = 0.05f + 0.06f;
        const float shieldAdd = 0.05f + 0.06f;
        const float escortWingMul = 1.05f;
        const float escortMainMul = escortWingMul * 1.10f;
        const float escortSecondaryMul = escortWingMul * 1.12f;
        bool flagBonusOk = bonusFlag != null &&
            Math.Abs(bonusFlag.Stats.MaxHull - cruiser.MaxHull * hullMul) < 0.05f &&
            Math.Abs(bonusFlag.Stats.MaxSpeedKps - cruiser.MaxSpeedKps * speedMul) < 0.01f &&
            Math.Abs(bonusFlag.Stats.GunDamage - cruiser.GunDamage * damageMul) < 0.01f &&
            Math.Abs(bonusFlag.Stats.ReloadSeconds - cruiser.ReloadSeconds * reloadMul) < 0.001f &&
            Math.Abs(bonusFlag.Stats.GunRangeKm - cruiser.GunRangeKm * rangeMul) < 0.01f &&
            Math.Abs(bonusFlag.Stats.Accuracy01 - Math.Min(0.99f, cruiser.Accuracy01 + accAdd)) < 0.001f &&
            Math.Abs(bonusFlag.Stats.Armor.BeamDr - Math.Min(0.95f, cruiser.Armor.BeamDr + armorAdd)) < 0.001f &&
            Math.Abs(bonusFlag.Stats.Shield.RearDr - Math.Min(0.95f, cruiser.Shield.RearDr + shieldAdd)) < 0.001f &&
            Math.Abs(bonusFlag.SkillCooldownMultiplier - cooldownMul) < 0.001f;
        bool escortBonusOk = bonusEscort != null &&
            Math.Abs(bonusEscort.Stats.MaxHull - destroyer.MaxHull * hullMul) < 0.05f &&
            Math.Abs(bonusEscort.Stats.MaxSpeedKps - destroyer.MaxSpeedKps * speedMul) < 0.01f &&
            Math.Abs(bonusEscort.Stats.GunDamage - destroyer.GunDamage * damageMul * escortWingMul) < 0.01f &&
            Math.Abs(bonusEscort.Stats.ReloadSeconds - destroyer.ReloadSeconds * reloadMul) < 0.001f &&
            Math.Abs(bonusEscort.Stats.GunRangeKm - destroyer.GunRangeKm * rangeMul) < 0.01f &&
            Math.Abs(bonusEscort.Stats.Turrets[0].Damage -
                destroyer.Turrets[0].Damage * damageMul * escortMainMul) < 0.01f &&
            Math.Abs(bonusEscort.Stats.Turrets[2].Damage -
                destroyer.Turrets[2].Damage * damageMul * escortSecondaryMul) < 0.01f &&
            Math.Abs(bonusEscort.Stats.Turrets[0].MaxRangeKm - destroyer.Turrets[0].MaxRangeKm * rangeMul) < 0.01f &&
            Math.Abs(bonusEscort.Stats.Armor.BeamDr -
                Math.Min(0.95f, destroyer.Armor.BeamDr + armorAdd + 0.05f)) < 0.001f &&
            Math.Abs(bonusEscort.SkillCooldownMultiplier - cooldownMul) < 0.001f;
        Check("技能树舰队增益与护航分支分别作用于主舰与护航舰（主副炮分开）",
            flagBonusOk && escortBonusOk,
            "flag=" + flagBonusOk + " escort=" + escortBonusOk +
            (bonusFlag == null ? " no-flag" : " hull=" + bonusFlag.Stats.MaxHull + " spd=" + bonusFlag.Stats.MaxSpeedKps) +
            (bonusEscort == null ? " no-escort" : " escHull=" + bonusEscort.Stats.MaxHull));

        var bonusSnap = bonusServices.Combat.ReadSnapshot();
        ShipSnapshot bonusFlagSnap = null, bonusEscortSnap = null;
        bool cooldownSnapOk = false;
        foreach (var sn in bonusSnap.Ships)
        {
            if (sn.ShipId == flagId) bonusFlagSnap = sn;
            if (sn.ShipId == escortId) bonusEscortSnap = sn;
        }
        foreach (var skill in bonusSnap.ShipSkills)
            if (skill.OwnerShipId == escortId && skill.DefinitionId == "skill.wingman" &&
                Math.Abs(skill.CooldownSeconds - 20f * cooldownMul) < 0.01f)
                cooldownSnapOk = true;
        Check("技能树增益进入真实战斗运行时（含护航舰血量与全舰技能冷却）",
            bonusFlagSnap != null && bonusEscortSnap != null && cooldownSnapOk &&
            Math.Abs(bonusFlagSnap.MaxHull - cruiser.MaxHull * hullMul) < 0.05f &&
            Math.Abs(bonusEscortSnap.MaxHull - destroyer.MaxHull * hullMul * 2.5f) < 0.1f &&
            Math.Abs(bonusEscortSnap.MaxSpeedKps - destroyer.MaxSpeedKps * speedMul) < 0.01f,
            "flagHull=" + (bonusFlagSnap == null ? -1f : bonusFlagSnap.MaxHull) +
            " escortHull=" + (bonusEscortSnap == null ? -1f : bonusEscortSnap.MaxHull) +
            " cdOk=" + cooldownSnapOk);

        // 维修视图同样采用技能树血量增益（主舰 800×1.08，护航舰 300×2.5×1.08）。
        var bonusRepair = bonusFacade.ReadRepairView();
        var repairFlagBonus = Array.Find(bonusRepair.Ships, x => x.ShipId.Equals(flagId));
        var repairEscortBonus = Array.Find(bonusRepair.Ships, x => x.ShipId.Equals(escortId));
        Check("技能树血量增益同步到维修视图",
            repairFlagBonus != null && repairFlagBonus.MaxHull == 864 &&
            repairEscortBonus != null && repairEscortBonus.MaxHull == 810,
            "flag=" + (repairFlagBonus == null ? -1 : repairFlagBonus.MaxHull) +
            " escort=" + (repairEscortBonus == null ? -1 : repairEscortBonus.MaxHull));

        // 战前选舰：剧情战斗数据中的携带上限、默认预选与显式选择。
        var storyServices = BuildEquipmentServices(new JsonEquipmentUpgradeSource(root).Get(), true);
        storyServices.Narrative = new StarPawn.Narrative.Domain.DataDrivenNarrativeRuntime(
            new JsonStoryDefinitionSource(root).Get());
        storyServices.StarMaps = new JsonStarMapSource(root);
        storyServices.Battlefields = new JsonBattlefieldSource(root);
        storyServices.SkillTree = new FakeSkillTreeService(diskTree);
        storyServices.Rewards = new JsonMissionRewardSource(root);
        var storyFacade = new CampaignFacade(storyServices);
        storyFacade.StartCampaign();
        storyFacade.ChooseStoryOption(new StoryChoiceId("obey"));
        storyFacade.ChooseStoryOption(new StoryChoiceId("accept_sortie"));

        var pre = storyFacade.ReadPreBattleView();
        int pickedShips = 0, pickedFlagships = 0;
        bool pickedReady = true, pickedPaired = true;
        if (pre != null && pre.Ships != null)
            foreach (var option in pre.Ships)
            {
                if (option == null || !option.Selected) continue;
                pickedShips++;
                if (option.IsFlagship) pickedFlagships++;
                if (!option.CanDeploy) pickedReady = false;
                if (!option.IsFlagship)
                {
                    bool hasFlagship = false;
                    foreach (var flagship in pre.Ships)
                        if (flagship != null && flagship.Selected && flagship.IsFlagship &&
                            flagship.SquadIndex == option.SquadIndex) { hasFlagship = true; break; }
                    if (!hasFlagship) pickedPaired = false;
                }
            }
        Check("战前选舰视图读取剧情战斗携带上限并默认预选",
            pre != null && pre.MaxShips == 6 && pre.MaxFlagships == 2 &&
            pre.Ships != null && pre.Ships.Length == 24 &&
            pickedShips == 6 && pickedFlagships == 2 && pickedReady && pickedPaired,
            pre == null ? "null" : "max=" + pre.MaxShips + "/" + pre.MaxFlagships +
            " picked=" + pickedShips + "/" + pickedFlagships +
            " paired=" + pickedPaired + " total=" + (pre.Ships == null ? -1 : pre.Ships.Length));

        var chosen = new[]
        {
            new EntityId("ship.flag.001"), new EntityId("ship.esc.001"), new EntityId("ship.esc.ring.0.1")
        };
        var chosenView = storyFacade.ReadPreBattleView(chosen);
        int chosenSelected = 0, chosenFlagships = 0;
        if (chosenView != null && chosenView.Ships != null)
            foreach (var option in chosenView.Ships)
            {
                if (option == null || !option.Selected) continue;
                chosenSelected++;
                if (option.IsFlagship) chosenFlagships++;
            }
        Check("战前选舰按玩家已选舰船标记", chosenView != null &&
            chosenSelected == 3 && chosenFlagships == 1,
            "selected=" + chosenSelected + " flags=" + chosenFlagships);

        var invalidPick = new[]
        {
            new EntityId("ship.flag.001"), new EntityId("ship.esc.ring.1.1")
        };
        var invalidView = storyFacade.ReadPreBattleView(invalidPick);
        bool orphanEscortNotSelected = true, invalidFlagSelected = false;
        if (invalidView != null && invalidView.Ships != null)
            foreach (var option in invalidView.Ships)
            {
                if (option == null) continue;
                if (option.ShipId.Equals(new EntityId("ship.esc.ring.1.1")) && option.Selected)
                    orphanEscortNotSelected = false;
                if (option.ShipId.Equals(new EntityId("ship.flag.001")) && option.Selected)
                    invalidFlagSelected = true;
            }
        string orphanError = ErrorOf(() => storyFacade.LaunchBattle(new BattleLaunchRequest
        {
            EnemyShipIds = new[] { new EntityId("enemy.prebattle.orphan") },
            AllyShipIds = invalidPick, MaxAllyShips = 6, MaxAllyFlagships = 2
        }));
        Check("必须选择所属主舰才能选择护航舰（视图与开战都校验）",
            orphanEscortNotSelected && invalidFlagSelected &&
            orphanError != null && orphanError.Contains("主舰"),
            "notSelected=" + orphanEscortNotSelected + " flag=" + invalidFlagSelected +
            " err=" + (orphanError ?? "no-error"));

        var launch = storyFacade.LaunchBattle(new BattleLaunchRequest
        {
            EnemyShipIds = new[] { new EntityId("enemy.prebattle.selected") },
            AllyShipIds = chosen,
            MaxAllyShips = pre.MaxShips,
            MaxAllyFlagships = pre.MaxFlagships
        });
        var chosenSet = new HashSet<EntityId>(chosen);
        bool onlyChosen = true, denseOneSquad = true;
        foreach (var ally in launch.Allies)
        {
            if (!chosenSet.Contains(ally.ShipId)) onlyChosen = false;
            if (ally.SquadIndex != 0) denseOneSquad = false;
        }
        Check("战前选舰结果决定实际出战舰船、压缩分队编号并写入携带上限",
            launch.Allies.Length == 3 && onlyChosen && denseOneSquad &&
            launch.MaxAllyShips == 6 && launch.MaxAllyFlagships == 2 &&
            BattleRules.ValidateSpec(launch).Success,
            "allies=" + launch.Allies.Length + " dense=" + denseOneSquad +
            " max=" + launch.MaxAllyShips + "/" + launch.MaxAllyFlagships);

        var compactPick = new[]
        {
            new EntityId("ship.flag.demo.2"), new EntityId("ship.esc.demo.2"),
            new EntityId("ship.esc.ring.2.1")
        };
        var compactSpec = storyFacade.LaunchBattle(new BattleLaunchRequest
        {
            EnemyShipIds = new[] { new EntityId("enemy.prebattle.compact") },
            AllyShipIds = compactPick, MaxAllyShips = 6, MaxAllyFlagships = 2
        });
        bool compactDense = compactSpec.Allies.Length == 3;
        foreach (var ally in compactSpec.Allies)
            if (ally.SquadIndex != 0) compactDense = false;
        storyFacade.StepBattle();
        var keyInput = new BattleInputController();
        var inputFlags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        typeof(BattleInputController).GetField("_facade", inputFlags).SetValue(keyInput, storyFacade);
        keyInput.SelectSquad(0);
        keyInput.SelectSquad(1);
        Check("只选1艘主舰时压缩为分队1，数字键2不会切到空白视角",
            compactDense && keyInput.CurrentSquadIndex == 0 &&
            !string.IsNullOrEmpty(keyInput.LastCommandError) &&
            keyInput.LastCommandError.Contains("主舰"),
            "dense=" + compactDense + " squad=" + keyInput.CurrentSquadIndex +
            " err=" + (keyInput.LastCommandError ?? "null"));

        var autoLaunch = storyFacade.LaunchBattle(new BattleLaunchRequest
        {
            EnemyShipIds = new[] { new EntityId("enemy.prebattle.auto") },
            MaxAllyShips = pre.MaxShips,
            MaxAllyFlagships = pre.MaxFlagships
        });
        int autoFlagships = 0;
        var autoFlagSquads = new HashSet<int>();
        foreach (var ally in autoLaunch.Allies)
            if (ally.Role == CombatSquadRole.Flagship)
            {
                autoFlagships++;
                autoFlagSquads.Add(ally.SquadIndex);
            }
        bool autoDense = autoFlagSquads.Count == 2 &&
            autoFlagSquads.Contains(0) && autoFlagSquads.Contains(1);
        foreach (var ally in autoLaunch.Allies)
            if (ally.Role != CombatSquadRole.Flagship && !autoFlagSquads.Contains(ally.SquadIndex))
                autoDense = false;
        Check("未显式选舰时按携带上限自动出战（先主舰后护航并压缩分队）",
            autoLaunch.Allies.Length == 6 && autoFlagships == 2 && autoDense,
            "allies=" + autoLaunch.Allies.Length + " flags=" + autoFlagships +
            " dense=" + autoDense);

        var launchableIds = new List<EntityId>();
        foreach (var option in pre.Ships)
            if (option != null && option.CanDeploy) launchableIds.Add(option.ShipId);
        var seven = launchableIds.GetRange(0, 7).ToArray();
        string tooMany = ErrorOf(() => storyFacade.LaunchBattle(new BattleLaunchRequest
        {
            EnemyShipIds = new[] { new EntityId("enemy.prebattle.limit") },
            AllyShipIds = seven, MaxAllyShips = 6, MaxAllyFlagships = 2
        }));
        var threeFlagships = new[]
        {
            new EntityId("ship.flag.001"), new EntityId("ship.flag.demo.1"), new EntityId("ship.flag.demo.2")
        };
        string tooManyFlagships = ErrorOf(() => storyFacade.LaunchBattle(new BattleLaunchRequest
        {
            EnemyShipIds = new[] { new EntityId("enemy.prebattle.flags") },
            AllyShipIds = threeFlagships, MaxAllyShips = 6, MaxAllyFlagships = 2
        }));
        Check("显式选舰超过携带上限或主舰上限被拒",
            tooMany != null && tooMany.Contains("超过上限") &&
            tooManyFlagships != null && tooManyFlagships.Contains("超过上限"),
            (tooMany ?? "no-error") + " | " + (tooManyFlagships ?? "no-error"));

        var scenarioFacade = GameBootstrap.Create(true, root, scenarioId: BattleScenarioLoader.BorderRecon);
        var scenarioPre = scenarioFacade.ReadPreBattleView();
        Check("战斗场景数据包含携带上限并进入战前视图",
            scenarioPre != null && scenarioPre.MaxShips == 6 && scenarioPre.MaxFlagships == 2,
            scenarioPre == null ? "null" : scenarioPre.MaxShips + "/" + scenarioPre.MaxFlagships);
    }

    private static void TestRepair()
    {
        GameServices s;
        CampaignFacade f;
        s = Build(out f);

        var fleet = f.ReadFleet();
        Check("维修页初始有舰队视图", f.ReadRepairView() != null &&
            f.ReadRepairView().Ships != null && f.ReadRepairView().Ships.Length == fleet.Ships.Length);
        var flagshipId = fleet.Ships[0].ShipId;
        var escortView = Array.Find(f.ReadRepairView().Ships, x => x.AssignedRole == StarPawn.Fleet.Contracts.SquadRole.Escort);
        Check("维修视图按最大血量与护航舰体计算", escortView != null &&
            escortView.MaxHull == 750 && escortView.CurrentHull == 750 &&
            escortView.MissingHull == 0 && !escortView.CanRepair,
            escortView == null ? "no-escort" : "max=" + escortView.MaxHull + " cur=" + escortView.CurrentHull);

        s.Fleet.ApplyBattleDamage(new[]
        {
            new ShipDamageReport { ShipId = flagshipId, IsLost = false, HullAfter01 = 0.5f }
        });
        var damaged = Array.Find(f.ReadRepairView().Ships, x => x.ShipId.Equals(flagshipId));
        Check("维修费用按缺失舰体比例计算", damaged != null &&
            damaged.MaxHull == 800 && damaged.CurrentHull == 400 &&
            damaged.MissingHull == 400 && damaged.AlloyCost == 20 && damaged.CanRepair,
            damaged == null ? "no-flagship" : "max=" + damaged.MaxHull + " cur=" + damaged.CurrentHull +
            " cost=" + damaged.AlloyCost + " can=" + damaged.CanRepair + " reason=" + damaged.Reason);

        int alloyBefore = Alloy(s);
        var repair = f.RepairShip(flagshipId);
        var repairedState = f.ReadFleet().Ships[0];
        Check("维修扣合金并恢复满完整度", repair.Success &&
            Alloy(s) == alloyBefore - 20 &&
            repairedState.HullIntegrity01 >= 0.999f && repairedState.Readiness == ShipReadiness.Ready,
            repair.Error.Code + " alloy " + alloyBefore + "→" + Alloy(s) +
            " hull=" + repairedState.HullIntegrity01);

        int alloyAfter = Alloy(s);
        var repeat = f.RepairShip(flagshipId);
        Check("满血舰再次维修被拒且不扣款", !repeat.Success &&
            repeat.Error.Code == "SHIP_NOT_DAMAGED" && Alloy(s) == alloyAfter,
            repeat.Error.Code);

        var escortId = fleet.Ships[1].ShipId;
        s.Fleet.ApplyBattleDamage(new[]
        {
            new ShipDamageReport { ShipId = escortId, IsLost = true, HullAfter01 = 0f }
        });
        int alloyBeforeDead = Alloy(s);
        var dead = f.RepairShip(escortId);
        Check("已击沉舰无法维修且不扣款", !dead.Success &&
            dead.Error.Code == "SHIP_DESTROYED" && Alloy(s) == alloyBeforeDead,
            dead.Error.Code);

        GameServices poorServices;
        CampaignFacade poorFacade;
        poorServices = Build(out poorFacade);
        var poorFleet = poorFacade.ReadFleet();
        var poorShipId = poorFleet.Ships[0].ShipId;
        poorServices.Fleet.ApplyBattleDamage(new[]
        {
            new ShipDamageReport { ShipId = poorShipId, IsLost = false, HullAfter01 = 0.5f }
        });
        var payAll = poorServices.Economy.Pay(new ResourceAmount
        { Kind = ResourceKind.Alloy, Amount = Alloy(poorServices) }, "测试清空合金");
        var poorView = Array.Find(poorFacade.ReadRepairView().Ships, x => x.ShipId.Equals(poorShipId));
        var poorRepair = poorFacade.RepairShip(poorShipId);
        Check("合金不足时显示不可维修且拒绝恢复", payAll.Success && poorView != null &&
            !poorView.CanRepair && poorView.AlloyCost == 20 &&
            !string.IsNullOrEmpty(poorView.Reason) && poorView.Reason.Contains("合金不足") &&
            !poorRepair.Success && poorFacade.ReadFleet().Ships[0].HullIntegrity01 < 0.9f,
            poorView == null ? "no-view" : "can=" + poorView.CanRepair + " reason=" + poorView.Reason +
            " repair=" + poorRepair.Error.Code);
    }

    private static void TestMiningMiniGame()
    {
        var game = new MiningMiniGame(4242);

        // 地图显著变大；所有可走空格从出生点连通（若干洞室 + 走廊）。
        Check("矿洞地图显著变大", MiningMiniGame.Width >= 120 && MiningMiniGame.Height >= 80 &&
            MiningMiniGame.Width * MiningMiniGame.Height >= 12000,
            MiningMiniGame.Width + "x" + MiningMiniGame.Height);

        int openCount = 0;
        for (int y = 0; y < MiningMiniGame.Height; y++)
            for (int x = 0; x < MiningMiniGame.Width; x++)
                if (game.CellAt(x, y) == MiningMiniGame.CellType.Empty) openCount++;

        int sx = (int)Math.Floor(game.PlayerX), sy = (int)Math.Floor(game.PlayerY);
        bool[,] seen = new bool[MiningMiniGame.Width, MiningMiniGame.Height];
        int reached = 0;
        if (sx >= 0 && sy >= 0 && sx < MiningMiniGame.Width && sy < MiningMiniGame.Height &&
            game.CellAt(sx, sy) == MiningMiniGame.CellType.Empty)
        {
            var queue = new Queue<int>();
            seen[sx, sy] = true;
            queue.Enqueue(sy * MiningMiniGame.Width + sx);
            int[] dirsX = { 1, -1, 0, 0 };
            int[] dirsY = { 0, 0, 1, -1 };
            while (queue.Count > 0)
            {
                int cur = queue.Dequeue();
                reached++;
                int cx = cur % MiningMiniGame.Width, cy = cur / MiningMiniGame.Width;
                for (int d = 0; d < 4; d++)
                {
                    int nx = cx + dirsX[d], ny = cy + dirsY[d];
                    if (nx < 0 || ny < 0 || nx >= MiningMiniGame.Width || ny >= MiningMiniGame.Height) continue;
                    if (seen[nx, ny]) continue;
                    if (game.CellAt(nx, ny) != MiningMiniGame.CellType.Empty) continue;
                    seen[nx, ny] = true;
                    queue.Enqueue(ny * MiningMiniGame.Width + nx);
                }
            }
        }
        Check("矿洞是连通洞室（出生点可达全部空地）", openCount > 1200 && reached == openCount,
            "open=" + openCount + " reached=" + reached);

        // 矿石只刷新在紧邻空地的岩石表面。
        bool initialOreSurface = game.Ores.Count == MiningMiniGame.InitialOreCount;
        foreach (var o in game.Ores) initialOreSurface &= IsOreOnSurface(game, o);
        Check("矿洞初始有表面矿石", initialOreSurface && game.Ores.Count > 0, "ores=" + game.Ores.Count);

        // 采集圈、1 秒进度、出圈重置、挖掉后空出并重新在表面刷新。
        int minedEvents = 0;
        game.OnOreMined += () => minedEvents++;

        var ore = game.Ores[0];
        int oreX = ore.X, oreY = ore.Y;
        int initialOres = game.Ores.Count;
        game.PlacePlayer(ore.X + 0.5f, ore.Y + 0.5f);
        for (int i = 0; i < 6; i++) game.Step(0.1f, 0f, 0f, 1f, 0f, false);
        float progressInCircle = game.Ores[0].Progress;
        Check("圈内矿石开始积累进度", progressInCircle > 0.5f && progressInCircle < 1f,
            progressInCircle.ToString("0.00"));

        game.PlacePlayer(ore.X + 4.5f, ore.Y + 0.5f);
        game.Step(0.05f, 0f, 0f, 1f, 0f, false);
        Check("出圈后进度清零", game.Ores[0].Progress == 0f, game.Ores[0].Progress.ToString("0.00"));

        game.PlacePlayer(ore.X + 0.5f, ore.Y + 0.5f);
        for (int i = 0; i < 12; i++) game.Step(0.1f, 0f, 0f, 1f, 0f, false);
        Check("挖满一秒后矿石入账", game.OreMined == 1 && minedEvents == 1,
            "mined=" + game.OreMined + " events=" + minedEvents);
        bool refillSurface = game.CellAt(oreX, oreY) == MiningMiniGame.CellType.Empty &&
            game.Ores.Count == initialOres;
        foreach (var o in game.Ores) refillSurface &= IsOreOnSurface(game, o);
        Check("挖掉后矿石重新刷在表面", refillSurface, "ores=" + game.Ores.Count);

        // 采集圈缩小到 0.75 倍：2.2 -> 1.65。
        var radiusGame = new MiningMiniGame(4242);
        Check("采集圈缩小到 0.75x", Math.Abs(radiusGame.MineRadius - 1.65f) < 0.001f,
            radiusGame.MineRadius.ToString("0.000"));
        var radiusOre = radiusGame.Ores[0];
        radiusGame.PlacePlayer(radiusOre.X + 0.5f + 2.0f, radiusOre.Y + 0.5f);
        radiusGame.Step(0.1f, 0f, 0f, 1f, 0f, false);
        Check("2 格外不再采集", radiusGame.Ores[0].Progress == 0f,
            radiusGame.Ores[0].Progress.ToString("0.00"));

        // 移动：不能穿墙（圆形碰撞 + 分轴 + 细分步）。
        var moveGame = new MiningMiniGame(4242);
        float startX = moveGame.PlayerX, startY = moveGame.PlayerY;
        moveGame.Step(0.1f, 1f, 0f, 1f, 0f, false);
        bool movedRight = moveGame.PlayerX > startX + 0.3f && Math.Abs(moveGame.PlayerY - startY) < 0.001f;
        moveGame.Step(0.1f, 0f, -1f, 1f, 0f, false);
        bool movedUp = moveGame.PlayerY < startY - 0.3f;
        Check("空地可正常移动", movedRight && movedUp);

        int wallX = -1, wallY = -1;
        for (int y = 3; y < MiningMiniGame.Height - 3 && wallX < 0; y++)
        {
            for (int x = 3; x < MiningMiniGame.Width - 4; x++)
            {
                if (moveGame.CellAt(x, y) == MiningMiniGame.CellType.Empty &&
                    moveGame.CellAt(x + 1, y) == MiningMiniGame.CellType.Rock &&
                    moveGame.CellAt(x + 2, y) == MiningMiniGame.CellType.Empty)
                {
                    wallX = x;
                    wallY = y;
                    break;
                }
            }
        }
        Check("地图存在可测试的墙体", wallX >= 0);
        if (wallX >= 0)
        {
            moveGame.PlacePlayer(wallX + 0.5f, wallY + 0.5f);
            for (int i = 0; i < 120; i++) moveGame.Step(0.02f, 1f, 0f, 1f, 0f, false);
            bool stopped = moveGame.PlayerX <= wallX + 1f - MiningMiniGame.PlayerRadius + 0.01f &&
                moveGame.PlayerX > wallX + 0.5f &&
                (int)Math.Floor(moveGame.PlayerX) == wallX;
            Check("人不能穿墙", stopped, "px=" + moveGame.PlayerX.ToString("0.000") + " wall=" + wallX);
        }

        // 攻击：取消冷却，每次点击当帧立即挥砍，可高速连点。
        var attackGame = new MiningMiniGame(5151);
        attackGame.SpawnBeetleAt(attackGame.PlayerX + 2f, attackGame.PlayerY);
        attackGame.Step(0.016f, 0f, 0f, 1f, 0f, true);
        Check("点击当帧立即攻击", attackGame.BeetlesKilled == 1, "killed=" + attackGame.BeetlesKilled);
        attackGame.SpawnBeetleAt(attackGame.PlayerX + 2f, attackGame.PlayerY);
        attackGame.Step(0.016f, 0f, 0f, 1f, 0f, true);
        attackGame.SpawnBeetleAt(attackGame.PlayerX + 2f, attackGame.PlayerY);
        attackGame.Step(0.016f, 0f, 0f, 1f, 0f, true);
        Check("攻击无冷却可高速连点", attackGame.BeetlesKilled == 3,
            "killed=" + attackGame.BeetlesKilled);

        // 剑气总张角 60°（前方 ±30°），且攻击半径缩小到 2.4。
        var arcGame = new MiningMiniGame(5252);
        float inArc = 25f * (float)Math.PI / 180f;
        arcGame.SpawnBeetleAt(arcGame.PlayerX + (float)Math.Cos(inArc) * 2f,
            arcGame.PlayerY + (float)Math.Sin(inArc) * 2f);
        arcGame.Step(0.016f, 0f, 0f, 1f, 0f, true);
        Check("60° 剑气扇区内命中", arcGame.BeetlesKilled == 1,
            "killed=" + arcGame.BeetlesKilled);
        float outArc = 35f * (float)Math.PI / 180f;
        arcGame.SpawnBeetleAt(arcGame.PlayerX + (float)Math.Cos(outArc) * 2f,
            arcGame.PlayerY + (float)Math.Sin(outArc) * 2f);
        arcGame.Step(0.016f, 0f, 0f, 1f, 0f, true);
        Check("60° 剑气扇区外不命中", arcGame.BeetlesKilled == 1 && arcGame.Beetles.Count == 1,
            "killed=" + arcGame.BeetlesKilled + " alive=" + arcGame.Beetles.Count);
        arcGame.SpawnBeetleAt(arcGame.PlayerX + 2.6f, arcGame.PlayerY);
        arcGame.Step(0.016f, 0f, 0f, 1f, 0f, true);
        Check("超出缩小后的攻击半径不命中", arcGame.BeetlesKilled == 1 && arcGame.Beetles.Count == 2,
            "killed=" + arcGame.BeetlesKilled + " alive=" + arcGame.Beetles.Count);

        // 远处甲虫在出生点附近小范围随机游走。
        var wanderGame = new MiningMiniGame(6666);
        int bugX, bugY;
        Check("找到远离玩家的空地", FindOpenArea(wanderGame, 16f, out bugX, out bugY));
        if (bugX >= 0)
        {
            float homeX = bugX + 0.5f, homeY = bugY + 0.5f;
            wanderGame.SpawnBeetleAt(homeX, homeY);
            for (int i = 0; i < 200; i++) wanderGame.Step(0.02f, 0f, 0f, 1f, 0f, false);
            var bug = wanderGame.Beetles[0];
            float hx = bug.X - homeX, hy = bug.Y - homeY;
            float homeDist = (float)Math.Sqrt(hx * hx + hy * hy);
            Check("远处甲虫小范围随机游走", !bug.Chasing &&
                homeDist <= MiningMiniGame.BeetleWanderRadius + 0.5f,
                "homeDist=" + homeDist.ToString("0.00") + " chasing=" + bug.Chasing);
        }

        // 近处甲虫追人。
        var chaseGame = new MiningMiniGame(7777);
        chaseGame.SpawnBeetleAt(chaseGame.PlayerX + 4.5f, chaseGame.PlayerY);
        float distBefore = Math.Abs(chaseGame.Beetles[0].X - chaseGame.PlayerX);
        for (int i = 0; i < 20; i++) chaseGame.Step(0.03f, 0f, 0f, 1f, 0f, false);
        float distAfter = (float)Math.Sqrt(
            (chaseGame.Beetles[0].X - chaseGame.PlayerX) * (chaseGame.Beetles[0].X - chaseGame.PlayerX) +
            (chaseGame.Beetles[0].Y - chaseGame.PlayerY) * (chaseGame.Beetles[0].Y - chaseGame.PlayerY));
        Check("近处甲虫追人", chaseGame.Beetles[0].Chasing && distAfter < distBefore - 0.5f,
            distBefore.ToString("0.00") + " -> " + distAfter.ToString("0.00"));

        // 碰到玩家爆炸，每次爆炸生命 -1；3 点生命归零结束。
        var hurtGame = new MiningMiniGame(8888);
        int hurtEvents = 0;
        hurtGame.OnPlayerHurt += () => hurtEvents++;
        Check("初始 3 点生命", hurtGame.Health == 3 && !hurtGame.GameOver);
        hurtGame.SpawnBeetleAt(hurtGame.PlayerX + 0.4f, hurtGame.PlayerY);
        hurtGame.Step(0.016f, 0f, 0f, 1f, 0f, false);
        Check("甲虫碰到玩家爆炸并扣 1 血", hurtGame.Health == 2 && hurtGame.Beetles.Count == 0 &&
            hurtGame.BeetlesExploded == 1 && hurtGame.Explosions.Count > 0 && hurtEvents == 1,
            "hp=" + hurtGame.Health + " bugs=" + hurtGame.Beetles.Count + " boom=" + hurtGame.BeetlesExploded);
        hurtGame.SpawnBeetleAt(hurtGame.PlayerX + 0.4f, hurtGame.PlayerY);
        hurtGame.Step(0.016f, 0f, 0f, 1f, 0f, false);
        hurtGame.SpawnBeetleAt(hurtGame.PlayerX + 0.4f, hurtGame.PlayerY);
        hurtGame.Step(0.016f, 0f, 0f, 1f, 0f, false);
        Check("生命归零后游戏结束", hurtGame.Health == 0 && hurtGame.GameOver &&
            hurtGame.BeetlesExploded == 3 && hurtEvents == 3,
            "hp=" + hurtGame.Health + " events=" + hurtEvents);

        // 甲虫刷新随时间越来越快。
        Check("刷新间隔随时间缩短",
            MiningMiniGame.SpawnIntervalAt(0f) > MiningMiniGame.SpawnIntervalAt(20f) &&
            MiningMiniGame.SpawnIntervalAt(20f) > MiningMiniGame.SpawnIntervalAt(60f) &&
            MiningMiniGame.SpawnIntervalAt(1000f) >= MiningMiniGame.MinSpawnInterval,
            MiningMiniGame.SpawnIntervalAt(0f).ToString("0.00") + " -> " +
            MiningMiniGame.SpawnIntervalAt(60f).ToString("0.00"));
        var spawnGame = new MiningMiniGame(9999);
        float baseInterval = spawnGame.CurrentSpawnInterval;
        int beforeSpawn = spawnGame.Beetles.Count;
        int preSteps = (int)Math.Floor((MiningMiniGame.BaseSpawnInterval - 0.2f) * 10f);
        for (int i = 0; i < preSteps; i++) spawnGame.Step(0.1f, 0f, 0f, 1f, 0f, false);
        Check("初期刷新前不生成甲虫", spawnGame.Beetles.Count == beforeSpawn,
            "beetles=" + spawnGame.Beetles.Count);
        for (int i = 0; i < 4; i++) spawnGame.Step(0.1f, 0f, 0f, 1f, 0f, false);
        Check("到时生成甲虫", spawnGame.Beetles.Count > beforeSpawn,
            "beetles=" + spawnGame.Beetles.Count);
        float nearDist = 999f;
        foreach (var b in spawnGame.Beetles)
        {
            float bdx = b.X - spawnGame.PlayerX, bdy = b.Y - spawnGame.PlayerY;
            float d = (float)Math.Sqrt(bdx * bdx + bdy * bdy);
            if (d < nearDist) nearDist = d;
        }
        Check("甲虫刷在玩家附近可见范围", nearDist >= MiningMiniGame.BeetleSpawnNearMin - 1.5f &&
            nearDist <= MiningMiniGame.BeetleSpawnNearMax + 1.5f,
            "dist=" + nearDist.ToString("0.00"));
        Check("刷新间隔已变短", spawnGame.CurrentSpawnInterval < baseInterval,
            spawnGame.CurrentSpawnInterval.ToString("0.00"));
        int afterFirst = spawnGame.Beetles.Count;
        for (int i = 0; i < 28; i++) spawnGame.Step(0.1f, 0f, 0f, 1f, 0f, false);
        Check("加速后更快刷出下一只", spawnGame.Beetles.Count > afterFirst &&
            !spawnGame.GameOver,
            "beetles=" + spawnGame.Beetles.Count + " hp=" + spawnGame.Health);
    }

    private static bool IsOreOnSurface(MiningMiniGame game, MiningMiniGame.OreNode ore)
    {
        if (game.CellAt(ore.X, ore.Y) != MiningMiniGame.CellType.Ore) return false;
        return game.CellAt(ore.X - 1, ore.Y) == MiningMiniGame.CellType.Empty ||
               game.CellAt(ore.X + 1, ore.Y) == MiningMiniGame.CellType.Empty ||
               game.CellAt(ore.X, ore.Y - 1) == MiningMiniGame.CellType.Empty ||
               game.CellAt(ore.X, ore.Y + 1) == MiningMiniGame.CellType.Empty;
    }

    private static bool FindOpenArea(MiningMiniGame game, float minDistance, out int ox, out int oy)
    {
        ox = -1;
        oy = -1;
        for (int y = 3; y < MiningMiniGame.Height - 3; y++)
        {
            for (int x = 3; x < MiningMiniGame.Width - 3; x++)
            {
                if (game.CellAt(x, y) != MiningMiniGame.CellType.Empty) continue;
                bool clear = true;
                for (int dy = -1; dy <= 1 && clear; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                        if (game.CellAt(x + dx, y + dy) != MiningMiniGame.CellType.Empty)
                        {
                            clear = false;
                            break;
                        }
                if (!clear) continue;
                float ddx = x + 0.5f - game.PlayerX, ddy = y + 0.5f - game.PlayerY;
                if (ddx * ddx + ddy * ddy < minDistance * minDistance) continue;
                ox = x;
                oy = y;
                return true;
            }
        }
        return false;
    }

    private static void TestStoryContentAndRuntime()
    {
        string shipsDir = FindContentShipsDir();
        Check("剧情配置根目录可定位", shipsDir != null, shipsDir ?? "(null)");
        if (shipsDir == null) return;
        string root = Directory.GetParent(shipsDir).FullName;

        var errors = new BasicContentValidator().Validate(root);
        Check("扩写剧情通过内容校验", errors.Length == 0, string.Join("; ", errors));

        var definition = new JsonStoryDefinitionSource(root).Get();
        Check("剧情入口读取自配置", definition.StartNodeId == "ch1.intro" &&
            definition.Nodes.ContainsKey("ch1.briefing_first"), definition.StartNodeId);
        Check("战斗节点读取胜负分支", definition.Nodes["ch1.briefing_first"].Battle != null &&
            definition.Nodes["ch1.briefing_first"].Battle.OnVictory == "ch1.debrief_win" &&
            definition.Nodes["ch1.briefing_first"].Battle.OnDefeat == "ch1.debrief_loss");
        var factionChoice = Array.Find(definition.Nodes["ch1.debrief_win"].Choices, c => c.Id == "court_faction");
        Check("信用点奖励解析资源类别", factionChoice != null && Array.Exists(factionChoice.Effects,
            e => e.Kind == "GrantResource" && e.ResourceKind == "Credits" && e.Amount == 150));
        var meritChoice = Array.Find(definition.Nodes["ch1.loop_win"].Choices, c => c.Id == "take_merit");
        Check("合金奖励解析为真实效果", meritChoice != null && Array.Exists(meritChoice.Effects,
            e => e.Kind == "GrantResource" && e.ResourceKind == "Alloy" && e.Amount == 30));
        var convoyBonus = Array.Find(definition.Nodes["ch1.convoy_win"].Choices, c => c.Id == "accept_bonus");
        Check("感谢费解析为真实效果", convoyBonus != null && Array.Exists(convoyBonus.Effects,
            e => e.Kind == "GrantResource" && e.ResourceKind == "Credits" && e.Amount == 200));
        var convoyBattle = definition.Nodes["ch1.briefing_convoy"].Battle;
        Check("护航胜利奖励解析为真实效果", convoyBattle != null && Array.Exists(convoyBattle.OnVictoryEffects,
            e => e.Kind == "GrantResource" && e.ResourceKind == "Credits" && e.Amount == 300));
        Check("剧情占位资源计数已移除", !definition.InitialCounters.ContainsKey("credits") &&
            !definition.InitialCounters.ContainsKey("alloy"));

        var bootstrapFacade = GameBootstrap.Create(true, root, useStoryFlow: true);
        var bootstrapStart = bootstrapFacade.StartCampaign();
        Check("Bootstrap 注入数据驱动剧情", bootstrapStart.Success &&
            bootstrapFacade.ReadStory().NodeId == "ch1.intro" &&
            bootstrapFacade.ReadStory().Choices.Length == 2, bootstrapStart.Error.Code);

        // 剧情流程用 FakeCombatRuntime 收敛战斗时长；真实战斗本身由其它测试覆盖。
        GameServices s;
        CampaignFacade facade;
        s = Build(out facade);
        s.Narrative = new StarPawn.Narrative.Domain.DataDrivenNarrativeRuntime(definition);
        s.StarMaps = new JsonStarMapSource(root);
        s.Battlefields = new JsonBattlefieldSource(root);
        facade = new CampaignFacade(s);
        var started = facade.StartCampaign();
        Check("内容剧情初始化成功", started.Success && facade.ReadStory().NodeId == "ch1.intro", started.Error.Code);
        Check("剧情视图带章节与选项", facade.ReadStory().Choices.Length == 2 &&
            !string.IsNullOrEmpty(facade.ReadStory().Chapter));
        Check("剧情计数不再混入信用点与合金", !Array.Exists(facade.ReadStory().Counters,
            c => c.Id == "credits" || c.Id == "alloy"));

        var obey = facade.ChooseStoryOption(new StoryChoiceId("obey"));
        Check("新兵营分支推进", obey.Success && facade.ReadStory().NodeId == "ch1.bootcamp", obey.Error.Code);
        var sortie = facade.ChooseStoryOption(new StoryChoiceId("accept_sortie"));
        Check("出击进入战斗节点", sortie.Success && facade.ReadStory().NodeId == "ch1.briefing_first" &&
            facade.ReadStory().Battle != null, sortie.Error.Code);
        var prepared = facade.PrepareStoryBattle();
        Check("战斗任务由剧情指定", prepared.Success &&
            facade.ReadStory().Battle.MissionId == "mission.first_contact", prepared.Error.Code);

        var spec = facade.LaunchBattle(new[] { new EntityId("enemy.001") });
        FinishBattle(s, facade, spec.BattleId);
        var settled = facade.SettleBattle(spec.BattleId);
        var afterBattle = facade.ReadStory();
        Check("战后按胜负进入简报", settled.Success &&
            (afterBattle.NodeId == "ch1.debrief_win" || afterBattle.NodeId == "ch1.debrief_loss"),
            settled.Error.Code + " node=" + afterBattle.NodeId);
        var mapAfterBattle = facade.ReadStarMap();
        Check("战斗胜利结算获得3点技能点并同步到星图", settled.Success &&
            SkillPoints(s) == 3 && mapAfterBattle != null && mapAfterBattle.SkillPoints == 3,
            "sp=" + SkillPoints(s) + " map=" + (mapAfterBattle != null ? mapAfterBattle.SkillPoints : -1));
        var repeat = facade.SettleBattle(spec.BattleId);
        string branchNode = afterBattle.NodeId;
        Check("重复结算不重走剧情", !repeat.Success && facade.ReadStory().NodeId == branchNode &&
            SkillPoints(s) == 3, repeat.Error.Code + " sp=" + SkillPoints(s));
        bool allBattleLimits = true;
        foreach (var pair in definition.Nodes)
        {
            var node = pair.Value;
            if (node != null && node.Battle != null && node.Battle.MaxAllyShips <= 0)
                allBattleLimits = false;
        }
        Check("剧情战斗节点数据声明携带上限", afterBattle != null &&
            definition.Nodes["ch1.briefing_first"].Battle != null &&
            definition.Nodes["ch1.briefing_first"].Battle.MaxAllyShips == 6 &&
            definition.Nodes["ch1.briefing_first"].Battle.MaxAllyFlagships == 2 &&
            allBattleLimits, "battle nodes missing maxAllyShips");

        string debriefChoice = branchNode == "ch1.debrief_win" ? "report_merit" : "regroup";
        var debrief = facade.ChooseStoryOption(new StoryChoiceId(debriefChoice));
        var hub = facade.ReadStory();
        Check("战后选择回到整备", debrief.Success && hub.NodeId == "ch1.hub", debrief.Error.Code);

        var convoy = Array.Find(hub.Choices, c => c.Id.ToString() == "sortie_convoy");
        var promotion = Array.Find(hub.Choices, c => c.Id.ToString() == "seek_promotion");
        var transfer = Array.Find(hub.Choices, c => c.Id.ToString() == "request_transfer");
        Check("计数条件控制可选分支", convoy != null && promotion != null && transfer != null &&
            convoy.Available == ("ch1.debrief_win" == branchNode) && !promotion.Available && !transfer.Available,
            "convoy=" + (convoy != null && convoy.Available) +
            " promotion=" + (promotion != null && promotion.Available) +
            " transfer=" + (transfer != null && transfer.Available));

        // 星图：hub 节点上任务清单直接复用剧情选项的可用性，不另开一套任务状态。
        var starMap = facade.ReadStarMap();
        var patrolCard = starMap != null ? Array.Find(starMap.Missions, m => m.Key == "patrol_border") : null;
        var convoyCard = starMap != null ? Array.Find(starMap.Missions, m => m.Key == "convoy_escort") : null;
        var trialCard = starMap != null ? Array.Find(starMap.Missions, m => m.Key == "officer_trial") : null;
        var transferCard = starMap != null ? Array.Find(starMap.Missions, m => m.Key == "transfer_front") : null;
        Check("hub 节点生成星图快照", starMap != null && starMap.Nodes.Length == 6 &&
            starMap.Missions.Length == 4 && starMap.HubNodeId == "ch1.hub",
            starMap == null ? "null" : starMap.Nodes.Length + "/" + starMap.Missions.Length);
        Check("星图任务可用性与剧情条件一致", patrolCard != null && patrolCard.Available &&
            convoyCard != null && convoyCard.Available == ("ch1.debrief_win" == branchNode) &&
            trialCard != null && !trialCard.Available && transferCard != null && !transferCard.Available,
            "patrol=" + (patrolCard != null && patrolCard.Available) +
            " convoy=" + (convoyCard != null && convoyCard.Available) +
            " trial=" + (trialCard != null && trialCard.Available));
        Check("星图航线邻接成立", starMap != null && Array.Exists(starMap.Nodes,
            n => n.SystemId == "sys.kaila" && Array.IndexOf(n.Neighbors, "sys.zhongzhou") >= 0));
        var kailaNode = starMap != null ? Array.Find(starMap.Nodes, n => n.SystemId == "sys.kaila") : null;
        Check("星图节点携带世界坐标与局部副本快照", kailaNode != null &&
            (kailaNode.WorldX != 0f || kailaNode.WorldZ != 0f) &&
            kailaNode.LocalBodies != null && kailaNode.LocalBodies.Length == 6 &&
            !string.IsNullOrEmpty(kailaNode.StarClass) &&
            kailaNode.BattlefieldId == "battlefield.kaila_orbit",
            kailaNode == null ? "node=null" : "bodies=" + (kailaNode.LocalBodies != null ? kailaNode.LocalBodies.Length : -1));
        Check("星图快照携带合金与世界星点参数", starMap != null && starMap.Alloy == Alloy(s) &&
            starMap.WorldStarCount == 1600 && starMap.WorldSeed == 20261222);

        var shapes = new System.Collections.Generic.HashSet<string>();
        var definition3D = s.StarMaps.Get();
        var builtins = new BuiltinStarMapSource().Get();
        var starIds = new System.Collections.Generic.HashSet<EntityId>();
        var starSource = new StarMapLightSource(root);
        foreach (var node in starMap.Nodes)
        {
            shapes.Add(node.Morphology);
            var local = StellarDistribution.ForBattle(definition3D, node.SystemId);
            var primaryStar = node.PrimaryStar;
            var builtinNode = Array.Find(builtins.Nodes, n => n.SystemId == node.SystemId);
            var mirror = builtinNode.PrimaryStar;
            var fromScenario = starSource.FindPrimary(new EntityId(node.SystemId));
            Check("主星配置、关卡与内置镜像一致 " + node.SystemId, primaryStar != null &&
                starIds.Add(primaryStar.Id) && primaryStar.SystemId.ToString() == node.SystemId &&
                primaryStar.Id == mirror.Id && primaryStar.Id == fromScenario.Id &&
                primaryStar.Slot == mirror.Slot && primaryStar.Slot < local.Length &&
                primaryStar.X == mirror.X && primaryStar.Y == mirror.Y && primaryStar.Z == mirror.Z &&
                primaryStar.TemperatureK == mirror.TemperatureK && primaryStar.RadiusKm == mirror.RadiusKm &&
                primaryStar.Light01 == fromScenario.Light01);
            var scenarioStars = starSource.ForBattle(primaryStar.SystemId);
            var sorted = (BattleStar[])local.Clone();
            Array.Sort(sorted, (a,b) => a.OffsetKm.Length.CompareTo(b.OffsetKm.Length));
            bool nearest = node.Lighting.Sources.Count == 3 && scenarioStars.Length == local.Length;
            double flux = 0;
            for (int k = 0; k < 3 && nearest; k++)
            {
                nearest &= sorted[k].Body.Id == node.Lighting.Sources[k].Id;
                flux += sorted[k].Body.IrradianceWm2;
            }
            Check("最近三颗恒星决定关卡和星图总光照 " + node.SystemId, nearest &&
                node.Lighting.Includes(primaryStar.Slot) == (node.SystemId == "sys.huiyu") &&
                starSource.TryGet(primaryStar.SystemId, out var level) && level == node.Starlight01 && level == builtinNode.Starlight01 &&
                Math.Abs(flux - node.Lighting.IrradianceWm2) < 1e-6 &&
                Math.Abs(level - Math.Min(1, flux * 0.75 / 1361)) < 1e-6);
            bool valid = local.Length == node.Stars.Length && local.Length >= 64 &&
                Array.Exists(node.Stars, p => p.Y > 0) && Array.Exists(node.Stars, p => p.Y < 0);
            for (int i = 0; valid && i < local.Length; i++)
            {
                var p = node.Stars[i];
                var v = local[i].OffsetKm;
                const double km = DistanceUnits.KilometersPerLightMinute;
                double chartRadius = Math.Sqrt(p.X * p.X + p.Z * p.Z) * node.PrimaryChartScale / node.ClusterRadiusLightMinutes;
                bool inBounds = primaryStar.Slot == i
                    ? chartRadius >= 0.3399 && chartRadius <= 0.6501 &&
                      Math.Abs(v.Length - primaryStar.DistanceKm) / primaryStar.DistanceKm < 1e-6
                    : p.X * p.X + p.Y * p.Y + p.Z * p.Z <= node.ClusterRadiusLightMinutes * node.ClusterRadiusLightMinutes;
                var body = local[i].Body;
                valid = inBounds && body != null && p.Body.Id == body.Id && body.Slot == i &&
                    (i == primaryStar.Slot || starIds.Add(body.Id)) &&
                    body.TemperatureK > 0 && body.RadiusKm > 0 && body.LuminosityW > 0 &&
                    body.DistanceKm > body.RadiusKm && body.AngularRadiusRad > 0 &&
                    scenarioStars[i].Body.Id == body.Id && scenarioStars[i].Body.IrradianceWm2 == body.IrradianceWm2 &&
                    v.X == (float)(p.X * km) && v.Y == (float)(p.Y * km) && v.Z == (float)(p.Z * km) &&
                    p.Brightness == local[i].Brightness && p.Warmth == local[i].Warmth;
            }
            Check("星图与战斗逐星坐标及外观一致 " + node.SystemId, valid);
        }
        Check("全星区 531 颗恒星的标识唯一", starIds.Count == 531);
        Check("六个星系形态各异，未知星系无远景数据", shapes.Count == 6 &&
            StellarDistribution.ForBattle(definition3D, "sys.unknown").Length == 0);

        var lockedStart = facade.StartStarMapMission("officer_trial");
        Check("锁定任务不能从星图开始", !lockedStart.Success && lockedStart.Error.Code == "MISSION_LOCKED",
            lockedStart.Error.Code);

        var startedMission = facade.StartStarMapMission("patrol_border");
        Check("星图任务进入剧情简报", startedMission.Success &&
            facade.ReadStory().NodeId == "ch1.briefing_loop" && facade.ReadStory().Battle != null,
            startedMission.Error.Code + " node=" + facade.ReadStory().NodeId);

        facade.PrepareStoryBattle();
        var loopSpec = facade.LaunchBattle(new[] { new EntityId("enemy.loop") });
        var sun = loopSpec.PrimaryStar;
        Check("凯拉主星保留 ID 和战斗坐标，仅作背景", sun != null &&
            sun.Id == new EntityId("star.kaila.a") && kailaNode.PrimaryStar.Id == sun.Id &&
            sun.SystemId == loopSpec.TargetSystemId && !loopSpec.Lighting.Includes(sun.Slot) &&
            Vec3.Dot(loopSpec.BackgroundStars[sun.Slot].OffsetKm.Normalized, loopSpec.ToPrimary) > 0.999999f &&
            Math.Abs(loopSpec.BackgroundStars[sun.Slot].OffsetKm.Length - sun.DistanceKm) / sun.DistanceKm < 1e-6);
        Check("任务开战携带凯拉三维星点", loopSpec.BackgroundStars.Length == kailaNode.Stars.Length &&
            loopSpec.BackgroundStars[0].OffsetKm.Y == (float)(kailaNode.Stars[0].Y * DistanceUnits.KilometersPerLightMinute));
        BattlefieldLayoutDefinition kailaLayout;
        new JsonBattlefieldSource(root).TryGet("battlefield.kaila_orbit", out kailaLayout);
        Check("星图任务战斗绑定目标星系固定副本地图", kailaLayout != null &&
            loopSpec.TargetSystemId == new EntityId("sys.kaila") &&
            loopSpec.BattlefieldRadiusKm == kailaLayout.RadiusKm &&
            loopSpec.Obstacles != null && loopSpec.Obstacles.Length == kailaLayout.Obstacles.Length &&
            Math.Abs(loopSpec.Starlight01 - 0.75f) < 1e-3f,
            "target=" + loopSpec.TargetSystemId + " obstacles=" +
            (loopSpec.Obstacles != null ? loopSpec.Obstacles.Length : -1));
        FinishBattle(s, facade, loopSpec.BattleId);
        facade.SettleBattle(loopSpec.BattleId);
        string loopNode = facade.ReadStory().NodeId;
        facade.ChooseStoryOption(new StoryChoiceId(loopNode == "ch1.loop_win" ? "take_merit" : "retrain"));
        var starMapAgain = facade.ReadStarMap();
        var patrolAgain = starMapAgain != null ? Array.Find(starMapAgain.Missions, m => m.Key == "patrol_border") : null;
        Check("重复任务返回星图并累计完成次数", facade.ReadStory().NodeId == "ch1.hub" &&
            patrolAgain != null && patrolAgain.Available && patrolAgain.CompletionCount >= 1,
            "node=" + facade.ReadStory().NodeId +
            " count=" + (patrolAgain != null ? patrolAgain.CompletionCount : -1));

        var fresh = GameBootstrap.Create(true, root, useStoryFlow: true);
        fresh.StartCampaign();
        Check("重开后剧情回到入口", fresh.ReadStory().NodeId == "ch1.intro");
    }

    private static void TestStoryResourceEffects()
    {
        var story = new StarPawn.Narrative.Contracts.StoryDefinition { StartNodeId = "start" };
        story.Nodes["end"] = new StarPawn.Narrative.Contracts.StoryNodeDefinition
        { Id = "end", Kind = "ending", Chapter = "测试", Text = "结束" };
        story.Nodes["start"] = new StarPawn.Narrative.Contracts.StoryNodeDefinition
        {
            Id = "start", Kind = "dialogue", Chapter = "测试", Text = "资源效果测试",
            Choices = new[]
            {
                new StarPawn.Narrative.Contracts.StoryChoiceDefinition
                {
                    Id = "grant", Text = "奖励", Next = "end",
                    Effects = new[]
                    {
                        new StarPawn.Narrative.Contracts.StoryEffect
                        { Kind = "GrantResource", ResourceKind = "Credits", Amount = 120 },
                        new StarPawn.Narrative.Contracts.StoryEffect
                        { Kind = "GrantResource", ResourceKind = "Alloy", Amount = 45 }
                    }
                },
                new StarPawn.Narrative.Contracts.StoryChoiceDefinition
                {
                    Id = "legacy", Text = "旧配置", Next = "end",
                    Effects = new[]
                    {
                        new StarPawn.Narrative.Contracts.StoryEffect
                        { Kind = "GrantResource", Amount = 70 }
                    }
                },
                new StarPawn.Narrative.Contracts.StoryChoiceDefinition
                {
                    Id = "bad", Text = "未知资源", Next = "end",
                    Effects = new[]
                    {
                        new StarPawn.Narrative.Contracts.StoryEffect
                        { Kind = "GrantResource", ResourceKind = "Uranium", Amount = 1 }
                    }
                },
                new StarPawn.Narrative.Contracts.StoryChoiceDefinition
                {
                    Id = "skill", Text = "技能点", Next = "end",
                    Effects = new[]
                    {
                        new StarPawn.Narrative.Contracts.StoryEffect
                        { Kind = "GrantResource", ResourceKind = "SkillPoints", Amount = 3 }
                    }
                }
            }
        };

        GameServices s;
        CampaignFacade facade;
        s = Build(out facade);
        s.Narrative = new StarPawn.Narrative.Domain.DataDrivenNarrativeRuntime(story);
        facade = new CampaignFacade(s);
        Check("资源效果测试剧情启动", facade.StartCampaign().Success);
        int credits0 = Credits(s), alloy0 = Alloy(s);
        var granted = facade.ChooseStoryOption(new StoryChoiceId("grant"));
        Check("剧情信用点与合金奖励真实入账", granted.Success &&
            Credits(s) == credits0 + 120 && Alloy(s) == alloy0 + 45,
            granted.Error.Code + " credits=" + Credits(s) + " alloy=" + Alloy(s));

        s = Build(out facade);
        s.Narrative = new StarPawn.Narrative.Domain.DataDrivenNarrativeRuntime(story);
        facade = new CampaignFacade(s);
        facade.StartCampaign();
        credits0 = Credits(s); alloy0 = Alloy(s);
        var legacy = facade.ChooseStoryOption(new StoryChoiceId("legacy"));
        Check("未写资源类别时兼容为信用点", legacy.Success &&
            Credits(s) == credits0 + 70 && Alloy(s) == alloy0, legacy.Error.Code);

        s = Build(out facade);
        s.Narrative = new StarPawn.Narrative.Domain.DataDrivenNarrativeRuntime(story);
        facade = new CampaignFacade(s);
        facade.StartCampaign();
        credits0 = Credits(s); alloy0 = Alloy(s);
        var bad = facade.ChooseStoryOption(new StoryChoiceId("bad"));
        Check("未知资源类别被拒绝且不入账", !bad.Success && bad.Error.Code == "UNKNOWN_RESOURCE" &&
            Credits(s) == credits0 && Alloy(s) == alloy0 && facade.ReadStory().NodeId == "start",
            bad.Error.Code);

        s = Build(out facade);
        s.Narrative = new StarPawn.Narrative.Domain.DataDrivenNarrativeRuntime(story);
        facade = new CampaignFacade(s);
        facade.StartCampaign();
        int skill0 = SkillPoints(s);
        var skillGrant = facade.ChooseStoryOption(new StoryChoiceId("skill"));
        Check("剧情技能点奖励真实入账", skillGrant.Success && SkillPoints(s) == skill0 + 3,
            skillGrant.Error.Code + " sp=" + SkillPoints(s));
    }

    private static void TestFixedBattlefieldsAndWorldProjection()
    {
        string shipsDir = FindContentShipsDir();
        if (shipsDir == null) { Check("固定战场测试需要 content 目录", false); return; }
        string root = Directory.GetParent(shipsDir).FullName;

        var battlefields = new JsonBattlefieldSource(root);
        Check("固定战场快照全部加载", battlefields.All.Length == 8, battlefields.All.Length.ToString());
        var signatures = new HashSet<string>();
        bool allValid = true;
        foreach (var layout in battlefields.All)
        {
            bool valid = layout.Obstacles != null && layout.Obstacles.Length > 0 && layout.RadiusKm > 0f;
            foreach (var rock in layout.Obstacles)
                if (Vec3.Distance(rock.PositionKm, layout.CenterKm) + rock.RadiusKm > layout.RadiusKm) valid = false;
            allValid &= valid;
            string sig = layout.RadiusKm.ToString("0.0") + "|" + layout.Obstacles.Length + "|";
            foreach (var rock in layout.Obstacles)
                sig += rock.PositionKm.X.ToString("0.0") + "," + rock.PositionKm.Y.ToString("0.0") + "," +
                       rock.PositionKm.Z.ToString("0.0") + "@" + rock.RadiusKm.ToString("0.0") + ";";
            if (!signatures.Add(sig)) allValid = false;
        }
        Check("固定副本地图两两不同且几何有效", allValid && signatures.Count == battlefields.All.Length,
            "unique=" + signatures.Count + "/" + battlefields.All.Length);

        var def = new JsonStarMapSource(root).Get();
        var nodeBattlefields = new HashSet<string>();
        bool nodesValid = true;
        foreach (var node in def.Nodes)
        {
            BattlefieldLayoutDefinition nodeLayout;
            bool ok = (node.WorldX != 0f || node.WorldZ != 0f) &&
                !string.IsNullOrEmpty(node.StarClass) &&
                !string.IsNullOrEmpty(node.BattlefieldId) &&
                battlefields.TryGet(node.BattlefieldId, out nodeLayout);
            nodesValid &= ok;
            if (!string.IsNullOrEmpty(node.BattlefieldId)) nodeBattlefields.Add(node.BattlefieldId);
        }
        Check("每个星系节点绑定唯一固定副本地图", nodesValid && nodeBattlefields.Count == def.Nodes.Length &&
            def.Nodes.Length == 6, "unique=" + nodeBattlefields.Count + "/" + def.Nodes.Length);

        GameServices s;
        CampaignFacade facade;
        s = Build(out facade);
        s.StarMaps = new JsonStarMapSource(root);
        s.Battlefields = battlefields;
        facade = new CampaignFacade(s);

        var map = facade.ReadStarMap();
        Check("星图快照包含世界星点参数与真实资源", map != null && map.Nodes.Length == 6 &&
            map.WorldSeed == 20261222 && map.WorldStarCount == 1600 && map.Alloy == 200);
        var kaila = map != null ? Array.Find(map.Nodes, n => n.SystemId == "sys.kaila") : null;
        var zhongzhou = map != null ? Array.Find(map.Nodes, n => n.SystemId == "sys.zhongzhou") : null;
        Check("星图节点局部星群映射到固定副本", kaila != null && zhongzhou != null &&
            kaila.LocalBodies.Length == 6 && zhongzhou.LocalBodies.Length == 8 &&
            Array.TrueForAll(kaila.LocalBodies, b => Math.Abs(b.OffsetX) <= 1f && Math.Abs(b.OffsetZ) <= 1f) &&
            kaila.LocalBodies[0].OffsetX != zhongzhou.LocalBodies[0].OffsetX,
            kaila == null ? "kaila=null" : kaila.LocalBodies.Length + "/" + (zhongzhou != null ? zhongzhou.LocalBodies.Length : -1));

        BattlefieldLayoutDefinition zLayout;
        battlefields.TryGet("battlefield.zhongzhou_gate", out zLayout);
        BattlefieldLayoutDefinition lLayout;
        battlefields.TryGet("battlefield.luanliu_turbulence", out lLayout);

        var requestA = new BattleLaunchRequest
        {
            TargetSystemId = new EntityId("sys.zhongzhou"),
            EnemyShipIds = new[] { new EntityId("e.1"), new EntityId("e.2"), new EntityId("e.3") }
        };
        var specA = facade.LaunchBattle(requestA);
        var specA2 = facade.LaunchBattle(new BattleLaunchRequest
        {
            TargetSystemId = new EntityId("sys.zhongzhou"),
            EnemyShipIds = new[] { new EntityId("e.1"), new EntityId("e.2"), new EntityId("e.3") }
        });
        Check("同一副本连续开战地图固定", specA.Obstacles != null && specA2.Obstacles != null &&
            zLayout != null && specA.Obstacles.Length == zLayout.Obstacles.Length &&
            specA.BattlefieldRadiusKm == zLayout.RadiusKm &&
            Math.Abs(specA.Starlight01 - 0.30f) < 1e-3f &&
            specA.Obstacles.Length == specA2.Obstacles.Length &&
            ObstacleEqual(specA.Obstacles, specA2.Obstacles),
            "count=" + (specA.Obstacles != null ? specA.Obstacles.Length : -1));

        var specB = facade.LaunchBattle(new BattleLaunchRequest
        {
            TargetSystemId = new EntityId("sys.luanliu"),
            EnemyShipIds = new[] { new EntityId("e.1"), new EntityId("e.2"), new EntityId("e.3") }
        });
        Check("不同星系副本地图不同", lLayout != null && specB.Obstacles != null &&
            specB.Obstacles.Length == lLayout.Obstacles.Length &&
            specB.Obstacles.Length != specA.Obstacles.Length &&
            !ObstacleEqual(specA.Obstacles, specB.Obstacles) &&
            specB.TargetSystemId == new EntityId("sys.luanliu"),
            "countA=" + specA.Obstacles.Length + " countB=" + (specB.Obstacles != null ? specB.Obstacles.Length : -1));

        Check("固定副本中心半径与快照一致", zLayout != null &&
            specA.BattlefieldCenterKm.X == zLayout.CenterKm.X &&
            specA.BattlefieldCenterKm.Z == zLayout.CenterKm.Z &&
            specA.BattlefieldRadiusKm == zLayout.RadiusKm);
    }

    private static bool ObstacleEqual(BattlefieldObstacle[] a, BattlefieldObstacle[] b)
    {
        if (a == null || b == null || a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++)
            if (a[i].Id != b[i].Id || a[i].PositionKm.X != b[i].PositionKm.X ||
                a[i].PositionKm.Y != b[i].PositionKm.Y || a[i].PositionKm.Z != b[i].PositionKm.Z ||
                a[i].RadiusKm != b[i].RadiusKm) return false;
        return true;
    }

    private static void Main()
    {
        Console.WriteLine("=== StarPawn 关键契约测试 ===\n");

        TestCampaignAndContent();
        TestStoryContentAndRuntime();
        TestStoryResourceEffects();
        TestFixedBattlefieldsAndWorldProjection();
        TestCombatLaunchInterface();
        TestEquipmentAndCollection();
        TestEquipmentUpgradeRework();
        TestShopAndEscortStorage();
        TestPreBattleFleetFormation();
        TestSkillTreeAndPreBattle();
        TestRepair();
        TestMiningMiniGame();
        TestCombatMathAndTargeting();
        TestShieldArmorAndDamage();
        TestEnergyWeaponsAndTurrets();
        TestFlightAssist();
        TestPresentationAndMapProjection();
        TestNavigationAndObstacles();
        TestFleetAndEscort();
        TestVisibility();
        TestSkillUnitSquads();
        TestRemainingCombatRules();
        TestCountermeasuresAndSensors();
        TestBorderReconInterfaces();
        TestEscortMode();
        TestBeamAndReload();
        TestSkillBarGesturesAndWeaponFilter();
        TestGuidedWeaponsAndHeatMark();

        Console.WriteLine($"\n=== 结果：{_passed} 通过，{_failed} 失败 ===");
        Environment.Exit(_failed == 0 ? 0 : 1);
    }

    private static void TestBeamAndReload()
    {
        var destroyer = ShipCatalog.Builtin.Get("ship.d_destroyer");
        var turret = destroyer.Turrets[1];
        Check("武器：驱逐舰配有独立光束与实体炮座", turret.Kind == WeaponKind.Beam &&
            turret.Channel == DamageChannel.Beam && turret.ChargeSeconds == 1.5f && BattleRules.ValidateStats(destroyer).Success);

        const float dt = 1f / 30f;
        var w = new CombatWorld { Clock = new SimClock(0, dt) };
        var source = new CombatShip
        {
            Id = new EntityId("beam.source"), IsAlly = true, Stats = destroyer,
            Attitude = Quat.Identity, Hull = destroyer.MaxHull, Energy = destroyer.Power.Capacity
        };
        var target = new CombatShip
        {
            Id = new EntityId("beam.target"), Pos = new Vec3(0f, 0f, 60f), Stats = ShipCatalog.Builtin.Get("ship.a_patrol"),
            Attitude = Quat.Identity, Hull = 120f, HasShield = false
        };
        var second = new CombatShip
        {
            Id = new EntityId("beam.second"), Pos = new Vec3(10f, 0f, 60f), Stats = target.Stats,
            Attitude = Quat.Identity, Hull = 120f, HasShield = false
        };
        w.Ships.Add(source); w.Ships.Add(target); w.Ships.Add(second);
        DetectionSystem.Seed(w);
        source.ResetTurrets();
        void Ticks(int n, bool holding)
        {
            for (int i = 0; i < n; i++)
            {
                source.FireRequested = holding;
                WeaponSystem.Step(w, dt);
                w.Clock = w.Clock.Advance();
            }
        }

        float initialEnergy = source.Energy;
        source.LockedTargetId = target.Id;
        Ticks(1, true);
        Check("武器：同一触发键允许舰炮立即发射、光束独立蓄力",
            w.Shells.Count == 1 && source.TurretCharges[1].Elapsed > 0f && source.TurretReload[1] == 0f &&
            w.Events[0].Shot.Kind == WeaponKind.Cannon && !w.Events[0].Shot.ProjectileId.IsEmpty && target.Hull == 120f);
        w.Events.Clear();
        w.Shells.Clear();
        source.TurretReload[0] = source.TurretReload[2] = 60f;
        Ticks(18, true);
        Check("武器：未蓄满不结算，松开扳机清空进度",
            w.Events.Count == 0 && target.Hull == 120f && source.TurretCharges[1].Elapsed > 0f);
        Ticks(1, false);
        Check("武器：松开后蓄力归零", source.TurretCharges[1].Elapsed == 0f);
        Ticks(18, true);
        source.LockedTargetId = second.Id;
        Ticks(1, true);
        Check("武器：更换锁定目标从头蓄力", source.TurretCharges[1].TargetId == second.Id &&
            Math.Abs(source.TurretCharges[1].Elapsed - dt) < 1e-6f);
        source.LockedTargetId = default;
        Ticks(1, true);
        Check("武器：失锁清空蓄力并回报需要锁定", source.TurretCharges[1].Elapsed == 0f && source.TurretAims[1].RequiresLock);

        source.LockedTargetId = target.Id;
        Ticks(18, true);
        var rock = new Obstacle { Id = new EntityId("beam.cover"), Pos = new Vec3(0f, 0f, 30f), RadiusKm = 4f, Hull = 50f };
        w.Rocks.Add(rock);
        Ticks(45, true);
        Check("武器：仍有共享火控时，实体陨石也能中断光束",
            source.TurretAims[1].Obstructed && source.TurretCharges[1].Elapsed == 0f && rock.Hull == 50f && target.Hull == 120f &&
            Math.Abs(source.Energy - (initialEnergy - destroyer.Power.WeaponDrainPerShot)) < 1e-5f);
        w.Rocks.Clear();
        Ticks(44, true);
        Check("武器：遮挡解除后必须重新完整蓄力", target.Hull == 120f && source.TurretCharges[1].Elapsed > 1.4f);
        Ticks(1, true);
        var fire = w.Events.Find(e => e.Shot != null && e.Shot.Kind == WeaponKind.Beam);
        var hit = w.Events.Find(e => e.Kind == "Hit" && e.TargetId == target.Id);
        float expectedHull = 120f - turret.Damage * (1f - target.Stats.Armor.BeamDr);
        Check("武器：光束蓄满同一 tick 命中并走光束装甲，无弹丸且只扣一次电",
            fire != null && fire.Shot.ImpactPoint.HasValue && fire.Shot.ProjectileId.IsEmpty && w.Shells.Count == 0 &&
            hit != null && hit.At.Seconds == fire.At.Seconds && Math.Abs(target.Hull - expectedHull) < 1e-4f &&
            Math.Abs(source.Energy - (initialEnergy - 2f * destroyer.Power.WeaponDrainPerShot)) < 1e-5f);

        float reloadTotal = source.TurretReloadTotal[1];
        Ticks(20, false);
        float before = source.TurretReloadProgress(1);
        source.Power = new PowerAllocation { Weapons = 0.9f };
        Ticks(1, false);
        Check("武器：切能源档后本轮装填进度不回退、总时长不变",
            source.TurretReloadProgress(1) > before && source.TurretReloadTotal[1] == reloadTotal);
        Ticks(150, false);
        Ticks(45, true);
        Check("武器：新能源档从下一轮装填生效",
            Math.Abs(source.TurretReloadTotal[1] - turret.ReloadSeconds * (1.4f - 0.8f * source.Power.Weapons)) < 1e-5f);
    }

    private static void TestBorderReconInterfaces()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../content"));
        var ships = ShipCatalog.LoadDirectory(Path.Combine(root, "ships"), out _);
        var skills = SkillUnitCatalog.LoadDirectory(Path.Combine(root, "skill_units"), ships, out _);
        var counters = CountermeasureCatalog.LoadDirectory(Path.Combine(root, "countermeasures"), out _);
        var spec = BattleScenarioLoader.Load(root, BattleScenarioLoader.BorderRecon, ships, skills, counters);
        var facade = GameBootstrap.Create(contentRoot: root, scenarioId: BattleScenarioLoader.BorderRecon);
        var unitySpec = facade.LaunchDemoBattle();
        Check("关卡沙盒加载实际星系远景与近星光源", unitySpec.PrimaryStar?.Id == new EntityId("star.kaila.a") &&
            unitySpec.BackgroundStars.Length == 90 &&
            Vec3.Dot(unitySpec.BackgroundStars[unitySpec.PrimaryStar.Slot].OffsetKm.Normalized, unitySpec.ToPrimary) > 0.999999f);
        Check("边境侦察：Unity 和 CLI 读取同一份关卡和布局",
            BattleScenarioLoader.Describe(spec) == BattleScenarioLoader.Describe(unitySpec) && spec.BattleId != unitySpec.BattleId);

        // 星图 → 仿真接入：关卡 systemId 决定交战星系与恒星光照（光暴露的仿真输入）。
        Check("星图接入：关卡 systemId 写入交战星系",
            spec.TargetSystemId == new EntityId("sys.kaila") && spec.OriginSystemId == new EntityId("sys.kaila"),
            spec.TargetSystemId.ToString());
        Check("星图接入：凯拉星系恒星光照写入 spec",
            Math.Abs(spec.Starlight01 - 0.75f) < 1e-5f, spec.Starlight01.ToString("0.00"));
        var primary = spec.PrimaryStar;
        Check("凯拉：关卡、演示、内置星图共享主星，角半径与辐照度来自物理数据",
            primary != null && unitySpec.PrimaryStar?.Id == primary.Id &&
            spec.Lighting.Sources.Count == 3 && unitySpec.Lighting.Sources.Count == 3 &&
            spec.WeightedLightDirection.X == unitySpec.WeightedLightDirection.X &&
            new BuiltinStarMapSource().Get().Nodes[0].PrimaryStar.Id == primary.Id &&
            Math.Abs(primary.IrradianceWm2 - 1361) < 0.01 &&
            Math.Abs(primary.AngularRadiusRad - 0.00465) < 0.00001 &&
            Math.Abs(primary.LuminosityW / 3.828e26 - 1) < 1e-4);
        var distant = new PrimaryStar("star.test", "sys.test", "Test", "G2V", 0,
            primary.RadiusKm, primary.TemperatureK, 2 * primary.X, 2 * primary.Y, 2 * primary.Z);
        Check("凯拉：两倍距离的辐照度及未饱和光照均为四分之一",
            Math.Abs(4 * distant.IrradianceWm2 - primary.IrradianceWm2) < 1e-6 &&
            Math.Abs(4 * distant.Light01 - primary.Light01) < 1e-6);
        var changed = spec.ForSession(new EntityId("battle.test"), new EntityId("sys.zhongzhou"));
        Check("跨星系会话不携带原主星", changed.PrimaryStar == null &&
            changed.ToPrimary.SqrLength == 0 && changed.BackgroundStars.Length == 0);
        Check("星图接入：不同星系光照不同（接口可替换）",
            new StarMapLightSource(root).TryGet(new EntityId("sys.zhongzhou"), out var dimLight) &&
            Math.Abs(dimLight - 0.30f) < 1e-5f && Math.Abs(dimLight - spec.Starlight01) > 0.1f);
        // 注入替身：加载器必须用传入的 source，而不是自己读 JSON（否则接口形同虚设）。
        var stubSpec = BattleScenarioLoader.Load(root, BattleScenarioLoader.BorderRecon, ships, skills, counters,
            starlight: new FixedStarlightSource(0.42f));
        Check("星图接入：加载器消费注入的 IStarlightSource",
            Math.Abs(stubSpec.Starlight01 - 0.42f) < 1e-5f, stubSpec.Starlight01.ToString("0.00"));

        var first = facade.ReadBattleSnapshot();
        var commander = spec.Allies[0].ShipId;
        var flank = spec.Allies[1].ShipId;
        var near = spec.Enemies[0].ShipId;
        var far = spec.Enemies[1].ShipId;
        var map = new TacticalMapData();
        map.Reset(first);
        TacticalMapEntry Marker(EntityId id)
        {
            foreach (var entry in map.Entries) if (entry.Id == id) return entry;
            return null;
        }

        Check("边境侦察：遮挡参与 t=0 探测，近敌不可火控且远敌不出现在地图",
            first.Clock.Seconds == 0f && first.Obstacles.Length == spec.Obstacles.Length &&
            Marker(near) != null && !Marker(near).FireControlAvailable && Marker(far) == null &&
            facade.CheckBattleLock(commander, near).Error.Code == "TARGET_NOT_DETECTED");

        ShipSnapshot statusShip = Array.Find(first.Ships, s => s.ShipId == commander);
        Check("左下状态：快照导出耐久数值、最大航速与能源三路份额",
            statusShip != null && statusShip.MaxHull > 0f && statusShip.Hull > 0f &&
            Math.Abs(statusShip.Hull / statusShip.MaxHull - statusShip.Health01) < 0.01f &&
            statusShip.MaxSpeedKps > 0f &&
            Math.Abs(statusShip.PowerShield + statusShip.PowerWeapons + statusShip.PowerPropulsion - 1f) < 0.01f,
            statusShip == null ? "no ship" : "hull=" + statusShip.Hull.ToString("0.0") + "/" + statusShip.MaxHull.ToString("0.0") +
            " maxSpeed=" + statusShip.MaxSpeedKps + " power=" + statusShip.PowerShield + "/" + statusShip.PowerWeapons + "/" + statusShip.PowerPropulsion);

        var iconPolicy = new DefaultBattleIconVisibilityPolicy();
        var mapStyles = new DefaultMapIconStyleResolver(iconPolicy);
        var worldStyles = new DefaultWorldIconStyleResolver((source, target) => CommandResult.Ok(), iconPolicy);
        BattleIconDisplayContext NormalIcons() => new BattleIconDisplayContext(false, false, commander, default, commander, default);
        Check("图标接口：地图只画剪影不读血量，未火控敌舰用空心通用接触",
            mapStyles.TryResolve(Marker(near), NormalIcons(), out var firstVisual) &&
            firstVisual.Style == BattleIconStyle.Outline &&
            firstVisual.IconId == BattleIconIds.GenericContact && !firstVisual.ShowHealthBar);
        var sharedOnly = new PlayerContactSnapshot(new EntityId("enemy.shared.only"), VisibilityState.Detected,
            new Vec3(30f, 0f, 20f), new ContentId("ship.a_patrol"), DetectionChannel.Electromagnetic,
            true, true, 0.7f);
        Check("图标接口：视野从玩家共享接触生成，不要求当前操舰亲自发现",
            worldStyles.TryResolveContact(sharedOnly, NormalIcons(), out var sharedVisual) &&
            sharedVisual.Visible && sharedVisual.ShowHealthBar && Math.Abs(sharedVisual.Health01 - 0.7f) < 0.001f);
        bool mapChannelOk = mapStyles.TryResolve(Marker(near), NormalIcons(), out var channelMapVisual) &&
            channelMapVisual.Channel == Marker(near).DetectedBy;
        Check("接触通道：DetectedBy 进入世界/地图图标表现，三通道各有徽标 ID",
            sharedVisual.Channel == DetectionChannel.Electromagnetic && mapChannelOk &&
            BattleIconIds.ChannelIcon(DetectionChannel.Optical) == BattleIconIds.SignalOptical &&
            BattleIconIds.ChannelIcon(DetectionChannel.Thermal) == BattleIconIds.SignalThermal &&
            BattleIconIds.ChannelIcon(DetectionChannel.Electromagnetic) == BattleIconIds.SignalElectromagnetic &&
            BattleIconIds.ChannelIcon(DetectionChannel.None) == null,
            "world=" + sharedVisual.Channel + " map=" + channelMapVisual.Channel);
        var outOfRangeStyles = new DefaultWorldIconStyleResolver((source, target) =>
            CommandResult.Fail("LOCK_OUT_OF_RANGE", "测试射程外"), iconPolicy);
        Check("图标接口：不在当前操舰射程内的接触不画视野图标",
            !outOfRangeStyles.TryResolveContact(sharedOnly, NormalIcons(), out _));
        var scopedIcons = new BattleIconDisplayContext(true, false, commander, default, commander, default);
        Check("图标接口：望远镜开启时地图、视野与 HUD 图标全部隐藏",
            !mapStyles.TryResolve(Marker(near), scopedIcons, out _) &&
            !worldStyles.TryResolveContact(sharedOnly, scopedIcons, out _) &&
            !iconPolicy.ShowHudIcons(scopedIcons));

        Check("边境侦察：舰体、护盾、能源与未使用技能按操舰快照提供",
            first.Ships[0].HasShield && first.Ships[0].Health01 == 1f && first.Ships[0].Energy01 == 1f &&
            string.IsNullOrEmpty(BattleHudData.FindSkill(first, commander, BattleHudData.HeatFlare).DisabledReason) &&
            BattleHudData.ResolveWingman(first, commander, false).Action == WingmanAction.Deploy);

        var waypoint = spec.Waypoints[0].PositionKm;
        var nav = facade.SubmitCombatCommand(new SquadNavigationCommand
        {
            SquadIndex = 1, TargetX = waypoint.X, TargetY = waypoint.Y, TargetZ = waypoint.Z
        });
        BattleSnapshot afterFlank = first;
        for (int tick = 0; tick < 30 * 45; tick++)
        {
            facade.StepBattle();
            if (!facade.CheckBattleLock(commander, near).Success) continue;
            afterFlank = facade.ReadBattleSnapshot();
            break;
        }
        map.Refresh(afterFlank);
        // 不只断言导航命令被接受：还要确认第二分队主舰确实位移、朝航点方向移动。
        ShipSnapshot flankShip = null;
        foreach (var s in afterFlank.Ships) if (s.ShipId == flank) { flankShip = s; break; }
        var flankSpawn = spec.Allies[1].Spawn;
        float moved = flankShip == null ? 0f : (float)Math.Sqrt(
            Math.Pow(flankShip.X - flankSpawn.X, 2) + Math.Pow(flankShip.Z - flankSpawn.Z, 2));
        Check("边境侦察：第二分队确实执行绕行导航（位移可观测）",
            nav.Success && moved > 5f,
            "位移 " + moved.ToString("0.0") + " km，时刻 " + afterFlank.Clock.Seconds.ToString("0.00") + " s");
        Check("边境侦察：第二分队绕开陨石后，同一接触切换为可火控",
            nav.Success && afterFlank.Clock.Seconds > 0f && Marker(near) != null && Marker(near).FireControlAvailable,
            "交接时刻 " + afterFlank.Clock.Seconds.ToString("0.00") + " s");
        Check("图标接口：有火控敌舰在地图用实心舰型、视野用同一舰型且带血条",
            mapStyles.TryResolve(Marker(near), NormalIcons(), out var fireMapVisual) &&
            fireMapVisual.Style == BattleIconStyle.Solid && fireMapVisual.FallbackIconId == BattleIconIds.Patrol &&
            !fireMapVisual.ShowHealthBar && worldStyles.TryResolveContact(
                Array.Find(afterFlank.PlayerContacts, c => c.ShipId == near), NormalIcons(), out var fireWorldVisual) &&
            fireWorldVisual.Style == BattleIconStyle.Solid && fireWorldVisual.FallbackIconId == BattleIconIds.Patrol &&
            fireWorldVisual.ShowHealthBar);

        var locked = facade.SubmitCombatCommand(new LockTargetCommand { ShipId = flank, TargetId = near });
        bool cannonFire = false, beamFire = false;
        for (int tick = 0; tick < 120 && !(cannonFire && beamFire); tick++)
        {
            facade.SubmitCombatCommand(new FireCommand { ShipId = flank });
            facade.StepBattle();
            foreach (var e in facade.DrainBattleEvents())
            {
                if (e.SourceId != flank || e.Shot == null) continue;
                cannonFire |= e.Shot.Kind == WeaponKind.Cannon;
                beamFire |= e.Shot.Kind == WeaponKind.Beam && e.TargetId == near && e.Shot.ImpactPoint.HasValue;
            }
        }
        Check("边境侦察：驱逐舰走正常命令入口发射实体炮和光束", locked.Success && cannonFire && beamFire,
            "lock=" + locked.Success + " cannon=" + cannonFire + " beam=" + beamFire);

        var contactExample = new BattleSnapshot
        {
            BattlefieldCenterKm = first.BattlefieldCenterKm, BattlefieldRadiusKm = first.BattlefieldRadiusKm,
            Ships = afterFlank.Ships,
            PlayerContacts = new[] { new PlayerContactSnapshot(near, VisibilityState.LastKnown, new Vec3(12f, 3f, 45f),
                default, DetectionChannel.Electromagnetic, false, false, null, 28.4f) }
        };
        map.Refresh(contactExample);
        Check("边境侦察：失联仅使用接触里的冻结坐标，隐藏血量与火控",
            Marker(near) != null && Marker(near).IsGhost && Marker(near).WorldPositionKm.X == 12f &&
            !Marker(near).HullIntegrity01.HasValue && !Marker(near).FireControlAvailable);
        Check("图标接口：失联残影在地图统一灰显通用接触，不泄露舰型且不进视野",
            mapStyles.TryResolve(Marker(near), NormalIcons(), out var ghostVisual) &&
            ghostVisual.Style == BattleIconStyle.Ghost && ghostVisual.IconId == BattleIconIds.GenericContact &&
            ghostVisual.Channel == DetectionChannel.None &&
            !ghostVisual.ShowHealthBar && !worldStyles.TryResolveContact(
                contactExample.PlayerContacts[0], NormalIcons(), out _));
        map.Reset(afterFlank);
        Check("边境侦察：重开地图后重现的接触恢复可火控样式", Marker(near) != null && !Marker(near).IsGhost && Marker(near).FireControlAvailable);
        contactExample.PlayerContacts = Array.Empty<PlayerContactSnapshot>();
        map.Refresh(contactExample);
        Check("边境侦察：接触过期后不会从物理实体列表重新出现在地图", Marker(near) == null && Marker(far) == null);

        var runtime = new CombatRuntime();
        foreach (var skill in spec.SkillUnits)
            if (skill.Id == BattleHudData.Wingman) skill.LifetimeSeconds = 1f;
        runtime.Initialize(spec);
        var release = runtime.Submit(new DeploySkillUnitCommand
        {
            ShipId = commander, DefinitionId = BattleHudData.Wingman, TargetX = 25f, TargetZ = 10f
        });
        runtime.Submit(new ActivateCountermeasureCommand { ShipId = commander, DefinitionId = BattleHudData.HeatFlare });
        runtime.Step();
        var deployed = runtime.ReadSnapshot();
        var activeFlare = BattleHudData.FindSkill(deployed, commander, BattleHudData.HeatFlare);
        Check("边境侦察：对抗措施生效和冷却同时独立显示，切队读取该舰的状态",
            activeFlare.ActiveRemainingSeconds > 0f && activeFlare.CooldownRemainingSeconds > 0f &&
            string.IsNullOrEmpty(BattleHudData.FindSkill(deployed, flank, BattleHudData.HeatFlare).DisabledReason));
        var take = BattleHudData.ResolveWingman(deployed, commander, false);
        var takeover = runtime.Submit(new ControlSkillUnitCommand { ShipId = take.LeaderId, TakeControl = true });
        var controlled = BattleHudData.ResolveWingman(runtime.ReadSnapshot(), take.LeaderId, false);
        Check("边境侦察：僚机动作从部署经接管切到释放，保留技能所属舰的冷却",
            release.Success && takeover.Success && take.Action == WingmanAction.TakeControl && controlled.Action == WingmanAction.Release &&
            controlled.LeaderId == take.LeaderId && controlled.Status.OwnerShipId == commander && controlled.Status.CooldownRemainingSeconds > 0f);
        for (int tick = 0; tick < 45; tick++) runtime.Step();
        var cooled = runtime.ReadSnapshot();
        var cooldown = BattleHudData.ResolveWingman(cooled, commander, false);
        Check("边境侦察：僚机回收后仍在冷却，接管和活跃小队均清空",
            cooled.ControlledWingmanId.IsEmpty && cooled.AvailableWingmanLeaderId.IsEmpty &&
            cooldown.Action == WingmanAction.Unavailable && cooldown.Status.CooldownRemainingSeconds > 0f);
        runtime.Initialize(spec);
        Check("边境侦察：重开后技能重新就绪", BattleHudData.ResolveWingman(runtime.ReadSnapshot(), commander, false).Action == WingmanAction.Deploy);
    }

    private static void TestEscortMode()
    {
        string shipsDir = FindContentShipsDir();
        if (shipsDir == null) { Check("护航模式测试需要 content 目录", false); return; }
        string root = Directory.GetParent(shipsDir).FullName;
        var ships = ShipCatalog.LoadDirectory(Path.Combine(root, "ships"), out _);
        var skills = SkillUnitCatalog.LoadDirectory(Path.Combine(root, "skill_units"), ships, out _);
        var counters = CountermeasureCatalog.LoadDirectory(Path.Combine(root, "countermeasures"), out _);

        bool UsesBaseStats(FleetEntry e)
        {
            if (e == null || e.Stats == null) return false;
            ResolvedShipStats baseStats;
            if (!ships.TryGet(e.DefinitionId.ToString(), out baseStats) || baseStats == null) return false;
            if (Math.Abs(e.Stats.MaxHull - baseStats.MaxHull) > 1e-3f ||
                Math.Abs(e.Stats.GunDamage - baseStats.GunDamage) > 1e-3f ||
                Math.Abs(e.Stats.ReloadSeconds - baseStats.ReloadSeconds) > 1e-3f ||
                Math.Abs(e.Stats.Accuracy01 - baseStats.Accuracy01) > 1e-4f) return false;
            if (Math.Abs(e.Stats.Shield.FrontDr - baseStats.Shield.FrontDr) > 1e-4f ||
                Math.Abs(e.Stats.Shield.SideDr - baseStats.Shield.SideDr) > 1e-4f ||
                Math.Abs(e.Stats.Shield.RearDr - baseStats.Shield.RearDr) > 1e-4f ||
                Math.Abs(e.Stats.Overload.BufferCapacity - baseStats.Overload.BufferCapacity) > 1e-3f ||
                Math.Abs(e.Stats.Power.Capacity - baseStats.Power.Capacity) > 1e-3f ||
                Math.Abs(e.Stats.Power.RegenPerSec - baseStats.Power.RegenPerSec) > 1e-3f) return false;
            if (e.Stats.Turrets == null || baseStats.Turrets == null ||
                e.Stats.Turrets.Length != baseStats.Turrets.Length) return false;
            for (int i = 0; i < e.Stats.Turrets.Length; i++)
            {
                var t = e.Stats.Turrets[i];
                var bt = baseStats.Turrets[i];
                if (t == null || bt == null) return false;
                if (Math.Abs(t.Damage - bt.Damage) > 1e-3f ||
                    Math.Abs(t.ReloadSeconds - bt.ReloadSeconds) > 1e-3f) return false;
            }
            return true;
        }

        // 1. 场景配置：新地图、运输舰、固定航线与目标。
        var convoySpec = BattleScenarioLoader.Load(root, BattleScenarioLoader.ConvoyEscort, ships, skills, counters);
        var transportEntry = Array.Find(convoySpec.Allies, a => a != null && a.IsTransport);
        var gateLayout = new JsonBattlefieldSource(root);
        BattlefieldLayoutDefinition normalGate = null, escortMap = null;
        gateLayout.TryGet("battlefield.zhongzhou_gate", out normalGate);
        gateLayout.TryGet(convoySpec.BattlefieldLayout, out escortMap);
        Check("护航关卡：Escort 模式/运输舰/固定航线/友方目标",
            convoySpec.Objective != null && convoySpec.Objective.Mode == BattleMode.Escort &&
            convoySpec.Objective.Kind == "Escort" && transportEntry != null &&
            convoySpec.Objective.TargetId == transportEntry.ShipId &&
            convoySpec.Objective.Route != null && convoySpec.Objective.Route.Waypoints.Length == 4 &&
            convoySpec.Objective.Route.ArrivalRadiusKm > 0f &&
            Math.Abs(convoySpec.Objective.Route.Waypoints[0].X - transportEntry.Spawn.X) < 1e-4f &&
            Math.Abs(convoySpec.Objective.Route.Waypoints[0].Z - transportEntry.Spawn.Z) < 1e-4f,
            "mode=" + (convoySpec.Objective == null ? "null" : convoySpec.Objective.Mode.ToString()) +
            " transport=" + (transportEntry != null));
        Check("护航关卡：使用独立的新战场地图而非普通对战地图",
            convoySpec.BattlefieldLayout == "battlefield.zhongzhou_escort" &&
            escortMap != null && normalGate != null && escortMap.Id != normalGate.Id &&
            escortMap.Obstacles.Length != normalGate.Obstacles.Length &&
            convoySpec.Obstacles != null && convoySpec.Obstacles.Length == escortMap.Obstacles.Length &&
            convoySpec.TargetSystemId == new EntityId("sys.zhongzhou") &&
            convoySpec.Enemies.Length == 2,
            convoySpec.BattlefieldLayout + " obstacles=" +
            (convoySpec.Obstacles != null ? convoySpec.Obstacles.Length : -1));
        Check("护航增援配置：目标 2 / 8..20s 随机延迟 / 舰池 / 450s 时限",
            Math.Abs(StarPawn.Combat.Domain.Systems.ConvoySystem.CruiseSpeedKps - 5.5f / 4f) < 1e-6f &&
            convoySpec.Objective.TimeLimitSeconds == 450f &&
            convoySpec.EnemyReinforcement != null && convoySpec.EnemyReinforcement.Enabled &&
            convoySpec.EnemyReinforcement.TargetAliveEnemies == 2 &&
            convoySpec.EnemyReinforcement.MinDelaySeconds == 8f &&
            convoySpec.EnemyReinforcement.MaxDelaySeconds == 20f &&
            convoySpec.EnemyReinforcement.MinSpawnDistanceKm == 120f &&
            convoySpec.EnemyReinforcement.MaxSpawnDistanceKm == 260f &&
            convoySpec.EnemyReinforcement.MaxSpawns == 0 &&
            convoySpec.Enemies.Length == convoySpec.EnemyReinforcement.TargetAliveEnemies &&
            convoySpec.EnemyReinforcement.Templates != null &&
            convoySpec.EnemyReinforcement.Templates.Length == 4 &&
            Array.TrueForAll(convoySpec.EnemyReinforcement.Templates,
                t => t != null && t.Stats != null && !t.IsTransport && !t.FollowRoute &&
                     (t.DefinitionId == new ContentId("ship.a_patrol") ||
                      t.DefinitionId == new ContentId("ship.d_destroyer"))),
            convoySpec.EnemyReinforcement == null ? "reinforcement=null" :
            "target=" + convoySpec.EnemyReinforcement.TargetAliveEnemies +
            " delay=" + convoySpec.EnemyReinforcement.MinDelaySeconds + ".." + convoySpec.EnemyReinforcement.MaxDelaySeconds +
            " limit=" + convoySpec.Objective.TimeLimitSeconds);

        bool convoyTransportBase = transportEntry != null && UsesBaseStats(transportEntry);
        bool allEscortEnemiesBase = Array.TrueForAll(convoySpec.Enemies, UsesBaseStats) &&
            convoySpec.EnemyReinforcement != null &&
            Array.TrueForAll(convoySpec.EnemyReinforcement.Templates, UsesBaseStats);
        var borderBaseSpec = BattleScenarioLoader.Load(root, BattleScenarioLoader.BorderRecon, ships, skills, counters);
        bool otherScenariosBase = borderBaseSpec.Allies != null && Array.TrueForAll(borderBaseSpec.Allies, UsesBaseStats) &&
            borderBaseSpec.Enemies != null && Array.TrueForAll(borderBaseSpec.Enemies, UsesBaseStats);
        Check("护航关卡：敌舰与运输舰数值保持基础舰体配置（未削弱/增强）",
            convoyTransportBase && allEscortEnemiesBase && otherScenariosBase,
            "transport=" + convoyTransportBase + " enemies=" + allEscortEnemiesBase +
            " others=" + otherScenariosBase);

        var story = new JsonStoryDefinitionSource(root).Get();
        var starMapDef = new JsonStarMapSource(root).Get();
        var convoyStoryBattle = story.Nodes["ch1.briefing_convoy"].Battle;
        var convoyMission = Array.Find(starMapDef.Missions, m => m.Key == "convoy_escort");
        Check("护航关卡：剧情与星图都接入护航场景/新地图",
            convoyStoryBattle != null && convoyStoryBattle.ScenarioId == BattleScenarioLoader.ConvoyEscort &&
            convoyMission != null && convoyMission.BattlefieldId == "battlefield.zhongzhou_escort" &&
            new BuiltinStarMapSource().Get().Missions[1].BattlefieldId == "battlefield.zhongzhou_escort");

        // 2. 3D 世界虚线切分：每段长度不超过 dash，端点落在航线折线上。
        var dashes = StarPawn.Presentation.ConvoyRouteGeometry.BuildDashes(convoySpec.Objective.Route);
        bool dashesValid = dashes.Count > 20;
        for (int i = 0; i < dashes.Count; i++)
        {
            float len = Vec3.Distance(dashes[i].A, dashes[i].B);
            dashesValid &= len > 0f && len <= StarPawn.Presentation.ConvoyRouteGeometry.DashLengthKm + 1e-3f;
        }
        Check("护航航线：3D 虚线由多段短线构成且不越过航段长度",
            dashesValid, "dashes=" + dashes.Count);

        // 3. 最小真实战斗：运输舰沿固定航线推进，抵达终点判胜。
        const float dt = 1f / 30f;
        var playerId = new EntityId("escort.player");
        var transportId = new EntityId("escort.transport");
        var enemyId = new EntityId("escort.enemy");
        var testRoute = new BattleRoute
        {
            RouteId = "route.unit",
            ArrivalRadiusKm = 5f,
            Waypoints = new[] { new Vec3(0f, 0f, 0f), new Vec3(20f, 5f, 0f), new Vec3(40f, 0f, 0f) }
        };
        BattleStartSpec MakeEscortSpec()
        {
            return new BattleStartSpec
            {
                BattleId = new EntityId("battle.escort.test." + Guid.NewGuid().ToString("N").Substring(0, 6)),
                MissionId = "mission.first_contact",
                FixedStep = dt,
                RandomSeed = 12345,
                AsteroidCount = 0,
                BattlefieldCenterKm = new Vec3(0f, 0f, 0f),
                BattlefieldRadiusKm = 1000f,
                Obstacles = new BattlefieldObstacle[0],
                Objective = new BattleObjective
                {
                    Kind = "Escort", Mode = BattleMode.Escort, TargetId = transportId,
                    TimeLimitSeconds = 60f, Route = testRoute
                },
                Allies = new[]
                {
                    new FleetEntry
                    {
                        ShipId = playerId, DefinitionId = new ContentId("ship.g_cruiser"),
                        Role = CombatSquadRole.Flagship, SquadIndex = 0,
                        Spawn = new SpawnPoint(-12f, 0f, 0f, 0f, 0f, 0f),
                        Stats = ships.Get("ship.g_cruiser"), InheritedHull01 = 1f
                    },
                    new FleetEntry
                    {
                        ShipId = transportId, DefinitionId = new ContentId("ship.g_cruiser"),
                        Role = CombatSquadRole.Carrier, SquadIndex = 0,
                        Spawn = new SpawnPoint(0f, 0f, 0f, 0f, 0f, 0f),
                        Stats = ships.Get("ship.g_cruiser"), InheritedHull01 = 1f,
                        IsTransport = true, FollowRoute = true
                    }
                },
                Enemies = new[]
                {
                    new FleetEntry
                    {
                        ShipId = enemyId, DefinitionId = new ContentId("ship.a_patrol"),
                        Role = CombatSquadRole.Flagship, SquadIndex = 1,
                        Spawn = new SpawnPoint(0f, 0f, 950f, 180f, 0f, 0f),
                        Stats = ships.Get("ship.a_patrol"), InheritedHull01 = 1f
                    }
                }
            };
        }

        var escortRuntime = new CombatRuntime();
        var runtimeSpec = MakeEscortSpec();
        escortRuntime.Initialize(runtimeSpec);
        var initialSnap = escortRuntime.ReadSnapshot();
        var initialTransport = Array.Find(initialSnap.Ships, s => s.ShipId == transportId);
        var convoyInitial = initialSnap.Convoy;
        var blockedHelm = escortRuntime.Submit(new HelmCommand { ShipId = transportId, Thrust = 1f });
        float startX = initialTransport != null ? initialTransport.X : 0f;
        float progressBefore = convoyInitial != null ? convoyInitial.Progress01 : 0f;
        float progressMid = 0f;
        float speedMid = -1f;
        for (int tick = 0; tick < 1000 && !escortRuntime.TryGetResult(out _); tick++)
        {
            escortRuntime.Step();
            if (tick == 420)
            {
                var mid = escortRuntime.ReadSnapshot();
                progressMid = mid.Convoy != null ? mid.Convoy.Progress01 : 0f;
                var midTransport = Array.Find(mid.Ships, s => s.ShipId == transportId);
                speedMid = midTransport != null ? midTransport.Speed : -1f;
            }
        }
        var finalSnap = escortRuntime.ReadSnapshot();
        var finalTransport = Array.Find(finalSnap.Ships, s => s.ShipId == transportId);
        bool gotResult = escortRuntime.TryGetResult(out var escortResult);
        Check("护航运行时：运输舰不可被玩家操纵且沿固定航线连续推进",
            initialSnap.Convoy != null && initialTransport != null &&
            initialTransport.UnitKind == UnitKind.Transport &&
            initialTransport.LockPermission == LockPermission.RegularLockable &&
            initialSnap.Convoy.StartKm.X == 0f && initialSnap.Convoy.DestinationKm.X == 40f &&
            !blockedHelm.Success && blockedHelm.Error.Code == "SHIP_NOT_COMMANDABLE" &&
            finalTransport != null && finalTransport.X > startX + 30f &&
            progressBefore == 0f && progressMid > 0f && progressMid < 1f &&
            Math.Abs(speedMid - StarPawn.Combat.Domain.Systems.ConvoySystem.CruiseSpeedKps) < 1e-3f &&
            finalSnap.Convoy.Progress01 >= 0.999f,
            "blocked=" + blockedHelm.Error.Code + " x=" + (finalTransport != null ? finalTransport.X : -1f) +
            " mid=" + progressMid.ToString("0.00") + " speed=" + speedMid.ToString("0.000"));
        Check("护航运行时：运输舰抵达终点才判胜，且不写入永久舰队战损结果",
            gotResult && escortResult.Victory && escortResult.ObjectivesComplete &&
            escortResult.ConvoyArrived && !escortResult.ConvoyTargetLost &&
            finalSnap.Phase == BattlePhase.Victory &&
            Vec3.Distance(new Vec3(finalTransport.X, finalTransport.Y, finalTransport.Z), testRoute.Waypoints[2]) <=
                testRoute.ArrivalRadiusKm &&
            !Array.Exists(escortResult.ShipOutcomes, o => o.ShipId == transportId) &&
            !Array.Exists(escortResult.LostAllyIds, id => id == transportId),
            "victory=" + (gotResult && escortResult.Victory) + " arrived=" + (gotResult && escortResult.ConvoyArrived));

        // 4. 敌人全灭不会让护航提前结束；运输舰被击沉才判负。
        {
            var spec = MakeEscortSpec();
            var world = new CombatWorld { Spec = spec, Clock = new SimClock(0, dt) };
            var flagship = new CombatShip
            {
                Id = playerId, IsAlly = true, UnitKind = UnitKind.Core, Role = CombatSquadRole.Flagship,
                LockPermission = LockPermission.RegularLockable, Stats = ships.Get("ship.g_cruiser"),
                Hull = ships.Get("ship.g_cruiser").MaxHull, Pos = new Vec3(-12f, 0f, 0f)
            };
            var transport = new CombatShip
            {
                Id = transportId, IsAlly = true, UnitKind = UnitKind.Transport, Role = CombatSquadRole.Carrier,
                LockPermission = LockPermission.RegularLockable, Stats = ships.Get("ship.g_cruiser"),
                Hull = ships.Get("ship.g_cruiser").MaxHull, Pos = new Vec3(0f, 0f, 0f),
                IsConvoyTransport = true, RouteFollower = true, FormationKinematic = true
            };
            world.Ships.Add(flagship);
            world.Ships.Add(transport);
            ConvoySystem.Initialize(world);
            ObjectiveSystem.Step(world, dt);
            bool stillRunningWithoutEnemies = world.Phase == BattlePhase.Running;
            transport.Pos = testRoute.Waypoints[2];
            world.Convoy.Arrived = true;
            ObjectiveSystem.Step(world, dt);
            bool arrivedVictory = world.Phase == BattlePhase.Victory;
            var transportResult = ObjectiveSystem.BuildResult(world);
            world.Phase = BattlePhase.Running;
            world.Convoy.Arrived = false;
            transport.Pos = testRoute.Waypoints[1];
            transport.Hull = 0f;
            ObjectiveSystem.Step(world, dt);
            var lostResult = ObjectiveSystem.BuildResult(world);
            Check("护航胜负：敌方全灭不提前胜利；抵达才胜，运输舰阵亡判负",
                stillRunningWithoutEnemies && arrivedVictory &&
                transportResult.ConvoyArrived && !transportResult.ConvoyTargetLost &&
                world.Phase == BattlePhase.Defeat && lostResult.ConvoyTargetLost &&
                !lostResult.ConvoyArrived,
                "noEnemy=" + stillRunningWithoutEnemies + " arrived=" + arrivedVictory +
                " lost=" + lostResult.ConvoyTargetLost);
        }

        // 5. 敌方 AI 优先选择运输舰作为目标。
        {
            var spec = MakeEscortSpec();
            var world = new CombatWorld { Spec = spec, Clock = new SimClock(0, dt) };
            var flagship = new CombatShip
            {
                Id = playerId, IsAlly = true, UnitKind = UnitKind.Core, Role = CombatSquadRole.Flagship,
                LockPermission = LockPermission.RegularLockable, Stats = ships.Get("ship.g_cruiser"),
                Hull = ships.Get("ship.g_cruiser").MaxHull, Pos = new Vec3(100f, 0f, 0f)
            };
            var transport = new CombatShip
            {
                Id = transportId, IsAlly = true, UnitKind = UnitKind.Transport, Role = CombatSquadRole.Carrier,
                LockPermission = LockPermission.RegularLockable, Stats = ships.Get("ship.g_cruiser"),
                Hull = ships.Get("ship.g_cruiser").MaxHull, Pos = new Vec3(100f, 0f, 0f),
                IsConvoyTransport = true, RouteFollower = true, FormationKinematic = true
            };
            var enemy = new CombatShip
            {
                Id = enemyId, IsAlly = false, UnitKind = UnitKind.Core, Role = CombatSquadRole.Flagship,
                LockPermission = LockPermission.RegularLockable, Stats = ships.Get("ship.a_patrol"),
                Hull = ships.Get("ship.a_patrol").MaxHull, Pos = new Vec3(0f, 0f, 0f),
                Attitude = Quat.FromEulerDeg(180f, 0f, 0f)
            };
            world.Ships.Add(flagship);
            world.Ships.Add(transport);
            world.Ships.Add(enemy);
            ConvoySystem.Initialize(world);
            flagship.Pos = new Vec3(100f, 0f, 0f);
            transport.Pos = new Vec3(100f, 0f, 0f);
            DetectionSystem.Seed(world);
            SimpleEnemyController.Step(world);
            Check("护航 AI：敌方优先锁定并攻击运输舰",
                enemy.AutoFireTargetId == transportId && enemy.HasAim,
                "target=" + enemy.AutoFireTargetId);
        }

        // 6. 战役门面 + Bootstrap 场景源：选择舰队 + 固定运输舰/敌人/新地图正确合并。
        {
            var services = new GameServices
            {
                Navigation = new StarPawn.Navigation.Domain.FakeNavigationService(new EntityId("sys.kaila")),
                Fleet = new StarPawn.Fleet.Domain.FakeFleetService(),
                Economy = new StarPawn.Economy.Domain.FakeEconomyService(false),
                Progression = new StarPawn.Progression.Domain.FakeProgressionService(),
                Relations = new StarPawn.Relations.Domain.FakeRelationsService(),
                Narrative = new StarPawn.Narrative.Domain.FakeNarrativeRuntime(),
                Combat = new CombatRuntime(),
                Ships = ships,
                SkillUnits = skills,
                Countermeasures = counters,
                StarMaps = new JsonStarMapSource(root),
                Battlefields = new JsonBattlefieldSource(root),
                Scenarios = new BattleScenarioCatalog(root, ships, skills, counters),
                Advisor = new StarPawn.Officer.Domain.RuleBasedOfficer()
            };
            var facade = new CampaignFacade(services);
            var launched = facade.LaunchBattle(new BattleLaunchRequest
            {
                ScenarioId = BattleScenarioLoader.ConvoyEscort,
                MaxAllyShips = 6,
                MaxAllyFlagships = 2,
                EnemyShipIds = new[] { new EntityId("enemy.ignored") }
            });
            var playerAllies = Array.FindAll(launched.Allies, a => a != null && !a.IsTransport);
            var scenarioTransport = Array.Find(launched.Allies, a => a != null && a.IsTransport);
            var snapBefore = facade.ReadBattleSnapshot();
            for (int i = 0; i < 30; i++) facade.StepBattle();
            var snapAfter = facade.ReadBattleSnapshot();
            Check("护航门面：并入玩家舰队与运输舰、替换为新地图和场景敌人",
                launched.ScenarioId == BattleScenarioLoader.ConvoyEscort &&
                launched.Objective.Mode == BattleMode.Escort &&
                launched.BattlefieldLayout == "battlefield.zhongzhou_escort" &&
                launched.TargetSystemId == new EntityId("sys.zhongzhou") &&
                launched.Obstacles != null && launched.Obstacles.Length == 10 &&
                launched.MaxAllyShips == 6 && playerAllies.Length > 0 && playerAllies.Length <= 6 &&
                scenarioTransport != null &&
                scenarioTransport.Spawn.X == launched.Objective.Route.Waypoints[0].X &&
                scenarioTransport.Spawn.Z == launched.Objective.Route.Waypoints[0].Z &&
                launched.Enemies.Length == 2 && !Array.Exists(launched.Enemies, e => e.ShipId == new EntityId("enemy.ignored")),
                "allies=" + playerAllies.Length + " map=" + launched.BattlefieldLayout +
                " enemies=" + launched.Enemies.Length);
            Check("护航门面：增援规则与 450 秒时限带入战斗输入",
                launched.EnemyReinforcement != null && launched.EnemyReinforcement.Enabled &&
                launched.EnemyReinforcement.TargetAliveEnemies == 2 &&
                launched.EnemyReinforcement.MinDelaySeconds == 8f &&
                launched.EnemyReinforcement.MaxDelaySeconds == 20f &&
                launched.EnemyReinforcement.Templates != null &&
                launched.EnemyReinforcement.Templates.Length == 4 &&
                launched.Objective.TimeLimitSeconds == 450f,
                "reinforcement=" + (launched.EnemyReinforcement == null ? "null" :
                    launched.EnemyReinforcement.TargetAliveEnemies + "/" + launched.EnemyReinforcement.Templates.Length) +
                " limit=" + launched.Objective.TimeLimitSeconds);
            Check("护航门面：敌舰与运输舰保持基础舰体数值带入战斗输入",
                launched.Enemies.Length == 2 && Array.TrueForAll(launched.Enemies, UsesBaseStats) &&
                scenarioTransport != null && UsesBaseStats(scenarioTransport),
                scenarioTransport == null ? "no-transport" :
                "transportHull=" + (scenarioTransport.Stats != null ? scenarioTransport.Stats.MaxHull : -1f) +
                " enemies=" + launched.Enemies.Length);
            Check("护航门面：地图/快照携带航线与起终点，运输舰按航线移动",
                snapBefore != null && snapBefore.Convoy != null &&
                snapBefore.Convoy.Route != null && snapBefore.Convoy.Route.Waypoints.Length == 4 &&
                snapAfter != null && snapAfter.Convoy != null &&
                snapAfter.Convoy.Progress01 > 0f &&
                snapAfter.Convoy.DistanceToDestinationKm < snapBefore.Convoy.DistanceToDestinationKm &&
                snapAfter.Convoy.StartKm.X == -230f && snapAfter.Convoy.DestinationKm.X == 170f,
                snapBefore == null || snapBefore.Convoy == null ? "no-convoy" :
                "before=" + snapBefore.Convoy.Progress01 + " after=" + snapAfter.Convoy.Progress01);
            var mapData = new StarPawn.Presentation.TacticalMapData();
            mapData.Reset(snapAfter);
            bool transportMarkerOnMap = false;
            foreach (var entry in mapData.Entries)
                if (entry != null && entry.Id == scenarioTransport.ShipId &&
                    entry.UnitKind == UnitKind.Transport && entry.IsAlly) transportMarkerOnMap = true;
            Check("护航地图数据：保留起点/终点与航线虚线绘制依据",
                mapData.Route != null && mapData.Route.Waypoints.Length == 4 &&
                mapData.Convoy != null && mapData.Convoy.StartKm.X == -230f &&
                mapData.Convoy.DestinationKm.X == 170f && transportMarkerOnMap,
                mapData.Route == null ? "route=null" : "entries=" + mapData.Entries.Count);
        }

        // 7. 剧情 → 星图任务 → 战前选舰 → 护航关卡完整链路（使用真实剧情运行时）。
        {
            var storyServices = new GameServices
            {
                Navigation = new StarPawn.Navigation.Domain.FakeNavigationService(new EntityId("sys.kaila")),
                Fleet = new StarPawn.Fleet.Domain.FakeFleetService(),
                Economy = new StarPawn.Economy.Domain.FakeEconomyService(false),
                Progression = new StarPawn.Progression.Domain.FakeProgressionService(),
                Relations = new StarPawn.Relations.Domain.FakeRelationsService(),
                Narrative = new StarPawn.Narrative.Domain.DataDrivenNarrativeRuntime(story),
                Combat = new FakeCombatRuntime(),
                Ships = ships,
                SkillUnits = skills,
                Countermeasures = counters,
                StarMaps = new JsonStarMapSource(root),
                Battlefields = new JsonBattlefieldSource(root),
                Scenarios = new BattleScenarioCatalog(root, ships, skills, counters),
                Advisor = new StarPawn.Officer.Domain.RuleBasedOfficer()
            };
            var storyFacade = new CampaignFacade(storyServices);
            storyFacade.StartCampaign();
            storyFacade.ChooseStoryOption(new StoryChoiceId("obey"));
            storyFacade.ChooseStoryOption(new StoryChoiceId("accept_sortie"));
            storyFacade.PrepareStoryBattle();
            var firstSpec = storyFacade.LaunchBattle(new BattleLaunchRequest
            {
                EnemyShipIds = new[] { new EntityId("enemy.story.first") },
                MaxAllyShips = 6, MaxAllyFlagships = 2
            });
            FinishBattle(storyServices, storyFacade, firstSpec.BattleId);
            storyFacade.SettleBattle(firstSpec.BattleId);
            storyFacade.ChooseStoryOption(new StoryChoiceId("report_merit"));
            Check("护航剧情链路：首胜后回到 hub 且星图任务引用新地图",
                storyFacade.ReadStory().NodeId == "ch1.hub" &&
                storyFacade.ReadStarMap() != null &&
                Array.Find(storyFacade.ReadStarMap().Missions, m => m.Key == "convoy_escort").BattlefieldId ==
                    "battlefield.zhongzhou_escort");
            var startedConvoy = storyFacade.StartStarMapMission("convoy_escort");
            var convoyStoryView = storyFacade.ReadStory();
            Check("护航剧情链路：星图任务进入护航简报并携带场景 ID",
                startedConvoy.Success && convoyStoryView.NodeId == "ch1.briefing_convoy" &&
                convoyStoryView.Battle != null &&
                convoyStoryView.Battle.ScenarioId == BattleScenarioLoader.ConvoyEscort,
                startedConvoy.Error.Code + " node=" + convoyStoryView.NodeId);
            storyFacade.PrepareStoryBattle();
            storyServices.Combat = new CombatRuntime();
            var scenarioStorySpec = storyFacade.LaunchBattle(new BattleLaunchRequest
            {
                EnemyShipIds = new[] { new EntityId("enemy.story.ignored") },
                MaxAllyShips = 6, MaxAllyFlagships = 2
            });
            Check("护航剧情链路：真实运行时按剧情关卡启动并保留 convoy 状态",
                scenarioStorySpec.ScenarioId == BattleScenarioLoader.ConvoyEscort &&
                scenarioStorySpec.Objective.Mode == BattleMode.Escort &&
                scenarioStorySpec.Allies.Length > 1 &&
                Array.Exists(scenarioStorySpec.Allies, a => a.IsTransport) &&
                storyFacade.ReadBattleSnapshot().Convoy != null,
                scenarioStorySpec.BattlefieldLayout);
        }

        // 8. 敌军增援：维持约 2 艘存活、随机延迟后逐艘补充、生成点安全、随机源独立。
        {
            var patrolStats = ships.Get("ship.a_patrol");
            var destroyerStats = ships.Get("ship.d_destroyer");
            var transportStats = ships.Get("ship.g_cruiser");

            BattleStartSpec MakeReinforcementSpec(int seed, float minDelay, float maxDelay,
                bool enabled, int maxSpawns, int initialEnemies = 2)
            {
                var spec = MakeEscortSpec();
                spec.BattleId = new EntityId("battle.reinforcement." + seed + "." + (enabled ? "on" : "off") + "." + maxSpawns);
                spec.RandomSeed = seed;
                spec.BattlefieldCenterKm = new Vec3(0f, 0f, 0f);
                spec.BattlefieldRadiusKm = 200f;
                spec.Obstacles = new BattlefieldObstacle[0];
                spec.Objective.TimeLimitSeconds = 1000f;
                var initial = new FleetEntry[initialEnemies];
                for (int i = 0; i < initialEnemies; i++)
                {
                    initial[i] = new FleetEntry
                    {
                        ShipId = new EntityId("reinforcement.initial." + i),
                        DefinitionId = new ContentId("ship.a_patrol"),
                        Role = CombatSquadRole.Flagship,
                        SquadIndex = 1 + i,
                        Spawn = new SpawnPoint(i == 0 ? 20f : -20f, 0f, 20f, 180f, 0f, 0f),
                        AutoFire = false,
                        Stats = patrolStats,
                        InheritedHull01 = 1f
                    };
                }
                spec.Enemies = initial;
                spec.EnemyReinforcement = new EnemyReinforcementRule
                {
                    Enabled = enabled,
                    TargetAliveEnemies = 2,
                    MinDelaySeconds = minDelay,
                    MaxDelaySeconds = maxDelay,
                    MinSpawnDistanceKm = 30f,
                    MaxSpawnDistanceKm = 50f,
                    MaxSpawns = maxSpawns,
                    Templates = new[]
                    {
                        new FleetEntry
                        {
                            ShipId = new EntityId("reinforcement.template.0"),
                            DefinitionId = new ContentId("ship.a_patrol"),
                            Role = CombatSquadRole.Flagship,
                            Stats = patrolStats,
                            InheritedHull01 = 1f
                        },
                        new FleetEntry
                        {
                            ShipId = new EntityId("reinforcement.template.1"),
                            DefinitionId = new ContentId("ship.d_destroyer"),
                            Role = CombatSquadRole.Flagship,
                            Stats = destroyerStats,
                            InheritedHull01 = 1f
                        }
                    }
                };
                return spec;
            }

            CombatWorld MakeReinforcementWorld(BattleStartSpec spec, out CombatShip[] initialEnemies)
            {
                var w = new CombatWorld { Spec = spec, Clock = new SimClock(0, spec.FixedStep) };
                var transport = new CombatShip
                {
                    Id = new EntityId("escort.transport"),
                    IsAlly = true, UnitKind = UnitKind.Transport, Role = CombatSquadRole.Carrier,
                    LockPermission = LockPermission.RegularLockable, Stats = transportStats,
                    Hull = transportStats.MaxHull, Pos = new Vec3(0f, 0f, 0f),
                    IsConvoyTransport = true, RouteFollower = true, FormationKinematic = true
                };
                w.Ships.Add(transport);
                initialEnemies = new CombatShip[spec.Enemies.Length];
                for (int i = 0; i < spec.Enemies.Length; i++)
                {
                    var e = spec.Enemies[i];
                    var ship = new CombatShip
                    {
                        Id = e.ShipId, IsAlly = false, UnitKind = UnitKind.Core, Role = e.Role,
                        SquadIndex = e.SquadIndex, LockPermission = LockPermission.RegularLockable,
                        Stats = e.Stats, Hull = e.Stats.MaxHull,
                        Pos = new Vec3(e.Spawn.X, e.Spawn.Y, e.Spawn.Z)
                    };
                    initialEnemies[i] = ship;
                    w.Ships.Add(ship);
                }
                // 在出生通道上放两块陨石，验证增援不会刷进石头或贴得过近。
                w.Rocks.Add(new Obstacle
                {
                    Id = new EntityId("rock.reinforcement.a"), Pos = new Vec3(40f, 0f, 0f), RadiusKm = 15f,
                    Hull = 100000f, InitialHull = 100000f
                });
                w.Rocks.Add(new Obstacle
                {
                    Id = new EntityId("rock.reinforcement.b"), Pos = new Vec3(-40f, 0f, 0f), RadiusKm = 15f,
                    Hull = 100000f, InitialHull = 100000f
                });
                EnemyReinforcementSystem.Initialize(w);
                return w;
            }

            int CountAliveEnemies(CombatWorld w)
            {
                int n = 0;
                for (int i = 0; i < w.Ships.Count; i++)
                    if (w.Ships[i] != null && !w.Ships[i].IsAlly && w.Ships[i].IsAlive) n++;
                return n;
            }

            bool StepUntilSpawn(CombatWorld w, int targetSpawned, int maxTicks, out float spawnMoment)
            {
                spawnMoment = -1f;
                for (int tick = 0; tick < maxTicks; tick++)
                {
                    float before = w.Clock.Seconds;
                    EnemyReinforcementSystem.Step(w, w.Dt);
                    w.Clock = w.Clock.Advance();
                    if (w.Reinforcement != null && w.Reinforcement.SpawnedCount >= targetSpawned)
                    {
                        spawnMoment = before;
                        return true;
                    }
                }
                return false;
            }

            var baseSpec = MakeReinforcementSpec(2026122302, 1.2f, 1.8f, true, 0);
            var baseValid = BattleRules.ValidateSpec(baseSpec).Success;
            var world = MakeReinforcementWorld(baseSpec, out var initialEnemies);
            bool initialState = world.Reinforcement != null && CountAliveEnemies(world) == 2;
            for (int i = 0; i < 30; i++)
            {
                EnemyReinforcementSystem.Step(world, world.Dt);
                world.Clock = world.Clock.Advance();
            }
            bool noSpawnWhileAtTarget = initialState && CountAliveEnemies(world) == 2 &&
                world.Reinforcement.SpawnedCount == 0 && world.Reinforcement.PendingSpawnAtSeconds < 0f;

            float killTime = world.Clock.Seconds;
            initialEnemies[0].Hull = 0f;
            EnemyReinforcementSystem.Step(world, world.Dt);
            float scheduledAt = world.Reinforcement.PendingSpawnAtSeconds;
            bool scheduledWithRandomDelay = CountAliveEnemies(world) == 1 &&
                world.Reinforcement.SpawnedCount == 0 &&
                scheduledAt >= killTime + 1.2f - 1e-3f && scheduledAt <= killTime + 1.8f + 1e-3f &&
                scheduledAt > killTime + 1e-3f;
            bool firstArrived = StepUntilSpawn(world, 1, 200, out float firstSpawnMoment);
            var firstSpawn = world.Ships.Find(s => s != null && !s.IsAlly && s.IsAlive &&
                s.Id != initialEnemies[1].Id);
            bool spawnedAfterDelay = firstArrived && firstSpawn != null &&
                firstSpawnMoment - killTime >= 1.2f - 1e-3f &&
                firstSpawnMoment - killTime <= 1.8f + world.Dt + 1e-3f &&
                firstSpawnMoment + 1e-3f >= scheduledAt &&
                world.Reinforcement.SpawnedCount == 1 &&
                CountAliveEnemies(world) == 2 &&
                world.Reinforcement.PendingSpawnAtSeconds < 0f;
            Check("护航增援：未低于目标不刷；击沉后按随机延迟才补一艘",
                baseValid && noSpawnWhileAtTarget && scheduledWithRandomDelay && spawnedAfterDelay,
                "valid=" + baseValid + " atTarget=" + noSpawnWhileAtTarget +
                " sched=" + scheduledWithRandomDelay + " spawned=" + spawnedAfterDelay +
                " kill=" + killTime.ToString("0.00") + " at=" + scheduledAt.ToString("0.00") +
                " moment=" + firstSpawnMoment.ToString("0.00"));

            bool spawnIdentityOk = firstSpawn != null &&
                (firstSpawn.DefinitionId == new ContentId("ship.a_patrol") ||
                 firstSpawn.DefinitionId == new ContentId("ship.d_destroyer")) &&
                firstSpawn.Role == CombatSquadRole.Flagship &&
                firstSpawn.UnitKind == UnitKind.Core &&
                !firstSpawn.IsAlly && firstSpawn.Stats != null;
            bool clearanceOk = false, rangeOk = false, boundsOk = false, eventOk = false;
            if (firstSpawn != null)
            {
                float shipR = Math.Max(firstSpawn.Stats.HullRadiusKm, firstSpawn.Stats.ShieldRadiusKm);
                clearanceOk = true;
                foreach (var other in world.Ships)
                {
                    if (other == null || other == firstSpawn || !other.IsAlive) continue;
                    float otherR = other.Stats != null
                        ? Math.Max(other.Stats.HullRadiusKm, other.Stats.ShieldRadiusKm) : 0.2f;
                    if (Vec3.Distance(firstSpawn.Pos, other.Pos) <
                        shipR + otherR + EnemyReinforcementSystem.SpawnClearanceKm - 1e-3f)
                        clearanceOk = false;
                }
                foreach (var rock in world.Rocks)
                {
                    if (rock == null || !rock.IsAlive) continue;
                    if (Vec3.Distance(firstSpawn.Pos, rock.Pos) <
                        rock.RadiusKm + shipR + EnemyReinforcementSystem.SpawnClearanceKm - 1e-3f)
                        clearanceOk = false;
                }
                float horizontal = (float)Math.Sqrt(
                    firstSpawn.Pos.X * firstSpawn.Pos.X + firstSpawn.Pos.Z * firstSpawn.Pos.Z);
                rangeOk = horizontal >= 30f - 1e-3f && horizontal <= 50f + 1e-3f;
                boundsOk = Vec3.Distance(firstSpawn.Pos, baseSpec.BattlefieldCenterKm) + shipR <=
                    baseSpec.BattlefieldRadiusKm + 1e-3f;
                eventOk = world.Events.Exists(ev => ev != null &&
                    ev.Kind == "ReinforcementArrived" && ev.SourceId == firstSpawn.Id);
            }
            Check("护航增援：新敌舰身份正确且出生点避开陨石/现有舰船并在战场内",
                spawnIdentityOk && clearanceOk && rangeOk && boundsOk && eventOk,
                "id=" + spawnIdentityOk + " clear=" + clearanceOk + " range=" + rangeOk +
                " bounds=" + boundsOk + " event=" + eventOk);

            var sequentialSpec = MakeReinforcementSpec(424242, 1.0f, 1.4f, true, 0);
            var seqWorld = MakeReinforcementWorld(sequentialSpec, out var seqEnemies);
            seqEnemies[0].Hull = 0f;
            seqEnemies[1].Hull = 0f;
            EnemyReinforcementSystem.Step(seqWorld, seqWorld.Dt);
            bool seqFirst = StepUntilSpawn(seqWorld, 1, 200, out float firstMoment);
            bool oneAtATimeAfterFirst = seqFirst && CountAliveEnemies(seqWorld) == 1 &&
                seqWorld.Reinforcement.SpawnedCount == 1 &&
                seqWorld.Reinforcement.PendingSpawnAtSeconds < 0f;
            float scheduleMoment = seqWorld.Clock.Seconds;
            EnemyReinforcementSystem.Step(seqWorld, seqWorld.Dt);
            float secondScheduledAt = seqWorld.Reinforcement.PendingSpawnAtSeconds;
            bool secondNeedsOwnDelay = CountAliveEnemies(seqWorld) == 1 &&
                secondScheduledAt >= scheduleMoment + 1.0f - 1e-3f &&
                secondScheduledAt <= scheduleMoment + 1.4f + 1e-3f &&
                secondScheduledAt > scheduleMoment + 1e-3f;
            bool seqSecond = StepUntilSpawn(seqWorld, 2, 200, out float secondMoment);
            bool sequentialOk = seqSecond && CountAliveEnemies(seqWorld) == 2 &&
                seqWorld.Reinforcement.SpawnedCount == 2 &&
                secondMoment - firstMoment >= 1.0f - 1e-3f;
            Check("护航增援：缺两艘也逐艘补充，每艘都要重新等待随机延迟",
                oneAtATimeAfterFirst && secondNeedsOwnDelay && sequentialOk,
                "first=" + oneAtATimeAfterFirst + " secondDelay=" + secondNeedsOwnDelay +
                " sequential=" + sequentialOk + " dt=" + (secondMoment - firstMoment).ToString("0.00"));

            string TraceReinforcement(int seed, bool consumeCombatRng)
            {
                var spec = MakeReinforcementSpec(seed, 0.9f, 1.3f, true, 0);
                var w = MakeReinforcementWorld(spec, out var enemies);
                enemies[0].Hull = 0f;
                enemies[1].Hull = 0f;
                EnemyReinforcementSystem.Step(w, w.Dt);
                var trace = new List<string>();
                int seen = w.Ships.Count;
                for (int tick = 0; tick < 500; tick++)
                {
                    if (consumeCombatRng) w.Rng.NextFloat();
                    EnemyReinforcementSystem.Step(w, w.Dt);
                    w.Clock = w.Clock.Advance();
                    if (w.Ships.Count > seen)
                    {
                        seen = w.Ships.Count;
                        var last = w.Ships[w.Ships.Count - 1];
                        trace.Add(w.Clock.Seconds.ToString("0.000") + "@" +
                            last.Pos.X.ToString("0.000") + "," + last.Pos.Y.ToString("0.000") + "," +
                            last.Pos.Z.ToString("0.000") + "/" + last.DefinitionId);
                    }
                    if (w.Reinforcement.SpawnedCount >= 2) break;
                }
                return string.Join(";", trace);
            }
            string traceA = TraceReinforcement(987654, false);
            string traceB = TraceReinforcement(987654, false);
            string traceC = TraceReinforcement(987654, true);
            string traceOtherSeed = TraceReinforcement(987655, true);
            Check("护航增援：同种子增援序列可复现，且不受战斗随机源消费影响",
                traceA.Length > 0 && traceA == traceB && traceA == traceC,
                "a=" + traceA + " b=" + traceB + " c=" + traceC);
            Check("护航增援：不同种子生成不同增援序列",
                traceA != traceOtherSeed,
                "a=" + traceA + " other=" + traceOtherSeed);

            var disabledSpec = MakeReinforcementSpec(555, 0.5f, 0.6f, false, 0);
            var disabledWorld = MakeReinforcementWorld(disabledSpec, out var disabledEnemies);
            bool disabledNoState = disabledWorld.Reinforcement == null;
            disabledEnemies[0].Hull = 0f;
            disabledEnemies[1].Hull = 0f;
            for (int i = 0; i < 120; i++)
            {
                EnemyReinforcementSystem.Step(disabledWorld, disabledWorld.Dt);
                disabledWorld.Clock = disabledWorld.Clock.Advance();
            }
            bool disabledNoSpawn = disabledNoState && CountAliveEnemies(disabledWorld) == 0 &&
                disabledWorld.Reinforcement == null;
            var limitedSpec = MakeReinforcementSpec(556, 0.3f, 0.4f, true, 1);
            var limitedWorld = MakeReinforcementWorld(limitedSpec, out var limitedEnemies);
            limitedEnemies[0].Hull = 0f;
            limitedEnemies[1].Hull = 0f;
            EnemyReinforcementSystem.Step(limitedWorld, limitedWorld.Dt);
            bool limitedFirst = StepUntilSpawn(limitedWorld, 1, 120, out _);
            var onlySpawn = limitedWorld.Ships.Find(s => s != null && !s.IsAlly && s.IsAlive);
            if (onlySpawn != null) onlySpawn.Hull = 0f;
            for (int i = 0; i < 120; i++)
            {
                EnemyReinforcementSystem.Step(limitedWorld, limitedWorld.Dt);
                limitedWorld.Clock = limitedWorld.Clock.Advance();
            }
            bool limitedCapped = limitedFirst && limitedWorld.Reinforcement.SpawnedCount == 1 &&
                CountAliveEnemies(limitedWorld) == 0;
            Check("护航增援：禁用时不生成；maxSpawns 上限生效",
                disabledNoSpawn && limitedCapped,
                "disabled=" + disabledNoSpawn + " capped=" + limitedCapped);

            {
                var reinforcedRuntimeSpec = MakeReinforcementSpec(777, 0.25f, 0.35f, true, 0, 1);
                var runtimeCheck = BattleRules.ValidateSpec(reinforcedRuntimeSpec);
                var runtime = new CombatRuntime();
                runtime.Initialize(reinforcedRuntimeSpec);
                var initialRuntimeSnap = runtime.ReadSnapshot();
                int initialEnemyCount = 0;
                foreach (var s in initialRuntimeSnap.Ships)
                    if (s != null && !s.IsAlly && s.IsAlive) initialEnemyCount++;
                for (int i = 0; i < 3; i++) runtime.Step();
                var beforeDelaySnap = runtime.ReadSnapshot();
                int beforeDelayEnemies = 0;
                foreach (var s in beforeDelaySnap.Ships)
                    if (s != null && !s.IsAlly && s.IsAlive) beforeDelayEnemies++;
                for (int i = 0; i < 30 && !runtime.TryGetResult(out _); i++) runtime.Step();
                var afterDelaySnap = runtime.ReadSnapshot();
                int afterDelayEnemies = 0;
                foreach (var s in afterDelaySnap.Ships)
                    if (s != null && !s.IsAlly && s.IsAlive) afterDelayEnemies++;
                Check("护航运行时：真实战斗循环按规则生成增援且不会立刻出现",
                    runtimeCheck.Success && initialEnemyCount == 1 && beforeDelayEnemies == 1 &&
                    afterDelayEnemies >= 2,
                    "valid=" + runtimeCheck.Success + " initial=" + initialEnemyCount +
                    " before=" + beforeDelayEnemies + " after=" + afterDelayEnemies);
            }

            // 9. 军官考核场景：略强敌舰、3 初始 + 7 增援共 10 艘；歼灭战等配额刷完并清空才判胜。
            {
                var trialSpec = BattleScenarioLoader.Load(root, BattleScenarioLoader.OfficerTrial,
                    ships, skills, counters);
                ResolvedShipStats trialStats = null, patrolBaseStats = null;
                ships.TryGet("ship.a_patrol_officer", out trialStats);
                ships.TryGet("ship.a_patrol", out patrolBaseStats);
                bool trialScenarioOk = trialSpec.Objective != null &&
                    trialSpec.Objective.Mode == BattleMode.DestroyAll &&
                    trialSpec.Objective.TimeLimitSeconds > 0f &&
                    trialSpec.Enemies != null && trialSpec.Enemies.Length == 3 &&
                    trialSpec.EnemyReinforcement != null && trialSpec.EnemyReinforcement.Enabled &&
                    trialSpec.EnemyReinforcement.TargetAliveEnemies == 3 &&
                    trialSpec.EnemyReinforcement.MaxSpawns == 7 &&
                    trialSpec.Enemies.Length + trialSpec.EnemyReinforcement.MaxSpawns == 10 &&
                    trialSpec.EnemyReinforcement.Templates != null &&
                    trialSpec.EnemyReinforcement.Templates.Length == 4 &&
                    trialStats != null && patrolBaseStats != null &&
                    trialStats.MaxHull > patrolBaseStats.MaxHull &&
                    trialStats.GunDamage > patrolBaseStats.GunDamage &&
                    trialStats.Accuracy01 >= patrolBaseStats.Accuracy01 &&
                    Array.TrueForAll(trialSpec.Enemies,
                        e => e != null && e.DefinitionId == new ContentId("ship.a_patrol_officer"));
                Check("军官考核关卡：略强巡逻艇、3 初始 + 7 增援共 10 艘",
                    trialScenarioOk && trialSpec.BattlefieldLayout == "battlefield.beicang_fort" &&
                    trialSpec.TargetSystemId == new EntityId("sys.beicang"),
                    "enemies=" + (trialSpec.Enemies == null ? -1 : trialSpec.Enemies.Length) +
                    " maxSpawns=" + (trialSpec.EnemyReinforcement == null ? -1 : trialSpec.EnemyReinforcement.MaxSpawns) +
                    " hull=" + (trialStats == null ? -1f : trialStats.MaxHull));
                var trialStoryNode = new JsonStoryDefinitionSource(root).Get().Nodes["ch1.briefing_trial"];
                Check("军官考核剧情战斗接入独立关卡",
                    trialStoryNode != null && trialStoryNode.Battle != null &&
                    trialStoryNode.Battle.ScenarioId == BattleScenarioLoader.OfficerTrial,
                    trialStoryNode?.Battle?.ScenarioId ?? "null");

                var gateSpec = MakeReinforcementSpec(888, 0.2f, 0.3f, true, 2, 3);
                gateSpec.Objective = new BattleObjective
                {
                    Kind = "DestroyAll",
                    Mode = BattleMode.DestroyAll,
                    TimeLimitSeconds = 1000f
                };
                var gateWorld = new CombatWorld
                {
                    Spec = gateSpec,
                    Clock = new SimClock(0, gateSpec.FixedStep)
                };
                gateWorld.Ships.Add(new CombatShip
                {
                    Id = new EntityId("gate.ally"), IsAlly = true, UnitKind = UnitKind.Core,
                    Role = CombatSquadRole.Flagship, LockPermission = LockPermission.RegularLockable,
                    Stats = patrolStats, Hull = patrolStats.MaxHull, Pos = new Vec3(-80f, 0f, -40f)
                });
                foreach (var e in gateSpec.Enemies)
                    gateWorld.Ships.Add(new CombatShip
                    {
                        Id = e.ShipId, IsAlly = false, UnitKind = UnitKind.Core,
                        Role = CombatSquadRole.Flagship, LockPermission = LockPermission.RegularLockable,
                        Stats = e.Stats, Hull = e.Stats.MaxHull,
                        Pos = new Vec3(e.Spawn.X, e.Spawn.Y, e.Spawn.Z)
                    });
                EnemyReinforcementSystem.Initialize(gateWorld);
                foreach (var ship in gateWorld.Ships) if (!ship.IsAlly) ship.Hull = 0f;
                EnemyReinforcementSystem.Step(gateWorld, gateWorld.Dt);
                ObjectiveSystem.Step(gateWorld, gateWorld.Dt);
                bool pendingKeepsRunning = gateWorld.Phase == BattlePhase.Running;
                int gateTick = 0;
                while (gateWorld.Phase == BattlePhase.Running && gateTick++ < 2000)
                {
                    foreach (var ship in gateWorld.Ships)
                        if (!ship.IsAlly && ship.IsAlive) ship.Hull = 0f;
                    EnemyReinforcementSystem.Step(gateWorld, gateWorld.Dt);
                    ObjectiveSystem.Step(gateWorld, gateWorld.Dt);
                    gateWorld.Clock = gateWorld.Clock.Advance();
                }
                Check("歼灭战增援：未刷完不判胜，清空全部配额后胜利",
                    pendingKeepsRunning && gateWorld.Phase == BattlePhase.Victory &&
                    gateWorld.Reinforcement != null && gateWorld.Reinforcement.SpawnedCount == 2,
                    "pending=" + pendingKeepsRunning + " phase=" + gateWorld.Phase +
                    " spawned=" + (gateWorld.Reinforcement == null ? -1 : gateWorld.Reinforcement.SpawnedCount));
            }
        }
    }

    // === 1. 战略层 / 应用层事务、结算、剧情、随机源与内容校验 ===
    private static void TestCampaignAndContent()
    {
        // 1. 重复结算不重复发奖
        {
            GameServices s; CampaignFacade f; s = Build(out f);
            var spec = f.LaunchBattle(new[] { new EntityId("enemy.001") });
            FinishBattle(s, f, spec.BattleId);
            var first = f.SettleBattle(spec.BattleId);
            int afterFirst = Credits(s);
            var second = f.SettleBattle(spec.BattleId);
            Check("重复结算被拒绝", first.Success && !second.Success && second.Error.Code == "ALREADY_SETTLED",
                "first=" + first.Success + " second=" + second.Error.Code);
            Check("重复结算不发第二份奖励", Credits(s) == afterFirst,
                "afterFirst=" + afterFirst + " now=" + Credits(s));
        }

        // 2. 中途失败全量回滚（关系写入失败 → 军功/资源也不该变）
        {
            GameServices s; CampaignFacade f; s = Build(out f);
            var spec = f.LaunchBattle(new[] { new EntityId("enemy.001") });
            FinishBattle(s, f, spec.BattleId);
            int creditsBefore = Credits(s);
            int meritBefore = s.Progression.Read().Merit;
            FakeRelationsService.ForceFailNextApplyEffect = true;
            var r = f.SettleBattle(spec.BattleId);
            Check("中途失败返回错误", !r.Success && r.Error.Code == "FORCED", r.Error.Code);
            Check("失败后资源回滚", Credits(s) == creditsBefore, "before=" + creditsBefore + " now=" + Credits(s));
            Check("失败后军功回滚", s.Progression.Read().Merit == meritBefore);
            // 回滚后重试应能成功（战斗未被标记为已结算）
            var retry = f.SettleBattle(spec.BattleId);
            Check("回滚后可重试成功", retry.Success, retry.Error.Code);
        }

        // 3. 剧情重复选择不重复发奖
        {
            GameServices s; CampaignFacade f; s = Build(out f);
            var spec = f.LaunchBattle(new[] { new EntityId("enemy.001") });
            FinishBattle(s, f, spec.BattleId);
            f.SettleBattle(spec.BattleId);
            f.ReadStory(); // 结算里的 Evaluate 已推进节点，这里只读
            int meritBefore = s.Progression.Read().Merit;
            var c1 = f.ChooseStoryOption(new StoryChoiceId("report_merit"));
            int afterFirst = s.Progression.Read().Merit;
            var c2 = f.ChooseStoryOption(new StoryChoiceId("report_merit"));
            Check("合法选择成功", c1.Success, c1.Error.Code);
            Check("重复选择被拒绝", !c2.Success, c2.Error.Code);
            Check("重复选择不发第二份军功", s.Progression.Read().Merit == afterFirst,
                "before=" + meritBefore + " after=" + afterFirst + " now=" + s.Progression.Read().Merit);
        }

        // 4. 剧情选项必须属于当前节点（初始节点不能提交战后选项）
        {
            GameServices s; CampaignFacade f; s = Build(out f);
            var r = f.ChooseStoryOption(new StoryChoiceId("report_merit"));
            Check("跨节点选项被拒绝", !r.Success && r.Error.Code == "CHOICE_ILLEGAL", r.Error.Code);
        }

        // 5. 战损继承：击沉舰下一场不能满血复活
        {
            GameServices s; CampaignFacade f; s = Build(out f);
            // 敌人多于我方 → 我方战败 → 两艘舰都被击沉
            var ids = new EntityId[6];
            for (int i = 0; i < ids.Length; i++) ids[i] = new EntityId("enemy." + i);
            var spec = f.LaunchBattle(ids);
            FinishBattle(s, f, spec.BattleId);
            f.SettleBattle(spec.BattleId);
            var fleet = f.ReadFleet();
            int launchable = 0;
            foreach (var sh in fleet.Ships) if (s.Fleet.IsLaunchable(sh.ShipId)) launchable++;
            Check("击沉舰退出舰队", launchable == 0, "launchable=" + launchable);
            var spec2 = f.LaunchBattle(new[] { new EntityId("enemy.x") });
            Check("无可用舰时不生成我方编成", spec2.Allies.Length == 0, "allies=" + spec2.Allies.Length);
        }

        // 6. 快照深拷贝：外部改快照不影响内部
        {
            GameServices s; CampaignFacade f; s = Build(out f);
            var fleet = f.ReadFleet();
            fleet.Ships[0].HullIntegrity01 = 0f;
            var again = f.ReadFleet();
            Check("舰队快照深拷贝", again.Ships[0].HullIntegrity01 > 0.99f,
                "hull=" + again.Ships[0].HullIntegrity01);
            var nav = f.ReadNavigation();
            nav.KnownSystems[0].IsVisited = false;
            Check("导航快照重建", f.ReadNavigation().KnownSystems[0].IsVisited);
        }

        // 7. DeterministicRandom 上界与零种子
        {
            var rng = new DeterministicRandom(247665088);
            bool outOfRange = false;
            for (int i = 0; i < 10000; i++)
            {
                int v = rng.NextInt(0, 10);
                if (v < 0 || v >= 10) { outOfRange = true; break; }
            }
            Check("NextInt 不返回上界", !outOfRange);
            var zero = new DeterministicRandom(0);
            Check("零种子不退化", zero.NextInt(0, 10) >= 0 && zero.NextInt(0, 10) < 10);
        }

        // 8. 内容校验：悬空引用被拦截、合法内容通过
        {
            string root = System.IO.Path.GetFullPath(
                System.IO.Path.Combine(AppContext.BaseDirectory, "../../../../../content"));
            var errors = new BasicContentValidator().Validate(root);
            Check("现有内容校验通过", errors.Length == 0, string.Join("; ", errors));
        }

        // 9. 内容驱动奖励：改 JSON 会改变结算数值
        {
            string root = System.IO.Path.GetFullPath(
                System.IO.Path.Combine(AppContext.BaseDirectory, "../../../../../content"));
            var src = new JsonMissionRewardSource(root);
            var rw = src.Get("mission.first_contact");
            Check("任务奖励从配置读取", rw != null && rw.Merit == 35 && rw.Credits == 200,
                rw == null ? "null" : rw.Merit + "/" + rw.Credits);
        }

        // 10. 事务基础：TravelTo 失败时补给不丢（用高成本场景间接验证原子包装存在）
        {
            GameServices s; CampaignFacade f; s = Build(out f);
            var before = Credits(s);
            var ok = f.TravelToSystem(new EntityId("sys.zhongzhou"));
            Check("航行事务成功", ok.Success);
            Check("高层代管关闭时补给被扣", Credits(s) == before - 20, "before=" + before + " now=" + Credits(s));
        }

        // 11. 战斗契约校验：四分队上限、能量非负、合法输入
        {
            GameServices s; CampaignFacade f; s = Build(out f);
            var spec = f.LaunchBattle(new[] { new EntityId("enemy.001") });
            Check("合法战斗输入通过校验", BattleRules.ValidateSpec(spec).Success);

            var bad = new BattleStartSpec
            {
                BattleId = new EntityId("battle.bad"),
                Allies = new[] { new FleetEntry
                {
                    ShipId = new EntityId("ship.x"), Stats = ResolvedShipStats.Default,
                    InheritedHull01 = 1f, SquadIndex = BattleRules.MaxSquads
                } },
                Enemies = new FleetEntry[0],
                FixedStep = 1f / 30f
            };
            Check("超过四分队被拒绝", BattleRules.ValidateSpec(bad).Error.Code == "SQUAD_OUT_OF_RANGE");
            Check("负能量投入被拒绝",
                !BattleRules.ValidatePower(new PowerAllocationCommand
                { ShipId = new EntityId("ship.x"), Propulsion = 1.2f, Shield = -0.2f, Weapons = 0f }).Success);
            Check("合法三路能量通过",
                BattleRules.ValidatePower(new PowerAllocationCommand
                { ShipId = new EntityId("ship.x"), Propulsion = 0.3f, Shield = 0.3f, Weapons = 0.4f }).Success);
            Check("缺少舰船 ID 的能量命令被拒绝",
                !BattleRules.ValidatePower(new PowerAllocationCommand
                { Propulsion = 0.3f, Shield = 0.3f, Weapons = 0.4f }).Success);
            PowerAllocation defense = PowerAllocation.ForPreset(PowerPreset.Defense);
            Check("防御档预置：护盾 0.5 / 武器 0.3 / 推进 0.2 且和为 1",
                Math.Abs(defense.Shield - 0.5f) < 1e-4f && Math.Abs(defense.Weapons - 0.3f) < 1e-4f &&
                Math.Abs(defense.Propulsion - 0.2f) < 1e-4f && defense.Preset == PowerPreset.Defense);
        }

        // 12. 剧情推进失败也必须整体回滚，且回滚后可重试
        {
            GameServices s; CampaignFacade f; s = Build(out f);
            var spec = f.LaunchBattle(new[] { new EntityId("enemy.001") });
            FinishBattle(s, f, spec.BattleId);
            int creditsBefore = Credits(s);
            int meritBefore = s.Progression.Read().Merit;
            string nodeBefore = f.ReadStory().NodeId;
            StarPawn.Narrative.Domain.FakeNarrativeRuntime.ForceFailNextEvaluate = true;
            var r = f.SettleBattle(spec.BattleId);
            Check("剧情推进失败导致结算失败", !r.Success && r.Error.Code == "EVALUATE_FORCED", r.Error.Code);
            Check("剧情失败后资源回滚", Credits(s) == creditsBefore);
            Check("剧情失败后军功回滚", s.Progression.Read().Merit == meritBefore);
            Check("剧情失败后节点回滚", f.ReadStory().NodeId == nodeBefore);
            Check("剧情失败后可重试成功", f.SettleBattle(spec.BattleId).Success);
        }

        // 13. 胜利后果：星系管辖 + 残骸缴获，都在同一事务内
        {
            GameServices s; CampaignFacade f; s = Build(out f);
            var target = new EntityId("sys.zhongzhou");
            var spec = f.LaunchBattle(new[] { new EntityId("enemy.001") }, target);
            int alloyBefore = 0;
            foreach (var b in s.Economy.Read().Balances) if (b.Kind == ResourceKind.Alloy) alloyBefore = b.Amount;
            FinishBattle(s, f, spec.BattleId);
            var r = f.SettleBattle(spec.BattleId);
            Check("胜利结算成功", r.Success, r.Error.Code);
            bool claimed = false;
            foreach (var sys in f.ReadNavigation().KnownSystems)
                if (sys.SystemId == target && sys.IsVisited) claimed = true;
            Check("胜利后主张星系管辖", claimed);
            int alloyAfter = 0;
            foreach (var b in s.Economy.Read().Balances) if (b.Kind == ResourceKind.Alloy) alloyAfter = b.Amount;
            Check("胜利后缴获残骸资源", alloyAfter > alloyBefore, "before=" + alloyBefore + " after=" + alloyAfter);
        }

        // 14. 战斗结果深拷贝：调用方改数组不能污染内部结果
        {
            GameServices s; CampaignFacade f; s = Build(out f);
            var spec = f.LaunchBattle(new[] { new EntityId("enemy.001") });
            FinishBattle(s, f, spec.BattleId);
            BattleResult first, second;
            f.TryGetBattleResult(out first);
            first.DestroyedEnemyIds[0] = new EntityId("tampered");
            f.TryGetBattleResult(out second);
            Check("战斗结果数组深拷贝", second.DestroyedEnemyIds[0] != new EntityId("tampered"));
        }

    }

    // === 2. 战斗数学、扫掠碰撞、飞控回正、提前量与锁定 ===
    private static void TestCombatMathAndTargeting()
    {
        // 15. 三维姿态与扫掠碰撞的数学基元
        {
            var q = StarPawn.Combat.Domain.Quat.FromEulerDeg(37f, -21f, 64f);
            float yaw, pitch, roll;
            q.ToEulerDeg(out yaw, out pitch, out roll);
            Check("四元数欧拉往返",
                Math.Abs(yaw - 37f) < 0.01f && Math.Abs(pitch + 21f) < 0.01f && Math.Abs(roll - 64f) < 0.01f,
                "yaw=" + yaw.ToString("0.00") + " pitch=" + pitch.ToString("0.00") + " roll=" + roll.ToString("0.00"));

            Vec3 fwd = StarPawn.Combat.Domain.Quat.FromEulerDeg(90f, 0f, 0f).Forward;
            Check("偏航 90° 后舰首指向 +X",
                Math.Abs(fwd.X - 1f) < 0.001f && Math.Abs(fwd.Z) < 0.001f, fwd.ToString());

            // 弹速 7 km/tick 的情形：起止点都在球外，但线段穿过 → 必须判命中
            float t;
            bool through = StarPawn.Combat.Domain.Systems.SimGeometry.SegmentSphere(
                new Vec3(0f, 0f, -5f), new Vec3(0f, 0f, 5f), 0.3f, out t);
            Check("扫掠碰撞：高速穿过也命中", through);

            bool graze = StarPawn.Combat.Domain.Systems.SimGeometry.SegmentSphere(
                new Vec3(0.5f, 0f, -5f), new Vec3(0.5f, 0f, 5f), 0.3f, out t);
            Check("扫掠碰撞：擦过不误判", !graze);
        }

        // 16. 反喷回正：线性减速到 0，不阶跃、不反向过冲
        {
            // 回正分量现在由 ResolveAxis 统一生成（StepAxis 只做积分），
            // 这里走真实路径：命令输入为空 + 飞控开着。
            float omega = 45f;
            float prev = omega;
            bool monotonic = true;
            bool overshoot = false;
            int ticks = 0;
            while (omega != 0f && ticks < 300)
            {
                float input = StarPawn.Combat.Domain.Systems.MovementSystem.ResolveAxis(
                    omega, 0f, 0f, false, 180f, true, 1f / 30f);
                omega = StarPawn.Combat.Domain.Systems.MovementSystem.StepAxis(
                    omega, input, 45f, 180f, true, 1f / 30f);
                if (Math.Abs(omega) > Math.Abs(prev)) monotonic = false;
                if (omega * prev < 0f) overshoot = true;
                prev = omega;
                ticks++;
            }
            Check("松键后角速度减到 0", omega == 0f, "ticks=" + ticks);
            Check("回正过程单调、无反向过冲", monotonic && !overshoot, "ticks=" + ticks + " monotonic=" + monotonic);
            Check("回正耗时约 0.25 s", ticks >= 7 && ticks <= 9, "ticks=" + ticks);

            // 关掉飞控 = 纯牛顿：角速度必须保持
            float kept = 45f;
            for (int i = 0; i < 60; i++)
            {
                float input = StarPawn.Combat.Domain.Systems.MovementSystem.ResolveAxis(
                    kept, 0f, 0f, false, 180f, false, 1f / 30f);
                kept = StarPawn.Combat.Domain.Systems.MovementSystem.StepAxis(
                    kept, input, 45f, 180f, false, 1f / 30f);
            }
            Check("关飞控后角速度保持（纯牛顿）", Math.Abs(kept - 45f) < 0.001f, "omega=" + kept);
        }

        // 17. 提前量必须用相对速度：射手自己也在动
        {
            var shooterPos = new Vec3(0f, 0f, 0f);
            var shooterVel = new Vec3(0f, 0f, 32f);
            var targetPos = new Vec3(100f, 0f, 150f);
            var targetVel = new Vec3(-32f, 0f, 0f);
            Vec3 aim;
            bool ok = CombatMath.TryLeadPoint(shooterPos, shooterVel, targetPos, targetVel, 220f, out aim);
            Check("提前量可解", ok);

            // 按瞄准方向发射，让炮弹自己飞，检查是否与目标相遇
            // 采样间隔决定精度：相对速度约 220 km/s，5 ms 一格 ⇒ 量化误差约 1.1 km，
            // 用 0.05 s 一格会得到 4 km 以上的"偏差"，那是采样粗，不是提前量错。
            Vec3 dir = (aim - shooterPos).Normalized;
            Vec3 shellVel = shooterVel + dir * 220f;
            float bestMiss = float.MaxValue;
            for (int i = 1; i <= 1500; i++)
            {
                float time = i * 0.002f;
                Vec3 shellAt = shooterPos + shellVel * time;
                Vec3 targetAt = targetPos + targetVel * time;
                float miss = (shellAt - targetAt).Length;
                if (miss < bestMiss) bestMiss = miss;
            }
            Check("炮弹与移动目标相遇（误差 < 1 km）", bestMiss < 1f, "最小偏差 " + bestMiss.ToString("0.000") + " km");
        }

        // 18. 真实战斗仿真能推进、能开火、能造成伤害
        {
            var spec = new BattleStartSpec
            {
                BattleId = new EntityId("battle.smoke"),
                MissionId = "mission.smoke",
                OriginSystemId = new EntityId("sys.kaila"),
                TargetSystemId = new EntityId("sys.kaila"),
                Allies = new[]
                {
                    new FleetEntry
                    {
                        ShipId = new EntityId("ally.cruiser"), DefinitionId = new ContentId("ship.g_cruiser"),
                        Role = StarPawn.Combat.Contracts.SquadRole.Flagship, SquadIndex = 0,
                        Spawn = new SpawnPoint(0f, 0f, 0f, 0f, 0f, 0f),
                        Stats = new ResolvedShipStats(800f, 20f, 20f, 100f, 320f, 300f, 6f, 300f, 8f, 0.92f,
                            0.37f, new ManeuverProfile(2.5f, 20f, 12f, 36f, 80f, 48f, 144f), 1f),
                        InheritedHull01 = 1f
                    }
                },
                Enemies = new[]
                {
                    new FleetEntry
                    {
                        ShipId = new EntityId("enemy.patrol"), DefinitionId = new ContentId("ship.a_patrol"),
                        Role = StarPawn.Combat.Contracts.SquadRole.Escort, SquadIndex = 1,
                        Spawn = new SpawnPoint(0f, 0f, 120f, 180f, 0f, 0f),
                        Stats = new ResolvedShipStats(120f, 32f, 45f, 20f, 180f, 220f, 3.2f, 80f, 3f, 0.85f,
                            0.20f, new ManeuverProfile(4.0f, 45f, 27f, 81f, 180f, 108f, 324f), 1f),
                        InheritedHull01 = 1f
                    }
                },
                BattlefieldLayout = "open_space",
                Objective = new BattleObjective { Kind = "DestroyAll", TimeLimitSeconds = 300f },
                RandomSeed = 7,
                FixedStep = 1f / 30f
            };

            var rt = new StarPawn.Combat.Domain.CombatRuntime();
            rt.Initialize(spec);
            bool sawFire = false;
            for (int i = 0; i < 600; i++)
            {
                rt.Step();
                foreach (var e in rt.DrainEvents())
                    if (e.Kind == "Fire") sawFire = true;
            }
            var snap = rt.ReadSnapshot();
            // 敌舰 AI 的行为是「远则满推、进入 0.7 射程后回落保持距离」，所以正确的断言是
            // 「留在有效射程内且不贴脸」，不是「一路顶到玩家面前」。
            float ez = snap.Ships[1].Z;
            bool holdsStandoff = ez > 60f && ez < 171f;
            bool hurt = snap.Ships[0].ShieldBroken || snap.Ships[0].Buffer01 < 1f || snap.Ships[0].Health01 < 1f;
            Check("真实战斗：敌舰开火", sawFire);
            Check("真实战斗：敌舰保持 0.7 射程站位（不贴脸也不脱战）", holdsStandoff, "z=" + ez.ToString("0.0"));
            Check("真实战斗：命中造成掉血", hurt,
                "池=" + snap.Ships[0].Buffer01.ToString("0.00") + " 破盾=" + snap.Ships[0].ShieldBroken +
                " hull=" + snap.Ships[0].Health01.ToString("0.00"));
        }

        // 19. 能源：满推力持续消耗 → 耗尽锁推进 → 回充后恢复
        {
            // 小容量 + 低再生 + 高耗电，10 秒左右就能把电打空，不必真跑五分钟。
            var power = new PowerProfile(40f, 1.0f, 5.0f, 0f, 1f, 0.25f);
            var spec = new BattleStartSpec
            {
                BattleId = new EntityId("battle.energy"),
                MissionId = "mission.smoke",
                OriginSystemId = new EntityId("sys.kaila"),
                TargetSystemId = new EntityId("sys.kaila"),
                Allies = new[]
                {
                    new FleetEntry
                    {
                        ShipId = new EntityId("ally.flagship"), DefinitionId = new ContentId("ship.test"),
                        Role = StarPawn.Combat.Contracts.SquadRole.Flagship, SquadIndex = 0,
                        Spawn = new SpawnPoint(0f, 0f, 0f, 0f, 0f, 0f),
                        Stats = new ResolvedShipStats(200f, 200f, 30f, 10f, 180f, 220f, 3f, 50f, 2f, 0.9f,
                            0.30f, new ManeuverProfile(2.5f, 20f, 12f, 36f, 80f, 48f, 144f), 1f, power),
                        InheritedHull01 = 1f
                    }
                },
                Enemies = new[]
                {
                    new FleetEntry
                    {
                        ShipId = new EntityId("enemy.far"), DefinitionId = new ContentId("ship.test"),
                        Role = StarPawn.Combat.Contracts.SquadRole.Escort, SquadIndex = 1,
                        Spawn = new SpawnPoint(0f, 0f, 500f, 180f, 0f, 0f),
                        Stats = new ResolvedShipStats(120f, 20f, 30f, 10f, 180f, 220f, 3f, 50f, 2f, 0.9f,
                            0.30f, new ManeuverProfile(2.5f, 20f, 12f, 36f, 80f, 48f, 144f), 1f, power),
                        InheritedHull01 = 1f
                    }
                },
                BattlefieldLayout = "open_space",
                Objective = new BattleObjective { Kind = "DestroyAll", TimeLimitSeconds = 300f },
                RandomSeed = 11,
                FixedStep = 1f / 30f
            };

            var rt = new StarPawn.Combat.Domain.CombatRuntime();
            rt.Initialize(spec);
            Check("初始能源为满", rt.ReadSnapshot().Ships[0].Energy01 > 0.99f);

            // 限速故意设到 200，让这条只测能源：否则速度被钳在 20，熄火后「速度不变」就是假通过。
            var helm = new HelmCommand { ShipId = new EntityId("ally.flagship"), Thrust = 1f };
            bool sawEmpty = false;
            for (int i = 0; i < 450; i++)
            {
                rt.Submit(helm);
                rt.Step();
                foreach (var e in rt.DrainEvents()) if (e.Kind == "PowerEmpty") sawEmpty = true;
            }

            var locked = rt.ReadSnapshot().Ships[0];
            Check("满推力会把主舰能源打空", sawEmpty && locked.Energy01 < 0.25f,
                "energy=" + locked.Energy01.ToString("0.000"));
            Check("能源耗尽后推进被锁", locked.PropulsionLocked);

            // 熄火后继续提交满推：档位必须被当 tick 的能源结算清零，速度靠惯性保持。
            float speedAtLock = locked.Speed;
            for (int i = 0; i < 90; i++) { rt.Submit(helm); rt.Step(); }     // 熄火后再推 3 s
            var coasting = rt.ReadSnapshot().Ships[0];
            Check("熄火期间推力被强制归零", Math.Abs(coasting.Speed - speedAtLock) < 1e-3f,
                "Δv=" + (coasting.Speed - speedAtLock).ToString("0.0000") +
                " speed=" + coasting.Speed.ToString("0.000"));

            float energyAtLock = locked.Energy01;
            for (int i = 0; i < 600; i++) rt.Step();                          // 停推 20 s 回充
            var restored = rt.ReadSnapshot().Ships[0];
            Check("回充过阈值后推进恢复", !restored.PropulsionLocked, "energy=" + restored.Energy01.ToString("0.000"));
            Check("回充确实让能源回升", restored.Energy01 > energyAtLock + 0.3f,
                "lock=" + energyAtLock.ToString("0.000") + " now=" + restored.Energy01.ToString("0.000"));
        }

        // 20. 推力方向恒为舰体主轴：偏航 90° 朝 +X，加速必须落在 +X 上
        {
            var spec = new BattleStartSpec
            {
                BattleId = new EntityId("battle.thrust"),
                MissionId = "mission.smoke",
                OriginSystemId = new EntityId("sys.kaila"),
                TargetSystemId = new EntityId("sys.kaila"),
                Allies = new[]
                {
                    new FleetEntry
                    {
                        ShipId = new EntityId("ally.t"), DefinitionId = new ContentId("ship.test"),
                        Role = StarPawn.Combat.Contracts.SquadRole.Flagship, SquadIndex = 0,
                        // 偏航 90° → 舰首指 +X，而不是世界 +Z
                        Spawn = new SpawnPoint(0f, 0f, 0f, 90f, 0f, 0f),
                        Stats = new ResolvedShipStats(200f, 20f, 30f, 10f, 180f, 220f, 3f, 50f, 2f, 0.9f,
                            0.30f, new ManeuverProfile(2.5f, 20f, 12f, 36f, 80f, 48f, 144f), 1f),
                        InheritedHull01 = 1f
                    }
                },
                Enemies = new[]
                {
                    new FleetEntry
                    {
                        ShipId = new EntityId("enemy.t"), DefinitionId = new ContentId("ship.test"),
                        Role = StarPawn.Combat.Contracts.SquadRole.Escort, SquadIndex = 1,
                        Spawn = new SpawnPoint(0f, 0f, 500f, 180f, 0f, 0f),
                        Stats = new ResolvedShipStats(120f, 20f, 30f, 10f, 180f, 220f, 3f, 50f, 2f, 0.9f,
                            0.30f, new ManeuverProfile(2.5f, 20f, 12f, 36f, 80f, 48f, 144f), 1f),
                        InheritedHull01 = 1f
                    }
                },
                BattlefieldLayout = "open_space",
                Objective = new BattleObjective { Kind = "DestroyAll", TimeLimitSeconds = 300f },
                RandomSeed = 12,
                FixedStep = 1f / 30f
            };

            var rt = new StarPawn.Combat.Domain.CombatRuntime();
            rt.Initialize(spec);
            rt.Submit(new HelmCommand { ShipId = new EntityId("ally.t"), Thrust = 1f });
            rt.Step();

            var s = rt.ReadSnapshot().Ships[0];
            // 2.5 km/s² × 1/30 s ≈ 0.083 km/s，全部落在 +X
            Check("推力沿舰体主轴而非世界轴", s.Vx > 0.07f && Math.Abs(s.Vz) < 1e-3f,
                "v=(" + s.Vx.ToString("0.000") + ", " + s.Vy.ToString("0.000") + ", " + s.Vz.ToString("0.000") + ")");

            // 档位是粘滞的：不再发命令也会继续推，20 s 后必然顶到限速（20 km/s）。
            for (int i = 0; i < 600; i++) rt.Step();
            var capped = rt.ReadSnapshot().Ships[0];
            Check("航速被钳在舰体限速", Math.Abs(capped.Speed - 20f) < 0.01f, "speed=" + capped.Speed.ToString("0.000"));
            Check("限速不改变推力方向", Math.Abs(capped.Vx - 20f) < 0.05f && Math.Abs(capped.Vz) < 1e-3f,
                "v=(" + capped.Vx.ToString("0.00") + ", " + capped.Vz.ToString("0.000") + ")");
        }

        // 21. 目标锁定：解提前量、超距与友军拒绝
        {
            var spec = new BattleStartSpec
            {
                BattleId = new EntityId("battle.lock"),
                MissionId = "mission.smoke",
                OriginSystemId = new EntityId("sys.kaila"),
                TargetSystemId = new EntityId("sys.kaila"),
                Allies = new[]
                {
                    new FleetEntry
                    {
                        ShipId = new EntityId("ally.l"), DefinitionId = new ContentId("ship.test"),
                        Role = StarPawn.Combat.Contracts.SquadRole.Flagship, SquadIndex = 0,
                        Spawn = new SpawnPoint(0f, 0f, 0f, 0f, 0f, 0f),
                        Stats = new ResolvedShipStats(200f, 20f, 30f, 10f, 180f, 220f, 3f, 50f, 2f, 0.9f,
                            0.30f, new ManeuverProfile(2.5f, 20f, 12f, 36f, 80f, 48f, 144f), 1f),
                        InheritedHull01 = 1f
                    },
                    new FleetEntry
                    {
                        ShipId = new EntityId("ally.wing"), DefinitionId = new ContentId("ship.test"),
                        Role = StarPawn.Combat.Contracts.SquadRole.Escort, SquadIndex = 1,
                        Spawn = new SpawnPoint(10f, 0f, -10f, 0f, 0f, 0f),
                        Stats = new ResolvedShipStats(120f, 20f, 30f, 10f, 180f, 220f, 3f, 50f, 2f, 0.9f,
                            0.30f, new ManeuverProfile(2.5f, 20f, 12f, 36f, 80f, 48f, 144f), 1f),
                        InheritedHull01 = 1f
                    }
                },
                Enemies = new[]
                {
                    new FleetEntry
                    {
                        ShipId = new EntityId("enemy.near"), DefinitionId = new ContentId("ship.test"),
                        Role = StarPawn.Combat.Contracts.SquadRole.Flagship, SquadIndex = 2,
                        Spawn = new SpawnPoint(0f, 0f, 100f, 180f, 0f, 0f),
                        Stats = new ResolvedShipStats(120f, 20f, 30f, 10f, 180f, 220f, 3f, 50f, 2f, 0.9f,
                            0.30f, new ManeuverProfile(2.5f, 20f, 12f, 36f, 80f, 48f, 144f), 1f),
                        InheritedHull01 = 1f
                    },
                    new FleetEntry
                    {
                        ShipId = new EntityId("enemy.far"), DefinitionId = new ContentId("ship.test"),
                        Role = StarPawn.Combat.Contracts.SquadRole.Flagship, SquadIndex = 3,
                        Spawn = new SpawnPoint(0f, 0f, 600f, 180f, 0f, 0f),
                        Stats = new ResolvedShipStats(120f, 20f, 30f, 10f, 180f, 220f, 3f, 50f, 2f, 0.9f,
                            0.30f, new ManeuverProfile(2.5f, 20f, 12f, 36f, 80f, 48f, 144f), 1f),
                        InheritedHull01 = 1f
                    }
                },
                BattlefieldLayout = "open_space",
                Objective = new BattleObjective { Kind = "DestroyAll", TimeLimitSeconds = 300f },
                RandomSeed = 13,
                FixedStep = 1f / 30f
            };

            var rt = new StarPawn.Combat.Domain.CombatRuntime();
            rt.Initialize(spec);
            var ally = new EntityId("ally.l");

            var lockOk = rt.Submit(new LockTargetCommand { ShipId = ally, TargetId = new EntityId("enemy.near") });
            Check("锁定射程内敌舰成功", lockOk.Success, lockOk.Error.Code);

            // 命令是入队语义（T03 定死的）：Submit 只把命令放进队列，下一个固定步开始才生效。
            // 所以「提交后立刻读快照」必然读不到，必须 Step 一帧再断言。
            rt.Step();
            var snap = rt.ReadSnapshot();
            Check("下一帧快照记录锁定目标", snap.Ships[0].LockedTargetId == new EntityId("enemy.near"));
            Check("锁定的同一帧就有瞄准点", snap.Ships[0].HasAim);

            // 打几 tick，让目标横向移动，再看提前量是否领先于目标当前位置
            for (int i = 0; i < 30; i++) rt.Step();
            snap = rt.ReadSnapshot();
            var aim = new Vec3(snap.Ships[0].AimX, snap.Ships[0].AimY, snap.Ships[0].AimZ);
            ShipSnapshot tgt = null;
            foreach (var sh in snap.Ships) if (sh.ShipId == new EntityId("enemy.near")) tgt = sh;
            var tgtPos = new Vec3(tgt.X, tgt.Y, tgt.Z);
            Check("锁定后解出提前量（瞄准点领先目标）", (aim - tgtPos).Length > 0.05f,
                "偏差 " + (aim - tgtPos).Length.ToString("0.00") + " km");
            Check("锁定状态下瞄准标记为提前量", snap.Ships[0].AimUsesLead);

            var tooFar = rt.Submit(new LockTargetCommand { ShipId = ally, TargetId = new EntityId("enemy.far") });
            Check("超出锁定距离被拒绝", !tooFar.Success && tooFar.Error.Code == "LOCK_OUT_OF_RANGE", tooFar.Error.Code);

            var friendly = rt.Submit(new LockTargetCommand { ShipId = ally, TargetId = new EntityId("ally.wing") });
            Check("锁定友军被拒绝", !friendly.Success && friendly.Error.Code == "FRIENDLY_TARGET", friendly.Error.Code);

            var clear = rt.Submit(new LockTargetCommand { ShipId = ally });
            rt.Step();     // 同样是入队语义：解除锁定也要等下一帧
            Check("空目标等于解除锁定",
                clear.Success && rt.ReadSnapshot().Ships[0].LockedTargetId.IsEmpty);

            rt.Submit(new AimCommand { ShipId = ally, WorldX = 0f, WorldY = 0f, WorldZ = 100f });
            rt.Step();
            var rawAimSnap = rt.ReadSnapshot();
            Check("非锁定瞄准使用原始位置且不带提前量", rawAimSnap.Ships[0].HasAim &&
                !rawAimSnap.Ships[0].AimUsesLead &&
                Math.Abs(rawAimSnap.Ships[0].AimX) < 1e-4f &&
                Math.Abs(rawAimSnap.Ships[0].AimY) < 1e-4f &&
                Math.Abs(rawAimSnap.Ships[0].AimZ - 100f) < 1e-4f);
        }

    }

    // === 3. 判面、护盾 DR、装甲、过载窗口与延迟回充 ===
    private static void TestShieldArmorAndDamage()
    {
        // 22. 判面：三档 DR 必须真的改变穿透量（这是「打哪一面」有意义的全部前提）
        {
            var w = ShieldWorld();
            var s = ShieldTarget(w, ShieldStats());
            var src = new EntityId("attacker");

            // incomingDir 是「从目标指向威胁来源」：+Z 表示打脸，−Z 表示打屁股
            var front = DamageResolver.ResolveHit(w, s, src, DamageChannel.Kinetic, 100f, new Vec3(0f, 0f, 1f));
            var side = DamageResolver.ResolveHit(w, s, src, DamageChannel.Kinetic, 100f, new Vec3(1f, 0f, 0f));
            var rear = DamageResolver.ResolveHit(w, s, src, DamageChannel.Kinetic, 100f, new Vec3(0f, 0f, -1f));

            Check("正面/侧面/背面判对",
                front.Face == ShieldFace.Front && side.Face == ShieldFace.Side && rear.Face == ShieldFace.Rear,
                front.Face.ToString() + "/" + side.Face.ToString() + "/" + rear.Face.ToString());
            Check("正面盾挡 0.85、侧面 0.55、背面 0.15",
                Math.Abs(front.ShieldDr - 0.85f) < 1e-3f &&
                Math.Abs(side.ShieldDr - 0.55f) < 1e-3f &&
                Math.Abs(rear.ShieldDr - 0.15f) < 1e-3f,
                front.ShieldDr.ToString("0.000") + "/" + side.ShieldDr.ToString("0.000") + "/" + rear.ShieldDr.ToString("0.000"));
            Check("三面穿透量单调递增（背面最痛）",
                front.ToHull < side.ToHull && side.ToHull < rear.ToHull,
                front.ToHull.ToString("0.00") + " < " + side.ToHull.ToString("0.00") + " < " + rear.ToHull.ToString("0.00"));
            // 100 × (1−0.85) × (1−0.35) = 9.75
            Check("装甲按通道减伤：正面入舰体 9.75",
                Math.Abs(front.ToHull - 9.75f) < 0.01f, front.ToHull.ToString("0.000"));
        }

        // 23. 转向损耗：满转时盾变薄，且这条规则可以整体关掉
        {
            var w = ShieldWorld();
            var s = ShieldTarget(w, ShieldStats());

            float rest = ShieldSystem.EffectiveDr(w, s, ShieldFace.Front);
            s.AngularVelocity = new Vec3(0f, 20f, 0f);                  // 巡洋舰满偏航 20 °/s
            float turning = ShieldSystem.EffectiveDr(w, s, ShieldFace.Front);
            w.TurnLossEnabled = false;
            float off = ShieldSystem.EffectiveDr(w, s, ShieldFace.Front);

            Check("静止时正面 DR 是常驻值", Math.Abs(rest - 0.85f) < 1e-3f, rest.ToString("0.000"));
            Check("满转时正面 DR 掉四分之一", Math.Abs(turning - 0.6375f) < 1e-3f, turning.ToString("0.000"));
            Check("转向损耗把正面拉到侧舷档位附近（设计意图）", Math.Abs(turning - 0.55f) < 0.1f);
            Check("关掉转向损耗后回到常驻值", Math.Abs(off - 0.85f) < 1e-3f, off.ToString("0.000"));
        }

        // 24. 抗伤耗电：电不够时先削 DR，不是继续免费扛
        {
            var w = ShieldWorld();
            // 应付电 = 100 × 0.85 × 0.12 = 10.2，实际只有 1 点
            var s = ShieldTarget(w, ShieldStats(), energy: 1f);
            var hit = DamageResolver.ResolveHit(w, s, new EntityId("attacker"),
                DamageChannel.Kinetic, 100f, new Vec3(0f, 0f, 1f));

            Check("电不够时护盾变薄", hit.ShieldDr < 0.1f && hit.Absorbed < 9f,
                "dr=" + hit.ShieldDr.ToString("0.000") + " absorbed=" + hit.Absorbed.ToString("0.00"));
            Check("削 DR 后能源恰好清零", s.Energy < 1e-4f, s.Energy.ToString("0.0000"));
            Check("少挡的部分转成穿透", hit.ToHull > 55f, hit.ToHull.ToString("0.00"));
        }

        // 25. 过载：单舰一轮打不破，双舰同窗口三轮破；破盾那一击不穿透
        {
            var w = ShieldWorld();
            // 三面 DR 拉满、装甲为零：只测过载账，不让 DR 与装甲干扰轮数
            var s = ShieldTarget(w, ShieldStats(frontDr: 1f, drainPerDamage: 0f, armorKinetic: 0f));
            var src = new EntityId("attacker");
            var dir = new Vec3(0f, 0f, 1f);

            // 每轮两发 130 = 窗口内 260，超额 140
            DamageResolver.ResolveHit(w, s, src, DamageChannel.Kinetic, 130f, dir);
            DamageResolver.ResolveHit(w, s, src, DamageChannel.Kinetic, 130f, dir);
            Check("第 1 轮齐射：缓冲池 300 → 160", Math.Abs(s.ShieldBuffer - 160f) < 0.01f,
                s.ShieldBuffer.ToString("0.0"));

            Advance(w, 2f);          // 窗口清空，但 4 s 回充延迟未到
            DamageResolver.ResolveHit(w, s, src, DamageChannel.Kinetic, 130f, dir);
            DamageResolver.ResolveHit(w, s, src, DamageChannel.Kinetic, 130f, dir);
            Check("第 2 轮齐射：只剩 20", Math.Abs(s.ShieldBuffer - 20f) < 0.01f,
                s.ShieldBuffer.ToString("0.0"));

            float hullBefore = s.Hull;
            Advance(w, 2f);
            DamageResolver.ResolveHit(w, s, src, DamageChannel.Kinetic, 130f, dir);
            DamageResolver.ResolveHit(w, s, src, DamageChannel.Kinetic, 130f, dir);
            Check("第 3 轮才破盾（v0.3「两轮必破」是错的）", s.ShieldBroken, "buffer=" + s.ShieldBuffer.ToString("0.0"));
            Check("打空池的那一击仍按已算 DR 结算，不穿透", Math.Abs(s.Hull - hullBefore) < 1e-3f,
                "Δhull=" + (hullBefore - s.Hull).ToString("0.00"));

            // 破盾从下一击开始：DR 归零，全额进舰体
            float hullAtBreak = s.Hull;
            var afterBreak = DamageResolver.ResolveHit(w, s, src, DamageChannel.Kinetic, 100f, dir);
            Check("破盾后 DR 归零且吸收为零", afterBreak.ShieldDr <= 0f && afterBreak.Absorbed <= 0f);
            Check("破盾后伤害全额进舰体", Math.Abs((hullAtBreak - s.Hull) - 100f) < 0.01f,
                (hullAtBreak - s.Hull).ToString("0.00"));

            Advance(w, 6.05f);
            Check("失效 6 s 后解除破盾", !s.ShieldBroken);
            Check("恢复只回三成（210 点仍是空的）", Math.Abs(s.ShieldBuffer - 90f) < 3f,
                s.ShieldBuffer.ToString("0.0"));
        }

        // 26. 延迟回充：4 s 未受击才启动，早一秒都不回
        {
            var w = ShieldWorld();
            var s = ShieldTarget(w, ShieldStats(frontDr: 1f, drainPerDamage: 0f, armorKinetic: 0f));
            var src = new EntityId("attacker");
            var dir = new Vec3(0f, 0f, 1f);

            DamageResolver.ResolveHit(w, s, src, DamageChannel.Kinetic, 130f, dir);
            DamageResolver.ResolveHit(w, s, src, DamageChannel.Kinetic, 130f, dir);

            Advance(w, 3f);
            Check("3 s 内不回充", Math.Abs(s.ShieldBuffer - 160f) < 0.01f, s.ShieldBuffer.ToString("0.0"));

            Advance(w, 2.5f);
            Check("过了 4 s 开始回充", s.ShieldBuffer > 165f, s.ShieldBuffer.ToString("0.0"));
        }

        // 27. 全舰记账：护航舰与敌舰同样扣电（T06 删掉了「只算主舰」的开关）
        {
            var w = ShieldWorld();
            var stats = ShieldStats();

            CombatShip Make(string id, bool ally)
            {
                var s = new CombatShip
                {
                    Id = new EntityId(id),
                    Stats = stats,
                    IsAlly = ally,
                    Role = StarPawn.Combat.Contracts.SquadRole.Escort,
                    // 血量必须给：IsAlive 就是 Hull > 0，不设 Hull 的舰在 PowerSystem 里会被当死人跳过，
                    // 于是「护航舰掉电」这条断言测的是一个根本没参与结算的世界。
                    Hull = stats.MaxHull,
                    Energy = stats.Power.Capacity,
                    ThrustSetpoint = 1f,        // 满推：耗电最高的档
                    LastHitTime = -999f
                };
                w.Ships.Add(s);
                return s;
            }

            var ally = Make("ally.escort", true);
            var enemy = Make("enemy.01", false);
            float allyStart = ally.Energy, enemyStart = enemy.Energy;

            for (int i = 0; i < 300; i++)     // 10 s
            {
                PowerSystem.Step(w, w.Clock.FixedStep);
                w.Clock = w.Clock.Advance();
            }

            Check("护航舰满推 10 s 会掉电（不再按满电处理）",
                ally.Energy < allyStart - 5f, allyStart.ToString("0.0") + " → " + ally.Energy.ToString("0.0"));
            Check("敌舰同样记账", enemy.Energy < enemyStart - 5f,
                enemyStart.ToString("0.0") + " → " + enemy.Energy.ToString("0.0"));
        }

        // 28. 配置加载：JSON → ResolvedShipStats，且内置镜像必须与磁盘配置一致
        {
            string shipsDir = FindContentShipsDir();
            Check("找得到 content/ships", shipsDir != null, "找不到则本机 cwd 不在仓库内");

            if (shipsDir != null)
            {
                string[] errors;
                var disk = ShipCatalog.LoadDirectory(shipsDir, out errors);
                // 用下界而非精确数：新增合法配置不该让测试失败。
                Check("舰体配置全部解析通过", errors.Length == 0 && disk.Count >= 7,
                    "count=" + disk.Count + " errors=" + string.Join("; ", errors));

                foreach (string definition in new[] { "ship.a_patrol", "ship.d_destroyer", "ship.g_cruiser", "ship.u_patrol_craft", "ship.u_wingman", "ship.u_guidance_wingman", "ship.u_marker_wingman" })
                {
                    ResolvedShipStats configured, mirrored;
                    bool diskFound = disk.TryGet(definition, out configured);
                    bool mirrorFound = ShipCatalog.Builtin.TryGet(definition, out mirrored);
                    Check("内置与磁盘尺度一致 " + definition, diskFound && mirrorFound &&
                        Math.Abs(configured.MaxSpeedKps - mirrored.MaxSpeedKps) < 1e-5f &&
                        Math.Abs(configured.GunRangeKm - mirrored.GunRangeKm) < 1e-5f &&
                        Math.Abs(configured.ShellVelocityKps - mirrored.ShellVelocityKps) < 1e-5f &&
                        Math.Abs(configured.HullRadiusKm - mirrored.HullRadiusKm) < 1e-5f &&
                        Math.Abs(configured.Maneuver.YawAccelDps2 - mirrored.Maneuver.YawAccelDps2) < 1e-5f,
                        definition);
                }

                // 炮台分类数据层：从 JSON 解析并保留，不改变任何战斗行为。
                ResolvedShipStats cls;
                bool clsOk = disk.TryGet("ship.g_cruiser", out cls);
                Check("炮台分类：巡洋舰炮座解析为动能炮台/舰首安装口",
                    clsOk && cls.Turrets.Length == 4 && cls.Turrets[0].Platform == TurretPlatform.KineticTurret &&
                    cls.Turrets[0].MountPort == TurretMountPort.Bow);
                ResolvedShipStats dst;
                bool dstOk = disk.TryGet("ship.d_destroyer", out dst);
                Check("炮台分类：驱逐舰镭射炮解析为镭射炮口",
                    dstOk && dst.Turrets[1].Platform == TurretPlatform.LaserEmitter &&
                    dst.Turrets[1].MountPort == TurretMountPort.Bow);

                ResolvedShipStats cruiser;
                bool ok = disk.TryGet("ship.g_cruiser", out cruiser);
                Check("读到的数值与 JSON 一致（关键项抽查）",
                    ok &&
                    Math.Abs(cruiser.MaxHull - 800f) < 1e-3f &&
                    Math.Abs(cruiser.MaxSpeedKps - 2f) < 1e-4f &&
                    Math.Abs(cruiser.GunRangeKm - 3200f) < 1e-4f &&
                    Math.Abs(cruiser.ShellVelocityKps - 900f) < 1e-4f &&
                    Math.Abs(cruiser.HullRadiusKm - 1.11f) < 1e-4f &&
                    Math.Abs(cruiser.GunDamage - 100f) < 1e-3f &&
                    Math.Abs(cruiser.Accuracy01 - 0.92f) < 1e-4f &&
                    Math.Abs(cruiser.Shield.FrontDr - 0.85f) < 1e-4f &&
                    Math.Abs(cruiser.Overload.Threshold - 120f) < 1e-3f &&
                    Math.Abs(cruiser.Power.TurnDrainPerSec - 0.9f) < 1e-4f &&
                    Math.Abs(cruiser.Maneuver.MaxThrustKmS2 - 0.25f) < 1e-4f,
                    ok ? cruiser.MaxHull + "/" + cruiser.GunDamage + "/" + cruiser.Shield.FrontDr : "缺少 ship.g_cruiser");

                // 内置镜像只是兜底，一旦与 JSON 漂移就会让「测试通过但游戏里的数是旧的」。
                var builtin = ShipCatalog.Builtin;
                var diffs = new List<string>();
                foreach (var id in new[] { "ship.a_patrol", "ship.d_destroyer", "ship.g_cruiser", "ship.u_patrol_craft", "ship.u_wingman", "ship.u_guidance_wingman", "ship.u_marker_wingman" })
                {
                    ResolvedShipStats fromDisk, fromCode;
                    if (!disk.TryGet(id, out fromDisk) || !builtin.TryGet(id, out fromCode)) { diffs.Add(id + " 缺失"); continue; }
                    string diff = DiffStats(fromDisk, fromCode);
                    if (diff != null) diffs.Add(id + ": " + diff);
                }
                Check("内置镜像与 content/ships 逐字段一致", diffs.Count == 0, string.Join(" | ", diffs));

                // 缺字段必须报错，且要指出路径——静默补缺省正是 T01b 要消灭的东西
                string text = File.ReadAllText(Path.Combine(shipsDir, "g_cruiser.json"));
                string broken = text.Replace("\"frontDr\": 0.85,", "");
                string bid;
                ResolvedShipStats bstats;
                string[] berrors;
                bool parsed = ShipConfigParser.TryParse(broken, out bid, out bstats, out berrors);
                Check("缺 shield.frontDr 时解析失败并指出字段",
                    !parsed && string.Join("; ", berrors).Contains("shield.frontDr"),
                    parsed ? "居然解析成功了" : string.Join("; ", berrors));
            }
        }

        // 29. 过载窗口：旧记录没过期时不许重复扣，部分过期也不退还已扣量
        {
            var src = new EntityId("attacker");
            var dir = new Vec3(0f, 0f, 1f);

            // 29a. 窗口内两笔不重叠的部分：第二笔只能扣「新增的超额」。
            //      不做 deducted 记账时，第二笔会按 excess=130 再扣一遍（池 300→90），
            //      这是最容易犯的错，也是这条断言存在的理由。
            {
                var w = ShieldWorld();
                var s = ShieldTarget(w, ShieldStats(frontDr: 1f, drainPerDamage: 0f, armorKinetic: 0f));
                DamageResolver.ResolveHit(w, s, src, DamageChannel.Kinetic, 200f, dir);
                Check("单笔超额扣 80（300 → 220）", Math.Abs(s.ShieldBuffer - 220f) < 0.01f,
                    s.ShieldBuffer.ToString("0.0"));
                Advance(w, 0.2f);
                DamageResolver.ResolveHit(w, s, src, DamageChannel.Kinetic, 50f, dir);
                Check("窗口未过期时第二笔只扣新增超额（220 → 170）",
                    Math.Abs(s.ShieldBuffer - 170f) < 0.01f, s.ShieldBuffer.ToString("0.0"));
            }

            // 29b. 部分旧记录过期、窗口始终压着的连续命中。
            //      每 0.5 s 一发 60，窗口 1.5 s 里恒压四发 = 240 > 阈值 120。
            //      规则读法：超额是「状态」，每发只付自己带来的那份增量；过期清的是窗口信用，
            //      不是缓冲池——所以池会一路减到 0，而不是停在 180。
            {
                var w = ShieldWorld();
                var s = ShieldTarget(w, ShieldStats(frontDr: 1f, drainPerDamage: 0f, armorKinetic: 0f));

                var afterHit = new float[7];
                float prev = s.ShieldBuffer;
                bool overcharged = false;
                for (int hit = 0; hit < 7; hit++)
                {
                    DamageResolver.ResolveHit(w, s, src, DamageChannel.Kinetic, 60f, dir);
                    // 任何一发最多扣掉它自己带来的 60：扣多了就是把同一笔超额记了两遍。
                    if (prev - s.ShieldBuffer > 60f + 1e-3f) overcharged = true;
                    prev = s.ShieldBuffer;
                    afterHit[hit] = s.ShieldBuffer;
                    if (hit < 6 && !s.ShieldBroken) Advance(w, 0.5f);
                }

                Check("重叠命中每发最多扣自己那份（无重复记账）", !overcharged);
                Check("前两发在阈值内不扣池（300）", Math.Abs(afterHit[1] - 300f) < 0.01f,
                    afterHit[1].ToString("0.0"));
                Check("第 3、4 发各扣自己那份（180）", Math.Abs(afterHit[3] - 180f) < 0.01f,
                    afterHit[3].ToString("0.0"));
                Check("窗口部分过期后不退还已扣、也不双倍扣（120）",
                    Math.Abs(afterHit[4] - 120f) < 0.01f, afterHit[4].ToString("0.0"));
                Check("持续饱和第 7 发打空池并破盾", s.ShieldBroken && s.ShieldBuffer <= 0.01f,
                    "buffer=" + s.ShieldBuffer.ToString("0.0"));
            }

            // 29c. 阈值以内怎么叠都不扣：窗口压满 120 也仍是满池。
            {
                var w = ShieldWorld();
                var s = ShieldTarget(w, ShieldStats(frontDr: 1f, drainPerDamage: 0f, armorKinetic: 0f));
                for (int hit = 0; hit < 2; hit++)
                {
                    DamageResolver.ResolveHit(w, s, src, DamageChannel.Kinetic, 60f, dir);
                    if (hit < 1) Advance(w, 0.5f);
                }
                Check("窗口累计恰在阈值上不扣池", Math.Abs(s.ShieldBuffer - 300f) < 0.01f,
                    s.ShieldBuffer.ToString("0.0"));
            }
        }

    }

    // === 4. 能源、开火、配置加载、炮塔化与逐炮座事件 ===
    private static void TestEnergyWeaponsAndTurrets()
    {
        // 30. 熄火后持续请求满推：能源必须还能回升并重新点火
        {
            // 极端剖面：40 容量 / 1.0 再生 / 5.0 满推耗电 → 约 10 s 见底；
            // 阈值 25% = 10 点，熄火后再 10 s 才够重新点火。
            var power = new PowerProfile(40f, 1.0f, 5.0f, 0f, 1f, 0.25f);
            var stats = new ResolvedShipStats(200f, 200f, 30f, 10f, 180f, 220f, 3f, 50f, 2f, 0.9f,
                0.30f, new ManeuverProfile(2.5f, 20f, 12f, 36f, 80f, 48f, 144f), 1f, power);

            var spec = new BattleStartSpec
            {
                BattleId = new EntityId("battle.pump"),
                MissionId = "mission.smoke",
                OriginSystemId = new EntityId("sys.kaila"),
                TargetSystemId = new EntityId("sys.kaila"),
                Allies = new[]
                {
                    new FleetEntry
                    {
                        ShipId = new EntityId("ally.engine"), DefinitionId = new ContentId("ship.test"),
                        Role = StarPawn.Combat.Contracts.SquadRole.Flagship, SquadIndex = 0,
                        Spawn = new SpawnPoint(0f, 0f, 0f, 0f, 0f, 0f),
                        Stats = stats, InheritedHull01 = 1f
                    }
                },
                Enemies = new[]
                {
                    new FleetEntry
                    {
                        ShipId = new EntityId("enemy.far"), DefinitionId = new ContentId("ship.test"),
                        Role = StarPawn.Combat.Contracts.SquadRole.Escort, SquadIndex = 1,
                        // 放到 5000 km 外：这条只测「熄火能否恢复」，不能让敌舰在测量窗口里开火，
                        // 否则护盾抗伤电费会混进能源曲线，测出来的数就说不清是谁造成的。
                        Spawn = new SpawnPoint(0f, 0f, 5000f, 180f, 0f, 0f),
                        Stats = stats, InheritedHull01 = 1f
                    }
                },
                BattlefieldLayout = "open_space",
                Objective = new BattleObjective { Kind = "DestroyAll", TimeLimitSeconds = 600f },
                RandomSeed = 17,
                FixedStep = 1f / 30f
            };

            var rt = new StarPawn.Combat.Domain.CombatRuntime();
            rt.Initialize(spec);
            var helm = new HelmCommand { ShipId = new EntityId("ally.engine"), Thrust = 1f };

            bool locked = false;
            for (int i = 0; i < 600 && !locked; i++)
            {
                rt.Submit(helm);
                rt.Step();
                locked = rt.ReadSnapshot().Ships[0].PropulsionLocked;
            }
            Check("满推会把能源打到熄火", locked);

            // 熄火之后每 tick 仍提交满推。旧实现会继续为这笔「不会发生的推力」收费，
            // 能源死在 0 上，舰船永远回不到重启阈值——AI 每 tick 重写档位，最容易命中。
            bool restored = false;
            float energyAfter5s = -1f;
            for (int i = 0; i < 900; i++)
            {
                rt.Submit(helm);
                rt.Step();
                foreach (var e in rt.DrainEvents()) if (e.Kind == "PowerRestored") restored = true;
                if (i == 150) energyAfter5s = rt.ReadSnapshot().Ships[0].Energy01;
            }
            Check("熄火后仍请求满推，能源照样回升", energyAfter5s > 0.03f,
                "5 s 后 energy=" + energyAfter5s.ToString("0.000"));
            Check("回充过阈值后能重新点火", restored);
        }

        // 31. 开火失败不改任何状态：射程外连点不扣电、不出弹、不进装填
        {
            ResolvedShipStats gunStats = new ResolvedShipStats(
                800f, 20f, 20f, 100f, 320f, 300f, 6f, 300f, 8f, 0.92f,
                0.37f, new ManeuverProfile(2.5f, 20f, 12f, 36f, 80f, 48f, 144f), 1f,
                new PowerProfile(120f, 3.2f, 4.4f, 0.9f, 7f, 0.18f),
                new ArmorProfile(0.20f, 0.35f),
                new ShieldProfile(0.85f, 0.55f, 0.15f, 0.25f, 4f, 8f, 0.12f, 0.3f),
                new OverloadProfile(120f, 1.5f, 300f, 6f));

            StarPawn.Combat.Domain.CombatRuntime MakeGunRuntime(string battleId)
            {
                var spec = new BattleStartSpec
                {
                    BattleId = new EntityId(battleId),
                    MissionId = "mission.smoke",
                    OriginSystemId = new EntityId("sys.kaila"),
                    TargetSystemId = new EntityId("sys.kaila"),
                    Allies = new[]
                    {
                        new FleetEntry
                        {
                            ShipId = new EntityId("ally.gun"), DefinitionId = new ContentId("ship.g_cruiser"),
                            Role = StarPawn.Combat.Contracts.SquadRole.Flagship, SquadIndex = 0,
                            Spawn = new SpawnPoint(0f, 0f, 0f, 0f, 0f, 0f),
                            Stats = gunStats, InheritedHull01 = 1f
                        }
                    },
                    Enemies = new[]
                    {
                        new FleetEntry
                        {
                            ShipId = new EntityId("enemy.far"), DefinitionId = new ContentId("ship.a_patrol"),
                            Role = StarPawn.Combat.Contracts.SquadRole.Escort, SquadIndex = 1,
                            Spawn = new SpawnPoint(0f, 0f, 900f, 180f, 0f, 0f),
                            Stats = gunStats, InheritedHull01 = 1f
                        }
                    },
                    BattlefieldLayout = "open_space",
                    Objective = new BattleObjective { Kind = "DestroyAll", TimeLimitSeconds = 300f },
                    RandomSeed = 19,
                    FixedStep = 1f / 30f
                };
                var rt = new StarPawn.Combat.Domain.CombatRuntime();
                rt.Initialize(spec);
                return rt;
            }

            var ally = new EntityId("ally.gun");
            var outOfRange = MakeGunRuntime("battle.gun.far");
            outOfRange.Submit(new AimCommand { ShipId = ally, WorldX = 0f, WorldY = 0f, WorldZ = 400f });
            outOfRange.Submit(new FireCommand { ShipId = ally });
            outOfRange.Step();
            var miss = outOfRange.ReadSnapshot();

            Check("射程外开火不扣电", Math.Abs(miss.Ships[0].Energy01 - 1f) < 1e-4f,
                "energy=" + miss.Ships[0].Energy01.ToString("0.0000"));
            Check("射程外开火不出弹", miss.Projectiles.Length == 0, "shells=" + miss.Projectiles.Length);
            Check("射程外开火不进装填", Math.Abs(miss.Ships[0].Reload01 - 1f) < 1e-3f,
                "reload=" + miss.Ships[0].Reload01.ToString("0.000"));

            // 对照组：同样的输入换成射程内，必须扣电且出弹——否则上面三条可能是「根本没开火」而不是「被拦下」。
            var inRange = MakeGunRuntime("battle.gun.near");
            inRange.Submit(new AimCommand { ShipId = ally, WorldX = 0f, WorldY = 0f, WorldZ = 200f });
            inRange.Submit(new FireCommand { ShipId = ally });
            inRange.Step();
            var hit = inRange.ReadSnapshot();
            Check("射程内开火扣电并出弹",
                hit.Projectiles.Length == 1 && hit.Ships[0].Energy01 < 1f,
                "shells=" + hit.Projectiles.Length + " energy=" + hit.Ships[0].Energy01.ToString("0.0000"));
            bool rawAimDirection = false;
            foreach (var ev in inRange.DrainEvents())
            {
                if (ev.Kind == "Fire" && ev.Shot != null)
                    rawAimDirection |= new Vec3(ev.Shot.Direction.X, ev.Shot.Direction.Y, 0f).Length < 0.01f &&
                        ev.Shot.Direction.Z > 0.99f;
            }
            Check("非锁定开火按原始瞄准点出膛", hit.Projectiles.Length == 1 && rawAimDirection);

            // 同一把炮换成锁定移动目标：出膛方向必须向右偏，吃到来向速度提前量。
            var leadWorld = new CombatWorld
            {
                Spec = new BattleStartSpec { FixedStep = 1f / 30f },
                Clock = new SimClock(1, 1f / 30f)
            };
            var gunner = new CombatShip
            {
                Id = new EntityId("aim.gunner"), IsAlly = true, Stats = gunStats,
                Hull = gunStats.MaxHull, Energy = gunStats.Power.Capacity,
                Power = PowerAllocation.Balanced, Pos = Vec3.Zero
            };
            var moving = new CombatShip
            {
                Id = new EntityId("aim.moving"), IsAlly = false, Stats = gunStats,
                Hull = gunStats.MaxHull, Pos = new Vec3(0f, 0f, 200f),
                Velocity = new Vec3(10f, 0f, 0f)
            };
            gunner.ResetTurrets(); moving.ResetTurrets();
            gunner.LockedTargetId = moving.Id; gunner.HasAim = true; gunner.FireRequested = true;
            leadWorld.Ships.Add(gunner); leadWorld.Ships.Add(moving);
            WeaponSystem.Step(leadWorld, 1f / 30f);
            Check("锁定开火自动响应提前量", gunner.AimUsesLead && leadWorld.Shells.Count == 1 &&
                leadWorld.Shells[0].Vel.X > 0f && leadWorld.Shells[0].Vel.Z > 0f,
                "vx=" + (leadWorld.Shells.Count > 0 ? leadWorld.Shells[0].Vel.X.ToString("0.00") : "none"));
        }

        // 32. 非法配置必须报错，不能被契约层的 clamp 悄悄改成合法值
        {
            string shipsDir = FindContentShipsDir();
            if (shipsDir == null)
            {
                Check("找得到 content/ships（非法配置用例）", false, "本机 cwd 不在仓库内");
            }
            else
            {
                string text = File.ReadAllText(Path.Combine(shipsDir, "g_cruiser.json"));
                string id;
                ResolvedShipStats st;
                string[] errs;

                bool ok = ShipConfigParser.TryParse(
                    text.Replace("\"frontDr\": 0.85", "\"frontDr\": 1.5"), out id, out st, out errs);
                Check("frontDr 填 1.5 报错（不能截成 1）",
                    !ok && string.Join("; ", errs).Contains("shield.frontDr"), string.Join("; ", errs));

                ok = ShipConfigParser.TryParse(
                    text.Replace("\"threshold\": 120", "\"threshold\": -5"), out id, out st, out errs);
                Check("threshold 填负数报错（不能改成 1）",
                    !ok && string.Join("; ", errs).Contains("overload.threshold"), string.Join("; ", errs));
            }
        }

        // 33. 炮塔化：每座独立装填、各自判射界、齐射总伤守恒
        {
            ResolvedShipStats cruiser;
            bool gotCruiser = ShipCatalog.Builtin.TryGet("ship.g_cruiser", out cruiser);
            Check("巡洋舰炮座表进得来（4 座）",
                gotCruiser && cruiser.Turrets.Length == 4,
                gotCruiser ? "turrets=" + cruiser.Turrets.Length : "no stats");

            float salvo = 0f;
            for (int i = 0; i < cruiser.Turrets.Length; i++) salvo += cruiser.Turrets[i].Damage;
            Check("齐射总伤守恒（4×25 = 舰体 100）", Math.Abs(salvo - cruiser.GunDamage) < 1e-3f,
                "salvo=" + salvo.ToString("0.0") + " gunDamage=" + cruiser.GunDamage.ToString("0.0"));

            CombatWorld MakeGunner(out CombatShip ship)
            {
                var w = ShieldWorld();
                ship = new CombatShip
                {
                    Id = new EntityId("gunner"),
                    Stats = cruiser,
                    Pos = Vec3.Zero,
                    Attitude = Quat.Identity,
                    Hull = cruiser.MaxHull,
                    Energy = cruiser.Power.Capacity,
                    LastHitTime = -999f
                };
                ship.ResetTurrets();
                w.Ships.Add(ship);
                return w;
            }

            void AdvanceGuns(CombatWorld w, float seconds)
            {
                int ticks = (int)Math.Round(seconds / w.Clock.FixedStep);
                for (int i = 0; i < ticks; i++) WeaponSystem.Step(w, w.Clock.FixedStep);
            }

            // (a) 正侧方：四门都能压过来，一次开火命令打出四发（这才是「齐射」）
            {
                var w = MakeGunner(out var s);
                s.AimPoint = new Vec3(100f, 0f, 0f);
                s.HasAim = true;
                WeaponSystem.Step(w, w.Clock.FixedStep);      // 只为统计就位数
                Check("正侧方：四座全部就位（4/4）",
                    s.TurretsLoaded == 4 && s.TurretsInArc == 4,
                    s.TurretsInArc + "/" + s.TurretsLoaded);

                s.FireRequested = true;
                WeaponSystem.Step(w, w.Clock.FixedStep);
                Check("一次开火命令 = 一次齐射（4 发）", w.Shells.Count == 4, "shells=" + w.Shells.Count);
                Check("四门炮各自进装填", s.TurretsLoaded == 0, "loaded=" + s.TurretsLoaded);

                AdvanceGuns(w, 8f);   // 6 s × 交战档系数 1.128 ≈ 6.8 s
                Check("装填完成四门一起回来（不共用一个 CD）", s.TurretsLoaded == 4,
                    "loaded=" + s.TurretsLoaded);
            }

            // (b) 正前方：舰尾炮插不上手，两门舰首炮开火——这就是「打不到自己舰体」的判据
            {
                var w = MakeGunner(out var s);
                s.AimPoint = new Vec3(0f, 0f, 100f);
                s.HasAim = true;
                WeaponSystem.Step(w, w.Clock.FixedStep);
                Check("正前方：只有舰首两门就位（2/4）",
                    s.TurretsLoaded == 4 && s.TurretsInArc == 2,
                    s.TurretsInArc + "/" + s.TurretsLoaded);

                s.FireRequested = true;
                WeaponSystem.Step(w, w.Clock.FixedStep);
                Check("舰尾炮不出弹，且只按两发扣电",
                    w.Shells.Count == 2 &&
                    Math.Abs(s.Energy - (cruiser.Power.Capacity - 2f * cruiser.Power.WeaponDrainPerShot)) < 1e-2f,
                    "shells=" + w.Shells.Count + " energy=" + s.Energy.ToString("0.00"));
                Check("被射界拦下的炮不进装填（也不会白扣电）",
                    s.TurretReload[0] > 0f && s.TurretReload[1] > 0f &&
                    s.TurretReload[2] == 0f && s.TurretReload[3] == 0f,
                    "bow=" + s.TurretReload[0].ToString("0.00") + " stern=" + s.TurretReload[2].ToString("0.00"));
            }

            // (c) 正后方：反过来，只有两门舰尾炮能打
            {
                var w = MakeGunner(out var s);
                s.AimPoint = new Vec3(0f, 0f, -100f);
                s.HasAim = true;
                WeaponSystem.Step(w, w.Clock.FixedStep);
                Check("正后方：只有舰尾两门就位（2/4）",
                    s.TurretsInArc == 2, s.TurretsInArc + "/4");

                s.FireRequested = true;
                WeaponSystem.Step(w, w.Clock.FixedStep);
                Check("正后方开火 → 两发，舰首炮保持待发",
                    w.Shells.Count == 2 && s.TurretReload[0] == 0f && s.TurretReload[2] > 0f,
                    "shells=" + w.Shells.Count);
            }

            // (d) 解析器：炮座缺 yawCenter / channel 写错都必须报错并给出路径
            string shipsDir = FindContentShipsDir();
            if (shipsDir == null)
            {
                Check("找得到 content/ships（炮座用例）", false, "本机 cwd 不在仓库内");
            }
            else
            {
                string text = File.ReadAllText(Path.Combine(shipsDir, "g_cruiser.json"));
                string id;
                ResolvedShipStats st;
                string[] errs;

                bool ok = ShipConfigParser.TryParse(
                    text.Replace("\"yawCenter\": 180", "\"yawCenterX\": 180"), out id, out st, out errs);
                Check("炮座缺 yawCenter 报错并指到 turrets[2]",
                    !ok && string.Join("; ", errs).Contains("turrets[2].yawCenter"),
                    string.Join("; ", errs));

                ok = ShipConfigParser.TryParse(
                    text.Replace("\"yawHalfArc\": 140", "\"yawHalfArc\": 200"), out id, out st, out errs);
                Check("yawHalfArc 超过 180 报错", !ok && string.Join("; ", errs).Contains("yawHalfArc"),
                    string.Join("; ", errs));

                ok = ShipConfigParser.TryParse(
                    text.Replace("\"damage\": 25", "\"channel\": \"laser\""), out id, out st, out errs);
                Check("channel 写错报错（不许静默当动能）",
                    !ok && string.Join("; ", errs).Contains("channel"),
                    string.Join("; ", errs));

                // 只改通道的旧配置缺少对应投送，必须拒绝。
                ok = ShipConfigParser.TryParse(
                    text.Replace("\"damage\": 25", "\"channel\": \"beam\""), out id, out st, out errs);
                string beamError = string.Join("; ", errs);
                Check("只改 channel=beam 的动能炮座被拒",
                    !ok && beamError.Contains("turrets[0].channel") && beamError.Contains("不匹配"),
                    beamError);
            }
        }

        // 34. 逐炮座结构化数据：快照明细 + 开火事件载荷（表现层接口）
        {
            ResolvedShipStats cruiser;
            if (!ShipCatalog.Builtin.TryGet("ship.g_cruiser", out cruiser))
            {
                Check("巡洋舰属性就位（逐座快照用例）", false, "Builtin 里没有 ship.g_cruiser");
            }
            else
            {
                var gunnerId = new EntityId("ally.gunner");
                var spec = new BattleStartSpec
                {
                    BattleId = new EntityId("battle.turretui"),
                    MissionId = "mission.smoke",
                    OriginSystemId = new EntityId("sys.kaila"),
                    TargetSystemId = new EntityId("sys.kaila"),
                    Allies = new[]
                    {
                        new FleetEntry
                        {
                            ShipId = gunnerId,
                            DefinitionId = new ContentId("ship.g_cruiser"),
                            Role = StarPawn.Combat.Contracts.SquadRole.Flagship,
                            SquadIndex = 0,
                            Spawn = new SpawnPoint(0f, 0f, 0f, 0f, 0f, 0f),
                            Stats = cruiser, InheritedHull01 = 1f
                        }
                    },
                    // 敌舰放到 5000 km 外：DestroyAll 在「没有敌人」时第一 tick 就判胜利，
                    // 之后 Step 会整体早退——那就测不到开火了。放一个够不着的目标即可。
                    Enemies = new[]
                    {
                        new FleetEntry
                        {
                            ShipId = new EntityId("enemy.far"),
                            DefinitionId = new ContentId("ship.g_cruiser"),
                            Role = StarPawn.Combat.Contracts.SquadRole.Escort,
                            SquadIndex = 1,
                            Spawn = new SpawnPoint(0f, 0f, 5000f, 180f, 0f, 0f),
                            Stats = cruiser, InheritedHull01 = 1f
                        }
                    },
                    BattlefieldLayout = "open_space",
                    Objective = new BattleObjective { Kind = "DestroyAll", TimeLimitSeconds = 600f },
                    RandomSeed = 5,
                    FixedStep = 1f / 30f
                };

                var rt = new CombatRuntime();
                rt.Initialize(spec);
                rt.Submit(new AimCommand { ShipId = gunnerId, WorldX = 0f, WorldY = 0f, WorldZ = 100f });
                rt.Step();

                var ship = rt.ReadSnapshot().Ships[0];
                Check("快照带逐座明细，座数与配置一致",
                    ship.Turrets != null && ship.Turrets.Length == cruiser.Turrets.Length,
                    ship.Turrets == null ? "null" : ship.Turrets.Length.ToString());

                bool idsOk = ship.Turrets != null && ship.Turrets.Length == cruiser.Turrets.Length;
                string idTrace = "";
                if (idsOk)
                {
                    for (int i = 0; i < ship.Turrets.Length; i++)
                    {
                        if (ship.Turrets[i].TurretId != cruiser.Turrets[i].Id) idsOk = false;
                        idTrace += (i > 0 ? "," : "") + ship.Turrets[i].TurretId;
                    }
                }
                Check("逐座 ID 与配置同序（表现层靠它匹配视觉炮塔）", idsOk, idTrace);

                Check("正前方：首两座可开火、尾两座装填好但出界",
                    ship.Turrets[0].CanFire && ship.Turrets[1].CanFire &&
                    !ship.Turrets[2].CanFire && !ship.Turrets[3].CanFire &&
                    ship.Turrets[2].Loaded && ship.Turrets[3].Loaded,
                    "canFire=" + ship.Turrets[0].CanFire + "/" + ship.Turrets[1].CanFire + "/" +
                    ship.Turrets[2].CanFire + "/" + ship.Turrets[3].CanFire);

                Check("逐座装填进度开局为 1（满）",
                    ship.Turrets[0].Reload01 > 0.999f && ship.Turrets[3].Reload01 > 0.999f,
                    "r=" + ship.Turrets[0].Reload01.ToString("0.000"));

                // 出界的那两座也要有瞄准方向：视觉炮塔在「打不了」时照样该朝目标转，
                // 只是抬不起头/够不着——这正是 InArc 与 AimDir 必须分开的理由。
                bool aimOk = true;
                for (int i = 0; i < ship.Turrets.Length; i++)
                {
                    var t = ship.Turrets[i];
                    if (!t.HasAim) aimOk = false;
                    if (Math.Abs(t.AimLocalDir.Length - 1f) > 1e-3f) aimOk = false;
                    if (t.AimLocalDir.Z < 0.99f) aimOk = false;   // 目标在正前，舰体坐标下应指向 +Z
                }
                Check("逐座瞄准方向给齐（舰体坐标，出界的也有）", aimOk,
                    "bow.l=" + ship.Turrets[0].AimLocalDir);

                rt.Submit(new FireCommand { ShipId = gunnerId });
                rt.Step();
                var after = rt.ReadSnapshot().Ships[0];
                Check("开火后只有开火那两座进装填",
                    after.Turrets[0].Reload01 < 0.02f && after.Turrets[1].Reload01 < 0.02f &&
                    after.Turrets[2].Reload01 > 0.999f && after.Turrets[3].Reload01 > 0.999f,
                    "r=" + after.Turrets[0].Reload01.ToString("0.000") + "/" +
                    after.Turrets[2].Reload01.ToString("0.000"));

                TurretShot shot = null;
                int fireCount = 0;
                bool shotsOk = true;
                string turretTrace = "";
                foreach (var e in rt.DrainEvents())
                {
                    if (e.Kind != "Fire") continue;
                    fireCount++;
                    if (e.Shot == null || e.Shot.ProjectileId.IsEmpty || string.IsNullOrEmpty(e.Shot.TurretId))
                    {
                        shotsOk = false;
                        continue;
                    }
                    if (shot == null) shot = e.Shot;
                    turretTrace += (turretTrace.Length > 0 ? "," : "") + e.Shot.TurretId;
                }
                Check("Fire 事件带结构化载荷（舰/座/弹/出膛点）",
                    fireCount == 2 && shotsOk && turretTrace.Contains("bow.l") && turretTrace.Contains("bow.r"),
                    "count=" + fireCount + " ids=" + turretTrace);

                if (shot != null)
                {
                    // 舰在原点、姿态 identity、速度 0：出膛点应当就是该炮座的安装点。
                    int idx = -1;
                    for (int i = 0; i < cruiser.Turrets.Length; i++)
                        if (cruiser.Turrets[i].Id == shot.TurretId) idx = i;

                    bool originOk = idx >= 0 &&
                        Vec3.Distance(shot.Origin, cruiser.Turrets[idx].MountLocal) < 0.01f;
                    Check("出膛点 = 炮座安装点（不是舰体重心）", originOk,
                        "origin=" + shot.Origin + " mount=" + (idx >= 0 ? cruiser.Turrets[idx].MountLocal.ToString() : "?"));

                    // 再走两 tick，用弹丸实际位移核对方向（散布已含在 Direction 里）。
                    rt.Step();
                    rt.Step();
                    var later = rt.ReadSnapshot();
                    Vec3 pos = Vec3.Zero;
                    bool found = false;
                    for (int i = 0; i < later.Projectiles.Length; i++)
                        if (later.Projectiles[i].ProjectileId == shot.ProjectileId)
                        {
                            pos = new Vec3(later.Projectiles[i].X, later.Projectiles[i].Y, later.Projectiles[i].Z);
                            found = true;
                        }
                    bool dirOk = found &&
                        Vec3.Dot((pos - shot.Origin).Normalized, shot.Direction) > 0.999f;
                    Check("载荷方向与弹道一致（曳光弹可以照它画）", dirOk,
                        found ? "dot=" + Vec3.Dot((pos - shot.Origin).Normalized, shot.Direction).ToString("0.0000")
                              : "找不到这颗弹");
                }

                // 装填中的逐座进度：条没走满时 Loaded 必须为 false，CanFire 必须为 false。
                rt.Step();
                var mid = rt.ReadSnapshot().Ships[0];
                Check("装填中：Reload01 落在 (0,1) 且不能再开火",
                    mid.Turrets[0].Reload01 > 0f && mid.Turrets[0].Reload01 < 1f &&
                    !mid.Turrets[0].Loaded && !mid.Turrets[0].CanFire,
                    "r=" + mid.Turrets[0].Reload01.ToString("0.000") + " loaded=" + mid.Turrets[0].Loaded);
            }

            // 编成校验也要拦住以光束通道配动能投送的手工属性。
            var beamStats = new ResolvedShipStats(
                100f, 20f, 30f, 10f, 300f, 3f, 3f, 60f, 2f, 0.9f, 0.25f,
                new ManeuverProfile(2.5f, 30f, 18f, 54f, 120f, 72f, 216f), 1f, PowerProfile.Default,
                ArmorProfile.Default, ShieldProfile.DefaultFor(2f), OverloadProfile.DefaultFor(60f),
                new[]
                {
                    new TurretProfile("laser", 0f, 0f, 0.3f, 0f, 180f, -90f, 90f,
                        3f, 10f, 300f, 200f, DamageChannel.Beam)
                });
            var beamCheck = BattleRules.ValidateStats(beamStats);
            Check("编成校验拒绝没有光束投送的 Beam 通道",
                !beamCheck.Success && beamCheck.Error.Code.Contains("UNSUPPORTED_CHANNEL"),
                beamCheck.Success ? "居然通过了" : beamCheck.Error.ToString());
        }


        // 外层护盾能接住擦过舰体的炮弹，破盾或断电后同一路径应穿过。
        {
            ShipCatalog.Builtin.TryGet("ship.a_patrol", out var sphereStats);
            foreach (string mode in new[] { "active", "broken", "unpowered" })
            {
                var world = new CombatWorld();
                var target = new CombatShip
                {
                    Id = new EntityId("sphere.target"), Stats = sphereStats,
                    IsAlly = false, Hull = sphereStats.MaxHull,
                    Attitude = Quat.FromEulerDeg(0f, 0f, 0f),
                    ShieldBuffer = sphereStats.Overload.BufferCapacity,
                    Energy = mode == "unpowered" ? 0f : sphereStats.Power.Capacity,
                    ShieldBroken = mode == "broken"
                };
                world.Ships.Add(target);
                world.Shells.Add(new Projectile
                {
                    OwnerId = new EntityId("sphere.shooter"), FromAlly = true,
                    PrevPos = new Vec3(1.2f, 0f, 10f), Pos = new Vec3(1.2f, 0f, -10f),
                    Vel = new Vec3(0f, 0f, -600f), Damage = 1f
                });
                DamageSystem.Step(world, 1f / 30f);
                bool shouldHit = mode == "active";
                Check("球形护盾擦边判定 " + mode, (world.Shells.Count == 0) == shouldHit, mode);
                if (shouldHit)
                {
                    var hit = world.Events.Find(e => e.Kind == "Hit");
                    Check("命中事件携带球面接触点", hit != null && hit.HitPosition.HasValue &&
                        Math.Abs(hit.HitPosition.Value.Length - sphereStats.ShieldRadiusKm) < 1e-4f,
                        "护盾半径=" + sphereStats.ShieldRadiusKm);
                }
            }
            string legacyJson = File.ReadAllText(Path.Combine(FindContentShipsDir(), "a_patrol.json"));
            string withoutShield = legacyJson.Replace("\"shieldRadiusKm\": 1.8,", "");
            bool parsed = ShipConfigParser.TryParse(withoutShield, out var legacyId,
                out var legacyStats, out var legacyErrors);
            Check("旧配置缺省护盾半径兼容舰体球", parsed &&
                Math.Abs(legacyStats.ShieldRadiusKm - legacyStats.HullRadiusKm) < 1e-5f,
                string.Join("; ", legacyErrors));
            bool invalid = ShipConfigParser.TryParse(legacyJson.Replace("\"shieldRadiusKm\": 1.8",
                "\"shieldRadiusKm\": 0.1"), out legacyId, out legacyStats, out legacyErrors);
            Check("拒绝护盾小于舰体的配置", !invalid, string.Join("; ", legacyErrors));
        }

        // 多种子、三种交战朝向，验证布局约束和地形随机源隔离。
        {
            ShipCatalog.Builtin.TryGet("ship.a_patrol", out var stats);
            bool placementValid = true, reproducible = true, isolated = true;
            bool fullCount = true, varied = false;
            Vec3 previous = Vec3.Zero;
            for (int seed = 1; seed <= 12; seed++)
            {
                Vec3 end = seed % 3 == 0 ? new Vec3(2600f, 0f, 0f) :
                    seed % 3 == 1 ? new Vec3(0f, 2600f, 0f) : new Vec3(0f, 0f, 2600f);
                var spec = new BattleStartSpec
                {
                    BattleId = new EntityId("asteroid.test"), RandomSeed = seed,
                    BattlefieldLayout = "asteroid_belt_01", FixedStep = 1f / 30f,
                    Allies = new[] { new FleetEntry { ShipId = new EntityId("a"), Stats = stats,
                        Spawn = new SpawnPoint(0f, 0f, 0f), InheritedHull01 = 1f } },
                    Enemies = new[] { new FleetEntry { ShipId = new EntityId("b"), Stats = stats,
                        Spawn = new SpawnPoint(end.X, end.Y, end.Z, 0f, 0f, 0f), InheritedHull01 = 1f } }
                };
                var first = new CombatRuntime();
                var second = new CombatRuntime();
                first.Initialize(spec);
                second.Initialize(spec);
                var rocks = first.ReadSnapshot().Obstacles;
                var copy = second.ReadSnapshot().Obstacles;
                fullCount &= rocks.Length == 40;
                reproducible &= rocks.Length == copy.Length;
                for (int i = 0; i < rocks.Length; i++)
                {
                    var rock = rocks[i];
                    Vec3 pos = new Vec3(rock.X, rock.Y, rock.Z);
                    float t = Math.Max(0f, Math.Min(1f, Vec3.Dot(pos, end) / end.SqrLength));
                    placementValid &= Vec3.Distance(pos, end * t) >= 39f + rock.RadiusKm - 1e-3f;
                    placementValid &= pos.Length >= 78f + stats.ShieldRadiusKm + rock.RadiusKm - 1e-3f &&
                        Vec3.Distance(pos, end) >= 78f + stats.ShieldRadiusKm + rock.RadiusKm - 1e-3f;
                    reproducible &= i < copy.Length && rock.X == copy[i].X && rock.Y == copy[i].Y &&
                        rock.Z == copy[i].Z && rock.RadiusKm == copy[i].RadiusKm;
                    for (int j = 0; j < i; j++)
                        placementValid &= Vec3.Distance(pos, new Vec3(rocks[j].X, rocks[j].Y, rocks[j].Z)) >=
                            rock.RadiusKm + rocks[j].RadiusKm + AsteroidFieldGenerator.SurfaceGapKm - 1e-3f;
                }
                if (rocks.Length > 0)
                {
                    Vec3 current = new Vec3(rocks[0].X, rocks[0].Y, rocks[0].Z);
                    if (seed > 1) varied |= Vec3.Distance(previous, current) > 1f;
                    previous = current;
                }
                var world = new CombatWorld { Spec = spec, Rng = new DeterministicRandom(seed) };
                AsteroidFieldGenerator.Generate(world, spec);
                isolated &= world.Rng.NextFloat() == new DeterministicRandom(seed).NextFloat();
                spec.AsteroidCount = 0;
                first.Initialize(spec);
                placementValid &= first.ReadSnapshot().Obstacles.Length == 0;
                spec.AsteroidCount = 40;
                spec.BattlefieldLayout = "empty_space";
                first.Initialize(spec);
                placementValid &= first.ReadSnapshot().Obstacles.Length == 0;
            }
            Check("陨石多种子安全区、通道、间距及空地图", placementValid);
            Check("陨石默认预算在标准布局中完整生成", fullCount);
            Check("同种子与布局的地形完全可复现", reproducible);
            Check("不同种子产生不同布局", varied);
            Check("地形生成不消耗战斗随机序列", isolated);
        }

    }

    // === 5. 飞行辅助状态机、AlignVelocity、Brake 与输入优先级 ===
    private static void TestFlightAssist()
    {
        // 35. 飞行辅助：模式、阶段、结束原因的状态切换（走真实 CombatRuntime 的命令入口）
        {
            var ally = new EntityId("ally.assist");
            var enemy = new EntityId("enemy.far");
            var rt = new CombatRuntime();
            rt.Initialize(AssistSpec("battle.assist", ally, enemy));

            // 先造出「有速度、但舰首没对上」：AlignVelocity 有实际算法了，
            // 静止的船会因为「速度过低没有可对齐的方向」立刻结束，测不到状态机。
            // 侧滑的对齐要一百多 tick 才收敛，下面这十来帧里模式一直是开着的。
            BuildSideSlip(rt, ally, 60, 120, -1f);

            var s0 = rt.ReadSnapshot().Ships[0];
            Check("辅助初始为 Off", s0.AssistMode == AssistMode.Off, s0.AssistMode.ToString());
            Check("辅助初始未运行", s0.AssistStage == AssistStage.Idle, s0.AssistStage.ToString());
            Check("辅助初始没有结束原因", s0.AssistEndReason == AssistEndReason.None, s0.AssistEndReason.ToString());

            // Submit 只校验并入队，落地要等下一帧（和其它命令同一套入队语义）。
            var ok = rt.Submit(new AssistCommand { ShipId = ally, Mode = AssistMode.AlignVelocity });
            Check("辅助命令提交成功", ok.Success, ok.Error.Code);
            Check("辅助命令提交后尚未生效", rt.ReadSnapshot().Ships[0].AssistMode == AssistMode.Off);

            rt.Step();
            var s1 = rt.ReadSnapshot().Ships[0];
            Check("下一帧进入对齐阶段",
                s1.AssistMode == AssistMode.AlignVelocity && s1.AssistStage == AssistStage.Aligning,
                s1.AssistMode + "/" + s1.AssistStage);
            Check("模式与阶段配对合法", BattleRules.IsLegalAssistStage(s1.AssistMode, s1.AssistStage));

            // 换模式：旧阶段与旧结束原因一起清掉
            rt.Submit(new AssistCommand { ShipId = ally, Mode = AssistMode.Brake });
            rt.Step();
            var s2 = rt.ReadSnapshot().Ships[0];
            Check("切到制动模式进入制动转向阶段",
                s2.AssistMode == AssistMode.Brake && s2.AssistStage == AssistStage.BrakeTurning,
                s2.AssistMode + "/" + s2.AssistStage);
            Check("换模式后没有残留结束原因", s2.AssistEndReason == AssistEndReason.None, s2.AssistEndReason.ToString());

            // 重复请求同一模式：进度保持，不能被命令重置
            rt.Submit(new AssistCommand { ShipId = ally, Mode = AssistMode.Brake });
            rt.Step();
            var s3 = rt.ReadSnapshot().Ships[0];
            Check("重复请求同一模式保持现有阶段",
                s3.AssistMode == AssistMode.Brake && s3.AssistStage == AssistStage.BrakeTurning,
                s3.AssistMode + "/" + s3.AssistStage);

            rt.Submit(new AssistCommand { ShipId = ally, Mode = AssistMode.AlignVelocity });
            rt.Step();
            var s4 = rt.ReadSnapshot().Ships[0];
            Check("切回对齐模式回到对齐阶段",
                s4.AssistMode == AssistMode.AlignVelocity && s4.AssistStage == AssistStage.Aligning,
                s4.AssistMode + "/" + s4.AssistStage);

            // Off = 显式取消
            rt.Submit(new AssistCommand { ShipId = ally, Mode = AssistMode.Off });
            rt.Step();
            var s5 = rt.ReadSnapshot().Ships[0];
            Check("Off 取消当前辅助",
                s5.AssistMode == AssistMode.Off && s5.AssistStage == AssistStage.Idle,
                s5.AssistMode + "/" + s5.AssistStage);
            Check("取消原因记为手动取消", s5.AssistEndReason == AssistEndReason.Cancelled, s5.AssistEndReason.ToString());

            // 取消后再开：旧结束原因必须清掉，否则会挂在新模式上
            rt.Submit(new AssistCommand { ShipId = ally, Mode = AssistMode.Brake });
            rt.Step();
            var s6 = rt.ReadSnapshot().Ships[0];
            Check("重新开启后旧结束原因被清除",
                s6.AssistMode == AssistMode.Brake && s6.AssistEndReason == AssistEndReason.None,
                s6.AssistMode + "/" + s6.AssistEndReason);

            // 同一批里的多条命令：后一条覆盖前一条
            rt.Submit(new AssistCommand { ShipId = ally, Mode = AssistMode.AlignVelocity });
            rt.Submit(new AssistCommand { ShipId = ally, Mode = AssistMode.Brake });
            rt.Step();
            var s7 = rt.ReadSnapshot().Ships[0];
            Check("同一批的多条辅助命令后一条覆盖前一条",
                s7.AssistMode == AssistMode.Brake && s7.AssistStage == AssistStage.BrakeTurning,
                s7.AssistMode + "/" + s7.AssistStage);

            // Off 之后的 Off 是空操作：不能把上一次留下的结束原因冲掉
            rt.Submit(new AssistCommand { ShipId = ally, Mode = AssistMode.Off });
            rt.Step();
            var s8 = rt.ReadSnapshot().Ships[0];
            Check("重复请求 Off 不改变已记录的结束原因",
                s8.AssistMode == AssistMode.Off && s8.AssistEndReason == AssistEndReason.Cancelled,
                s8.AssistMode + "/" + s8.AssistEndReason);
        }

        // 36. 飞行辅助命令的拒绝路径
        {
            var ally = new EntityId("ally.assist");
            var enemy = new EntityId("enemy.far");
            var rt = new CombatRuntime();
            rt.Initialize(AssistSpec("battle.assist.reject", ally, enemy));

            var noShip = rt.Submit(new AssistCommand { ShipId = new EntityId("ghost"), Mode = AssistMode.Brake });
            Check("不存在的舰船被拒绝", !noShip.Success && noShip.Error.Code == "NO_SUCH_SHIP", noShip.Error.Code);

            var noId = rt.Submit(new AssistCommand { ShipId = new EntityId(), Mode = AssistMode.Brake });
            Check("缺少舰船 ID 被拒绝", !noId.Success && noId.Error.Code == "BAD_SHIP_ID", noId.Error.Code);

            var badMode = rt.Submit(new AssistCommand { ShipId = ally, Mode = (AssistMode)99 });
            Check("非法辅助模式被拒绝", !badMode.Success && badMode.Error.Code == "BAD_ASSIST_MODE", badMode.Error.Code);

            var negMode = rt.Submit(new AssistCommand { ShipId = ally, Mode = (AssistMode)(-1) });
            Check("越界的负数模式被拒绝", !negMode.Success && negMode.Error.Code == "BAD_ASSIST_MODE", negMode.Error.Code);

            // 被拒的命令不该在下一步偷偷生效
            rt.Step();
            Check("被拒绝的命令不改变状态", rt.ReadSnapshot().Ships[0].AssistMode == AssistMode.Off);
        }

        // 37. 辅助模式切换本身不碰运动：速度、姿态、角速度都不许变
        {
            var ally = new EntityId("ally.assist");
            var enemy = new EntityId("enemy.far");
            var spec = AssistSpec("battle.assist.motion", ally, enemy);
            // 开局偏航 30°：先沿舰首加速，再把舰首转回来，制造一个真实的侧滑场景。
            spec.Allies[0].Spawn = new SpawnPoint(0f, 0f, 0f, 30f, 0f, 0f);
            var rt = new CombatRuntime();
            rt.Initialize(spec);

            // 加速 2 秒：推力沿舰首，速度也沿舰首
            for (int i = 0; i < 60; i++)
            {
                rt.Submit(new HelmCommand { ShipId = ally, Thrust = 1f });
                rt.Step();
            }
            // 停推并把舰首转回来：速度矢量不动、姿态变 → 侧滑
            for (int i = 0; i < 30; i++)
            {
                rt.Submit(new HelmCommand { ShipId = ally, Thrust = 0f, Yaw = -1f });
                rt.Step();
            }
            // 松开操舵，等飞控把残余角速度收干净
            for (int i = 0; i < 20; i++)
            {
                rt.Submit(new HelmCommand { ShipId = ally, Thrust = 0f });
                rt.Step();
            }

            var before = rt.ReadSnapshot().Ships[0];
            float velYaw = (float)Math.Atan2(before.Vx, before.Vz) * 57.29578f;
            Check("侧滑场景已成立：速度方向与舰首不同",
                before.Speed > 0.5f && Math.Abs(velYaw - before.Yaw) > 5f,
                "speed=" + before.Speed.ToString("0.00") + " 速度向=" + velYaw.ToString("0.0") +
                "° 舰首=" + before.Yaw.ToString("0.0") + "°");
            Check("残余角速度已收干净",
                Math.Abs(before.YawRate) < 0.06f && Math.Abs(before.PitchRate) < 0.06f,
                "yawRate=" + before.YawRate.ToString("0.000"));

            // 辅助**从不直接改速度**：三种模式都成立。
            // 姿态则分两种情况：还没接算法的模式（Brake / Off）不动姿态；
            // AlignVelocity 已经接上实际算法（第三小节），切过去它会真的转船——这是设计如此。
            foreach (var mode in new[] { AssistMode.AlignVelocity, AssistMode.Brake, AssistMode.Off })
            {
                rt.Submit(new AssistCommand { ShipId = ally, Mode = mode });
                rt.Step();
                var after = rt.ReadSnapshot().Ships[0];
                Check("辅助模式切换不改变速度（" + mode + "）",
                    Math.Abs(after.Vx - before.Vx) < 1e-4f &&
                    Math.Abs(after.Vy - before.Vy) < 1e-4f &&
                    Math.Abs(after.Vz - before.Vz) < 1e-4f,
                    "Δv=(" + (after.Vx - before.Vx).ToString("0.0000") + ", " +
                            (after.Vy - before.Vy).ToString("0.0000") + ", " +
                            (after.Vz - before.Vz).ToString("0.0000") + ")");
            }

            // 尚未接算法的模式：既不改姿态也不产生自动转向。
            // 基线要重新取：上面那次 AlignVelocity 已经真的把舰首转了一点。
            // （Brake 已接上第四小节的算法，单独断言，见下。）
            // 先让飞控把上面几次切换留下的残余角速度收干净，
            // 否则测到的是上一步的惯性，不是「Off 有没有在驱动姿态」。
            for (int i = 0; i < 60; i++)
            {
                rt.Submit(new HelmCommand { ShipId = ally, Thrust = 0f });
                rt.Step();
            }
            var baseline = rt.ReadSnapshot().Ships[0];
            Check("收干净后侧滑仍在、角速度已归零",
                baseline.Speed > 0.5f && Math.Abs(baseline.YawRate) < 0.06f,
                "speed=" + baseline.Speed.ToString("0.00") + " ωy=" + baseline.YawRate.ToString("0.000"));

            rt.Submit(new AssistCommand { ShipId = ally, Mode = AssistMode.Off });
            rt.Step();
            var offSnap = rt.ReadSnapshot().Ships[0];
            Check("Off 不改变姿态",
                Math.Abs(offSnap.Yaw - baseline.Yaw) < 1e-3f &&
                Math.Abs(offSnap.Pitch - baseline.Pitch) < 1e-3f &&
                Math.Abs(offSnap.Roll - baseline.Roll) < 1e-3f,
                "Δyaw=" + (offSnap.Yaw - baseline.Yaw).ToString("0.0000"));
            Check("Off 不产生自动转向",
                Math.Abs(offSnap.YawRate) < 0.06f && Math.Abs(offSnap.PitchRate) < 0.06f,
                "yawRate=" + offSnap.YawRate.ToString("0.000"));

            // Brake 已经从「未接算法」变成「有算法」：它会真的转向速度反方向，
            // 但**转向阶段推力必须为零**——还没摆正就推，只会把速度推向别的方向。
            var velBefore = VelocityOf(offSnap);
            rt.Submit(new AssistCommand { ShipId = ally, Mode = AssistMode.Brake });
            rt.Step();
            var brakeStart = rt.ReadSnapshot().Ships[0];
            Check("制动起步在转向阶段",
                brakeStart.AssistMode == AssistMode.Brake && brakeStart.AssistStage == AssistStage.BrakeTurning,
                brakeStart.AssistMode + "/" + brakeStart.AssistStage);
            Check("制动转向阶段推力为零", brakeStart.ThrustSetpoint == 0f,
                brakeStart.ThrustSetpoint.ToString("0.000"));
            Check("制动转向阶段不改变速度",
                (VelocityOf(brakeStart) - velBefore).Length < 1e-4f,
                "Δv=" + (VelocityOf(brakeStart) - velBefore).Length.ToString("0.00000"));
        }

        // 38. 舰船被击沉：活动中的辅助随之结束；已阵亡的舰不再接受辅助命令
        {
            var fragile = new EntityId("ally.fragile");
            var healthy = new EntityId("ally.healthy");
            var enemy = new EntityId("enemy.close");
            var spec = new BattleStartSpec
            {
                BattleId = new EntityId("battle.assist.death"),
                MissionId = "mission.smoke",
                OriginSystemId = new EntityId("sys.kaila"),
                TargetSystemId = new EntityId("sys.kaila"),
                Allies = new[]
                {
                    // 血量 0.6：一发就沉。继承战损在 (0,1] 里都合法。
                    new FleetEntry
                    {
                        ShipId = fragile, DefinitionId = new ContentId("ship.test"),
                        Role = StarPawn.Combat.Contracts.SquadRole.Flagship, SquadIndex = 0,
                        Spawn = new SpawnPoint(0f, 0f, 0f, 0f, 0f, 0f),
                        Stats = new ResolvedShipStats(120f, 200f, 30f, 10f, 180f, 220f, 3f, 50f, 2f, 0.9f,
                            0.20f, new ManeuverProfile(2.5f, 20f, 12f, 36f, 80f, 48f, 144f), 1f),
                        InheritedHull01 = 0.005f
                    },
                    // 第二艘友舰：让战斗在脆弱舰沉掉之后还能继续，
                    // 否则 Submit 只会回 BATTLE_FINISHED，测不到 SHIP_DEAD 这一支。
                    new FleetEntry
                    {
                        ShipId = healthy, DefinitionId = new ContentId("ship.test"),
                        Role = StarPawn.Combat.Contracts.SquadRole.Escort, SquadIndex = 1,
                        Spawn = new SpawnPoint(0f, 0f, -200f, 0f, 0f, 0f),
                        Stats = new ResolvedShipStats(800f, 200f, 30f, 10f, 180f, 220f, 3f, 50f, 2f, 0.9f,
                            0.37f, new ManeuverProfile(2.5f, 20f, 12f, 36f, 80f, 48f, 144f), 1f),
                        InheritedHull01 = 1f
                    }
                },
                Enemies = new[]
                {
                    // 精度 1 = 零散布：这一发必中，测试不靠概率。
                    // 装填 0.01 s：几乎每 tick 一发。
                    new FleetEntry
                    {
                        ShipId = enemy, DefinitionId = new ContentId("ship.test"),
                        Role = StarPawn.Combat.Contracts.SquadRole.Escort, SquadIndex = 2,
                        Spawn = new SpawnPoint(0f, 0f, 60f, 180f, 0f, 0f),
                        // 精度 1 = 零散布：这一发必中，测试不靠概率。
                        // 装填 0.01 s：几乎每 tick 一发。弹速 100：飞行 0.6 s（18 tick），
                        // 给「造场景 → 开辅助 → 被击沉」留出时间窗。
                        Stats = new ResolvedShipStats(120f, 20f, 30f, 100f, 180f, 100f, 0.01f, 50f, 2f, 1f,
                            0.20f, new ManeuverProfile(2.5f, 20f, 12f, 36f, 80f, 48f, 144f), 1f),
                        InheritedHull01 = 1f
                    }
                },
                BattlefieldLayout = "open_space",
                Objective = new BattleObjective { Kind = "DestroyAll", TimeLimitSeconds = 600f },
                RandomSeed = 43,
                FixedStep = 1f / 30f
            };

            var rt = new CombatRuntime();
            rt.Initialize(spec);

            // 先推几帧造出速度：AlignVelocity 有实际算法了，速度过低会立刻结束辅助。
            // 5 帧 ≈ 0.42 km/s，远高于 0.02 km/s 的低速阈值。
            for (int i = 0; i < 5; i++)
            {
                rt.Submit(new HelmCommand { ShipId = fragile, Thrust = 1f });
                rt.Step();
            }
            // 再给几帧偏航输入，攒出一个残余角速度：
            // 否则「方向已对齐、角速度为零」会在开辅助的第一帧就判定完成，辅助根本活不到被击沉。
            for (int i = 0; i < 3; i++)
            {
                rt.Submit(new HelmCommand { ShipId = fragile, Thrust = 0f, Yaw = 1f });
                rt.Step();
            }

            rt.Submit(new AssistCommand { ShipId = fragile, Mode = AssistMode.AlignVelocity });
            rt.Step();
            Check("脆弱舰已开启对齐辅助", rt.ReadSnapshot().Ships[0].AssistMode == AssistMode.AlignVelocity);

            // 持续给一个偏航指令：命令输入优先于自动朝向，辅助因此无法收敛、一直开着，
            // 直到这艘舰被击沉——这样才测得到「辅助随舰阵亡」这条清理路径。
            bool fragileDead = false;
            for (int i = 0; i < 600 && !fragileDead; i++)
            {
                rt.Submit(new HelmCommand { ShipId = fragile, Thrust = 0f, Yaw = 0.5f });
                rt.Step();
                foreach (var sh in rt.ReadSnapshot().Ships)
                    if (sh.ShipId == fragile && !sh.IsAlive) fragileDead = true;
            }
            Check("脆弱舰被击沉", fragileDead);

            var dead = rt.ReadSnapshot().Ships[0];
            Check("阵亡后活动辅助被清理",
                dead.AssistMode == AssistMode.Off && dead.AssistStage == AssistStage.Idle,
                dead.AssistMode + "/" + dead.AssistStage);
            Check("阵亡结束原因与战斗结束区分开",
                dead.AssistEndReason == AssistEndReason.ShipLost, dead.AssistEndReason.ToString());

            var toDead = rt.Submit(new AssistCommand { ShipId = fragile, Mode = AssistMode.Brake });
            Check("已阵亡的舰不再接受辅助命令",
                !toDead.Success && toDead.Error.Code == "SHIP_DEAD", toDead.Error.Code);
        }

        // 39. 战斗结束：活动中的辅助随战斗结束，结束原因与阵亡区分开
        {
            var ally = new EntityId("ally.assist");
            var enemy = new EntityId("enemy.far");
            var rt = new CombatRuntime();
            rt.Initialize(AssistSpec("battle.assist.end", ally, enemy, timeLimit: 1f));
            // 先推几帧造出速度：Brake 有实际算法了，静止的船会立刻完成、测不到「战斗结束清理」。
            // 舰首仍沿速度方向，所以接下来是 180° 掉头——1 秒的限时内转不完，辅助一直开着。
            for (int i = 0; i < 8; i++)
            {
                rt.Submit(new HelmCommand { ShipId = ally, Thrust = 1f });
                rt.Step();
            }
            rt.Submit(new AssistCommand { ShipId = ally, Mode = AssistMode.Brake });
            rt.Step();
            Check("战斗结束前辅助在运行", rt.ReadSnapshot().Ships[0].AssistMode == AssistMode.Brake);

            for (int i = 0; i < 120; i++) rt.Step();
            var s = rt.ReadSnapshot().Ships[0];
            Check("战斗确实结束", rt.ReadSnapshot().Phase != BattlePhase.Running, rt.ReadSnapshot().Phase.ToString());
            Check("战斗结束后活动辅助被清理",
                s.AssistMode == AssistMode.Off && s.AssistStage == AssistStage.Idle,
                s.AssistMode + "/" + s.AssistStage);
            Check("战斗结束原因与阵亡区分开",
                s.AssistEndReason == AssistEndReason.BattleEnded, s.AssistEndReason.ToString());
        }

        // 40. 重新初始化战斗：上一局的辅助状态不许带进新一局
        {
            var ally = new EntityId("ally.assist");
            var enemy = new EntityId("enemy.far");
            var spec = AssistSpec("battle.assist.reinit", ally, enemy);
            var rt = new CombatRuntime();
            rt.Initialize(spec);
            // 同样先造速度：静止的船开 Brake 会当场完成，模式留不到下一帧。
            for (int i = 0; i < 8; i++)
            {
                rt.Submit(new HelmCommand { ShipId = ally, Thrust = 1f });
                rt.Step();
            }
            rt.Submit(new AssistCommand { ShipId = ally, Mode = AssistMode.Brake });
            rt.Step();
            Check("重新初始化前辅助在运行", rt.ReadSnapshot().Ships[0].AssistMode == AssistMode.Brake);

            rt.Initialize(spec);
            var s = rt.ReadSnapshot().Ships[0];
            Check("重新初始化后没有上一局残留",
                s.AssistMode == AssistMode.Off && s.AssistStage == AssistStage.Idle &&
                s.AssistEndReason == AssistEndReason.None,
                s.AssistMode + "/" + s.AssistStage + "/" + s.AssistEndReason);
        }

        // 41. 旧调用点继续可用：假实现与手工构造的快照靠枚举零值拿到安全默认状态
        {
            var fake = new FakeCombatRuntime();
            fake.Initialize(AssistSpec("battle.assist.fake", new EntityId("ally.a"), new EntityId("enemy.b")));
            var fs = fake.ReadSnapshot().Ships[0];
            Check("假实现的辅助字段落在安全默认值",
                fs.AssistMode == AssistMode.Off && fs.AssistStage == AssistStage.Idle &&
                fs.AssistEndReason == AssistEndReason.None,
                fs.AssistMode + "/" + fs.AssistStage + "/" + fs.AssistEndReason);

            // 手工构造的快照：不填辅助字段也必须是「无辅助」的默认状态
            var handmade = new ShipSnapshot { ShipId = new EntityId("ally.x") };
            Check("手工构造的快照默认没有辅助",
                handmade.AssistMode == AssistMode.Off && handmade.AssistStage == AssistStage.Idle &&
                handmade.AssistEndReason == AssistEndReason.None);
        }

        // 42. 自动朝向的退化情况与输入合法性
        {
            ShipCatalog.Builtin.TryGet("ship.a_patrol", out var patrol);
            var ship = HeadingShip(patrol, Quat.Identity);

            // 无效方向：方向都没有，转什么都是瞎转——必须给零而不是 NaN 或随机转向。
            var zeroRates = AssistSystem.HeadingRates(ship, Vec3.Zero);
            Check("零长度目标方向不产生转向",
                zeroRates.X == 0f && zeroRates.Y == 0f && zeroRates.Z == 0f, zeroRates.ToString());
            var tinyRates = AssistSystem.HeadingRates(ship, new Vec3(1e-9f, 0f, 0f));
            Check("极短目标方向不产生转向",
                tinyRates.X == 0f && tinyRates.Y == 0f && tinyRates.Z == 0f, tinyRates.ToString());

            // 已经对准
            var aligned = AssistSystem.HeadingRates(ship, new Vec3(0f, 0f, 1f));
            Check("已对准时目标角速度为零",
                aligned.X == 0f && aligned.Y == 0f && aligned.Z == 0f, aligned.ToString());

            // 正后方：最小旋转轴不唯一，必须定死一条规则，且不能逐帧翻转
            var behind = AssistSystem.HeadingRates(ship, new Vec3(0f, 0f, -1f));
            var behindAgain = AssistSystem.HeadingRates(ship, new Vec3(0f, 0f, -1f));
            Check("正后方时朝固定方向掉头（不靠噪声翻转）",
                behind.Y > 0f && behind.X == 0f && behind.Y == behindAgain.Y && behind.X == behindAgain.X,
                behind.ToString());

            // 正上方 / 正下方：不能出现万向锁式的角度跳变
            var up = AssistSystem.HeadingRates(ship, new Vec3(0f, 1f, 0f));
            var down = AssistSystem.HeadingRates(ship, new Vec3(0f, -1f, 0f));
            Check("正上方走俯仰轴", up.X < 0f && Math.Abs(up.Y) < 1e-3f, up.ToString());
            Check("正下方走俯仰轴", down.X > 0f && Math.Abs(down.Y) < 1e-3f, down.ToString());

            // 输入必须落在合法范围且无 NaN
            var input = AssistSystem.AimAt(ship, new Vec3(1f, 0f, 0f), 1f / 30f);
            Check("自动朝向输入在 [-1,1]",
                input.X >= -1f && input.X <= 1f && input.Y >= -1f && input.Y <= 1f &&
                input.Z >= -1f && input.Z <= 1f, input.ToString());
            Check("自动朝向输入无 NaN",
                !float.IsNaN(input.X) && !float.IsNaN(input.Y) && !float.IsNaN(input.Z));
        }

        // 43. 自动朝向收敛：多个初始姿态 × 多个目标方向（真实固定步长的能源与运动流程）
        {
            ShipCatalog.Builtin.TryGet("ship.a_patrol", out var patrol);    // 偏航 4.5°/s，角加速度 18
            ShipCatalog.Builtin.TryGet("ship.g_cruiser", out var cruiser);  // 偏航 2°/s，角加速度 8

            // tick 预算按真实转速给：巡洋舰偏航 2 °/s，转 90° 就要 45 s，
            // 转 180° 要 90 s，再加制动段——慢舰必须给够时间。
            var cases = new (string name, ResolvedShipStats stats, Quat attitude, Vec3 target, int ticks)[]
            {
                ("巡逻艇 右转 90°", patrol, Quat.Identity, new Vec3(1f, 0f, 0f), 4000),
                ("巡逻艇 初始偏航 30° 转向斜前方", patrol, Quat.FromEulerDeg(30f, 0f, 0f),
                    new Vec3(0.6f, 0.2f, 0.77f), 4000),
                ("巡逻艇 已滚转 60° 右转 90°", patrol, Quat.FromEulerDeg(0f, 0f, 60f),
                    new Vec3(1f, 0f, 0f), 4000),
                ("巡洋舰 右转 90°", cruiser, Quat.Identity, new Vec3(1f, 0f, 0f), 20000),
                ("巡洋舰 目标正后方", cruiser, Quat.Identity, new Vec3(0f, 0f, -1f), 30000),
                ("巡洋舰 目标正上方", cruiser, Quat.Identity, new Vec3(0f, 1f, 0f), 30000),
                ("巡洋舰 目标正下方", cruiser, Quat.Identity, new Vec3(0f, -1f, 0f), 30000),
            };

            foreach (var c in cases)
            {
                var ship = HeadingShip(c.stats, c.attitude);
                float err = RunHeading(ship, c.target, c.ticks, out var omega, out var maxInput, out bool finite);
                Check("自动朝向收敛（" + c.name + "）", err <= 1f, "误差=" + err.ToString("0.000") + "°");
                Check("残余角速度收敛（" + c.name + "）",
                    Math.Abs(omega.X) <= 0.1f && Math.Abs(omega.Y) <= 0.1f && Math.Abs(omega.Z) <= 0.1f,
                    "ω=(" + omega.X.ToString("0.0000") + "," + omega.Y.ToString("0.0000") + "," +
                    omega.Z.ToString("0.0000") + ")");
                Check("操舵输入不越界（" + c.name + "）", maxInput <= 1f + 1e-6f, "max=" + maxInput.ToString("0.000"));
                Check("无 NaN（" + c.name + "）", finite);
            }
        }

        // 44. 初始角速度：朝向目标、远离目标、带残余滚转
        {
            ShipCatalog.Builtin.TryGet("ship.a_patrol", out var patrol);

            // 初始角速度与目标同向：照样要收敛
            var withRate = HeadingShip(patrol, Quat.Identity, yawRate: 3f);
            float err1 = RunHeading(withRate, new Vec3(1f, 0f, 0f), 4000, out var om1, out _, out _);
            Check("带同向初始角速度仍能收敛",
                err1 <= 1f && Math.Abs(om1.Y) <= 0.1f, "误差=" + err1.ToString("0.000") + "°");

            // 初始角速度背离目标：必须先把它刹住再掉头，不能一直转下去
            var against = HeadingShip(patrol, Quat.Identity, yawRate: -4f);
            float err2 = RunHeading(against, new Vec3(1f, 0f, 0f), 12000, out var om2, out _, out _);
            Check("背离目标的初始角速度被刹住并收敛",
                err2 <= 1f && Math.Abs(om2.Y) <= 0.1f,
                "误差=" + err2.ToString("0.000") + "° ωy=" + om2.Y.ToString("0.0000"));

            // 带残余滚转：滚转残速必须被压掉
            var rolled = HeadingShip(patrol, Quat.Identity, rollRate: 5f);
            float err3 = RunHeading(rolled, new Vec3(0f, 0f, 1f), 2000, out var om3, out _, out _);
            Check("残余滚转被压制", Math.Abs(om3.Z) <= 0.1f, "ωz=" + om3.Z.ToString("0.0000"));
            Check("压制滚转不影响舰首指向", err3 <= 1f, "误差=" + err3.ToString("0.000") + "°");
        }

        // 45. 滚转姿态保留：辅助不朝世界上方回平
        {
            ShipCatalog.Builtin.TryGet("ship.a_patrol", out var patrol);
            var ship = HeadingShip(patrol, Quat.FromEulerDeg(0f, 0f, 60f));
            float rollBefore = GeometricRoll(ship);
            float err = RunHeading(ship, new Vec3(1f, 0f, 0f), 4000, out var omega, out _, out _);
            float rollAfter = GeometricRoll(ship);
            Check("已滚转舰体不被强行回平",
                Math.Abs(rollAfter - rollBefore) <= 2f,
                "滚转量 " + rollBefore.ToString("0.0") + "° → " + rollAfter.ToString("0.0") + "°");
            Check("滚转残速被压掉", Math.Abs(omega.Z) <= 0.1f, "ωz=" + omega.Z.ToString("0.0000"));
            Check("滚转舰体也能对准目标", err <= 1f, "误差=" + err.ToString("0.000") + "°");
        }

        // 46. 能源记账：飞控回正与自动朝向都必须计费
        {
            ShipCatalog.Builtin.TryGet("ship.a_patrol", out var patrol);
            float dt = 1f / 30f;

            // 两艘一样的舰：一艘有残余角速度（回正真的在转），一艘没有。
            // 同跑 60 tick，两者只差「回正这一段电费」——
            // 改这一层之前这个差是 0，因为能源系统只看得到零输入。
            var spinning = HeadingShip(patrol, Quat.Identity, yawRate: 2f);
            var idle = HeadingShip(patrol, Quat.Identity);
            var wSpin = HeadingWorld(spinning);
            var wIdle = HeadingWorld(idle);

            float eff = PowerSystem.PropulsionEfficiency(spinning.Power.Propulsion);
            float expected = 0f;
            for (int i = 0; i < 60; i++)
            {
                HeadingTick(wSpin);
                HeadingTick(wIdle);
                expected += patrol.Power.TurnDrainPerSec * TurnUse(spinning) / eff * dt;
            }

            float spinDrop = idle.Energy - spinning.Energy;
            Check("飞控回正现在计电（改之前这一段白用）", spinDrop > 0f, "多耗=" + spinDrop.ToString("0.000"));
            Check("回正计费与实际执行的操舵意图一致",
                Math.Abs(spinDrop - expected) < 1e-3f,
                "实际=" + spinDrop.ToString("0.0000") + " 期望=" + expected.ToString("0.0000"));

            // 自动朝向：辅助真的在转，也必须计电
            var assistShip = HeadingShip(patrol, Quat.Identity);
            var idleShip = HeadingShip(patrol, Quat.Identity);
            var wAssist = HeadingWorld(assistShip);
            var wIdle2 = HeadingWorld(idleShip);
            for (int i = 0; i < 60; i++)
            {
                AssistSystem.AimHeading(assistShip, new Vec3(1f, 0f, 0f));
                HeadingTick(wAssist);
                HeadingTick(wIdle2);
            }
            Check("自动朝向的转向要计电",
                idleShip.Energy - assistShip.Energy > 0f,
                "多耗=" + (idleShip.Energy - assistShip.Energy).ToString("0.000"));

            // 关掉飞控 = 纯牛顿：角速度保持，回正不计电
            var noAssist = HeadingShip(patrol, Quat.Identity, yawRate: 2f);
            noAssist.FlightAssist = false;
            var idleShip2 = HeadingShip(patrol, Quat.Identity);
            var wNo = HeadingWorld(noAssist);
            var wIdle3 = HeadingWorld(idleShip2);
            for (int i = 0; i < 60; i++)
            {
                HeadingTick(wNo);
                HeadingTick(wIdle3);
            }
            Check("关掉飞控后角速度保持（纯牛顿）",
                Math.Abs(noAssist.AngularVelocity.Y - 2f) < 1e-3f, "ωy=" + noAssist.AngularVelocity.Y.ToString("0.000"));
            Check("关掉飞控后回正不计电",
                Math.Abs(idleShip2.Energy - noAssist.Energy) < 1e-3f,
                "差=" + (idleShip2.Energy - noAssist.Energy).ToString("0.0000"));
        }

        // 47. 操舵优先级与手动控制：命令输入 > 自动朝向 > 飞控回正（逐轴）
        {
            ShipCatalog.Builtin.TryGet("ship.a_patrol", out var patrol);

            // 手动操舵原样成为最终意图，并按最大角加速度生效
            var manual = HeadingShip(patrol, Quat.Identity);
            manual.AngularInput = new Vec3(1f, 0f, 0f);
            HeadingTick(HeadingWorld(manual));
            Check("手动输入原样成为最终意图",
                Math.Abs(manual.AppliedAngularInput.X - 1f) < 1e-6f,
                manual.AppliedAngularInput.ToString());
            Check("手动输入按最大角加速度生效",
                Math.Abs(manual.AngularVelocity.X - patrol.Maneuver.PitchAccelDps2 / 30f) < 1e-3f,
                "ωx=" + manual.AngularVelocity.X.ToString("0.000"));

            // 命令输入优先于自动朝向（同一轴上玩家在打，辅助不抢）
            var prio = HeadingShip(patrol, Quat.Identity, yawRate: 2f);
            prio.AssistHeadingActive = true;
            prio.AssistTargetRate = new Vec3(0f, 5f, 0f);
            prio.AngularInput = new Vec3(0f, 0.5f, 0f);
            HeadingTick(HeadingWorld(prio));
            Check("命令输入优先于自动朝向",
                Math.Abs(prio.AppliedAngularInput.Y - 0.5f) < 1e-6f,
                prio.AppliedAngularInput.ToString());

            // 自动朝向接管时，回正分量不得参与：只按目标角速度折算。
            // 两处各自生成反向操舵的话，转向中途速率会被抹平——
            // 这里 ω=+2、目标角速度 +5：接管应给正输入，回正会给负输入。
            float owns = MovementSystem.ResolveAxis(2f, 0f, 5f, true, 18f, true, 1f / 30f);
            float damp = MovementSystem.ResolveAxis(2f, 0f, 0f, false, 18f, true, 1f / 30f);
            Check("自动朝向接管时不叠回正分量（两处不重复对冲）",
                owns > 0f && damp < 0f,
                "接管=" + owns.ToString("0.000") + " 回正=" + damp.ToString("0.000"));

            // 运行时复核：自动朝向接管这一轴，操舵意图走辅助而不是回正。
            // 舰首朝 +X、当前正以 +2°/s 右转：接管应给正输入（回正会给负输入）。
            var own = HeadingShip(patrol, Quat.Identity, yawRate: 2f);
            AssistSystem.AimHeading(own, new Vec3(1f, 0f, 0f));
            HeadingTick(HeadingWorld(own));
            Check("自动朝向接管后按目标角速度折算（不是回正）",
                own.AppliedAngularInput.Y > 0f, own.AppliedAngularInput.ToString());
        }

        // 48. 确定性：相同初始条件与输入必须给出相同结果
        {
            ShipCatalog.Builtin.TryGet("ship.a_patrol", out var patrol);
            var target = new Vec3(0.6f, 0.2f, 0.77f);

            var a1 = HeadingShip(patrol, Quat.FromEulerDeg(25f, 10f, 40f), yawRate: 1.5f, rollRate: 0.8f);
            var a2 = HeadingShip(patrol, Quat.FromEulerDeg(25f, 10f, 40f), yawRate: 1.5f, rollRate: 0.8f);
            float e1 = RunHeading(a1, target, 2000, out var o1, out _, out _);
            float e2 = RunHeading(a2, target, 2000, out var o2, out _, out _);

            Check("相同初始条件与输入结果一致",
                e1 == e2 && o1.X == o2.X && o1.Y == o2.Y && o1.Z == o2.Z &&
                a1.Attitude.Forward.X == a2.Attitude.Forward.X &&
                a1.Attitude.Forward.Y == a2.Attitude.Forward.Y &&
                a1.Attitude.Forward.Z == a2.Attitude.Forward.Z,
                "误差 " + e1.ToString("0.0000") + " vs " + e2.ToString("0.0000"));
        }

        // 49. AlignVelocity 端到端：侧滑对齐（真实 CombatRuntime：Submit → Step → ReadSnapshot）
        {
            ShipCatalog.Builtin.TryGet("ship.a_patrol", out var patrol);
            var ally = new EntityId("ally.align");
            var enemy = new EntityId("enemy.far");
            var rt = new CombatRuntime();
            rt.Initialize(AlignSpec("battle.align.slip", ally, enemy, patrol));

            // 造侧滑：沿舰首加速 2 s（0.8 km/s），再停推左转 4 s（舰首偏开十几度）
            BuildSideSlip(rt, ally, 60, 120, -1f);
            var before = rt.ReadSnapshot().Ships[0];
            float slip = AngleDeg(VelocityOf(before), ForwardOf(before));
            Check("侧滑场景成立", slip > 5f, "侧滑=" + slip.ToString("0.0") + "°");

            var run = RunAlign(rt, ally, 600);
            Check("AlignVelocity 命令提交成功", run.SubmitOk, run.SubmitError);
            Check("AlignVelocity 跑完并以「已对齐」结束",
                run.Ended && run.EndEvent == "AssistAligned", "ended=" + run.Ended + " event=" + run.EndEvent);
            Check("对齐完成后模式为 Off", run.Snap.AssistMode == AssistMode.Off, run.Snap.AssistMode.ToString());
            Check("对齐完成后阶段为 Idle", run.Snap.AssistStage == AssistStage.Idle, run.Snap.AssistStage.ToString());
            Check("对齐完成原因是 Completed", run.Snap.AssistEndReason == AssistEndReason.Completed,
                run.Snap.AssistEndReason.ToString());

            float err = AngleDeg(VelocityOf(run.Snap), ForwardOf(run.Snap));
            float omega = (float)Math.Sqrt(run.Snap.PitchRate * run.Snap.PitchRate +
                                           run.Snap.YawRate * run.Snap.YawRate +
                                           run.Snap.RollRate * run.Snap.RollRate);
            Check("对齐结束时方向误差达标", err <= AssistSystem.AlignAngleToleranceDeg, "误差=" + err.ToString("0.000") + "°");
            Check("对齐结束时残余角速度达标", omega <= AssistSystem.AlignSpinToleranceDps, "ω=" + omega.ToString("0.0000"));
            Check("对齐期间速度保持不变（推力被压住）", run.MaxSpeedDrift < 1e-4f,
                "漂移=" + run.MaxSpeedDrift.ToString("0.00000"));

            // 位置仍按速度正常积分：走过的距离 = 速度 × 时间
            float elapsed = run.Ticks * (1f / 30f);
            float moved = run.Snap.Z - before.Z;
            Check("对齐期间位置按速度正常积分",
                Math.Abs(moved - before.Speed * elapsed) < 0.02f,
                "实走=" + moved.ToString("0.000") + " km 期望=" + (before.Speed * elapsed).ToString("0.000") + " km");
        }

        // 50. AlignVelocity：速度方向在舰首正后方（掉头对齐）
        {
            ShipCatalog.Builtin.TryGet("ship.a_patrol", out var patrol);
            var ally = new EntityId("ally.align");
            var enemy = new EntityId("enemy.far");
            var rt = new CombatRuntime();
            rt.Initialize(AlignSpec("battle.align.behind", ally, enemy, patrol));

            // 加速 2 s 后把舰首转开约 180°：速度留在原处，于是落到了舰首后方
            BuildSideSlip(rt, ally, 60, 1200, -1f);
            var before = rt.ReadSnapshot().Ships[0];
            float behind = AngleDeg(VelocityOf(before), ForwardOf(before));
            Check("速度方向落在舰首后方", behind > 150f, "夹角=" + behind.ToString("0.0") + "°");

            var run = RunAlign(rt, ally, 2500);
            Check("正后方场景也能对齐完成",
                run.Ended && run.EndEvent == "AssistAligned",
                "ended=" + run.Ended + " event=" + run.EndEvent + " ticks=" + run.Ticks);
            float err = AngleDeg(VelocityOf(run.Snap), ForwardOf(run.Snap));
            Check("正后方对齐后方向误差达标", err <= AssistSystem.AlignAngleToleranceDeg, "误差=" + err.ToString("0.000") + "°");
        }

        // 51. AlignVelocity：已滚转姿态
        {
            ShipCatalog.Builtin.TryGet("ship.a_patrol", out var patrol);
            var ally = new EntityId("ally.align");
            var enemy = new EntityId("enemy.far");
            var rt = new CombatRuntime();
            rt.Initialize(AlignSpec("battle.align.roll", ally, enemy, patrol, roll: 60f));

            BuildSideSlip(rt, ally, 60, 120, -1f);
            float rollBefore = GeometricRollOf(rt.ReadSnapshot().Ships[0]);
            var run = RunAlign(rt, ally, 600);
            Check("已滚转舰体也能对齐完成",
                run.Ended && run.EndEvent == "AssistAligned",
                "ended=" + run.Ended + " event=" + run.EndEvent);
            float rollAfter = GeometricRollOf(run.Snap);
            Check("辅助不把已滚转的舰拉平（滚转姿态保留）",
                Math.Abs(rollAfter - rollBefore) <= 20f,
                "滚转量 " + rollBefore.ToString("0.0") + "° → " + rollAfter.ToString("0.0") + "°");
        }

        // 52. AlignVelocity：接近竖直的速度方向
        {
            ShipCatalog.Builtin.TryGet("ship.a_patrol", out var patrol);
            var ally = new EntityId("ally.align");
            var enemy = new EntityId("enemy.far");
            var rt = new CombatRuntime();
            rt.Initialize(AlignSpec("battle.align.up", ally, enemy, patrol, pitch: -90f));

            // 舰首朝天时加速 → 速度竖直向上；再把舰首压回水平，速度保持竖直
            BuildSideSlip(rt, ally, 60, 1000, 0f, pitch: 1f);
            var before = rt.ReadSnapshot().Ships[0];
            float upErr = AngleDeg(VelocityOf(before), ForwardOf(before));
            Check("竖直速度与水平舰首构成大夹角", upErr > 60f, "夹角=" + upErr.ToString("0.0") + "°");

            var run = RunAlign(rt, ally, 2500);
            Check("竖直速度方向也能对齐完成",
                run.Ended && run.EndEvent == "AssistAligned",
                "ended=" + run.Ended + " event=" + run.EndEvent + " ticks=" + run.Ticks);
            float err = AngleDeg(VelocityOf(run.Snap), ForwardOf(run.Snap));
            Check("竖直场景对齐后方向误差达标", err <= AssistSystem.AlignAngleToleranceDeg, "误差=" + err.ToString("0.000") + "°");
        }

        // 53. AlignVelocity：已对齐但仍有残余角速度 → 不能提前结束
        {
            ShipCatalog.Builtin.TryGet("ship.a_patrol", out var patrol);
            var ally = new EntityId("ally.align");
            var enemy = new EntityId("enemy.far");
            var rt = new CombatRuntime();
            rt.Initialize(AlignSpec("battle.align.spin", ally, enemy, patrol));

            // 沿舰首加速 → 速度与舰首同向（方向已经对上），再给一个滚转残速
            for (int i = 0; i < 60; i++)
            {
                rt.Submit(new HelmCommand { ShipId = ally, Thrust = 1f });
                rt.Step();
            }
            for (int i = 0; i < 3; i++)
            {
                rt.Submit(new HelmCommand { ShipId = ally, Thrust = 0f, Roll = 1f });
                rt.Step();
            }
            var spin = rt.ReadSnapshot().Ships[0];
            Check("构造出「方向已对齐但有残余角速度」",
                AngleDeg(VelocityOf(spin), ForwardOf(spin)) < 1f && Math.Abs(spin.RollRate) > 0.5f,
                "误差=" + AngleDeg(VelocityOf(spin), ForwardOf(spin)).ToString("0.00") +
                "° ωz=" + spin.RollRate.ToString("0.00"));

            rt.Submit(new AssistCommand { ShipId = ally, Mode = AssistMode.AlignVelocity });
            rt.Step();
            var afterFirst = rt.ReadSnapshot().Ships[0];
            Check("角速度未收敛时不提前结束",
                afterFirst.AssistMode == AssistMode.AlignVelocity, afterFirst.AssistMode.ToString());

            for (int i = 0; i < 60; i++) rt.Step();
            var after = rt.ReadSnapshot().Ships[0];
            Check("角速度收敛后辅助才结束",
                after.AssistMode == AssistMode.Off && after.AssistEndReason == AssistEndReason.Completed,
                after.AssistMode + "/" + after.AssistEndReason);
        }

        // 54. AlignVelocity：零速度与低于阈值 → 以「速度过低」结束
        {
            ShipCatalog.Builtin.TryGet("ship.a_patrol", out var patrol);
            var ally = new EntityId("ally.align");
            var enemy = new EntityId("enemy.far");

            var rt = new CombatRuntime();
            rt.Initialize(AlignSpec("battle.align.zero", ally, enemy, patrol));
            var zero = RunAlign(rt, ally, 10);
            Check("零速度时辅助立即以低速结束",
                zero.Ended && zero.EndEvent == "AssistTooSlow",
                "ended=" + zero.Ended + " event=" + zero.EndEvent);
            Check("低速结束后模式为 Off、阶段为 Idle",
                zero.Snap.AssistMode == AssistMode.Off && zero.Snap.AssistStage == AssistStage.Idle,
                zero.Snap.AssistMode + "/" + zero.Snap.AssistStage);
            Check("低速结束原因是 TooSlow（HUD 要据此说「速度太低」）",
                zero.Snap.AssistEndReason == AssistEndReason.TooSlow,
                zero.Snap.AssistEndReason.ToString());

            // 低于阈值：推一帧 ≈ 0.013 km/s < 0.02
            var rt2 = new CombatRuntime();
            rt2.Initialize(AlignSpec("battle.align.slow", ally, enemy, patrol));
            rt2.Submit(new HelmCommand { ShipId = ally, Thrust = 1f });
            rt2.Step();
            float slow = rt2.ReadSnapshot().Ships[0].Speed;
            Check("构造出低于阈值的速度", slow < AssistSystem.AlignMinSpeedKps && slow > 0f,
                slow.ToString("0.000") + " km/s");
            var low = RunAlign(rt2, ally, 10);
            Check("低于阈值的速度同样以低速结束",
                low.Ended && low.EndEvent == "AssistTooSlow",
                "ended=" + low.Ended + " event=" + low.EndEvent);
        }

        // 55. AlignVelocity：不同舰级的机动参数
        {
            ShipCatalog.Builtin.TryGet("ship.a_patrol", out var patrol);    // 偏航 4.5°/s，加速度 18
            ShipCatalog.Builtin.TryGet("ship.g_cruiser", out var cruiser);  // 偏航 2°/s，加速度 8

            // 巡洋舰转得慢，tick 预算按它的转速给
            var ally = new EntityId("ally.align");
            var enemy = new EntityId("enemy.far");
            var rt = new CombatRuntime();
            rt.Initialize(AlignSpec("battle.align.cruiser", ally, enemy, cruiser));
            BuildSideSlip(rt, ally, 60, 300, -1f);
            var run = RunAlign(rt, ally, 1500);
            Check("巡洋舰（慢转向）也能对齐完成",
                run.Ended && run.EndEvent == "AssistAligned",
                "ended=" + run.Ended + " event=" + run.EndEvent + " ticks=" + run.Ticks);
            float err = AngleDeg(VelocityOf(run.Snap), ForwardOf(run.Snap));
            Check("巡洋舰对齐后方向误差达标", err <= AssistSystem.AlignAngleToleranceDeg, "误差=" + err.ToString("0.000") + "°");
        }

        // 56. AlignVelocity：对齐过程中持续收到非零推力命令
        {
            ShipCatalog.Builtin.TryGet("ship.a_patrol", out var patrol);
            var ally = new EntityId("ally.align");
            var enemy = new EntityId("enemy.far");
            var rt = new CombatRuntime();
            rt.Initialize(AlignSpec("battle.align.thrust", ally, enemy, patrol));

            BuildSideSlip(rt, ally, 60, 120, -1f);
            // 全程持续提交满推力的 HelmCommand：辅助期间每一步的实际推进都必须是 0
            var run = RunAlign(rt, ally, 600, 0f, true);
            Check("持续推力命令下辅助仍能完成",
                run.Ended && run.EndEvent == "AssistAligned",
                "ended=" + run.Ended + " event=" + run.EndEvent);
            Check("持续推力命令被辅助压住：速度不因推进而变",
                run.MaxSpeedDrift < 1e-4f, "漂移=" + run.MaxSpeedDrift.ToString("0.00000"));
        }

        // 57. AlignVelocity：取消、切换模式、完成后继续运行
        {
            ShipCatalog.Builtin.TryGet("ship.a_patrol", out var patrol);
            var ally = new EntityId("ally.align");
            var enemy = new EntityId("enemy.far");
            var rt = new CombatRuntime();
            rt.Initialize(AlignSpec("battle.align.cancel", ally, enemy, patrol));

            BuildSideSlip(rt, ally, 60, 120, -1f);
            rt.Submit(new AssistCommand { ShipId = ally, Mode = AssistMode.AlignVelocity });
            rt.Step();
            Check("辅助已开启", rt.ReadSnapshot().Ships[0].AssistMode == AssistMode.AlignVelocity);

            // 显式取消
            rt.Submit(new AssistCommand { ShipId = ally, Mode = AssistMode.Off });
            rt.Step();
            var cancelled = rt.ReadSnapshot().Ships[0];
            Check("取消后模式为 Off、阶段为 Idle",
                cancelled.AssistMode == AssistMode.Off && cancelled.AssistStage == AssistStage.Idle,
                cancelled.AssistMode + "/" + cancelled.AssistStage);
            Check("取消原因是手动取消", cancelled.AssistEndReason == AssistEndReason.Cancelled,
                cancelled.AssistEndReason.ToString());

            // 取消之后不再有辅助转向输出：角速度交给飞控回正，逐渐收敛
            float yawBefore = cancelled.YawRate;
            for (int i = 0; i < 30; i++) rt.Step();
            var after = rt.ReadSnapshot().Ships[0];
            Check("取消后姿态不再被辅助驱动",
                Math.Abs(after.YawRate) < Math.Abs(yawBefore) + 1e-3f,
                "取消前 ωy=" + yawBefore.ToString("0.000") + " 之后 ωy=" + after.YawRate.ToString("0.000"));

            // 切换模式：AlignVelocity → Brake
            rt.Submit(new AssistCommand { ShipId = ally, Mode = AssistMode.AlignVelocity });
            rt.Step();
            rt.Submit(new AssistCommand { ShipId = ally, Mode = AssistMode.Brake });
            rt.Step();
            var switched = rt.ReadSnapshot().Ships[0];
            Check("切换到制动模式后阶段正确",
                switched.AssistMode == AssistMode.Brake && switched.AssistStage == AssistStage.BrakeTurning,
                switched.AssistMode + "/" + switched.AssistStage);
            Check("切换模式后没有残留结束原因", switched.AssistEndReason == AssistEndReason.None,
                switched.AssistEndReason.ToString());

            // 完成后继续运行：模式不重启、推力不恢复、姿态不漂移
            var ally2 = new EntityId("ally.align2");
            var enemy2 = new EntityId("enemy.far2");
            var rt2 = new CombatRuntime();
            rt2.Initialize(AlignSpec("battle.align.after", ally2, enemy2, patrol));
            BuildSideSlip(rt2, ally2, 60, 120, -1f);
            var run = RunAlign(rt2, ally2, 600);
            Check("对齐完成", run.Ended && run.EndEvent == "AssistAligned", run.EndEvent);
            float speedDone = run.Snap.Speed;
            float errDone = AngleDeg(VelocityOf(run.Snap), ForwardOf(run.Snap));

            for (int i = 0; i < 300; i++) rt2.Step();
            var after2 = rt2.ReadSnapshot().Ships[0];
            Check("完成后模式不重启",
                after2.AssistMode == AssistMode.Off && after2.AssistStage == AssistStage.Idle,
                after2.AssistMode + "/" + after2.AssistStage);
            Check("完成后结束原因仍是 Completed", after2.AssistEndReason == AssistEndReason.Completed,
                after2.AssistEndReason.ToString());
            Check("完成后推力不恢复（速度不再变化）", Math.Abs(after2.Speed - speedDone) < 1e-4f,
                "Δv=" + (after2.Speed - speedDone).ToString("0.00000"));
            float errLater = AngleDeg(VelocityOf(after2), ForwardOf(after2));
            Check("退出自动朝向后没有明显漂移", Math.Abs(errLater - errDone) <= 1.5f,
                "完成时 " + errDone.ToString("0.000") + "° → 10 s 后 " + errLater.ToString("0.000") + "°");
        }

        // 58. AlignVelocity：战斗结束时的清理
        {
            ShipCatalog.Builtin.TryGet("ship.a_patrol", out var patrol);
            var ally = new EntityId("ally.align");
            var enemy = new EntityId("enemy.far");
            var rt = new CombatRuntime();
            rt.Initialize(AlignSpec("battle.align.battleend", ally, enemy, patrol, timeLimit: 8f));

            BuildSideSlip(rt, ally, 60, 120, -1f);
            rt.Submit(new AssistCommand { ShipId = ally, Mode = AssistMode.AlignVelocity });
            // 持续给偏航指令，让辅助一直开着直到战斗结束
            for (int i = 0; i < 400; i++)
            {
                rt.Submit(new HelmCommand { ShipId = ally, Thrust = 0f, Yaw = 0.5f });
                rt.Step();
                if (rt.ReadSnapshot().Phase != BattlePhase.Running) break;
            }
            var s = rt.ReadSnapshot().Ships[0];
            Check("战斗结束时辅助被清理", s.AssistMode == AssistMode.Off && s.AssistStage == AssistStage.Idle,
                s.AssistMode + "/" + s.AssistStage);
            Check("战斗结束原因与低速退出区分开", s.AssistEndReason == AssistEndReason.BattleEnded,
                s.AssistEndReason.ToString());
        }

        // 59. AlignVelocity：相同条件下结果可复现
        {
            ShipCatalog.Builtin.TryGet("ship.a_patrol", out var patrol);
            var e1 = AlignOutcome("battle.align.det1", patrol);
            var e2 = AlignOutcome("battle.align.det2", patrol);
            Check("相同条件下结果可复现", e1 == e2, e1.ToString("0.0000") + " vs " + e2.ToString("0.0000"));
        }

        // 60. 世界级精确断言：推力归零、能源记账、退出后无残留、精确正后方
        {
            ShipCatalog.Builtin.TryGet("ship.a_patrol", out var patrol);

            // 精确正后方：速度正好与舰首相反（真实运行时造不出精确的 180°，这里直接给）
            var ship = HeadingShip(patrol, Quat.Identity);
            ship.Velocity = new Vec3(0f, 0f, 1f);
            ship.AssistMode = AssistMode.AlignVelocity;
            ship.AssistStage = AssistStage.Aligning;
            var w = HeadingWorld(ship);
            float maxOmega = 0f;
            for (int i = 0; i < 3000; i++)
            {
                HeadingTick(w);
                maxOmega = Math.Max(maxOmega, ship.AngularVelocity.Length);
            }
            Check("精确正后方场景也能对齐",
                AngleDeg(ship.Attitude.Forward, ship.Velocity) <= AssistSystem.AlignAngleToleranceDeg,
                "误差=" + AngleDeg(ship.Attitude.Forward, ship.Velocity).ToString("0.000") + "°");
            Check("对齐过程中角速度受舰船参数限制",
                maxOmega <= patrol.Maneuver.YawRateDps + 1e-3f, "峰值 ω=" + maxOmega.ToString("0.000"));
            Check("对齐完成后模式与阶段归位",
                ship.AssistMode == AssistMode.Off && ship.AssistStage == AssistStage.Idle,
                ship.AssistMode + "/" + ship.AssistStage);
            Check("对齐完成后自动朝向已交还",
                !ship.AssistHeadingActive &&
                ship.AssistTargetRate.X == 0f && ship.AssistTargetRate.Y == 0f && ship.AssistTargetRate.Z == 0f);
            Check("对齐完成后推力为零", ship.ThrustSetpoint == 0f, ship.ThrustSetpoint.ToString());

            // 推力归零 + 能源记账：玩家一直按着推力键，辅助期间实际推进仍是 0
            var ship2 = HeadingShip(patrol, Quat.Identity);
            ship2.Velocity = new Vec3(1f, 0f, 0f);        // 侧滑 90°，辅助会一直开着
            ship2.AssistMode = AssistMode.AlignVelocity;
            ship2.AssistStage = AssistStage.Aligning;
            var w2 = HeadingWorld(ship2);
            float energy0 = ship2.Energy;
            float thrustSeen = 0f;
            float maxTurnUse = 0f;
            for (int i = 0; i < 60; i++)
            {
                ship2.ThrustSetpoint = 1f;                 // 模拟玩家一直按着推力
                HeadingTick(w2);
                thrustSeen = Math.Max(thrustSeen, Math.Abs(ship2.ThrustSetpoint));
                maxTurnUse = Math.Max(maxTurnUse, TurnUse(ship2));
            }
            Check("辅助期间主推力被压成零", thrustSeen == 0f, "峰值=" + thrustSeen.ToString("0.000"));
            Check("辅助期间主推进不扣电（能源只被回充与转向消耗）",
                ship2.Energy - energy0 > patrol.Power.RegenPerSec * 60 * (1f / 30f) * 0.9f,
                "增长=" + (ship2.Energy - energy0).ToString("0.000"));
            Check("辅助期间姿态调整照常扣电（转向负载不为零）",
                maxTurnUse > 0f, "峰值 turnUse=" + maxTurnUse.ToString("0.000"));
            Check("辅助期间速度不被直接改写",
                Math.Abs(ship2.Velocity.Length - 1f) < 1e-6f,
                "速度=" + ship2.Velocity.Length.ToString("0.000000"));
        }

        // 61. Brake：静止与低于停止阈值 → 立即完成（不归一化零速度）
        {
            ShipCatalog.Builtin.TryGet("ship.a_patrol", out var patrol);
            var ally = new EntityId("ally.brake.rest");
            var enemy = new EntityId("enemy.far");

            var rt = new CombatRuntime();
            rt.Initialize(AlignSpec("battle.brake.rest", ally, enemy, patrol));
            rt.Submit(new AssistCommand { ShipId = ally, Mode = AssistMode.Brake });
            rt.Step();
            var s = rt.ReadSnapshot().Ships[0];
            Check("静止舰开制动当场完成",
                s.AssistMode == AssistMode.Off && s.AssistStage == AssistStage.Idle,
                s.AssistMode + "/" + s.AssistStage);
            Check("静止舰制动结束原因为完成", s.AssistEndReason == AssistEndReason.Completed,
                s.AssistEndReason.ToString());
            Check("静止舰制动后速度仍为零、推力为零",
                s.Speed == 0f && s.ThrustSetpoint == 0f,
                "speed=" + s.Speed.ToString("0.0000") + " thrust=" + s.ThrustSetpoint.ToString("0.000"));
            Check("静止舰制动不产生 NaN（零速度没有除零）",
                !float.IsNaN(s.Yaw) && !float.IsNaN(s.YawRate) && !float.IsNaN(s.Vx));

            // 低于停止阈值：推一帧只有 0.4/30 ≈ 0.013 km/s
            var rt2 = new CombatRuntime();
            rt2.Initialize(AlignSpec("battle.brake.slow", ally, enemy, patrol));
            rt2.Submit(new HelmCommand { ShipId = ally, Thrust = 1f });
            rt2.Step();
            float tiny = rt2.ReadSnapshot().Ships[0].Speed;
            Check("低速场景成立", tiny > 0f && tiny < AssistSystem.BrakeStopSpeedKps,
                "speed=" + tiny.ToString("0.0000"));

            var runSlow = RunBrake(rt2, ally, 60);
            Check("低于停止阈值的舰立即完成", runSlow.Ended && runSlow.Ticks == 1,
                "ticks=" + runSlow.Ticks);
            Check("低速完成时保留真实残余速度（不清零）",
                runSlow.Snap.Speed > 0f && runSlow.Snap.Speed <= AssistSystem.BrakeStopSpeedKps + 1e-5f,
                "末速度=" + runSlow.Snap.Speed.ToString("0.0000"));
        }

        // 62. Brake：舰首已经指向反速度方向 → 直接减速，速度单调收敛
        {
            ShipCatalog.Builtin.TryGet("ship.a_patrol", out var patrol);
            var ally = new EntityId("ally.brake.anti");
            var enemy = new EntityId("enemy.far");
            var rt = new CombatRuntime();
            // 舰首朝 -Z（yaw 180），用反推把速度建在 +Z：舰首正好指向速度反方向。
            rt.Initialize(AlignSpec("battle.brake.anti", ally, enemy, patrol, yaw: 180f));
            BuildReverseVelocity(rt, ally, 60);

            var pre = rt.ReadSnapshot().Ships[0];
            float err0 = AngleDeg(VelocityOf(pre), ForwardOf(pre));
            Check("反推场景成立：舰首与速度反向",
                pre.Speed > 0.3f && err0 > 175f,
                "speed=" + pre.Speed.ToString("0.00") + " 夹角=" + err0.ToString("0.0") + "°");

            var run = RunBrake(rt, ally, 900);
            Check("制动命令被接受", run.SubmitOk, run.SubmitError);
            Check("已对准反速度方向 → 首帧即进入减速", run.TurnTicks <= 1, "转向 tick=" + run.TurnTicks);
            Check("制动完成", run.Ended, "ticks=" + run.Ticks);
            Check("减速阶段推力恒为正（正档位才沿反速度方向减速）",
                run.MinThrustWhileBraking > 0f, "最小推力=" + run.MinThrustWhileBraking.ToString("0.000"));
            Check("减速阶段舰首始终朝着反速度方向（推力不带明显侧向分量）",
                run.MaxErrWhileBraking <= AssistSystem.BrakeTurnExitErrDeg + 1e-3f,
                "最大夹角=" + run.MaxErrWhileBraking.ToString("0.00") + "°");
            Check("减速阶段速度单调下降（无反向加速）", run.MaxSpeedRise <= 1e-5f,
                "最大回升=" + run.MaxSpeedRise.ToString("0.000000") + " km/s");
            Check("停止后速度方向没有翻过来（残余速度仍是原方向）",
                AngleDeg(VelocityOf(run.Snap), VelocityOf(pre)) < 5f,
                "末速度与原速度夹角=" + AngleDeg(VelocityOf(run.Snap), VelocityOf(pre)).ToString("0.0") + "°");
            Check("停止时速度不高于阈值",
                run.Snap.Speed <= AssistSystem.BrakeStopSpeedKps + 1e-4f,
                "末速度=" + run.Snap.Speed.ToString("0.0000"));
            Check("制动全程没有 NaN", !run.NonFinite);
            Check("模式与阶段始终合法（不会出现 Off 却停在减速中）", !run.StageIllegal);
            Check("结束后模式与阶段归位",
                run.Snap.AssistMode == AssistMode.Off && run.Snap.AssistStage == AssistStage.Idle,
                run.Snap.AssistMode + "/" + run.Snap.AssistStage);
            Check("结束原因是完成", run.Snap.AssistEndReason == AssistEndReason.Completed,
                run.Snap.AssistEndReason.ToString());
            Check("结束后推力归零", run.Snap.ThrustSetpoint == 0f, run.Snap.ThrustSetpoint.ToString("0.000"));
        }

        // 63. Brake：舰首沿速度方向 → 约 180° 掉头；转向阶段不许有主推进
        {
            ShipCatalog.Builtin.TryGet("ship.a_patrol", out var patrol);
            var ally = new EntityId("ally.brake.turn");
            var enemy = new EntityId("enemy.far");
            var rt = new CombatRuntime();
            rt.Initialize(AlignSpec("battle.brake.turn", ally, enemy, patrol));
            BuildSideSlip(rt, ally, 60, 0, 0f);      // 只推不转：舰首 = 速度方向

            var pre = rt.ReadSnapshot().Ships[0];
            Check("舰首沿速度方向",
                AngleDeg(VelocityOf(pre), ForwardOf(pre)) < 1f,
                "夹角=" + AngleDeg(VelocityOf(pre), ForwardOf(pre)).ToString("0.00") + "°");

            var run = RunBrake(rt, ally, 4000);
            Check("180° 掉头后制动完成", run.Ended, "ticks=" + run.Ticks);
            Check("掉头持续了足够长的时间（不是瞬间转头）", run.TurnTicks > 600,
                "转向 tick=" + run.TurnTicks + "（巡逻艇偏航 "
                + patrol.Maneuver.YawRateDps.ToString("0.0") + "°/s）");
            Check("转向阶段没有主推进", run.MaxThrustWhileTurning == 0f,
                "峰值推力=" + run.MaxThrustWhileTurning.ToString("0.000"));
            Check("转向阶段速度不变（没有推进，也没有别的力）",
                run.MaxSpeedWhileTurning - run.MinSpeedWhileTurning <= 1e-5f,
                "速度区间=[" + run.MinSpeedWhileTurning.ToString("0.0000") + ", " +
                run.MaxSpeedWhileTurning.ToString("0.0000") + "]");
            Check("掉头后确实进入过减速阶段", run.BrakeTicks > 0, "减速 tick=" + run.BrakeTicks);
            Check("停止时速度不高于阈值",
                run.Snap.Speed <= AssistSystem.BrakeStopSpeedKps + 1e-4f,
                "末速度=" + run.Snap.Speed.ToString("0.0000"));
            Check("全程没有 NaN", !run.NonFinite);
        }

        // 64. Brake：侧滑 → 先转正再减速
        {
            ShipCatalog.Builtin.TryGet("ship.a_patrol", out var patrol);
            var ally = new EntityId("ally.brake.slip");
            var enemy = new EntityId("enemy.far");
            var rt = new CombatRuntime();
            rt.Initialize(AlignSpec("battle.brake.slip", ally, enemy, patrol));
            BuildSideSlip(rt, ally, 60, 60, -1f);    // 推 60 帧后把舰首转开 → 真实侧滑

            var pre = rt.ReadSnapshot().Ships[0];
            float slip = AngleDeg(VelocityOf(pre), ForwardOf(pre));
            Check("侧滑场景成立", pre.Speed > 0.3f && slip > 5f,
                "speed=" + pre.Speed.ToString("0.00") + " 侧滑=" + slip.ToString("0.0") + "°");

            var run = RunBrake(rt, ally, 4000);
            Check("侧滑场景制动完成", run.Ended, "ticks=" + run.Ticks);
            Check("侧滑场景先转正再减速", run.TurnTicks > 0 && run.BrakeTicks > 0,
                "转向 tick=" + run.TurnTicks + " 减速 tick=" + run.BrakeTicks);
            Check("侧滑场景减速阶段无反向加速", run.MaxSpeedRise <= 1e-5f,
                "最大回升=" + run.MaxSpeedRise.ToString("0.000000"));
            Check("侧滑场景末速度达标",
                run.Snap.Speed <= AssistSystem.BrakeStopSpeedKps + 1e-4f,
                "末速度=" + run.Snap.Speed.ToString("0.0000"));
        }

        // 65. Brake：已滚转姿态 → 掉头不强行回平，滚转姿态保留
        {
            ShipCatalog.Builtin.TryGet("ship.a_patrol", out var patrol);
            var ally = new EntityId("ally.brake.roll");
            var enemy = new EntityId("enemy.far");
            var rt = new CombatRuntime();
            rt.Initialize(AlignSpec("battle.brake.roll", ally, enemy, patrol, roll: 60f));
            BuildSideSlip(rt, ally, 60, 0, 0f);

            var pre = rt.ReadSnapshot().Ships[0];
            // 用「机体上轴与世界竖直的夹角」而不是欧拉滚转角：掉头 180° 是在**舰体上轴**
            // 上转的，机体上轴原样保留，但右轴会被镜像——滚转角的正负因此翻转，
            // 而「舰体有没有被强行翻正」只有上轴能说明。
            float tiltBefore = UpTiltOf(pre);
            var run = RunBrake(rt, ally, 4000);
            float tiltAfter = UpTiltOf(run.Snap);
            Check("滚转舰制动完成", run.Ended, "ticks=" + run.Ticks);
            Check("已滚转舰体不被强行回平（机体上轴保持）",
                Math.Abs(tiltAfter - tiltBefore) <= 2f,
                "机体上轴与竖直夹角 " + tiltBefore.ToString("0.0") + "° → " + tiltAfter.ToString("0.0") + "°");
            Check("滚转舰末速度达标",
                run.Snap.Speed <= AssistSystem.BrakeStopSpeedKps + 1e-4f,
                "末速度=" + run.Snap.Speed.ToString("0.0000"));
        }

        // 66. Brake：接近竖直的速度方向（目标是正下方）
        {
            ShipCatalog.Builtin.TryGet("ship.a_patrol", out var patrol);
            var ally = new EntityId("ally.brake.vert");
            var enemy = new EntityId("enemy.far");
            var rt = new CombatRuntime();
            rt.Initialize(AlignSpec("battle.brake.vert", ally, enemy, patrol, pitch: -80f));
            BuildSideSlip(rt, ally, 60, 0, 0f);

            var pre = rt.ReadSnapshot().Ships[0];
            Check("速度接近竖直向上", VelocityOf(pre).Y > 0.5f * pre.Speed,
                "v=(" + pre.Vx.ToString("0.00") + ", " + pre.Vy.ToString("0.00") + ", " +
                pre.Vz.ToString("0.00") + ")");

            var run = RunBrake(rt, ally, 4000);
            Check("竖直速度方向也能制动到停止", run.Ended, "ticks=" + run.Ticks);
            Check("竖直场景没有 NaN", !run.NonFinite);
            Check("竖直场景末速度达标",
                run.Snap.Speed <= AssistSystem.BrakeStopSpeedKps + 1e-4f,
                "末速度=" + run.Snap.Speed.ToString("0.0000"));
        }

        // 67. Brake：不同舰级、低速与接近最高速度
        {
            ShipCatalog.Builtin.TryGet("ship.a_patrol", out var patrol);
            ShipCatalog.Builtin.TryGet("ship.g_cruiser", out var cruiser);
            var enemy = new EntityId("enemy.far");

            // (a) 巡洋舰掉头 180°：偏航 2°/s，单掉头就要 90 s，不能给短预算
            var allyA = new EntityId("ally.brake.cruiser");
            var rtA = new CombatRuntime();
            rtA.Initialize(AlignSpec("battle.brake.cruiser", allyA, enemy, cruiser));
            BuildSideSlip(rtA, allyA, 60, 0, 0f);
            var runA = RunBrake(rtA, allyA, 6000);
            Check("巡洋舰掉头后制动完成", runA.Ended, "ticks=" + runA.Ticks);
            Check("巡洋舰掉头耗时符合 2°/s 的转速", runA.TurnTicks > 2400,
                "转向 tick=" + runA.TurnTicks + " ≈ " + (runA.TurnTicks / 30f).ToString("0") + " s");
            Check("巡洋舰末速度达标",
                runA.Snap.Speed <= AssistSystem.BrakeStopSpeedKps + 1e-4f,
                "末速度=" + runA.Snap.Speed.ToString("0.0000"));

            // (b) 低速：反推 10 帧只有约 0.067 km/s
            var allyB = new EntityId("ally.brake.low");
            var rtB = new CombatRuntime();
            rtB.Initialize(AlignSpec("battle.brake.low", allyB, enemy, patrol, yaw: 180f));
            BuildReverseVelocity(rtB, allyB, 10);
            float lowSpeed = rtB.ReadSnapshot().Ships[0].Speed;
            var runB = RunBrake(rtB, allyB, 600);
            Check("低速场景成立（高于停止阈值）",
                lowSpeed > AssistSystem.BrakeStopSpeedKps && lowSpeed < 0.15f,
                "speed=" + lowSpeed.ToString("0.0000"));
            Check("低速也能制动到停止", runB.Ended, "ticks=" + runB.Ticks);

            // (c) 接近最高速度：巡逻艇 3.2 km/s
            var allyC = new EntityId("ally.brake.fast");
            var rtC = new CombatRuntime();
            rtC.Initialize(AlignSpec("battle.brake.fast", allyC, enemy, patrol));
            BuildSideSlip(rtC, allyC, 230, 0, 0f);
            float fastSpeed = rtC.ReadSnapshot().Ships[0].Speed;
            var runC = RunBrake(rtC, allyC, 4000);
            Check("接近最高速的场景成立", fastSpeed > 2.5f, "speed=" + fastSpeed.ToString("0.00"));
            Check("接近最高速也能制动到停止", runC.Ended, "ticks=" + runC.Ticks);
            Check("接近最高速时减速单调", runC.MaxSpeedRise <= 1e-5f,
                "最大回升=" + runC.MaxSpeedRise.ToString("0.000000"));
            Check("接近最高速末速度达标",
                runC.Snap.Speed <= AssistSystem.BrakeStopSpeedKps + 1e-4f,
                "末速度=" + runC.Snap.Speed.ToString("0.0000"));
        }

        // 68. Brake：存在初始角速度 → 先收住旋转再减速
        {
            ShipCatalog.Builtin.TryGet("ship.a_patrol", out var patrol);
            var ally = new EntityId("ally.brake.spin");
            var enemy = new EntityId("enemy.far");
            var rt = new CombatRuntime();
            rt.Initialize(AlignSpec("battle.brake.spin", ally, enemy, patrol, yaw: 180f));
            BuildReverseVelocity(rt, ally, 60);
            // 转几个 tick 造出残余角速度（舰首因此偏离反速度方向）
            for (int i = 0; i < 4; i++)
            {
                rt.Submit(new HelmCommand { ShipId = ally, Thrust = 0f, Yaw = 1f });
                rt.Step();
            }
            var pre = rt.ReadSnapshot().Ships[0];
            Check("初始角速度场景成立", Math.Abs(pre.YawRate) > 1f,
                "yawRate=" + pre.YawRate.ToString("0.00") + "°/s");

            var run = RunBrake(rt, ally, 2000);
            Check("带初始角速度时先转向再减速", run.TurnTicks > 0, "转向 tick=" + run.TurnTicks);
            Check("带初始角速度也能制动到停止", run.Ended, "ticks=" + run.Ticks);
            Check("带初始角速度全程没有 NaN", !run.NonFinite);
            Check("带初始角速度末速度达标",
                run.Snap.Speed <= AssistSystem.BrakeStopSpeedKps + 1e-4f,
                "末速度=" + run.Snap.Speed.ToString("0.0000"));
        }

        // 69. Brake：推进锁定 → 电源恢复后继续制动
        {
            // 小电池 + 大推进耗电：制动几帧就把电打穿，逼出「能源等待」状态。
            var starved = new ResolvedShipStats(200f, 200f, 30f, 10f, 180f, 220f, 3f, 50f, 2f, 0.9f,
                0.30f, new ManeuverProfile(0.4f, 4.5f, 2.7f, 8.1f, 18f, 10.8f, 32.4f), 1f,
                new PowerProfile(10f, 2.0f, 9.0f, 0.2f, 1f, 0.3f));
            var ally = new EntityId("ally.brake.power");
            var enemy = new EntityId("enemy.far");
            var rt = new CombatRuntime();
            rt.Initialize(AlignSpec("battle.brake.power", ally, enemy, starved, yaw: 180f));
            // 用反推造速：反推耗电 1.4 倍，60 帧正好把这块小电池放到不足三成，
            // 于是接下来的制动推几帧就会打穿——这就是要测的「能源等待」。
            BuildReverseVelocity(rt, ally, 60);

            var run = RunBrake(rt, ally, 4000);
            Check("制动过程中出现过推进锁定", run.SawLocked);
            Check("锁定期间实际推力为零、速度不变", !run.LockedSpeedChanged,
                "锁定期间最大速度变化=" + run.MaxSpeedStepWhileLocked.ToString("0.000000"));
            Check("锁定期间的推力档位是 0（辅助没为没执行的推进付费）",
                run.MaxThrustWhileLocked == 0f,
                "峰值=" + run.MaxThrustWhileLocked.ToString("0.000"));
            Check("能源耗尽后仍停在减速阶段等待（没有取消辅助）", run.SawLocked && !run.EndPaused);
            Check("能源恢复后继续制动直到停止", run.Ended, "ticks=" + run.Ticks);
            Check("能源等待不会把电扣成负数", run.EnergyMin >= 0f,
                "最低能源=" + (run.EnergyMin * 100f).ToString("0.0") + "%");
            Check("锁定恢复后末速度达标",
                run.Snap.Speed <= AssistSystem.BrakeStopSpeedKps + 1e-4f,
                "末速度=" + run.Snap.Speed.ToString("0.0000"));
        }

        // 70. Brake：持续非零推力 HelmCommand 被辅助正确覆盖
        {
            ShipCatalog.Builtin.TryGet("ship.a_patrol", out var patrol);
            var ally = new EntityId("ally.brake.hold");
            var enemy = new EntityId("enemy.far");
            var rt = new CombatRuntime();
            rt.Initialize(AlignSpec("battle.brake.hold", ally, enemy, patrol));
            BuildSideSlip(rt, ally, 60, 0, 0f);       // 舰首沿速度方向，要掉头

            // 每 tick 都写 Thrust=1（模拟玩家一直按着推力键）
            var run = RunBrake(rt, ally, 4000, thrustHold: 1f);
            Check("持续推力命令下辅助仍然完成制动", run.Ended, "ticks=" + run.Ticks);
            Check("转向阶段玩家的推力被辅助压成零", run.MaxThrustWhileTurning == 0f,
                "峰值推力=" + run.MaxThrustWhileTurning.ToString("0.000"));
            Check("减速阶段推力由辅助决定（按速度收小，不是玩家的满档 1）",
                run.MinThrustWhileBraking < 0.5f,
                "最小推力=" + run.MinThrustWhileBraking.ToString("0.000"));
            Check("持续推力命令下末速度达标",
                run.Snap.Speed <= AssistSystem.BrakeStopSpeedKps + 1e-4f,
                "末速度=" + run.Snap.Speed.ToString("0.0000"));
        }

        // 71. Brake：取消、切换模式、完成后继续运行
        {
            ShipCatalog.Builtin.TryGet("ship.a_patrol", out var patrol);
            var ally = new EntityId("ally.brake.life");
            var enemy = new EntityId("enemy.far");

            // (a) 减速途中取消：状态清理、推力归零、自动朝向交还
            var rt = new CombatRuntime();
            rt.Initialize(AlignSpec("battle.brake.cancel", ally, enemy, patrol, yaw: 180f));
            BuildReverseVelocity(rt, ally, 60);
            rt.Submit(new AssistCommand { ShipId = ally, Mode = AssistMode.Brake });
            rt.Step();
            var braking = rt.ReadSnapshot().Ships[0];
            Check("取消前确实在减速", braking.AssistStage == AssistStage.Braking &&
                braking.ThrustSetpoint > 0f,
                braking.AssistStage + " thrust=" + braking.ThrustSetpoint.ToString("0.000"));

            rt.Submit(new AssistCommand { ShipId = ally, Mode = AssistMode.Off });
            rt.Step();
            var cancelled = rt.ReadSnapshot().Ships[0];
            Check("取消后模式与阶段归位",
                cancelled.AssistMode == AssistMode.Off && cancelled.AssistStage == AssistStage.Idle,
                cancelled.AssistMode + "/" + cancelled.AssistStage);
            Check("取消原因是手动取消", cancelled.AssistEndReason == AssistEndReason.Cancelled,
                cancelled.AssistEndReason.ToString());
            Check("取消后残留推力被清掉", cancelled.ThrustSetpoint == 0f,
                cancelled.ThrustSetpoint.ToString("0.000"));

            // 取消后的下一步：没有辅助转向输出，角速度只能被飞控收小
            float omegaBefore = Math.Abs(cancelled.YawRate) + Math.Abs(cancelled.PitchRate);
            for (int i = 0; i < 30; i++) rt.Step();
            var afterCancel = rt.ReadSnapshot().Ships[0];
            float omegaAfter = Math.Abs(afterCancel.YawRate) + Math.Abs(afterCancel.PitchRate);
            Check("取消后不再有辅助转向输出（角速度只减不增）",
                omegaAfter <= omegaBefore + 1e-3f,
                "ω " + omegaBefore.ToString("0.000") + " → " + omegaAfter.ToString("0.000"));
            Check("取消后推力不自行恢复", afterCancel.ThrustSetpoint == 0f,
                afterCancel.ThrustSetpoint.ToString("0.000"));

            // (b) 减速途中切到 AlignVelocity
            var rt2 = new CombatRuntime();
            rt2.Initialize(AlignSpec("battle.brake.switch", ally, enemy, patrol, yaw: 180f));
            BuildReverseVelocity(rt2, ally, 60);
            rt2.Submit(new AssistCommand { ShipId = ally, Mode = AssistMode.Brake });
            rt2.Step();
            rt2.Submit(new AssistCommand { ShipId = ally, Mode = AssistMode.AlignVelocity });
            rt2.Step();
            var switched = rt2.ReadSnapshot().Ships[0];
            Check("制动中切到对齐模式：阶段变 Aligning",
                switched.AssistMode == AssistMode.AlignVelocity &&
                switched.AssistStage == AssistStage.Aligning,
                switched.AssistMode + "/" + switched.AssistStage);
            Check("切换模式后制动推力被清掉", switched.ThrustSetpoint == 0f,
                switched.ThrustSetpoint.ToString("0.000"));
            Check("切换模式后没有残留结束原因", switched.AssistEndReason == AssistEndReason.None,
                switched.AssistEndReason.ToString());

            // (c) 完成后继续运行：不重启、推力不恢复、速度不回升
            var rt3 = new CombatRuntime();
            rt3.Initialize(AlignSpec("battle.brake.after", ally, enemy, patrol, yaw: 180f));
            BuildReverseVelocity(rt3, ally, 60);
            var done = RunBrake(rt3, ally, 900);
            Check("完成后基准：制动已结束", done.Ended);
            float speedDone = done.Snap.Speed;
            for (int i = 0; i < 150; i++) rt3.Step();
            var idle = rt3.ReadSnapshot().Ships[0];
            Check("完成后继续运行：辅助不重启",
                idle.AssistMode == AssistMode.Off && idle.AssistEndReason == AssistEndReason.Completed,
                idle.AssistMode + "/" + idle.AssistEndReason);
            Check("完成后继续运行：推力不恢复", idle.ThrustSetpoint == 0f,
                idle.ThrustSetpoint.ToString("0.000"));
            Check("完成后继续运行：速度不回升",
                Math.Abs(idle.Speed - speedDone) <= 1e-5f,
                speedDone.ToString("0.0000") + " → " + idle.Speed.ToString("0.0000"));
        }

        // 72. Brake：相同条件下结果可复现
        {
            ShipCatalog.Builtin.TryGet("ship.g_cruiser", out var cruiser);

            int TicksOf(string id, out float endSpeed)
            {
                var ally = new EntityId("ally.brake.det");
                var enemy = new EntityId("enemy.far");
                var rt = new CombatRuntime();
                rt.Initialize(AlignSpec(id, ally, enemy, cruiser));
                BuildSideSlip(rt, ally, 60, 15, -1f);
                var run = RunBrake(rt, ally, 6000);
                endSpeed = run.Snap.Speed;
                return run.Ticks;
            }

            int t1 = TicksOf("battle.brake.det.1", out float v1);
            int t2 = TicksOf("battle.brake.det.2", out float v2);
            Check("相同条件制动耗时一致", t1 == t2, t1 + " vs " + t2);
            Check("相同条件末速度一致", Math.Abs(v1 - v2) < 1e-6f,
                v1.ToString("0.000000") + " vs " + v2.ToString("0.000000"));
        }

        // 73. Brake：减速中朝向跑偏 → 暂停推进、退回转向（8° 滞回），松开后继续
        {
            ShipCatalog.Builtin.TryGet("ship.a_patrol", out var patrol);
            var ally = new EntityId("ally.brake.hold");
            var enemy = new EntityId("enemy.far");
            var rt = new CombatRuntime();
            rt.Initialize(AlignSpec("battle.brake.hold.turn", ally, enemy, patrol, yaw: 180f));
            BuildReverseVelocity(rt, ally, 120);        // ≈0.8 km/s，舰首已指向反速度方向

            rt.Submit(new AssistCommand { ShipId = ally, Mode = AssistMode.Brake });
            rt.Step();
            Check("制动起步即进入减速",
                rt.ReadSnapshot().Ships[0].AssistStage == AssistStage.Braking,
                rt.ReadSnapshot().Ships[0].AssistStage.ToString());

            // 硬按住偏航，把舰首从反速度方向上拽开：误差越过 8° 就必须退回转向阶段并停推。
            bool fellBack = false;
            bool thrustZeroWhenFellBack = true;
            for (int i = 0; i < 120; i++)
            {
                rt.Submit(new HelmCommand { ShipId = ally, Thrust = 0f, Yaw = 1f });
                rt.Step();
                var s = rt.ReadSnapshot().Ships[0];
                if (s.AssistMode == AssistMode.Brake && s.AssistStage == AssistStage.BrakeTurning)
                {
                    fellBack = true;
                    if (s.ThrustSetpoint != 0f) thrustZeroWhenFellBack = false;
                }
            }
            Check("朝向跑偏后从减速退回转向阶段", fellBack);
            Check("退回转向阶段时推进暂停", thrustZeroWhenFellBack);
            Check("退回转向阶段时辅助没有结束（还在等摆正）",
                rt.ReadSnapshot().Ships[0].AssistMode == AssistMode.Brake,
                rt.ReadSnapshot().Ships[0].AssistMode.ToString());

            // 松开偏航：辅助重新摆正、重新进入减速并完成
            bool ended = false;
            bool everBraking = false;
            for (int i = 0; i < 5000 && !ended; i++)
            {
                rt.Step();
                var s = rt.ReadSnapshot().Ships[0];
                if (s.AssistStage == AssistStage.Braking) everBraking = true;
                if (s.AssistMode == AssistMode.Off) ended = true;
            }
            Check("松开偏航后重新进入减速阶段", everBraking);
            Check("跑偏修正后仍能完成制动", ended);
            Check("跑偏修正后末速度达标",
                rt.ReadSnapshot().Ships[0].Speed <= AssistSystem.BrakeStopSpeedKps + 1e-4f,
                "末速度=" + rt.ReadSnapshot().Ships[0].Speed.ToString("0.0000"));
        }

        // 74. 输入层契约：接管必须「先 Off 再 Helm」，顺序反了手动推力会被清零
        {
            ShipCatalog.Builtin.TryGet("ship.a_patrol", out var patrol);
            var ally = new EntityId("ally.wire");
            var enemy = new EntityId("enemy.far");

            // 造出「辅助正在减速（推力 > 0）」的现场，再模拟一次手动接管。
            CombatRuntime Braking(string battleId)
            {
                var rt = new CombatRuntime();
                rt.Initialize(AlignSpec(battleId, ally, enemy, patrol, yaw: 180f));
                BuildReverseVelocity(rt, ally, 60);
                rt.Submit(new AssistCommand { ShipId = ally, Mode = AssistMode.Brake });
                rt.Step();
                return rt;
            }

            // (a) 输入层实际采用的顺序：Off 在前，手动输入在后 → 本步即生效
            var rtA = Braking("battle.wire.a");
            var preA = rtA.ReadSnapshot().Ships[0];
            Check("接管前辅助正在减速",
                preA.AssistMode == AssistMode.Brake && preA.AssistStage == AssistStage.Braking &&
                preA.ThrustSetpoint > 0f,
                preA.AssistStage + " thrust=" + preA.ThrustSetpoint.ToString("0.000"));

            rtA.Submit(new AssistCommand { ShipId = ally, Mode = AssistMode.Off });
            rtA.Submit(new HelmCommand { ShipId = ally, Thrust = 0.5f, Yaw = 1f });
            rtA.Step();
            var a = rtA.ReadSnapshot().Ships[0];
            Check("先 Off 再 Helm：辅助当步取消",
                a.AssistMode == AssistMode.Off && a.AssistStage == AssistStage.Idle,
                a.AssistMode + "/" + a.AssistStage);
            Check("先 Off 再 Helm：手动推力在**同一步**生效",
                Math.Abs(a.ThrustSetpoint - 0.5f) < 1e-6f, a.ThrustSetpoint.ToString("0.000"));
            Check("先 Off 再 Helm：手动操舵在**同一步**生效",
                Math.Abs(a.YawRate) > 0.1f, "ωy=" + a.YawRate.ToString("0.000"));

            // (b) 反过来：Helm 先落地，随后那条 Off 会把刚写进去的手动推力清零。
            //     这条不是「应该这么写」，而是把接线顺序的代价钉在测试里，
            //     免得以后有人把两条命令的顺序调换后只看「辅助确实取消了」就放过。
            var rtB = Braking("battle.wire.b");
            rtB.Submit(new HelmCommand { ShipId = ally, Thrust = 0.5f, Yaw = 1f });
            rtB.Submit(new AssistCommand { ShipId = ally, Mode = AssistMode.Off });
            rtB.Step();
            var b = rtB.ReadSnapshot().Ships[0];
            Check("先 Helm 再 Off：手动推力被取消命令清零（所以顺序不能反）",
                b.AssistMode == AssistMode.Off && b.ThrustSetpoint == 0f,
                b.AssistMode + " thrust=" + b.ThrustSetpoint.ToString("0.000"));
        }

    }

    // === 6. 输入控制器待执行请求、HUD 去重与球坐标地图投影 ===
    private static void TestPresentationAndMapProjection()
    {
        // 僚机技能识别：按结构化 IsWingmanSkill 标记，而非 ID 前缀（制导/标记僚机 ID 不是 skill.wingman.*）。
        {
            var owner = new EntityId("skill.owner");
            var snap = new BattleSnapshot
            {
                ShipSkills = new[]
                {
                    new ShipSkillSnapshot(owner, "skill.guidance_wingman", null, 20f, 0f, 0f, isWingmanSkill: true),
                    new ShipSkillSnapshot(owner, "skill.marker_wingman", null, 20f, 0f, 0f, isWingmanSkill: true),
                    new ShipSkillSnapshot(owner, "cm.heat_flare", null, 25f, 0f, 0f)
                }
            };
            var forms = BattleHudData.WingmanForms(snap, owner);
            Check("技能栏：制导/标记僚机技能被识别",
                forms.Length == 2 && forms.Contains("skill.guidance_wingman") && forms.Contains("skill.marker_wingman"),
                string.Join(",", forms));
        }

        // 实际输入控制器的待执行请求与 HUD 重复结果回归（离线 Unity 桩）。
        {
            const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.NonPublic;
            object Call(object target, string method, params object[] args)
                => target.GetType().GetMethod(method, hidden).Invoke(target, args);
            T Field<T>(object target, string name)
                => (T)target.GetType().GetField(name, hidden).GetValue(target);

            var facade = GameBootstrap.Create();
            facade.LaunchBattle(new[] { new EntityId("enemy.input.regression") });
            ShipSnapshot Player()
            {
                foreach (var ship in facade.ReadBattleSnapshot().Ships)
                    if (ship.IsAlly && ship.Role == StarPawn.Combat.Contracts.SquadRole.Flagship) return ship;
                throw new InvalidOperationException("missing flagship");
            }
            var input = new StarPawn.Presentation.BattleInputController();
            typeof(StarPawn.Presentation.BattleInputController).GetField("_facade", hidden).SetValue(input, facade);
            typeof(StarPawn.Presentation.BattleInputController).GetField("_player", hidden).SetValue(input, Player());
            typeof(StarPawn.Presentation.BattleInputController).GetProperty("HasPlayer").SetValue(input, true);
            typeof(StarPawn.Presentation.BattleInputController).GetProperty("PlayerShipId").SetValue(input, Player().ShipId);

            Call(input, "ToggleAssist", AssistMode.AlignVelocity);
            Call(input, "CancelAssistForManualInput");
            facade.SubmitCombatCommand(new HelmCommand { ShipId = Player().ShipId, Thrust = 1f / 3f });
            facade.StepBattle();
            Check("输入层待执行开启也能手动取消", Player().AssistEndReason == AssistEndReason.Cancelled);
            Check("输入层同一步取消保留手动推力", Math.Abs(Player().ThrustSetpoint - 1f / 3f) < 1e-6f);

            Call(input, "ToggleAssist", AssistMode.Brake);
            Call(input, "ToggleAssist", AssistMode.Brake);
            facade.StepBattle();
            Check("物理步前重复按辅助键取消", Player().AssistEndReason == AssistEndReason.Cancelled &&
                Player().AssistMode == AssistMode.Off);
            Call(input, "ToggleAssist", AssistMode.AlignVelocity);
            Call(input, "ToggleAssist", AssistMode.Brake);
            Call(input, "CancelAssistForManualInput");
            facade.StepBattle();
            Check("物理步前切换模式后仍能接管", Player().AssistEndReason == AssistEndReason.Cancelled);

            // 创建新战斗，连续静止对齐均同一步结束，结果原因完全相同。
            facade.LaunchBattle(new[] { new EntityId("enemy.input.repeat") });
            input.ResetFor(null);
            typeof(StarPawn.Presentation.BattleInputController).GetProperty("HasPlayer").SetValue(input, true);
            typeof(StarPawn.Presentation.BattleInputController).GetProperty("PlayerShipId").SetValue(input, Player().ShipId);
            var hud = new StarPawn.Presentation.BattleHud { Input = input };
            float savedTime = UnityEngine.Time.time;
            Call(input, "ToggleAssist", AssistMode.AlignVelocity);
            facade.StepBattle();
            UnityEngine.Time.time = 0f;
            Call(hud, "TrackAssist", Player());
            long firstResult = Player().AssistResultVersion;
            Call(input, "ToggleAssist", AssistMode.AlignVelocity);
            facade.StepBattle();
            UnityEngine.Time.time = 2f;
            Call(hud, "TrackAssist", Player());
            Check("连续低速退出产生新的结果序号", Player().AssistResultVersion > firstResult &&
                Player().AssistEndReason == AssistEndReason.TooSlow);
            Check("HUD 相同原因重复结束会重新提示", Field<float>(hud, "_bannerUntil") > 2f &&
                !string.IsNullOrEmpty(Field<string>(hud, "_banner")));
            float bannerUntil = Field<float>(hud, "_bannerUntil");
            UnityEngine.Time.time = 2.5f;
            Call(hud, "TrackAssist", Player());
            Check("同一辅助结果不会每帧刷新提示", Field<float>(hud, "_bannerUntil") == bannerUntil);
            Call(input, "ToggleAssist", AssistMode.Brake);
            facade.StepBattle();
            UnityEngine.Time.time = 4f;
            Call(hud, "TrackAssist", Player());
            Call(input, "ToggleAssist", AssistMode.Brake);
            facade.StepBattle();
            UnityEngine.Time.time = 6f;
            Call(hud, "TrackAssist", Player());
            Check("静止制动重复完成也重新提示", Player().AssistEndReason == AssistEndReason.Completed &&
                Field<float>(hud, "_bannerUntil") > 6f);
            AssistMode acceptedRequest = input.AssistRequested;
            Call(input, "RequestAssist", (AssistMode)999);
            Check("拒绝请求不覆盖已接受的客户端模式", input.AssistRequested == acceptedRequest &&
                !string.IsNullOrEmpty(input.LastCommandError));
            hud.ResetAssistFeedback();
            Check("重开清理 HUD 辅助反馈", Field<string>(hud, "_banner") == null &&
                Field<long>(hud, "_lastResultVersion") == 0);
            UnityEngine.Time.time = savedTime;
        }

        // 球坐标地图投影：三维往返、极点、固定原点和实时实体生命周期。
        {
            bool roundTrip = true;
            foreach (var offset in new[] { Vec3.Zero, new Vec3(0f, 0f, 2000f),
                new Vec3(100f, 0f, 0f), new Vec3(0f, -100f, 0f),
                new Vec3(-500f, 200f, -300f), new Vec3(0f, 900f, 0f) })
            {
                var spherical = StarPawn.Presentation.MapSphericalPosition.FromOffset(offset);
                roundTrip &= Vec3.Distance(spherical.ToOffset(), offset) < 1e-3f;
            }
            Check("球坐标三维往返含极点与零点", roundTrip);
            var east = StarPawn.Presentation.MapSphericalPosition.FromOffset(new Vec3(10f, 0f, 0f));
            Check("地图方位角从正 Z 朝正 X", Math.Abs(east.AzimuthDeg - 90f) < 1e-4f);
            var data = new StarPawn.Presentation.TacticalMapData();
            var ally = new ShipSnapshot { ShipId = new EntityId("map.ally"), IsAlly = true,
                IsAlive = true, X = 100f };
            var enemy = new ShipSnapshot { ShipId = new EntityId("map.enemy"), IsAlive = true,
                Z = 2600f };
            var rock = new ObstacleSnapshot { ObstacleId = new EntityId("map.rock"),
                IsAlive = true, X = 100f, Y = 200f, RadiusKm = 5f };
            var snapshot = new BattleSnapshot { BattlefieldCenterKm = new Vec3(100f, 0f, 0f),
                BattlefieldRadiusKm = 4000f, Ships = new[] { ally, enemy }, Obstacles = new[] { rock } };
            data.Reset(snapshot);
            Check("地图初始化纳入舰船与陨石", data.Entries.Count == 3 && data.OriginKm.X == 100f);
            Check("地图位置相对固定原点", Math.Abs(data.Entries[2].Position.RadiusKm - 200f) < 1e-4f);
            float radius = data.DisplayRadiusKm;
            ally.X = 300f;
            enemy.IsAlive = false;
            rock.IsAlive = false;
            data.Refresh(snapshot);
            Check("地图更新移除死亡实体且原点不跟舰移动", data.Entries.Count == 1 &&
                data.OriginKm.X == 100f && Math.Abs(data.Entries[0].Position.RadiusKm - 200f) < 1e-4f);
            Check("实体消失后地图比例尺保持稳定", data.DisplayRadiusKm == radius);
            ally.X = 10000f;
            data.Refresh(snapshot);
            Check("实体出界后战场中心与范围保持固定", data.DisplayRadiusKm == radius && data.OriginKm.X == 100f);
            data.Reset(snapshot);
            Check("地图重开读取战场定义", data.OriginKm.X == 100f && data.DisplayRadiusKm == 4000f);
            data.Reset(null);
            Check("空地图安全初始化", data.Entries.Count == 0 && data.OriginKm.Length == 0f);
        }

    }

    // === 7. 分队导航、陨石碰撞、避让、Blocked 与避让回归 ===
    private static void TestNavigationAndObstacles()
    {
        // —— 分队导航：命令校验、主舰到达链、副舰编队保持、取消 ——
        {
            var spec = new BattleStartSpec
            {
                BattleId = new EntityId("battle.nav"),
                MissionId = "mission.smoke",
                OriginSystemId = new EntityId("sys.kaila"),
                TargetSystemId = new EntityId("sys.kaila"),
                Allies = new[]
                {
                    new FleetEntry
                    {
                        ShipId = new EntityId("nav.flag"), DefinitionId = new ContentId("ship.test"),
                        Role = StarPawn.Combat.Contracts.SquadRole.Flagship, SquadIndex = 0,
                        Spawn = new SpawnPoint(0f, 0f, 0f, 0f, 0f, 0f),
                        Stats = new ResolvedShipStats(200f, 200f, 30f, 10f, 180f, 220f, 3f, 50f, 2f, 0.9f,
                            0.30f, new ManeuverProfile(2.5f, 20f, 12f, 36f, 80f, 48f, 144f), 1f),
                        InheritedHull01 = 1f
                    },
                    new FleetEntry
                    {
                        ShipId = new EntityId("nav.esc"), DefinitionId = new ContentId("ship.test"),
                        Role = StarPawn.Combat.Contracts.SquadRole.Escort, SquadIndex = 0,
                        // 副舰在主舰右侧 30 km：编队偏移 = (30, 0, 0)
                        Spawn = new SpawnPoint(30f, 0f, 0f, 0f, 0f, 0f),
                        Stats = new ResolvedShipStats(200f, 200f, 30f, 10f, 180f, 220f, 3f, 50f, 2f, 0.9f,
                            0.30f, new ManeuverProfile(2.5f, 20f, 12f, 36f, 80f, 48f, 144f), 1f),
                        InheritedHull01 = 1f
                    }
                },
                Enemies = new[]
                {
                    new FleetEntry
                    {
                        ShipId = new EntityId("nav.enemy"), DefinitionId = new ContentId("ship.test"),
                        Role = StarPawn.Combat.Contracts.SquadRole.Escort, SquadIndex = 1,
                        Spawn = new SpawnPoint(0f, 0f, 5000f, 180f, 0f, 0f),
                        Stats = new ResolvedShipStats(120f, 20f, 30f, 10f, 180f, 220f, 3f, 50f, 2f, 0.9f,
                            0.30f, new ManeuverProfile(2.5f, 20f, 12f, 36f, 80f, 48f, 144f), 1f),
                        InheritedHull01 = 1f
                    }
                },
                Objective = new BattleObjective { Kind = "Survive", TimeLimitSeconds = 600f },
                RandomSeed = 20261130, FixedStep = 1f / 30f
            };

            var rt = new CombatRuntime();
            rt.Initialize(spec);

            ShipSnapshot Flag()
            {
                var s = rt.ReadSnapshot();
                foreach (var sh in s.Ships)
                    if (sh.IsAlly && sh.Role == StarPawn.Combat.Contracts.SquadRole.Flagship) return sh;
                return null;
            }
            ShipSnapshot Esc()
            {
                var s = rt.ReadSnapshot();
                foreach (var sh in s.Ships)
                    if (sh.IsAlly && sh.Role == StarPawn.Combat.Contracts.SquadRole.Escort) return sh;
                return null;
            }

            Check("快照带分队序号", Flag().SquadIndex == 0 && Esc().SquadIndex == 0);
            Check("副舰编队保持开局即启用", Esc().HasNavTarget);
            Check("主舰开局无导航任务", !Flag().HasNavTarget && Flag().NavStage == NavStage.None);

            // 校验：坐标、区域、分队存在性。
            var bad1 = rt.Submit(new SquadNavigationCommand { SquadIndex = 0, TargetX = float.NaN });
            Check("导航拒绝 NaN 目标", !bad1.Success && bad1.Error.Code == "NAV_INVALID_TARGET",
                bad1.Error.Code);
            var bad2 = rt.Submit(new SquadNavigationCommand { SquadIndex = 0, TargetX = 600f });
            Check("导航拒绝出任务区域的目标", !bad2.Success && bad2.Error.Code == "NAV_OUT_OF_REGION",
                bad2.Error.Code);
            var bad3 = rt.Submit(new SquadNavigationCommand { SquadIndex = 3, TargetX = 100f });
            Check("导航拒绝无主舰的分队", !bad3.Success && bad3.Error.Code == "NAV_NO_SUCH_SQUAD",
                bad3.Error.Code);

            var ok = rt.Submit(new SquadNavigationCommand
            { SquadIndex = 0, TargetX = 0f, TargetY = 0f, TargetZ = 200f });
            Check("合法导航命令接受", ok.Success, ok.Error.Code);
            rt.Step();
            Check("导航落地后主舰进入任务", Flag().HasNavTarget && Flag().NavStage != NavStage.None);

            // 手动接管取消（带原因），随后重新下达做收敛测试。
            rt.Submit(new SquadCancelNavigationCommand { SquadIndex = 0, ManualOverride = true });
            rt.Step();
            Check("手动接管取消导航并记录原因",
                !Flag().HasNavTarget && Flag().NavEndReason == NavEndReason.ManualOverride,
                Flag().NavEndReason.ToString());
            rt.Submit(new SquadNavigationCommand
            { SquadIndex = 0, TargetX = 0f, TargetY = 0f, TargetZ = 200f });

            // 收敛：主舰 200 km 直线导航 + 副舰跟随。预算 2000 tick（约 66 s）。
            float dt = spec.FixedStep;
            bool arrived = false;
            for (int tick = 0; tick < 6000 && !arrived; tick++)
            {
                rt.Step();
                arrived = Flag().NavEndReason == NavEndReason.Arrived;
            }
            var flagFinal = Flag();
            Check("主舰在预算内到达目标点", arrived &&
                flagFinal.NavStage == NavStage.Arrived && !flagFinal.HasNavTarget,
                "endReason=" + flagFinal.NavEndReason + " stage=" + flagFinal.NavStage);
            float finalOffset = (float)Math.Sqrt(
                Math.Pow(flagFinal.X - 0f, 2) + Math.Pow(flagFinal.Z - 200f, 2));
            Check("主舰停在目标点容差内", finalOffset <= 1.5f, "offset=" + finalOffset.ToString("0.0") + " km");

            // 副舰继续收敛到编队点：主舰到达时副舰还在可行减速曲线上往回走，
            // 给它独立的预算（3000 tick = 100 s）走到「保持中」。
            bool escHeld = false;
            for (int tick = 0; tick < 3000 && !escHeld; tick++)
            {
                rt.Step();
                escHeld = Esc().NavStage == NavStage.Arrived;
            }
            var flagHeld = Flag();
            var escFinal = Esc();
            float escErr = (float)Math.Sqrt(
                Math.Pow(escFinal.X - (flagHeld.X + 30f), 2) +
                Math.Pow(escFinal.Z - flagHeld.Z, 2));
            Check("副舰收敛到编队保持点", escHeld && escErr <= 3f,
                "held=" + escHeld + " err=" + escErr.ToString("0.0") + " km stage=" + escFinal.NavStage);
            Check("编队保持的跟随速度与主舰一致",
                Math.Abs(escFinal.Speed - flagHeld.Speed) <= 0.3f,
                "esc=" + escFinal.Speed.ToString("0.00") + " flag=" + flagHeld.Speed.ToString("0.00"));
        }

        // —— 舰-陨石碰撞：扫掠命中、去穿透、法向速度移除、贴面不重复扣血 ——
        {
            // 单舰正对一块石头全速冲撞。测试舰：推力 2.5 km/s²、舰体半径 0.30 km。
            Func<float, float, float, BattleStartSpec> colSpec = (rockX, rockZ, timeLimit) => new BattleStartSpec
            {
                BattleId = new EntityId("battle.col"),
                MissionId = "mission.smoke",
                OriginSystemId = new EntityId("sys.kaila"),
                TargetSystemId = new EntityId("sys.kaila"),
                Allies = new[]
                {
                    new FleetEntry
                    {
                        ShipId = new EntityId("col.flag"), DefinitionId = new ContentId("ship.test"),
                        Role = StarPawn.Combat.Contracts.SquadRole.Flagship, SquadIndex = 0,
                        Spawn = new SpawnPoint(0f, 0f, 0f, 0f, 0f, 0f),
                        Stats = new ResolvedShipStats(200f, 200f, 30f, 10f, 180f, 220f, 3f, 50f, 2f, 0.9f,
                            0.30f, new ManeuverProfile(2.5f, 20f, 12f, 36f, 80f, 48f, 144f), 1f),
                        InheritedHull01 = 1f
                    }
                },
                Enemies = new[]
                {
                    new FleetEntry
                    {
                        ShipId = new EntityId("col.enemy"), DefinitionId = new ContentId("ship.test"),
                        Role = StarPawn.Combat.Contracts.SquadRole.Escort, SquadIndex = 1,
                        Spawn = new SpawnPoint(0f, 0f, 5000f, 180f, 0f, 0f),
                        Stats = new ResolvedShipStats(120f, 20f, 30f, 10f, 180f, 220f, 3f, 50f, 2f, 0.9f,
                            0.30f, new ManeuverProfile(2.5f, 20f, 12f, 36f, 80f, 48f, 144f), 1f),
                        InheritedHull01 = 1f
                    }
                },
                Objective = new BattleObjective { Kind = "Survive", TimeLimitSeconds = timeLimit },
                RandomSeed = 20261130, FixedStep = 1f / 30f
            };

            ShipSnapshot ColShip(CombatRuntime rt)
            {
                var s = rt.ReadSnapshot();
                return s.Ships[0];
            }
            ObstacleSnapshot ColRock(CombatRuntime rt)
            {
                var s = rt.ReadSnapshot();
                return s.Obstacles[0];
            }
            float SurfaceDist(ShipSnapshot ship, ObstacleSnapshot rock)
            {
                float dx = ship.X - rock.X, dy = ship.Y - rock.Y, dz = ship.Z - rock.Z;
                return (float)Math.Sqrt(dx * dx + dy * dy + dz * dz) - rock.RadiusKm - 0.30f;
            }

            // 场景 A：正碰。全速冲向 40 km 外的 R=8 陨石中心。
            {
                var spec = colSpec(0f, 40f, 3600f);
                var rt = new CombatRuntime();
                rt.Initialize(spec);
                rt.PlaceObstacle(0f, 0f, 40f, 8f);
                rt.Submit(new HelmCommand { ShipId = new EntityId("col.flag"), Thrust = 1f });

                bool hit = false;
                float minSurface = float.MaxValue;
                float hullAtImpact = 1f;
                for (int tick = 0; tick < 1200 && !(hit && tick > 3); tick++)
                {
                    rt.Step();
                    var ship = ColShip(rt);
                    var rock = ColRock(rt);
                    float d = SurfaceDist(ship, rock);
                    if (d < minSurface) minSurface = d;
                    if (!hit && ship.Health01 < 1f)
                    {
                        hit = true;
                        hullAtImpact = ship.Health01;
                        // 立刻收油：否则每 tick 重新加速撞面，重复扣血是预期行为。
                        rt.Submit(new HelmCommand { ShipId = new EntityId("col.flag"), Thrust = 0f });
                    }
                }

                Check("扫掠命中陨石并造成结构伤害", hit && hullAtImpact < 1f,
                    "hit=" + hit + " hull=" + hullAtImpact.ToString("0.000"));
                Check("去穿透：舰从未陷入膨胀面以下", minSurface >= -0.05f,
                    "minSurface=" + minSurface.ToString("0.000") + " km");

                // 停在表面、法向速度被移除：关油滑行 10 s，血量不再下降。
                float hullBefore = ColShip(rt).Health01;
                for (int tick = 0; tick < 300; tick++) rt.Step();
                Check("贴面滑行不重复扣血", ColShip(rt).Health01 >= hullBefore - 1e-4f,
                    "before=" + hullBefore.ToString("0.000") + " after=" + ColShip(rt).Health01.ToString("0.000"));

                // 法向速度非负（不陷入）。
                var shipEnd = ColShip(rt);
                var rockEnd = ColRock(rt);
                float nx = shipEnd.X - rockEnd.X, ny = shipEnd.Y - rockEnd.Y, nz = shipEnd.Z - rockEnd.Z;
                float nl = (float)Math.Sqrt(nx * nx + ny * ny + nz * nz);
                if (nl > 1e-6f) { nx /= nl; ny /= nl; nz /= nl; }
                float vn = shipEnd.Vx * nx + shipEnd.Vy * ny + shipEnd.Vz * nz;
                Check("命中后法向速度被移除", vn >= -0.01f, "vn=" + vn.ToString("0.000") + " km/s");
            }

            // 场景 B：擦撞。石头横向偏 3 km，舰掠过表面——切向速度必须保留（滑过去而非拦停）。
            {
                var spec = colSpec(3f, 40f, 3600f);
                var rt = new CombatRuntime();
                rt.Initialize(spec);
                rt.PlaceObstacle(3f, 0f, 40f, 8f);
                rt.Submit(new HelmCommand { ShipId = new EntityId("col.flag"), Thrust = 1f });

                bool hit = false;
                for (int tick = 0; tick < 600 && !hit; tick++)
                {
                    rt.Step();
                    hit = ColShip(rt).Health01 < 1f;
                    if (hit) rt.Submit(new HelmCommand { ShipId = new EntityId("col.flag"), Thrust = 0f });
                }
                Check("擦撞命中（偏置路径仍判定碰撞）", hit);

                // 命中后再飞 8 s：舰应继续沿 +Z 前进并脱离石面（切向滑动保留）。
                float zAtHit = ColShip(rt).Z;
                float distAtHit = SurfaceDist(ColShip(rt), ColRock(rt));
                for (int tick = 0; tick < 240; tick++) rt.Step();
                var ship = ColShip(rt);
                float distAfter = SurfaceDist(ship, ColRock(rt));
                Check("切向速度保留：擦撞后继续前飞", ship.Z > zAtHit + 10f,
                    "z " + zAtHit.ToString("0.0") + " → " + ship.Z.ToString("0.0"));
                Check("擦撞后脱离石面", distAfter > distAtHit + 5f,
                    "dist " + distAtHit.ToString("0.0") + " → " + distAfter.ToString("0.0"));
            }
        }

        // —— 导航避让：主舰/副舰绕开挡路陨石，目标贴石时报告 Blocked ——
        {
            var spec = new BattleStartSpec
            {
                BattleId = new EntityId("battle.navavoid"),
                MissionId = "mission.smoke",
                OriginSystemId = new EntityId("sys.kaila"),
                TargetSystemId = new EntityId("sys.kaila"),
                Allies = new[]
                {
                    new FleetEntry
                    {
                        ShipId = new EntityId("navav.flag"), DefinitionId = new ContentId("ship.test"),
                        Role = StarPawn.Combat.Contracts.SquadRole.Flagship, SquadIndex = 0,
                        Spawn = new SpawnPoint(0f, 0f, 0f, 0f, 0f, 0f),
                        Stats = new ResolvedShipStats(200f, 200f, 30f, 10f, 180f, 220f, 3f, 50f, 2f, 0.9f,
                            0.30f, new ManeuverProfile(2.5f, 20f, 12f, 36f, 80f, 48f, 144f), 1f),
                        InheritedHull01 = 1f
                    },
                    new FleetEntry
                    {
                        ShipId = new EntityId("navav.esc"), DefinitionId = new ContentId("ship.test"),
                        Role = StarPawn.Combat.Contracts.SquadRole.Escort, SquadIndex = 0,
                        Spawn = new SpawnPoint(5f, 0f, 0f, 0f, 0f, 0f),
                        Stats = new ResolvedShipStats(200f, 200f, 30f, 10f, 180f, 220f, 3f, 50f, 2f, 0.9f,
                            0.30f, new ManeuverProfile(2.5f, 20f, 12f, 36f, 80f, 48f, 144f), 1f),
                        InheritedHull01 = 1f
                    }
                },
                Enemies = new[]
                {
                    new FleetEntry
                    {
                        ShipId = new EntityId("navav.enemy"), DefinitionId = new ContentId("ship.test"),
                        Role = StarPawn.Combat.Contracts.SquadRole.Escort, SquadIndex = 1,
                        // 敌舰放到 50000 km 外：敌舰 AI 会全速扑向我方（测试舰限速 20 km/s），
                        // 放近了会在验收窗口内抵达战场开火，污染「全程无撞击」的断言。
                        Spawn = new SpawnPoint(0f, 0f, 50000f, 180f, 0f, 0f),
                        Stats = new ResolvedShipStats(120f, 20f, 30f, 10f, 180f, 220f, 3f, 50f, 2f, 0.9f,
                            0.30f, new ManeuverProfile(2.5f, 20f, 12f, 36f, 80f, 48f, 144f), 1f),
                        InheritedHull01 = 1f
                    }
                },
                Objective = new BattleObjective { Kind = "Survive", TimeLimitSeconds = 3600f },
                RandomSeed = 20261130, FixedStep = 1f / 30f
            };

            var rt = new CombatRuntime();
            rt.Initialize(spec);
            // Q7：护航舰不再独立避障，主舰避障时把编队包络算进去。
            // 这里只放一块挡主舰航线的石头，验证主舰绕行后护航舰随槽位安全通过。
            rt.PlaceObstacle(0f, 0f, 100f, 8f);

            ShipSnapshot AvoidFlag()
            {
                var s = rt.ReadSnapshot();
                foreach (var sh in s.Ships)
                    if (sh.IsAlly && sh.Role == StarPawn.Combat.Contracts.SquadRole.Flagship) return sh;
                return null;
            }
            ShipSnapshot AvoidEsc()
            {
                var s = rt.ReadSnapshot();
                foreach (var sh in s.Ships)
                    if (sh.IsAlly && sh.Role == StarPawn.Combat.Contracts.SquadRole.Escort) return sh;
                return null;
            }

            var navOk = rt.Submit(new SquadNavigationCommand
            { SquadIndex = 0, TargetX = 0f, TargetY = 0f, TargetZ = 200f });
            Check("带陨石场景导航命令接受", navOk.Success, navOk.Error.Code);

            float minFlagRock = float.MaxValue;   // 主舰到石 1 表面（含舰半径）的最小距离
            float minEscRock = float.MaxValue;    // 副舰到石 2 表面的最小距离
            bool anyoneHit = false;
            bool arrived = false;
            bool escSettled = false;
            // 一条循环跑到底：副舰的绕行往往发生在主舰到达之后，
            // 距离与血量追踪必须覆盖到副舰真正回到编队保持点为止。
            // 注意收敛判据必须在主舰到达**之后**核对——副舰出生点就是初始编队点，
            // 开局即满足「保持中」，不能拿来当收敛证据。
            for (int tick = 0; tick < 24000 && !escSettled; tick++)
            {
                rt.Step();
                var snap = rt.ReadSnapshot();
                var flag = AvoidFlag();
                var esc = AvoidEsc();
                if (snap.Obstacles != null && snap.Obstacles.Length >= 1)
                {
                    float d1 = Dist(flag, snap.Obstacles[0]) - snap.Obstacles[0].RadiusKm - 0.30f;
                    float d2 = Dist(esc, snap.Obstacles[0]) - snap.Obstacles[0].RadiusKm - 0.30f;
                    if (d1 < minFlagRock) minFlagRock = d1;
                    if (d2 < minEscRock) minEscRock = d2;
                }
                float flagHp = flag.Health01, escHp = esc.Health01;
                if (flagHp < 1f || escHp < 1f) anyoneHit = true;
                if (flag.NavEndReason == NavEndReason.Arrived) arrived = true;
                Vec3 expectedHold = new Vec3(flag.X, flag.Y, flag.Z) +
                    Quat.FromEulerDeg(flag.Yaw, flag.Pitch, flag.Roll).Rotate(new Vec3(5f, 0f, 0f));
                float escErrFinal = Vec3.Distance(new Vec3(esc.X, esc.Y, esc.Z), expectedHold);
                if (arrived && escErrFinal <= 3f && esc.NavStage == NavStage.Arrived)
                    escSettled = true;
            }
            float Dist(ShipSnapshot s, ObstacleSnapshot o)
            {
                float dx = s.X - o.X, dy = s.Y - o.Y, dz = s.Z - o.Z;
                return (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
            }

            Check("主舰绕过挡路陨石到达目标", arrived,
                "endReason=" + AvoidFlag().NavEndReason);
            Check("避让全程无撞击", !anyoneHit);
            Check("主舰最小离石距离达到安全余量", minFlagRock >= 1.0f,
                "min=" + minFlagRock.ToString("0.0") + " km");
            Check("副舰最小离石距离达到安全余量", minEscRock >= 1.0f,
                "min=" + minEscRock.ToString("0.0") + " km");

            // 副舰绕行结束后恢复编队保持。主舰已停在 (0,0,200)，hold 点 = (30,0,200)。
            var flagEnd = AvoidFlag();
            var escEnd = AvoidEsc();
            Vec3 finalHold = new Vec3(flagEnd.X, flagEnd.Y, flagEnd.Z) +
                Quat.FromEulerDeg(flagEnd.Yaw, flagEnd.Pitch, flagEnd.Roll).Rotate(new Vec3(5f, 0f, 0f));
            float escHoldErr = Vec3.Distance(new Vec3(escEnd.X, escEnd.Y, escEnd.Z), finalHold);
            Check("副舰绕行后恢复编队保持", escSettled && escHoldErr <= 3f,
                "settled=" + escSettled + " err=" + escHoldErr.ToString("0.0") + " km stage=" + escEnd.NavStage +
                " blocked=" + escEnd.NavBlocked + " flagV=" + flagEnd.Speed + " escV=" + escEnd.Speed);
        }

        // —— 导航受阻反馈：目标贴石/在石内时，减速等待并置 Blocked，全程不穿入 ——
        {
            var spec = new BattleStartSpec
            {
                BattleId = new EntityId("battle.navblock"),
                MissionId = "mission.smoke",
                OriginSystemId = new EntityId("sys.kaila"),
                TargetSystemId = new EntityId("sys.kaila"),
                Allies = new[]
                {
                    new FleetEntry
                    {
                        ShipId = new EntityId("navblk.flag"), DefinitionId = new ContentId("ship.test"),
                        Role = StarPawn.Combat.Contracts.SquadRole.Flagship, SquadIndex = 0,
                        Spawn = new SpawnPoint(0f, 0f, 0f, 0f, 0f, 0f),
                        Stats = new ResolvedShipStats(200f, 200f, 30f, 10f, 180f, 220f, 3f, 50f, 2f, 0.9f,
                            0.30f, new ManeuverProfile(2.5f, 20f, 12f, 36f, 80f, 48f, 144f), 1f),
                        InheritedHull01 = 1f
                    }
                },
                Enemies = new[]
                {
                    new FleetEntry
                    {
                        ShipId = new EntityId("navblk.enemy"), DefinitionId = new ContentId("ship.test"),
                        Role = StarPawn.Combat.Contracts.SquadRole.Escort, SquadIndex = 1,
                        Spawn = new SpawnPoint(0f, 0f, 5000f, 180f, 0f, 0f),
                        Stats = new ResolvedShipStats(120f, 20f, 30f, 10f, 180f, 220f, 3f, 50f, 2f, 0.9f,
                            0.30f, new ManeuverProfile(2.5f, 20f, 12f, 36f, 80f, 48f, 144f), 1f),
                        InheritedHull01 = 1f
                    }
                },
                Objective = new BattleObjective { Kind = "Survive", TimeLimitSeconds = 3600f },
                RandomSeed = 20261130, FixedStep = 1f / 30f
            };

            var rt = new CombatRuntime();
            rt.Initialize(spec);
            rt.PlaceObstacle(0f, 0f, 100f, 8f);
            rt.Submit(new SquadNavigationCommand
            { SquadIndex = 0, TargetX = 0f, TargetY = 0f, TargetZ = 100f }); // 目标 = 石心

            bool sawBlocked = false;
            float minSurface = float.MaxValue;
            for (int tick = 0; tick < 6000; tick++)
            {
                rt.Step();
                var snap = rt.ReadSnapshot();
                var flag = snap.Ships[0];
                if (flag.NavBlocked && flag.NavStage == NavStage.Blocked) sawBlocked = true;
                var rock = snap.Obstacles[0];
                float dx = flag.X - rock.X, dy = flag.Y - rock.Y, dz = flag.Z - rock.Z;
                float d = (float)Math.Sqrt(dx * dx + dy * dy + dz * dz) - rock.RadiusKm - 0.30f;
                if (d < minSurface) minSurface = d;
            }
            Check("目标贴石时报告受阻（Blocked）", sawBlocked);
            Check("受阻等待全程不穿入陨石", minSurface >= -0.05f,
                "minSurface=" + minSurface.ToString("0.000") + " km");
        }

        // 默认应用入口与地图交互基础，覆盖角色/编队解耦和固定任务区域。
        {
            var facade = GameBootstrap.Create(demoSquads: true);
            var spec = facade.LaunchBattle(new[] { new EntityId("enemy.map.integration") });
            var snapshot = facade.ReadBattleSnapshot();
            bool complete = true;
            for (int squad = 0; squad < 4; squad++)
            {
                int flagships = 0, escorts = 0;
                foreach (var ship in snapshot.Ships)
                    if (ship.IsAlly && ship.SquadIndex == squad)
                    {
                        if (ship.Role == StarPawn.Combat.Contracts.SquadRole.Flagship) flagships++;
                        else escorts++;
                    }
                complete &= flagships == 1 && escorts == 5;
            }
            Check("Unity 演示四队均有主舰和副舰", complete);
            var fleet = new StarPawn.Fleet.Domain.FakeFleetService(true);
            fleet.RestoreState(fleet.CaptureState());
            Check("持久舰队快照保留分队归属", fleet.Read().Ships[6].SquadIndex == 3);
            var data = new StarPawn.Presentation.TacticalMapData();
            data.Reset(snapshot);
            Check("地图使用固定战场中心与半径", data.OriginKm.Z == 325f && data.DisplayRadiusKm == 875f);
            var nav = facade.SubmitCombatCommand(new SquadNavigationCommand
                { SquadIndex = 3, TargetX = 0f, TargetY = 0f, TargetZ = 1000f });
            Check("导航使用地图同一任务区域而非旧 400km", nav.Success);
            var outside = facade.SubmitCombatCommand(new SquadNavigationCommand
                { SquadIndex = 3, TargetZ = 10000f });
            Check("导航拒绝战场范围外目标", !outside.Success);

            var input = new StarPawn.Presentation.BattleInputController();
            var hidden = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            typeof(StarPawn.Presentation.BattleInputController).GetField("_facade", hidden).SetValue(input, facade);
            input.SelectSquad(3);
            Check("选择分队立即绑定新主舰", input.CurrentSquadIndex == 3 && input.HasPlayer &&
                input.PlayerShipId == new EntityId("ship.flag.demo.3"));
            input.SelectSquad(8);
            Check("无效分队保留当前视角目标", input.CurrentSquadIndex == 3);

            var selection = new StarPawn.Presentation.TacticalMapSelection();
            bool began = selection.Begin(new Vec3(0f, 0f, -30f), Vec3.Forward, Vec3.Zero, 10f);
            bool picked = selection.ClosestPoint(new Vec3(-30f, 0f, 3f), new Vec3(1f, 0f, 0f), out var point);
            Check("两视角红线定位目标", began && picked && Vec3.Distance(point, new Vec3(0f, 0f, 3f)) < 1e-4f);
            Check("平行第二射线拒绝不稳定定位", !selection.ClosestPoint(new Vec3(1f, 0f, -30f), Vec3.Forward, out point));
            Check("第一射线不穿过战场时拒绝选点", !selection.Begin(new Vec3(20f, 0f, -30f), Vec3.Forward, Vec3.Zero, 10f));
        }

        // 避让回归：接近限速、多障碍候选路径、惯性威胁优先及执行中重检。
        {
            var hidden = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
            var safe = typeof(NavigationSystem).GetMethod("SafeSpeed", hidden);
            var plan = typeof(NavigationSystem).GetMethod("TryPlanWaypoint", hidden);
            var resolve = typeof(NavigationSystem).GetMethod("ResolveAvoidance", hidden);
            ShipCatalog.Builtin.TryGet("ship.a_patrol", out var stats);
            var ship = new CombatShip { Id = new EntityId("avoid.regression"), Stats = stats,
                Hull = stats.MaxHull, Pos = Vec3.Zero, Attitude = Quat.Identity,
                Velocity = new Vec3(0f, 0f, 2f) };
            float Cap() => (float)safe.Invoke(null, new object[] { ship, new Vec3(0f, 0f, 100f), 10f, 0.25f });
            Check("逼近陨石时产生有限安全航速", Math.Abs(Cap() - (float)Math.Sqrt(45f)) < 1e-4f);
            ship.Velocity = new Vec3(0f, 0f, -2f);
            Check("远离陨石不施加接近限速", Cap() == float.MaxValue);
            ship.Velocity = new Vec3(2f, 0f, 0f);
            Check("切向运动不施加接近限速", Cap() == float.MaxValue);

            var world = new CombatWorld();
            var rock = new Obstacle { Id = new EntityId("avoid.primary"), Pos = new Vec3(0f, 0f, 100f),
                RadiusKm = 8f, Hull = 100f, InitialHull = 100f };
            world.Rocks.Add(rock);
            Vec3 goal = new Vec3(0f, 0f, 200f);
            object[] candidate = { world, ship.Pos, rock, goal, 1, ship.RadiusKm, Vec3.Zero };
            bool firstPlan = (bool)plan.Invoke(null, candidate);
            Vec3 oldWaypoint = (Vec3)candidate[6];
            var second = new Obstacle { Id = new EntityId("avoid.secondary"), Pos = oldWaypoint * 0.5f,
                RadiusKm = 3f, Hull = 100f, InitialHull = 100f };
            world.Rocks.Add(second);
            bool blockedPlan = (bool)plan.Invoke(null, candidate);
            candidate[4] = -1;
            bool otherPlan = (bool)plan.Invoke(null, candidate);
            Check("候选航点拒绝穿越另一陨石的路径", firstPlan && !blockedPlan);
            Check("另一绕行侧安全时仍可规划", otherPlan);

            ship.Velocity = Vec3.Zero;
            ship.NavAvoidActive = true;
            ship.NavAvoidWaypointKm = oldWaypoint;
            ship.NavAvoidObstacleId = rock.Id;
            object[] activeArgs = { world, ship, goal, 0.4f, 0f, false };
            Vec3 activeGoal = (Vec3)resolve.Invoke(null, activeArgs);
            bool blocked = (bool)activeArgs[5];
            bool safePath = true;
            foreach (var obstacle in world.Rocks)
                safePath &= !SimGeometry.SegmentSphere(ship.Pos - obstacle.Pos, activeGoal - obstacle.Pos,
                    obstacle.RadiusKm + ship.RadiusKm + NavigationSystem.WaypointPathMarginKm, out _);
            Check("执行中航点被新障碍阻断时重规划或等待", blocked || safePath);
            Check("执行中不继续盲追已失效航点", blocked || Vec3.Distance(activeGoal, oldWaypoint) > 1f);

            var priorities = new CombatWorld();
            var imminent = new Obstacle { Id = new EntityId("avoid.imminent"), Pos = new Vec3(0f, 0f, 20f),
                RadiusKm = 2f, Hull = 100f, InitialHull = 100f };
            var distant = new Obstacle { Id = new EntityId("avoid.distant"), Pos = new Vec3(100f, 0f, 0f),
                RadiusKm = 2f, Hull = 100f, InitialHull = 100f };
            priorities.Rocks.Add(imminent);
            priorities.Rocks.Add(distant);
            ship.Velocity = new Vec3(0f, 0f, 2f);
            ship.NavAvoidActive = false;
            object[] priorityArgs = { priorities, ship, new Vec3(1000f, 0f, 0f), 0.4f, 0f, false };
            resolve.Invoke(null, priorityArgs);
            Check("较远路线威胁不会覆盖惯性轨迹的临近威胁", ship.NavAvoidActive &&
                ship.NavAvoidObstacleId == imminent.Id);
            ship.NavAvoidObstacleId = distant.Id;
            ship.NavAvoidWaypointKm = new Vec3(120f, 0f, 15f);
            resolve.Invoke(null, priorityArgs);
            Check("已有绕行任务也优先处理新增惯性威胁", ship.NavAvoidObstacleId == imminent.Id ||
                (bool)priorityArgs[5]);
        }

    }

    // === 8. 舰队排布、表现层尺寸/动画、护航距离与运动学护航舰 ===
    private static void TestFleetAndEscort()
    {
        // 护航数量与紧凑环形部署，以及瞄准镜的真实投影倍率。
        {
            // 0 号分队走 Fleet 分组排布（主舰共动坐标系）；其余分队仍按原等角环兜底。
            foreach (int count in new[] { 3, 5, 8 })
            {
                var facade = GameBootstrap.Create(demoSquads: true, escortCount: count);
                facade.LaunchBattle(new[] { new EntityId("enemy.ring") });
                var ships = facade.ReadBattleSnapshot().Ships;
                var expected = new StarPawn.Fleet.Domain.FakeFleetService(true, count).Read().Fleet;
                var expectedOffsets = expected.ComputeEscortOffsets();
                bool formation = true;
                for (int squad = 0; squad < 4; squad++)
                {
                    ShipSnapshot flag = null;
                    var offsets = new List<Vec3>();
                    foreach (var ship in ships)
                        if (ship.IsAlly && ship.SquadIndex == squad &&
                            ship.Role == StarPawn.Combat.Contracts.SquadRole.Flagship) flag = ship;
                    foreach (var ship in ships)
                        if (ship.IsAlly && ship.SquadIndex == squad &&
                            ship.Role == StarPawn.Combat.Contracts.SquadRole.Escort)
                            offsets.Add(new Vec3(ship.X - flag.X, ship.Y - flag.Y, ship.Z - flag.Z));
                    formation &= offsets.Count == count;
                    Vec3 centerXY = Vec3.Zero;
                    foreach (var offset in offsets)
                    {
                        formation &= Math.Abs((float)Math.Sqrt(offset.X * offset.X + offset.Y * offset.Y) - 5f) < 1e-3f;
                        centerXY += offset;
                    }
                    formation &= Math.Abs(centerXY.X) < 1e-3f && Math.Abs(centerXY.Y) < 1e-3f;
                    if (squad == 0)
                    {
                        for (int i = 0; i < offsets.Count; i++)
                            formation &= Vec3.Distance(offsets[i],
                                new Vec3(expectedOffsets[i].X, expectedOffsets[i].Y, expectedOffsets[i].Z)) < 1e-3f;
                    }
                    else
                    {
                        foreach (var offset in offsets) formation &= Math.Abs(offset.Z) < 1e-3f;
                    }
                }
                Check("护航数量和分组站位 " + count, formation);
            }
            bool invalidCount = false;
            try { new StarPawn.Fleet.Domain.FakeFleetService(true, 16); }
            catch (ArgumentOutOfRangeException) { invalidCount = true; }
            Check("护航数量配置拒绝超过 15 艘", invalidCount);
            bool opticalZoom = true;
            foreach (float zoom in new[] { 5f, 10f, 20f })
            {
                float fov = StarPawn.Presentation.BattleSceneController.ScopeFieldOfView(zoom);
                double actual = Math.Tan(Math.PI / 6.0) / Math.Tan(fov * Math.PI / 360.0);
                opticalZoom &= Math.Abs(actual - zoom) < 1e-4;
            }
            Check("瞄准镜投影倍率为真实 5 至 20 倍", opticalZoom);
        }

        {
            ShipCatalog.Builtin.TryGet("ship.g_cruiser", out var stats);
            var world = new CombatWorld { Spec = new BattleStartSpec { FixedStep = 1f / 30f } };
            var flag = new CombatShip { Id = new EntityId("ring.axis.flag"), IsAlly = true,
                Role = StarPawn.Combat.Contracts.SquadRole.Flagship, Stats = stats, Hull = stats.MaxHull,
                Attitude = Quat.FromEulerDeg(45f, 0f, 0f) };
            var escort = new CombatShip { Id = new EntityId("ring.axis.escort"), IsAlly = true,
                Role = StarPawn.Combat.Contracts.SquadRole.Escort, Stats = stats, Hull = stats.MaxHull,
                Pos = flag.Attitude.Rotate(new Vec3(4.5f, 0f, 0f)), Attitude = Quat.Identity };
            world.Ships.Add(flag); world.Ships.Add(escort);
            NavigationSystem.CaptureFormation(world);
            Check("编队槽位按主舰局部坐标捕获", Vec3.Distance(escort.NavFormationOffsetKm,
                new Vec3(4.5f, 0f, 0f)) < 1e-4f);
            flag.Attitude = Quat.FromEulerDeg(90f, 20f, 30f);
            NavigationSystem.Step(world, world.Dt);
            Vec3 desired = escort.NavTargetKm - flag.Pos;
            Check("主舰转向滚转后护航目标仍垂直推力轴", Math.Abs(Vec3.Dot(desired, flag.Forward)) < 1e-4f &&
                Vec3.Distance(desired, flag.Attitude.Rotate(new Vec3(4.5f, 0f, 0f))) < 1e-4f);

            var pick = typeof(StarPawn.Presentation.BattleInputController).GetMethod("PickShipAtReticle",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            var friendly = new ShipSnapshot { ShipId = new EntityId("reticle.escort"), IsAlive = true,
                IsAlly = true, Z = 10f };
            var enemy = new ShipSnapshot { ShipId = new EntityId("reticle.enemy"), IsAlive = true, Z = 100f };
            var snap = new BattleSnapshot { Ships = new[] { friendly, enemy } };
            var chosen = (ShipSnapshot)pick.Invoke(null, new object[] { new UnityEngine.Camera(), snap });
            Check("准星越过近处护航舰选择敌舰", chosen == enemy);
            snap.Ships = new[] { friendly };
            Check("仅有友军时准星不吸附舰体", pick.Invoke(null, new object[] { new UnityEngine.Camera(), snap }) == null);
            var controller = new StarPawn.Presentation.BattleSceneController();
            var fields = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            var hiddenShips = (List<StarPawn.Presentation.ShipView>)typeof(StarPawn.Presentation.BattleSceneController)
                .GetField("_hiddenShips", fields).GetValue(controller);
            var ownView = new StarPawn.Presentation.ShipView();
            var escortView = new StarPawn.Presentation.ShipView();
            ownView.SetScopeHidden(true); escortView.SetScopeHidden(true);
            hiddenShips.Add(ownView); hiddenShips.Add(escortView);
            typeof(StarPawn.Presentation.BattleSceneController).GetMethod("RestoreScopeShip", fields).Invoke(controller, null);
            var hiddenFlag = typeof(StarPawn.Presentation.ShipView).GetField("_scopeHidden", fields);
            Check("退出瞄准镜恢复主舰和护航模型的隐藏状态", hiddenShips.Count == 0 &&
                !(bool)hiddenFlag.GetValue(ownView) && !(bool)hiddenFlag.GetValue(escortView));
        }

        // 真实舰船参数、紧凑编队和手动操舵入口：无需导航命令也必须持续跟随。
        {
            var facade = GameBootstrap.Create(demoSquads: true, escortCount: 5);
            var spec = facade.LaunchBattle(new[] { new EntityId("enemy.manual.follow") });
            spec.BattlefieldLayout = "empty_space";
            spec.Enemies[0].Spawn = new SpawnPoint(0f, 0f, 50000f, 180f, 0f, 0f);
            spec.Objective = new BattleObjective { Kind = "Survive", TimeLimitSeconds = 1000f };
            var runtime = new CombatRuntime();
            runtime.Initialize(spec);
            var initial = runtime.ReadSnapshot();
            var slots = new Dictionary<EntityId, Vec3>();
            var initialFlag = initial.Ships[0];
            foreach (var ship in initial.Ships)
                if (ship.IsAlly && ship.SquadIndex == 0 && ship.Role == StarPawn.Combat.Contracts.SquadRole.Escort)
                    slots[ship.ShipId] = new Vec3(ship.X - initialFlag.X, ship.Y - initialFlag.Y, ship.Z - initialFlag.Z);
            bool earlyFollowing = true;
            for (int tick = 0; tick < 2400; tick++)
            {
                runtime.Submit(new HelmCommand { ShipId = initialFlag.ShipId,
                    Thrust = tick < 600 ? 1f : 0f, Yaw = tick >= 600 && tick < 900 ? 0.2f : 0f });
                runtime.Step();
                if (tick == 29)
                    foreach (var ship in runtime.ReadSnapshot().Ships)
                        if (slots.ContainsKey(ship.ShipId)) earlyFollowing &= ship.Vz > 0.05f;
            }
            var final = runtime.ReadSnapshot();
            ShipSnapshot flag = null;
            foreach (var ship in final.Ships) if (ship.ShipId == initialFlag.ShipId) flag = ship;
            float maxError = 0f, maxRelativeSpeed = 0f;
            foreach (var ship in final.Ships)
            {
                if (!slots.TryGetValue(ship.ShipId, out Vec3 localSlot)) continue;
                Vec3 expected = new Vec3(flag.X, flag.Y, flag.Z) +
                    Quat.FromEulerDeg(flag.Yaw, flag.Pitch, flag.Roll).Rotate(localSlot);
                maxError = Math.Max(maxError, Vec3.Distance(new Vec3(ship.X, ship.Y, ship.Z), expected));
                maxRelativeSpeed = Math.Max(maxRelativeSpeed, Vec3.Distance(new Vec3(ship.Vx, ship.Vy, ship.Vz),
                    new Vec3(flag.Vx, flag.Vy, flag.Vz)));
            }
            Check("手动起步一秒内护航舰开始跟随", earlyFollowing);
            Check("手动加速转向后五艘护航舰持续跟随", maxError < 3f && maxRelativeSpeed < 0.4f,
                "最大槽位误差=" + maxError + " 相对速度=" + maxRelativeSpeed);
            Check("手动跟随不需要开启主舰导航", !flag.HasNavTarget);
        }

        // Fleet 数据类型：主舰 + 护航舰的整体，位置排布、击沉传播、副炮自动开火。
        {
            var e1 = new EntityId("fleet.test.esc.1");
            var e2 = new EntityId("fleet.test.esc.2");
            var e3 = new EntityId("fleet.test.esc.3");
            var fleet = new FleetModel(new EntityId("fleet.test"), new EntityId("fleet.test.flag"),
                new[] { e1, e2, e3 }, 4.5f, true);
            Check("Fleet 记录主舰与护航舰数量", fleet.FlagshipId == new EntityId("fleet.test.flag") &&
                fleet.EscortCount == 3 && fleet.IsActive && fleet.IsLaunchable);
            var offsets = fleet.ComputeEscortOffsets();
            bool evenlySpaced = offsets.Length == 3;
            float sx = 0f, sy = 0f;
            for (int i = 0; i < offsets.Length; i++)
            {
                evenlySpaced &= Math.Abs((float)Math.Sqrt(offsets[i].X * offsets[i].X + offsets[i].Y * offsets[i].Y) - 4.5f) < 1e-4f;
                evenlySpaced &= Math.Abs(offsets[i].Z) < 1e-6f;
                sx += offsets[i].X; sy += offsets[i].Y;
            }
            Check("Fleet 按数量等角排布护航舰且都在推力轴横截面", evenlySpaced &&
                Math.Abs(sx) < 1e-4f && Math.Abs(sy) < 1e-4f);
            FleetSlotOffset single;
            Check("Fleet 可按护航舰 ID 取槽位并识别非护航舰",
                fleet.TryGetEscortOffset(e2, out single) && !fleet.TryGetEscortOffset(new EntityId("fleet.test.other"), out _));

            var ids15 = new List<EntityId>();
            for (int i = 0; i < 15; i++) ids15.Add(new EntityId("fleet.group." + i));
            var big = new FleetModel(new EntityId("fleet.groups"), new EntityId("fleet.groups.flag"), ids15);
            var sizes15 = big.ComputeEscortGroupSizes();
            Check("15 艘分成 5+5+5 三组", sizes15.Length == 3 &&
                sizes15[0] == 5 && sizes15[1] == 5 && sizes15[2] == 5);
            var offs15 = big.ComputeEscortOffsets();
            bool stations15 = true;
            for (int i = 0; i < 15; i++)
            {
                float expectedZ = -2.025f + (i / 5) * 2.025f;
                stations15 &= Math.Abs(offs15[i].Z - expectedZ) < 1e-4f;
                stations15 &= Math.Abs((float)Math.Sqrt(offs15[i].X * offs15[i].X + offs15[i].Y * offs15[i].Y) - 5f) < 1e-4f;
            }
            Check("三组落在主舰主轴 1/4、1/2、3/4 处且组内成环", stations15);
            var six = new FleetModel(new EntityId("fleet.six"), new EntityId("fleet.six.flag"), ids15.GetRange(0, 6));
            var sizes6 = six.ComputeEscortGroupSizes();
            var offs6 = six.ComputeEscortOffsets();
            Check("6 艘分成 3+3 两组", sizes6.Length == 2 && sizes6[0] == 3 && sizes6[1] == 3 &&
                Math.Abs(offs6[0].Z + 1.35f) < 1e-4f && Math.Abs(offs6[3].Z - 1.35f) < 1e-4f);
            var seven = new FleetModel(new EntityId("fleet.seven"), new EntityId("fleet.seven.flag"), ids15.GetRange(0, 7));
            var sizes7 = seven.ComputeEscortGroupSizes();
            Check("7 艘分成 4+3 两组（规模降序）", sizes7.Length == 2 && sizes7[0] == 4 && sizes7[1] == 3);
            var one = new FleetModel(new EntityId("fleet.one"), new EntityId("fleet.one.flag"), ids15.GetRange(0, 1));
            var two = new FleetModel(new EntityId("fleet.two"), new EntityId("fleet.two.flag"), ids15.GetRange(0, 2));
            var off1 = one.ComputeEscortOffsets();
            var off2 = two.ComputeEscortOffsets();
            Check("1 艘在正后方、2 艘在左右两侧",
                Math.Abs(off1[0].X) < 1e-6f && Math.Abs(off1[0].Y) < 1e-6f && Math.Abs(off1[0].Z + 5f) < 1e-6f &&
                Math.Abs(off2[0].X + 5f) < 1e-6f && Math.Abs(off2[1].X - 5f) < 1e-6f &&
                Math.Abs(off2[0].Z) < 1e-6f && Math.Abs(off2[1].Z) < 1e-6f);
            var tooMany = new List<EntityId>(ids15) { new EntityId("fleet.extra") };
            bool maxRejected = false;
            try { new FleetModel(new EntityId("fleet.too-many"), new EntityId("fleet.too-many.flag"), tooMany); }
            catch (ArgumentOutOfRangeException) { maxRejected = true; }
            Check("护航舰数量超过 15 被拒绝", maxRejected);

            // 局部优先调度：不空组只动组内；空组才整组搬家。
            var planFleet = new FleetModel(new EntityId("fleet.plan"), new EntityId("fleet.plan.flag"), ids15);
            var group1Ids = planFleet.Groups[0].MemberIds();
            var group2Ids = planFleet.Groups[1].MemberIds();
            var group3Ids = planFleet.Groups[2].MemberIds();
            var removedPlan = planFleet.RemoveEscort(group2Ids[0]);
            bool intraOnly = removedPlan.Success &&
                Array.TrueForAll(removedPlan.Moves, m => m.Kind == EscortMoveKind.IntraGroup && m.GroupIndex == 2);
            foreach (var id in group1Ids)
            {
                FleetSlotOffset now;
                FleetSlotOffset was;
                planFleet.TryGetEscortOffset(id, out now);
                big.TryGetEscortOffset(id, out was);
                intraOnly &= Math.Abs(now.X - was.X) < 1e-5f && Math.Abs(now.Y - was.Y) < 1e-5f &&
                    Math.Abs(now.Z - was.Z) < 1e-5f;
            }
            foreach (var id in group3Ids)
            {
                FleetSlotOffset now;
                FleetSlotOffset was;
                planFleet.TryGetEscortOffset(id, out now);
                big.TryGetEscortOffset(id, out was);
                intraOnly &= Math.Abs(now.X - was.X) < 1e-5f && Math.Abs(now.Y - was.Y) < 1e-5f &&
                    Math.Abs(now.Z - was.Z) < 1e-5f;
            }
            Check("未空组只触发组内调度、其它组不动", intraOnly && removedPlan.Moves.Length <= 4);
            Check("组内重新均分保留至少一艘原角度", removedPlan.Moves.Length <= 3);
            Check("组内减员后组身份与纵向站位不变", planFleet.Groups.Count == 3 &&
                planFleet.Groups[1].Index == 2 && Math.Abs(planFleet.Groups[1].StationZ) < 1e-5f &&
                planFleet.Groups[0].Count == 5 && planFleet.Groups[1].Count == 4 && planFleet.Groups[2].Count == 5);

            EscortReassignment relocation = null;
            foreach (var id in group1Ids) relocation = planFleet.RemoveEscort(id);
            bool wholeGroupMove = relocation.Success && relocation.Moves.Length == 9 &&
                Array.TrueForAll(relocation.Moves, m => m.Kind == EscortMoveKind.GroupRelocation);
            foreach (var move in relocation.Moves)
                wholeGroupMove &= Math.Abs(move.To.Z) < 1.36f && Math.Abs(move.To.Z) > 1.34f;
            Check("组被打空后剩余组整体搬到新站位", wholeGroupMove);
            Check("空组移除后组身份保持且只剩两组", planFleet.Groups.Count == 2 &&
                planFleet.Groups[0].Index == 2 && planFleet.Groups[1].Index == 3);
            Check("护航舰自动开火默认开启且只认在册护航舰", fleet.ShouldEscortAutoFire(e1) &&
                !fleet.ShouldEscortAutoFire(new EntityId("fleet.test.other")));

            var removed = fleet.RemoveEscort(e1);
            Check("护航舰被摧毁后舰队数量减少且槽位重排", removed.Success && fleet.EscortCount == 2 &&
                !fleet.ShouldEscortAutoFire(e1) && fleet.ComputeEscortOffsets().Length == 2);
            Check("移除不存在的护航舰返回错误码", !fleet.RemoveEscort(e1).Success &&
                fleet.RemoveEscort(e1).Error.Code == "ESCORT_NOT_FOUND");
            fleet.DestroyFlagship();
            Check("主舰被摧毁终结整支舰队", !fleet.IsActive && !fleet.IsLaunchable &&
                !fleet.ShouldEscortAutoFire(e2) && !fleet.ShouldEscortAutoFire(e3));

            var service = new StarPawn.Fleet.Domain.FakeFleetService(demoSquads: true, escortCount: 5);
            var read = service.Read();
            Check("舰队服务向快照暴露 Fleet", read.Fleet != null &&
                read.Fleet.FlagshipId == new EntityId("ship.flag.001") && read.Fleet.EscortCount == 5);
            service.ApplyBattleDamage(new[]
            {
                new ShipDamageReport { ShipId = new EntityId("ship.esc.ring.0.1"), IsLost = true, HullAfter01 = 0f }
            });
            Check("战后回写护航舰损失会更新舰队数量", service.Read().Fleet.EscortCount == 4);
            service.SetEscortAutoFire(false);
            Check("舰队服务可关闭护航舰自动开火", !service.Read().Fleet.EscortAutoFireEnabled);
            var checkpoint = service.CaptureState();
            service.ApplyBattleDamage(new[]
            {
                new ShipDamageReport { ShipId = new EntityId("ship.flag.001"), IsLost = true, HullAfter01 = 0f }
            });
            Check("主舰损失使舰队失效", !service.Read().Fleet.IsActive);
            service.RestoreState(checkpoint);
            Check("检查点回滚恢复舰队有效状态", service.Read().Fleet.IsActive);

            StarPawn.Combat.Content.ShipCatalog.Builtin.TryGet("ship.g_cruiser", out var fleetStats);
            var autoWorld = new CombatWorld { Spec = new BattleStartSpec { FixedStep = 1f / 30f } };
            var autoEscort = new CombatShip { Id = new EntityId("fleet.auto.escort"), IsAlly = true,
                Role = CombatSquadRole.Escort, AutoFire = true, Stats = fleetStats,
                Hull = fleetStats.MaxHull, Pos = Vec3.Zero };
            var autoEnemy = new CombatShip { Id = new EntityId("fleet.auto.enemy"), IsAlly = false,
                Stats = fleetStats, Hull = fleetStats.MaxHull, Pos = new Vec3(100f, 0f, 0f) };
            autoWorld.Ships.Add(autoEscort); autoWorld.Ships.Add(autoEnemy);
            DetectionSystem.Seed(autoWorld);
            DetectionSystem.Step(autoWorld);
            EscortAutoFireSystem.Step(autoWorld);
            Check("护航舰自动开火产出瞄准与开火请求", autoEscort.HasAim && autoEscort.FireRequested);
            autoEscort.FireRequested = false;
            autoEscort.Hull = 0f;
            EscortAutoFireSystem.Step(autoWorld);
            Check("护航舰被击沉后不再自动开火", !autoEscort.FireRequested);
            var flagWorld = new CombatWorld { Spec = new BattleStartSpec { FixedStep = 1f / 30f } };
            var flagAuto = new CombatShip { Id = new EntityId("fleet.auto.flag"), IsAlly = true,
                Role = CombatSquadRole.Flagship, AutoFire = true, Stats = fleetStats,
                Hull = fleetStats.MaxHull, Pos = Vec3.Zero };
            flagWorld.Ships.Add(flagAuto); flagWorld.Ships.Add(autoEnemy);
            DetectionSystem.Seed(flagWorld);
            DetectionSystem.Step(flagWorld);
            EscortAutoFireSystem.Step(flagWorld);
            Check("主舰永远不自动开火", !flagAuto.FireRequested);
        }

        // 主舰细长长方体 + 护航舰换位过渡动画 + 战斗侧槽位命令。
        {
            Check("主舰灰盒是 1.8×1.6×8.1 细长长方体，护航舰为 1/5",
                Math.Abs(StarPawn.Presentation.ShipView.FlagshipBodyScale.x - 1.8f) < 1e-5f &&
                Math.Abs(StarPawn.Presentation.ShipView.FlagshipBodyScale.y - 1.6f) < 1e-5f &&
                Math.Abs(StarPawn.Presentation.ShipView.FlagshipBodyScale.z - 8.1f) < 1e-5f &&
                Math.Abs(StarPawn.Presentation.ShipView.EscortBodyScale.z - 8.1f * 0.2f) < 1e-5f);

            var cameraController = new StarPawn.Presentation.BattleSceneController();
            var camField = typeof(StarPawn.Presentation.BattleSceneController).GetField("_camDistance",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            Check("战斗相机默认视距缩到 14 km", Math.Abs((float)camField.GetValue(cameraController) - 14f) < 1e-5f);

            var view = new StarPawn.Presentation.ShipView();
            view.BeginSlotTransition(new FleetSlotOffset(4.5f, 0f, 0f),
                new FleetSlotOffset(0f, 4.5f, 0.5f), 2.5f);
            var p0 = view.SampleSlotPath(0f);
            var p25 = view.SampleSlotPath(0.25f);
            var p1 = view.SampleSlotPath(1f);
            Check("换位过渡已启动且首尾对齐起止槽位", view.HasSlotTransition &&
                Math.Abs(p0.x - 4.5f) < 1e-4f && Math.Abs(p1.y - 4.5f) < 1e-4f &&
                Math.Abs(p1.z - 0.5f) < 1e-4f);
            Check("换位过渡是直线平移、无外扩折返", p25.x < p0.x && p25.x > p1.x &&
                p25.y > p0.y && p25.y < p1.y && p25.z > p0.z && p25.z < p1.z &&
                Math.Abs(p25.x - 3.375f) < 1e-4f && Math.Abs(p25.y - 1.125f) < 1e-4f);
            float transitionSeconds = StarPawn.Presentation.ShipView.TransitionSecondsFor(
                new FleetSlotOffset(4.5f, 0f, 0f), new FleetSlotOffset(0f, 4.5f, 0.5f));
            Check("换位时长按距离与固定速度计算并限幅", transitionSeconds > 0.3f && transitionSeconds < 2.5f &&
                transitionSeconds > 1.0f && transitionSeconds < 1.1f);

            StarPawn.Combat.Content.ShipCatalog.Builtin.TryGet("ship.g_cruiser", out var slotStats);
            var slotSpec = new BattleStartSpec
            {
                BattleId = new EntityId("battle.slot"),
                FixedStep = 1f / 30f,
                RandomSeed = 1,
                BattlefieldRadiusKm = 3500f,
                Allies = new[]
                {
                    new FleetEntry
                    {
                        ShipId = new EntityId("fleet.slot.escort"), DefinitionId = new ContentId("ship.g_cruiser"),
                        Role = CombatSquadRole.Escort, SquadIndex = 0, Stats = slotStats,
                        InheritedHull01 = 1f, Spawn = new SpawnPoint(4.5f, 0f, 0f, 0f, 0f, 0f)
                    }
                },
                Enemies = new FleetEntry[0],
                Objective = new BattleObjective { Kind = "DestroyAll" }
            };
            var slotRuntime = new CombatRuntime();
            slotRuntime.Initialize(slotSpec);
            var accepted = slotRuntime.Submit(new EscortSlotCommand
            {
                ShipId = new EntityId("fleet.slot.escort"),
                OffsetX = 0f, OffsetY = 4.5f, OffsetZ = 0.5f, TransitionSeconds = 2.5f
            });
            slotRuntime.Step();
            var worldField = typeof(CombatRuntime).GetField("_w",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            var slotWorld = (CombatWorld)worldField.GetValue(slotRuntime);
            var slotOffset = slotWorld.Ships[0].NavFormationOffsetKm;
            Check("EscortSlotCommand 写入编队保持槽位", accepted.Success &&
                Math.Abs(slotOffset.X) < 1e-5f && Math.Abs(slotOffset.Y - 4.5f) < 1e-5f &&
                Math.Abs(slotOffset.Z - 0.5f) < 1e-5f);
        }

        // 护航距离三档 + 战术地图光标锚点缩放。
        {
            var presets = FleetModel.EscortDistancePresets;
            Check("护航距离档位为 2.5 / 5 / 12 km", presets.Length == 3 &&
                Math.Abs(presets[0] - 2.5f) < 1e-5f && Math.Abs(presets[1] - 5f) < 1e-5f &&
                Math.Abs(presets[2] - 12f) < 1e-5f);

            var distanceIds = new List<EntityId>();
            for (int i = 0; i < 5; i++) distanceIds.Add(new EntityId("fleet.distance.esc." + i));
            var distanceFleet = new FleetModel(new EntityId("fleet.distance"),
                new EntityId("fleet.distance.flag"), distanceIds);
            var beforeStation = distanceFleet.Groups[0].StationZ;
            var resized = distanceFleet.SetEscortDistance(2.5f);
            bool resizedOk = resized.Success && resized.Moves.Length == 5 &&
                Math.Abs(distanceFleet.EscortOrbitRadiusKm - 2.5f) < 1e-5f &&
                Math.Abs(distanceFleet.Groups[0].StationZ - beforeStation) < 1e-6f;
            foreach (var move in resized.Moves)
            {
                resizedOk &= move.Kind == EscortMoveKind.IntraGroup;
                resizedOk &= Math.Abs((float)Math.Sqrt(move.To.X * move.To.X + move.To.Y * move.To.Y) - 2.5f) < 1e-4f;
            }
            Check("护航距离切换只缩放半径、不动组站位", resizedOk);
            Check("非法护航距离被拒绝", !distanceFleet.SetEscortDistance(0f).Success);

            var distanceFacade = GameBootstrap.Create();
            distanceFacade.LaunchBattle(new[] { new EntityId("enemy.distance") });
            var to12 = distanceFacade.CycleEscortDistance();
            var to25 = distanceFacade.CycleEscortDistance();
            var to5 = distanceFacade.CycleEscortDistance();
            Check("C 键每按一次前进一档：默认 5 → 12 → 2.5 → 5", to12.Success && to25.Success && to5.Success &&
                Math.Abs(to12.Moves[0].To.Z + 12f) < 1e-4f &&
                Math.Abs(to25.Moves[0].To.Z + 2.5f) < 1e-4f &&
                Math.Abs(to5.Moves[0].To.Z + 5f) < 1e-4f);

            var anchored = StarPawn.Presentation.TacticalMapView.FocusForAnchor(
                new UnityEngine.Vector3(1f, 0f, 2f),
                new UnityEngine.Vector3(3f, 0f, 4f),
                new UnityEngine.Vector3(2f, 0f, 3f));
            Check("地图缩放锚点补偿保持光标下位置不变",
                Math.Abs(anchored.x - 2f) < 1e-5f && Math.Abs(anchored.z - 3f) < 1e-5f);
        }

        // 护航舰：运动学跟随、无护盾厚血、零推进意图。
        {
            var escortFacade = GameBootstrap.Create(demoSquads: true, escortCount: 3);
            var escortSpec = escortFacade.LaunchBattle(new[] { new EntityId("enemy.escort.profile") });
            escortSpec.Enemies[0].Spawn = new SpawnPoint(0f, 0f, 50000f, 180f, 0f, 0f);
            escortSpec.Objective = new BattleObjective { Kind = "Survive", TimeLimitSeconds = 600f };
            var escortRuntime = new CombatRuntime();
            escortRuntime.Initialize(escortSpec);
            var escortWorldField = typeof(CombatRuntime).GetField("_w",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            var escortWorld = (CombatWorld)escortWorldField.GetValue(escortRuntime);
            CombatShip escortShip = null, flagshipShip = null;
            foreach (var ship in escortWorld.Ships)
            {
                if (!ship.IsAlly) continue;
                if (ship.Role == CombatSquadRole.Escort && escortShip == null) escortShip = ship;
                if (ship.Role == CombatSquadRole.Flagship && flagshipShip == null) flagshipShip = ship;
            }
            StarPawn.Combat.Content.ShipCatalog.Builtin.TryGet("ship.d_destroyer", out var destroyerStats);
            Check("护航舰走运动学跟随且不耗推进电", escortShip != null && escortShip.FormationKinematic &&
                Math.Abs(escortShip.ThrustSetpoint) < 1e-6f);
            Check("护航舰无护盾且结构加厚 2.5 倍", escortShip != null && !escortShip.HasShield &&
                Math.Abs(escortShip.Stats.MaxHull - destroyerStats.MaxHull * ResolvedShipStats.EscortHullMultiplier) < 1e-4f);
            var hit = DamageResolver.ResolveHit(escortWorld, escortShip, new EntityId("enemy.escort.profile"),
                DamageChannel.Kinetic, 100f, Vec3.Forward);
            Check("护航舰受击直接走装甲与结构", Math.Abs(hit.ShieldDr) < 1e-6f &&
                Math.Abs(hit.Absorbed) < 1e-6f && hit.ToHull > 0f);

            // 连续切档后位置严格贴合主舰槽位，不再画圈。用门面自己的仿真推进。
            var initialSnap = escortFacade.ReadBattleSnapshot();
            ShipSnapshot initialFlag = null;
            foreach (var ship in initialSnap.Ships)
                if (ship.IsAlly && ship.Role == CombatSquadRole.Flagship) { initialFlag = ship; break; }
            var initialLocal = new Dictionary<EntityId, Vec3>();
            foreach (var ship in initialSnap.Ships)
                if (ship.IsAlly && ship.Role == CombatSquadRole.Escort)
                {
                    Vec3 offset = new Vec3(ship.X - initialFlag.X, ship.Y - initialFlag.Y, ship.Z - initialFlag.Z);
                    initialLocal[ship.ShipId] = Quat.FromEulerDeg(initialFlag.Yaw, initialFlag.Pitch, initialFlag.Roll)
                        .Conjugate.Rotate(offset);
                }
            for (int i = 0; i < 3; i++) escortFacade.CycleEscortDistance();
            for (int tick = 0; tick < 300; tick++) escortFacade.StepBattle();
            var followSnap = escortFacade.ReadBattleSnapshot();
            ShipSnapshot followFlag = null;
            foreach (var ship in followSnap.Ships)
                if (ship.IsAlly && ship.Role == CombatSquadRole.Flagship) { followFlag = ship; break; }
            float maxFollowError = 0f, maxRelativeSpeed = 0f;
            foreach (var ship in followSnap.Ships)
            {
                if (!ship.IsAlly || ship.Role != CombatSquadRole.Escort) continue;
                Vec3 expected = new Vec3(followFlag.X, followFlag.Y, followFlag.Z) +
                    Quat.FromEulerDeg(followFlag.Yaw, followFlag.Pitch, followFlag.Roll).Rotate(initialLocal[ship.ShipId]);
                maxFollowError = Math.Max(maxFollowError,
                    Vec3.Distance(new Vec3(ship.X, ship.Y, ship.Z), expected));
                maxRelativeSpeed = Math.Max(maxRelativeSpeed,
                    Vec3.Distance(new Vec3(ship.Vx, ship.Vy, ship.Vz), new Vec3(followFlag.Vx, followFlag.Vy, followFlag.Vz)));
            }
            Check("连续切档后护航舰贴合槽位且速度同步", maxFollowError < 0.05f && maxRelativeSpeed < 0.5f,
                "err=" + maxFollowError.ToString("0.000") + " relV=" + maxRelativeSpeed.ToString("0.000"));
        }

    }
    // === 9. 视野暴露：三通道、状态流转、血量隐藏与锁定拒绝 ===
    private static void TestVisibility()
    {
        StarPawn.Combat.Content.ShipCatalog.Builtin.TryGet("ship.g_cruiser", out var stats);

        CombatWorld At(float distanceKm, out CombatShip observer, out CombatShip target)
        {
            var w = new CombatWorld
            {
                Spec = new BattleStartSpec { FixedStep = 1f / 30f, Starlight01 = 0.6f },
                Clock = new SimClock(1, 1f / 30f)
            };
            observer = new CombatShip
            {
                Id = new EntityId("vis.observer"), IsAlly = true, Stats = stats,
                Hull = stats.MaxHull, Pos = Vec3.Zero
            };
            target = new CombatShip
            {
                Id = new EntityId("vis.target"), IsAlly = false, Stats = stats,
                Hull = stats.MaxHull, Pos = new Vec3(0f, 0f, distanceKm)
            };
            w.Ships.Add(observer); w.Ships.Add(target);
            return w;
        }

        // 电磁衰减最慢：近距可火控，远距仍可发现，极远距 Unknown。
        var near = At(1000f, out _, out _);
        DetectionSystem.Seed(near); DetectionSystem.Step(near);
        var nearRecord = DetectionSystem.TryGetRecord(near, new EntityId("vis.target"), true);
        Check("视野：近距电磁通道可火控锁定", nearRecord != null &&
            nearRecord.State == VisibilityState.Detected && nearRecord.CanLockThisTick &&
            nearRecord.DetectedBy == DetectionChannel.Electromagnetic);

        var far = At(4000f, out _, out _);
        DetectionSystem.Seed(far); DetectionSystem.Step(far);
        var farRecord = DetectionSystem.TryGetRecord(far, new EntityId("vis.target"), true);
        Check("视野：远距只发现不可锁定", farRecord != null &&
            farRecord.State == VisibilityState.Detected && !farRecord.CanLockThisTick);

        var lostWorld = At(50f, out _, out var lostTarget);
        DetectionSystem.Seed(lostWorld); DetectionSystem.Step(lostWorld);
        Check("视野：初始接触为 Detected",
            DetectionSystem.TryGetRecord(lostWorld, lostTarget.Id, true).State == VisibilityState.Detected);
        lostTarget.Pos = new Vec3(0f, 0f, 8000f);
        lostWorld.Clock = new SimClock(2, 1f / 30f);
        DetectionSystem.Step(lostWorld);
        var lastKnown = DetectionSystem.TryGetRecord(lostWorld, lostTarget.Id, true);
        Check("视野：拉脱后进入 LastKnown 且不可锁定", lastKnown != null &&
            lastKnown.State == VisibilityState.LastKnown && !lastKnown.CanLockThisTick);
        lostWorld.Clock = new SimClock((int)(7f * 30f), 1f / 30f);
        DetectionSystem.Step(lostWorld);
        Check("视野：LastKnown 六秒后转 Unknown",
            DetectionSystem.TryGetRecord(lostWorld, lostTarget.Id, true) == null);

        // 开火与推力只抬高光 / 热，恒星光照只作用于光。
        var lightWorld = At(100f, out _, out var exposureShip);
        float baseOptical = DetectionSystem.OpticalExposure(lightWorld, exposureShip, stats.Detection, 0f);
        float baseThermal = DetectionSystem.ThermalExposure(exposureShip, stats.Detection, 0f);
        float baseEm = stats.Detection.ElectromagneticBaseExposure;
        var sun = new BuiltinStarMapSource().Get().Nodes[0].PrimaryStar;
        lightWorld.Spec.TargetSystemId = sun.SystemId;
        lightWorld.Spec.BindPrimaryStar(sun);
        Vec3 toSun = lightWorld.Spec.ToPrimary;
        float OpticalFrom(Vec3 view) => DetectionSystem.OpticalExposure(lightWorld, exposureShip, stats.Detection, 0f, view);
        float front = OpticalFrom(toSun), side = OpticalFrom(Vec3.Cross(toSun, Vec3.Up)), back = OpticalFrom(-toSun);
        Check("凯拉：受光侧光学暴露大于侧面，背光侧最低，热暴露不变",
            front > side && side > back &&
            Math.Abs(side - stats.Detection.OpticalBaseExposure * 0.9f) < 1e-5f &&
            DetectionSystem.ThermalExposure(exposureShip, stats.Detection, 0f) == baseThermal,
            $"front={front}, side={side}, back={back}");
        foreach (var node in new BuiltinStarMapSource().Get().Nodes)
        {
            var star = node.PrimaryStar;
            lightWorld.Spec.TargetSystemId = star.SystemId;
            lightWorld.Spec.BindPrimaryStar(star);
            Vec3 direction = lightWorld.Spec.ToPrimary;
            float direct = OpticalFrom(direction);
            float lateral = OpticalFrom(Vec3.Cross(direction, Vec3.Up));
            float reverse = OpticalFrom(-direction);
            float expected = stats.Detection.OpticalBaseExposure *
                (BattleRules.OpticalExposureFloor + BattleRules.OpticalExposureStarlightGain * star.Light01);
            Check("恒星方位只调节光学暴露 " + node.SystemId,
                direct > lateral && lateral > reverse && Math.Abs(lateral - expected) < 1e-5f &&
                DetectionSystem.ThermalExposure(exposureShip, stats.Detection, 0f) == baseThermal &&
                stats.Detection.ElectromagneticBaseExposure == baseEm);
        }
        var fieldMap = new BuiltinStarMapSource().Get();
        foreach (var node in fieldMap.Nodes)
        {
            var spec = lightWorld.Spec;
            spec.TargetSystemId = node.PrimaryStar.SystemId;
            spec.BindStarField(node.PrimaryStar, StellarDistribution.ForBattle(fieldMap, node.SystemId));
            float sum = 0;
            foreach (var source in spec.Lighting.Sources)
                sum += (float)(source.IrradianceWm2 / spec.Lighting.IrradianceWm2) *
                    (1 + BattleRules.OpticalPhaseContrast * Vec3.Dot(toSun, BattleStartSpec.DirectionTo(source)));
            float expected = stats.Detection.OpticalBaseExposure *
                (BattleRules.OpticalExposureFloor + BattleRules.OpticalExposureStarlightGain * spec.Starlight01 * sum);
            Check("多方向近星光学暴露与逐星计算一致 " + node.SystemId, Math.Abs(OpticalFrom(toSun) - expected) < 1e-5f);
        }
        lightWorld.Spec.TargetSystemId = sun.SystemId;
        BattleStar Synthetic(int slot, double x, double temp) => new BattleStar(new StellarBody(
            "star.fake." + slot, "sys.kaila", "Test", "K", slot, 90000, temp, x, 0, 0));
        var pair = new[] { Synthetic(0, 1, 3000), Synthetic(1, -1, 3000) };
        lightWorld.Spec.BindStarField(null, pair);
        Check("等亮对向光源的方向效应抵消，总辐照度仍叠加", lightWorld.Spec.WeightedLightDirection.SqrLength == 0 &&
            lightWorld.Spec.Lighting.IrradianceWm2 == 2 * pair[0].Body.IrradianceWm2);
        var third = Synthetic(2, 2, 3100);
        lightWorld.Spec.BindStarField(null, new[] { pair[0], pair[1], third });
        float withoutFarStar = OpticalFrom(toSun);
        lightWorld.Spec.BindStarField(null, new[] { Synthetic(3, 4, 30000), pair[0], pair[1], third });
        Check("第四颗高温远星仅作背景", !lightWorld.Spec.Lighting.Includes(3) && OpticalFrom(toSun) == withoutFarStar);
        lightWorld.Spec.BindPrimaryStar(null);
        Check("未配置主星时仍使用无方向的旧光照", OpticalFrom(toSun) == baseOptical && OpticalFrom(-toSun) == baseOptical);
        exposureShip.LastFireTime = 0f;
        exposureShip.ThrustSetpoint = BattleRules.MaxThrust;
        lightWorld.Spec.Starlight01 = 1f;
        float litOptical = DetectionSystem.OpticalExposure(lightWorld, exposureShip, stats.Detection, 0.5f);
        float litThermal = DetectionSystem.ThermalExposure(exposureShip, stats.Detection, 0.5f);
        Check("视野：开火 / 推力 / 恒星光照只影响光热，电磁不变",
            litOptical > baseOptical && litThermal > baseThermal &&
            Math.Abs(stats.Detection.ElectromagneticBaseExposure - baseEm) < 1e-6f);

        // 友军共享：一个观察者发现即可，不为每个友军维护独立分数。
        var shared = At(1000f, out _, out var sharedTarget);
        var second = new CombatShip
        {
            Id = new EntityId("vis.observer.2"), IsAlly = true, Stats = stats,
            Hull = stats.MaxHull, Pos = new Vec3(0f, 0f, -1000f)
        };
        shared.Ships.Add(second);
        DetectionSystem.Seed(shared); DetectionSystem.Step(shared);
        var sharedRecord = DetectionSystem.TryGetRecord(shared, sharedTarget.Id, true);
        Check("视野：任意友军发现后全队共享状态", sharedRecord != null &&
            sharedRecord.State == VisibilityState.Detected && sharedRecord.CanLockThisTick);

        // 视线遮挡：陨石正挡在中间时，光 / 热归零，电磁仅保留接触级信号。
        CombatWorld RockWorld(float lateralKm, bool alive, int count, out CombatShip rockTarget)
        {
            var w = At(1000f, out _, out rockTarget);
            for (int i = 0; i < count; i++)
            {
                float z = count == 1 ? 500f : 300f + i * 400f;
                float hull = Obstacle.HullForRadius(50f);
                w.Rocks.Add(new Obstacle
                {
                    Id = new EntityId("vis.rock." + i),
                    Pos = new Vec3(lateralKm, 0f, z),
                    RadiusKm = 50f,
                    Hull = alive ? hull : 0f,
                    InitialHull = hull
                });
            }
            return w;
        }

        var blocked = RockWorld(0f, true, 1, out var blockedTarget);
        DetectionSystem.Step(blocked);
        var blockedRecord = DetectionSystem.TryGetRecord(blocked, blockedTarget.Id, true);
        Check("视野：陨石遮挡后仅电磁保留接触，火控锁定被拒绝",
            blockedRecord != null && blockedRecord.State == VisibilityState.Detected &&
            !blockedRecord.CanLockThisTick &&
            blockedRecord.DetectedBy == DetectionChannel.Electromagnetic,
            blockedRecord == null ? "no record" : blockedRecord.State + "/" + blockedRecord.DetectedBy);

        var offLine = RockWorld(200f, true, 1, out var offLineTarget);
        DetectionSystem.Step(offLine);
        var offLineRecord = DetectionSystem.TryGetRecord(offLine, offLineTarget.Id, true);
        Check("视野：陨石偏离视线后恢复火控锁定",
            offLineRecord != null && offLineRecord.State == VisibilityState.Detected &&
            offLineRecord.CanLockThisTick);

        var destroyedRock = RockWorld(0f, false, 1, out var destroyedTarget);
        DetectionSystem.Step(destroyedRock);
        var destroyedRecord = DetectionSystem.TryGetRecord(destroyedRock, destroyedTarget.Id, true);
        Check("视野：遮挡陨石被击毁后恢复火控锁定",
            destroyedRecord != null && destroyedRecord.State == VisibilityState.Detected &&
            destroyedRecord.CanLockThisTick);

        var multiRock = RockWorld(0f, true, 2, out var multiTarget);
        DetectionSystem.Step(multiRock);
        var multiRecord = DetectionSystem.TryGetRecord(multiRock, multiTarget.Id, true);
        Check("视野：多块陨石遮挡仍保留电磁最低传输，但不能锁定",
            multiRecord != null && multiRecord.State == VisibilityState.Detected &&
            !multiRecord.CanLockThisTick);

        // 某条视线被挡不影响另一名友军的清晰接触：共享记录仍可进入火控。
        var sharedBlocked = RockWorld(0f, true, 1, out var sharedBlockedTarget);
        var clearObserver = new CombatShip
        {
            Id = new EntityId("vis.clear.observer"), IsAlly = true,
            Stats = stats, Hull = stats.MaxHull, Pos = new Vec3(0f, 0f, 800f)
        };
        sharedBlocked.Ships.Add(clearObserver);
        DetectionSystem.Step(sharedBlocked);
        var sharedBlockedRecord = DetectionSystem.TryGetRecord(sharedBlocked, sharedBlockedTarget.Id, true);
        Check("视野：一名观察者被挡不影响友军清晰视线共享",
            sharedBlockedRecord != null && sharedBlockedRecord.State == VisibilityState.Detected &&
            sharedBlockedRecord.CanLockThisTick);

        // 开局接触只在有限范围内注入；远距目标留给真实探测决定。
        var seedWorld = new CombatWorld
        {
            Spec = new BattleStartSpec { FixedStep = 1f / 30f, Starlight01 = 0.6f },
            Clock = new SimClock(0, 1f / 30f)
        };
        var seedObserver = new CombatShip
        {
            Id = new EntityId("seed.observer"), IsAlly = true,
            Stats = stats, Hull = stats.MaxHull, Pos = Vec3.Zero
        };
        var seedNear = new CombatShip
        {
            Id = new EntityId("seed.near"), IsAlly = false,
            Stats = stats, Hull = stats.MaxHull, Pos = new Vec3(0f, 0f, 500f)
        };
        var seedFar = new CombatShip
        {
            Id = new EntityId("seed.far"), IsAlly = false,
            Stats = stats, Hull = stats.MaxHull,
            Pos = new Vec3(0f, 0f, BattleRules.InitialContactRadiusKm + 100f)
        };
        seedWorld.Ships.Add(seedObserver);
        seedWorld.Ships.Add(seedNear);
        seedWorld.Ships.Add(seedFar);
        DetectionSystem.Seed(seedWorld);
        Check("视野：开局接触只在有限范围内注入",
            DetectionSystem.TryGetRecord(seedWorld, seedNear.Id, true) != null &&
            DetectionSystem.TryGetRecord(seedWorld, seedFar.Id, true) == null);

        // 敌舰 AI 不再全知：无 EnemyVisibility 时不写瞄准与开火意图。
        CombatWorld EnemyAiWorld(out CombatShip enemy)
        {
            var w = new CombatWorld
            {
                Spec = new BattleStartSpec { FixedStep = 1f / 30f, Starlight01 = 0.6f },
                Clock = new SimClock(1, 1f / 30f)
            };
            var aiStats = ShipCatalog.Builtin.Get("ship.a_patrol");
            enemy = new CombatShip
            {
                Id = new EntityId("ai.enemy"), IsAlly = false,
                UnitKind = UnitKind.Core, LockPermission = LockPermission.RegularLockable,
                Role = CombatSquadRole.Flagship, SquadIndex = 0,
                Stats = aiStats, Hull = aiStats.MaxHull, Energy = aiStats.Power.Capacity,
                Pos = Vec3.Zero
            };
            enemy.ResetTurrets();
            w.Ships.Add(enemy);
            return w;
        }

        var blindWorld = EnemyAiWorld(out var blindEnemy);
        blindWorld.Ships.Add(new CombatShip
        {
            Id = new EntityId("ai.blind.target"), IsAlly = true,
            UnitKind = UnitKind.Core, LockPermission = LockPermission.RegularLockable,
            Role = CombatSquadRole.Flagship, SquadIndex = 0,
            Stats = stats, Hull = stats.MaxHull, Pos = new Vec3(0f, 0f, 100f)
        });
        SimpleEnemyController.Step(blindWorld);
        Check("视野：敌舰无接触时不瞄准 / 不开火 / 不推进",
            !blindEnemy.HasAim && !blindEnemy.FireRequested &&
            Math.Abs(blindEnemy.ThrustSetpoint) < 1e-6f);

        // 有共享接触时，敌舰按 EnemyVisibility 接战，而不是按真实位置全知选最近目标。
        var aiWorld = EnemyAiWorld(out var aiEnemy);
        var hiddenTarget = new CombatShip
        {
            Id = new EntityId("ai.hidden"), IsAlly = true,
            UnitKind = UnitKind.Core, LockPermission = LockPermission.RegularLockable,
            Role = CombatSquadRole.Flagship, SquadIndex = 0,
            Stats = stats, Hull = stats.MaxHull, Pos = new Vec3(0f, 0f, 100f)
        };
        var visibleTarget = new CombatShip
        {
            Id = new EntityId("ai.visible"), IsAlly = true,
            UnitKind = UnitKind.Core, LockPermission = LockPermission.RegularLockable,
            Role = CombatSquadRole.Flagship, SquadIndex = 0,
            Stats = stats, Hull = stats.MaxHull, Pos = new Vec3(0f, 0f, 500f)
        };
        aiWorld.Ships.Add(hiddenTarget);
        aiWorld.Ships.Add(visibleTarget);
        aiWorld.EnemyVisibility[visibleTarget.Id] = new VisibilityRecord
        {
            State = VisibilityState.Detected,
            CanLockThisTick = true,
            LastKnownPosition = visibleTarget.Pos
        };
        SimpleEnemyController.Step(aiWorld);
        Check("视野：敌舰只攻击 EnemyVisibility 中的火控目标",
            aiEnemy.HasAim && aiEnemy.FireRequested &&
            Vec3.Distance(aiEnemy.AimPoint, visibleTarget.Pos) < 1f,
            "aim=" + aiEnemy.AimPoint.ToString());

        // LastKnown 在战术地图是残影，且没有血量信息。
        var ghostSnap = new BattleSnapshot
        {
            Ships = new[]
            {
                new ShipSnapshot
                {
                    ShipId = new EntityId("vis.ghost"), IsAlly = false, IsAlive = true,
                    X = 0f, Y = 0f, Z = 0f, Visibility = VisibilityState.LastKnown,
                    HasHealthInfo = false, CanLock = false,
                    LastKnownX = 12f, LastKnownY = 3f, LastKnownZ = 45f
                }
            },
            BattlefieldCenterKm = Vec3.Zero, BattlefieldRadiusKm = 3500f
        };
        var mapData = new StarPawn.Presentation.TacticalMapData();
        mapData.Reset(ghostSnap);
        Check("视野：LastKnown 只在地图留残影，不显示血量且不可锁定",
            mapData.Entries.Count == 1 && mapData.Entries[0].IsGhost &&
            Math.Abs(mapData.Entries[0].WorldPositionKm.Z - 45f) < 1e-5f &&
            !ghostSnap.Ships[0].HasHealthInfo && !ghostSnap.Ships[0].CanLock);

        // 缺 detection 段必须报错，不能静默补缺省。
        string configRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../content/ships"));
        string goodJson = File.ReadAllText(Path.Combine(configRoot, "g_cruiser.json"));
        string badJson = goodJson.Replace("\"detection\"", "\"detection_disabled\"");
        string badId;
        string[] badErrors;
        ResolvedShipStats badStats;
        bool parsed = ShipConfigParser.TryParse(badJson, out badId, out badStats, out badErrors);
        Check("视野：配置缺 detection 段被拒绝", !parsed && badErrors != null &&
            string.Join(" ", badErrors).Contains("detection"));
    }


    // === 10. 技能单位：巡逻舰区域散布，僚机小队领头机控制 + 成员运动学跟随 ===
    private static void TestSkillUnitSquads()
    {
        string shipsDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../content/ships"));
        string skillDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../content/skill_units"));
        var ships = ShipCatalog.LoadDirectory(shipsDir, out var shipErrors);
        var units = SkillUnitCatalog.LoadDirectory(skillDir, ships, out var skillErrors);
        Check("技能单位：新增舰体与技能配置全部可解析",
            shipErrors.Length == 0 && skillErrors.Length == 0 && units.All.Length >= 4,
            "ships=" + string.Join(" ", shipErrors) + " skills=" + string.Join(" ", skillErrors));
        // 技能单位内置镜像与 JSON 比对（含新加的 Role/舰体绑定字段）。
        {
            var builtinUnits = SkillUnitCatalog.Builtin(ships);
            var udiffs = new List<string>();
            foreach (var id in new[] { "skill.patrol_craft", "skill.wingman", "skill.guidance_wingman", "skill.marker_wingman" })
            {
                SkillUnitDefinition fromDisk, fromCode;
                if (!units.TryGet(id, out fromDisk) || !builtinUnits.TryGet(id, out fromCode))
                { udiffs.Add(id + " 缺失"); continue; }
                if (fromDisk.Role != fromCode.Role ||
                    fromDisk.OwnerShipDefinitionId != fromCode.OwnerShipDefinitionId ||
                    fromDisk.ShipDefinitionId != fromCode.ShipDefinitionId ||
                    Math.Abs(fromDisk.CooldownSeconds - fromCode.CooldownSeconds) > 1e-5f ||
                    Math.Abs(fromDisk.LifetimeSeconds - fromCode.LifetimeSeconds) > 1e-5f ||
                    fromDisk.MembersPerGroup != fromCode.MembersPerGroup ||
                    fromDisk.DeploymentMode != fromCode.DeploymentMode)
                    udiffs.Add(id);
            }
            Check("技能单位内置镜像与 JSON 一致", udiffs.Count == 0, string.Join(" | ", udiffs));
        }

        // 配置→部署链路：部署制导僚机后，生成的舰船炮座带 JSON 里的 150km 自锁距离。
        {
            var deploySpec = AssistSpec("skill.deploy.chain", new EntityId("owner.chain"), new EntityId("enemy.chain"), 600f, "DestroyAll");
            deploySpec.SkillUnits = units.All;
            var deployWorld = new CombatWorld { Spec = deploySpec, Clock = new SimClock(0, deploySpec.FixedStep) };
            var ownerShipStats = ships.Get("ship.d_destroyer");
            deployWorld.Ships.Add(new CombatShip
            {
                Id = new EntityId("owner.chain"), IsAlly = true, Stats = ownerShipStats,
                Hull = ownerShipStats.MaxHull, Energy = ownerShipStats.Power.Capacity
            });
            var group = SkillUnitSystem.Deploy(deployWorld, new EntityId("owner.chain"), "skill.guidance_wingman", 0f, 0f, 200f);
            bool chainOk = group != null && group.Members.Count > 0;
            foreach (var m in group != null ? group.Members : new List<CombatShip>())
                if (m.Stats == null || m.Stats.Turrets.Length == 0 ||
                    m.Stats.Turrets[0].Kind != WeaponKind.Missile ||
                    Math.Abs(m.Stats.Turrets[0].HomingRangeKm - 150f) > 1e-4f)
                    chainOk = false;
            Check("配置→部署链路：制导僚机炮座带 150km 自锁", chainOk);
        }
        units.TryGet("skill.patrol_craft", out var patrolDef);
        units.TryGet("skill.wingman", out var wingDef);
        Check("技能单位：巡逻舰无武器且僚机保留武器",
            patrolDef != null && patrolDef.Unarmed && patrolDef.Stats.Turrets.Length == 0 &&
            wingDef != null && !wingDef.Unarmed && wingDef.Stats.Turrets.Length > 0);
        Check("技能单位职能分类：巡逻舰=Scout、僚机=Escort",
            patrolDef.Role == SkillUnitRole.Scout && wingDef.Role == SkillUnitRole.Escort);
        units.TryGet("skill.guidance_wingman", out var guideDef);
        units.TryGet("skill.marker_wingman", out var markDef);
        Check("技能单位：制导/标记僚机职能与炮座种类正确",
            guideDef != null && guideDef.Role == SkillUnitRole.Guidance &&
            guideDef.Stats.Turrets.Length > 0 &&
            guideDef.Stats.Turrets[0].Kind == WeaponKind.Missile &&
            guideDef.Stats.Turrets[0].Platform == TurretPlatform.GuidanceTurret &&
            markDef != null && markDef.Role == SkillUnitRole.Marker &&
            markDef.Stats.Turrets.Length > 0 &&
            markDef.Stats.Turrets[0].Kind == WeaponKind.HeatMarker &&
            markDef.Stats.Turrets[0].Platform == TurretPlatform.HeatMarkerGun);
        Check("技能单位：制导僚机自锁距离 150km、标记枪强度 0.6",
            guideDef != null && Math.Abs(guideDef.Stats.Turrets[0].HomingRangeKm - 150f) < 1e-4f &&
            markDef != null && Math.Abs(markDef.Stats.Turrets[0].HeatMarkStrength01 - 0.6f) < 1e-4f);
        Check("技能单位：巡逻舰区域散布，僚机按小队跟队",
            patrolDef.MembersPerGroup == SkillUnitRules.PatrolCraftCountPerDeploy &&
            wingDef.MembersPerGroup == SkillUnitRules.WingmanCountPerDeploy &&
            patrolDef.DeploymentMode == SkillUnitDeployment.AreaSpread &&
            !patrolDef.LeaderOnlyControl &&
            wingDef.DeploymentMode == SkillUnitDeployment.Squad &&
            wingDef.LeaderOnlyControl);

        string patrolJson = File.ReadAllText(Path.Combine(skillDir, "patrol_craft.json"));
        string wrongCountJson = patrolJson.Replace(
            "\"membersPerGroup\": " + SkillUnitRules.PatrolCraftCountPerDeploy,
            "\"membersPerGroup\": " + (SkillUnitRules.PatrolCraftCountPerDeploy + 1));
        SkillUnitDefinition ignoredDef;
        string[] countErrors;
        bool wrongCountParsed = SkillUnitConfigParser.TryParse(wrongCountJson, ships,
            out ignoredDef, out countErrors);
        Check("技能单位：释放数量与常量不一致的配置被拒绝",
            !wrongCountParsed && string.Join(" ", countErrors).Contains("SkillUnitRules"),
            string.Join(" ", countErrors));

        var ownerId = new EntityId("skill.owner");
        var enemyId = new EntityId("skill.enemy");
        var spec = AssistSpec("skill.runtime", ownerId, enemyId, 600f, "Survive");
        spec.SkillUnits = units.All;
        var rt = new CombatRuntime();
        rt.Initialize(spec);
        var deploy = new DeploySkillUnitCommand
        {
            ShipId = ownerId,
            DefinitionId = "skill.patrol_craft",
            TargetX = 0f, TargetY = 0f, TargetZ = 300f
        };
        var deployResult = rt.Submit(deploy);
        rt.Step();
        var snap = rt.ReadSnapshot();
        var patrolShips = new List<ShipSnapshot>();
        for (int i = 0; i < snap.Ships.Length; i++)
            if (snap.Ships[i].UnitKind == UnitKind.PatrolCraft) patrolShips.Add(snap.Ships[i]);
        Check("技能单位：一次释放生成一批独立巡逻舰", deployResult.Success &&
            patrolShips.Count == SkillUnitRules.PatrolCraftCountPerDeploy &&
            snap.SkillUnits != null && snap.SkillUnits.Length == 1 &&
            snap.SkillUnits[0].MemberCount == SkillUnitRules.PatrolCraftCountPerDeploy &&
            snap.SkillUnits[0].DeploymentMode == SkillUnitDeployment.AreaSpread,
            "deploy=" + deployResult.Error.Code + " ships=" + patrolShips.Count);
        bool sameBatch = true, allIndependent = true, allNavigating = true, distinctTargets = true;
        for (int i = 0; i < patrolShips.Count; i++)
        {
            if (patrolShips[i].SkillGroupId != snap.SkillUnits[0].GroupId) sameBatch = false;
            if (patrolShips[i].SkillIsLeader || patrolShips[i].FormationKinematic) allIndependent = false;
            if (!patrolShips[i].HasNavTarget) allNavigating = false;
            for (int j = i + 1; j < patrolShips.Count; j++)
            {
                float delta = Math.Abs(patrolShips[i].NavTargetX - patrolShips[j].NavTargetX) +
                    Math.Abs(patrolShips[i].NavTargetY - patrolShips[j].NavTargetY) +
                    Math.Abs(patrolShips[i].NavTargetZ - patrolShips[j].NavTargetZ);
                if (delta < 1f) distinctTargets = false;
            }
        }
        Check("技能单位：巡逻舰无领头舰，各自导航到不同巡逻点",
            sameBatch && allIndependent && allNavigating && distinctTargets,
            "batch=" + sameBatch + " independent=" + allIndependent +
            " navigating=" + allNavigating + " distinct=" + distinctTargets);
        int armedPatrol = 0, regularLockablePatrol = 0;
        for (int i = 0; i < patrolShips.Count; i++)
        {
            if (patrolShips[i].TurretCount != 0) armedPatrol++;
            if (patrolShips[i].CanLock) regularLockablePatrol++;
        }
        Check("技能单位：巡逻舰无炮且不可常规锁定",
            armedPatrol == 0 && regularLockablePatrol == 0,
            "armed=" + armedPatrol + " lockable=" + regularLockablePatrol);

        var second = rt.Submit(new DeploySkillUnitCommand
        {
            ShipId = ownerId, DefinitionId = "skill.patrol_craft",
            TargetX = 0f, TargetY = 0f, TargetZ = 300f
        });
        Check("技能单位：同一时刻最多一队", !second.Success && second.Error.Code == "SKILL_UNIT_LIMIT",
            second.Error.Code);
        var firstPatrol = patrolShips[0];
        var badHelm = rt.Submit(new HelmCommand { ShipId = firstPatrol.ShipId, Thrust = 1f });
        Check("技能单位：玩家不能给技能单位下操舵命令",
            !badHelm.Success && badHelm.Error.Code == "SKILL_UNIT_NO_COMMAND", badHelm.Error.Code);
        var badLock = rt.Submit(new LockTargetCommand { ShipId = enemyId, TargetId = firstPatrol.ShipId });
        Check("技能单位：巡逻舰不可被常规锁定",
            !badLock.Success && badLock.Error.Code == "TARGET_NOT_REGULAR_LOCKABLE", badLock.Error.Code);

        // 僚机仍按队部署：一个小队只有一个领头机，其余运动学跟随。
        var wingDeploy = rt.Submit(new DeploySkillUnitCommand
        {
            ShipId = ownerId, DefinitionId = "skill.wingman",
            TargetX = 0f, TargetY = 0f, TargetZ = 250f
        });
        rt.Step();
        var wingSnap = rt.ReadSnapshot();
        var wingmen = new List<ShipSnapshot>();
        SkillUnitSnapshot wingGroup = null;
        for (int i = 0; i < wingSnap.Ships.Length; i++)
            if (wingSnap.Ships[i].UnitKind == UnitKind.Wingman) wingmen.Add(wingSnap.Ships[i]);
        for (int i = 0; i < wingSnap.SkillUnits.Length; i++)
            if (wingSnap.SkillUnits[i].Kind == UnitKind.Wingman) wingGroup = wingSnap.SkillUnits[i];
        int wingLeaders = 0, wingFollowers = 0;
        for (int i = 0; i < wingmen.Count; i++)
        {
            if (wingmen[i].SkillIsLeader) wingLeaders++;
            else wingFollowers++;
        }
        bool wingSeparated = true;
        for (int i = 0; i < wingmen.Count; i++)
            for (int j = i + 1; j < wingmen.Count; j++)
            {
                float dx = wingmen[i].X - wingmen[j].X;
                float dy = wingmen[i].Y - wingmen[j].Y;
                float dz = wingmen[i].Z - wingmen[j].Z;
                if ((float)Math.Sqrt(dx * dx + dy * dy + dz * dz) < 1f) wingSeparated = false;
            }
        Check("技能单位：僚机按队部署且成员运动学跟随领头机",
            wingDeploy.Success && wingmen.Count == SkillUnitRules.WingmanCountPerDeploy && wingGroup != null &&
            wingGroup.DeploymentMode == SkillUnitDeployment.Squad &&
            wingLeaders == 1 && wingFollowers == 2 &&
            wingmen.TrueForAll(x => x.FormationKinematic == !x.SkillIsLeader) &&
            wingSeparated,
            "wingmen=" + wingmen.Count + " leaders=" + wingLeaders + " separated=" + wingSeparated);

        // CD 单独测：放开同时在场上限，只剩冷却约束。
        var cdDef = new SkillUnitDefinition
        {
            Id = patrolDef.Id, Kind = patrolDef.Kind, ShipDefinitionId = patrolDef.ShipDefinitionId,
            Stats = patrolDef.Stats, CooldownSeconds = 30f, LifetimeSeconds = 45f,
            MaxActiveGroups = 2,
            MembersPerGroup = SkillUnitRules.PatrolCraftCountPerDeploy,
            DeploymentMode = patrolDef.DeploymentMode,
            SpawnOffsetLocalKm = patrolDef.SpawnOffsetLocalKm,
            FormationSpacingKm = patrolDef.FormationSpacingKm, PatrolRadiusKm = patrolDef.PatrolRadiusKm,
            LeaderOnlyControl = false, Unarmed = true, LockPermission = patrolDef.LockPermission
        };
        var cdSpec = AssistSpec("skill.cooldown", ownerId, enemyId, 600f, "Survive");
        cdSpec.SkillUnits = new[] { cdDef };
        var cdRt = new CombatRuntime();
        cdRt.Initialize(cdSpec);
        Check("技能单位：首次部署成功", cdRt.Submit(new DeploySkillUnitCommand
        {
            ShipId = ownerId, DefinitionId = cdDef.Id, TargetX = 0f, TargetY = 0f, TargetZ = 300f
        }).Success);
        cdRt.Step(); // 命令是入队语义，落地后才能形成 CD 记录。
        var cdSecond = cdRt.Submit(new DeploySkillUnitCommand
        {
            ShipId = ownerId, DefinitionId = cdDef.Id, TargetX = 0f, TargetY = 0f, TargetZ = 300f
        });
        Check("技能单位：冷却未结束时再次部署被拒绝",
            !cdSecond.Success && cdSecond.Error.Code == "SKILL_UNIT_COOLDOWN", cdSecond.Error.Code);

        // 巡逻舰作为观察者：放到敌舰附近即可点亮，证明它参与 DetectionSystem。
        var visWorld = new CombatWorld { Spec = spec, Clock = new SimClock(0, spec.FixedStep) };
        var main = new CombatShip
        {
            Id = ownerId, IsAlly = true, Stats = ships.Get("ship.a_patrol"),
            Hull = ships.Get("ship.a_patrol").MaxHull, Pos = Vec3.Zero
        };
        var visEnemy = new CombatShip
        {
            Id = enemyId, IsAlly = false, Stats = ships.Get("ship.a_patrol"),
            Hull = ships.Get("ship.a_patrol").MaxHull, Pos = new Vec3(0f, 0f, 3000f)
        };
        var observer = new CombatShip
        {
            Id = new EntityId("skill.observer"), IsAlly = true,
            UnitKind = UnitKind.PatrolCraft, LockPermission = LockPermission.AutoSecondaryOnly,
            Stats = patrolDef.Stats, Hull = patrolDef.Stats.MaxHull,
            Pos = new Vec3(0f, 0f, 2900f)
        };
        visWorld.Ships.Add(main); visWorld.Ships.Add(visEnemy); visWorld.Ships.Add(observer);
        DetectionSystem.Step(visWorld);
        var visRecord = DetectionSystem.TryGetRecord(visWorld, enemyId, true);
        Check("技能单位：巡逻舰作为观察者扩大发现范围",
            visRecord != null && visRecord.State == VisibilityState.Detected);

        // 寿命到期整批回收；被击毁时巡逻舰只回收阵亡舰，僚机小队仍整队回收。
        var lifeSpec = AssistSpec("skill.life", ownerId, enemyId, 600f, "Survive");
        lifeSpec.SkillUnits = units.All;
        var lifeWorld = new CombatWorld { Spec = lifeSpec, Clock = new SimClock(0, lifeSpec.FixedStep) };
        lifeWorld.Ships.Add(new CombatShip
        {
            Id = ownerId, IsAlly = true, Stats = ships.Get("ship.a_patrol"),
            Hull = ships.Get("ship.a_patrol").MaxHull, Energy = ships.Get("ship.a_patrol").Power.Capacity
        });
        var lifeGroup = SkillUnitSystem.Deploy(lifeWorld, ownerId, "skill.patrol_craft", 0f, 0f, 100f);
        lifeWorld.Clock = new SimClock((int)(46f * 30f), lifeSpec.FixedStep);
        SkillUnitSystem.Step(lifeWorld, lifeSpec.FixedStep);
        int lifePatrol = 0;
        for (int i = 0; i < lifeWorld.Ships.Count; i++)
            if (lifeWorld.Ships[i].UnitKind == UnitKind.PatrolCraft) lifePatrol++;
        Check("技能单位：寿命到期整队回收", !lifeGroup.Active && lifePatrol == 0);

        var deadSpec = AssistSpec("skill.destroyed", ownerId, enemyId, 600f, "Survive");
        deadSpec.SkillUnits = units.All;
        var deadWorld = new CombatWorld { Spec = deadSpec, Clock = new SimClock(0, deadSpec.FixedStep) };
        deadWorld.Ships.Add(new CombatShip
        {
            Id = ownerId, IsAlly = true, Stats = ships.Get("ship.a_patrol"),
            Hull = ships.Get("ship.a_patrol").MaxHull, Energy = ships.Get("ship.a_patrol").Power.Capacity
        });
        var deadGroup = SkillUnitSystem.Deploy(deadWorld, ownerId, "skill.patrol_craft", 0f, 0f, 100f);
        var skillIds = new HashSet<EntityId>();
        for (int i = 0; i < deadGroup.Members.Count; i++) skillIds.Add(deadGroup.Members[i].Id);
        deadGroup.Members[0].Hull = 0f;
        SkillUnitSystem.ClearDestroyedShips(deadWorld);
        var result = ObjectiveSystem.BuildResult(deadWorld);
        bool wroteSkillLoss = false;
        for (int i = 0; i < result.ShipOutcomes.Length; i++)
            if (skillIds.Contains(result.ShipOutcomes[i].ShipId)) wroteSkillLoss = true;
        int survivors = 0;
        for (int i = 0; i < deadWorld.Ships.Count; i++)
            if (deadWorld.Ships[i].UnitKind == UnitKind.PatrolCraft) survivors++;
        Check("技能单位：巡逻舰阵亡只回收该舰且不写回战损",
            deadGroup.Active && deadGroup.Members.Count == 2 && survivors == 2 && !wroteSkillLoss,
            "active=" + deadGroup.Active + " members=" + deadGroup.Members.Count + " survivors=" + survivors);

        var wingDeadGroup = SkillUnitSystem.Deploy(deadWorld, ownerId, "skill.wingman", 0f, 0f, 100f);
        wingDeadGroup.Members[0].Hull = 0f;
        SkillUnitSystem.ClearDestroyedShips(deadWorld);
        Check("技能单位：僚机小队任一成员阵亡整队回收", !wingDeadGroup.Active);
    }


    // === 11. 收尾规则：僚机 AI、锁定权限、副炮目标、暴露继承与武器种类预留 ===
    private static void TestRemainingCombatRules()
    {
        var builtinShips = ShipCatalog.Builtin;
        var builtinUnits = SkillUnitCatalog.Builtin(builtinShips);

        // 僚机优先攻击释放舰当前锁定的目标，并且实际出膛。
        var ownerId = new EntityId("ai.owner");
        var enemyId = new EntityId("ai.enemy");
        var spec = AssistSpec("skill.ai", ownerId, enemyId, 600f, "Survive");
        spec.Enemies[0].Role = CombatSquadRole.Flagship;
        spec.Enemies[0].Spawn = new SpawnPoint(0f, 0f, 100f, 180f, 0f, 0f);
        spec.SkillUnits = builtinUnits.All;
        var rt = new CombatRuntime();
        rt.Initialize(spec);
        var lockOk = rt.Submit(new LockTargetCommand { ShipId = ownerId, TargetId = enemyId });
        var deployOk = rt.Submit(new DeploySkillUnitCommand
        {
            ShipId = ownerId, DefinitionId = "skill.wingman",
            TargetX = 0f, TargetY = 0f, TargetZ = 80f
        });
        rt.Step();
        var aiSnap = rt.ReadSnapshot();
        var wingmen = new List<ShipSnapshot>();
        SkillUnitSnapshot wingGroup = null;
        var wingIds = new HashSet<EntityId>();
        for (int i = 0; i < aiSnap.Ships.Length; i++)
            if (aiSnap.Ships[i].UnitKind == UnitKind.Wingman)
            {
                wingmen.Add(aiSnap.Ships[i]);
                wingIds.Add(aiSnap.Ships[i].ShipId);
            }
        for (int i = 0; i < aiSnap.SkillUnits.Length; i++)
            if (aiSnap.SkillUnits[i].Kind == UnitKind.Wingman) wingGroup = aiSnap.SkillUnits[i];
        bool sharedTarget = false;
        for (int i = 0; i < wingmen.Count; i++)
            if (wingmen[i].LockedTargetId == enemyId) sharedTarget = true;
        bool firedByWingman = false;
        var events = rt.DrainEvents();
        for (int i = 0; i < events.Length; i++)
            if (events[i].Kind == "Fire" && wingIds.Contains(events[i].SourceId)) firedByWingman = true;
        Check("僚机 AI：优先攻击释放舰锁定目标并实际出膛",
            lockOk.Success && deployOk.Success && wingGroup != null &&
            wingGroup.TargetId == enemyId && sharedTarget && firedByWingman,
            "lock=" + lockOk.Error.Code + " deploy=" + deployOk.Error.Code +
            " target=" + (wingGroup == null ? "null" : wingGroup.TargetId.ToString()) +
            " fired=" + firedByWingman);

        // 部署时即使已有目标处于“接战距离”内，也要先飞向地图选点，不能在出生点原地停住。
        var moveSpec = AssistSpec("skill.ai.move", ownerId, enemyId, 600f, "Survive");
        moveSpec.Enemies[0].Role = CombatSquadRole.Flagship;
        moveSpec.Enemies[0].Spawn = new SpawnPoint(0f, 0f, 100f, 180f, 0f, 0f);
        moveSpec.SkillUnits = builtinUnits.All;
        var moveRt = new CombatRuntime();
        moveRt.Initialize(moveSpec);
        var moveLock = moveRt.Submit(new LockTargetCommand { ShipId = ownerId, TargetId = enemyId });
        var moveDeploy = moveRt.Submit(new DeploySkillUnitCommand
        {
            ShipId = ownerId, DefinitionId = "skill.wingman",
            TargetX = 0f, TargetY = 0f, TargetZ = 80f
        });
        moveRt.Step();
        var moveSnap0 = moveRt.ReadSnapshot();
        ShipSnapshot moveLeader0 = null;
        if (moveSnap0.Ships != null)
            for (int i = 0; i < moveSnap0.Ships.Length; i++)
                if (moveSnap0.Ships[i].UnitKind == UnitKind.Wingman && moveSnap0.Ships[i].SkillIsLeader)
                    moveLeader0 = moveSnap0.Ships[i];
        ShipSnapshot moveLeader1 = null;
        SkillUnitSnapshot moveGroup = null;
        if (moveLeader0 != null)
        {
            for (int tick = 0; tick < 300; tick++) moveRt.Step();
            var moveSnap1 = moveRt.ReadSnapshot();
            if (moveSnap1.Ships != null)
                for (int i = 0; i < moveSnap1.Ships.Length; i++)
                    if (moveSnap1.Ships[i].ShipId == moveLeader0.ShipId) moveLeader1 = moveSnap1.Ships[i];
            if (moveSnap1.SkillUnits != null)
                for (int i = 0; i < moveSnap1.SkillUnits.Length; i++)
                    if (moveSnap1.SkillUnits[i].Kind == UnitKind.Wingman) moveGroup = moveSnap1.SkillUnits[i];
        }
        float moveDist = moveLeader0 != null && moveLeader1 != null
            ? (float)Math.Sqrt(
                Math.Pow(moveLeader1.X - moveLeader0.X, 2) +
                Math.Pow(moveLeader1.Y - moveLeader0.Y, 2) +
                Math.Pow(moveLeader1.Z - moveLeader0.Z, 2))
            : 0f;
        Check("僚机 AI：部署后即使已有目标也先飞向地图选点",
            moveLock.Success && moveDeploy.Success && moveLeader0 != null && moveLeader1 != null &&
            moveGroup != null && moveGroup.TargetId == enemyId && moveDist > 10f,
            "moved=" + moveDist.ToString("0.00") + " target=" +
            (moveGroup == null ? "null" : moveGroup.TargetId.ToString()));

        // V 接管：玩家可以给僚机领头机下常规命令，AI 不再抢占导航权；再按 V 释放后 AI 恢复。
        var takeSpec = AssistSpec("skill.take", ownerId, enemyId, 600f, "Survive");
        takeSpec.SkillUnits = builtinUnits.All;
        var takeRt = new CombatRuntime();
        takeRt.Initialize(takeSpec);
        takeRt.Submit(new DeploySkillUnitCommand
        {
            ShipId = ownerId, DefinitionId = "skill.wingman",
            TargetX = 0f, TargetY = 0f, TargetZ = 80f
        });
        takeRt.Step();
        var takeSnap = takeRt.ReadSnapshot();
        ShipSnapshot takeLeader = null;
        for (int i = 0; i < takeSnap.Ships.Length; i++)
            if (takeSnap.Ships[i].UnitKind == UnitKind.Wingman && takeSnap.Ships[i].SkillIsLeader)
                takeLeader = takeSnap.Ships[i];
        var take = takeRt.Submit(new ControlSkillUnitCommand
        {
            ShipId = takeLeader.ShipId, TakeControl = true
        });
        var takeHelm = takeRt.Submit(new HelmCommand
        {
            ShipId = takeLeader.ShipId, Thrust = 0.5f, Yaw = 0.2f
        });
        takeRt.Step();
        var controlledSnap = takeRt.ReadSnapshot();
        ShipSnapshot controlledLeader = null;
        for (int i = 0; i < controlledSnap.Ships.Length; i++)
            if (controlledSnap.Ships[i].ShipId == takeLeader.ShipId) controlledLeader = controlledSnap.Ships[i];
        Check("接管僚机：玩家可操控领头机且 AI 让出导航权",
            take.Success && takeHelm.Success && controlledLeader != null &&
            controlledLeader.PlayerControlled && !controlledLeader.HasNavTarget,
            "take=" + take.Error.Code + " helm=" + takeHelm.Error.Code);

        var release = takeRt.Submit(new ControlSkillUnitCommand
        {
            ShipId = takeLeader.ShipId, TakeControl = false
        });
        takeRt.Step();
        var releasedSnap = takeRt.ReadSnapshot();
        ShipSnapshot releasedLeader = null;
        for (int i = 0; i < releasedSnap.Ships.Length; i++)
            if (releasedSnap.Ships[i].ShipId == takeLeader.ShipId) releasedLeader = releasedSnap.Ships[i];
        Check("释放僚机：控制权回到自主 AI",
            release.Success && releasedLeader != null &&
            !releasedLeader.PlayerControlled && releasedLeader.HasNavTarget);

        // 无目标时，领头机应带小队飞向玩家在地图上选择的自主巡航航点。
        var waypointSpec = AssistSpec("skill.waypoint", ownerId, enemyId, 600f, "Survive");
        waypointSpec.Enemies = new FleetEntry[0];
        waypointSpec.SkillUnits = builtinUnits.All;
        var waypointWorld = new CombatWorld
        {
            Spec = waypointSpec,
            Clock = new SimClock(0, waypointSpec.FixedStep)
        };
        waypointWorld.Ships.Add(new CombatShip
        {
            Id = ownerId, IsAlly = true, UnitKind = UnitKind.Core,
            LockPermission = LockPermission.RegularLockable,
            Role = CombatSquadRole.Flagship, SquadIndex = 0,
            Stats = builtinShips.Get("ship.d_destroyer"),
            Hull = builtinShips.Get("ship.d_destroyer").MaxHull,
            Energy = builtinShips.Get("ship.d_destroyer").Power.Capacity
        });
        var waypointGroup = SkillUnitSystem.Deploy(waypointWorld, ownerId, "skill.wingman", 0f, 0f, 300f);
        SkillUnitControlSystem.Step(waypointWorld);
        var waypointLeader = waypointWorld.FindShip(waypointGroup.LeaderId);
        Check("僚机 AI：无目标时飞向地图选择的自主巡航航点",
            waypointGroup.TargetId.IsEmpty && waypointLeader != null &&
            waypointLeader.NavActive &&
            Math.Abs(waypointLeader.NavTargetKm.Z - 300f) < 1e-4f,
            "nav=" + (waypointLeader == null ? "null" : waypointLeader.NavTargetKm.ToString()));

        // 归队导航不重复下发：同一航点连续 Step 不应反复重置导航结果版本。
        long navVersionOnce = waypointLeader.NavResultVersion;
        SkillUnitControlSystem.Step(waypointWorld);
        Check("僚机 AI：持续归队导航不重复重置领头机导航状态",
            waypointLeader.NavResultVersion == navVersionOnce && waypointLeader.NavActive,
            "version=" + navVersionOnce + "->" + waypointLeader.NavResultVersion);

        // 进入保持容差且速度足够低时结束导航，而不是在容差外结束或在容差内无限重发导航。
        waypointLeader.Pos = waypointGroup.TargetKm + new Vec3(1f, 0f, 0f);
        waypointLeader.Velocity = Vec3.Zero;
        SkillUnitControlSystem.Step(waypointWorld);
        Check("僚机 AI：进入保持容差且低速后结束导航",
            !waypointLeader.NavActive && waypointLeader.NavEndReason == NavEndReason.Arrived,
            "active=" + waypointLeader.NavActive + " reason=" + waypointLeader.NavEndReason);

        // 巡逻舰 / 僚机类型不能成为僚机的自动目标。
        var ignoreSpec = AssistSpec("skill.ignore", ownerId, enemyId, 600f, "Survive");
        ignoreSpec.Enemies[0].Role = CombatSquadRole.Scout;
        ignoreSpec.Enemies[0].Spawn = new SpawnPoint(0f, 0f, 100f, 180f, 0f, 0f);
        ignoreSpec.SkillUnits = builtinUnits.All;
        var ignoreWorld = new CombatWorld
        {
            Spec = ignoreSpec,
            Clock = new SimClock(0, ignoreSpec.FixedStep)
        };
        ignoreWorld.Ships.Add(new CombatShip
        {
            Id = ownerId, IsAlly = true, UnitKind = UnitKind.Core,
            LockPermission = LockPermission.RegularLockable,
            Role = CombatSquadRole.Flagship, SquadIndex = 0,
            Stats = builtinShips.Get("ship.d_destroyer"),
            Hull = builtinShips.Get("ship.d_destroyer").MaxHull,
            Energy = builtinShips.Get("ship.d_destroyer").Power.Capacity
        });
        ignoreWorld.Ships.Add(new CombatShip
        {
            Id = enemyId, IsAlly = false, UnitKind = UnitKind.PatrolCraft,
            LockPermission = LockPermission.AutoSecondaryOnly,
            Role = CombatSquadRole.Scout, SquadIndex = 0,
            Stats = builtinShips.Get("ship.u_patrol_craft"),
            Hull = builtinShips.Get("ship.u_patrol_craft").MaxHull,
            Pos = new Vec3(0f, 0f, 100f)
        });
        var ignoreGroup = SkillUnitSystem.Deploy(ignoreWorld, ownerId, "skill.wingman", 0f, 0f, 80f);
        DetectionSystem.Seed(ignoreWorld);
        SkillUnitControlSystem.Step(ignoreWorld);
        Check("僚机 AI：不攻击 AutoSecondaryOnly 目标", ignoreGroup.TargetId.IsEmpty);

        // 护航舰不可常规锁定，但副炮可自动锁定巡逻舰。
        var permSpec = AssistSpec("perm.escort", ownerId, enemyId, 600f, "Survive");
        permSpec.Enemies[0].Role = CombatSquadRole.Escort;
        var permRt = new CombatRuntime();
        permRt.Initialize(permSpec);
        var badEscortLock = permRt.Submit(new LockTargetCommand { ShipId = ownerId, TargetId = enemyId });
        Check("锁定权限：护航舰不可被玩家常规锁定",
            !badEscortLock.Success && badEscortLock.Error.Code == "TARGET_NOT_REGULAR_LOCKABLE",
            badEscortLock.Error.Code);

        var secondaryWorld = new CombatWorld { Spec = permSpec, Clock = new SimClock(0, permSpec.FixedStep) };
        var secondaryStats = builtinShips.Get("ship.a_patrol");
        var escort = new CombatShip
        {
            Id = new EntityId("sec.escort"), IsAlly = true,
            UnitKind = UnitKind.Escort, LockPermission = LockPermission.WingmanLockableOnly,
            Role = CombatSquadRole.Escort, SquadIndex = 0,
            AutoFire = true, Stats = secondaryStats, Hull = secondaryStats.MaxHull,
            Energy = secondaryStats.Power.Capacity, Pos = Vec3.Zero
        };
        var patrolTarget = new CombatShip
        {
            Id = enemyId, IsAlly = false,
            UnitKind = UnitKind.PatrolCraft, LockPermission = LockPermission.AutoSecondaryOnly,
            Stats = builtinShips.Get("ship.u_patrol_craft"),
            Hull = builtinShips.Get("ship.u_patrol_craft").MaxHull,
            Pos = new Vec3(0f, 0f, 120f)
        };
        escort.ResetTurrets();
        secondaryWorld.Ships.Add(escort);
        secondaryWorld.Ships.Add(patrolTarget);
        DetectionSystem.Seed(secondaryWorld);
        EscortAutoFireSystem.Step(secondaryWorld);
        Check("副炮：可自动锁定 AutoSecondaryOnly 巡逻舰", escort.FireRequested);

        // 护航舰暴露跟随主舰：主舰高暴露、护航舰零暴露时仍应被敌方发现。
        var exposureSpec = AssistSpec("exposure.escort", ownerId, enemyId, 600f, "Survive");
        var exposureWorld = new CombatWorld
        {
            Spec = exposureSpec,
            Clock = new SimClock(0, exposureSpec.FixedStep)
        };
        var observerStats = new ResolvedShipStats(
            200f, 20f, 30f, 10f, 300f, 300f, 3f, 50f, 2f, 0.3f,
            0.3f, ManeuverProfile.Default, 1f, PowerProfile.Default,
            ArmorProfile.Default, ShieldProfile.DefaultFor(0f), OverloadProfile.DefaultFor(50f),
            null, 0.3f, new DetectionProfile(2f, 2f, 2f, 0f, 0f, 0f, 2000f, 2000f, 2000f));
        var zeroExposureStats = new ResolvedShipStats(
            200f, 20f, 30f, 10f, 300f, 300f, 3f, 50f, 2f, 0.3f,
            0.3f, ManeuverProfile.Default, 1f, PowerProfile.Default,
            ArmorProfile.Default, ShieldProfile.DefaultFor(0f), OverloadProfile.DefaultFor(50f),
            null, 0.3f, new DetectionProfile(1f, 1f, 1f, 0f, 0f, 0f, 900f, 350f, 2500f));
        var flagship = new CombatShip
        {
            Id = new EntityId("exp.flag"), IsAlly = true,
            UnitKind = UnitKind.Core, Role = CombatSquadRole.Flagship, SquadIndex = 0,
            Stats = builtinShips.Get("ship.g_cruiser"), Hull = 800f,
            Pos = new Vec3(0f, 0f, 500f)
        };
        var followEscort = new CombatShip
        {
            Id = new EntityId("exp.escort"), IsAlly = true,
            UnitKind = UnitKind.Escort, Role = CombatSquadRole.Escort, SquadIndex = 0,
            Stats = zeroExposureStats, Hull = zeroExposureStats.MaxHull,
            Pos = new Vec3(0f, 0f, 500f)
        };
        var enemyObserver = new CombatShip
        {
            Id = new EntityId("exp.observer"), IsAlly = false,
            UnitKind = UnitKind.Core, Role = CombatSquadRole.Flagship, SquadIndex = 1,
            Stats = observerStats, Hull = observerStats.MaxHull, Pos = Vec3.Zero
        };
        exposureWorld.Ships.Add(flagship);
        exposureWorld.Ships.Add(followEscort);
        exposureWorld.Ships.Add(enemyObserver);
        DetectionSystem.Step(exposureWorld);
        var escortRecord = DetectionSystem.TryGetRecord(exposureWorld, followEscort.Id, false);
        Check("视野：护航舰暴露跟随同分队主舰",
            escortRecord != null && escortRecord.State == VisibilityState.Detected);

        var wingStats = builtinShips.Get("ship.u_wingman");
        Check("武器：僚机炮座使用 Secondary 类型",
            wingStats.Turrets.Length > 0 && wingStats.Turrets[0].Kind == WeaponKind.Secondary);
        string shipsDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../content/ships"));
        string wingJson = File.ReadAllText(Path.Combine(shipsDir, "u_wingman.json"));
        // 制导炮弹数据层已解锁：Missile/HeatMarker 能被解析成对应炮座种类。
        string missileJson = wingJson.Replace("\"weaponKind\": \"Secondary\"", "\"weaponKind\": \"Missile\"");
        string ignoredId;
        ResolvedShipStats missileStats;
        string[] weaponErrors;
        bool missileParsed = ShipConfigParser.TryParse(missileJson,
            out ignoredId, out missileStats, out weaponErrors);
        Check("武器：制导炮弹 Missile 能被配置层解析",
            missileParsed && missileStats.Turrets.Length > 0 &&
            missileStats.Turrets[0].Kind == WeaponKind.Missile,
            string.Join(" ", weaponErrors));
        // 仍未实现的投送（Area）必须拒绝，保留"未实现不静默放行"的闸门。
        string areaJson = wingJson.Replace("\"weaponKind\": \"Secondary\"", "\"weaponKind\": \"Area\"");
        ResolvedShipStats ignoredStats;
        bool areaParsed = ShipConfigParser.TryParse(areaJson,
            out ignoredId, out ignoredStats, out weaponErrors);
        Check("武器：未实现的 WeaponKind(Area) 被配置层拒绝",
            !areaParsed && string.Join(" ", weaponErrors).Contains("尚未实现"),
            string.Join(" ", weaponErrors));
    }


    // === 11b. 制导炮弹与热标记（行为层） ===
    private static void TestGuidedWeaponsAndHeatMark()
    {
        var stats = ResolvedShipStats.Default;
        var det = new DetectionProfile(1f, 1f, 1f, 0.5f, 0.2f, 0.5f, 900f, 350f, 2500f);

        // 热标记：只抬高 thermal，不抬高 optical；到期恢复。
        {
            var target = new CombatShip { Id = new EntityId("tm.target"), Stats = stats };
            var beforeOptical = DetectionSystem.OpticalExposure(null, target, det, 0f);
            var beforeThermal = DetectionSystem.ThermalExposure(target, det, 0f);
            CountermeasureSystem.ApplyHeatMark(target, 0.5f, 8f, 0f);
            var markedOptical = DetectionSystem.OpticalExposure(null, target, det, 1f);
            var markedThermal = DetectionSystem.ThermalExposure(target, det, 1f);
            Check("热标记：只抬高热暴露、不影响光暴露",
                markedThermal > beforeThermal + 0.4f && Math.Abs(markedOptical - beforeOptical) < 0.2f,
                "热 " + beforeThermal.ToString("0.00") + "→" + markedThermal.ToString("0.00") +
                " 光 " + beforeOptical.ToString("0.00") + "→" + markedOptical.ToString("0.00"));
            var expired = DetectionSystem.ThermalExposure(target, det, 9f);
            Check("热标记：到期后热暴露恢复", Math.Abs(expired - beforeThermal) < 0.01f,
                expired.ToString("0.00"));
            // 弱标记不能延长旧强标记的有效期（污染 bug）。
            var t2 = new CombatShip { Id = new EntityId("tm.target2"), Stats = stats };
            CountermeasureSystem.ApplyHeatMark(t2, 1.0f, 8f, 0f);
            CountermeasureSystem.ApplyHeatMark(t2, 0.3f, 8f, 7f);
            var afterWeak = DetectionSystem.ThermalExposure(t2, det, 9f);
            // 弱标记整体接管：t=9 应体现弱强度 0.3（base 0.2 + 0.3 = 0.5），
            // 旧 bug 会因强度停在 1.0 而得到 1.2。
            Check("热标记：弱标记不继承旧强标记强度", Math.Abs(afterWeak - 0.5f) < 0.01f,
                "t=9 暴露=" + afterWeak.ToString("0.00"));
        }

        // 制导弹：直线段结束后进入寻的，速度方向转向目标。
        {
            var w = new CombatWorld
            {
                Clock = new SimClock(0, 1f / 30f),
                Spec = new BattleStartSpec { RandomSeed = 20261122, FixedStep = 1f / 30f },
                Rng = new DeterministicRandom(20261122)
            };
            var target = new CombatShip
            {
                Id = new EntityId("g.target"), IsAlly = false, Stats = stats,
                Pos = new Vec3(80f, 0f, 100f)
            };
            target.Hull = target.Stats.MaxHull;
            w.Ships.Add(target);
            var shell = new Projectile
            {
                Id = new EntityId("g.shell"), OwnerId = new EntityId("ally"), FromAlly = true,
                Pos = Vec3.Zero, PrevPos = Vec3.Zero, Vel = new Vec3(0f, 0f, 100f),
                Damage = 10f, Channel = DamageChannel.Kinetic, MaxRangeKm = 1000f,
                Alive = true, Guided = true, LaunchedByWingman = false,
                TargetId = target.Id, GuidedFlightKm = 20f, HomingRangeKm = 0f
            };
            w.Shells.Add(shell);
            var startDir = shell.Vel.Normalized;
            for (int i = 0; i < 60; i++) ProjectileSystem.Step(w, w.Spec.FixedStep);
            Check("制导弹：直飞后进入寻的并转向目标",
                shell.HomingActive && Vec3.Dot(shell.Vel.Normalized, startDir) < 0.999f,
                "homing=" + shell.HomingActive);
        }

        // 掉头能力：目标在弹丸正后方时必须能调头（旧 lerp 实现 sinθ→0 会卡死）。
        {
            var w = new CombatWorld
            {
                Clock = new SimClock(0, 1f / 30f),
                Spec = new BattleStartSpec { RandomSeed = 5, FixedStep = 1f / 30f },
                Rng = new DeterministicRandom(5)
            };
            var behind = new CombatShip { Id = new EntityId("behind"), IsAlly = false, Stats = stats };
            behind.Hull = behind.Stats.MaxHull; behind.Pos = new Vec3(0f, 0f, -100f); // 正后方
            w.Ships.Add(behind);
            var backShell = new Projectile
            {
                Id = new EntityId("back.m"), OwnerId = new EntityId("ally"), FromAlly = true,
                Pos = Vec3.Zero, Vel = new Vec3(0f, 0f, 100f), Damage = 10f,
                MaxRangeKm = 2000f, Alive = true, Guided = true, LaunchedByWingman = false,
                TargetId = behind.Id, GuidedFlightKm = 0f, HomingActive = true
            };
            w.Shells.Add(backShell);
            // 25°/s 掉头 180° 需 7.2s ≈ 216 tick；先验证中途确实在转（旧 lerp 实现会卡在 dot≈1）。
            for (int i = 0; i < 90; i++) ProjectileSystem.Step(w, w.Spec.FixedStep);
            float midDot = Vec3.Dot(backShell.Vel.Normalized, new Vec3(0f, 0f, 1f));
            for (int i = 0; i < 130; i++) ProjectileSystem.Step(w, w.Spec.FixedStep);
            float endDot = Vec3.Dot(backShell.Vel.Normalized, new Vec3(0f, 0f, 1f));
            Check("制导弹：目标在正后方时能掉头",
                midDot < 0.3f && endDot < 0f,
                "mid=" + midDot.ToString("0.00") + " end=" + endDot.ToString("0.00"));
        }

        // 热诱弹：主舰制导弹在诱饵附近被脱把；僚机自锁弹不受影响。
        {
            var w = new CombatWorld
            {
                Clock = new SimClock(0, 1f / 30f),
                Spec = new BattleStartSpec { RandomSeed = 7, FixedStep = 1f / 30f },
                Rng = new DeterministicRandom(7)
            };
            var target = new CombatShip
            {
                Id = new EntityId("d.target"), IsAlly = false, Stats = stats,
                Pos = new Vec3(0f, 0f, 100f)
            };
            target.Hull = target.Stats.MaxHull;
            w.Ships.Add(target);
            // 目标自带强诱饵，保证脱把概率判定稳定命中。
            w.HeatFlares.Add(new HeatFlareDecoy
            {
                Id = new EntityId("flare"), OwnerId = target.Id, Pos = target.Pos,
                Strength = 1f, SpawnedAt = 0f, ExpiresAt = 999f
            });
            var allyMissile = new Projectile
            {
                Id = new EntityId("ally.m"), OwnerId = new EntityId("ally"), FromAlly = true,
                Pos = Vec3.Zero, Vel = new Vec3(0f, 0f, 100f), Damage = 10f,
                MaxRangeKm = 1000f, Alive = true, Guided = true, LaunchedByWingman = false,
                TargetId = target.Id, GuidedFlightKm = 0f, HomingActive = true
            };
            var wingMissile = new Projectile
            {
                Id = new EntityId("wing.m"), OwnerId = new EntityId("wing"), FromAlly = true,
                Pos = Vec3.Zero, Vel = new Vec3(0f, 0f, 100f), Damage = 10f,
                MaxRangeKm = 1000f, Alive = true, Guided = true, LaunchedByWingman = true,
                TargetId = target.Id, GuidedFlightKm = 0f, HomingRangeKm = 1000f, HomingActive = false
            };
            w.Shells.Add(allyMissile); w.Shells.Add(wingMissile);
            for (int i = 0; i < 40; i++) ProjectileSystem.Step(w, w.Spec.FixedStep);
            Check("热诱弹：主舰制导弹被脱把，僚机自锁弹不受影响",
                allyMissile.Decoyed && !wingMissile.Decoyed,
                "ally=" + allyMissile.Decoyed + " wing=" + wingMissile.Decoyed);
        }

        // 确定性：同种子两次制导飞行逐位一致。
        {
            var runA = RunGuidedTrace();
            var runB = RunGuidedTrace();
            Check("制导弹：同种子两次飞行轨迹逐位一致",
                runA == runB && runA.Length > 0, runA);
        }

        // 僚机技能绑定舰体：驱逐舰可放制导僚机、不可放标记僚机；巡洋舰反之。
        {
            string shipsDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../content/ships"));
            string skillDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../content/skill_units"));
            var catalog = ShipCatalog.LoadDirectory(shipsDir, out _);
            var units = SkillUnitCatalog.LoadDirectory(skillDir, catalog, out _);
            var spec = new BattleStartSpec
            {
                RandomSeed = 1, FixedStep = 1f / 30f,
                BattlefieldCenterKm = Vec3.Zero, BattlefieldRadiusKm = 1000f,
                SkillUnits = units.All
            };
            var w = new CombatWorld { Clock = new SimClock(0, 1f / 30f), Spec = spec };
            var destroyer = new CombatShip { Id = new EntityId("destroyer"), DefinitionId = new ContentId("ship.d_destroyer"), Stats = catalog.Get("ship.d_destroyer") };
            var cruiser = new CombatShip { Id = new EntityId("cruiser"), DefinitionId = new ContentId("ship.g_cruiser"), Stats = catalog.Get("ship.g_cruiser") };
            destroyer.Hull = destroyer.Stats.MaxHull; cruiser.Hull = cruiser.Stats.MaxHull;
            w.Ships.Add(destroyer); w.Ships.Add(cruiser);

            var guideOk = SkillUnitSystem.ValidateDeploy(w, destroyer.Id, "skill.guidance_wingman", 0f, 0f, 100f);
            var guideBad = SkillUnitSystem.ValidateDeploy(w, cruiser.Id, "skill.guidance_wingman", 0f, 0f, 100f);
            var markOk = SkillUnitSystem.ValidateDeploy(w, cruiser.Id, "skill.marker_wingman", 0f, 0f, 100f);
            var markBad = SkillUnitSystem.ValidateDeploy(w, destroyer.Id, "skill.marker_wingman", 0f, 0f, 100f);
            var patrolAny = SkillUnitSystem.ValidateDeploy(w, destroyer.Id, "skill.patrol_craft", 0f, 0f, 100f);
            Check("技能绑定：驱逐舰可放制导僚机、巡洋舰不可",
                guideOk.Success && !guideBad.Success && guideBad.Error.Code == "SKILL_OWNER_MISMATCH",
                "ok=" + guideOk.Error.Code + " bad=" + guideBad.Error.Code);
            Check("技能绑定：巡洋舰可放标记僚机、驱逐舰不可",
                markOk.Success && !markBad.Success && markBad.Error.Code == "SKILL_OWNER_MISMATCH",
                "ok=" + markOk.Error.Code + " bad=" + markBad.Error.Code);
            Check("技能绑定：未写绑定的巡逻舰任意主舰可放", patrolAny.Success, patrolAny.Error.Code);
        }
    }

    private static string RunGuidedTrace()
    {
        var stats = ResolvedShipStats.Default;
        var w = new CombatWorld
        {
            Clock = new SimClock(0, 1f / 30f),
            Spec = new BattleStartSpec { RandomSeed = 99, FixedStep = 1f / 30f },
            Rng = new DeterministicRandom(99)
        };
        var t = new CombatShip { Id = new EntityId("t"), IsAlly = false, Stats = stats };
        t.Hull = t.Stats.MaxHull; t.Pos = new Vec3(30f, 10f, 200f);
        w.Ships.Add(t);
        w.HeatFlares.Add(new HeatFlareDecoy
        {
            Id = new EntityId("f"), OwnerId = t.Id, Pos = t.Pos,
            Strength = 1f, SpawnedAt = 0f, ExpiresAt = 999f
        });
        var m = new Projectile
        {
            Id = new EntityId("m"), OwnerId = new EntityId("a"), FromAlly = true,
            Pos = Vec3.Zero, Vel = new Vec3(0f, 0f, 100f), Damage = 10f,
            MaxRangeKm = 2000f, Alive = true, Guided = true,
            TargetId = t.Id, GuidedFlightKm = 0f, HomingActive = true
        };
        w.Shells.Add(m);
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < 30; i++)
        {
            ProjectileSystem.Step(w, w.Spec.FixedStep);
            sb.Append(m.Pos.X.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture)).Append(',')
              .Append(m.Pos.Z.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture)).Append(m.Decoyed ? 'D' : 'G').Append(';');
        }
        return sb.ToString();
    }

    // === 12. 对抗措施：热诱弹状态、电磁干扰与主动探测 ===
    private static void TestCountermeasuresAndSensors()
    {
        string dir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../content/countermeasures"));
        var catalog = CountermeasureCatalog.LoadDirectory(dir, out var errors);
        Check("对抗措施：配置全部可解析",
            errors.Length == 0 && catalog.All.Length >= 2, string.Join("; ", errors));
        catalog.TryGet("cm.heat_flare", out var flareDef);
        catalog.TryGet("cm.electromagnetic_jam", out var jamDef);
        Check("对抗措施：热诱弹与电磁干扰参数正确",
            flareDef != null && flareDef.Kind == CountermeasureKind.HeatFlare &&
            flareDef.HeatFlareCount == 6 &&
            jamDef != null && jamDef.Kind == CountermeasureKind.ElectromagneticJam &&
            Math.Abs(jamDef.ElectromagneticExposureMultiplier - 0.35f) < 1e-6f);

        var ownerId = new EntityId("cm.owner");
        var enemyId = new EntityId("cm.enemy");

        // 热诱弹只生成诱饵实体，不进入 Ships / 视野，不影响命中率（制导弹尚未实现）。
        var flareSpec = AssistSpec("cm.flare", ownerId, enemyId, 600f, "Survive");
        flareSpec.Countermeasures = CountermeasureCatalog.Builtin.All;
        var flareRt = new CombatRuntime();
        flareRt.Initialize(flareSpec);
        var activateFlare = flareRt.Submit(new ActivateCountermeasureCommand
        {
            ShipId = ownerId, DefinitionId = "cm.heat_flare"
        });
        flareRt.Step();
        var flareSnap = flareRt.ReadSnapshot();
        bool flareLeakedIntoShips = false;
        for (int i = 0; i < flareSnap.Ships.Length; i++)
            if (flareSnap.Ships[i].ShipId.ToString().Contains(".flare.")) flareLeakedIntoShips = true;
        bool activeFlare = false;
        for (int i = 0; i < flareSnap.Countermeasures.Length; i++)
            if (flareSnap.Countermeasures[i].ShipId == ownerId &&
                flareSnap.Countermeasures[i].Kind == CountermeasureKind.HeatFlare &&
                flareSnap.Countermeasures[i].Active) activeFlare = true;
        Check("热诱弹：生成独立诱饵且不进入舰船 / 视野",
            activateFlare.Success && flareSnap.HeatFlares.Length == flareDef.HeatFlareCount &&
            activeFlare && !flareLeakedIntoShips,
            "flares=" + flareSnap.HeatFlares.Length + " active=" + activeFlare);
        var flareAgain = flareRt.Submit(new ActivateCountermeasureCommand
        {
            ShipId = ownerId, DefinitionId = "cm.heat_flare"
        });
        Check("热诱弹：冷却期间不能重复释放",
            !flareAgain.Success && flareAgain.Error.Code == "COUNTERMEASURE_COOLDOWN",
            flareAgain.Error.Code);

        // 电磁干扰降低自身电磁暴露：影响敌方视角对本舰的接触，而不是玩家视角里的敌舰。
        var jamSpec = AssistSpec("cm.jam", ownerId, enemyId, 600f, "Survive");
        jamSpec.Enemies[0].Role = CombatSquadRole.Flagship;
        jamSpec.Enemies[0].Spawn = new SpawnPoint(0f, 0f, 1500f, 180f, 0f, 0f);
        jamSpec.Countermeasures = CountermeasureCatalog.Builtin.All;
        var jamWorld = new CombatWorld { Spec = jamSpec, Clock = new SimClock(0, jamSpec.FixedStep) };
        var jamOwner = new CombatShip
        {
            Id = ownerId, IsAlly = true, UnitKind = UnitKind.Core,
            LockPermission = LockPermission.RegularLockable,
            Role = CombatSquadRole.Flagship, SquadIndex = 0,
            Stats = ShipCatalog.Builtin.Get("ship.d_destroyer"),
            Hull = ShipCatalog.Builtin.Get("ship.d_destroyer").MaxHull,
            Energy = ShipCatalog.Builtin.Get("ship.d_destroyer").Power.Capacity,
            Pos = Vec3.Zero
        };
        var jamObserver = new CombatShip
        {
            Id = enemyId, IsAlly = false, UnitKind = UnitKind.Core,
            LockPermission = LockPermission.RegularLockable,
            Role = CombatSquadRole.Flagship, SquadIndex = 1,
            Stats = ShipCatalog.Builtin.Get("ship.d_destroyer"),
            Hull = ShipCatalog.Builtin.Get("ship.d_destroyer").MaxHull,
            Pos = new Vec3(0f, 0f, 1500f)
        };
        jamWorld.Ships.Add(jamOwner);
        jamWorld.Ships.Add(jamObserver);
        DetectionSystem.Step(jamWorld);
        var beforeJam = DetectionSystem.TryGetRecord(jamWorld, ownerId, false);
        Check("电磁干扰：干扰前敌方视角可发现且可火控",
            beforeJam != null && beforeJam.State == VisibilityState.Detected && beforeJam.CanLockThisTick,
            beforeJam == null ? "no record" : beforeJam.State.ToString());

        CountermeasureSystem.Activate(jamWorld, jamOwner, jamDef);
        jamWorld.Clock = new SimClock(1, jamSpec.FixedStep);
        DetectionSystem.Step(jamWorld);
        var afterJam = DetectionSystem.TryGetRecord(jamWorld, ownerId, false);
        Check("电磁干扰：激活后自身电磁暴露降低且敌方接触衰减",
            afterJam != null && afterJam.State != VisibilityState.Detected && !afterJam.CanLockThisTick,
            afterJam == null ? "unknown" : afterJam.State.ToString());

        var jamRt = new CombatRuntime();
        jamRt.Initialize(jamSpec);
        var activateJam = jamRt.Submit(new ActivateCountermeasureCommand
        {
            ShipId = ownerId, DefinitionId = "cm.electromagnetic_jam"
        });
        jamRt.Step();
        var jamSnap = jamRt.ReadSnapshot();
        bool jamActive = false;
        for (int i = 0; i < jamSnap.Countermeasures.Length; i++)
            if (jamSnap.Countermeasures[i].ShipId == ownerId &&
                jamSnap.Countermeasures[i].Kind == CountermeasureKind.ElectromagneticJam &&
                jamSnap.Countermeasures[i].Active) jamActive = true;
        Check("电磁干扰：命令激活并写入快照",
            activateJam.Success && jamActive);

        // 主动探测提升观察者电磁传感器，同时也提高本舰作为目标时的电磁暴露。
        var sensorSpec = AssistSpec("cm.sensor", ownerId, enemyId, 600f, "Survive");
        sensorSpec.Enemies[0].Role = CombatSquadRole.Flagship;
        sensorSpec.Enemies[0].Spawn = new SpawnPoint(0f, 0f, 2700f, 180f, 0f, 0f);
        var sensorRt = new CombatRuntime();
        sensorRt.Initialize(sensorSpec);
        sensorRt.Step();
        var beforeSensor = sensorRt.ReadSnapshot();
        ShipSnapshot sensorTargetBefore = null;
        for (int i = 0; i < beforeSensor.Ships.Length; i++)
            if (beforeSensor.Ships[i].ShipId == enemyId) sensorTargetBefore = beforeSensor.Ships[i];
        Check("主动探测：默认仅接触不可火控",
            sensorTargetBefore != null && sensorTargetBefore.Visibility == VisibilityState.Detected &&
            !sensorTargetBefore.CanLock,
            sensorTargetBefore == null ? "no target" : sensorTargetBefore.CanLock.ToString());

        var setActive = sensorRt.Submit(new SetSensorModeCommand
        {
            ShipId = ownerId, Mode = SensorMode.Active
        });
        sensorRt.Step();
        var afterSensor = sensorRt.ReadSnapshot();
        ShipSnapshot sensorOwnerAfter = null, sensorTargetAfter = null;
        for (int i = 0; i < afterSensor.Ships.Length; i++)
        {
            if (afterSensor.Ships[i].ShipId == ownerId) sensorOwnerAfter = afterSensor.Ships[i];
            if (afterSensor.Ships[i].ShipId == enemyId) sensorTargetAfter = afterSensor.Ships[i];
        }
        Check("主动探测：开启后达到火控阈值，快照标记 Active",
            setActive.Success && sensorOwnerAfter != null &&
            sensorOwnerAfter.SensorMode == SensorMode.Active &&
            sensorTargetAfter != null && sensorTargetAfter.CanLock);
    }

    private static void TestSkillBarGesturesAndWeaponFilter()
    {
        // 多形态槽：短按（未到 0.8 s 松开）只在松开时返回 1；按住到 0.8 s 返回 2 且只触发一次。
        var shortPress = new HoldGesture();
        int shortDown = shortPress.Step(true, true, false, 10f);
        int shortHold = shortPress.Step(false, true, false, 10.4f);
        float half = shortPress.Progress(10.4f);
        int shortUp = shortPress.Step(false, false, true, 10.5f);
        Check("多形态槽：0.8 s 内松开只触发短按切换",
            shortDown == 0 && shortHold == 0 && Math.Abs(half - 0.5f) < 1e-4f && shortUp == 1,
            half.ToString("0.000"));

        var longPress = new HoldGesture();
        longPress.Step(true, true, false, 0f);
        int longAt = longPress.Step(false, true, false, 0.8f);
        int longAgain = longPress.Step(false, true, false, 3f);
        int longUp = longPress.Step(false, false, true, 3.1f);
        Check("多形态槽：按住到 0.8 s 只触发一次长按",
            longAt == 2 && longAgain == 0 && longUp == 0);

        // 武器槽切换通过 FireCommand.OnlyKind 限定炮种：选光束时实体炮不响，切回主炮时光束不再蓄力。
        const float dt = 1f / 30f;
        var destroyer = ShipCatalog.Builtin.Get("ship.d_destroyer");
        var w = new CombatWorld { Clock = new SimClock(0, dt) };
        var source = new CombatShip
        {
            Id = new EntityId("filter.source"), IsAlly = true, Stats = destroyer,
            Attitude = Quat.Identity, Hull = destroyer.MaxHull, Energy = destroyer.Power.Capacity
        };
        var target = new CombatShip
        {
            Id = new EntityId("filter.target"), Pos = new Vec3(0f, 0f, 60f),
            Stats = ShipCatalog.Builtin.Get("ship.a_patrol"), Attitude = Quat.Identity,
            Hull = 120f, HasShield = false
        };
        w.Ships.Add(source); w.Ships.Add(target);
        DetectionSystem.Seed(w);
        source.ResetTurrets();
        source.LockedTargetId = target.Id;

        source.FireRequested = true;
        source.FireOnlyKind = WeaponKind.Beam;
        WeaponSystem.Step(w, dt);
        bool beamOnly = w.Shells.Count == 0 && source.TurretReload[0] == 0f &&
            source.TurretCharges[1].Elapsed > 0f;

        source.FireRequested = true;
        source.FireOnlyKind = WeaponKind.Cannon;
        WeaponSystem.Step(w, dt);
        Check("武器过滤：OnlyKind 只让指定炮种响应开火",
            beamOnly && w.Shells.Count == 1 && source.TurretCharges[1].Elapsed == 0f &&
            source.TurretReload[0] > 0f,
            "beamOnly=" + beamOnly + " shells=" + w.Shells.Count +
            " charge=" + source.TurretCharges[1].Elapsed.ToString("0.000"));

        // 武器槽固定三形态：主炮 → 镭射炮 → 制导炮弹；没装该炮种的舰也要给出形态（由 HUD 灰调）。
        WeaponKind[] noneForms = BattleHudData.WeaponForms(null);
        Check("武器槽：无舰时仍给出固定三形态 主炮/镭射炮/制导炮弹",
            noneForms.Length == 3 && noneForms[0] == WeaponKind.Cannon &&
            noneForms[1] == WeaponKind.Beam && noneForms[2] == WeaponKind.Secondary,
            "forms=" + string.Join(",", noneForms));

        // 舰体剪影：主舰按舰型分流，未知舰退到战列舰（旗舰）/ 巡逻舰（非旗舰）；旧 flagship / light 已删
        Check("舰体剪影：战列舰、巡洋舰、驱逐舰、巡逻舰按舰型分流",
            BattleIconIds.ResolveShipId(new ContentId("ship.g_cruiser"), true, UnitKind.Core) == BattleIconIds.Cruiser &&
            BattleIconIds.ResolveShipId(new ContentId("ship.d_destroyer"), true, UnitKind.Core) == BattleIconIds.Destroyer &&
            BattleIconIds.ResolveShipId(new ContentId("ship.a_patrol"), false, UnitKind.Core) == BattleIconIds.Patrol &&
            BattleIconIds.ResolveShipId(new ContentId("ship.unknown.main"), true, UnitKind.Core) == BattleIconIds.Battleship &&
            BattleIconIds.ResolveShipId(new ContentId("ship.unknown.small"), false, UnitKind.Core) == BattleIconIds.Patrol);

        // 舰模 Prefab 映射：三舰 + 僚机前缀 + 护航舰，未知舰退旗舰。ship.u_* 覆盖四种僚机/临时小舰。
        Check("舰模 Prefab：巡洋舰/驱逐舰/僚机/护航舰/兜底按 ID 分流",
            ShipView.PrefabResourceFor("ship.g_cruiser") == ShipView.CruiserPrefabResource &&
            ShipView.PrefabResourceFor("ship.d_destroyer") == ShipView.DestroyerPrefabResource &&
            ShipView.PrefabResourceFor("ship.u_wingman") == ShipView.WingmanPrefabResource &&
            ShipView.PrefabResourceFor("ship.u_guidance_wingman") == ShipView.WingmanPrefabResource &&
            ShipView.PrefabResourceFor("ship.u_marker_wingman") == ShipView.WingmanPrefabResource &&
            ShipView.PrefabResourceFor("ship.u_patrol_craft") == ShipView.WingmanPrefabResource &&
            ShipView.PrefabResourceFor("ship.a_patrol") == ShipView.EscortPrefabResource &&
            ShipView.PrefabResourceFor("ship.unknown") == ShipView.FlagshipPrefabResource &&
            ShipView.PrefabResourceFor(null) == ShipView.FlagshipPrefabResource,
            "cruiser=" + ShipView.PrefabResourceFor("ship.g_cruiser") +
            " destroyer=" + ShipView.PrefabResourceFor("ship.d_destroyer") +
            " wingman=" + ShipView.PrefabResourceFor("ship.u_wingman") +
            " escort=" + ShipView.PrefabResourceFor("ship.a_patrol") +
            " fallback=" + ShipView.PrefabResourceFor("ship.unknown"));
    }

}
