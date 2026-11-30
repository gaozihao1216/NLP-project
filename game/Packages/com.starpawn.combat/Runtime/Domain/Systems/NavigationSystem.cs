// 分队导航：主舰执行到达链（转向/航行/制动/到达），副舰做编队保持；
// 两者共用一层**陨石避让**（预测检测 → 提前减速 → 持久化绕行航点 → 受阻反馈）。
//
// 寻址单位是分队，执行者是主舰（2026-11-30 用户确认的设计：分队机动性由主舰决定，
// 副舰在主舰周围保持相对位置不变）。编队保持是副舰的**常态行为**——主舰被操舵或
// 执行导航时副舰自动跟随，不需要额外的命令。
//
// 执行槽位：紧跟 AssistSystem.Step 之后、MovementSystem.ResolveAppliedInput 之前。
// 导航激活时先结束辅助模式（ApplyMode(Off)），再把目标方向写进同一组自动朝向字段
// （AssistTargetDir/AssistTargetRate），推力直接写 ThrustSetpoint——三层操舵模型不动：
// 导航只是「自动朝向」层的另一个生产者，能源照常计费，MovementSystem 无感知。
//
// 控制律（v3，关键决策：**减速用负档反推，不掉头**）：
//
//   早期版本让舰先转向速度反方向再正推减速——那是 Brake 模式的做法，对导航是灾难：
//   巡洋舰偏航只有 2°/s，180° 掉头要 90 s，期间以 2 km/s 漂移 180 km，
//   任何「可行速度」公式都会因掉头滑移而把近场速度压到爬行，实测 ±120 km 永久极限环。
//   而 MovementSystem 的负档位本来就是反推（accel = Forward·a·thrust，thrust<0 即反向），
//   于是减速分支改成：**舰首保持指向目标，负档反推**——不掉头、不侧滑、炮口始终对准
//   目标方向，代价只是负档 1.4 倍的能源惩罚（导航场景完全可接受）。
//
//   期望接近速度 desiredSpeed = min(限速, sqrt(2·a·d) − 滞后余量, d/Tau, 避让限速)
//     · sqrt 项：反推理想减速曲线，滞后余量 = 0.5·a·Tresp 补偿控制器跟踪延迟
//     · d/Tau 项：近场指数收敛，保证到达容差可达
//   分两个分支，朝向都指向目标，不会互相翻转：
//     · 闭合速度超过期望 → 制动分支：负档反推（Braking）
//     · 否则 → 加速分支：正档推进（Cruising）
//   朝向未对准（>6°）时推力归零先摆正（Turning），与辅助系统同款滞回。
//
// 陨石避让（v4 新增，与 AsteroidCollisionSystem 的实体碰撞配套）：
//
//   单纯改变朝向不能及时改变速度方向——真空惯性运动、转向又慢，检测太短时即使已经
//   绕向侧面仍会沿原速度撞上去。所以检测与响应分两层：
//     · 预测检测：沿**当前速度方向**扫掠「刹车距离 + 反应漂移」，加上「当前位置 → 目标」
//       的路线检查，两处任一命中膨胀陨石球（半径 + 舰体半径 + 余量）即视为有威胁；
//     · 响应：先压安全航速（到石面的刹车曲线），再选绕行航点——航点放在膨胀球面外
//       1.05 倍处，并**验证「当前位置 → 航点」线段本身不穿球**（只把航点放到球外
//       并不能保证通往它的路线安全）；一侧不通换另一侧，两侧都不通 = 受阻（Blocked，
//       减速等待并向上反馈）。
//   绕行侧（+1/-1）一旦选定就持久保存，同一块石头反复触发不会每帧左右横跳；
//   石头被炮火削没或「离石足够远且路线重新无阻」时解除绕行（滞回，防抖）。
//   主舰与副舰跑同一套逻辑：副舰必要时临时偏离编队点绕行，安全通过后自动恢复保持。
//   局部避让只覆盖单块、稀疏陨石；密集障碍或无法脱困时减速等待并报告 Blocked，
//   是否需要完整寻路由验收（单障碍/陨石簇/编队偏置路径）后再定。
//
// 真空无阻力：副舰速度匹配后编队跟随近零耗电，只有修正才花钱。

using System;
using StarPawn.Combat.Contracts;
using StarPawn.Foundation;

namespace StarPawn.Combat.Domain.Systems
{
    public static class NavigationSystem
    {
        private const float Rad2Deg = 57.29578f;

        // ---- 阈值（集中定义，要调就改这里） ----

