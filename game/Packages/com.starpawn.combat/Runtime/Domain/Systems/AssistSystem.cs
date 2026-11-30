// 飞行辅助：模式与阶段的唯一写入口。
//
// 本文件管三件事：
//   1) 状态：请求哪个模式 → 进入哪个阶段 → 为什么结束；
//   2) 共用的**自动朝向控制能力**：给定世界方向，算出受舰船机动能力限制的操舵意图。
//      速度对齐（AlignVelocity）与自动制动（Brake）都用它，所以它必须与具体模式解耦；
//   3) 模式调度：AssistSystem.Step 按当前模式给出目标方向与推力意图。
//
// 模式调度入口排在「玩家与 AI 意图收齐之后、能源结算之前」——辅助生成的操舵与推力必须
// 被能源系统看见并计费，排到能源之后等于白用。
//
// 与 CombatShip.FlightAssist 无关：那个是飞控阻尼开关（角速度反喷），
// 这里是有阶段、有结束条件的自主辅助模式，两者状态各自独立。

using System;
using StarPawn.Combat.Contracts;
using StarPawn.Foundation;

namespace StarPawn.Combat.Domain.Systems
{
    public static class AssistSystem
    {
        private const float Rad2Deg = 57.29578f;

        /// <summary>目标方向长度低于这个值就算无效：方向都没有，转什么都是瞎转。</summary>
        private const float MinTargetLength = 1e-6f;
        /// <summary>
        /// 「正后方」的容差带：与舰首反向且夹角小于这个值就按正后方处理。
        /// 最小旋转轴在正后方不唯一，浮点噪声会让掉头方向逐帧翻转——定死一条规则更稳。
        /// </summary>
        private const float RearBandSin = 1e-4f;
        /// <summary>
        /// 对准容差：误差小于这个角度就认为已经对准，不再继续修正。
        /// 没有它，误差在 0 附近会被反复反向修正，角速度抖个不停。
        /// </summary>
        public const float AlignToleranceDeg = 0.05f;

        // ---- AlignVelocity 的完成判定阈值（集中定义，要调就改这里） ----

        /// <summary>
        /// 低速阈值（km/s）。低于这个速度，速度方向没有稳定意义（数值噪声就能转个方向），
        /// 继续「对齐」是在追一个乱跳的目标，所以直接结束辅助。
        /// </summary>
        public const float AlignMinSpeedKps = 0.02f;
        /// <summary>方向误差容限（度）：舰首与速度方向的夹角。</summary>
        public const float AlignAngleToleranceDeg = 1f;
        /// <summary>角速度容限（度/秒）：三轴合成的残余角速度。</summary>
        public const float AlignSpinToleranceDps = 0.1f;

        // ---- Brake 的阈值（集中定义，要调就改这里） ----

        /// <summary>
        /// 停止阈值（km/s）。速度不高于它就认为制动完成。
        /// 与 <see cref="AlignMinSpeedKps"/> 同值但**含义不同**，所以各自留一个常量：
        /// 那个是「速度方向没有意义、别追了」，这个是「已经停住了」。
        /// </summary>
        public const float BrakeStopSpeedKps = 0.02f;
        /// <summary>进入减速阶段的朝向误差上限（度）。</summary>
        public const float BrakeTurnEnterErrDeg = 3f;
        /// <summary>
        /// 退回转向阶段的朝向误差下限（度）。**必须大于进入阈值**，两者一起构成滞回：
        /// 单一阈值会让阶段在边界每 tick 翻一次，推进刚开又停、速度掉得断断续续。
        /// </summary>
        public const float BrakeTurnExitErrDeg = 8f;
        /// <summary>
        /// 进入减速阶段允许的残余角速度（度/秒）。还在大幅摆动时推主推进，
        /// 推力方向一直在变，会往速度里掺横向分量（侧滑）。
        /// </summary>
        public const float BrakeTurnEnterSpinDps = 1f;
        /// <summary>
        /// 推力开始随速度收小的参考速度（km/s）。高于它给满档，低于它线性收小。
        /// 收小的目的是别让最后一步的减速量超过剩余速度——那会把速度推成反向。
        /// </summary>
        public const float BrakeTaperSpeedKps = 0.2f;

