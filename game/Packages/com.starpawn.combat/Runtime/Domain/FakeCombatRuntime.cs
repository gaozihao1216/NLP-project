// 战斗假实现：给表现层、战略流程、集成联调用。
// 不依赖任何战略模块。真实战斗替换时保持 ICombatRuntime / IBattleSession 不变。

using System;
using System.Collections.Generic;
using StarPawn.Combat.Contracts;
using StarPawn.Foundation;

namespace StarPawn.Combat.Domain
{
    public sealed class FakeCombatRuntime : ICombatRuntime
    {
        private BattleStartSpec _spec;
        private BattleSnapshot _snapshot;
        private BattleResult _result;
        private bool _started;
        private DeterministicRandom _rng;
        private readonly List<BattleEvent> _events = new List<BattleEvent>();
        private PowerAllocation _power = PowerAllocation.Balanced;

        private sealed class PowerAllocation
        {
            public float Propulsion, Shield, Weapons;
            public PowerPreset Preset;
            public static PowerAllocation Balanced => new PowerAllocation
            { Propulsion = 0.34f, Shield = 0.33f, Weapons = 0.33f, Preset = PowerPreset.Balanced };
        }

        public BattleStartSpec Spec => _spec;

        public CommandResult CheckLock(EntityId shipId, EntityId targetId)
        {
            if (!_started) return CommandResult.Fail("NOT_INITIALIZED", "战斗未初始化");
            if (_result != null) return CommandResult.Fail("BATTLE_FINISHED", "战斗已结束");
            if (shipId.IsEmpty) return CommandResult.Fail("BAD_SHIP_ID", "缺少舰船 ID");
            var self = Find(_snapshot.Ships, shipId);
            if (self == null) return CommandResult.Fail("NO_SUCH_SHIP", "没有该舰: " + shipId);
            if (targetId.IsEmpty) return CommandResult.Ok();
            var target = Find(_snapshot.Ships, targetId);
            if (target == null) return CommandResult.Fail("NO_SUCH_TARGET", "没有该目标: " + targetId);
            if (target.IsAlly == self.IsAlly) return CommandResult.Fail("FRIENDLY_TARGET", "不能锁定己方舰船");
            return CommandResult.Ok();
        }

        private static ShipSnapshot Find(ShipSnapshot[] ships, EntityId id)
        {
            if (ships == null) return null;
            foreach (var s in ships) if (s != null && s.ShipId == id) return s;
            return null;
        }

        public void Initialize(BattleStartSpec spec)
        {
            if (spec == null) throw new ArgumentNullException(nameof(spec));
            var check = BattleRules.ValidateSpec(spec);
            if (!check.Success) throw new ArgumentException(check.Error.ToString(), nameof(spec));
            _spec = spec;
            _started = true;
            _result = null;
            _events.Clear();
            _rng = new DeterministicRandom(spec.RandomSeed);

            var ships = new List<ShipSnapshot>();
            foreach (var e in spec.Allies) if (e.IsLaunchable) ships.Add(Make(e, true));
            foreach (var e in spec.Enemies) if (e.IsLaunchable) ships.Add(Make(e, false));
            _snapshot = new BattleSnapshot
            {
                BattlefieldCenterKm = spec.BattlefieldCenterKm,
                BattlefieldRadiusKm = spec.BattlefieldRadiusKm,
                Clock = new SimClock(0, spec.FixedStep),
                Ships = ships.ToArray(),
                Projectiles = new ProjectileSnapshot[0],
                Obstacles = GenerateObstacles(spec),
                Phase = BattlePhase.Running
            };
        }

        private static ShipSnapshot Make(FleetEntry e, bool ally)
        {
            // 战损继承：上一场的完整度直接成为本场初始血量，不再无条件满血。
            return new ShipSnapshot
            {
                ShipId = e.ShipId, DefinitionId = e.DefinitionId, IsAlly = ally, Role = e.Role,
                SquadIndex = e.SquadIndex,
                X = e.Spawn.X, Y = e.Spawn.Y, Z = e.Spawn.Z,
                Yaw = e.Spawn.Yaw, Pitch = e.Spawn.Pitch, Roll = e.Spawn.Roll,
                Speed = 0f, Health01 = e.InheritedHull01, IsAlive = true, Reload01 = 1f,
                Hull = e.Stats.MaxHull * e.InheritedHull01, MaxHull = e.Stats.MaxHull,
                MaxSpeedKps = e.Stats.MaxSpeedKps,
                PowerShield = PowerAllocation.Balanced.Shield,
                PowerWeapons = PowerAllocation.Balanced.Weapons,
                PowerPropulsion = PowerAllocation.Balanced.Propulsion,
                HasShield = !ally || e.Role != SquadRole.Escort,
                Buffer01 = 1f, ShieldBroken = false,
                FaceDrFront = e.Stats.Shield.FrontDr,
                FaceDrSide = e.Stats.Shield.SideDr,
                FaceDrRear = e.Stats.Shield.RearDr,
                PowerMode = PowerPreset.Balanced, Energy01 = 1f,
                // 假实现不跑炮座规则，逐座明细给空数组而不是 null：
                // 表现层统一按「数组为空就退化成汇总口径」处理，不必到处判空。
                Turrets = new TurretSnapshot[0]
            };
        }