        /// <summary>到达的位置容差（km）。位置与速度**同时**达标才算到达。</summary>
        public const float ArrivePosTolKm = 1.0f;
        /// <summary>
        /// 到达的速度容差（km/s）。近场期望速度含跟踪滞后补偿、控制器又有约 1.2 倍的
        /// 跟踪滞后，判据取 0.1 km/s（= 100 m/s），否则永远差一点到不了。
        /// </summary>
        public const float ArriveSpeedCheckKps = 0.1f;
        /// <summary>
        /// 近场接近时间常数（秒）：期望速度 = d / 该值。反推制动是即时响应（不用掉头），
        /// 没有滑移下限约束，取 14 s 保证近场平滑收敛、不与刹车曲线打架。
        /// </summary>
        public const float ArriveTauSec = 14f;
        /// <summary>航行 → 转向 的朝向误差上限（度）：摆不正就先别推，推了只会侧滑。</summary>
        public const float TurnEnterErrDeg = 6f;
        /// <summary>编队保持的收敛时间常数（秒）：期望速度 = d / 该值（副舰同款近场收敛）。</summary>
        public const float HoldTauSec = 14f;
        /// <summary>推力响应时间（秒）：推力档位 ≈ 速度误差 / (最大加速度 × 该值)。</summary>
        public const float ThrustResponseSec = 1f;
        /// <summary>
        /// 编队保持的进入容差（km）：位置误差小于它且速度达标即视为保持中。
        /// 2 km 而不是 0.8——保持球太小的话，副舰会以 0.3–0.45 km/s 在球边缘穿进
        /// 穿出（穿过时速度略超标），永远抓不到同时满足的 tick。
        /// </summary>
        public const float HoldPosTolKm = 2.0f;
        /// <summary>编队保持的速度容差（km/s）：副舰在保持点附近以 ≤0.4 km/s 缓动即算「保持中」。</summary>
        public const float HoldVelCheckKps = 0.4f;

        // ---- 陨石避让阈值 ----

        /// <summary>膨胀球在「陨石半径 + 舰体半径」之外再加的安全余量（km）。</summary>
        public const float AvoidMarginKm = 5f;
        /// <summary>
        /// 解除绕行的滞回系数：离石心超过膨胀半径 × 该值且路线无阻才解除。
        /// 贴着球面飞时会因微小距离抖动反复启停，必须留余量。
        /// </summary>
        public const float AvoidClearFactor = 1.35f;
        /// <summary>
        /// 速度方向预测的额外反应漂移时间（秒）：扫掠终点 = 刹车停点 + 速度 × 该值。
        /// 转向慢的舰需要更早的预警。
        /// </summary>
        public const float ThreatReactionSec = 3f;
        /// <summary>判定「已到达绕行航点」的距离（km），到达且路线无阻即解除绕行。</summary>
        public const float WaypointReachKm = 5f;
        /// <summary>
        /// 航点放在膨胀球面外的倍数。太薄的话，验证通路本身贴着球面，
        /// 控制滞后一削就切进球内（实测撞到击沉）。
        /// </summary>
        public const float WaypointClearFactor = 1.25f;
        /// <summary>
        /// 避让期间的最低过境速度（km/s）。**为什么需要下限**：期望速度曲线按
        /// 「到航点距离」刹车，舰越接近航点速度越低，横向机动分量跟着衰减——
        /// 实测舰漂到石头轴向带时横向偏移不足，沿弦线切入膨胀球（直线验证是安全的，
        /// 飞出来的弧线不是）。保持最低过境速度就是保住横向机动能力。
        /// 仍然受安全航速上限（speedCap）约束：上限更低时以上限为准。
        /// </summary>
        public const float AvoidMinTransitKps = 1.5f;
        /// <summary>受阻（Blocked）时的等待航速（km/s）：基本停船，不熄火不漂走。</summary>
        public const float BlockedSpeedKps = 0.05f;
        /// <summary>速度方向预测的启用下限（km/s）：再慢就是姿态调整，不用预测碰撞。</summary>
        public const float MinNavSpeedKps = 0.05f;
        /// <summary>
        /// 速度方向预测的最小扫掠长度（km）。只扫「刹车距离 + 反应漂移」的话，低速平行
        /// 漂移的威胁要贴到很近才进扫掠范围，转向期间（推力 0）纯靠动量滑行——
        /// 实测副舰以 10.4 km/s 的法向速度撞进陨石。扫够 30 km 才能提前转向规避。
        /// </summary>
        public const float MinSweepKm = 30f;
        /// <summary>
        /// 向量控制律的速度贴合容差（km/s）：速度误差向量短于它视为已贴合期望，滑行。
        /// **必须小于到达球内的期望爬行速度**（d=1 时 desired = d/14 ≈ 0.071）：
        /// 容差 0.15 时，舰以 0.14 km/s 切向滑行的误差恒低于容差——控制器永远不修正，
        /// 舰停在 2.1 km 处慢速绕圈不进入到达球（实测 offset=2.1 卡死的根因）。
        /// </summary>
        public const float CaptureVelTolKps = 0.05f;
        /// <summary>
        /// 径向对齐阈值：速度误差向量与目标线的对齐度超过它（|cos| > 0.8，约 37°）
        /// 视为径向误差，用 ±档位沿目标线消除（不掉头）；否则掉头对准 −vErr。
        /// </summary>
        public const float RadialAlignThreshold = 0.8f;
        /// <summary>
        /// 航点通路验证用的物理余量（km）：验证「当前位置 → 航点」线段时，
        /// 用「石半径 + 舰半径 + 该值」而不是规划用的膨胀半径。正对陨石时，通往
        /// 任何侧向航点的直线都会擦过规划膨胀球（但离石面仍有几公里）——
        /// 用膨胀半径验证会导致两侧航点全部规划失败、误报受阻。
        /// </summary>
        public const float WaypointPathMarginKm = 1.5f;

