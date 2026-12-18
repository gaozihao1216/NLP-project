// 运动：真空无阻力，推力只改速度矢量；转向靠 RCS 力矩，按键给的是角加速度。
//
// 自动回正不是「把角速度设成 0」，而是飞控给出一个反向角加速度，让 ω 按同一条积分公式
// 线性减到 0。玩家输入、自动朝向和飞控输出因此共用一条通道（StepAxis），只有一个写 ω 的地方。
//
// 两条必须守住的前提：
//   1) 推力方向恒为舰体主轴（局部 +Z → 世界 Forward）。推力与速度方向无关，
//      侧滑/倒飞时舰照样沿舰首加速，这正是「无阻力空间 + 主推进」该有的行为。
//   2) 速度是矢量、姿态是四元数，两者完全解耦：转向不改变速度，只改变下一 tick 的推力方向。
//
// **三层输入，一个出口**（2026-11-29 改）：
//   命令输入 AngularInput —— 手动操舵与敌舰 AI 都写这一条通道；
//   自动朝向 AssistTargetRate —— 辅助模式接管时给出的目标角速度；
//   飞控自动回正 —— 前两者都没有时，反喷把残余角速度拉回 0。
// 三者由 ResolveAppliedInput 合成**一份**最终意图（AppliedAngularInput），
// 能源计费与这里的积分读的是同一份。
// 改这一层之前，回正分量是在 StepAxis 内部生成的，而能源系统只看得到零输入，
// 于是「真的在转向」的那部分电费从来没被扣过——飞控回正等于白用。
// 另有一条硬规矩：**不许两处各自生成反向操舵**。回正与自动朝向只能有一处产生，
// 否则两股相反的力矩会互相抹掉（表现为「转向中途速率突然归零」）。

using System;
using StarPawn.Combat.Contracts;

namespace StarPawn.Combat.Domain.Systems
{
    public static class MovementSystem
    {
        /// <summary>死区：低于这个角速度且无输入就视为 0，避免姿态小数位在 30 Hz 下微抖。</summary>
        public const float DeadZoneDps = 0.05f;

        private const float Rad2Deg = 57.29578f;
        private const float Epsilon = 1e-4f;

        public static void Step(CombatWorld w, float dt)
        {
            for (int i = 0; i < w.Ships.Count; i++)
            {
                var s = w.Ships[i];
                if (!s.IsAlive) continue;

                // 运动学跟随的护航舰由 NavigationSystem 直接写 Pos/Velocity/Attitude，
                // 这里只保留扫掠用的 PrevPos，不再做第二次积分。
                if (s.FormationKinematic)
                {
                    s.PrevPos = s.Pos;
                    continue;
                }

                s.PrevPos = s.Pos;
                var m = s.Stats.Maneuver;

                // 主推力沿舰首：Forward = 姿态四元数旋转 (0,0,1)，任何时候都不改方向。
                // 档位值直接当 setpoint，不做速度闭环——真空里档位控的是加速度。
                float thrust = s.PropulsionLocked ? 0f : s.ThrustSetpoint;
                Vec3 accel = s.Attitude.Forward * (m.MaxThrustKmS2 * thrust * dt);

                // 战术航速上限（游戏性让步，不是物理）：已到顶且推力还在往同方向推，就不再施力。
                // 否则玩家会看到「推力满档但速度纹丝不动」，还会在钳速时突然掉速。
                if (thrust > 0f && s.Velocity.Length >= s.Stats.MaxSpeedKps &&
                    Vec3.Dot(accel, s.Velocity) > 0f)
                {
                    accel = Vec3.Zero;
                }

                s.Velocity = s.Velocity + accel;

                // 超限只削大小、不改方向：转向后横向分量可能与原有速度叠加突破上限。
                float speed = s.Velocity.Length;
                if (speed > s.Stats.MaxSpeedKps && speed > 1e-5f)
                    s.Velocity = s.Velocity * (s.Stats.MaxSpeedKps / speed);

                // 三轴独立：按住某轴时其它轴的残余转速仍要继续反喷。
                // 读的是 ResolveAppliedInput 算好的**最终执行意图**，与能源计费用的是同一份。
                float pitchRate = StepAxis(s.AngularVelocity.X, s.AppliedAngularInput.X,
                    m.PitchRateDps, m.PitchAccelDps2, s.FlightAssist, dt);
                float yawRate = StepAxis(s.AngularVelocity.Y, s.AppliedAngularInput.Y,
                    m.YawRateDps, m.YawAccelDps2, s.FlightAssist, dt);
                float rollRate = StepAxis(s.AngularVelocity.Z, s.AppliedAngularInput.Z,
                    m.RollRateDps, m.RollAccelDps2, s.FlightAssist, dt);

                s.AngularVelocity = new Vec3(pitchRate, yawRate, rollRate);
                s.Attitude = Quat.IntegrateBody(s.Attitude, s.AngularVelocity, dt);
                s.Pos = s.Pos + s.Velocity * dt;
            }
        }

