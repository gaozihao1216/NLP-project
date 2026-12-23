// 胜负与战斗事实。Combat 只产出事实（谁沉了、剩多少血），不决定军功与剧情。

using System.Collections.Generic;
using StarPawn.Combat.Contracts;
using StarPawn.Foundation;

namespace StarPawn.Combat.Domain.Systems
{
    public static class ObjectiveSystem
    {
        public static void Step(CombatWorld w, float dt)
        {
            if (w.Phase != BattlePhase.Running) return;

            int allies = 0, enemies = 0;
            for (int i = 0; i < w.Ships.Count; i++)
            {
                var s = w.Ships[i];
                // 技能单位与任务运输舰都不算作"我方还没输"的常规舰队筹码。
                if (!s.IsAlive || !SkillUnitSystem.IsFleetShip(s)) continue;
                if (s.IsAlly) allies++; else enemies++;
            }

            var obj = w.Spec.Objective;
            BattleMode mode = BattleContractRules.ResolveMode(w.Spec);
            bool protectTarget = mode == BattleMode.Escort || mode == BattleMode.Breakthrough;

            if (protectTarget)
            {
                var target = obj != null && !obj.TargetId.IsEmpty ? w.FindShip(obj.TargetId) : null;
                if (target == null || !target.IsAlive)
                {
                    EndPhase(w, BattlePhase.Defeat,
                        target != null ? target.Id : default(EntityId), "护航目标被击沉");
                    return;
                }

                // 护航/突破的核心胜利条件是目标舰抵达航线终点；敌方全灭不直接结束战斗。
                if (obj != null && obj.Route != null && obj.Route.Waypoints != null &&
                    obj.Route.Waypoints.Length > 0)
                {
                    Vec3 destination = obj.Route.Waypoints[obj.Route.Waypoints.Length - 1];
                    float arrivalRadius = obj.Route.ArrivalRadiusKm > 0f ? obj.Route.ArrivalRadiusKm : 0f;
                    if (Vec3.Distance(target.Pos, destination) <= arrivalRadius + 1e-3f)
                    {
                        EndPhase(w, BattlePhase.Victory, target.Id,
                            mode == BattleMode.Escort ? "运输舰安全抵达终点" : "目标舰抵达终点");
                        return;
                    }
                }
                else if (enemies == 0)
                {
                    // 兼容旧 ProtectTarget（无航线）行为：击溃敌方即达成保护。
                    EndPhase(w, BattlePhase.Victory, target.Id, "敌方编队被击溃");
                    return;
                }

                if (allies == 0)
                {
                    EndPhase(w, BattlePhase.Defeat, default(EntityId), "我方编队全灭");
                    return;
                }
                if (obj != null && obj.TimeLimitSeconds > 0f && w.Clock.Seconds >= obj.TimeLimitSeconds)
                {
                    EndPhase(w, BattlePhase.Defeat, default(EntityId), "到达时限");
                }
                return;
            }

            if (enemies == 0 && !ReinforcementsRemaining(w))
            {
                EndPhase(w, BattlePhase.Victory, default(EntityId), "敌方编队被击溃");
                return;
            }
            if (allies == 0)
            {
                EndPhase(w, BattlePhase.Defeat, default(EntityId), "我方编队全灭");
                return;
            }

            if (obj != null && obj.TimeLimitSeconds > 0f && w.Clock.Seconds >= obj.TimeLimitSeconds)
            {
                // 限时任务超时：Survive 判达成，其余判失败。
                EndPhase(w, mode == BattleMode.Survive ? BattlePhase.Victory : BattlePhase.Defeat,
                    default(EntityId), "到达时限");
            }
        }

        /// <summary>
        /// 歼灭战里敌军增援尚未刷完时，即使当前场上敌舰暂时为 0 也不能判胜；
        /// 等总刷新数达到规则上限且最后一批被击沉后才结束。
        /// </summary>
        private static bool ReinforcementsRemaining(CombatWorld w)
        {
            var rule = w != null && w.Spec != null ? w.Spec.EnemyReinforcement : null;
            if (rule == null || !rule.Enabled || rule.Templates == null || rule.Templates.Length == 0)
                return false;
            if (rule.MaxSpawns <= 0) return true;
            var state = w.Reinforcement;
            return state == null || state.SpawnedCount < rule.MaxSpawns;
        }

