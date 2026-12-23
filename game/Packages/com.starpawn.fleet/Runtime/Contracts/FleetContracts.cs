// 舰队契约：维护持久舰船身份与编成，不碰战场逐帧血量与 3D 对象。
using System;
using System.Collections.Generic;
using StarPawn.Foundation;

namespace StarPawn.Fleet.Contracts
{
    /// <summary>舰队与仓库的全局规则常量。</summary>
    public static class FleetRules
    {
        /// <summary>仓库中默认可存储的护航舰数量上限；技能树的护航仓储在此基础上一级 +5。</summary>
        public const int BaseEscortStorageCapacity = 20;
        /// <summary>舰队编成上限，与战斗层的分队编号 0..3 对齐。</summary>
        public const int MaxSquads = 4;
        // 保留舰册身份和维修资格，但未编入任何出战分队。
        public const int EscortReserve = -1;
    }

    /// <summary>战备状态。决定能否出战，与战场内 IsAlive 是两套概念。</summary>
    public enum ShipReadiness { Ready, Damaged, InRepair, Destroyed }

    /// <summary>玩家拥有的舰船长期状态。与 ShipDefinition、CombatShipState、ShipView 分离。</summary>
    public sealed class OwnedShipState
    {
        public EntityId ShipId;
        public ContentId DefinitionId;
        public string Name;
        public float HullIntegrity01;
        public bool IsInFleet;
        public SquadRole AssignedRole;
        public int SquadIndex;
        public ShipReadiness Readiness;
    }

    public enum SquadRole { Flagship, Escort, Scout, Carrier }

    /// <summary>护航舰相对主舰的槽位偏移，主舰局部坐标：X 右、Y 上、Z 前。</summary>
    public readonly struct FleetSlotOffset
    {
        public readonly float X;
        public readonly float Y;
        public readonly float Z;

        public FleetSlotOffset(float x, float y, float z)
        {
            X = x; Y = y; Z = z;
        }

        public override string ToString() => "(" + X.ToString("0.###") + ", " +
            Y.ToString("0.###") + ", " + Z.ToString("0.###") + ")";
    }

    /// <summary>组内微调，或整组搬家到新的纵向站位。</summary>
    public enum EscortMoveKind { IntraGroup, GroupRelocation }

    /// <summary>一次击沉后某艘护航舰的槽位变化。</summary>
    public readonly struct EscortMove
    {
        public readonly EntityId EscortId;
        public readonly FleetSlotOffset From;
        public readonly FleetSlotOffset To;
        public readonly EscortMoveKind Kind;
        public readonly int GroupIndex;

        public EscortMove(EntityId escortId, FleetSlotOffset from, FleetSlotOffset to,
            EscortMoveKind kind, int groupIndex)
        {
            EscortId = escortId; From = from; To = to; Kind = kind; GroupIndex = groupIndex;
        }
    }

    /// <summary>RemoveEscort 的结果：只列出真正发生位移的护航舰。</summary>
    public sealed class EscortReassignment
    {
        public bool Success;
        public Error Error;
        public EscortMove[] Moves;

        public static EscortReassignment Failed(string code, string message)
        {
            return new EscortReassignment
            {
                Success = false, Error = new Error(code, message), Moves = new EscortMove[0]
            };
        }

        public static EscortReassignment Completed(EscortMove[] moves)
        {
            return new EscortReassignment { Success = true, Error = Error.None, Moves = moves };
        }
    }

    /// <summary>
    /// 护航舰分组：组身份固定，不随人数重新排序。组内成员保存当前槽位，
    /// 减员时只在本组圆环上做总角位移最小的重新均分。
    /// </summary>
    public sealed class EscortGroup
    {
        private sealed class Member
        {
            public EntityId Id;
            public FleetSlotOffset Offset;
        }

        private readonly List<Member> _members = new List<Member>();

        /// <summary>1/2/3，组身份固定。</summary>
        public int Index;
        /// <summary>本组在主舰主轴上的纵向站位。</summary>
        public float StationZ;

        private EscortGroup() { }

        public EscortGroup(int index, IEnumerable<EntityId> ids, float stationZ, float radius)
        {
            Index = index;
            StationZ = stationZ;
            var list = new List<EntityId>(ids);
            for (int i = 0; i < list.Count; i++)
            {
                double angle = list.Count == 1 ? 0.0 : 2.0 * Math.PI * i / list.Count;
                _members.Add(new Member
                {
                    Id = list[i],
                    Offset = new FleetSlotOffset((float)(Math.Cos(angle) * radius),
                        (float)(Math.Sin(angle) * radius), stationZ)
                });
            }
        }

