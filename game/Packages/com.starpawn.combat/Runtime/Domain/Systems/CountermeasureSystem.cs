// 对抗措施：热诱弹与电磁干扰。
//
// 热诱弹只生成独立诱饵实体，不进入 DetectionSystem / Ships / VisibilityRecord；
// 制导弹读取诱饵并偏转制导点属于后续实现，本系统只提供状态与寿命。
// 电磁干扰在当前版本直接作用于探测公式：激活期间降低本舰电磁暴露。

using System;
using System.Collections.Generic;
using StarPawn.Combat.Contracts;
using StarPawn.Foundation;

namespace StarPawn.Combat.Domain.Systems
{
    public static class CountermeasureSystem
    {
        public static CommandResult ValidateActivate(CombatWorld w, EntityId shipId,
            string definitionId, out CountermeasureDefinition definition)
        {
            definition = null;
            if (w == null || w.Spec == null) return CommandResult.Fail("NOT_INITIALIZED", "战斗未初始化");
            var ship = w.FindShip(shipId);
            if (ship == null || !ship.IsAlive)
                return CommandResult.Fail("NO_SUCH_SHIP", "没有该舰: " + shipId);
            definition = FindDefinition(w, definitionId);
            if (definition == null)
                return CommandResult.Fail("NO_SUCH_COUNTERMEASURE", "没有该对抗措施配置: " + definitionId);

            CountermeasureState state;
            if (ship.Countermeasures.TryGetValue(definition.Id, out state) &&
                !state.IsReady(w.Clock.Seconds))
                return CommandResult.Fail("COUNTERMEASURE_COOLDOWN",
                    "对抗措施冷却中，剩余 " + (state.ReadyAt - w.Clock.Seconds).ToString("0.0") + " s");
            if (ship.Energy < definition.EnergyCost)
                return CommandResult.Fail("COUNTERMEASURE_POWER_LOW",
                    "能量不足，需要 " + definition.EnergyCost.ToString("0.0"));
            return CommandResult.Ok();
        }

        /// <summary>应用已通过校验的释放命令。命令在 ApplyPendingCommands 中落地。</summary>
        public static void Activate(CombatWorld w, CombatShip ship, CountermeasureDefinition definition)
        {
            if (w == null || ship == null || definition == null) return;
            float now = w.Clock.Seconds;

            CountermeasureState state;
            if (!ship.Countermeasures.TryGetValue(definition.Id, out state))
            {
                state = new CountermeasureState();
                ship.Countermeasures.Add(definition.Id, state);
            }
            state.Definition = definition;
            float cooldownSeconds = CooldownFor(ship, definition);
            state.CooldownSeconds = cooldownSeconds;
            state.ReadyAt = now + cooldownSeconds;
            state.ActiveUntil = now + definition.DurationSeconds;
            ship.Energy = Math.Max(0f, ship.Energy - definition.EnergyCost);

            if (definition.Kind == CountermeasureKind.HeatFlare)
                SpawnFlares(w, ship, definition, state.ActiveUntil);

            w.Emit("CountermeasureActivated", ship.Id, default(EntityId),
                definition.Id + " 激活，持续 " + definition.DurationSeconds.ToString("0") + " s");
        }

        /// <summary>推进诱饵位置并回收到期状态。Squad / 视野均不消费这些诱饵。</summary>
        public static void Step(CombatWorld w, float dt)
        {
            if (w == null) return;
            float now = w.Clock.Seconds;
            for (int i = w.HeatFlares.Count - 1; i >= 0; i--)
            {
                var flare = w.HeatFlares[i];
                if (flare == null || !flare.IsAlive(now))
                {
                    w.HeatFlares.RemoveAt(i);
                    continue;
                }
                flare.Pos = flare.Pos + flare.Velocity * dt;
            }
        }

        /// <summary>
        /// 制导弹用：目标附近的有效热诱弹干扰强度（0..1，多枚叠加后钳制）。
        /// 只读查询，不消费 RNG、不改诱饵状态，保证确定性。
        /// </summary>
        public static float DecoyStrengthNear(CombatWorld w, Vec3 positionKm, float radiusKm, float now)
        {
            if (w == null || radiusKm <= 0f) return 0f;
            float total = 0f;
            for (int i = 0; i < w.HeatFlares.Count; i++)
            {
                var flare = w.HeatFlares[i];
                if (flare == null || !flare.IsAlive(now)) continue;
                if (Vec3.Distance(flare.Pos, positionKm) > radiusKm) continue;
                total += Math.Max(0f, flare.Strength);
            }
            return total > 1f ? 1f : total;
        }

        /// <summary>给目标舰施加/刷新热标记：取更强强度、更晚到期，与现有标记叠加取强。</summary>
        public static void ApplyHeatMark(CombatShip target, float strength, float durationSeconds, float now)
        {
            if (target == null || durationSeconds <= 0f || strength <= 0f) return;
            float end = now + durationSeconds;
            // 强度与到期必须属于同一次标记：否则弱标记会把旧强标记的到期延长，
            // 造成"强度 1.0 持续到新标记到期"的污染。只在新标记到期更晚时整体替换。
            if (end > target.HeatMarkUntil)
            {
                target.HeatMarkStrength = Math.Min(1f, strength);
                target.HeatMarkUntil = end;
            }
        }

