// 护航舰副炮式自动开火：只产出瞄准点与开火请求，不改操舵与推力。
// 与敌舰 AI 共用 CombatMath 的提前量口径；舰被击沉后自然退出循环。

using StarPawn.Combat.Contracts;

namespace StarPawn.Combat.Domain.Systems
{
    public static class EscortAutoFireSystem
    {
        /// <summary>每 tick 在 TargetingSystem 之后、WeaponSystem 之前调用。</summary>
        public static void Step(CombatWorld w)
        {
            for (int i = 0; i < w.Ships.Count; i++)
            {
                var s = w.Ships[i];
                if (!s.IsAlly || !s.IsAlive || !s.AutoFire) continue;
                if (s.Role == SquadRole.Flagship || s.Stats == null) continue;

                CombatShip target = NearestOpponent(w, s);
                if (target == null) continue;
                if (!DetectionSystem.CanPlayerLock(w, target.Id)) continue;
                if (Vec3.Distance(s.Pos, target.Pos) > s.Stats.GunRangeKm) continue;

                Vec3 aim;
                if (!CombatMath.TryLeadPoint(s.Pos, s.Velocity, target.Pos, target.Velocity,
                        s.Stats.ShellVelocityKps, out aim))
                    aim = target.Pos;

                s.AimPoint = aim;
                s.HasAim = true;
                // 射界由炮座自己判：副炮不转船去追目标，只打本座射界内的窗口。
                s.FireRequested = true;
            }
        }

        private static CombatShip NearestOpponent(CombatWorld w, CombatShip self)
        {
            CombatShip best = null;
            float bestSqr = float.MaxValue;
            for (int i = 0; i < w.Ships.Count; i++)
            {
                var other = w.Ships[i];
                if (other.IsAlly == self.IsAlly || !other.IsAlive) continue;
                float sqr = (other.Pos - self.Pos).SqrLength;
                if (sqr < bestSqr)
                {
                    bestSqr = sqr;
                    best = other;
                }
            }
            return best;
        }
    }
}
