// 星图内容源：content/star-maps/*.json 的结构化解析，以及无内容目录时的内置镜像。
// 校验由 BasicContentValidator 负责；这里只负责把已通过校验的字段搬进契约对象。
using System;
using System.Collections.Generic;
using System.IO;
using StarPawn.Navigation.Contracts;

namespace StarPawn.Infrastructure
{
    /// <summary>
    /// 从 content/star-maps 读取一张星图。给了目录就必须读到并要求字段完整，
    /// 与剧情、舰体配置同一口径：配置坏了直接抛，不静默退回内置镜像。
    /// </summary>
    public sealed class JsonStarMapSource : IStarMapDefinitionSource
    {
        private readonly StarMapDefinition _definition;

        public JsonStarMapSource(string contentRoot, string mapId = "map.sector_01")
        {
            if (string.IsNullOrEmpty(contentRoot) || !Directory.Exists(contentRoot))
                throw new ArgumentException("内容目录不存在: " + (contentRoot ?? "(null)"), nameof(contentRoot));

            string dir = Path.Combine(contentRoot, "star-maps");
            if (!Directory.Exists(dir))
                throw new InvalidOperationException("星图配置目录不存在: " + dir);
            string[] files = Directory.GetFiles(dir, "*.json");
            if (files.Length == 0)
                throw new InvalidOperationException("星图配置目录里没有任何 JSON: " + dir);

            ContentJsonValue matched = default;
            bool found = false;
            foreach (var file in files)
            {
                ContentJsonValue root;
                try { root = ContentJsonValue.Parse(File.ReadAllText(file)); }
                catch (Exception ex) { throw new InvalidOperationException("星图配置解析失败 " + file + ": " + ex.Message, ex); }

                var id = GetString(root, "id");
                if (string.IsNullOrEmpty(mapId) || id == mapId)
                { matched = root; found = true; break; }
            }
            if (!found)
                throw new InvalidOperationException("星图配置目录里没有 id=" + mapId + " 的星图");

            try { _definition = Parse(matched); }
            catch (Exception ex) { throw new InvalidOperationException("星图配置无效: " + ex.Message, ex); }
        }

        public StarMapDefinition Get() => _definition;

        private static StarMapDefinition Parse(ContentJsonValue root)
        {
            var definition = new StarMapDefinition
            {
                Id = RequireString(root, "id", "star-map"),
                Title = GetString(root, "title"),
                Subtitle = GetString(root, "subtitle"),
                HubNodeId = RequireString(root, "hubNodeId", "star-map")
            };

            if (!root.TryGetProperty("nodes", out var nodes) || nodes.ValueKind != ContentJsonKind.Array)
                throw new FormatException("star-map.nodes 必须是数组");
            var parsedNodes = new List<StarMapNodeDefinition>();
            foreach (var node in nodes.EnumerateArray())
            {
                parsedNodes.Add(new StarMapNodeDefinition
                {
                    SystemId = RequireString(node, "id", "star-map.nodes"),
                    Name = RequireString(node, "name", "star-map.nodes"),
                    Kind = GetString(node, "kind"),
                    Description = GetString(node, "description"),
                    Threat = GetString(node, "threat"),
                    X = RequireSingle(node, "x", "star-map.nodes"),
                    Y = RequireSingle(node, "y", "star-map.nodes"),
                    Neighbors = GetStrings(node, "neighbors")
                });
            }
            definition.Nodes = parsedNodes.ToArray();

            if (!root.TryGetProperty("missions", out var missions) || missions.ValueKind != ContentJsonKind.Array)
                throw new FormatException("star-map.missions 必须是数组");
            var parsedMissions = new List<StarMapMissionDefinition>();
            foreach (var mission in missions.EnumerateArray())
            {
                parsedMissions.Add(new StarMapMissionDefinition
                {
                    Key = RequireString(mission, "key", "star-map.missions"),
                    Title = RequireString(mission, "title", "star-map.missions"),
                    Category = GetString(mission, "category"),
                    Difficulty = GetString(mission, "difficulty"),
                    Summary = GetString(mission, "summary"),
                    Objective = RequireString(mission, "objective", "star-map.missions"),
                    RewardHint = GetString(mission, "rewardHint"),
                    MissionId = GetString(mission, "missionId"),
                    StartChoiceId = RequireString(mission, "startChoiceId", "star-map.missions"),
                    TargetSystemId = RequireString(mission, "targetSystemId", "star-map.missions"),
                    RequiredCounterId = GetString(mission, "requiredCounterId"),
                    RequiredCounterValue = TryGetInt(mission, "requiredCounterValue", out var counterValue) ? counterValue : 0,
                    RequiredMerit = TryGetInt(mission, "requiredMerit", out var merit) ? merit : 0,
                    CompletionCounterId = GetString(mission, "completionCounterId"),
                    Order = TryGetInt(mission, "order", out var order) ? order : 0,
                    MarkerOffsetX = TryGetSingle(mission, "markerOffsetX", out var ox) ? ox : 0f,
                    MarkerOffsetY = TryGetSingle(mission, "markerOffsetY", out var oy) ? oy : 0f
                });
            }
            definition.Missions = parsedMissions.ToArray();
            return definition;
        }