        /// <summary>
        /// 请求切换辅助模式。读的是**当前状态**而不是命令顺序，所以同一批里多条命令依次生效、
        /// 后一条覆盖前一条。
        ///
        /// 规则：
        ///   Off            → 取消当前辅助（结束原因 = 手动取消）；本来就没辅助则空操作
        ///   同模式重请求   → 保持现有进度，不清阶段、不清结束原因
        ///   换模式        → 清掉旧阶段与旧结束原因，进入新模式的初始阶段
        /// </summary>
        public static void ApplyMode(CombatShip ship, AssistMode mode)
        {
            if (ship == null) return;

            if (mode == AssistMode.Off)
            {
                // 本来就没有辅助，取消是空操作：不要覆盖上一次留下的结束原因。
                if (ship.AssistMode == AssistMode.Off) return;
                ship.AssistMode = AssistMode.Off;
                ship.AssistStage = AssistStage.Idle;
                ship.AssistEndReason = AssistEndReason.Cancelled;
                ship.AssistResultVersion++;
                ship.ThrustSetpoint = 0f;
                ClearHeading(ship);
                return;
            }

            // 非法枚举值不进状态机（Submit 已经拦过一次，这里是应用时的第二道）。
            if (!BattleRules.IsValidAssistMode(mode)) return;

            // 重复请求同一模式：保持现有进度。阶段由辅助系统自己推进，不该被命令重置。
            if (ship.AssistMode == mode) return;

            // 换模式：旧阶段与旧结束原因一起清掉，避免上一轮的结束原因挂在新模式上。
            ship.AssistMode = mode;
            ship.AssistStage = StageFor(mode);
            ship.AssistEndReason = AssistEndReason.None;
            // 旧模式的推进意图也不能留：Brake 减速时档位是正的，切到 AlignVelocity
            // 的那一 tick 若不清，就会带着旧推力飞一步。
            ship.ThrustSetpoint = 0f;
            // 旧模式留下的目标方向也不能留：新模式会自己给方向，
            // 留着的话新模式启动前那一 tick 会朝旧目标转。
            ClearHeading(ship);
        }

        /// <summary>
        /// 模式的初始阶段。Brake 从「转向速度反方向」开始——还没摆正，谈不上减速。
        /// </summary>
        public static AssistStage StageFor(AssistMode mode)
        {
            switch (mode)
            {
                case AssistMode.AlignVelocity: return AssistStage.Aligning;
                case AssistMode.Brake: return AssistStage.BrakeTurning;
                default: return AssistStage.Idle;
            }
        }

        /// <summary>
        /// 结束辅助并写明原因。**已经在 Off 的舰不动**：它早就结束了，
        /// 上一次的结束原因仍然有效（比如玩家先取消、之后舰船才被击沉）。
        ///
        /// 推力也在这里归零：Brake 减速时会写下正档位，取消/切模式/阵亡后若留着，
        /// 舰船会带着辅助最后那一刻的推力继续加速——档位是粘滞的，没人清它就一直生效。
        /// </summary>
        public static void End(CombatShip ship, AssistEndReason reason)
        {
            if (ship == null || ship.AssistMode == AssistMode.Off) return;
            ship.AssistMode = AssistMode.Off;
            ship.AssistStage = AssistStage.Idle;
            ship.AssistEndReason = reason;
            ship.AssistResultVersion++;
            ship.ThrustSetpoint = 0f;
            ClearHeading(ship);
        }

        /// <summary>舰船被击沉：活动中的辅助随舰结束，结束原因 = 阵亡。</summary>
        public static void ClearDestroyedShips(CombatWorld w)
        {
            if (w == null) return;
            for (int i = 0; i < w.Ships.Count; i++)
            {
                var s = w.Ships[i];
                if (s.IsAlive) continue;
                End(s, AssistEndReason.ShipLost);
            }
        }

        /// <summary>战斗结束：所有活动中的辅助一律结束，结束原因 = 战斗结束。</summary>
        public static void ClearForBattleEnd(CombatWorld w)
        {
            if (w == null) return;
            for (int i = 0; i < w.Ships.Count; i++)
                End(w.Ships[i], AssistEndReason.BattleEnded);
        }

        // ---- 自动朝向（共用转向能力） ----

