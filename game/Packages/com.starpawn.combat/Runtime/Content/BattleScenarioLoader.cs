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
            if (objective != "DestroyAll" && objective != "Survive")
                throw scenario.Invalid("objective", "不支持目标 " + objective);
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
            var spec = new BattleStartSpec
            {
                BattleId = new EntityId("battle." + Guid.NewGuid().ToString("N")),
                ScenarioId = id, Title = scenario.String("title"), MissionId = scenario.String("missionId"),
                OriginSystemId = hasSystem ? systemId : default(EntityId),
                TargetSystemId = hasSystem ? systemId : default(EntityId),
                Starlight01 = starlight01,
                Allies = Entries(scenario.Items("allies"), spawns, usedSlots, ships),
                Enemies = Entries(scenario.Items("enemies"), spawns, usedSlots, ships),
                BattlefieldLayout = layoutId, BattlefieldCenterKm = layout.Vector("centerKm"),
                BattlefieldRadiusKm = layout.Positive("radiusKm"),
                Obstacles = layout.Items("obstacles").Select(o => new BattlefieldObstacle(
                    new EntityId(o.String("id")), o.Vector("positionKm"), o.Positive("radiusKm"))).ToArray(),
                Waypoints = layout.OptionalItems("waypoints").Select(p => new BattlefieldWaypoint(
                    p.String("id"), p.String("label"), p.Vector("positionKm"))).ToArray(),
                ScanAtStart = scenario.Boolean("scanAtStart"),
                Objective = new BattleObjective { Kind = objective, TimeLimitSeconds = scenario.Positive("timeLimitSeconds") },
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
                " objective=" + spec.Objective.Kind + "/" + Number(spec.Objective.TimeLimitSeconds) +
                " bounds=" + Vector(spec.BattlefieldCenterKm.X, spec.BattlefieldCenterKm.Y, spec.BattlefieldCenterKm.Z) + "/" + Number(spec.BattlefieldRadiusKm) +
                " allies=" + string.Join(";", spec.Allies.Select(Ship)) + " enemies=" + string.Join(";", spec.Enemies.Select(Ship)) +
                " obstacles=" + string.Join(";", spec.Obstacles.Select(o => o.Id + "@" + Vector(o.PositionKm.X, o.PositionKm.Y, o.PositionKm.Z) + "/" + Number(o.RadiusKm))) +
                " waypoints=" + string.Join(";", spec.Waypoints.Select(p => p.Id + "@" + Vector(p.PositionKm.X, p.PositionKm.Y, p.PositionKm.Z))) +
                " skills=" + string.Join(",", (spec.SkillUnits ?? Array.Empty<SkillUnitDefinition>()).Select(s => s.Id)) +
                " countermeasures=" + string.Join(",", (spec.Countermeasures ?? Array.Empty<CountermeasureDefinition>()).Select(c => c.Id));
        }

        private static JsonObject Read(string root, string folder, string prefix, string id)
        {
            if (string.IsNullOrEmpty(id) || !id.StartsWith(prefix, StringComparison.Ordinal) || id.Length == prefix.Length ||
                id.Substring(prefix.Length).Any(c => !(c >= 'a' && c <= 'z' || c >= '0' && c <= '9' || c == '_')))
                throw new FormatException(folder + ": 无效 ID " + id);
            string path = Path.Combine(root, folder, id.Substring(prefix.Length).Replace('_', '-') + ".json");
            if (!MiniJson.TryParse(File.ReadAllText(path), out var value, out var error))
                throw new FormatException(path + ": " + error);
            var json = new JsonObject(path, value);
            if (json.String("id") != id) throw json.Invalid("id", "预期 " + id);
            return json;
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
            public bool Boolean(string key) => Get(key) is bool b ? b : throw Invalid(key, "预期布尔值");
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
}
