using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using StarPawn.Combat.Contracts;
using StarPawn.Foundation;

namespace StarPawn.Combat.Content
{
    public static class BattleScenarioLoader
    {
        public const string BorderRecon = "scenario.border_recon";
        public const string ConvoyEscort = "scenario.convoy_escort";
        public const string OfficerTrial = "scenario.officer_trial";
        private const float Deg2Rad = 0.017453292f;

        public static BattleStartSpec Load(string root, string id, IShipStatsSource ships,
            ISkillUnitSource skills, ICountermeasureSource countermeasures, int? seed = null,
            IStarlightSource starlight = null)
        {
            var scenario = Read(root, "battles", "scenario.", id);
            string layoutId = scenario.String("battlefieldId");
            var layout = Read(root, "battlefields", "battlefield.", layoutId);
            var spawns = layout.Object("spawns");
            var usedSlots = new HashSet<string>(StringComparer.Ordinal);
            string objective = scenario.String("objective");
            if (!BattleContractRules.TryParseLegacyMode(objective, out var mode) ||
                mode == BattleMode.Unspecified)
                throw scenario.Invalid("objective", "不支持目标 " + objective);
            BattleRoute route = null;
            if (scenario.TryObject("route", out var routeJson))
                route = ParseRoute(routeJson);
            EnemyReinforcementRule reinforcement = null;
            if (scenario.TryObject("reinforcements", out var reinforcementJson))
                reinforcement = ParseReinforcements(reinforcementJson, ships);
            // 星图接入：关卡可选 systemId；查到星系就写 Origin/Target 与恒星光照（仿真输入）。
            // 未配 systemId 或星图无此节点时保留 spec 缺省值，旧关卡行为不变。
            EntityId systemId = default;
            bool hasSystem = scenario.TryString("systemId", out string systemText);
            if (hasSystem) systemId = new EntityId(systemText);
            float starlight01 = BattleRules.DefaultStarlight01;
            StarMapLightSource mapLight = null;
            if (hasSystem)
            {
                var light = starlight ?? new StarMapLightSource(root);
                if (light.TryGet(systemId, out var value)) starlight01 = value;
                mapLight = light as StarMapLightSource;
            }
            var allies = Entries(scenario.Items("allies"), spawns, usedSlots, ships).ToList();
            FleetEntry transport = null;
            if (scenario.TryObject("transport", out var transportJson))
            {
                transport = ParseTransport(transportJson, route, ships);
                if (allies.Exists(a => a.ShipId == transport.ShipId))
                    throw transportJson.Invalid("id", "运输舰 ID 与友军重复: " + transport.ShipId);
                allies.Add(transport);
            }
            EntityId targetId = default(EntityId);
            if (scenario.TryString("objectiveTarget", out string targetText))
                targetId = new EntityId(targetText);
            else if (transport != null && (mode == BattleMode.Escort || mode == BattleMode.Breakthrough))
                targetId = transport.ShipId;
            var enemyEntries = Entries(scenario.Items("enemies"), spawns, usedSlots, ships);

            var spec = new BattleStartSpec
            {
                BattleId = new EntityId("battle." + Guid.NewGuid().ToString("N")),
                ScenarioId = id, Title = scenario.String("title"), MissionId = scenario.String("missionId"),
                OriginSystemId = hasSystem ? systemId : default(EntityId),
                TargetSystemId = hasSystem ? systemId : default(EntityId),
                Starlight01 = starlight01,
                Allies = allies.ToArray(),
                Enemies = enemyEntries,
                BattlefieldLayout = layoutId, BattlefieldCenterKm = layout.Vector("centerKm"),
                BattlefieldRadiusKm = layout.Positive("radiusKm"),
                Obstacles = layout.Items("obstacles").Select(o => new BattlefieldObstacle(
                    new EntityId(o.String("id")), o.Vector("positionKm"), o.Positive("radiusKm"))).ToArray(),
                Waypoints = layout.OptionalItems("waypoints").Select(p => new BattlefieldWaypoint(
                    p.String("id"), p.String("label"), p.Vector("positionKm"))).ToArray(),
                ScanAtStart = scenario.Boolean("scanAtStart"),
                EnemyReinforcement = reinforcement,
                Objective = new BattleObjective
                {
                    Kind = BattleContractRules.ModeToKind(mode),
                    Mode = mode,
                    TargetId = targetId,
                    TimeLimitSeconds = scenario.Positive("timeLimitSeconds"),
                    Route = route
                },
                MaxAllyShips = scenario.PositiveInteger("maxAllyShips"),
                MaxAllyFlagships = scenario.OptionalInteger("maxAllyFlagships", 0),
                RandomSeed = seed ?? scenario.Integer("seed"), FixedStep = 1f / 30f,
                SkillUnits = skills?.All, Countermeasures = countermeasures?.All
            };
            if (mapLight != null) spec.BindStarField(mapLight.FindPrimary(systemId), mapLight.ForBattle(systemId));
            var check = BattleRules.ValidateSpec(spec);
            if (!check.Success) throw new FormatException(scenario.Path + " / " + layout.Path + ": " + check.Error);
            return spec;
        }