        /// <summary>
        /// 导航调度入口。槽位在 AssistSystem.Step 之后：对有任务的舰先结束辅助模式，
        /// 再写自动朝向与推力意图——本 tick 参与输入合成 → 能源结算 → 运动积分，不跨 tick。
        /// </summary>
        public static void Step(CombatWorld w, float dt)
        {
            if (w == null) return;

            for (int i = 0; i < w.Ships.Count; i++)
            {
                var s = w.Ships[i];
                if (!s.IsAlive) continue;

                if (s.NavIsEscort)
                {
                    StepEscort(w, s);
                    continue;
                }

                // 主舰：只有命令下发的导航任务才跑到达链。
                if (!s.NavActive) continue;

                if (s.AssistMode != AssistMode.Off)
                    AssistSystem.ApplyMode(s, AssistMode.Off);

                StepFlagship(w, s);
            }
        }

        // ---- 主舰：到达链 ----

        private static void StepFlagship(CombatWorld w, CombatShip s)
        {
            Vec3 target = s.NavTargetKm;
            float distTarget = Vec3.Distance(s.Pos, target);
            float speed = s.Velocity.Length;

            // 到达判定：对**原目标**做（位置与速度同时达标），只看位置会带着残速冲过目标。
            if (distTarget <= ArrivePosTolKm && speed <= ArriveSpeedCheckKps)
            {
                CompleteNav(w, s, "NavArrived",
                    "已到达目标点（偏差 " + distTarget.ToString("0.000") + " km，残速 " +
                    speed.ToString("0.000") + " km/s）");
                return;
            }

            if (s.NavStage == NavStage.None || s.NavStage == NavStage.Arrived)
                s.NavStage = NavStage.Turning;

            float accel = Math.Max(s.Stats.Maneuver.MaxThrustKmS2, 1e-6f);

            // 避让层：可能把本 tick 的追踪目标换成绕行航点，并给出安全航速上限。
            Vec3 goal = ResolveAvoidance(w, s, target, accel, out float speedCap, out bool blocked);
            s.NavBlocked = blocked;

            // 追踪几何全部对着 goal（绕行中 = 航点），到达判定才用原目标。
            Vec3 rel = goal - s.Pos;
            float dist = rel.Length;

            // 期望接近速度：**二次可行速度曲线** v = −Tresp·a + sqrt(Tresp²·a² + 2·a·d)。
            // 这是「以当前速度反推制动（刹车距离 v²/2a）+ 控制器响应滞后漂移（v·Tresp）」
            // 恰好能在剩余距离 d 内停住的最高速度。早期版本用 sqrt(2ad) − 0.5·a·Tresp
            // 做线性滞后补偿，高速下严重欠补偿（二次项没算）——舰带着超额速度冲进
            // 捕获区，过冲后被切向分量带着绕目标转圈。与近场指数收敛、限速取小。
            float vCurve = -ThrustResponseSec * accel +
                (float)Math.Sqrt(ThrustResponseSec * ThrustResponseSec * accel * accel +
                                 2f * accel * dist);
            if (vCurve < 0f) vCurve = 0f;
            float desiredSpeed = Math.Min(Math.Min(s.Stats.MaxSpeedKps, vCurve),
                dist / ArriveTauSec);
            if (desiredSpeed > speedCap) desiredSpeed = speedCap;
            // 避让期间的最低过境速度：保住横向机动能力，不沿弦线漂进膨胀球。
            // 只在上限允许（speedCap 更大）且还没到航点邻域时生效。
            if (s.NavAvoidActive && dist > WaypointReachKm &&
                desiredSpeed < AvoidMinTransitKps && speedCap > AvoidMinTransitKps)
                desiredSpeed = AvoidMinTransitKps;
            if (desiredSpeed < 0f) desiredSpeed = 0f;

            Vec3 relDir = dist > 1e-6f ? rel / dist : s.Attitude.Forward;

            // blocked 只覆盖阶段名，控制照常（期望速度已被压到等待航速）。
            void SetStage(NavStage stage) => s.NavStage = blocked ? NavStage.Blocked : stage;

            // **向量控制律**：目标速度 = relDir × desiredSpeed，把速度误差向量消掉。
            // 标量控制律（只比较速率）有个致命盲区：绕行后侧向掠过目标时，切向速度
            // 恰好等于期望速率——控制器认为「达标」了，实际上方向完全不对，
            // 向心推力把舰锁在半径 ~13 km 的稳定环绕轨道上（实测 400 s 不收敛）。
            ComputeThrustIntent(s, relDir, desiredSpeed, accel, out Vec3 aimDir, out float thrust);
            bool braking = speed > desiredSpeed + ArriveSpeedCheckKps;

            float headingErr = HeadingErrDeg(s, aimDir);
            if (headingErr > TurnEnterErrDeg)
            {
                SetStage(NavStage.Turning);
                AimHeading(s, aimDir);
                s.ThrustSetpoint = 0f;
                return;
            }

            SetStage(braking ? NavStage.Braking : NavStage.Cruising);
            AimHeading(s, aimDir);
            s.ThrustSetpoint = thrust;
        }

