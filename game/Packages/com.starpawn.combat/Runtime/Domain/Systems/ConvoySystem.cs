// 护航运输舰的固定航线推进。
//
// 运输舰不是玩家可操控舰：它由本系统按航线航点匀速推进，同时写入速度与姿态，
// 让敌方提前量解算、探测与命中判定都把它当成真实运动目标。位置在 MovementSystem
// 之后写入（跳过常规推进积分），保留 PrevPos→Pos 扫掠段，撞石与中弹判定不会漏帧。

using System;
using StarPawn.Combat.Contracts;
using StarPawn.Foundation;

namespace StarPawn.Combat.Domain.Systems
{
    public static class ConvoySystem
    {
        /// <summary>运输舰沿固定航线的巡航速度（km/s）：原 5.5 km/s 的 1/4。</summary>
        public const float CruiseSpeedKps = 5.5f / 4f;
        /// <summary>运输舰推进尾焰显示档位；FreeMovementCost 让该档不扣电。</summary>
        public const float VisualThrust = 0.35f;
        private const float Rad2Deg = 57.29578f;

        /// <summary>
        /// 战斗初始化时建立航线状态。运输舰会被对齐到航线起点并朝向下一航点，
        /// 保证地图起点、航线虚线与运输舰实际出生位置完全一致。
        /// </summary>
        public static void Initialize(CombatWorld w)
        {
            if (w == null || w.Spec == null || w.Spec.Objective == null) return;
            var mode = BattleContractRules.ResolveMode(w.Spec);
            if (mode != BattleMode.Escort && mode != BattleMode.Breakthrough) return;

            var route = w.Spec.Objective.Route;
            if (route == null || route.Waypoints == null || route.Waypoints.Length < 2) return;

            var state = new ConvoyState
            {
                TargetId = w.Spec.Objective.TargetId,
                Route = CloneRoute(route),
                StartKm = route.Waypoints[0],
                DestinationKm = route.Waypoints[route.Waypoints.Length - 1],
                NextWaypointIndex = 1
            };
            state.TotalDistanceKm = RouteLength(route.Waypoints);
            state.DistanceToDestinationKm = state.TotalDistanceKm;

            var target = w.FindShip(state.TargetId);
            if (target != null)
            {
                if (target.RouteFollower)
                {
                    target.Pos = state.StartKm;
                    target.PrevPos = target.Pos;
                    target.Velocity = Vec3.Zero;
                    target.Attitude = FaceDirection(route.Waypoints[1] - route.Waypoints[0]);
                    ClearControl(target);
                }
                else
                {
                    UpdateProgress(state, target.Pos);
                }
            }
            w.Convoy = state;
        }

        /// <summary>在 MovementSystem 之后、AsteroidCollisionSystem 之前推进运输舰。</summary>
        public static void Step(CombatWorld w, float dt)
        {
            var c = w != null ? w.Convoy : null;
            if (c == null || c.Route == null || c.Route.Waypoints == null || c.Route.Waypoints.Length < 2) return;

            var target = w.FindShip(c.TargetId);
            if (target == null || !target.IsAlive)
            {
                if (!c.EmittedLoss)
                {
                    c.EmittedLoss = true;
                    w.Emit("ConvoyLost", default(EntityId), c.TargetId, "运输舰被击沉");
                }
                return;
            }

            if (!target.RouteFollower)
            {
                float followerArrivalRadius = c.Route.ArrivalRadiusKm > 0f ? c.Route.ArrivalRadiusKm : 0f;
                if (Vec3.Distance(target.Pos, c.DestinationKm) <= followerArrivalRadius + 1e-3f)
                {
                    c.Arrived = true;
                    c.Progress01 = 1f;
                    c.DistanceToDestinationKm = 0f;
                    if (!c.EmittedArrival)
                    {
                        c.EmittedArrival = true;
                        w.Emit("ConvoyArrived", target.Id, default(EntityId), "目标舰抵达终点");
                    }
                }
                else UpdateProgress(c, target.Pos);
                return;
            }

            if (c.Arrived)
            {
                target.PrevPos = target.Pos;
                target.Velocity = Vec3.Zero;
                ClearControl(target);
                return;
            }

            Vec3 oldPos = target.Pos;
            Vec3 pos = oldPos;
            float step = CruiseSpeedKps * dt;
            int next = c.NextWaypointIndex;
            while (step > 1e-6f && next < c.Route.Waypoints.Length)
            {
                Vec3 goal = c.Route.Waypoints[next];
                Vec3 delta = goal - pos;
                float dist = delta.Length;
                if (dist <= step + 1e-5f)
                {
                    pos = goal;
                    step -= dist;
                    next++;
                }
                else
                {
                    pos = pos + delta / dist * step;
                    step = 0f;
                }
            }

            target.PrevPos = oldPos;
            // 到达判定与 ObjectiveSystem 使用同一个航线到达半径：进入终点球即视为抵达，
            // 不再要求运输舰精确压到最后一个航点坐标上。
            int lastIndex = c.Route.Waypoints.Length - 1;
            float arrivalRadius = c.Route.ArrivalRadiusKm > 0f ? c.Route.ArrivalRadiusKm : 0f;
            if (next >= lastIndex && Vec3.Distance(pos, c.DestinationKm) <= arrivalRadius + 1e-3f)
                next = c.Route.Waypoints.Length;
            target.Pos = pos;
            target.ThrustSetpoint = VisualThrust;
            target.AngularVelocity = Vec3.Zero;
            target.AngularInput = Vec3.Zero;
            target.AppliedAngularInput = Vec3.Zero;
            target.FlightAssist = true;
            target.AssistHeadingActive = false;
            target.AssistTargetRate = Vec3.Zero;
            target.NavActive = false;
            target.NavStage = NavStage.None;

            if (next >= c.Route.Waypoints.Length)
            {
                c.NextWaypointIndex = c.Route.Waypoints.Length;
                c.Arrived = true;
                c.Progress01 = 1f;
                c.DistanceToDestinationKm = 0f;
                target.Velocity = Vec3.Zero;
                target.ThrustSetpoint = 0f;
                if (!c.EmittedArrival)
                {
                    c.EmittedArrival = true;
                    w.Emit("ConvoyArrived", c.TargetId, default(EntityId), "运输舰抵达终点");
                }
                return;
            }

            Vec3 dir = c.Route.Waypoints[next] - pos;
            if (dir.SqrLength < 1e-8f)
                dir = c.Route.Waypoints[next] - oldPos;
            dir = dir.SqrLength > 1e-8f ? dir.Normalized : target.Attitude.Forward;
            target.Velocity = dir * CruiseSpeedKps;
            target.Attitude = FaceDirection(dir);
            c.NextWaypointIndex = next;
            UpdateProgress(c, pos);
        }