        /// <summary>
        /// 电磁干扰激活时返回最强倍率（最小暴露）；否则为 1。
        /// 遍历全部取 min，不依赖 Dictionary 枚举顺序——多干扰并存时结果确定。
        /// </summary>
        public static float ElectromagneticExposureMultiplier(CombatShip ship, float now)
        {
            if (ship == null) return 1f;
            float best = 1f;
            foreach (var pair in ship.Countermeasures)
            {
                var state = pair.Value;
                if (state == null || state.Definition == null ||
                    state.Definition.Kind != CountermeasureKind.ElectromagneticJam ||
                    !state.IsActive(now)) continue;
                float factor = state.Definition.ElectromagneticExposureMultiplier;
                if (factor < best) best = factor;
            }
            return best;
        }

        public static CountermeasureSnapshot[] BuildSnapshots(CombatWorld w)
        {
            if (w == null) return new CountermeasureSnapshot[0];
            float now = w.Clock.Seconds;
            var list = new List<CountermeasureSnapshot>();
            for (int i = 0; i < w.Ships.Count; i++)
            {
                var ship = w.Ships[i];
                foreach (var pair in ship.Countermeasures)
                {
                    var state = pair.Value;
                    if (state == null || state.Definition == null) continue;
                    list.Add(new CountermeasureSnapshot
                    {
                        ShipId = ship.Id,
                        DefinitionId = state.Definition.Id,
                        Kind = state.Definition.Kind,
                        Active = state.IsActive(now),
                        Remaining01 = state.Remaining01(now),
                        Cooldown01 = state.Cooldown01(now)
                    });
                }
            }
            return list.ToArray();
        }

        public static void AddSkillAvailability(CombatWorld w, CombatShip ship, List<ShipSkillSnapshot> skills)
        {
            if (w.Spec.Countermeasures == null) return;
            float now = w.Clock.Seconds;
            foreach (var definition in w.Spec.Countermeasures)
            {
                var check = ValidateActivate(w, ship.Id, definition.Id, out _);
                ship.Countermeasures.TryGetValue(definition.Id, out var state);
                skills.Add(new ShipSkillSnapshot(ship.Id, definition.Id, check.Error.Code,
                    CooldownFor(ship, definition), Math.Max(0f, (state?.ReadyAt ?? now) - now),
                    Math.Max(0f, (state?.ActiveUntil ?? now) - now)));
            }
        }

        private static float CooldownFor(CombatShip ship, CountermeasureDefinition definition)
        {
            float mult = ship != null && ship.SkillCooldownMultiplier > 0f
                ? ship.SkillCooldownMultiplier : 1f;
            return Math.Max(0f, definition.CooldownSeconds * mult);
        }

        public static HeatFlareSnapshot[] BuildFlareSnapshots(CombatWorld w)
        {
            if (w == null || w.HeatFlares.Count == 0) return new HeatFlareSnapshot[0];
            float now = w.Clock.Seconds;
            var arr = new HeatFlareSnapshot[w.HeatFlares.Count];
            for (int i = 0; i < arr.Length; i++)
            {
                var flare = w.HeatFlares[i];
                float total = Math.Max(0.01f, flare.ExpiresAt - flare.SpawnedAt);
                float life = flare.ExpiresAt > now
                    ? (flare.ExpiresAt - now) / total
                    : 0f;
                arr[i] = new HeatFlareSnapshot
                {
                    Id = flare.Id,
                    OwnerId = flare.OwnerId,
                    X = flare.Pos.X, Y = flare.Pos.Y, Z = flare.Pos.Z,
                    Strength = flare.Strength,
                    Lifetime01 = life < 0f ? 0f : (life > 1f ? 1f : life)
                };
            }
            return arr;
        }

        private static void SpawnFlares(CombatWorld w, CombatShip ship,
            CountermeasureDefinition definition, float expiresAt)
        {
            int count = Math.Max(1, definition.HeatFlareCount);
            for (int i = 0; i < count; i++)
            {
                float angle = (float)(2.0 * Math.PI * i / count);
                Vec3 local = new Vec3(
                    (float)Math.Cos(angle) * definition.HeatFlareSpreadKm,
                    0f,
                    (float)Math.Sin(angle) * definition.HeatFlareSpreadKm);
                Vec3 drift = ship.Attitude.Rotate(local).Normalized * BattleRules.HeatFlareDriftKps;
                w.HeatFlares.Add(new HeatFlareDecoy
                {
                    Id = new EntityId(w.NextHeatFlareId()),
                    OwnerId = ship.Id,
                    Pos = ship.Pos + ship.Attitude.Rotate(local),
                    Velocity = ship.Velocity + drift,
                    Strength = definition.HeatFlareStrength,
                    SpawnedAt = w.Clock.Seconds,
                    ExpiresAt = expiresAt
                });
            }
        }

        private static CountermeasureDefinition FindDefinition(CombatWorld w, string id)
        {
            if (w == null || w.Spec == null || w.Spec.Countermeasures == null || string.IsNullOrEmpty(id)) return null;
            for (int i = 0; i < w.Spec.Countermeasures.Length; i++)
            {
                var def = w.Spec.Countermeasures[i];
                if (def != null && def.Id == id) return def;
            }
            return null;
        }
    }
}
