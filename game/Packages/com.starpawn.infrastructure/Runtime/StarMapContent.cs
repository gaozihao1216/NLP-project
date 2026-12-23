// 星图内容源：content/star-maps/*.json 的结构化解析，以及无内容目录时的内置镜像。
// 校验由 BasicContentValidator 负责；这里只负责把已通过校验的字段搬进契约对象。
using System;
using System.Collections.Generic;
using System.IO;
using StarPawn.Combat.Contracts;
using StarPawn.Combat.Content;
using StarPawn.Foundation;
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
                HubNodeId = RequireString(root, "hubNodeId", "star-map"),
                WorldSeed = TryGetInt(root, "worldSeed", out var worldSeed) ? worldSeed : 20261222,
                WorldStarCount = TryGetInt(root, "worldStarCount", out var starCount) ? starCount : 1600
            };

            if (!root.TryGetProperty("nodes", out var nodes) || nodes.ValueKind != ContentJsonKind.Array)
                throw new FormatException("star-map.nodes 必须是数组");
            var parsedNodes = new List<StarMapNodeDefinition>();
            foreach (var node in nodes.EnumerateArray())
            {
                float x = RequireSingle(node, "x", "star-map.nodes");
                float y = RequireSingle(node, "y", "star-map.nodes");
                var primary = StarMapLightSource.ParsePrimary(node.AsObject());
                parsedNodes.Add(new StarMapNodeDefinition
                {
                    SystemId = RequireString(node, "id", "star-map.nodes"),
                    Name = RequireString(node, "name", "star-map.nodes"),
                    Kind = GetString(node, "kind"),
                    Description = GetString(node, "description"),
                    Threat = GetString(node, "threat"),
                    X = x,
                    Y = y,
                    WorldX = TryGetSingle(node, "worldX", out var wx) ? wx : (x - 0.5f) * 100f,
                    WorldY = TryGetSingle(node, "worldY", out var wy) ? wy : 0f,
                    WorldZ = TryGetSingle(node, "worldZ", out var wz) ? wz : (y - 0.5f) * 100f,
                    StarClass = GetString(node, "starClass"),
                    BattlefieldId = GetString(node, "battlefieldId"),
                    PrimaryStar = primary,
                    Starlight01 = (TryGetSingle(node, "starlight01", out var light) ? light : 0.6f),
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
                    BattlefieldId = GetString(mission, "battlefieldId"),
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
            definition.RefreshStarlight();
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
            var definition = new StarMapDefinition
            {
                Id = "map.sector_01",
                Title = "边境星区 · 第七巡逻区",
                Subtitle = "凯拉星系 / 中州星门 / 陨石带",
                HubNodeId = "ch1.hub",
                WorldSeed = 20261222,
                WorldStarCount = 1600,
                Nodes = new[]
                {
                    Node("sys.kaila", "凯拉星系", "home", "安全", -4f, 2.5f, 6f, "G2V", "battlefield.kaila_orbit", 0.75f, 0.46f, 0.54f, "sys.zhongzhou", "sys.huiyu", "sys.luoxia"),
                    Node("sys.zhongzhou", "中州星", "frontier", "低", 34f, -3f, -14f, "K1III", "battlefield.zhongzhou_gate", 0.30f, 0.70f, 0.36f, "sys.kaila", "sys.luanliu"),
                    Node("sys.luoxia", "洛霞星", "colony", "低", -38f, 4f, -18f, "F5V", "battlefield.luoxia_mine", 0.64f, 0.28f, 0.32f, "sys.kaila", "sys.luanliu"),
                    Node("sys.huiyu", "灰屿哨站", "outpost", "中", -42f, -6f, 30f, "M3V", "battlefield.huiyu_outpost", 0.20f, 0.24f, 0.74f, "sys.kaila", "sys.beicang"),
                    Node("sys.beicang", "北沧要塞", "fortress", "中", 30f, 5f, 34f, "B7IV", "battlefield.beicang_fort", 0.90f, 0.70f, 0.76f, "sys.huiyu", "sys.kaila"),
                    Node("sys.luanliu", "乱流带", "hazard", "高", 2f, -1.5f, -42f, "A2V", "battlefield.luanliu_turbulence", 0.42f, 0.50f, 0.16f, "sys.zhongzhou", "sys.luoxia")
                },
                Missions = new[]
                {
                    Mission("patrol_border", "边境巡逻", "巡逻", "低", "sys.kaila", "battlefield.kaila_orbit", "mission.first_contact",
                        "sortie_patrol", "", 0, 0, "sorties", 1, 0f, 0.03f,
                        "在凯拉星系外围清扫敌方巡逻艇。编成每次不同，是练兵与攒军功最稳的途径。",
                        "击毁边境巡逻编队", "军功 +35 / 信用点 +200"),
                    Mission("convoy_escort", "星带护航", "护航", "中", "sys.zhongzhou", "battlefield.zhongzhou_escort", "mission.first_contact",
                        "sortie_convoy", "battlesWon", 1, 0, "convoyRuns", 2, 0.03f, -0.03f,
                        "护送运输舰穿过中州星门附近的陨石带。敌人会抢先占据射击阵位，别只顾追击。",
                        "保护运输舰抵达星门", "信用点 +300"),
                    Mission("officer_trial", "军官考核", "考核", "高", "sys.beicang", "battlefield.beicang_fort", "mission.first_contact",
                        "seek_promotion", "battlesWon", 3, 100, "", 3, -0.03f, 0.03f,
                        "北沧要塞的考官在观察席上看着。这一仗决定你是否能拿到少尉军衔与独立连队。",
                        "在考核战中取胜", "少尉军衔 / 独立连队"),
                    Mission("transfer_front", "申请调离前线", "调职", "—", "sys.huiyu", "battlefield.huiyu_outpost", "",
                        "request_transfer", "battlesLost", 2, 0, "", 4, -0.03f, -0.03f,
                        "连续失利后，军部愿意批准调离。灰屿哨站会接收你，也可能只是换一种流放。",
                        "提交调离申请，进入调职结局", "另一条人生路线")
                }
            };
            definition.RefreshStarlight();
            return definition;
        }

        private static PrimaryStar BuiltinPrimary(string id, string spectral)
        {
            switch (id)
            {
                case "sys.kaila": return new PrimaryStar("star.kaila.a", id, "凯拉 A", spectral,
                    33, 695700, 5772, 2.837229, 3.347512, -7.065470);
                case "sys.zhongzhou": return new PrimaryStar("star.zhongzhou.a", id, "中州 A", spectral,
                    15, 6960000, 4650, -82.1934117, 14.5550833, 17.9798088);
                case "sys.luoxia": return new PrimaryStar("star.luoxia.a", id, "洛霞 A", spectral,
                    16, 940000, 6550, 9.4411028, 10.3547579, 7.0046891);
                case "sys.huiyu": return new PrimaryStar("star.huiyu.a", id, "灰屿 A", spectral,
                    28, 245000, 3400, 1.5666562, -0.5483297, -1.0574929);
                case "sys.beicang": return new PrimaryStar("star.beicang.a", id, "北沧 A", spectral,
                    53, 2600000, 13000, -51.7296732, 119.2656353, -61.7882207);
                case "sys.luanliu": return new PrimaryStar("star.luanliu.a", id, "乱流 A", spectral,
                    32, 1480000, 9000, -24.3183713, -21.4233271, 47.4787249);
                default: return null;
            }
        }

        private static StarMapNodeDefinition Node(string id, string name, string kind, string threat,
            float worldX, float worldY, float worldZ, string starClass, string battlefieldId, float starlight01,
            float x, float y, params string[] neighbors)
        {
            var primary = BuiltinPrimary(id, starClass);
            return new StarMapNodeDefinition
            {
                SystemId = id, Name = name, Kind = kind, Threat = threat,
                WorldX = worldX, WorldY = worldY, WorldZ = worldZ,
                StarClass = starClass, BattlefieldId = battlefieldId, Starlight01 = starlight01,
                PrimaryStar = primary,
                X = x, Y = y, Neighbors = neighbors
            };
        }

        private static StarMapMissionDefinition Mission(string key, string title, string category,
            string difficulty, string target, string battlefieldId, string missionId, string startChoice,
            string counter, int counterValue, int merit, string completionCounter, int order, float offsetX, float offsetY,
            string summary, string objective, string reward)
        {
            return new StarMapMissionDefinition
            {
                Key = key, Title = title, Category = category, Difficulty = difficulty,
                TargetSystemId = target, BattlefieldId = battlefieldId, MissionId = missionId, StartChoiceId = startChoice,
                RequiredCounterId = counter, RequiredCounterValue = counterValue, RequiredMerit = merit,
                CompletionCounterId = completionCounter, Order = order,
                MarkerOffsetX = offsetX, MarkerOffsetY = offsetY,
                Summary = summary, Objective = objective, RewardHint = reward
            };
        }
    }

    /// <summary>固定副本地图快照源：content/battlefields/*.json。运行期直接消费快照，不再随机生成局部地貌。</summary>
    public sealed class JsonBattlefieldSource : IBattlefieldSource
    {
        private readonly Dictionary<string, BattlefieldLayoutDefinition> _byId =
            new Dictionary<string, BattlefieldLayoutDefinition>(StringComparer.Ordinal);
        private BattlefieldLayoutDefinition[] _all = new BattlefieldLayoutDefinition[0];

        public JsonBattlefieldSource(string contentRoot)
        {
            if (string.IsNullOrEmpty(contentRoot) || !Directory.Exists(contentRoot))
                throw new ArgumentException("内容目录不存在: " + (contentRoot ?? "(null)"), nameof(contentRoot));
            string dir = Path.Combine(contentRoot, "battlefields");
            if (!Directory.Exists(dir))
                throw new InvalidOperationException("战场配置目录不存在: " + dir);
            string[] files = Directory.GetFiles(dir, "*.json");
            if (files.Length == 0)
                throw new InvalidOperationException("战场配置目录里没有任何 JSON: " + dir);
            Array.Sort(files, StringComparer.Ordinal);

            var list = new List<BattlefieldLayoutDefinition>();
            foreach (var file in files)
            {
                ContentJsonValue root;
                try { root = ContentJsonValue.Parse(File.ReadAllText(file)); }
                catch (Exception ex) { throw new InvalidOperationException("战场配置解析失败 " + file + ": " + ex.Message, ex); }
                BattlefieldLayoutDefinition layout;
                try { layout = Parse(root, file); }
                catch (Exception ex) { throw new InvalidOperationException("战场配置无效: " + ex.Message, ex); }
                if (_byId.ContainsKey(layout.Id))
                    throw new InvalidOperationException("战场 id 重复: " + layout.Id);
                _byId[layout.Id] = layout;
                list.Add(layout);
            }
            _all = list.ToArray();
        }

        public BattlefieldLayoutDefinition[] All => _all;

        public bool TryGet(string battlefieldId, out BattlefieldLayoutDefinition layout)
        {
            layout = null;
            if (string.IsNullOrEmpty(battlefieldId)) return false;
            return _byId.TryGetValue(battlefieldId, out layout);
        }

        private static BattlefieldLayoutDefinition Parse(ContentJsonValue root, string where)
        {
            if (root.ValueKind != ContentJsonKind.Object)
                throw new FormatException(where + " 根节点必须是对象");
            string id = RequireString(root, "id", where);
            Vec3 center = RequireVector(root, "centerKm", where);
            float radius = RequirePositive(root, "radiusKm", where);
            int seed = TryGetInt(root, "seed", out var parsedSeed) ? parsedSeed : 0;

            if (!root.TryGetProperty("obstacles", out var obstacles) || obstacles.ValueKind != ContentJsonKind.Array)
                throw new FormatException(where + " 缺少 obstacles 数组");
            var parsedObstacles = new List<BattlefieldObstacle>();
            var obstacleIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in obstacles.EnumerateArray())
            {
                if (entry.ValueKind != ContentJsonKind.Object)
                    throw new FormatException(where + ".obstacles 必须是对象");
                string obstacleId = RequireString(entry, "id", where + ".obstacles");
                if (!obstacleIds.Add(obstacleId))
                    throw new FormatException(where + " 陨石 id 重复: " + obstacleId);
                Vec3 pos = RequireVector(entry, "positionKm", where + ".obstacles");
                float rockRadius = RequirePositive(entry, "radiusKm", where + ".obstacles");
                if (Vec3.Distance(pos, center) + rockRadius > radius)
                    throw new FormatException(where + " 陨石越界: " + obstacleId);
                parsedObstacles.Add(new BattlefieldObstacle(new EntityId(obstacleId), pos, rockRadius));
            }

            var parsedWaypoints = new List<BattlefieldWaypoint>();
            if (root.TryGetProperty("waypoints", out var waypoints))
            {
                if (waypoints.ValueKind != ContentJsonKind.Array)
                    throw new FormatException(where + ".waypoints 必须是数组");
                var waypointIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (var entry in waypoints.EnumerateArray())
                {
                    if (entry.ValueKind != ContentJsonKind.Object)
                        throw new FormatException(where + ".waypoints 必须是对象");
                    string waypointId = RequireString(entry, "id", where + ".waypoints");
                    if (!waypointIds.Add(waypointId))
                        throw new FormatException(where + " 航点 id 重复: " + waypointId);
                    string label = GetString(entry, "label") ?? waypointId;
                    Vec3 pos = RequireVector(entry, "positionKm", where + ".waypoints");
                    if (Vec3.Distance(pos, center) >= radius)
                        throw new FormatException(where + " 航点越界: " + waypointId);
                    parsedWaypoints.Add(new BattlefieldWaypoint(waypointId, label, pos));
                }
            }

            return new BattlefieldLayoutDefinition
            {
                Id = id,
                Name = GetString(root, "name") ?? id,
                CenterKm = center,
                RadiusKm = radius,
                Seed = seed,
                Obstacles = parsedObstacles.ToArray(),
                Waypoints = parsedWaypoints.ToArray()
            };
        }

        private static Vec3 RequireVector(ContentJsonValue obj, string key, string where)
        {
            if (obj.ValueKind != ContentJsonKind.Object || !obj.TryGetProperty(key, out var value)
                || value.ValueKind != ContentJsonKind.Array)
                throw new FormatException(where + " 缺少三维数组 " + key);
            var numbers = new float[3];
            int count = 0;
            foreach (var item in value.EnumerateArray())
            {
                if (count >= 3 || item.ValueKind != ContentJsonKind.Number)
                    throw new FormatException(where + " 的 " + key + " 必须是 3 个数值");
                float n = item.GetSingle();
                if (float.IsNaN(n) || float.IsInfinity(n))
                    throw new FormatException(where + " 的 " + key + " 含非法数值");
                numbers[count++] = n;
            }
            if (count != 3) throw new FormatException(where + " 的 " + key + " 必须是 3 个数值");
            return new Vec3(numbers[0], numbers[1], numbers[2]);
        }

        private static float RequirePositive(ContentJsonValue obj, string key, string where)
        {
            if (obj.ValueKind != ContentJsonKind.Object || !obj.TryGetProperty(key, out var value)
                || value.ValueKind != ContentJsonKind.Number)
                throw new FormatException(where + " 缺少数值 " + key);
            float n = value.GetSingle();
            if (float.IsNaN(n) || float.IsInfinity(n) || n <= 0f)
                throw new FormatException(where + " 的 " + key + " 必须为正");
            return n;
        }

        private static string GetString(ContentJsonValue obj, string key)
            => obj.ValueKind == ContentJsonKind.Object && obj.TryGetProperty(key, out var value)
               && value.ValueKind == ContentJsonKind.String ? value.GetString() : null;

        private static string RequireString(ContentJsonValue obj, string key, string where)
        {
            string value = GetString(obj, key);
            if (string.IsNullOrEmpty(value)) throw new FormatException(where + " 缺少字符串 " + key);
            return value;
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
}