        public int Count => _members.Count;

        public bool Contains(EntityId id) => _members.Exists(m => m.Id == id);

        public bool TryGetOffset(EntityId id, out FleetSlotOffset offset)
        {
            for (int i = 0; i < _members.Count; i++)
                if (_members[i].Id == id) { offset = _members[i].Offset; return true; }
            offset = default(FleetSlotOffset);
            return false;
        }

        public EntityId[] MemberIds()
        {
            var ids = new EntityId[_members.Count];
            for (int i = 0; i < _members.Count; i++) ids[i] = _members[i].Id;
            return ids;
        }

        public void SetOffset(EntityId id, FleetSlotOffset offset)
        {
            for (int i = 0; i < _members.Count; i++)
                if (_members[i].Id == id) { _members[i].Offset = offset; return; }
        }

        /// <summary>整组搬到新站位：横向角度不变，只改 Z。</summary>
        public void SetStation(float z)
        {
            StationZ = z;
            for (int i = 0; i < _members.Count; i++)
                _members[i].Offset = new FleetSlotOffset(_members[i].Offset.X, _members[i].Offset.Y, z);
        }

        public bool Remove(EntityId id)
        {
            int at = _members.FindIndex(m => m.Id == id);
            if (at < 0) return false;
            _members.RemoveAt(at);
            return true;
        }

        /// <summary>改变本组环绕半径，角度与纵向站位不变；只列出真正移动的成员。</summary>
        public EscortMove[] RescaleRadius(float radius)
        {
            var moves = new List<EscortMove>();
            for (int i = 0; i < _members.Count; i++)
            {
                FleetSlotOffset from = _members[i].Offset;
                float xy = (float)Math.Sqrt(from.X * from.X + from.Y * from.Y);
                // 单舰在正后方时 XY 为零，保持零 XY、只改纵向距离。
                float x = xy > 1e-4f ? from.X / xy * radius : 0f;
                float y = xy > 1e-4f ? from.Y / xy * radius : 0f;
                float z = xy > 1e-4f ? from.Z : (from.Z < 0f ? -radius : from.Z);
                var to = new FleetSlotOffset(x, y, z);
                if (Math.Abs(to.X - from.X) > 1e-5f || Math.Abs(to.Y - from.Y) > 1e-5f ||
                    Math.Abs(to.Z - from.Z) > 1e-5f)
                {
                    moves.Add(new EscortMove(_members[i].Id, from, to, EscortMoveKind.IntraGroup, Index));
                    _members[i].Offset = to;
                }
            }
            return moves.ToArray();
        }

        /// <summary>
        /// 组内重新均分：在 k 个候选相位里选总角位移最小的一种，避免无故转半圈。
        /// 只有真正移动了的成员才进入计划。
        /// </summary>
        public EscortMove[] RebalanceAngles(float radius)
        {
            int k = _members.Count;
            if (k == 0) return new EscortMove[0];
            var current = new double[k];
            for (int i = 0; i < k; i++)
                current[i] = Math.Atan2(_members[i].Offset.Y, _members[i].Offset.X);

            double bestPhase = 0.0, bestCost = double.MaxValue;
            for (int candidate = 0; candidate < k; candidate++)
            {
                double phase = current[candidate] - 2.0 * Math.PI * candidate / k;
                double cost = 0.0;
                for (int i = 0; i < k; i++)
                    cost += Math.Abs(WrapAngle(phase + 2.0 * Math.PI * i / k - current[i]));
                if (cost < bestCost) { bestCost = cost; bestPhase = phase; }
            }

            var moves = new List<EscortMove>();
            for (int i = 0; i < k; i++)
            {
                FleetSlotOffset from = _members[i].Offset;
                double angle = bestPhase + 2.0 * Math.PI * i / k;
                var to = new FleetSlotOffset((float)(Math.Cos(angle) * radius),
                    (float)(Math.Sin(angle) * radius), StationZ);
                if (Math.Abs(to.X - from.X) > 1e-5f || Math.Abs(to.Y - from.Y) > 1e-5f ||
                    Math.Abs(to.Z - from.Z) > 1e-5f)
                {
                    moves.Add(new EscortMove(_members[i].Id, from, to, EscortMoveKind.IntraGroup, Index));
                    _members[i].Offset = to;
                }
            }
            return moves.ToArray();
        }

