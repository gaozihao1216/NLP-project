// 技能单位小队生命周期：部署、CD、寿命、回收。
//
// 关键口径：释放的是"一队"，不是单舰。领头舰执行导航 / 攻击意图，其他成员
// FormationKinematic 跟随领头舰。技能单位不进 Fleet、不写回长期战损、不参与胜负判定。

using System;
using System.Collections.Generic;
using StarPawn.Combat.Contracts;
using StarPawn.Foundation;

namespace StarPawn.Combat.Domain.Systems
{
    public static class SkillUnitSystem
    {
        /// <summary>面积散布用的黄金角：确定性、无随机源，且比等角圆环分布更均匀。</summary>
        private const float GoldenAngleRad = 2.39996323f;

        /// <summary>常规舰队成员才参与胜负与长期战损；技能单位只是一时战场道具。</summary>
        public static bool IsFleetShip(CombatShip s)
            => s != null && (s.UnitKind == UnitKind.Core || s.UnitKind == UnitKind.Escort);

        public static bool IsSkillUnit(CombatShip s)
            => s != null && (s.UnitKind == UnitKind.PatrolCraft || s.UnitKind == UnitKind.Wingman);

        /// <summary>部署前的全部校验。Submit 与 ApplyPendingCommands 都走它，避免入队到落地之间状态变化。</summary>
        public static CommandResult ValidateDeploy(CombatWorld w, EntityId ownerId,
            string definitionId, float x, float y, float z)
        {
            if (w == null || w.Spec == null) return CommandResult.Fail("NOT_INITIALIZED", "战斗未初始化");
            var owner = w.FindShip(ownerId);
            if (owner == null || !owner.IsAlive)
                return CommandResult.Fail("NO_SUCH_SHIP", "技能释放舰不存在或已沉没: " + ownerId);
            if (IsSkillUnit(owner))
                return CommandResult.Fail("SKILL_UNIT_NO_COMMAND", "技能单位不能释放技能: " + ownerId);
            var def = FindDefinition(w, definitionId);
            if (def == null)
                return CommandResult.Fail("NO_SUCH_SKILL_UNIT", "没有该技能单位配置: " + definitionId);
            if (!IsOwnerAllowed(owner, def))
                return CommandResult.Fail("SKILL_OWNER_MISMATCH",
                    "该技能绑定舰体 " + def.OwnerShipDefinitionId + "，当前舰 " + owner.DefinitionId + " 不可释放");

            var targetCheck = BattleRules.ValidateNavTarget(x, y, z,
                w.Spec.BattlefieldCenterKm, w.Spec.BattlefieldRadiusKm);
            if (!targetCheck.Success) return targetCheck;

            var availability = DeploymentAvailability(w, owner, def);
            switch (availability.DisabledReason)
            {
                case "SKILL_UNIT_LIMIT": return CommandResult.Fail(availability.DisabledReason, "该技能单位小队已达同时在场上限");
                case "SKILL_UNIT_COOLDOWN": return CommandResult.Fail(availability.DisabledReason,
                    "技能冷却中，剩余 " + availability.CooldownRemainingSeconds.ToString("0.0") + " s");
                default: return CommandResult.Ok();
            }
        }

        private static ShipSkillSnapshot DeploymentAvailability(CombatWorld w, CombatShip owner, SkillUnitDefinition def)
        {
            float now = w.Clock.Seconds;
            int active = 0;
            float cooldown = 0f, lifetime = 0f;
            foreach (var group in w.SkillGroups)
            {
                if (group.Definition == null || group.Definition.Kind != def.Kind || group.OwnerId != owner.Id) continue;
                cooldown = Math.Max(cooldown, group.ReadyAt - now);
                if (!group.Active) continue;
                active++;
                lifetime = Math.Max(lifetime, group.ExpiresAt - now);
            }
            string reason = IsSkillUnit(owner) ? "SKILL_UNIT_NO_COMMAND" :
                active >= def.MaxActiveGroups ? "SKILL_UNIT_LIMIT" :
                cooldown > 0f ? "SKILL_UNIT_COOLDOWN" : null;
            float cooldownSeconds = CooldownFor(owner, def);
            return new ShipSkillSnapshot(owner.Id, def.Id, reason, cooldownSeconds, cooldown, lifetime,
                isWingmanSkill: def.Kind == UnitKind.Wingman);
        }

        /// <summary>释放舰的控制系统升级按倍率缩短技能冷却（未升级时倍率为 1）。</summary>
        private static float CooldownFor(CombatShip owner, SkillUnitDefinition def)
        {
            float mult = owner != null && owner.SkillCooldownMultiplier > 0f
                ? owner.SkillCooldownMultiplier : 1f;
            return Math.Max(0f, def.CooldownSeconds * mult);
        }

