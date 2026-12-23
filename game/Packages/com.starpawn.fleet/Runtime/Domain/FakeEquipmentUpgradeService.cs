// 装备升级的内存实现。只记录「哪艘主舰 / 哪个护航舰组 的哪个维度几级」，
// 成本校验与扣款由 CampaignFacade 统一处理；战斗启动时由门面把等级传入战斗契约。
using System;
using System.Collections.Generic;
using StarPawn.Fleet.Contracts;
using StarPawn.Foundation;

namespace StarPawn.Fleet.Domain
{
    public sealed class FakeEquipmentUpgradeService : IEquipmentUpgradeService
    {
        private readonly UpgradeDefinition _definition;
        private readonly Dictionary<EntityId, Dictionary<string, int>> _levels =
            new Dictionary<EntityId, Dictionary<string, int>>();

        public FakeEquipmentUpgradeService(UpgradeDefinition definition)
        {
            if (definition == null) throw new ArgumentNullException("definition");
            _definition = definition;
        }

        /// <summary>
        /// 武器库视图：单舰改装只服务主舰；护航舰强化已并入技能树，不再逐舰列出。
        /// </summary>
        public EquipmentUpgradeView Read(FleetSnapshot fleet, int credits, int alloy)
        {
            var view = new EquipmentUpgradeView
            {
                Credits = credits,
                Alloy = alloy,
                Ships = new ShipUpgradeView[0]
            };
            if (fleet == null || fleet.Ships == null) return view;

            var ships = new List<ShipUpgradeView>();
            foreach (var ship in fleet.Ships)
            {
                if (ship == null) continue;
                if (ship.AssignedRole != SquadRole.Flagship) continue;
                string definitionId = ship.DefinitionId.ToString();
                bool destroyed = ship.Readiness == ShipReadiness.Destroyed;
                var rows = BuildRows(ship.ShipId, true);
                if (destroyed || !ship.IsInFleet)
                {
                    string reason = destroyed ? "已击毁，无法升级" : "不在舰队中，无法升级";
                    foreach (var row in rows)
                    {
                        if (row == null) continue;
                        row.CanUpgrade = false;
                        row.Reason = reason;
                    }
                }
                ships.Add(new ShipUpgradeView
                {
                    ShipId = ship.ShipId,
                    ShipName = ship.Name,
                    DefinitionId = definitionId,
                    ShipClass = ShipClassNames.Label(definitionId),
                    AssignedRole = ship.AssignedRole,
                    SquadIndex = ship.SquadIndex,
                    IsGroup = false,
                    MemberCount = 1,
                    IsDestroyed = destroyed,
                    IsInFleet = ship.IsInFleet,
                    HullIntegrity01 = ship.HullIntegrity01,
                    Readiness = ship.Readiness,
                    Upgrades = rows
                });
            }

            ships.Sort((a, b) =>
            {
                int order = a.SquadIndex.CompareTo(b.SquadIndex);
                if (order != 0) return order;
                order = ((int)a.AssignedRole).CompareTo((int)b.AssignedRole);
                if (order != 0) return order;
                return string.CompareOrdinal(a.ShipId.ToString(), b.ShipId.ToString());
            });
            view.Ships = ships.ToArray();
            return view;
        }

        public UpgradeLevelView[] ReadLevels(EntityId shipId)
        {
            return BuildRows(shipId, true);
        }

        public UpgradeLevelView[] ReadLevels(EntityId shipId, SquadRole role, int squadIndex)
        {
            return BuildRows(shipId, role == SquadRole.Flagship);
        }

