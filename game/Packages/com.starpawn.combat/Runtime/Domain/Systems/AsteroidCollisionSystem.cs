// 舰-陨石碰撞：运动线段对「陨石半径 + 舰体半径」的扫掠检测与简化响应。
//
// 为什么必须扫掠：舰速 2–3 km/s × 1/30 s ≈ 0.1 km/tick 看似不大，但陨石半径只有
// 1–10 km、慢速贴近时一步就能陷入球心附近，点检测会漏掉穿越过程、也算不出撞击法向。
// 用运动线段（PrevPos→Pos，MovementSystem 刚写好的本 tick 位移）与弹丸扫掠同一套数学
// （SimGeometry.SegmentSphere），最早接触点先行处理。
//
// 响应是确定性的简化版（v1，方便调试导航，不做冲量/旋转耦合）：
//   1. 去穿透：把舰放到接触面外（膨胀半径 + SurfaceGap 间隙）；
//   2. 去法向速度：只移除朝向陨石内部的分量，**保留切向滑动**——擦过表面不蛮横拦停；
//   3. 按撞击法向速度扣血：物理撞击无视护盾（护盾是能量武器防御）；
//   4. 初始重叠/停驻：法向撞击速度低于 MinImpactKps 只去穿透不扣血，
//      贴在表面缓慢滑动的舰不会每步重复掉血。
//
// 槽位：MovementSystem.Step 之后（PrevPos→Pos 是本 tick 的真实位移）、
// TargetingSystem 之前（位置已定，解算提前量不回退）。
// 本系统对所有舰一视同仁：玩家手动操舵、敌舰 AI、导航避让失败都撞同样的墙。

using System;
using StarPawn.Combat.Contracts;
using StarPawn.Foundation;

namespace StarPawn.Combat.Domain.Systems
{
    public static class AsteroidCollisionSystem
    {
        /// <summary>去穿透后保留在表面外的间隙（km），防止浮点误差导致下一步又判重叠。</summary>
        public const float SurfaceGapKm = 0.05f;
        /// <summary>
        /// 最小撞击法向速度（km/s）：低于它只去穿透、不扣血。贴面滑行（法向速度≈0）
        /// 与初始重叠的舰因此不会每步重复掉血。
        /// </summary>
        public const float MinImpactKps = 0.05f;
        /// <summary>撞击伤害系数：伤害点 = 法向撞击速度（km/s）× 该值。</summary>
        public const float DamagePerKmps = 12f;

        public static void Step(CombatWorld w)
        {
            if (w == null) return;

            for (int i = 0; i < w.Ships.Count; i++)
            {
                var s = w.Ships[i];
                if (!s.IsAlive) continue;

                // 最早接触：先撞上哪块石头就先处理哪块（一 tick 穿两块的情形极少，
                // 处理完第一块位置已修正，下一 tick 自然轮到第二块）。
                Obstacle hitRock = null;
                float bestT = float.MaxValue;
                Vec3 move = s.Pos - s.PrevPos;

                for (int r = 0; r < w.Rocks.Count; r++)
                {
                    var rock = w.Rocks[r];
                    if (!rock.IsAlive) continue;
                    float sweepRadius = rock.RadiusKm + s.RadiusKm;
                    Vec3 a = s.PrevPos - rock.Pos;
                    Vec3 b = s.Pos - rock.Pos;
                    if (SimGeometry.SegmentSphere(a, b, sweepRadius, out float t) && t < bestT)
                    {
                        bestT = t;
                        hitRock = rock;
                    }
                }

                if (hitRock == null) continue;
                Resolve(w, s, hitRock, move, bestT);
            }
        }

        /// <summary>去穿透 → 去法向速度 → 按法向撞击速度扣血。确定性响应，不引入随机。</summary>
        private static void Resolve(CombatWorld w, CombatShip s, Obstacle rock, Vec3 move, float t)
        {
            // 接触点与接触法向。退化情形（接触点恰在球心——数值上不该发生）：
            // 沿本 tick 位移的反方向推出去，保证有确定的出口。
            Vec3 contact = s.PrevPos + move * t;
            Vec3 normal = contact - rock.Pos;
            float nLen = normal.Length;
            if (nLen > 1e-6f)
                normal /= nLen;
            else
                normal = move.SqrLength > 1e-12f ? (-move).Normalized : s.Attitude.Forward * -1f;

            // 1. 去穿透：放到接触面外。
            float minDist = rock.RadiusKm + s.RadiusKm + SurfaceGapKm;
            s.Pos = rock.Pos + normal * minDist;

            // 2. 去法向速度：只移除朝向陨石内部的分量（vn < 0），切向保留 → 可以贴面滑动。
            float vn = Vec3.Dot(s.Velocity, normal);
            if (vn >= 0f) return; // 正在离开或纯切向：不扣血

            s.Velocity -= normal * vn;
            float impact = -vn;

            // 3. 按撞击法向速度扣血。物理撞击不走护盾/装甲结算——那是能量武器的防御口径。
            if (impact < MinImpactKps) return;

            float damage = impact * DamagePerKmps;
            s.Hull = Math.Max(0f, s.Hull - damage);
            w.Emit("ShipHitAsteroid", s.Id, rock.Id,
                "撞击陨石，法向速度 " + impact.ToString("0.00") + " km/s，损失 " +
                damage.ToString("0") + " 点结构" + (s.Hull <= 0f ? "（击沉）" : ""));
        }
    }
}
