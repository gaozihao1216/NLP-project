// 基础设施：内容加载、校验、存档。依赖契约与 .NET 文件/JSON API，不依赖业务流程。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using StarPawn.Combat.Content;
using StarPawn.Foundation;
using StarPawn.Narrative.Contracts;
using StarPawn.Navigation.Contracts;

namespace StarPawn.Infrastructure
{
    // 复用纯 C# 内容解析器，避免 Unity 缺少 System.Text.Json 依赖。
    internal enum ContentJsonKind { Other, Object, Array, String, Number, Bool }

    internal readonly struct ContentJsonValue
    {
        private readonly object _value;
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
    /// 当前覆盖本项目的 6 类配置；工具与运行时共用，保证内容格式一致。
    /// </summary>
    public sealed class BasicContentValidator : IContentValidator
    {
        private static readonly string[] SubDirs =
            { "ships", "factions", "star-maps", "missions", "stories", "quests", "equipment" };

        public string[] Validate(string contentRoot)
        {
            var errors = new List<string>();
            if (string.IsNullOrEmpty(contentRoot) || !Directory.Exists(contentRoot))
                return new[] { "内容目录不存在: " + (contentRoot ?? "(null)") };

            var allIds = new HashSet<string>();
            var nodeIds = new HashSet<string>();       // 剧情节点（stories/*.json 的 nodes 键）
            var starNodes = new HashSet<string>();     // 星图节点
            var questIds = new HashSet<string>();
            var docs = new List<ContentJsonValue>();
            var storyDocs = new List<KeyValuePair<string, ContentJsonValue>>();
            var starMapDocs = new List<KeyValuePair<string, ContentJsonValue>>();
            var storyChoiceIds = new Dictionary<string, HashSet<string>>();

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
                    string id = GetString(root, "id");
                    if (string.IsNullOrWhiteSpace(id))
                        errors.Add($"{name}: 缺少 id");
                    else if (!allIds.Add(id))
                        errors.Add($"{name}: id 重复 ({id})");

                    if (sub == "quests" && !string.IsNullOrEmpty(id)) questIds.Add(id);

                    if (sub == "stories")
                    {
                        storyDocs.Add(new KeyValuePair<string, ContentJsonValue>(name, root));
                        if (root.TryGetProperty("nodes", out var nodes)
                            && nodes.ValueKind == ContentJsonKind.Object)
                            foreach (var p in nodes.EnumerateObject())
                            {
                                nodeIds.Add(p.Key);
                                var choiceIds = new HashSet<string>();
                                if (p.Value.ValueKind == ContentJsonKind.Object
                                    && p.Value.TryGetProperty("choices", out var cs)
                                    && cs.ValueKind == ContentJsonKind.Array)
                                    foreach (var c in cs.EnumerateArray())
                                    {
                                        var cid = GetString(c, "id");
                                        if (!string.IsNullOrEmpty(cid)) choiceIds.Add(cid);
                                    }
                                storyChoiceIds[p.Key] = choiceIds;
                            }
                    }

                    if (sub == "star-maps")
                    {
                        starMapDocs.Add(new KeyValuePair<string, ContentJsonValue>(name, root));
                        if (root.TryGetProperty("nodes", out var sn)
                            && sn.ValueKind == ContentJsonKind.Array)
                            foreach (var n in sn.EnumerateArray())
                            {
                                var nid = GetString(n, "id");
                                if (!string.IsNullOrEmpty(nid)) starNodes.Add(nid);
                            }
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

            // 剧情专属结构校验：startNode、battle 路由、条件与效果类型。
            foreach (var story in storyDocs)
                ValidateStoryStructure(story.Key, story.Value, nodeIds, allIds, errors);

            // 星图：坐标、航线邻接、任务入口必须落在 hub 节点上。
            foreach (var map in starMapDocs)
                ValidateStarMapStructure(map.Key, map.Value, allIds, starNodes, storyChoiceIds, errors);

            // 代码里写死引用的内容 ID：这些如果没配置，运行时会拿到空定义。
            foreach (var required in new[] { "ship.g_cruiser", "ship.d_destroyer", "ship.a_patrol" })
                if (!allIds.Contains(required)) errors.Add($"代码引用的舰船配置缺失: {required}");

            return errors.ToArray();
        }

        private static void ValidateStoryStructure(string file, ContentJsonValue root, HashSet<string> nodeIds,
            HashSet<string> allIds, List<string> errors)
        {
            var start = GetString(root, "startNode");
            if (string.IsNullOrEmpty(start)) errors.Add($"{file}: 缺少 startNode");
            else if (!nodeIds.Contains(start)) errors.Add($"{file}: startNode 不存在: {start}");

            if (!root.TryGetProperty("nodes", out var nodes) || nodes.ValueKind != ContentJsonKind.Object) return;
            foreach (var entry in nodes.EnumerateObject())
            {
                var node = entry.Value;
                if (node.ValueKind != ContentJsonKind.Object)
                { errors.Add($"{file}/{entry.Key}: 节点必须是对象"); continue; }

                string where = file + "/" + entry.Key;
                string kind = GetString(node, "kind");
                if (kind != "dialogue" && kind != "battle" && kind != "ending")
                    errors.Add($"{where}: kind 必须是 dialogue/battle/ending");

                if (node.TryGetProperty("choices", out var choices) && choices.ValueKind == ContentJsonKind.Array)
                {
                    var choiceIds = new HashSet<string>();
                    foreach (var choice in choices.EnumerateArray())
                    {
                        if (choice.ValueKind != ContentJsonKind.Object)
                        { errors.Add($"{where}: choice 必须是对象"); continue; }
                        string choiceId = GetString(choice, "id");
                        string tag = where + "#" + (choiceId ?? "(missing)");
                        if (string.IsNullOrEmpty(choiceId)) errors.Add($"{tag}: 缺少 id");
                        else if (!choiceIds.Add(choiceId)) errors.Add($"{tag}: 选项 id 重复");

                        var next = GetString(choice, "next");
                        if (string.IsNullOrEmpty(next)) errors.Add($"{tag}: 缺少 next");
                        else if (!nodeIds.Contains(next)) errors.Add($"{tag}: 指向不存在的节点 {next}");

                        ValidateStoryCondition(tag, choice, errors);
                        ValidateStoryEffects(tag, choice, "effects", errors, false);
                        ValidateStoryEffects(tag, choice, "set", errors, true);
                    }
                }

                if (node.TryGetProperty("battle", out var battle) && battle.ValueKind == ContentJsonKind.Object)
                {
                    string mission = GetString(battle, "missionId");
                    if (string.IsNullOrEmpty(mission)) errors.Add($"{where}.battle: 缺少 missionId");
                    else if (!allIds.Contains(mission)) errors.Add($"{where}.battle: mission 不存在 {mission}");

                    foreach (var route in new[] { "onVictory", "onDefeat" })
                    {
                        var target = GetString(battle, route);
                        if (string.IsNullOrEmpty(target)) errors.Add($"{where}.battle: 缺少 {route}");
                        else if (!nodeIds.Contains(target)) errors.Add($"{where}.battle: {route} 指向不存在的节点 {target}");
                    }
                    ValidateStoryEffects(where + ".battle", battle, "onVictoryEffects", errors, true);
                    ValidateStoryEffects(where + ".battle", battle, "onDefeatEffects", errors, true);
                }
                else if (kind == "battle") errors.Add($"{where}: battle 节点缺少 battle 配置");
            }
        }

        private static void ValidateStoryEffects(string where, ContentJsonValue obj, string key,
            List<string> errors, bool allowCounter)
        {
            if (!obj.TryGetProperty(key, out var effects) || effects.ValueKind != ContentJsonKind.Array) return;
            foreach (var effect in effects.EnumerateArray())
            {
                if (effect.ValueKind != ContentJsonKind.Object)
                { errors.Add($"{where}.{key}: 效果必须是对象"); continue; }

                string kind = GetString(effect, "kind");
                int amount;
                if (!TryGetInt(effect, "amount", out amount))
                    errors.Add($"{where}.{key}: 效果缺少整数 amount");

                switch (kind)
                {
                    case "GrantMerit":
                    case "GrantResource":
                        break;
                    case "AdjustRelation":
                        if (string.IsNullOrEmpty(GetString(effect, "targetId")))
                            errors.Add($"{where}.{key}: AdjustRelation 缺少 targetId");
                        var relation = GetString(effect, "relationKind");
                        if (relation != "Loyalty" && relation != "Suspicion" && relation != "Interest")
                            errors.Add($"{where}.{key}: relationKind 必须是 Loyalty/Suspicion/Interest");
                        break;
                    case "IncrementCounter":
                        if (!allowCounter)
                            errors.Add($"{where}.{key}: IncrementCounter 只能写在 set 或 battle 结果里");
                        if (string.IsNullOrEmpty(GetString(effect, "targetId")))
                            errors.Add($"{where}.{key}: IncrementCounter 缺少 targetId");
                        break;
                    default:
                        errors.Add($"{where}.{key}: 未知效果 {kind}");
                        break;
                }
            }
        }

        private static void ValidateStoryCondition(string where, ContentJsonValue obj, List<string> errors)
        {
            if (!obj.TryGetProperty("condition", out var condition)) return;
            if (condition.ValueKind == ContentJsonKind.String)
            {
                if (condition.GetString() != "loyaltyBelowThreshold")
                    errors.Add($"{where}: 未知命名条件 {condition.GetString()}");
                return;
            }
            if (condition.ValueKind != ContentJsonKind.Object)
            { errors.Add($"{where}: condition 必须是对象或命名字符串"); return; }

            if (condition.TryGetProperty("all", out var all))
            {
                if (all.ValueKind != ContentJsonKind.Array)
                { errors.Add($"{where}.condition: all 必须是数组"); return; }
                foreach (var leaf in all.EnumerateArray()) ValidateConditionLeaf(where, leaf, errors);
                return;
            }
            ValidateConditionLeaf(where, condition, errors);
        }

        private static void ValidateConditionLeaf(string where, ContentJsonValue leaf, List<string> errors)
        {
            if (leaf.ValueKind != ContentJsonKind.Object)
            { errors.Add($"{where}.condition: 条件必须是对象"); return; }
            if (string.IsNullOrEmpty(GetString(leaf, "counter")))
                errors.Add($"{where}.condition: 缺少 counter");
            int value;
            if (!TryGetInt(leaf, "value", out value))
                errors.Add($"{where}.condition: 缺少整数 value");
            string op = GetString(leaf, "op") ?? ">=";
            if (op != ">=" && op != "<=" && op != ">" && op != "<" && op != "==" && op != "!=")
                errors.Add($"{where}.condition: 不支持的比较符 {op}");
        }

        /// <summary>
        /// 星图结构校验。重点是三类容易在运行期才炸的错误：
        /// 坐标缺失/越界、neighbors 指向不存在的节点、任务入口不在 hub 节点的选项里。
        /// </summary>
        private static void ValidateStarMapStructure(string file, ContentJsonValue root,
            HashSet<string> allIds, HashSet<string> starNodes,
            Dictionary<string, HashSet<string>> choiceIdsByNode, List<string> errors)
        {
            var hub = GetString(root, "hubNodeId");
            if (string.IsNullOrEmpty(hub))
            { errors.Add($"{file}: 缺少 hubNodeId"); }
            else if (!choiceIdsByNode.ContainsKey(hub))
            { errors.Add($"{file}: hubNodeId 不是任何剧情节点的 id: {hub}"); }

            if (!root.TryGetProperty("title", out _))
                errors.Add($"{file}: 缺少 title");
            if (!root.TryGetProperty("subtitle", out _))
                errors.Add($"{file}: 缺少 subtitle");

            if (!root.TryGetProperty("nodes", out var nodes) || nodes.ValueKind != ContentJsonKind.Array)
            {
                errors.Add($"{file}: 缺少 nodes 数组");
            }
            else
            {
                var seen = new HashSet<string>();
                var count = 0;
                foreach (var node in nodes.EnumerateArray())
                {
                    count++;
                    if (node.ValueKind != ContentJsonKind.Object)
                    { errors.Add($"{file}/nodes: 节点必须是对象"); continue; }

                    var id = GetString(node, "id");
                    string tag = file + "/nodes[" + (string.IsNullOrEmpty(id) ? "(missing)" : id) + "]";
                    if (string.IsNullOrEmpty(id)) errors.Add(tag + ": 缺少 id");
                    else if (!seen.Add(id)) errors.Add(tag + ": 节点 id 重复");

                    if (string.IsNullOrEmpty(GetString(node, "name")))
                        errors.Add(tag + ": 缺少 name");

                    float x, y;
                    if (!TryGetSingle(node, "x", out x) || x < 0f || x > 1f)
                        errors.Add(tag + ": x 必须是 0..1 的数值");
                    if (!TryGetSingle(node, "y", out y) || y < 0f || y > 1f)
                        errors.Add(tag + ": y 必须是 0..1 的数值");

                    if (node.TryGetProperty("neighbors", out var neighbors))
                    {
                        if (neighbors.ValueKind != ContentJsonKind.Array)
                        { errors.Add(tag + ".neighbors: 必须是数组"); continue; }
                        foreach (var n in neighbors.EnumerateArray())
                        {
                            if (n.ValueKind != ContentJsonKind.String)
                            { errors.Add(tag + ".neighbors: 条目必须是字符串"); continue; }
                            var target = n.GetString();
                            if (!starNodes.Contains(target))
                                errors.Add(tag + ".neighbors: 指向不存在的节点 " + target);
                            else if (target == id)
                                errors.Add(tag + ".neighbors: 不能指向自己");
                        }
                    }
                }
                if (count == 0) errors.Add($"{file}: nodes 不能为空");
            }

            if (!root.TryGetProperty("missions", out var missions) || missions.ValueKind != ContentJsonKind.Array)
            {
                errors.Add($"{file}: 缺少 missions 数组");
                return;
            }

            HashSet<string> hubChoices = null;
            if (!string.IsNullOrEmpty(hub)) choiceIdsByNode.TryGetValue(hub, out hubChoices);

            var missionKeys = new HashSet<string>();
            int index = 0;
            foreach (var mission in missions.EnumerateArray())
            {
                string where = file + "/missions[" + index++ + "]";
                if (mission.ValueKind != ContentJsonKind.Object)
                { errors.Add(where + ": 任务必须是对象"); continue; }

                var key = GetString(mission, "key");
                if (string.IsNullOrEmpty(key))
                { errors.Add(where + ": 缺少 key"); }
                else
                {
                    where = file + "/missions[" + key + "]";
                    if (!missionKeys.Add(key)) errors.Add(where + ": key 重复");
                }

                if (string.IsNullOrEmpty(GetString(mission, "title")))
                    errors.Add(where + ": 缺少 title");
                if (string.IsNullOrEmpty(GetString(mission, "category")))
                    errors.Add(where + ": 缺少 category");
                if (string.IsNullOrEmpty(GetString(mission, "objective")))
                    errors.Add(where + ": 缺少 objective");

                var missionId = GetString(mission, "missionId");
                if (!string.IsNullOrEmpty(missionId) && !allIds.Contains(missionId))
                    errors.Add(where + ": missionId 不存在 " + missionId);

                var target = GetString(mission, "targetSystemId");
                if (string.IsNullOrEmpty(target))
                    errors.Add(where + ": 缺少 targetSystemId");
                else if (!starNodes.Contains(target))
                    errors.Add(where + ": targetSystemId 不存在 " + target);

                var startChoice = GetString(mission, "startChoiceId");
                if (string.IsNullOrEmpty(startChoice))
                { errors.Add(where + ": 缺少 startChoiceId"); }
                else if (hubChoices == null)
                { errors.Add(where + ": hubNodeId 无效，无法校验任务入口"); }
                else if (!hubChoices.Contains(startChoice))
                { errors.Add(where + ": startChoiceId 不在 hub 节点的选项里 " + startChoice); }

                int value;
                if (mission.TryGetProperty("requiredCounterId", out var req)
                    && req.ValueKind == ContentJsonKind.String
                    && !string.IsNullOrEmpty(req.GetString())
                    && !TryGetInt(mission, "requiredCounterValue", out value))
                    errors.Add(where + ": 配了 requiredCounterId 却缺少整数 requiredCounterValue");

                if (mission.TryGetProperty("requiredMerit", out var rm)
                    && rm.ValueKind == ContentJsonKind.Number)
                {
                    if (!TryGetInt(mission, "requiredMerit", out value) || value < 0)
                        errors.Add(where + ": requiredMerit 必须是非负整数");
                }

                float offset;
                if (mission.TryGetProperty("markerOffsetX", out _)
                    && !TryGetSingle(mission, "markerOffsetX", out offset))
                    errors.Add(where + ": markerOffsetX 必须是数值");
                if (mission.TryGetProperty("markerOffsetY", out _)
                    && !TryGetSingle(mission, "markerOffsetY", out offset))
                    errors.Add(where + ": markerOffsetY 必须是数值");
            }
        }

        private static bool TryGetSingle(ContentJsonValue obj, string key, out float value)
        {
            value = 0f;
            if (obj.ValueKind != ContentJsonKind.Object || !obj.TryGetProperty(key, out var v)
                || v.ValueKind != ContentJsonKind.Number) return false;
            try { value = v.GetSingle(); return true; }
            catch (FormatException) { return false; }
        }

        private static bool TryGetInt(ContentJsonValue obj, string key, out int value)
        {
            value = 0;
            if (obj.ValueKind != ContentJsonKind.Object || !obj.TryGetProperty(key, out var v)
                || v.ValueKind != ContentJsonKind.Number) return false;
            try { value = v.GetInt32(); return true; }
            catch (FormatException) { return false; }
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
                try
                {
                    {
                        var root = ContentJsonValue.Parse(File.ReadAllText(file));
                        var id = GetStr(root, "id");
                        if (string.IsNullOrEmpty(id) || !root.TryGetProperty("rewards", out var rw)) continue;
                        _rewards[id] = new MissionReward
                        {
                            Merit = GetInt(rw, "merit"),
                            Credits = GetInt(rw, "credits")
                        };
                    }
                }
                catch (Exception)
                {
                    // 校验器负责报错；这里跳过坏文件，避免整个游戏起不来。
                }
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
                OnVictory = RequireString(obj, "onVictory", where),
                OnDefeat = RequireString(obj, "onDefeat", where)
            };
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
