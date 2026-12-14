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
            state.ReadyAt = now + definition.CooldownSeconds;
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

        /// <summary>电磁干扰激活时返回定义倍率；否则为 1。</summary>
        public static float ElectromagneticExposureMultiplier(CombatShip ship, float now)
        {
            if (ship == null) return 1f;
            foreach (var pair in ship.Countermeasures)
            {
                var state = pair.Value;
                if (state == null || state.Definition == null ||
                    state.Definition.Kind != CountermeasureKind.ElectromagneticJam ||
                    !state.IsActive(now)) continue;
                return state.Definition.ElectromagneticExposureMultiplier;
            }
            return 1f;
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
