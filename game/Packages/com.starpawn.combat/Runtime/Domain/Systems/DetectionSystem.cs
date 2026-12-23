// 视野暴露：三通道指数衰减 + 阵营共享接触标记。
//
// 规则源在 docs/战斗层/18-视野设计.md：
//   - 光 / 热 / 电磁三条通道独立算 score = sensor × exposure × exp(-d / L)；
//   - 同一对观察者—目标取三通道最高分，不在友军之间求 max；
//   - 发现后直接把状态写到目标的 VisibilityRecord，友军共享这条记录；
//   - Detected → LastKnown（6 s）→ Unknown；LastKnown 不可锁定、不显示血量。
//
// 本版是 MVP：按观察者 × 目标遍历。绑定式检测（每艘敌舰只跟一个点亮者算分、
// 拉脱后重绑定）已记在文档里，本轮不实现。

using System;
using StarPawn.Combat.Contracts;
using StarPawn.Foundation;

namespace StarPawn.Combat.Domain.Systems
{
    public static class DetectionSystem
    {
        /// <summary>达到该分数即可发现目标。</summary>
        public const float ContactThreshold = 0.18f;
        /// <summary>达到该分数才允许火控锁定。</summary>
        public const float FireControlThreshold = 0.35f;
        /// <summary>失去接触后保留 LastKnown 的时间。</summary>
        public const float LastKnownSeconds = 6f;
        /// <summary>开火闪光 / 余热抬高光与热暴露的持续时间。</summary>
        public const float FireExposureSeconds = 2f;
        /// <summary>满推力档位带来的额外光 / 热暴露。</summary>
        public const float ThrustExposureBoost = 0.25f;
        /// <summary>刚开火时额外光 / 热暴露。</summary>
        public const float FireExposureBoost = 0.35f;

        private struct ChannelScore
        {
            public float Score;
            public DetectionChannel Channel;
        }

        /// <summary>单条 observer→target 视线上的三通道传输系数。</summary>
        private struct OcclusionFactors
        {
            public float Optical;
            public float Thermal;
            public float Electromagnetic;

            public static OcclusionFactors Clear => new OcclusionFactors
            {
                Optical = 1f,
                Thermal = 1f,
                Electromagnetic = 1f
            };
        }

        /// <summary>每 tick 在 Movement / AsteroidCollision 之后、Targeting 之前调用。</summary>
        public static void Step(CombatWorld w, bool silent = false)
        {
            if (w == null) return;
            float now = w.Clock.Seconds;

            ClearLocks(w.PlayerVisibility);
            ClearLocks(w.EnemyVisibility);

            for (int i = 0; i < w.Ships.Count; i++)
            {
                var observer = w.Ships[i];
                if (!observer.IsAlive || observer.Stats == null) continue;

                for (int j = 0; j < w.Ships.Count; j++)
                {
                    var target = w.Ships[j];
                    if (!target.IsAlive || target.Stats == null) continue;
                    if (target.IsAlly == observer.IsAlly) continue;

                    var score = BestScore(w, observer, target, now);
                    if (score.Score < ContactThreshold) continue;

                    var records = observer.IsAlly ? w.PlayerVisibility : w.EnemyVisibility;
                    MarkDetected(records, target, score.Channel, observer.Id, now,
                        score.Score >= FireControlThreshold, w, silent);
                }
            }

            Expire(w.PlayerVisibility, now, w);
            Expire(w.EnemyVisibility, now, w);
        }