        public EscortGroup Clone()
        {
            var copy = new EscortGroup { Index = Index, StationZ = StationZ };
            for (int i = 0; i < _members.Count; i++)
                copy._members.Add(new Member { Id = _members[i].Id, Offset = _members[i].Offset });
            return copy;
        }

        private static double WrapAngle(double a)
        {
            while (a > Math.PI) a -= 2.0 * Math.PI;
            while (a < -Math.PI) a += 2.0 * Math.PI;
            return a;
        }
    }

    /// <summary>
    /// 舰队：把主舰与护航舰绑成一个可操作整体。操作对象是舰队，不是单艘主舰；
    /// 护航舰损失只减少护航舰数量，主舰损失则终结整支舰队。
    /// </summary>
    public sealed class Fleet
    {
        /// <summary>护航舰数量上限。排布最多分 3 组，每组最多 5 艘。</summary>
        public const int MaxEscortCount = 15;

        /// <summary>护航距离三档：紧凑 / 正常 / 远离（km）。</summary>
        public static readonly float[] EscortDistancePresets = { 2.5f, 5f, 12f };

        private readonly List<EscortGroup> _groups = new List<EscortGroup>();

        public EntityId FleetId;
        public EntityId FlagshipId;
        /// <summary>护航舰环绕主舰推力轴（局部 +Z）的半径，km。</summary>
        public float EscortOrbitRadiusKm;
        /// <summary>主舰长轴长度，km。组的位置按它等分，默认与灰盒主舰模型一致。</summary>
        public float FlagshipAxisLengthKm;
        /// <summary>护航舰是否像副炮一样自动开火。</summary>
        public bool EscortAutoFireEnabled;
        /// <summary>主舰存活则舰队有效；主舰被摧毁后整支舰队终结。</summary>
        public bool IsActive;

        public Fleet(EntityId fleetId, EntityId flagshipId, IEnumerable<EntityId> escortIds = null,
            float escortOrbitRadiusKm = 5f, bool escortAutoFireEnabled = true,
            float flagshipAxisLengthKm = 8.1f)
        {
            FleetId = fleetId;
            FlagshipId = flagshipId;
            var ids = escortIds == null ? new List<EntityId>() : new List<EntityId>(escortIds);
            if (ids.Count > MaxEscortCount)
                throw new ArgumentOutOfRangeException(nameof(escortIds), "护航舰上限为 " + MaxEscortCount + " 艘");
            EscortOrbitRadiusKm = escortOrbitRadiusKm > 0f ? escortOrbitRadiusKm : 5f;
            FlagshipAxisLengthKm = flagshipAxisLengthKm > 0f ? flagshipAxisLengthKm : 8.1f;
            EscortAutoFireEnabled = escortAutoFireEnabled;
            IsActive = !flagshipId.IsEmpty;

            if (ids.Count == 0) return;
            if (ids.Count <= 2)
            {
                var group = new EscortGroup(1, ids, 0f, EscortOrbitRadiusKm);
                if (ids.Count == 1)
                    group.SetOffset(ids[0], new FleetSlotOffset(0f, 0f, -EscortOrbitRadiusKm));
                else
                {
                    group.SetOffset(ids[0], new FleetSlotOffset(-EscortOrbitRadiusKm, 0f, 0f));
                    group.SetOffset(ids[1], new FleetSlotOffset(EscortOrbitRadiusKm, 0f, 0f));
                }
                _groups.Add(group);
                return;
            }
            int[] sizes = BuildGroupSizes(ids.Count);
            int cursor = 0;
            for (int i = 0; i < sizes.Length; i++)
            {
                float z = StationFor(i, sizes.Length);
                var slice = ids.GetRange(cursor, sizes[i]);
                cursor += sizes[i];
                _groups.Add(new EscortGroup(i + 1, slice, z, EscortOrbitRadiusKm));
            }
        }

        private static int[] BuildGroupSizes(int n)
        {
            int groups = (n + 4) / 5;
            var sizes = new int[groups];
            int each = n / groups;
            int remainder = n % groups;
            for (int i = 0; i < groups; i++) sizes[i] = each + (i < remainder ? 1 : 0);
            return sizes;
        }

