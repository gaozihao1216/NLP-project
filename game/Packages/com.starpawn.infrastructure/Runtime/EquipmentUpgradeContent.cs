// 装备升级配置读取。content/equipment/upgrades.json 是唯一真源；
// 没有内容目录时才用内置镜像（显式选择，不是读取失败后的退路）。
using System;
using System.Collections.Generic;
using System.IO;
using StarPawn.Fleet.Contracts;

namespace StarPawn.Infrastructure
{
    public sealed class JsonEquipmentUpgradeSource : IEquipmentUpgradeSource
    {
        private readonly UpgradeDefinition _definition;

        public JsonEquipmentUpgradeSource(string contentRoot)
        {
            if (string.IsNullOrEmpty(contentRoot)) throw new ArgumentNullException("contentRoot");
            string path = Path.Combine(contentRoot, "equipment", "upgrades.json");
            if (!File.Exists(path))
                throw new FileNotFoundException("找不到装备升级配置: " + path, path);

            ContentJsonValue root;
            try
            {
                root = ContentJsonValue.Parse(File.ReadAllText(path));
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("装备升级配置解析失败: " + path + " — " + ex.Message, ex);
            }
            _definition = Parse(root, path);
        }

        public UpgradeDefinition Get() => _definition;

        private static UpgradeDefinition Parse(ContentJsonValue root, string path)
        {
            if (root.ValueKind != ContentJsonKind.Object)
                throw new FormatException(path + ": 根节点必须是对象");

            var definition = new UpgradeDefinition
            {
                Id = RequireString(root, "id", path),
                Name = GetString(root, "name", path)
            };
            ContentJsonValue dims;
            if (!root.TryGetProperty("dimensions", out dims) || dims.ValueKind != ContentJsonKind.Array)
                throw new FormatException(path + ": 缺少 dimensions 数组");

            foreach (var dimValue in dims.EnumerateArray())
            {
                var dim = new UpgradeDimensionDefinition
                {
                    Id = RequireString(dimValue, "id", path + ".dimensions"),
                    Name = GetString(dimValue, "name", path),
                    Description = GetString(dimValue, "description", path),
                    MaxLevel = RequireInt(dimValue, "maxLevel", path),
                    PercentPerLevel = GetFloat(dimValue, "percentPerLevel", path),
                    Effect = GetString(dimValue, "effect", path),
                    IconId = GetString(dimValue, "iconId", path),
                    Category = GetString(dimValue, "category", path),
                    FlagshipOnly = GetBool(dimValue, "flagshipOnly", path)
                };
                if (string.IsNullOrEmpty(dim.Effect)) dim.Effect = dim.Id;
                if (string.IsNullOrEmpty(dim.IconId)) dim.IconId = "weapon.cannon";
                if (dim.MaxLevel < 1)
                    throw new FormatException(path + ": " + dim.Id + ".maxLevel 必须 ≥ 1");

                ContentJsonValue costs;
                if (!dimValue.TryGetProperty("costs", out costs) || costs.ValueKind != ContentJsonKind.Array)
                    throw new FormatException(path + ": " + dim.Id + " 缺少 costs 数组");

                var costList = new List<UpgradeCost>();
                foreach (var costValue in costs.EnumerateArray())
                {
                    costList.Add(new UpgradeCost
                    {
                        Alloy = RequireInt(costValue, "alloy", path + "." + dim.Id + ".costs"),
                        Credits = RequireInt(costValue, "credits", path + "." + dim.Id + ".costs")
                    });
                }
                if (costList.Count < dim.MaxLevel)
                    throw new FormatException(path + ": " + dim.Id + " 的 costs 数量必须 ≥ maxLevel");
                dim.Costs = costList.GetRange(0, dim.MaxLevel).ToArray();
                definition.Dimensions = Append(definition.Dimensions, dim);
            }
            if (definition.Dimensions.Length == 0)
                throw new FormatException(path + ": 至少要有一个升级维度");
            return definition;
        }

        private static UpgradeDimensionDefinition[] Append(UpgradeDimensionDefinition[] source, UpgradeDimensionDefinition item)
        {
            var list = new List<UpgradeDimensionDefinition>(source ?? new UpgradeDimensionDefinition[0]);
            list.Add(item);
            return list.ToArray();
        }

        private static string RequireString(ContentJsonValue obj, string key, string where)
        {
            string value = GetString(obj, key, where);
            if (string.IsNullOrWhiteSpace(value))
                throw new FormatException(where + ": 缺少字符串字段 " + key);
            return value;
        }