        /// <summary>
        /// 战斗初始化时只在有限范围内注入初始接触：避免开局全是 Unknown，
        /// 但不让远距目标凭空进入双方视野。范围外目标由第一帧真实探测决定。
        /// </summary>
        public static void Seed(CombatWorld w)
        {
            if (w == null) return;
            float now = w.Clock.Seconds;
            float radius = BattleRules.InitialContactRadiusKm;

            for (int i = 0; i < w.Ships.Count; i++)
            {
                var observer = w.Ships[i];
                if (!observer.IsAlive || observer.Stats == null) continue;
                for (int j = 0; j < w.Ships.Count; j++)
                {
                    var target = w.Ships[j];
                    if (!target.IsAlive || target.Stats == null) continue;
                    if (target.IsAlly == observer.IsAlly) continue;
                    if (Vec3.Distance(observer.Pos, target.Pos) > radius) continue;

                    var records = observer.IsAlly ? w.PlayerVisibility : w.EnemyVisibility;
                    MarkDetected(records, target, DetectionChannel.Electromagnetic, observer.Id,
                        now, true, w, silent: true);
                }
            }
        }

        /// <summary>玩家侧是否可以锁定该目标：必须 Detected 且当前 tick 达到火控阈值。</summary>
        public static bool CanPlayerLock(CombatWorld w, EntityId targetId)
        {
            if (w == null) return false;
            VisibilityRecord record;
            if (!w.PlayerVisibility.TryGetValue(targetId, out record) || record == null) return false;
            return record.State == VisibilityState.Detected && record.CanLockThisTick;
        }

        /// <summary>敌方阵营是否可以锁定该目标：必须 Detected 且当前 tick 达到火控阈值。</summary>
        public static bool CanEnemyLock(CombatWorld w, EntityId targetId)
        {
            if (w == null) return false;
            VisibilityRecord record;
            if (!w.EnemyVisibility.TryGetValue(targetId, out record) || record == null) return false;
            return record.State == VisibilityState.Detected && record.CanLockThisTick;
        }

        /// <summary>测试 / 调试用：取某阵营视角下某目标的共享记录。</summary>
        public static VisibilityRecord TryGetRecord(CombatWorld w, EntityId targetId, bool playerView)
        {
            if (w == null) return null;
            var records = playerView ? w.PlayerVisibility : w.EnemyVisibility;
            VisibilityRecord record;
            return records.TryGetValue(targetId, out record) ? record : null;
        }

        private static void ClearLocks(System.Collections.Generic.Dictionary<EntityId, VisibilityRecord> records)
        {
            foreach (var kv in records)
                if (kv.Value != null) kv.Value.CanLockThisTick = false;
        }

        private static ChannelScore BestScore(CombatWorld w, CombatShip observer, CombatShip target, float now)
        {
            float dist = Vec3.Distance(observer.Pos, target.Pos);
            var p = observer.Stats.Detection;
            var occlusion = Occlusion(w, observer.Pos, target.Pos);

            // 护航舰暴露跟随本分队主舰：观察者的传感器 / 衰减距离不变，只换目标的暴露源。
            var exposureShip = FindExposureShip(w, target);
            var e = exposureShip.Stats.Detection;
            float follow = exposureShip == target ? 1f : BattleRules.EscortExposureFollowFactor;
            var optical = Score(p.OpticalSensor,
                OpticalExposure(w, exposureShip, e, now, observer.Pos - target.Pos) * follow, p.OpticalFalloffKm, dist) *
                occlusion.Optical;
            var thermal = Score(p.ThermalSensor,
                ThermalExposure(exposureShip, e, now) * follow, p.ThermalFalloffKm, dist) *
                occlusion.Thermal;
            // 主动探测提升观察者电磁传感器；同时也提升观察者自身作为目标时的电磁暴露。
            float observerEmSensor = p.ElectromagneticSensor *
                (observer.SensorMode == SensorMode.Active ? BattleRules.ActiveSensorGain : 1f);
            float targetEmExposure = e.ElectromagneticBaseExposure * follow *
                (exposureShip.SensorMode == SensorMode.Active ? BattleRules.ActiveSensorExposureGain : 1f) *
                CountermeasureSystem.ElectromagneticExposureMultiplier(exposureShip, now);
            var em = Score(observerEmSensor,
                targetEmExposure, p.ElectromagneticFalloffKm, dist) *
                occlusion.Electromagnetic;

            var best = optical;
            var channel = DetectionChannel.Optical;
            if (thermal > best) { best = thermal; channel = DetectionChannel.Thermal; }
            if (em > best) { best = em; channel = DetectionChannel.Electromagnetic; }
            return new ChannelScore { Score = best, Channel = channel };
        }