        private float StationFor(int groupIndex, int groupCount)
            => -FlagshipAxisLengthKm * 0.5f + (groupIndex + 1) * FlagshipAxisLengthKm / (groupCount + 1);

        /// <summary>当前护航舰数量，随击沉实时减少。</summary>
        public int EscortCount
        {
            get
            {
                int total = 0;
                for (int i = 0; i < _groups.Count; i++) total += _groups[i].Count;
                return total;
            }
        }

        /// <summary>组身份固定，不随人数重新排序；供表现层与调度使用。</summary>
        public IReadOnlyList<EscortGroup> Groups => _groups;

        /// <summary>初始分组口径：3–15 艘按 ceil(N/5) 分成最多 3 组，每组 3–5 艘且尽量均分。</summary>
        public int[] ComputeEscortGroupSizes()
        {
            int n = EscortCount;
            if (n == 0) return new int[0];
            if (n <= 2) return new[] { n };
            return BuildGroupSizes(n);
        }

        /// <summary>
        /// 当前槽位（主舰共动坐标系）。这里是调度后的实际站位，不重新按人数推导。
        /// </summary>
        public FleetSlotOffset[] ComputeEscortOffsets()
        {
            var result = new FleetSlotOffset[EscortCount];
            int index = 0;
            for (int g = 0; g < _groups.Count; g++)
            {
                var ids = _groups[g].MemberIds();
                for (int i = 0; i < ids.Length; i++)
                {
                    FleetSlotOffset offset;
                    if (_groups[g].TryGetOffset(ids[i], out offset)) result[index++] = offset;
                }
            }
            return result;
        }

        public bool TryGetEscortOffset(EntityId escortId, out FleetSlotOffset offset)
        {
            for (int i = 0; i < _groups.Count; i++)
                if (_groups[i].TryGetOffset(escortId, out offset)) return true;
            offset = default(FleetSlotOffset);
            return false;
        }

        /// <summary>
        /// 护航舰被击沉。没有组被打空时只做组内角度微调；有组被打空时，
        /// 剩余组整体搬到新的纵向站位，组内角度保持不变。
        /// </summary>
        public EscortReassignment RemoveEscort(EntityId escortId)
        {
            EscortGroup target = null;
            for (int i = 0; i < _groups.Count; i++)
                if (_groups[i].Contains(escortId)) { target = _groups[i]; break; }
            if (target == null)
                return EscortReassignment.Failed("ESCORT_NOT_FOUND", "该舰不在舰队护航序列中: " + escortId);

            var before = new Dictionary<EntityId, FleetSlotOffset>();
            for (int i = 0; i < _groups.Count; i++)
                foreach (var id in _groups[i].MemberIds())
                {
                    FleetSlotOffset offset;
                    if (_groups[i].TryGetOffset(id, out offset)) before[id] = offset;
                }

            target.Remove(escortId);
            if (target.Count > 0)
                return EscortReassignment.Completed(target.RebalanceAngles(EscortOrbitRadiusKm));

            _groups.Remove(target);
            for (int i = 0; i < _groups.Count; i++)
                _groups[i].SetStation(StationFor(i, _groups.Count));

            var moves = new List<EscortMove>();
            for (int i = 0; i < _groups.Count; i++)
            {
                var group = _groups[i];
                foreach (var id in group.MemberIds())
                {
                    FleetSlotOffset offset;
                    if (!group.TryGetOffset(id, out offset)) continue;
                    FleetSlotOffset oldOffset;
                    if (before.TryGetValue(id, out oldOffset) &&
                        Math.Abs(oldOffset.Z - offset.Z) > 1e-5f)
                        moves.Add(new EscortMove(id, oldOffset, offset, EscortMoveKind.GroupRelocation, group.Index));
                }
            }
            return EscortReassignment.Completed(moves.ToArray());
        }

        /// <summary>主舰被击沉：舰队终结，护航舰不再自动开火、不再接受舰队命令。</summary>
        public CommandResult DestroyFlagship()
        {
            IsActive = false;
            return CommandResult.Ok();
        }

        public CommandResult SetEscortAutoFire(bool enabled)
        {
            EscortAutoFireEnabled = enabled;
            return CommandResult.Ok();
        }

