// 剧情契约：只接收精选事实，输出待执行效果；不直接修改经济或关系。
using System;
using System.Collections.Generic;
using StarPawn.Foundation;

namespace StarPawn.Narrative.Contracts
{
    /// <summary>剧情可见事实。字段由应用层显式挑选，禁止把全局状态整个塞进来。</summary>
    public sealed class NarrativeFacts
    {
        public EntityId CurrentSystemId;
        public string RankId;
        public int Credits;
        public int Alloy;
        public int Merit;
        public string ActiveMissionId;
        public bool[] MissionCompleted;
        public BattleSummary[] SubmittedBattles;
        /// <summary>本次结算刚完成的战斗。战斗节点据此选择胜负分支；未结算时为 null。</summary>
        public BattleSummary LastCompletedBattle;
    }

    public sealed class BattleSummary
    {
        public EntityId BattleId;
        public bool Victory;
        public int DestroyedCount;
    }

    public readonly struct StoryChoiceId
    {
        private readonly string _value;
        public StoryChoiceId(string value) { _value = value; }
        public override string ToString() => _value ?? string.Empty;
    }

    /// <summary>剧情请求的效果。应用层交给对应模块校验执行，剧情无权自己改。</summary>
    public sealed class StoryEffect
    {
        // "GrantMerit" / "GrantResource" / "AdjustRelation" / "IncrementCounter"
        public string Kind;
        public string TargetId;
        public int Amount;
        /// <summary>GrantResource 的资源类别，如 "Credits" / "Alloy"；为空时按 Credits 处理。</summary>
        public string ResourceKind;
        /// <summary>AdjustRelation 的关系类别，如 "Loyalty" / "Suspicion"。</summary>
        public string RelationKind;
    }

    public sealed class StoryView
    {
        public string NodeId;
        /// <summary>dialogue / battle / ending。</summary>
        public string Kind;
        public string Chapter;
        public string Speaker;
        public string Text;
        public StoryBattleView Battle;
        public StoryChoiceView[] Choices;
        public StoryCounterView[] Counters;
        public bool IsEnding => Kind == "ending";
    }

    public sealed class StoryBattleView
    {
        public string MissionId;
        /// <summary>可选：指定战斗关卡（content/battles），为空时沿用旧默认战斗启动。</summary>
        public string ScenarioId;
        public string OnVictory;
        public string OnDefeat;
        /// <summary>本场战斗最多可携带的出战舰船数与主舰数。</summary>
        public int MaxAllyShips;
        public int MaxAllyFlagships;
    }

    public sealed class StoryChoiceView
    {
        public StoryChoiceId Id;
        public string Text;
        public string RequirementHint;
        /// <summary>条件不满足时仍显示，但 UI 置灰；提交由运行时再次校验。</summary>
        public bool Available = true;
        /// <summary>星图任务入口：不写入已用选项，允许重复接取。</summary>
        public bool Repeatable;
    }

    public sealed class StoryCounterView
    {
        public string Id;
        public int Value;
    }

    public sealed class NarrativeUpdate
    {
        public bool HasNewNode;
        public StoryView View;
        public StoryEffect[] RequestedEffects;
    }

    public sealed class StoryDecision
    {
        public bool IsLegal;
        public string DenyReason;
        public StoryEffect[] RequestedEffects;
    }

    /// <summary>
    /// 剧情选择生命周期。Choose 只生成决策不改节点；
    /// CommitChoice 由应用层在效果全部执行成功后调用，才真正推进节点并记录已用选项。
    /// </summary>
    public interface INarrativeRuntime
    {
        /// <summary>
        /// 按事实推进剧情。必须返回 CommandResult：结算工作流把它纳入同一事务，
        /// 剧情推进失败时资源、军功、关系的写入要能一起回滚。
        /// </summary>
        CommandResult Evaluate(NarrativeFacts facts, out NarrativeUpdate update);
        StoryView ReadCurrentView();
        StoryDecision Choose(StoryChoiceId choiceId, NarrativeFacts facts);
        CommandResult CommitChoice(StoryChoiceId choiceId);
    }

    // ---- 内容定义：Infrastructure 解析 JSON 后交给 Domain，Domain 不依赖文件与 JSON ----

    /// <summary>章节定义。节点键即节点 ID，入口由 startNode 指定。</summary>
    public sealed class StoryDefinition
    {
        public string Id;
        public string StartNodeId;
        public Dictionary<string, int> InitialCounters = new Dictionary<string, int>();
        public Dictionary<string, StoryNodeDefinition> Nodes = new Dictionary<string, StoryNodeDefinition>();
    }

    public sealed class StoryNodeDefinition
    {
        public string Id;
        public string Kind;
        public string Chapter;
        public string Speaker;
        public string Text;
        public StoryChoiceDefinition[] Choices = new StoryChoiceDefinition[0];
        public StoryBattleDefinition Battle;
    }

    public sealed class StoryChoiceDefinition
    {
        public string Id;
        public string Text;
        public string Hint;
        public string Next;
        public StoryConditionDefinition Condition;
        public StoryEffect[] Effects = new StoryEffect[0];
        /// <summary>仅改剧情占位计数器的效果，不进入应用层经济/关系事务。</summary>
        public StoryEffect[] CounterEffects = new StoryEffect[0];
        /// <summary>星图任务入口：完成一次后仍可再次选择。</summary>
        public bool Repeatable;
    }

    public sealed class StoryBattleDefinition
    {
        public string MissionId;
        /// <summary>可选：指定战斗关卡 ID（scenario.*）；未配置时沿用旧默认战斗启动。</summary>
        public string ScenarioId;
        public string OnVictory;
        public string OnDefeat;
        /// <summary>每场战斗数据必须声明最多可携带舰船数；0 表示未配置（仅兼容旧内存定义）。</summary>
        public int MaxAllyShips;
        /// <summary>最多可携带主舰数；0 表示不单独限制。</summary>
        public int MaxAllyFlagships;
        public StoryEffect[] OnVictoryEffects = new StoryEffect[0];
        public StoryEffect[] OnDefeatEffects = new StoryEffect[0];
    }

    /// <summary>
    /// 条件支持三种写法：命名条件、单条计数比较、all 数组组合。
    /// 计数取自剧情占位计数器或精选事实（merit/credits/alloy/胜败场数）。
    /// </summary>
    public sealed class StoryConditionDefinition
    {
        public string Id;
        public string Counter;
        public string Op = ">=";
        public int Value;
        public StoryConditionDefinition[] All;
    }

    /// <summary>内容源由 Bootstrap 注入。应用层与运行时都不知道 JSON 从哪来。</summary>
    public interface IStoryDefinitionSource
    {
        StoryDefinition Get();
    }
}