        /// <summary>
        /// 合成「本 tick 真正生效的操舵意图」，写进 <see cref="CombatShip.AppliedAngularInput"/>。
        ///
        /// **为什么要有这一层**：回正分量原先是在 StepAxis 内部生成的（命令输入为零时，
        /// 内部算一个反向角加速度把 ω 拉回 0），而能源系统只看得到命令输入。
        /// 命令输入为零时它看到的就是零——于是飞控回正这一段电费从来没被扣过。
        /// 现在三层输入合成**一份**最终意图，计费与积分读同一份。
        ///
        /// 优先级（逐轴独立决定，见 <see cref="ResolveAxis"/>）：
        ///   命令输入（手动 / 敌舰 AI） > 自动朝向 > 飞控自动回正。
        ///
        /// 必须在能源结算之前调用：PowerSystem 按这份最终意图计费。
        /// </summary>
        public static void ResolveAppliedInput(CombatWorld w, float dt)
        {
            if (w == null) return;
            for (int i = 0; i < w.Ships.Count; i++)
            {
                var s = w.Ships[i];
                if (!s.IsAlive || s.Stats == null || s.FormationKinematic)
                {
                    s.AppliedAngularInput = Vec3.Zero;
                    continue;
                }

                var m = s.Stats.Maneuver;
                bool owns = s.AssistHeadingActive;

                float x = ResolveAxis(s.AngularVelocity.X, s.AngularInput.X, s.AssistTargetRate.X,
                    owns, m.PitchAccelDps2, s.FlightAssist, dt);
                float y = ResolveAxis(s.AngularVelocity.Y, s.AngularInput.Y, s.AssistTargetRate.Y,
                    owns, m.YawAccelDps2, s.FlightAssist, dt);
                float z = ResolveAxis(s.AngularVelocity.Z, s.AngularInput.Z, s.AssistTargetRate.Z,
                    owns, m.RollAccelDps2, s.FlightAssist, dt);

                // 滚转回平（可选层，默认关闭）：它同样产生真实的转向动作，
                // 所以必须进同一份最终意图，否则照样不计电。
                // 自动朝向接管时以它为准——辅助要「保留滚转姿态」，不能被回平层改掉。
                if (w.RollLeveling && s.FlightAssist && !owns && Math.Abs(s.AngularInput.Z) < Epsilon)
                    z = RollLevelingInput(s, m, dt);

                s.AppliedAngularInput = new Vec3(x, y, z);
            }
        }

        /// <summary>
        /// 单轴的最终操舵意图。
        ///
        /// 优先级（逐轴）：
        ///   1. 命令输入 —— 手动操舵与敌舰 AI 都写这一条通道，谁在按谁说了算。
        ///   2. 自动朝向 —— 辅助接管时给出的是**目标角速度**，这里折算成输入。
        ///   3. 飞控自动回正 —— 前两者都没有时，反喷把残余角速度线性拉回 0：
        ///      u = -ω/(α·dt)，|ω| 小于一帧能改变的量时不饱和，代进去正好落到 0 且不越过；
        ///      否则截到 ±1，满反喷线性减速。减速 → 收力 → 停住，没有阶跃。
        ///
        /// 「自动朝向接管」由 assistOwns 显式给出，不能靠「输入是不是 0」去猜：
        /// 猜的话，「保持当前角速度」（输入正好为 0）会被回正分量接管掉，
        /// 转向中途速率就被抹平了。
        /// </summary>
        public static float ResolveAxis(float omega, float cmd, float assistRate, bool assistOwns,
                                        float accel, bool flightAssist, float dt)
        {
            // 1) 命令输入优先：谁在按谁说了算（输入已归一化，这里只防越界）。
            if (Math.Abs(cmd) > Epsilon)
                return cmd > 1f ? 1f : (cmd < -1f ? -1f : cmd);

            // 2) 自动朝向接管这一轴：把目标角速度折算成本 tick 的输入。
            if (assistOwns) return InputForTargetRate(omega, assistRate, accel, dt);

            // 3) 飞控自动回正。关掉飞控 = 纯牛顿：没有反喷，角速度永远保持。
            if (!flightAssist) return 0f;
            float maxDelta = accel * dt;
            return maxDelta > 1e-9f ? Clamp(-omega / maxDelta, -1f, 1f) : 0f;
        }

