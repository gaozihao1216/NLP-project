// 基础设施：内容加载、校验、存档。依赖契约与 .NET 文件/JSON API，不依赖业务流程。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using StarPawn.Combat.Content;
using StarPawn.Foundation;
using StarPawn.Narrative.Contracts;

namespace StarPawn.Infrastructure
{
    // 复用纯 C# 内容解析器，避免 Unity 缺少 System.Text.Json 依赖。
    internal enum ContentJsonKind { Other, Object, Array, String, Number, Bool }

    internal readonly struct ContentJsonValue
    {
        private readonly object _value;
        internal Dictionary<string, object> AsObject() => (Dictionary<string, object>)_value;
        private ContentJsonValue(object value) { _value = value; }
        public ContentJsonKind ValueKind => _value is Dictionary<string, object> ? ContentJsonKind.Object
            : _value is List<object> ? ContentJsonKind.Array
            : _value is string ? ContentJsonKind.String
            : _value is double ? ContentJsonKind.Number
            : _value is bool ? ContentJsonKind.Bool : ContentJsonKind.Other;

        public static ContentJsonValue Parse(string text)
        {
            if (!MiniJson.TryParse(text, out var value, out var error))
                throw new FormatException(error);
            return new ContentJsonValue(value);
        }

        public bool TryGetProperty(string key, out ContentJsonValue value)
        {
            if (_value is Dictionary<string, object> obj && obj.TryGetValue(key, out var found))
            { value = new ContentJsonValue(found); return true; }
            value = default;
            return false;
        }

        public IEnumerable<KeyValuePair<string, ContentJsonValue>> EnumerateObject()
        {
            foreach (var pair in (Dictionary<string, object>)_value)
                yield return new KeyValuePair<string, ContentJsonValue>(pair.Key, new ContentJsonValue(pair.Value));
        }

        public IEnumerable<ContentJsonValue> EnumerateArray()
        {
            foreach (var value in (List<object>)_value) yield return new ContentJsonValue(value);
        }

        public string GetString() => (string)_value;
        public bool GetBoolean() => (bool)_value;
        public float GetSingle() => (float)(double)_value;
        public int GetInt32()
        {
            double value = (double)_value;
            if (double.IsNaN(value) || double.IsInfinity(value) || value < int.MinValue
                || value > int.MaxValue || value != Math.Truncate(value))
                throw new FormatException("JSON 数值必须是 Int32 范围内的整数");
            return (int)value;
        }
    }

    public interface IContentValidator
    {
        string[] Validate(string contentRoot);
    }

    public interface ISaveStore
    {
        void Save(string slot, string json);
        string Load(string slot);
    }

    /// <summary>
    /// 最小内容校验：真正读取 content/ 下所有 JSON，检查
    /// ① 文件可解析 ② id 唯一且非空 ③ 跨文件 ID 引用不悬空。
    /// 当前覆盖本项目的全部配置目录；工具与运行时共用，保证内容格式一致。
    /// </summary>
    public sealed class BasicContentValidator : IContentValidator
    {
        private static readonly string[] SubDirs =
            { "ships", "factions", "star-maps", "missions", "stories", "quests", "equipment",
              "battles", "battlefields", "skill_units", "countermeasures" };

