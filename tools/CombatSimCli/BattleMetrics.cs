// 数值对照的可复跑记录。只吃结构化事件与快照，不解析 BattleEvent.Detail 文案；
// 没发生的时刻写「未发生」，让 hold / flank 两行能直接并排对照。

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using StarPawn.Combat.Contracts;
using StarPawn.Foundation;

namespace StarPawn.CombatBalance
{
    public sealed class BattleMetrics
    {
        private const string NotHappened = "未发生";

        private readonly HashSet<string> _allyIds = new HashSet<string>(StringComparer.Ordinal);
        private float _lastProgressSeconds;
        private float _longestQuietSeconds;

        public string Strategy { get; }
        public string ScenarioId { get; }
        public int Seed { get; }

        public string FirstDetection = NotHappened;
        public string FirstLockable = NotHappened;
        public string FirstNavAccepted = NotHappened;
        public string FirstAllyFire = NotHappened;
        public string FirstEnemyFire = NotHappened;
        public string FirstAllyHit = NotHappened;
        public string FirstEnemyHit = NotHappened;
        public string FirstEnemyDestroyed = NotHappened;
        public string FirstAllyLost = NotHappened;
        public string FirstNavTargetId = NotHappened;
        public string EndSeconds = NotHappened;
        public string EndReason = NotHappened;
        public float LongestQuietSeconds => _longestQuietSeconds;

        public BattleMetrics(string strategy, BattleStartSpec spec)
        {
            Strategy = strategy;
            ScenarioId = spec.ScenarioId ?? "(sandbox)";
            Seed = spec.RandomSeed;
            foreach (var e in spec.Allies) _allyIds.Add(e.ShipId.ToString());
        }

        private static string Stamp(float seconds) => seconds.ToString("0.00", CultureInfo.InvariantCulture);
        private void Mark(ref string slot, float seconds) { if (slot == NotHappened) slot = Stamp(seconds); }

        /// <summary>每 tick 调一次：从玩家接触判断首次发现/首次可锁，并推进无进展区间。</summary>
        public void OnTick(BattleSnapshot snap, int navSquad = -1)
        {
            if (snap == null) return;
            float now = snap.Clock.Seconds;
            if (snap.PlayerContacts != null)
                foreach (var c in snap.PlayerContacts)
                {
                    if (c.Visibility != VisibilityState.Detected) continue;
                    Mark(ref FirstDetection, now);
                    if (c.FireControlAvailable) Mark(ref FirstLockable, now);
                }
            float quiet = now - _lastProgressSeconds;
            if (quiet > _longestQuietSeconds) _longestQuietSeconds = quiet;
        }

        /// <summary>提交导航命令后调用：记录它是否被接受（拒绝也是信息）。</summary>
        public void OnNavSubmitted(CommandResult result, float now, string targetId)
        {
            if (result.Success)
            {
                Mark(ref FirstNavAccepted, now);
                if (FirstNavTargetId == NotHappened) FirstNavTargetId = targetId ?? NotHappened;
            }
            AdvanceProgress(now);
        }

        /// <summary>每 tick 的 DrainEvents 结果直接喂进来，用 Kind/SourceId/TargetId，不读 Detail。</summary>
        public void OnEvents(BattleEvent[] events)
        {
            if (events == null) return;
            foreach (var e in events)
            {
                float now = e.At.Seconds;
                bool progress = false;
                switch (e.Kind)
                {
                    case "ContactDetected": Mark(ref FirstDetection, now); progress = true; break;
                    case "Locked":
                    case "NavStarted": progress = true; break;
                    case "Fire":
                        if (_allyIds.Contains(e.SourceId.ToString())) Mark(ref FirstAllyFire, now);
                        else Mark(ref FirstEnemyFire, now);
                        progress = true; break;
                    case "Hit":
                        if (_allyIds.Contains(e.SourceId.ToString())) Mark(ref FirstAllyHit, now);
                        else Mark(ref FirstEnemyHit, now);
                        progress = true; break;
                    case "Destroyed":
                        if (_allyIds.Contains(e.TargetId.ToString())) Mark(ref FirstAllyLost, now);
                        else Mark(ref FirstEnemyDestroyed, now);
                        progress = true; break;
                }
                if (progress) AdvanceProgress(now);
            }
        }

        private void AdvanceProgress(float now)
        {
            float quiet = now - _lastProgressSeconds;
            if (quiet > _longestQuietSeconds) _longestQuietSeconds = quiet;
            _lastProgressSeconds = now;
        }

        /// <summary>结算时记录用时与胜负；打满时长用 result.ElapsedSeconds 体现。</summary>
        public void Finish(BattleResult result)
        {
            if (result == null) return;
            EndSeconds = Stamp(result.ElapsedSeconds);
            EndReason = result.Victory ? "胜利" : "失败";
            AdvanceProgress(result.ElapsedSeconds);
        }

        public string ToLine()
        {
            var sb = new StringBuilder();
            sb.Append("strategy=").Append(Strategy)
              .Append("\tscenario=").Append(ScenarioId)
              .Append("\tseed=").Append(Seed.ToString(CultureInfo.InvariantCulture))
              .Append("\tdetected=").Append(FirstDetection)
              .Append("\tlockable=").Append(FirstLockable)
              .Append("\tnavAccepted=").Append(FirstNavAccepted)
              .Append("\tallyFire=").Append(FirstAllyFire)
              .Append("\tenemyFire=").Append(FirstEnemyFire)
              .Append("\tallyHit=").Append(FirstAllyHit)
              .Append("\tenemyHit=").Append(FirstEnemyHit)
              .Append("\tenemyDestroyed=").Append(FirstEnemyDestroyed)
              .Append("\tallyLost=").Append(FirstAllyLost)
              .Append("\tlongestQuiet=").Append(Stamp(_longestQuietSeconds))
              .Append("\tend=").Append(EndSeconds)
              .Append("\tresult=").Append(EndReason);
            return sb.ToString();
        }

        public static string Header =>
            "strategy\tscenario\tseed\tdetected\tlockable\tnavAccepted\tallyFire\tenemyFire\tallyHit\tenemyHit\tenemyDestroyed\tallyLost\tlongestQuiet\tend\tresult";

        /// <summary>追加一行到统计文件；文件为空时补表头，便于 diff 与脚本解析。</summary>
        public void AppendTo(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            string dir = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            bool needsHeader = !File.Exists(path) || new FileInfo(path).Length == 0;
            using (var w = new StreamWriter(path, append: true, new UTF8Encoding(false)))
            {
                if (needsHeader) w.WriteLine(Header);
                w.WriteLine(ToLine());
            }
        }
    }
}