// 两条加载路径共用主星解析，未配置主星时继续使用 starlight01。
//
// 通过 IStarlightSource 抽象：当前实现从 content/star-maps/*.json 读，
// 队友的导航/星图服务就绪后可实现同一接口替换，不改战斗加载器。

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using StarPawn.Foundation;

namespace StarPawn.Combat.Content
{
    /// <summary>按星系 ID 提供恒星光照强度。返回 false 表示该星系未配置，调用方保留缺省值。</summary>
    public interface IStarlightSource
    {
        bool TryGet(EntityId systemId, out float starlight01);
    }

    public sealed class StarMapLightSource : IStarlightSource
    {
        private readonly Dictionary<string, StellarBody[]> _catalogs = new Dictionary<string, StellarBody[]>();
        public Contracts.BattleStar[] ForBattle(EntityId id) =>
            _catalogs.TryGetValue(id.ToString(), out var stars)
                ? Array.ConvertAll(stars, s => new Contracts.BattleStar(s)) : Array.Empty<Contracts.BattleStar>();

        private static (float x, float z) Center(Dictionary<string, object> node)
        {
            MiniJson.TryGetNumber(node, "x", out var x);
            MiniJson.TryGetNumber(node, "y", out var y);
            return (MiniJson.TryGetNumber(node, "worldX", out var wx) ? (float)wx : ((float)x - 0.5f) * 100f,
                    MiniJson.TryGetNumber(node, "worldZ", out var wz) ? (float)wz : ((float)y - 0.5f) * 100f);
        }

        private readonly Dictionary<string, float> _byId;
        private readonly Dictionary<string, PrimaryStar> _stars = new Dictionary<string, PrimaryStar>();

        public PrimaryStar FindPrimary(EntityId id) =>
            _stars.TryGetValue(id.ToString(), out var star) ? star : null;

        public static PrimaryStar ParsePrimary(Dictionary<string, object> node)
        {
            if (!node.ContainsKey("primaryStar")) return null;
            if (!MiniJson.TryGetString(node, "id", out var system) ||
                !MiniJson.TryGetString(node, "starClass", out var spectral) ||
                !MiniJson.TryGetObject(node, "primaryStar", out var star) ||
                !MiniJson.TryGetString(star, "id", out var id) ||
                !MiniJson.TryGetString(star, "name", out var name) ||
                !MiniJson.TryGetNumber(star, "slot", out var slot) || slot < 0 || slot > int.MaxValue || slot != Math.Truncate(slot) ||
                !MiniJson.TryGetNumber(star, "radiusKm", out var radius) ||
                !MiniJson.TryGetNumber(star, "temperatureK", out var temp) ||
                !MiniJson.TryGetArray(star, "offsetLightMinutes", out var pos) || pos.Count != 3 ||
                !(pos[0] is double x) || !(pos[1] is double y) || !(pos[2] is double z))
                throw new FormatException("星图 primaryStar 缺少有效属性或三维坐标");
            return new PrimaryStar(id, system, name, spectral, (int)slot, radius, temp, x, y, z);
        }

        public StarMapLightSource(string contentRoot)
        {
            _byId = new Dictionary<string, float>(StringComparer.Ordinal);
            if (string.IsNullOrEmpty(contentRoot) || !Directory.Exists(contentRoot)) return;
            string dir = Path.Combine(contentRoot, "star-maps");
            if (!Directory.Exists(dir)) return;

            foreach (string file in Directory.GetFiles(dir, "*.json").OrderBy(p => p, StringComparer.Ordinal))
            {
                object parsed;
                string error;
                if (!MiniJson.TryParse(File.ReadAllText(file), out parsed, out error))
                    throw new FormatException(file + ": " + error);
                var rootNode = parsed as Dictionary<string, object>;
                if (rootNode == null) throw new FormatException(file + ": 预期对象");
                List<object> nodes;
                if (!MiniJson.TryGetArray(rootNode, "nodes", out nodes)) continue;
                int seed = MiniJson.TryGetNumber(rootNode, "worldSeed", out var value) ? (int)value : 20261222;
                var centers = nodes.OfType<Dictionary<string, object>>().Select(Center).ToArray();
                foreach (var item in nodes)
                {
                    var node = item as Dictionary<string, object>;
                    if (node == null) continue;
                    string id;
                    double light;
                    if (!MiniJson.TryGetString(node, "id", out id)) continue;
                    var primary = ParsePrimary(node);
                    if (primary != null)
                    {
                        _stars[id] = primary;
                        var center = Center(node);
                        float radius = StellarCatalog.Radius(center.x, center.z, centers);
                        var catalog = StellarCatalog.Generate(seed, id, radius, primary);
                        _catalogs[id] = catalog;
                        _byId[id] = new StellarLighting(catalog).Light01;
                        continue;
                    }
                    if (!MiniJson.TryGetNumber(node, "starlight01", out light)) continue;
                    if (double.IsNaN(light) || double.IsInfinity(light) || light < 0d || light > 1d)
                        throw new FormatException(file + ": " + id + " 的 starlight01 必须在 0..1");
                    _byId[id] = (float)light;
                }
            }
        }

        public bool TryGet(EntityId systemId, out float starlight01)
        {
            string id = systemId.ToString();
            if (!string.IsNullOrEmpty(id) && _byId.TryGetValue(id, out starlight01)) return true;
            starlight01 = 0f;
            return false;
        }
    }
}