        /// <summary>陨石按 seed 生成，存档只存 seed。静止、有血量、可当掩体。</summary>
        private ObstacleSnapshot[] GenerateObstacles(BattleStartSpec spec)
        {
            bool hasBelt = spec.BattlefieldLayout != null && spec.BattlefieldLayout.IndexOf("asteroid", StringComparison.OrdinalIgnoreCase) >= 0;
            int count = hasBelt ? 12 : 0;
            var r = new ObstacleSnapshot[count];
            for (int i = 0; i < count; i++)
            {
                r[i] = new ObstacleSnapshot
                {
                    ObstacleId = new EntityId("obs." + spec.BattleId.ToString() + "." + i),
                    X = 120f + _rng.NextFloat() * 180f,
                    Y = -90f + _rng.NextFloat() * 180f,
                    Z = -90f + _rng.NextFloat() * 180f,
                    RadiusKm = 4f + _rng.NextFloat() * 8f,
                    Health01 = 1f,
                    IsAlive = true
                };
            }
            return r;
        }

        public CommandResult Submit(CombatCommand command)
        {
            if (!_started) return CommandResult.Fail("NOT_INITIALIZED", "战斗未初始化");
            if (command is HelmCommand helm)
            {
                var check = BattleRules.ValidateHelm(helm);
                if (!check.Success) return check;
                foreach (var s in _snapshot.Ships)
                    if (s.ShipId == command.ShipId)
                    {
                        // 与真实实现同口径：写推力档位（钳制），不写速度标量 Speed。
                        s.ThrustSetpoint = Math.Max(BattleRules.MinThrust, Math.Min(BattleRules.MaxThrust, helm.Thrust));
                        s.Yaw += helm.Yaw;
                    }
                return CommandResult.Ok();
            }
            if (command is PowerAllocationCommand power)
            {
                var check = BattleRules.ValidatePower(power);
                if (!check.Success) return check;
                _power = new PowerAllocation
                {
                    Propulsion = power.Propulsion,
                    Shield = power.Shield,
                    Weapons = power.Weapons,
                    Preset = power.Preset
                };
                foreach (var s in _snapshot.Ships)
                {
                    s.PowerMode = power.Preset;
                    s.PowerPropulsion = power.Propulsion;
                    s.PowerShield = power.Shield;
                    s.PowerWeapons = power.Weapons;
                }
                return CommandResult.Ok();
            }
            if (command is LockTargetCommand lockCmd)
            {
                // 假实现不解算提前量，只把锁定关系记下来，够 UI 流程跑通。
                foreach (var s in _snapshot.Ships)
                    if (s.ShipId == lockCmd.ShipId) s.LockedTargetId = lockCmd.TargetId;
                return CommandResult.Ok();
            }
            if (command is SquadNavigationCommand navCmd)
            {
                // 假实现不跑运动积分，只把主舰的导航状态记进快照，够 UI 流程跑通。
                var check = BattleRules.ValidateNavTarget(navCmd.TargetX, navCmd.TargetY, navCmd.TargetZ,
                    _snapshot.BattlefieldCenterKm, _snapshot.BattlefieldRadiusKm);
                if (!check.Success) return check;
                foreach (var s in _snapshot.Ships)
                {
                    if (s.IsAlly && s.SquadIndex == navCmd.SquadIndex && s.Role == SquadRole.Flagship)
                    {
                        s.HasNavTarget = true;
                        s.NavTargetX = navCmd.TargetX;
                        s.NavTargetY = navCmd.TargetY;
                        s.NavTargetZ = navCmd.TargetZ;
                        s.NavStage = NavStage.Cruising;
                    }
                }
                return CommandResult.Ok();
            }
            if (command is SquadCancelNavigationCommand cancelCmd)
            {
                foreach (var s in _snapshot.Ships)
                {
                    if (s.IsAlly && s.SquadIndex == cancelCmd.SquadIndex && s.Role == SquadRole.Flagship)
                    {
                        s.HasNavTarget = false;
                        s.NavStage = NavStage.None;
                        s.NavEndReason = cancelCmd.ManualOverride
                            ? NavEndReason.ManualOverride
                            : NavEndReason.Cancelled;
                    }
                }
                return CommandResult.Ok();
            }
            return CommandResult.Fail("UNSUPPORTED_COMMAND", "假实现不支持该命令: " + command.GetType().Name);
        }