        /// <summary>只加载场景文件存在且格式合法的关卡；未配置该 ID 时返回 false。</summary>
        public static bool TryLoad(string root, string id, IShipStatsSource ships,
            ISkillUnitSource skills, ICountermeasureSource countermeasures, out BattleStartSpec spec,
            int? seed = null, IStarlightSource starlight = null)
        {
            spec = null;
            string path;
            if (!TryGetPath(root, "battles", "scenario.", id, out path) || !File.Exists(path)) return false;
            spec = Load(root, id, ships, skills, countermeasures, seed, starlight);
            return true;
        }

        private static FleetEntry ParseTransport(JsonObject transport, BattleRoute route, IShipStatsSource ships)
        {
            if (route == null || route.Waypoints == null || route.Waypoints.Length < 2)
                throw transport.Invalid("route", "运输舰需要提供至少两个航点的航线");
            string definition = transport.String("ship");
            if (!ships.TryGet(definition, out var stats))
                throw transport.Invalid("ship", "未知舰型 " + definition);
            SquadRole role = SquadRole.Carrier;
            if (transport.TryString("role", out string roleText))
            {
                if (!Enum.TryParse(roleText, out role) || !Enum.IsDefined(typeof(SquadRole), role))
                    throw transport.Invalid("role", "未知舰队角色");
            }
            int squad = transport.OptionalInteger("squad", 0);
            Vec3 start = route.Waypoints[0];
            Vec3 dir = route.Waypoints[1] - start;
            if (dir.SqrLength < 1e-8f) dir = new Vec3(0f, 0f, 1f);
            dir = dir.Normalized;
            float yaw = (float)Math.Atan2(dir.X, dir.Z) / Deg2Rad;
            float pitch = -(float)Math.Asin(Math.Max(-1f, Math.Min(1f, dir.Y))) / Deg2Rad;
            return new FleetEntry
            {
                ShipId = new EntityId(transport.String("id")),
                DefinitionId = new ContentId(definition),
                SquadIndex = squad,
                Role = role,
                AutoFire = false,
                IsTransport = true,
                FollowRoute = true,
                Stats = stats,
                InheritedHull01 = 1f,
                Spawn = new SpawnPoint(start.X, start.Y, start.Z, yaw, pitch, 0f)
            };
        }

        private static EnemyReinforcementRule ParseReinforcements(JsonObject obj, IShipStatsSource ships)
        {
            var rule = new EnemyReinforcementRule
            {
                Enabled = obj.OptionalBoolean("enabled", true),
                TargetAliveEnemies = obj.OptionalInteger("targetAliveEnemies", 2),
                MinDelaySeconds = obj.OptionalPositive("minDelaySeconds", 8f),
                MaxDelaySeconds = obj.OptionalPositive("maxDelaySeconds", 20f),
                MinSpawnDistanceKm = obj.OptionalPositive("spawnMinDistanceKm", 120f),
                MaxSpawnDistanceKm = obj.OptionalPositive("spawnMaxDistanceKm", 260f),
                MaxSpawns = obj.OptionalInteger("maxSpawns", 0)
            };
            var pool = obj.Strings("shipPool");
            if (!rule.Enabled) return rule;
            if (pool.Length == 0)
                throw obj.Invalid("shipPool", "启用敌军增援时至少需要一个舰型");
            var templates = new List<FleetEntry>();
            for (int i = 0; i < pool.Length; i++)
            {
                string definition = pool[i];
                if (!ships.TryGet(definition, out var stats))
                    throw obj.Invalid("shipPool", "未知舰型 " + definition);
                templates.Add(new FleetEntry
                {
                    ShipId = new EntityId("reinforcement.template." + i),
                    DefinitionId = new ContentId(definition),
                    Role = SquadRole.Flagship,
                    SquadIndex = 0,
                    AutoFire = false,
                    Stats = stats,
                    InheritedHull01 = 1f
                });
            }
            rule.Templates = templates.ToArray();
            return rule;
        }

