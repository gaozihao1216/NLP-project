using System;
using System.Collections.Generic;
using StarPawn.Foundation;
using StarPawn.Narrative.Contracts;

namespace StarPawn.Narrative.Domain
{
    /// <summary>
    /// 最小内置剧情：两个节点，供无 content/ 的测试与演示使用。
    /// 真正从 content/stories/ch1.json 驱动的实现见同文件的 DataDrivenNarrativeRuntime。
    /// Choose 只校验并生成决策，不改节点；CommitChoice 才推进并记录已用选项。
    /// </summary>
    public sealed class FakeNarrativeRuntime : INarrativeRuntime, IStateCheckpoint
    {
        private string _nodeId = "ch1.intro";
        private readonly HashSet<string> _usedChoices = new HashSet<string>();

        private static readonly Dictionary<string, string[]> ChoicesByNode = new Dictionary<string, string[]>
        {
            ["ch1.intro"] = new[] { "obey", "resist" },
            ["ch1.after_battle"] = new[] { "report_merit", "court_faction" }
        };

        /// <summary>测试注入点：模拟剧情推进失败，验证结算事务能整体回滚。</summary>
        public static bool ForceFailNextEvaluate;

        public CommandResult Evaluate(NarrativeFacts facts, out NarrativeUpdate update)
        {
            if (ForceFailNextEvaluate)
            {
                ForceFailNextEvaluate = false;
                update = null;
                return CommandResult.Fail("EVALUATE_FORCED", "剧情推进被强制失败");
            }
            if (_nodeId == "ch1.intro" && facts != null && facts.SubmittedBattles != null &&
                facts.SubmittedBattles.Length > 0)
                _nodeId = "ch1.after_battle";
            update = new NarrativeUpdate
            {
                HasNewNode = true,
                View = ReadCurrentView(),
                RequestedEffects = new StoryEffect[0]
            };
            return CommandResult.Ok();
        }

        public StoryView ReadCurrentView()
        {
            var view = new StoryView { NodeId = _nodeId, Kind = "dialogue", Counters = new StoryCounterView[0] };
            if (_nodeId == "ch1.after_battle")
            {
                view.Speaker = "奥姆斯特元帅";
                view.Text = "这一仗打得不错。有人开始注意你了——想好站哪边了吗？";
                view.Choices = new[]
                {
                    new StoryChoiceView { Id = new StoryChoiceId("report_merit"), Text = "上报战功，低调行事", RequirementHint = "军功 +20" },
                    new StoryChoiceView { Id = new StoryChoiceId("court_faction"), Text = "接近派系，谋求支持", RequirementHint = "猜疑 +10" }
                };
            }
            else
            {
                view.Speaker = "机器人教官";
                view.Text = "你为什么想当兵？——等级不足，你只能进入最后一支步兵训练营。";
                view.Choices = new[]
                {
                    new StoryChoiceView { Id = new StoryChoiceId("obey"), Text = "服从训练，争取军功", RequirementHint = "无" },
                    new StoryChoiceView { Id = new StoryChoiceId("resist"), Text = "拒绝服从，触发冲突", RequirementHint = "忠诚不足时可用" }
                };
            }
            return view;
        }

        public StoryDecision Choose(StoryChoiceId choiceId, NarrativeFacts facts)
        {
            var id = choiceId.ToString();

            string[] allowed;
            if (!ChoicesByNode.TryGetValue(_nodeId, out allowed) || Array.IndexOf(allowed, id) < 0)
                return new StoryDecision { IsLegal = false, DenyReason = "该选项不属于当前节点: " + id };

            if (_usedChoices.Contains(_nodeId + ":" + id))
                return new StoryDecision { IsLegal = false, DenyReason = "该选项已选择过" };

            if (id == "resist" && facts != null && facts.Merit >= 20)
                return new StoryDecision { IsLegal = false, DenyReason = "忠诚充足，无法触发冲突" };

            if (id == "report_merit") return new StoryDecision
            { IsLegal = true, RequestedEffects = new[] { new StoryEffect { Kind = "GrantMerit", Amount = 20 } } };
            if (id == "court_faction") return new StoryDecision
            {
                IsLegal = true,
                RequestedEffects = new[]
                {
                    new StoryEffect { Kind = "AdjustRelation", TargetId = "npc.chenyu", RelationKind = "Suspicion", Amount = 10 }
                }
            };

            return new StoryDecision { IsLegal = true, RequestedEffects = new StoryEffect[0] };
        }