        private static string GetString(ContentJsonValue obj, string key, string where)
        {
            ContentJsonValue value;
            if (!obj.TryGetProperty(key, out value)) return null;
            if (value.ValueKind != ContentJsonKind.String)
                throw new FormatException(where + ": " + key + " 必须是字符串");
            return value.GetString();
        }

        private static int RequireInt(ContentJsonValue obj, string key, string where)
        {
            ContentJsonValue value;
            if (!obj.TryGetProperty(key, out value))
                throw new FormatException(where + ": 缺少整数字段 " + key);
            if (value.ValueKind != ContentJsonKind.Number)
                throw new FormatException(where + ": " + key + " 必须是数字");
            return value.GetInt32();
        }

        private static float GetFloat(ContentJsonValue obj, string key, string where)
        {
            ContentJsonValue value;
            if (!obj.TryGetProperty(key, out value)) return 0f;
            if (value.ValueKind != ContentJsonKind.Number)
                throw new FormatException(where + ": " + key + " 必须是数字");
            return value.GetSingle();
        }

        private static bool GetBool(ContentJsonValue obj, string key, string where)
        {
            ContentJsonValue value;
            if (!obj.TryGetProperty(key, out value)) return false;
            if (value.ValueKind != ContentJsonKind.Bool)
                throw new FormatException(where + ": " + key + " 必须是布尔值");
            return value.GetBoolean();
        }
    }

    /// <summary>没有 content 目录时的内置镜像，数值与 content/equipment/upgrades.json 保持一致。</summary>
    public sealed class BuiltinEquipmentUpgradeSource : IEquipmentUpgradeSource
    {
        public UpgradeDefinition Get()
        {
            return new UpgradeDefinition
            {
                Id = "equipment.upgrades",
                Name = "舰体改装目录",
                Dimensions = new[]
                {
                    Dim("hull", "装甲强化", "每级提升舰体生命值上限 8%，已损失的生命不会恢复。", "hull", "status.shield", 3, 0.08f, "防护",
                        false, C(20, 40), C(30, 60), C(40, 80)),
                    Dim("mainGun", "主炮校准", "每级提升舰上全部炮座伤害 6%。", "damage", "weapon.cannon", 3, 0.06f, "火力",
                        false, C(25, 50), C(35, 70), C(50, 100)),
                    Dim("reload", "自动装填", "每级缩短全部炮座装填时间 5%。", "reload", "weapon.secondary", 3, 0.05f, "火力",
                        false, C(20, 45), C(30, 65), C(40, 90)),
                    Dim("range", "火控射程", "每级提升全部炮座射程与火控锁定距离 5%。", "range", "weapon.beam", 3, 0.05f, "火力",
                        false, C(25, 55), C(35, 80), C(50, 110)),
                    Dim("accuracy", "弹道校准", "每级提升射击精度 0.02（降低散布）。", "accuracy", "sensor.active", 3, 0.02f, "火力",
                        false, C(20, 40), C(30, 60), C(40, 80)),
                    Dim("armor", "复合装甲", "每级提升光束与动能装甲减伤 3%。", "armor", "status.shield", 3, 0.03f, "防护",
                        false, C(20, 45), C(30, 65), C(45, 90)),
                    Dim("shield", "护盾电容", "每级提升护盾三面减伤 3%。", "shield", "status.shield", 3, 0.03f, "防护",
                        false, C(25, 55), C(35, 80), C(50, 110)),
                    Dim("engine", "动力系统改造", "每级提升最大速度 5%（仅主舰）。", "speed", "status.propulsion", 3, 0.05f, "机动",
                        true, C(15, 30), C(25, 50), C(35, 70)),
                    Dim("control", "战术链路", "每级降低技能与对抗措施冷却 8%（仅主舰）。", "cooldown", "skill.wingman", 3, 0.08f, "指挥",
                        true, C(30, 60), C(45, 90), C(60, 120))
                }
            };
        }

        private static UpgradeCost C(int alloy, int credits) => new UpgradeCost { Alloy = alloy, Credits = credits };

        private static UpgradeDimensionDefinition Dim(string id, string name, string description,
            string effect, string iconId, int maxLevel, float percent, string category, bool flagshipOnly,
            params UpgradeCost[] costs)
        {
            return new UpgradeDimensionDefinition
            {
                Id = id,
                Name = name,
                Description = description,
                Effect = effect,
                IconId = iconId,
                Category = category,
                MaxLevel = maxLevel,
                PercentPerLevel = percent,
                FlagshipOnly = flagshipOnly,
                Costs = costs
            };
        }
    }