        public static void AddSkillAvailability(CombatWorld w, CombatShip owner, List<ShipSkillSnapshot> skills)
        {
            if (w.Spec.SkillUnits == null) return;
            foreach (var def in w.Spec.SkillUnits)
                if (IsOwnerAllowed(owner, def)) skills.Add(DeploymentAvailability(w, owner, def));
        }

        /// <summary>
        /// 舰体绑定判断：技能未写 ownerShipDefinitionId 时任意舰可放（兼容旧配置）；
        /// 写了则只匹配该舰体定义 ID。
        /// </summary>
        private static bool IsOwnerAllowed(CombatShip owner, SkillUnitDefinition def)
        {
            if (def == null || owner == null) return false;
            return string.IsNullOrEmpty(def.OwnerShipDefinitionId) ||
                   owner.DefinitionId.ToString() == def.OwnerShipDefinitionId;
        }

        public static EntityId AvailableWingmanLeader(CombatWorld w)
        {
            foreach (var group in w.SkillGroups)
            {
                if (!group.IsActive(UnitKind.Wingman)) continue;
                var lead = w.FindShip(group.LeaderId);
                if (lead != null && lead.IsAlly && lead.IsAlive) return lead.Id;
            }
            return default;
        }

        /// <summary>真正创建小队。调用前必须已通过 ValidateDeploy。</summary>
        public static SkillUnitGroup Deploy(CombatWorld w, EntityId ownerId,
            string definitionId, float x, float y, float z)
        {
            var def = FindDefinition(w, definitionId);
            var owner = w.FindShip(ownerId);
            if (def == null || owner == null) return null;

            float now = w.Clock.Seconds;
            float cooldownSeconds = CooldownFor(owner, def);
            var group = new SkillUnitGroup
            {
                GroupId = new EntityId(w.NextSkillGroupId()),
                OwnerId = ownerId,
                Definition = def,
                TargetKm = new Vec3(x, y, z),
                HasWaypoint = true,
                DeployedAt = now,
                ExpiresAt = now + def.LifetimeSeconds,
                ReadyAt = now + cooldownSeconds,
                CooldownSeconds = cooldownSeconds,
                Phase = SkillUnitPhase.Launching
            };

            bool areaSpread = def.DeploymentMode == SkillUnitDeployment.AreaSpread;
            Vec3 baseOffset = owner.Attitude.Rotate(def.SpawnOffsetLocalKm);
            CombatShip leader = null;
            for (int i = 0; i < def.MembersPerGroup; i++)
            {
                if (areaSpread)
                {
                    // 每艘巡逻舰都是独立单位：从主舰附近发射，各自飞向区域内一个均匀巡逻点。
                    float side = (i - (def.MembersPerGroup - 1) * 0.5f) * def.FormationSpacingKm;
                    float back = i == 0 ? 0f : -Math.Abs(side) * 0.35f;
                    float angle = i * GoldenAngleRad;
                    float radius = def.PatrolRadiusKm *
                        (float)Math.Sqrt((i + 0.5f) / def.MembersPerGroup);
                    Vec3 patrolPoint = group.TargetKm +
                        new Vec3((float)Math.Cos(angle) * radius, 0f, (float)Math.Sin(angle) * radius);
                    Vec3 pos = owner.Pos + owner.Attitude.Rotate(
                        def.SpawnOffsetLocalKm + new Vec3(side, 0f, back));
                    var scout = MakeShip(group, def, i, false, false, pos, Vec3.Zero, patrolPoint);
                    group.Members.Add(scout);
                    w.Ships.Add(scout);
                    continue;
                }

                bool isLeader = i == 0;
                // 领头机居中（偏移为 0）；成员一左一右、略向后错开，避免与领头机重叠或队形偏到一侧。
                Vec3 relative = isLeader ? Vec3.Zero : SquadMemberOffset(i, def.FormationSpacingKm);
                Vec3 spawnPos = isLeader
                    ? owner.Pos + baseOffset
                    : (leader != null ? leader.Pos + leader.Attitude.Rotate(relative) : owner.Pos + baseOffset);
                var ship = MakeShip(group, def, i, isLeader, !isLeader, spawnPos,
                    relative, isLeader ? group.TargetKm : Vec3.Zero);
                if (isLeader)
                {
                    leader = ship;
                    group.LeaderId = ship.Id;
                }
                group.Members.Add(ship);
                w.Ships.Add(ship);
            }

            w.SkillGroups.Add(group);
            w.Emit("SkillUnitDeployed", ownerId, group.LeaderId,
                def.Kind + " " + (areaSpread ? "区域散布批次" : "小队") + " " + def.Id +
                " 部署，成员 " + group.Members.Count);
            return group;
        }