        public CommandResult CanUpgrade(EntityId shipId, SquadRole role, string dimensionId,
            out UpgradeCost cost, out string reason)
        {
            cost = null;
            reason = null;
            var dim = FindDimension(dimensionId);
            if (dim == null)
            {
                reason = "未知升级维度: " + (dimensionId ?? "(空)");
                return CommandResult.Fail("UPGRADE_DIMENSION_UNKNOWN", reason);
            }
            if (role != SquadRole.Flagship)
            {
                reason = "护航舰强化已并入技能树，请在技能界面学习护航分支";
                return CommandResult.Fail("UPGRADE_ESCORT_VIA_SKILL_TREE", reason);
            }
            if (dim.FlagshipOnly && role != SquadRole.Flagship)
            {
                reason = "该升级项仅主舰可用";
                return CommandResult.Fail("UPGRADE_FLAGSHIP_ONLY", reason);
            }
            int level = LevelOf(shipId, dim.Id);
            if (level >= dim.MaxLevel)
            {
                reason = "已达最高等级";
                return CommandResult.Fail("UPGRADE_MAX_LEVEL", reason);
            }
            if (dim.Costs == null || level >= dim.Costs.Length || dim.Costs[level] == null)
            {
                reason = "缺少该等级的成本配置";
                return CommandResult.Fail("UPGRADE_COST_MISSING", reason);
            }
            cost = dim.Costs[level];
            return CommandResult.Ok();
        }

        public CommandResult ApplyUpgrade(EntityId shipId, SquadRole role, string dimensionId,
            out UpgradeCost cost)
        {
            string reason;
            var check = CanUpgrade(shipId, role, dimensionId, out cost, out reason);
            if (!check.Success) return check;

            Dictionary<string, int> levels;
            if (!_levels.TryGetValue(shipId, out levels))
            {
                levels = new Dictionary<string, int>();
                _levels[shipId] = levels;
            }
            levels[dimensionId] = LevelOf(shipId, dimensionId) + 1;
            return CommandResult.Ok();
        }

        public object CaptureState()
        {
            var snapshot = new Dictionary<EntityId, Dictionary<string, int>>();
            foreach (var pair in _levels)
                snapshot[pair.Key] = new Dictionary<string, int>(pair.Value);
            return snapshot;
        }

        public void RestoreState(object state)
        {
            var snapshot = state as Dictionary<EntityId, Dictionary<string, int>>;
            _levels.Clear();
            if (snapshot == null) return;
            foreach (var pair in snapshot)
                _levels[pair.Key] = new Dictionary<string, int>(pair.Value);
        }

        private UpgradeLevelView[] BuildRows(EntityId targetId, bool includeFlagshipOnly)
        {
            if (_definition.Dimensions == null) return new UpgradeLevelView[0];
            var rows = new List<UpgradeLevelView>();
            foreach (var dim in _definition.Dimensions)
            {
                if (dim == null) continue;
                if (!includeFlagshipOnly && dim.FlagshipOnly) continue;
                int level = LevelOf(targetId, dim.Id);
                UpgradeCost next = null;
                bool can = level < dim.MaxLevel && dim.Costs != null && level < dim.Costs.Length;
                string reason = null;
                if (level >= dim.MaxLevel)
                {
                    can = false;
                    reason = "已达最高等级";
                }
                else if (!can)
                {
                    reason = "缺少该等级的成本配置";
                }
                else
                {
                    next = dim.Costs[level];
                }
                rows.Add(new UpgradeLevelView
                {
                    DimensionId = dim.Id,
                    Name = dim.Name,
                    Description = dim.Description,
                    Effect = string.IsNullOrEmpty(dim.Effect) ? dim.Id : dim.Effect,
                    IconId = dim.IconId,
                    Category = dim.Category,
                    FlagshipOnly = dim.FlagshipOnly,
                    Level = level,
                    MaxLevel = dim.MaxLevel,
                    PercentPerLevel = dim.PercentPerLevel,
                    NextCost = next,
                    CanUpgrade = can,
                    Reason = reason
                });
            }
            return rows.ToArray();
        }

        private UpgradeDimensionDefinition FindDimension(string id)
        {
            if (string.IsNullOrEmpty(id) || _definition.Dimensions == null) return null;
            foreach (var dim in _definition.Dimensions)
                if (dim != null && dim.Id == id) return dim;
            return null;
        }

        private int LevelOf(EntityId shipId, string dimensionId)
        {
            Dictionary<string, int> levels;
            int value;
            return _levels.TryGetValue(shipId, out levels) && levels.TryGetValue(dimensionId, out value) ? value : 0;
        }
    }

