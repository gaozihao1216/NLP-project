// 护航任务运行时状态：固定航线、目标舰以及沿航线的进度。
// 由 ConvoySystem 在每个固定步更新，快照层只读。

using StarPawn.Combat.Contracts;
using StarPawn.Foundation;

namespace StarPawn.Combat.Domain
{
    public sealed class ConvoyState
    {
        public EntityId TargetId;
        public BattleRoute Route;
        public Vec3 StartKm;
        public Vec3 DestinationKm;
        public float TotalDistanceKm;
        public float Progress01;
        public int NextWaypointIndex;
        public float DistanceToDestinationKm;
        public bool Arrived;
        public bool EmittedArrival;
        public bool EmittedLoss;
    }
}
