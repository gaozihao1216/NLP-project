// 僚机自主交战：小队共享目标，领头机接战，成员共享开火意图；无目标时归队。
//
// 玩家不直接操控僚机。这里只写 AI 意图：导航目标、锁定目标、开火请求。
// 真正的装填 / 射界 / 能源仍由 WeaponSystem 判定，不能绕过。

using StarPawn.Combat.Contracts;
using StarPawn.Foundation;

namespace StarPawn.Combat.Domain.Systems
{
    public static class SkillUnitControlSystem
    {
        /// <summary>排在 SimpleEnemyController 之后、Assist / Navigation 之前，让意图进入同一条输入链。</summary>
        public static void Step(CombatWorld w)
        {
            if (w == null) return;
            for (int i = 0; i < w.SkillGroups.Count; i++)
            {
                var g = w.SkillGroups[i];
                if (!g.Active || g.Definition == null ||
                    g.Definition.Kind != UnitKind.Wingman ||
                    g.Definition.DeploymentMode != SkillUnitDeployment.Squad) continue;

                var leader = w.FindShip(g.LeaderId);
                var owner = w.FindShip(g.OwnerId);
                if (leader == null || !leader.IsAlive || owner == null || !owner.IsAlive) continue;

                // 玩家接管时不写领头机的导航 / 锁定 / 开火意图，只让成员跟随并共享领头机目标。
                if (leader.PlayerControlled)
                {
                    FollowPlayerControlledLeader(w, g, leader);
                    continue;
                }

                var target = SelectTarget(w, g, owner, leader);
                g.TargetId = target != null ? target.Id : default(EntityId);
                if (target == null)
                {
                    Reforming(w, g, owner, leader);
                    continue;
                }

                g.Phase = SkillUnitPhase.Engaging;
                Engage(w, g, leader, target);
            }
        }

        /// <summary>
        /// 玩家接管领头机时，AI 只同步队内火力：成员共享领头机当前锁定目标并运动学跟随。
        /// 领头机的操舵 / 瞄准 / 开火完全来自玩家输入。
        /// </summary>
        private static void FollowPlayerControlledLeader(CombatWorld w, SkillUnitGroup g, CombatShip leader)
        {
            CombatShip target = leader.HasLock ? w.FindShip(leader.LockedTargetId) : null;
            if (target != null && (!target.IsAlive || target.IsAlly == leader.IsAlly))
                target = null;

            g.TargetId = target != null ? target.Id : default(EntityId);
            g.Phase = target != null ? SkillUnitPhase.Engaging : SkillUnitPhase.Reforming;

            for (int i = 0; i < g.Members.Count; i++)
            {
                var member = g.Members[i];
                if (!member.IsAlive || member == leader) continue;
                if (target == null || member.Stats == null || member.Stats.Turrets.Length == 0)
                {
                    member.LockedTargetId = default(EntityId);
                    member.FireRequested = false;
                    continue;
                }
                member.LockedTargetId = target.Id;
                float dist = Vec3.Distance(member.Pos, target.Pos);
                member.FireRequested = dist <= member.Stats.GunRangeKm;
            }
        }

        /// <summary>
        /// 目标优先级：释放舰当前锁定目标 → 最近的已发现且可火控目标。
        /// 只打主舰（Core）和护航舰（WingmanLockableOnly），不打巡逻舰 / 僚机。
        /// </summary>
        private static CombatShip SelectTarget(CombatWorld w, SkillUnitGroup g,
            CombatShip owner, CombatShip leader)
        {
            if (owner.HasLock)
            {
                var locked = w.FindShip(owner.LockedTargetId);
                if (CanWingmanTarget(w, locked)) return locked;
            }

            CombatShip best = null;
            float bestSqr = float.MaxValue;
            for (int i = 0; i < w.Ships.Count; i++)
            {
                var candidate = w.Ships[i];
                if (!CanWingmanTarget(w, candidate)) continue;
                float sqr = (candidate.Pos - leader.Pos).SqrLength;
                if (sqr < bestSqr)
                {
                    bestSqr = sqr;
                    best = candidate;
                }
            }
            return best;
        }

        private static bool CanWingmanTarget(CombatWorld w, CombatShip target)
        {
            if (target == null || !target.IsAlive || target.IsAlly) return false;
            if (target.UnitKind != UnitKind.Core && target.UnitKind != UnitKind.Escort) return false;
            if (target.LockPermission != LockPermission.RegularLockable &&
                target.LockPermission != LockPermission.WingmanLockableOnly) return false;

            // 不能打 Unknown / LastKnown；僚机吃阵营共享视野。
            var record = DetectionSystem.TryGetRecord(w, target.Id, true);
            return record != null &&
                record.State == VisibilityState.Detected &&
                record.CanLockThisTick;
        }