        /// <summary>
        /// 辅助调度入口。按当前模式给出目标方向、目标角速度与推力意图。
        ///
        /// 模式：AlignVelocity（对齐速度方向）/ Brake（转向反速度方向再正向减速）。
        /// 没有模式在跑时，这里保留**直接调用 AimHeading 的能力**——
        /// 受控调用与后续小节的其它模式都走这条路，不会被模式调度清掉。
        ///
        /// 位置必须在「玩家与 AI 意图都收齐之后、能源结算之前」：
        /// 本步算出的目标角速率与推力档位立刻参与最终输入合成 → 能源结算 → 运动积分，
        /// 不跨 tick。
        /// </summary>
        public static void Step(CombatWorld w, float dt)
        {
            if (w == null) return;
            for (int i = 0; i < w.Ships.Count; i++)
            {
                var s = w.Ships[i];
                if (!s.IsAlive)
                {
                    s.AssistTargetRate = Vec3.Zero;
                    continue;
                }

                // 模式调度。
                if (s.AssistMode == AssistMode.AlignVelocity)
                {
                    StepAlignVelocity(w, s);
                    continue;
                }
                if (s.AssistMode == AssistMode.Brake)
                {
                    StepBrake(w, s, dt);
                    continue;
                }

                // 没有模式在跑：保留直接调用 AimHeading 的能力。
                if (!s.AssistHeadingActive)
                {
                    s.AssistTargetRate = Vec3.Zero;
                    continue;
                }
                s.AssistTargetRate = HeadingRates(s, s.AssistTargetDir);
            }
        }

        /// <summary>
        /// AlignVelocity 每一步：把舰首对齐当前世界速度方向。
        ///
        /// 一步之内的顺序：
        ///   1. 主推力归零——转向期间不改速度，否则「对齐」追的是一个不停变的方向；
        ///   2. 取当前速度方向当目标（速度过低直接结束）；
        ///   3. 交给自动朝向算目标角速度（同一步参与最终输入合成与积分）；
        ///   4. 完成判定：方向与角速度**同时**达标才算完成。
        /// </summary>
        private static void StepAlignVelocity(CombatWorld w, CombatShip s)
        {
            // 1. 推力归零。
            //    这一步排在 ApplyPendingCommands 之后，所以玩家一直按着推力键也压得住：
            //    辅助期间每一步的实际推进都是 0，能源系统看到的推进意图也是 0。
            //    归零之后**不恢复**：辅助结束时推力档位留在 0，玩家重新给命令才会动。
            s.ThrustSetpoint = 0f;

            // 2. 速度方向。低速时方向不稳定（噪声就能转个方向），没有可对齐的目标，直接结束。
            float speed = s.Velocity.Length;
            if (speed < AlignMinSpeedKps)
            {
                EndAlign(w, s, AssistEndReason.TooSlow, "AssistTooSlow",
                    "速度过低（" + speed.ToString("0.000") + " km/s），没有可对齐的方向");
                return;
            }
            Vec3 dir = s.Velocity / speed;

            // 3. 自动朝向接管。目标方向每步取当前速度方向；
            //    转向期间速度是冻结的（第 1 步把推力清零），所以这个目标是稳定的。
            s.AssistTargetDir = dir;
            s.AssistHeadingActive = true;
            s.AssistTargetRate = HeadingRates(s, dir);

            // 4. 完成判定：方向与角速度**同时**达标。
            //    只看方向会在「刚好路过目标方向」时过早结束——那时机身还在转。
            //    角速度是由真实操舵积分收敛出来的，这里不直接清零。
            float errDeg = AngleDeg(s.Attitude.Forward, dir);
            float spin = s.AngularVelocity.Length;
            if (errDeg <= AlignAngleToleranceDeg && spin <= AlignSpinToleranceDps)
            {
                EndAlign(w, s, AssistEndReason.Completed, "AssistAligned",
                    "舰首已对齐速度方向，误差 " + errDeg.ToString("0.00") + "°");
            }
        }

        /// <summary>
        /// 结束 AlignVelocity。走既有的 End 路径，状态与第一小节一致：
        /// Mode=Off、Stage=Idle、自动朝向交还、推力为零。
        /// 结束原因由调用方给：正常对齐是 Completed，速度过低是 TooSlow
        /// （HUD 要据此说「对齐好了」还是「速度太低」）。
        /// 推力保持为零——不恢复辅助之前的高推力档位。
        /// </summary>
        private static void EndAlign(CombatWorld w, CombatShip s, AssistEndReason reason,
            string kind, string detail)
        {
            End(s, reason);
            s.ThrustSetpoint = 0f;
            w.Emit(kind, s.Id, default(EntityId), detail);
        }