        /// <summary>
        /// 计算一条视线上的遮挡传输系数。第一版只处理存活陨石；不修改目标全局暴露，
        /// 所以某个观察者被挡住不会覆盖另一名友军的清晰接触。
        /// </summary>
        private static OcclusionFactors Occlusion(CombatWorld w, Vec3 observerPos, Vec3 targetPos)
        {
            var factors = OcclusionFactors.Clear;
            if (w == null || w.Rocks == null) return factors;

            Vec3 line = targetPos - observerPos;
            float lenSq = line.SqrLength;
            if (lenSq <= 1e-8f) return factors;

            for (int i = 0; i < w.Rocks.Count; i++)
            {
                var rock = w.Rocks[i];
                if (rock == null || !rock.IsAlive || rock.RadiusKm <= 0f) continue;

                float t = Clamp01(Vec3.Dot(rock.Pos - observerPos, line) / lenSq);
                Vec3 closest = observerPos + line * t;
                float miss = Vec3.Distance(rock.Pos, closest);

                float outer = rock.RadiusKm * BattleRules.OcclusionOuterRadiusFactor +
                    BattleRules.OcclusionMarginKm;
                if (miss >= outer) continue;

                float inner = Math.Max(1e-4f,
                    rock.RadiusKm * BattleRules.OcclusionInnerRadiusFactor);
                float raw = inner >= outer ? (miss < inner ? 1f : 0f)
                    : Clamp01((outer - miss) / (outer - inner));
                // smoothstep：贴边时连续过渡，避免陨石相对位置微变导致发现状态抖动。
                float penetration = raw * raw * (3f - 2f * raw);

                float optical = Clamp01(1f - BattleRules.OpticalBlockStrength * penetration);
                float thermal = Clamp01(1f - BattleRules.ThermalBlockStrength * penetration);
                float em = Clamp01(1f - BattleRules.ElectromagneticBlockStrength * penetration);

                factors.Optical = Clamp01(factors.Optical * optical);
                factors.Thermal = Clamp01(factors.Thermal * thermal);
                // 电磁允许部分绕射：多块岩石继续削弱，但不低于传输下限。
                factors.Electromagnetic = Math.Max(BattleRules.ElectromagneticTransmissionFloor,
                    Clamp01(factors.Electromagnetic * em));
            }
            return factors;
        }

        /// <summary>护航舰的暴露源取同分队存活主舰；找不到主舰时退回自身。</summary>
        private static CombatShip FindExposureShip(CombatWorld w, CombatShip target)
        {
            if (w == null || target == null || target.UnitKind != UnitKind.Escort) return target;
            for (int i = 0; i < w.Ships.Count; i++)
            {
                var s = w.Ships[i];
                if (!s.IsAlive || s.UnitKind != UnitKind.Core || s.Role != SquadRole.Flagship) continue;
                if (s.IsAlly == target.IsAlly && s.SquadIndex == target.SquadIndex) return s;
            }
            return target;
        }

        private static float Score(float sensor, float exposure, float falloffKm, float distanceKm)
        {
            if (sensor <= 0f || exposure <= 0f) return 0f;
            return sensor * Clamp01(exposure) * (float)Math.Exp(-distanceKm / falloffKm);
        }

        /// <summary>光暴露：恒星光照只作用于这一路；尾焰与开火也抬高它。</summary>
        public static float OpticalExposure(CombatWorld w, CombatShip target, DetectionProfile p, float now)
            => OpticalExposure(w, target, p, now, Vec3.Zero);