        // ---- 副舰：编队保持 ----

        private static void StepEscort(CombatWorld w, CombatShip s)
        {
            CombatShip flagship = FindSquadFlagship(w, s.SquadIndex);
            if (flagship == null)
            {
                // 主舰没了，编队保持失去意义：任务结束，副舰退化为惯性滑行。
                if (s.NavActive || s.NavStage != NavStage.None)
                    EndNav(s, NavEndReason.ShipLost, w, "NavShipLost",
                        "主舰被击沉，编队保持结束");
                return;
            }

            Vec3 holdPoint = flagship.Pos + s.NavFormationOffsetKm;
            s.NavTargetKm = holdPoint;
            if (!s.NavActive)
            {
                // 兜底：Initialize 没跑到的编队成员（例如测试手工构造的世界）。
                s.NavActive = true;
            }

            if (s.AssistMode != AssistMode.Off)
                AssistSystem.ApplyMode(s, AssistMode.Off);

            // 与主舰同一套「位置可行速度」控制律：把编队保持点当目标（它在动，但期望
            // 速度按当前距离重算，刹车曲线保证永远刹得住）。不要镜像主舰速度——
            // 主舰自身机动时镜像会把误差放大成几百 km 的摆动（实测 758 km 的根因）。
            Vec3 relHold = holdPoint - s.Pos;
            float distHold = relHold.Length;
            float speed = s.Velocity.Length;

            if (distHold <= HoldPosTolKm && speed <= HoldVelCheckKps)
            {
                s.NavStage = NavStage.Arrived;
                s.NavBlocked = false;
                s.ThrustSetpoint = 0f;
                ClearHeading(s);
                return;
            }

            float accel = Math.Max(s.Stats.Maneuver.MaxThrustKmS2, 1e-6f);

            // 避让层与主舰完全同款：副舰追踪编队点，必要时临时偏离绕行，安全后恢复。
            Vec3 goal = ResolveAvoidance(w, s, holdPoint, accel, out float speedCap, out bool blocked);
            s.NavBlocked = blocked;

            Vec3 rel = goal - s.Pos;
            float dist = rel.Length;

            // 期望速度与主舰同款：二次可行速度曲线（含响应滞后），近场指数收敛。
            float vCurve = -ThrustResponseSec * accel +
                (float)Math.Sqrt(ThrustResponseSec * ThrustResponseSec * accel * accel +
                                 2f * accel * dist);
            if (vCurve < 0f) vCurve = 0f;
            float desiredSpeed = Math.Min(Math.Min(s.Stats.MaxSpeedKps, vCurve),
                dist / HoldTauSec);
            if (desiredSpeed > speedCap) desiredSpeed = speedCap;
            // 避让期间的最低过境速度：与主舰同款，保住横向机动能力。
            if (s.NavAvoidActive && dist > WaypointReachKm &&
                desiredSpeed < AvoidMinTransitKps && speedCap > AvoidMinTransitKps)
                desiredSpeed = AvoidMinTransitKps;
            if (desiredSpeed < 0f) desiredSpeed = 0f;

            Vec3 relDir = dist > 1e-6f ? rel / dist : s.Attitude.Forward;

            void SetStage(NavStage stage) => s.NavStage = blocked ? NavStage.Blocked : stage;

            // 向量控制律与主舰同款（理由见 StepFlagship 注释）。
            ComputeThrustIntent(s, relDir, desiredSpeed, accel, out Vec3 aimDir, out float thrust);
            bool braking = speed > desiredSpeed + HoldVelCheckKps;

            float headingErr = HeadingErrDeg(s, aimDir);
            if (headingErr > TurnEnterErrDeg)
            {
                SetStage(NavStage.Turning);
                AimHeading(s, aimDir);
                s.ThrustSetpoint = 0f;
                return;
            }

            SetStage(braking ? NavStage.Braking : NavStage.Cruising);
            AimHeading(s, aimDir);
            s.ThrustSetpoint = thrust;
        }

