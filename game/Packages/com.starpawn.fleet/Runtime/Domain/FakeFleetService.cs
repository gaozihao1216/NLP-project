using System;
using System.Collections.Generic;
using StarPawn.Fleet.Contracts;
using StarPawn.Foundation;
using FleetModel = StarPawn.Fleet.Contracts.Fleet;

namespace StarPawn.Fleet.Domain
{
    public sealed class FakeFleetService : IFleetService, IStateCheckpoint
    {
        private readonly List<OwnedShipState> _ships = new List<OwnedShipState>();
        private FleetModel _fleet;

        /// <summary>事务检查点：舰船列表与舰队整体状态一起回滚。</summary>
        private sealed class FleetCheckpoint
        {
            public List<OwnedShipState> Ships;
            public FleetModel Fleet;
        }

        public FakeFleetService(IEnumerable<OwnedShipState> ships)
        {
            _ships.AddRange(ships);
            RebuildFleet();
        }

        public FakeFleetService(bool demoSquads = false, int escortCount = 5)
        {
            _ships.Add(new OwnedShipState { ShipId = new EntityId("ship.flag.001"),
                DefinitionId = new ContentId("ship.g_cruiser"), Name = "唐龙座舰",
                HullIntegrity01 = 1f, IsInFleet = true,
                AssignedRole = SquadRole.Flagship, Readiness = ShipReadiness.Ready });
            _ships.Add(new OwnedShipState { ShipId = new EntityId("ship.esc.001"),
                DefinitionId = new ContentId("ship.d_destroyer"), Name = "护航舰",
                HullIntegrity01 = 1f, IsInFleet = true,
                AssignedRole = SquadRole.Escort, Readiness = ShipReadiness.Ready });
            if (demoSquads && (escortCount < 3 || escortCount > FleetModel.MaxEscortCount))
                throw new ArgumentOutOfRangeException(nameof(escortCount),
                    "护航舰数量须为 3–" + FleetModel.MaxEscortCount + " 艘");
            if (demoSquads)
            {
                for (int squad = 1; squad < 4; squad++)
                {
                    string flagshipDef = squad == 1 ? "ship.d_destroyer"
                        : squad == 2 ? "ship.a_patrol" : "ship.g_cruiser";
                    string flagshipName = squad == 1 ? "驱逐领舰·疾风"
                        : squad == 2 ? "巡逻指挥舰·哨兵" : "巡洋舰·镇岳";
                    _ships.Add(new OwnedShipState { ShipId = new EntityId("ship.flag.demo." + squad),
                        DefinitionId = new ContentId(flagshipDef), Name = flagshipName,
                        HullIntegrity01 = 1f, IsInFleet = true, SquadIndex = squad,
                        AssignedRole = SquadRole.Flagship, Readiness = ShipReadiness.Ready });
                    _ships.Add(new OwnedShipState { ShipId = new EntityId("ship.esc.demo." + squad),
                        DefinitionId = new ContentId("ship.d_destroyer"), Name = "分队副舰 " + (squad + 1),
                        HullIntegrity01 = 1f, IsInFleet = true, SquadIndex = squad,
                        AssignedRole = SquadRole.Escort, Readiness = ShipReadiness.Ready });
                }
                for (int squad = 0; squad < 4; squad++)
                    for (int escort = 1; escort < escortCount; escort++)
                        _ships.Add(new OwnedShipState
                        {
                            ShipId = new EntityId("ship.esc.ring." + squad + "." + escort),
                            DefinitionId = new ContentId("ship.d_destroyer"),
                            Name = "护航舰 " + (squad + 1) + "-" + (escort + 1),
                            HullIntegrity01 = 1f, IsInFleet = true, SquadIndex = squad,
                            AssignedRole = SquadRole.Escort, Readiness = ShipReadiness.Ready
                        });
            }
            RebuildFleet();
        }

        /// <summary>从当前在队舰船重建舰队：主舰 + 全部护航舰，位置排布交给 Fleet 自己算。</summary>
        private void RebuildFleet()
        {
            EntityId flagship = default(EntityId);
            var escorts = new List<EntityId>();
            foreach (var s in _ships)
            {
                if (!s.IsInFleet || s.Readiness == ShipReadiness.Destroyed || s.SquadIndex != 0) continue;
                if (s.AssignedRole == SquadRole.Flagship)
                {
                    if (flagship.IsEmpty) flagship = s.ShipId;
                }
                else escorts.Add(s.ShipId);
            }
            _fleet = new FleetModel(new EntityId("fleet.player.001"), flagship, escorts, 5f, true);
        }