        /// <summary>每 tick 更新寿命、主舰死亡回收与阶段。排在命令落地之后、AI 意图之前。</summary>
        public static void Step(CombatWorld w, float dt)
        {
            if (w == null) return;
            float now = w.Clock.Seconds;
            for (int i = 0; i < w.SkillGroups.Count; i++)
            {
                var g = w.SkillGroups[i];
                if (!g.Active) continue;

                var owner = w.FindShip(g.OwnerId);
                if (owner == null || !owner.IsAlive)
                {
                    Retire(w, g, SkillUnitPhase.Destroyed, "OwnerLost", "释放舰沉没，技能单位回收");
                    continue;
                }
                if (now >= g.ExpiresAt)
                {
                    Retire(w, g, SkillUnitPhase.Expired, "SkillUnitExpired", "技能单位寿命结束");
                    continue;
                }

                if (g.Definition.DeploymentMode == SkillUnitDeployment.AreaSpread)
                {
                    if (!RemoveDestroyedMembers(w, g)) continue;
                    bool anyNavigating = false;
                    for (int m = 0; m < g.Members.Count; m++)
                        if (g.Members[m].NavActive) { anyNavigating = true; break; }
                    g.Phase = anyNavigating ? SkillUnitPhase.Transit : SkillUnitPhase.OnStation;
                    continue;
                }

                bool memberLost = false;
                for (int m = 0; m < g.Members.Count; m++)
                    if (!g.Members[m].IsAlive) { memberLost = true; break; }
                if (memberLost)
                {
                    Retire(w, g, SkillUnitPhase.Destroyed, "SkillUnitDestroyed", "僚机小队被击毁");
                    continue;
                }

                var leader = w.FindShip(g.LeaderId);
                if (leader == null || !leader.IsAlive) continue;
                g.Phase = leader.NavActive ? SkillUnitPhase.Engaging : SkillUnitPhase.Reforming;
            }
        }

        /// <summary>
        /// 伤害结算后调用。Squad 模式任一成员阵亡整队回收；AreaSpread 只回收阵亡的巡逻舰。
        /// </summary>
        public static void ClearDestroyedShips(CombatWorld w)
        {
            if (w == null) return;
            for (int i = 0; i < w.SkillGroups.Count; i++)
            {
                var g = w.SkillGroups[i];
                if (!g.Active) continue;
                if (g.Definition.DeploymentMode == SkillUnitDeployment.AreaSpread)
                {
                    RemoveDestroyedMembers(w, g);
                    continue;
                }
                for (int m = 0; m < g.Members.Count; m++)
                {
                    if (!g.Members[m].IsAlive)
                    {
                        Retire(w, g, SkillUnitPhase.Destroyed, "SkillUnitDestroyed", "僚机小队被击毁");
                        break;
                    }
                }
            }
        }

        public static void ClearForBattleEnd(CombatWorld w)
        {
            if (w == null) return;
            for (int i = 0; i < w.SkillGroups.Count; i++)
            {
                var g = w.SkillGroups[i];
                if (g.Active) Retire(w, g, SkillUnitPhase.Expired, "SkillUnitCleared", "战斗结束，技能单位回收");
            }
        }

        public static SkillUnitSnapshot[] BuildSnapshots(CombatWorld w)
        {
            if (w == null || w.SkillGroups.Count == 0) return new SkillUnitSnapshot[0];
            var active = new List<SkillUnitGroup>();
            for (int i = 0; i < w.SkillGroups.Count; i++) if (w.SkillGroups[i].Active) active.Add(w.SkillGroups[i]);

            var arr = new SkillUnitSnapshot[active.Count];
            float now = w.Clock.Seconds;
            for (int i = 0; i < arr.Length; i++)
            {
                var g = active[i];
                arr[i] = new SkillUnitSnapshot
                {
                    GroupId = g.GroupId,
                    OwnerShipId = g.OwnerId,
                    Kind = g.Definition.Kind,
                    DefinitionId = g.Definition.Id,
                    DeploymentMode = g.Definition.DeploymentMode,
                    Phase = g.Phase,
                    MemberCount = g.Members.Count,
                    LeaderId = g.LeaderId,
                    TargetId = g.TargetId,
                    Cooldown01 = g.CooldownSeconds > 0f
                        ? Clamp01(1f - (g.ReadyAt - now) / g.CooldownSeconds)
                        : 1f,
                    Lifetime01 = Clamp01((g.ExpiresAt - now) / g.Definition.LifetimeSeconds)
                };
            }
            return arr;
        }

        /// <summary>僚机小队队形偏移：领头机居中，其余成员按编号一左一右向外展开并略向后错开。</summary>
        private static Vec3 SquadMemberOffset(int index, float spacing)
        {
            if (index <= 0 || spacing <= 0f) return Vec3.Zero;
            int rank = (index + 1) / 2;
            float side = (index % 2 == 1 ? 1f : -1f) * spacing * rank;
            return new Vec3(side, 0f, -Math.Abs(side) * 0.35f);
        }