        /// <summary>
        /// Brake 每一步：先转向速度反方向，再用**正向**主推力减速。
        ///
        /// 推力符号是这里最容易搞错的一处：主推进永远沿舰首（局部 +Z → 世界 Forward），
        /// 当舰首指向速度**反方向**时，正档位产生的加速度才与速度相反。
        /// 负档位会让加速度沿原速度方向——那是加速，不是制动。
        ///
        /// 一步之内的顺序：
        ///   1. 速度低于停止阈值 → 直接完成（零速度没有可归一化的方向）；
        ///   2. 目标方向 = 当前速度反方向，交给自动朝向；
        ///   3. 按误差与残余角速度推进阶段（BrakeTurning ↔ Braking，带滞回）；
        ///   4. 转向阶段推力为零；减速阶段算出推力档位写进 ThrustSetpoint。
        /// </summary>
        private static void StepBrake(CombatWorld w, CombatShip s, float dt)
        {
            // 1. 已经停住：没有方向可反，也没有速度可减，直接完成。
            //    放在归一化之前，避免零速度除零得到 NaN 方向。
            float speed = s.Velocity.Length;
            if (speed <= BrakeStopSpeedKps)
            {
                EndBrake(w, s, "AssistStopped",
                    "速度已低于停止阈值（" + speed.ToString("0.000") + " km/s）");
                return;
            }

            // 2. 目标 = 速度反方向。每步取当前速度，减速过程中方向若漂移会跟着走。
            Vec3 antiDir = -s.Velocity / speed;
            s.AssistTargetDir = antiDir;
            s.AssistHeadingActive = true;
            s.AssistTargetRate = HeadingRates(s, antiDir);

            float errDeg = AngleDeg(s.Attitude.Forward, antiDir);
            float spin = s.AngularVelocity.Length;

            // 3. 阶段推进（滞回：进入 3°、退回 8°）。
            //    进入还要求残余角速度够小：还在大幅摆动时推主推进，推力方向一直在变，
            //    速度里会被掺进横向分量（侧滑）。
            if (s.AssistStage != AssistStage.Braking)
            {
                if (errDeg <= BrakeTurnEnterErrDeg && spin <= BrakeTurnEnterSpinDps)
                {
                    s.AssistStage = AssistStage.Braking;
                    w.Emit("AssistBraking", s.Id, default(EntityId),
                        "已对准反速度方向（误差 " + errDeg.ToString("0.00") + "°），开始减速");
                }
            }
            else if (errDeg > BrakeTurnExitErrDeg)
            {
                // 减速中朝向跑偏（速度方向漂移或被外力推动）：暂停推进，退回转向。
                s.AssistStage = AssistStage.BrakeTurning;
                w.Emit("AssistBrakeHold", s.Id, default(EntityId),
                    "朝向误差 " + errDeg.ToString("0.0") + "° 超限，暂停推进重新转向");
            }

            // 4. 推进意图。转向阶段一律为零：还没摆正就推，只会把速度推向别的方向。
            if (s.AssistStage != AssistStage.Braking)
            {
                s.ThrustSetpoint = 0f;
                return;
            }

            s.ThrustSetpoint = BrakeThrust(s, speed, errDeg, dt);
        }

