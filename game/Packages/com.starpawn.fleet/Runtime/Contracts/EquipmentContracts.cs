// 武器库升级契约：逐舰升级维度、成本、视图与服务接口；
// 以及技能树、技能点和战前选舰视图。状态只记录等级；战斗启动时换算成战斗属性。
using System;
using StarPawn.Foundation;

namespace StarPawn.Fleet.Contracts
{
    /// <summary>舰体型别的展示名（只用于界面，不改变舰体属性）。</summary>
    public static class ShipClassNames
    {
        public static string Label(string definitionId)
        {
            switch (definitionId)
            {
                case "ship.g_cruiser": return "G级巡洋舰";
                case "ship.d_destroyer": return "D级驱逐舰";
                case "ship.a_patrol": return "A级巡逻舰";
                case "ship.u_patrol_craft": return "临时巡逻舰";
                case "ship.u_wingman": return "临时僚机";
                case "ship.u_guidance_wingman": return "制导僚机";
                case "ship.u_marker_wingman": return "标记僚机";
                default: return string.IsNullOrEmpty(definitionId) ? "未知舰型" : definitionId;
            }
        }
    }

    /// <summary>一次升级需要的两种资源。两种都为 0 表示免费，但仍需走校验。</summary>
    public sealed class UpgradeCost
    {
        public int Alloy;
        public int Credits;
    }

    /// <summary>一个可升级维度的静态定义，来自 content/equipment/upgrades.json。</summary>
    public sealed class UpgradeDimensionDefinition
    {
        public string Id;
        public string Name;
        public string Description;
        public int MaxLevel;
        /// <summary>每级提升百分比/数值，具体语义由 Effect 决定。</summary>
        public float PercentPerLevel;
        /// <summary>效果键：hull / mainGun / reload / range / accuracy / armor / shield / engine / control。</summary>
        public string Effect;
        /// <summary>升级卡片图标 ID（复用战斗图标库）。</summary>
        public string IconId;
        /// <summary>仅主舰可升级。</summary>
        public bool FlagshipOnly;
        /// <summary>第 i 项成本对应从 i 级升到 i+1 级。</summary>
        public UpgradeCost[] Costs = new UpgradeCost[0];
    }

    public sealed class UpgradeDefinition
    {
        public string Id;
        public string Name;
        public UpgradeDimensionDefinition[] Dimensions = new UpgradeDimensionDefinition[0];
    }

    /// <summary>给 UI 用的一行升级信息：当前等级、下一级成本、是否可升级。</summary>
    public sealed class UpgradeLevelView
    {
        public string DimensionId;
        public string Name;
        public string Description;
        public string Effect;
        public string IconId;
        public bool FlagshipOnly;
        public int Level;
        public int MaxLevel;
        public float PercentPerLevel;
        public UpgradeCost NextCost;
        public bool CanUpgrade;
        public string Reason;
    }

    /// <summary>武器库中的单艘舰船（主舰与护航舰各自独立升级）。</summary>
    public sealed class ShipUpgradeView
    {
        public EntityId ShipId;
        public string ShipName;
        public string DefinitionId;
        public string ShipClass;
        /// <summary>编成信息：供界面按分队/角色展示。</summary>
        public SquadRole AssignedRole;
        public int SquadIndex;
        public bool IsGroup;
        public int MemberCount = 1;
        public bool IsDestroyed;
        public bool IsInFleet;
        public float HullIntegrity01 = 1f;
        public ShipReadiness Readiness;
        public UpgradeLevelView[] Upgrades = new UpgradeLevelView[0];
    }

    /// <summary>护航舰组升级对象的稳定 ID（保留供旧接口兼容；新武器库按单舰升级）。</summary>
    public static class EquipmentUpgradeTargets
    {
        public const string EscortGroupPrefix = "equipment.escort.group.";

        public static EntityId EscortGroupId(int squadIndex)
            => new EntityId(EscortGroupPrefix + squadIndex);

        public static bool TryParseEscortGroup(EntityId id, out int squadIndex)
        {
            squadIndex = -1;
            string text = id.ToString();
            if (string.IsNullOrEmpty(text) || !text.StartsWith(EscortGroupPrefix, StringComparison.Ordinal))
                return false;
            return int.TryParse(text.Substring(EscortGroupPrefix.Length), out squadIndex) && squadIndex >= 0;
        }
    }

