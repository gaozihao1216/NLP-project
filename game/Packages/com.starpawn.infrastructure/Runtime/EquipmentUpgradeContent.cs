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
                    PercentPerLevel = GetFloat(dimValue, "percentPerLevel", path)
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
                    Dim("hull", "装甲强化", "每级提升舰体生命值 8%。", 5, 0.08f,
                        C(40, 80), C(60, 120), C(80, 160), C(100, 200), C(120, 240)),
                    Dim("mainGun", "主炮校准", "每级提升主炮伤害 6%。", 5, 0.06f,
                        C(50, 100), C(75, 150), C(100, 200), C(125, 250), C(150, 300)),
                    Dim("shield", "护盾增幅", "每级提升护盾容量 7%。", 4, 0.07f,
                        C(45, 90), C(65, 130), C(90, 180), C(115, 230)),
                    Dim("engine", "推进改造", "每级提升巡航速度 5%。", 4, 0.05f,
                        C(35, 70), C(55, 110), C(75, 150), C(95, 190)),
                    Dim("sensor", "传感器升级", "每级提升光学探测系数 6%。", 3, 0.06f,
                        C(60, 120), C(85, 170), C(110, 220))
                }
            };
        }

        private static UpgradeCost C(int alloy, int credits) => new UpgradeCost { Alloy = alloy, Credits = credits };

        private static UpgradeDimensionDefinition Dim(string id, string name, string description,
            int maxLevel, float percent, params UpgradeCost[] costs)
        {
            return new UpgradeDimensionDefinition
            {
                Id = id,
                Name = name,
                Description = description,
                MaxLevel = maxLevel,
                PercentPerLevel = percent,
                Costs = costs
            };
        }
    }
}