        public string[] Validate(string contentRoot)
        {
            var errors = new List<string>();
            if (string.IsNullOrEmpty(contentRoot) || !Directory.Exists(contentRoot))
                return new[] { "内容目录不存在: " + (contentRoot ?? "(null)") };

            var allIds = new HashSet<string>();
            var nodeIds = new HashSet<string>();       // 剧情节点（stories/*.json 的 nodes 键）
            var starNodes = new HashSet<string>();     // 星图节点
            var questIds = new HashSet<string>();
            var shipIds = new HashSet<string>();       // ships/*.json 的 id
            var battlefieldIds = new HashSet<string>(); // battlefields/*.json 的 id
            var scenarioIds = new HashSet<string>(); // battles/*.json 的 id
            var docs = new List<ContentJsonValue>();
            var typedDocs = new List<KeyValuePair<string, ContentJsonValue>>(); // sub → root

            foreach (var sub in SubDirs)
            {
                var dir = Path.Combine(contentRoot, sub);
                if (!Directory.Exists(dir)) continue;
                foreach (var file in Directory.GetFiles(dir, "*.json"))
                {
                    ContentJsonValue root;
                    try
                    {
                        root = ContentJsonValue.Parse(File.ReadAllText(file));
                    }
                    catch (Exception ex)
                    {
                        errors.Add($"JSON 解析失败 {Path.GetFileName(file)}: {ex.Message}");
                        continue;
                    }
                    var name = Path.GetFileName(file);

                    if (root.ValueKind != ContentJsonKind.Object)
                    { errors.Add($"{name}: 根节点必须是对象"); continue; }

                    docs.Add(root);
                    typedDocs.Add(new KeyValuePair<string, ContentJsonValue>(sub, root));
                    string id = GetString(root, "id");
                    if (string.IsNullOrWhiteSpace(id))
                        errors.Add($"{name}: 缺少 id");
                    else if (!allIds.Add(id))
                        errors.Add($"{name}: id 重复 ({id})");

                    if (sub == "quests" && !string.IsNullOrEmpty(id)) questIds.Add(id);
                    if (sub == "ships" && !string.IsNullOrEmpty(id)) shipIds.Add(id);
                    if (sub == "battlefields" && !string.IsNullOrEmpty(id)) battlefieldIds.Add(id);
                    if (sub == "battles" && !string.IsNullOrEmpty(id)) scenarioIds.Add(id);

                    if (sub == "stories" && root.TryGetProperty("nodes", out var nodes)
                        && nodes.ValueKind == ContentJsonKind.Object)
                        foreach (var p in nodes.EnumerateObject()) nodeIds.Add(p.Key);

                    if (sub == "star-maps" && root.TryGetProperty("nodes", out var sn)
                        && sn.ValueKind == ContentJsonKind.Array)
                        foreach (var n in sn.EnumerateArray())
                        {
                            var nid = GetString(n, "id");
                            if (!string.IsNullOrEmpty(nid)) starNodes.Add(nid);
                        }
                }
            }

            // 战斗关卡与技能单位的跨文件引用：battle→battlefield/ship/mission/system、skill→ship。
            foreach (var pair in typedDocs)
            {
                var root = pair.Value;
                if (pair.Key == "battles")
                {
                    ContentJsonValue limitValue;
                    bool hasLimit = root.TryGetProperty("maxAllyShips", out limitValue) &&
                        limitValue.ValueKind == ContentJsonKind.Number && limitValue.GetInt32() > 0;
                    if (!hasLimit)
                        errors.Add($"关卡 {GetString(root, "id")} 缺少正整数字段 maxAllyShips");
                    var fid = GetString(root, "battlefieldId");
                    if (!string.IsNullOrEmpty(fid) && !battlefieldIds.Contains(fid))
                        errors.Add($"关卡 {GetString(root, "id")} 引用不存在的战场: {fid}");
                    var mid = GetString(root, "missionId");
                    if (!string.IsNullOrEmpty(mid) && !allIds.Contains(mid))
                        errors.Add($"关卡 {GetString(root, "id")} 引用不存在的任务: {mid}");
                    var sid = GetString(root, "systemId");
                    if (!string.IsNullOrEmpty(sid) && !starNodes.Contains(sid))
                        errors.Add($"关卡 {GetString(root, "id")} 引用不存在的星系: {sid}");
                    foreach (var key in new[] { "allies", "enemies" })
                        if (root.TryGetProperty(key, out var arr) && arr.ValueKind == ContentJsonKind.Array)
                            foreach (var entry in arr.EnumerateArray())
                            {
                                var ship = GetString(entry, "ship");
                                if (!string.IsNullOrEmpty(ship) && !shipIds.Contains(ship))
                                    errors.Add($"关卡 {GetString(root, "id")} 引用不存在的舰型: {ship}");
                            }
                    if (root.TryGetProperty("reinforcements", out var reinforcement) &&
                        reinforcement.ValueKind == ContentJsonKind.Object &&
                        reinforcement.TryGetProperty("shipPool", out var pool) &&
                        pool.ValueKind == ContentJsonKind.Array)
                        foreach (var entry in pool.EnumerateArray())
                        {
                            if (entry.ValueKind != ContentJsonKind.String) continue;
                            var ship = entry.GetString();
                            if (!string.IsNullOrEmpty(ship) && !shipIds.Contains(ship))
                                errors.Add($"关卡 {GetString(root, "id")} 增援引用不存在的舰型: {ship}");
                        }
                }
                if (pair.Key == "skill_units")
                {
                    var id = GetString(root, "id");
                    var ship = GetString(root, "shipDefinitionId");
                    if (!string.IsNullOrEmpty(ship) && !shipIds.Contains(ship))
                        errors.Add($"技能单位 {id} 引用不存在的舰体: {ship}");
                    var owner = GetString(root, "ownerShipDefinitionId");
                    if (!string.IsNullOrEmpty(owner) && !shipIds.Contains(owner))
                        errors.Add($"技能单位 {id} 引用不存在的绑定舰体: {owner}");
                }
                if (pair.Key == "star-maps")
                {
                    var mapId = GetString(root, "id");
                    if (root.TryGetProperty("nodes", out var mapNodes) && mapNodes.ValueKind == ContentJsonKind.Array)
                        foreach (var node in mapNodes.EnumerateArray())
                        {
                            var battlefield = GetString(node, "battlefieldId");
                            if (!string.IsNullOrEmpty(battlefield) && !battlefieldIds.Contains(battlefield))
                                errors.Add($"星图 {mapId} 节点 {GetString(node, "id")} 引用不存在的战场: {battlefield}");
                        }
                    if (root.TryGetProperty("missions", out var mapMissions) && mapMissions.ValueKind == ContentJsonKind.Array)
                        foreach (var mission in mapMissions.EnumerateArray())
                        {
                            var battlefield = GetString(mission, "battlefieldId");
                            if (!string.IsNullOrEmpty(battlefield) && !battlefieldIds.Contains(battlefield))
                                errors.Add($"星图 {mapId} 任务 {GetString(mission, "key")} 引用不存在的战场: {battlefield}");
                        }
                }
            }

            // 引用检查：剧情 next/StoryNode、任务 references/navigation/prerequisites、舰队配置
            foreach (var root in docs)
            {
                if (root.TryGetProperty("nodes", out var nodes) && nodes.ValueKind == ContentJsonKind.Object)
                {
                    foreach (var node in nodes.EnumerateObject())
                    {
                        if (node.Value.ValueKind != ContentJsonKind.Object) continue;
                        if (node.Value.TryGetProperty("battle", out var storyBattle) &&
                            storyBattle.ValueKind == ContentJsonKind.Object)
                        {
                            var scenario = GetString(storyBattle, "scenarioId");
                            if (!string.IsNullOrEmpty(scenario) && !scenarioIds.Contains(scenario))
                                errors.Add($"剧情节点 {node.Key} 的剧情战斗引用了不存在的关卡: {scenario}");
                        }
                        if (node.Value.TryGetProperty("choices", out var choices) && choices.ValueKind == ContentJsonKind.Array)
                            foreach (var c in choices.EnumerateArray())
                            {
                                var next = GetString(c, "next");
                                if (!string.IsNullOrEmpty(next) && !nodeIds.Contains(next))
                                    errors.Add($"剧情节点 {node.Key} 的选项指向不存在的节点: {next}");
                            }
                    }
                }

                if (root.TryGetProperty("navigation", out var nav) && nav.ValueKind == ContentJsonKind.Object)
                {
                    var target = GetString(nav, "targetSystemId");
                    if (!string.IsNullOrEmpty(target) && !starNodes.Contains(target))
                        errors.Add($"导航目标星系不存在: {target}");
                }

                if (root.TryGetProperty("references", out var refs) && refs.ValueKind == ContentJsonKind.Object)
                {
                    foreach (var key in new[] { "startStoryNode", "endStoryNode", "storyNode" })
                    {
                        var v = GetString(refs, key);
                        if (!string.IsNullOrEmpty(v) && !nodeIds.Contains(v))
                            errors.Add($"任务引用的剧情节点不存在: {v}");
                    }
                    var mission = GetString(refs, "missionId");
                    if (!string.IsNullOrEmpty(mission) && !allIds.Contains(mission))
                        errors.Add($"任务引用的 mission 不存在: {mission}");
                }

                if (root.TryGetProperty("prerequisites", out var pre) && pre.ValueKind == ContentJsonKind.Object
                    && pre.TryGetProperty("allOf", out var all) && all.ValueKind == ContentJsonKind.Array)
                    foreach (var p in all.EnumerateArray())
                    {
                        var type = GetString(p, "type");
                        var value = GetString(p, "value");
                        if (type == "QuestCompleted" && !string.IsNullOrEmpty(value) && !questIds.Contains(value))
                            errors.Add($"前置任务不存在: {value}");
                    }
            }

            // 代码里写死引用的内容 ID：这些如果没配置，运行时会拿到空定义。
            foreach (var required in new[] { "ship.g_cruiser", "ship.d_destroyer", "ship.a_patrol" })
                if (!allIds.Contains(required)) errors.Add($"代码引用的舰船配置缺失: {required}");

            // 装备升级/技能树配置按真实解析器校验字段、成本与父子引用。
            if (File.Exists(Path.Combine(contentRoot, "equipment", "upgrades.json")))
            {
                try { new JsonEquipmentUpgradeSource(contentRoot).Get(); }
                catch (Exception ex) { errors.Add("装备升级配置校验失败: " + ex.Message); }
            }
            if (File.Exists(Path.Combine(contentRoot, "equipment", "skill-tree.json")))
            {
                try { new JsonSkillTreeSource(contentRoot).Get(); }
                catch (Exception ex) { errors.Add("技能树配置校验失败: " + ex.Message); }
            }

            return errors.ToArray();
        }

