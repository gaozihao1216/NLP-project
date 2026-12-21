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
                    FlagshipOnly = GetBool(dimValue, "flagshipOnly", path)
                };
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
                    Dim("hull", "装备强化", "每级提升舰体生命值上限 8%，已损失的生命不会恢复。", 3, 0.08f,
                        false, C(20, 40), C(30, 60), C(40, 80)),
                    Dim("mainGun", "主炮强化", "每级提升主炮伤害 6%。", 3, 0.06f,
                        false, C(25, 50), C(35, 70), C(50, 100)),
                    Dim("engine", "动力系统改造", "每级提升最大速度 5%（仅主舰）。", 3, 0.05f,
                        true, C(15, 30), C(25, 50), C(35, 70)),
                    Dim("control", "控制系统升级", "每级降低技能冷却 8%（仅主舰）。", 3, 0.08f,
                        true, C(30, 60), C(45, 90), C(60, 120))
                }
            };
        }

        private static UpgradeCost C(int alloy, int credits) => new UpgradeCost { Alloy = alloy, Credits = credits };

        private static UpgradeDimensionDefinition Dim(string id, string name, string description,
            int maxLevel, float percent, bool flagshipOnly, params UpgradeCost[] costs)
        {
            return new UpgradeDimensionDefinition
            {
                Id = id,
                Name = name,
                Description = description,
                MaxLevel = maxLevel,
                PercentPerLevel = percent,
                FlagshipOnly = flagshipOnly,
                Costs = costs
            };
        }
    }
}