        public CommandResult CommitChoice(StoryChoiceId choiceId)
        {
            var id = choiceId.ToString();
            string[] allowed;
            if (!ChoicesByNode.TryGetValue(_nodeId, out allowed) || Array.IndexOf(allowed, id) < 0)
                return CommandResult.Fail("CHOICE_NOT_IN_NODE", "选项不属于当前节点");
            var record = _nodeId + ":" + id;
            if (_usedChoices.Contains(record))
                return CommandResult.Fail("CHOICE_ALREADY_USED", "该选项已提交过");

            _usedChoices.Add(record);
            if (id == "obey" || id == "resist") _nodeId = "ch1.after_battle";
            return CommandResult.Ok();
        }

        public object CaptureState()
        {
            return new StoryCheckpoint { NodeId = _nodeId, Used = new HashSet<string>(_usedChoices) };
        }

        public void RestoreState(object state)
        {
            var cp = state as StoryCheckpoint;
            if (cp == null) return;
            _nodeId = cp.NodeId;
            _usedChoices.Clear();
            foreach (var u in cp.Used) _usedChoices.Add(u);
        }

        private sealed class StoryCheckpoint
        {
            public string NodeId;
            public HashSet<string> Used;
        }
    }

    /// <summary>
    /// 数据驱动剧情引擎：消费 Infrastructure 解析出的 StoryDefinition。
    /// 占位计数器只在剧情内记账；真实经济/军功/关系仍以 StoryEffect 交回应用层执行。
    /// </summary>
    public sealed class DataDrivenNarrativeRuntime : INarrativeRuntime, IStateCheckpoint
    {
        private static readonly string[] PreferredCounters =
        {
            "credits", "alloy", "merit", "renown", "suspicion", "sorties", "battlesWon", "battlesLost"
        };

        private readonly StoryDefinition _story;
        private readonly Dictionary<string, int> _counters;
        private readonly HashSet<string> _usedChoices = new HashSet<string>();
        private readonly HashSet<string> _resolvedBattles = new HashSet<string>();
        private string _nodeId;
        private NarrativeFacts _facts;

        /// <summary>测试注入点，与 FakeNarrativeRuntime 的用法一致。</summary>
        public static bool ForceFailNextEvaluate;

        public DataDrivenNarrativeRuntime(StoryDefinition story)
        {
            if (story == null) throw new ArgumentNullException(nameof(story));
            if (string.IsNullOrEmpty(story.StartNodeId) || !story.Nodes.ContainsKey(story.StartNodeId))
                throw new ArgumentException("剧情定义缺少有效 startNode", nameof(story));
            _story = story;
            _nodeId = story.StartNodeId;
            _counters = new Dictionary<string, int>(story.InitialCounters);
        }

        public CommandResult Evaluate(NarrativeFacts facts, out NarrativeUpdate update)
        {
            if (ForceFailNextEvaluate)
            {
                ForceFailNextEvaluate = false;
                update = null;
                return CommandResult.Fail("EVALUATE_FORCED", "剧情推进被强制失败");
            }

            _facts = facts;
            SyncFromFacts(facts);
            update = new NarrativeUpdate
            {
                HasNewNode = false,
                View = ReadCurrentView(),
                RequestedEffects = new StoryEffect[0]
            };

            var node = CurrentNode();
            if (node == null)
                return CommandResult.Fail("STORY_NODE_MISSING", "当前剧情节点不存在: " + _nodeId);
            if (facts == null || node.Kind != "battle" || node.Battle == null) return CommandResult.Ok();

            var outcome = facts.LastCompletedBattle;
            if (outcome == null || outcome.BattleId.IsEmpty) return CommandResult.Ok();
            if (!_resolvedBattles.Add(outcome.BattleId.ToString())) return CommandResult.Ok();

            var branch = outcome.Victory ? node.Battle.OnVictoryEffects : node.Battle.OnDefeatEffects;
            var next = outcome.Victory ? node.Battle.OnVictory : node.Battle.OnDefeat;
            if (!_story.Nodes.ContainsKey(next))
                return CommandResult.Fail("STORY_NODE_MISSING", "战斗分支节点不存在: " + next);

            ApplyCounterEffects(branch);
            _nodeId = next;
            update.HasNewNode = true;
            update.View = ReadCurrentView();
            update.RequestedEffects = RealEffects(branch);
            return CommandResult.Ok();
        }