        private static string GetString(ContentJsonValue obj, string key)
            => obj.ValueKind == ContentJsonKind.Object && obj.TryGetProperty(key, out var v)
               && v.ValueKind == ContentJsonKind.String ? v.GetString() : null;
    }

    /// <summary>
    /// 内容驱动的任务奖励。从 missions/*.json 读取，修改 JSON 会直接改变结算数值。
    /// 找不到时返回 null，由调用方决定降级策略。
    /// </summary>
    public sealed class JsonMissionRewardSource : IMissionRewardSource
    {
        private readonly Dictionary<string, MissionReward> _rewards = new Dictionary<string, MissionReward>();

        public JsonMissionRewardSource(string contentRoot)
        {
            if (string.IsNullOrEmpty(contentRoot) || !Directory.Exists(contentRoot)) return;
            var dir = Path.Combine(contentRoot, "missions");
            if (!Directory.Exists(dir)) return;
            foreach (var file in Directory.GetFiles(dir, "*.json"))
            {
                // 与舰体/技能/星图同一口径：给了内容根就要求全对，坏文件直接抛，不静默吞。
                var root = ContentJsonValue.Parse(File.ReadAllText(file));
                var id = GetStr(root, "id");
                if (string.IsNullOrEmpty(id)) throw new FormatException(file + ": 缺少 id");
                if (!root.TryGetProperty("rewards", out var rw))
                    throw new FormatException(file + ": 缺少 rewards 段");
                _rewards[id] = new MissionReward
                {
                    Merit = GetInt(rw, "merit"),
                    Credits = GetInt(rw, "credits")
                };
            }
        }