        private static CombatShip MakeShip(SkillUnitGroup group, SkillUnitDefinition def,
            int index, bool isLeader, bool formationFollower, Vec3 pos,
            Vec3 relativeOffset, Vec3 navTargetKm)
        {
            var stats = def.Stats;
            var ship = new CombatShip
            {
                Id = new EntityId(group.GroupId + ".m" + index),
                DefinitionId = new ContentId(def.ShipDefinitionId),
                IsAlly = true,
                Role = def.Kind == UnitKind.PatrolCraft ? SquadRole.Scout : SquadRole.Carrier,
                SquadIndex = 0,
                UnitKind = def.Kind,
                LockPermission = def.LockPermission,
                SkillGroupId = group.GroupId,
                SkillUnitIndex = index,
                SkillIsLeader = isLeader,
                SkillPhase = group.Phase,
                FormationLeaderId = formationFollower ? group.LeaderId : default(EntityId),
                FreeMovementCost = true,
                Stats = stats,
                Pos = pos,
                PrevPos = pos,
                Attitude = Quat.Identity,
                Hull = stats.MaxHull,
                ShieldBuffer = stats.Overload.BufferCapacity,
                Energy = stats.Power.Capacity,
                Power = PowerAllocation.Balanced,
                HasShield = false,
                FormationKinematic = formationFollower,
                NavIsEscort = formationFollower,
                NavActive = true,
                NavStage = formationFollower ? NavStage.Arrived : NavStage.Turning,
                NavTargetKm = formationFollower ? Vec3.Zero : navTargetKm,
                NavFormationOffsetKm = relativeOffset
            };
            ship.ResetTurrets();
            ship.ResetAssistState();
            ship.ResetNavState();
            // ResetNavState 会清掉编队偏移与阶段，这里把小队字段写回去。
            ship.NavIsEscort = formationFollower;
            ship.NavActive = true;
            ship.NavStage = formationFollower ? NavStage.Arrived : NavStage.Turning;
            ship.NavTargetKm = formationFollower ? Vec3.Zero : navTargetKm;
            ship.NavFormationOffsetKm = relativeOffset;
            return ship;
        }

        /// <summary>AreaSpread 模式：回收阵亡的独立单位；全灭后回收整个部署批次。</summary>
        private static bool RemoveDestroyedMembers(CombatWorld w, SkillUnitGroup g)
        {
            for (int i = g.Members.Count - 1; i >= 0; i--)
            {
                var ship = g.Members[i];
                if (ship.IsAlive) continue;
                w.Ships.Remove(ship);
                w.PlayerVisibility.Remove(ship.Id);
                w.EnemyVisibility.Remove(ship.Id);
                g.Members.RemoveAt(i);
                w.Emit("SkillUnitDestroyed", g.OwnerId, ship.Id, "独立巡逻舰被击毁");
            }
            if (g.Members.Count == 0)
            {
                Retire(w, g, SkillUnitPhase.Destroyed, "SkillUnitDestroyed", "巡逻舰部署批次全部被击毁");
                return false;
            }
            return true;
        }

        private static SkillUnitDefinition FindDefinition(CombatWorld w, string id)
        {
            if (w == null || w.Spec == null || w.Spec.SkillUnits == null || string.IsNullOrEmpty(id)) return null;
            for (int i = 0; i < w.Spec.SkillUnits.Length; i++)
                if (w.Spec.SkillUnits[i] != null && w.Spec.SkillUnits[i].Id == id)
                    return w.Spec.SkillUnits[i];
            return null;
        }

        private static void Retire(CombatWorld w, SkillUnitGroup g,
            SkillUnitPhase phase, string eventKind, string detail)
        {
            g.Active = false;
            g.Phase = phase;
            if (!w.PlayerControlledSkillUnitId.IsEmpty)
            {
                for (int i = 0; i < g.Members.Count; i++)
                {
                    if (g.Members[i].Id != w.PlayerControlledSkillUnitId) continue;
                    g.Members[i].PlayerControlled = false;
                    w.PlayerControlledSkillUnitId = default(EntityId);
                    w.Emit("SkillUnitControlReleased", g.Members[i].Id, default(EntityId),
                        "僚机被回收，控制权自动释放");
                    break;
                }
            }
            for (int i = 0; i < g.Members.Count; i++)
            {
                var ship = g.Members[i];
                w.Ships.Remove(ship);
                w.PlayerVisibility.Remove(ship.Id);
                w.EnemyVisibility.Remove(ship.Id);
            }
            w.Emit(eventKind, g.OwnerId, g.LeaderId, detail);
        }

        private static float Clamp01(float v) => v < 0f ? 0f : (v > 1f ? 1f : v);
    }
}