        /// <summary>
        /// 战斗中改护航距离。组的身份、数量与纵向站位不变，只缩放环绕半径；
        /// 返回的计划交给表现层做过渡，不重新分组。
        /// </summary>
        public EscortReassignment SetEscortDistance(float radiusKm)
        {
            if (float.IsNaN(radiusKm) || float.IsInfinity(radiusKm) || radiusKm <= 0f)
                return EscortReassignment.Failed("BAD_ESCORT_DISTANCE", "护航距离必须为正有限值");
            if (Math.Abs(radiusKm - EscortOrbitRadiusKm) <= 1e-4f)
                return EscortReassignment.Completed(new EscortMove[0]);

            EscortOrbitRadiusKm = radiusKm;
            var moves = new List<EscortMove>();
            for (int i = 0; i < _groups.Count; i++)
                moves.AddRange(_groups[i].RescaleRadius(radiusKm));
            return EscortReassignment.Completed(moves.ToArray());
        }

        /// <summary>该护航舰此刻是否应以副炮方式自动开火。</summary>
        public bool ShouldEscortAutoFire(EntityId escortId)
        {
            for (int i = 0; i < _groups.Count; i++)
                if (_groups[i].Contains(escortId)) return IsActive && EscortAutoFireEnabled;
            return false;
        }

        public bool IsLaunchable => IsActive && !FlagshipId.IsEmpty;

        public Fleet Clone()
        {
            var copy = new Fleet(FleetId, FlagshipId, null, EscortOrbitRadiusKm,
                EscortAutoFireEnabled, FlagshipAxisLengthKm) { IsActive = IsActive };
            for (int i = 0; i < _groups.Count; i++) copy._groups.Add(_groups[i].Clone());
            return copy;
        }
    }

    public sealed class FleetSnapshot
    {
        public OwnedShipState[] Ships;
        public EntityId[] Formation;
        /// <summary>舰队整体状态；由舰队服务维护，外部只读。</summary>
        public Fleet Fleet;
    }

    /// <summary>单舰维修视图：只读展示，费用与可修状态由应用层按当前资源算好。</summary>
    public sealed class ShipRepairView
    {
        public EntityId ShipId;
        public string Name;
        public string DefinitionId;
        public string ShipClass;
        public SquadRole AssignedRole;
        public int SquadIndex;
        public bool IsInFleet;
        public float HullIntegrity01;
        public ShipReadiness Readiness;
        public int MaxHull;
        public int CurrentHull;
        public int MissingHull;
        public int AlloyCost;
        public bool CanRepair;
        public string Reason;
    }

    /// <summary>战舰维修页视图：当前合金余额与全舰队舰船维修状态。</summary>
    public sealed class FleetRepairView
    {
        public int Alloy;
        public ShipRepairView[] Ships;
    }

    /// <summary>战后回写用的中性事实结构。Fleet 不引用 Combat 契约，由应用层映射。</summary>
    public sealed class ShipDamageReport
    {
        public EntityId ShipId;
        public bool IsLost;
        public float HullAfter01;
    }

    public interface IFleetService
    {
        FleetSnapshot Read();
        /// <summary>把新获得的舰船写入仓库；不改变经济账本，付款与容量校验由应用层在同一事务内完成。</summary>
        CommandResult AddShip(OwnedShipState ship);
        /// <summary>
        /// 把一艘舰编入指定舰队（0 起始编号）。主舰目标舰队已有主舰时两舰互换位置；
        /// 护航舰受每队护航上限限制。只改编成，不改变战备与伤害状态。
        /// </summary>
        CommandResult AssignSquad(EntityId shipId, int squadIndex);
        CommandResult ApplyFormation(Dictionary<EntityId, int> assignments);
        CommandResult SetRole(EntityId shipId, SquadRole role);
        CommandResult SetFormation(EntityId[] shipIds);
        /// <summary>
        /// 战后回写：击沉舰标记为 Destroyed 且退出舰队；幸存舰按 HullAfter01 更新，
        /// 低于阈值转 Damaged，仍可出战但继承损伤；维修完成由单独命令处理。
        /// </summary>
        CommandResult ApplyBattleDamage(ShipDamageReport[] reports);
        /// <summary>维修。把舰船恢复到 Ready，HullIntegrity01 回到 1。</summary>
        CommandResult Repair(EntityId shipId);
        /// <summary>查询某舰能否出战：在舰队中、非 Destroyed、HullIntegrity01 &gt; 0。</summary>
        bool IsLaunchable(EntityId shipId);
        /// <summary>开关护航舰自动开火（副炮行为）。</summary>
        CommandResult SetEscortAutoFire(bool enabled);
    }
}