        public MissionReward Get(string missionId)
        {
            MissionReward r;
            return _rewards.TryGetValue(missionId, out r) ? r : null;
        }

        private static string GetStr(ContentJsonValue o, string k)
            => o.ValueKind == ContentJsonKind.Object && o.TryGetProperty(k, out var v)
               && v.ValueKind == ContentJsonKind.String ? v.GetString() : null;
        private static int GetInt(ContentJsonValue o, string k)
            => o.ValueKind == ContentJsonKind.Object && o.TryGetProperty(k, out var v)
               && v.ValueKind == ContentJsonKind.Number ? v.GetInt32() : 0;
    }

    /// <summary>
    /// 从 content/stories/*.json 载入章节定义。给了 contentRoot 就必须读到，
    /// 坏配置直接抛错，装配口径与舰体配置一致——不允许"改了 JSON 却没生效"。
    /// </summary>
    public sealed class JsonStoryDefinitionSource : IStoryDefinitionSource
    {
        private readonly StoryDefinition _definition;

        public JsonStoryDefinitionSource(string contentRoot, string storyId = "story.ch1")
        {
            if (string.IsNullOrEmpty(contentRoot) || !Directory.Exists(contentRoot))
                throw new ArgumentException("内容目录不存在: " + (contentRoot ?? "(null)"), nameof(contentRoot));

            string dir = Path.Combine(contentRoot, "stories");
            if (!Directory.Exists(dir))
                throw new InvalidOperationException("剧情配置目录不存在: " + dir);
            string[] files = Directory.GetFiles(dir, "*.json");
            if (files.Length == 0)
                throw new InvalidOperationException("剧情配置目录里没有任何 JSON: " + dir);

            ContentJsonValue matched = default;
            bool found = false;
            foreach (var file in files)
            {
                ContentJsonValue root;
                try { root = ContentJsonValue.Parse(File.ReadAllText(file)); }
                catch (Exception ex) { throw new InvalidOperationException("剧情配置解析失败 " + file + ": " + ex.Message, ex); }

                var id = GetString(root, "id");
                if (string.IsNullOrEmpty(storyId) || id == storyId)
                { matched = root; found = true; break; }
            }
            if (!found)
                throw new InvalidOperationException("剧情配置目录里没有 storyId=" + storyId + " 的章节");

            try { _definition = Parse(matched); }
            catch (Exception ex) { throw new InvalidOperationException("剧情配置无效: " + ex.Message, ex); }
        }