        private static string[] GetStrings(ContentJsonValue obj, string key)
        {
            if (obj.ValueKind != ContentJsonKind.Object || !obj.TryGetProperty(key, out var value)
                || value.ValueKind != ContentJsonKind.Array) return new string[0];
            var list = new List<string>();
            foreach (var entry in value.EnumerateArray())
                if (entry.ValueKind == ContentJsonKind.String) list.Add(entry.GetString());
            return list.ToArray();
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

        private static float RequireSingle(ContentJsonValue obj, string key, string where)
        {
            float value;
            if (!TryGetSingle(obj, key, out value)) throw new FormatException(where + " 缺少数值 " + key);
            return value;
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
    }

    /// <summary>
    /// 无 content/ 时的内置星图。只在显式不传内容目录的测试与演示里使用；
    /// 数值应与 content/star-maps/sector-01.json 保持一致，改了那里记得同步。
    /// </summary>
    public sealed class BuiltinStarMapSource : IStarMapDefinitionSource
    {
        private static readonly StarMapDefinition Map = Build();

        public StarMapDefinition Get() => Map;

        private static StarMapDefinition Build()
        {
            return new StarMapDefinition
            {
                Id = "map.sector_01",
                Title = "边境星区 · 第七巡逻区",
                Subtitle = "凯拉星系 / 中州星门 / 陨石带",
                HubNodeId = "ch1.hub",
                Nodes = new[]
                {
                    Node("sys.kaila", "凯拉星系", "home", "安全", 0.46f, 0.54f, "sys.zhongzhou", "sys.huiyu", "sys.luoxia"),
                    Node("sys.zhongzhou", "中州星", "frontier", "低", 0.70f, 0.36f, "sys.kaila", "sys.luanliu"),
                    Node("sys.luoxia", "洛霞星", "colony", "低", 0.28f, 0.32f, "sys.kaila", "sys.luanliu"),
                    Node("sys.huiyu", "灰屿哨站", "outpost", "中", 0.24f, 0.74f, "sys.kaila", "sys.beicang"),
                    Node("sys.beicang", "北沧要塞", "fortress", "中", 0.70f, 0.76f, "sys.huiyu", "sys.kaila"),
                    Node("sys.luanliu", "乱流带", "hazard", "高", 0.50f, 0.16f, "sys.zhongzhou", "sys.luoxia")
                },
                Missions = new[]
                {
                    Mission("patrol_border", "边境巡逻", "巡逻", "低", "sys.kaila", "mission.first_contact",
                        "sortie_patrol", "", 0, 0, "sorties", 1, 0f, 0.03f,
                        "在凯拉星系外围清扫敌方巡逻艇。编成每次不同，是练兵与攒军功最稳的途径。",
                        "击毁边境巡逻编队", "军功 +35 / 信用点 +200"),
                    Mission("convoy_escort", "星带护航", "护航", "中", "sys.zhongzhou", "mission.first_contact",
                        "sortie_convoy", "battlesWon", 1, 0, "convoyRuns", 2, 0.03f, -0.03f,
                        "护送运输舰穿过中州星门附近的陨石带。敌人会抢先占据射击阵位，别只顾追击。",
                        "保护运输舰抵达星门", "信用点 +300 / 声望提升"),
                    Mission("officer_trial", "军官考核", "考核", "高", "sys.beicang", "mission.first_contact",
                        "seek_promotion", "battlesWon", 3, 100, "", 3, -0.03f, 0.03f,
                        "北沧要塞的考官在观察席上看着。这一仗决定你是否能拿到少尉军衔与独立连队。",
                        "在考核战中取胜", "少尉军衔 / 独立连队"),
                    Mission("transfer_front", "申请调离前线", "调职", "—", "sys.huiyu", "",
                        "request_transfer", "battlesLost", 2, 0, "", 4, -0.03f, -0.03f,
                        "连续失利后，军部愿意批准调离。灰屿哨站会接收你，也可能只是换一种流放。",
                        "提交调离申请，进入调职结局", "另一条人生路线")
                }
            };
        }

        private static StarMapNodeDefinition Node(string id, string name, string kind, string threat,
            float x, float y, params string[] neighbors)
        {
            return new StarMapNodeDefinition
            {
                SystemId = id, Name = name, Kind = kind, Threat = threat,
                X = x, Y = y, Neighbors = neighbors
            };
        }

        private static StarMapMissionDefinition Mission(string key, string title, string category,
            string difficulty, string target, string missionId, string startChoice, string counter, int counterValue,
            int merit, string completionCounter, int order, float offsetX, float offsetY,
            string summary, string objective, string reward)
        {
            return new StarMapMissionDefinition
            {
                Key = key, Title = title, Category = category, Difficulty = difficulty,
                TargetSystemId = target, MissionId = missionId, StartChoiceId = startChoice,
                RequiredCounterId = counter, RequiredCounterValue = counterValue, RequiredMerit = merit,
                CompletionCounterId = completionCounter, Order = order,
                MarkerOffsetX = offsetX, MarkerOffsetY = offsetY,
                Summary = summary, Objective = objective, RewardHint = reward
            };
        }
    }
}