    /// <summary>技能树内存实现：只记录节点等级；技能点扣除由应用层在事务内完成。</summary>
    public sealed class FakeSkillTreeService : ISkillTreeService
    {
        private readonly SkillTreeDefinition _definition;
        private readonly Dictionary<string, int> _levels = new Dictionary<string, int>(StringComparer.Ordinal);

        public FakeSkillTreeService(SkillTreeDefinition definition)
        {
            if (definition == null) throw new ArgumentNullException("definition");
            if (definition.Nodes == null) definition.Nodes = new SkillNodeDefinition[0];
            _definition = definition;
        }

        public SkillTreeView Read(int skillPoints)
        {
            var nodes = new List<SkillNodeView>();
            foreach (var def in _definition.Nodes)
            {
                if (def == null) continue;
                int level = LevelOf(def.Id);
                bool unlocked = string.IsNullOrEmpty(def.ParentId) || LevelOf(def.ParentId) > 0;
                int cost = 0;
                bool hasCost = level < def.MaxLevel && def.Costs != null && level < def.Costs.Length;
                if (hasCost) cost = def.Costs[level];
                bool can = unlocked && hasCost && skillPoints >= cost;
                string reason = null;
                if (!unlocked) reason = "需要先点亮前置技能";
                else if (level >= def.MaxLevel) reason = "已达最高等级";
                else if (!hasCost) reason = "缺少下一级成本配置";
                else if (skillPoints < cost) reason = "技能点不足（需要 " + cost + "）";
                nodes.Add(new SkillNodeView
                {
                    Id = def.Id, Name = def.Name, Description = def.Description,
                    IconId = string.IsNullOrEmpty(def.IconId) ? "skill.wingman" : def.IconId,
                    Branch = def.Branch, ParentId = def.ParentId ?? string.Empty,
                    Depth = def.Depth, Level = level, MaxLevel = def.MaxLevel,
                    PercentPerLevel = def.PercentPerLevel, Effect = def.Effect,
                    Scope = def.Scope, TargetRole = def.TargetRole,
                    AmountPerLevel = def.AmountPerLevel,
                    NextCost = hasCost ? cost : 0,
                    Unlocked = unlocked, CanUpgrade = can, Reason = reason,
                    EffectText = EffectText(def, level)
                });
            }
            return new SkillTreeView
            {
                Id = _definition.Id, Name = _definition.Name,
                SkillPoints = skillPoints, Nodes = nodes.ToArray()
            };
        }

        public SkillTreeBonus ReadBonuses()
        {
            var bonus = new SkillTreeBonus();
            foreach (var def in _definition.Nodes)
            {
                if (def == null) continue;
                int level = LevelOf(def.Id);
                if (level <= 0) continue;
                float value = def.PercentPerLevel * level;
                SkillBonusSet set = def.Scope == SkillScope.Escort ? bonus.Escort
                    : def.Scope == SkillScope.Flagship ? bonus.Flagship : bonus.Fleet;
                if (def.Effect == "escortStorage")
                {
                    bonus.EscortStorageCapacityDelta += def.AmountPerLevel * level;
                    continue;
                }
                switch (def.Effect)
                {
                    case "damage":
                        if (def.TargetRole == SkillTargetRole.Main)
                            set.MainDamageMultiplier *= 1f + value;
                        else if (def.TargetRole == SkillTargetRole.Secondary)
                            set.SecondaryDamageMultiplier *= 1f + value;
                        else set.DamageMultiplier *= 1f + value;
                        break;
                    case "reload": set.ReloadMultiplier *= Math.Max(0.2f, 1f - value); break;
                    case "range": set.RangeMultiplier *= 1f + value; break;
                    case "hull": set.HullMultiplier *= 1f + value; break;
                    case "speed": set.SpeedMultiplier *= 1f + value; break;
                    case "cooldown": set.CooldownMultiplier *= Math.Max(0.25f, 1f - value); break;
                    case "accuracy": set.AccuracyAdd += value; break;
                    case "armor": set.ArmorAdd += value; break;
                    case "shield": set.ShieldAdd += value; break;
                }
            }
            return bonus;
        }