    /// <summary>技能树配置读取：content/equipment/skill-tree.json 为唯一真源。</summary>
    public sealed class JsonSkillTreeSource : ISkillTreeSource
    {
        private readonly SkillTreeDefinition _definition;

        public JsonSkillTreeSource(string contentRoot)
        {
            if (string.IsNullOrEmpty(contentRoot)) throw new ArgumentNullException("contentRoot");
            string path = Path.Combine(contentRoot, "equipment", "skill-tree.json");
            if (!File.Exists(path))
                throw new FileNotFoundException("找不到技能树配置: " + path, path);
            ContentJsonValue root;
            try { root = ContentJsonValue.Parse(File.ReadAllText(path)); }
            catch (Exception ex) { throw new InvalidOperationException("技能树配置解析失败: " + path + " — " + ex.Message, ex); }
            _definition = Parse(root, path);
        }

        public SkillTreeDefinition Get() => _definition;

        private static SkillTreeDefinition Parse(ContentJsonValue root, string path)
        {
            if (root.ValueKind != ContentJsonKind.Object) throw new FormatException(path + ": 根节点必须是对象");
            var def = new SkillTreeDefinition
            {
                Id = RequireStr(root, "id", path),
                Name = GetStr(root, "name", path)
            };
            ContentJsonValue nodes;
            if (!root.TryGetProperty("nodes", out nodes) || nodes.ValueKind != ContentJsonKind.Array)
                throw new FormatException(path + ": 缺少 nodes 数组");
            var list = new List<SkillNodeDefinition>();
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var node in nodes.EnumerateArray())
            {
                var n = new SkillNodeDefinition
                {
                    Id = RequireStr(node, "id", path + ".nodes"),
                    Name = GetStr(node, "name", path),
                    Description = GetStr(node, "description", path),
                    IconId = GetStr(node, "iconId", path),
                    Branch = GetStr(node, "branch", path),
                    ParentId = GetStr(node, "parentId", path) ?? string.Empty,
                    Depth = GetInt(node, "depth", path),
                    MaxLevel = GetInt(node, "maxLevel", path),
                    PercentPerLevel = GetFloat(node, "percentPerLevel", path),
                    Effect = RequireStr(node, "effect", path + ".nodes"),
                    Scope = ParseScope(GetStr(node, "scope", path)),
                    TargetRole = ParseTargetRole(GetStr(node, "targetRole", path)),
                    AmountPerLevel = GetIntOptional(node, "amountPerLevel", path)
                };
                if (!ids.Add(n.Id)) throw new FormatException(path + ": 技能节点 id 重复: " + n.Id);
                if (n.MaxLevel < 1) throw new FormatException(path + ": " + n.Id + ".maxLevel 必须 ≥ 1");
                if (string.IsNullOrEmpty(n.IconId)) n.IconId = "skill.wingman";
                ContentJsonValue costs;
                if (!node.TryGetProperty("costs", out costs) || costs.ValueKind != ContentJsonKind.Array)
                    throw new FormatException(path + ": " + n.Id + " 缺少 costs 数组");
                var listCosts = new List<int>();
                foreach (var c in costs.EnumerateArray())
                {
                    if (c.ValueKind != ContentJsonKind.Number) throw new FormatException(path + ": costs 必须是整数");
                    listCosts.Add(c.GetInt32());
                }
                if (listCosts.Count < n.MaxLevel)
                    throw new FormatException(path + ": " + n.Id + " 的 costs 数量必须 ≥ maxLevel");
                n.Costs = listCosts.GetRange(0, n.MaxLevel).ToArray();
                list.Add(n);
            }
            foreach (var n in list)
                if (!string.IsNullOrEmpty(n.ParentId) && !ids.Contains(n.ParentId))
                    throw new FormatException(path + ": " + n.Id + " 的前置节点不存在: " + n.ParentId);
            def.Nodes = list.ToArray();
            return def;
        }

        private static string GetStr(ContentJsonValue obj, string key, string where)
        {
            ContentJsonValue v;
            if (!obj.TryGetProperty(key, out v)) return null;
            if (v.ValueKind != ContentJsonKind.String) throw new FormatException(where + ": " + key + " 必须是字符串");
            return v.GetString();
        }

