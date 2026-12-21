// 弹道：逐 tick 积分，累计路程，超过炮的最大射程就销毁。
// 保留 PrevPos 给 DamageSystem 做扫掠——7.3 km/tick 的位移不可能靠点检测命中。

using System;
using StarPawn.Combat.Contracts;

namespace StarPawn.Combat.Domain.Systems
{
    public static class ProjectileSystem
    {
        public static void Step(CombatWorld w, float dt)
        {
            for (int i = 0; i < w.Shells.Count; i++)
            {
                var p = w.Shells[i];
                if (!p.Alive) continue;

                if (p.Guided) GuidedStep(w, p, dt);
                else BallisticStep(p, dt);

                if (p.TravelledKm > p.MaxRangeKm)
                    p.Alive = false;
            }
        }

        /// <summary>普通弹：沿固定世界速度直线积分，与历史行为逐字一致。</summary>
        private static void BallisticStep(Projectile p, float dt)
        {
            p.PrevPos = p.Pos;
            Vec3 delta = p.Vel * dt;
            p.Pos = p.Pos + delta;
            p.TravelledKm += delta.Length;
        }

        /// <summary>
        /// 制导弹：先按发射方向直飞 GuidedFlightKm，再进入寻的。
        /// 主舰版寻的受热诱弹干扰（用 w.Rng 抽一次，可复现）；僚机版在 HomingRangeKm 内自锁且不受干扰。
        /// 命中仍由 DamageSystem 的扫掠负责，这里只改速度方向——不直接结算伤害。
        /// </summary>
        private static void GuidedStep(CombatWorld w, Projectile p, float dt)
        {
            p.PrevPos = p.Pos;
            float now = w.Clock.Seconds;

            if (!p.HomingActive)
            {
                if (p.LaunchedByWingman)
                {
                    // 僚机版：直线飞行中若目标进入自锁距离就锁定；未锁定则保持直线。
                    var target = p.TargetId.IsEmpty ? null : w.FindShip(p.TargetId);
                    if (target != null && target.IsAlive &&
                        Vec3.Distance(p.Pos, target.Pos) <= p.HomingRangeKm)
                    {
                        p.HomingActive = true;
                        w.Emit("GuidedLock", p.OwnerId, target.Id,
                            "僚机制导弹自锁 " + target.Id);
                    }
                }
                else if (p.TravelledKm >= p.GuidedFlightKm)
                {
                    p.HomingActive = true;
                }
            }

            // 主舰版进入寻的后抽一次脱把判定：每弹恰好消费一次 RNG（无论有无诱饵），
            // 保证消费次数不随战场状态漂移；概率按诱饵强度乘以固定系数。
            if (p.HomingActive && !p.LaunchedByWingman && !p.DecoyChecked)
            {
                var target = p.TargetId.IsEmpty ? null : w.FindShip(p.TargetId);
                if (target != null && target.IsAlive)
                {
                    float decoy = CountermeasureSystem.DecoyStrengthNear(w, target.Pos,
                        BattleRules.GuidedDecoyRadiusKm, now);
                    float roll = w.Rng.NextFloat();
                    p.DecoyChecked = true;
                    if (decoy > 0f && roll < decoy * BattleRules.GuidedDecoyBreakChance)
                    {
                        p.Decoyed = true;
                        w.Emit("GuidedDecoyed", p.OwnerId, target.Id, "制导弹被热诱弹诱离");
                    }
                }
            }

            // 寻的转向：未脱把且目标存活时，把速度方向缓慢转向目标当前位置。
            // 保留弹速大小，只改方向——这样射程与飞行时间仍由弹速决定。
            var homingTarget = p.TargetId.IsEmpty ? null : w.FindShip(p.TargetId);
            if (p.HomingActive && !p.Decoyed && homingTarget != null && homingTarget.IsAlive)
            {
                Vec3 desired = homingTarget.Pos - p.Pos;
                float d = desired.Length;
                if (d > 1e-4f)
                {
                    float speed = p.Vel.Length;
                    Vec3 dir = p.Vel.Normalized;
                    Vec3 toTarget = desired / d;
                    float maxTurnRad = BattleRules.GuidedTurnRateDps * dt / 57.29578f;
                    Vec3 turned = RotateTowards(dir, toTarget, maxTurnRad);
                    p.Vel = turned * speed;
                }
            }

            Vec3 delta = p.Vel * dt;
            p.Pos = p.Pos + delta;
            p.TravelledKm += delta.Length;
        }

        /// <summary>
        /// 球面旋转：把 from 绕轴朝 to 转最多 maxRad。用 Rodrigues 公式，
        /// 不同于线性插值——后者在目标接近后方时 sinθ→0 会卡死，且实际角速度远低于标称。
        /// </summary>
        private static Vec3 RotateTowards(Vec3 from, Vec3 to, float maxRad)
        {
            float dot = Math.Max(-1f, Math.Min(1f, Vec3.Dot(from, to)));
            float theta = (float)Math.Acos(dot);
            if (theta <= 1e-5f) return from;
            float step = Math.Min(theta, maxRad);

            Vec3 axis = Vec3.Cross(from, to);
            if (axis.SqrLength < 1e-12f)
            {
                // 完全共线反向：绕任意一个垂直轴掉头。
                axis = Math.Abs(from.Y) < 0.9f ? Vec3.Cross(from, Vec3.Up) : Vec3.Cross(from, new Vec3(1f, 0f, 0f));
            }
            axis = axis.Normalized;
            float cos = (float)Math.Cos(step);
            float sin = (float)Math.Sin(step);
            return (from * cos + Vec3.Cross(axis, from) * sin).Normalized;
        }
    }
}
