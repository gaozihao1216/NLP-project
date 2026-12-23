// 敌军持续增援运行期状态：随机源与下一艘增援的等待时刻。
// 仅在关卡启用 EnemyReinforcementRule 且规则有效时创建。

using StarPawn.Foundation;

namespace StarPawn.Combat.Domain
{
    public sealed class EnemyReinforcementState
    {
        /// <summary>已生成的增援总数。</summary>
        public int SpawnedCount;
        /// <summary>下一次允许生成的仿真时刻；小于 0 表示当前没有排程。</summary>
        public float PendingSpawnAtSeconds = -1f;
        /// <summary>独立随机源：不让增援抽签扰动武器散布序列。</summary>
        public DeterministicRandom Rng;
    }
}
