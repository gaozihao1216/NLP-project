// 武器库升级契约：逐舰升级维度、成本、视图与服务接口；
// 以及技能树、技能点和战前选舰视图。状态只记录等级；战斗启动时换算成战斗属性。
using System;
using System.Collections.Generic;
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
        /// <summary>卡片分组（火力 / 防护 / 机动 / 指挥），只影响界面分组。</summary>
        public string Category;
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
        public string Category;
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
        /// <summary>仓库中已存储的可用护航舰数量。</summary>
        public int EscortStorageUsed;
        /// <summary>仓库中可存储的护航舰数量上限（基础值 + 技能树护航仓储）。</summary>
        public int EscortStorageCapacity;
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

    /// <summary>技能节点作用域：全舰队 / 仅护航舰 / 仅主舰。</summary>
    public enum SkillScope { Fleet = 0, Escort = 1, Flagship = 2 }

    /// <summary>技能节点限定的炮座职能。</summary>
    public enum SkillTargetRole { All = 0, Main = 1, Secondary = 2 }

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
        /// <summary>作用到哪些舰船，缺省 Fleet。</summary>
        public SkillScope Scope = SkillScope.Fleet;
        /// <summary>限定炮座职能，缺省 All。</summary>
        public SkillTargetRole TargetRole = SkillTargetRole.All;
        /// <summary>整数型效果的每级数值（例如护航仓储 +5 艘/级）。</summary>
        public int AmountPerLevel;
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
        public SkillScope Scope;
        public SkillTargetRole TargetRole;
        public int AmountPerLevel;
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

    /// <summary>一组同作用域、同炮座职能的技能增益。倍率与加法分开累计。</summary>
    public sealed class SkillBonusSet
    {
        public float DamageMultiplier = 1f;
        public float MainDamageMultiplier = 1f;
        public float SecondaryDamageMultiplier = 1f;
        public float ReloadMultiplier = 1f;
        public float RangeMultiplier = 1f;
        public float HullMultiplier = 1f;
        public float SpeedMultiplier = 1f;
        public float CooldownMultiplier = 1f;
        public float AccuracyAdd;
        public float ArmorAdd;
        public float ShieldAdd;

        public static SkillBonusSet Combine(SkillBonusSet a, SkillBonusSet b)
        {
            if (a == null && b == null) return new SkillBonusSet();
            if (a == null) return b;
            if (b == null) return a;
            return new SkillBonusSet
            {
                DamageMultiplier = a.DamageMultiplier * b.DamageMultiplier,
                MainDamageMultiplier = a.MainDamageMultiplier * b.MainDamageMultiplier,
                SecondaryDamageMultiplier = a.SecondaryDamageMultiplier * b.SecondaryDamageMultiplier,
                ReloadMultiplier = a.ReloadMultiplier * b.ReloadMultiplier,
                RangeMultiplier = a.RangeMultiplier * b.RangeMultiplier,
                HullMultiplier = a.HullMultiplier * b.HullMultiplier,
                SpeedMultiplier = a.SpeedMultiplier * b.SpeedMultiplier,
                CooldownMultiplier = a.CooldownMultiplier * b.CooldownMultiplier,
                AccuracyAdd = a.AccuracyAdd + b.AccuracyAdd,
                ArmorAdd = a.ArmorAdd + b.ArmorAdd,
                ShieldAdd = a.ShieldAdd + b.ShieldAdd
            };
        }
    }

    /// <summary>技能树增益：全舰队、护航舰、主舰三组，按角色取并集。</summary>
    public sealed class SkillTreeBonus
    {
        public SkillBonusSet Fleet = new SkillBonusSet();
        public SkillBonusSet Escort = new SkillBonusSet();
        public SkillBonusSet Flagship = new SkillBonusSet();
        /// <summary>技能树提供的护航舰仓储容量增量（每级 +N 艘）。</summary>
        public int EscortStorageCapacityDelta;
        /// <summary>角色增益 = 全舰队增益 × 角色专属增益。</summary>
        public SkillBonusSet ForRole(SquadRole role)
        {
            return SkillBonusSet.Combine(Fleet,
                role == SquadRole.Flagship ? Flagship : Escort);
        }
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
        public bool IsInFleet;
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
    // 编成按数量编辑，提交和结算仍使用真实舰船 ID。
    public sealed class EscortPlan
    {
        public const int Limit = Fleet.MaxEscortCount;
        public readonly PreBattleShipOption[] Flags = new PreBattleShipOption[FleetRules.MaxSquads];
        public readonly int[] Counts = new int[FleetRules.MaxSquads];
        public readonly int[] Deployed = new int[FleetRules.MaxSquads];
        public readonly int Total, Reserve, ActiveFlags, ActiveShips;
        private readonly List<PreBattleShipOption> _escorts = new List<PreBattleShipOption>();
        private readonly int _maxShips;

        public EscortPlan(PreBattleView view)
        {
            _maxShips = view.MaxShips;
            foreach (var ship in view.Ships)
            {
                if (ship == null) continue;
                int i = ship.SquadIndex;
                if (ship.IsFlagship)
                {
                    if (i < 0 || i >= Flags.Length) continue;
                    if (Flags[i] == null || ship.CanDeploy || Flags[i].IsDestroyed) Flags[i] = ship;
                    if (ship.Selected && ship.CanDeploy) { ActiveFlags++; ActiveShips++; }
                }
                else if (ship.IsInFleet && !ship.IsDestroyed && ship.HullIntegrity01 > 0)
                {
                    _escorts.Add(ship);
                    Total++;
                    if (i < 0) Reserve++;
                    else
                    {
                        Counts[i]++;
                        if (ship.Selected && ship.CanDeploy) { Deployed[i]++; ActiveShips++; }
                    }
                }
            }
        }

        public int[] Balanced()
        {
            var counts = (int[])Counts.Clone();
            int available = Reserve;
            for (int i = 0; i < counts.Length; i++)
                if (Flags[i]?.Selected == true) { available += counts[i]; counts[i] = 0; }
            available = Math.Min(available, Math.Max(0, _maxShips - ActiveFlags));
            for (int slot = 0; slot < Limit && available > 0; slot++)
                for (int i = 0; i < counts.Length && available > 0; i++)
                    if (Flags[i]?.Selected == true) { counts[i]++; available--; }
            return counts;
        }

        private static int BestFirst(PreBattleShipOption a, PreBattleShipOption b)
        {
            int order = b.HullIntegrity01.CompareTo(a.HullIntegrity01);
            return order != 0 ? order : string.CompareOrdinal(a.ShipId.ToString(), b.ShipId.ToString());
        }

        public Dictionary<EntityId, int> Allocate(int[] counts)
        {
            if (counts == null || counts.Length != Counts.Length) return null;
            int remaining = Total;
            foreach (int n in counts)
            {
                if (n < 0 || n > Limit || n > remaining) return null;
                remaining -= n;
            }
            var result = new Dictionary<EntityId, int>();
            var needed = (int[])counts.Clone();
            var pool = new List<PreBattleShipOption>();
            _escorts.Sort(BestFirst);
            foreach (var ship in _escorts)
            {
                int i = ship.SquadIndex;
                if (i >= 0 && needed[i] > 0) { needed[i]--; continue; }
                pool.Add(ship);
            }
            int next = 0;
            foreach (var ship in pool)
            {
                while (next < needed.Length && needed[next] == 0) next++;
                int destination = next < needed.Length ? next : FleetRules.EscortReserve;
                if (destination >= 0) needed[next]--;
                if (ship.SquadIndex != destination) result.Add(ship.ShipId, destination);
            }
            return result;
        }

        public EntityId[] Deployment(List<EntityId> flags)
        {
            var ids = new List<EntityId>(flags);
            _escorts.Sort(BestFirst);
            foreach (var ship in _escorts)
            {
                if (ids.Count >= _maxShips) break;
                if (ship.SquadIndex < 0 || !ship.CanDeploy) continue;
                var flag = Flags[ship.SquadIndex];
                if (flag != null && flags.Contains(flag.ShipId)) ids.Add(ship.ShipId);
            }
            return ids.ToArray();
        }
    }
}