        // ---- 陨石避让（主舰与副舰共用） ----

        /// <summary>
        /// 避让解析：返回本 tick 实际应追踪的目标（原目标或绕行航点），
        /// 并通过 out 参数给出安全航速上限与受阻标志。**每 tick 调一次**，无副作用污染。
        /// </summary>
        private static Vec3 ResolveAvoidance(CombatWorld w, CombatShip s, Vec3 goal, float accel,
            out float speedCap, out bool blocked)
        {
            speedCap = float.MaxValue;
            blocked = false;

            // 当前惯性轨迹上的威胁优先于目标路线，不比较不同线段的归一化 t。
            Obstacle velocityThreat = PredictedThreat(w, s, accel);

            if (s.NavAvoidActive)
            {
                Obstacle rock = FindRock(w, s.NavAvoidObstacleId);
                bool newThreat = velocityThreat != null && velocityThreat.Id != s.NavAvoidObstacleId;
                bool waypointClear = RouteClear(w, s.Pos, s.NavAvoidWaypointKm,
                    s.RadiusKm, WaypointPathMarginKm);
                if (rock == null || !rock.IsAlive || newThreat || !waypointClear)
                {
                    // 障碍变化、另一块陨石威胁实际轨迹、或旧航点路线失效时重新选路。
                    ClearAvoid(s);
                }
                else
                {
                    float inflated = rock.RadiusKm + s.RadiusKm + AvoidMarginKm;
                    bool routeClear = RouteClear(w, s.Pos, goal, s.RadiusKm);
                    bool farEnough = Vec3.Distance(s.Pos, rock.Pos) > inflated * AvoidClearFactor;
                    bool atWaypoint = Vec3.Distance(s.Pos, s.NavAvoidWaypointKm) <= WaypointReachKm;
                    if ((farEnough || atWaypoint) && routeClear && velocityThreat == null)
                    {
                        ClearAvoid(s);
                        return goal;
                    }
                    speedCap = SafeSpeed(s, rock.Pos, inflated, accel);
                    if (atWaypoint && !routeClear)
                    {
                        blocked = true;
                        speedCap = Math.Min(speedCap, BlockedSpeedKps);
                    }
                    return s.NavAvoidWaypointKm;
                }
            }

            Obstacle threat = velocityThreat ?? NearestRockOnSegment(w, s.Pos, goal, s.RadiusKm, out _);

            if (threat == null) return goal;

            // 3) 选侧（持久化）→ 规划航点 → 验证通路。一侧不通换另一侧；
            //    两侧都不通 = 受阻：压到等待航速、置 Blocked 反馈，等局面变化再试。
            int side = s.NavAvoidSide != 0 ? s.NavAvoidSide : ChooseSide(s.Pos, threat.Pos, goal);
            Vec3 waypoint;
            int usedSide;
            if (TryPlanWaypoint(w, s.Pos, threat, goal, side, s.RadiusKm, out waypoint))
                usedSide = side;
            else if (TryPlanWaypoint(w, s.Pos, threat, goal, -side, s.RadiusKm, out waypoint))
                usedSide = -side;
            else
            {
                s.NavAvoidSide = side;
                blocked = true;
                speedCap = BlockedSpeedKps;
                return goal;
            }

            s.NavAvoidSide = usedSide;
            s.NavAvoidActive = true;
            s.NavAvoidWaypointKm = waypoint;
            s.NavAvoidObstacleId = threat.Id;
            speedCap = SafeSpeed(s, threat.Pos,
                threat.RadiusKm + s.RadiusKm + AvoidMarginKm, accel);
            return waypoint;
        }

        private static Obstacle PredictedThreat(CombatWorld w, CombatShip s, float accel)
        {
            float speed = s.Velocity.Length;
            if (speed <= MinNavSpeedKps) return null;
            float stopDist = speed * speed / (2f * Math.Max(accel, 1e-6f)) + speed * ThreatReactionSec;
            Vec3 end = s.Pos + s.Velocity * (Math.Max(MinSweepKm, stopDist) / speed);
            return NearestRockOnSegment(w, s.Pos, end, s.RadiusKm, out _);
        }

