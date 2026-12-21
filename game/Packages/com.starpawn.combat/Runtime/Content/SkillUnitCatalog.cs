// 技能单位小队配置：content/skill_units/*.json → SkillUnitDefinition。
//
// 职责边界：舰体数值仍只来自 content/ships/*.json；这里只解析 CD、寿命、队规模、
// 阵型间距、领头舰控制方式与锁定权限。调技能节奏不会误改舰体属性。

using System;
using System.Collections.Generic;
using System.IO;
using StarPawn.Combat.Contracts;

namespace StarPawn.Combat.Content
{
    /// <summary>单份技能单位 JSON 的严格解析器。缺字段或类型不对直接报错，不静默补缺省。</summary>
    public static class SkillUnitConfigParser
    {
        public static bool TryParse(string json, IShipStatsSource ships,
            out SkillUnitDefinition definition, out string[] errors)
        {
            definition = null;
            var log = new List<string>();

            object root;
            string jsonError;
            if (!MiniJson.TryParse(json, out root, out jsonError))
            {
                errors = new[] { "JSON 解析失败: " + jsonError };
                return false;
            }
            var top = root as Dictionary<string, object>;
            if (top == null)
            {
                errors = new[] { "根节点必须是对象" };
                return false;
            }

            string id = ReqString(top, "id", log);
            string kindText = ReqString(top, "kind", log);
            string shipId = ReqString(top, "shipDefinitionId", log);
            string ownerShipId = OptString(top, "ownerShipDefinitionId", null);
            UnitKind kind;
            if (!TryUnitKind(kindText, out kind))
                log.Add("kind 必须是 PatrolCraft 或 Wingman，当前 " + kindText);
            string roleText = OptString(top, "role", null);
            SkillUnitRole role;
            if (string.IsNullOrEmpty(roleText) || !TrySkillUnitRole(roleText, out role))
            {
                if (!string.IsNullOrEmpty(roleText)) log.Add("role 未知枚举: " + roleText);
                role = kind == UnitKind.PatrolCraft ? SkillUnitRole.Scout : SkillUnitRole.Escort;
            }
            float cooldown = ReqPositive(top, "cooldownSeconds", log);
            float lifetime = ReqPositive(top, "lifetimeSeconds", log);
            int maxGroups = ReqPositiveInt(top, "maxActiveGroups", log);
            int members = ReqPositiveInt(top, "membersPerGroup", log);
            int expectedMembers = SkillUnitRules.ExpectedMembers(kind);
            if (expectedMembers > 0 && members != expectedMembers)
                log.Add("membersPerGroup 必须等于 SkillUnitRules 常量 " + expectedMembers + "，当前 " + members);
            string deploymentText = ReqString(top, "deploymentMode", log);
            SkillUnitDeployment deployment;
            if (!TryDeploymentMode(deploymentText, out deployment))
                log.Add("deploymentMode 必须是 Squad 或 AreaSpread，当前 " + deploymentText);
            float spacing = ReqNonNegative(top, "formationSpacingKm", log);
            float patrolRadius = ReqNonNegative(top, "patrolRadiusKm", log);
            bool leaderOnly = ReqBool(top, "leaderOnlyControl", log);
            bool unarmed = ReqBool(top, "unarmed", log);
            string lockText = ReqString(top, "lockPermission", log);
            LockPermission lockPermission;
            if (!TryLockPermission(lockText, out lockPermission))
                log.Add("lockPermission 不是合法枚举: " + lockText);

            Dictionary<string, object> offsetObj;
            if (!MiniJson.TryGetObject(top, "spawnOffsetLocalKm", out offsetObj))
                log.Add("缺少 spawnOffsetLocalKm 对象");
            Vec3 offset = offsetObj == null
                ? Vec3.Zero
                : ReqVec3(offsetObj, "spawnOffsetLocalKm", log);

            ResolvedShipStats rawStats = null;
            if (ships == null || !ships.TryGet(shipId, out rawStats) || rawStats == null)
                log.Add("找不到舰体配置: " + shipId);
            // 舰体绑定引用必须存在：拼错 ID 时立即报错，不要拖到运行时 SKILL_OWNER_MISMATCH。
            if (!string.IsNullOrEmpty(ownerShipId))
            {
                ResolvedShipStats ownerStats;
                if (ships == null || !ships.TryGet(ownerShipId, out ownerStats) || ownerStats == null)
                    log.Add("找不到舰体绑定配置: ownerShipDefinitionId=" + ownerShipId);
            }

            if (log.Count > 0)
            {
                errors = log.ToArray();
                return false;
            }

            var stats = unarmed ? rawStats.ForUnarmed() : rawStats;
            if (!unarmed && stats.Turrets.Length == 0)
            {
                errors = new[] { id + ": 非无武器技能单位必须有炮座" };
                return false;
            }

            definition = new SkillUnitDefinition
            {
                Id = id,
                Kind = kind,
                Role = role,
                ShipDefinitionId = shipId,
                OwnerShipDefinitionId = ownerShipId,
                Stats = stats,
                CooldownSeconds = cooldown,
                LifetimeSeconds = lifetime,
                MaxActiveGroups = maxGroups,
                MembersPerGroup = members,
                DeploymentMode = deployment,
                SpawnOffsetLocalKm = offset,
                FormationSpacingKm = spacing,
                PatrolRadiusKm = patrolRadius,
                LeaderOnlyControl = leaderOnly,
                Unarmed = unarmed,
                LockPermission = lockPermission
            };
            errors = new string[0];
            return true;
        }