        /// <summary>
        /// 本步的制动推力档位（0..MaxThrust，**恒为非负**）。
        ///
        /// 三个因子连乘后再单步限幅：
        ///   · 朝向：3° 以内满档，8° 处收到 0（误差越大推力越会带出侧向分量）；
        ///   · 速度：接近停止时线性收小，避免「最后一步减过头」；
        ///   · 单步过冲：本步最多减掉当前速度（用 MovementSystem 的同一个公式换算）。
        /// </summary>
        private static float BrakeThrust(CombatShip s, float speed, float errDeg, float dt)
        {
            var m = s.Stats.Maneuver;
            float accel = m.MaxThrustKmS2;
            if (accel <= 1e-9f || dt <= 0f) return 0f;

            // 朝向因子：3° 之内满档，到 8° 线性收到 0。
            float heading;
            if (errDeg <= BrakeTurnEnterErrDeg) heading = 1f;
            else if (errDeg >= BrakeTurnExitErrDeg) heading = 0f;
            else heading = (BrakeTurnExitErrDeg - errDeg) /
                           (BrakeTurnExitErrDeg - BrakeTurnEnterErrDeg);

            // 速度因子：低于参考速度后按比例收小。
            float taper = speed / BrakeTaperSpeedKps;
            if (taper > 1f) taper = 1f;

            float thrust = heading * taper;

            // 单步过冲限幅。MovementSystem 这一步实际施加的速度增量是
            //     Δv = MaxThrustKmS2 * thrust * dt      （沿舰首，无其它倍率）
            // 要它不超过当前速度，才不会一步把速度推过零点变成反向。
            // 用**同一个公式**换算，不另立一套——控制器与积分器口径必须一致。
            float stepCap = speed / (accel * dt);
            if (thrust > stepCap) thrust = stepCap;

            if (thrust > BattleRules.MaxThrust) thrust = BattleRules.MaxThrust;
            if (thrust < 0f) thrust = 0f;
            return thrust;
        }

        /// <summary>
        /// 结束 Brake。走既有 End 路径：Mode=Off、Stage=Idle、EndReason=Completed、
        /// 自动朝向交还、推力归零。**不动 Velocity**——残留速度由物理自己积分，
        /// 直接清零会造出「凭空停住」的假结果。
        /// </summary>
        private static void EndBrake(CombatWorld w, CombatShip s, string kind, string detail)
        {
            End(s, AssistEndReason.Completed);
            s.ThrustSetpoint = 0f;
            w.Emit(kind, s.Id, default(EntityId), detail);
        }

        /// <summary>
        /// 两个方向的夹角（度）。长度先归一化、点积钳到 [-1,1]，
        /// 零长度方向当作「没对准」（返回 180），绝不让 acos 拿到越界值出 NaN。
        /// </summary>
        private static float AngleDeg(Vec3 a, Vec3 b)
        {
            float la = a.Length, lb = b.Length;
            if (la < MinTargetLength || lb < MinTargetLength) return 180f;
            float d = Vec3.Dot(a / la, b / lb);
            if (d > 1f) d = 1f; else if (d < -1f) d = -1f;
            return (float)Math.Acos(d) * Rad2Deg;
        }

        /// <summary>
        /// 让自动朝向接管这艘舰：记下目标方向，下一 tick 由 <see cref="Step"/> 算成目标角速度。
        /// 后续小节由模式调度调用（AlignVelocity / Brake）。
        /// </summary>
        public static void AimHeading(CombatShip ship, Vec3 targetWorldDir)
        {
            if (ship == null) return;
            ship.AssistTargetDir = targetWorldDir;
            ship.AssistHeadingActive = true;
        }

        /// <summary>
        /// 交还姿态控制权。辅助停下来时必须调用，否则它会一直按旧目标修正姿态。
        /// </summary>
        public static void ClearHeading(CombatShip ship)
        {
            if (ship == null) return;
            ship.AssistHeadingActive = false;
            ship.AssistTargetDir = Vec3.Zero;
            ship.AssistTargetRate = Vec3.Zero;
        }

