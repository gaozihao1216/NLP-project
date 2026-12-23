// 战场容器：唯一的状态所有者。
// 它只管持有与增删查，不含任何规则——规则全在 Systems/ 里。
// 这样系统之间不需要互相引用，也就没有「谁先改状态」的隐式依赖，
// 执行顺序只在 CombatRuntime.Step 一处固定，确定性才守得住。

using System.Collections.Generic;
using StarPawn.Combat.Contracts;
using StarPawn.Foundation;

namespace StarPawn.Combat.Domain
{
    public sealed class CombatWorld
    {
        public BattleStartSpec Spec;
        public SimClock Clock;
        /// <summary>
        /// 战斗随机源（武器散布等）。地形使用独立序列，消费顺序固定以保持可复现。
        /// 默认给一个 seed=0 的实例而不是留 null：手工构造世界（测试、灰盒探针）常常不走
        /// CombatRuntime.Initialize，只要有人开一枪就会在散布里 NRE。正式开战由 Initialize 按种子覆盖。
        /// </summary>
        public DeterministicRandom Rng = new DeterministicRandom(0);

        public readonly List<CombatShip> Ships = new List<CombatShip>();
        public readonly List<Projectile> Shells = new List<Projectile>();
        public readonly List<Obstacle> Rocks = new List<Obstacle>();
        /// <summary>热诱弹诱饵。它们是独立实体，不是舰船，不进入视野与战损。</summary>
        public readonly List<HeatFlareDecoy> HeatFlares = new List<HeatFlareDecoy>();
        /// <summary>
        /// 技能单位小队。过期 / 被击毁后保留记录只为 CD 判定和快照历史，Active=false。
        /// </summary>
        public readonly List<SkillUnitGroup> SkillGroups = new List<SkillUnitGroup>();
        /// <summary>玩家当前接管的技能单位；空表示玩家在操控常规分队主舰。</summary>
        public EntityId PlayerControlledSkillUnitId;

        /// <summary>玩家阵营视角下，每艘敌舰的共享接触记录。</summary>
        public readonly Dictionary<EntityId, VisibilityRecord> PlayerVisibility = new Dictionary<EntityId, VisibilityRecord>();
        /// <summary>敌方阵营视角下，每艘我方舰的共享接触记录。AI 暂不完全消费，但记录统一。</summary>
        public readonly Dictionary<EntityId, VisibilityRecord> EnemyVisibility = new Dictionary<EntityId, VisibilityRecord>();

        public BattlePhase Phase = BattlePhase.Running;
        /// <summary>护航/突破任务的航线与运输舰状态。非该类任务为 null。</summary>
        public ConvoyState Convoy;
        /// <summary>敌军持续增援状态；关卡未启用增援时为 null。</summary>
        public EnemyReinforcementState Reinforcement;
        public readonly List<BattleEvent> Events = new List<BattleEvent>();

        /// <summary>滚转姿态回平（可选层，默认关闭）。太空没有「上」，所以不默认开启。</summary>
        public bool RollLeveling;

        /// <summary>
        /// 转向损耗开关（默认开）：高速自转时护盾场不稳，DR 按 1 − 0.25×负荷 打折。
        /// 留成开关是因为灰盒要开/关各跑一次——不动玩家行为就该删掉这条规则。
        /// </summary>
        public bool TurnLossEnabled = true;

        private int _nextShellSerial;
        private int _nextObstacleSerial;
        private int _nextSkillGroupSerial;
        private int _nextHeatFlareSerial;
        private int _nextReinforcementSerial;

        public float Dt => Spec != null ? Spec.FixedStep : 0f;

        public string NextShellId() => "shell." + (_nextShellSerial++);
        public string NextObstacleId() => Spec.BattleId + ".rock." + (_nextObstacleSerial++);
        public string NextSkillGroupId() => Spec.BattleId + ".skill." + (_nextSkillGroupSerial++);
        public string NextHeatFlareId() => Spec.BattleId + ".flare." + (_nextHeatFlareSerial++);
        public string NextReinforcementId() => Spec.BattleId + ".reinforcement." + (_nextReinforcementSerial++);

        public CombatShip FindShip(EntityId id)
        {
            for (int i = 0; i < Ships.Count; i++)
                if (Ships[i].Id == id) return Ships[i];
            return null;
        }

        /// <summary>
        /// 记一条事件。shot 只为 Fire 事件准备：结构化载荷与 Detail 文案并行，
        /// 表现层读前者、副官提示读后者，两边不用互相猜。
        /// </summary>
        public void Emit(string kind, EntityId source, EntityId target, string detail, TurretShot shot = null, Vec3? hitPosition = null)
        {
            Events.Add(new BattleEvent
            {
                Kind = kind,
                SourceId = source,
                TargetId = target,
                At = Clock,
                Detail = detail,
                HitPosition = hitPosition,
                Shot = shot
            });
        }
    }
}