        private static string ReqString(Dictionary<string, object> node, string key, List<string> log)
        {
            string v;
            if (!MiniJson.TryGetString(node, key, out v) || string.IsNullOrWhiteSpace(v))
            {
                log.Add("缺少或非法字符串字段: " + key);
                return null;
            }
            return v;
        }

        private static string OptString(Dictionary<string, object> node, string key, string fallback)
        {
            string v;
            return MiniJson.TryGetString(node, key, out v) && !string.IsNullOrWhiteSpace(v) ? v : fallback;
        }

        private static bool TrySkillUnitRole(string text, out SkillUnitRole role)
        {
            switch (text.Trim())
            {
                case "Scout": role = SkillUnitRole.Scout; return true;
                case "Guidance": role = SkillUnitRole.Guidance; return true;
                case "Marker": role = SkillUnitRole.Marker; return true;
                case "Escort": role = SkillUnitRole.Escort; return true;
                default: role = SkillUnitRole.Scout; return false;
            }
        }

        private static double ReqNumber(Dictionary<string, object> node, string key, List<string> log)
        {
            double v;
            if (!MiniJson.TryGetNumber(node, key, out v) || double.IsNaN(v) || double.IsInfinity(v))
            {
                log.Add("缺少或非法数值字段: " + key);
                return 0d;
            }
            return v;
        }

        private static float ReqPositive(Dictionary<string, object> node, string key, List<string> log)
        {
            double v = ReqNumber(node, key, log);
            if (v <= 0d) log.Add(key + " 必须大于 0");
            return (float)v;
        }

        private static float ReqNonNegative(Dictionary<string, object> node, string key, List<string> log)
        {
            double v = ReqNumber(node, key, log);
            if (v < 0d) log.Add(key + " 不能为负");
            return (float)v;
        }

        private static int ReqPositiveInt(Dictionary<string, object> node, string key, List<string> log)
        {
            double v = ReqNumber(node, key, log);
            if (v <= 0d || Math.Abs(v - Math.Floor(v)) > 1e-9d)
            {
                log.Add(key + " 必须是正整数");
                return 0;
            }
            return (int)v;
        }

        private static bool ReqBool(Dictionary<string, object> node, string key, List<string> log)
        {
            object v;
            if (!node.TryGetValue(key, out v) || !(v is bool))
            {
                log.Add("缺少或非法布尔字段: " + key);
                return false;
            }
            return (bool)v;
        }

        private static Vec3 ReqVec3(Dictionary<string, object> node, string path, List<string> log)
            => new Vec3(
                (float)ReqNumber(node, "x", log),
                (float)ReqNumber(node, "y", log),
                (float)ReqNumber(node, "z", log));

        private static bool TryUnitKind(string text, out UnitKind kind)
        {
            switch ((text ?? string.Empty).Trim())
            {
                case "PatrolCraft": kind = UnitKind.PatrolCraft; return true;
                case "Wingman": kind = UnitKind.Wingman; return true;
                default: kind = UnitKind.Core; return false;
            }
        }

        private static bool TryDeploymentMode(string text, out SkillUnitDeployment mode)
        {
            switch ((text ?? string.Empty).Trim())
            {
                case "Squad": mode = SkillUnitDeployment.Squad; return true;
                case "AreaSpread": mode = SkillUnitDeployment.AreaSpread; return true;
                default: mode = SkillUnitDeployment.Squad; return false;
            }
        }

        private static bool TryLockPermission(string text, out LockPermission permission)
        {
            switch ((text ?? string.Empty).Trim())
            {
                case "RegularLockable": permission = LockPermission.RegularLockable; return true;
                case "WingmanLockableOnly": permission = LockPermission.WingmanLockableOnly; return true;
                case "AutoSecondaryOnly": permission = LockPermission.AutoSecondaryOnly; return true;
                case "NotLockable": permission = LockPermission.NotLockable; return true;
                default: permission = LockPermission.RegularLockable; return false;
            }
        }
    }

    /// <summary>技能单位配置表。运行时只拿到已解析定义，不接触 JSON。</summary>
    public sealed class SkillUnitCatalog : ISkillUnitSource
    {
        private readonly Dictionary<string, SkillUnitDefinition> _byId;

        private SkillUnitCatalog(Dictionary<string, SkillUnitDefinition> byId)
        {
            _byId = byId ?? new Dictionary<string, SkillUnitDefinition>(StringComparer.Ordinal);
        }

        public SkillUnitDefinition[] All
        {
            get
            {
                var arr = new SkillUnitDefinition[_byId.Count];
                _byId.Values.CopyTo(arr, 0);
                Array.Sort(arr, (a, b) => string.CompareOrdinal(a.Id, b.Id));
                return arr;
            }
        }