        private static BattleRoute ParseRoute(JsonObject route)
        {
            var points = route.VectorList("waypoints");
            if (points.Length < 2)
                throw route.Invalid("waypoints", "航线至少需要两个航点");
            string routeId = "route";
            if (route.TryString("id", out string id) && !string.IsNullOrEmpty(id)) routeId = id;
            else if (route.TryString("routeId", out string legacyId) && !string.IsNullOrEmpty(legacyId)) routeId = legacyId;
            return new BattleRoute
            {
                RouteId = routeId,
                Waypoints = points,
                ArrivalRadiusKm = route.OptionalPositive("arrivalRadiusKm", 15f)
            };
        }

        private static FleetEntry[] Entries(IEnumerable<JsonObject> entries, JsonObject spawns,
            HashSet<string> usedSlots, IShipStatsSource ships)
        {
            return entries.Select(entry =>
            {
                string definition = entry.String("ship");
                if (!ships.TryGet(definition, out var stats)) throw entry.Invalid("ship", "未知舰型 " + definition);
                if (!Enum.TryParse(entry.String("role"), out SquadRole role) || !Enum.IsDefined(typeof(SquadRole), role))
                    throw entry.Invalid("role", "未知舰队角色");
                string slot = entry.String("spawn");
                if (!usedSlots.Add(slot)) throw entry.Invalid("spawn", "出生槽重复使用 " + slot);
                var p = spawns.Numbers(slot, 6);
                return new FleetEntry
                {
                    ShipId = new EntityId(entry.String("id")), DefinitionId = new ContentId(definition),
                    SquadIndex = entry.Integer("squad"), Role = role, AutoFire = role == SquadRole.Escort,
                    Stats = stats, InheritedHull01 = 1f,
                    Spawn = new SpawnPoint(p[0], p[1], p[2], p[3], p[4], p[5])
                };
            }).ToArray();
        }