        public void Step()
        {
            if (!_started || _result != null) return;
            _snapshot.Clock = _snapshot.Clock.Advance();

            // 假实现没有伤害结算，只让缓冲池跟着能量投入动一下，UI 流程能看出变化。
            float regen = _power.Shield * 4f;
            foreach (var s in _snapshot.Ships)
                if (s.IsAlive) s.Buffer01 = Math.Min(1f, s.Buffer01 + regen * _spec.FixedStep);

            if (_snapshot.Clock.Tick < 5) return;

            bool allyWin = CountAlive(true) >= CountAlive(false);
            _snapshot.Phase = allyWin ? BattlePhase.Victory : BattlePhase.Defeat;

            var outcomes = new List<ShipBattleOutcome>();
            var lostAllies = new List<EntityId>();
            var destroyedEnemies = new List<EntityId>();
            foreach (var s in _snapshot.Ships)
            {
                bool lost = s.IsAlly != allyWin;
                if (!s.IsAlly && allyWin) destroyedEnemies.Add(s.ShipId);
                if (s.IsAlly && !allyWin) lostAllies.Add(s.ShipId);
                if (lost) { s.IsAlive = false; s.Health01 = 0f; }
                outcomes.Add(new ShipBattleOutcome
                {
                    ShipId = s.ShipId, IsLost = lost,
                    HullAfter01 = s.Health01, AmmoRemaining = 0
                });
            }

            _result = new BattleResult
            {
                BattleId = _spec.BattleId,
                Victory = allyWin,
                DestroyedEnemyIds = destroyedEnemies.ToArray(),
                LostAllyIds = lostAllies.ToArray(),
                ShipOutcomes = outcomes.ToArray(),
                ElapsedSeconds = _snapshot.Clock.Seconds,
                ObjectivesComplete = allyWin
            };
            _events.Add(new BattleEvent
            {
                Kind = allyWin ? "Victory" : "Defeat",
                At = _snapshot.Clock, Detail = allyWin ? "敌方编队被击溃" : "我方编队损失"
            });
        }

        /// <summary>逐座重建炮座快照：外部改数组元素也不会影响内部状态。</summary>
        private static TurretSnapshot[] CloneTurrets(TurretSnapshot[] src)
        {
            if (src == null) return new TurretSnapshot[0];
            var arr = new TurretSnapshot[src.Length];
            for (int i = 0; i < src.Length; i++)
            {
                var t = src[i];
                if (t == null) continue;
                arr[i] = new TurretSnapshot
                {
                    TurretId = t.TurretId, Kind = t.Kind, Charge01 = t.Charge01,
                    RequiresLock = t.RequiresLock, Obstructed = t.Obstructed, HasShotEnergy = t.HasShotEnergy,
                    MountLocal = t.MountLocal, Reload01 = t.Reload01, Loaded = t.Loaded, HasAim = t.HasAim,
                    AimLocalDir = t.AimLocalDir, AimDistanceKm = t.AimDistanceKm, InArc = t.InArc, CanFire = t.CanFire
                };
            }
            return arr;
        }

        private int CountAlive(bool ally)
        {
            int n = 0;
            foreach (var s in _snapshot.Ships) if (s.IsAlly == ally && s.IsAlive) n++;
            return n;
        }