        /// <summary>线段 a→b 上最近的膨胀陨石球（命中最早的）。无命中返回 null。</summary>
        private static Obstacle NearestRockOnSegment(CombatWorld w, Vec3 a, Vec3 b,
            float shipRadius, out float bestT)
        {
            bestT = float.MaxValue;
            Obstacle hit = null;
            for (int i = 0; i < w.Rocks.Count; i++)
            {
                var rock = w.Rocks[i];
                if (!rock.IsAlive) continue;
                float inflated = rock.RadiusKm + shipRadius + AvoidMarginKm;
                Vec3 ra = a - rock.Pos;
                Vec3 rb = b - rock.Pos;
                if (SimGeometry.SegmentSphere(ra, rb, inflated, out float t) && t < bestT)
                {
                    bestT = t;
                    hit = rock;
                }
            }
            return hit;
        }

        /// <summary>「当前位置 → 目标」路线是否全程避开所有膨胀陨石球。</summary>
        private static bool RouteClear(CombatWorld w, Vec3 a, Vec3 b, float shipRadius, float margin = AvoidMarginKm)
        {
            for (int i = 0; i < w.Rocks.Count; i++)
            {
                var rock = w.Rocks[i];
                if (!rock.IsAlive) continue;
                float inflated = rock.RadiusKm + shipRadius + margin;
                Vec3 ra = a - rock.Pos;
                Vec3 rb = b - rock.Pos;
                if (SimGeometry.SegmentSphere(ra, rb, inflated, out _)) return false;
            }
            return true;
        }

        /// <summary>
        /// 确定性选侧：优先按叉积的世界 Y 分量，退化用 X，再退化 +1。
        /// 只求「同一局面永远选同一侧」，不求几何最优。
        /// </summary>
        private static int ChooseSide(Vec3 pos, Vec3 rockPos, Vec3 goal)
        {
            Vec3 n = Vec3.Cross(goal - pos, rockPos - pos);
            if (Math.Abs(n.Y) > 1e-4f) return n.Y > 0f ? 1 : -1;
            if (Math.Abs(n.X) > 1e-4f) return n.X > 0f ? 1 : -1;
            return 1;
        }

        /// <summary>
        /// 规划绕行航点：放在膨胀球面外 1.05 倍、石心相对航线的垂足一侧；
        /// 正对（垂线≈0）时用轴线的垂直方向。**必须验证「当前位置 → 航点」线段
        /// 不穿膨胀球**——航点在球外不等于通往它的路线安全。失败返回 false。
        /// </summary>
        private static bool TryPlanWaypoint(CombatWorld w, Vec3 pos, Obstacle rock, Vec3 goal, int side,
            float shipRadius, out Vec3 waypoint)
        {
            waypoint = Vec3.Zero;
            float inflated = rock.RadiusKm + shipRadius + AvoidMarginKm;

            Vec3 axis = goal - pos;
            float alen = axis.Length;
            if (alen < 1e-4f) return false;
            axis /= alen;

            Vec3 toRock = rock.Pos - pos;
            float along = Vec3.Dot(toRock, axis);
            Vec3 perp = toRock - axis * along;

            Vec3 sideDir;
            if (perp.Length > 1e-3f)
            {
                sideDir = perp.Normalized;
            }
            else
            {
                // 正对：绕哪边都行，用轴 × 世界竖直方向定一个确定性的侧。
                sideDir = Vec3.Cross(axis, Vec3.Up);
                if (sideDir.Length < 1e-3f) sideDir = Vec3.Cross(axis, new Vec3(1f, 0f, 0f));
                if (sideDir.Length < 1e-6f) return false;
                sideDir = sideDir.Normalized;
            }
            sideDir *= side;

            // 航点 = 球面外（侧向）+ 沿轴向越过石心 1.0×膨胀半径（轴向）。
            // 只放在侧面正对位置的话，舰到达后还要斜穿石头侧翼飞向目标——
            // 掠过段贴着膨胀球，会被速度预测反复重触发、削角切球（实测撞到击沉）。
            // 越过石心一个膨胀半径之后，从航点到目标的路线有充足余量，一绕就过。
            waypoint = rock.Pos + sideDir * (inflated * WaypointClearFactor) +
                axis * inflated;

            // 规划阶段检查所有存活障碍；保留实际通行用的较小安全余量。
            return RouteClear(w, pos, waypoint, shipRadius, WaypointPathMarginKm);
        }

