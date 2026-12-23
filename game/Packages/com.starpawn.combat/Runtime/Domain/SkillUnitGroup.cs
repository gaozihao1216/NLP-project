// 技能单位小队的运行时容器。一队 = 领头舰 + 若干运动学跟随成员。

using System.Collections.Generic;
using StarPawn.Combat.Contracts;
using StarPawn.Foundation;

namespace StarPawn.Combat.Domain
{
    public sealed class SkillUnitGroup
    {
        public EntityId GroupId;
        public EntityId OwnerId;
        public SkillUnitDefinition Definition;
        /// <summary>技能释放时玩家在地图上选择的航点。</summary>
        public Vec3 TargetKm;
        /// <summary>是否有玩家选择的航点；区分"航点就是原点"和"没有航点"。</summary>
        public bool HasWaypoint;
        /// <summary>本小队是否已完成首次部署航点航行；完成后才按正常接战距离停船/追击。</summary>
        public bool WaypointReached;
        public float DeployedAt;
        public float ExpiresAt;
        /// <summary>下一次可部署的时间。过期后小队被移除，但 CD 记录仍留到战斗结束。</summary>
        public float ReadyAt;
        /// <summary>本次部署实际生效的冷却总时长（含释放舰控制系统升级后的倍率）。</summary>
        public float CooldownSeconds;
        public SkillUnitPhase Phase;
        public EntityId LeaderId;
        /// <summary>小队当前共享目标；空表示归队 / 无目标。</summary>
        public EntityId TargetId;
        public bool Active = true;
        public readonly List<CombatShip> Members = new List<CombatShip>();

        public bool IsActive(UnitKind kind) => Active && Definition != null && Definition.Kind == kind;
    }
}
