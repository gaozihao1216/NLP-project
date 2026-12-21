// 资源采集契约：矿洞采集会话与合金产出。
// 采集服务只记录会话次数与单块矿石产出，真正入账由 CampaignFacade 调 Economy.Grant 完成。
using StarPawn.Foundation;

namespace StarPawn.Economy.Contracts
{
    public sealed class ResourceCollectionView
    {
        /// <summary>洞内每挖掉一块矿石折算的合金数量。</summary>
        public int AlloyPerOre;
        /// <summary>本战略周期还可以开启的矿洞采集次数。</summary>
        public int RemainingSessions;
        public int MaxSessionsPerCycle;
        /// <summary>是否还能开启一次新的矿洞采集。</summary>
        public bool CanCollect;
        /// <summary>当前是否正处在一次矿洞采集会话中。</summary>
        public bool InSession;
        public string Hint;
    }

    /// <summary>
    /// 采集服务。每个战略周期（一次战斗结算）可开启一次矿洞采集；
    /// 会话期间每块矿石都产出合金，不设单周期矿石数量上限。
    /// </summary>
    public interface ICollectionService : IStateCheckpoint
    {
        ResourceCollectionView Read();
        CommandResult CanCollect(out string reason);
        CommandResult StartSession();
        CommandResult CompleteOre(out int alloy);
        CommandResult EndSession();
        void ResetSessions();
    }
}