        public CommandResult CanUpgradeNode(string nodeId, int skillPoints, out int cost, out string reason)
        {
            cost = 0;
            reason = null;
            var def = Find(nodeId);
            if (def == null)
            {
                reason = "未知技能节点: " + (nodeId ?? "(空)");
                return CommandResult.Fail("SKILL_NODE_UNKNOWN", reason);
            }
            if (!string.IsNullOrEmpty(def.ParentId) && LevelOf(def.ParentId) <= 0)
            {
                reason = "需要先点亮前置技能";
                return CommandResult.Fail("SKILL_NODE_LOCKED", reason);
            }
            int level = LevelOf(def.Id);
            if (level >= def.MaxLevel)
            {
                reason = "已达最高等级";
                return CommandResult.Fail("SKILL_NODE_MAX_LEVEL", reason);
            }
            if (def.Costs == null || level >= def.Costs.Length)
            {
                reason = "缺少下一级成本配置";
                return CommandResult.Fail("SKILL_COST_INVALID", reason);
            }
            cost = def.Costs[level];
            if (skillPoints < cost)
            {
                reason = "技能点不足（需要 " + cost + "）";
                return CommandResult.Fail("SKILL_POINTS_INSUFFICIENT", reason);
            }
            return CommandResult.Ok();
        }

        public CommandResult ApplyUpgradeNode(string nodeId, out int cost)
        {
            string reason;
            var check = CanUpgradeNode(nodeId, int.MaxValue, out cost, out reason);
            if (!check.Success) return check;
            _levels[nodeId] = LevelOf(nodeId) + 1;
            return CommandResult.Ok();
        }

        public object CaptureState() => new Dictionary<string, int>(_levels, StringComparer.Ordinal);

        public void RestoreState(object state)
        {
            var snapshot = state as Dictionary<string, int>;
            _levels.Clear();
            if (snapshot == null) return;
            foreach (var pair in snapshot) _levels[pair.Key] = pair.Value;
        }

        private SkillNodeDefinition Find(string nodeId)
        {
            if (string.IsNullOrEmpty(nodeId)) return null;
            foreach (var def in _definition.Nodes)
                if (def != null && def.Id == nodeId) return def;
            return null;
        }

        private int LevelOf(string nodeId)
        {
            int value;
            return !string.IsNullOrEmpty(nodeId) && _levels.TryGetValue(nodeId, out value) ? value : 0;
        }

        private static string EffectText(SkillNodeDefinition def, int level)
        {
            bool singleUse = def.MaxLevel <= 1;
            string suffix = singleUse ? "" : " / 级";
            string percent = (def.PercentPerLevel * 100f).ToString("0.#") + "%";
            string scope = def.Scope == SkillScope.Escort ? "护航舰"
                : def.Scope == SkillScope.Flagship ? "主舰" : "全舰队";
            string role = def.TargetRole == SkillTargetRole.Main ? "主炮"
                : def.TargetRole == SkillTargetRole.Secondary ? "副炮" : "";
            if (def.Effect == "escortStorage")
                return scope + "仓储 +" + def.AmountPerLevel + " 艘" + suffix;
            switch (def.Effect)
            {
                case "damage": return scope + role + "伤害 +" + percent + suffix;
                case "reload": return scope + "装填 -" + percent + suffix;
                case "range": return scope + "射程 +" + percent + suffix;
                case "hull": return scope + "血量 +" + percent + suffix;
                case "speed": return scope + "速度 +" + percent + suffix;
                case "cooldown": return scope + "技能冷却 -" + percent + suffix;
                case "accuracy": return scope + "精度 +" + def.PercentPerLevel.ToString("0.00") + suffix;
                case "armor": return scope + "装甲减伤 +" + percent + suffix;
                case "shield": return scope + "护盾减伤 +" + percent + suffix;
                default: return def.Description ?? string.Empty;
            }
        }
    }
}