        public static ConvoySnapshot BuildSnapshot(CombatWorld w)
        {
            var c = w != null ? w.Convoy : null;
            if (c == null) return null;
            var target = w.FindShip(c.TargetId);
            return new ConvoySnapshot
            {
                TargetId = c.TargetId,
                Route = CloneRoute(c.Route),
                StartKm = c.StartKm,
                DestinationKm = c.DestinationKm,
                Progress01 = Math.Max(0f, Math.Min(1f, c.Progress01)),
                NextWaypointIndex = c.NextWaypointIndex,
                DistanceToDestinationKm = c.DistanceToDestinationKm,
                Arrived = c.Arrived,
                TargetAlive = target != null && target.IsAlive
            };
        }

        private static void UpdateProgress(ConvoyState c, Vec3 pos)
        {
            if (c.Route == null || c.Route.Waypoints == null || c.Route.Waypoints.Length < 2) return;
            if (c.Arrived)
            {
                c.Progress01 = 1f;
                c.DistanceToDestinationKm = 0f;
                return;
            }

            int next = Math.Max(1, Math.Min(c.NextWaypointIndex, c.Route.Waypoints.Length - 1));
            float remaining = Vec3.Distance(pos, c.Route.Waypoints[next]);
            for (int i = next; i < c.Route.Waypoints.Length - 1; i++)
                remaining += Vec3.Distance(c.Route.Waypoints[i], c.Route.Waypoints[i + 1]);
            c.DistanceToDestinationKm = remaining;
            c.Progress01 = c.TotalDistanceKm > 1e-4f
                ? Math.Max(0f, Math.Min(1f, 1f - remaining / c.TotalDistanceKm))
                : 0f;
        }

        private static void ClearControl(CombatShip s)
        {
            if (s == null) return;
            s.ThrustSetpoint = 0f;
            s.AngularVelocity = Vec3.Zero;
            s.AngularInput = Vec3.Zero;
            s.AppliedAngularInput = Vec3.Zero;
            s.FlightAssist = true;
            s.AssistHeadingActive = false;
            s.AssistTargetRate = Vec3.Zero;
            s.NavActive = false;
            s.NavStage = NavStage.None;
            s.NavBlocked = false;
        }

        private static Quat FaceDirection(Vec3 dir)
        {
            if (dir.SqrLength < 1e-8f) return Quat.Identity;
            dir = dir.Normalized;
            float yaw = (float)Math.Atan2(dir.X, dir.Z) * Rad2Deg;
            float pitch = -(float)Math.Asin(Math.Max(-1f, Math.Min(1f, dir.Y))) * Rad2Deg;
            return Quat.FromEulerDeg(yaw, pitch, 0f);
        }

        public static float RouteLength(Vec3[] points)
        {
            if (points == null || points.Length < 2) return 0f;
            float total = 0f;
            for (int i = 0; i < points.Length - 1; i++)
                total += Vec3.Distance(points[i], points[i + 1]);
            return total;
        }

        public static BattleRoute CloneRoute(BattleRoute route)
        {
            if (route == null) return null;
            return new BattleRoute
            {
                RouteId = route.RouteId,
                Waypoints = route.Waypoints == null ? new Vec3[0] : (Vec3[])route.Waypoints.Clone(),
                ArrivalRadiusKm = route.ArrivalRadiusKm
            };
        }
    }
}