        /// <summary>
        /// 安全航速：能在剩余距离上刹停的最高速度 = sqrt(2·a·到膨胀面距离)。
        /// 两条豁免（否则会把舰冻死在膨胀球里，实测卡死在球内的根因）：
        /// ① 已在球内不压速——航点通路是验证过的，舰必须继续走完才能出去；
        /// ② 速度不朝向石头（切向/远离）不压速——正在脱离的舰不需要刹车约束。
        /// </summary>
        private static float SafeSpeed(CombatShip s, Vec3 rockPos, float inflated, float accel)
        {
            float dRock = Vec3.Distance(s.Pos, rockPos);
            float dSurf = dRock - inflated;
            if (dSurf <= 0f) return float.MaxValue;

            Vec3 toRock = rockPos - s.Pos;
            float invLen = 1f / Math.Max(dRock, 1e-6f);
            float closing = Vec3.Dot(s.Velocity, toRock * invLen); // >0 = 正在逼近
            if (closing <= 0f) return float.MaxValue;
            return (float)Math.Sqrt(2f * accel * dSurf);
        }

        /// <summary>
        /// **统一速度向量控制律**（主舰与副舰共用）：目标速度向量 = relDir × desiredSpeed，
        /// 计算速度误差 vErr = 当前速度 − 目标速度，并给出消除它的机头方向与推力档位。
        ///
        /// 误差方向分两类处理：
        ///   · **径向误差**（误差向量与目标线近共线）：机头保持对准目标，
        ///     用正/负档位沿目标线直接消除——反推不掉头，炮口始终朝向目标；
        ///   · **含显著切向分量**：±档位无法消除切向分量，必须掉头对准 −vErr，
        ///     用正推力把误差向量整体消掉。
        ///
        /// 为什么必须用向量而不是标量速率：绕行后侧向掠过目标时，切向速度恰好等于
        /// 期望速率——标量控制认为「达标」，实际上方向完全不对，向心推力把舰锁在
        /// 稳定环绕轨道上（实测 400 s 不收敛）。
        /// </summary>
        private static void ComputeThrustIntent(CombatShip s, Vec3 relDir, float desiredSpeed,
            float accel, out Vec3 aimDir, out float thrust)
        {
            aimDir = relDir;
            Vec3 vErr = s.Velocity - relDir * desiredSpeed;
            float errLen = vErr.Length;

            if (errLen <= CaptureVelTolKps)
            {
                // 速度已贴合期望向量：滑行（真空里贴着期望速度飞不花钱）。
                thrust = 0f;
                return;
            }

            Vec3 errDir = vErr / errLen;
            float radial = Vec3.Dot(errDir, relDir); // 误差与目标线的对齐度（±1 = 纯径向）

            if (Math.Abs(radial) > RadialAlignThreshold)
            {
                // 径向误差：正/负档沿目标线消除。接近超速 → 负档反推；
                // 退离/缺速 → 正档追。机头不动，炮口始终对准目标方向。
                thrust = -errLen * radial / (accel * ThrustResponseSec);
                if (thrust > 1f) thrust = 1f; else if (thrust < -1f) thrust = -1f;
            }
            else
            {
                // 切向误差：掉头对准 −vErr，正推力把误差向量整体消掉。
                aimDir = errDir * (-1f);
                thrust = errLen / (accel * ThrustResponseSec);
                if (thrust > 1f) thrust = 1f;
            }
        }

        private static Obstacle FindRock(CombatWorld w, EntityId id)
        {
            for (int i = 0; i < w.Rocks.Count; i++)
                if (w.Rocks[i].Id == id) return w.Rocks[i];
            return null;
        }

        private static void ClearAvoid(CombatShip s)
        {
            s.NavAvoidActive = false;
            s.NavAvoidWaypointKm = Vec3.Zero;
            s.NavAvoidObstacleId = default(EntityId);
            // NavAvoidSide 刻意不复位：同一块石头再次触发时沿用原侧，防止左右横跳。
        }

        // ---- 生命周期 ----

        /// <summary>
        /// 出场布阵时快照编队偏移：每个我方副舰记录相对本分队主舰的位置，整场冻结。
        /// 没有主舰的分队，副舰不启用编队保持（惯性滑行）。
        /// </summary>
        public static void CaptureFormation(CombatWorld w)
        {
            if (w == null) return;
            for (int i = 0; i < w.Ships.Count; i++)
            {
                var s = w.Ships[i];
                if (!s.IsAlly || s.Role != SquadRole.Escort) continue;

                var flagship = FindSquadFlagship(w, s.SquadIndex);
                if (flagship == null) continue;

                s.NavFormationOffsetKm = s.Pos - flagship.Pos;
                s.NavIsEscort = true;
                s.NavActive = true;
                s.NavStage = NavStage.Cruising;
            }
        }

