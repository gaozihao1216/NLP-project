using System.Collections.Generic;
using StarPawn.Combat.Contracts;
using StarPawn.Foundation;

namespace StarPawn.Presentation
{
    public enum WingmanAction { Unavailable, Deploy, Selecting, TakeControl, Release }

    public readonly struct WingmanSlotState
    {
        public readonly WingmanAction Action;
        public readonly EntityId LeaderId;
        public readonly ShipSkillSnapshot Status;

        public WingmanSlotState(WingmanAction action, EntityId leaderId, ShipSkillSnapshot status)
        {
            Action = action;
            LeaderId = leaderId;
            Status = status;
        }
    }

    public static class BattleHudData
    {
        public const string HeatFlare = "cm.heat_flare";
        public const string Jam = "cm.electromagnetic_jam";
        public const string ActiveSensor = "sensor.active";
        public const string Wingman = "skill.wingman";
        public const string WeaponCannon = "weapon.cannon";
        public const string WeaponSecondary = "weapon.secondary";
        public const string WeaponBeam = "weapon.beam";

        /// <summary>
        /// 武器槽固定三形态：主炮 → 镭射炮 → 制导炮弹（Cannon → Beam → Secondary）。
        /// 当前操舰没装的形态照样显示，由 <c>BattleSkillBar</c> 灰调表示；规则层将来支持 Missile/Area 时补在末尾。
        /// </summary>
        public static WeaponKind[] WeaponForms(ShipSnapshot player)
        {
            var list = new List<WeaponKind> { WeaponKind.Cannon, WeaponKind.Beam, WeaponKind.Secondary };
            if (player?.Turrets != null)
            {
                for (int t = 0; t < player.Turrets.Length; t++)
                {
                    WeaponKind kind = player.Turrets[t].Kind;
                    if (!list.Contains(kind)) list.Add(kind);
                }
            }
            return list.ToArray();
        }

        public static string WeaponTitle(WeaponKind kind)
        {
            switch (kind)
            {
                case WeaponKind.Cannon: return "主炮";
                case WeaponKind.Secondary: return "制导炮弹";
                case WeaponKind.Beam: return "镭射炮";
                case WeaponKind.Missile: return "导弹";
                case WeaponKind.Area: return "区域";
                default: return "武器";
            }
        }

        public static string WeaponIconId(WeaponKind kind)
        {
            switch (kind)
            {
                case WeaponKind.Cannon: return WeaponCannon;
                case WeaponKind.Secondary: return WeaponSecondary;
                case WeaponKind.Beam: return WeaponBeam;
                default: return WeaponCannon;
            }
        }

        /// <summary>
        /// 当前操舰可用的僚机形态。数据驱动：`skill.wingman` 及其 `skill.wingman.*` 变体
        /// 都算一种；第二个类型只需在规则层补对应 ShipSkillSnapshot，界面和按键会自动多出一档。
        /// </summary>
        public static string[] WingmanForms(BattleSnapshot snapshot, EntityId owner)
        {
            var list = new List<string>();
            if (snapshot?.ShipSkills != null)
            {
                foreach (var status in snapshot.ShipSkills)
                {
                    string id = status.DefinitionId;
                    if (status.OwnerShipId != owner || string.IsNullOrEmpty(id)) continue;
                    // 按结构化标记识别僚机技能，不靠 ID 前缀猜——制导/标记僚机的 ID 不是 skill.wingman.*。
                    if (!status.IsWingmanSkill) continue;
                    if (!list.Contains(id)) list.Add(id);
                }
            }
            else
            {
                // 仅当快照完全没有技能数据时（旧调用方/手工构造）才回退到基础僚机。
                list.Add(Wingman);
            }
            // 基础形态恒排第一，其余按 ID 字典序，保证切换顺序稳定。
            list.Sort((a, b) =>
            {
                if (a == b) return 0;
                if (a == Wingman) return -1;
                if (b == Wingman) return 1;
                return string.CompareOrdinal(a, b);
            });
            return list.ToArray();
        }

        public static ShipSkillSnapshot FindSkill(BattleSnapshot snapshot, EntityId owner, string id)
        {
            if (snapshot?.ShipSkills != null)
                foreach (var status in snapshot.ShipSkills)
                    if (status.OwnerShipId == owner && status.DefinitionId == id) return status;
            return new ShipSkillSnapshot(owner, id, "SKILL_UNAVAILABLE", 0f, 0f, 0f);
        }

        public static WingmanSlotState ResolveWingman(BattleSnapshot snapshot, EntityId owner, bool selecting,
            string skillId = Wingman)
        {
            var status = FindSkill(snapshot, owner, skillId);
            if (snapshot == null || snapshot.Phase != BattlePhase.Running)
                return new WingmanSlotState(WingmanAction.Unavailable, default, status);
            var leader = snapshot.ControlledWingmanId.IsEmpty ? snapshot.AvailableWingmanLeaderId : snapshot.ControlledWingmanId;
            if (!leader.IsEmpty && snapshot.SkillUnits != null)
                foreach (var group in snapshot.SkillUnits)
                    if (group.LeaderId == leader) status = FindSkill(snapshot, group.OwnerShipId, skillId);
            if (!snapshot.ControlledWingmanId.IsEmpty)
                return new WingmanSlotState(WingmanAction.Release, snapshot.ControlledWingmanId, status);
            if (selecting) return new WingmanSlotState(WingmanAction.Selecting, default, status);
            if (!snapshot.AvailableWingmanLeaderId.IsEmpty)
                return new WingmanSlotState(WingmanAction.TakeControl, snapshot.AvailableWingmanLeaderId, status);
            var action = string.IsNullOrEmpty(status.DisabledReason) ? WingmanAction.Deploy : WingmanAction.Unavailable;
            return new WingmanSlotState(action, default, status);
        }

        public static bool TryContact(BattleSnapshot snapshot, EntityId id, out PlayerContactSnapshot contact)
        {
            if (snapshot?.PlayerContacts != null)
                foreach (var candidate in snapshot.PlayerContacts)
                    if (candidate.ShipId == id)
                    {
                        contact = candidate;
                        return true;
                    }
            contact = default;
            return false;
        }

        public static string DisabledText(string reason)
        {
            switch (reason)
            {
                case "COUNTERMEASURE_POWER_LOW": return "能量不足";
                case "COUNTERMEASURE_COOLDOWN":
                case "SKILL_UNIT_COOLDOWN": return "冷却中";
                case "SKILL_UNIT_LIMIT": return "小队已在场";
                case "SKILL_UNIT_NO_COMMAND": return "当前单位无法部署";
                case "LOCK_OUT_OF_RANGE": return "超出锁定距离";
                case "TARGET_NOT_REGULAR_LOCKABLE": return "目标仅限特殊火控";
                case "TARGET_NOT_DETECTED": return "火控不足";
                case "WEAPON_ONLY_ONE": return "当前舰只有一种武器";
                case "WEAPON_NONE": return "当前舰没有炮座";
                case "WINGMAN_ONLY_ONE": return "当前仅一种僚机";
                default: return "不可用";
            }
        }
    }
}