        public StoryView ReadCurrentView()
        {
            var node = CurrentNode();
            if (node == null)
                return new StoryView
                {
                    NodeId = _nodeId, Kind = "ending", Chapter = "剧情配置错误",
                    Text = "当前剧情节点不存在: " + _nodeId,
                    Choices = new StoryChoiceView[0], Counters = SnapshotCounters()
                };

            var choices = new List<StoryChoiceView>();
            foreach (var choice in node.Choices ?? new StoryChoiceDefinition[0])
            {
                choices.Add(new StoryChoiceView
                {
                    Id = new StoryChoiceId(choice.Id),
                    Text = choice.Text,
                    RequirementHint = choice.Hint,
                    Available = IsConditionMet(choice.Condition, _facts),
                    Repeatable = choice.Repeatable
                });
            }

            var view = new StoryView
            {
                NodeId = _nodeId,
                Kind = node.Kind,
                Chapter = node.Chapter,
                Speaker = node.Speaker,
                Text = node.Text,
                Choices = choices.ToArray(),
                Counters = SnapshotCounters()
            };
            if (node.Battle != null)
            {
                view.Battle = new StoryBattleView
                {
                    MissionId = node.Battle.MissionId,
                    OnVictory = node.Battle.OnVictory,
                    OnDefeat = node.Battle.OnDefeat
                };
            }
            return view;
        }

        public StoryDecision Choose(StoryChoiceId choiceId, NarrativeFacts facts)
        {
            _facts = facts;
            var node = CurrentNode();
            if (node == null)
                return new StoryDecision { IsLegal = false, DenyReason = "当前剧情节点不存在: " + _nodeId };

            var choice = FindChoice(node, choiceId.ToString());
            if (choice == null)
                return new StoryDecision { IsLegal = false, DenyReason = "该选项不属于当前节点: " + choiceId };
            if (!choice.Repeatable && _usedChoices.Contains(_nodeId + ":" + choice.Id))
                return new StoryDecision { IsLegal = false, DenyReason = "该选项已选择过" };
            if (!IsConditionMet(choice.Condition, facts))
                return new StoryDecision { IsLegal = false, DenyReason = choice.Hint ?? "条件未满足" };
            if (!_story.Nodes.ContainsKey(choice.Next))
                return new StoryDecision { IsLegal = false, DenyReason = "下一节点不存在: " + choice.Next };

            return new StoryDecision { IsLegal = true, RequestedEffects = RealEffects(choice.Effects) };
        }

        public CommandResult CommitChoice(StoryChoiceId choiceId)
        {
            var node = CurrentNode();
            if (node == null)
                return CommandResult.Fail("STORY_NODE_MISSING", "当前剧情节点不存在: " + _nodeId);

            var choice = FindChoice(node, choiceId.ToString());
            if (choice == null)
                return CommandResult.Fail("CHOICE_NOT_IN_NODE", "选项不属于当前节点");
            var record = _nodeId + ":" + choice.Id;
            if (!choice.Repeatable && _usedChoices.Contains(record))
                return CommandResult.Fail("CHOICE_ALREADY_USED", "该选项已提交过");
            if (!IsConditionMet(choice.Condition, _facts))
                return CommandResult.Fail("CHOICE_CONDITION_FAILED", choice.Hint ?? "条件未满足");
            if (!_story.Nodes.ContainsKey(choice.Next))
                return CommandResult.Fail("STORY_NODE_MISSING", "下一节点不存在: " + choice.Next);

            // 计数器与节点一起进检查点：应用层效果失败时由 Atomic 一并回滚。
            ApplyCounterEffects(choice.CounterEffects);
            if (!choice.Repeatable) _usedChoices.Add(record);
            _nodeId = choice.Next;
            return CommandResult.Ok();
        }

        public object CaptureState()
        {
            return new RuntimeCheckpoint
            {
                NodeId = _nodeId,
                Counters = new Dictionary<string, int>(_counters),
                Used = new HashSet<string>(_usedChoices),
                ResolvedBattles = new HashSet<string>(_resolvedBattles)
            };
        }

        public void RestoreState(object state)
        {
            var cp = state as RuntimeCheckpoint;
            if (cp == null) return;
            _nodeId = cp.NodeId;
            _counters.Clear();
            foreach (var pair in cp.Counters) _counters[pair.Key] = pair.Value;
            _usedChoices.Clear();
            foreach (var u in cp.Used) _usedChoices.Add(u);
            _resolvedBattles.Clear();
            foreach (var b in cp.ResolvedBattles) _resolvedBattles.Add(b);
        }

        private StoryNodeDefinition CurrentNode()
        {
            StoryNodeDefinition node;
            return _story.Nodes.TryGetValue(_nodeId, out node) ? node : null;
        }