        /// <summary>深拷贝。外部拿到的快照改了也不影响仿真内部状态。</summary>
        public BattleSnapshot ReadSnapshot()
        {
            if (_snapshot == null) return null;
            var ships = new ShipSnapshot[_snapshot.Ships.Length];
            var contacts = new List<PlayerContactSnapshot>();
            for (int i = 0; i < ships.Length; i++)
            {
                var s = _snapshot.Ships[i];
                ships[i] = new ShipSnapshot
                {
                    ShipId = s.ShipId, DefinitionId = s.DefinitionId, IsAlly = s.IsAlly, Role = s.Role,
                    SquadIndex = s.SquadIndex,
                    X = s.X, Y = s.Y, Z = s.Z,
                    Yaw = s.Yaw, Pitch = s.Pitch, Roll = s.Roll,
                    Vx = s.Vx, Vy = s.Vy, Vz = s.Vz, Speed = s.Speed,
                    PitchRate = s.PitchRate, YawRate = s.YawRate, RollRate = s.RollRate,
                    Health01 = s.Health01, IsAlive = s.IsAlive, Reload01 = s.Reload01,
                    Hull = s.Hull, MaxHull = s.MaxHull, MaxSpeedKps = s.MaxSpeedKps,
                    PowerShield = s.PowerShield, PowerWeapons = s.PowerWeapons, PowerPropulsion = s.PowerPropulsion,
                    HasShield = s.HasShield, Buffer01 = s.Buffer01, ShieldBroken = s.ShieldBroken,
                    FaceDrFront = s.FaceDrFront, FaceDrSide = s.FaceDrSide, FaceDrRear = s.FaceDrRear,
                    PowerMode = s.PowerMode, Energy01 = s.Energy01,
                    PropulsionLocked = s.PropulsionLocked, ThrustSetpoint = s.ThrustSetpoint,
                    // 飞行辅助：假实现不跑辅助状态机，字段保持枚举零值（Off/未运行/无原因），
                    // 照样搬运一次，免得以后假实现补上辅助时这里被漏掉。
                    AssistMode = s.AssistMode,
                    AssistStage = s.AssistStage,
                    AssistResultVersion = s.AssistResultVersion,
                    AssistEndReason = s.AssistEndReason,
                    Turrets = CloneTurrets(s.Turrets)
                };
                if (!s.IsAlly && s.IsAlive)
                    contacts.Add(new PlayerContactSnapshot(s.ShipId, VisibilityState.Detected,
                        new Vec3(s.X, s.Y, s.Z), s.DefinitionId, DetectionChannel.None, true, true, s.Health01));
            }
            var proj = new ProjectileSnapshot[_snapshot.Projectiles.Length];
            for (int i = 0; i < proj.Length; i++)
                proj[i] = new ProjectileSnapshot
                { ProjectileId = _snapshot.Projectiles[i].ProjectileId,
                  X = _snapshot.Projectiles[i].X, Y = _snapshot.Projectiles[i].Y,
                  Z = _snapshot.Projectiles[i].Z };
            var obs = new ObstacleSnapshot[_snapshot.Obstacles.Length];
            for (int i = 0; i < obs.Length; i++)
            {
                var o = _snapshot.Obstacles[i];
                obs[i] = new ObstacleSnapshot
                { ObstacleId = o.ObstacleId, X = o.X, Y = o.Y, Z = o.Z, RadiusKm = o.RadiusKm,
                  Health01 = o.Health01, IsAlive = o.IsAlive };
            }
            return new BattleSnapshot
            { BattlefieldCenterKm = _snapshot.BattlefieldCenterKm, BattlefieldRadiusKm = _snapshot.BattlefieldRadiusKm,
                Clock = _snapshot.Clock, Ships = ships, PlayerContacts = contacts.ToArray(),
                Projectiles = proj, Obstacles = obs, Phase = _snapshot.Phase,
                // 假实现不跑技能/对抗/视野系统，填空数组（非 null）让表现层无需判空。
                ShipSkills = new ShipSkillSnapshot[0], SkillUnits = new SkillUnitSnapshot[0],
                Countermeasures = new CountermeasureSnapshot[0], HeatFlares = new HeatFlareSnapshot[0] };
        }

        public BattleEvent[] DrainEvents()
        {
            var r = _events.ToArray();
            _events.Clear();
            return r;
        }

        /// <summary>深拷贝。结果数组也是内部引用，不能让调用方改了再结算。</summary>
        public bool TryGetResult(out BattleResult result)
        {
            if (_result == null) { result = null; return false; }
            var outcomes = new ShipBattleOutcome[_result.ShipOutcomes.Length];
            for (int i = 0; i < outcomes.Length; i++)
                outcomes[i] = new ShipBattleOutcome
                {
                    ShipId = _result.ShipOutcomes[i].ShipId,
                    IsLost = _result.ShipOutcomes[i].IsLost,
                    HullAfter01 = _result.ShipOutcomes[i].HullAfter01,
                    AmmoRemaining = _result.ShipOutcomes[i].AmmoRemaining
                };
            result = new BattleResult
            {
                BattleId = _result.BattleId, Victory = _result.Victory,
                DestroyedEnemyIds = (EntityId[])_result.DestroyedEnemyIds.Clone(),
                LostAllyIds = (EntityId[])_result.LostAllyIds.Clone(),
                ShipOutcomes = outcomes,
                ElapsedSeconds = _result.ElapsedSeconds,
                ObjectivesComplete = _result.ObjectivesComplete
            };
            return true;
        }
    }
}