        public static string Describe(BattleStartSpec spec)
        {
            string Number(float n) => n.ToString("G7", CultureInfo.InvariantCulture);
            string Vector(float x, float y, float z) => Number(x) + "," + Number(y) + "," + Number(z);
            string Ship(FleetEntry e) => e.ShipId + "/" + e.DefinitionId + "/" + e.Role + "/" + e.SquadIndex +
                "@" + Vector(e.Spawn.X, e.Spawn.Y, e.Spawn.Z) + "/" + Vector(e.Spawn.Yaw, e.Spawn.Pitch, e.Spawn.Roll);
            return spec.ScenarioId + " system=" + (spec.TargetSystemId.IsEmpty ? "(none)" : spec.TargetSystemId.ToString()) +
                " starlight=" + Number(spec.Starlight01) + " seed=" + spec.RandomSeed + " dt=" + Number(spec.FixedStep) +
                " maxAllies=" + spec.MaxAllyShips + "/" + spec.MaxAllyFlagships +
                " objective=" + spec.Objective.Kind + "/" + spec.Objective.Mode + "/" +
                (spec.Objective.TargetId.IsEmpty ? "(none)" : spec.Objective.TargetId.ToString()) + "/" +
                Number(spec.Objective.TimeLimitSeconds) +
                " route=" + (spec.Objective.Route == null ? "(none)" :
                    spec.Objective.Route.RouteId + "@" + Number(spec.Objective.Route.ArrivalRadiusKm) + ":" +
                    string.Join(";", spec.Objective.Route.Waypoints.Select(p => Vector(p.X, p.Y, p.Z)))) +
                " reinforcements=" + (spec.EnemyReinforcement == null || !spec.EnemyReinforcement.Enabled
                    ? "(none)"
                    : spec.EnemyReinforcement.TargetAliveEnemies + "@" +
                      Number(spec.EnemyReinforcement.MinDelaySeconds) + ".." + Number(spec.EnemyReinforcement.MaxDelaySeconds) +
                      ":" + spec.EnemyReinforcement.Templates.Length) +
                " bounds=" + Vector(spec.BattlefieldCenterKm.X, spec.BattlefieldCenterKm.Y, spec.BattlefieldCenterKm.Z) + "/" + Number(spec.BattlefieldRadiusKm) +
                " allies=" + string.Join(";", spec.Allies.Select(Ship)) + " enemies=" + string.Join(";", spec.Enemies.Select(Ship)) +
                " obstacles=" + string.Join(";", spec.Obstacles.Select(o => o.Id + "@" + Vector(o.PositionKm.X, o.PositionKm.Y, o.PositionKm.Z) + "/" + Number(o.RadiusKm))) +
                " waypoints=" + string.Join(";", spec.Waypoints.Select(p => p.Id + "@" + Vector(p.PositionKm.X, p.PositionKm.Y, p.PositionKm.Z))) +
                " skills=" + string.Join(",", (spec.SkillUnits ?? Array.Empty<SkillUnitDefinition>()).Select(s => s.Id)) +
                " countermeasures=" + string.Join(",", (spec.Countermeasures ?? Array.Empty<CountermeasureDefinition>()).Select(c => c.Id));
        }

        private static JsonObject Read(string root, string folder, string prefix, string id)
        {
            string path;
            if (!TryGetPath(root, folder, prefix, id, out path))
                throw new FormatException(folder + ": 无效 ID " + id);
            if (!File.Exists(path))
                throw new FileNotFoundException("缺少配置: " + path, path);
            if (!MiniJson.TryParse(File.ReadAllText(path), out var value, out var error))
                throw new FormatException(path + ": " + error);
            var json = new JsonObject(path, value);
            if (json.String("id") != id) throw json.Invalid("id", "预期 " + id);
            return json;
        }

        private static bool TryGetPath(string root, string folder, string prefix, string id, out string path)
        {
            path = null;
            if (string.IsNullOrEmpty(root) || string.IsNullOrEmpty(id) ||
                !id.StartsWith(prefix, StringComparison.Ordinal) || id.Length == prefix.Length ||
                id.Substring(prefix.Length).Any(c => !(c >= 'a' && c <= 'z' || c >= '0' && c <= '9' || c == '_')))
                return false;
            path = Path.Combine(root, folder, id.Substring(prefix.Length).Replace('_', '-') + ".json");
            return true;
        }

        private sealed class JsonObject
        {
            public string Path { get; }
            private readonly Dictionary<string, object> _fields;

            public JsonObject(string path, object value)
            {
                Path = path;
                _fields = value as Dictionary<string, object> ?? throw Invalid("", "预期对象");
            }

