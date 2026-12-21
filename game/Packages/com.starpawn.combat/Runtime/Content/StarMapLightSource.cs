// 星图 → 战斗的仿真桥：只负责按 systemId 取恒星光照强度 starlight01。
// 这是进入战斗仿真的唯一星图数据；表现层将来读的恒星方位/行星等不在此接口内。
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

    /// <summary>从 content/star-maps/*.json 读取 starlight01 的最小实现。</summary>
    public sealed class StarMapLightSource : IStarlightSource
    {
        private readonly Dictionary<string, float> _byId;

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
                foreach (var item in nodes)
                {
                    var node = item as Dictionary<string, object>;
                    if (node == null) continue;
                    string id;
                    double light;
                    if (!MiniJson.TryGetString(node, "id", out id)) continue;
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