        private static string RequireStr(ContentJsonValue obj, string key, string where)
        {
            string value = GetStr(obj, key, where);
            if (string.IsNullOrWhiteSpace(value)) throw new FormatException(where + ": 缺少字符串字段 " + key);
            return value;
        }

        private static int GetInt(ContentJsonValue obj, string key, string where)
        {
            ContentJsonValue v;
            if (!obj.TryGetProperty(key, out v) || v.ValueKind != ContentJsonKind.Number)
                throw new FormatException(where + ": 缺少整数字段 " + key);
            return v.GetInt32();
        }

        private static int GetIntOptional(ContentJsonValue obj, string key, string where)
        {
            ContentJsonValue v;
            if (!obj.TryGetProperty(key, out v)) return 0;
            if (v.ValueKind != ContentJsonKind.Number)
                throw new FormatException(where + ": " + key + " 必须是数字");
            return v.GetInt32();
        }

        private static SkillScope ParseScope(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return SkillScope.Fleet;
            switch (text.Trim().ToLowerInvariant())
            {
                case "fleet": return SkillScope.Fleet;
                case "escort": return SkillScope.Escort;
                case "flagship": return SkillScope.Flagship;
                default:
                    throw new FormatException("未知技能作用域 scope: " + text +
                        "（只能是 fleet / escort / flagship）");
            }
        }

        private static SkillTargetRole ParseTargetRole(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return SkillTargetRole.All;
            switch (text.Trim().ToLowerInvariant())
            {
                case "all": return SkillTargetRole.All;
                case "main": return SkillTargetRole.Main;
                case "secondary": return SkillTargetRole.Secondary;
                default:
                    throw new FormatException("未知技能目标炮位 targetRole: " + text +
                        "（只能是 all / main / secondary）");
            }
        }