        /// <summary>
        /// 自动朝向：算出把舰首指向 targetWorldDir 所需的**目标角速度**（本体坐标，度/秒）。
        ///
        /// 误差怎么算：用**最小旋转**（轴角），不把误差拆成偏航/俯仰两个独立角度。
        /// 最小旋转向量在舰体坐标里恒垂直于舰首（Z 分量为 0），于是：
        ///   · 只约束舰首方向，滚转姿态天然保留（不引入朝世界上方的回平）；
        ///   · 目标接近正上/正下时也不会出现万向锁式的角度跳变；
        ///   · 正后方这种最小旋转轴不唯一的退化情况有唯一确定的处理（见下）。
        ///
        /// 返回的角速度受两条限制：该轴最大角速度，以及**制动角速度上限**（见 AxisScale）。
        /// </summary>
        public static Vec3 HeadingRates(CombatShip ship, Vec3 targetWorldDir)
        {
            if (ship == null || ship.Stats == null) return Vec3.Zero;

            float len = targetWorldDir.Length;
            if (len < MinTargetLength) return Vec3.Zero;      // 无效方向：不转
            Vec3 target = targetWorldDir / len;

            Vec3 fwd = ship.Attitude.Forward;
            float dot = Vec3.Dot(fwd, target);
            Vec3 axis = Vec3.Cross(fwd, target);
            float sinA = axis.Length;

            Vec3 errBody;    // 本体坐标的旋转误差（度）：x=俯仰 y=偏航
            if (sinA > RearBandSin)
            {
                // 一般情形：绕 f×t 转 |θ|，θ 是两者的夹角。
                float angleDeg = (float)Math.Atan2(sinA, dot) * Rad2Deg;
                Vec3 axisBody = ship.Attitude.Conjugate.Rotate(axis / sinA);
                errBody = axisBody * angleDeg;
            }
            else if (dot > 0f)
            {
                errBody = Vec3.Zero;                          // 已经对准
            }
            else
            {
                // 正后方：最小旋转轴不唯一（绕任何垂直轴转 180° 都对）。
                // 定死一条规则——绕**舰体上轴**转 180°：
                //   · 用舰体上轴而不是世界竖直轴，已滚转的舰体就保持自己的滚转姿态，
                //     不会为了掉头被强行翻正；
                //   · 方向固定（永远朝右舷），不随帧抖动。
                errBody = new Vec3(0f, 180f, 0f);
            }

            var m = ship.Stats.Maneuver;

            // 两条轴共用一个比例因子：这样舰首的移动方向与「最小旋转」完全一致，
            // 走的是最短弧。分开限幅会让舰首绕出歪歪扭扭的路，收敛也变慢。
            float k = AxisScale(errBody.X, m.PitchRateDps, m.PitchAccelDps2);
            float ky = AxisScale(errBody.Y, m.YawRateDps, m.YawAccelDps2);
            if (ky < k) k = ky;
            if (k > 1e6f) k = 0f;      // 两轴都不需要修正

            // 滚转：目标角速度恒为 0（只压制残速），不动滚转姿态。
            return new Vec3(errBody.X * k, errBody.Y * k, 0f);
        }

        /// <summary>
        /// 自动朝向：算出把舰首转向 targetWorldDir 所需的归一化操舵意图。
        ///
        /// 返回值与 <see cref="CombatShip.AngularInput"/> 同一形式（逐轴 −1..1），
        /// 可以直接写进 AngularInput，也可以只当纯函数用（受控测试就是这么用的）。
        /// </summary>
        public static Vec3 AimAt(CombatShip ship, Vec3 targetWorldDir, float dt)
        {
            Vec3 rates = HeadingRates(ship, targetWorldDir);
            return MovementSystem.RatesToInput(ship, rates, dt);
        }

        /// <summary>
        /// 单轴允许的比例上限：转速上限与制动上限里更紧的那个。
        ///
        /// 制动上限来自「剩余角度内停得住」的条件：角速度 ω 从当前值线性减到 0，
        /// 停止距离是 ω²/(2α)，要它不超过剩余角度 θ，就得 ω ≤ sqrt(2·α·θ)。
        /// 这就是收敛依据——任何时刻都有「现在的速度还来得及停住」，
        /// 因此不会冲过目标再荡回来。
        ///
        /// 只把角度误差乘固定增益再钳制是不够的：在当前慢转向参数下
        /// （巡洋舰偏航 2 °/s、角加速度 8 °/s²），固定增益会让舰首一路冲过目标、
        /// 反复横跳，收敛不到 1° 以内。
        ///
        /// 单位：角度用度、加速度用度/秒²、角速度用度/秒。
        /// sqrt(2·α·θ) 的单位换算系数刚好抵消（角速度与角加速度同量纲），可以直接这么写。
        /// </summary>
        private static float AxisScale(float errDeg, float maxRate, float accelDps2)
        {
            float e = Math.Abs(errDeg);
            if (e < AlignToleranceDeg) return float.MaxValue;   // 这一轴不用动，不参与限幅
            float brake = (float)Math.Sqrt(2.0 * accelDps2 * e);
            float limit = brake < maxRate ? brake : maxRate;
            return limit / e;    // 每度误差允许的最大速率比例
        }
    }
}
