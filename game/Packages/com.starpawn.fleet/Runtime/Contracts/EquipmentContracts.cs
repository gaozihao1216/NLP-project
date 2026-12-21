// 装备升级契约：升级维度、成本、视图与服务接口。
// 状态只记录「玩家拥有哪艘船、各维度多少级、下一级要花多少」；
// 战斗启动时通过 ReadLevels 读取当前等级并打包进 BattleStartSpec，供战斗层后续消费。
using StarPawn.Foundation;

namespace StarPawn.Fleet.Contracts
{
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
        /// <summary>每级提升百分比，例如 0.08 表示每级 +8%。</summary>
        public float PercentPerLevel;
        /// <summary>仅主舰可升级；护航舰组只显示非旗舰专属的升级项。</summary>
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
        public int Level;
        public int MaxLevel;
        public float PercentPerLevel;
        public UpgradeCost NextCost;
        public bool CanUpgrade;
        public string Reason;
    }

    public sealed class ShipUpgradeView
    {
        public EntityId ShipId;
        public string ShipName;
        public string DefinitionId;
        /// <summary>编成信息：供界面按分队/角色展示，不暴露内部舰船代号。</summary>
        public SquadRole AssignedRole;
        public int SquadIndex;
        /// <summary>该升级对象代表整组护航舰（同分队统一升级）时为 true。</summary>
        public bool IsGroup;
        /// <summary>该升级对象包含的舰船数：主舰为 1，护航舰组为该分队护航舰数量。</summary>
        public int MemberCount = 1;
        public UpgradeLevelView[] Upgrades = new UpgradeLevelView[0];
    }

    /// <summary>护航舰组升级对象的稳定 ID：性能上按分队统一，不落到单艘护航舰。</summary>
    public static class EquipmentUpgradeTargets
    {
        public const string EscortGroupPrefix = "equipment.escort.group.";

        public static EntityId EscortGroupId(int squadIndex)
            => new EntityId(EscortGroupPrefix + squadIndex);

        public static bool TryParseEscortGroup(EntityId id, out int squadIndex)
        {
            squadIndex = -1;
            string text = id.ToString();
            if (string.IsNullOrEmpty(text) || !text.StartsWith(EscortGroupPrefix, System.StringComparison.Ordinal))
                return false;
            return int.TryParse(text.Substring(EscortGroupPrefix.Length), out squadIndex) && squadIndex >= 0;
        }
    }

    public sealed class EquipmentUpgradeView
    {
        public int Credits;
        public int Alloy;
        public ShipUpgradeView[] Ships = new ShipUpgradeView[0];
    }

    /// <summary>升级配置来源。没有 content 目录时用内置镜像。</summary>
    public interface IEquipmentUpgradeSource
    {
        UpgradeDefinition Get();
    }

    /// <summary>升级状态服务。不碰经济账本，只记录等级并返回应扣成本。</summary>
    public interface IEquipmentUpgradeService : IStateCheckpoint
    {
        EquipmentUpgradeView Read(FleetSnapshot fleet, int credits, int alloy);
        /// <summary>
        /// 读取单舰的全部升级维度及当前等级（含 0 级），不依赖整份舰队快照与经济余额。
        /// 战斗启动用它把装备类型/等级传给战斗层。
        /// 主舰读自己的升级；护航舰按分队读取护航舰组统一升级。
        /// </summary>
        UpgradeLevelView[] ReadLevels(EntityId shipId);
        /// <summary>按角色与分队读取升级项：主舰读自身，护航舰读所属分队的护航舰组。</summary>
        UpgradeLevelView[] ReadLevels(EntityId shipId, SquadRole role, int squadIndex);
        CommandResult CanUpgrade(EntityId shipId, string dimensionId, out UpgradeCost cost, out string reason);
        CommandResult ApplyUpgrade(EntityId shipId, string dimensionId, out UpgradeCost cost);
    }
}