        private static StoryChoiceDefinition FindChoice(StoryNodeDefinition node, string id)
        {
            foreach (var choice in node.Choices ?? new StoryChoiceDefinition[0])
                if (choice.Id == id) return choice;
            return null;
        }

        private void SyncFromFacts(NarrativeFacts facts)
        {
            if (facts == null) return;
            _counters["credits"] = facts.Credits;
            _counters["merit"] = facts.Merit;
            int wins = 0, losses = 0;
            if (facts.SubmittedBattles != null)
            {
                foreach (var battle in facts.SubmittedBattles)
                {
                    if (battle == null) continue;
                    if (battle.Victory) wins++; else losses++;
                }
            }
            _counters["battlesWon"] = wins;
            _counters["battlesLost"] = losses;
            _counters["sorties"] = Math.Max(GetCounter("sorties"), wins + losses);
        }

        private int GetCounter(string id)
        {
            int value;
            return !string.IsNullOrEmpty(id) && _counters.TryGetValue(id, out value) ? value : 0;
        }

        private void ApplyCounterEffects(StoryEffect[] effects)
        {
            if (effects == null) return;
            foreach (var effect in effects)
            {
                if (effect == null || effect.Kind != "IncrementCounter" || string.IsNullOrEmpty(effect.TargetId))
                    continue;
                _counters[effect.TargetId] = GetCounter(effect.TargetId) + effect.Amount;
            }
        }

        private static StoryEffect[] RealEffects(StoryEffect[] effects)
        {
            if (effects == null) return new StoryEffect[0];
            var result = new List<StoryEffect>();
            foreach (var effect in effects)
                if (effect != null && effect.Kind != "IncrementCounter") result.Add(effect);
            return result.ToArray();
        }

        private bool IsConditionMet(StoryConditionDefinition condition, NarrativeFacts facts)
        {
            if (condition == null) return true;
            if (condition.All != null)
            {
                foreach (var leaf in condition.All)
                    if (!IsConditionMet(leaf, facts)) return false;
                return true;
            }
            if (!string.IsNullOrEmpty(condition.Id))
            {
                // 命名条件是内容层的占位写法：忠诚不足用早期军功门槛近似，接入关系网后替换即可。
                if (condition.Id == "loyaltyBelowThreshold")
                    return facts == null || facts.Merit < 20;
                return false;
            }

            int actual = ReadConditionValue(condition.Counter, facts);
            switch (condition.Op ?? ">=")
            {
                case ">=": return actual >= condition.Value;
                case "<=": return actual <= condition.Value;
                case ">": return actual > condition.Value;
                case "<": return actual < condition.Value;
                case "==": return actual == condition.Value;
                case "!=": return actual != condition.Value;
                default: return false;
            }
        }

        private int ReadConditionValue(string counter, NarrativeFacts facts)
        {
            if (facts != null)
            {
                if (counter == "merit") return facts.Merit;
                if (counter == "credits") return facts.Credits;
                if ((counter == "battlesWon" || counter == "battlesLost") && facts.SubmittedBattles != null)
                {
                    int count = 0;
                    foreach (var battle in facts.SubmittedBattles)
                    {
                        if (battle == null) continue;
                        if ((counter == "battlesWon" && battle.Victory) ||
                            (counter == "battlesLost" && !battle.Victory)) count++;
                    }
                    return count;
                }
            }
            return GetCounter(counter);
        }

        private StoryCounterView[] SnapshotCounters()
        {
            var ids = new List<string>();
            foreach (var preferred in PreferredCounters)
                if (_counters.ContainsKey(preferred)) ids.Add(preferred);
            foreach (var key in _counters.Keys)
                if (!ids.Contains(key)) ids.Add(key);
            ids.Sort(StringComparer.Ordinal);
            // 首选顺序用于 UI 固定展示，剩余键按字典序追加；这里只对追加部分排序，保持前八项稳定。
            var result = new List<StoryCounterView>();
            foreach (var preferred in PreferredCounters)
                if (_counters.ContainsKey(preferred))
                    result.Add(new StoryCounterView { Id = preferred, Value = _counters[preferred] });
            foreach (var key in ids)
                if (Array.IndexOf(PreferredCounters, key) < 0)
                    result.Add(new StoryCounterView { Id = key, Value = _counters[key] });
            return result.ToArray();
        }

        private sealed class RuntimeCheckpoint
        {
            public string NodeId;
            public Dictionary<string, int> Counters;
            public HashSet<string> Used;
            public HashSet<string> ResolvedBattles;
        }
    }
}