    public sealed class EquipmentUpgradeView
    {
        public int Credits;
        public int Alloy;
        public int SkillPoints;
        public ShipUpgradeView[] Ships = new ShipUpgradeView[0];
    }

    /// <summary>升级配置来源。没有 content 目录时用内置镜像。</summary>
    public interface IEquipmentUpgradeSource
    {
        UpgradeDefinition Get();
    }

    /// <summary>武器库升级状态服务。不碰经济账本，只记录等级并返回应扣成本。</summary>
    public interface IEquipmentUpgradeService : IStateCheckpoint
    {
        EquipmentUpgradeView Read(FleetSnapshot fleet, int credits, int alloy);
        /// <summary>读取单舰全部升级维度及当前等级（含 0 级）。</summary>
        UpgradeLevelView[] ReadLevels(EntityId shipId);
        /// <summary>按角色读取升级项：主舰可见旗舰专属项，护航舰不可见。</summary>
        UpgradeLevelView[] ReadLevels(EntityId shipId, SquadRole role, int squadIndex);
        /// <summary>校验单舰升级，旗舰专属项按该舰实际角色判断。</summary>
        CommandResult CanUpgrade(EntityId shipId, SquadRole role, string dimensionId,
            out UpgradeCost cost, out string reason);
        CommandResult ApplyUpgrade(EntityId shipId, SquadRole role, string dimensionId,
            out UpgradeCost cost);
    }

    // ---- 技能树 ----

    public sealed class SkillNodeDefinition
    {
        public string Id;
        public string Name;
        public string Description;
        public string IconId;
        public string Branch;
        public string ParentId;
        public int Depth;
        public int MaxLevel;
        public float PercentPerLevel;
        /// <summary>效果键：damage / reload / range / hull / armor / shield / speed / accuracy / cooldown。</summary>
        public string Effect;
        public int[] Costs = new int[0];
    }

    public sealed class SkillTreeDefinition
    {
        public string Id;
        public string Name;
        public SkillNodeDefinition[] Nodes = new SkillNodeDefinition[0];
    }

    public sealed class SkillNodeView
    {
        public string Id;
        public string Name;
        public string Description;
        public string IconId;
        public string Branch;
        public string ParentId;
        public int Depth;
        public int Level;
        public int MaxLevel;
        public float PercentPerLevel;
        public string Effect;
        public int NextCost;
        public bool Unlocked;
        public bool CanUpgrade;
        public string Reason;
        public string EffectText;
    }

    public sealed class SkillTreeView
    {
        public string Id;
        public string Name;
        public int SkillPoints;
        public SkillNodeView[] Nodes = new SkillNodeView[0];
    }

    /// <summary>技能树对全舰队所有我方舰船生效的属性增益。</summary>
    public sealed class SkillTreeBonus
    {
        public float DamageMultiplier = 1f;
        public float ReloadMultiplier = 1f;
        public float RangeMultiplier = 1f;
        public float HullMultiplier = 1f;
        public float SpeedMultiplier = 1f;
        public float CooldownMultiplier = 1f;
        public float AccuracyAdd;
        public float ArmorAdd;
        public float ShieldAdd;
    }

    public interface ISkillTreeSource
    {
        SkillTreeDefinition Get();
    }

    public interface ISkillTreeService : IStateCheckpoint
    {
        SkillTreeView Read(int skillPoints);
        SkillTreeBonus ReadBonuses();
        CommandResult CanUpgradeNode(string nodeId, int skillPoints, out int cost, out string reason);
        CommandResult ApplyUpgradeNode(string nodeId, out int cost);
    }

    // ---- 战前选舰 ----

    public sealed class PreBattleShipOption
    {
        public EntityId ShipId;
        public string Name;
        public string DefinitionId;
        public SquadRole AssignedRole;
        public int SquadIndex;
        public string ShipClass;
        public bool IsFlagship;
        public bool IsDestroyed;
        public bool CanDeploy;
        public bool Selected;
        public float HullIntegrity01;
        public float MaxHull;
        public string StatusText;
        public string Reason;
    }

    public sealed class PreBattleView
    {
        public string Title;
        public int MaxShips;
        public int MaxFlagships;
        public PreBattleShipOption[] Ships = new PreBattleShipOption[0];
    }
}