        public StoryDefinition Get() => _definition;

        private static StoryDefinition Parse(ContentJsonValue root)
        {
            var definition = new StoryDefinition
            {
                Id = RequireString(root, "id", "story"),
                StartNodeId = RequireString(root, "startNode", "story")
            };

            if (root.TryGetProperty("counters", out var counters))
            {
                if (counters.ValueKind != ContentJsonKind.Object)
                    throw new FormatException("story.counters 必须是对象");
                foreach (var pair in counters.EnumerateObject())
                    definition.InitialCounters[pair.Key] = RequireIntValue(pair.Value, "story.counters." + pair.Key);
            }

            if (!root.TryGetProperty("nodes", out var nodes) || nodes.ValueKind != ContentJsonKind.Object)
                throw new FormatException("story.nodes 必须是对象");
            foreach (var entry in nodes.EnumerateObject())
            {
                var node = entry.Value;
                string where = "story.nodes." + entry.Key;
                if (node.ValueKind != ContentJsonKind.Object)
                    throw new FormatException(where + " 必须是对象");

                var parsed = new StoryNodeDefinition
                {
                    Id = entry.Key,
                    Kind = GetString(node, "kind"),
                    Chapter = GetString(node, "chapter"),
                    Speaker = GetString(node, "speaker"),
                    Text = GetString(node, "text")
                };

                if (node.TryGetProperty("choices", out var choices))
                {
                    if (choices.ValueKind != ContentJsonKind.Array)
                        throw new FormatException(where + ".choices 必须是数组");
                    var parsedChoices = new List<StoryChoiceDefinition>();
                    foreach (var choice in choices.EnumerateArray())
                        parsedChoices.Add(ParseChoice(choice, where + ".choices"));
                    parsed.Choices = parsedChoices.ToArray();
                }

                if (node.TryGetProperty("battle", out var battle))
                    parsed.Battle = ParseBattle(battle, where + ".battle");

                definition.Nodes[entry.Key] = parsed;
            }

            if (!definition.Nodes.ContainsKey(definition.StartNodeId))
                throw new FormatException("startNode 不存在: " + definition.StartNodeId);
            return definition;
        }

        private static StoryChoiceDefinition ParseChoice(ContentJsonValue obj, string where)
        {
            var choice = new StoryChoiceDefinition
            {
                Id = RequireString(obj, "id", where),
                Text = GetString(obj, "text"),
                Hint = GetString(obj, "hint"),
                Next = RequireString(obj, "next", where),
                Repeatable = TryGetBool(obj, "repeatable")
            };
            if (obj.TryGetProperty("condition", out var condition))
                choice.Condition = ParseCondition(condition, where + ".condition");
            if (obj.TryGetProperty("effects", out var effects))
                choice.Effects = ParseEffects(effects, where + ".effects");
            if (obj.TryGetProperty("set", out var set))
                choice.CounterEffects = ParseEffects(set, where + ".set");
            return choice;
        }

        private static StoryBattleDefinition ParseBattle(ContentJsonValue obj, string where)
        {
            var battle = new StoryBattleDefinition
            {
                MissionId = RequireString(obj, "missionId", where),
                ScenarioId = GetString(obj, "scenarioId"),
                OnVictory = RequireString(obj, "onVictory", where),
                OnDefeat = RequireString(obj, "onDefeat", where),
                MaxAllyShips = RequireInt(obj, "maxAllyShips", where),
                MaxAllyFlagships = TryGetInt(obj, "maxAllyFlagships", out var maxFlagships) ? maxFlagships : 0
            };
            if (battle.MaxAllyShips <= 0)
                throw new FormatException(where + ": maxAllyShips 必须为正整数");
            if (battle.MaxAllyFlagships < 0)
                throw new FormatException(where + ": maxAllyFlagships 不能为负");
            if (obj.TryGetProperty("onVictoryEffects", out var win))
                battle.OnVictoryEffects = ParseEffects(win, where + ".onVictoryEffects");
            if (obj.TryGetProperty("onDefeatEffects", out var loss))
                battle.OnDefeatEffects = ParseEffects(loss, where + ".onDefeatEffects");
            return battle;
        }

