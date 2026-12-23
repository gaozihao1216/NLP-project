// 敌军持续增援：场上存活敌舰低于目标值时，按随机延迟逐艘补充。
//
// 设计口径：
//   · 低于目标值才排程，且每次只补一艘；等待期走独立确定性随机源，
//     所以刚击沉一艘不会下一 tick 立刻刷出；
//   · 增援出生点在运输舰（或战场中心）周围按距离区间随机选取，
//     并避开陨石、现有舰船与战场边界；
//   · 增援是常规敌方舰队单位，进入探测、锁定、伤害、胜负与结算统计。

using System;
using StarPawn.Combat.Contracts;
using StarPawn.Foundation;

namespace StarPawn.Combat.Domain.Systems
{
    public static class EnemyReinforcementSystem
    {
        /// <summary>增援出生点与陨石 / 现有舰体之间保留的净空（km）。</summary>
        public const float SpawnClearanceKm = 12f;
        private const float TwoPi = 6.2831853f;
        private const float Rad2Deg = 57.29578f;
        private const int SpawnAttempts = 48;

        public static void Initialize(CombatWorld w)
        {
            var rule = w != null && w.Spec != null ? w.Spec.EnemyReinforcement : null;
            if (rule == null || !rule.Enabled || rule.Templates == null || rule.Templates.Length == 0) return;
            w.Reinforcement = new EnemyReinforcementState
            {
                Rng = new DeterministicRandom(unchecked(w.Spec.RandomSeed * 31 + 0x51A7E11))
            };
        }

        /// <summary>在清理阵亡舰之后、ObjectiveSystem 之前调用。</summary>
        public static void Step(CombatWorld w, float dt)
        {
            if (w == null || w.Phase != BattlePhase.Running) return;
            var rule = w.Spec != null ? w.Spec.EnemyReinforcement : null;
            if (rule == null || !rule.Enabled || rule.Templates == null || rule.Templates.Length == 0) return;

            var state = w.Reinforcement;
            if (state == null || state.Rng == null)
            {
                Initialize(w);
                state = w.Reinforcement;
                if (state == null) return;
            }

            int alive = CountAliveEnemies(w);
            if (alive >= rule.TargetAliveEnemies ||
                (rule.MaxSpawns > 0 && state.SpawnedCount >= rule.MaxSpawns))
            {
                state.PendingSpawnAtSeconds = -1f;
                return;
            }

            float now = w.Clock.Seconds;
            if (state.PendingSpawnAtSeconds < 0f)
            {
                state.PendingSpawnAtSeconds = now + RandomDelay(state.Rng, rule);
                return;
            }
            if (now + 1e-5f < state.PendingSpawnAtSeconds) return;

            var template = rule.Templates[state.Rng.NextInt(0, rule.Templates.Length)];
            if (template == null || !template.IsLaunchable)
            {
                state.PendingSpawnAtSeconds = now + RandomDelay(state.Rng, rule);
                return;
            }

            Vec3 position;
            float yaw, pitch;
            if (!TryPickSpawn(w, rule, template, state, out position, out yaw, out pitch))
            {
                // 当前找不到安全落点就稍后再试，不强行叠在舰船或陨石里。
                state.PendingSpawnAtSeconds = now + RandomDelay(state.Rng, rule);
                return;
            }

            var entry = new FleetEntry
            {
                ShipId = new EntityId(w.NextReinforcementId()),
                DefinitionId = template.DefinitionId,
                Role = template.Role,
                SquadIndex = template.SquadIndex >= 0 && template.SquadIndex < BattleRules.MaxSquads
                    ? template.SquadIndex : 0,
                Spawn = new SpawnPoint(position.X, position.Y, position.Z, yaw, pitch, 0f),
                AutoFire = template.AutoFire,
                IsTransport = false,
                FollowRoute = false,
                Stats = template.Stats,
                Equipment = template.Equipment,
                SkillCooldownMultiplier = template.SkillCooldownMultiplier,
                InheritedHull01 = 1f
            };
            var ship = CombatRuntime.MakeShip(entry, false);
            w.Ships.Add(ship);
            state.SpawnedCount++;
            state.PendingSpawnAtSeconds = -1f;
            w.Emit("ReinforcementArrived", ship.Id, default(EntityId), "敌方增援进入战区");
        }