        public bool TryGet(string definitionId, out SkillUnitDefinition definition)
        {
            definition = null;
            return !string.IsNullOrEmpty(definitionId) &&
                _byId.TryGetValue(definitionId, out definition);
        }

        public static SkillUnitCatalog LoadDirectory(string dir, IShipStatsSource ships, out string[] errors)
        {
            var log = new List<string>();
            var map = new Dictionary<string, SkillUnitDefinition>(StringComparer.Ordinal);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            {
                errors = new[] { "技能单位配置目录不存在: " + (dir ?? "(null)") };
                return new SkillUnitCatalog(map);
            }
            var files = Directory.GetFiles(dir, "*.json");
            Array.Sort(files, StringComparer.Ordinal);
            foreach (var file in files)
            {
                string text;
                try { text = File.ReadAllText(file); }
                catch (Exception ex)
                {
                    log.Add(Path.GetFileName(file) + ": 读取失败 " + ex.Message);
                    continue;
                }
                SkillUnitDefinition def;
                string[] one;
                if (!SkillUnitConfigParser.TryParse(text, ships, out def, out one))
                {
                    foreach (var e in one) log.Add(Path.GetFileName(file) + ": " + e);
                    continue;
                }
                if (map.ContainsKey(def.Id))
                {
                    log.Add(Path.GetFileName(file) + ": 技能单位 ID 重复 " + def.Id);
                    continue;
                }
                map[def.Id] = def;
            }
            errors = log.ToArray();
            return new SkillUnitCatalog(map);
        }

        /// <summary>内容目录不可达时的内置镜像，数值必须跟 content/skill_units/*.json 一致。</summary>
        public static SkillUnitCatalog Builtin(IShipStatsSource ships)
        {
            var map = new Dictionary<string, SkillUnitDefinition>(StringComparer.Ordinal);
            if (ships == null) return new SkillUnitCatalog(map);

            AddBuiltin(map, ships, "skill.patrol_craft", UnitKind.PatrolCraft,
                "ship.u_patrol_craft", 30f, 45f, 1,
                SkillUnitRules.PatrolCraftCountPerDeploy, SkillUnitDeployment.AreaSpread,
                new Vec3(-6f, 0f, -2f), 3f, 40f, false, true,
                LockPermission.AutoSecondaryOnly, SkillUnitRole.Scout, null);
            AddBuiltin(map, ships, "skill.wingman", UnitKind.Wingman,
                "ship.u_wingman", 20f, 30f, 1,
                SkillUnitRules.WingmanCountPerDeploy, SkillUnitDeployment.Squad,
                new Vec3(-5f, 0f, -1f), 4f, 0f, true, false,
                LockPermission.NotLockable, SkillUnitRole.Escort, null);
            // 制导/标记僚机：与 content/skill_units/*.json 保持一致（含舰体绑定）。
            AddBuiltin(map, ships, "skill.guidance_wingman", UnitKind.Wingman,
                "ship.u_guidance_wingman", 20f, 30f, 1,
                SkillUnitRules.WingmanCountPerDeploy, SkillUnitDeployment.Squad,
                new Vec3(-5f, 0f, -1f), 4f, 0f, true, false,
                LockPermission.NotLockable, SkillUnitRole.Guidance, "ship.d_destroyer");
            AddBuiltin(map, ships, "skill.marker_wingman", UnitKind.Wingman,
                "ship.u_marker_wingman", 20f, 30f, 1,
                SkillUnitRules.WingmanCountPerDeploy, SkillUnitDeployment.Squad,
                new Vec3(-5f, 0f, -1f), 4f, 0f, true, false,
                LockPermission.NotLockable, SkillUnitRole.Marker, "ship.g_cruiser");
            return new SkillUnitCatalog(map);
        }

        private static void AddBuiltin(Dictionary<string, SkillUnitDefinition> map, IShipStatsSource ships,
            string id, UnitKind kind, string shipId, float cooldown, float lifetime,
            int maxGroups, int members, SkillUnitDeployment deployment,
            Vec3 offset, float spacing, float patrolRadius,
            bool leaderOnly, bool unarmed, LockPermission permission,
            SkillUnitRole role, string ownerShipId)
        {
            ResolvedShipStats stats;
            if (!ships.TryGet(shipId, out stats)) return;
            map[id] = new SkillUnitDefinition
            {
                Id = id,
                Kind = kind,
                Role = role,
                OwnerShipDefinitionId = ownerShipId,
                ShipDefinitionId = shipId,
                Stats = unarmed ? stats.ForUnarmed() : stats,
                CooldownSeconds = cooldown,
                LifetimeSeconds = lifetime,
                MaxActiveGroups = maxGroups,
                MembersPerGroup = members,
                DeploymentMode = deployment,
                SpawnOffsetLocalKm = offset,
                FormationSpacingKm = spacing,
                PatrolRadiusKm = patrolRadius,
                LeaderOnlyControl = leaderOnly,
                Unarmed = unarmed,
                LockPermission = permission
            };
        }
    }
}