        /// <summary>
        /// 目标角速度 → 归一化操舵输入。复用 <see cref="InputForTargetRate"/>：
        /// 速率与加速度都受舰船参数限制，不会一步跳到目标速率。
        /// </summary>
        public static Vec3 RatesToInput(CombatShip s, Vec3 rates, float dt)
        {
            if (s == null || s.Stats == null) return Vec3.Zero;
            var m = s.Stats.Maneuver;
            return new Vec3(
                InputForTargetRate(s.AngularVelocity.X, rates.X, m.PitchAccelDps2, dt),
                InputForTargetRate(s.AngularVelocity.Y, rates.Y, m.YawAccelDps2, dt),
                InputForTargetRate(s.AngularVelocity.Z, rates.Z, m.RollAccelDps2, dt));
        }

        /// <summary>
        /// 单轴积分。**input 必须是已经算好的最终操舵意图**（见 <see cref="ResolveAppliedInput"/>）：
        /// 这里不再内部生成回正分量，免得与最终意图重复，也免得计费看到的和执行的不是一回事。
        /// assist 只决定死区处理：飞控开着且这一轴没有输入时，把贴零的角速度直接归零。
        /// </summary>
        public static float StepAxis(float omega, float input, float maxRate, float accel, bool assist, float dt)
        {
            if (input > 1f) input = 1f;
            else if (input < -1f) input = -1f;

            omega += input * accel * dt;

            if (omega > maxRate) omega = maxRate;
            else if (omega < -maxRate) omega = -maxRate;

            if (assist && Math.Abs(input) <= Epsilon && Math.Abs(omega) < DeadZoneDps)
                omega = 0f;

            return omega;
        }

        /// <summary>把「目标角速度」折算成归一化输入，AI 与滚转回平共用。</summary>
        public static float InputForTargetRate(float current, float target, float accel, float dt)
        {
            float maxDelta = accel * dt;
            if (maxDelta <= 1e-9f) return 0f;
            float u = (target - current) / maxDelta;
            if (u > 1f) return 1f;
            if (u < -1f) return -1f;
            return u;
        }

        private static float Clamp(float v, float min, float max)
            => v < min ? min : (v > max ? max : v);

        /// <summary>
        /// 滚转姿态回平：把机翼拉回世界 +Y。默认关闭——太空没有黄道面这个「上」。
        /// 俯仰接近 ±90° 时机体 up 与舰首平行、参考退化，用 wt 淡出，否则会自己乱滚。
        /// </summary>
        private static float RollLevelingInput(CombatShip s, ManeuverProfile m, float dt)
        {
            Vec3 forward = s.Attitude.Forward;
            Vec3 up = s.Attitude.Up;

            float wt = 1f - Math.Abs(Vec3.Dot(forward, Vec3.Up));
            if (wt < 0.05f) return 0f;

            float sin = Vec3.Dot(Vec3.Cross(up, Vec3.Up), forward);
            float cos = Vec3.Dot(up, Vec3.Up);
            float errDeg = (float)Math.Atan2(sin, cos) * Rad2Deg;

            float target = errDeg * 2f * wt;
            if (target > m.RollRateDps) target = m.RollRateDps;
            else if (target < -m.RollRateDps) target = -m.RollRateDps;

            return InputForTargetRate(s.AngularVelocity.Z, target, m.RollAccelDps2, dt);
        }
    }
}