        public static float OpticalExposure(CombatWorld w, CombatShip target, DetectionProfile p, float now,
            Vec3 targetToObserver)
        {
            float starlight = w != null && w.Spec != null
                ? Clamp01(w.Spec.Starlight01)
                : BattleRules.DefaultStarlight01;
            // 方向向量按各近星的辐照度加权，方向相反的光源会互相补光。
            float phase = 1f;
            if (w?.Spec != null)
                phase += BattleRules.OpticalPhaseContrast * Vec3.Dot(targetToObserver.Normalized, w.Spec.WeightedLightDirection);
            float lit = p.OpticalBaseExposure *
                (BattleRules.OpticalExposureFloor + BattleRules.OpticalExposureStarlightGain * starlight * phase);
            return Clamp01(lit + DynamicExposure(target, now));
        }

        /// <summary>热暴露：推进尾焰、开火余热，以及热标记枪写入的临时标记。</summary>
        public static float ThermalExposure(CombatShip target, DetectionProfile p, float now)
        {
            float heatMark = target != null && now <= target.HeatMarkUntil ? target.HeatMarkStrength : 0f;
            return Clamp01(p.ThermalBaseExposure + DynamicExposure(target, now) + heatMark);
        }

        private static float DynamicExposure(CombatShip target, float now)
        {
            float thrust = Math.Min(1f, Math.Abs(target.ThrustSetpoint) / BattleRules.MaxThrust) * ThrustExposureBoost;
            float fire = 0f;
            if (target.LastFireTime > -900f)
            {
                float age = now - target.LastFireTime;
                if (age < 0f) age = 0f;
                fire = FireExposureBoost * (1f - Clamp01(age / FireExposureSeconds));
            }
            return thrust + fire;
        }

        private static void MarkDetected(
            System.Collections.Generic.Dictionary<EntityId, VisibilityRecord> records,
            CombatShip target, DetectionChannel channel, EntityId binder,
            float now, bool fireControl, CombatWorld w, bool silent = false)
        {
            VisibilityRecord record;
            if (!records.TryGetValue(target.Id, out record) || record == null)
            {
                record = new VisibilityRecord { State = VisibilityState.Unknown };
                records[target.Id] = record;
            }
            bool wasDetected = record.State == VisibilityState.Detected;
            record.State = VisibilityState.Detected;
            record.LastDetectedTime = now;
            record.LastLostTime = -999f;
            record.LastKnownPosition = target.Pos;
            record.DetectedBy = channel;
            record.BinderId = binder;
            if (fireControl) record.CanLockThisTick = true;
            if (!silent && !wasDetected)
                w.Emit("ContactDetected", target.Id, default(EntityId), "重新发现目标");
        }

        private static void Expire(
            System.Collections.Generic.Dictionary<EntityId, VisibilityRecord> records,
            float now, CombatWorld w)
        {
            var dead = new System.Collections.Generic.List<EntityId>();
            // 按 EntityId 字符串排序后遍历：同 tick 多目标失联的事件顺序稳定，
            // 不依赖 Dictionary 的桶/插入顺序。
            var ordered = new System.Collections.Generic.List<EntityId>(records.Keys);
            ordered.Sort((a, b) => string.CompareOrdinal(a.ToString(), b.ToString()));
            foreach (var id in ordered)
            {
                var record = records[id];
                if (record == null || record.State == VisibilityState.Unknown) continue;
                float elapsed = now - record.LastDetectedTime;
                if (record.State == VisibilityState.Detected && elapsed > 0f)
                {
                    record.State = VisibilityState.LastKnown;
                    record.LastLostTime = now;
                    record.CanLockThisTick = false;
                    w.Emit("ContactLost", id, default(EntityId), "目标失去接触");
                }
                if (record.State == VisibilityState.LastKnown && now - record.LastLostTime > LastKnownSeconds)
                {
                    record.State = VisibilityState.Unknown;
                    dead.Add(id);
                }
            }
            foreach (var id in dead) records.Remove(id);
        }

        private static float Clamp01(float v) => v < 0f ? 0f : (v > 1f ? 1f : v);
    }
}