        public FleetSnapshot Read()
        {
            // 深拷贝：元素对象也重建，外部改不动内部。
            var ships = new OwnedShipState[_ships.Count];
            for (int i = 0; i < _ships.Count; i++)
            {
                var s = _ships[i];
                ships[i] = new OwnedShipState
                {
                    ShipId = s.ShipId, DefinitionId = s.DefinitionId, Name = s.Name,
                    HullIntegrity01 = s.HullIntegrity01, IsInFleet = s.IsInFleet,
                    AssignedRole = s.AssignedRole, SquadIndex = s.SquadIndex, Readiness = s.Readiness
                };
            }
            var formation = new List<EntityId>();
            foreach (var s in _ships) if (s.IsInFleet && s.Readiness != ShipReadiness.Destroyed) formation.Add(s.ShipId);
            return new FleetSnapshot { Ships = ships, Formation = formation.ToArray(), Fleet = _fleet.Clone() };
        }

        public CommandResult SetRole(EntityId shipId, SquadRole role)
        {
            foreach (var s in _ships)
                if (s.ShipId == shipId) { s.AssignedRole = role; return CommandResult.Ok(); }
            return CommandResult.Fail("SHIP_NOT_FOUND", "舰船不存在");
        }

        public CommandResult SetFormation(EntityId[] shipIds)
        {
            if (shipIds == null) return CommandResult.Fail("INVALID_FORMATION", "编成不能为空");
            return CommandResult.Ok();
        }

        public CommandResult ApplyBattleDamage(ShipDamageReport[] reports)
        {
            if (reports == null) return CommandResult.Ok();
            foreach (var r in reports)
            {
                foreach (var s in _ships)
                {
                    if (s.ShipId != r.ShipId) continue;
                    if (r.IsLost)
                    {
                        s.HullIntegrity01 = 0f;
                        s.IsInFleet = false;
                        s.Readiness = ShipReadiness.Destroyed;
                        // 击沉传播：护航舰减少数量，主舰终结整支舰队。
                        if (s.ShipId == _fleet.FlagshipId) _fleet.DestroyFlagship();
                        else if (s.AssignedRole != SquadRole.Flagship) _fleet.RemoveEscort(s.ShipId);
                    }
                    else
                    {
                        s.HullIntegrity01 = Math.Max(0f, Math.Min(1f, r.HullAfter01));
                        s.Readiness = s.HullIntegrity01 >= 0.99f ? ShipReadiness.Ready : ShipReadiness.Damaged;
                    }
                    break;
                }
            }
            return CommandResult.Ok();
        }

        public CommandResult Repair(EntityId shipId)
        {
            foreach (var s in _ships)
            {
                if (s.ShipId != shipId) continue;
                if (s.Readiness == ShipReadiness.Destroyed)
                    return CommandResult.Fail("SHIP_DESTROYED", "已击沉舰船无法维修");
                s.HullIntegrity01 = 1f;
                s.Readiness = ShipReadiness.Ready;
                return CommandResult.Ok();
            }
            return CommandResult.Fail("SHIP_NOT_FOUND", "舰船不存在");
        }

        public bool IsLaunchable(EntityId shipId)
        {
            foreach (var s in _ships)
                if (s.ShipId == shipId)
                    return s.IsInFleet && s.Readiness != ShipReadiness.Destroyed && s.HullIntegrity01 > 0f;
            return false;
        }

        public CommandResult SetEscortAutoFire(bool enabled) => _fleet.SetEscortAutoFire(enabled);

        // 检查点：深拷贝，供应用层事务回滚。舰队整体状态与舰船列表一起保存。
        public object CaptureState()
        {
            var snap = new FleetCheckpoint { Fleet = _fleet.Clone() };
            snap.Ships = new List<OwnedShipState>();
            foreach (var s in _ships)
                snap.Ships.Add(new OwnedShipState
                {
                    ShipId = s.ShipId, DefinitionId = s.DefinitionId, Name = s.Name,
                    HullIntegrity01 = s.HullIntegrity01, IsInFleet = s.IsInFleet,
                    AssignedRole = s.AssignedRole, SquadIndex = s.SquadIndex, Readiness = s.Readiness
                });
            return snap;
        }

        public void RestoreState(object state)
        {
            var snap = state as FleetCheckpoint;
            if (snap == null) return;
            _ships.Clear();
            foreach (var s in snap.Ships) _ships.Add(s);
            _fleet = snap.Fleet.Clone();
        }
    }
}
