// 装备升级的内存实现。只记录「哪艘船的哪个维度几级」，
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
                var rows = new List<UpgradeLevelView>();
                if (_definition.Dimensions != null)
                {
                    foreach (var dim in _definition.Dimensions)
                    {
                        if (dim == null) continue;
                        int level = LevelOf(ship.ShipId, dim.Id);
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
                            Level = level,
                            MaxLevel = dim.MaxLevel,
                            PercentPerLevel = dim.PercentPerLevel,
                            NextCost = next,
                            CanUpgrade = can,
                            Reason = reason
                        });
                    }
                }
                ships.Add(new ShipUpgradeView
                {
                    ShipId = ship.ShipId,
                    ShipName = ship.Name,
                    DefinitionId = ship.DefinitionId.ToString(),
                    Upgrades = rows.ToArray()
                });
            }
            view.Ships = ships.ToArray();
            return view;
        }

        public UpgradeLevelView[] ReadLevels(EntityId shipId)
        {
            if (_definition.Dimensions == null) return new UpgradeLevelView[0];
            var rows = new List<UpgradeLevelView>();
            foreach (var dim in _definition.Dimensions)
            {
                if (dim == null) continue;
                rows.Add(new UpgradeLevelView
                {
                    DimensionId = dim.Id,
                    Name = dim.Name,
                    Description = dim.Description,
                    Level = LevelOf(shipId, dim.Id),
                    MaxLevel = dim.MaxLevel,
                    PercentPerLevel = dim.PercentPerLevel
                });
            }
            return rows.ToArray();
        }

        public CommandResult CanUpgrade(EntityId shipId, string dimensionId, out UpgradeCost cost, out string reason)
        {
            cost = null;
            reason = null;
            var dim = FindDimension(dimensionId);
            if (dim == null)
            {
                reason = "未知升级维度: " + (dimensionId ?? "(空)");
                return CommandResult.Fail("UPGRADE_DIMENSION_UNKNOWN", reason);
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

        public CommandResult ApplyUpgrade(EntityId shipId, string dimensionId, out UpgradeCost cost)
        {
            string reason;
            var check = CanUpgrade(shipId, dimensionId, out cost, out reason);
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
}