        /// <summary>舰船被击沉：导航随舰结束（原因 = 阵亡）。必须排在 ObjectiveSystem 之前。</summary>
        public static void ClearDestroyedShips(CombatWorld w)
        {
            if (w == null) return;
            for (int i = 0; i < w.Ships.Count; i++)
            {
                var s = w.Ships[i];
                if (s.IsAlive) continue;
                if (s.NavActive || s.NavStage != NavStage.None)
                {
                    s.NavActive = false;
                    s.NavStage = NavStage.None;
                    s.NavEndReason = NavEndReason.ShipLost;
                    s.NavResultVersion++;
                    ClearAvoid(s);
                    s.NavBlocked = false;
                }
            }

            // 主舰阵亡的分队：副舰的编队保持随之结束（同 tick 生效，不留悬空跟随）。
            for (int i = 0; i < w.Ships.Count; i++)
            {
                var s = w.Ships[i];
                if (!s.IsAlive || !s.NavIsEscort || !s.NavActive) continue;
                if (FindSquadFlagship(w, s.SquadIndex) == null)
                {
                    s.NavActive = false;
                    s.NavStage = NavStage.None;
                    s.NavEndReason = NavEndReason.ShipLost;
                    s.NavResultVersion++;
                    s.ThrustSetpoint = 0f;
                    ClearHeading(s);
                    ClearAvoid(s);
                    s.NavBlocked = false;
                }
            }
        }

        /// <summary>战斗结束：所有导航一律结束，原因 = 战斗结束。由 ObjectiveSystem.EndPhase 调用。</summary>
        public static void ClearForBattleEnd(CombatWorld w)
        {
            if (w == null) return;
            for (int i = 0; i < w.Ships.Count; i++)
            {
                var s = w.Ships[i];
                if (s.NavActive || s.NavStage != NavStage.None)
                {
                    s.NavActive = false;
                    s.NavStage = NavStage.None;
                    s.NavEndReason = NavEndReason.BattleEnded;
                    s.NavResultVersion++;
                    s.ThrustSetpoint = 0f;
                    ClearHeading(s);
                    ClearAvoid(s);
                    s.NavBlocked = false;
                }
            }
        }

        // ---- 公共能力 ----

        /// <summary>结算主舰的任务（到达）。清任务、清推力与朝向、递增版本、发事件。</summary>
        private static void CompleteNav(CombatWorld w, CombatShip s, string kind, string detail)
        {
            s.NavActive = false;
            s.NavStage = NavStage.Arrived;
            s.NavEndReason = NavEndReason.Arrived;
            s.NavResultVersion++;
            s.ThrustSetpoint = 0f;
            s.NavBlocked = false;
            ClearHeading(s);
            ClearAvoid(s);
            w.Emit(kind, s.Id, default(EntityId), detail);
        }

        private static void EndNav(CombatShip s, NavEndReason reason, CombatWorld w,
            string kind, string detail)
        {
            s.EndNav(reason);
            ClearAvoid(s);
            s.NavBlocked = false;
            if (w != null) w.Emit(kind, s.Id, default(EntityId), detail);
        }

        /// <summary>让自动朝向接管本舰（写目标方向；下一 tick 起由 Step 换算成角速度）。</summary>
        private static void AimHeading(CombatShip s, Vec3 dir)
        {
            s.AssistTargetDir = dir;
            s.AssistHeadingActive = true;
        }

        private static void ClearHeading(CombatShip s)
        {
            s.AssistHeadingActive = false;
            s.AssistTargetDir = Vec3.Zero;
            s.AssistTargetRate = Vec3.Zero;
        }

        /// <summary>舰首与目标方向的夹角（度）。零长度方向按「没对准」处理，杜绝 NaN。</summary>
        private static float HeadingErrDeg(CombatShip s, Vec3 dir)
        {
            float len = dir.Length;
            if (len < 1e-6f) return 180f;
            Vec3 fwd = s.Attitude.Forward;
            float fwdLen = fwd.Length;
            if (fwdLen < 1e-6f) return 180f;
            float d = Vec3.Dot(fwd / fwdLen, dir / len);
            if (d > 1f) d = 1f; else if (d < -1f) d = -1f;
            return (float)Math.Acos(d) * Rad2Deg;
        }

        /// <summary>分队主舰：同分队、存活、Flagship 角色的我方舰。找不到返回 null。</summary>
        private static CombatShip FindSquadFlagship(CombatWorld w, int squadIndex)
        {
            for (int i = 0; i < w.Ships.Count; i++)
            {
                var s = w.Ships[i];
                if (s.IsAlly && s.IsAlive && s.SquadIndex == squadIndex &&
                    s.Role == SquadRole.Flagship)
                    return s;
            }
            return null;
        }
    }
}
