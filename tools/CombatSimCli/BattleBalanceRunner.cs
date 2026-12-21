// 可重复的对照策略。hold 保持出生部署；flank 在同一时刻给第二分队下侧翼航点，
// 导航期间让出该分队主舰的操舵权。两条策略只从玩家可见接触取目标位置，
// 失联时最多用残影坐标，绝不读未知敌舰的真实位置。

using System;
using System.Collections.Generic;
using StarPawn.Combat.Contracts;
using StarPawn.Combat.Content;
using StarPawn.Combat.Domain;
using StarPawn.Foundation;

namespace StarPawn.CombatBalance
{
    public sealed class BattleBalanceRunner
    {
        public const string Hold = "hold";
        public const string Flank = "flank";

        // 侧翼命令的发起时刻与航点 ID，与 content/battlefields/border-recon.json 对齐。
        public const float FlankAtSeconds = 5f;
        public const string FlankWaypointId = "flank";

        private readonly string _strategy;
        private readonly ShipCatalog _catalog;
        private readonly int _navSquad;
        private readonly Vec3 _navTarget;
        private readonly string _navShipId;
        private bool _navSubmitted;

        public BattleMetrics Metrics { get; }
        public bool NavSubmitted => _navSubmitted;
        public int NavSquad => _navSquad;

        public BattleBalanceRunner(string strategy, ShipCatalog catalog, BattleStartSpec spec)
        {
            if (strategy != Hold && strategy != Flank)
                throw new ArgumentException("未知策略 " + strategy + "，可用 hold|flank", nameof(strategy));
            _strategy = strategy;
            _catalog = catalog;
            Metrics = new BattleMetrics(strategy, spec);

            // 侧翼支路：第二分队（SquadIndex==1）的主舰 + 布局里的命名航点。
            // 没有第二分队或没有该航点时，flank 退化为 hold（仍记录，不改变规则）。
            if (strategy == Flank)
            {
                foreach (var e in spec.Allies)
                    if (e.SquadIndex == 1 && e.Role == SquadRole.Flagship)
                    {
                        _navShipId = e.ShipId.ToString();
                        _navSquad = 1;
                        break;
                    }
                foreach (var w in spec.Waypoints)
                    if (w.Id == FlankWaypointId) { _navTarget = w.PositionKm; break; }
            }
        }

        /// <summary>每 tick 调一次：先驱动策略，再交给调用方 Step。</summary>
        public void Drive(CombatRuntime runtime)
        {
            var snap = runtime.ReadSnapshot();
            if (snap == null) return;
            Metrics.OnTick(snap, _navSquad);

            float now = snap.Clock.Seconds;
            if (_strategy == Flank && !_navSubmitted && _navSquad >= 0 && now >= FlankAtSeconds)
            {
                var cmd = new SquadNavigationCommand
                {
                    SquadIndex = _navSquad,
                    TargetX = _navTarget.X, TargetY = _navTarget.Y, TargetZ = _navTarget.Z
                };
                var result = runtime.Submit(cmd);
                _navSubmitted = true;
                Metrics.OnNavSubmitted(result, now, FlankWaypointId);
            }

            foreach (var s in snap.Ships)
            {
                if (!s.IsAlly || !s.IsAlive) continue;
                // 导航中的主舰操舵权归导航系统，脚本玩家不抢——与任务书约定一致。
                if (_navSubmitted && s.ShipId.ToString() == _navShipId) continue;

                var stats = _catalog.Get(s.DefinitionId.ToString());
                if (!TryNearestContact(snap, s, out var target)) continue;

                Vec3 pos = new Vec3(s.X, s.Y, s.Z);
                Vec3 vel = new Vec3(s.Vx, s.Vy, s.Vz);
                Vec3 targetPos = target.PositionKm;

                // 锁定后提前量由仿真每 tick 解算（和 HUD 准星同源）；锁定只发给可见可火控的接触。
                Vec3 aim = targetPos;
                if (target.FireControlAvailable)
                    aim = LeadPoint(pos, vel, targetPos, stats.ShellVelocityKps);

                Quat attitude = Quat.FromEulerDeg(s.Yaw, s.Pitch, s.Roll);
                Vec3 local = attitude.Conjugate.Rotate((aim - pos).Normalized);
                float yawErr = (float)Math.Atan2(local.X, local.Z) * 57.29578f;
                float pitchErr = -(float)Math.Asin(Math.Clamp(local.Y, -1f, 1f)) * 57.29578f;

                var m = stats.Maneuver;
                float dt = runtime.Spec.FixedStep;
                float desiredYaw = Math.Clamp(yawErr * 2f, -m.YawRateDps, m.YawRateDps);
                float desiredPitch = Math.Clamp(pitchErr * 2f, -m.PitchRateDps, m.PitchRateDps);

                runtime.Submit(new HelmCommand
                {
                    ShipId = s.ShipId,
                    Thrust = ThrustForDistance((aim - pos).Length, stats.GunRangeKm),
                    Yaw = InputForTarget(s.YawRate, desiredYaw, m.YawAccelDps2, dt),
                    Pitch = InputForTarget(s.PitchRate, desiredPitch, m.PitchAccelDps2, dt),
                    Roll = 0f,
                    FlightAssist = true
                });

                if (target.FireControlAvailable)
                    runtime.Submit(new LockTargetCommand { ShipId = s.ShipId, TargetId = target.ShipId });

                // 开火只判距离与可见性；射界由炮座判，失联目标不发火。
                if ((aim - pos).Length <= stats.GunRangeKm * 0.95f)
                    runtime.Submit(new FireCommand { ShipId = s.ShipId });
            }
        }

        /// <summary>只从 PlayerContacts 取敌舰位置；残影可用作导航，但不可锁定/开火。</summary>
        private static bool TryNearestContact(BattleSnapshot snap, ShipSnapshot self,
            out PlayerContactSnapshot best)
        {
            best = default;
            float bestSqr = float.MaxValue;
            bool found = false;
            if (snap.PlayerContacts == null) return false;
            foreach (var c in snap.PlayerContacts)
            {
                if (c.Visibility != VisibilityState.Detected && c.Visibility != VisibilityState.LastKnown) continue;
                float dx = c.PositionKm.X - self.X, dy = c.PositionKm.Y - self.Y, dz = c.PositionKm.Z - self.Z;
                float sqr = dx * dx + dy * dy + dz * dz;
                if (sqr < bestSqr) { bestSqr = sqr; best = c; found = true; }
            }
            return found;
        }

        private static Vec3 LeadPoint(Vec3 pos, Vec3 vel, Vec3 targetPos, float shellSpeed)
        {
            if (shellSpeed <= 0f) return targetPos;
            if (CombatMath.TryLeadPoint(pos, vel, targetPos, Vec3.Zero, shellSpeed, out var aim)) return aim;
            return targetPos;
        }

        private static float ThrustForDistance(float dist, float gunRange)
            => dist > gunRange * 0.9f
                ? 1f
                : Math.Clamp((dist - gunRange * 0.7f) / 40f, BattleRules.MinThrust, BattleRules.MaxThrust);

        private static float InputForTarget(float current, float target, float accel, float dt)
        {
            float maxDelta = accel * dt;
            if (maxDelta <= 1e-9f) return 0f;
            return Math.Clamp((target - current) / maxDelta, -1f, 1f);
        }
    }
}