        private static StoryConditionDefinition ParseCondition(ContentJsonValue obj, string where)
        {
            if (obj.ValueKind == ContentJsonKind.String)
                return new StoryConditionDefinition { Id = obj.GetString() };
            if (obj.ValueKind != ContentJsonKind.Object)
                throw new FormatException(where + " 必须是对象或命名字符串");

            if (obj.TryGetProperty("all", out var all))
            {
                if (all.ValueKind != ContentJsonKind.Array)
                    throw new FormatException(where + ".all 必须是数组");
                var conditions = new List<StoryConditionDefinition>();
                foreach (var leaf in all.EnumerateArray())
                    conditions.Add(ParseCondition(leaf, where + ".all"));
                return new StoryConditionDefinition { All = conditions.ToArray() };
            }
            return new StoryConditionDefinition
            {
                Counter = RequireString(obj, "counter", where),
                Op = GetString(obj, "op") ?? ">=",
                Value = RequireInt(obj, "value", where)
            };
        }

        private static StoryEffect[] ParseEffects(ContentJsonValue obj, string where)
        {
            if (obj.ValueKind != ContentJsonKind.Array)
                throw new FormatException(where + " 必须是数组");
            var effects = new List<StoryEffect>();
            foreach (var entry in obj.EnumerateArray())
            {
                if (entry.ValueKind != ContentJsonKind.Object)
                    throw new FormatException(where + " 的效果必须是对象");
                effects.Add(new StoryEffect
                {
                    Kind = RequireString(entry, "kind", where),
                    TargetId = GetString(entry, "targetId"),
                    Amount = TryGetInt(entry, "amount", out var amount) ? amount : 0,
                    ResourceKind = GetString(entry, "resourceKind"),
                    RelationKind = GetString(entry, "relationKind")
                });
            }
            return effects.ToArray();
        }

        private static string GetString(ContentJsonValue obj, string key)
            => obj.ValueKind == ContentJsonKind.Object && obj.TryGetProperty(key, out var v)
               && v.ValueKind == ContentJsonKind.String ? v.GetString() : null;

        private static string RequireString(ContentJsonValue obj, string key, string where)
        {
            var value = GetString(obj, key);
            if (string.IsNullOrEmpty(value)) throw new FormatException(where + " 缺少字符串 " + key);
            return value;
        }

        private static int RequireInt(ContentJsonValue obj, string key, string where)
        {
            int value;
            if (!TryGetInt(obj, key, out value)) throw new FormatException(where + " 缺少整数 " + key);
            return value;
        }

        private static int RequireIntValue(ContentJsonValue value, string where)
        {
            if (value.ValueKind != ContentJsonKind.Number) throw new FormatException(where + " 必须是整数");
            try { return value.GetInt32(); }
            catch (FormatException ex) { throw new FormatException(where + " 不是合法整数", ex); }
        }

        private static bool TryGetInt(ContentJsonValue obj, string key, out int value)
        {
            value = 0;
            if (obj.ValueKind != ContentJsonKind.Object || !obj.TryGetProperty(key, out var v)
                || v.ValueKind != ContentJsonKind.Number) return false;
            try { value = v.GetInt32(); return true; }
            catch (FormatException) { return false; }
        }

        private static bool TryGetBool(ContentJsonValue obj, string key)
            => obj.ValueKind == ContentJsonKind.Object && obj.TryGetProperty(key, out var v)
               && v.ValueKind == ContentJsonKind.Bool && v.GetBoolean();
    }

    /// <summary>单机存档，用一次性写入，避免半成品存档。</summary>
    public sealed class MemorySaveStore : ISaveStore
    {
        private readonly Dictionary<string, string> _slots = new Dictionary<string, string>();
        public void Save(string slot, string json)
        {
            if (string.IsNullOrWhiteSpace(json)) throw new ArgumentException("存档内容不能为空");
            _slots[slot] = json;
        }
        public string Load(string slot)
        {
            string v; return _slots.TryGetValue(slot, out v) ? v : null;
        }
    }
}