        /// <summary>
        /// 结束战斗：置阶段、发事件、清掉所有活动中的飞行辅助。
        ///
        /// 战斗一结束，辅助就没有意义了——留着会让快照显示「还在对齐中」，与实际不符。
        /// 结束原因记成「战斗结束」，与「舰船被击沉」区分开。
        /// </summary>
        private static void EndPhase(CombatWorld w, BattlePhase phase, EntityId target, string detail)
        {
            w.Phase = phase;
            w.Emit(phase == BattlePhase.Victory ? "Victory" : "Defeat",
                default(EntityId), target, detail);
            AssistSystem.ClearForBattleEnd(w);
            NavigationSystem.ClearForBattleEnd(w);
        }

        public static BattleResult BuildResult(CombatWorld w)
        {
            var outcomes = new List<ShipBattleOutcome>();
            var destroyedEnemies = new List<EntityId>();
            var lostAllies = new List<EntityId>();

            for (int i = 0; i < w.Ships.Count; i++)
            {
                var s = w.Ships[i];
                // 技能单位与任务运输舰不写回长期战损、不进击沉战果。
                if (!SkillUnitSystem.IsFleetShip(s)) continue;
                bool lost = !s.IsAlive;
                if (lost)
                {
                    if (s.IsAlly) lostAllies.Add(s.Id);
                    else destroyedEnemies.Add(s.Id);
                }
                outcomes.Add(new ShipBattleOutcome
                {
                    ShipId = s.Id,
                    IsLost = lost,
                    // 存活的舰必须带回真实损伤，否则战略侧无法回写长期战损。
                    HullAfter01 = s.HullAfter01,
                    AmmoRemaining = 0
                });
            }

            BattleMode mode = BattleContractRules.ResolveMode(w.Spec);
            bool protectTarget = mode == BattleMode.Escort || mode == BattleMode.Breakthrough;
            bool convoyArrived = protectTarget && w.Convoy != null && w.Convoy.Arrived;
            bool targetLost = false;
            if (protectTarget && w.Spec.Objective != null && !w.Spec.Objective.TargetId.IsEmpty)
            {
                var target = w.FindShip(w.Spec.Objective.TargetId);
                targetLost = target == null || !target.IsAlive;
            }

            return new BattleResult
            {
                BattleId = w.Spec.BattleId,
                Victory = w.Phase == BattlePhase.Victory,
                DestroyedEnemyIds = destroyedEnemies.ToArray(),
                LostAllyIds = lostAllies.ToArray(),
                ShipOutcomes = outcomes.ToArray(),
                ElapsedSeconds = w.Clock.Seconds,
                ObjectivesComplete = w.Phase == BattlePhase.Victory,
                ConvoyArrived = convoyArrived,
                ConvoyTargetLost = targetLost
            };
        }

        public static BattleResult CloneResult(BattleResult src)
        {
            if (src == null) return null;
            var outcomes = new ShipBattleOutcome[src.ShipOutcomes.Length];
            for (int i = 0; i < outcomes.Length; i++)
            {
                var o = src.ShipOutcomes[i];
                outcomes[i] = new ShipBattleOutcome
                {
                    ShipId = o.ShipId, IsLost = o.IsLost,
                    HullAfter01 = o.HullAfter01, AmmoRemaining = o.AmmoRemaining
                };
            }
            return new BattleResult
            {
                BattleId = src.BattleId,
                Victory = src.Victory,
                DestroyedEnemyIds = (EntityId[])src.DestroyedEnemyIds.Clone(),
                LostAllyIds = (EntityId[])src.LostAllyIds.Clone(),
                ShipOutcomes = outcomes,
                ElapsedSeconds = src.ElapsedSeconds,
                ObjectivesComplete = src.ObjectivesComplete,
                ConvoyArrived = src.ConvoyArrived,
                ConvoyTargetLost = src.ConvoyTargetLost
            };
        }
    }
}
