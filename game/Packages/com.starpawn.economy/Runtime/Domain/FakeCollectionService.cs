// 资源采集的内存实现：每战略周期（一次战斗结算）可开启一次矿洞采集，
// 会话内每块矿石都折算固定合金，能挖多少带出多少；次数由采集服务记账，合金由门面入账。
using StarPawn.Economy.Contracts;
using StarPawn.Foundation;

namespace StarPawn.Economy.Domain
{
    public sealed class FakeCollectionService : ICollectionService
    {
        private readonly int _maxSessions;
        private readonly int _alloyPerOre;
        private int _remaining;
        private bool _sessionActive;

        public FakeCollectionService(int maxSessions = 1, int alloyPerOre = 20)
        {
            _maxSessions = maxSessions < 1 ? 1 : maxSessions;
            _alloyPerOre = alloyPerOre < 1 ? 1 : alloyPerOre;
            _remaining = _maxSessions;
        }

        public ResourceCollectionView Read()
        {
            return new ResourceCollectionView
            {
                AlloyPerOre = _alloyPerOre,
                RemainingSessions = _remaining,
                MaxSessionsPerCycle = _maxSessions,
                CanCollect = _remaining > 0 && !_sessionActive,
                InSession = _sessionActive,
                Hint = _sessionActive
                    ? "矿洞采集中：洞内挖到的每块矿石都会折算合金。"
                    : _remaining > 0
                        ? "每场战斗结算后可进入矿洞采集一次，能挖多少带出多少。"
                        : "本周期矿洞次数已用完，完成一场战斗结算后重置。"
            };
        }

        public CommandResult CanCollect(out string reason)
        {
            if (_sessionActive)
            {
                reason = "矿洞采集正在进行中";
                return CommandResult.Fail("COLLECTION_SESSION_ACTIVE", reason);
            }
            if (_remaining > 0)
            {
                reason = null;
                return CommandResult.Ok();
            }
            reason = "本周期矿洞次数已用完";
            return CommandResult.Fail("COLLECTION_NO_RUNS", reason);
        }

        public CommandResult StartSession()
        {
            string reason;
            var check = CanCollect(out reason);
            if (!check.Success) return check;
            _remaining--;
            _sessionActive = true;
            return CommandResult.Ok();
        }

        public CommandResult CompleteOre(out int alloy)
        {
            alloy = 0;
            if (!_sessionActive)
                return CommandResult.Fail("COLLECTION_NO_SESSION", "当前不在矿洞采集中");
            alloy = _alloyPerOre;
            return CommandResult.Ok();
        }

        public CommandResult EndSession()
        {
            if (!_sessionActive)
                return CommandResult.Fail("COLLECTION_NO_SESSION", "当前没有进行中的矿洞采集");
            _sessionActive = false;
            return CommandResult.Ok();
        }

        public void ResetSessions()
        {
            _remaining = _maxSessions;
            _sessionActive = false;
        }

        public object CaptureState()
        {
            return new[] { _remaining, _sessionActive ? 1 : 0 };
        }

        public void RestoreState(object state)
        {
            if (state is int[] values && values.Length >= 2)
            {
                _remaining = values[0];
                _sessionActive = values[1] != 0;
            }
        }
    }
}