            public FormatException Invalid(string key, string message) => new FormatException(Path + " " + key + ": " + message);
            private object Get(string key) => _fields.TryGetValue(key, out var value) ? value : throw Invalid(key, "缺少字段");
            public string String(string key) => Get(key) is string s && !string.IsNullOrWhiteSpace(s) ? s : throw Invalid(key, "预期非空字符串");
            public bool TryString(string key, out string value)
            {
                if (_fields.TryGetValue(key, out object v) && v is string s && !string.IsNullOrWhiteSpace(s))
                { value = s; return true; }
                value = null; return false;
            }
            public bool TryObject(string key, out JsonObject value)
            {
                if (_fields.TryGetValue(key, out object v) && v is Dictionary<string, object>)
                {
                    value = new JsonObject(Path + " " + key, v);
                    return true;
                }
                value = null; return false;
            }
            public bool Boolean(string key) => Get(key) is bool b ? b : throw Invalid(key, "预期布尔值");
            public bool OptionalBoolean(string key, bool fallback)
            {
                if (!_fields.TryGetValue(key, out object value)) return fallback;
                return value is bool b ? b : throw Invalid(key, "预期布尔值");
            }
            public string[] Strings(string key)
            {
                var items = Array(key);
                var result = new string[items.Count];
                for (int i = 0; i < items.Count; i++)
                    result[i] = items[i] is string s && !string.IsNullOrWhiteSpace(s)
                        ? s : throw Invalid(key, "预期非空字符串: " + i);
                return result;
            }
            public int Integer(string key) => Get(key) is double n && n >= int.MinValue && n <= int.MaxValue && Math.Truncate(n) == n
                ? (int)n : throw Invalid(key, "预期整数");
            public int PositiveInteger(string key)
            {
                int n = Integer(key);
                return n > 0 ? n : throw Invalid(key, "预期正整数");
            }
            public int OptionalInteger(string key, int fallback)
            {
                if (!_fields.TryGetValue(key, out object value)) return fallback;
                if (value is double n && !double.IsNaN(n) && !double.IsInfinity(n) &&
                    n >= 0 && n <= int.MaxValue && Math.Truncate(n) == n) return (int)n;
                throw Invalid(key, "预期非负整数");
            }
            private float Number(string key, object value) => value is double n && !double.IsNaN(n) && Math.Abs(n) <= float.MaxValue
                ? (float)n : throw Invalid(key, "预期有限数值");
            public float Positive(string key)
            {
                float n = Number(key, Get(key));
                return n > 0f ? n : throw Invalid(key, "数值必须为正");
            }
            public float OptionalPositive(string key, float fallback)
            {
                if (!_fields.TryGetValue(key, out object value)) return fallback;
                float n = Number(key, value);
                return n > 0f ? n : throw Invalid(key, "数值必须为正");
            }
            public Vec3[] VectorList(string key)
            {
                var items = Array(key);
                var result = new Vec3[items.Count];
                for (int i = 0; i < items.Count; i++)
                {
                    var item = items[i] as List<object>;
                    if (item == null || item.Count != 3)
                        throw Invalid(key, "每个航点必须是 3 个数值: " + i);
                    result[i] = new Vec3(Number(key, item[0]), Number(key, item[1]), Number(key, item[2]));
                }
                return result;
            }
            private List<object> Array(string key) => Get(key) as List<object> ?? throw Invalid(key, "预期数组");
            public JsonObject Object(string key) => new JsonObject(Path + " " + key, Get(key));
            public IEnumerable<JsonObject> Items(string key) => Array(key).Select((value, i) => new JsonObject(Path + " " + key + "[" + i + "]", value));
            public IEnumerable<JsonObject> OptionalItems(string key) => _fields.ContainsKey(key) ? Items(key) : Enumerable.Empty<JsonObject>();
            public float[] Numbers(string key, int count)
            {
                var items = Array(key);
                if (items.Count != count) throw Invalid(key, "预期 " + count + " 个数值");
                return items.Select(n => Number(key, n)).ToArray();
            }
            public Vec3 Vector(string key)
            {
                var n = Numbers(key, 3);
                return new Vec3(n[0], n[1], n[2]);
            }
        }
    }

    /// <summary>content/battles 场景源：按 ScenarioId 延迟加载，供应用层从剧情/星图接入关卡。</summary>
    public sealed class BattleScenarioCatalog : IBattleScenarioSource
    {
        private readonly string _root;
        private readonly IShipStatsSource _ships;
        private readonly ISkillUnitSource _skills;
        private readonly ICountermeasureSource _countermeasures;
        private readonly IStarlightSource _starlight;

        public BattleScenarioCatalog(string root, IShipStatsSource ships,
            ISkillUnitSource skills, ICountermeasureSource countermeasures, IStarlightSource starlight = null)
        {
            _root = root;
            _ships = ships;
            _skills = skills;
            _countermeasures = countermeasures;
            _starlight = starlight;
        }

        public bool TryGet(string scenarioId, out BattleStartSpec spec)
        {
            spec = null;
            if (string.IsNullOrEmpty(scenarioId) || string.IsNullOrEmpty(_root)) return false;
            return BattleScenarioLoader.TryLoad(_root, scenarioId, _ships, _skills, _countermeasures,
                out spec, starlight: _starlight);
        }
    }
}