        private static float GetFloat(ContentJsonValue obj, string key, string where)
        {
            ContentJsonValue v;
            if (!obj.TryGetProperty(key, out v)) return 0f;
            if (v.ValueKind != ContentJsonKind.Number) throw new FormatException(where + ": " + key + " 必须是数字");
            return v.GetSingle();
        }
    }

    /// <summary>无 content 时的技能树内置镜像，数值与 content/equipment/skill-tree.json 一致。</summary>
    public sealed class BuiltinSkillTreeSource : ISkillTreeSource
    {
        private static readonly SkillTreeDefinition Tree = Build();
        public SkillTreeDefinition Get() => Tree;

        private static SkillTreeDefinition Build()
        {
            return new SkillTreeDefinition
            {
                Id = "equipment.skill_tree",
                Name = "舰队技能树",
                Nodes = new[]
                {
                    Node("tree.command_core", "联合作战核心", "建立全舰队战术链路，学习后解锁火力、防护、机动三条分支。", "skill.wingman", "核心", "", 0, 1, 0.05f, "damage", 1),
                    Node("tree.firepower", "炮术校准", "统一各舰火控解算，提升全舰队炮座伤害。", "weapon.cannon", "火力", "tree.command_core", 1, 1, 0.08f, "damage", 2),
                    Node("tree.hull", "强化结构", "优化舰体承力框架，提升全舰队生命上限。", "ship.hull_fill_mask", "防护", "tree.command_core", 1, 1, 0.08f, "hull", 2),
                    Node("tree.speed", "推进改良", "重调推进器工况，提升全舰队最大速度。", "status.propulsion", "机动", "tree.command_core", 1, 1, 0.08f, "speed", 2),
                    Node("tree.reload", "速射供弹", "改进供弹机构，缩短全舰队炮座装填时间。", "weapon.secondary", "火力", "tree.firepower", 2, 1, 0.08f, "reload", 3),
                    Node("tree.range", "远程火控", "延展火控锁定与炮座射程，提升全舰队射程。", "weapon.beam", "火力", "tree.firepower", 2, 1, 0.08f, "range", 3),
                    Node("tree.armor", "复合装甲", "铺设复合装甲层，提升全舰队装甲减伤。", "signal.optical", "防护", "tree.hull", 2, 1, 0.05f, "armor", 3),
                    Node("tree.shield", "护盾矩阵", "重排护盾发生器，提升全舰队护盾三面减伤。", "status.shield", "防护", "tree.hull", 2, 1, 0.05f, "shield", 3),
                    Node("tree.accuracy", "弹道解算", "共享弹道预测数据，提升全舰队射击精度。", "sensor.active", "机动", "tree.speed", 2, 1, 0.03f, "accuracy", 3),
                    Node("tree.cooldown", "战术循环", "压缩指令循环，缩短全舰队技能与对抗措施冷却。", "skill.wingman", "机动", "tree.speed", 2, 1, 0.08f, "cooldown", 3),
                    Node("tree.overcharge", "主炮超载", "解除炮座安全限制，大幅提升全舰队炮座伤害。", "weapon.cannon", "火力", "tree.reload", 3, 1, 0.12f, "damage", 4),
                    Node("tree.precision", "精确测绘", "整合远程观测数据，大幅提升全舰队炮座射程。", "weapon.beam", "火力", "tree.range", 3, 1, 0.12f, "range", 4),
                    Node("tree.reactive", "反应装甲", "加装反应防护层，进一步提升全舰队装甲减伤。", "signal.optical", "防护", "tree.armor", 3, 1, 0.06f, "armor", 4),
                    Node("tree.aegis", "神盾力场", "重构护盾力场，进一步提升全舰队护盾三面减伤。", "status.shield", "防护", "tree.shield", 3, 1, 0.06f, "shield", 4),
                    Node("tree.firecontrol", "火控预测", "接入预测算法，进一步提升全舰队射击精度。", "sensor.active", "机动", "tree.accuracy", 3, 1, 0.04f, "accuracy", 4),
                    Node("tree.overclock", "能量超频", "放宽能源阀值，进一步缩短全舰队技能与对抗措施冷却。", "skill.guidance_wingman", "机动", "tree.cooldown", 3, 1, 0.10f, "cooldown", 4),
                    ScopedNode("tree.escort_wing", "护航编队", "建立护航舰协同链路，解锁护航分支并提升护航舰伤害。", "skill.wingman", "tree.command_core", 1, 1, 0.05f, "damage", SkillScope.Escort, SkillTargetRole.All, 0, 2),
                    ScopedNode("tree.escort_secondary", "副炮齐射", "统一护航舰副炮射击诸元，提升护航舰副炮伤害。", "weapon.secondary", "tree.escort_wing", 2, 1, 0.12f, "damage", SkillScope.Escort, SkillTargetRole.Secondary, 0, 3),
                    ScopedNode("tree.escort_main", "主炮强化", "强化护航舰主炮供弹与瞄准，提升护航舰主炮伤害。", "weapon.cannon", "tree.escort_wing", 2, 1, 0.10f, "damage", SkillScope.Escort, SkillTargetRole.Main, 0, 3),
                    ScopedNode("tree.escort_armor", "护航装甲", "为护航舰加装轻型复合装甲，提升护航舰装甲减伤。", "status.shield", "tree.escort_wing", 2, 1, 0.05f, "armor", SkillScope.Escort, SkillTargetRole.All, 0, 3),
                    ScopedNode("tree.escort_storage", "护航仓储", "扩建护航舰机库与维护坞，每级提升仓库中可存储的护航舰数量 5 艘。", "ship.hull_fill_mask", "tree.escort_wing", 2, 3, 0f, "escortStorage", SkillScope.Escort, SkillTargetRole.All, 5, 2, 3, 4)
                }
            };
        }

        private static SkillNodeDefinition Node(string id, string name, string description, string iconId,
            string branch, string parent, int depth, int maxLevel, float percent, string effect, params int[] costs)
        {
            return ScopedNode(id, name, description, iconId, parent, depth, maxLevel, percent, effect,
                SkillScope.Fleet, SkillTargetRole.All, 0, costs, branch);
        }

        private static SkillNodeDefinition ScopedNode(string id, string name, string description, string iconId,
            string parent, int depth, int maxLevel, float percent, string effect,
            SkillScope scope, SkillTargetRole targetRole, int amountPerLevel, params int[] costs)
        {
            return ScopedNode(id, name, description, iconId, parent, depth, maxLevel, percent, effect,
                scope, targetRole, amountPerLevel, costs, "护航");
        }

        private static SkillNodeDefinition ScopedNode(string id, string name, string description, string iconId,
            string parent, int depth, int maxLevel, float percent, string effect,
            SkillScope scope, SkillTargetRole targetRole, int amountPerLevel, int[] costs, string branch)
        {
            return new SkillNodeDefinition
            {
                Id = id, Name = name, Description = description, IconId = iconId,
                Branch = branch, ParentId = parent, Depth = depth, MaxLevel = maxLevel,
                PercentPerLevel = percent, Effect = effect, Scope = scope,
                TargetRole = targetRole, AmountPerLevel = amountPerLevel, Costs = costs
            };
        }
    }
}