        private static int CountAliveEnemies(CombatWorld w)
        {
            int alive = 0;
            for (int i = 0; i < w.Ships.Count; i++)
            {
                var s = w.Ships[i];
                if (s != null && !s.IsAlly && s.IsAlive) alive++;
            }
            return alive;
        }

        private static float RandomDelay(DeterministicRandom rng, EnemyReinforcementRule rule)
        {
            float range = rule.MaxDelaySeconds - rule.MinDelaySeconds;
            float delay = rule.MinDelaySeconds + (range > 0f ? rng.NextFloat() * range : 0f);
            return delay > 0.01f ? delay : 0.01f;
        }

        private static bool TryPickSpawn(CombatWorld w, EnemyReinforcementRule rule,
            FleetEntry template, EnemyReinforcementState state,
            out Vec3 position, out float yaw, out float pitch)
        {
            position = default(Vec3);
            yaw = 0f;
            pitch = 0f;
            float shipRadius = Math.Max(template.Stats.HullRadiusKm, template.Stats.ShieldRadiusKm);
            Vec3 center = w.Spec.BattlefieldCenterKm;
            float fieldRadius = w.Spec.BattlefieldRadiusKm;

            Vec3 anchor = center;
            CombatShip convoyTarget = null;
            if (w.Convoy != null && !w.Convoy.TargetId.IsEmpty)
            {
                convoyTarget = w.FindShip(w.Convoy.TargetId);
                if (convoyTarget != null && convoyTarget.IsAlive) anchor = convoyTarget.Pos;
            }

            float minDist = rule.MinSpawnDistanceKm;
            float maxDist = rule.MaxSpawnDistanceKm;
            for (int attempt = 0; attempt < SpawnAttempts; attempt++)
            {
                float angle = state.Rng.NextFloat() * TwoPi;
                float radius = minDist + state.Rng.NextFloat() * (maxDist - minDist);
                float height = (state.Rng.NextFloat() - 0.5f) * (maxDist - minDist) * 0.35f;
                var candidate = anchor + new Vec3(
                    (float)Math.Cos(angle) * radius, height, (float)Math.Sin(angle) * radius);
                if (Vec3.Distance(candidate, center) + shipRadius > fieldRadius) continue;
                if (!IsClear(w, candidate, shipRadius)) continue;

                position = candidate;
                Vec3 look = convoyTarget != null && convoyTarget.IsAlive
                    ? convoyTarget.Pos - candidate
                    : center - candidate;
                if (look.SqrLength > 1e-8f)
                {
                    look = look.Normalized;
                    yaw = (float)Math.Atan2(look.X, look.Z) * Rad2Deg;
                    pitch = -(float)Math.Asin(Math.Max(-1f, Math.Min(1f, look.Y))) * Rad2Deg;
                }
                return true;
            }
            return false;
        }

        private static bool IsClear(CombatWorld w, Vec3 candidate, float shipRadius)
        {
            for (int i = 0; i < w.Rocks.Count; i++)
            {
                var rock = w.Rocks[i];
                if (rock == null || !rock.IsAlive) continue;
                if (Vec3.Distance(candidate, rock.Pos) < rock.RadiusKm + shipRadius + SpawnClearanceKm)
                    return false;
            }
            for (int i = 0; i < w.Ships.Count; i++)
            {
                var other = w.Ships[i];
                if (other == null || !other.IsAlive) continue;
                float otherRadius = other.Stats != null
                    ? Math.Max(other.Stats.HullRadiusKm, other.Stats.ShieldRadiusKm) : 0.2f;
                if (Vec3.Distance(candidate, other.Pos) < shipRadius + otherRadius + SpawnClearanceKm)
                    return false;
            }
            return true;
        }
    }
}
