// 对抗措施配置：content/countermeasures/*.json → CountermeasureDefinition。
//
// 这里只解析技能规则，不读舰体属性。热诱弹数量 / 电磁暴露倍率都是配置，代码不留第二份数值表。

using System;
using System.Collections.Generic;
using System.IO;
using StarPawn.Combat.Contracts;

namespace StarPawn.Combat.Content
{
    /// <summary>单份对抗措施 JSON 的严格解析器。字段缺失或越界直接报错。</summary>
    public static class CountermeasureConfigParser
    {
        public static bool TryParse(string json, out CountermeasureDefinition definition, out string[] errors)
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
            CountermeasureKind kind;
            if (!TryKind(kindText, out kind))
                log.Add("kind 必须是 HeatFlare 或 ElectromagneticJam，当前 " + kindText);

            float cooldown = ReqPositive(top, "cooldownSeconds", log);
            float duration = ReqPositive(top, "durationSeconds", log);
            float energy = ReqNonNegative(top, "energyCost", log);
            int flareCount = ReqNonNegativeInt(top, "heatFlareCount", log);
            float flareSpread = ReqNonNegative(top, "heatFlareSpreadKm", log);
            float flareStrength = ReqNonNegative(top, "heatFlareStrength", log);
            float emMultiplier = ReqUnit(top, "electromagneticExposureMultiplier", log, allowZero: false);

            if (log.Count > 0)
            {
                errors = log.ToArray();
                return false;
            }

            definition = new CountermeasureDefinition
            {
                Id = id,
                Kind = kind,
                CooldownSeconds = cooldown,
                DurationSeconds = duration,
                EnergyCost = energy,
                HeatFlareCount = flareCount,
                HeatFlareSpreadKm = flareSpread,
                HeatFlareStrength = flareStrength,
                ElectromagneticExposureMultiplier = emMultiplier
            };
            if (!definition.IsValid)
            {
                errors = new[] { id + ": 配置组合非法" };
                definition = null;
                return false;
            }
            errors = new string[0];
            return true;
        }

        private static string ReqString(Dictionary<string, object> node, string key, List<string> log)
        {
            string value;
            if (!MiniJson.TryGetString(node, key, out value) || string.IsNullOrWhiteSpace(value))
            {
                log.Add("缺少或非法字符串字段: " + key);
                return null;
            }
            return value;
        }

        private static double ReqNumber(Dictionary<string, object> node, string key, List<string> log)
        {
            double value;
            if (!MiniJson.TryGetNumber(node, key, out value) ||
                double.IsNaN(value) || double.IsInfinity(value))
            {
                log.Add("缺少或非法数值字段: " + key);
                return 0d;
            }
            return value;
        }

        private static float ReqPositive(Dictionary<string, object> node, string key, List<string> log)
        {
            double value = ReqNumber(node, key, log);
            if (value <= 0d) log.Add(key + " 必须大于 0");
            return (float)value;
        }

        private static float ReqNonNegative(Dictionary<string, object> node, string key, List<string> log)
        {
            double value = ReqNumber(node, key, log);
            if (value < 0d) log.Add(key + " 不能为负");
            return (float)value;
        }

        private static int ReqNonNegativeInt(Dictionary<string, object> node, string key, List<string> log)
        {
            double value = ReqNumber(node, key, log);
            if (value < 0d || Math.Abs(value - Math.Floor(value)) > 1e-9d)
            {
                log.Add(key + " 必须是非负整数");
                return 0;
            }
            return (int)value;
        }

        private static float ReqUnit(Dictionary<string, object> node, string key,
            List<string> log, bool allowZero)
        {
            double value = ReqNumber(node, key, log);
            if (value < 0d || (!allowZero && value <= 0d) || value > 1d)
                log.Add(key + " 必须在 (0,1]");
            return (float)value;
        }

        private static bool TryKind(string text, out CountermeasureKind kind)
        {
            switch ((text ?? string.Empty).Trim())
            {
                case "HeatFlare": kind = CountermeasureKind.HeatFlare; return true;
                case "ElectromagneticJam": kind = CountermeasureKind.ElectromagneticJam; return true;
                default: kind = CountermeasureKind.None; return false;
            }
        }
    }

    /// <summary>对抗措施配置表。运行时只拿到已解析定义，不接触 JSON。</summary>
    public sealed class CountermeasureCatalog : ICountermeasureSource
    {
        private readonly Dictionary<string, CountermeasureDefinition> _byId;

        private CountermeasureCatalog(Dictionary<string, CountermeasureDefinition> byId)
        {
            _byId = byId ?? new Dictionary<string, CountermeasureDefinition>(StringComparer.Ordinal);
        }

        public CountermeasureDefinition[] All
        {
            get
            {
                var arr = new CountermeasureDefinition[_byId.Count];
                _byId.Values.CopyTo(arr, 0);
                Array.Sort(arr, (a, b) => string.CompareOrdinal(a.Id, b.Id));
                return arr;
            }
        }

        public bool TryGet(string definitionId, out CountermeasureDefinition definition)
        {
            definition = null;
            return !string.IsNullOrEmpty(definitionId) && _byId.TryGetValue(definitionId, out definition);
        }

        public static CountermeasureCatalog LoadDirectory(string dir, out string[] errors)
        {
            var log = new List<string>();
            var map = new Dictionary<string, CountermeasureDefinition>(StringComparer.Ordinal);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            {
                errors = new[] { "对抗措施配置目录不存在: " + (dir ?? "(null)") };
                return new CountermeasureCatalog(map);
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
                CountermeasureDefinition def;
                string[] one;
                if (!CountermeasureConfigParser.TryParse(text, out def, out one))
                {
                    foreach (var e in one) log.Add(Path.GetFileName(file) + ": " + e);
                    continue;
                }
                if (map.ContainsKey(def.Id))
                {
                    log.Add(Path.GetFileName(file) + ": 对抗措施 ID 重复 " + def.Id);
                    continue;
                }
                map[def.Id] = def;
            }
            errors = log.ToArray();
            return new CountermeasureCatalog(map);
        }

        /// <summary>内置镜像，数值必须与 content/countermeasures/*.json 一致。</summary>
        public static CountermeasureCatalog Builtin => new CountermeasureCatalog(new Dictionary<string, CountermeasureDefinition>
        {
            ["cm.heat_flare"] = new CountermeasureDefinition
            {
                Id = "cm.heat_flare", Kind = CountermeasureKind.HeatFlare,
                CooldownSeconds = 25f, DurationSeconds = 8f, EnergyCost = 8f,
                HeatFlareCount = 6, HeatFlareSpreadKm = 1.5f, HeatFlareStrength = 1f,
                ElectromagneticExposureMultiplier = 1f
            },
            ["cm.electromagnetic_jam"] = new CountermeasureDefinition
            {
                Id = "cm.electromagnetic_jam", Kind = CountermeasureKind.ElectromagneticJam,
                CooldownSeconds = 30f, DurationSeconds = 10f, EnergyCost = 12f,
                HeatFlareCount = 0, HeatFlareSpreadKm = 0f, HeatFlareStrength = 0f,
                ElectromagneticExposureMultiplier = 0.35f
            }
        });
    }
}
