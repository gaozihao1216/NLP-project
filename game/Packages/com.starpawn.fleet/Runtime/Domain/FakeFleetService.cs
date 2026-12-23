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
                else if (escorts.Count < FleetModel.MaxEscortCount) escorts.Add(s.ShipId);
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
            foreach (var s in _ships) if (s.IsInFleet && s.SquadIndex != FleetRules.EscortReserve && s.Readiness != ShipReadiness.Destroyed) formation.Add(s.ShipId);
            return new FleetSnapshot { Ships = ships, Formation = formation.ToArray(), Fleet = _fleet.Clone() };
        }

        public CommandResult SetRole(EntityId shipId, SquadRole role)
        {
            foreach (var s in _ships)
                if (s.ShipId == shipId) { s.AssignedRole = role; return CommandResult.Ok(); }
            return CommandResult.Fail("SHIP_NOT_FOUND", "舰船不存在");
        }

        /// <summary>
        /// 仓库入库：复制一份状态并重建当前舰队模型。容量与付款由应用层校验；
        /// 这里只拒绝空对象、空/重复编号，避免坏数据进入永久舰册。
        /// </summary>
        public CommandResult AddShip(OwnedShipState ship)
        {
            if (ship == null) return CommandResult.Fail("INVALID_SHIP", "舰船不能为空");
            if (ship.ShipId.IsEmpty) return CommandResult.Fail("INVALID_SHIP", "舰船编号不能为空");
            foreach (var existing in _ships)
                if (existing.ShipId == ship.ShipId)
                    return CommandResult.Fail("SHIP_ALREADY_OWNED", "舰船已存在: " + ship.ShipId);
            int squad = ship.SquadIndex;
            if (ship.AssignedRole != SquadRole.Flagship && _ships.FindAll(s => s.IsInFleet &&
                s.AssignedRole != SquadRole.Flagship && s.Readiness != ShipReadiness.Destroyed &&
                s.SquadIndex == squad).Count >= FleetModel.MaxEscortCount)
                squad = FleetRules.EscortReserve;
            _ships.Add(new OwnedShipState
            {
                ShipId = ship.ShipId,
                DefinitionId = ship.DefinitionId,
                Name = ship.Name,
                HullIntegrity01 = ship.HullIntegrity01,
                IsInFleet = ship.IsInFleet,
                AssignedRole = ship.AssignedRole,
                SquadIndex = squad,
                Readiness = ship.Readiness
            });
            RebuildFleet();
            return CommandResult.Ok();
        }

        /// <summary>
        /// 战前编成：把舰船调入指定舰队。主舰调往已有主舰的舰队时两舰互换，
        /// 这样 4 支舰队全满时也能调整旗舰归属；护航舰按每队 15 艘校验。
        /// </summary>
        // 先验证最终编成，再一次性写入。满编舰队也可以互换，不经过临时超员状态。
        public CommandResult ApplyFormation(Dictionary<EntityId, int> assignments)
        {
            if (assignments == null) return CommandResult.Fail("INVALID_FORMATION", "缺少舰队编成");
            int matched = 0;
            var flags = new bool[FleetRules.MaxSquads];
            var counts = new int[FleetRules.MaxSquads];
            foreach (var ship in _ships)
            {
                if (!ship.IsInFleet || ship.Readiness == ShipReadiness.Destroyed) continue;
                int squad = ship.SquadIndex;
                if (assignments.TryGetValue(ship.ShipId, out var requested))
                {
                    squad = requested;
                    matched++;
                }
                bool flag = ship.AssignedRole == SquadRole.Flagship;
                if (!flag && squad == FleetRules.EscortReserve) continue;
                if (squad < 0 || squad >= flags.Length) return CommandResult.Fail("BAD_SQUAD", "舰队编号无效");
                if (flag)
                {
                    if (flags[squad]) return CommandResult.Fail("FLAGSHIP_FULL", "每支舰队只能配置一艘主舰");
                    flags[squad] = true;
                }
                else if (++counts[squad] > FleetModel.MaxEscortCount)
                    return CommandResult.Fail("SQUAD_ESCORT_FULL", "护航舰数量超过分队上限");
            }
            if (matched != assignments.Count) return CommandResult.Fail("INVALID_SHIP", "舰册已变化，请重新编成");
            foreach (var ship in _ships)
                if (assignments.TryGetValue(ship.ShipId, out var destination)) ship.SquadIndex = destination;
            RebuildFleet();
            return CommandResult.Ok();
        }

        public CommandResult AssignSquad(EntityId shipId, int squadIndex)
        {
            if (squadIndex < 0 || squadIndex >= FleetRules.MaxSquads)
                return CommandResult.Fail("BAD_SQUAD",
                    "舰队编号必须为 1–" + FleetRules.MaxSquads);
            OwnedShipState target = null;
            foreach (var s in _ships)
                if (s != null && s.ShipId == shipId) { target = s; break; }
            if (target == null) return CommandResult.Fail("SHIP_NOT_FOUND", "舰船不存在");
            if (target.Readiness == ShipReadiness.Destroyed)
                return CommandResult.Fail("SHIP_DESTROYED", "已击毁舰船无法重新编队");
            if (!target.IsInFleet)
                return CommandResult.Fail("SHIP_NOT_IN_FLEET", "该舰不在可编成舰册中");
            if (target.SquadIndex == squadIndex) return CommandResult.Ok();

            if (target.AssignedRole == SquadRole.Flagship)
            {
                OwnedShipState occupant = null;
                foreach (var other in _ships)
                {
                    if (other == null || ReferenceEquals(other, target)) continue;
                    if (other.AssignedRole != SquadRole.Flagship || other.SquadIndex != squadIndex) continue;
                    if (!other.IsInFleet || other.Readiness == ShipReadiness.Destroyed) continue;
                    occupant = other;
                    break;
                }
                if (occupant != null) occupant.SquadIndex = target.SquadIndex;
                target.SquadIndex = squadIndex;
                RebuildFleet();
                return CommandResult.Ok();
            }

            int escortCount = 0;
            foreach (var other in _ships)
            {
                if (other == null || ReferenceEquals(other, target)) continue;
                if (other.SquadIndex != squadIndex) continue;
                if (other.AssignedRole == SquadRole.Flagship) continue;
                if (!other.IsInFleet || other.Readiness == ShipReadiness.Destroyed) continue;
                escortCount++;
            }
            if (escortCount >= FleetModel.MaxEscortCount)
                return CommandResult.Fail("SQUAD_ESCORT_FULL",
                    "舰队 " + (squadIndex + 1) + " 的护航舰已达上限 " + FleetModel.MaxEscortCount + " 艘");

            target.SquadIndex = squadIndex;
            RebuildFleet();
            return CommandResult.Ok();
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