        private static void Engage(CombatWorld w, SkillUnitGroup g, CombatShip leader, CombatShip target)
        {
            if (g.HasWaypoint && !g.WaypointReached)
            {
                // 刚部署：先飞向玩家在战术地图选择的部署航点，途中仍可锁定/开火。
                // 若直接按接战距离处理，已发现目标往往一出生就在“有效射程”内，会立刻 EndNav 原地不动。
                NavigateToHold(g, leader, g.TargetKm);
            }
            else
            {
                float dist = Vec3.Distance(leader.Pos, target.Pos);
                float preferred = PreferredEngageRange(g.Definition.Role, leader.Stats.GunRangeKm);

                // 远了追，进到有效射程就停船瞄准；目标跑了下一 tick 会再追。
                if (dist > preferred)
                {
                    StartNav(leader, target.Pos);
                }
                else if (leader.NavActive)
                {
                    leader.EndNav(NavEndReason.Arrived);
                }
            }

            for (int i = 0; i < g.Members.Count; i++)
            {
                var member = g.Members[i];
                if (!member.IsAlive || member.Stats == null || member.Stats.Turrets.Length == 0) continue;
                member.LockedTargetId = target.Id;
                float memberDist = Vec3.Distance(member.Pos, target.Pos);
                member.FireRequested = memberDist <= PreferredEngageRange(g.Definition.Role, member.Stats.GunRangeKm);
            }
        }

        /// <summary>
        /// 职能决定交战距离：制导型用制导弹射程、标记型用热标记射程、其余用舰体炮射程。
        /// 只影响 AI 意图，不改舰体数值——真正的装填/射界仍由 WeaponSystem 判。
        /// </summary>
        private static float PreferredEngageRange(SkillUnitRole role, float gunRangeKm)
        {
            switch (role)
            {
                case SkillUnitRole.Guidance: return gunRangeKm * SkillUnitRules.WingmanEngageRangeFactor;
                case SkillUnitRole.Marker: return BattleRules.HeatMarkRangeKm;
                default: return gunRangeKm * SkillUnitRules.WingmanEngageRangeFactor;
            }
        }

        /// <summary>僚机启动导航：与主舰路径同口径，清旧结束原因并递增版本，UI 才不会漏提示。</summary>
        private static void StartNav(CombatShip leader, Vec3 target)
        {
            leader.NavActive = true;
            leader.NavTargetKm = target;
            leader.NavStage = NavStage.Turning;
            leader.NavEndReason = NavEndReason.None;
            leader.NavResultVersion++;
        }

        private static void Reforming(CombatWorld w, SkillUnitGroup g, CombatShip owner, CombatShip leader)
        {
            g.Phase = SkillUnitPhase.Reforming;
            leader.LockedTargetId = default(EntityId);
            leader.HasAim = false;
            leader.AimUsesLead = false;
            leader.FireRequested = false;

            // 玩家在地图上选的航点就是僚机无目标时的自主巡航点；没有航点时才退回释放舰周围。
            Vec3 hold = HoldPoint(g, owner);
            NavigateToHold(g, leader, hold);

            for (int i = 0; i < g.Members.Count; i++)
            {
                var member = g.Members[i];
                if (!member.IsAlive) continue;
                member.LockedTargetId = default(EntityId);
                member.FireRequested = false;
            }
        }

        private static Vec3 HoldPoint(SkillUnitGroup g, CombatShip owner)
            => g.HasWaypoint
                ? g.TargetKm
                : owner.Pos + owner.Attitude.Rotate(new Vec3(
                    SkillUnitRules.WingmanHoldOffsetRightKm,
                    0f,
                    SkillUnitRules.WingmanHoldOffsetForwardKm));

        /// <summary>
        /// 飞向地图航点 / 归队点：已在朝该点导航时不要每 tick 重发 StartNav（会不断重置阶段与结果版本）；
        /// 抵达保持容差且足够慢后结束导航并标记首次部署航点已完成。
        /// </summary>
        private static void NavigateToHold(SkillUnitGroup g, CombatShip leader, Vec3 hold)
        {
            float dist = Vec3.Distance(leader.Pos, hold);
            // 进入保持容差即视为完成首次部署（即使速度还高）；随后由正常接战逻辑决定停船/追击。
            if (g.HasWaypoint && dist <= SkillUnitRules.WingmanHoldTolKm) g.WaypointReached = true;
            bool headingToHold = leader.NavActive &&
                Vec3.Distance(leader.NavTargetKm, hold) <= 1e-3f;
            bool outsideHold = dist > SkillUnitRules.WingmanHoldTolKm ||
                leader.Velocity.Length > SkillUnitRules.WingmanHoldSpeedKps;
            if (outsideHold)
            {
                if (!headingToHold) StartNav(leader, hold);
            }
            else if (leader.NavActive)
            {
                leader.EndNav(NavEndReason.Arrived);
            }
        }
    }
}
